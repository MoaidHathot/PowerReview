import type { Comment, FollowUp, Run } from './api'
import { needed, type Attention } from './attention'
import { gravityOf, writerOf } from './speakers'

/** What is prepared for a discussion is read in it, never as a comment of its own. */
export function gather(comments: Comment[]): Comment[] {
  const threads = new Set(comments.flatMap((c) => (c.kind === 'thread' ? [c.raw.id] : []))),
    responses = new Map<number, Comment[]>()
  const alone = comments.filter((c) => {
    const thread = c.kind === 'draft' && c.raw.thread_id
    if (!thread || !threads.has(thread)) return true
    responses.set(thread, [...(responses.get(thread) ?? []), c])
    return false
  })
  const age = (c: Comment) => c.raw.created_at ?? c.when ?? ''
  return alone.map((c) => {
    const found = c.kind === 'thread' && responses.get(c.raw.id)
    return found ? { ...c, responses: found.sort((a, b) => age(a).localeCompare(age(b))) } : c
  })
}
/** A comment and everything that is prepared for it. */
export const whole = (c: Comment) => (c.responses ? [c, ...c.responses] : [c])
/** Approved, and waiting to be submitted. */
export const isReady = (c: Comment) => whole(c).some((x) => x.kind === 'draft' && x.status === 'pending')

/** Where a discussion stands together with what is prepared for it. */
export function together(c: Comment, attention: Map<string, Attention>): Attention {
  const own = attention.get(c.id)!,
    asks = c.responses!.map((r) => ({ r, a: attention.get(r.id)! })).filter(({ a }) => needed(a))
  if (needed(own) || !asks.length) return own
  const open = asks.filter(({ r }) => r.status !== 'pending'),
    [{ r, a }] = (open.length ? open : asks).sort((a, b) => (b.a.weight ?? 0) - (a.a.weight ?? 0))
  return { ...a, stamp: own.stamp, plain: a.plain || !r.ai }
}

/** What a later review made of a draft written before it. */
export type LaterCheck = FollowUp & { run: string; iteration?: string; current: boolean }

// Runs come newest first. The newest one that looked at a draft again speaks for it.
export function laterChecks(runs: Run[], comparison: string) {
  const checks = new Map<string, LaterCheck>()
  for (const run of runs)
    for (const f of run.follow_ups ?? [])
      for (const draft of f.drafts)
        if (!checks.has(draft))
          checks.set(draft, {
            ...f,
            run: run.id,
            iteration: run.iteration,
            current: run.version === comparison,
          })
  return checks
}

/** Points the latest review confirmed again without writing a draft for them. Until
 * someone does, they exist only in drafts for an older version. */
export function unwritten(checks: Map<string, LaterCheck>, runs: Run[]): Comment[] {
  const found = new Map<string, Comment>()
  for (const check of checks.values()) {
    const f = check.finding
    if (!check.current || !f || f.private || f.state !== 'confirmed' || check.draft || check.thread) continue
    const id = `${check.run}:${f.id}`,
      known = found.get(id)
    if (known) {
      known.earlier!.push(...check.drafts)
      continue
    }
    const run = runs.find((r) => r.id === check.run)!,
      writer = writerOf({ author: 'ai', author_name: run.reviewer })
    found.set(id, {
      id,
      kind: 'finding',
      run: run.id,
      finding: f.id,
      title: f.concern.title,
      author: writer.name,
      authorKind: writer.kind,
      voices: [writer],
      raw: f,
      ai: true,
      roles: run.origins[f.id]?.roles,
      profile: run.profile,
      body: findingText(f),
      status: f.state,
      when: run.started,
      file: f.concern.location.resource,
      start: f.concern.location.start,
      end: f.concern.location.end,
      side: f.concern.location.aspect || 'right',
      earlier: [...check.drafts],
    })
  }
  return [...found.values()]
}
export const findingText = (f: any) =>
  `${f.concern.condition} ${f.concern.claim} ${f.concern.impact}\n\n${f.concern.recommendation}`

export type Sort = 'relevance' | 'severity' | 'place' | 'newest'
export const sorts: Record<Sort, string> = {
  relevance: 'Most relevant',
  severity: 'Severity',
  place: 'Place in the code',
  newest: 'Newest',
}

/** Why the drafts that were set aside no longer need anyone, most common first. */
export function asideSummary(items: Comment[], attention: Map<string, Attention>) {
  const reasons: [RegExp, string][] = [
    [/^Fixed/, 'fixed since'],
    [/^No longer/, 'no longer relevant'],
    [/^Listed again/, 'listed again above'],
    [/^Already/, 'already discussed'],
    [/^A newer/, 'said by a newer draft'],
  ]
  return reasons
    .map(
      ([test, text]) =>
        [items.filter((c) => test.test(attention.get(c.id)?.reason ?? '')).length, text] as const,
    )
    .filter(([n]) => n)
    .sort((a, b) => b[0] - a[0])
    .map(([n, text]) => `${n} ${text}`)
    .join(', ')
}

export type Section = { key: string; title: string; items: Comment[] }
const triageSections: [string, string][] = [
  ['ready', 'Approved, ready to submit'],
  ['people', 'People waiting for you'],
  ['review', 'AI comments to decide on'],
  ['settle', 'Discussions to settle'],
  ['mine', 'Your drafts'],
  ['earlier', 'From earlier versions'],
  ['issues', 'Checks that need another look'],
  ['waiting', 'Waiting on others'],
  ['done', 'Done'],
  ['later', 'Snoozed'],
]
const reportSections: [string, string][] = [
  ['confirmed', 'Confirmed'],
  ['open', 'Leads and questions'],
  ['dismissed', 'Ruled out'],
]
const gradeSections = ['Not graded', 'Notes', 'Low', 'Medium', 'High', 'Critical'].map(
  (title, rank) => [`grade:${rank}`, title] as [string, string],
)
const daySections: [string, string][] = [
  ['day:0', 'Today'],
  ['day:1', 'Yesterday'],
  ['day:2', 'This week'],
  ['day:3', 'Earlier'],
]
/** Sections that stay closed until someone asks for them. */
export const quietSections = ['aside', 'later', 'dismissed']
/** Whether a section means the same in every review, so that folding it can be remembered. */
export const lasting = (key: string) => !key.startsWith('file:')

function triageKey(c: Comment, a?: Attention) {
  if (isReady(c)) return 'ready'
  if (a && !needed(a)) return a.bucket
  if (c.stale && !c.atOrigin && c.kind !== 'thread') return 'earlier'
  if (c.kind === 'finding') return 'review'
  if (c.kind === 'draft') return !c.ai ? 'mine' : c.raw.thread_id ? 'settle' : 'review'
  if (a?.waiting) return 'people'
  return c.responses?.length && c.responses.every((r) => !r.ai) ? 'mine' : 'settle'
}
const latest = (c: Comment) =>
  whole(c)
    .map((x) => x.when || '')
    .sort()
    .at(-1)!
function dayOf(at: string, now: number) {
  const today = new Date(now).setHours(0, 0, 0, 0),
    day = new Date(at).setHours(0, 0, 0, 0),
    age = Math.round((today - day) / 86400000)
  return `day:${age <= 0 ? 0 : age === 1 ? 1 : age < 7 ? 2 : 3}`
}

/** Put comments in the order they deserve attention, under headings that say why. */
export function arrangeComments(
  items: Comment[],
  sort: Sort,
  {
    attention,
    mode,
    position,
    fileName,
    now,
  }: {
    attention: Map<string, Attention>
    mode: 'triage' | 'report' | 'plain'
    position: (a: Comment, b: Comment) => number
    fileName: (path: string) => string
    now: number
  },
): Section[] {
  const rank = (c: Comment) => gravityOf(c)?.rank ?? 0
  const urgency = (c: Comment) => attention.get(c.id)?.weight ?? 0
  const grave = (a: Comment, b: Comment) => rank(b) - rank(a) || position(a, b)
  const aside: Comment[] = [],
    rest: Comment[] = []
  for (const c of items) (attention.get(c.id)?.bucket === 'aside' ? aside : rest).push(c)
  aside.sort(position)
  rest.sort(
    {
      relevance:
        mode === 'plain' ? position : (a: Comment, b: Comment) => urgency(b) - urgency(a) || grave(a, b),
      severity: grave,
      place: position,
      newest: (a: Comment, b: Comment) => latest(b).localeCompare(latest(a)),
    }[sort],
  )

  // What goes out next comes first, however the rest is sorted.
  const ready = mode === 'report' ? [] : rest.filter(isReady)
  const inFiles = (c: Comment): string => `file:${c.file || ''}`
  const [keyOf, titles]: [(c: Comment) => string, [string, string][]] =
    sort === 'severity'
      ? [(c) => `grade:${rank(c)}`, [...gradeSections].reverse()]
      : sort === 'newest'
        ? [(c) => dayOf(latest(c), now), daySections]
        : sort === 'place'
          ? [inFiles, rest.map((c) => [inFiles(c), c.file ? fileName(c.file) : 'The whole pull request'])]
          : mode === 'triage'
            ? [(c) => triageKey(c, attention.get(c.id)), triageSections]
            : mode === 'report'
              ? [(c) => (['confirmed', 'dismissed'].includes(c.status) ? c.status : 'open'), reportSections]
              : [() => '', [['', '']]]
  const groups = new Map<string, Comment[]>()
  for (const c of rest) {
    if (ready.includes(c)) continue
    const key = keyOf(c),
      group = groups.get(key)
    if (group) group.push(c)
    else groups.set(key, [c])
  }
  const sections: Section[] = [...new Map(titles)].flatMap(([key, title]) => {
    const found = groups.get(key)
    return found ? [{ key, title: title || (ready.length ? 'Everything else' : ''), items: found }] : []
  })
  if (ready.length) sections.unshift({ key: 'ready', title: 'Approved, ready to submit', items: ready })
  return aside.length ? [...sections, { key: 'aside', title: 'Set aside', items: aside }] : sections
}
