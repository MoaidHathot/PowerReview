import { useEffect, useState } from 'react'
import {
  Activity,
  AlertCircle,
  CheckCircle2,
  Circle,
  Clock,
  ExternalLink,
  GitPullRequest,
  LoaderCircle,
  Play,
  Plug,
  Square,
  Sparkles,
} from 'lucide-react'
import { active, api, external, pretty, report, useLoad, type Job, type Recovery } from './api'
import { Modal } from './ui'

function previousAttempt(job: Job) {
  return (
    job.attempt > 1 && job.started && job.progress && Date.parse(job.progress.last) < Date.parse(job.started)
  )
}

export function jobTitle(job: Job) {
  if (job.incomplete) return 'Review incomplete'
  if (job.state === 'running' && previousAttempt(job)) return job.activity || 'Restoring review'
  if (job.state === 'running') return job.progress?.phase || job.activity || 'Preparing review'
  return job.state === 'complete'
    ? 'Review complete'
    : job.state === 'timed_out'
      ? 'Time limit reached'
      : pretty(job.state)
}
function clock(sec: number) {
  const s = Math.max(0, Math.floor(sec))
  const mins = Math.floor(s / 60)
  return (
    (mins >= 60 ? `${Math.floor(mins / 60)}:${String(mins % 60).padStart(2, '0')}` : mins) +
    `:${String(s % 60).padStart(2, '0')}`
  )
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
      {job.state === 'queued' ? ' waiting' : ` / ${clock(job.seconds + (job.progress?.wait_seconds || 0))}`}
    </time>
  )
}
export type OpenJob = (job: Job, results?: boolean) => void

export function JobLinks({ job, open }: { job: Job; open: OpenJob }) {
  const url = job.assignment.address
  const remote = /^https?:/i.test(url)
  return (
    <>
      <button className="outline" onClick={() => open(job)}>
        {remote && <GitPullRequest />}
        {remote ? 'Open PR' : 'Open review'}
      </button>
      {remote && (
        <button className="icon outline" title="Open in Azure DevOps" onClick={() => external(url)}>
          <ExternalLink />
        </button>
      )}
      {job.has_report && (
        <button className={job.ready ? 'primary' : 'outline'} onClick={() => open(job, true)}>
          <Sparkles /> View results
        </button>
      )}
    </>
  )
}

export function when(value: string) {
  return new Date(value).toLocaleString(undefined, {
    month: 'short',
    day: 'numeric',
    hour: '2-digit',
    minute: '2-digit',
  })
}
export function RunLimits({ job, limitations }: { job?: Job; limitations?: string[] }) {
  const p = job?.progress
  const agents = p && job.max_agents && p.agents >= job.max_agents
  const tools = p && job.max_tools && p.tools >= job.max_tools
  if (!job?.incomplete && !limitations?.length) return null
  return (
    <div className="limit-reason">
      <b>Partial review</b>
      {agents || tools ? (
        <p>
          {agents ? `Agent calls: ${p!.agents}/${job?.max_agents}. ` : ''}
          {tools ? `Tool calls: ${p!.tools}/${job?.max_tools}. ` : ''}
          {job?.estimated_limits && 'Using the default limits for this older run. '}
          These counts span all attempts. For more capacity, start a new review and adjust the call limits.
        </p>
      ) : null}
      {!!limitations?.length && (
        <details>
          <summary>
            {limitations.length} {limitations.length === 1 ? 'limitation' : 'limitations'} · Show details
          </summary>
          {limitations.map((msg) => (
            <small key={msg}>
              {msg.replace('ReviewLimitException', 'Call or input limit reached (older report)')}
            </small>
          ))}
        </details>
      )}
    </div>
  )
}
export function JobSummary({ job, open }: { job: Job; open: () => void }) {
  const p = job.progress
  return (
    <button
      className={'job-summary ' + (job.incomplete ? 'partial' : job.state)}
      onClick={open}
      title={`View review progress · Started ${new Date(job.started || job.created).toLocaleString()}${job.ended ? ` · Finished ${new Date(job.ended).toLocaleString()}` : ''}`}
      aria-label="Review progress"
    >
      {active(job) ? (
        <LoaderCircle className="spin" />
      ) : job.state === 'complete' && !job.incomplete ? (
        <CheckCircle2 />
      ) : (
        <AlertCircle />
      )}
      <b>{jobTitle(job)}</b>
      <span>
        {p?.iteration && `v${p.iteration} · `}
        {when(job.ended || job.started || job.created)}
      </span>
      {job.ready && <span className="badge ready-badge">New results</span>}
      {!!p?.restored && <span className="badge violet">{p.restored} restored</span>}
      {!!p?.planned && (
        <>
          <progress aria-label="Completed investigations" max={p.planned} value={p.completed} />
          <span>
            {p.completed}/{p.planned} {p.planned === 1 ? 'investigation' : 'investigations'}
          </span>
        </>
      )}
      {p && !!p.active.length && active(job) && <span className="active-count">{p.active.length} running</span>}
      {job.warnings?.length ? (
        <span className="badge coral">
          {job.warnings.length} source {job.warnings.length === 1 ? 'issue' : 'issues'}
        </span>
      ) : null}
      <span className="grow crop">{job.error || (!active(job) && job.activity)}</span>
      <Elapsed job={job} />
      <span>Details →</span>
    </button>
  )
}
export function ProgressDialog({
  job,
  open,
  markSeen,
  close,
  refresh,
  retry,
  fresh,
  connections,
}: {
  job: Job
  open: OpenJob
  markSeen: (id: string) => void
  close: () => void
  refresh: () => void
  retry: () => void
  fresh: () => void
  connections: () => void
}) {
  const p = job.progress,
    a = job.assignment
  const stopped = !active(job) && job.state !== 'complete'
  const [busy, wait] = useState(false),
    [error, fail] = useState('')
  const [seconds, limit] = useState<number>(),
    [agentSeconds, perAgent] = useState<number>()
  const status = useLoad<Recovery | null>(
    () => (stopped && job.run && !job.external ? api('recovery', { id: job.id }) : Promise.resolve(null)),
    [job.id, job.state, job.attempt],
  )
  const recovery = stopped ? status.value : null
  const total = seconds ?? recovery?.seconds ?? job.seconds,
    individual = agentSeconds ?? recovery?.agent_seconds ?? job.agent_seconds
  async function resume() {
    if (!recovery?.available || busy) return
    wait(true)
    fail('')
    try {
      await api('resume', { id: job.id, seconds: total, agent_seconds: individual })
      await refresh()
      limit(undefined)
      perAgent(undefined)
    } catch (e: any) {
      fail(e.message)
    } finally {
      wait(false)
    }
  }
  return (
    <Modal title="Review progress" close={close} wide>
      <div className="run-body">
        <div className="run-overview">
          <div>
            <b>{a.title}</b>
            <small>
              {p?.iteration && `Iteration ${p.iteration} · `}Started{' '}
              {new Date(job.started || job.created).toLocaleString()}
              {job.ended && ` · Finished ${new Date(job.ended).toLocaleString()}`}
            </small>
            <small>
              {job.profile} · {job.model || a.model || 'Profile model'} · {job.effort || a.effort || 'Default'}{' '}
              reasoning
              {job.depth && ` · ${pretty(job.depth)} depth`}
              {job.attempt > 1 && ` · Attempt ${job.attempt}`}
            </small>
          </div>
          <span className="badge violet">{jobTitle(job)}</span>
        </div>
        <div className="run-stats">
          <span>
            <Clock /> <Elapsed job={job} />
          </span>
          {job.attempt > 1 && <strong>{previousAttempt(job) ? 'Previous work' : 'Run totals'}</strong>}
          <span>
            {p?.agents || 0}
            {job.max_agents != null ? `/${job.max_agents}` : ''} agent calls
          </span>
          <span>
            {p?.tools || 0}
            {job.max_tools != null ? `/${job.max_tools}` : ''} tools
          </span>
          <span>{p?.retries || 0} retries</span>
          {!!p?.restored && <span>{p.restored} steps restored</span>}
          <span>{p?.experiments || 0} experiments</span>
        </div>
        <small>
          Elapsed time / allowed time for this attempt. Call counts include earlier attempts.
          {p?.wait_seconds ? ` Azure backoff credit: ${clock(p.wait_seconds)}.` : ''}
        </small>
        <RunLimits job={job} />
        {job.error && (
          <div className="warning">
            <AlertCircle />
            {job.error}
          </div>
        )}
        {job.external && <small>Started outside Studio · managed by PowerReviewer · {job.run}</small>}
        {stopped && job.run && !job.external && (
          <div className="recovery-card">
            {recovery?.available ? (
              <>
                <b>
                  {recovery.delivery_only
                    ? 'Ready to finish saving feedback'
                    : `${recovery.checkpoints} saved step${recovery.checkpoints === 1 ? '' : 's'} available`}
                </b>
                <small>
                  {recovery.delivery_only
                    ? 'Resume uses the saved feedback and the same run ID to avoid duplicate drafts.'
                    : `Resume reuses matching steps on snapshot ${recovery.snapshot.slice(0, 8)} with ${recovery.model} · ${recovery.effort || 'default'} reasoning. Unfinished assignments restart. Start fresh to use your current defaults.`}
                </small>
                <details>
                  <summary>
                    New time allowance · {total / 60} min total · {individual / 60} min per assignment
                  </summary>
                  <div className="fields">
                    <label>
                      Resume limit · minutes
                      <input
                        type="number"
                        min="1"
                        max="1440"
                        value={total / 60}
                        onChange={(e) => limit(Math.round(+e.target.value * 60))}
                      />
                    </label>
                    <label>
                      Per assignment · minutes
                      <input
                        type="number"
                        min="1"
                        max="1440"
                        value={individual / 60}
                        onChange={(e) => perAgent(Math.round(+e.target.value * 60))}
                      />
                    </label>
                  </div>
                </details>
              </>
            ) : (
              <small>{status.error || recovery?.reason || 'Checking saved work…'}</small>
            )}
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
              run in parallel. Integration and verification can still be working after the investigations
              finish.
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
      </div>
      {error && <div className="warning">{error}</div>}
      <div className="footer progress-footer">
        <button onClick={close}>Close</button>
        <JobLinks job={job} open={open} />
        {job.ready && job.run && <button onClick={() => markSeen(job.run!)}>Mark seen</button>}
        {!job.external &&
          (active(job) ? (
            <button
              className="outline danger"
              onClick={() => api('cancel', { id: job.id }).then(refresh).catch(report)}
            >
              <Square />
              Cancel review
            </button>
          ) : (
            <>
              {stopped && (
                <button onClick={fresh} disabled={busy} title="New review with your current profile defaults">
                  Start fresh
                </button>
              )}
              <button
                className={recovery?.available || job.state === 'complete' ? 'outline' : 'primary'}
                disabled={busy}
                onClick={retry}
                title="Start a new run with the previous settings"
              >
                <Play />
                {job.state === 'complete' ? 'Run again' : 'Retry with settings'}
              </button>
              {recovery?.available && (
                <button
                  className="primary"
                  disabled={busy || total < 1 || total > 86400 || individual < 1 || individual > 86400}
                  onClick={resume}
                >
                  {busy ? <LoaderCircle className="spin" /> : <Play />}Resume review
                </button>
              )}
            </>
          ))}
      </div>
    </Modal>
  )
}
