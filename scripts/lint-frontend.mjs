import fs from 'node:fs'
import path from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'

const __dirname = path.dirname(fileURLToPath(import.meta.url))
const repoRoot = path.resolve(__dirname, '..')
const frontendSrc = path.join(repoRoot, 'src', 'FluentYTDL.Frontend', 'src')

const errors = []
function fail(file, msg) {
  errors.push(`${file}: ${msg}`)
}

function walk(dir) {
  const out = []
  for (const ent of fs.readdirSync(dir, { withFileTypes: true })) {
    const full = path.join(dir, ent.name)
    if (ent.isDirectory()) out.push(...walk(full))
    else out.push(full)
  }
  return out
}

function flatten(obj, prefix = '', out = new Map()) {
  for (const [k, v] of Object.entries(obj)) {
    const key = prefix ? `${prefix}.${k}` : k
    if (typeof v === 'string') out.set(key, v)
    else if (v && typeof v === 'object') flatten(v, key, out)
  }
  return out
}

function extractPlaceholders(tpl) {
  const vars = new Set()
  let i = 0
  while (i < tpl.length) {
    if (tpl[i] !== '{') {
      i++
      continue
    }
    let depth = 0
    let j = i
    while (j < tpl.length) {
      if (tpl[j] === '{') depth++
      else if (tpl[j] === '}') {
        depth--
        if (depth === 0) break
      }
      j++
    }
    if (j >= tpl.length) break
    const inner = tpl.slice(i + 1, j)
    const name = inner.split(',')[0].trim()
    if (/^[A-Za-z_][A-Za-z0-9_]*$/.test(name)) vars.add(name)
    i = j + 1
  }
  return [...vars].sort()
}

// ---- 1. i18n key parity, placeholder parity, enum coverage, backend code coverage ----

const generatedPath = path.join(frontendSrc, 'contracts', 'generated.ts')
const generatedText = fs.readFileSync(generatedPath, 'utf8')
const generatedMod = await import(pathToFileURL(generatedPath).href)
const zhMod = (await import(pathToFileURL(path.join(frontendSrc, 'i18n', 'zh-CN.ts')).href)).default
const enMod = (await import(pathToFileURL(path.join(frontendSrc, 'i18n', 'en-US.ts')).href)).default

const zhMap = flatten(zhMod)
const enMap = flatten(enMod)

for (const k of zhMap.keys()) {
  if (!enMap.has(k)) fail('i18n/en-US.ts', `missing key '${k}' present in zh-CN.ts`)
}
for (const k of enMap.keys()) {
  if (!zhMap.has(k)) fail('i18n/zh-CN.ts', `extra key '${k}' missing in zh-CN.ts`)
}

for (const [k, zhVal] of zhMap.entries()) {
  const enVal = enMap.get(k)
  if (enVal === undefined) continue
  const zhVars = extractPlaceholders(zhVal).join(',')
  const enVars = extractPlaceholders(enVal).join(',')
  if (zhVars !== enVars) {
    fail('i18n', `placeholder mismatch at '${k}': zh=[${zhVars}] vs en=[${enVars}]`)
  }
}

// Parse string-literal union types in generated.ts
const enumRegex = /^export type (\w+) = ((?:'[^']+'\s*\|\s*)*'[^']+');$/gm
for (const m of generatedText.matchAll(enumRegex)) {
  const enumName = m[1]
  const values = [...m[2].matchAll(/'([^']+)'/g)].map((x) => x[1])
  for (const val of values) {
    const key = `enum.${enumName}.${val}`
    if (!zhMap.has(key)) fail('i18n/zh-CN.ts', `missing contract enum translation '${key}'`)
    if (!enMap.has(key)) fail('i18n/en-US.ts', `missing contract enum translation '${key}'`)
  }
}

function checkCodeGroup(constName, mapper) {
  const arr = generatedMod[constName]
  if (!Array.isArray(arr) || arr.length === 0) {
    fail('contracts/generated.ts', `expected non-empty array ${constName}`)
    return
  }
  for (const code of arr) {
    for (const key of mapper(code)) {
      if (!zhMap.has(key)) fail('i18n/zh-CN.ts', `missing ${constName} key '${key}'`)
      if (!enMap.has(key)) fail('i18n/en-US.ts', `missing ${constName} key '${key}'`)
    }
  }
}

checkCodeGroup('PLAN_DIAGNOSTIC_CODES', (c) => [`diag.${c}.title`, `diag.${c}.body`])
checkCodeGroup('PLAN_BLOCKED_REASON_CODES', (c) => [`diag.${c}.title`, `diag.${c}.body`])
checkCodeGroup('DIAGNOSIS_CODES', (c) => [`diag.${c}.title`, `diag.${c}.body`])
checkCodeGroup('DIAGNOSIS_NOTE_CODES', (c) => [`diagNote.${c}`])
checkCodeGroup('FIX_ACTION_CODES', (c) => [`fixAction.${c}`])
checkCodeGroup('SUGGESTED_ACTION_CODES', (c) => [`planAction.${c}`])
checkCodeGroup('NOTIFICATION_CODES', (c) => [`notify.${c}.title`, `notify.${c}.body`])
checkCodeGroup('URL_REJECTION_CODES', (c) => [`urlReject.${c}.title`, `urlReject.${c}.body`])
checkCodeGroup('TASK_STATUS_DETAIL_CODES', (c) => [`taskDetail.${c}`])
checkCodeGroup('POST_PROCESS_WARNING_CODES', (c) => [`postWarn.${c}`])
checkCodeGroup('CUSTOM_ARGS_WARNING_CODES', (c) => [`argsWarning.${c}`])
checkCodeGroup('IPC_ERROR_CODES', (c) => [`ipcError.${c}`])
checkCodeGroup('COOKIE_IMPORT_ERROR_CODES', (c) => [`cookieError.${c}`])
checkCodeGroup('CONTAINER_REASON_CODES', (c) => [`containerReason.${c}`])
checkCodeGroup('GATEKEEPER_REASON_CODES', (c) => [`gatekeeperReason.${c}`])
checkCodeGroup('PLAYLIST_STREAM_ERROR_CODES', (c) => [`streamError.${c}`])
checkCodeGroup('TOOLCHAIN_STATUS_CODES', (c) => [`toolchainStatus.${c}`])

const FORBIDDEN_JARGON = [
  /\bSABR\b/i,
  /\bPOT\b/,
  /\bPO Token\b/i,
  /\bbgutil\b/i,
  /\bDPAPI\b/i,
  /\bCustomDiscoveryArgs\b/i,
  /\bDeferredBlindPreset\b/i,
  /方案\s*B/,
]
const USER_FACING_PREFIXES = [
  'enum.',
  'diag.',
  'diagNote.',
  'fixAction.',
  'planAction.',
  'notify.',
  'urlReject.',
  'taskDetail.',
  'postWarn.',
  'argsWarning.',
  'ipcError.',
  'cookieError.',
  'containerReason.',
  'gatekeeperReason.',
  'streamError.',
  'toolchainStatus.',
]
for (const [langName, map] of [['zh-CN.ts', zhMap], ['en-US.ts', enMap]]) {
  for (const [key, val] of map.entries()) {
    if (key.startsWith('enum.YtDlpChannelKind.')) continue
    if (!USER_FACING_PREFIXES.some((p) => key.startsWith(p))) continue
    for (const pat of FORBIDDEN_JARGON) {
      if (pat.test(val)) {
        fail(`i18n/${langName}`, `forbidden internal jargon (${pat}) in user copy '${key}': "${val}"`)
      }
    }
  }
}

// ---- 2. React component & upstream liquid-glass integrity static checks ----

const liquidGlassDir = path.join(frontendSrc, 'components', 'liquid-glass')
const liquidGlassCount = fs.existsSync(liquidGlassDir)
  ? walk(liquidGlassDir).filter((f) => /\.(tsx?|css|md|json)$/.test(f)).length
  : 0
if (liquidGlassCount !== 44) {
  fail('components/liquid-glass', `expected 44 intact upstream files, found ${liquidGlassCount}`)
}

const RAW_SELECT_RE = /<select\b/i
const SUB_10PX_CLASS_RE = /\btext-\[[0-9](?:\.\d+)?px\]/
const SUB_10PX_CSS_RE = /font-size\s*:\s*[0-9](?:\.\d+)?px/
const STATIC_CJK_ATTR_RE = /\b(placeholder|title|aria-label)="([^"]*[\u4E00-\u9FFF][^"]*)"/g

for (const abs of walk(frontendSrc)) {
  const rel = path.relative(frontendSrc, abs).replace(/\\/g, '/')
  if (rel.startsWith('contracts/') || rel.startsWith('components/liquid-glass/')) continue
  if (!/\.(tsx|ts|css)$/.test(rel)) continue

  const raw = fs.readFileSync(abs, 'utf8')
  const stripped = raw.replace(/\/\*[\s\S]*?\*\//g, '').replace(/^\s*\/\/.*$/gm, '')

  if (rel.endsWith('.tsx')) {
    if (RAW_SELECT_RE.test(stripped)) {
      fail(rel, 'raw <select> is forbidden; use AppSelect')
    }
    if (/effectiveLang\s*===|currentLang\s*===/.test(stripped)) {
      fail(rel, 'inline language branching (effectiveLang ===) is forbidden; use t()')
    }
    for (const m of stripped.matchAll(STATIC_CJK_ATTR_RE)) {
      fail(rel, `static attribute ${m[1]}="${m[2]}" must be localized with t()`)
    }
  }

  if (SUB_10PX_CLASS_RE.test(stripped) || SUB_10PX_CSS_RE.test(stripped)) {
    fail(rel, 'font size below 10px is forbidden')
  }
}

if (errors.length > 0) {
  console.error(`[lint-frontend] FAILED with ${errors.length} error(s):`)
  for (const e of errors) console.error('  -', e)
  process.exit(1)
}

console.log(
  `[lint-frontend] OK (${zhMap.size} i18n keys verified, all enums/codes mapped, ${liquidGlassCount} liquid-glass files intact, 0 component violations).`,
)
