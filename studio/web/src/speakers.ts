import type { Comment } from './api'
import { identify, type AuthorKind } from './annotations'

/** Somebody who speaks in a review: you, a person, an AI agent or automation. */
export type Speaker = { key: string; kind: AuthorKind; name: string; id?: string }

export const agentName = (name?: string) =>
  (name || 'AI reviewer').replace(/^PowerReviewer\/default$/i, 'PowerReviewer')
// Agents can sign what they write with a hidden marker. It survives publication,
// so a comment posted under a person's account still says which agent wrote it.
const signature = /^\s*<!--\s*powerreview-agent:\s*([^<>\n]{1,60}?)\s*-->/i

const agent = (name: string): Speaker => ({
  key: `agent:${name.toLowerCase()}`,
  kind: /^PowerReviewer\b/i.test(name) ? 'reviewer' : 'external_ai',
  name,
})
/** The voice behind a local draft. */
export function writerOf(draft: any, me?: string): Speaker {
  return draft.author === 'ai'
    ? agent(agentName(draft.author_name))
    : { key: 'you', kind: 'you', name: draft.author_name || 'You', id: me }
}
/** The voice behind a message on Azure. `draft` is the local draft it came from, if it did. */
export function speakerOf(message: any, me?: string, draft?: any): Speaker {
  if (draft?.author === 'ai') return writerOf(draft)
  const signed = signature.exec(message?.body || '')
  if (signed) return agent(agentName(signed[1]))
  const kind = identify(message, me),
    name = message?.author?.name || 'Deleted',
    id = message?.author?.id
  return {
    key:
      kind === 'you'
        ? 'you'
        : `${kind === 'external_ai' ? 'agent' : kind === 'automation' || kind === 'system' ? 'bot' : 'person'}:${(id || name).toLowerCase()}`,
    kind,
    name,
    id,
  }
}

export type Gravity = { label: string; rank: number; tone: 'no' | 'wait' | '' }
const gravities: Record<string, Gravity> = {}
for (const [rank, tone, words] of [
  [5, 'no', 'critical blocker blocking'],
  [4, 'no', 'high major bug'],
  [3, 'wait', 'medium issue security important'],
  [2, '', 'low minor suggestion'],
  [1, '', 'nit nitpick question note praise info'],
] as const)
  for (const word of words.split(' '))
    gravities[word] = { label: word[0].toUpperCase() + word.slice(1), rank, tone }

// "suggestion (tests):", "**bug:**" and "[High]" are how reviewers and agents
// usually grade a comment that carries no structured severity.
const graded = /^\s*(?:<!--[^>]*-->\s*)?[*_`>\s]*(?:\[(\w+)\]|(\w+)[*_`]*(?:\s*\([^)\n]{1,40}\))?[*_`]*\s*:)/
export function gravityOf(c: Comment): Gravity | undefined {
  const named: string | undefined =
    c.kind === 'finding' ? c.raw.concern?.severity : (c.severity ?? c.raw.finding?.severity)
  if (named) return gravities[named.toLowerCase()]
  const match = graded.exec(c.body || '')
  return match ? gravities[(match[1] || match[2]).toLowerCase()] : undefined
}
