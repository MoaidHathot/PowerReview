import { useEffect, useMemo, useRef, useState } from 'react'
import {
  ArrowLeft,
  ArrowUp,
  ArrowDown,
  ChevronDown,
  ChevronRight,
  FileCode2,
  FileText,
  Folder,
  History,
  MessageSquare,
  ExternalLink,
  Sparkles,
  RefreshCw,
  PanelLeft,
  PanelRight,
  LoaderCircle,
  Plus,
  Send,
  X,
  Link,
  CircleCheck,
  Grip,
  RotateCcw,
  Bot,
  TriangleAlert,
  Bookmark,
  AlignLeft,
  Columns2,
  Files,
  BookOpenText,
  WrapText,
  Braces,
  SquareSplitHorizontal,
  Search,
  Info,
  ChevronsUpDown,
} from 'lucide-react'
import {
  api,
  report,
  notify,
  pretty,
  external,
  sourceLink,
  short,
  active,
  ago,
  nameOf,
  type Anchor,
  type Chat,
  type Comment,
  type Diff,
  type Job,
  type Mode,
  type Setup,
  type View,
  type Run,
} from './api'
import { Avatar, Modal, Empty, Loading } from './ui'
import { Confirm, type QueueTarget } from './dialogs'
import { Editor, type StreamSize } from './editor'
import { ChangeStream } from './change-stream'
import { Card, Composer, commentsFor, type CardActions, type CardMemory, type Write } from './discussions'
import { annotationTitle, lines, tone, authorKind, type InlineThread, type Surface } from './annotations'
import { layouts, useReviewLayout, type Point } from './layout'
import { Markdown } from './markdown'
import { Assistant, ProofDialog, type Proof } from './assistant'
import { Submission } from './publication'
import { JobSummary, RunLimits, when } from './progress'
import { ThreadDecisions } from './thread-decisions'
import { LiveBar, useLiveReview } from './live-review'
import { ReviewCoverage } from './coverage'
import {
  attentionFilter,
  buckets,
  classify,
  needed,
  useAttentionTime,
  type Bucket,
  type Judgment,
} from './attention'
import { Mentions, useDirectory } from './mentions'
import { Vote } from './inbox-actions'

type Props = {
  url: string
  initial: View
  setup: Setup
  jobs: Job[]
  track: (id: string) => void
  retry: (job: Job) => void
  markSeen: (id: string) => void
  stamp: number
  close: () => void
  run: (targets: QueueTarget[], previous?: string) => void
  settings: () => void
}
const votes: Record<string, string> = {
  approve: 'Approve',
  approve_with_suggestions: 'Approve with suggestions',
  wait_for_author: 'Wait for author',
  reject: 'Reject',
  no_vote: 'Reset vote',
}
const voteValue: Record<string, number> = {
  approve: 10,
  approve_with_suggestions: 5,
  wait_for_author: -5,
  reject: -10,
  no_vote: 0,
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
function clean(s: string) {
  return s?.replace(/^refs\/heads\//, '')
}
function of(md: string) {
  return /\.(md|markdown|mdown|mdx)$/i.test(md)
}
const fileDir = (path: string) => path.substring(0, path.lastIndexOf('/')) || '/'
const normalized = (path?: string) => path?.replaceAll('\\', '/').replace(/^(?:\.\/|\/)+/, '')
const compareLines = (a: Comment, b: Comment) =>
  (a.start || 0) - (b.start || 0) || a.side.localeCompare(b.side) || a.id.localeCompare(b.id)

export default function Cockpit({
  url,
  initial,
  setup,
  jobs,
  close,
  stamp,
  run,
  settings,
  track,
  retry,
  markSeen,
}: Props) {
  const [view, setView] = useState<View>(initial),
    [error, fail] = useState(''),
    [loaded, pair] = useState<{ key: string; diff: Diff }>(),
    [diffError, broke] = useState('')
  const [history, iterations] = useState<any[]>([]),
    [from, base] = useState<number>(),
    [to, dest] = useState<number>(),
    [historicalFiles, setChanges] = useState<any[]>()
  const [positions, setPositions] = useState<any[]>()
  const presentation = useReviewLayout(url, view, from, to)
  const diff = loaded?.key === presentation.key ? loaded.diff : undefined
  const { file, layout, panes, options } = presentation
  const continuous = !!panes.continuous && !initial.document
  const [streamTarget, pointTo] = useState<{ path: string }>()
  const reader = continuous ? (panes.streamReader ?? {}) : presentation.reader
  const updateReader: typeof presentation.updateReader = (change, path) =>
    continuous ? options({ streamReader: { ...reader, ...change } }) : presentation.updateReader(change, path)
  const { width, treeWidth, left = true, right = true, fileOnly = false } = panes
  const {
    mode = continuous ? 'split' : of(file) ? 'both' : initial.document ? 'code' : 'split',
    wrap = !continuous && (of(file) || initial.document),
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
  const edits = useRef(new Map<string, CardMemory>())
  const composing = useRef<CardMemory>({})
  useEffect(() => () => clearTimeout(hoverTimer.current), [])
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
    [warning, setWarning] = useState(initial.warning)
  const s = view?.session,
    pr = s?.pull_request,
    local = !view?.capabilities?.remote,
    doc = !!view?.document,
    working = jobs.find((j) => j.assignment.address === url && active(j))
  const latest = working || jobs.find((j) => j.assignment.address === url)
  useEffect(() => {
    if (!initial.reportId) return
    pickRun(initial.reportId)
    tab('Agent')
    inspect(true)
    focus('')
  }, [initial])
  const historic = !!to && to !== s?.iteration.id,
    compare = !!from || historic
  const triage = !local && !compare && panel === 'Discuss'
  const attentionMode = discussionFilter === attentionFilter || Object.hasOwn(buckets, discussionFilter)
  const filter = panel !== 'Discuss' || (!triage && attentionMode) ? 'All' : discussionFilter
  const files: any[] = compare ? historicalFiles || [] : s?.files || []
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
  const minimized = new Set(deck.minimized ?? [])
  const progressJob = (panel === 'Agent' && runId && jobs.find((job) => job.run === runId)) || latest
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
  useEffect(() => {
    if (stamp) void load()
  }, [stamp])
  useEffect(() => {
    const refreshKey = () => {
      if (!busy) void refresh()
    }
    window.addEventListener('studio-refresh', refreshKey)
    return () => window.removeEventListener('studio-refresh', refreshKey)
  }, [busy])
  useEffect(() => {
    let live = true
    api<Run[]>('runs', { url })
      .then((data) => {
        if (live) setRuns(data)
      })
      .catch(report)
    return () => {
      live = false
    }
  }, [url, stamp, s?.assessments?.length, view.comparison, rev, working?.run, working?.state])
  useEffect(() => {
    setBoard(undefined)
    if (!runId) return
    let live = true
    api('report', { url, id: runId })
      .then((b) => {
        if (live) setBoard(b)
      })
      .catch(report)
    return () => {
      live = false
    }
  }, [runId, selectedRun?.completed, rev])
  useEffect(() => {
    if (!s) return
    const map = new Map<number, any>()
    for (const item of [...s.review.iterations, s.iteration]) if (item.id) map.set(item.id, item)
    let live = true
    iterations([...map.values()].sort((a, b) => a.id - b.id))
    if (!local && map.size < s.iteration.id)
      api('iterations', { url })
        .then((data) => {
          if (live) {
            iterations(data.filter((i: any) => i.id <= s.iteration.id))
            load()
          }
        })
        .catch(report)
    return () => {
      live = false
    }
  }, [s?.iteration.id, s?.iteration.source_commit])
  useEffect(() => {
    setPositions(undefined)
    pointTo(undefined)
    setChanges(undefined)
    requestJump(undefined)
    focus('')
    showInline(undefined)
    highlight([])
    select(undefined)
    compose(false)
    if (!compare) return
    let live = true
    api('files', { url, from, to })
      .then((v) => {
        if (live) setChanges(v)
      })
      .catch((e) => {
        if (live) {
          report(e)
          setChanges([])
        }
      })
    if (!local)
      api('positions', { url, from, to })
        .then((v) => {
          if (live) setPositions(v)
        })
        .catch((e) => {
          if (live) report(e)
        })
    return () => {
      live = false
    }
  }, [from, to, s?.iteration.source_commit, s?.iteration.target_commit])
  useEffect(() => {
    if (!s || (compare && !historicalFiles)) return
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
  }, [s?.iteration.source_commit, historicalFiles, compare, original, to, file])
  const available = files.some((f) => f.path === file)
  useEffect(() => {
    pair(undefined)
    if (!file || !available || continuous) return
    let live = true
    broke('')
    select(undefined)
    compose(false)
    api<Diff>('diff', { url, file, from, to })
      .then((d) => {
        if (live) pair({ key: presentation.key, diff: d })
      })
      .catch((e) => {
        if (live) broke(e.message)
      })
    return () => {
      live = false
    }
  }, [
    url,
    file,
    from,
    to,
    available,
    presentation.key,
    continuous,
    s?.iteration.source_commit,
    s?.iteration.target_commit,
  ])
  function choose(path: string, scrollToFile = true) {
    if (continuous && scrollToFile) pointTo({ path })
    if (path === file) return
    presentation.choose(path)
    pair(undefined)
    focus('')
    showInline(undefined)
    requestJump(undefined)
    highlight([])
    select(undefined)
    compose(false)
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
            stale: doc ? board.version !== s?.iteration.source_commit : board.version !== view.comparison,
          })) || []
        : [],
    [board, selectedRun, view.comparison, s?.iteration.source_commit],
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
                      (m: any) =>
                        !m.is_deleted &&
                        s.local_identity?.id &&
                        m.author.id?.toLowerCase() === s.local_identity.id.toLowerCase(),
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
    [toDisplay, paths, authors, filter, s.local_identity?.id, attention, triage],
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
    if (name !== 'Discuss') compose(false)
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
        const card = document.querySelector(`[data-comment="${CSS.escape(c.id)}"]`)
        if (!card?.closest('.inline-thread')) card?.scrollIntoView({ block: 'nearest' })
        document.querySelector('.file.chosen')?.scrollIntoView({ block: 'nearest' })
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
        panel === 'Details' ||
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
      const list = document.querySelector('.inspector .comments')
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
    if (layout === 'sidebar' && !expandedIds.has(id) && !replace && group !== undefined) {
      if (panel === 'Details') tab('Discuss')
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
    if (panel === 'Details') tab('Discuss')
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
          document
            .querySelector(`[data-comment="${CSS.escape(result.id)}"]`)
            ?.scrollIntoView({ block: 'nearest' }),
        )
      }
      if (action === 'delete') {
        notify('Draft discarded')
        dock(result.id)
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
  const [grading, grade] = useState<Comment>()
  const actions: CardActions = {
    destination: to || s.iteration.id,
    judgments,
    attention,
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
    replies: deck.replies ?? {},
    setReplies: (id, value) => update((old) => ({ ...old, replies: { ...old.replies, [id]: value } })),
    mineOnly: filter === 'My comments',
    memory: edits.current,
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
  if (error)
    return (
      <Empty icon={TriangleAlert} title="Review unavailable">
        {error}
        <br />
        <button onClick={close}>Back to inbox</button>
      </Empty>
    )
  if (!s || !view) return <Loading text="Reading workspace…" />
  const title = pr.title,
    repository = s.provider.repository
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
  const versions = history.length ? history : [s.iteration]
  const canPublish = !local && !warning && pr.status === 'active' && !historic
  const md = of(file)
  function create(current?: Anchor) {
    if (creating) return
    composing.current = {}
    focus('')
    select(current)
    compose(true)
    if (!current?.start) selectPanel('Discuss')
    if (!current?.file) only(false)
  }
  const composer = creating && (
    <Composer
      memory={composing.current}
      anchor={selection || { file }}
      commit={s.iteration.source_commit}
      base={from}
      write={write}
      close={() => {
        compose(false)
        select(undefined)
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
  const menu = (
    <div className="tabs inspector-tabs">
      {['Discuss', 'Agent', 'Details'].map((n) => (
        <button className={!chat && panel === n ? 'selected' : ''} key={n} onClick={() => selectPanel(n)}>
          {n}
          {n === 'Discuss' && <span>{comments.length}</span>}
          {n === 'Agent' && !!findings.length && <span>{findings.length}</span>}
        </button>
      ))}
      <span className="grow" />
      <button
        title="Ask PowerReviewer"
        className={'icon ' + (chat ? 'purple' : '')}
        onClick={() => talk({ topic: 'review', title: pr.title })}
      >
        <Sparkles />
      </button>
    </div>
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
    <ReviewCoverage
      view={view}
      jobs={jobs}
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
  const cockpit = (
    <main className="cockpit">
      <div className="review-head">
        <button className="icon outline" onClick={close} title="Close PR view · keep drafts">
          <ArrowLeft />
        </button>
        <div className="review-title grow">
          <small>
            {repository}{' '}
            {pr.id > 0 && (
              <>
                {' '}
                / #{pr.id}{' '}
                <span className={'badge ' + (pr.status === 'completed' ? 'violet' : 'teal')}>
                  {pr.status === 'completed' ? 'Merged' : pretty(pr.status)}
                </span>
              </>
            )}
            {pr.source_branch && (
              <span className="crop">
                {clean(pr.source_branch)} → {clean(pr.target_branch)}
              </span>
            )}
          </small>
          <h2 className="crop" title={title}>
            {title}
          </h2>
        </div>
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
          className={'icon ' + (view.saved ? 'purple' : '')}
          title={view.saved ? 'Remove from saved' : 'Save for later'}
          onClick={() => bookmark().catch(report)}
        >
          <Bookmark fill={view.saved ? 'currentColor' : 'none'} />
        </button>
        <button
          title="Refresh review · F5"
          className={local ? 'icon' : 'outline'}
          disabled={busy}
          onClick={() => refresh()}
        >
          <RefreshCw className={busy ? 'spin' : ''} />
          {!local && 'Refresh PR'}
        </button>
        <button
          className="outline accent"
          title={working ? 'View review progress' : latest?.error || 'Configure review'}
          onClick={() =>
            working
              ? track(working.id)
              : latest?.error && !latest.external
                ? latest.run
                  ? track(latest.id)
                  : retry(latest)
                : start()
          }
        >
          {working ? <LoaderCircle className="spin" /> : <Sparkles />}
          {working
            ? pretty(working.state) + ' · Details'
            : latest?.error && !latest.external
              ? latest.run
                ? 'Resume / retry…'
                : 'Retry review…'
              : 'Run review'}
        </button>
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
              {s.vote ? (
                <Vote value={voteValue[s.vote]} caption={votes[s.vote]} />
              ) : (
                <>
                  <CircleCheck />
                  Vote
                </>
              )}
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
        {local && coverage}
        {local && <span className="badge">Local only</span>}
      </div>
      {warning && <div className="warning">{warning}</div>}
      {!local && (
        <LiveBar
          children={coverage}
          live={liveReview}
          refresh={() => refresh(true)}
          details={() => selectPanel('Details')}
          go={(id) => {
            const target = comments.find((c) => c.id === `thread:${id}`)
            if (target) {
              selectPanel('Discuss')
              filterBy('All')
              showAuthors('Everyone')
              const path = paths.resolve(target.file)
              if (!path) only(false)
              presentation.cards('Discuss', undefined, path).update((old) => ({
                ...old,
                minimized: old.minimized?.filter((k) => k !== target.id),
                replies: { ...old.replies, [target.id]: true },
                inline:
                  layout === 'markers' ? { ...old.inline, [target.id]: { surface: 'source' } } : old.inline,
              }))
              navigate(target)
            } else notify('Return to the latest comparison to view this discussion.')
          }}
        />
      )}
      {progressJob && <JobSummary job={progressJob} open={() => track(progressJob.id)} />}
      <div className={'workspace ' + (!left ? 'no-left ' : '') + (!right ? 'no-right' : '')}>
        {left && (
          <aside className="explorer" style={{ width: treeWidth }}>
            <ResizeBar side="left" resize={(treeWidth) => options({ treeWidth })} />
            <div className="section-heading">
              <b>{doc ? 'Document' : 'Changes'}</b>
              <span className="count">{files.length}</span>
              <span className="grow" />
              <button title="Hide files" className="icon" onClick={() => tree(false)}>
                <PanelLeft />
              </button>
            </div>
            {!doc && (
              <>
                <div className="version-select">
                  <label>
                    From
                    <select
                      aria-label="Base iteration"
                      value={from || ''}
                      onChange={(e) => base(+e.target.value || undefined)}
                    >
                      <option value="">Base</option>
                      {versions
                        .filter((i) => i.id < (to || s.iteration.id))
                        .map((i) => (
                          <option key={i.id} value={i.id}>
                            v{i.id}
                          </option>
                        ))}
                    </select>
                  </label>
                  <ArrowRightIcon />
                  <label>
                    To
                    <select
                      aria-label="Destination iteration"
                      value={to || ''}
                      onChange={(e) => {
                        const n = +e.target.value
                        dest(n || undefined)
                        if (from && from >= (n || s.iteration.id)) base(undefined)
                      }}
                    >
                      <option value="">
                        v{s.iteration.id} · {liveReview.newer ? 'loaded' : 'latest'}
                      </option>
                      {versions
                        .filter((i) => i.id !== s.iteration.id)
                        .map((i) => (
                          <option key={i.id} value={i.id}>
                            v{i.id}
                          </option>
                        ))}
                    </select>
                  </label>
                </div>
                <div
                  className="personal-progress"
                  title="Your review of the latest iteration · independent of AI coverage"
                >
                  <small>
                    Files you marked{' '}
                    <b>
                      {done} / {s.files.length}
                    </b>
                  </small>
                  <div className="progress">
                    <i style={{ width: `${(done / Math.max(1, s.files.length)) * 100}%` }} />
                  </div>
                  <select
                    aria-label="Review progress filter"
                    disabled={compare}
                    value={compare ? 'All' : fileFilter}
                    onChange={(e) => filterFiles(e.target.value)}
                  >
                    <option value="All">All files</option>
                    <option value="Unreviewed">Unreviewed · {s.files.length - done}</option>
                    <option value="Changed">Changed since review · {changed.size}</option>
                  </select>
                </div>
              </>
            )}
            <input
              className="filter"
              type="search"
              value={text}
              onChange={(e) => search(e.target.value)}
              placeholder="Filter files…"
            />
            <div className="file-list">
              {[...grouped].map(([dir, items]) => (
                <section key={dir}>
                  {dir !== '/' && (
                    <button
                      className="dir"
                      title={dir}
                      onClick={() =>
                        toggle((prev) => (prev.includes(dir) ? prev.filter((v) => v !== dir) : [...prev, dir]))
                      }
                    >
                      {collapsed.includes(dir) ? <ChevronRight /> : <ChevronDown />}
                      <Folder />
                      <span>{dir}</span>
                    </button>
                  )}
                  {!collapsed.includes(dir) &&
                    items.map((f) => {
                      const count = counts.get(f.path) ?? 0
                      return (
                        <div key={f.path} className={'file ' + (file === f.path ? 'chosen' : '')}>
                          {!doc && checkbox(f.path)}
                          <button className="file-name" title={f.path} onClick={() => choose(f.path)}>
                            {of(f.path) ? <FileText /> : <FileCode2 />}
                            <span className="grow">
                              <span className="crop">{nameOf(f.path)}</span>
                              {!compare && changed.has(f.path) && (
                                <small>
                                  {s.review.checkpoints?.[f.path]?.iteration
                                    ? `Changed since v${s.review.checkpoints[f.path].iteration}`
                                    : 'Updated since review'}
                                </small>
                              )}
                            </span>
                          </button>
                          {!!count && (
                            <small className="purple" title={`${count} annotations`}>
                              {count}
                            </small>
                          )}
                          {!doc && (
                            <span className={'mark ' + f.change_type} title={pretty(f.change_type)}>
                              {f.change_type[0].toUpperCase()}
                            </span>
                          )}
                        </div>
                      )
                    })}
                </section>
              ))}
              {!files.length && (
                <small className="caption">
                  {compare && !historicalFiles ? 'Loading comparison…' : 'No changed files'}
                </small>
              )}
              {!!files.length && !grouped.size && (
                <button
                  className="text-btn"
                  onClick={() => {
                    search('')
                    filterFiles('All')
                  }}
                >
                  No matching files · Clear filters
                </button>
              )}
            </div>
            <button className="summary-btn" onClick={() => selectPanel('Details')}>
              <Info />
              Review details
              <ChevronRight />
            </button>
          </aside>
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
              {continuous ? `${[...grouped.values()].flat().length} matching` : file ? nameOf(file) : 'Changes'}
            </b>
            {!doc && !continuous && available && checkbox(file, true)}
            <div className="segmented">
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
                className={'icon ' + (hidden ? 'purple' : '')}
                onClick={() => updateReader({ hidden: !hidden })}
              >
                <ChevronsUpDown />
              </button>
            )}
            <button
              title="Wrap lines"
              className={'icon ' + (wrap ? 'purple' : '')}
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
            <button title="Toggle inspector" className="icon" onClick={() => inspect(!right)}>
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
              <button
                className="text-btn"
                onClick={() => {
                  base(undefined)
                  dest(undefined)
                }}
              >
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
                files={[...grouped.values()].flat()}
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
            <details className="annotation-key">
              <summary title="Annotation colors and shortcuts">
                <i className="key-dot ai" /> Authors <Info />
              </summary>
              <div>
                <strong>Line annotations</strong>
                <span>
                  <i className="key-dot ai" /> Sparkles · PowerReviewer
                </span>
                <span>
                  <i className="key-dot discussion" /> Person · human reviewer
                </span>
                <span>
                  <i className="key-dot you" />
                  Blue · your comments and notes
                </span>
                <span>
                  <i className="key-dot external_ai" />
                  Robot · external AI
                </span>
                <span>
                  <i className="key-dot automation" />
                  Gear · automation · ? unknown
                </span>
                <p>Click a number to read inline. Drag a card by its grip to float it.</p>
                <p>Click + or a line number to comment. Ctrl+Enter uses your selection or the whole line.</p>
              </div>
            </details>
            <span>{short(diff?.right.revision || '')}</span>
            <span>
              {eligible.length !== inFile.length ? `${eligible.length} of ` : ''}
              {inFile.length} {inFile.length === 1 ? 'comment' : 'comments'}
            </span>
          </div>
        </section>
        {right && (
          <aside className="inspector" style={{ width }}>
            <ResizeBar side="right" resize={(width) => options({ width })} />
            {menu}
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
              <div className="scroll details">
                <h3>{title}</h3>
                <div className="person">
                  <Avatar name={pr.author.name || 'You'} />
                  {pr.author.name || 'You'}
                </div>
                <Markdown source={pr.description || 'No description provided.'} discussion />
                {!local && (
                  <button className="text-btn" onClick={() => external(url)}>
                    Azure DevOps <ExternalLink />
                  </button>
                )}
                {!!pr.work_items?.length && (
                  <>
                    <h4>Linked work items</h4>
                    {pr.work_items.map((w: any) => (
                      <button className="choice" key={w.id} onClick={() => external(w.url)}>
                        #{w.id} {w.title}
                        <ExternalLink />
                      </button>
                    ))}
                  </>
                )}
                {!!pr.reviewers?.length && (
                  <>
                    <h4>Reviewers</h4>
                    {pr.reviewers.map((r: any, i: number) => (
                      <div className="person" key={i}>
                        <Avatar size={22} name={r.name} />
                        <span className="grow crop">{r.name}</span>
                        <Vote value={r.vote} required={r.is_required} declined={r.has_declined} />
                      </div>
                    ))}
                  </>
                )}
                {!local && (
                  <>
                    <h4>Policy & tests</h4>
                    <button
                      className="outline"
                      onClick={() =>
                        api('checks', { url })
                          .then((v) => {
                            setChecks(v)
                            load()
                          })
                          .catch(report)
                      }
                    >
                      <RefreshCw />
                      Load checks
                    </button>
                    {(checks || s.checks)?.items?.map((i: any, n: number) => (
                      <div key={n} className="choice">
                        <span>
                          <b>{i.name}</b>
                          <small>
                            {i.state} · {i.detail}
                          </small>
                        </span>
                        {i.url && (
                          <button className="icon" title="Open check" onClick={() => external(i.url)}>
                            <ExternalLink />
                          </button>
                        )}
                      </div>
                    ))}
                  </>
                )}
                {!!s.assessments?.length && (
                  <>
                    <h4>Review workflows</h4>
                    {s.assessments.map((a: any, i: number) => (
                      <div className="choice" key={i}>
                        <span>
                          <b>{a.origin.reviewer_id || a.origin.client_id}</b>
                          <small>{a.result.summary}</small>
                        </span>
                      </div>
                    ))}
                  </>
                )}
                {!!Object.keys(s.deleted_drafts || {}).length && (
                  <>
                    <h4>Discarded drafts</h4>
                    {Object.entries<any>(s.deleted_drafts).map(([id, d]) => (
                      <div key={id} className="choice">
                        <span>{d.body || d.note || d.operation_type}</span>
                        <button onClick={() => write('restore', { id })}>Restore</button>
                      </div>
                    ))}
                  </>
                )}
                <h4>Review timeline</h4>
                {s.history
                  .slice(-30)
                  .reverse()
                  .map((e: any, i: number) => (
                    <div className="activity-row" key={i}>
                      {pretty(e.kind)} <span className="grow crop">{e.origin?.reviewer_id || e.actor}</span>
                      <time>{ago(e.at)}</time>
                    </div>
                  ))}
                <button className="outline" onClick={settings}>
                  <Sparkles />
                  Evidence connections
                </button>
              </div>
            ) : (
              <>
                {panel === 'Agent' ? (
                  <div className="agent-header">
                    {runId &&
                      board?.report?.run_id === runId &&
                      jobs.some((j) => j.run === runId && j.ready) && (
                        <div className="report-attention">
                          <Sparkles /> New AI results
                          <button
                            className="outline"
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
                          {progressJob?.ended && ` · Finished ${new Date(progressJob.ended).toLocaleString()}`}
                        </small>
                        {selectedRun?.iteration && Number(selectedRun.iteration) !== s.iteration.id && (
                          <b className="red">
                            Older results · v{selectedRun.iteration} reviewed · latest v{s.iteration.id}
                          </b>
                        )}
                        <p>{board.report.summary}</p>
                        <RunLimits job={progressJob} limitations={board.report.limitations} />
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
                    {jobs
                      .filter((j) => j.run === runId && j.run)
                      .map((j) => (
                        <button key={j.id} className="text-btn" onClick={() => track(j.id)}>
                          View progress · {j.incomplete ? 'Incomplete' : pretty(j.state)}
                        </button>
                      ))}
                  </div>
                ) : (
                  <>
                    {triage && (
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
                      </div>
                    )}
                    <div className="discuss-bar">
                      <select
                        aria-label="Filter comments"
                        value={filter}
                        onChange={(e) => filterBy(e.target.value)}
                      >
                        {triage && (
                          <optgroup label="Attention">
                            <option value={attentionFilter}>Actions & review · {attentionCount}</option>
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
                      <span className="grow" />
                      {arrows}
                      <button
                        className="icon"
                        title="Add draft"
                        disabled={historic}
                        onClick={() => create(selection)}
                      >
                        <Plus />
                      </button>
                    </div>
                  </>
                )}
                <div className="comment-scope">
                  <div className="segmented">
                    <button
                      aria-pressed={!fileOnly}
                      className={!fileOnly ? 'on' : ''}
                      onClick={() => only(false)}
                    >
                      All files · {filtered.length}
                    </button>
                    <button aria-pressed={fileOnly} className={fileOnly ? 'on' : ''} onClick={() => only(true)}>
                      Current file · {currentFile.length}
                    </button>
                  </div>
                  <select
                    aria-label="Filter by author"
                    value={authors}
                    onChange={(e) => showAuthors(e.target.value)}
                  >
                    {[
                      'Everyone',
                      'People',
                      'You',
                      'AI',
                      'PowerReviewer',
                      'External AI',
                      'Automation',
                      'Unknown',
                    ].map((name) => (
                      <option key={name}>{name}</option>
                    ))}
                  </select>
                </div>
                {creating && !selection && composer}
                <div className="layout-buttons">
                  <select
                    aria-label="Comment layout"
                    title="Preferred comment layout"
                    value={layout}
                    onChange={(e) => {
                      showInline(undefined)
                      options({ layout: e.target.value as keyof typeof layouts })
                    }}
                  >
                    {Object.entries(layouts).map(([value, label]) => (
                      <option key={value} value={value}>
                        {label}
                      </option>
                    ))}
                  </select>
                  {!!visible.length && (
                    <>
                      <button
                        onClick={() => update({ minimized: [...new Set([...minimized, ...visibleIds])] })}
                      >
                        Minimize all
                      </button>
                      <button
                        onClick={() =>
                          update({ minimized: [...minimized].filter((id) => !visibleIds.has(id)) })
                        }
                      >
                        Expand all
                      </button>
                      <button
                        title="Show all matching comments inline for the current file"
                        disabled={!eligible.length}
                        onClick={() => placeAll(true)}
                      >
                        Inline all
                      </button>
                      <button
                        title="Float all filtered comments in a movable stack"
                        onClick={() => placeAll(false)}
                      >
                        Float all
                      </button>
                      {!!Object.keys(deck).length && (
                        <button
                          className="text-btn"
                          title="Restore the selected layout for this file and panel"
                          onClick={() => {
                            showInline(undefined)
                            update(() => ({}))
                          }}
                        >
                          <RotateCcw />
                          Reset layout
                        </button>
                      )}
                    </>
                  )}
                </div>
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
                      {countOf('issues')} assessment {countOf('issues') === 1 ? 'issue' : 'issues'} · Inspect
                      separately <ChevronRight />
                    </button>
                  )}
                  {layout === 'markers' && (
                    <p className="hint">Click a numbered marker to read its discussion.</p>
                  )}
                  {visible.map((item) => {
                    const c = byId.get(item.id) ?? item
                    const away = floats[c.id] || stack.includes(c.id)
                    if (layout === 'markers' && c.ordinal && !away && !expandedIds.has(c.id)) return null
                    return away || expandedIds.has(c.id) ? (
                      <button
                        className={'pin-trail' + (hovered.includes(c.id) ? ' linked' : '')}
                        key={c.id}
                        data-tone={tone(c)}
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
                          filter === attentionFilter
                            ? 'Nothing needs your attention here'
                            : 'No matches in this view'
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
                          {fileOnly || authors !== 'Everyone'
                            ? 'Show all files and authors'
                            : 'All discussions'}
                        </button>
                      </Empty>
                    ) : (
                      <Empty
                        icon={panel === 'Agent' ? Bot : MessageSquare}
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
                          <button
                            className="outline"
                            onClick={() =>
                              working
                                ? track(working.id)
                                : latest?.error && !latest.external
                                  ? latest.run
                                    ? track(latest.id)
                                    : retry(latest)
                                  : start()
                            }
                          >
                            {working
                              ? 'View progress'
                              : latest?.error && !latest.external
                                ? latest.run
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
                <div className="inspector-footer">
                  <button className="outline fill" onClick={() => talk({ topic: 'review', title })}>
                    <Sparkles /> Ask PowerReviewer
                  </button>
                </div>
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
      {Object.entries(floats).map(([id, [rx, ry]]) => {
        const x = Math.max(6, rx * (window.innerWidth - 348)),
          y = 98 + ry * (window.innerHeight - 243)
        const c = byId.get(id) ?? toDisplay.find((c) => c.id === id)
        return (
          c && (
            <div
              key={id}
              className="floating-note"
              style={{
                left: `min(${x}px, 100vw - 350px)`,
                top: `min(${y}px, 100vh - 135px)`,
                maxHeight: `min(62vh, max(127px, 100vh - ${y + 8}px))`,
                maxWidth: `min(610px, max(340px, 100vw - ${x + 8}px))`,
              }}
            >
              <Trail id={id} x={x} y={y} color={tone(c)} />
              {c.start && (
                <button className="jump-back" onClick={() => navigate(c)}>
                  Off screen · Go to {lines(c)}
                </button>
              )}
              <Card comment={c} actions={actions} selected={chosen === id} detached />
            </div>
          )
        )
      })}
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
          {Object.entries(votes).map(([id, label]) => (
            <label className="choice" key={id}>
              <input type="radio" name="vote" checked={vote === id} onChange={() => voting(id)} />
              <Vote value={voteValue[id]} caption={label} />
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
  )
  return <Mentions.Provider value={directory}>{cockpit}</Mentions.Provider>
}

function ArrowRightIcon() {
  return <span className="subtle">→</span>
}

function ResizeBar({ side, resize }: { side: 'left' | 'right'; resize: (w: number | undefined) => void }) {
  const clamp = (w: number) =>
    resize(
      Math.max(side === 'right' ? 315 : 184, Math.min(w, window.innerWidth * (side === 'right' ? 0.43 : 0.28))),
    )
  return (
    <div
      role="separator"
      aria-label={`Resize ${side === 'right' ? 'inspector' : 'file list'}`}
      aria-orientation="vertical"
      tabIndex={0}
      className={'resize-bar ' + side}
      onDoubleClick={() => resize(undefined)}
      onKeyDown={(e) => {
        if (e.key === 'ArrowLeft' || e.key === 'ArrowRight')
          clamp(
            e.currentTarget.parentElement!.clientWidth +
              (e.key === 'ArrowLeft' ? -24 : 24) * (side === 'left' ? 1 : -1),
          )
      }}
      onPointerDown={(e) => {
        e.preventDefault()
        e.currentTarget.setPointerCapture(e.pointerId)
      }}
      onPointerMove={(e) => {
        if (e.currentTarget.hasPointerCapture(e.pointerId))
          clamp(side === 'left' ? e.clientX : window.innerWidth - e.clientX)
      }}
    />
  )
}

function FloatingStack({
  close,
  children,
  at,
  moved,
}: {
  close: () => void
  children: React.ReactNode
  at?: Point
  moved: (point: Point) => void
}) {
  const pos = {
    left: Math.min(window.innerWidth - 360, at?.[0] ?? Math.max(6, window.innerWidth * 0.5 - 185)),
    top: Math.min(window.innerHeight - 120, at?.[1] ?? 145),
  }
  const offset = useRef({ x: 0, y: 0 })
  return (
    <section
      className="float-stack"
      style={{
        left: `min(${pos.left}px, 100vw - 360px)`,
        top: `min(${pos.top}px, 100vh - 155px)`,
        maxHeight: `min(71vh, max(148px, 100vh - ${pos.top + 7}px))`,
      }}
    >
      <div
        className="stack-head"
        onPointerDown={(e) => {
          if ((e.target as HTMLElement).closest('button')) return
          e.currentTarget.setPointerCapture(e.pointerId)
          const bounds = e.currentTarget.parentElement!.getBoundingClientRect()
          offset.current = { x: e.clientX - bounds.left, y: e.clientY - bounds.top }
        }}
        onPointerMove={(e) => {
          if (e.currentTarget.hasPointerCapture(e.pointerId))
            moved([
              Math.min(window.innerWidth - 360, Math.max(0, e.clientX - offset.current.x)),
              Math.min(window.innerHeight - 120, Math.max(46, e.clientY - offset.current.y)),
            ])
        }}
      >
        <Grip /> Floating comments <span className="grow" />
        <button onClick={close}>
          <PanelRight />
          Return all
        </button>
      </div>
      <div className="scroll">{children}</div>
    </section>
  )
}

function Trail({ id, x, y, color }: { id: string; x: number; y: number; color: string }) {
  const line = useRef<SVGPathElement>(null)
  useEffect(() => {
    let frame = 0
    const trace = () => {
      const bounds = document.querySelector('.canvas')?.getBoundingClientRect()
      const container = line.current?.closest<HTMLElement>('.floating-note')
      const card = container?.getBoundingClientRect()
      const at = Array.from(document.querySelectorAll(`.trace-${id.replace(/[^\w-]/g, '_')}`))
        .map((el) => el.getBoundingClientRect())
        .filter((rect) => bounds && rect.width && rect.top >= bounds.top && rect.top < bounds.bottom)
        .sort((a, b) => Math.abs(x - a.left) - Math.abs(x - b.left))[0]
      if (container) container.classList.toggle('offscreen', !at)
      if (at && card) {
        const a = at.left + at.width / 2,
          b = at.top + at.height / 2,
          edge = a < card.left + card.width / 2 ? card.left : card.right
        line.current?.setAttribute(
          'd',
          `M${a},${b} C${(a + edge) / 2},${b} ${(a + edge) / 2},${card.top + 24} ${edge},${card.top + 24}`,
        )
      } else line.current?.removeAttribute('d')
      frame = requestAnimationFrame(trace)
    }
    trace()
    return () => cancelAnimationFrame(frame)
  }, [id, x, y])
  return (
    <svg
      aria-hidden="true"
      style={{
        position: 'fixed',
        inset: 0,
        width: '100vw',
        height: '100vh',
        pointerEvents: 'none',
        zIndex: -1,
      }}
    >
      <path ref={line} stroke={`var(--pin-${color})`} strokeDasharray="5 4" strokeWidth="1.6" fill="none" />
    </svg>
  )
}
