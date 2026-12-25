import { useEffect, useSyncExternalStore, type ReactNode } from 'react'
import { api } from './api'
import { AiMark, AiWorking } from './glyphs'
import { Bot, Cog } from './icons'

// One small request can serve every face on screen. Rows ask while rendering,
// so gather a moment's worth of people before crossing the bridge.
const photos = new Map<string, string | null>()
const attempts = new Map<string, number>()
const waiting = new Map<string, Set<string>>()
const listeners = new Set<() => void>()
const keyOf = (org: string, id: string) => `${org.replace(/\/+$/, '')}/${id}`.toLowerCase()
let timer: number | undefined

async function flush() {
  timer = undefined
  const batches = [...waiting]
  waiting.clear()
  for (const [organization, people] of batches) {
    const ids = [...people]
    for (let at = 0; at < ids.length; at += 24) {
      const group = ids.slice(at, at + 24)
      const found = await api<Record<string, string | null>>('faces', { organization, ids: group }).catch(
        () => ({}) as Record<string, string | null>,
      )
      let changed = false
      for (const [id, photo] of Object.entries(found)) {
        const key = keyOf(organization, id)
        changed ||= photos.get(key) !== photo
        photos.set(key, photo)
      }
      if (changed) listeners.forEach((f) => f())
    }
  }
}
function want(org: string, id: string) {
  const key = keyOf(org, id)
  if (photos.has(key) || Date.now() - (attempts.get(key) ?? 0) < 600000) return
  attempts.set(key, Date.now())
  const people = waiting.get(org) ?? new Set<string>()
  waiting.set(org, people.add(id))
  timer ??= window.setTimeout(() => void flush(), 60)
}
const subscribe = (f: () => void) => {
  listeners.add(f)
  return () => void listeners.delete(f)
}

const guid = /^[\da-f]{8}-(?:[\da-f]{4}-){3}[\da-f]{12}$/i
function initialsOf(name: string, machine = false) {
  const words = (name || '?')
    .replace(/^\[[^\]]*\]\\/, '')
    .split(/[^\p{L}\p{N}]+/u)
    .filter(Boolean)
  // Agents often go by one word. Two letters tell them apart better than one.
  const letters =
    machine && words.length === 1
      ? words[0].slice(0, 2)
      : words
          .slice(0, 2)
          .map((n) => n[0])
          .join('')
  return letters.toUpperCase() || '?'
}

export type FaceKind = 'person' | 'group' | 'ai' | 'other_ai' | 'automation'
/** People are round, machines and teams are square. Works without colour. */
export function Face({
  name,
  id,
  org,
  size = 26,
  kind = 'person',
  title,
  busy = false,
  children,
}: {
  name: string
  id?: string
  org?: string
  size?: number
  kind?: FaceKind
  title?: string
  /** An AI at work right now. */
  busy?: boolean
  children?: ReactNode
}) {
  const known = org && id && guid.test(id) && !kind.endsWith('ai') ? keyOf(org, id) : ''
  const photo = useSyncExternalStore(subscribe, () => (known ? photos.get(known) : undefined))
  useEffect(() => {
    if (known) want(org!, id!)
  }, [known])
  const tint = [...(name || '')].reduce((n, c) => (n * 31 + c.charCodeAt(0)) >>> 0, 7) % 8
  return (
    <span
      className={`face t${tint}${photo ? ' photo' : ''}`}
      data-kind={kind}
      style={{ width: size, height: size, fontSize: size * 0.4 }}
      title={title ?? name}
    >
      {kind === 'ai' ? (
        busy ? (
          <AiWorking size={size * 0.62} />
        ) : (
          <AiMark size={size * 0.62} />
        )
      ) : kind === 'other_ai' && id ? (
        <Bot size={size * 0.66} />
      ) : kind === 'automation' ? (
        <Cog size={size * 0.62} />
      ) : photo ? (
        <img src={photo} alt="" draggable={false} />
      ) : (
        initialsOf(name, kind === 'other_ai')
      )}
      {children}
    </span>
  )
}
