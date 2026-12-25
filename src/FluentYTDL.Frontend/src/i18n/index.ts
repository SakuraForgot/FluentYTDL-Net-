import { useCallback, useSyncExternalStore } from 'react'
import zhCN from './zh-CN'
import enUS from './en-US'

export type UiLang = 'zh-CN' | 'en-US'

export type MessageTree<T> = { [K in keyof T]: T[K] extends string ? string : MessageTree<T[K]> }
export type Messages = MessageTree<typeof zhCN>

type Paths<T, P extends string = ''> = {
  [K in keyof T & string]: T[K] extends string ? `${P}${K}` : Paths<T[K], `${P}${K}.`>
}[keyof T & string]

export type MessageKey = Paths<typeof zhCN>
export type MessageVars = Record<string, string | number | null | undefined>

const catalogues: Record<UiLang, Messages> = { 'zh-CN': zhCN, 'en-US': enUS }

export function detectSystemLang(): UiLang {
  const nav = typeof navigator !== 'undefined' ? navigator.language.toLowerCase() : 'en'
  return nav.startsWith('zh') ? 'zh-CN' : 'en-US'
}

export const currentLang: { value: UiLang } = { value: detectSystemLang() }

const listeners = new Set<() => void>()

function subscribeLang(cb: () => void): () => void {
  listeners.add(cb)
  return () => listeners.delete(cb)
}

function getLangSnapshot(): UiLang {
  return currentLang.value
}

export function setLang(lang: UiLang): void {
  const changed = currentLang.value !== lang
  currentLang.value = lang
  if (typeof document !== 'undefined') document.documentElement.lang = lang
  if (changed) {
    for (const cb of listeners) cb()
  }
}

function lookup(lang: UiLang, key: string): string | undefined {
  let node: unknown = catalogues[lang]
  for (const part of key.split('.')) {
    if (node === null || typeof node !== 'object') return undefined
    node = (node as Record<string, unknown>)[part]
  }
  return typeof node === 'string' ? node : undefined
}

const pluralRules = new Map<UiLang, Intl.PluralRules>()
function pluralCategory(lang: UiLang, n: number): string {
  let rules = pluralRules.get(lang)
  if (!rules) {
    rules = new Intl.PluralRules(lang)
    pluralRules.set(lang, rules)
  }
  return rules.select(n)
}

function matchBrace(s: string, open: number): number {
  let depth = 0
  for (let i = open; i < s.length; i++) {
    if (s[i] === '{') depth++
    else if (s[i] === '}') {
      depth--
      if (depth === 0) return i
    }
  }
  return -1
}

function parseOptions(body: string): Map<string, string> {
  const out = new Map<string, string>()
  let i = 0
  while (i < body.length) {
    while (i < body.length && /\s/.test(body[i])) i++
    const start = i
    while (i < body.length && body[i] !== '{' && !/\s/.test(body[i])) i++
    const sel = body.slice(start, i)
    while (i < body.length && body[i] !== '{') i++
    if (i >= body.length) break
    const end = matchBrace(body, i)
    if (end < 0) break
    out.set(sel, body.slice(i + 1, end))
    i = end + 1
  }
  return out
}

export function formatMessage(lang: UiLang, template: string, vars?: MessageVars): string {
  let out = ''
  let i = 0
  while (i < template.length) {
    const ch = template[i]
    if (ch !== '{') {
      out += ch
      i++
      continue
    }
    const end = matchBrace(template, i)
    if (end < 0) {
      out += template.slice(i)
      break
    }
    const inner = template.slice(i + 1, end)
    const firstComma = inner.indexOf(',')
    if (firstComma < 0) {
      const name = inner.trim()
      const v = vars?.[name]
      out += v === null || v === undefined ? '' : String(v)
    } else {
      const name = inner.slice(0, firstComma).trim()
      const rest = inner.slice(firstComma + 1)
      const secondComma = rest.indexOf(',')
      const kind = rest.slice(0, secondComma).trim()
      const options = parseOptions(rest.slice(secondComma + 1))
      const raw = vars?.[name]
      if (kind === 'plural') {
        const n = typeof raw === 'number' ? raw : Number(raw ?? 0)
        const exact = options.get(`=${n}`)
        const branch = exact ?? options.get(pluralCategory(lang, n)) ?? options.get('other') ?? ''
        out += formatMessage(lang, branch.replace(/#/g, new Intl.NumberFormat(lang).format(n)), vars)
      } else {
        const branch = options.get(String(raw)) ?? options.get('other') ?? ''
        out += formatMessage(lang, branch, vars)
      }
    }
    i = end + 1
  }
  return out
}

export function translate(lang: UiLang, key: MessageKey, vars?: MessageVars): string {
  const tpl = lookup(lang, key) ?? lookup('zh-CN', key) ?? key
  return formatMessage(lang, tpl, vars)
}

export function translateDynamic(lang: UiLang, key: string, vars?: MessageVars): string | undefined {
  const tpl = lookup(lang, key)
  return tpl === undefined ? undefined : formatMessage(lang, tpl, vars)
}

export function hasMessage(key: string): boolean {
  return lookup(currentLang.value, key) !== undefined
}

export function t(key: MessageKey, vars?: MessageVars): string {
  return translate(currentLang.value, key, vars)
}

export function td(key: string, vars?: MessageVars): string | undefined {
  return translateDynamic(currentLang.value, key, vars)
}

export function useI18n() {
  const lang = useSyncExternalStore(subscribeLang, getLangSnapshot, getLangSnapshot)
  const tBound = useCallback((key: MessageKey, vars?: MessageVars) => translate(lang, key, vars), [lang])
  const tdBound = useCallback((key: string, vars?: MessageVars) => translateDynamic(lang, key, vars), [lang])
  return { lang, t: tBound, td: tdBound }
}
