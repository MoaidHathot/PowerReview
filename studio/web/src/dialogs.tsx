import { useEffect, useState, type ReactNode } from 'react'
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
} from 'lucide-react'
import {
  api,
  notify,
  useLoad,
  type Row,
  type Setup,
  type Settings,
  type AzureTraffic,
  type Assignment,
  type Defaults,
} from './api'
import { Modal } from './ui'
import { ModelPicker } from './model-picker'
import { RepositorySettings } from './inbox-repositories'
import { layouts } from './layout'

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
            autoFocus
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
const strategies: Record<string, string> = {
  adaptive:
    'An AI planner groups related behavior and can choose specialists. A good starting point for changes across files.',
  related:
    'Groups code by shared symbols and references. Skips the AI planner while keeping focused passes across files.',
  whole_only:
    'Starts with one overview instead of planned groups. Best for small changes. Large diffs may only be partly covered.',
}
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
    [strategy, setStrategy] = useState(retry?.strategy || ''),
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
  const auto = useLoad(async () => {
    if (again && previous) return api<string>('profile_preview', { url: targets[0].url, previous })
    if (!setup.has_bindings) return setup.default_profile
    if (targets.length !== 1) return ''
    return api<string>('profile_preview', { url: targets[0].url })
  }, [again, previous, targets[0].url, setup])
  const resolved = (!again && profile) || auto.value
  const chosen = setup.profiles.find((p) => p.name === (resolved || setup.default_profile)) || setup.profiles[0]
  const agents = chosen.agents.filter((a) => a !== 'default')
  const planning = strategy || chosen.planning
  const connectionsState = useLoad<string[]>(
    () => (connecting ? Promise.resolve([]) : api('connection_checks', { profile: chosen.name })),
    [chosen.name, connecting],
  )
  const issues = connectionsState.error ? [connectionsState.error] : connectionsState.value
  const long = ['max', 'xhigh'].includes(effort || (!model && chosen.effort) || '')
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
            strategy: strategy || undefined,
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
        <div className="fields setup-pair">
          <label>
            Review profile
            <select
              aria-label="Review profile"
              value={again ? auto.value || '' : profile}
              disabled={again}
              onChange={(e) => {
                setProfile(e.target.value)
                resetOverrides()
              }}
            >
              <option value="">Automatic · {auto.value || 'repository rules'}</option>
              {setup.profiles.map((p) => (
                <option value={p.name} key={p.name}>
                  {p.name}
                </option>
              ))}
            </select>
          </label>
          <label>
            Strategy
            <select aria-label="Strategy" value={strategy} onChange={(e) => setStrategy(e.target.value)}>
              <option value="">
                Profile default · {resolved ? strategyLabels[chosen.planning] : 'Automatic'}
              </option>
              {Object.entries(strategyLabels).map(([value, label]) => (
                <option key={value} value={value}>
                  {label}
                </option>
              ))}
            </select>
          </label>
        </div>
        <div className="fields setup-guide">
          <div>
            <b>{resolved ? chosen.name : 'Repository rules'}</b>
            <p>
              {!resolved
                ? `Resolved when the review opens. Previewing ${chosen.name} defaults.`
                : chosen.scratch_csharp
                  ? 'Lets the agent run generated C# in a scratch folder using dotnet. The model still runs through your provider.'
                  : chosen.experiments
                    ? 'Includes configured experiment commands.'
                    : chosen.name === 'quick' && chosen.planning === 'whole_only'
                      ? 'A leaner review preset. Skips planned groups by default.'
                      : 'Sets the model, tools, specialists and limits. You can override them for this run.'}
            </p>
          </div>
          <div>
            <b>{strategyLabels[planning]}</b>
            <p>{strategies[planning]}</p>
          </div>
        </div>
        <details className="strategy-guide">
          <summary>Compare strategies</summary>
          {Object.entries(strategies).map(([key, text]) => (
            <p key={key}>
              <b>{strategyLabels[key]}</b> · {text}
            </p>
          ))}
          <p>
            All three include a whole-change pass and independent verification of candidate findings. Additional
            specialists can run with any strategy.
          </p>
        </details>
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
          profile={chosen}
          model={model}
          effort={effort}
          change={(id, value) => {
            setModel(id)
            setEffort(value)
          }}
        />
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
        <details className="time-budget" open={!!retry || long}>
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
        {chosen.experiments && (
          <p className="warning">
            {chosen.scratch_csharp
              ? 'Runs C# as your Windows user, outside a sandbox. Use only with trusted input.'
              : 'This profile permits experiments, including configured local commands.'}
          </p>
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

export function SettingsDialog({
  setup,
  repositories,
  update,
  close,
  initial,
}: {
  setup: Setup
  repositories: string[]
  update: (s: Setup) => void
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
  const [persist, setPersist] = useState(false)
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
    try {
      if (persist && new Set(repos.map(([name]) => name.trim().toLowerCase())).size !== repos.length)
        throw Error('Use a unique key for each repository.')
      const clean = (s?: string) => s?.trim() || undefined
      update(
        await api('settings', {
          settings: { ...config, projects },
          defaults: persist
            ? {
                workspace: clean(startup.workspace),
                comment_layout: startup.comment_layout,
                current_file_only: startup.current_file_only,
                continuous_changes: startup.continuous_changes,
                reviewer_config: clean(startup.reviewer_config),
                open_code_config: clean(startup.open_code_config),
                repositories: Object.fromEntries(repos.map(([key, path]) => [key.trim(), path.trim()])),
              }
            : undefined,
        }),
      )
      if (persist) notify('studio.json saved. Startup workspace, paths and checkouts apply on next launch.')
      close()
    } catch (e: any) {
      fail(e.message)
    }
  }
  return (
    <Modal title={`Studio settings · v${setup.version}`} close={close} wide>
      <div className="tabs">
        <button className={page === 'settings' ? 'selected' : ''} onClick={() => changePage('settings')}>
          Workspace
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
      <div className="settings-body" key={page}>
        {page === 'repositories' ? (
          <RepositorySettings
            repositories={repositories}
            projects={projects.length ? projects : setup.projects}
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
                  value={startup.comment_layout ?? 'mixed'}
                  onChange={(e) => changeDefaults({ comment_layout: e.target.value as keyof typeof layouts })}
                >
                  {Object.entries(layouts).map(([key, label]) => (
                    <option key={key} value={key}>
                      {label}
                    </option>
                  ))}
                </select>
              </label>
              <label className="check">
                <input
                  type="checkbox"
                  checked={!!startup.current_file_only}
                  onChange={(e) => changeDefaults({ current_file_only: e.target.checked })}
                />
                Start with current file only
              </label>
            </div>
            <label className="check">
              <input
                type="checkbox"
                checked={!!startup.continuous_changes}
                onChange={(e) => changeDefaults({ continuous_changes: e.target.checked })}
              />
              Start reviews in All changes · continuous scrolling
            </label>
            <small>These defaults apply until you choose a layout or file scope in the workspace.</small>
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
                Concurrent PRs
                <input
                  type="number"
                  min="1"
                  max="12"
                  value={config.concurrency}
                  onChange={(e) => edit({ concurrency: +e.target.value })}
                />
              </label>
              <label>
                Inbox refresh · minutes (0 = manual)
                <input
                  type="number"
                  min="0"
                  max="1440"
                  value={config.refresh_minutes}
                  onChange={(e) => edit({ refresh_minutes: +e.target.value })}
                />
              </label>
            </div>
            <div className="fields">
              <label>
                Open PR discussions · seconds
                <input
                  type="number"
                  min="0"
                  max="86400"
                  value={config.discussion_seconds}
                  onChange={(e) => edit({ discussion_seconds: +e.target.value })}
                />
              </label>
              <label>
                Votes & iterations · seconds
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
              Only the active PR is watched. Minimum 30s for discussions and 60s for votes and iterations. Use 0
              to disable either check.
            </small>
            <label>
              Azure DevOps projects · one organization/project per line
              <textarea
                rows={4}
                placeholder={setup.projects.join('\n') || 'contoso/Commerce'}
                value={config.projects.join('\n')}
                onChange={(e) => edit({ projects: e.target.value.split('\n') })}
              />
            </label>
            <small>Leave empty to discover using PowerReview profiles and saved sessions.</small>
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
            <label>
              Appearance
              <select value={config.theme} onChange={(e) => edit({ theme: e.target.value })}>
                <option value="light">Porcelain</option>
                <option value="dark">Midnight</option>
              </select>
            </label>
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
                      onClick={() =>
                        connect(s.name, s.requires_sign_in && !!state?.reason && !state?.connected)
                      }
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
                          : s.requires_sign_in && state?.reason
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
        <input type="checkbox" checked={persist} onChange={(e) => setPersist(e.target.checked)} />
        Save all tabs as startup defaults in studio.json
      </label>
      {error && (
        <div className="warning">
          <CircleAlert />
          {error}
        </div>
      )}
      <div className="footer">
        <button onClick={close}>Cancel</button>
        <button className="primary" onClick={save}>
          <Check /> {persist ? 'Save preferences & studio.json' : 'Save preferences'}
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
}: {
  title: string
  children: ReactNode
  close: () => void
  action: () => Promise<void>
  label: string
}) {
  const [busy, set] = useState(false),
    [err, fail] = useState('')
  return (
    <Modal title={title} close={close}>
      {children}
      {err && <div className="warning">{err}</div>}
      <div className="footer">
        <button onClick={close}>Cancel</button>
        <button
          className="primary"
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
