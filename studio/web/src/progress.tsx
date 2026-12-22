import { useEffect, useState } from 'react'
import {
  Activity,
  AlertCircle,
  CheckCircle2,
  Circle,
  Clock,
  LoaderCircle,
  Play,
  Plug,
  Square,
} from 'lucide-react'
import { active, api, pretty, report, type Job } from './api'
import { Modal } from './ui'

export function jobTitle(job: Job) {
  if (job.outcome === 'incomplete') return 'Review incomplete'
  if (job.state === 'running') return job.progress?.phase || job.activity || 'Preparing review'
  return job.state === 'complete'
    ? 'Review complete'
    : job.state === 'timed_out'
      ? 'Time limit reached'
      : pretty(job.state)
}
function clock(sec: number) {
  const s = Math.max(0, Math.floor(sec))
  return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`
}
function Elapsed({ job }: { job: Job }) {
  const [now, set] = useState(Date.now())
  useEffect(() => {
    if (!active(job)) return
    const t = setInterval(() => set(Date.now()), 1000)
    return () => clearInterval(t)
  }, [job.state])
  const duration = ((job.ended ? Date.parse(job.ended) : now) - Date.parse(job.started || job.created)) / 1000
  return (
    <time>
      {clock(duration)}
      {job.state === 'queued' ? ' waiting' : ` / ${clock(job.seconds)}`}
    </time>
  )
}
export function JobSummary({ job, open }: { job: Job; open: () => void }) {
  const p = job.progress
  return (
    <button
      className={'job-summary ' + job.state}
      onClick={open}
      title="View review progress"
      aria-label="Review progress"
    >
      {active(job) ? (
        <LoaderCircle className="spin" />
      ) : job.state === 'complete' ? (
        <CheckCircle2 />
      ) : (
        <AlertCircle />
      )}
      <b>{jobTitle(job)}</b>
      {!!p?.planned && (
        <>
          <progress aria-label="Completed investigations" max={p.planned} value={p.completed} />
          <span>
            {p.completed}/{p.planned} {p.planned === 1 ? 'investigation' : 'investigations'}
          </span>
        </>
      )}
      {p && !!p.active.length && active(job) && <span className="active-count">{p.active.length} running</span>}
      {job.warnings?.length ? <span className="badge coral">{job.warnings.length} source issues</span> : null}
      <span className="grow crop">{job.error || (!active(job) && job.activity)}</span>
      <Elapsed job={job} />
      <span>Details →</span>
    </button>
  )
}
export function ProgressDialog({
  job,
  close,
  refresh,
  retry,
  connections,
}: {
  job: Job
  close: () => void
  refresh: () => void
  retry: () => void
  connections: () => void
}) {
  const p = job.progress,
    a = job.assignment
  return (
    <Modal title="Review progress" close={close} wide>
      <div className="run-overview">
        <div>
          <b>{a.title}</b>
          <small>
            {job.profile} · {a.model || 'Profile model'} · {a.effort || 'Default'} reasoning
          </small>
        </div>
        <span className="badge violet">{jobTitle(job)}</span>
      </div>
      <div className="run-stats">
        <span>
          <Clock /> <Elapsed job={job} />
        </span>
        <span>{p?.agents || 0} agent calls</span>
        <span>{p?.tools || 0} tools</span>
        <span>{p?.retries || 0} retries</span>
        <span>{p?.experiments || 0} experiments</span>
      </div>
      {job.error && (
        <div className="warning">
          <AlertCircle />
          {job.error}
        </div>
      )}
      {!!job.warnings?.length && (
        <div className="connection-alert">
          <b>Research connections</b>
          <small>{job.warnings.join(' · ')}</small>
          <button className="text-btn" onClick={connections}>
            <Plug />
            Connections
          </button>
        </div>
      )}
      {p?.intent && <p>{p.intent}</p>}
      {p && (
        <>
          <div className="progress-title">
            <Activity />
            <strong>
              Investigations · {p.completed} of {p.planned} finished
            </strong>
            <span className="grow" />
            {p.whole && <small>Whole change: {pretty(p.whole)}</small>}
          </div>
          <small>
            Each investigation (a “slice”) checks one question across related parts of the change. Several can
            run in parallel. Integration and verification can still be working after the investigations finish.
          </small>
          {p.planned > 0 && <progress max={p.planned} value={p.completed} />}
          {p.retries > 0 && (
            <small>
              Per-assignment limit: {clock(job.agent_seconds)}. A timed-out investigator can retry using the
              pinned input without repeating external tools.
            </small>
          )}
          <div className="slice-list">
            {p.slices.map((s, i) => (
              <div key={s.id} className="slice-row">
                {s.state === 'done' ? (
                  <CheckCircle2 className="green" />
                ) : s.state === 'running' || s.state === 'retrying' ? (
                  <LoaderCircle className="spin purple" />
                ) : s.state === 'interrupted' ? (
                  <AlertCircle className="red" />
                ) : (
                  <Circle />
                )}
                <div className="grow">
                  <b>{s.topic}</b>
                  <small>
                    #{i + 1} · {s.role || 'Planner'} {s.parts?.length ? `· ${s.parts.join(', ')}` : ''}
                  </small>
                </div>
                <span className="badge">{pretty(s.state)}</span>
              </div>
            ))}
          </div>
        </>
      )}
      {job.state === 'complete' && <p>{job.activity}</p>}
      <div className="footer">
        <button onClick={close}>Close</button>
        {active(job) ? (
          <button
            className="outline danger"
            onClick={() => api('cancel', { id: job.id }).then(refresh).catch(report)}
          >
            <Square />
            Cancel review
          </button>
        ) : (
          <button className="primary" onClick={retry}>
            <Play />
            {job.state === 'complete' ? 'Run again' : 'Retry with settings'}
          </button>
        )}
      </div>
    </Modal>
  )
}
