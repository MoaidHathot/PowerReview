import { useEffect, useRef, useState } from 'react'

type Result = { id: number; data?: unknown; error?: string }
type Host = {
  addEventListener(evt: 'message', listener: (e: MessageEvent<Result>) => void): void
  postMessage(value: unknown): void
}
declare global {
  interface Window {
    chrome?: { webview?: Host }
    studioTest?: (msg: unknown) => Promise<Result>
    studioTheme?: string
  }
}
const host = window.chrome?.webview
let next = 0
const pending = new Map<number, (result: Result) => void>()
host?.addEventListener('message', ({ data }) => pending.get(data.id)?.(data))

export function api<T = any>(method: string, params: Record<string, unknown> = {}): Promise<T> {
  const id = ++next
  const message = { id, method, params }
  return new Promise((resolve, reject) => {
    const finish = (reply: Result) => {
      pending.delete(id)
      if (reply.error) reject(new Error(reply.error))
      else resolve(reply.data as T)
    }
    if (host) {
      pending.set(id, finish)
      host.postMessage(message)
    } else if (window.studioTest) window.studioTest(message).then(finish, reject)
    else reject(new Error('Open this interface in PowerReviewer Studio.'))
  })
}

export function report(e: unknown) {
  notify(e instanceof Error ? e.message : String(e), true)
}
export type ToastAction = { label: string; run: () => void }
/** `about` names what a message is about, so newer news replaces it and `withdraw` can take it back. */
export function notify(text: string, error = false, action?: ToastAction, about?: string) {
  window.dispatchEvent(new CustomEvent('toast', { detail: { text, error, action, about } }))
}
export const withdraw = (about: string) => window.dispatchEvent(new CustomEvent('toast', { detail: { about } }))
export const external = (url: string) => api('external', { url }).catch(report)
// Open reviews stay mounted behind the one on screen, and React runs their
// effects again when they return. This one runs only when an input changes, and
// an answer that arrives in the background counts until a newer one is asked for.
export function useInputs(run: (current: () => boolean) => void, inputs: unknown[]) {
  const last = useRef<unknown[]>(undefined),
    turn = useRef(0)
  useEffect(() => {
    if (last.current?.length === inputs.length && last.current.every((v, i) => Object.is(v, inputs[i]))) return
    last.current = inputs
    const mine = ++turn.current
    run(() => mine === turn.current)
  }, inputs)
}
export function useLoad<T>(load: () => Promise<T>, deps: unknown[]) {
  const [state, set] = useState<{ value?: T; error?: string }>({})
  useInputs((current) => {
    set({})
    load().then(
      (value) => {
        if (current()) set({ value })
      },
      (e) => {
        if (current()) set({ error: e.message })
      },
    )
  }, deps)
  return state
}

export type Policy = 'all' | 'direct' | 'personal' | 'mentions' | 'hidden'
export type SubscriptionChange = { key: string; subscribe: boolean }
export type InboxRepositories = {
  include?: string[]
  exclude?: string[]
  policies?: Record<string, Policy>
  include_unknown?: boolean
}

export function repositoryPolicy(rules?: InboxRepositories) {
  const keys = new Set((rules?.include ?? rules?.exclude ?? []).map((k) => k.toLowerCase()))
  const exceptions = new Map(Object.entries(rules?.policies ?? {}).map(([k, v]) => [k.toLowerCase(), v]))
  return (key: string): Policy =>
    exceptions.get(key.toLowerCase()) ??
    (keys.has(key.toLowerCase()) === (rules?.include != null) ? 'all' : 'hidden')
}

export type InboxView = {
  group: 'none' | 'repository' | 'author' | 'status'
  sort: 'attention' | 'title' | 'author' | 'signoff' | 'changes' | 'updated' | 'created'
  descending: boolean
  collapsed?: string[]
}
export type Change = {
  seq: number
  kind: string
  at: string
  actor?: string
  actor_id?: string
  thread?: number
  comment?: number
  from?: string
  to?: string
  mine: boolean
  to_me: boolean
}
export type Changes = { seq: number; seen: number; seen_at?: string; unseen: number; items: Change[] }
export type SavedTab = { url: string; title: string; number?: number }

/** How Studio helps while you write a comment. */
export type WritingSettings = {
  /** What you save is approved, so it only waits for Submit review. */
  approve_on_save: boolean
  spelling: boolean
  /** Without any, Studio picks the language of Windows and one for each other writing system. */
  languages?: string[] | null
  /** Offer names from the code, files and labels while typing. */
  completion: boolean
  /** Ask the model how a sentence could go on whenever you pause. */
  continuation: boolean
  /** What you write often, by a short name. */
  snippets?: Record<string, string> | null
  /** The model that paraphrases, finishes sentences and writes comments from conversations. Without one, the model of the review profile. */
  model?: string | null
  effort?: string | null
}
export type ConversationSettings = {
  layout: 'docked' | 'floating' | 'expanded'
  /** Whoever answers may ask other agents. */
  team: boolean
  model?: string | null
  effort?: string | null
}
export type Settings = {
  writing: WritingSettings
  conversations: ConversationSettings
  projects: string[]
  inbox_repositories: InboxRepositories
  concurrency: number
  refresh_minutes: number
  discussion_seconds: number
  metadata_seconds: number
  local_experiments: boolean
  question_concurrency: number
  theme: string
  connections: string[]
}
export type Defaults = Partial<Settings> & {
  workspace?: string
  comment_layout?: import('./layout').CommentLayout
  comment_sort?: import('./triage').Sort
  current_file_only?: boolean
  continuous_changes?: boolean
  reviewer_config?: string
  open_code_config?: string
  repositories?: Record<string, string>
}
export type Depth = 'focused' | 'automatic' | 'deep'
export type Profile = {
  depth: Depth
  rules: string[]
  connections: string[]
  minimum_severity: string
  minimum_confidence: number
  project_tests: boolean
  experiment_roles: string[]
  /** Who can test a claim in a conversation. */
  talking_roles: string[]
  max_experiments: number
  /** Languages an agent can write a small check in, by name. */
  checks?: string[]
  name: string
  agents: string[]
  planning: string
  experiments: boolean
  model: string
  effort?: string
  runtime: string
  seconds: number
  agent_seconds: number
  parallelism: number
  max_agents: number
  max_tools: number
  automatic: string[]
  required: string[]
}
export type Model = {
  id: string
  name: string
  vendor?: string
  context?: number
  max_output?: number
  efforts: string[]
  default_effort?: string
  vision?: boolean
  tools?: boolean
  multiplier?: number
  policy?: string
}
export type Setup = {
  version: string
  build: string
  workspace: string
  workspaces: string[]
  inbox_view: InboxView
  tabs?: SavedTab[]
  settings: Settings
  /** Who can answer in a conversation. */
  agents: import('./agents').Agent[]
  /** What Windows can check spelling in here, and what is checked now. */
  spelling_languages: string[]
  spelling_active: string[]
  config_path: string
  subscription_file: string
  subscriptions: { key: string; scope: string; editable: boolean }[]
  open_code_file: string
  connection_warning?: string
  default_profile: string
  has_bindings?: boolean
  profiles: Profile[]
  defaults: Defaults
  projects: string[]
  sources: {
    name: string
    transport: string
    requires_sign_in: boolean
    catalog_milliseconds?: number
    missing: string
    disabled_in_open_code: boolean
  }[]
}
export type AzureTraffic = {
  requests: number
  searches: number
  threads: number
  writes: number
  delays: number
  paused_until?: string
}
export type Inbox = {
  traffic?: AzureTraffic
  refreshed?: boolean
  items: any[]
  sessions: any[]
  available_repositories: string[]
  eligible_sessions?: string[]
  dismissed: {
    url: string
    organization: string
    project: string
    repository: string
    id: number
    title: string
    author?: string
    created?: string
    at: string
  }[]
  documents: any[]
  visits: Record<string, any>
  states: Record<string, string>
  warnings: string[]
  iterations?: Record<string, number>
  changes?: Record<string, Changes>
}
export type Voter = {
  id: string
  name?: string
  display_name?: string
  vote?: number
  is_required?: boolean
  is_container?: boolean
  has_declined?: boolean
}
export type Row = {
  organization?: string
  authorId?: string
  changes?: Changes
  mergeStatus?: string
  source?: string
  url: string
  title: string
  number?: number
  author: string
  repo: string
  repositoryKey: string
  inboxEligible?: boolean
  reviewerOrigin?: string
  project: string
  status: string
  reasons: string[]
  unread: number
  iteration?: number
  touched: string
  saved: boolean
  local: boolean
  session: boolean
  changed: boolean
  mine: boolean
  draftCount: number
  vote?: number
  build?: string
  stale?: boolean
  file?: boolean
  fresh: boolean
  revision?: number
  detail?: string
  created?: string
  myId?: string
  reviewers?: Voter[]
  latestVote?: { id?: string; name: string; vote: number; at: string }
}
export type Assignment = {
  depth?: Depth
  allow_csharp?: boolean
  address: string
  title: string
  profile?: string
  model?: string
  strategy?: string
  mode?: string
  effort?: string
  agent?: string
  specialists?: string[]
  seconds?: number
  agent_seconds?: number
  max_agents?: number
  max_tools?: number
  since_run?: string
}
export type Progress = {
  iteration?: string
  comparison?: string
  source?: string
  reviewed?: number
  excluded?: number
  total?: number
  wait_seconds: number
  restored: number
  phase: string
  last: string
  planned: number
  completed: number
  active: string[]
  whole?: string
  agents: number
  tools: number
  experiments: number
  retries: number
  intent?: string
  slices: { id: string; topic: string; role: string; state: string; parts?: string[] }[]
}
export type Job = {
  depth?: Depth
  id: string
  incomplete: boolean
  max_agents?: number
  max_tools?: number
  estimated_limits?: boolean
  ready: boolean
  has_report: boolean
  external: boolean
  document_path?: string
  assignment: Assignment
  state: string
  run?: string
  activity?: string
  outcome?: string
  error?: string
  created: string
  started?: string
  ended?: string
  progress?: Progress
  warnings?: string[]
  seconds: number
  agent_seconds: number
  profile: string
  attempt: number
  model?: string
  effort?: string
}
export type Recovery = {
  available: boolean
  reason?: string
  checkpoints: number
  delivery_only: boolean
  seconds: number
  agent_seconds: number
  model: string
  effort?: string
  snapshot: string
}
export type Anchor = {
  file: string
  start: number
  end: number
  col_start?: number
  col_end?: number
  side: string
  text?: string
  origin?: 'source' | 'preview'
}
export type ThreadJudgment = {
  thread_id: number
  target_comment?: number
  thread_version: string
  outcome: string
  action: string
  reason: string
  private?: boolean
  evidence: string[]
  evidence_issue?: string
  revalidated?: boolean
  citations?: { id: string; file?: string; lines?: string; side?: string }[]
}
/** Where the lines of an older comment are now. `same` when their text didn't change. */
export type Place = { start: number; end: number; same: boolean }
/** What one review concluded about drafts for earlier versions, and where each point can be read now. */
export type FollowUp = {
  drafts: string[]
  outcome: string
  reason: string
  private?: boolean
  draft?: string
  thread?: number
  finding?: any
}
export type Run = {
  follow_ups?: FollowUp[]
  judgments?: ThreadJudgment[]
  version?: string
  id: string
  iteration?: string
  reviewer: string
  profile: string
  started: string
  summary?: string
  independent: boolean
  completed: boolean
  running: boolean
  parent?: string
  origins: Record<string, { draft?: string; roles: string[] }>
}
export type Mode = 'split' | 'inline' | 'code' | 'preview' | 'both'
export type Diff = { path: string; left: Side; right: Side; iteration?: number; base_iteration?: number }
type Side = { text: string | null; missing: boolean; binary: boolean; revision: string; path: string }
export type Comment = {
  id: string
  atOrigin?: boolean
  authorKind?: 'you' | 'person' | 'reviewer' | 'external_ai' | 'automation' | 'system' | 'unknown'
  /** Everyone who speaks here. Whoever started it comes first. */
  voices?: import('./speakers').Speaker[]
  /** Who said each message of a discussion. */
  speakers?: Map<number, import('./speakers').Speaker>
  /** The account an agent's words were posted from. */
  postedBy?: string
  severity?: string
  /** Older drafts that make the same point. */
  earlier?: string[]
  /** Its lines were found in this version. */
  place?: Pick<Place, 'same'>
  ordinal?: number
  /** Answers, likes and new states that are prepared for this discussion and not on Azure yet. */
  responses?: Comment[]
  /** Why nobody has to look at it now. The text only hints at it. */
  quiet?: string
  /** A `talk` is a private conversation about some lines. Only the code shows it, no list counts it. */
  kind: 'thread' | 'draft' | 'finding' | 'talk'
  body: string
  title?: string
  author: string
  status: string
  file?: string
  start?: number
  end?: number
  col_start?: number
  col_end?: number
  side: string
  ai?: boolean
  raw: any
  when: string
  unread?: boolean
  toMe?: boolean
  mine?: boolean
  run?: string
  finding?: string
  stale?: boolean
  profile?: string
  roles?: string[]
  private?: boolean
  draftId?: string
}
export type Chat = {
  topic: string
  title: string
  anchor?: Anchor
  comment?: Comment
  role?: string
  parent?: number
  commit?: string
  basis?: number
  destination?: number
  historical?: boolean
  /** The review and finding it is about, when its card isn't at hand. */
  run?: string
  finding?: string
  /** How it begins, if that isn't the usual way. */
  mode?: import('./agents').Thinking
  sees?: Partial<import('./questions').Sees>
  begin?: string
  /** Something to look at that comes along. */
  bring?: import('./ask-box').Attached[]
}
export type View = {
  session: any
  thread_versions?: Record<number, string>
  attention_versions?: Record<string, string>
  layout?: import('./layout').Layout
  reportId?: string
  document: boolean
  changes?: Changes
  capabilities?: any
  comparison: string
  saved: boolean
  warning?: string
}

export function rows(data: Inbox): Row[] {
  const all = new Map<string, Row>()
  const key = (r: { organization: string; project: string; repository: string }) =>
    `${r.organization.replace(/\/+$/, '')}/${r.project}/${r.repository}`
  // A dismissed PR need not have a saved session or still match discovery.
  const discovered = new Set(data.items.map((pr) => pr.url))
  const eligible = new Set(data.eligible_sessions || [])
  for (const d of data.dismissed) {
    if (discovered.has(d.url)) continue
    all.set(d.url, {
      url: d.url,
      title: d.title,
      number: d.id,
      repo: d.repository,
      repositoryKey: key(d),
      project: d.project,
      author: d.author || '',
      created: d.created,
      reasons: [],
      unread: 0,
      status: 'dismissed',
      touched: d.at,
      saved: false,
      local: false,
      session: false,
      changed: false,
      mine: false,
      draftCount: 0,
      fresh: false,
    })
  }
  for (const s of data.sessions) {
    const v = data.visits[s.pr_url]
    all.set(s.pr_url, {
      url: s.pr_url,
      title: s.pr_title,
      number: s.pr_id,
      repo: s.repository,
      repositoryKey: s.provider_type === 'local' ? '' : key(s),
      organization: s.provider_type === 'local' ? undefined : s.organization,
      inboxEligible: eligible.has(s.pr_url),
      author: s.author || '',
      authorId: s.author_id,
      changes: data.changes?.[s.pr_url],
      project: s.project,
      reasons: [],
      unread: s.unread || 0,
      revision: s.revision,
      status:
        s.provider_type === 'local'
          ? 'private'
          : data.states[s.pr_url] || (s.is_draft && s.pr_status === 'active' ? 'draft' : s.pr_status),
      created: s.pr_created_at || s.created_at,
      touched: s.updated_at || v?.at,
      myId: s.my_id,
      vote: s.my_vote,
      reviewers: s.reviewers,
      saved: !!v?.saved,
      local: s.provider_type === 'local',
      session: true,
      changed: !!(v?.source && s.source && v.source !== s.source),
      mine: s.mine,
      draftCount: s.draft_count,
      iteration: s.iteration || v?.iteration,
      source: s.source,
      fresh: false,
    })
  }
  for (const pr of data.items) {
    const v = data.visits[pr.url],
      saved = all.get(pr.url)
    all.set(pr.url, {
      url: pr.url,
      title: pr.title,
      number: pr.id,
      repo: pr.repository,
      repositoryKey: key(pr),
      inboxEligible: true,
      reviewerOrigin: pr.reviewer_origin,
      project: pr.project,
      organization: pr.organization,
      author: pr.author,
      authorId: pr.author_id || saved?.authorId,
      changes: saved?.changes,
      mergeStatus: pr.merge_status,
      reasons: pr.reasons,
      unread: saved?.unread ?? pr.unread,
      revision: saved?.revision,
      status: pr.stale && saved ? saved.status : pr.draft ? 'draft' : 'active',
      touched: pr.last_changed_at || pr.latest_activity || pr.created,
      created: pr.created || saved?.created,
      myId: pr.my_id || saved?.myId,
      reviewers: pr.reviewers || saved?.reviewers,
      latestVote: pr.latest_vote,
      saved: !!v?.saved,
      session: !!saved,
      local: false,
      changed: !!(v?.source && pr.commit && v.source !== pr.commit) || pr.reasons.includes('rereview'),
      mine: pr.reasons.some((r: string) => ['mine', 'authored', 'author'].includes(r)),
      draftCount: saved?.draftCount || 0,
      build: pr.build,
      detail: pr.health_reason || pr.reasons.map(pretty).join(' · '),
      vote: pr.stale && saved ? saved.vote : (pr.vote ?? saved?.vote),
      stale: pr.stale,
      source: pr.commit || saved?.source,
      iteration:
        data.iterations?.[pr.url] ||
        (pr.commit && saved?.source !== pr.commit && v?.source !== pr.commit
          ? undefined
          : saved?.iteration || v?.iteration),
      fresh: !v?.at && !pr.last_reviewed && !saved && !pr.reasons.includes('mine'),
    })
  }
  for (const doc of data.documents)
    all.set(doc.address, {
      url: doc.address,
      title: doc.title,
      repo: 'Local file',
      repositoryKey: '',
      project: doc.path,
      author: 'You',
      status: 'private',
      reasons: [],
      unread: 0,
      changed: false,
      mine: false,
      draftCount: 0,
      saved: !!data.visits[doc.address]?.saved,
      local: true,
      session: true,
      file: true,
      touched: doc.updated,
      fresh: false,
    })
  return [...all.values()].sort(
    (a, b) =>
      Number(!!b.unread) - Number(!!a.unread) ||
      Number(b.changed) - Number(a.changed) ||
      Number(b.reasons.includes('required')) - Number(a.reasons.includes('required')) ||
      b.touched.localeCompare(a.touched),
  )
}

export function ago(value?: string) {
  if (!value) return ''
  const minutes = Math.max(0, (Date.now() - new Date(value).getTime()) / 60000)
  return minutes < 1
    ? 'now'
    : minutes < 60
      ? `${Math.floor(minutes)}m`
      : minutes < 1440
        ? `${Math.floor(minutes / 60)}h`
        : minutes < 10080
          ? `${Math.floor(minutes / 1440)}d`
          : new Date(value).toLocaleDateString(undefined, { month: 'short', day: 'numeric' })
}
export const pretty = (value: string) =>
  value === 'wont_fix' ? 'Won’t fix' : value?.replace(/[_-]+/g, ' ').replace(/^./, (c) => c.toUpperCase()) || ''
// A review's own summary counts outcomes by their names in code.
const outcomes: Record<string, string> = {
  Addressed: 'fixed',
  PartiallyAddressed: 'partly fixed',
  StillApplies: 'still apply',
  Regressed: 'came back',
  Obsolete: 'no longer relevant',
  NeedsHuman: 'need you',
}
export const readable = (summary = '') =>
  summary.replace(
    /(\d+) (Addressed|PartiallyAddressed|StillApplies|Regressed|Obsolete|NeedsHuman)\b/g,
    (_, n, name) =>
      `${n} ${n === '1' && name === 'StillApplies' ? 'still applies' : n === '1' && name === 'NeedsHuman' ? 'needs you' : outcomes[name]}`,
  )
export const nameOf = (path: string) => path.split('/').pop() || path
/** The files of one review by names as short as possible that still tell them apart:
 * `Program.cs`, but `dev/main.bicepparam` and `prod/main.bicepparam`. */
export function shortNames(paths: string[]) {
  const names = new Map<string, string>()
  let rest = [...new Set(paths)]
  for (let depth = 1; rest.length; depth++) {
    const tails = new Map<string, string[]>()
    for (const path of rest) {
      const tail = path.split('/').slice(-depth).join('/'),
        same = tails.get(tail)
      if (same) same.push(path)
      else tails.set(tail, [path])
    }
    rest = []
    for (const [tail, same] of tails)
      if (same.length === 1) names.set(same[0], tail)
      else rest.push(...same)
  }
  return names
}
export const short = (s: string) => s?.slice(0, 8) || ''
export const active = (job: Job) => ['queued', 'running'].includes(job.state)
export const isDark = (theme: string) => theme !== 'light'

// dev.azure.com and visualstudio.com name the same PR. Compare its organization
// and number, never the address someone happened to paste.
export function subjectKey(url: string) {
  const match =
    /^https?:\/\/(?:dev\.azure\.com\/([^/]+)|([^/.]+)\.visualstudio\.com)\/.*\/pullrequest\/(\d+)/i.exec(url)
  return match ? `${(match[1] || match[2]).toLowerCase()}/${match[3]}` : url.toLowerCase()
}
export function sourceLink(url: string, file?: string, line?: number) {
  if (!file || !/^https?:/.test(url)) return url
  const u = new URL(url)
  u.searchParams.set('path', '/' + file.replace(/^\//, ''))
  if (line) u.searchParams.set('line', String(line))
  return u.toString()
}
