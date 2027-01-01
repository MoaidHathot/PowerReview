import { useEffect, useRef, useState, type ReactNode } from 'react'
import {
  FileText,
  FolderGit2,
  Link,
  ArrowRight,
  Sparkles,
  Check,
  Unplug,
  Plug,
  LoaderCircle,
  CircleAlert,
  CheckCircle2,
  SlidersHorizontal,
  FlaskConical,
  ScanSearch,
  Layers,
} from './icons'
import {
  api,
  notify,
  useLoad,
  type Row,
  type Setup,
  type Settings,
  type SubscriptionChange,
  type AzureTraffic,
  type Assignment,
  type Defaults,
  type Depth,
  type Profile,
} from './api'
import { Modal } from './ui'
import { ModelPicker } from './model-picker'
import { ConversationPreferences } from './conversation-preferences'
import { WritingPreferences } from './writing-preferences'
import { RepositorySettings } from './inbox-repositories'
import { layoutChoice, layouts, type LayoutChoice } from './layout'
import { sorts, type Sort } from './triage'

export function OpenDialog({
  setup,
  close,
  open,
  queue,
}: {
  setup: Setup
  close: () => void
  open: (address: string) => Promise<void>
  queue: (t: QueueTarget[]) => void
}) {
  const [ref, set] = useState(''),
    [busy, wait] = useState(false),
    [err, error] = useState('')
  const orgs = Array.from(new Set(setup.projects.map((p) => p.slice(0, p.lastIndexOf('/')))))
  const [org, pick] = useState(orgs[0] || ''),
    [mode, modeSet] = useState('staged'),
    [base, from] = useState(''),
    [head, to] = useState(''),
    [untracked, include] = useState(false)
  async function go(type: string) {
    if (busy) return
    error('')
    wait(true)
    try {
      let address: string
      if (type === 'url' || type === 'queue')
        address = await api('resolve', { reference: ref, organization: org || undefined })
      else {
        const path = await api<string>(type === 'file' ? 'browse' : 'folder')
        if (!path) return
        address =
          type === 'file'
            ? (await api('document', { path })).address
            : await api('local', {
                path,
                mode,
                base: mode === 'range' ? base.trim() : undefined,
                head: ['commit', 'range'].includes(mode) ? head.trim() || 'HEAD' : undefined,
                untracked: mode === 'working-tree' && untracked,
              })
      }
      if (type === 'queue') {
        queue([{ url: address, title: address, local: false }])
        return
      }
      await open(address)
      close()
    } catch (e: any) {
      error(e.message)
    } finally {
      wait(false)
    }
  }
  return (
    <Modal title="Open a review" close={close}>
      <form
        onSubmit={(e) => {
          e.preventDefault()
          go('url')
        }}
      >
        <label>Azure DevOps URL or pull request number</label>
        <div className="inline-field">
          <Link />
          <input
            data-autofocus
            value={ref}
            onChange={(e) => set(e.target.value)}
            placeholder="Paste a link or type #12345"
          />
        </div>
        {/^(#)?\d+$/.test(ref) && (
          <label>
            Organization
            <input
              list="orgs"
              placeholder="Organization or server collection"
              value={org}
              onChange={(e) => pick(e.target.value)}
            />
            <datalist id="orgs">
              {orgs.map((o) => (
                <option key={o}>{o}</option>
              ))}
            </datalist>
          </label>
        )}
        <div className="heading">
          <button className="outline" type="button" disabled={!ref.trim() || busy} onClick={() => go('queue')}>
            <Sparkles />
            Queue instead
          </button>
          <button className="primary" disabled={!ref.trim() || busy}>
            {busy ? <LoaderCircle className="spin" /> : <ArrowRight />} Open pull request
          </button>
        </div>
      </form>
      <div className="divider">Or stay local</div>
      <button className="choice" onClick={() => go('file')} disabled={busy}>
        <FileText />
        <span>
          <b>Text or Markdown file</b>
          <small>Private notes and AI feedback. No publication.</small>
        </span>
        <ArrowRight />
      </button>
      <div className="choice">
        <FolderGit2 />
        <span>
          <b>Git repository</b>
          <small>Private comparison</small>
        </span>
        <select aria-label="Git comparison" value={mode} onChange={(e) => modeSet(e.target.value)}>
          <option value="staged">Staged</option>
          <option value="working-tree">Working tree</option>
          <option value="commit">Commit</option>
          <option value="range">Branch or range</option>
        </select>
        <button
          className="outline"
          disabled={busy || (mode === 'range' && !base.trim())}
          onClick={() => go('git')}
        >
          Browse…
        </button>
      </div>
      {mode === 'working-tree' && (
        <label className="check">
          <input type="checkbox" checked={untracked} onChange={(e) => include(e.target.checked)} />
          Include untracked files
        </label>
      )}
      {['range', 'commit'].includes(mode) && (
        <div className="fields">
          {mode === 'range' && (
            <label>
              Base branch or revision
              <input placeholder="main" value={base} onChange={(e) => from(e.target.value)} />
            </label>
          )}
          <label>
            Commit or branch
            <input placeholder="HEAD" value={head} onChange={(e) => to(e.target.value)} />
          </label>
        </div>
      )}
      {err && <div className="warning">{err}</div>}
    </Modal>
  )
}

export type QueueTarget = Pick<Row, 'title' | 'url' | 'local' | 'file'>
const depths = [
  ['focused', 'Focused', ScanSearch, 'Trace direct risks without extra delegated investigations.'],
  ['automatic', 'Automatic', Sparkles, 'Follow the evidence. Bring in specialists where they help.'],
  ['deep', 'Deep', Layers, 'Add an independent pass to challenge risky assumptions.'],
] as const
const strategyLabels: Record<string, string> = {
  adaptive: 'Adaptive',
  related: 'Related changes',
  whole_only: 'Whole subject',
}
const delivery: Record<string, [string, string]> = {
  drafts: [
    'Assessment + drafts',
    'Record the verdict and coverage. Prepare editable, shareable feedback for your approval.',
  ],
  assessment: ['Assessment only', 'Record the verdict and coverage in PowerReview. Create no comment drafts.'],
  report: ['Report only', 'Use prior feedback for context. Save just the private report in Agent.'],
  independent: [
    'Independent review',
    'Get a fresh opinion without prior discussions or assessments. Save just the private report.',
  ],
}
export function ReviewDialog({
  targets,
  setup,
  previous,
  close,
  done,
  retry,
  connections,
  connecting,
}: {
  targets: QueueTarget[]
  setup: Setup
  previous?: string
  close: () => void
  done: () => Promise<void>
  retry?: Assignment
  connections: () => void
  connecting: boolean
}) {
  const [profile, setProfile] = useState(retry?.profile || ''),
    [depth, setDepth] = useState<Depth | undefined>(retry?.depth),
    [csharp, allowCsharp] = useState(retry?.allow_csharp !== false),
    [roles, setRoles] = useState<string[]>(retry?.specialists || (retry?.agent ? [retry.agent] : [])),
    [model, setModel] = useState(retry?.model || ''),
    [effort, setEffort] = useState(retry?.model && retry.model !== 'auto' ? retry.effort || '' : ''),
    [seconds, budget] = useState(retry?.seconds),
    [agentSeconds, perAgent] = useState(retry?.agent_seconds),
    [maxAgents, agentCap] = useState(retry?.max_agents),
    [maxTools, toolCap] = useState(retry?.max_tools)
  const filesOnly = targets.every((t) => t.file)
  const [mode, setMode] = useState(retry?.mode || (filesOnly ? 'report' : 'drafts')),
    [busy, wait] = useState(false),
    [again, setAgain] = useState(!!retry?.since_run),
    [error, fail] = useState('')
  const url = targets.length === 1 ? targets[0].url : undefined
  const baseName = profile || setup.default_profile
  const baseProfile = setup.profiles.find((p) => p.name === baseName) || setup.profiles[0]
  const preview = useLoad(async () => {
    if (!url || (!setup.has_bindings && !again && !filesOnly)) return baseProfile
    return api<Profile>('review_setup', {
      url,
      profile: profile || undefined,
      previous: again ? previous : undefined,
    })
  }, [again, previous, url, profile, setup])
  const chosen = preview.value ?? baseProfile
  const level = depth ?? chosen.depth ?? 'automatic'
  const agents = chosen.agents.filter(
    (a) => !['default', 'editor', 'reconciler', 'fidelity', 'planner'].includes(a),
  )
  const planning = chosen.planning
  const rules = chosen.rules ?? []
  const connectionsState = useLoad<string[]>(
    () =>
      connecting || !preview.value
        ? Promise.resolve([])
        : api('connection_checks', { profile: chosen.name, url }),
    [preview.value, connecting, url],
  )
  const issues = connectionsState.error ? [connectionsState.error] : connectionsState.value
  const total = seconds ?? chosen.seconds,
    individual = agentSeconds ?? chosen.agent_seconds
  function resetOverrides() {
    setRoles([])
    setModel('')
    setEffort('')
    budget(undefined)
    perAgent(undefined)
    agentCap(undefined)
    toolCap(undefined)
  }
  async function start() {
    wait(true)
    try {
      for (const target of targets)
        await api('enqueue', {
          assignment: {
            address: target.url,
            title: target.title,
            mode,
            profile: profile || undefined,
            agent: roles.length === 1 ? roles[0] : undefined,
            specialists: roles.length > 1 ? roles : undefined,
            depth,
            allow_csharp: csharp,
            model: model.trim() || undefined,
            effort: effort || undefined,
            seconds,
            agent_seconds: agentSeconds,
            max_agents: maxAgents,
            max_tools: maxTools,
            since_run: again ? previous : undefined,
          },
        })
      notify(`${targets.length} ${targets.length === 1 ? 'review' : 'reviews'} added to the queue`)
      await done()
      close()
    } catch (e: any) {
      fail(e.message)
      wait(false)
    }
  }
  return (
    <Modal title="Run PowerReviewer" close={close} wide>
      <div className="review-options">
        <div className="summary-box">
          {targets.length === 1 ? targets[0].title : `${targets.length} selected reviews`}
        </div>
        {previous && !targets[0].file && (
          <label className="check">
            <input
              type="checkbox"
              checked={again}
              onChange={(e) => {
                setAgain(e.target.checked)
                if (e.target.checked && mode === 'independent') setMode('report')
                resetOverrides()
              }}
            />{' '}
            Re-review changes since the selected run
          </label>
        )}
        <div className="depth-heading">
          <b>Investigation depth</b>
          <span>{strategyLabels[planning]} planning · independent verification</span>
        </div>
        <div className="review-depth" role="radiogroup" aria-label="Investigation depth">
          {depths.map(([key, title, Icon, copy]) => (
            <label key={key}>
              <input
                type="radio"
                name="depth"
                aria-label={title}
                value={key}
                checked={level === key}
                onChange={() => setDepth(key)}
              />
              <b>
                <Icon />
                {title}
              </b>
              <small>{copy}</small>
            </label>
          ))}
        </div>
        <div className="review-recipe">
          <div>
            <b>{model || chosen.model}</b>
            {(model ? effort : chosen.effort) && <span> · {model ? effort : chosen.effort} reasoning</span>}
            <span> · Up to {chosen.parallelism} agents at once</span>
          </div>
          {setup.has_bindings || setup.profiles.length > 1 ? (
            <div>
              Base: {chosen.name}
              {rules.length > 0
                ? ` → Applied: ${rules.join(' → ')}`
                : setup.has_bindings
                  ? ' · Repository rules apply when each review opens'
                  : ' · No repository overrides'}
            </div>
          ) : (
            planning === 'adaptive' &&
            !!chosen.automatic.length && <div>Specialists as needed · {chosen.automatic.join(', ')}</div>
          )}
          <div>
            {chosen.connections?.length || 0} research {chosen.connections?.length === 1 ? 'source' : 'sources'}{' '}
            enabled
            {chosen.project_tests ? ' · Project tests available' : ''}
          </div>
          {chosen.checks?.length ? (
            <label className="check">
              <input type="checkbox" checked={csharp} onChange={(e) => allowCsharp(e.target.checked)} />
              <FlaskConical /> Let agents test a claim by running a small program
            </label>
          ) : (
            <small>
              {!setup.settings.local_experiments
                ? 'Local experiments are off in Preferences.'
                : 'Checks are unavailable under these settings.'}
            </small>
          )}
          {!!chosen.checks?.length && csharp && (
            <small>
              In {chosen.checks.join(', ').replace(/, ([^,]*)$/, ' or $1')}, up to {chosen.max_experiments}{' '}
              times. Windows keeps it from changing anything outside its own temporary folder.
            </small>
          )}
        </div>
        {preview.error && <p className="warning">{preview.error}</p>}
        <details className="review-custom" open={!!retry}>
          <summary>
            <SlidersHorizontal /> Customize this run{' '}
            <span>Model · specialists{setup.profiles.length > 1 ? ' · base settings' : ''}</span>
          </summary>
          {setup.profiles.length > 1 && (
            <>
              <label>
                Base settings
                <select
                  aria-label="Review profile"
                  value={again ? chosen.name : baseName}
                  disabled={again}
                  onChange={(e) => {
                    setProfile(e.target.value)
                    resetOverrides()
                  }}
                >
                  {setup.profiles.map((p) => (
                    <option key={p.name} value={p.name}>
                      {p.name}
                      {p.name === setup.default_profile ? ' · workspace default' : ''}
                    </option>
                  ))}
                </select>
              </label>
              <small>
                Base settings provide the model, limits and tools. Matching repository rules override individual
                settings in order.
              </small>
            </>
          )}
          <div className="specialist-controls">
            <label>
              Specialist
              <select
                aria-label="Specialist"
                value=""
                onChange={(e) => {
                  if (e.target.value) setRoles([...roles, e.target.value])
                }}
              >
                <option value="">
                  {roles.length
                    ? 'Add another specialist…'
                    : planning === 'adaptive'
                      ? 'Let the planner choose'
                      : 'Use profile specialists'}
                </option>
                {agents
                  .filter((a) => !roles.includes(a))
                  .map((a) => (
                    <option key={a}>{a}</option>
                  ))}
              </select>
            </label>
            <div className="role-chips">
              {roles.map((role) => (
                <button
                  key={role}
                  title={'Remove ' + role}
                  onClick={() => setRoles(roles.filter((r) => r !== role))}
                >
                  {role} ×
                </button>
              ))}
            </div>
          </div>
          <small>
            {roles.length
              ? `Request additional passes from ${roles.join(', ')}. The whole-change reviewer still runs.`
              : `${planning === 'adaptive' ? `The planner can mix roles: ${chosen.automatic.join(', ')}. ` : ''}${chosen.required.length ? 'Required by this profile: ' + chosen.required.join(', ') + '. ' : ''}Up to ${chosen.parallelism} assignments run at once within this review.`}
          </small>
          <ModelPicker
            url={url}
            profile={chosen}
            model={model}
            effort={effort}
            change={(id, value) => {
              setModel(id)
              setEffort(value)
            }}
          />
        </details>
        {filesOnly ? (
          <div className="summary-box">Private document report · saved in Agent</div>
        ) : (
          <div className="delivery-options" role="radiogroup" aria-label="Review output">
            <b>What should Studio save?</b>
            <small>Every option saves a report in Agent. Only you can post feedback.</small>
            <div className="delivery-grid">
              {Object.entries(delivery)
                .filter(([key]) => !again || key !== 'independent')
                .map(([key, [label, text]]) => (
                  <label key={key}>
                    <input
                      type="radio"
                      name="delivery"
                      value={key}
                      checked={mode === key}
                      onChange={() => setMode(key)}
                    />
                    <span>
                      <b>{label}</b>
                      <small>{text}</small>
                    </span>
                  </label>
                ))}
            </div>
          </div>
        )}
        <details className="time-budget" open={!!retry}>
          <summary>
            Time limits · {total / 60} min total · {individual / 60} min per assignment
          </summary>
          <div className="fields">
            <label>
              Review limit · minutes
              <input
                type="number"
                min="1"
                max="1440"
                value={total / 60}
                onChange={(e) => budget(Math.round(+e.target.value * 60))}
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
          <div className="fields">
            <label>
              Agent calls · whole run
              <input
                type="number"
                min="1"
                value={maxAgents ?? chosen.max_agents}
                onChange={(e) => agentCap(+e.target.value)}
              />
            </label>
            <label>
              Tool calls · whole run
              <input
                type="number"
                min="0"
                value={maxTools ?? chosen.max_tools}
                onChange={(e) => toolCap(+e.target.value)}
              />
            </label>
          </div>
          <small>
            Up to {chosen.parallelism} agents can work at once. Each attempt gets its own clock when it starts.
            Planning, waiting for a slot, retries and verification all count toward the review deadline.
          </small>
          <small>
            Call limits include retries and restored work. Higher limits allow more verification and follow-up
            and may cost more.
          </small>
          <button
            className="text-btn"
            onClick={() => {
              agentCap(Math.max(maxAgents ?? chosen.max_agents, 512))
              toolCap(Math.max(maxTools ?? chosen.max_tools, 1024))
            }}
          >
            Large review · at least 512 agent calls and 1024 tool calls
          </button>
          {(total !== chosen.seconds ||
            individual !== chosen.agent_seconds ||
            maxAgents != null ||
            maxTools != null) && (
            <button
              className="text-btn"
              onClick={() => {
                budget(undefined)
                perAgent(undefined)
                agentCap(undefined)
                toolCap(undefined)
              }}
            >
              Reset to profile limits · {chosen.seconds / 60} min total, {chosen.agent_seconds / 60} min per
              assignment
            </button>
          )}
        </details>
        {issues === undefined ? (
          <small>Checking research connections…</small>
        ) : issues.length > 0 ? (
          <div className="connection-alert">
            <b>
              {issues.length} research connection {issues.length === 1 ? 'issue' : 'issues'}
            </b>
            <small>{issues.join(' · ')}</small>
            <small>You can proceed with the available sources.</small>
            <button className="text-btn" onClick={connections}>
              Manage connections
            </button>
          </div>
        ) : null}
        {mode === 'drafts' && !filesOnly && (
          <small>
            New drafts require a verified, shareable finding at {chosen.minimum_severity} severity or higher.
            Lower-priority observations stay in Agent.
          </small>
        )}
        {error && <p className="warning">{error}</p>}
        <p className="hint">
          {targets.some((t) => t.file)
            ? 'Local files are shared with your configured reviewer for a private report. '
            : ''}
          You can keep reviewing while Studio works on up to {setup.settings.concurrency}{' '}
          {setup.settings.concurrency === 1 ? 'subject' : 'subjects'}. Nothing is posted automatically.
        </p>
      </div>
      <div className="footer">
        {!!issues?.length && (
          <button className="connection-shortcut" onClick={connections}>
            <CircleAlert />
            {issues.length} {issues.length === 1 ? 'source needs' : 'sources need'} attention
          </button>
        )}
        <button onClick={close}>Cancel</button>
        <button
          className="primary"
          disabled={
            busy ||
            !preview.value ||
            (again && mode === 'independent') ||
            total < 1 ||
            individual < 1 ||
            individual > 86400 ||
            total > 86400
          }
          onClick={start}
        >
          <Sparkles />
          Queue review{targets.length > 1 ? 's' : ''}
        </button>
      </div>
    </Modal>
  )
}

const appearances = [
  ['dark', 'Pine'],
  ['graphite', 'Graphite'],
  ['wine', 'Wine'],
  ['light', 'Paper'],
]
export function SettingsDialog({
  setup,
  repositories,
  update,
  close,
  initial,
}: {
  setup: Setup
  repositories: string[]
  update: (s: Setup, subscriptionsChanged: boolean) => void
  close: () => void
  initial: string
}) {
  const [page, changePage] = useState(initial),
    [config, set] = useState<Settings>(setup.settings),
    [states, setStates] = useState<Record<string, any>>({}),
    [error, fail] = useState('')
  const edit = (changes: Partial<Settings>) => set((v) => ({ ...v, ...changes }))
  const [startup, configure] = useState<Defaults>(setup.defaults)
  const [repos, setRepos] = useState(() => Object.entries(setup.defaults.repositories || {}))
  const [subscriptions, setSubscriptions] = useState<SubscriptionChange[]>([])
  const [saving, setSaving] = useState(false)
  const [persist, setPersist] = useState(false)
  const kept = useRef(setup.settings.theme)
  // The appearance shows itself while choosing. Closing without saving takes it back.
  useEffect(
    () => () => {
      document.documentElement.dataset.theme = kept.current
    },
    [],
  )
  const projects = config.projects.map((x) => x.trim()).filter(Boolean)
  const traffic = useLoad(() => api<AzureTraffic>('traffic'), [page]).value
  function changeDefaults(value: Partial<Defaults>) {
    configure((old) => ({ ...old, ...value }))
    setPersist(true)
  }
  function checkout(index: number, key: number, value: string) {
    setPersist(true)
    setRepos((old) =>
      old.map((pair, i) =>
        i === index ? (pair.map((s, n) => (n === key ? value : s)) as [string, string]) : pair,
      ),
    )
  }
  async function browse(key: 'reviewer_config' | 'open_code_config') {
    try {
      const file = await api<string>('browse')
      if (file) changeDefaults({ [key]: file })
    } catch (e: any) {
      fail(e.message)
    }
  }
  useEffect(() => {
    if (page !== 'sources') return
    for (const s of setup.sources)
      if (s.requires_sign_in && !s.missing && config.connections.includes(s.name) && !states[s.name])
        void connect(s.name, false)
  }, [page])
  async function connect(name: string, interactive: boolean) {
    setStates((s) => ({ ...s, [name]: { loading: true } }))
    try {
      const status = await api('connect', { id: name, interactive })
      setStates((s) => ({ ...s, [name]: status }))
    } catch (e: any) {
      setStates((s) => ({ ...s, [name]: { reason: e.message } }))
    }
  }
  async function save() {
    if (saving) return
    setSaving(true)
    fail('')
    try {
      if (persist && new Set(repos.map(([name]) => name.trim().toLowerCase())).size !== repos.length)
        throw Error('Use a unique key for each repository.')
      const clean = (s?: string) => s?.trim() || undefined
      update(
        await api('settings', {
          settings: { ...config, projects },
          subscription_changes: subscriptions.length ? subscriptions : undefined,
          defaults: persist
            ? {
                workspace: clean(startup.workspace),
                comment_layout: startup.comment_layout,
                comment_sort: startup.comment_sort,
                current_file_only: startup.current_file_only,
                continuous_changes: startup.continuous_changes,
                reviewer_config: clean(startup.reviewer_config),
                open_code_config: clean(startup.open_code_config),
                repositories: Object.fromEntries(repos.map(([key, path]) => [key.trim(), path.trim()])),
              }
            : undefined,
        }),
        subscriptions.length > 0,
      )
      kept.current = config.theme
      if (persist) notify('studio.json saved. Startup workspace, paths and checkouts apply on next launch.')
      if (subscriptions.length)
        notify(
          config.refresh_minutes
            ? 'Subscriptions saved in powerreview.json. Refreshing the Inbox…'
            : 'Subscriptions saved in powerreview.json. Press F5 in the Inbox to refresh.',
        )
      close()
    } catch (e: any) {
      fail(e.message)
      setSaving(false)
    }
  }
  return (
    <Modal title={`Preferences · v${setup.version}`} close={() => !saving && close()} wide>
      <div className="tabs" inert={saving}>
        <button className={page === 'settings' ? 'selected' : ''} onClick={() => changePage('settings')}>
          Workspace
        </button>
        <button className={page === 'writing' ? 'selected' : ''} onClick={() => changePage('writing')}>
          Writing
        </button>
        <button
          className={page === 'conversations' ? 'selected' : ''}
          onClick={() => changePage('conversations')}
        >
          Conversations
        </button>
        <button
          className={page === 'repositories' ? 'selected' : ''}
          onClick={() => changePage('repositories')}
        >
          Inbox repositories
        </button>
        <button className={page === 'sources' ? 'selected' : ''} onClick={() => changePage('sources')}>
          Connections · {setup.sources.length}
        </button>
        <button className={page === 'defaults' ? 'selected' : ''} onClick={() => changePage('defaults')}>
          Startup & paths
        </button>
      </div>
      <div className="settings-body" key={page} inert={saving}>
        {page === 'writing' ? (
          <WritingPreferences
            setup={setup}
            value={config.writing}
            change={(writing) => set((v) => ({ ...v, writing: { ...v.writing, ...writing } }))}
          />
        ) : page === 'conversations' ? (
          <ConversationPreferences
            setup={setup}
            value={config.conversations}
            change={(conversations) =>
              set((v) => ({ ...v, conversations: { ...v.conversations, ...conversations } }))
            }
          />
        ) : page === 'repositories' ? (
          <RepositorySettings
            setup={setup}
            repositories={repositories}
            projects={projects}
            addProject={(project) => edit({ projects: [...projects, project] })}
            changes={subscriptions}
            changeSubscriptions={setSubscriptions}
            rules={config.inbox_repositories}
            change={(inbox_repositories) => edit({ inbox_repositories })}
          />
        ) : page === 'defaults' ? (
          <>
            <label>
              Startup workspace
              <input
                list="workspace-options"
                placeholder="Use PowerReview default"
                value={startup.workspace || ''}
                onChange={(e) => changeDefaults({ workspace: e.target.value })}
              />
            </label>
            <datalist id="workspace-options">
              {setup.workspaces.map((w) => (
                <option key={w}>{w}</option>
              ))}
            </datalist>
            <div className="fields">
              <label>
                Default comment layout
                <select
                  value={layoutChoice(startup.comment_layout)}
                  onChange={(e) => changeDefaults({ comment_layout: e.target.value as LayoutChoice })}
                >
                  {Object.entries(layouts).map(([key, [label]]) => (
                    <option key={key} value={key}>
                      {label}
                    </option>
                  ))}
                </select>
              </label>
              <label>
                Default comment order
                <select
                  value={startup.comment_sort ?? 'relevance'}
                  onChange={(e) => changeDefaults({ comment_sort: e.target.value as Sort })}
                >
                  {Object.entries(sorts).map(([key, label]) => (
                    <option key={key} value={key}>
                      {label}
                    </option>
                  ))}
                </select>
              </label>
            </div>
            <label className="check">
              <input
                type="checkbox"
                checked={!!startup.current_file_only}
                onChange={(e) => changeDefaults({ current_file_only: e.target.checked })}
              />
              Start with current file only
            </label>
            <label className="check">
              <input
                type="checkbox"
                checked={!!startup.continuous_changes}
                onChange={(e) => changeDefaults({ continuous_changes: e.target.checked })}
              />
              Start reviews in All changes · continuous scrolling
            </label>
            <small>These defaults apply until you choose something else in the workspace.</small>
            {(['reviewer_config', 'open_code_config'] as const).map((key) => (
              <div key={key} className="config-row">
                <label className="grow">
                  {key === 'reviewer_config' ? 'Reviewer configuration' : 'Research connection catalog'}
                  <input
                    value={startup[key] || ''}
                    placeholder={
                      key === 'reviewer_config' ? 'Default powerreviewer.json' : setup.open_code_file
                    }
                    onChange={(e) => changeDefaults({ [key]: e.target.value })}
                  />
                </label>
                <button className="outline" onClick={() => browse(key)}>
                  Browse…
                </button>
              </div>
            ))}
            <div className="heading">
              <b>Repository checkouts</b>
              <button
                className="text-btn"
                onClick={() => {
                  setPersist(true)
                  setRepos((old) => [...old, ['', '']])
                }}
              >
                + Add repository
              </button>
            </div>
            {repos.map(([name, path], i) => (
              <div key={i} className="config-row">
                <input
                  aria-label="Repository key"
                  value={name}
                  placeholder="Repository key"
                  onChange={(e) => checkout(i, 0, e.target.value)}
                />
                <input
                  aria-label="Checkout path"
                  className="grow"
                  value={path}
                  placeholder="Checkout path"
                  onChange={(e) => checkout(i, 1, e.target.value)}
                />
                <button
                  className="outline"
                  onClick={async () => {
                    try {
                      const dir = await api<string>('folder')
                      if (dir) checkout(i, 1, dir)
                    } catch (e: any) {
                      fail(e.message)
                    }
                  }}
                >
                  Browse…
                </button>
                <button
                  className="danger"
                  onClick={() => {
                    setPersist(true)
                    setRepos((old) => old.filter((_, j) => i !== j))
                  }}
                >
                  Remove
                </button>
              </div>
            ))}
            <small>
              Use absolute paths or paths relative to studio.json. Workspace, file paths and checkout changes
              take effect at next launch.
            </small>
            <div className="path-box">{setup.config_path}</div>
          </>
        ) : page === 'settings' ? (
          <>
            <div className="fields">
              <label>
                AI reviews at once
                <input
                  type="number"
                  min="1"
                  max="12"
                  value={config.concurrency}
                  onChange={(e) => edit({ concurrency: +e.target.value })}
                />
              </label>
              <label>
                Questions answered at once
                <input
                  type="number"
                  min="1"
                  max="8"
                  value={config.question_concurrency}
                  onChange={(e) => edit({ question_concurrency: +e.target.value })}
                />
              </label>
            </div>
            <div className="fields three">
              <label>
                Inbox · minutes
                <input
                  type="number"
                  min="0"
                  max="1440"
                  value={config.refresh_minutes}
                  onChange={(e) => edit({ refresh_minutes: +e.target.value })}
                />
              </label>
              <label>
                Discussions · seconds
                <input
                  type="number"
                  min="0"
                  max="86400"
                  value={config.discussion_seconds}
                  onChange={(e) => edit({ discussion_seconds: +e.target.value })}
                />
              </label>
              <label>
                Votes and versions · seconds
                <input
                  type="number"
                  min="0"
                  max="86400"
                  value={config.metadata_seconds}
                  onChange={(e) => edit({ metadata_seconds: +e.target.value })}
                />
              </label>
            </div>
            <small>
              How often Studio looks for news. 0 turns a check off. Only the pull request in front of you is
              watched, at least 30 seconds apart for discussions and 60 for votes and versions.
            </small>
            <label>
              <span>Azure DevOps projects · one organization/project per line</span>
              <textarea
                rows={4}
                placeholder={setup.projects.join('\n') || 'contoso/Commerce'}
                value={config.projects.join('\n')}
                onChange={(e) => edit({ projects: e.target.value.split('\n') })}
              />
            </label>
            <small>Leave empty to use PowerReview profiles, repository subscriptions and saved sessions.</small>
            <label className="check">
              <input
                type="checkbox"
                checked={config.local_experiments !== false}
                onChange={(e) => edit({ local_experiments: e.target.checked })}
              />
              Allow local experiments in reviews and Ask
            </label>
            <small>
              Agents may write a small C#, PowerShell, Python or JavaScript program to test a claim. It runs
              under your account, but Windows keeps it from changing your files, registry or PATH. It can still
              read them and use the network. Your own configured test command runs without that protection.
            </small>
            {traffic && (
              <div className="summary-box">
                Azure DevOps · {traffic.requests} requests since launch
                <p>
                  {traffic.searches} PR searches · {traffic.threads} discussion reads · {traffic.writes} writes
                  · {traffic.delays} throttle signals
                </p>
                {traffic.paused_until && (
                  <small className="red">
                    Background reads paused until {new Date(traffic.paused_until).toLocaleTimeString()}.
                  </small>
                )}
                <small>
                  Team queries rotate. Scheduled refresh pauses while reviewing or when Studio is in the
                  background.
                </small>
              </div>
            )}
            <fieldset className="appearance">
              <legend>Appearance</legend>
              {appearances.map(([id, label]) => (
                <label key={id}>
                  <input
                    type="radio"
                    name="theme"
                    value={id}
                    checked={config.theme === id}
                    onChange={() => {
                      edit({ theme: id })
                      document.documentElement.dataset.theme = id
                    }}
                  />
                  <span className="swatch" data-theme={id} aria-hidden="true">
                    <i />
                    <i />
                    <i />
                  </span>
                  {label}
                </label>
              ))}
            </fieldset>
            <div className="path-box">{setup.config_path}</div>
          </>
        ) : (
          <>
            <p>
              Check a source to make it available to reviewers and Ask. Mofta7 reuses your Microsoft sign-in and
              renews access silently when possible. Research results stay in the private review record.
            </p>
            {setup.connection_warning && <div className="warning">{setup.connection_warning}</div>}
            <div className="source-list">
              {setup.sources.map((s) => {
                const enabled = config.connections.includes(s.name),
                  state = states[s.name]
                return (
                  <div key={s.name} className="source-row">
                    <label className="check">
                      <input
                        type="checkbox"
                        checked={enabled}
                        onChange={() =>
                          edit({
                            connections: enabled
                              ? config.connections.filter((n) => n !== s.name)
                              : [...config.connections, s.name],
                          })
                        }
                      />
                      <span>
                        <b>{s.name}</b>{' '}
                        <span className="badge">
                          {s.requires_sign_in
                            ? 'Microsoft · Mofta7'
                            : s.transport === 'local'
                              ? 'Local process'
                              : 'Remote service'}
                        </span>
                        <small
                          role="status"
                          className={state?.connected ? 'green' : state?.reason || s.missing ? 'red' : ''}
                        >
                          {state?.loading ? (
                            `Checking tools…${s.catalog_milliseconds ? ` · ${Math.ceil(s.catalog_milliseconds / 1000)}s catalog limit` : ''}`
                          ) : s.missing ? (
                            'Missing ' + s.missing
                          ) : state?.connected ? (
                            <>
                              Connected · <span>{state.tools.length} tools available</span>
                            </>
                          ) : (
                            state?.reason || (enabled ? 'Enabled in Studio · not tested' : 'Off in Studio')
                          )}
                        </small>
                      </span>
                    </label>
                    <button
                      title={state?.tools?.join(' · ')}
                      className="outline"
                      disabled={!enabled || state?.loading || !!s.missing}
                      onClick={() => connect(s.name, s.requires_sign_in && !!state?.needs_sign_in)}
                    >
                      {state?.loading ? (
                        <LoaderCircle className="spin" />
                      ) : state?.connected ? (
                        <CheckCircle2 />
                      ) : (
                        <Plug />
                      )}
                      {state?.loading
                        ? 'Checking'
                        : state?.connected
                          ? 'Retest'
                          : s.requires_sign_in && state?.needs_sign_in
                            ? 'Sign in'
                            : 'Test'}
                    </button>
                  </div>
                )
              })}
            </div>
            {!setup.sources.length && (
              <p>
                <Unplug /> No sources found. Choose a research connection catalog in Startup & paths.
              </p>
            )}
            <details className="strategy-guide">
              <summary>Where do these definitions come from?</summary>
              <p>
                Studio reads MCP server definitions from this file. You can use PowerReview/connections.json or
                import your global OpenCode definitions. OpenCode does not need to be running.
              </p>
              <div className="path-box">{setup.open_code_file}</div>
            </details>
          </>
        )}
      </div>
      <label className="check">
        <input
          type="checkbox"
          checked={persist}
          disabled={saving}
          onChange={(e) => setPersist(e.target.checked)}
        />
        Save all tabs as startup defaults in studio.json
      </label>
      {error && (
        <div className="warning">
          <CircleAlert />
          {error}
        </div>
      )}
      <div className="footer">
        {subscriptions.length > 0 && (
          <small className="grow" role="status">
            {subscriptions.length} subscription {subscriptions.length === 1 ? 'change' : 'changes'} in{' '}
            <b>powerreview.json</b> · all workspaces
          </small>
        )}
        <button onClick={close} disabled={saving}>
          Cancel
        </button>
        <button className="primary" onClick={save} disabled={saving}>
          {saving ? <LoaderCircle className="spin" /> : <Check />}
          {persist ? 'Save preferences & studio.json' : 'Save preferences'}
        </button>
      </div>
    </Modal>
  )
}

export function Confirm({
  title,
  children,
  close,
  action,
  label,
  dismiss = 'Cancel',
  danger = false,
}: {
  title: string
  children: ReactNode
  close: () => void
  action: () => Promise<void>
  label: string
  dismiss?: string
  danger?: boolean
}) {
  const [busy, set] = useState(false),
    [err, fail] = useState('')
  return (
    <Modal title={title} close={close}>
      {children}
      {err && <div className="warning">{err}</div>}
      <div className="footer">
        <button onClick={close}>{dismiss}</button>
        <button
          className={'primary' + (danger ? ' destructive' : '')}
          disabled={busy}
          onClick={async () => {
            set(true)
            try {
              await action()
              close()
            } catch (e: any) {
              fail(e.message)
              set(false)
            }
          }}
        >
          {busy && <LoaderCircle className="spin" />}
          {label}
        </button>
      </div>
    </Modal>
  )
}

/** Every C# experiment of earlier versions left an entry in the PATH that Windows keeps for this user. */
export function PathRepair({ count, close }: { count: number; close: () => void }) {
  return (
    <Confirm
      title="Clean up your Windows PATH?"
      label={count === 1 ? 'Remove 1 entry' : `Remove ${count} entries`}
      dismiss="Not now"
      close={close}
      action={async () => {
        await api('path_cleanup')
        notify('Your PATH is clean again. Restart programs that couldn’t find their tools.')
      }}
    >
      <p>
        This one is on us. Earlier versions of Studio added a temporary folder to your PATH for every C#
        experiment and never took it out again. {count === 1 ? 'One is' : `${count} are`} still listed, and the
        folders are long gone.
      </p>
      <p>
        When the list gets long, programs you open from the Start menu or taskbar stop seeing your own folders.
        Then tools such as Copilot seem to be missing.
      </p>
      <p className="hint">
        Nothing else in your PATH changes. A copy of it is saved in %LOCALAPPDATA%\PowerReviewer first.
      </p>
    </Confirm>
  )
}
