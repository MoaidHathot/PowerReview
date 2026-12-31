import { useRef, type ReactNode } from 'react'
import {
  CircleCheck,
  CircleDot,
  GitCommitVertical,
  GitMerge,
  GitPullRequestArrow,
  GitPullRequestClosed,
  GitPullRequestDraft,
  MessageSquare,
  Pencil,
  Reply,
  ThumbsUp,
  TriangleAlert,
  UserRoundMinus,
  UserRoundPlus,
  UserRoundCheck,
} from './icons'
import { ago, type Change, type Changes, type View } from './api'
import { Face } from './people'

export type Tone = 'need' | 'ok' | 'wait' | 'no' | 'people' | ''
export const firstName = (name?: string) => (name || 'Someone').replace(/^\[[^\]]*\]\\/, '').split(/[\s(]+/)[0]
const plural = (n: number, one: string, many = one + 's') => `${n} ${n === 1 ? one : many}`
const verdicts: Record<string, [string, Tone]> = {
  '10': ['approved', 'ok'],
  '5': ['approved with suggestions', 'ok'],
  '-5': ['is waiting for the author', 'wait'],
  '-10': ['rejected', 'no'],
}
const statuses: Record<string, [string, Tone]> = {
  Fixed: ['resolved', 'ok'],
  Closed: ['closed', 'ok'],
  WontFix: ['marked won’t fix', 'wait'],
  ByDesign: ['marked by design', 'wait'],
  Active: ['reopened', 'need'],
  Pending: ['set to pending', 'wait'],
}

/** One change in plain words. Azure doesn't report who changed a thread's
 * status, so that sentence never guesses a name. */
export function describe(c: Change): { text: string; tone: Tone; icon: any } {
  const who = c.mine ? 'You' : firstName(c.actor)
  switch (c.kind) {
    case 'pushed': {
      const n = Number(c.to) - Number(c.from)
      return {
        text: c.to
          ? n > 1
            ? `${n} new versions, now v${c.to}`
            : `v${c.to} was pushed`
          : 'New changes were pushed',
        tone: 'need',
        icon: GitCommitVertical,
      }
    }
    case 'thread':
      return { text: `${who} started a discussion`, tone: 'people', icon: MessageSquare }
    case 'reply':
      return { text: `${who} replied`, tone: c.to_me ? 'need' : 'people', icon: Reply }
    case 'edited':
      return { text: `${who} edited a comment`, tone: '', icon: Pencil }
    case 'liked':
      return { text: `${who} liked ${c.to_me ? 'your comment' : 'a comment'}`, tone: 'people', icon: ThumbsUp }
    case 'status': {
      const [text, tone] = statuses[c.to || ''] ?? ['changed', '']
      return { text: `${c.to_me ? 'Your discussion was' : 'A discussion was'} ${text}`, tone, icon: CircleDot }
    }
    case 'voted': {
      const [text, tone] = verdicts[c.to || ''] ?? ['changed their vote', '']
      return {
        text: `${who} ${c.mine ? text.replace('is waiting', 'are waiting') : text}`,
        tone,
        icon: CircleCheck,
      }
    }
    case 'vote_reset':
      return {
        text: c.mine ? 'Your vote was cleared' : `${who}’s vote was cleared`,
        tone: 'wait',
        icon: CircleDot,
      }
    case 'declined':
      return { text: `${who} declined to review`, tone: 'wait', icon: UserRoundMinus }
    case 'reviewer_added':
      return {
        text: `${c.to_me ? 'You were' : `${who} was`} added${c.to === 'required' ? ' as a required reviewer' : ''}`,
        tone: c.to_me ? 'need' : '',
        icon: UserRoundPlus,
      }
    case 'reviewer_removed':
      return { text: `${who} was removed`, tone: '', icon: UserRoundMinus }
    case 'required':
      return {
        text: `${c.to_me ? 'Your approval is' : `${who}’s approval is`} now required`,
        tone: 'wait',
        icon: UserRoundCheck,
      }
    case 'optional':
      return {
        text: `${c.to_me ? 'Your' : `${who}’s`} approval is optional now`,
        tone: '',
        icon: UserRoundCheck,
      }
    case 'published':
      return { text: 'Published, no longer a draft', tone: 'ok', icon: GitPullRequestArrow }
    case 'drafted':
      return { text: 'Returned to draft', tone: 'wait', icon: GitPullRequestDraft }
    case 'completed':
      return { text: 'Merged', tone: 'ok', icon: GitMerge }
    case 'abandoned':
      return { text: 'Abandoned', tone: 'no', icon: GitPullRequestClosed }
    case 'reactivated':
      return { text: 'Reactivated', tone: 'need', icon: GitPullRequestArrow }
    case 'conflicts':
      return { text: 'Merge conflicts appeared', tone: 'no', icon: TriangleAlert }
    case 'conflicts_resolved':
      return { text: 'Merge conflicts are resolved', tone: 'ok', icon: CircleCheck }
    case 'retitled':
      return { text: 'The title changed', tone: '', icon: Pencil }
    case 'described':
      return { text: 'The description changed', tone: '', icon: Pencil }
    case 'retargeted':
      return { text: `Now targets ${c.to}`, tone: 'wait', icon: GitCommitVertical }
    default:
      return { text: c.kind.replaceAll('_', ' '), tone: '', icon: CircleDot }
  }
}

export const unseen = (changes?: Changes) => changes?.items.filter((c) => !c.mine && c.seq > changes.seen) ?? []

export type Phrase = { text: string; tone: Tone; threads?: number[]; versions?: [number, number] }
const threadsOf = (rows: Change[]) => [...new Set(rows.flatMap((c) => c.thread ?? []))]
/** The few phrases worth a list row, most personal first. */
export function digest(changes?: Changes): Phrase[] {
  const rows = unseen(changes)
  const phrases: Phrase[] = []
  const of = (...kinds: string[]) => rows.filter((c) => kinds.includes(c.kind))
  const talk = of('reply', 'thread'),
    toMe = talk.filter((c) => c.to_me),
    others = talk.filter((c) => !c.to_me)
  if (toMe.length)
    phrases.push({
      text: `${plural(toMe.length, 'reply', 'replies')} to you`,
      tone: 'need',
      threads: threadsOf(toMe),
    })
  const pushes = of('pushed')
  if (pushes.length) {
    const from = pushes[0].from,
      to = pushes.at(-1)!.to
    phrases.push({
      text: from && to ? `v${from} → v${to}` : 'New push',
      tone: 'need',
      versions: Number(from) && Number(to) > Number(from) ? [Number(from), Number(to)] : undefined,
    })
  }
  for (const c of of('completed', 'abandoned', 'reactivated', 'published', 'drafted')
    .slice(-1)
    .concat(of('conflicts', 'conflicts_resolved').slice(-1))) {
    const { text, tone } = describe(c)
    phrases.push({ text, tone })
  }
  const votes = new Map(of('voted').map((c) => [c.actor_id || c.actor, c]))
  if (votes.size === 1) {
    const { text, tone } = describe([...votes.values()][0])
    phrases.push({ text, tone })
  } else if (votes.size) phrases.push({ text: `${votes.size} new votes`, tone: 'ok' })
  const cleared = of('vote_reset').length
  if (cleared) phrases.push({ text: `${plural(cleared, 'vote')} cleared`, tone: 'wait' })
  if (others.length)
    phrases.push({ text: plural(others.length, 'new comment'), tone: 'people', threads: threadsOf(others) })
  const states = [...new Map(of('status').map((c) => [c.thread, c])).values()],
    reopened = states.filter((c) => c.to === 'Active'),
    settled = states.filter((c) => c.to !== 'Active')
  if (settled.length)
    phrases.push({ text: `${settled.length} resolved`, tone: 'ok', threads: threadsOf(settled) })
  if (reopened.length)
    phrases.push({ text: `${reopened.length} reopened`, tone: 'need', threads: threadsOf(reopened) })
  const likes = of('liked')
  if (likes.length)
    phrases.push({ text: plural(likes.length, 'like'), tone: 'people', threads: threadsOf(likes) })
  if (!phrases.length && rows.length) {
    const last = rows.at(-1)!
    phrases.push({ text: describe(last).text, tone: '', threads: threadsOf([last]) })
  }
  return phrases
}

// A list entry needs the words, not the markup around them.
export const plain = (text: string) =>
  text
    .replace(/<!--[\s\S]*?-->/g, ' ')
    .replace(/@<[^>]+>/g, '@…')
    .replace(/<(style|script)[\s\S]*?<\/\1>/gi, ' ')
    .replace(/<\/?[a-z][^>]*>/gi, ' ')
    .replace(/!?\[([^\]]*)\]\([^)]*\)/g, '$1')
    .replace(/&nbsp;/g, ' ')
    .replace(/&lt;/g, '<')
    .replace(/&gt;/g, '>')
    .replace(/&amp;/g, '&')
    .replace(/(^|\s)(?:#{1,6}|>|[-*+])\s+/g, '$1')
    .replace(/[*_~`]{1,3}(?=\S)|(?<=\S)[*_~`]{1,3}/g, '')
    .replace(/\s+/g, ' ')
    .trim()
const sameDay = (at: string) => new Date(at).toDateString() === new Date().toDateString()
/** What happened while you were away, in one line. Each phrase takes you there,
 * and a phrase about several discussions walks through them. */
export function Since({
  changes,
  visit,
  compare,
  open,
  seen,
  trail,
}: {
  changes?: Changes
  visit: (thread: number) => void
  compare: (from: number, to: number) => void
  open: () => void
  seen: () => void
  /** A review that isn't finished, such as v18 → v20. */
  trail?: string
}) {
  const last = useRef<Record<string, number>>({})
  const phrases = digest(changes)
  if (!phrases.length && !trail) return null
  function follow(p: Phrase) {
    if (p.versions) return compare(...p.versions)
    if (!p.threads?.length) return open()
    const id = p.threads[(p.threads.indexOf(last.current[p.text]) + 1) % p.threads.length]
    last.current[p.text] = id
    visit(id)
  }
  return (
    <div className="since" role="status" aria-label="Changes since you looked">
      <span className="since-when">
        {!phrases.length
          ? `You haven’t finished ${trail}`
          : changes?.seen_at
            ? `Since ${new Date(changes.seen_at).toLocaleString(undefined, sameDay(changes.seen_at) ? { hour: '2-digit', minute: '2-digit' } : { weekday: 'short', month: 'short', day: 'numeric' })}`
            : 'Since you looked'}
      </span>
      {phrases.map((p) => (
        <button
          key={p.text}
          data-tone={p.tone}
          title={
            p.versions
              ? 'Show only what changed between these versions'
              : p.threads?.length
                ? 'Go to the next one'
                : 'Show in Activity'
          }
          onClick={() => follow(p)}
        >
          {p.text}
        </button>
      ))}
      <span className="grow" />
      <button className={trail ? 'catch-up-now' : undefined} onClick={open}>
        {trail ? 'Catch up' : 'All activity'}
      </button>
      {phrases.length > 0 && (
        <button onClick={seen} title="Clear these marks here and in your lists">
          Mark all seen
        </button>
      )}
    </div>
  )
}

const dayName = (at: string) => {
  const days = Math.round((new Date().setHours(0, 0, 0, 0) - new Date(at).setHours(0, 0, 0, 0)) / 86400000)
  return days <= 0
    ? 'Today'
    : days === 1
      ? 'Yesterday'
      : new Date(at).toLocaleDateString(undefined, { weekday: 'long', month: 'short', day: 'numeric' })
}
const shortDate = (at: string) =>
  new Date(at).toLocaleString(undefined, {
    weekday: 'short',
    month: 'short',
    day: 'numeric',
    hour: '2-digit',
    minute: '2-digit',
  })

export function ActivityFeed({
  view,
  open,
  versions,
  seen,
  children,
}: {
  children?: ReactNode
  view: View
  open: (thread: number, comment?: number) => void
  versions: (from: number, to: number) => void
  seen: () => void
}) {
  const changes = view.changes
  const rows = [...(changes?.items ?? [])].reverse()
  const fresh = unseen(changes).length
  const threads = new Map<number, any>(view.session.threads.items.map((t: any) => [t.id, t]))
  const excerpt = (c: Change) => {
    const thread = c.thread ? threads.get(c.thread) : undefined
    const comment =
      thread?.comments.find((m: any) => m.id === c.comment) ??
      (c.kind === 'status' ? thread?.comments[0] : undefined)
    return comment && !comment.is_deleted ? plain(String(comment.body)).slice(0, 180) : ''
  }
  let divided = !fresh
  const org = view.capabilities?.remote ? view.session.provider.organization : undefined,
    me = view.session.local_identity?.id
  const days = new Map<string, Change[]>()
  for (const c of rows) days.set(dayName(c.at), [...(days.get(dayName(c.at)) ?? []), c])
  return (
    <div className="scroll activity-feed">
      {children}
      <header>
        <p>
          {fresh
            ? `${plural(fresh, 'change')} since you looked${changes?.seen_at ? ` on ${shortDate(changes.seen_at)}` : ''}.`
            : changes?.seen_at
              ? `Nothing new since ${shortDate(changes.seen_at)}.`
              : 'Studio starts recording changes from this visit.'}
        </p>
        {fresh > 0 && (
          <button className="text-btn" onClick={seen}>
            Mark all seen
          </button>
        )}
      </header>
      {[...days].map(([day, list]) => (
        <section key={day} aria-label={day}>
          <h4>{day}</h4>
          <ol>
            {list.map((c) => {
              const { text, tone, icon: Icon } = describe(c)
              const isNew = !c.mine && c.seq > (changes?.seen ?? 0)
              const line = !divided && c.seq <= (changes?.seen ?? 0)
              divided ||= line
              const target = c.thread
                ? () => open(c.thread!, c.comment)
                : c.kind === 'pushed' && Number(c.from) && Number(c.to) > Number(c.from)
                  ? () => versions(Number(c.from), Number(c.to))
                  : undefined
              const quote = excerpt(c)
              const who = c.mine ? 'You' : c.actor
              const body = (
                <>
                  {who ? (
                    <Face name={who} id={c.mine ? me : c.actor_id} org={org} size={28}>
                      <i className="stamp">
                        <Icon />
                      </i>
                    </Face>
                  ) : (
                    <i className="mark-only">
                      <Icon />
                    </i>
                  )}
                  <span className="grow">
                    <b>{text}</b>
                    {quote && <q>{quote}</q>}
                  </span>
                  <time title={new Date(c.at).toLocaleString()}>{ago(c.at)}</time>
                </>
              )
              return (
                <li key={c.seq} data-tone={tone} className={isNew ? 'new' : ''}>
                  {line && (
                    <div className="seen-line">
                      <span>You looked here</span>
                    </div>
                  )}
                  {target ? <button onClick={target}>{body}</button> : <div>{body}</div>}
                </li>
              )
            })}
          </ol>
        </section>
      ))}
      {!rows.length && (
        <p className="hint">
          New versions, replies, likes, votes, resolved threads and status changes will be listed here, whoever
          made them.
        </p>
      )}
    </div>
  )
}
