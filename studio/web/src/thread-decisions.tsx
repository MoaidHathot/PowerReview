import { useState } from 'react'
import { Check, MessageSquare, Trash2 } from 'lucide-react'
import { pretty, type Comment } from './api'
import { Markdown } from './markdown'
import type { CardActions } from './discussions'
import { citationLabel, evidenceProblem, isDiagnostic, judgmentLabel } from './attention'

export function ThreadDecisions({
  report,
  fileThreads,
  comments,
  actions,
  open,
  evidence,
}: {
  report: any
  fileThreads?: Set<number>
  comments: Comment[]
  actions: CardActions
  open: (c: Comment) => void
  evidence: (key: string) => void
}) {
  const [all, showAll] = useState(false)
  const rows: any[] = (report?.thread_reviews ?? []).filter(
    (r: any) => !fileThreads || fileThreads.has(r.thread_id),
  )
  if (!rows.length) return null
  const sameCode = report.version === actions.view.comparison
  const decisions = rows.filter(
    (r) =>
      sameCode &&
      !!r.thread_version &&
      r.thread_version === actions.view.thread_versions?.[r.thread_id] &&
      !isDiagnostic(r) &&
      (r.action !== 'none' ||
        ['regressed', 'still_applies', 'partially_addressed', 'needs_human'].includes(r.outcome)),
  )
  const shown = all ? rows : decisions
  return (
    <section className="thread-decisions">
      <div className="heading">
        <b>My discussions · {rows.length}</b>
        {decisions.length !== rows.length && (
          <button className="text-btn" onClick={() => showAll(!all)}>
            {all ? 'Show recommendations' : 'Show all'}
          </button>
        )}
      </div>
      {!shown.length && (
        <small>No current recommendations. Show all to inspect earlier checks and assessment issues.</small>
      )}
      {shown.map((r) => {
        const current =
          sameCode && !!r.thread_version && r.thread_version === actions.view.thread_versions?.[r.thread_id]
        const thread = comments.find((c) => c.id === `thread:${r.thread_id}`)
        const mismatch =
          ['fixed', 'closed', 'wontfix', 'bydesign'].includes(r.thread_state.toLowerCase()) &&
          ['still_applies', 'regressed', 'partially_addressed'].includes(r.outcome)
        return (
          <article className="comment thread-verdict" key={r.thread_id}>
            <div className="byline">
              <span className={mismatch ? 'badge coral' : 'badge violet'}>{judgmentLabel(r)}</span>
              <span>
                {r.thread_state}
                {r.original_iteration ? ` · v${r.original_iteration}` : ''}
              </span>
            </div>
            {mismatch && current && <b className="red">Closed in Azure · concern remains</b>}
            {r.evidence_issue && <p className="assessment-diagnostic">{evidenceProblem(r.evidence_issue)}</p>}
            {r.revalidated && <small>Rechecked against the saved snapshot</small>}
            <blockquote>{r.subject}</blockquote>
            <p>
              {r.evidence_issue && 'Unverified assessment: '}
              {r.reason}
            </p>
            <small>
              {r.private ? 'Private · ' : ''}
              {Math.round(r.confidence * 100)}% confidence · {r.evidence.length}{' '}
              {r.evidence.length === 1 ? 'citation' : 'citations'}
              {!current && (sameCode ? ' · Discussion changed' : ' · Older comparison')}
            </small>
            {thread && (
              <button className="text-btn" onClick={() => open(thread)}>
                <MessageSquare />
                View thread #{r.thread_id}
              </button>
            )}
            {r.evidence.length > 0 && (
              <div className="byline">
                Evidence{' '}
                {r.evidence.map((id: string, i: number) => (
                  <button className="text-btn" key={id} title={id} onClick={() => evidence(id)}>
                    {r.citations?.length ? citationLabel(r, id) : id.length > 12 ? `Source ${i + 1}` : id}
                  </button>
                ))}
              </div>
            )}
            {report.drafts.map((draft: any, i: number) => {
              if (!draft.thread_action || draft.reply_to !== `thread:${r.thread_id}`) return null
              const id = report.receipt?.draft_ids[i],
                op = actions.view.session.draft_operations[id]
              const approved = op?.status === 'pending'
              return (
                <div key={i} className="proposal">
                  <b>Suggested: {pretty(draft.thread_action)}</b>
                  {draft.thread_action === 'reply' && <Markdown source={op?.body ?? draft.body} discussion />}
                  {op && op.status !== 'submitted' && !op.outdated && current ? (
                    <div className="byline">
                      <button
                        className="small green"
                        onClick={() => actions.write(approved ? 'unapprove' : 'approve', { id })}
                      >
                        <Check />
                        {approved ? 'Unapprove' : 'Approve'} {draft.thread_action}
                      </button>
                      {draft.thread_action === 'reply' && (
                        <button className="small" onClick={() => actions.openDraft(id)}>
                          View draft
                        </button>
                      )}
                      {!approved && (
                        <button className="small danger" onClick={() => actions.write('delete', { id })}>
                          <Trash2 />
                          Discard
                        </button>
                      )}
                    </div>
                  ) : (
                    <small>
                      {!id
                        ? 'Advice only'
                        : !op
                          ? 'Discarded'
                          : op.status === 'submitted'
                            ? 'Submitted'
                            : sameCode
                              ? 'Discussion changed'
                              : 'Earlier comparison'}
                    </small>
                  )}
                </div>
              )
            })}
          </article>
        )
      })}
    </section>
  )
}
