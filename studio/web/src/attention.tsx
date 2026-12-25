import { useEffect, useState, type ReactNode } from 'react'
import { AlarmClock, Archive, Check, CircleAlert, Clock3, Eye, RotateCcw, SquareCheck } from './icons'
import { nameOf, pretty, type Comment, type ThreadJudgment, type View } from './api'
import type { AttentionMark } from './layout'
import type { LaterCheck } from './triage'

export const attentionFilter = 'Needs my attention'
export const buckets = {
  action: 'Action required',
  review: 'Needs review',
  waiting: 'Waiting on others',
  done: 'Done',
  later: 'Snoozed',
  issues: 'Assessment issues',
  aside: 'Set aside',
}
export type Bucket = keyof typeof buckets
export type Judgment = ThreadJudgment & { run: string }
export type Attention = {
  bucket: Bucket
  reason: string
  stamp: AttentionMark
  marked?: boolean
  until?: number
  proposal?: 'active' | 'fixed' | 'closed'
  like?: number
  /** Somebody is waiting for this reader's answer. */
  waiting?: boolean
  /** The section it sits in already says this. */
  plain?: boolean
  /** Order within a section. Higher comes first. */
  weight?: number
}
export const needed = (a?: Attention) => a?.bucket === 'action' || a?.bucket === 'review'
export const isDiagnostic = (result: ThreadJudgment) =>
  !!result.evidence_issue && !['low_confidence', 'missing'].includes(result.evidence_issue)
export function evidenceProblem(issue?: string) {
  if (!issue) return ''
  const explanations: Record<string, string> = {
    invalid_citation: 'A citation did not match evidence available to the reviewer.',
    invalid_locator: 'The cited file, side or lines do not match the saved source.',
    not_source: 'The reference does not contain usable source code for this check.',
    unrelated_source: 'The evidence does not verify this file on the reviewed side of the change.',
    missing: 'The reviewer did not provide supporting source evidence.',
    low_confidence: 'The reviewer was below the confidence threshold.',
    incomplete: 'The reassessment did not finish.',
    checkpoint_missing: 'No unique saved check was available to revalidate this assessment.',
    not_verified: 'The original evidence could not be verified.',
  }
  return explanations[issue] || 'The assessment could not be verified.'
}
export function judgmentLabel(row: ThreadJudgment) {
  if (isDiagnostic(row)) return 'Assessment issue'
  if (row.outcome === 'needs_human') return 'Needs human review'
  return pretty(row.outcome)
}
export function citationLabel(row: ThreadJudgment, id: string) {
  const cite = row.citations?.find((c) => c.id === id && c.lines) ?? row.citations?.find((c) => c.id === id)
  return cite?.file
    ? `${nameOf(cite.file)}${cite.lines ? `:${cite.lines}` : ''}`
    : id.length > 12
      ? 'Source evidence'
      : id
}

// A disposition only applies to the exchange, relevant code and assessment the
// reader actually saw. Azure status and unread acknowledgements stay independent.
export function classify(
  view: View,
  comments: Comment[],
  checks: Map<number, Judgment>,
  marks: Record<string, AttentionMark> | undefined,
  now: number,
  later: Map<string, LaterCheck> = new Map(),
) {
  const me = view.session.local_identity?.id?.toLowerCase()
  const mine = (id?: string) => !!me && id?.toLowerCase() === me
  const author = mine(view.session.pull_request.author?.id)
  const staged = new Set(
    comments.filter((c) => c.kind === 'draft' && c.raw.thread_id).map((c) => c.raw.thread_id),
  )
  function evaluate(c: Comment): Attention {
    const d = c.raw
    const judgment = c.kind === 'thread' ? checks.get(d.id) : undefined
    const current =
      judgment?.thread_version && judgment.thread_version === view.thread_versions?.[d.id]
        ? judgment
        : undefined
    const stamp = { version: view.attention_versions?.[c.id] ?? view.comparison, assessment: current?.run }
    const saved = marks?.[c.id]
    const item = (bucket: Bucket, reason: string, extra: Partial<Attention> = {}): Attention => ({
      bucket,
      reason,
      stamp,
      ...extra,
    })
    const plain = { plain: true }
    const changed =
      saved &&
      (saved.version !== stamp.version || (!!stamp.assessment && stamp.assessment !== saved.assessment))
    if (saved && !changed) {
      if (saved.until && saved.until > now)
        return {
          ...item(
            'later',
            `Until ${new Date(saved.until).toLocaleString([], { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' })}`,
          ),
          until: saved.until,
        }
      if (!saved.until) return { ...item('done', 'Reviewed by you'), marked: true }
    }
    if (c.kind === 'finding') return item('review', 'Still applies · no draft for this version yet')
    if (c.kind === 'draft') {
      if (c.stale) {
        const check = later.get(c.id)
        if (check) return item(...afterwards(check))
        return item(
          'review',
          d.thread_id ? 'Recheck the changed discussion' : 'Check the draft location',
          plain,
        )
      }
      const weight = !d.thread_id
        ? 0
        : d.operation_type === 'reply'
          ? 4
          : d.operation_type === 'comment_reaction'
            ? 1
            : d.to_thread_status === 'active'
              ? 5
              : 2
      if (c.status === 'pending') return item('action', 'Approved · ready to submit', { ...plain, weight })
      if (!c.ai) return item('action', 'Draft awaiting approval', plain)
      return item('action', d.thread_id ? 'Review proposed response' : 'Review AI draft', { ...plain, weight })
    }
    const messages = d.comments.filter((m: any) => !m.is_deleted)
    const last = messages.at(-1)
    const lastMine = mine(last?.author?.id)
    const participated = c.mine || messages.some((m: any) => mine(m.author?.id))
    const mention = last?.mentioned_ids?.some(mine)
    const open = ['active', 'pending'].includes(c.status)
    const represented = staged.has(d.id)
    if (!lastMine && (c.toMe || (c.unread && (participated || mention || author))))
      return item('review', mention ? 'New mention' : 'New reply for you', {
        waiting: true,
        weight: mention ? 3 : 2,
      })
    if (represented) return item('waiting', 'Response in drafts')
    if (current?.private && !current.evidence_issue && !['addressed', 'obsolete'].includes(current.outcome))
      return item('review', 'Review private evidence', { weight: 3 })
    if (current && !current.evidence_issue) {
      if (['still_applies', 'partially_addressed', 'regressed'].includes(current.outcome)) {
        if (!open) return item('action', 'Reopen recommended', { proposal: 'active', weight: 5 })
        if (current.action === 'reply') return item('action', 'Reply recommended', { weight: 4 })
        if (!lastMine) return item('review', 'Concern still open', { weight: 3 })
      }
      if (['addressed', 'obsolete'].includes(current.outcome)) {
        if (open && current.private) return item('review', 'Check status privately')
        if (open)
          return current.outcome === 'obsolete'
            ? item('action', 'Close recommended', { proposal: 'closed', weight: 2 })
            : item('action', 'Resolve recommended', { proposal: 'fixed', weight: 2 })
        if (
          current.action === 'like' &&
          !current.private &&
          current.target_comment &&
          last?.id === current.target_comment &&
          !lastMine &&
          !last.likes?.some((p: any) => mine(p.id))
        )
          return item('action', 'Like recommended', { like: current.target_comment, weight: 1 })
        return item(
          'done',
          current.outcome === 'addressed' ? 'Addressed · no action required' : 'Obsolete · no action required',
        )
      }
    }
    if (changed) return item('review', 'Changed since your review', { waiting: !lastMine, weight: 1 })
    if (saved?.until && saved.until <= now) return item('review', 'Reminder due', { weight: 6 })
    if (!lastMine && mention) return item('review', 'You were mentioned', { waiting: true, weight: 3 })
    if (current && isDiagnostic(current)) return item('issues', 'Assessment issue')
    if (current?.outcome === 'needs_human') return item('review', 'Your judgment needed', { weight: 3 })
    if (judgment && !current && participated)
      return item('review', 'Discussion changed since assessment', { waiting: !lastMine })
    if (!open) return item('done', 'Closed in Azure', plain)
    if (!lastMine && participated) return item('review', 'Check the response', { waiting: true, weight: 1 })
    if (author && !lastMine) return item('review', 'Feedback on your PR', { waiting: true, weight: 1 })
    return item('waiting', lastMine ? 'Waiting for a response' : 'With other reviewers', plain)
  }
  return new Map(comments.map((c) => [c.id, evaluate(c)]))
}

// A draft for an older version has done its job once the point is fixed, or once
// something newer says it. What is still open and said nowhere else stays.
function afterwards(check: LaterCheck): [Bucket, string] {
  const version = check.iteration ? `v${check.iteration}` : 'a later review'
  if (check.outcome === 'addressed') return ['aside', `Fixed in ${version}`]
  if (check.outcome === 'obsolete') return ['aside', `No longer relevant in ${version}`]
  if (check.draft) return ['aside', 'A newer draft says this']
  if (check.thread) return ['aside', `Already discussed in #${check.thread}`]
  if (check.current && check.finding && !check.finding.private && check.finding.state === 'confirmed')
    return ['aside', `Listed again for ${version}`]
  return [
    'review',
    {
      still_applies: `Still applies in ${version}`,
      partially_addressed: `Partly fixed in ${version}`,
      regressed: `Broken again in ${version}`,
    }[check.outcome] ?? `Couldn’t be settled in ${version}`,
  ]
}

export function useAttentionTime(marks?: Record<string, AttentionMark>) {
  const [now, tick] = useState(Date.now)
  useEffect(() => {
    const update = () => tick(Date.now())
    const next = Object.values(marks ?? {}).reduce(
      (value, m) => (m.until && m.until > now ? Math.min(value, m.until) : value),
      Infinity,
    )
    const alarm = Number.isFinite(next) ? window.setTimeout(update, Math.max(1, next - Date.now())) : undefined
    window.addEventListener('focus', update)
    return () => {
      clearTimeout(alarm)
      window.removeEventListener('focus', update)
    }
  }, [now, marks])
  return now
}

export function AttentionRow({
  value,
  save,
  propose,
  like,
}: {
  value: Attention
  save: (mark?: AttentionMark) => void
  propose: (status: string) => void
  like: (target: number) => void
}) {
  const Icon = {
    action: SquareCheck,
    review: Eye,
    waiting: Clock3,
    done: Check,
    later: AlarmClock,
    issues: CircleAlert,
    aside: Archive,
  }[value.bucket]
  return (
    <div className={'attention-row ' + value.bucket} onClick={(e) => e.stopPropagation()}>
      <span className="attention-reason">
        <Icon />
        {value.reason}
      </span>
      {value.proposal && (
        <button
          className="text-btn"
          title="Save a local status proposal for approval"
          onClick={() => propose(value.proposal!)}
        >
          Draft {value.proposal === 'active' ? 'reopen' : value.proposal === 'fixed' ? 'resolution' : 'closure'}
        </button>
      )}
      {value.like && (
        <button className="text-btn" title="Save a local like for approval" onClick={() => like(value.like!)}>
          Draft like
        </button>
      )}
      {(value.marked || value.until) && (
        <button className="small last" onClick={() => save()} title="Undo this local review or reminder">
          <RotateCcw />
          Restore
        </button>
      )}
    </div>
  )
}

/** Put a comment away until later today or tomorrow morning. */
export function Remind({
  stamp,
  save,
  children,
}: {
  stamp: AttentionMark
  save: (mark: AttentionMark) => void
  children: ReactNode
}) {
  return (
    <label className="remind-control" title="Remind me later">
      {children}
      <select
        aria-label="Remind me later"
        value=""
        onChange={(e) => {
          if (!e.target.value) return
          const date = new Date()
          if (e.target.value === 'hour') date.setTime(date.getTime() + 3600000)
          else {
            date.setDate(date.getDate() + 1)
            date.setHours(9, 0, 0, 0)
          }
          save({ ...stamp, until: date.getTime() })
        }}
      >
        <option value="" disabled>
          Remind me later
        </option>
        <option value="hour">In one hour</option>
        <option value="tomorrow">Tomorrow at 9 AM</option>
      </select>
    </label>
  )
}
