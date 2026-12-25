import { useState } from 'react'
import { ChevronRight, Sparkles } from './icons'
import { active, pretty, subjectKey, type Job, type Row, type View } from './api'
import { VoteGlyph } from './glyphs'
import { Face } from './people'
import { Elapsed, jobTitle, when } from './progress'
import { Modal } from './ui'

// Inbox discovery can lag a newly pushed commit. A report's observed version
// is useful even when discovery hasn't confirmed the latest iteration yet.
export function reportLabel(row: Row, job: Job) {
  const p = job.progress
  const version = p?.iteration ? `v${p.iteration}` : ''
  if (
    (p?.source && row.source && p.source !== row.source) ||
    (version && row.iteration && Number(p?.iteration) !== row.iteration)
  )
    return `Earlier AI · ${version || 'report'}`
  if (!job.has_report) return `${pretty(job.state)} ${version}`
  const label = job.incomplete ? 'Partial' : !p?.reviewed ? 'Report' : p.excluded ? 'Scoped' : 'Reviewed'
  return `AI ${label.toLowerCase()} ${version}`
}

function parts(job: Job) {
  const p = job.progress
  if (!job.has_report) return pretty(job.state)
  if (!p?.total) return 'No recorded part coverage'
  return `${p.reviewed}/${p.total} parts checked${p.excluded ? ` · ${p.excluded} excluded` : ''}${job.incomplete ? ' · Partial' : ''}`
}

/** Where the AI stands on this version, in the same shape as the approvals: a
 * face, a stamp and two lines. Work in progress opens its progress, new results
 * open the report, everything else explains what was covered. */
export function AiStatus({
  view,
  jobs,
  job,
  newer,
  openRun,
  progress,
  checking,
}: {
  view: View
  jobs: Job[]
  /** The review to talk about: running first, then the one being read or the latest. */
  job?: Job
  newer?: number
  openRun: (run: string) => void
  progress: (id: string) => void
  /** Nobody knows yet what was reviewed. */
  checking: boolean
}) {
  const [open, setOpen] = useState(false)
  const s = view.session,
    version = s.iteration.id,
    label = version ? `v${version}` : 'Document'
  const key = subjectKey(s.pull_request.url)
  const all = jobs.filter((j) => subjectKey(j.assignment.address) === key)
  const current = all.filter(
    (j) => j.progress?.comparison === (view.document ? s.iteration.source_commit : view.comparison),
  )
  const full = current.find(
    (j) => j.has_report && !j.incomplete && !!j.progress?.reviewed && !j.progress.excluded,
  )
  const running = current.find(active),
    recorded = current.find((j) => j.has_report)
  const assessments: any[] = (s.assessments || []).filter((a: any) => a.result.comparison === view.comparison)
  const latest = all.find((j) => j.has_report)
  const personal = s.files.filter((f: any) => s.review.reviewed_files.includes(f.path)).length
  const agents = Object.entries<Record<string, any>>(s.review.agent_checkpoints ?? {})
    .map(([name, points]) => ({
      name,
      count: s.files.filter((f: any) => {
        const point = points[f.path]
        return point && point.commit === s.iteration.source_commit && (!version || point.iteration === version)
      }).length,
    }))
    .filter((a) => a.count)
  const state = full
    ? running
      ? 'AI reviewed · Re-review running'
      : recorded?.incomplete
        ? 'AI reviewed · Latest run partial'
        : 'AI reviewed'
    : running
      ? 'AI reviewing'
      : recorded
        ? recorded.incomplete
          ? 'Partial AI review'
          : recorded.progress?.excluded
            ? 'Scoped AI review'
            : 'AI report'
        : assessments.length
          ? 'Assessment recorded'
          : agents.length
            ? 'Agent progress'
            : personal && personal === s.files.length
              ? 'Marked reviewed by you'
              : personal
                ? 'Your review in progress'
                : current.length
                  ? 'AI review unfinished'
                  : latest?.progress?.iteration
                    ? `Last AI · v${latest.progress.iteration}`
                    : 'No review recorded'
  const votes = (s.pull_request.reviewers || []).filter((r: any) => r.vote).length
  const threads = s.threads.items.filter(
    (t: any) => !t.is_deleted && t.tracking?.original_iteration === version,
  ).length

  const p = job?.progress,
    working = !!job && active(job),
    failed = !!job && !working && !!job.error && !job.has_report,
    seen = p?.iteration ? `v${p.iteration} · ` : ''
  const sources = job?.warnings?.length
    ? ` · ${job.warnings.length} source ${job.warnings.length === 1 ? 'issue' : 'issues'}`
    : ''
  const news = working || failed || !!job?.ready
  const tone = working || job?.ready ? 'ai' : failed ? 'no' : recorded?.incomplete && !full ? 'wait' : ''
  const vote = failed ? -10 : full && !working ? 10 : recorded?.incomplete && !working ? -5 : 0
  const title = working
    ? job!.state === 'queued'
      ? 'AI review queued'
      : `${jobTitle(job!)}${p?.planned ? ` ${p.completed} of ${p.planned}` : ''}`
    : job?.ready
      ? job.incomplete
        ? 'Partial AI results are in'
        : 'New AI results'
      : failed
        ? jobTitle(job!)
        : full || running || recorded
          ? state
          : current.length
            ? 'AI review unfinished'
            : latest?.progress?.iteration
              ? `Last AI · v${latest.progress.iteration}`
              : checking
                ? 'Checking AI reviews…'
                : 'No AI review yet'
  const detail = working ? (
    <>
      <Elapsed job={job!} short />
      {!!p?.active.length && ` · ${p.active.length} working now`}
      {!!p?.restored && ` · ${p.restored} restored`}
      {sources}
    </>
  ) : job?.ready ? (
    `${seen}finished ${when(job.ended || job.created)}`
  ) : failed ? (
    job!.error
  ) : recorded ? (
    `${label} · ${when(recorded.ended || recorded.started || recorded.created)}`
  ) : (
    `${label}${newer ? `, v${newer} is waiting` : ''}`
  )
  function follow() {
    if (!news) return setOpen(true)
    if (job!.ready && job!.run && !working) openRun(job!.run)
    else progress(job!.id)
  }
  return (
    <>
      <button
        className={'ai-status' + (news ? ' job-summary ' + (job!.incomplete ? 'partial' : job!.state) : '')}
        data-tone={tone}
        data-known={!!full || !!recorded || news}
        onClick={follow}
        aria-label={news ? 'Review progress' : 'Review coverage'}
        title={
          news
            ? `${job!.error || title}\nStarted ${new Date(job!.started || job!.created).toLocaleString()}${job!.ended ? ` · Finished ${new Date(job!.ended).toLocaleString()}` : ''}`
            : 'What was reviewed in this version, and by whom'
        }
      >
        <Face kind="ai" name="PowerReviewer" size={26} busy={working}>
          {!!vote && (
            <i className="stamp" data-verdict={vote}>
              <VoteGlyph vote={vote} />
            </i>
          )}
        </Face>
        <span className="signoff-text">
          <b>{title}</b>
          <small>{detail}</small>
        </span>
        {working && (
          <progress
            aria-label="Completed investigations"
            max={p?.planned || 1}
            value={p?.planned ? p.completed : job!.state === 'queued' ? 0 : undefined}
          />
        )}
      </button>
      {open && (
        <Modal title={`Review coverage · ${label}`} close={() => setOpen(false)}>
          <div className="coverage-body scroll">
            <div className="coverage-intro">
              <div>
                <b>{state}</b>
                <small>
                  {newer
                    ? `v${newer} is available. Load it to check the new comparison.`
                    : version
                      ? `Loaded PR comparison · base → ${label}`
                      : 'Loaded document version'}{' '}
                  · {s.iteration.source_commit?.slice(0, 8)}
                </small>
              </div>
            </div>
            <h4>
              <Sparkles /> PowerReviewer
            </h4>
            {!current.length && <p>No matching run for this comparison in this workspace.</p>}
            {all
              .filter((j) => current.includes(j) || j === latest || active(j))
              .map((j) => (
                <button
                  key={j.id}
                  className="coverage-entry"
                  onClick={() => {
                    setOpen(false)
                    if (j.run && j.has_report) openRun(j.run)
                    else progress(j.id)
                  }}
                >
                  <div className="grow">
                    <b>
                      {current.includes(j)
                        ? label
                        : j.progress?.iteration
                          ? `Other comparison · v${j.progress.iteration}`
                          : 'Version pending'}{' '}
                      · {j.profile}
                    </b>
                    <small>
                      {parts(j)} · {when(j.ended || j.started || j.created)}
                    </small>
                  </div>
                  <ChevronRight />
                </button>
              ))}
            {!view.document && (
              <>
                <h4>PowerReview workspace</h4>
                <p>
                  You marked {personal} of {s.files.length} files reviewed. Unchanged files may carry forward.
                </p>
                {agents.map((a) => (
                  <p key={a.name}>
                    {a.name} · {a.count} files checked on {label}
                  </p>
                ))}
                {assessments.map((a, i) => (
                  <div key={i} className="coverage-entry">
                    <div>
                      <b>
                        {a.origin.reviewer_id || a.origin.client_id || 'Workflow'} ·{' '}
                        {pretty(a.result.conclusion)}
                      </b>
                      <small>
                        {a.result.reviewed}/{a.result.total} parts · {when(a.at)}
                      </small>
                    </div>
                  </div>
                ))}
                {!assessments.length && <p>No workflow assessment recorded for {label}.</p>}
              </>
            )}
            {view.capabilities?.remote && (
              <>
                <h4>Azure DevOps</h4>
                <p>
                  {votes} current reviewer votes · {threads} file discussions started on {label}.
                </p>
                <p>
                  Votes can carry over between pushes. Azure doesn’t confirm who read every change in a
                  particular iteration.
                </p>
              </>
            )}
          </div>
        </Modal>
      )}
    </>
  )
}
