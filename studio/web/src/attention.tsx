import { useEffect, useState } from 'react'
import { AlarmClock, Check, CircleAlert, Clock3, Eye, RotateCcw, SquareCheck } from 'lucide-react'
import { nameOf, pretty, type Comment, type ThreadJudgment, type View } from './api'
import type { AttentionMark } from './layout'

export const attentionFilter = 'Needs my attention'
export const buckets = {
  action: 'Action required',
  review: 'Needs review',
  waiting: 'Waiting on others',
  done: 'Done',
  later: 'Snoozed',
  issues: 'Assessment issues',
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
    const item = (bucket: Bucket, reason: string, proposal?: Attention['proposal']): Attention => ({
      bucket,
      reason,
      stamp,
      proposal,
    })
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
    if (c.kind === 'draft') {
      if (c.stale)
        return item('review', d.thread_id ? 'Recheck the changed discussion' : 'Check the draft location')
      if (c.status === 'pending') return item('action', 'Approved · ready to submit')
      if (c.ai) return item('action', d.thread_id ? 'Review proposed response' : 'Review AI draft')
      return item('action', 'Draft awaiting approval')
    }
    const messages = d.comments.filter((m: any) => !m.is_deleted)
    const last = messages.at(-1)
    const lastMine = mine(last?.author?.id)
    const participated = c.mine || messages.some((m: any) => mine(m.author?.id))
    const mention = last?.mentioned_ids?.some(mine)
    const open = ['active', 'pending'].includes(c.status)
    const represented = staged.has(d.id)
    if (!lastMine && (c.toMe || (c.unread && (participated || mention || author))))
      return item('review', mention ? 'New mention' : 'New reply for you')
    if (represented) return item('waiting', 'Response in drafts')
    if (current?.private && !current.evidence_issue && !['addressed', 'obsolete'].includes(current.outcome))
      return item('review', 'Review private evidence')
    if (current && !current.evidence_issue) {
      if (['still_applies', 'partially_addressed', 'regressed'].includes(current.outcome)) {
        if (!open) return item('action', 'Reopen recommended', 'active')
        if (current.action === 'reply') return item('action', 'Reply recommended')
        if (!lastMine) return item('review', 'Concern still open')
      }
      if (['addressed', 'obsolete'].includes(current.outcome)) {
        if (open && current.private) return item('review', 'Check status privately')
        if (open)
          return current.outcome === 'obsolete'
            ? item('action', 'Close recommended', 'closed')
            : item('action', 'Resolve recommended', 'fixed')
        if (
          current.action === 'like' &&
          !current.private &&
          current.target_comment &&
          last?.id === current.target_comment &&
          !lastMine &&
          !last.likes?.some((p: any) => mine(p.id))
        )
          return { ...item('action', 'Like recommended'), like: current.target_comment }
        return item(
          'done',
          current.outcome === 'addressed' ? 'Addressed · no action required' : 'Obsolete · no action required',
        )
      }
    }
    if (changed) return item('review', 'Changed since your review')
    if (saved?.until && saved.until <= now) return item('review', 'Reminder due')
    if (!lastMine && mention) return item('review', 'You were mentioned')
    if (current && isDiagnostic(current)) return item('issues', 'Assessment issue')
    if (current?.outcome === 'needs_human') return item('review', 'Your judgment needed')
    if (judgment && !current && participated) return item('review', 'Discussion changed since assessment')
    if (!open) return item('done', 'Closed in Azure')
    if (!lastMine && participated) return item('review', 'Check the response')
    if (author && !lastMine) return item('review', 'Feedback on your PR')
    return item('waiting', lastMine ? 'Waiting for a response' : 'With other reviewers')
  }
  return new Map(comments.map((c) => [c.id, evaluate(c)]))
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
  }[value.bucket]
  const active = needed(value)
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
      <span className="grow" />
      {value.marked || value.until ? (
        <button className="small" onClick={() => save()} title="Undo this local review or reminder">
          <RotateCcw />
          Restore
        </button>
      ) : (
        active && (
          <>
            <button
              className="small"
              title="Mark reviewed · Hide until the discussion, relevant code or assessment changes"
              onClick={() => save(value.stamp)}
            >
              <Check />
              Mark reviewed
            </button>
            <label className="remind-control" title="Remind me later">
              <AlarmClock />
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
                  save({ ...value.stamp, until: date.getTime() })
                }}
              >
                <option value="" disabled>
                  Remind me later
                </option>
                <option value="hour">In one hour</option>
                <option value="tomorrow">Tomorrow at 9 AM</option>
              </select>
            </label>
          </>
        )
      )}
    </div>
  )
}
