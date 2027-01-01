import { createRoot } from 'react-dom/client'
import {
  Activity,
  lazy,
  Suspense,
  useCallback,
  useEffect,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
} from 'react'
import { AlertCircle } from './icons'
import {
  active,
  api,
  notify,
  pretty,
  report,
  repositoryPolicy,
  rows,
  subjectKey,
  type Changes,
  type Chat,
  type Inbox as Feed,
  type Job,
  type Row,
  type SavedTab,
  type Settings,
  type Setup,
  type View,
} from './api'
import { OpenDialog, PathRepair, ReviewDialog, SettingsDialog, type QueueTarget } from './dialogs'
import { Brief, pages, ReviewList, useSavedView } from './inbox'
import { ProgressDialog, type OpenJob } from './progress'
import { deskUrl, tally, useQuestions, type Talk } from './questions'
import { RunsPage, RunsTray, useRuns } from './runs'
import { onWorkspace, Rail, railCounts, Shortcuts, TitleBar } from './shell'
import { stateOf, type StateResult } from './status'
import { WaitingForYou } from './talks'
import { TextMenu } from './text-menu'
import { keepTrail, reading, revisit, type ReadingSpot } from './trail'
import { Empty, Loading, Toast } from './ui'
import './theme.css'
import './shell.css'
import './inbox.css'
import './review.css'
import './forms.css'
import './writing.css'
import './questions.css'
import './talks.css'
import './figures.css'
import './evidence.css'

const Cockpit = lazy(() => import('./cockpit'))
const ConversationsPage = lazy(() => import('./talks-page'))
// The host knows the appearance before the page can ask for its settings.
const firstTheme = window.studioTheme ?? 'dark'
document.documentElement.dataset.theme = firstTheme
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

type Tab = SavedTab & {
  key: string
  view?: View
  loading?: boolean
  used: number
  state?: ReturnType<typeof stateOf>
  news?: number
  /** A private conversation to show in it. */
  conversation?: { talk: Talk }
}
type Place = {
  at: string
  page: string
  /** Where in a document, when a link inside it was followed. */
  spot?: ReadingSpot
}
type OpenOptions = { reportId?: string; documentPath?: string; title?: string; number?: number; talk?: Talk }

// Reading the queue can take longer than the time between polls, while a large
// review is being parsed. Wait for each answer, so a slow one is never thrown
// away in favour of the next, and callers always see a list newer than their call.
function useJobs(generation: React.RefObject<number>, finished: () => void) {
  const [jobs, set] = useState<Job[]>([]),
    [known, learn] = useState(false)
  const seen = useRef<Map<string, Job> | null>(null),
    complete = useRef<string | undefined>(undefined),
    pull = useRef({ busy: false, waiting: [] as (() => void)[] }),
    done = useRef(finished)
  done.current = finished
  const load = useCallback(async (): Promise<void> => {
    if (pull.current.busy) return new Promise((resolve) => pull.current.waiting.push(resolve))
    pull.current.busy = true
    try {
      const version = generation.current
      const list = await api<Job[]>('queue')
      if (version !== generation.current) return
      if (seen.current)
        for (const job of list) {
          const old = seen.current.get(job.id)
          if (old?.state !== job.state && job.ready)
            notify(`${job.incomplete ? 'Partial AI review' : 'AI review ready'} · ${job.assignment.title}`)
          else if (old?.state !== job.state && !active(job))
            notify(`${job.assignment.title}: ${job.error || job.activity || pretty(job.state)}`, !!job.error)
          else if ((job.warnings?.length || 0) > (old?.warnings?.length || 0))
            notify(`${job.assignment.title} · ${job.warnings?.join(' · ')}. See Connections.`, true)
        }
      seen.current = new Map(list.map((j) => [j.id, j]))
      set((previous) => (JSON.stringify(previous) === JSON.stringify(list) ? previous : list))
      learn(true)
      const key = list
        .filter((j) => j.state === 'complete')
        .map((j) => j.id)
        .join()
      if (complete.current !== undefined && complete.current !== key) done.current()
      complete.current = key
    } finally {
      pull.current.busy = false
      const waiting = pull.current.waiting.splice(0)
      if (waiting.length)
        void load()
          .catch(() => {})
          .finally(() => waiting.forEach((resolve) => resolve()))
    }
  }, [])
  const reset = useCallback(() => {
    set([])
    learn(false)
    seen.current = null
    complete.current = undefined
  }, [])
  const working = jobs.some(active)
  useEffect(() => {
    let live = true,
      timer = 0,
      failed = ''
    const tick = async () => {
      window.clearTimeout(timer)
      try {
        await load()
        failed = ''
      } catch (e: any) {
        if (failed !== e.message) report(e)
        failed = e.message
      }
      if (live) timer = window.setTimeout(tick, working ? 1500 : 3500)
    }
    timer = window.setTimeout(tick, working ? 1500 : 3500)
    const now = () => {
      if (!document.hidden) void tick()
    }
    window.addEventListener('focus', now)
    document.addEventListener('visibilitychange', now)
    return () => {
      live = false
      window.clearTimeout(timer)
      window.removeEventListener('focus', now)
      document.removeEventListener('visibilitychange', now)
    }
  }, [working, load])
  return { jobs, known, load, reset }
}

function App() {
  const [setup, setSetup] = useState<Setup>(),
    [feed, setFeed] = useState(empty)
  const [{ at, page }, place] = useState<Place>({ at: '', page: pages.inbox })
  const [tabs, setTabs] = useState<Tab[]>([])
  const [dialog, modal] = useState(''),
    [targets, setTargets] = useState<QueueTarget[]>([]),
    [previous, setPrevious] = useState<string>(),
    [tracking, track] = useState(''),
    [retrying, retry] = useState<Job>()
  const [busy, setBusy] = useState(false),
    [error, setError] = useState(''),
    [synced, syncTime] = useState<Date>(),
    [stamp, setStamp] = useState(0),
    [leftovers, setLeftovers] = useState(0)
  const [request, setRequest] = useState<{ filter?: string; query?: string; at: number }>()
  const [view, arrange, setView] = useSavedView({ group: 'repository', sort: 'attention', descending: true })
  const generation = useRef(0),
    refreshLock = useRef(false),
    refreshAgain = useRef<boolean | undefined>(undefined)
  const now = useRef({ at, page, tabs })
  now.current = { at, page, tabs }
  const past = useRef<Place[]>([]),
    ahead = useRef<Place[]>([]),
    saved = useRef<string>(undefined)

  const refresh = useCallback(async function refreshInbox(remote = true, automatic = false, quiet = false) {
    if (
      automatic &&
      (refreshLock.current ||
        document.hidden ||
        !document.hasFocus() ||
        now.current.at ||
        document.querySelector('dialog[open]'))
    )
      return
    if (refreshLock.current) {
      if (!quiet) refreshAgain.current = remote || !!refreshAgain.current
      return
    }
    const version = generation.current
    refreshLock.current = true
    if (!quiet) setBusy(true)
    try {
      const next = await api<Feed>('inbox', { refresh: remote, automatic })
      if (generation.current !== version) return
      setFeed((old) => ({ ...next, iterations: { ...old.iterations, ...next.iterations } }))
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
      if (!quiet) report(e)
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
  const {
    jobs,
    known: jobsKnown,
    load: loadJobs,
    reset: resetJobs,
  } = useJobs(generation, () => {
    setStamp((v) => v + 1)
    void refresh(false)
  })
  const runs = useRuns(jobs, jobsKnown)
  /** The conversation on the Conversations page. */
  const [general, setGeneral] = useState<Chat>()
  function converse(talk: Talk) {
    if (talk.url !== deskUrl) return void open(talk.url, { title: talk.about, talk }).catch(report)
    setGeneral({ topic: talk.topic, title: 'General' })
    travel({ at: '', page: pages.talks })
  }
  const questions = useQuestions(
    tabs.map((t) => t.url),
    (talk) => converse(talk),
  )

  // One history for lists and reviews, so Back always means "where I was".
  const travel = useCallback((next: Place, record = true) => {
    const here = { at: now.current.at, page: now.current.page }
    if (here.at === next.at && here.page === next.page) return
    if (record) {
      past.current = [...past.current, here].slice(-60)
      ahead.current = []
    }
    place(next)
    if (!next.at && here.at) void refresh(false, false, true)
  }, [])
  const go = useCallback((key: string) => travel({ at: key, page: now.current.page }), [])
  function step(back: boolean) {
    const from = back ? past.current : ahead.current,
      into = back ? ahead.current : past.current
    while (from.length) {
      const next = from.pop()!
      const here = { at: now.current.at, page: now.current.page },
        same = next.at === here.at && next.page === here.page
      if ((next.at && !now.current.tabs.some((t) => t.key === next.at)) || (same && !next.spot)) continue
      // Inside one document both directions need a place. Between pages, each remembers its own.
      into.push(same ? { ...here, spot: reading() } : here)
      if (!same) travel(next, false)
      if (next.spot && same) revisit(next.spot, back)
      return
    }
    if (back && now.current.at) travel({ at: '', page: now.current.page }, false)
  }
  const stepping = useRef(step)
  stepping.current = step
  useEffect(
    () =>
      keepTrail({
        leap: (spot) => {
          past.current = [...past.current, { at: now.current.at, page: now.current.page, spot }].slice(-60)
          ahead.current = []
        },
        back: () => stepping.current(true),
      }),
    [],
  )
  const patch = (key: string, change: Partial<Tab>) =>
    setTabs((old) => old.map((t) => (t.key === key ? { ...t, ...change } : t)))
  function close(key: string) {
    const list = now.current.tabs
    setTabs(list.filter((t) => t.key !== key))
    now.current.tabs = list.filter((t) => t.key !== key)
    if (now.current.at === key) step(true)
  }
  async function load(tab: SavedTab & { key: string }, options: OpenOptions = {}) {
    const version = generation.current
    patch(tab.key, { loading: true })
    try {
      if (options.documentPath) await api('document', { path: options.documentPath })
      const opened = await api<View>('open', { url: tab.url })
      if (version !== generation.current) return
      const pr = opened.session.pull_request
      setTabs((old) => {
        // Keep a handful of reviews ready. The rest reopen where they were left.
        const warm = old.filter((t) => t.view && t.key !== tab.key).sort((a, b) => b.used - a.used)
        const cool = new Set(warm.slice(5).map((t) => t.key))
        return old.map((t) =>
          t.key === tab.key
            ? {
                ...t,
                view: { ...opened, reportId: options.reportId },
                loading: false,
                title: pr.title || t.title,
                number: pr.id || t.number,
                url: pr.url,
                used: Date.now(),
                state: opened.capabilities?.remote ? stateOf(pr.status, pr.is_draft) : undefined,
              }
            : cool.has(t.key)
              ? { ...t, view: undefined }
              : t,
        )
      })
    } catch (e) {
      if (version === generation.current) close(tab.key)
      throw e
    }
  }
  async function open(url: string, options: OpenOptions = {}) {
    const key = subjectKey(url)
    const known = now.current.tabs.find((t) => t.key === key)
    if (!known) {
      const next: Tab = {
        key,
        url,
        title: options.title || url.split('/').pop() || url,
        number: options.number,
        used: Date.now(),
        loading: true,
        conversation: options.talk && { talk: options.talk },
      }
      setTabs((old) => [...old, next])
      now.current.tabs = [...now.current.tabs, next]
    }
    travel({ at: key, page: now.current.page })
    if (known && options.talk) patch(key, { conversation: { talk: options.talk } })
    if (known?.view) {
      if (options.reportId) patch(key, { view: { ...known.view, reportId: options.reportId } })
      return
    }
    if (!known?.loading) await load(known ?? { key, url, title: options.title || url }, options)
  }
  useEffect(() => {
    if (!at) return
    const tab = now.current.tabs.find((t) => t.key === at)
    if (!tab) return
    patch(at, { used: Date.now() })
    if (!tab.view && !tab.loading) load(tab).catch(report)
  }, [at])

  async function boot(workspace?: string) {
    generation.current++
    setError('')
    refreshLock.current = false
    refreshAgain.current = undefined
    syncTime(undefined)
    try {
      if (workspace) {
        await api('switch', { workspace })
        setFeed(empty)
        resetJobs()
        questions.reset()
        setGeneral(undefined)
        // Emptying the strip here must not empty the saved tabs of the next workspace.
        saved.current = '[]'
        setTabs([])
        past.current = ahead.current = []
        place({ at: '', page: pages.inbox })
      }
      const info = await api<Setup>('init')
      setSetup(info)
      if (info.inbox_view) setView(info.inbox_view)
      setTabs((info.tabs ?? []).map((t) => ({ ...t, key: subjectKey(t.url), used: 0 })))
      await Promise.all([refresh(false), loadJobs()])
      requestAnimationFrame(() => requestAnimationFrame(() => api('ready').catch(report)))
      if (info.settings.refresh_minutes > 0) void refresh(true, true)
    } catch (e: any) {
      setError(e.message)
    }
  }
  onWorkspace((name) => void boot(name))
  useEffect(() => {
    void boot()
  }, [])
  // Asked once per start. Only the desktop window can look at Windows itself.
  useEffect(() => {
    if (setup) api<number>('path_leftovers').then(setLeftovers, () => {})
  }, [!setup])
  const kept = JSON.stringify(tabs.map(({ url, title, number }) => ({ url, title, number })))
  useEffect(() => {
    if (!setup || saved.current === kept) return
    if (saved.current !== undefined) api('tabs', { tabs: JSON.parse(kept) }).catch(report)
    saved.current = kept
  }, [kept, setup])

  useEffect(() => {
    const onkey = (e: KeyboardEvent) => {
      if (document.querySelector('dialog[open]')) return
      const command = e.ctrlKey || e.metaKey
      const { tabs, at } = now.current
      const order = ['', ...tabs.map((t) => t.key)]
      let act: (() => void) | undefined
      if (command && !e.altKey) {
        if (e.key.toLowerCase() === 'k') act = () => modal('open')
        else if (e.key === 'Tab')
          act = () => go(order[(order.indexOf(at) + (e.shiftKey ? -1 : 1) + order.length) % order.length])
        else if (e.key.toLowerCase() === 'w') act = () => at && close(at)
        else if (/^[1-9]$/.test(e.key) && order[Number(e.key) - 1] !== undefined)
          act = () => go(order[Number(e.key) - 1])
      } else if (e.altKey && !command && (e.key === 'ArrowLeft' || e.key === 'ArrowRight'))
        act = () => step(e.key === 'ArrowLeft')
      else if (e.key === 'F5')
        act = () => {
          if (at) window.dispatchEvent(new Event('studio-refresh'))
          else void refresh()
        }
      else if (
        e.key === '?' &&
        !command &&
        !(e.target as HTMLElement).closest?.('input, textarea, select, .monaco-editor')
      )
        act = () => modal('shortcuts')
      if (!act) return
      e.preventDefault()
      act()
    }
    // The back and forward buttons on a mouse work like the keys.
    const mouse = (e: MouseEvent) => {
      if ((e.button !== 3 && e.button !== 4) || document.querySelector('dialog[open]')) return
      e.preventDefault()
      step(e.button === 3)
    }
    window.addEventListener('keydown', onkey)
    window.addEventListener('mouseup', mouse)
    return () => {
      window.removeEventListener('keydown', onkey)
      window.removeEventListener('mouseup', mouse)
    }
  })
  const theme = setup?.settings.theme ?? firstTheme
  useLayoutEffect(() => {
    document.documentElement.dataset.theme = theme
  }, [theme])
  useEffect(() => {
    if (!setup) return
    const mins = setup.settings.refresh_minutes
    const sync = mins ? window.setInterval(() => void refresh(true, true), 60000 * mins) : undefined
    // Another PowerReview client may have synced or answered. Reading the local
    // copy is cheap and makes no Azure request.
    const local = window.setInterval(() => {
      if (!now.current.at && !document.hidden) void refresh(false, false, true)
    }, 30000)
    return () => {
      clearInterval(sync)
      clearInterval(local)
    }
  }, [setup])

  const all = useMemo(() => rows(feed), [feed])
  // Saved sessions can contribute rows even when a PR isn't in discovery. Apply
  // the current preference after the merge, including during a remote refresh.
  const rules = setup?.settings.inbox_repositories
  const policy = repositoryPolicy(rules)
  const dismissed = new Set(feed.dismissed.map((d) => d.url))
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
  const calling = (r: Row) => !!(r.unread || r.changes?.unseen || runs.ready(r.url))
  const inboxReady = inbox.filter((r) => runs.ready(r.url)).length,
    asked = tally(questions.talks),
    answersReady = asked.answered.length,
    needs = asked.needs.length
  useEffect(() => {
    if (setup) api('attention', { count: inboxReady + answersReady, needs }).catch(report)
  }, [inboxReady, answersReady, needs, setup?.workspace])
  const source =
    page === pages.mine
      ? all.filter((r) => r.mine)
      : page === pages.saved
        ? all.filter((r) => r.saved)
        : page === pages.dismissed
          ? all.filter((r) => dismissed.has(r.url))
          : page === pages.local
            ? all.filter((r) => r.local)
            : page === pages.history
              ? all.filter((r) => r.session)
              : page === pages.talks
                ? []
                : inbox

  if (error)
    return (
      <Empty title="Studio couldn't start" icon={AlertCircle}>
        <p>{error}</p>
        <button className="outline" onClick={() => boot()}>
          Try again
        </button>
      </Empty>
    )
  if (!setup) return <Loading text="Opening your workspace…" />

  const show = (r: Row) => open(r.url, { title: r.title, number: r.number }).catch(report)
  const openJob: OpenJob = (job, results = false) => {
    track('')
    open(job.assignment.address, {
      reportId: results ? job.run : undefined,
      documentPath: job.document_path,
      title: job.assignment.title,
    }).catch(report)
  }
  // Choices made while working are kept the way Preferences keeps them.
  const prefer = (change: Partial<Settings>) =>
    void api<Setup>('settings', { settings: { ...setup.settings, ...change } })
      .then(setSetup)
      .catch(report)
  const markSeen = (id: string) => api('review_seen', { id }).then(loadJobs).catch(report)
  const run = (list: QueueTarget[], parent?: string) => {
    retry(undefined)
    setTargets(list)
    setPrevious(parent)
    modal('run')
  }
  function configure(job: Job) {
    const { address, title, since_run } = job.assignment
    track('')
    retry(job)
    setTargets([
      { url: address, title, file: address.startsWith('doc:'), local: /^(doc:|local:)/.test(address) },
    ])
    setPrevious(since_run)
    modal('run')
  }
  const save = async (row: Row) => {
    const v = await api('save', { url: row.url, value: !row.saved })
    setFeed((f) => ({ ...f, visits: { ...f.visits, [row.url]: v } }))
    if (!row.session) void refresh(false)
  }
  const dismiss = async (reviews: Row[], restore: boolean) => {
    const version = generation.current
    const urls = reviews.map((r) => r.url)
    const dismissed = await api<Feed['dismissed']>(restore ? 'restore_inbox' : 'dismiss', { urls })
    if (version !== generation.current) return
    setFeed((f) => ({ ...f, dismissed }))
    notify(
      restore ? 'Back in your inbox.' : 'Dismissed until a new @mention or direct request.',
      false,
      restore ? undefined : { label: 'Undo', run: () => void dismiss(reviews, true).catch(report) },
    )
    void refresh(false)
  }
  const keepChanges = (url: string, changes?: Changes) => {
    if (!changes) return
    const items = changes.items.filter((c) => !c.mine && c.seq > changes.seen)
    // A review that was in the background can know less than the list does.
    setFeed((f) =>
      (f.changes?.[url]?.seq ?? 0) > changes.seq
        ? f
        : { ...f, changes: { ...f.changes, [url]: { ...changes, items } } },
    )
  }
  const seen = (row: Row) => {
    if (row.changes)
      api<Changes>('changes_seen', { url: row.url, through: row.changes.seq })
        .then((c) => keepChanges(row.url, c))
        .catch(report)
  }
  // Azure confirmed this. Show it everywhere now, before discovery catches up.
  const changed = (result: StateResult) => {
    setFeed((f) => ({
      ...f,
      states:
        result.status === 'active'
          ? Object.fromEntries(Object.entries(f.states).filter(([url]) => url !== result.url))
          : { ...f.states, [result.url]: result.status },
      items:
        result.status === 'active'
          ? f.items.map((i) => (i.url === result.url ? { ...i, draft: result.draft } : i))
          : f.items.filter((i) => i.url !== result.url),
      sessions: f.sessions.map((s) =>
        s.pr_url === result.url ? { ...s, pr_status: result.status, is_draft: result.draft } : s,
      ),
    }))
    patch(subjectKey(result.url), { state: stateOf(result.status, result.draft) })
    void refresh(false, false, true)
  }
  const navigate = (target: string) => travel({ at: '', page: target })
  const filterTo = (target: string, filter?: string, query?: string) => {
    navigate(target)
    window.setTimeout(() => setRequest({ filter, query, at: Date.now() }))
  }
  const repositories = new Map<string, number>()
  for (const r of inbox) repositories.set(r.repo, (repositories.get(r.repo) ?? 0) + 1)
  const listed = new Map(all.map((r) => [subjectKey(r.url), r]))
  // The open review knows its author. A tab that hasn't loaded yet asks the lists.
  const authorOf = (t: Tab) => {
    const s = t.view?.capabilities?.remote ? t.view.session : undefined,
      row = listed.get(t.key)
    return s?.pull_request.author?.name
      ? { ...s.pull_request.author, org: s.provider.organization }
      : row?.author && !row.local
        ? { name: row.author, id: row.authorId, org: row.organization }
        : undefined
  }
  const tracked = jobs.find((j) => j.id === tracking)
  const shut = () => modal('')
  const actions = { open: openJob, refresh: loadJobs, track, configure }
  const opening = tabs.find((t) => t.loading)?.url ?? ''
  const running = jobs.filter(active).length

  return (
    <div className="studio">
      <TitleBar
        setup={setup}
        at={at}
        home={page}
        waiting={
          page === pages.runs
            ? jobs.filter((j) => j.ready && !active(j)).length
            : page === pages.talks
              ? needs + answersReady
              : source.filter(calling).length
        }
        tabs={tabs.map((t) => ({
          key: t.key,
          url: t.url,
          title: t.title,
          number: t.number,
          loading: t.loading,
          state: t.state,
          news: feed.changes?.[t.url]?.unseen ?? t.news,
          job: runs.running(t.url),
          asking: tally(questions.of(t.url)).open,
          answers: tally(questions.of(t.url)).answered.length,
          needs: tally(questions.of(t.url)).needs.length,
          author: authorOf(t),
        }))}
        go={go}
        close={close}
        open={() => modal('open')}
        settings={() => modal('settings')}
        tray={
          <RunsTray
            jobs={jobs}
            actions={actions}
            all={() => navigate(pages.runs)}
            questions={questions}
            converse={converse}
            agents={setup.agents}
          />
        }
      />
      <Activity mode={at ? 'hidden' : 'visible'}>
        <div className="home">
          <Rail
            setup={setup}
            page={page}
            go={navigate}
            counts={railCounts(all, inbox, dismissed.size, running, needs + answersReady + asked.failed.length)}
            news={{
              [pages.inbox]: inbox.some(calling),
              [pages.mine]: all.some((r) => r.mine && calling(r)),
              [pages.talks]: needs > 0,
            }}
            repositories={[...repositories]
              .sort((a, b) => b[1] - a[1] || a[0].localeCompare(b[0]))
              .slice(0, 12)}
            repository={(name) => filterTo(pages.inbox, 'All', name)}
            modal={modal}
            theme={theme}
            change={(theme) => prefer({ theme })}
          />
          <main className="dashboard">
            <header className="mast">
              <h1>{page}</h1>
              {page !== pages.runs && (
                <Brief
                  rows={source}
                  runs={runs}
                  page={page}
                  talks={questions.talks}
                  filter={(name) => filterTo(page, name)}
                  tray={() => navigate(pages.runs)}
                  conversations={() => navigate(pages.talks)}
                />
              )}
            </header>
            {![pages.runs, pages.talks].includes(page as any) && (
              <WaitingForYou
                talks={questions.talks}
                agents={setup.agents}
                folded={!!view.collapsed?.includes('waiting')}
                fold={(folded) =>
                  arrange({
                    ...view,
                    collapsed: [
                      ...(view.collapsed ?? []).filter((k) => k !== 'waiting'),
                      ...(folded ? ['waiting'] : []),
                    ],
                  })
                }
                open={converse}
              />
            )}
            {page === pages.runs ? (
              <RunsPage
                jobs={jobs}
                actions={actions}
                max={setup.settings.concurrency}
                settings={() => modal('settings')}
              />
            ) : page === pages.talks ? (
              <Suspense fallback={<Loading text="Opening your conversations…" />}>
                <ConversationsPage
                  setup={setup}
                  questions={questions}
                  chat={general}
                  open={setGeneral}
                  converse={converse}
                  prefer={prefer}
                />
              </Suspense>
            ) : (
              <ReviewList
                page={page}
                rows={source}
                runs={runs}
                view={view}
                arrange={arrange}
                feed={feed}
                busy={busy}
                synced={synced}
                opening={opening}
                rules={rules}
                restricted={
                  restricted
                    ? {
                        label: rules?.policies
                          ? 'Repository filters'
                          : rules?.include != null
                            ? `Only ${rules.include.length} ${rules.include.length === 1 ? 'repository' : 'repositories'}`
                            : `${rules?.exclude?.length} hidden ${rules?.exclude?.length === 1 ? 'repository' : 'repositories'}`,
                        edit: () => modal('repositories'),
                      }
                    : undefined
                }
                open={show}
                openJob={openJob}
                track={track}
                run={run}
                save={save}
                dismiss={dismiss}
                seen={seen}
                changed={changed}
                refresh={() => void refresh()}
                discarded={() => void refresh(false)}
                settings={() => modal(page === pages.inbox ? 'repositories' : 'settings')}
                request={request}
              />
            )}
          </main>
        </div>
      </Activity>
      {tabs.map((t) => (
        <Activity key={t.key} mode={at === t.key ? 'visible' : 'hidden'}>
          {t.view ? (
            <Suspense fallback={<Loading text="Opening review tools…" />}>
              <Cockpit
                initial={t.view}
                url={t.url}
                setup={setup}
                jobs={jobs}
                runs={runs}
                questions={questions}
                conversation={t.conversation}
                track={track}
                retry={configure}
                markSeen={markSeen}
                stamp={stamp}
                close={() => close(t.key)}
                run={run}
                settings={() => modal('sources')}
                prefer={prefer}
                confirmed={changed}
                observed={(v) => {
                  const pr = v.session.pull_request
                  if (v.capabilities?.remote)
                    patch(t.key, {
                      title: pr.title,
                      state: stateOf(pr.status, pr.is_draft),
                      news: v.changes?.unseen,
                    })
                  keepChanges(t.url, v.changes)
                }}
                everywhere={() => navigate(pages.talks)}
                front={() => void open(t.url, { title: t.title }).catch(report)}
              />
            </Suspense>
          ) : (
            <div className="opening">
              <Loading text={`Opening ${t.title}…`} />
            </div>
          )}
        </Activity>
      ))}
      {dialog === 'open' && (
        <OpenDialog
          setup={setup}
          close={shut}
          open={async (address) => {
            await open(address)
          }}
          queue={run}
        />
      )}
      {dialog === 'shortcuts' && <Shortcuts close={shut} />}
      {['run', 'run-sources'].includes(dialog) && (
        <ReviewDialog
          setup={setup}
          targets={targets}
          previous={previous}
          close={shut}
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
          update={(s, subscriptionsChanged) => {
            setSetup(s)
            void refresh(false)
            if (
              s.settings.refresh_minutes > 0 &&
              (subscriptionsChanged || s.projects.join('\n') !== setup.projects.join('\n'))
            )
              void refresh()
          }}
          close={dialog === 'run-sources' ? () => modal('run') : shut}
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
      {leftovers > 0 && !dialog && <PathRepair count={leftovers} close={() => setLeftovers(0)} />}
      <TextMenu />
      <Toast />
    </div>
  )
}

createRoot(document.getElementById('root')!).render(<App />)
