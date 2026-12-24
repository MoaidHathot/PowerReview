import { createRoot } from 'react-dom/client'
import { useState, useEffect, useMemo, useRef, useCallback, lazy, Suspense } from 'react'
import {
  ArrowUpRight,
  Inbox,
  GitPullRequest,
  GitMerge,
  FileText,
  FolderClock,
  Plus,
  GitBranch,
  Sparkles,
  Bookmark,
  Archive,
  ArchiveRestore,
  Layers,
  Sun,
  Moon,
  SlidersHorizontal,
  ArrowDownUp,
  CircleCheck,
  RefreshCw,
  Plug,
  ChevronDown,
  Clock,
  Settings2,
  MessageSquare,
  ListChecks,
  Trash2,
  X,
  LoaderCircle,
  CircleDot,
  TriangleAlert,
  AlertCircle,
  Play,
} from 'lucide-react'
import {
  api,
  report,
  notify,
  rows,
  repositoryPolicy,
  active,
  ago,
  pretty,
  type Inbox as Feed,
  type Row,
  type Setup,
  type Job,
  type View,
} from './api'
import { Mark, Avatar, WindowButtons, Empty, Loading, SearchBox, Toast } from './ui'
import { reportLabel } from './coverage'
import { ReviewDialog, OpenDialog, SettingsDialog, type QueueTarget } from './dialogs'
import { Dates, VoteSummary, DiscardSessions } from './inbox-actions'
import { JobLinks, JobSummary, ProgressDialog, type OpenJob } from './progress'
import './style.css'
import './review.css'
import './activity.css'

const Cockpit = lazy(() => import('./cockpit'))
const empty: Feed = {
  items: [],
  sessions: [],
  available_repositories: [],
  dismissed: [],
  visits: {},
  documents: [],
  states: {},
  warnings: [],
}
const nav = [
  ['Inbox', Inbox],
  ['My pull requests', GitPullRequest],
  ['Review history', FolderClock],
  ['Saved', Bookmark],
  ['Dismissed', Archive],
  ['Local files', FileText],
  ['Review queue', Layers],
] as const
const filters = ['All', 'AI ready', 'New', 'Replies', 'Updated', 'Required', 'Merged']

function App() {
  const [setup, setSetup] = useState<Setup>(),
    [feed, setFeed] = useState(empty),
    [jobs, setJobs] = useState<Job[]>([])
  const [page, go] = useState<string>('Inbox'),
    [filter, filterBy] = useState('All'),
    [sort, sortBy] = useState('Attention')
  const [query, search] = useState(''),
    [selected, choose] = useState<string[]>([]),
    [current, select] = useState<View>()
  const [dialog, modal] = useState(''),
    [targets, setTargets] = useState<QueueTarget[]>([]),
    [previous, setPrevious] = useState<string>()
  const [discard, setDiscard] = useState<Row[]>(),
    [busy, setBusy] = useState(false),
    [opening, setOpening] = useState(''),
    [error, setError] = useState('')
  const [warn, showWarnings] = useState(false),
    [synced, syncTime] = useState<Date>(),
    [stamp, setStamp] = useState(0)
  const refreshLock = useRef(false),
    generation = useRef(0),
    driver = useRef(''),
    openGeneration = useRef(0)
  const refreshAgain = useRef<boolean | undefined>(undefined)
  const [tracking, track] = useState(''),
    [retrying, retry] = useState<Job>()
  const seen = useRef<Map<string, Job> | null>(null),
    tick = useRef(0)
  const refresh = useCallback(async function refreshInbox(refresh = true, automatic = false) {
    if (
      automatic &&
      (refreshLock.current ||
        document.hidden ||
        !document.hasFocus() ||
        document.querySelector('.cockpit, dialog[open]'))
    )
      return
    if (refreshLock.current) {
      refreshAgain.current = refresh || !!refreshAgain.current
      return
    }
    const version = generation.current
    refreshLock.current = true
    setBusy(true)
    try {
      const next = await api<Feed>('inbox', { refresh, automatic })
      if (generation.current !== version) return
      setFeed(next)
      if (next.refreshed && !next.traffic?.paused_until) {
        syncTime(new Date())
        if (next.items.length)
          await api<Record<string, number>>('inbox_iterations')
            .then((iterations) => {
              if (version === generation.current) setFeed((old) => ({ ...old, iterations }))
            })
            .catch(report)
      }
    } catch (e) {
      report(e)
    } finally {
      if (generation.current === version) {
        setBusy(false)
        refreshLock.current = false
        if (refreshAgain.current !== undefined) {
          const again = refreshAgain.current
          refreshAgain.current = undefined
          void refreshInbox(again)
        }
      }
    }
  }, [])
  const loadJobs = useCallback(async () => {
    const version = generation.current
    const request = ++tick.current
    const list = await api<Job[]>('queue')
    if (version !== generation.current || request !== tick.current) return
    if (seen.current)
      for (const job of list) {
        const old = seen.current.get(job.id)
        if (old?.state !== job.state && job.ready)
          notify(`${job.incomplete ? 'Incomplete AI review' : 'AI review ready'} · ${job.assignment.title}`)
        else if (old?.state !== job.state && !active(job))
          notify(`${job.assignment.title}: ${job.error || job.activity || pretty(job.state)}`, !!job.error)
        else if ((job.warnings?.length || 0) > (old?.warnings?.length || 0))
          notify(`${job.assignment.title} · ${job.warnings?.join(' · ')}. See Connections.`, true)
      }
    seen.current = new Map(list.map((j) => [j.id, j]))
    setJobs((previous) => (JSON.stringify(previous) === JSON.stringify(list) ? previous : list))
    const key = list
      .filter((j) => j.state === 'complete')
      .map((j) => j.id)
      .join()
    if (key !== driver.current) {
      if (driver.current || key) {
        setStamp((v) => v + 1)
        refresh(false)
      }
      driver.current = key
    }
  }, [refresh])
  async function boot(workspace?: string) {
    generation.current++
    setError('')
    refreshLock.current = false
    refreshAgain.current = undefined
    syncTime(undefined)
    try {
      if (workspace) {
        await api('switch', { workspace })
        select(undefined)
        setFeed(empty)
        setJobs([])
        navigate('Inbox')
        driver.current = ''
        seen.current = null
      }
      const info = await api<Setup>('init')
      setSetup(info)
      await Promise.all([refresh(false), loadJobs()])
      requestAnimationFrame(() => requestAnimationFrame(() => api('ready').catch(report)))
      if (info.settings.refresh_minutes > 0) refresh(true, true)
    } catch (e: any) {
      setError(e.message)
    }
  }
  useEffect(() => {
    boot()
    const onkey = (e: KeyboardEvent) => {
      if (document.querySelector('dialog[open]')) return
      if ((e.ctrlKey || e.metaKey) && e.key === 'k') {
        e.preventDefault()
        modal('open')
      }
      if (e.key === 'F5') {
        e.preventDefault()
        if (document.querySelector('.cockpit')) window.dispatchEvent(new Event('studio-refresh'))
        else refresh()
      }
    }
    window.addEventListener('keydown', onkey)
    return () => window.removeEventListener('keydown', onkey)
  }, [])
  useEffect(() => {
    if (!setup) return
    document.documentElement.dataset.theme = setup.settings.theme
    const mins = setup.settings.refresh_minutes
    const updates = window.setInterval(() => loadJobs().catch(report), 2200)
    const sync = mins ? window.setInterval(() => refresh(true, true), 60000 * mins) : undefined
    return () => {
      clearInterval(updates)
      clearInterval(sync)
    }
  }, [setup])
  const all = useMemo(() => rows(feed), [feed])
  const queue = jobs.filter(active)
  function navigate(target: string) {
    openGeneration.current++
    setOpening('')
    go(target)
    filterBy('All')
    search('')
    choose([])
    select(undefined)
  }
  async function open(url: string, reportId?: string, documentPath?: string) {
    const request = ++openGeneration.current
    setOpening(url)
    try {
      if (documentPath) await api('document', { path: documentPath })
      const opened = await api<View>('open', { url })
      if (request === openGeneration.current) {
        select({ ...opened, reportId })
        choose([])
      }
    } finally {
      if (request === openGeneration.current) setOpening('')
    }
  }
  const show = (url: string) => open(url).catch(report)
  const openJob: OpenJob = (job, results = false) => {
    const url = job.assignment.address
    track('')
    if (current && current.session.pull_request.url === url) {
      if (results) select({ ...current, reportId: job.run })
      return
    }
    open(url, results ? job.run : undefined, job.document_path).catch(report)
  }
  const markSeen = (id: string) => api('review_seen', { id }).then(loadJobs).catch(report)
  const run = (list: QueueTarget[], parent?: string) => {
    retry(undefined)
    setTargets(list)
    setPrevious(parent)
    modal('run')
  }
  function configure(job: Job) {
    track('')
    retry(job)
    const a = job.assignment
    setTargets([
      {
        url: a.address,
        title: a.title,
        file: a.address.startsWith('doc:'),
        local: /^(doc:|local:)/.test(a.address),
      },
    ])
    setPrevious(a.since_run)
    modal('run')
  }
  const save = async (row: Row) => {
    const v = await api('save', { url: row.url, value: !row.saved })
    setFeed((f) => ({ ...f, visits: { ...f.visits, [row.url]: v } }))
    if (!row.session) refresh(false)
  }
  const dismiss = async (reviews: Row[], restore: boolean) => {
    const version = generation.current
    const urls = reviews.map((r) => r.url)
    const dismissed = await api<Feed['dismissed']>(restore ? 'restore_inbox' : 'dismiss', { urls })
    if (version !== generation.current) return
    setFeed((f) => ({ ...f, dismissed }))
    choose([])
    notify(
      restore
        ? 'Dismissal cleared.'
        : 'Dismissed until a new @mention or direct review request. Restore from Dismissed.',
    )
    refresh(false)
  }
  // Saved sessions can contribute rows even when a PR isn't in discovery. Apply
  // the current preference after the merge, including during a remote refresh.
  const rules = setup?.settings.inbox_repositories
  const policy = repositoryPolicy(rules)
  const dismissed = new Set(feed.dismissed.map((d) => d.url))
  const dismissedPage = page === 'Dismissed'
  const inbox = all.filter(
    (r) =>
      !r.local &&
      !r.mine &&
      !dismissed.has(r.url) &&
      policy(r.repositoryKey) !== 'hidden' &&
      (policy(r.repositoryKey) === 'all' || r.inboxEligible) &&
      (!['completed', 'abandoned'].includes(r.status) || r.unread > 0),
  )
  const restricted = rules?.include != null || !!rules?.exclude?.length || !!rules?.policies
  // Only the latest report for each PR drives inbox attention. Older reports
  // are still individually available from the queue and the Agent run picker.
  const reports = new Map<string, Job>()
  const completedAt = (job: Job) => Date.parse(job.ended || job.created)
  for (const job of jobs) {
    const key = job.assignment.address
    const previous = reports.get(key)
    if (job.has_report && (!previous || completedAt(job) > completedAt(previous))) reports.set(key, job)
  }
  const ready = (r: Row) => reports.get(r.url)?.ready === true
  const inboxReady = inbox.filter(ready).length
  useEffect(() => {
    if (setup) api('attention', { count: inboxReady }).catch(report)
  }, [inboxReady, setup?.workspace])
  function showReady() {
    navigate('Inbox')
    sortBy('Attention')
    filterBy('AI ready')
  }
  const source =
    page === 'My pull requests'
      ? all.filter((r) => r.mine)
      : page === 'Saved'
        ? all.filter((r) => r.saved)
        : dismissedPage
          ? all.filter((r) => dismissed.has(r.url))
          : page === 'Local files'
            ? all.filter((r) => r.local)
            : page === 'Review history'
              ? all.filter((r) => r.session)
              : inbox
  const readyCount = source.filter(ready).length
  const filtered = source.filter((r) =>
    `${r.title} ${r.author} ${r.repo} ${r.number}`.toLowerCase().includes(query.toLowerCase()),
  )
  const matches = (r: Row, f: string) =>
    f === 'AI ready'
      ? ready(r)
      : f === 'New'
        ? r.fresh
        : f === 'Replies'
          ? r.unread > 0
          : f === 'Updated'
            ? r.changed
            : f === 'Required'
              ? r.reasons.includes('required')
              : f === 'Merged'
                ? r.status === 'completed'
                : true
  const list = filtered.filter((r) => matches(r, filter))
  if (sort === 'Attention') {
    const priority = (r: Row) => {
      const j = reports.get(r.url)
      return j?.ready ? completedAt(j) : 0
    }
    list.sort((a, b) => priority(b) - priority(a))
  } else
    list.sort((a, b) =>
      sort === 'Repository' ? a.repo.localeCompare(b.repo) : b.touched.localeCompare(a.touched),
    )
  const queuePage = page === 'Review queue'
  const tracked = jobs.find((j) => j.id === tracking)
  const picked = list.filter((r) => selected.includes(r.url))
  const removable = picked.filter((r) => r.session)
  const close = () => modal('')
  if (error)
    return (
      <Empty title="Studio couldn't start" icon={AlertCircle}>
        {error}
        <button onClick={() => boot()}>Try again</button>
      </Empty>
    )
  if (!setup) return <Loading text="Opening your workspace…" />
  return (
    <div className="studio">
      <div className="titlebar">
        <div className="brand" title={`PowerReviewer Studio ${setup.build}`}>
          <Mark size={24} /> PowerReviewer <em>Studio</em>
          <span className="version-tag">v{setup.version}</span>
        </div>
        <span className="drag"></span>
        <button className="command" onClick={() => modal('open')}>
          <Plus />
          Open PR, URL or file<kbd>Ctrl K</kbd>
        </button>
        <span className="drag" />
        {inboxReady > 0 && (
          <button className="ready-counter" onClick={showReady} title="Show AI reviews awaiting your attention">
            <Sparkles /> {inboxReady} AI ready
          </button>
        )}
        <button
          className={'queue-counter ' + (queue.length ? 'running' : '')}
          onClick={() => navigate('Review queue')}
        >
          <Layers />
          {queue.length} in queue
        </button>
        <button className="icon" title="Settings" onClick={() => modal('settings')}>
          <Settings2 />
        </button>
        <WindowButtons />
      </div>
      {current ? (
        <Suspense fallback={<Loading text="Opening review tools…" />}>
          <Cockpit
            key={current.session.id}
            initial={current}
            url={current.session.pull_request.url}
            setup={setup}
            jobs={jobs}
            track={track}
            retry={configure}
            markSeen={markSeen}
            stamp={stamp}
            close={() => {
              select(undefined)
              refresh(false)
            }}
            run={run}
            settings={() => modal('sources')}
          />
        </Suspense>
      ) : (
        <div className="home">
          <aside className="sidebar">
            <div className="space">
              <div className="space-icon">{setup.workspace[0].toUpperCase()}</div>
              <div className="grow">
                <small>Workspace</small>
                <b>{setup.workspace}</b>
              </div>
              <ChevronDown />
              <select aria-label="Workspace" value={setup.workspace} onChange={(e) => boot(e.target.value)}>
                {Array.from(new Set([setup.workspace, ...setup.workspaces])).map((w) => (
                  <option key={w}>{w}</option>
                ))}
              </select>
            </div>
            <span className="overline">Review</span>
            {nav.map(([name, Icon]) => (
              <button key={name} className={page === name ? 'active' : ''} onClick={() => navigate(name)}>
                <Icon />
                {name}
                {name === 'Inbox' ? (
                  <span className="count">{inbox.length}</span>
                ) : name === 'Dismissed' && dismissed.size ? (
                  <span className="subcount">{dismissed.size}</span>
                ) : name === 'Review queue' && queue.length ? (
                  <span className="count">{queue.length}</span>
                ) : null}
              </button>
            ))}
            <div className="rail-line" />
            <div className="repo-heading">
              <span className="overline">Repositories</span>
              <button title="Manage inbox repositories" onClick={() => modal('repositories')}>
                Manage
              </button>
            </div>
            <div className="repos">
              {Array.from(new Set(inbox.map((r) => r.repo)))
                .slice(0, 9)
                .map((repo, i) => (
                  <button
                    key={repo}
                    title={repo}
                    onClick={() => {
                      navigate('Inbox')
                      search(repo)
                    }}
                  >
                    <i className={'dot a' + (i % 6)} />
                    <span className="crop">{repo}</span>
                  </button>
                ))}
              {!setup.projects.length && !feed.available_repositories.length && (
                <button onClick={() => modal('settings')}>
                  <Plus />
                  Add project
                </button>
              )}
            </div>
            <div className="grow" />
            <button onClick={() => modal('sources')}>
              <Plug />
              Connections<span className="subcount">{setup.sources.length}</span>
            </button>
            <button onClick={() => modal('settings')}>
              <SlidersHorizontal />
              Preferences
            </button>
            <div className="rail-line" />
            <div className="connection">
              <i className="led" /> Local workspace <span className="grow" />
              <button
                className="icon"
                title="Toggle theme"
                onClick={() =>
                  api<Setup>('settings', {
                    settings: { ...setup.settings, theme: setup.settings.theme === 'light' ? 'dark' : 'light' },
                  })
                    .then(setSetup)
                    .catch(report)
                }
              >
                {setup.settings.theme === 'dark' ? <Sun /> : <Moon />}
              </button>
            </div>
          </aside>
          <main className="dashboard">
            <header className="mast">
              <div>
                <span className="eyebrow">
                  {setup.projects[0]?.replace('/', '   /   ') || 'Personal workspace'}
                  {setup.projects.length > 1 ? ` + ${setup.projects.length - 1}` : ''}
                </span>
                <h1>
                  {page === 'Inbox' ? 'Review inbox' : page}
                  <span>.</span>
                </h1>
              </div>
              <div className="grow" />
              {!queuePage && (
                <button
                  className="icon outline"
                  title="Refresh inbox"
                  disabled={busy}
                  onClick={() => refresh()}
                >
                  <RefreshCw className={busy ? 'spin' : ''} />
                </button>
              )}
              <button className="primary" onClick={() => modal('open')}>
                <Plus />
                Open review
              </button>
            </header>
            {queuePage ? (
              <Queue
                jobs={jobs}
                open={openJob}
                refresh={loadJobs}
                track={track}
                configure={configure}
                settings={() => modal('settings')}
                max={setup.settings.concurrency}
              />
            ) : (
              <>
                <div className="cards">
                  <button className="metric" onClick={() => filterBy('All')}>
                    <span className="chip violet">
                      <GitPullRequest />
                    </span>
                    <span>
                      <b>{source.length}</b>
                      <small>{page === 'Inbox' ? 'In your inbox' : 'Reviews'}</small>
                    </span>
                  </button>
                  <button className="metric" onClick={() => filterBy('Replies')}>
                    <span className="chip coral">
                      <MessageSquare />
                    </span>
                    <span>
                      <b>{source.reduce((sum, r) => sum + r.unread, 0)}</b>
                      <small>Unread replies</small>
                    </span>
                  </button>
                  <button className="metric" onClick={() => filterBy('Updated')}>
                    <span className="chip teal">
                      <GitBranch />
                    </span>
                    <span>
                      <b>{source.filter((r) => r.changed).length}</b>
                      <small>New iterations</small>
                    </span>
                  </button>
                  <button
                    className="metric special"
                    onClick={() => {
                      if (readyCount) {
                        search('')
                        sortBy('Attention')
                        filterBy('AI ready')
                      } else navigate('Review queue')
                    }}
                  >
                    <div className="orb" />
                    <span className="chip">
                      <Sparkles />
                    </span>
                    <span>
                      <b>
                        {readyCount
                          ? `${readyCount} AI ready`
                          : queue.length
                            ? `${jobs.filter((j) => j.state === 'running').length} running`
                            : 'Ready'}
                      </b>
                      <small>
                        {readyCount
                          ? 'View AI results'
                          : queue.length
                            ? `${queue.filter((j) => j.state === 'queued').length} waiting`
                            : 'PowerReviewer'}
                      </small>
                    </span>
                    <ArrowUpRight />
                  </button>
                </div>
                <div className="feed-meta">
                  <div className="tabs">
                    {filters
                      .filter((f) => f !== 'Merged' || page !== 'Inbox')
                      .map((f) => (
                        <button key={f} className={filter === f ? 'selected' : ''} onClick={() => filterBy(f)}>
                          {f}
                          {f === 'All' && <span>{filtered.length}</span>}
                          {f === 'AI ready' && (
                            <span className={readyCount ? 'ready-count' : ''}>{readyCount}</span>
                          )}
                        </button>
                      ))}
                  </div>
                  <div className="grow" />
                  <SearchBox placeholder="Search reviews" value={query} change={search} />
                  <label className="sort outline" title={'Sort by ' + sort}>
                    <ArrowDownUp />
                    <select aria-label="Sort reviews" value={sort} onChange={(e) => sortBy(e.target.value)}>
                      {['Attention', 'Latest', 'Repository'].map((s) => (
                        <option key={s}>{s}</option>
                      ))}
                    </select>
                  </label>
                </div>
                {feed.warnings.length > 0 && (
                  <button className="warning inline-warning" onClick={() => showWarnings(!warn)}>
                    <TriangleAlert />
                    {warn
                      ? feed.warnings.join(' • ')
                      : `${feed.warnings.length} discovery notice${feed.warnings.length !== 1 ? 's' : ''} · View details`}
                  </button>
                )}
                <section className="board">
                  <div className="pr-row labels">
                    <input
                      aria-label="Select visible reviews"
                      type="checkbox"
                      checked={list.length > 0 && list.every((r) => selected.includes(r.url))}
                      onChange={(e) => choose(e.target.checked ? list.map((r) => r.url) : [])}
                    />
                    <span>Review</span>
                    <span>Author</span>
                    <span>My vote · Reviewers</span>
                    <span>Activity</span>
                    <span>
                      Updated
                      <br />
                      Created
                    </span>
                    <span />
                  </div>
                  <div className="records" key={`${page}:${filter}`}>
                    {list.map((r) => {
                      const isSelected = selected.includes(r.url),
                        result = ready(r) ? reports.get(r.url) : undefined,
                        running = queue.find((job) => job.assignment.address === r.url),
                        recent = running || jobs.find((j) => j.assignment.address === r.url)
                      return (
                        <div
                          key={r.url}
                          className={'pr-row' + (isSelected ? ' pick' : '') + (result ? ' awaiting' : '')}
                        >
                          <input
                            aria-label={'Select ' + r.title}
                            type="checkbox"
                            checked={isSelected}
                            onChange={() =>
                              choose(isSelected ? selected.filter((a) => a !== r.url) : [...selected, r.url])
                            }
                          />
                          <button className="subject" onClick={() => show(r.url)} title={r.title}>
                            {opening === r.url ? (
                              <LoaderCircle className="spin" />
                            ) : r.local ? (
                              <FileText />
                            ) : r.status === 'completed' ? (
                              <GitMerge className="purple" />
                            ) : (
                              <GitPullRequest className="green" />
                            )}
                            <span className="grow">
                              <b className="crop">{r.title}</b>
                              <small>
                                {!!r.number && (
                                  <>
                                    #{r.number}
                                    <i>·</i>
                                  </>
                                )}
                                <span className="crop">{r.repo}</span>
                                {(!r.local || r.iteration) && (
                                  <>
                                    <i>·</i>
                                    {r.iteration
                                      ? `${r.iteration} ${r.iteration === 1 ? 'iteration' : 'iterations'}`
                                      : 'Iterations —'}
                                  </>
                                )}
                                {r.draftCount > 0 && (
                                  <>
                                    <i>·</i>
                                    {r.draftCount} draft{r.draftCount !== 1 ? 's' : ''}
                                  </>
                                )}
                                {r.reasons.includes('required') && <span className="purple">Required</span>}
                                {r.reviewerOrigin && (
                                  <span title="How you were added as a reviewer">
                                    {r.reviewerOrigin === 'unknown'
                                      ? 'Direct · origin unknown'
                                      : pretty(r.reviewerOrigin)}
                                  </span>
                                )}
                                {r.reasons.includes('mentioned') && <span className="purple">@mention</span>}
                                {r.build && <span className="crop">{pretty(r.build)}</span>}
                              </small>
                            </span>
                          </button>
                          <div className="person">
                            <Avatar name={r.author || r.repo} size={26} />
                            <span className="crop">{r.author || (r.session ? 'Saved session' : '—')}</span>
                          </div>
                          <VoteSummary row={r} />
                          <button
                            className="activity"
                            onClick={() =>
                              result ? openJob(result, true) : recent ? track(recent.id) : show(r.url)
                            }
                            title={
                              result
                                ? 'View AI results'
                                : recent?.error || recent?.activity || r.detail || pretty(r.status)
                            }
                          >
                            {result ? (
                              <>
                                <span className="badge ready-badge">
                                  <Sparkles />
                                  {result.incomplete ? 'Partial AI' : 'AI ready'}
                                  {result.progress?.iteration && ` · v${result.progress.iteration}`}
                                </span>
                                <small className="purple">
                                  {reportLabel(r, result).startsWith('Earlier')
                                    ? 'Earlier version'
                                    : r.unread
                                      ? `${r.unread} unread`
                                      : 'View results →'}
                                </small>
                              </>
                            ) : running ? (
                              <span className="badge violet">
                                <LoaderCircle className="spin" />
                                {running.state === 'queued'
                                  ? 'Queued'
                                  : `Reviewing${running.progress?.iteration ? ` v${running.progress.iteration}` : ''}`}
                              </span>
                            ) : r.status === 'completed' ? (
                              <span className="badge violet">Merged</span>
                            ) : r.status === 'abandoned' ? (
                              <span className="badge">Abandoned</span>
                            ) : r.unread ? (
                              <span className="badge coral">
                                <MessageSquare />
                                {r.unread} unread
                              </span>
                            ) : r.changed ? (
                              <span className="badge teal">
                                <GitBranch />
                                Updated
                              </span>
                            ) : r.stale ? (
                              <span className="badge">Cached</span>
                            ) : r.fresh ? (
                              <span className="badge violet">
                                <CircleDot />
                                New to you
                              </span>
                            ) : (
                              <span className="badge">{pretty(r.status)}</span>
                            )}
                            {recent && !running && !result && (
                              <small className={'crop ' + (recent.error ? 'red' : 'purple')}>
                                {reportLabel(r, recent)}
                              </small>
                            )}
                          </button>
                          <Dates row={r} />
                          <div className="actions">
                            <button
                              className={'icon ' + (r.saved ? 'purple' : '')}
                              title={r.saved ? 'Remove from saved' : 'Save for later'}
                              onClick={() => save(r).catch(report)}
                            >
                              <Bookmark fill={r.saved ? 'currentColor' : 'none'} />
                            </button>
                            <button
                              title={running ? 'View review progress' : 'Queue AI review'}
                              className="icon"
                              onClick={() => (running ? track(running.id) : run([r]))}
                            >
                              <Sparkles />
                            </button>
                            {page === 'Inbox' || dismissedPage ? (
                              <button
                                className="icon"
                                title={
                                  dismissedPage
                                    ? 'Restore to inbox'
                                    : 'Dismiss from inbox until a new @mention or direct review request'
                                }
                                onClick={() => dismiss([r], dismissedPage).catch(report)}
                              >
                                {dismissedPage ? <ArchiveRestore /> : <Archive />}
                              </button>
                            ) : (
                              r.session && (
                                <button
                                  className="icon danger"
                                  title="Discard session"
                                  onClick={() => setDiscard([r])}
                                >
                                  <Trash2 />
                                </button>
                              )
                            )}
                          </div>
                        </div>
                      )
                    })}
                    {list.length === 0 &&
                      (busy ? (
                        <Loading text="Checking for new reviews…" />
                      ) : (
                        <Empty
                          title={query || filter !== 'All' ? 'Nothing matches' : 'Nothing waiting here'}
                          icon={Inbox}
                        >
                          {query || filter !== 'All' ? (
                            <button
                              onClick={() => {
                                filterBy('All')
                                search('')
                              }}
                            >
                              Clear filters
                            </button>
                          ) : dismissedPage ? (
                            'Dismissed PRs return when you are mentioned again or added as a reviewer.'
                          ) : (
                            <>
                              Open a PR or choose a local file to get started.
                              <br />
                              {page === 'Inbox' && restricted ? (
                                <button className="outline" onClick={() => modal('repositories')}>
                                  Manage inbox repositories
                                </button>
                              ) : (
                                <button className="outline" onClick={() => modal('settings')}>
                                  Configure discovery
                                </button>
                              )}
                            </>
                          )}
                        </Empty>
                      ))}
                  </div>
                  <div className="feed-footer">
                    {picked.length ? (
                      <>
                        <b>{picked.length} selected</b>
                        <button onClick={() => choose([])}>Clear</button>
                        <span className="grow" />
                        {page === 'Inbox' || dismissedPage ? (
                          <button
                            className="outline"
                            onClick={() => dismiss(picked, dismissedPage).catch(report)}
                          >
                            {dismissedPage ? <ArchiveRestore /> : <Archive />}
                            {dismissedPage ? 'Restore to inbox' : 'Dismiss from inbox'}
                          </button>
                        ) : (
                          removable.length > 0 && (
                            <button className="outline danger" onClick={() => setDiscard(removable)}>
                              <Trash2 />
                              Discard {removable.length} {removable.length === 1 ? 'session' : 'sessions'}
                            </button>
                          )
                        )}
                        <button className="primary" onClick={() => run(picked)}>
                          <Sparkles />
                          Review selected
                        </button>
                      </>
                    ) : (
                      <>
                        {list.length} {list.length === 1 ? 'review' : 'reviews'}
                        {page === 'Inbox' && restricted && (
                          <button className="text-btn" onClick={() => modal('repositories')}>
                            {rules?.policies ? (
                              'Repository filters'
                            ) : (
                              <>
                                {rules?.include != null
                                  ? `Only ${rules.include.length}`
                                  : `${rules?.exclude?.length} hidden`}{' '}
                                {(rules?.include ?? rules?.exclude)?.length === 1
                                  ? 'repository'
                                  : 'repositories'}
                              </>
                            )}
                          </button>
                        )}
                        <span className="grow" />
                        {feed.traffic?.paused_until && Date.parse(feed.traffic.paused_until) > Date.now() && (
                          <small className="red">
                            Azure paused until {new Date(feed.traffic.paused_until).toLocaleTimeString()}
                          </small>
                        )}
                        {busy
                          ? 'Refreshing…'
                          : synced
                            ? `Last refresh ${synced.toLocaleTimeString()}`
                            : 'Showing local data'}
                      </>
                    )}
                  </div>
                </section>
              </>
            )}
          </main>
        </div>
      )}
      {dialog === 'open' && <OpenDialog setup={setup} close={close} open={open} queue={run} />}
      {['run', 'run-sources'].includes(dialog) && (
        <ReviewDialog
          setup={setup}
          targets={targets}
          previous={previous}
          close={close}
          done={loadJobs}
          retry={retrying?.assignment}
          connecting={dialog === 'run-sources'}
          connections={() => modal('run-sources')}
        />
      )}
      {['sources', 'settings', 'repositories', 'run-sources'].includes(dialog) && (
        <SettingsDialog
          initial={dialog === 'run-sources' ? 'sources' : dialog}
          setup={setup}
          repositories={feed.available_repositories}
          update={(s) => {
            setSetup(s)
            choose([])
            refresh(false)
            if (s.settings.refresh_minutes > 0 && s.projects.join('\n') !== setup.projects.join('\n')) refresh()
          }}
          close={dialog === 'run-sources' ? () => modal('run') : close}
        />
      )}
      {discard && (
        <DiscardSessions
          items={discard}
          close={() => setDiscard(undefined)}
          done={(removed) => {
            choose((old) => old.filter((id) => !removed.includes(id)))
            refresh(false)
          }}
        />
      )}
      {tracked && (
        <ProgressDialog
          job={tracked}
          open={openJob}
          markSeen={markSeen}
          refresh={loadJobs}
          close={() => track('')}
          retry={() => configure(tracked)}
          fresh={() => {
            track('')
            const { address, title } = tracked.assignment
            run([
              { url: address, title, file: address.startsWith('doc:'), local: /^(doc:|local:)/.test(address) },
            ])
          }}
          connections={() => {
            track('')
            modal('sources')
          }}
        />
      )}
      <Toast />
    </div>
  )
}

function Queue({
  jobs,
  open,
  refresh,
  settings,
  max,
  track,
  configure,
}: {
  jobs: Job[]
  open: OpenJob
  refresh: () => void
  settings: () => void
  max: number
  track: (id: string) => void
  configure: (job: Job) => void
}) {
  return (
    <section className="board">
      <div className="section-heading">
        <Layers /> {jobs.filter(active).length} active <span className="grow" />
        <button className="outline" onClick={settings}>
          {max} concurrent <Settings2 />
        </button>
      </div>
      <div className="records">
        {jobs.length === 0 && (
          <Empty title="Queue is clear" icon={ListChecks}>
            Select one or more reviews in the inbox to get started.
          </Empty>
        )}
        {jobs.map((job) => (
          <div className="job" key={job.id}>
            {job.state === 'running' ? (
              <LoaderCircle className="spin purple" />
            ) : job.incomplete ? (
              <TriangleAlert className="red" />
            ) : job.state === 'complete' ? (
              <CircleCheck className="green" />
            ) : job.error ? (
              <AlertCircle className="red" />
            ) : (
              <Clock />
            )}
            <div className="grow">
              <div className="job-head">
                <button className="vertical" onClick={() => open(job)}>
                  <b>{job.assignment.title}</b>
                  <small>
                    {job.external && 'External · '}
                    {job.model || job.assignment.model || job.profile} ·{' '}
                    {job.effort || job.assignment.effort || 'default'} reasoning
                    {job.attempt > 1 && ` · Attempt ${job.attempt}`}
                  </small>
                </button>
                <span className="grow" />
                <time>{ago(job.created)}</time>
                <JobLinks job={job} open={open} />
                {!job.external && (
                  <button
                    className="outline"
                    onClick={() =>
                      active(job)
                        ? api('cancel', { id: job.id }).then(refresh).catch(report)
                        : job.error && job.run
                          ? track(job.id)
                          : configure(job)
                    }
                  >
                    {active(job) ? (
                      <>
                        <X />
                        Cancel
                      </>
                    ) : (
                      <>
                        <Play />
                        {job.error ? (job.run ? 'Resume / retry…' : 'Retry…') : 'Run again'}
                      </>
                    )}
                  </button>
                )}
              </div>
              <JobSummary job={job} open={() => track(job.id)} />
            </div>
          </div>
        ))}
      </div>
    </section>
  )
}
createRoot(document.getElementById('root')!).render(<App />)
