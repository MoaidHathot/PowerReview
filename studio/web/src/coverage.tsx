import { useState } from 'react'
import { CircleCheck, CircleDashed, CircleEllipsis, Clock3, ChevronRight, Sparkles } from 'lucide-react'
import { active, pretty, type Job, type Row, type View } from './api'
import { Modal } from './ui'
import { when } from './progress'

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

export function ReviewCoverage({
  view,
  jobs,
  newer,
  openRun,
  progress,
}: {
  view: View
  jobs: Job[]
  newer?: number
  openRun: (run: string) => void
  progress: (id: string) => void
}) {
  const [open, setOpen] = useState(false)
  const s = view.session,
    version = s.iteration.id,
    label = version ? `v${version}` : 'Document'
  const all = jobs.filter((j) => j.assignment.address === s.pull_request.url)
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
  const Icon = full ? CircleCheck : running ? Clock3 : recorded ? CircleEllipsis : CircleDashed
  const votes = (s.pull_request.reviewers || []).filter((r: any) => r.vote).length
  const threads = s.threads.items.filter(
    (t: any) => !t.is_deleted && t.tracking?.original_iteration === version,
  ).length
  return (
    <>
      <button
        className={'coverage-chip ' + (full ? 'complete' : running ? 'running' : '')}
        onClick={() => setOpen(true)}
        title="Review coverage · compare agent reports, file progress and Azure activity"
        aria-label="Review coverage"
      >
        <Icon />
        {label} · {state}
        <ChevronRight />
      </button>
      {open && (
        <Modal title={`Review coverage · ${label}`} close={() => setOpen(false)}>
          <div className="coverage-body scroll">
            <div className="coverage-intro">
              <Icon />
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
