// Fails when the frontend holds something nobody uses: a UI text, an import or local, or an export.
// The copied liquid-glass library is left as it came.
import path from 'node:path'
import { createRequire } from 'node:module'
import { fileURLToPath, pathToFileURL } from 'node:url'

const repoRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..')
const frontendDir = path.join(repoRoot, 'src', 'FluentYTDL.Frontend')
const srcDir = path.join(frontendDir, 'src').replace(/\\/g, '/')
const ts = createRequire(path.join(frontendDir, 'package.json'))('typescript')

const configPath = path.join(frontendDir, 'tsconfig.json')
const config = ts.parseJsonConfigFileContent(ts.readConfigFile(configPath, ts.sys.readFile).config, ts.sys, frontendDir)
const options = { ...config.options, noUnusedLocals: true, noUnusedParameters: true }
const service = ts.createLanguageService({
  getCompilationSettings: () => options,
  getScriptFileNames: () => config.fileNames,
  getScriptVersion: () => '1',
  getScriptSnapshot: (f) => (ts.sys.fileExists(f) ? ts.ScriptSnapshot.fromString(ts.sys.readFile(f)) : undefined),
  getCurrentDirectory: () => frontendDir,
  getDefaultLibFileName: ts.getDefaultLibFilePath,
  fileExists: ts.sys.fileExists,
  readFile: ts.sys.readFile,
  readDirectory: ts.sys.readDirectory,
  directoryExists: ts.sys.directoryExists,
  getDirectories: ts.sys.getDirectories,
})

const program = service.getProgram()
const checker = program.getTypeChecker()
const relative = (file) => file.fileName.slice(srcDir.length + 1)
const ownFiles = program
  .getSourceFiles()
  .filter((f) => f.fileName.startsWith(`${srcDir}/`) && !relative(f).startsWith('components/liquid-glass/'))
const isGenerated = (file) => relative(file).startsWith('contracts/')
const isCatalogue = (file) => /^i18n\/(zh-CN|en-US)\.ts$/.test(relative(file))

const problems = []
const report = (file, node, message) => {
  const { line } = file.getLineAndCharacterOfPosition(node.getStart ? node.getStart(file) : node.start)
  problems.push(`${relative(file)}:${line + 1}: ${message}`)
}

// ---- 1. Imports, locals and parameters ----

const UNUSED_CODES = new Set([6133, 6138, 6192, 6196, 6198, 6199, 6205])
for (const file of ownFiles) {
  for (const d of program.getSemanticDiagnostics(file)) {
    if (UNUSED_CODES.has(d.code)) report(file, d, ts.flattenDiagnosticMessageText(d.messageText, ' '))
  }
}

// ---- 2. Exports. The generated contracts mirror the host and are not checked here. ----

for (const file of ownFiles) {
  if (isGenerated(file)) continue
  const module = checker.getSymbolAtLocation(file)
  if (!module) continue
  for (const symbol of checker.getExportsOfModule(module)) {
    const declaration = symbol.declarations?.find((d) => d.getSourceFile() === file)
    const name = declaration && ts.getNameOfDeclaration(declaration)
    // A re-export has no declaration of its own here; what it passes on is checked where it is declared.
    if (!name || !ts.isIdentifier(name) || ts.isExportSpecifier(declaration)) continue
    const used = (service.findReferences(file.fileName, name.getStart(file)) ?? []).some((group) =>
      group.references.some((r) => {
        if (r.isDefinition) return false
        if (r.fileName === file.fileName) return r.textSpan.start !== name.getStart(file)
        const at = program.getSourceFile(r.fileName)
        const token = at && tokenAt(at, r.textSpan.start)
        return !token || !ts.findAncestor(token, (n) => ts.isExportDeclaration(n) || ts.isImportDeclaration(n))
      }),
    )
    if (!used) report(file, name, `'${symbol.name}' is exported but never used.`)
  }
}

function tokenAt(file, position) {
  let node = file
  for (;;) {
    const child = node.getChildren(file).find((c) => c.getStart(file) <= position && position < c.getEnd())
    if (!child) return node
    node = child
  }
}

// ---- 3. UI texts. A key counts as used when it is written out, or fits a template such as `diag.${code}.title`. ----

const written = new Set()
const templates = []
const labelledEnums = new Set()
const escape = (s) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')

function collect(node) {
  if (ts.isStringLiteralLike(node)) written.add(node.text)
  if (ts.isTemplateExpression(node) && /^[A-Za-z][\w.]*\.$/.test(node.head.text) && node.head.text !== 'enum.') {
    templates.push(new RegExp(`^${escape(node.head.text)}${node.templateSpans.map((s) => `.+${escape(s.literal.text)}`).join('')}$`))
  }
  if (ts.isCallExpression(node) && node.expression.getText() === 'enumLabel' && node.arguments[0] && ts.isStringLiteralLike(node.arguments[0])) {
    labelledEnums.add(node.arguments[0].text)
  }
  ts.forEachChild(node, collect)
}
for (const file of ownFiles) if (!isCatalogue(file) && !isGenerated(file)) collect(file)

const contractTypes = new Set(
  ownFiles.filter(isGenerated).flatMap((f) => f.statements.filter(ts.isTypeAliasDeclaration).map((s) => s.name.text)),
)
const isUsedText = (key) => {
  if (key.startsWith('enum.')) {
    const name = key.split('.')[1]
    return labelledEnums.has(name) || contractTypes.has(name) || written.has(key)
  }
  return written.has(key) || templates.some((t) => t.test(key))
}

let keys = 0
const unusedKeys = []
function visitTexts(tree, prefix) {
  for (const [name, value] of Object.entries(tree)) {
    const key = prefix + name
    if (typeof value === 'object') {
      visitTexts(value, `${key}.`)
      continue
    }
    keys += 1
    if (!isUsedText(key)) unusedKeys.push(key)
  }
}
visitTexts((await import(pathToFileURL(path.join(frontendDir, 'src', 'i18n', 'zh-CN.ts')).href)).default, '')

if (process.argv.includes('--keys')) {
  console.log(unusedKeys.join('\n'))
  process.exit(0)
}
problems.push(...unusedKeys.map((key) => `i18n: '${key}' is never shown.`))

if (problems.length > 0) {
  console.error(`[find-unused] FAILED with ${problems.length} unused item(s):`)
  for (const p of problems) console.error('  -', p)
  process.exit(1)
}
console.log(`[find-unused] OK (${keys} UI texts and the exports of ${ownFiles.length} files are all used).`)
