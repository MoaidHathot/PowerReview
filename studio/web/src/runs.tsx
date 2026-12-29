import { useMemo, useRef, useState } from 'react'
import {
  AlertCircle,
  CircleCheck,
  Clock,
  Layers,
  ListChecks,
  LoaderCircle,
  Play,
  Settings2,
  TriangleAlert,
  X,
} from './icons'
import { active, ago, api, pretty, readable, report, subjectKey, type Job } from './api'
import { Panel } from './menu'
import { Elapsed, JobLinks, jobTitle, when, type OpenJob } from './progress'
import { AiAsks, AiWorking } from './glyphs'
import type { Agent } from './agents'
import { TalkList, tally, type Questions, type Talk } from './questions'
import { Empty } from './ui'

export type RunActions = {
  open: OpenJob
  refresh: () => Promise<void>
  track: (id: string) => void
  configure: (job: Job) => void
}

const completedAt = (job: Job) => Date.parse(job.ended || job.created)
/** What the AI is doing, or last did, for each pull request. */
export function useRuns(jobs: Job[], known: boolean) {
  return useMemo(() => {
    const running = new Map<string, Job>(),
      latest = new Map<string, Job>(),
      reports = new Map<string, Job>()
    for (const job of jobs) {
      const key = subjectKey(job.assignment.address)
      if (active(job) && (!running.has(key) || job.state === 'running')) running.set(key, job)
      if (!latest.has(key)) latest.set(key, job)
      // Only the newest report asks for attention. Older ones stay available in Agent.
      const known = reports.get(key)
      if (job.has_report && (!known || completedAt(job) > completedAt(known))) reports.set(key, job)
    }
    return {
      running: (url: string) => running.get(subjectKey(url)),
      latest: (url: string) => running.get(subjectKey(url)) ?? latest.get(subjectKey(url)),
      ready: (url: string) => (reports.get(subjectKey(url))?.ready ? reports.get(subjectKey(url)) : undefined),
      report: (url: string) => reports.get(subjectKey(url)),
      /** False until the first answer. An empty list says nothing before that. */
      known,
    }
  }, [jobs, known])
}
export type Runs = ReturnType<typeof useRuns>

export function RunMark({ job }: { job: Job }) {
  return job.state === 'running' ? (
    <LoaderCircle className="spin ai" />
  ) : job.state === 'queued' ? (
    <Clock />
  ) : job.incomplete ? (
    <TriangleAlert className="wait" />
  ) : job.state === 'complete' ? (
    <CircleCheck className="ok" />
  ) : (
    <AlertCircle className="no" />
  )
}

/** Progress people can read from a list: the phase, a count and a bar. */
export function RunProgress({ job }: { job: Job }) {
  const p = job.progress
  const queued = job.state === 'queued'
  return (
    <span className="run-progress">
      <span>
        {queued ? 'Queued for AI review' : jobTitle(job)}
        {!queued && !!p?.planned && ` ${p.completed} of ${p.planned}`}
        {!queued && (
          <>
            {' · '}
            <Elapsed job={job} short />
          </>
        )}
      </span>
      <progress
        aria-label="Completed investigations"
        max={p?.planned || 1}
        value={p?.planned ? p.completed : queued ? 0 : undefined}
      />
    </span>
  )
}

function RunRow({ job, actions, compact = false }: { job: Job; actions: RunActions; compact?: boolean }) {
  const p = job.progress
  return (
    <div
      className={'job' + (compact ? ' compact' : '') + (job.ready ? ' ready' : '')}
      data-state={job.incomplete ? 'partial' : job.state}
    >
      <RunMark job={job} />
      <div className="grow">
        <button className="job-title" onClick={() => actions.open(job)} title={job.assignment.title}>
          <b className="crop">{job.assignment.title}</b>
          <small className="crop">
            {p?.iteration && `v${p.iteration} · `}
            {job.external && 'started outside Studio · '}
            {job.model || job.assignment.model || job.profile}
            {(job.effort || job.assignment.effort) && ` · ${job.effort || job.assignment.effort}`}
            {job.attempt > 1 && ` · attempt ${job.attempt}`}
          </small>
        </button>
        <button
          className="job-state"
          onClick={() => actions.track(job.id)}
          title="Show details"
          aria-label="Review progress"
        >
          {active(job) ? (
            <RunProgress job={job} />
          ) : (
            <span className={compact ? 'crop' : ''}>
              <b>{job.ready ? 'New results' : jobTitle(job)}</b> {job.error || readable(job.activity)}
            </span>
          )}
        </button>
        {!compact && !!job.warnings?.length && (
          <small className="wait">
            {job.warnings.length} research{' '}
            {job.warnings.length === 1 ? 'source had an issue' : 'sources had issues'}
          </small>
        )}
      </div>
      <time title={when(job.ended || job.started || job.created)}>
        {active(job) ? '' : ago(job.ended || job.created)}
      </time>
      <div className="job-actions">
        {compact ? (
          job.has_report && (
            <button className={job.ready ? 'primary' : 'outline'} onClick={() => actions.open(job, true)}>
              View results
            </button>
          )
        ) : (
          <JobLinks job={job} open={actions.open} />
        )}
        {!job.external &&
          (active(job) ? (
            <button
              className="outline"
              onClick={() => api('cancel', { id: job.id }).then(actions.refresh).catch(report)}
            >
              <X />
              Cancel
            </button>
          ) : (
            !compact && (
              <button
                className="outline"
                onClick={() => (job.error && job.run ? actions.track(job.id) : actions.configure(job))}
              >
                <Play />
                {job.error ? (job.run ? 'Resume / retry…' : 'Retry…') : 'Run again'}
              </button>
            )
          ))}
      </div>
    </div>
  )
}

export function RunsPage({
  jobs,
  actions,
  max,
  settings,
}: {
  jobs: Job[]
  actions: RunActions
  max: number
  settings: () => void
}) {
  const groups: [string, Job[]][] = [
    ['Working now', jobs.filter(active)],
    ['New results', jobs.filter((j) => !active(j) && j.ready)],
    ['Earlier', jobs.filter((j) => !active(j) && !j.ready)],
  ]
  const running = jobs.filter((j) => j.state === 'running').length
  return (
    <section className="board runs">
      <div className="board-tools">
        <span>
          {running ? `${running} of ${max} working` : 'Nothing running'}
          {jobs.some((j) => j.state === 'queued') &&
            ` · ${jobs.filter((j) => j.state === 'queued').length} queued`}
        </span>
        <span className="grow" />
        <button className="text-btn" onClick={settings}>
          <Settings2 />
          {max} at once
        </button>
      </div>
      <div className="records">
        {!jobs.length && (
          <Empty title="No AI reviews yet" icon={ListChecks}>
            Pick a pull request in the inbox and press <kbd>a</kbd>, or use Run AI review inside one.
          </Empty>
        )}
        {groups.map(
          ([name, list]) =>
            !!list.length && (
              <section key={name}>
                <h3 className="group-head">
                  <span>{name}</span> <small>{list.length}</small>
                </h3>
                {list.map((job) => (
                  <RunRow key={job.id} job={job} actions={actions} />
                ))}
              </section>
            ),
        )}
      </div>
    </section>
  )
}

/** The title bar's AI indicator. Its panel opens over whatever you are reading,
 * so checking on a review never costs you the pull request on screen. */
export function RunsTray({
  jobs,
  actions,
  all,
  questions,
  converse,
  agents,
}: {
  jobs: Job[]
  actions: RunActions
  all: () => void
  questions: Questions
  converse: (talk: Talk) => void
  agents: Agent[]
}) {
  const owner = useRef<HTMLButtonElement>(null)
  const [open, set] = useState(false)
  const working = jobs.filter((j) => j.state === 'running'),
    queued = jobs.filter((j) => j.state === 'queued').length,
    ready = jobs.filter((j) => j.ready && !active(j)).length
  const lead = working[0]?.progress,
    asked = tally(questions.talks),
    needs = asked.needs.length,
    answered = asked.answered.length,
    failed = asked.failed.length
  const count = (n: number, what: string) => `${n} ${what}${n === 1 ? '' : 's'}`
  // First who can't go on without the user, then what is going on, then what came of it.
  const standing = needs
    ? needs === 1
      ? 'An agent needs you'
      : `${needs} agents need you`
    : working.length && asked.open
      ? `${count(working.length, 'AI review')} · ${count(asked.open, 'question')}`
      : working.length
        ? `${count(working.length, 'AI review')} running${working.length === 1 && lead?.planned ? ` · ${lead.completed} of ${lead.planned}` : ''}`
        : asked.open
          ? `Answering ${count(asked.open, 'question')}`
          : queued
            ? `${queued} queued`
            : [
                ready && count(ready, 'AI result') + (answered || failed ? '' : ' ready'),
                answered
                  ? count(answered, 'new answer')
                  : failed && `${count(failed, 'question')} without an answer`,
              ]
                .filter(Boolean)
                .join(' · ') || 'AI reviews'
  const close = () => set(false)
  const through: RunActions = {
    ...actions,
    open: (job, results) => {
      close()
      actions.open(job, results)
    },
    track: (id) => {
      close()
      actions.track(id)
    },
  }
  const recent = [...jobs.filter(active), ...jobs.filter((j) => !active(j))].slice(0, 6)
  return (
    <>
      <button
        ref={owner}
        className={
          'queue-counter' +
          (needs
            ? ' needs'
            : working.length || asked.open
              ? ' running'
              : ready || answered || failed
                ? ' ready'
                : '')
        }
        aria-expanded={open}
        title="AI reviews and your questions"
        onClick={() => set(!open)}
      >
        {needs ? <AiAsks size={16} /> : working.length || asked.open ? <AiWorking size={16} /> : <Layers />}
        <span>{standing}</span>
      </button>
      {open && (
        <Panel anchor={owner} close={close} label="AI reviews" className="tray" align="end">
          {!!asked.news.length && (
            <>
              <h3>Your questions</h3>
              <TalkList
                talks={asked.news}
                agents={agents}
                about
                refresh={questions.refresh}
                open={(t) => {
                  close()
                  converse(t)
                }}
              />
              <h3>AI reviews</h3>
            </>
          )}
          {recent.map((job) => (
            <RunRow key={job.id} job={job} actions={through} compact />
          ))}
          {!recent.length && <p className="hint">No AI reviews yet. Run one from any pull request.</p>}
          <button
            className="tray-all"
            onClick={() => {
              close()
              all()
            }}
          >
            All AI reviews{jobs.length ? ` · ${jobs.length}` : ''}
          </button>
        </Panel>
      )}
    </>
  )
}

export const runLabel = (job: Job) => `${job.incomplete ? 'Partial AI review' : pretty(job.state)}`
