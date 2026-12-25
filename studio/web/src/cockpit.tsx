import { useEffect, useMemo, useRef, useState } from 'react'
import {
  AlignLeft,
  ArrowDown,
  ArrowUp,
  Bookmark,
  BookOpenText,
  Braces,
  ChevronDown,
  ChevronRight,
  ChevronsUpDown,
  Columns2,
  ExternalLink,
  FileText,
  Files,
  Grip,
  History,
  Info,
  LayoutPanelLeft,
  Link,
  MessageSquare,
  PanelLeft,
  PanelRight,
  Plus,
  RefreshCw,
  RotateCcw,
  Search,
  Send,
  Sparkles,
  SquareSplitHorizontal,
  FileCode2,
  TriangleAlert,
  WrapText,
  X,
} from './icons'
import {
  api,
  external,
  nameOf,
  notify,
  pretty,
  report,
  short,
  sourceLink,
  useInputs,
  type Anchor,
  type Changes,
  type Chat,
  type Comment,
  type Diff,
  type Job,
  type Mode,
  type Run,
  type Setup,
  type View,
} from './api'
import { About } from './about'
import { annotationTitle, authorKind, lines, tone, type InlineThread, type Surface } from './annotations'
import { Assistant, ProofDialog, type Proof } from './assistant'
import {
  attentionFilter,
  buckets,
  classify,
  needed,
  useAttentionTime,
  type Bucket,
  type Judgment,
} from './attention'
import { ChangeStream } from './change-stream'
import { ActivityFeed, Since, unseen } from './changes'
import { AiStatus } from './coverage'
import { Confirm, type QueueTarget } from './dialogs'
import { Card, commentsFor, Composer, type CardActions, type Write } from './discussions'
import { Editor, type StreamSize } from './editor'
import { Explorer } from './explorer'
import { layouts, useReviewLayout } from './layout'
import { LiveState, useLiveReview } from './live-review'
import { Mentions, useDirectory } from './mentions'
import { Panel } from './menu'
import { blank, notebookFor, written } from './notebook'
import { FloatingStack, Notes } from './notes'
import { Face } from './people'
import { RunLimits, when } from './progress'
import { Submission } from './publication'
import { Versions, type VersionMark } from './ruler'
import type { Runs } from './runs'
import { reviewersOf, SignOff, VoteLabel } from './signoff'
import { Separator } from './split'
import { PrStatus, stateOf, usePrActions, type StateResult } from './status'
import { ThreadDecisions } from './thread-decisions'
import { Empty, Loading, Modal } from './ui'

type Props = {
  url: string
  initial: View
  setup: Setup
  jobs: Job[]
  runs: Runs
  track: (id: string) => void
  retry: (job: Job) => void
  markSeen: (id: string) => void
  stamp: number
  close: () => void
  run: (targets: QueueTarget[], previous?: string) => void
  settings: () => void
  /** Azure confirmed a new status for this pull request. */
  confirmed: (result: StateResult) => void
  /** What this review shows now, for its tab and the lists. */
  observed: (view: View) => void
}
const votes: Record<string, [string, number]> = {
  approve: ['Approve', 10],
  approve_with_suggestions: ['Approve with suggestions', 5],
  wait_for_author: ['Wait for author', -5],
  reject: ['Reject', -10],
  no_vote: ['Reset vote', 0],
}
const modes: Record<Mode, [string, any]> = {
  split: ['Side by side', Columns2],
  inline: ['Inline', AlignLeft],
  code: ['Code', Braces],
  preview: ['Rendered', BookOpenText],
  both: ['Raw + rendered', SquareSplitHorizontal],
}
const closed = ['closed', 'fixed', 'wont_fix', 'by_design']
const emptyMarkers: Comment[] = []
const panels = ['Discuss', 'Agent', 'Activity', 'Details']
const clean = (s: string) => s?.replace(/^refs\/heads\//, '')
const isMarkdown = (path: string) => /\.(md|markdown|mdown|mdx)$/i.test(path)
const fileDir = (path: string) => path.substring(0, path.lastIndexOf('/')) || '/'
const normalized = (path?: string) => path?.replaceAll('\\', '/').replace(/^(?:\.\/|\/)+/, '')
const compareLines = (a: Comment, b: Comment) =>
  (a.start || 0) - (b.start || 0) || a.side.localeCompare(b.side) || a.id.localeCompare(b.id)

export default function Cockpit({
  url,
  initial,
  setup,
  jobs,
  runs: ai,
  close,
  stamp,
  run,
  settings,
  track,
  retry,
  markSeen,
  confirmed,
  observed,
}: Props) {
  // Other open reviews keep their pages. Look things up here, not in the document.
  const root = useRef<HTMLElement>(null)
  const [view, setView] = useState<View>(initial),
    [error, fail] = useState(''),
    [loaded, pair] = useState<{ key: string; diff: Diff }>(),
    [diffError, broke] = useState('')
  const [history, iterations] = useState<any[]>([]),
    [from, base] = useState<number>(),
    [to, dest] = useState<number>(),
    [historicalFiles, setChanges] = useState<any[]>()
  const [positions, setPositions] = useState<any[]>()

  // How far into the change history this visit got.
  const visit = useRef({ since: 0, view, observed })
  visit.current.view = view
  visit.current.observed = observed
  const witnessed = () => {
    const { since, view } = visit.current
    // Flicking past a tab isn't reading it.
    return view.changes?.unseen && since && Date.now() - since > 4000 ? view.changes.seq : undefined
  }
  const presentation = useReviewLayout(url, view, from, to, witnessed)
  const diff = loaded?.key === presentation.key ? loaded.diff : undefined
  const { file, layout, panes, options } = presentation
  const continuous = !!panes.continuous && !initial.document
  const [streamTarget, pointTo] = useState<{ path: string }>()
  const reader = continuous ? (panes.streamReader ?? {}) : presentation.reader
  const updateReader: typeof presentation.updateReader = (change, path) =>
    continuous ? options({ streamReader: { ...reader, ...change } }) : presentation.updateReader(change, path)
  const { width, treeWidth, left = true, right = true, fileOnly = false } = panes
  const {
    mode = continuous ? 'split' : isMarkdown(file) ? 'both' : initial.document ? 'code' : 'split',
    wrap = !continuous && (isMarkdown(file) || initial.document),
    hidden = continuous,
  } = reader
  const inspect = (right: boolean) => options({ right }),
    tree = (left: boolean) => options({ left }),
    only = (fileOnly: boolean) => options({ fileOnly })
  const [authors, showAuthors] = useState('Everyone')
  const [panel, tab] = useState(initial.reportId ? 'Agent' : 'Discuss'),
    [discussionFilter, filterBy] = useState(initial.capabilities?.remote ? attentionFilter : 'All'),
    [selection, select] = useState<Anchor>(),
    [creating, compose] = useState(false)
  const [chosen, focus] = useState(''),
    [text, search] = useState(''),
    [collapsed, toggle] = useState<string[]>([])
  const [fileFilter, filterFiles] = useState('All')
  const [reveal, showInline] = useState<string>()
  const [hovered, highlight] = useState<string[]>([])
  const directory = useDirectory(view)
  const [jump, requestJump] = useState<string>()
  const [original, openOriginal] = useState<{ id: string; iteration: number; file: string }>()
  const sourceHover = useRef(false)
  const hoverTimer = useRef<number | undefined>(undefined)
  const notebook = notebookFor(url)
  const composing = useRef(blank(''))
  const lifted = useRef(new Set<string>())
  const [marking, setMarking] = useState('')
  const [chat, ask] = useState<Chat>(),
    [proof, showProof] = useState<Proof>(),
    [busy, wait] = useState(false),
    [preview, submitPreview] = useState<any>(),
    [vote, voting] = useState('')
  const [runs, setRuns] = useState<Run[]>([]),
    [chosenRun, pickRun] = useState(initial.reportId || ''),
    [board, setBoard] = useState<any>(),
    [rev, bump] = useState(0),
    [checks, setChecks] = useState<any>()
  const [voteRevision, startVote] = useState(0),
    [warning, setWarning] = useState(initial.warning),
    [grading, grade] = useState<Comment>()
  const s = view.session,
    pr = s.pull_request,
    local = !view.capabilities?.remote,
    doc = view.document,
    title: string = pr.title,
    me: string | undefined = s.local_identity?.id,
    org: string | undefined = local ? undefined : s.provider.organization
  const working = ai.running(url),
    latest = ai.latest(url)
  useInputs(() => {
    if (!initial.reportId) return
    pickRun(initial.reportId)
    tab('Agent')
    inspect(true)
    focus('')
  }, [initial])
  const historic = !!to && to !== s.iteration.id,
    compare = !!from || historic
  const triage = !local && !compare && panel === 'Discuss'
  const attentionMode = discussionFilter === attentionFilter || Object.hasOwn(buckets, discussionFilter)
  const filter = panel !== 'Discuss' || (!triage && attentionMode) ? 'All' : discussionFilter
  const files: any[] = compare ? historicalFiles || [] : s.files || []
  const paths = useMemo(() => {
    const aliases = new Map<string, string>()
    const order = new Map<string, number>()
    for (const f of files) {
      const old = normalized(f.original_path)
      if (old) aliases.set(old, f.path)
    }
    // A new file at a previous name takes precedence over a rename alias.
    for (const f of files) {
      aliases.set(normalized(f.path)!, f.path)
      order.set(f.path, order.size)
    }
    return {
      resolve: (path?: string) => aliases.get(normalized(path) || ''),
      index: (path?: string) => order.get(path || '') ?? Infinity,
    }
  }, [files])
  const selectedRun = chosenRun
    ? runs.find((r) => r.id === chosenRun)
    : runs.find((r) => r.completed) || runs[0]
  const runId = selectedRun?.id
  const { deck, update } = presentation.cards(panel, runId)
  const minimized = new Set(deck.minimized ?? []),
    pinned = new Set(deck.pinned ?? [])
  const selectedJob = runId ? jobs.find((job) => job.run === runId) : undefined
  // Work in progress always comes first. The run being read in Agent only takes
  // this place when nothing is running.
  const progressJob = working || (panel === 'Agent' && selectedJob) || latest
  const acknowledged = useRef<string>('')
  useEffect(() => {
    if (
      !runId ||
      board?.report?.run_id !== runId ||
      initial.reportId !== runId ||
      panel !== 'Agent' ||
      !right ||
      chat ||
      acknowledged.current === runId
    )
      return
    if (jobs.some((j) => j.run === runId && j.ready)) {
      acknowledged.current = runId
      markSeen(runId)
    }
  }, [runId, board, initial.reportId, panel, right, chat, jobs])

  const install = (v: View) => setView((prev) => (prev.session.revision > v.session.revision ? prev : v))
  const liveReview = useLiveReview(url, view, setup.settings, busy, install)
  const load = async () => {
    try {
      const v = await api('session', { url, revision: doc ? undefined : s.revision })
      fail('')
      if (!v.unchanged && (v.session.revision !== s.revision || v.comparison !== view.comparison)) install(v)
    } catch (e: any) {
      fail(e.message)
    }
  }
  useEffect(() => {
    const tick = setInterval(() => {
      if (!document.hidden) void load()
    }, 5000)
    return () => clearInterval(tick)
  }, [url, s.revision])
  useInputs(() => {
    if (stamp) void load()
  }, [stamp])
  useEffect(() => {
    visit.current.observed(view)
  }, [view])
  async function markChanges(through: number) {
    const changes = await api<Changes>('changes_seen', { url, through })
    setView((old) => ({ ...old, changes }))
    visit.current.observed({ ...visit.current.view, changes })
  }
  useEffect(() => {
    // Something else may have synced this review while another tab was in front.
    if (visit.current.since) void load()
    visit.current.since = Date.now()
    return () => {
      clearTimeout(hoverTimer.current)
      showInline(undefined)
      const through = witnessed()
      if (through != null) markChanges(through).catch(report)
    }
  }, [url])
  useEffect(() => {
    const refreshKey = () => {
      if (!busy) void refresh()
    }
    window.addEventListener('studio-refresh', refreshKey)
    return () => window.removeEventListener('studio-refresh', refreshKey)
  }, [busy])
  useInputs(
    (current) => {
      api<Run[]>('runs', { url })
        .then((data) => {
          if (current()) setRuns(data)
        })
        .catch(report)
    },
    [url, stamp, s.assessments?.length, view.comparison, rev, working?.run, working?.state],
  )
  useInputs(
    (current) => {
      setBoard(undefined)
      if (!runId) return
      api('report', { url, id: runId })
        .then((b) => {
          if (current()) setBoard(b)
        })
        .catch(report)
    },
    [runId, selectedRun?.completed, rev],
  )
  useInputs(
    (current) => {
      const map = new Map<number, any>()
      for (const item of [...s.review.iterations, s.iteration]) if (item.id) map.set(item.id, item)
      iterations([...map.values()].sort((a, b) => a.id - b.id))
      if (!local && map.size < s.iteration.id)
        api('iterations', { url })
          .then((data) => {
            if (!current()) return
            iterations(data.filter((i: any) => i.id <= s.iteration.id))
            load()
          })
          .catch(report)
    },
    [s.iteration.id, s.iteration.source_commit],
  )
  useInputs(
    (current) => {
      setPositions(undefined)
      pointTo(undefined)
      setChanges(undefined)
      requestJump(undefined)
      focus('')
      showInline(undefined)
      highlight([])
      leave()
      if (file && !continuous) resume(file)
      if (!compare) return
      api('files', { url, from, to })
        .then((v) => {
          if (current()) setChanges(v)
        })
        .catch((e) => {
          if (!current()) return
          report(e)
          setChanges([])
        })
      if (!local)
        api('positions', { url, from, to })
          .then((v) => {
            if (current()) setPositions(v)
          })
          .catch((e) => {
            if (current()) report(e)
          })
    },
    [from, to, s.iteration.source_commit, s.iteration.target_commit],
  )
  useEffect(() => {
    if (compare && !historicalFiles) return
    if (original && original.iteration === to && historicalFiles) {
      const target = paths.resolve(original.file)
      if (target) {
        choose(target)
        updateReader({ mode: 'split', hidden: false }, target)
        focus(original.id)
        requestJump(original.id)
      } else notify('The original path is unavailable in this comparison.')
      openOriginal(undefined)
      return
    }
    if (!files.some((f) => f.path === file)) choose(files[0]?.path || '')
  }, [s.iteration.source_commit, historicalFiles, compare, original, to, file])
  const available = files.some((f) => f.path === file)
  useInputs(
    (current) => {
      pair(undefined)
      if (!file || !available || continuous) return
      broke('')
      api<Diff>('diff', { url, file, from, to })
        .then((d) => {
          if (current()) pair({ key: presentation.key, diff: d })
        })
        .catch((e) => {
          if (current()) broke(e.message)
        })
    },
    [
      url,
      file,
      from,
      to,
      available,
      presentation.key,
      continuous,
      s.iteration.source_commit,
      s.iteration.target_commit,
    ],
  )
  // An unsaved comment waits in its file. Leaving puts it away; coming back
  // opens it on the same lines, or on the whole file if those lines changed.
  function leave() {
    if (!written(composing.current)) notebook.files.delete(composing.current.file)
    select(undefined)
    compose(false)
  }
  function resume(path: string) {
    const note = notebook.files.get(path)
    if (!written(note) || historic) return
    composing.current = note!
    select(
      note!.commit === s.iteration.source_commit && note!.comparison === presentation.comparison
        ? note!.anchor
        : undefined,
    )
    compose(true)
    if (!note!.anchor) inspect(true)
  }
  function choose(path: string, scrollToFile = true) {
    if (continuous && scrollToFile) pointTo({ path })
    if (path === file) return
    presentation.choose(path)
    pair(undefined)
    focus('')
    showInline(undefined)
    requestJump(undefined)
    highlight([])
    lifted.current.clear()
    leave()
    if (scrollToFile) resume(path)
  }
  function changeFlow(value: boolean, path = file) {
    if (creating) return
    if (path !== file) choose(path, false)
    pointTo(undefined)
    select(undefined)
    highlight([])
    requestJump(undefined)
    options({ continuous: value })
  }
  const comments = useMemo<Comment[]>(() => {
    const all = commentsFor(view, compare ? positions : undefined, to)
    const links = new Map<string, Pick<Comment, 'finding' | 'roles' | 'profile' | 'run'>>()
    for (const r of runs)
      for (const [finding, origin] of Object.entries(r.origins)) {
        if (origin.draft)
          links.set(origin.draft, { finding, run: r.id, roles: origin.roles, profile: r.profile })
      }
    for (const item of all) {
      if (item.kind === 'draft' && item.raw.thread_id && !item.file) {
        // Reply/status drafts point at an existing thread, not a new Azure anchor.
        const thread = all.find((c) => c.id === `thread:${item.raw.thread_id}`)
        if (thread) {
          item.file = thread.file
        }
        if (thread && !thread.stale) {
          const { file, side, start, end, col_start, col_end } = thread
          Object.assign(item, { file, side, start, end, col_start, col_end })
        }
      }
      const key = item.kind === 'draft' ? item.id : item.draftId
      if (!key) continue
      const op = s.draft_operations[key]
      if (links.has(key)) Object.assign(item, links.get(key))
      else if (op?.origin?.client_id === 'powerreviewer' && runs.some((r) => r.id === op.origin.execution_id))
        item.run = op.origin.execution_id
    }
    return all
  }, [view, runs, positions, compare, to])
  const findings = useMemo<Comment[]>(
    () =>
      board?.report?.run_id === runId
        ? board?.report?.findings?.map((f: any) => ({
            id: `${runId}:${f.id}`,
            kind: 'finding',
            run: runId,
            finding: f.id,
            title: f.concern.title,
            author: board.status.run.reviewer,
            raw: f,
            private: f.private,
            roles: selectedRun?.origins[f.id]?.roles,
            profile: selectedRun?.profile,
            draftId: selectedRun?.origins[f.id]?.draft,
            body: `${f.concern.condition} ${f.concern.claim} ${f.concern.impact}\n\n${f.concern.recommendation}`,
            ai: true,
            status: f.state,
            when: board.status.run.started,
            file: doc ? s.files[0].path : f.concern.location.resource,
            start: f.concern.location.start,
            end: f.concern.location.end,
            side: doc ? 'right' : f.concern.location.aspect || 'right',
            stale: doc ? board.version !== s.iteration.source_commit : board.version !== view.comparison,
          })) || []
        : [],
    [board, selectedRun, view.comparison, s.iteration.source_commit],
  )
  const drafts = comments.filter((c) => c.kind === 'draft'),
    pending = drafts.filter((c) => c.status === 'pending')
  const judgments = useMemo(() => {
    const result = new Map<number, Judgment>()
    if (!compare)
      for (const run of runs) {
        if (run.version !== view.comparison) continue
        for (const row of run.judgments ?? [])
          if (!result.has(row.thread_id)) result.set(row.thread_id, { ...row, run: run.id })
      }
    return result
  }, [runs, view.comparison, compare])
  const attentionTime = useAttentionTime(presentation.attention)
  const attention = useMemo(
    () =>
      !local && !compare
        ? classify(view, comments, judgments, presentation.attention, attentionTime)
        : new Map(),
    [local, compare, view, comments, judgments, presentation.attention, attentionTime],
  )
  const news = useMemo(() => unseen(view.changes), [view.changes])
  const fresh = useMemo(() => {
    const result = new Map<number, Set<number>>()
    for (const c of news)
      if (c.thread && c.comment && ['thread', 'reply', 'edited'].includes(c.kind))
        result.set(c.thread, (result.get(c.thread) ?? new Set()).add(c.comment))
    return result
  }, [news])
  const leftOff = Number(news.find((c) => c.kind === 'pushed')?.from) || undefined
  function originalIteration(c: Comment): number | undefined {
    if (doc) return
    const n =
      c.kind === 'finding'
        ? Number(selectedRun?.iteration)
        : c.kind === 'thread'
          ? c.raw.tracking?.original_iteration
          : c.raw.anchor?.iteration ||
            history.find((i) => i.source_commit && i.source_commit === c.raw.reviewed_commit)?.id
    return n > 0 && n < s.iteration.id && history.some((i) => i.id === n) ? n : undefined
  }
  const toDisplay = useMemo(
    () =>
      (panel === 'Agent' ? findings : comments).map((c) => {
        const path =
          c.kind === 'draft' && historic && originalIteration(c) === to ? c.raw.anchor?.file || c.file : c.file
        const atOrigin = c.kind !== 'thread' && historic && !from && originalIteration(c) === to
        return { ...c, file: paths.resolve(path) || normalized(path), atOrigin }
      }),
    [panel, findings, comments, paths, historic, from, to, history, selectedRun?.iteration],
  )
  const anchored = useMemo(() => {
    const map = new Map<string, Comment[]>()
    const available = toDisplay
      .filter((c) => {
        if (!c.file || !c.start) return false
        if (c.atOrigin) return true
        if (c.stale) return false
        if (c.kind === 'thread') return !compare || !!positions
        if (historic) return false
        return c.side !== 'left' || (c.raw.base_iteration || undefined) === from
      })
      .sort(compareLines)
    for (const c of available) {
      const list = map.get(c.file!) ?? []
      list.push({ ...c, ordinal: list.length + 1 })
      map.set(c.file!, list)
    }
    return map
  }, [toDisplay, historic, from, positions, compare])
  const inFile = useMemo(() => anchored.get(file) ?? [], [anchored, file])
  const byId = useMemo(() => new Map(inFile.map((c) => [c.id, c])), [inFile])
  const matchesAuthor = (c: Comment) => {
    const kind = authorKind(c)
    if (authors === 'People') return kind === 'you' || kind === 'person'
    if (authors === 'AI') return kind === 'reviewer' || kind === 'external_ai'
    if (authors === 'PowerReviewer') return kind === 'reviewer'
    if (authors === 'External AI') return kind === 'external_ai'
    if (authors === 'You') return kind === 'you'
    if (authors === 'Automation') return kind === 'automation' || kind === 'system'
    return authors === 'Everyone' || kind === 'unknown'
  }
  const scope = triage ? toDisplay.filter((c) => (!fileOnly || c.file === file) && matchesAuthor(c)) : []
  const attentionCount = scope.filter((c) => needed(attention.get(c.id))).length
  const countOf = (bucket: Bucket) => scope.filter((c) => attention.get(c.id)?.bucket === bucket).length
  const filtered = useMemo(
    () =>
      toDisplay
        .filter(
          (c) =>
            matchesAuthor(c) &&
            (filter === 'All' ||
              (filter === attentionFilter && needed(attention.get(c.id))) ||
              (triage && attention.get(c.id)?.bucket === filter) ||
              (filter === 'Drafts' && c.kind === 'draft') ||
              (filter === 'To me' && c.toMe) ||
              (filter === 'Other replies' && c.unread && !c.toMe) ||
              (filter === 'Resolved' && closed.includes(c.status)) ||
              (filter === 'My threads' && c.kind === 'thread' && c.mine) ||
              (filter === 'My comments' &&
                (c.kind === 'draft'
                  ? !c.ai && ['comment', 'reply'].includes(c.raw.operation_type)
                  : c.kind === 'thread' &&
                    c.raw.comments.some(
                      (m: any) => !m.is_deleted && me && m.author.id?.toLowerCase() === me.toLowerCase(),
                    ))) ||
              (filter === 'My resolved' && c.mine && closed.includes(c.status)) ||
              (filter === 'Won’t fix' && c.status === 'wont_fix') ||
              (filter === 'Unresolved' && ['active', 'pending'].includes(c.status) && c.kind === 'thread') ||
              (filter === 'Approved' && c.status === 'pending' && c.kind === 'draft')),
          // Navigation must keep the same order after a jump changes the selected file.
          // Otherwise Next can loop over the first two files and strand later comments.
        )
        .sort(
          (a, b) =>
            paths.index(a.file) - paths.index(b.file) || (a.file && a.file === b.file ? compareLines(a, b) : 0),
        ),
    [toDisplay, paths, authors, filter, me, attention, triage],
  )
  const currentFile = filtered.filter((c) => c.file === file)
  const visible = fileOnly ? currentFile : filtered
  const visibleIds = new Set(visible.map((c) => c.id))
  const markers = useMemo(() => {
    const ids = new Set(filtered.map((c) => c.id))
    return new Map([...anchored].map(([path, items]) => [path, items.filter((c) => ids.has(c.id))]))
  }, [anchored, filtered])
  const eligible = useMemo(() => markers.get(file) ?? [], [markers, file])
  const counts = useMemo(() => {
    const all = new Map<string, number>()
    for (const c of filtered) if (c.file) all.set(c.file, (all.get(c.file) ?? 0) + 1)
    return all
  }, [filtered])
  const freshFiles = new Set(
    toDisplay.flatMap((c) => (c.kind === 'thread' && c.file && fresh.has(c.raw.id) ? [c.file] : [])),
  )
  const agentNotes = panel === 'Agent' && ['Everyone', 'AI', 'PowerReviewer'].includes(authors)
  const fileThreads =
    fileOnly && agentNotes
      ? new Set(
          comments.filter((c) => c.kind === 'thread' && paths.resolve(c.file) === file).map((c) => c.raw.id),
        )
      : undefined
  const showDecisions =
    agentNotes && board?.report?.thread_reviews?.some((r: any) => !fileThreads || fileThreads.has(r.thread_id))
  const focused = visibleIds.has(chosen) ? byId.get(chosen) : undefined
  const reviewed = new Set<string>(s.review.reviewed_files)
  const changed = new Set<string>(s.review.changed_since_review)
  const floats = Object.fromEntries(Object.entries(deck.floats || {}).filter(([id]) => visibleIds.has(id)))
  const stacked = deck.stack ?? (layout === 'floating' ? toDisplay.map((c) => c.id) : [])
  const stack = stacked.filter((id) => visibleIds.has(id) && !floats[id])
  const onPage = eligible.filter((c) => {
    if (floats[c.id] || stack.includes(c.id) || (c.side === 'left' && mode !== 'split' && !diff?.right.missing))
      return false
    const choice = deck.inline?.[c.id]?.surface
    return choice ? choice !== 'panel' : layout === 'inline'
  })
  const expandedIds = new Set(onPage.map((c) => c.id))
  function minimize(id: string, value: boolean) {
    const next = new Set(minimized)
    if (value) next.add(id)
    else next.delete(id)
    update({ minimized: [...next] })
  }
  function placeAll(inline: boolean) {
    const targets = inline ? eligible : visible
    if (inline && targets.some((c) => c.side === 'left') && !diff?.right.missing)
      updateReader({ mode: 'split' })
    showInline(undefined)
    const ids = new Set(targets.map((c) => c.id))
    update((old) => {
      const floats = { ...old.floats },
        places = { ...old.inline }
      for (const id of ids) {
        delete floats[id]
        if (inline) places[id] = { surface: mode === 'preview' ? 'preview' : 'source' }
        else delete places[id]
      }
      const rest = stacked.filter((id) => !ids.has(id))
      return {
        ...old,
        floats,
        inline: places,
        stack: inline ? rest : [...rest, ...ids],
        minimized: inline ? old.minimized?.filter((id) => !ids.has(id)) : old.minimized,
      }
    })
  }
  function dock(id: string) {
    update((old) => {
      const locations = { ...old.floats }
      delete locations[id]
      return {
        ...old,
        floats: locations,
        pinned: old.pinned?.filter((k) => k !== id),
        stack: stacked.filter((k) => k !== id),
        inline: { ...old.inline, [id]: { surface: 'panel' } },
      }
    })
  }
  function selectPanel(name: string) {
    if (name !== panel) {
      showInline(undefined)
      showAuthors('Everyone')
      highlight([])
      focus('')
    }
    tab(name)
    inspect(true)
    ask(undefined)
    // A comment being written in the code stays open beside any panel. One in
    // the panel itself is put away with it, and comes back with it.
    if (creating && !selection && !['Discuss', 'Agent'].includes(name)) leave()
    if (!creating && name === 'Discuss') resume(file)
  }
  function talk(c: Chat) {
    inspect(true)
    ask({
      ...c,
      commit: historic ? history.find((i) => i.id === to)?.source_commit : s.iteration.source_commit,
      basis: from,
      destination: compare ? to || s.iteration.id : undefined,
      historical: historic,
    })
  }
  function navigate(c: Comment) {
    // Selecting an old or file-level card must still advance traversal, even if
    // this comparison has no line to reveal for it.
    const selectCard = (jumpToSource: boolean) => {
      focus(c.id)
      highlight([])
      requestJump(jumpToSource && c.start ? c.id : undefined)
      inspect(true)
      requestAnimationFrame(() => {
        const card = root.current?.querySelector(`[data-comment="${CSS.escape(c.id)}"]`)
        if (!card?.closest('.inline-thread')) card?.scrollIntoView({ block: 'nearest' })
        root.current?.querySelector('.file.chosen')?.scrollIntoView({ block: 'nearest' })
      })
    }
    if (c.file) {
      const target = paths.resolve(c.file)
      if (c.stale && !c.atOrigin) {
        selectCard(false)
        notify(
          originalIteration(c)
            ? 'Use Open original iteration to see the earlier source.'
            : 'The original comparison for this annotation is unavailable.',
        )
        return
      }
      if (!target) {
        selectCard(false)
        notify('This path is not part of the selected comparison.')
        return
      }
      choose(target)
      if (c.side === 'left')
        updateReader(continuous ? { mode: 'split' } : { mode: 'split', hidden: false }, target)
      else if (c.start && !continuous) updateReader({ hidden: false }, target)
      if (text && !target.toLowerCase().includes(text.toLowerCase())) search('')
      if (
        (fileFilter === 'Unreviewed' && reviewed.has(target)) ||
        (fileFilter === 'Changed' && !changed.has(target))
      )
        filterFiles('All')
      if (collapsed.includes(fileDir(target))) toggle((old) => old.filter((dir) => dir !== fileDir(target)))
    }
    selectCard(true)
  }
  /** Open one Azure discussion, from the change strip or the activity list. */
  function openThread(id: number) {
    const target = comments.find((c) => c.id === `thread:${id}`)
    if (!target) return notify('Return to the latest comparison to view this discussion.')
    selectPanel('Discuss')
    filterBy('All')
    showAuthors('Everyone')
    const path = paths.resolve(target.file)
    if (!path || path !== file) only(false)
    presentation.cards('Discuss', undefined, path).update((old) => ({
      ...old,
      minimized: old.minimized?.filter((k) => k !== target.id),
      replies: { ...old.replies, [target.id]: true },
      inline: layout === 'markers' ? { ...old.inline, [target.id]: { surface: 'source' } } : old.inline,
    }))
    navigate(target)
  }
  const showVersions = (a: number | undefined, b: number | undefined) => {
    base(a)
    dest(b === s.iteration.id ? undefined : b)
  }
  function next(direction: number) {
    if (!visible.length) return
    const i = visible.findIndex((c) => c.id === chosen)
    const start = currentFile.length ? currentFile : visible
    navigate(
      i < 0
        ? direction > 0
          ? start[0]
          : start[start.length - 1]
        : visible[(i + direction + visible.length) % visible.length],
    )
  }
  useEffect(() => {
    const key = (e: KeyboardEvent) => {
      if (
        !e.altKey ||
        e.ctrlKey ||
        e.metaKey ||
        e.shiftKey ||
        creating ||
        chat ||
        !['Discuss', 'Agent'].includes(panel) ||
        !['ArrowUp', 'ArrowDown'].includes(e.key) ||
        document.querySelector('dialog[open]') ||
        (e.target as HTMLElement).closest?.('textarea:not(.inputarea),input,select')
      )
        return
      e.preventDefault()
      e.stopPropagation()
      next(e.key === 'ArrowUp' ? -1 : 1)
    }
    window.addEventListener('keydown', key, true)
    return () => window.removeEventListener('keydown', key, true)
  })
  function hover(ids: string[], scroll = true) {
    // Monaco dispatches its leave event after React may already have entered
    // the other pane. Only the surface that set a highlight can clear it.
    if (!ids.length && scroll !== sourceHover.current) return
    sourceHover.current = scroll
    clearTimeout(hoverTimer.current)
    highlight((old) => (old.length === ids.length && old.every((id, i) => ids[i] === id) ? old : ids))
    if (!scroll || !ids.length) return
    hoverTimer.current = window.setTimeout(() => {
      const list = root.current?.querySelector('.inspector .comments')
      if (!list || list.querySelector('textarea:focus')) return
      const card = list.querySelector<HTMLElement>('.linked')
      if (!card) return
      const row = card.getBoundingClientRect(),
        bounds = list.getBoundingClientRect()
      if (row.top < bounds.top || row.top >= bounds.bottom - 38) list.scrollTop += row.top - bounds.top - 8
    }, 120)
  }
  function marker(
    id: string,
    surface: Surface = mode === 'preview' ? 'preview' : 'source',
    group?: string[],
    replace?: string,
  ) {
    if (creating) return
    const c = inFile.find((c) => c.id === id)
    if (!c?.start) return
    const talking = ['Discuss', 'Agent'].includes(panel)
    if (layout === 'sidebar' && !expandedIds.has(id) && !replace && group !== undefined) {
      if (!talking) tab('Discuss')
      ask(undefined)
      minimize(id, false)
      navigate(c)
      return
    }
    if (expandedIds.has(id)) {
      dock(id)
      highlight([])
      return
    }
    if (c.side === 'left' && mode !== 'split' && !diff?.right.missing) updateReader({ mode: 'split' })
    if (!talking) tab('Discuss')
    update((old) => {
      const locations = { ...old.floats }
      delete locations[id]
      const places = { ...old.inline, [id]: { surface, group } }
      if (replace) places[replace] = { surface: 'panel' }
      return {
        ...old,
        floats: locations,
        stack: stacked.filter((k) => k !== id),
        minimized: (old.minimized ?? []).filter((k) => k !== id),
        inline: places,
      }
    })
    ask(undefined)
    select(undefined)
    if (!visibleIds.has(c.id)) filterBy('All')
    if (!matchesAuthor(c)) showAuthors('Everyone')
    focus(id)
    showInline(id)
    hover([id])
  }
  async function refresh(loadLatest = false) {
    if (busy) return
    wait(true)
    try {
      const updated = await api<View>('refresh', { url })
      if (loadLatest) {
        base(undefined)
        dest(undefined)
      }
      install(updated)
      liveReview.updated(updated)
      setWarning(updated.warning)
      bump((x) => x + 1)
      notify(updated.warning || 'Review updated', !!updated.warning)
    } catch (e) {
      liveReview.failed(String(e))
      report(e)
    } finally {
      wait(false)
    }
  }
  async function bookmark() {
    const saved = await api('save', { url, value: !view.saved })
    setView((old) => ({ ...old, saved: saved.saved }))
    notify(saved.saved ? 'Saved for later' : 'Removed from saved')
  }
  const write: Write = async (action, args) => {
    try {
      const result = await api('draft', { url, revision: s.revision, action, ...args })
      install(result.view)
      if (['create', 'reply', 'state', 'reaction', 'reanchor', 'restore'].includes(action)) {
        selectPanel('Discuss')
        if (action !== 'create') filterBy('Drafts')
        else if (filter !== attentionFilter) filterBy('All')
        showAuthors('Everyone')
        if (action !== 'create' || !args.file) only(false)
        focus(result.id)
        if (action === 'state' || action === 'reaction')
          notify('Saved as a draft. Approve and submit to apply on Azure.')
        requestAnimationFrame(() =>
          root.current
            ?.querySelector(`[data-comment="${CSS.escape(result.id)}"]`)
            ?.scrollIntoView({ block: 'nearest' }),
        )
      }
      if (action === 'delete') {
        dock(result.id)
        notify(
          'Draft discarded',
          false,
          doc
            ? undefined
            : {
                label: 'Undo',
                run: () => {
                  const { revision } = visit.current.view.session
                  api('draft', { url, revision, action: 'restore', id: result.id })
                    .then((restored) => install(restored.view))
                    .catch(report)
                },
              },
        )
      }
      return true
    } catch (e) {
      report(e)
      load()
      return false
    }
  }
  async function proofFor(c: Comment) {
    let id = c.finding
    if (c.run && !id) {
      const data = await api('report', { url, id: c.run })
      const r = data.report
      const draft = r.drafts[r.receipt?.draft_ids.indexOf(c.id)]
      if (draft?.thread_action) {
        const judgment = r.thread_reviews?.find((t: any) => t.thread_id === c.raw.thread_id)
        showProof({ run: c.run, evidence: judgment?.evidence?.[0] })
        return
      }
      id = draft?.finding
    }
    if (c.run) showProof({ run: c.run, finding: id })
  }
  function detach(c: Comment, x: number, y: number) {
    if (x === -1 && y === -1) {
      dock(c.id)
      return
    }
    if (!floats[c.id]) lifted.current.add(c.id)
    update((old) => {
      const v = { ...old.floats }
      delete v[c.id]
      v[c.id] = [
        Math.max(0, Math.min(1, x / Math.max(1, window.innerWidth - 348))),
        Math.max(0, Math.min(1, (y - 98) / Math.max(1, window.innerHeight - 243))),
      ]
      return {
        ...old,
        floats: v,
        stack: stacked.filter((id) => id !== c.id),
        inline: { ...old.inline, [c.id]: { surface: 'panel' } },
      }
    })
  }
  async function markRead(thread: number, through: number) {
    await api('ack', { url, thread, through })
    await load()
  }
  const actions: CardActions = {
    destination: to || s.iteration.id,
    judgments,
    attention,
    fresh,
    markAttention: (id, mark) => {
      presentation.markAttention(id, mark)
      highlight([])
      if (chosen === id) focus('')
      notify(
        !mark
          ? 'Restored to discussion list'
          : mark.until
            ? 'Reminder saved · See Snoozed'
            : 'Marked reviewed locally · See Done to restore',
      )
    },
    evidence: (run, evidence, locator) => showProof({ run, evidence, locator }),
    historic: (c) => {
      const iteration = originalIteration(c)
      if (!iteration || !c.file) {
        notify('Original iteration unavailable.')
        return
      }
      openOriginal({
        id: c.id,
        iteration,
        file: c.raw.tracking?.original_path || c.raw.anchor?.file || c.raw.file_path || c.file,
      })
      if (to !== iteration || from) setChanges(undefined)
      base(undefined)
      dest(iteration)
    },
    originalIteration,
    collapsed: minimized,
    minimize,
    pinned,
    pin: (id, value) =>
      update((old) => ({
        ...old,
        pinned: value ? [...new Set([...(old.pinned ?? []), id])] : old.pinned?.filter((k) => k !== id),
      })),
    replies: deck.replies ?? {},
    setReplies: (id, value) => update((old) => ({ ...old, replies: { ...old.replies, [id]: value } })),
    mineOnly: filter === 'My comments',
    memory: notebook.cards,
    inline: (c) => marker(c.id),
    hovered,
    hover: (id) => hover(id ? [id] : [], false),
    write,
    view,
    focus: navigate,
    ask: talk,
    proof: (c) => proofFor(c).catch(report),
    detach,
    markRead: (t, m) => markRead(t, m).catch(report),
    rate: grade,
    reanchor:
      !compare && selection
        ? (c) => write('reanchor', { ...selection, id: c.id, commit: s.iteration.source_commit })
        : undefined,
    openDraft: (id) => {
      const linked = comments.find((c) => c.id === id || c.draftId === id)
      if (linked) {
        selectPanel('Discuss')
        filterBy('All')
        only(false)
        navigate(linked)
      } else notify('The original draft was discarded.')
    },
  }
  const prActions = usePrActions((result) => {
    if (result.view) install(result.view)
    confirmed(result)
  })
  const reviewers = reviewersOf(pr.reviewers, me)
  const mine = !local && !!me && pr.author.id?.toLowerCase() === me.toLowerCase()
  const checked = (report: any) => {
    setChecks(report)
    void load()
  }
  const done = s.files.filter((f: any) => reviewed.has(f.path)).length
  const previousReview = changed.has(file) && s.review.checkpoints?.[file]?.iteration
  const mark = async (path: string) => {
    if (compare || marking || !path || doc) return
    setMarking(path)
    try {
      await api('reviewed', { url, file: path, value: !reviewed.has(path), comparison: view.comparison })
    } catch (error) {
      report(error)
    } finally {
      await load()
      setMarking('')
    }
  }
  const checkbox = (path: string, current = false) => (
    <label
      className={'check file-review' + (reviewed.has(path) ? ' done' : '')}
      title={
        compare
          ? 'Return to the latest comparison to update your progress'
          : `${reviewed.has(path) ? 'Mark unreviewed' : 'Mark reviewed'} · Your progress only`
      }
    >
      <input
        type="checkbox"
        aria-label={
          current ? (continuous ? `Mark ${path} reviewed` : 'Current file reviewed') : `Reviewed ${path}`
        }
        checked={reviewed.has(path)}
        disabled={compare || !!marking}
        onChange={() => mark(path)}
      />
      {current && <span>Reviewed</span>}
    </label>
  )
  const start = () => {
    pickRun('')
    run(
      [{ url, title, local, file: doc }],
      selectedRun?.completed && !selectedRun.independent && !selectedRun.parent ? selectedRun.id : undefined,
    )
  }
  const recoverable = !working && latest?.error && !latest.external
  const startReview = () =>
    working ? track(working.id) : recoverable ? (latest!.run ? track(latest!.id) : retry(latest!)) : start()
  const versions = history.length ? history : [s.iteration]
  const marks = useMemo<VersionMark[]>(() => {
    const all = new Map<number, VersionMark>()
    const of = (id: number) => {
      if (!all.has(id)) all.set(id, { id, discussions: 0 })
      return all.get(id)!
    }
    for (const t of s.threads.items)
      if (!t.is_deleted && t.tracking?.original_iteration) of(t.tracking.original_iteration).discussions++
    for (const r of runs) {
      if (!r.completed || !Number(r.iteration)) continue
      const v = of(Number(r.iteration))
      if (v.ai !== 'full') v.ai = jobs.find((j) => j.run === r.id)?.incomplete ? 'partial' : 'full'
    }
    return [...all.values()]
  }, [s.threads.items, runs, jobs])
  const canPublish = !local && !warning && pr.status === 'active' && !historic
  const md = isMarkdown(file)
  function create(current?: Anchor) {
    if (creating) return
    // Text typed earlier in this file moves to the new place instead of being replaced.
    const earlier = notebook.files.get(file)?.text
    composing.current = blank(file, current, s.iteration.source_commit, presentation.comparison)
    composing.current.text = earlier
    notebook.files.set(file, composing.current)
    focus('')
    select(current)
    compose(true)
    if (!current?.start) {
      tab('Discuss')
      inspect(true)
      ask(undefined)
    }
    if (!current?.file) only(false)
  }
  const composer = creating && (
    <Composer
      key={composing.current.id}
      memory={composing.current}
      hint={
        composing.current.anchor?.start && !selection
          ? 'The lines you picked are different now. This will be a comment on the file.'
          : undefined
      }
      anchor={selection || { file }}
      commit={s.iteration.source_commit}
      base={from}
      write={write}
      close={() => {
        composing.current.text = undefined
        leave()
      }}
      local={doc}
    />
  )
  const threads: InlineThread[] = []
  if (creating && selection) {
    threads.push({
      id: 'compose',
      line: selection.end,
      side: selection.side,
      surface: selection.origin || 'source',
      body: composer,
      reveal: true,
    })
  }
  for (const expanded of onPage) {
    const inline = deck.inline?.[expanded.id]
    const surface = inline?.surface === 'preview' || mode === 'preview' ? 'preview' : 'source'
    const same = eligible.filter(
      (c) => inline?.group?.includes(c.id) || (c.start === expanded.start && c.side === expanded.side),
    )
    threads.push({
      id: expanded.id,
      side: expanded.side,
      line: expanded.end || expanded.start!,
      surface,
      reveal: reveal === expanded.id,
      body: (
        <>
          {same.length > 1 && same.filter((c) => expandedIds.has(c.id)).length === 1 && (
            <div className="thread-switch">
              On this line{' '}
              {same.map((c) => (
                <button
                  key={c.id}
                  className={c.id === expanded.id ? 'on' : ''}
                  title={annotationTitle(c)}
                  onClick={() => marker(c.id, surface, inline?.group, expanded.id)}
                >
                  {c.ordinal}
                </button>
              ))}
            </div>
          )}
          <Card
            key={expanded.id}
            comment={expanded}
            actions={actions}
            selected={chosen === expanded.id}
            inline
          />
        </>
      ),
    })
  }
  const grouped = new Map<string, any[]>()
  for (const f of files.filter((x) => x.path.toLowerCase().includes(text.toLowerCase()))) {
    if (
      !compare &&
      ((fileFilter === 'Unreviewed' && reviewed.has(f.path)) ||
        (fileFilter === 'Changed' && !changed.has(f.path)))
    )
      continue
    const dir = fileDir(f.path)
    if (!grouped.has(dir)) grouped.set(dir, [])
    grouped.get(dir)!.push(f)
  }
  const shownFiles = [...grouped.values()].flat()
  const unsaved = new Set(
    [...notebook.files.values()]
      .filter((n) => written(n) && !(creating && n === composing.current))
      .map((n) => n.file),
  )
  const arrows = (
    <>
      <button
        className="icon"
        disabled={!visible.length}
        title="Previous comment · Alt+Up"
        onClick={() => next(-1)}
      >
        <ArrowUp />
      </button>
      <button
        className="icon"
        disabled={!visible.length}
        title="Next comment · Alt+Down"
        onClick={() => next(1)}
      >
        <ArrowDown />
      </button>
    </>
  )
  const coverage = (
    <AiStatus
      view={view}
      jobs={jobs}
      job={progressJob}
      newer={liveReview.newer}
      progress={track}
      openRun={(id) => {
        selectPanel('Agent')
        pickRun(id)
        markSeen(id)
      }}
    />
  )
  function renderEditor(value: Diff, measure?: (size: StreamSize) => void) {
    const here = value.path === file
    return (
      <Editor
        key={value.path}
        active={here}
        measure={measure}
        initialPosition={measure ? undefined : presentation.initialPosition}
        remember={presentation.remember}
        url={url}
        diff={value}
        mode={mode}
        split={panes.split}
        onSplit={(split) => options({ split })}
        comments={markers.get(value.path) ?? emptyMarkers}
        selection={here ? selection : undefined}
        onSelect={(anchor) => {
          if (!creating && here) select(anchor)
        }}
        onMarker={marker}
        onCreate={
          historic || creating
            ? undefined
            : (anchor) => {
                if (!here) choose(value.path, false)
                create(anchor)
              }
        }
        onHover={hover}
        hovered={hovered}
        threads={here ? threads : []}
        focus={here ? focused : undefined}
        jump={here && !!jump && jump === focused?.id}
        jumped={() => requestJump(undefined)}
        theme={setup.settings.theme}
        wrap={wrap}
        hidden={hidden}
        tools={
          here &&
          selection &&
          !creating && (
            <>
              <b>{lines(selection)}</b>
              {!historic && (
                <button title="Comment on selection · Ctrl+Enter" onClick={() => create(selection)}>
                  <MessageSquare />
                  {doc ? 'Note' : 'Comment'}
                </button>
              )}
              <button
                onClick={() =>
                  talk({
                    topic: `source:${file}:${from || 0}:${to || s.iteration.id}:${selection.side}:${selection.start}:${selection.col_start}:${selection.end}:${selection.col_end}`,
                    title: 'Selected passage',
                    anchor: selection,
                  })
                }
              >
                <Sparkles />
                Ask
              </button>
              <button title="Clear selection" onClick={() => select(undefined)}>
                <X />
              </button>
            </>
          )
        }
      />
    )
  }
  const shownNotes = Object.entries(floats).flatMap(([id, at]) => {
    const comment = byId.get(id) ?? toDisplay.find((c) => c.id === id)
    return comment ? [{ comment, at }] : []
  })
  const panelCount: Record<string, [number, string]> = {
    Discuss: [comments.length, ''],
    Agent: [findings.length, ''],
    Activity: [news.length, 'need'],
  }

  const head = (
    <header className="review-head">
      <div className="head-top">
        <div className="review-title grow">
          <h1 className="crop" title={title}>
            {title}
          </h1>
          <div className="head-facts">
            {local ? (
              <span className="pr-status" data-state="local">
                <FileText />
                {doc ? 'Document' : 'Local changes'}
              </span>
            ) : (
              <PrStatus
                target={{
                  url,
                  title,
                  number: pr.id,
                  state: stateOf(pr.status, pr.is_draft),
                  votes: reviewers.some((r) => r.vote),
                }}
                mine={mine}
                actions={prActions}
              />
            )}
            {!local && pr.author.name && (
              <span className="fact author">
                <Face name={pr.author.name} id={pr.author.id} org={org} size={20} />
                <span className="crop">{mine ? 'You' : pr.author.name}</span>
              </span>
            )}
            {pr.id > 0 && <span className="fact">#{pr.id}</span>}
            {s.provider.repository && <span className="fact crop repo">{s.provider.repository}</span>}
            {pr.source_branch && (
              <span
                className="fact crop branches"
                title={`${clean(pr.source_branch)} into ${clean(pr.target_branch)}`}
              >
                {clean(pr.source_branch)} → {clean(pr.target_branch)}
              </span>
            )}
            {local && <span className="fact">Local only</span>}
          </div>
        </div>
        <div className="head-actions">
          {(doc || !s.iteration.id) && coverage}
          {!local && (
            <button
              title="Open in Azure DevOps"
              className="icon"
              onClick={() => external(sourceLink(url, selection?.file, selection?.start))}
            >
              <ExternalLink />
            </button>
          )}
          <button
            className={'icon' + (view.saved ? ' on' : '')}
            title={view.saved ? 'Remove from saved' : 'Save for later'}
            onClick={() => bookmark().catch(report)}
          >
            <Bookmark fill={view.saved ? 'currentColor' : 'none'} />
          </button>
          {local ? (
            <button title="Refresh review · F5" className="icon" disabled={busy} onClick={() => refresh()}>
              <RefreshCw className={busy ? 'spin' : ''} />
            </button>
          ) : (
            <LiveState live={liveReview} busy={busy} refresh={() => refresh()} />
          )}
          {!working && (
            <button
              className="outline run-ai"
              title={recoverable ? latest!.error : 'Configure an AI review'}
              onClick={startReview}
            >
              <Sparkles />
              {recoverable ? (latest!.run ? 'Resume / retry…' : 'Retry review…') : 'Run AI review'}
            </button>
          )}
          {!local && (
            <>
              <button
                className="outline"
                disabled={!canPublish}
                title="Select vote"
                onClick={() => {
                  startVote(s.revision)
                  voting(s.vote || 'approve')
                }}
              >
                {s.vote && s.vote !== 'no_vote' ? <VoteLabel vote={votes[s.vote]?.[1] ?? 0} /> : 'Vote'}
                <ChevronDown />
              </button>
              <button
                className="primary"
                disabled={!canPublish}
                onClick={() => api('preview', { url }).then(submitPreview).catch(report)}
              >
                <Send />
                Submit review <span>{pending.length}</span>
              </button>
            </>
          )}
        </div>
      </div>
      {!doc && s.iteration.id > 0 && (
        <div className="head-strip">
          <Versions
            ids={versions.map((i) => i.id).filter(Boolean)}
            marks={marks}
            current={s.iteration.id}
            newer={liveReview.newer}
            from={from}
            to={to}
            seen={leftOff}
            pick={showVersions}
          />
          {liveReview.newer && (
            <button
              className="load-new"
              title="Show the newest version. Your drafts and marks stay."
              disabled={busy}
              onClick={() => refresh(true)}
            >
              Load v{liveReview.newer}
            </button>
          )}
          {coverage}
          {!local && (
            <SignOff
              label="Approvals"
              reviewers={reviewers}
              org={org}
              url={pr.status === 'active' ? url : undefined}
              checks={checks || s.checks}
              checked={checked}
              limit={7}
              size={26}
            />
          )}
        </div>
      )}
    </header>
  )

  const discuss = (
    <>
      {triage ? (
        <div className="attention-scope" role="group" aria-label="Discussion inbox">
          <button
            aria-pressed={filter === attentionFilter}
            onClick={() => filterBy(attentionFilter)}
            title="Your next actions and decisions"
          >
            Needs my attention <span>{attentionCount}</span>
          </button>
          <button aria-pressed={filter === 'All'} onClick={() => filterBy('All')}>
            All discussions <span>{scope.length}</span>
          </button>
          <span className="grow" />
          {arrows}
          <button className="icon" title="Add draft" disabled={historic} onClick={() => create(selection)}>
            <Plus />
          </button>
        </div>
      ) : (
        panel === 'Discuss' && (
          <div className="attention-scope">
            <b>{comments.length ? `${comments.length} in this review` : 'No discussions'}</b>
            <span className="grow" />
            {arrows}
            <button className="icon" title="Add draft" disabled={historic} onClick={() => create(selection)}>
              <Plus />
            </button>
          </div>
        )
      )}
      <div className="discuss-bar">
        {panel === 'Discuss' && (
          <select aria-label="Filter comments" value={filter} onChange={(e) => filterBy(e.target.value)}>
            {triage && (
              <optgroup label="Attention">
                <option value={attentionFilter}>Needs me · {attentionCount}</option>
                {(Object.keys(buckets) as Bucket[]).map((key) => (
                  <option value={key} key={key}>
                    {buckets[key]} · {countOf(key)}
                  </option>
                ))}
              </optgroup>
            )}
            {[
              'All',
              'To me',
              'Other replies',
              'My threads',
              'My comments',
              'My resolved',
              'Unresolved',
              'Resolved',
              'Won’t fix',
              'Drafts',
              'Approved',
            ].map((f) => (
              <option key={f}>{f}</option>
            ))}
          </select>
        )}
        <select aria-label="Filter by author" value={authors} onChange={(e) => showAuthors(e.target.value)}>
          {['Everyone', 'People', 'You', 'AI', 'PowerReviewer', 'External AI', 'Automation', 'Unknown'].map(
            (name) => (
              <option key={name}>{name}</option>
            ),
          )}
        </select>
        <button
          className="scope-toggle"
          aria-pressed={fileOnly}
          title={fileOnly ? 'Show comments from every file' : `Show only comments on ${nameOf(file)}`}
          onClick={() => only(!fileOnly)}
        >
          Current file <span>{currentFile.length}</span>
        </button>
        <span className="grow" />
        <Arrange
          layout={layout}
          choose={(next) => {
            showInline(undefined)
            options({ layout: next })
          }}
          any={!!visible.length}
          canInline={!!eligible.length}
          changed={!!Object.keys(deck).length}
          minimize={() => update({ minimized: [...new Set([...minimized, ...visibleIds])] })}
          expand={() => update({ minimized: [...minimized].filter((id) => !visibleIds.has(id)) })}
          inline={() => placeAll(true)}
          float={() => placeAll(false)}
          reset={() => {
            showInline(undefined)
            update(() => ({}))
          }}
        />
      </div>
      {creating && !selection && composer}
      <div className="scroll comments">
        {showDecisions && (
          <ThreadDecisions
            fileThreads={fileThreads}
            evidence={(evidence) => runId && showProof({ run: runId, evidence })}
            report={board?.report}
            comments={comments}
            actions={actions}
            open={(c) => {
              selectPanel('Discuss')
              filterBy('All')
              only(false)
              navigate(c)
            }}
          />
        )}
        {triage && filter === attentionFilter && countOf('issues') > 0 && (
          <button className="assessment-issues-link" onClick={() => filterBy('issues')}>
            {countOf('issues')} assessment {countOf('issues') === 1 ? 'issue' : 'issues'} · Inspect separately{' '}
            <ChevronRight />
          </button>
        )}
        {layout === 'markers' && <p className="hint">Click a numbered marker to read its discussion.</p>}
        {visible.map((item) => {
          const c = byId.get(item.id) ?? item
          const away = floats[c.id] || stack.includes(c.id)
          if (layout === 'markers' && c.ordinal && !away && !expandedIds.has(c.id)) return null
          return away || expandedIds.has(c.id) ? (
            <button
              className={'pin-trail' + (hovered.includes(c.id) ? ' linked' : '')}
              key={c.id}
              data-tone={tone(c)}
              title="Bring this comment back to the panel"
              onClick={() => dock(c.id)}
            >
              <Grip />
              {c.ordinal && `${c.ordinal} · `}
              {c.author} · {lines(c)} · {away ? 'Floating' : 'Inline'} · Return
            </button>
          ) : (
            <Card key={c.id} comment={c} actions={actions} selected={c.id === chosen} />
          )
        })}
        {agentNotes &&
          !fileOnly &&
          board?.report?.follow_ups?.map((f: any) => (
            <div className="comment" key={f.previous}>
              <small>
                {pretty(f.outcome)} · {pretty(f.action)}
              </small>
              <b>{f.title}</b>
              <p>{f.reason}</p>
              {f.message && <blockquote>{f.message}</blockquote>}
            </div>
          ))}
        {!visible.length &&
          !creating &&
          !showDecisions &&
          (toDisplay.length || (panel === 'Agent' && board?.report?.thread_reviews?.length) ? (
            <Empty
              icon={MessageSquare}
              title={
                filter === attentionFilter ? 'Nothing needs your attention here' : 'No matches in this view'
              }
            >
              <button
                className="text-btn"
                onClick={() => {
                  if (!fileOnly && authors === 'Everyone') filterBy('All')
                  showAuthors('Everyone')
                  only(false)
                }}
              >
                {fileOnly || authors !== 'Everyone' ? 'Show all files and authors' : 'All discussions'}
              </button>
            </Empty>
          ) : (
            <Empty
              icon={panel === 'Agent' ? Sparkles : MessageSquare}
              title={
                panel !== 'Agent'
                  ? 'No conversations here'
                  : working
                    ? 'Review in progress'
                    : !selectedRun
                      ? 'No PowerReviewer run yet'
                      : !selectedRun.completed
                        ? 'No report produced'
                        : 'No findings in this report'
              }
            >
              {panel === 'Agent' ? (
                <button className="outline" onClick={startReview}>
                  {working
                    ? 'View progress'
                    : recoverable
                      ? latest!.run
                        ? 'Resume / retry…'
                        : 'Retry with settings'
                      : 'Run PowerReviewer'}
                </button>
              ) : (
                'Select text or click a line number to start a conversation.'
              )}
            </Empty>
          ))}
      </div>
    </>
  )

  const agent = (
    <div className="agent-header">
      {runId && board?.report?.run_id === runId && selectedJob?.ready && (
        <div className="report-attention">
          <Sparkles /> New AI results
          <button
            className="text-btn"
            onClick={() => markSeen(runId)}
            title="Clear the AI ready highlight for this review"
          >
            Mark seen
          </button>
        </div>
      )}
      {!!runs.length && (
        <div className="run-picker">
          <select
            value={runId}
            aria-label="Review run"
            onChange={(e) => {
              pickRun(e.target.value)
              showInline(undefined)
              focus('')
            }}
          >
            {runs.map((r) => (
              <option value={r.id} key={r.id}>
                {r.iteration ? `v${r.iteration} · ` : ''}
                {when(r.started)} · {r.reviewer} · {short(r.id)}
                {r.completed
                  ? ''
                  : r.running
                    ? ' (running)'
                    : ` (${pretty(jobs.find((j) => j.run === r.id)?.state || 'interrupted')})`}
              </option>
            ))}
          </select>
          {arrows}
        </div>
      )}
      {board?.report && (
        <>
          <small>
            Started {new Date(selectedRun!.started).toLocaleString()}
            {selectedJob?.ended && ` · Finished ${new Date(selectedJob.ended).toLocaleString()}`}
          </small>
          {selectedRun?.iteration && Number(selectedRun.iteration) !== s.iteration.id && (
            <b className="wait">
              Older results · v{selectedRun.iteration} reviewed · latest v{s.iteration.id}
            </b>
          )}
          <p>{board.report.summary}</p>
          <RunLimits job={selectedJob} limitations={board.report.limitations} />
          <button className="text-btn" onClick={() => showProof({ run: board.report.run_id })}>
            <Link />
            Browse all evidence
          </button>
          {board.report.usage && (
            <small>
              {board.report.usage.agent_calls} calls · {board.report.usage.tool_calls} tools ·{' '}
              {board.report.usage.experiments} experiments
            </small>
          )}
        </>
      )}
      {selectedJob && (
        <button className="text-btn" onClick={() => track(selectedJob.id)}>
          View progress · {selectedJob.incomplete ? 'Incomplete' : pretty(selectedJob.state)}
        </button>
      )}
    </div>
  )

  return (
    <Mentions.Provider value={directory}>
      <main className="cockpit" ref={root}>
        {head}
        {warning && <div className="warning strip">{warning}</div>}
        {error && (
          <div className="warning strip" role="alert">
            <TriangleAlert />
            <span className="grow">This review can’t be updated right now. {error}</span>
            <button className="text-btn" onClick={() => void load()}>
              Try again
            </button>
            <button className="text-btn" onClick={close}>
              Close
            </button>
          </div>
        )}
        {!local && (
          <Since
            changes={view.changes}
            visit={openThread}
            compare={showVersions}
            open={() => selectPanel('Activity')}
            seen={() => markChanges(view.changes!.seq).catch(report)}
          />
        )}
        <div className={'workspace' + (!left ? ' no-left' : '') + (!right ? ' no-right' : '')}>
          {left && (
            <Explorer
              document={doc}
              total={files.length}
              groups={grouped}
              active={file}
              choose={choose}
              checkbox={checkbox}
              counts={counts}
              fresh={freshFiles}
              unsaved={unsaved}
              changed={changed}
              checkpoints={s.review.checkpoints}
              comparing={compare}
              loading={compare && !historicalFiles}
              query={text}
              search={search}
              filter={fileFilter}
              filterBy={filterFiles}
              done={done}
              folded={collapsed}
              fold={(dir) =>
                toggle((prev) => (prev.includes(dir) ? prev.filter((v) => v !== dir) : [...prev, dir]))
              }
              width={treeWidth}
              resize={(treeWidth) => options({ treeWidth })}
              hide={() => tree(false)}
            />
          )}
          <section className="viewer">
            <div className="viewer-bar">
              {!left && (
                <button className="icon" title="Show files" onClick={() => tree(true)}>
                  <PanelLeft />
                </button>
              )}
              {!doc && (
                <div className="segmented stream-toggle" role="group" aria-label="File navigation">
                  <button
                    aria-label="One file"
                    aria-pressed={!continuous}
                    disabled={creating}
                    className={!continuous ? 'on' : ''}
                    title="Focus on one file"
                    onClick={() => changeFlow(false)}
                  >
                    <FileCode2 />
                    <span>One file</span>
                  </button>
                  <button
                    aria-label="All changes"
                    aria-pressed={continuous}
                    disabled={creating}
                    className={continuous ? 'on' : ''}
                    title="Scroll continuously through matching changes"
                    onClick={() => changeFlow(true)}
                  >
                    <Files />
                    <span>All changes</span>
                  </button>
                </div>
              )}
              <b className="crop grow" title={file}>
                {continuous ? `${shownFiles.length} matching` : file ? nameOf(file) : 'Changes'}
              </b>
              {!doc && !continuous && available && checkbox(file, true)}
              <div className="segmented" role="group" aria-label="How to show this file">
                {(Object.keys(modes) as Mode[])
                  .filter((k) =>
                    md && !continuous
                      ? !doc || !['split', 'inline'].includes(k)
                      : !['preview', 'both'].includes(k) && (!doc || k === 'code'),
                  )
                  .map((k) => {
                    const [label, Icon] = modes[k]
                    return (
                      <button
                        key={k}
                        className={mode === k ? 'on' : ''}
                        aria-pressed={mode === k}
                        aria-label={label}
                        title={label}
                        onClick={() => {
                          if (!creating) select(undefined)
                          showInline(undefined)
                          updateReader({ mode: k })
                        }}
                      >
                        <Icon />
                        <span>{label}</span>
                      </button>
                    )
                  })}
              </div>
              {['split', 'inline'].includes(mode) && (
                <button
                  title="Fold unchanged lines"
                  aria-pressed={hidden}
                  className="icon"
                  onClick={() => updateReader({ hidden: !hidden })}
                >
                  <ChevronsUpDown />
                </button>
              )}
              <button
                title="Wrap lines"
                aria-pressed={wrap}
                className="icon"
                onClick={() => updateReader({ wrap: !wrap })}
              >
                <WrapText />
              </button>
              <button
                title="Find in file · Ctrl+F"
                className="icon"
                onClick={() => window.dispatchEvent(new Event('studio-find'))}
              >
                <Search />
              </button>
              <button
                title="Toggle inspector"
                aria-pressed={right}
                className="icon"
                onClick={() => inspect(!right)}
              >
                <PanelRight />
              </button>
            </div>
            {!compare && !continuous && changed.has(file) && (
              <div className="history-strip rereview">
                <History />
                {previousReview
                  ? `Changed since you reviewed v${previousReview}`
                  : 'Updated since your last review'}
                {previousReview && previousReview < s.iteration.id && (
                  <button className="text-btn" onClick={() => base(previousReview)}>
                    Compare v{previousReview} → v{s.iteration.id}
                  </button>
                )}
              </div>
            )}
            {compare && (
              <div className="history-strip">
                <History /> {from ? `v${from}` : 'Base'} → v{to || s.iteration.id} · Historical comparison{' '}
                <button className="text-btn" onClick={() => showVersions(undefined, undefined)}>
                  Return to latest
                </button>
              </div>
            )}
            <div className="editor-host">
              {continuous ? (
                <ChangeStream
                  key={presentation.comparison}
                  url={url}
                  from={from}
                  to={to}
                  files={shownFiles}
                  active={file}
                  request={streamTarget}
                  jump={jump}
                  counts={counts}
                  locked={creating}
                  activate={(path) => {
                    if (!creating) choose(path, false)
                  }}
                  single={(path) => changeFlow(false, path)}
                  checkbox={(path) => checkbox(path, true)}
                  render={renderEditor}
                />
              ) : diffError ? (
                <Empty icon={TriangleAlert} title="Couldn't load file">
                  {diffError}
                </Empty>
              ) : !file ? (
                <Empty icon={FileText} title="No file selected">
                  Open a file from Changes.
                </Empty>
              ) : diff && diff.path === file ? (
                renderEditor(diff)
              ) : (
                <Loading text="Preparing comparison…" />
              )}
            </div>
            <div className="statusline">
              <span className="crop">{file}</span>
              <span className="grow" />
              <Legend />
              <span>{short(diff?.right.revision || '')}</span>
              <span>
                {eligible.length !== inFile.length ? `${eligible.length} of ` : ''}
                {inFile.length} {inFile.length === 1 ? 'comment' : 'comments'}
              </span>
            </div>
          </section>
          {right && (
            <aside className="inspector" style={{ width }}>
              <Separator
                label="Resize inspector"
                side="right"
                min={300}
                max={() => window.innerWidth - (left ? 640 : 460)}
                resize={(width) => options({ width })}
                reset={() => options({ width: undefined })}
              />
              <div className="inspector-tabs" role="group" aria-label="Inspector">
                {panels
                  .filter((n) => n !== 'Activity' || !local)
                  .map((n) => {
                    const [count, weight] = panelCount[n] ?? [0, '']
                    return (
                      <button
                        className={!chat && panel === n ? 'selected' : ''}
                        aria-pressed={!chat && panel === n}
                        key={n}
                        onClick={() => selectPanel(n)}
                      >
                        {n}
                        {!!count && <span data-tone={weight}>{count}</span>}
                      </button>
                    )
                  })}
                <span className="grow" />
                <button
                  title="Ask PowerReviewer"
                  aria-label="Ask PowerReviewer"
                  aria-pressed={!!chat}
                  className={'ask' + (chat ? ' selected' : '')}
                  onClick={() => talk({ topic: 'review', title })}
                >
                  <Sparkles />
                  Ask
                </button>
              </div>
              {chat ? (
                <Assistant
                  key={chat.topic}
                  chat={chat}
                  url={url}
                  setup={setup}
                  close={() => ask(undefined)}
                  write={write}
                  view={view}
                  proof={showProof}
                  iteration={`${from || 'base'} to ${to || s.iteration.id}`}
                />
              ) : panel === 'Details' ? (
                <About
                  view={view}
                  url={url}
                  reviewers={reviewers}
                  checks={checks || s.checks}
                  checked={checked}
                  write={write}
                  connections={settings}
                />
              ) : panel === 'Activity' ? (
                <ActivityFeed
                  view={view}
                  open={openThread}
                  versions={showVersions}
                  seen={() => markChanges(view.changes!.seq).catch(report)}
                />
              ) : (
                <>
                  {panel === 'Agent' && agent}
                  {discuss}
                </>
              )}
            </aside>
          )}
        </div>
        {!!stack.length && (
          <FloatingStack
            at={deck.stackPosition}
            moved={(stackPosition) => update({ stackPosition })}
            close={() => update({ stack: stacked.filter((id) => !visibleIds.has(id)) })}
          >
            {stack.map((id) => {
              const c = byId.get(id) ?? toDisplay.find((c) => c.id === id)
              return c && <Card key={id} comment={c} actions={actions} selected={chosen === id} detached />
            })}
          </FloatingStack>
        )}
        <Notes root={root} notes={shownNotes} pinned={pinned} lifted={lifted} go={navigate}>
          {(c) => <Card comment={c} actions={actions} selected={chosen === c.id} detached note />}
        </Notes>
        {prActions.dialog}
        {proof && <ProofDialog item={proof} url={url} close={() => showProof(undefined)} />}
        {grading && (
          <Modal title="Rate this finding" close={() => grade(undefined)}>
            <p>{grading.title}</p>
            {[
              'excellent',
              'useful',
              'valid_but_unnecessary',
              'incorrect',
              'duplicate',
              'needs_investigation',
            ].map((v) => (
              <button
                className="choice"
                key={v}
                onClick={() =>
                  api('rate', { url, id: grading.run, finding: grading.finding, rating: v })
                    .then(() => {
                      grade(undefined)
                      notify('Rating saved')
                      bump((n) => n + 1)
                    })
                    .catch(report)
                }
              >
                {pretty(v)}
              </button>
            ))}
          </Modal>
        )}
        {vote && (
          <Confirm
            title="Cast your review vote"
            close={() => voting('')}
            label="Send vote"
            action={async () => {
              install(await api('vote', { url, vote, revision: voteRevision }))
              notify('Vote recorded')
            }}
          >
            <p>Vote on #{pr.id}. This leaves unsubmitted drafts in your workspace.</p>
            {Object.entries(votes).map(([id, [label, value]]) => (
              <label className="choice" key={id}>
                <input type="radio" name="vote" checked={vote === id} onChange={() => voting(id)} />
                <VoteLabel vote={value} text={label} />
              </label>
            ))}
          </Confirm>
        )}
        {preview && (
          <Submission
            url={url}
            preview={preview}
            revision={s.revision}
            drafts={drafts}
            write={write}
            load={load}
            close={() => submitPreview(undefined)}
          />
        )}
      </main>
    </Mentions.Provider>
  )
}

/** Where comments live on screen. Used now and then, so it stays behind one button. */
function Arrange({
  layout,
  choose,
  any,
  canInline,
  changed,
  minimize,
  expand,
  inline,
  float,
  reset,
}: {
  layout: keyof typeof layouts
  choose: (layout: keyof typeof layouts) => void
  any: boolean
  canInline: boolean
  changed: boolean
  minimize: () => void
  expand: () => void
  inline: () => void
  float: () => void
  reset: () => void
}) {
  const owner = useRef<HTMLButtonElement>(null)
  const [open, set] = useState(false)
  const act = (run: () => void) => () => {
    set(false)
    run()
  }
  return (
    <>
      <button
        ref={owner}
        className="icon"
        title="Arrange comments"
        aria-expanded={open}
        onClick={() => set(!open)}
      >
        <LayoutPanelLeft />
      </button>
      {open && (
        <Panel anchor={owner} close={() => set(false)} label="Arrange comments" className="arrange" align="end">
          <label>
            Show comments
            <select
              data-autofocus
              aria-label="Comment layout"
              title="Preferred comment layout"
              value={layout}
              onChange={(e) => choose(e.target.value as keyof typeof layouts)}
            >
              {Object.entries(layouts).map(([value, label]) => (
                <option key={value} value={value}>
                  {label}
                </option>
              ))}
            </select>
          </label>
          <div className="arrange-actions">
            <button disabled={!any} onClick={act(minimize)}>
              Minimize all
            </button>
            <button disabled={!any} onClick={act(expand)}>
              Expand all
            </button>
            <button
              title="Show all matching comments inline for the current file"
              disabled={!canInline}
              onClick={act(inline)}
            >
              Inline all
            </button>
            <button title="Float all filtered comments in a movable stack" disabled={!any} onClick={act(float)}>
              Float all
            </button>
          </div>
          {changed && (
            <button
              className="text-btn"
              title="Restore the selected layout for this file and panel"
              onClick={act(reset)}
            >
              <RotateCcw />
              Reset layout
            </button>
          )}
        </Panel>
      )}
    </>
  )
}

function Legend() {
  return (
    <details className="annotation-key">
      <summary title="Annotation colors and shortcuts">
        <i className="key-dot ai" />
        <i className="key-dot discussion" />
        <i className="key-dot you" /> Authors <Info />
      </summary>
      <div>
        <strong>Who wrote it</strong>
        <span>
          <i className="key-dot you" /> You
        </span>
        <span>
          <i className="key-dot discussion" /> Another person
        </span>
        <span>
          <i className="key-dot ai" /> PowerReviewer
        </span>
        <span>
          <i className="key-dot external_ai" /> Another AI reviewer
        </span>
        <span>
          <i className="key-dot automation" /> Automation
        </span>
        <p>Round marks are people, square marks are machines.</p>
        <p>Click a number to read inline. Drag a card by its grip to float it.</p>
        <p>Click + or a line number to comment. Ctrl+Enter uses your selection or the whole line.</p>
      </div>
    </details>
  )
}
