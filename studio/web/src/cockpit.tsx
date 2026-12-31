import { useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import {
  AlignLeft,
  ArrowDown,
  ArrowDownWideNarrow,
  ArrowUp,
  BetweenHorizontalStart,
  Bookmark,
  BookOpenText,
  Braces,
  Check,
  ChevronDown,
  ChevronRight,
  ChevronsUpDown,
  Columns2,
  Compass,
  Copy,
  ExternalLink,
  FileText,
  Files,
  History,
  Info,
  LayoutPanelLeft,
  Link,
  ListFilter,
  MessageCircleQuestion,
  MessageSquare,
  MessageSquarePlus,
  PanelLeft,
  PanelRight,
  PanelRightOpen,
  Paperclip,
  PictureInPicture2,
  Plus,
  Quote,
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
  GitCompare,
} from './icons'
import {
  api,
  external,
  nameOf,
  notify,
  pretty,
  readable,
  report,
  short,
  shortNames,
  sourceLink,
  useInputs,
  type Anchor,
  type Changes,
  type Chat,
  type Comment,
  type Diff,
  type Job,
  type Mode,
  type Place,
  type Run,
  type Settings,
  type Setup,
  type View,
  type WritingSettings,
} from './api'
import { About } from './about'
import {
  annotationTitle,
  AskedAbout,
  lines,
  Marker,
  located,
  relocate,
  tone,
  type InlineThread,
  type Surface,
} from './annotations'
import {
  attentionFilter,
  buckets,
  classify,
  needed,
  useAttentionTime,
  type Bucket,
  type Attention,
  type Judgment,
} from './attention'
import {
  basisOf,
  changeKey,
  concernsOf,
  remaining,
  useChangesSince,
  type ChangedFile,
  type Trail,
} from './catch-up'
import { CatchUp, stepsOf, type StepOf } from './catch-up-panel'
import { ChangeStream } from './change-stream'
import { ActivityFeed, Since, unseen } from './changes'
import { copyText, sayCopied, selecting } from './clipboard'
import { attachText } from './ask-box'
import { Conversation } from './conversation'
import {
  beginPen,
  dropPen,
  followPen,
  holdPen,
  targetsFor,
  usePens,
  usual,
  type Drafting,
  type Pen,
} from './drafting'
import { AiAsks, AiWorking } from './glyphs'
import { AiStatus } from './coverage'
import { Confirm, type QueueTarget } from './dialogs'
import { Card, chatAbout, commentsFor, Composer, OneLine, type CardActions, type Write } from './discussions'
import { Editor, type StreamSize } from './editor'
import { ProofDialog, type Proof } from './evidence'
import { Explorer } from './explorer'
import { Files as ReviewFiles, FileViewer, type ShownFile } from './files'
import {
  densities,
  layoutChoice,
  layouts,
  useReviewLayout,
  type CommentLayout,
  type Density,
  type LayoutChoice,
} from './layout'
import { Leads } from './leads'
import { LiveState, useLiveReview } from './live-review'
import { Mentions, useDirectory } from './mentions'
import { Menu, Panel, type MenuItem, type Spot } from './menu'
import { blank, jot, notebookFor, written } from './notebook'
import { FloatingStack, Notes } from './notes'
import { Face } from './people'
import { RunLimits, when } from './progress'
import { Submission } from './publication'
import {
  anotherAbout,
  Asking,
  byUrgency,
  placeOf,
  standing,
  TalkList,
  tally,
  type Questions,
  type Talk,
} from './questions'
import { Versions, type VersionMark } from './ruler'
import type { Runs } from './runs'
import { reviewersOf, SignOff, VoteLabel } from './signoff'
import { languageOf } from './snippets'
import { writerOf } from './speakers'
import { Separator } from './split'
import { PrStatus, stateOf, usePrActions, type StateResult } from './status'
import {
  FloatingTalk,
  FrameButtons,
  TalkIndex,
  talkName,
  TalkTabs,
  titleOf,
  useShelf,
  type Layout,
} from './talks'
import { ThreadDecisions } from './thread-decisions'
import {
  arrangeComments,
  asideSummary,
  findingText,
  gather,
  isReady,
  lasting,
  laterChecks,
  quietSections,
  sorts,
  together,
  unwritten,
  type Section,
  type Sort,
} from './triage'
import { giveUp, onRevisit } from './trail'
import { Empty, Loading, Modal } from './ui'
import { carryLine } from './reading-position'
import type { FileChange } from './tracked'
import { learn } from './vocabulary'
import { everyone, heard, picky, Voices, type Facets } from './voices'
import { Habits } from './writing'

type Props = {
  url: string
  initial: View
  setup: Setup
  jobs: Job[]
  runs: Runs
  questions: Questions
  /** A conversation somebody asked for from outside this review. */
  conversation?: { talk: Talk }
  track: (id: string) => void
  retry: (job: Job) => void
  markSeen: (id: string) => void
  stamp: number
  close: () => void
  run: (targets: QueueTarget[], previous?: string) => void
  settings: () => void
  /** Keep a choice made while working, as Preferences would. */
  prefer: (change: Partial<Settings>) => void
  /** Azure confirmed a new status for this pull request. */
  confirmed: (result: StateResult) => void
  /** What this review shows now, for its tab and the lists. */
  observed: (view: View) => void
  /** The page with the conversations of all reviews. */
  everywhere: () => void
  /** Bring this review to the front, wherever the reader is. */
  front: () => void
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
const without = <T,>(all: Record<string, T> | undefined, key: string) => {
  const { [key]: _, ...rest } = all ?? {}
  return rest
}
const noRuns: Run[] = []
const panels = ['Discuss', 'Agent', 'Activity', 'Details']
const clean = (s: string) => s?.replace(/^refs\/heads\//, '')
const isMarkdown = (path: string) => /\.(md|markdown|mdown|mdx)$/i.test(path)
const fileDir = (path: string) => path.substring(0, path.lastIndexOf('/')) || '/'
const normalized = (path?: string) => path?.replaceAll('\\', '/').replace(/^(?:\.\/|\/)+/, '')
/** Files by their name now, or by the one they had before. */
function pathsOf(files: any[]) {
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
}
const compareLines = (a: Comment, b: Comment) =>
  (a.start || 0) - (b.start || 0) || a.side.localeCompare(b.side) || a.id.localeCompare(b.id)

export default function Cockpit({
  url,
  initial,
  setup,
  jobs,
  runs: ai,
  questions,
  conversation,
  close,
  stamp,
  run,
  settings,
  prefer,
  track,
  retry,
  markSeen,
  confirmed,
  observed,
  everywhere,
  front,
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
  // One changed file needs no list, and opening it there says nothing about others.
  // Nor can its comments be narrowed down to it: the rest is about the whole review.
  const lone = initial.session.files.length === 1,
    left = lone ? !!panes.single : (panes.left ?? true),
    fileOnly = !lone && !!panes.fileOnly
  const { width, treeWidth, right = true, sort = 'relevance' } = panes
  /** A document that shows its changes looks the same whichever versions are compared. */
  const pageMode = (path: string): Mode => {
    const { tracked, mode } = presentation.pageOf(path)
    return (tracked && mode) || 'both'
  }
  const {
    mode = continuous ? 'split' : isMarkdown(file) ? pageMode(file) : initial.document ? 'code' : 'split',
    wrap = !continuous && (isMarkdown(file) || initial.document),
    hidden = continuous,
  } = reader
  const inspect = (right: boolean) => options({ right }),
    tree = (open: boolean) => options(lone ? { single: open } : { left: open }),
    only = (fileOnly: boolean) => !lone && options({ fileOnly })
  const [facets, hear] = useState<Facets>(everyone)
  const [panel, tab] = useState(initial.reportId ? 'Agent' : 'Discuss'),
    [discussionFilter, filterBy] = useState('All'),
    [selection, select] = useState<Anchor>(),
    [creating, compose] = useState(false)
  const [chosen, focus] = useState(''),
    [text, search] = useState(''),
    [collapsed, toggle] = useState<string[]>([])
  const [fileFilter, filterFiles] = useState('All')
  const [reveal, showInline] = useState<string>()
  const [fileSections, foldFile] = useState<Record<string, boolean>>({})
  const [hovered, highlight] = useState<string[]>([])
  const directory = useDirectory(view)
  const [jump, requestJump] = useState<string>()
  const [original, openOriginal] = useState<{ id: string; iteration: number; file: string }>()
  const sourceHover = useRef(false),
    /** The card under the pointer. */
    pointed = useRef('')
  const hoverTimer = useRef<number | undefined>(undefined)
  const notebook = notebookFor(url)
  const composing = useRef(blank(''))
  const lifted = useRef(new Set<string>())
  const [marking, setMarking] = useState('')
  const [codeMenu, showCodeMenu] = useState<{ at: Spot; anchor: Anchor }>(),
    [copied, setCopied] = useState(0)
  useEffect(() => {
    if (!copied) return
    const done = window.setTimeout(() => setCopied(0), 1500)
    return () => window.clearTimeout(done)
  }, [copied])
  const shelf = useShelf(setup.settings.conversations.layout, (n) => {
      // Over the code, where it was asked, and not over the comments beside it.
      const code = root.current?.querySelector('.viewer')?.getBoundingClientRect(),
        w = 440,
        h = Math.min(620, window.innerHeight - 190)
      return {
        w,
        h,
        x: (code ? code.right : window.innerWidth) - w - 22 - (n % 5) * 34,
        y: (code ? code.top + 52 : 170) + (n % 5) * 30,
      }
    }),
    { chat } = shelf
  const [asking, showAsking] = useState<{ at: Spot; anchor: Anchor }>()
  const [proof, showProof] = useState<Proof>(),
    [busy, wait] = useState(false),
    [preview, submitPreview] = useState<any>(),
    [vote, voting] = useState('')
  const [found, setRuns] = useState<Run[]>(),
    runs = found ?? noRuns,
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
  // The reviews say which older drafts still matter. Until they have been read, any
  // order or number would be a guess that changes a moment later.
  const checking = !found && (triage || panel === 'Agent')
  const attentionMode = discussionFilter === attentionFilter || Object.hasOwn(buckets, discussionFilter)
  const filter = panel !== 'Discuss' || (!triage && attentionMode) ? 'All' : discussionFilter
  const files: any[] = compare ? historicalFiles || [] : s.files || []
  const paths = useMemo(() => pathsOf(files), [files])
  const names = useMemo(() => shortNames(files.map((f) => f.path)), [files])
  const fileName = (path: string) => names.get(path) ?? nameOf(path)
  const selectedRun = chosenRun
    ? runs.find((r) => r.id === chosenRun)
    : runs.find((r) => r.completed) || runs[0]
  const runId = selectedRun?.id
  const { deck, update } = presentation.cards(panel, runId)
  const pinned = new Set(deck.pinned ?? [])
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
        .catch((e) => {
          if (current()) setRuns((old) => old ?? noRuns)
          report(e)
        })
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
  const available = files.some((f) => f.path === file),
    reading = useRef<{ key: string; path: string; text: string }>(undefined)
  useInputs(
    (current) => {
      pair(undefined)
      if (!file || !available || continuous) return
      broke('')
      api<Diff>('diff', { url, file, from, to })
        .then((d) => {
          learn(url, d)
          if (!current()) return
          // Other versions of the same file begin where the reader is, not at the top.
          const was = reading.current,
            at = was && was.key !== presentation.key && was.path === d.path && presentation.positionOf(was.key)
          if (at)
            presentation.begin(presentation.key, {
              ...at,
              line: carryLine(was.text, (d.right.text ?? '').replace(/\r\n?/g, '\n'), at.line),
            })
          reading.current = {
            key: presentation.key,
            path: d.path,
            text: (d.right.text ?? '').replace(/\r\n?/g, '\n'),
          }
          pair({ key: presentation.key, diff: d })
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
    const note = composing.current
    // Undo may have put its text back in the meantime. Only an empty note goes, not what took its place.
    if (!written(note) && notebook.files.get(note.file) === note) notebook.files.delete(note.file)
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
  const later = useMemo(() => laterChecks(runs, view.comparison), [runs, view.comparison])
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
    return local || compare ? all : [...all, ...unwritten(later, runs)]
  }, [view, runs, later, positions, local, compare, to])
  const findings = useMemo<Comment[]>(
    () =>
      board?.report?.run_id === runId
        ? board?.report?.findings?.map((f: any) => ({
            id: `${runId}:${f.id}`,
            kind: 'finding',
            run: runId,
            finding: f.id,
            title: f.concern.title,
            author: writerOf({ author: 'ai', author_name: board.status.run.reviewer }).name,
            voices: [writerOf({ author: 'ai', author_name: board.status.run.reviewer })],
            raw: f,
            private: f.private,
            roles: selectedRun?.origins[f.id]?.roles,
            profile: selectedRun?.profile,
            draftId: selectedRun?.origins[f.id]?.draft,
            body: findingText(f),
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
  const gathered = useMemo(() => gather(comments), [comments])
  /** The card a comment is on: its own, or the discussion it answers. */
  const homeOf = (c: Comment) =>
    (c.kind === 'draft' && c.raw.thread_id && gathered.find((t) => t.id === `thread:${c.raw.thread_id}`)) || c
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
  const attention = useMemo(() => {
    if (local || compare) return new Map<string, Attention>()
    const all = classify(view, comments, judgments, presentation.attention, attentionTime, later)
    for (const c of gathered) if (c.responses) all.set(c.id, together(c, all))
    return all
  }, [local, compare, view, comments, gathered, judgments, presentation.attention, attentionTime, later])
  // Older drafts that still matter: find the lines they were written about in this version.
  const dated =
    compare || !found
      ? ''
      : comments
          .filter(
            (c) =>
              c.kind === 'draft' &&
              c.stale &&
              c.start &&
              c.raw.operation_type === 'comment' &&
              attention.get(c.id)?.bucket !== 'aside',
          )
          .map((c) => c.id)
          .join('\n')
  const [placed, foundPlaces] = useState<{ of?: string; at: Record<string, Place> }>({ at: {} })
  useInputs(
    (current) => {
      if (!dated) return
      const of = view.comparison
      api('places', { url, ids: dated.split('\n') })
        .then((at) => {
          if (current()) foundPlaces({ of, at })
        })
        .catch(() => {})
    },
    [dated, view.comparison],
  )
  // Discarding or moving one draft says nothing about where the others are.
  const places = placed.of === view.comparison ? placed.at : undefined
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
      (panel === 'Agent' ? findings : gathered).map((c) => {
        const path =
          c.kind === 'draft' && historic && originalIteration(c) === to ? c.raw.anchor?.file || c.file : c.file
        const atOrigin = c.kind !== 'thread' && historic && !from && originalIteration(c) === to
        const shown = { ...c, file: paths.resolve(path) || normalized(path), atOrigin }
        const now = !compare && c.stale ? places?.[c.id] : undefined
        return now
          ? {
              ...shown,
              start: now.start,
              end: now.end,
              col_start: undefined,
              col_end: undefined,
              place: { same: now.same },
            }
          : shown
      }),
    [panel, findings, gathered, paths, historic, from, to, history, selectedRun?.iteration, places, compare],
  )
  const anchored = useMemo(() => {
    const map = new Map<string, Comment[]>()
    const available = toDisplay
      .filter((c) => {
        if (!c.file || !c.start) return false
        if (c.atOrigin || c.place) return true
        if (c.stale) return false
        if (c.kind === 'thread') return !compare || !!positions
        if (historic) return false
        return c.side !== 'left' || (c.raw.base_iteration || undefined) === from
      })
      // Older drafts are found a moment later. They count on from the others, so no
      // number that is already on screen changes.
      .sort((a, b) => Number(!!a.place) - Number(!!b.place) || compareLines(a, b))
    for (const c of available) {
      const list = map.get(c.file!) ?? []
      list.push({ ...c, ordinal: list.length + 1 })
      map.set(c.file!, list)
    }
    return map
  }, [toDisplay, historic, from, positions, compare])
  const inFile = useMemo(() => anchored.get(file) ?? [], [anchored, file])
  const byId = useMemo(() => new Map(inFile.map((c) => [c.id, c])), [inFile])
  const setAside = (c: Comment) => attention.get(c.id)?.bucket === 'aside'
  const here = (c: Comment) => !fileOnly || c.file === file
  const scope = triage ? toDisplay.filter((c) => here(c) && heard(c, facets)) : []
  const attentionCount = scope.filter((c) => needed(attention.get(c.id))).length
  const countOf = (bucket: Bucket) => scope.filter((c) => attention.get(c.id)?.bucket === bucket).length
  const passing = useMemo(() => {
    const listed = (c: Comment): boolean =>
      !!c.responses?.some(listed) ||
      filter === 'All' ||
      (filter === attentionFilter && (needed(attention.get(c.id)) || setAside(c))) ||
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
      (filter === 'Approved' && c.status === 'pending' && c.kind === 'draft')
    return toDisplay.filter(listed)
  }, [toDisplay, filter, me, attention, triage])
  const filtered = useMemo(() => passing.filter((c) => heard(c, facets)), [passing, facets])
  const currentFile = filtered.filter((c) => c.file === file)
  // The order depends on the comments, never on the file being read. Otherwise
  // Next could loop over the first two files and strand later comments.
  const sections = useMemo(
    () =>
      arrangeComments(fileOnly ? filtered.filter((c) => c.file === file) : filtered, sort, {
        attention,
        mode: panel === 'Agent' ? 'report' : triage ? 'triage' : 'plain',
        position: (a, b) =>
          paths.index(a.file) - paths.index(b.file) || (a.file && a.file === b.file ? compareLines(a, b) : 0),
        fileName,
        now: attentionTime,
      }),
    [filtered, fileOnly, file, sort, attention, panel, triage, paths, names, attentionTime],
  )
  const visible = sections.flatMap((s) => s.items)
  const visibleIds = new Set(visible.map((c) => c.id))
  const isOpen = (s: Section) =>
    s.items.some((c) => c.id === chosen) ||
    ((lasting(s.key) ? panes.sections : fileSections)?.[s.key] ??
      (sections.length === 1 || picky(facets) > 0 || !quietSections.includes(s.key)))
  const fold = (s: Section, open: boolean) => {
    if (!open && s.items.some((c) => c.id === chosen)) focus('')
    if (lasting(s.key)) options({ sections: { ...panes.sections, [s.key]: open } })
    else foldFile((old) => ({ ...old, [s.key]: open }))
  }
  const reachable = checking ? [] : sections.filter((s) => !s.title || isOpen(s)).flatMap((s) => s.items)
  /** Comments opened from the text while the list leaves them out. */
  const [peeked, peek] = useState<string[]>([])
  useEffect(() => peek([]), [filter, facets, panel, file])
  // The text keeps a hint of every comment, also of those that are done or not in the list.
  const markers = useMemo(() => {
    const ids = new Set(filtered.map((c) => c.id))
    const why = (c: Comment) => {
      if (!ids.has(c.id)) return 'Not in this list'
      const a = attention.get(c.id)
      if (isReady(c) || !a || !['done', 'later', 'aside'].includes(a.bucket)) return
      return a.bucket === 'later' ? `Snoozed ${a.reason[0].toLowerCase()}${a.reason.slice(1)}` : a.reason
    }
    return new Map(
      [...anchored].map(([path, items]) => [
        path,
        items.map((c) => {
          const quiet = why(c)
          return quiet ? { ...c, quiet } : c
        }),
      ]),
    )
  }, [anchored, filtered, attention])
  const listed = new Set(filtered.map((c) => c.id)),
    eligible = (markers.get(file) ?? emptyMarkers).filter((c) => listed.has(c.id))
  const counts = useMemo(() => {
    const all = new Map<string, number>()
    for (const c of filtered)
      if (c.file && attention.get(c.id)?.bucket !== 'aside') all.set(c.file, (all.get(c.file) ?? 0) + 1)
    return all
  }, [filtered, attention])
  const freshFiles = new Set(
    toDisplay.flatMap((c) => (c.kind === 'thread' && c.file && fresh.has(c.raw.id) ? [c.file] : [])),
  )
  const agentNotes = panel === 'Agent' && !picky(facets)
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
  const placeOfCard = (c: Comment) =>
    // On Azure it has another name, and stays where it was written.
    deck.inline?.[c.id] ?? (c.kind === 'thread' && c.draftId ? deck.inline?.[c.draftId] : undefined)
  const onPage = (markers.get(file) ?? emptyMarkers).filter((c) => {
    if (!listed.has(c.id) && !peeked.includes(c.id)) return false
    if (floats[c.id] || stack.includes(c.id) || (c.side === 'left' && mode !== 'split' && !diff?.right.missing))
      return false
    const choice = placeOfCard(c)?.surface
    return choice ? choice !== 'panel' : layout === 'inline'
  })
  const expandedIds = new Set(onPage.map((c) => c.id))
  const usualDensity = panes.density ?? 'expanded'
  const ownDensity = (id: string): Density | undefined =>
    deck.density?.[id] ?? (deck.minimized?.includes(id) ? 'minimized' : undefined)
  function setDensity(density: Density | undefined, ...ids: string[]) {
    update((old) => {
      const next = { ...old.density }
      for (const id of ids)
        if (density) next[id] = density
        else delete next[id]
      return { ...old, density: next, minimized: old.minimized?.filter((id) => !ids.includes(id)) }
    })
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
      }
    })
  }
  function dock(...ids: string[]) {
    update((old) => {
      const locations = { ...old.floats },
        places = { ...old.inline }
      for (const id of ids) {
        delete locations[id]
        places[id] = { surface: 'panel' }
      }
      return {
        ...old,
        floats: locations,
        pinned: old.pinned?.filter((k) => !ids.includes(k)),
        stack: stacked.filter((k) => !ids.includes(k)),
        inline: places,
      }
    })
  }
  function selectPanel(name: string) {
    if (name !== panel) {
      showInline(undefined)
      hear(everyone)
      highlight([])
      focus('')
    }
    tab(name)
    inspect(true)
    shelf.hide()
    // A comment being written in the code stays open beside any panel. One in
    // the panel itself is put away with it, and comes back with it.
    if (creating && !selection && !['Discuss', 'Agent'].includes(name)) leave()
    if (!creating && name === 'Discuss') resume(file)
  }
  function talk(c: Chat, where?: Layout) {
    present(
      {
        ...c,
        commit: historic ? history.find((i) => i.id === to)?.source_commit : s.iteration.source_commit,
        basis: from,
        destination: compare ? to || s.iteration.id : undefined,
        historical: historic,
      },
      where,
    )
  }
  function present(c: Chat, where?: Layout) {
    if (shelf.show(c, where) === 'docked') inspect(true)
  }
  const passageTopic = (anchor: Anchor) =>
    `source:${anchor.file}:${from || 0}:${to || s.iteration.id}:${anchor.side}:${anchor.start}:${anchor.col_start ?? 0}:${anchor.end}:${anchor.col_end ?? 0}`
  const askAbout = (anchor: Anchor, more: Partial<Chat> = {}) =>
    talk({ topic: passageTopic(anchor), title: 'Selected passage', anchor, ...more })
  const newTalk = () => talk({ topic: anotherAbout('review'), title })
  /** Back to where the talking stopped, or to the first question about this review. */
  function openLast() {
    const last = shelf.docked.find((c) => c.topic === shelf.front) ?? shelf.docked.at(-1)
    if (last) present(last)
    else talk({ topic: 'review', title })
  }
  /** One click asks about the code. Everything else you can do with it in a conversation is behind the arrow. */
  function askItems(anchor: Anchor): (MenuItem | false | 'line')[] {
    const topic = passageTopic(anchor),
      exact = talks.some((t) => t.topic === topic) || shelf.chats.some((c) => c.topic === topic),
      another = exact ? anotherAbout(topic) : topic,
      overlapping = ({ topic, place }: Talk) =>
        topic.startsWith('source:') &&
        !!place?.anchor?.start &&
        place.commit === s.iteration.source_commit &&
        paths.resolve(place.anchor.file) === anchor.file &&
        place.anchor.side === anchor.side &&
        place.anchor.start <= anchor.end &&
        anchor.start <= place.anchor.end,
      here = talks
        .filter((t) => t.topic !== topic && (placeOf(t.topic) === topic || overlapping(t)))
        .sort(byUrgency),
      others = talks
        .filter((t) => t.topic !== topic && !here.includes(t) && !t.settled)
        .sort((a, b) => b.at.localeCompare(a.at))
        .slice(0, 4),
      called = (t: Talk) => {
        const name = t.name || t.question || nameTalk(t)
        return name.length > 42 ? name.slice(0, 41).trimEnd() + '…' : name
      }
    return [
      {
        label: exact ? 'Go on about this code' : 'Ask about this code',
        icon: Sparkles,
        hint: 'Ctrl+I',
        run: () => askAbout(anchor),
      },
      {
        label: 'Explore an idea',
        icon: Compass,
        run: () => askAbout(anchor, { topic: another, mode: 'explore', sees: { review: false } }),
      },
      {
        label: 'Ask something general',
        icon: MessageCircleQuestion,
        run: () =>
          talk({
            topic: anotherAbout('idea'),
            title: 'A general question',
            anchor,
            sees: { review: false, place: false },
          }),
      },
      exact && {
        label: 'New conversation here',
        icon: MessageSquarePlus,
        run: () => askAbout(anchor, { topic: another }),
      },
      'line',
      ...here.map((t) => ({ label: called(t), icon: Sparkles, run: () => converse(t) })),
      'line',
      ...others.map((t) => ({
        label: `Add to “${called(t)}”`,
        icon: Paperclip,
        run: () => void addTo(t, anchor),
      })),
    ]
  }
  /** Put code in front of the agents of another conversation. It goes along with the next question there. */
  async function addTo(t: Talk, anchor: Anchor) {
    const place = [nameOf(anchor.file), lines(anchor)].filter(Boolean).join(' ')
    try {
      const code = await attachText(place, `${anchor.file} ${lines(anchor)}\n\n${anchor.text ?? ''}`)
      converse(t, [code])
    } catch (e) {
      report(e)
    }
  }
  /** What the right mouse button offers for code: the choices beside a selection, and more ways to take it along. */
  function codeItems(anchor: Anchor): (MenuItem | false | 'line')[] {
    const where = lines(anchor),
      removed = anchor.side === 'left' && mode === 'inline',
      version = anchor.side === 'left' ? (from ? `v${from}` : 'before the change') : `v${to || s.iteration.id}`
    return [
      {
        label: removed ? `Copy removed ${where}` : `Copy ${where}`,
        icon: Copy,
        hint: 'Ctrl+C',
        run: () => {
          // In rendered text and removed lines the browser knows best which part is selected.
          const part = (anchor.origin === 'preview' || removed) && selecting()
          if (!part || !document.execCommand('copy')) void copyText(anchor.text ?? '', `Copied ${where}`)
        },
      },
      {
        label: 'Copy with file and lines',
        icon: Quote,
        run: () =>
          void copyText(
            `\`${anchor.file}\` ${where}${s.iteration.id ? ` (${version})` : ''}\n\n\`\`\`${languageOf(anchor.file)}\n${anchor.text ?? ''}\n\`\`\`\n`,
            `Copied ${where} with its place`,
          ),
      },
      !local && {
        label: 'Copy link',
        icon: Link,
        run: () => void copyText(sourceLink(url, anchor.file, anchor.start), 'Link copied'),
      },
      'line',
      !historic &&
        !creating && {
          label: `${doc ? 'Note' : 'Comment'} on ${where}`,
          icon: MessageSquare,
          hint: 'Ctrl+Enter',
          run: () => create(anchor),
        },
      ...askItems(anchor),
    ]
  }
  const talks = useMemo(() => questions.of(url), [questions, url])
  /** The conversation behind a comment, by the draft it was. */
  const behind = useMemo(
    () => new Map(talks.flatMap((t) => (t.wrote ?? []).map((w): [string, Talk] => [w.draft, t]))),
    [talks],
  )
  const talksAbout = useMemo(() => {
    const about = new Map<string, Talk[]>()
    for (const t of talks) {
      const place = placeOf(t.topic),
        [kind, id] = place.split(':'),
        key = kind === 'thread' ? `thread:${id}` : place
      about.set(key, [...(about.get(key) ?? []), t])
    }
    return about
  }, [talks])
  const asked = useMemo(() => {
    const states = new Map<string, 'needs' | 'working' | 'failed' | 'answered'>()
    for (const [id, list] of talksAbout) {
      const { needs, open, failed, answered } = tally(list)
      if (needs.length) states.set(id, 'needs')
      else if (open) states.set(id, 'working')
      else if (failed.length) states.set(id, 'failed')
      else if (answered.length) states.set(id, 'answered')
    }
    return states
  }, [talksAbout])
  /** What a conversation starts from, wherever its comment is now. */
  function chatOf(t: Talk): Chat {
    const place = placeOf(t.topic)
    if (place === 'review') return { topic: t.topic, title }
    const [kind, id, reply] = place.split(':'),
      key = kind === 'thread' ? `thread:${id}` : place
    const c = comments.find((c) => c.id === key) ?? findings.find((c) => c.id === key)
    if (c)
      return {
        ...chatAbout(c, reply && c.raw.comments?.find((m: any) => m.id === Number(reply))),
        topic: t.topic,
      }
    return { ...t.place, topic: t.topic, title: t.place?.title || t.title || 'Private conversation' }
  }
  const nameTalk = (t: Talk) => talkName(chatOf(t))
  /** Lines the reader wants to see that belong to no comment. */
  const [spot, shine] = useState<Comment>()
  const passage = (topic: string, file: string, at: Anchor, title: string, status = 'read'): Comment => ({
    id: topic,
    kind: 'talk',
    title,
    status,
    file,
    side: at.side,
    start: at.start,
    end: at.end,
    col_start: at.col_start,
    col_end: at.col_end,
    author: 'You',
    body: '',
    when: '',
    raw: {},
  })
  const marked = useRef(new Map<string, { diff: Diff; talks: Talk[]; own: Comment[]; all: Comment[] }>())
  /** What is marked beside the lines of a file: its comments, and the conversations about its lines. The code can have
   * moved on since somebody asked, so a passage is looked up by its words, and left out if it can't be found. */
  function marksIn(diff: Diff) {
    const own = markers.get(diff.path) ?? emptyMarkers,
      kept = marked.current.get(diff.path)
    if (kept?.diff === diff && kept.talks === talks && kept.own === own) return kept.all
    const passages = talks.flatMap((t) => {
      const at = t.place?.anchor
      if (!at?.start || t.settled || !t.topic.startsWith('source:') || paths.resolve(at.file) !== diff.path)
        return []
      const found =
        t.place!.commit === s.iteration.source_commit && !compare
          ? at
          : relocate((at.side === 'left' ? diff.left : diff.right).text ?? '', at)
      return found ? [passage(t.topic, diff.path, found, t.name || t.question || nameTalk(t), standing(t))] : []
    })
    const all = passages.length ? [...own, ...passages] : own
    marked.current.set(diff.path, { diff, talks, own, all })
    return all
  }
  /** Files with a conversation that has something to say. */
  const talksIn = useMemo(() => {
    const files = new Map<string, Talk[]>()
    for (const t of tally(talks).news) {
      const c = chatOf(t),
        path = paths.resolve(c.comment?.file ?? c.anchor?.file)
      if (path) files.set(path, [...(files.get(path) ?? []), t])
    }
    return files
  }, [talks, comments, paths])
  /** What the workspace starts with when nothing is open in it. */
  const [nothingYet] = useState<Chat>(() => ({ topic: anotherAbout('review'), title }))
  /** Open a private conversation again. */
  function converse(t: Talk, bring?: Chat['bring']) {
    const next = { ...chatOf(t), bring },
      { commit, version } = t.place ?? {}
    // A passage from another version is still about that version.
    if (next.comment || !next.anchor || !commit || commit === s.iteration.source_commit) return talk(next)
    present({ ...next, commit, destination: next.destination ?? version, historical: true })
  }
  /** The same by its topic, also right after it began. */
  const conversing = (topic: string) => {
    const known = questions.find(url, topic),
      open = shelf.chats.find((c) => c.topic === topic)
    if (known) converse(known)
    else if (open) present(open)
  }
  const goOn = useRef(conversing)
  goOn.current = conversing
  useInputs(() => {
    if (conversation) converse(conversation.talk)
  }, [conversation])
  function navigate(wanted: Comment) {
    const c = homeOf(wanted)
    // Selecting an old or file-level card must still advance traversal, even if
    // this comparison has no line to reveal for it.
    const selectCard = (jumpToSource: boolean) => {
      focus(c.id)
      // A card that was clicked is still under the pointer, and so is its line.
      highlight(pointed.current === c.id ? [c.id] : [])
      requestJump(jumpToSource && c.start ? c.id : undefined)
      inspect(true)
      requestAnimationFrame(() => {
        const card = root.current?.querySelector(`[data-comment="${CSS.escape(wanted.id)}"]`)
        if (!card?.closest('.inline-thread')) card?.scrollIntoView({ block: 'nearest' })
        root.current?.querySelector('.file.chosen')?.scrollIntoView({ block: 'nearest' })
      })
    }
    if (c.file) {
      const target = paths.resolve(c.file)
      // Its card says why there is no line to go to, and links to the version it was written on.
      if (c.start && !located(c)) return selectCard(false)
      if (!target) {
        selectCard(false)
        notify('This path is not part of the selected comparison.')
        return
      }
      choose(target)
      if (c.start) uncover({ file: target, side: c.side } as Anchor)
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
  /** Go to a comment. The list stays as it is when it can show the comment. */
  function visitComment(wanted: Comment) {
    const c = homeOf(wanted)
    if (panel !== 'Discuss' || chat) selectPanel('Discuss')
    if (panel !== 'Discuss' || !filtered.some((shown) => shown.id === c.id)) {
      filterBy('All')
      hear(everyone)
    }
    // Its file opens with it. Only a comment on the whole pull request has none.
    if (!paths.resolve(c.file)) only(false)
    navigate(wanted)
  }
  /** Open one Azure discussion, from the change strip or the activity list. */
  function openThread(id: number) {
    const target = comments.find((c) => c.id === `thread:${id}`)
    if (!target) return notify('Return to the latest comparison to view this discussion.')
    const path = paths.resolve(target.file)
    presentation.cards('Discuss', undefined, path).update((old) => ({
      ...old,
      minimized: old.minimized?.filter((k) => k !== target.id),
      density: { ...old.density, [target.id]: 'expanded' },
      replies: { ...old.replies, [target.id]: true },
      inline: layout === 'markers' ? { ...old.inline, [target.id]: { surface: 'source' } } : old.inline,
    }))
    visitComment(target)
  }
  const showVersions = (a: number | undefined, b: number | undefined) => {
    base(a)
    dest(b === s.iteration.id ? undefined : b)
  }
  function next(direction: number) {
    if (!reachable.length) return
    const i = reachable.findIndex((c) => c.id === chosen)
    // By place, start in the file being read. By relevance, start with what matters most.
    const nearby = sort === 'place' ? reachable.filter((c) => c.file === file) : []
    const start = nearby.length ? nearby : reachable
    navigate(
      i < 0
        ? direction > 0
          ? start[0]
          : start[start.length - 1]
        : reachable[(i + direction + reachable.length) % reachable.length],
    )
  }
  useEffect(() => {
    const ask = (e: KeyboardEvent) => {
      if (!(e.ctrlKey || e.metaKey) || e.altKey || e.shiftKey || e.key.toLowerCase() !== 'i') return
      if (document.querySelector('dialog[open]')) return
      e.preventDefault()
      e.stopPropagation()
      if (selection) askAbout(selection)
      else openLast()
    }
    window.addEventListener('keydown', ask, true)
    return () => window.removeEventListener('keydown', ask, true)
  })
  useEffect(() => {
    if (!selection || creating) return
    const drop = (e: KeyboardEvent) => {
      if (e.key !== 'Escape' || e.defaultPrevented || document.querySelector('dialog[open], [role=menu]'))
        return
      if ((e.target as HTMLElement).closest?.('textarea:not(.inputarea), input, select')) return
      document.getSelection()?.removeAllRanges()
      select(undefined)
    }
    window.addEventListener('keydown', drop)
    return () => window.removeEventListener('keydown', drop)
  }, [selection, creating])
  // Back and forward can lead to a place in another file, or in the rendered text of this one.
  const revisiting = useRef((_: string) => {})
  revisiting.current = (wanted) => {
    const path = paths.resolve(wanted)
    if (!path || continuous) return giveUp()
    const shown = presentation.readerOf(path).mode ?? (isMarkdown(path) ? pageMode(path) : undefined)
    if (shown !== 'both' && shown !== 'preview') updateReader({ mode: 'both' }, path)
    choose(path)
  }
  useEffect(() => onRevisit((path) => revisiting.current(path)), [])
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
    if (!scroll) pointed.current = ids[0] ?? ''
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
  /** A number in the text opens its comment there. The same click puts it back. */
  function marker(
    id: string,
    surface: Surface = mode === 'preview' ? 'preview' : 'source',
    group: string[] = [id],
    replace?: string,
  ) {
    // A conversation about a comment has the comment's name. The number is always the comment.
    const c = inFile.find((c) => c.id === id),
      talk = !c && talks.find((t) => t.topic === id)
    if (talk) return converse(talk)
    if (creating) return
    if (!c?.start) return
    const open = replace ? [] : group.filter((key) => expandedIds.has(key))
    if (open.length) {
      dock(...open)
      highlight([])
      return
    }
    if (c.side === 'left' && mode !== 'split' && !diff?.right.missing) updateReader({ mode: 'split' })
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
        density: without(old.density, id),
        inline: places,
      }
    })
    if (!listed.has(id)) peek((old) => [...old, id])
    select(undefined)
    focus(id)
    showInline(id)
    hover([id])
  }
  /** The same from a card, wherever its file is. */
  function showInText(c: Comment) {
    const target = paths.resolve(c.file)
    if (target === file || expandedIds.has(c.id)) return marker(c.id)
    if (!target || !located(c)) return navigate(c)
    presentation.cards(panel, runId, target).update((old) => ({
      ...old,
      stack: old.stack?.filter((k) => k !== c.id),
      minimized: old.minimized?.filter((k) => k !== c.id),
      density: without(old.density, c.id),
      inline: { ...old.inline, [c.id]: { surface: 'source' } },
    }))
    navigate(c)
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
      // A like or a new status is a decision already. It follows how comments are saved.
      const approve =
        args.approve ?? (['state', 'reaction'].includes(action) && setup.settings.writing.approve_on_save)
      const result = await api('draft', { url, revision: s.revision, action, ...args, approve })
      install(result.view)
      if (args.conversation) void questions.refresh().catch(report)
      if (result.waits) notify(`Saved as a draft. ${result.waits}`, true)
      if (['create', 'reply', 'state', 'reaction', 'reanchor', 'restore'].includes(action)) {
        // Stay in the list being worked on when it will show the new draft.
        if (panel !== 'Discuss' || ![attentionFilter, 'All', 'Drafts'].includes(filter)) {
          selectPanel('Discuss')
          filterBy('All')
        } else if (shelf.at === 'expanded' || (chat && args.conversation === chat.topic))
          notify(approve ? 'Saved and approved' : 'Saved as a draft', false, {
            label: 'Show it',
            run: () => shelf.hide(),
          })
        else shelf.hide()
        // What was just written is yours, so a filter on someone else would hide it.
        // A draft that only moved keeps its author and its place in the list.
        const moved = action === 'reanchor',
          yours = { voices: [{ key: 'you' }] } as Comment
        if (!moved && !heard(yours, facets)) hear(everyone)
        if (action === 'restore' || (action === 'create' && !args.file)) only(false)
        const op = result.view.session.draft_operations[result.id],
          home = op?.thread_id && gathered.some((c) => c.id === `thread:${op.thread_id}`)
        focus(home ? `thread:${op.thread_id}` : result.id)
        // What was written in the text is read there.
        if (action === 'create' && args.start && ['source', 'preview'].includes(args.origin as string))
          presentation.cards('Discuss', undefined, args.file as string).update((old) => ({
            ...old,
            inline: { ...old.inline, [result.id]: { surface: args.origin as Surface } },
          }))
        if (action === 'state' || action === 'reaction')
          notify(
            approve && !result.waits
              ? 'Approved. Submit your review to apply it on Azure.'
              : 'Saved as a draft. Approve and submit to apply on Azure.',
          )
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
  /** Older drafts whose words are all still there stay with them. */
  async function keepSettled(items: Comment[]) {
    const moves = items.map(({ id, file, start, end }) => ({ id, file, start, end }))
    if (await write('reanchor_many', { moves, commit: s.iteration.source_commit }))
      notify(`${moves.length} drafts moved to v${s.iteration.id}. Approve the ones you want to publish.`)
  }
  /** Put away every older draft that has nothing left to say. */
  async function discardAside(items: Comment[]) {
    const ids = items.map((c) => c.id)
    try {
      const result = await api('draft', { url, revision: s.revision, action: 'delete_many', ids })
      install(result.view)
      notify(`${ids.length} older ${ids.length === 1 ? 'draft' : 'drafts'} discarded`, false, {
        label: 'Undo',
        run: () => {
          const { revision } = visit.current.view.session
          api('draft', { url, revision, action: 'restore_many', ids })
            .then((restored) => install(restored.view))
            .catch(report)
        },
      })
    } catch (e) {
      report(e)
      load()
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
  // What happened since the last review is about the newest version, whichever two are on screen.
  const newest = Number(s.iteration.id) || 0,
    basis = local ? undefined : basisOf(presentation.trail, view)
  const follow = (change: Partial<Trail>) => {
    if (!basis) return
    const { trail } = presentation,
      same = trail && trail.from === basis.from && (trail.finished === undefined || basis.finished)
    presentation.follow({
      ...(same ? trail : { from: basis.from, at: basis.at, looked: basis.looked }),
      ...change,
    })
  }
  // Leaving a review marks its news as seen. How far it was read has to be known before that.
  const unfinished = !!basis && !basis.finished
  useEffect(() => {
    if (
      basis &&
      unfinished &&
      (presentation.trail?.from !== basis.from || presentation.trail.finished !== undefined)
    )
      presentation.follow({ from: basis.from, at: basis.at, looked: [] })
  }, [basis?.from, unfinished])
  const [catching, setCatching] = useState(0),
    [stepAt, setStep] = useState<string>(),
    [heading, setHeading] = useState<{ file: string; change: FileChange; page: boolean }>(),
    [seek, setSeek] = useState<{ file: string; key: string }>()
  const progress = useChangesSince(
    url,
    basis?.from,
    newest,
    s.iteration.source_commit,
    panel === 'Activity' || !!stepAt,
    catching,
  )
  const now = useMemo(() => {
    if (local || !basis) return
    const own = commentsFor(view).map((c) => ({
        ...c,
        file: s.files.find((f: any) => f.path === normalized(c.file))?.path ?? normalized(c.file),
      })),
      checked = new Map<number, Judgment>(),
      run = runs.find((r) => r.completed && r.version === view.comparison)
    for (const r of runs)
      if (r.version === view.comparison)
        for (const row of r.judgments ?? [])
          if (!checked.has(row.thread_id)) checked.set(row.thread_id, { ...row, run: r.id })
    const all = [...own, ...unwritten(later, runs)],
      standing = classify(view, all, checked, presentation.attention, attentionTime, later),
      whole = gather(all),
      waiting = whole.filter(
        (c) => c.kind === 'thread' && standing.get(c.id)?.waiting && needed(standing.get(c.id)),
      ),
      // What waits for an answer is counted there, once.
      concerns = concernsOf(whole, checked, view, basis.at, progress.files).filter(
        (c) => !waiting.some((w) => w.id === c.comment.id),
      )
    const fresh = run
      ? whole.filter(
          (c) =>
            (c.kind === 'finding' && c.run === run.id) ||
            (c.kind === 'draft' &&
              c.ai &&
              !c.stale &&
              c.status === 'draft' &&
              c.raw.origin?.execution_id === run.id),
        )
      : []
    return { comments: whole, all, standing, concerns, waiting, fresh, run }
  }, [local, view, runs, later, basis?.from, basis?.at, progress.files, presentation.attention, attentionTime])
  const steps = useMemo(
    () => (now ? stepsOf(now.waiting, now.concerns, now.fresh, progress.files ?? []) : []),
    [now, progress.files],
  )
  const lookedAt = new Set(basis?.looked),
    leftOver = steps.filter((x) => !lookedAt.has(x.id))
  function lookAt(ids: string[], seen: boolean) {
    if (!basis) return
    const next = new Set(basis.looked)
    for (const id of ids)
      if (seen) next.add(id)
      else next.delete(id)
    // Coming back to something opens the review again.
    follow({ looked: [...next].slice(-1500), ...(seen ? {} : { finished: undefined, finished_at: undefined }) })
  }
  function toStep(step: StepOf) {
    setStep(step.id)
    if (step.kind !== 'changes') {
      const c = step.comment,
        path = paths.resolve(c.file) ?? c.file
      if (!path || !c.start || c.stale || creating) return
      choose(path)
      if (c.side === 'left') uncover({ file: path, side: 'left' } as Anchor)
      shine(passage(c.id, path, { ...c, file: path, start: c.start, end: c.end || c.start } as Anchor, ''))
      return
    }
    if (creating) return
    // It is shown the way the document is being read, whichever versions that was.
    if (step.file.page && isMarkdown(file) && ['preview', 'both'].includes(mode))
      presentation.updatePage(paths.resolve(step.file.path) ?? step.file.path, { tracked: true, mode })
    setHeading({ file: step.file.path, change: step.change, page: step.file.page && !step.file.whole })
    if (from !== basis!.from || to) showVersions(basis!.from, undefined)
  }
  // The other version has to be on screen first.
  useEffect(() => {
    if (!heading || !basis || from !== basis.from || to || !historicalFiles) return
    const path = paths.resolve(heading.file)
    setHeading(undefined)
    if (!path) return notify('This file isn’t part of the comparison.')
    const { change, page } = heading,
      shown = presentation.readerOf(path).mode ?? (page ? pageMode(path) : 'split')
    choose(path)
    if (page && !continuous && ['preview', 'both'].includes(shown)) {
      presentation.updatePage(path, { tracked: true, mode: shown })
      return setSeek({ file: path, key: change.key })
    }
    const at = change.lines ?? change.wasLines
    if (!at) return
    const anchor = { file: path, side: change.lines ? 'right' : 'left', start: at[0], end: at[1] } as Anchor
    uncover(anchor)
    shine(passage(change.key, path, anchor, ''))
  }, [heading, from, to, historicalFiles])
  const lighted = steps.find((x) => x.id === stepAt),
    lit =
      basis && from === basis.from && !to && lighted?.kind === 'changes' && !lighted.file.whole
        ? anchorOf(lighted)
        : undefined
  function anchorOf({ file, change }: { file: ChangedFile; change: FileChange }): Anchor {
    const [start, end] = change.lines ?? change.wasLines ?? [1, 1]
    return {
      file: file.path,
      side: change.lines ? 'right' : 'left',
      start,
      end,
      text: change.now || change.was,
      origin: 'source',
    }
  }
  async function askAboutChange(step: { file: ChangedFile; change: FileChange }, related: Comment[]) {
    const anchor = anchorOf(step),
      { was, now: is, section } = step.change
    const said = related.map((c) =>
      c.raw.comments
        .filter((m: any) => !m.is_deleted)
        .map((m: any) => `${m.author.name}: ${m.body}`)
        .join('\n'),
    )
    try {
      const both = await attachText(
        `${nameOf(anchor.file)} v${basis!.from} to v${newest}`,
        [
          `${anchor.file}${section ? `, section “${section}”` : ''}`,
          `Before, in v${basis!.from}:\n${was || '(nothing)'}`,
          `After, in v${newest}:\n${is || '(removed)'}`,
          said.length
            ? `Discussions on these lines:\n\n${said.join('\n\n---\n\n')}`
            : 'There is no discussion on these lines.',
        ].join('\n\n'),
      )
      talk({
        topic: anotherAbout(passageTopic(anchor)),
        title: 'A change',
        anchor,
        bring: [both],
        begin: related.length
          ? 'Does this change settle what was discussed here? What is still missing?'
          : 'What does this change mean, and does it break anything that was said before?',
      })
    } catch (e) {
      report(e)
    }
  }
  const before = now && {
    list: remaining({
      view,
      attention: now.standing,
      comments: now.all,
      waiting: now.waiting,
      concerns: now.concerns,
      unread: progress.files && leftOver.filter((x) => x.kind === 'changes').length,
      run: now.run,
      checks: checks || s.checks,
    }),
  }
  async function secondOpinion() {
    if (!now || !before || !basis) return
    const changes = steps.filter((x) => x.kind === 'changes')
    try {
      const facts = await attachText(
        `What is left before v${newest}`,
        [
          `What Studio knows about v${newest}, compared with v${basis.from}:`,
          ...before.list.map(
            (r) => `- ${r.tone === 'ok' ? 'fine' : r.tone === 'need' ? 'open' : 'unknown'}: ${r.text}`,
          ),
          '',
          'The points of the reader:',
          ...now.concerns.map(
            (c) => `- #${c.comment.raw.id} ${lines(c.comment)}: ${c.says}${c.why ? ` (${c.why})` : ''}`,
          ),
          '',
          'What changed:',
          ...changes
            .slice(0, 80)
            .map((x) => `- ${x.file.path} ${x.change.section}: ${x.change.kind}, ${x.change.words}`),
        ].join('\n'),
      )
      talk({
        topic: anotherAbout('review'),
        title,
        bring: [facts],
        begin: `What should I still look at before I approve v${newest}? Check the open points against the code and say what you couldn’t verify.`,
      })
    } catch (e) {
      report(e)
    }
  }
  async function finishReview() {
    if (!basis) return
    const read = (progress.files ?? [])
      .filter((f) => f.changes.every((c) => lookedAt.has(changeKey(f.path, c.key))) && !reviewed.has(f.path))
      .map((f) => f.path)
    follow({ finished: newest, finished_at: new Date().toISOString() })
    setStep(undefined)
    if (from === basis.from && !to) showVersions(undefined, undefined)
    try {
      for (const path of read)
        await api('reviewed', { url, file: path, value: true, comparison: view.comparison })
    } catch (e) {
      report(e)
    }
    await load()
    notify(`Finished with v${newest}. A newer version starts from here.`, false, {
      label: 'Undo',
      run: () => follow({ finished: undefined, finished_at: undefined }),
    })
  }
  const actions: CardActions = {
    fileName,
    destination: to || s.iteration.id,
    judgments,
    attention,
    later,
    drafted: (c) => presentation.markAttention(c.id, attention.get(c.id)?.stamp),
    openThread,
    fresh,
    markAttention: (id, mark) => {
      presentation.markAttention(id, mark)
      // What is prepared for a discussion is read with it.
      for (const r of gathered.find((c) => c.id === id)?.responses ?? []) {
        const stamp = attention.get(r.id)?.stamp
        presentation.markAttention(r.id, mark && stamp && { ...stamp, until: mark.until })
      }
      if (mark && (floats[id] || stack.includes(id) || expandedIds.has(id))) dock(id)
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
    density: (c, elsewhere) => ownDensity(c.id) ?? (elsewhere || c.id === chosen ? 'expanded' : usualDensity),
    resize: (c, to, elsewhere) => {
      const now = ownDensity(c.id)
      // In a list of short comments the one being read is open, and closes when it is put away.
      const usual = !elsewhere && usualDensity !== 'expanded'
      if (to === 'more') {
        setDensity(usual ? undefined : 'expanded', c.id)
        if (usual) navigate(c)
      } else if (now === 'minimized' || (usual && usualDensity === 'minimized' && c.id !== chosen))
        setDensity('compact', c.id)
      else {
        setDensity(usual ? undefined : 'minimized', c.id)
        if (usual && c.id === chosen) focus('')
      }
    },
    pinned,
    pin: (id, value) =>
      update((old) => ({
        ...old,
        pinned: value ? [...new Set([...(old.pinned ?? []), id])] : old.pinned?.filter((k) => k !== id),
      })),
    replies: deck.replies ?? {},
    setReplies: (id, value) => update((old) => ({ ...old, replies: { ...old.replies, [id]: value } })),
    memory: notebook.cards,
    inline: showInText,
    hovered,
    hover: (id) => hover(id ? [id] : [], false),
    write,
    view,
    focus: navigate,
    ask: talk,
    talks: talksAbout,
    behind,
    converse,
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
      if (linked) visitComment(linked)
      else notify('The original draft was discarded.')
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
    // Old lines have a column of their own only side by side.
    if (current?.side === 'left' && mode !== 'split' && !diff?.right.missing) updateReader({ mode: 'split' })
    // Text typed earlier in this file moves to the new place instead of being replaced.
    const { text, from: source, notes } = notebook.files.get(file) ?? {}
    composing.current = blank(file, current, s.iteration.source_commit, presentation.comparison)
    Object.assign(composing.current, { text, from: source, notes })
    notebook.files.set(file, composing.current)
    focus('')
    select(current)
    compose(true)
    if (!current?.start) {
      tab('Discuss')
      inspect(true)
      shelf.hide()
    }
    if (!current?.file) only(false)
  }
  const note = composing.current,
    desk = useRef({ file, resume, choose })
  desk.current = { file, resume, choose }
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
      restore={(text) => {
        // Undo can come later, with another file open or another comment begun.
        const { file, resume, choose } = desk.current,
          begun = notebook.files.get(note.file)?.text?.trim()
        notebook.files.set(note.file, { ...note, text: begun ? `${text}\n\n${begun}` : text })
        if (note.file === file) resume(file)
        else choose(note.file)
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
      fresh: true,
    })
  }
  for (const expanded of onPage) {
    const inline = placeOfCard(expanded)
    const surface = inline?.surface === 'preview' || mode === 'preview' ? 'preview' : 'source'
    const same = (diff?.path === file ? marksIn(diff) : eligible).filter(
      (c) => inline?.group?.includes(c.id) || (c.start === expanded.start && c.side === expanded.side),
    )
    threads.push({
      id: expanded.id,
      side: expanded.side,
      line: expanded.end || expanded.start!,
      surface,
      tone: tone(expanded),
      reveal: reveal === expanded.id,
      body: (
        <>
          {same.length > 1 && same.filter((c) => expandedIds.has(c.id)).length === 1 && (
            <div className="thread-switch">
              On this line{' '}
              {same.map((c) => (
                <button
                  key={c.id}
                  className={`annotation-index ${tone(c)}${c.place ? ' tentative' : ''}`}
                  aria-pressed={c.id === expanded.id}
                  title={annotationTitle(c)}
                  onClick={() => marker(c.id, surface, inline?.group, expanded.id)}
                >
                  <Marker items={[c]} />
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
        disabled={!reachable.length}
        title="Previous comment · Alt+Up"
        onClick={() => next(-1)}
      >
        <ArrowUp />
      </button>
      <button
        className="icon"
        disabled={!reachable.length}
        title="Next comment · Alt+Down"
        onClick={() => next(1)}
      >
        <ArrowDown />
      </button>
    </>
  )
  const coverage = (
    <div className="ai-now">
      <AiStatus
        view={view}
        jobs={jobs}
        job={progressJob}
        checking={!ai.known || !found}
        newer={liveReview.newer}
        progress={track}
        openRun={(id) => {
          selectPanel('Agent')
          pickRun(id)
          markSeen(id)
        }}
      />
      <Asking talks={talks} open={converse} name={nameTalk} refresh={questions.refresh} agents={setup.agents} />
    </div>
  )
  const page = presentation.pageOf(file),
    paged = isMarkdown(file) && !doc && !continuous && ['preview', 'both'].includes(mode),
    tracking = paged && !!page.tracked,
    comparedBase = from ? `v${from}` : local ? 'Before' : 'Base',
    shownVersion = Number(to || s.iteration.id) || 0
  function renderEditor(value: Diff, measure?: (size: StreamSize) => void) {
    const reading = value.path === file
    return (
      <Editor
        key={value.path}
        active={reading}
        measure={measure}
        initialPosition={measure ? undefined : presentation.initialPosition}
        remember={presentation.remember}
        url={url}
        diff={value}
        mode={mode}
        split={panes.split}
        onSplit={(split) => options({ split })}
        lit={lit?.file === value.path && !tracking ? lit : undefined}
        tracked={
          tracking && reading
            ? {
                label: local ? 'before → now' : `${comparedBase} → v${shownVersion}`,
                view: page.view ?? {},
                look: (view) => presentation.updatePage(file, { view }),
                trail:
                  basis && from === basis.from && !to
                    ? {
                        looked: new Set(
                          basis.looked
                            .filter((id) => id.startsWith(`c:${file}:`))
                            .map((id) => id.slice(`c:${file}:`.length)),
                        ),
                        see: (key) => {
                          if (!lookedAt.has(changeKey(file, key))) lookAt([changeKey(file, key)], true)
                        },
                        seek: seek?.file === file ? seek : undefined,
                        explain: (key) => {
                          selectPanel('Activity')
                          setStep(changeKey(file, key))
                        },
                      }
                    : undefined,
              }
            : undefined
        }
        comments={marksIn(value)}
        selection={reading ? selection : undefined}
        onSelect={(anchor) => {
          if (!creating && reading) select(anchor)
        }}
        onMarker={marker}
        onCreate={
          historic || creating
            ? undefined
            : (anchor) => {
                if (!reading) choose(value.path, false)
                create(anchor)
              }
        }
        onMenu={(at, anchor) => showCodeMenu({ at, anchor })}
        onCopied={() => {
          setCopied((n) => n + 1)
          // Without the toolbar, nothing else would say that it worked.
          if (!selection || creating) sayCopied()
        }}
        onHover={hover}
        hovered={hovered}
        threads={reading ? threads : []}
        focus={reading ? (spot ?? focused) : undefined}
        jump={reading && (!!spot || (!!jump && jump === focused?.id))}
        jumped={() => {
          requestJump(undefined)
          shine(undefined)
        }}
        theme={setup.settings.theme}
        wrap={wrap}
        hidden={hidden}
        tools={
          reading &&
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
              <span className="ask-split">
                <button title="Ask about these lines · Ctrl+I" onClick={() => askAbout(selection)}>
                  <Sparkles />
                  Ask
                </button>
                <button
                  aria-label="More ways to ask"
                  title="Explore an idea, ask something general, or add it to a conversation"
                  aria-expanded={!!asking}
                  onClick={(e) => {
                    const box = e.currentTarget.getBoundingClientRect()
                    showAsking({ at: { x: box.left - 60, y: box.bottom + 4 }, anchor: selection })
                  }}
                >
                  <ChevronDown />
                </button>
              </span>
              <button
                title="Copy · Ctrl+C"
                aria-label="Copy"
                onClick={() => {
                  void copyText(selection.text ?? '', '')
                  setCopied((n) => n + 1)
                }}
              >
                {copied ? <Check /> : <Copy />}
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
    Discuss: [local || found ? gathered.filter((c) => !setAside(c)).length : 0, ''],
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
          <div className="button-group">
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
          </div>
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

  // The two lists people live in are buttons. Anything narrower is a choice in
  // the filter, which names itself only while it is on.
  const special = !['All', attentionFilter].includes(filter)
  const voices = (
    <Voices
      items={toDisplay.filter((c) => here(c) && !setAside(c))}
      chosen={facets}
      choose={(next) => {
        hear(next)
        // Whoever is picked by name is wanted, even if nothing of theirs needs an answer.
        if (picky(next) && !passing.some((c) => here(c) && heard(c, next))) filterBy('All')
      }}
      org={org}
      runLabel={(id) => {
        const r = runs.find((run) => run.id === id)
        return r ? `${r.iteration ? `v${r.iteration} · ` : ''}${when(r.started)}` : short(id)
      }}
    />
  )
  const sorting = (
    <label className="pick" title="Sort comments">
      <ArrowDownWideNarrow />
      <span>{sorts[sort]}</span>
      <select
        aria-label="Sort comments"
        value={sort}
        onChange={(e) => {
          options({ sort: e.target.value as Sort })
          focus('')
        }}
      >
        {Object.entries(sorts).map(([value, label]) => (
          <option key={value} value={value}>
            {label}
          </option>
        ))}
      </select>
    </label>
  )
  const arranging = (
    <Arrange
      layout={layout}
      choose={(next) => {
        showInline(undefined)
        options({ layout: next })
      }}
      any={!!visible.length}
      canInline={!!eligible.length}
      changed={!!Object.keys(deck).length}
      density={usualDensity}
      dense={(density) => {
        options({ density })
        setDensity(undefined, ...visibleIds)
        focus('')
      }}
      inline={() => placeAll(true)}
      float={() => placeAll(false)}
      reset={() => {
        showInline(undefined)
        update(() => ({}))
      }}
    />
  )
  const discuss = (
    <>
      <div className="discuss-head">
        <div className="discuss-row">
          {triage ? (
            <div className="segmented inbox-switch" role="group" aria-label="Discussion inbox">
              <button
                className={filter === attentionFilter ? 'on' : ''}
                aria-pressed={filter === attentionFilter}
                onClick={() => filterBy(attentionFilter)}
                title="Everything waiting for your answer or decision"
              >
                Needs me <span>{checking ? '' : attentionCount}</span>
              </button>
              <button
                className={filter === 'All' ? 'on' : ''}
                aria-pressed={filter === 'All'}
                onClick={() => filterBy('All')}
                aria-label="All discussions"
                title="Every discussion and draft"
              >
                All <span>{checking ? '' : scope.filter((c) => !setAside(c)).length}</span>
              </button>
            </div>
          ) : (
            <b className="list-title">
              {panel === 'Agent'
                ? `${findings.length} ${findings.length === 1 ? 'finding' : 'findings'}`
                : comments.length
                  ? `${comments.length} in this review`
                  : 'No discussions'}
            </b>
          )}
          {(files.length > 1 || fileOnly) && (
            <button
              className="toggle"
              aria-label="Current file"
              aria-pressed={fileOnly}
              title={fileOnly ? 'Show comments from every file' : `Show only comments on ${fileName(file)}`}
              onClick={() => only(!fileOnly)}
            >
              This file <span>{checking ? '' : currentFile.filter((c) => !setAside(c)).length}</span>
            </button>
          )}
          <span className="grow" />
          {panel === 'Agent' && (
            <>
              {voices}
              {sorting}
              {arranging}
            </>
          )}
          <div className="button-group">{arrows}</div>
          {panel === 'Discuss' && (
            <button
              className="icon outline"
              title="Write a comment"
              aria-label="Add draft"
              disabled={historic}
              onClick={() => create(selection)}
            >
              <Plus />
            </button>
          )}
        </div>
        {panel === 'Discuss' && (
          <div className="discuss-row">
            {voices}
            <span className="grow" />
            {sorting}
            <label className={'pick' + (special ? ' on' : ' bare')} title="Filter comments">
              <ListFilter />
              <span>{buckets[filter as Bucket] ?? filter}</span>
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
            </label>
            {arranging}
          </div>
        )}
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
            open={visitComment}
          />
        )}
        {triage && filter === attentionFilter && countOf('issues') > 0 && (
          <button className="assessment-issues-link" onClick={() => filterBy('issues')}>
            {countOf('issues')} assessment {countOf('issues') === 1 ? 'issue' : 'issues'} · Inspect separately{' '}
            <ChevronRight />
          </button>
        )}
        {layout === 'markers' && <p className="hint">Click a number in the text to read its comment.</p>}
        {checking && <Loading text="Checking what the AI reviewed…" />}
        {(checking ? [] : sections).map((section) => {
          const open = !section.title || isOpen(section)
          const rows = section.items
            .map((item) => byId.get(item.id) ?? item)
            .filter(
              (c) =>
                layout !== 'markers' ||
                !c.ordinal ||
                floats[c.id] ||
                stack.includes(c.id) ||
                expandedIds.has(c.id),
            )
          if (!rows.length) return null
          // One request moves or discards up to a hundred, and Undo brings as many back.
          const waiting = rows.filter((c) => c.kind === 'draft' && c.status === 'draft').slice(0, 100),
            settled = waiting.filter((c) => c.place?.same)
          return (
            <section
              className="comment-group"
              key={section.key}
              data-section={section.key}
              aria-label={section.title || undefined}
            >
              {section.title && (sections.length > 1 || sort === 'relevance') && (
                <h4 className="group-bar">
                  <button aria-expanded={open} onClick={() => fold(section, !open)}>
                    {open ? <ChevronDown /> : <ChevronRight />}
                    <span>{section.title}</span>
                    <small>{rows.length}</small>
                  </button>
                </h4>
              )}
              {section.key === 'earlier' && open && settled.length > 1 && (
                <div className="aside-note">
                  <span>
                    {settled.length === rows.length ? 'These passages' : `${settled.length} of these passages`}{' '}
                    didn’t change. Their drafts can stay with them.
                  </span>
                  <button className="outline small" onClick={() => void keepSettled(settled)}>
                    {settled.length === 2 ? 'Keep both' : `Keep all ${settled.length}`}
                  </button>
                </div>
              )}
              {section.key === 'aside' && (
                <div className="aside-note">
                  <span>
                    {rows.length === 1 ? 'A draft for an older version' : 'Drafts for older versions'}:{' '}
                    {asideSummary(rows, attention)}.
                  </span>
                  {!!waiting.length && (
                    <button className="outline small" onClick={() => void discardAside(waiting)}>
                      Discard{' '}
                      {rows.length === 1
                        ? 'it'
                        : waiting.length === rows.length
                          ? `all ${rows.length}`
                          : waiting.length}
                    </button>
                  )}
                </div>
              )}
              {open &&
                rows.map((c) => {
                  const away = floats[c.id] || stack.includes(c.id)
                  return away || expandedIds.has(c.id) ? (
                    <button
                      className={'pin-trail' + (hovered.includes(c.id) ? ' linked' : '')}
                      key={c.id}
                      data-tone={tone(c)}
                      title="Bring this comment back to the panel"
                      onClick={() => dock(c.id)}
                      onMouseEnter={() => hover([c.id], false)}
                      onMouseLeave={() => hover([], false)}
                    >
                      {c.ordinal && (
                        <i className={`annotation-index ${tone(c)}${c.place ? ' tentative' : ''}`}>
                          {c.ordinal}
                        </i>
                      )}
                      <OneLine
                        comment={c}
                        org={org}
                        talks={talksAbout.get(c.id)}
                        where={away ? 'Floating' : 'In the text'}
                      />
                      <PanelRightOpen />
                    </button>
                  ) : (
                    <Card key={c.id} comment={c} actions={actions} selected={c.id === chosen} />
                  )
                })}
            </section>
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
        {!checking &&
          !visible.some((c) => !setAside(c)) &&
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
                  if (!fileOnly && !picky(facets)) filterBy('All')
                  hear(everyone)
                  only(false)
                }}
              >
                {fileOnly || picky(facets) ? 'Show all files and authors' : 'All discussions'}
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
          <p>{readable(board.report.summary)}</p>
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

  const pens = usePens(url)
  /** Open what was written from a conversation where it belongs, in the box every comment is written in. */
  function lay({ topic, name, commit, wish, result }: Pen) {
    const { to, text } = result!,
      from = { topic, name, message: wish.message },
      card = to.comment && comments.find((c) => c.id === to.comment!.id),
      notes =
        to.comment && !card
          ? [
              `${to.kind === 'reply' ? 'The discussion' : 'The draft'} is gone. This is a new comment.`,
              ...result!.notes,
            ]
          : result!.notes,
      joined = (begun?: string) => (begun?.trim() ? `${text}\n\n${begun.trim()}` : text)
    if (card && (to.kind === 'reply' || to.kind === 'rewrite')) {
      const memory = notebook.cards.get(card.id) ?? {},
        mode = to.kind === 'rewrite' ? 'edit' : to.parent ? `reply:${to.parent}` : 'reply'
      notebook.cards.set(card.id, memory)
      jot(memory, {
        mode,
        seat: undefined,
        text: joined(mode !== 'edit' && memory.mode === mode ? memory.text : ''),
        notes,
        from,
      })
      setDensity('expanded', homeOf(card).id)
      if (to.parent) actions.setReplies(card.id, true)
      return visitComment(card)
    }
    const path = paths.resolve(to.file) ?? file,
      reading = continuous
        ? mode
        : (presentation.readerOf(path).mode ?? (isMarkdown(path) ? pageMode(path) : doc ? 'code' : 'split'))
    const at = to.kind === 'lines' &&
      to.anchor && {
        ...to.anchor,
        file: path,
        // It has to be in a pane that is on screen.
        origin: reading === 'preview' ? 'preview' : reading === 'both' ? to.anchor.origin : ('source' as const),
      }
    const note = Object.assign(blank(path, at || undefined, commit, presentation.comparison), {
      text: joined(notebook.files.get(path)?.text),
      general: to.kind === 'review',
      notes,
      from,
    })
    notebook.files.set(path, note)
    if (!at) {
      tab('Discuss')
      inspect(true)
      shelf.hide()
      if (note.general) only(false)
    } else if (shelf.at === 'expanded') present(chat ?? nothingYet, 'docked')
    // Its file opens whatever waits in it.
    if (path === file) {
      leave()
      resume(path)
    } else choose(path)
    if (at) uncover(at as Anchor)
    // A box in the text scrolls itself into view. Where all files scroll together, somebody has to go there.
    if (at && continuous) shine(passage(topic, path, at as Anchor, ''))
  }
  const arriving = pens.find((p) => p.result && !p.held)
  useEffect(() => {
    if (!arriving) return
    const typing = document.activeElement
    // Nobody wants their next words to end up in another box.
    if (
      !arriving.wanted &&
      ((creating && written(composing.current)) ||
        (typing?.matches('textarea, input:not([type=checkbox], [type=radio])') &&
          root.current?.contains(typing) &&
          (typing as HTMLTextAreaElement).value.trim()))
    )
      return holdPen(arriving)
    // A comment is about the latest version. This comes back here as soon as that is on screen.
    if (compare && arriving.result!.to.kind !== 'reply') return showVersions(undefined, undefined)
    if (arriving.commit !== s.iteration.source_commit && arriving.result!.to.kind === 'lines')
      return void followPen(arriving, s.iteration.source_commit)
    dropPen(arriving)
    lay(arriving)
  }, [arriving, compare])
  const latestPaths = compare ? pathsOf(s.files || []) : paths
  const draftingIn = (c: Chat): Drafting => ({
    now: s.iteration.source_commit,
    version: s.iteration.id || undefined,
    document: doc,
    pens: pens.filter((p) => p.topic === c.topic),
    manner: { ...usual, ...panes.draft },
    targets: (message, at) =>
      targetsFor({
        ...at,
        comment: c.comment && (comments.find((x) => x.id === c.comment!.id) ?? c.comment),
        aside: placeOf(c.topic) === 'idea',
        message,
        comments,
        selection: compare && selection?.side === 'left' ? undefined : selection,
        selectedOn: historic ? history.find((i) => i.id === to)?.source_commit : s.iteration.source_commit,
        file: latestPaths.resolve(file) ?? s.files?.[0]?.path ?? '',
        files: (s.files || []).map((f: any) => f.path),
        resolve: latestPaths.resolve,
        now: s.iteration.source_commit,
        version: s.iteration.id || undefined,
        document: doc,
        remote: !local,
      }),
    begin: (wish, name) => {
      const { voice, evidence } = wish
      options({ draft: { voice, evidence } })
      void beginPen(
        {
          url,
          topic: c.topic,
          name,
          wish,
          commit: s.iteration.source_commit,
          restricted: c.comment?.private,
          front,
        },
        { document: doc, remote: !local },
      )
    },
    comment: (draft) => {
      const found = comments.find((x) => x.id === draft || x.draftId === draft)
      if (!found) return
      const place = found.start ? lines(found) : found.file ? nameOf(found.file) : 'the whole review',
        what = found.kind === 'draft' ? (found.raw.thread_id ? 'reply' : doc ? 'note' : 'comment') : 'comment'
      return {
        label: `Your ${what} on ${place}${doc ? '' : ` · ${found.kind === 'thread' ? pretty(found.status) : found.status === 'pending' ? 'Approved' : 'Draft'}`}`,
        go: () => visitComment(found),
      }
    },
  })
  const talking = tally(talks)
  const talkIn = (c: Chat, frame: Layout) => (
    <Conversation
      key={c.topic}
      chat={c}
      url={url}
      setup={setup}
      view={view}
      write={write}
      proof={showProof}
      iteration={`${from || 'base'} to ${to || s.iteration.id}`}
      questions={questions}
      frame={frame}
      place={talkName(c)}
      tools={
        <FrameButtons
          frame={frame}
          move={(to) => present(c, to)}
          close={
            frame === 'docked' ? undefined : frame === 'expanded' ? shelf.hide : () => shelf.close(c.topic)
          }
        />
      }
      go={whereIs(c)}
      converse={conversing}
      another={
        ['review', 'idea'].includes(placeOf(c.topic))
          ? undefined
          : () =>
              talk({ ...c, topic: anotherAbout(c.topic), bring: undefined, begin: undefined, mode: undefined })
      }
      gone={() => shelf.close(c.topic)}
      drafting={draftingIn(c)}
      idle={
        frame === 'docked' &&
        placeOf(c.topic) === 'review' &&
        talks.length > 0 && (
          <div className="ask-home">
            <h3>Earlier in this review</h3>
            <TalkList
              talks={[...talks].sort(byUrgency).slice(0, 6)}
              agents={setup.agents}
              name={nameTalk}
              open={converse}
              refresh={questions.refresh}
            />
          </div>
        )
      }
    />
  )
  /** Lines can be folded away, or in a column that isn't there. */
  function uncover({ file, side }: Anchor) {
    if (side === 'left') updateReader(continuous ? { mode: 'split' } : { mode: 'split', hidden: false }, file)
    else if (!continuous) updateReader({ hidden: false }, file)
  }
  /** How to get to the place a conversation is about. */
  function whereIs(c: Chat): (() => void) | undefined {
    const comment = c.comment && (comments.find((x) => x.id === c.comment!.id) ?? c.comment),
      anchor = c.anchor
    if (comment)
      return () => {
        if (shelf.at) shelf.hide()
        if (comment.kind === 'finding') navigate(comment)
        else visitComment(comment)
      }
    const path = anchor?.start && paths.resolve(anchor.file)
    if (!path || c.historical) return
    return () => {
      if (shelf.at === 'expanded') present(c, 'docked')
      choose(path)
      uncover({ ...anchor, file: path })
      if (!creating) select({ ...anchor, file: path })
      shine(passage(c.topic, path, anchor, ''))
    }
  }
  const [looking, look] = useState<ShownFile>(),
    reviewFiles = useMemo(() => ({ url, send: !local, look }), [url, local])
  const habits = useMemo(
    () => ({
      url,
      files: ((s.files || []) as { path: string }[]).map((f) => f.path),
      settings: setup.settings.writing,
      change: (writing: Partial<WritingSettings>) =>
        prefer({ writing: { ...setup.settings.writing, ...writing } }),
      converse: (topic: string) => goOn.current(topic),
    }),
    [setup, s.files],
  )
  return (
    <Mentions.Provider value={directory}>
      <AskedAbout.Provider value={asked}>
        <Habits.Provider value={habits}>
          <ReviewFiles.Provider value={reviewFiles}>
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
                  trail={unfinished ? `v${basis!.from} → v${newest}` : undefined}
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
                    talks={talksIn}
                    linked={hovered
                      .map((id) => toDisplay.find((c) => c.id === id)?.file)
                      .find((f) => f && f !== file)}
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
                      {continuous ? `${shownFiles.length} matching` : file ? fileName(file) : 'Changes'}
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
                                if (md && ['preview', 'both'].includes(k))
                                  presentation.updatePage(file, { mode: k })
                              }}
                            >
                              <Icon />
                              <span>{label}</span>
                            </button>
                          )
                        })}
                    </div>
                    {paged && (
                      <button
                        className="toggle changes-toggle"
                        aria-pressed={tracking}
                        title={
                          tracking
                            ? 'Show only the text'
                            : 'Show in the text what changed between the two versions'
                        }
                        onClick={() =>
                          presentation.updatePage(file, {
                            tracked: !tracking,
                            mode: mode as 'preview' | 'both',
                          })
                        }
                      >
                        <GitCompare />
                        <b>Changes</b>
                      </button>
                    )}
                    <div className="button-group">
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
                    </div>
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
                  {tracking && diff?.left.missing && !diff.right.missing && (
                    <div className="history-strip" role="status">
                      <GitCompare />
                      {local
                        ? 'This file is new, so all of it is an addition.'
                        : `This file isn’t in ${from ? `v${from}` : 'the base'}, so all of it is an addition.`}
                      {!local && shownVersion > (from ?? 0) + 1 && (
                        <button className="text-btn" onClick={() => showVersions(shownVersion - 1, to)}>
                          Compare v{shownVersion - 1} → v{shownVersion}
                        </button>
                      )}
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
                        onClick={openLast}
                      >
                        {talking.needs.length ? (
                          <AiAsks size={16} />
                        ) : talking.open ? (
                          <AiWorking size={16} />
                        ) : (
                          <Sparkles />
                        )}
                        Ask
                        {(talking.open > 0 || talking.news.length > 0) && (
                          <span data-tone={talking.open && !talking.needs.length ? 'ai' : 'need'}>
                            {talking.needs.length || talking.open || talking.news.length}
                          </span>
                        )}
                      </button>
                    </div>
                    {chat && shelf.at === 'docked' ? (
                      <>
                        <TalkTabs
                          chats={shelf.docked}
                          front={chat.topic}
                          talks={talks}
                          floating={shelf.floats.map((f) => f.topic)}
                          agents={setup.agents}
                          name={nameTalk}
                          show={(c) => present(c, 'docked')}
                          reopen={converse}
                          close={shelf.close}
                          hide={shelf.hide}
                          start={newTalk}
                          refresh={questions.refresh}
                          everywhere={everywhere}
                        />
                        {talkIn(chat, 'docked')}
                      </>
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
                      >
                        {basis && now ? (
                          <CatchUp
                            basis={basis}
                            latest={newest}
                            choose={(from) => {
                              setStep(undefined)
                              presentation.follow({
                                from,
                                at: history.find((i) => i.id === from)?.created_at,
                                looked: basis.looked,
                              })
                            }}
                            steps={steps}
                            concerns={now.concerns}
                            progress={progress}
                            again={() => setCatching((n) => n + 1)}
                            left={leftOver}
                            remaining={before!.list}
                            org={org}
                            fileName={fileName}
                            comments={now.comments}
                            at={stepAt}
                            go={toStep}
                            look={lookAt}
                            card={(c) => (
                              <Card key={c.id} comment={c} actions={actions} selected={false} detached />
                            )}
                            ask={(step, related) => void askAboutChange(step, related)}
                            comment={
                              creating
                                ? undefined
                                : (step) => {
                                    const go = anchorOf(step)
                                    if (paths.resolve(go.file) !== file || from !== basis.from || to)
                                      return notify('Show the change first, then comment on it.')
                                    create({
                                      ...go,
                                      origin: go.side === 'right' && mode === 'preview' ? 'preview' : 'source',
                                    })
                                  }
                            }
                            act={(what) =>
                              what === 'review'
                                ? startReview()
                                : what === 'details'
                                  ? selectPanel('Details')
                                  : canPublish && api('preview', { url }).then(submitPreview).catch(report)
                            }
                            finish={() => void finishReview()}
                            vote={
                              canPublish
                                ? () => {
                                    startVote(s.revision)
                                    voting(s.vote || 'approve')
                                  }
                                : undefined
                            }
                            verdict={() => void secondOpinion()}
                          />
                        ) : (
                          !local &&
                          newest > 0 && (
                            <div className="catch-up first">
                              <p>
                                This is your first review here. When you are done, Studio starts from v{newest}{' '}
                                the next time.
                              </p>
                              <button
                                className="outline"
                                onClick={() =>
                                  presentation.follow({
                                    from: newest,
                                    looked: [],
                                    finished: newest,
                                    finished_at: new Date().toISOString(),
                                  })
                                }
                              >
                                Finish with v{newest}
                              </button>
                            </div>
                          )
                        )}
                      </ActivityFeed>
                    ) : (
                      <>
                        {panel === 'Agent' && agent}
                        {discuss}
                      </>
                    )}
                  </aside>
                )}
                {shelf.at === 'expanded' && (
                  <section className="talk-room" aria-label="Conversations">
                    <TalkIndex
                      talks={talks}
                      url={url}
                      agents={setup.agents}
                      current={chat?.topic}
                      name={nameTalk}
                      open={converse}
                      start={newTalk}
                      refresh={questions.refresh}
                    />
                    {talkIn(chat ?? nothingYet, 'expanded')}
                  </section>
                )}
              </div>
              <Leads
                root={root}
                fileName={fileName}
                comments={hovered
                  .filter((id) => !floats[id] && !stack.includes(id) && !expandedIds.has(id))
                  .slice(0, 3)
                  .flatMap((id) => byId.get(id) ?? toDisplay.find((c) => c.id === id) ?? [])
                  .filter((c) => c.file && located(c))}
              />
              {!!stack.length && (
                <FloatingStack
                  at={deck.stackPosition}
                  moved={(stackPosition) => update({ stackPosition })}
                  close={() => update({ stack: stacked.filter((id) => !visibleIds.has(id)) })}
                >
                  {stack.map((id) => {
                    const c = byId.get(id) ?? toDisplay.find((c) => c.id === id)
                    return (
                      c && <Card key={id} comment={c} actions={actions} selected={chosen === id} detached />
                    )
                  })}
                </FloatingStack>
              )}
              <Notes root={root} notes={shownNotes} pinned={pinned} lifted={lifted} go={navigate}>
                {(c) => <Card comment={c} actions={actions} selected={chosen === c.id} detached note />}
              </Notes>
              {shelf.at !== 'expanded' &&
                shelf.floats.map(({ topic, box, height }) => {
                  const c = shelf.chats.find((c) => c.topic === topic)
                  return (
                    c && (
                      <FloatingTalk
                        key={topic}
                        box={box}
                        top={shelf.floats.filter((f) => f.height < height).length}
                        label={titleOf(c, questions.find(url, topic))}
                        raise={() => shelf.raise(topic)}
                        moved={(box) => shelf.move(topic, box)}
                      >
                        {talkIn(c, 'floating')}
                      </FloatingTalk>
                    )
                  )
                })}
              {prActions.dialog}
              {asking && (
                <Menu
                  anchor={asking.at}
                  close={() => showAsking(undefined)}
                  label="Ask"
                  items={askItems(asking.anchor)}
                />
              )}
              {codeMenu && (
                <Menu
                  anchor={codeMenu.at}
                  close={() => showCodeMenu(undefined)}
                  label="Code"
                  items={codeItems(codeMenu.anchor)}
                />
              )}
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
                    // Whoever votes has read what they wanted to read.
                    if (unfinished) follow({ finished: newest, finished_at: new Date().toISOString() })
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
              {looking && <FileViewer file={looking} url={url} close={() => look(undefined)} />}
            </main>
          </ReviewFiles.Provider>
        </Habits.Provider>
      </AskedAbout.Provider>
    </Mentions.Provider>
  )
}

const layoutIcons: Record<LayoutChoice, ReactNode> = {
  sidebar: <PanelRight />,
  inline: <BetweenHorizontalStart />,
  floating: <PictureInPicture2 />,
  markers: <i className="annotation-index">1</i>,
}
/** Where comments live on screen. Used now and then, so it stays behind one button. */
function Arrange({
  layout,
  choose,
  any,
  canInline,
  changed,
  density,
  dense,
  inline,
  float,
  reset,
}: {
  layout: CommentLayout
  choose: (layout: LayoutChoice) => void
  any: boolean
  canInline: boolean
  changed: boolean
  density: Density
  dense: (density: Density) => void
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
          <fieldset>
            <legend>Where comments live</legend>
            {(Object.keys(layouts) as LayoutChoice[]).map((key) => {
              const [label, hint] = layouts[key],
                on = key === layoutChoice(layout)
              return (
                <label key={key} className={on ? 'on' : ''}>
                  <input
                    type="radio"
                    name="comment-layout"
                    value={key}
                    checked={on}
                    data-autofocus={on || undefined}
                    onChange={() => choose(key)}
                  />
                  {layoutIcons[key]}
                  <span>
                    {label}
                    <small>{hint}</small>
                  </span>
                </label>
              )
            })}
          </fieldset>
          <div className="arrange-density">
            <small id="density-label">How much of each in the panel</small>
            <div className="segmented" role="group" aria-labelledby="density-label">
              {(Object.keys(densities) as Density[]).map((key) => (
                <button
                  key={key}
                  className={density === key ? 'on' : ''}
                  aria-pressed={density === key}
                  title={densities[key][1]}
                  onClick={act(() => dense(key))}
                >
                  {densities[key][0]}
                </button>
              ))}
            </div>
          </div>
          <div className="arrange-actions" role="group" aria-label="The comments listed now">
            <small>The comments listed now</small>
            <button
              title="Show every listed comment on this file under its line"
              disabled={!canInline}
              onClick={act(inline)}
            >
              All in the text
            </button>
            <button
              title="Float every listed comment in a stack you can move"
              disabled={!any}
              onClick={act(float)}
            >
              All floating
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
        <p>Round marks are people, square marks are machines. A tick means approved, not submitted yet.</p>
        <p>
          An empty mark is a comment that is done, snoozed or not in your list. It still opens with a click.
        </p>
        <p>Click a number to show its comment in the text, and again to put it back.</p>
        <p>A dashed number is a comment on an older version, at the place its lines have now.</p>
        <p>Drag a card by its grip to float it.</p>
        <p>Click + or a line number to comment. Ctrl+Enter uses your selection or the whole line.</p>
      </div>
    </details>
  )
}
