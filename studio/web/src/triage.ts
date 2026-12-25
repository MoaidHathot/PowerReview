import { nameOf, type Comment, type FollowUp, type Run } from './api'
import { needed, type Attention } from './attention'
import { gravityOf, writerOf } from './speakers'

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
const gradeSections = ['', 'Notes', 'Low', 'Medium', 'High', 'Critical'].map(
  (title, rank) => [String(rank), title || 'Not graded'] as [string, string],
)
/** Sections that stay closed until someone asks for them. */
export const quietSections = ['aside', 'done', 'later', 'dismissed']

function triageKey(c: Comment, a?: Attention) {
  if (a && !needed(a)) return a.bucket
  if (c.stale && !c.atOrigin && c.kind !== 'thread') return 'earlier'
  if (c.kind === 'finding') return 'review'
  if (c.kind === 'draft') return !c.ai ? 'mine' : c.raw.thread_id ? 'settle' : 'review'
  return a?.waiting ? 'people' : 'settle'
}
function dayOf(at: string, now: number): [string, string] {
  const today = new Date(now).setHours(0, 0, 0, 0),
    day = new Date(at).setHours(0, 0, 0, 0),
    age = Math.round((today - day) / 86400000)
  return age <= 0
    ? ['0', 'Today']
    : age === 1
      ? ['1', 'Yesterday']
      : age < 7
        ? ['2', 'This week']
        : ['3', 'Earlier']
}

/** Put comments in the order they deserve attention, under headings that say why. */
export function arrangeComments(
  items: Comment[],
  sort: Sort,
  {
    attention,
    mode,
    position,
    now,
  }: {
    attention: Map<string, Attention>
    mode: 'triage' | 'report' | 'plain'
    position: (a: Comment, b: Comment) => number
    now: number
  },
): Section[] {
  const rank = (c: Comment) => gravityOf(c)?.rank ?? 0
  const newest = (a: Comment, b: Comment) => (b.when || '').localeCompare(a.when || '')
  const urgency = (c: Comment) => attention.get(c.id)?.weight ?? 0
  const sections = new Map<string, Section>()
  const place = (key: string, title: string, c: Comment) => {
    const section = sections.get(key)
    if (section) section.items.push(c)
    else sections.set(key, { key, title, items: [c] })
  }
  const aside: Comment[] = [],
    rest: Comment[] = []
  for (const c of items) (attention.get(c.id)?.bucket === 'aside' ? aside : rest).push(c)

  const compare =
    sort === 'newest'
      ? newest
      : sort === 'place' || (sort === 'relevance' && mode === 'plain')
        ? position
        : (a: Comment, b: Comment) => urgency(b) - urgency(a) || rank(b) - rank(a) || position(a, b)
  rest.sort(sort === 'severity' ? (a, b) => rank(b) - rank(a) || position(a, b) : compare)

  let order: string[] = []
  if (sort === 'relevance' && mode !== 'plain') {
    const table = new Map(mode === 'triage' ? triageSections : reportSections)
    order = [...table.keys()]
    for (const c of rest) {
      const key =
        mode === 'triage'
          ? triageKey(c, attention.get(c.id))
          : ['confirmed', 'dismissed'].includes(c.status)
            ? c.status
            : 'open'
      place(key, table.get(key)!, c)
    }
  } else if (sort === 'severity') {
    const table = new Map(gradeSections)
    order = [...table.keys()].reverse()
    for (const c of rest) place(String(rank(c)), table.get(String(rank(c)))!, c)
  } else if (sort === 'newest') {
    order = ['0', '1', '2', '3']
    for (const c of rest) place(...dayOf(c.when, now), c)
  } else if (sort === 'place') {
    for (const c of rest) place(c.file || '', c.file ? nameOf(c.file) : 'The whole pull request', c)
    order = [...sections.keys()]
  } else for (const c of rest) place('', '', c)

  const result = [...sections.values()].sort((a, b) => order.indexOf(a.key) - order.indexOf(b.key))
  aside.sort(position)
  return aside.length ? [...result, { key: 'aside', title: 'Set aside', items: aside }] : result
}
