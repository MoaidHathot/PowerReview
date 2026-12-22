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
import { api, notify, type Row, type Setup, type Settings } from './api'
import { Modal } from './ui'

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
export function ReviewDialog({
  targets,
  setup,
  previous,
  close,
  done,
}: {
  targets: QueueTarget[]
  setup: Setup
  previous?: string
  close: () => void
  done: () => void
}) {
  const [profile, setProfile] = useState(''),
    [strategy, setStrategy] = useState(''),
    [agent, setAgent] = useState(''),
    [model, setModel] = useState(''),
    [effort, setEffort] = useState('')
  const [mode, setMode] = useState(targets.every((t) => t.file) ? 'report' : 'drafts'),
    [busy, wait] = useState(false),
    [again, setAgain] = useState(false),
    [error, fail] = useState('')
  const agents = setup.profiles.find((p) => p.name === (profile || setup.default_profile))?.agents || []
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
            agent: agent || undefined,
            strategy: strategy || undefined,
            model: model.trim() || undefined,
            effort: effort || undefined,
            since_run: again ? previous : undefined,
          },
        })
      notify(`${targets.length} ${targets.length === 1 ? 'review' : 'reviews'} added to the queue`)
      done()
      close()
    } catch (e: any) {
      fail(e.message)
      wait(false)
    }
  }
  return (
    <Modal title="Run PowerReviewer" close={close}>
      <div className="summary-box">
        {targets.length === 1 ? targets[0].title : `${targets.length} selected reviews`}
      </div>
      {previous && !targets[0].file && (
        <label className="check">
          <input type="checkbox" checked={again} onChange={(e) => setAgain(e.target.checked)} /> Re-review
          changes since the selected run
        </label>
      )}
      <div className="fields">
        <label>
          Review profile
          <select
            value={profile}
            disabled={again}
            onChange={(e) => {
              setProfile(e.target.value)
              setAgent('')
            }}
          >
            <option value="">Automatic · repository rules</option>
            {setup.profiles.map((p) => (
              <option value={p.name} key={p.name}>
                {p.name}
              </option>
            ))}
          </select>
        </label>
        <label>
          Strategy
          <select value={strategy} onChange={(e) => setStrategy(e.target.value)}>
            <option value="">Profile default</option>
            <option value="adaptive">Adaptive + verification</option>
            <option value="related">Related changes</option>
            <option value="whole_only">Whole subject</option>
          </select>
        </label>
        <label>
          Specialist
          <select value={agent} onChange={(e) => setAgent(e.target.value)}>
            <option value="">Let the planner choose</option>
            {agents.map((a) => (
              <option key={a}>{a}</option>
            ))}
          </select>
        </label>
        <label>
          Reasoning
          <select value={effort} onChange={(e) => setEffort(e.target.value)}>
            <option value="">Profile default</option>
            {['low', 'medium', 'high', 'xhigh', 'max'].map((a) => (
              <option key={a}>{a}</option>
            ))}
          </select>
        </label>
      </div>
      <label>
        Model override
        <input value={model} placeholder="Use configured model" onChange={(e) => setModel(e.target.value)} />
      </label>
      <label>
        Deliver to
        <select value={mode} onChange={(e) => setMode(e.target.value)}>
          {!targets.every((t) => t.file) && (
            <>
              <option value="drafts">PowerReview · assessment and local drafts</option>
              <option value="assessment">PowerReview · assessment only</option>
            </>
          )}
          <option value="report">Report only</option>
          {!again && <option value="independent">Independent · hide prior feedback</option>}
        </select>
      </label>
      {setup.profiles.find((p) => p.name === (profile || setup.default_profile))?.experiments && (
        <p className="warning">This profile permits experiments, including configured local commands.</p>
      )}
      {error && <p className="warning">{error}</p>}
      <p className="hint">
        {targets.some((t) => t.file)
          ? 'Local files are shared with your configured reviewer for a private report. '
          : ''}
        You can keep reviewing while Studio works on up to {setup.settings.concurrency}{' '}
        {setup.settings.concurrency === 1 ? 'subject' : 'subjects'}. Nothing is posted automatically.
      </p>
      <div className="footer">
        <button onClick={close}>Cancel</button>
        <button className="primary" disabled={busy || (again && mode === 'independent')} onClick={start}>
          <Sparkles />
          Queue review{targets.length > 1 ? 's' : ''}
        </button>
      </div>
    </Modal>
  )
}

export function SettingsDialog({
  setup,
  update,
  close,
  initial,
}: {
  setup: Setup
  update: (s: Setup) => void
  close: () => void
  initial: string
}) {
  const [page, changePage] = useState(initial),
    [config, set] = useState<Settings>(setup.settings),
    [states, setStates] = useState<Record<string, any>>({}),
    [error, fail] = useState('')
  const edit = (changes: Partial<Settings>) => set((v) => ({ ...v, ...changes }))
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
      update(
        await api('settings', {
          settings: { ...config, projects: config.projects.map((x) => x.trim()).filter(Boolean) },
        }),
      )
      close()
    } catch (e: any) {
      fail(e.message)
    }
  }
  return (
    <Modal title="Studio settings" close={close} wide>
      <div className="tabs">
        <button className={page === 'settings' ? 'selected' : ''} onClick={() => changePage('settings')}>
          Workspace
        </button>
        <button className={page === 'sources' ? 'selected' : ''} onClick={() => changePage('sources')}>
          Connections · {setup.sources.length}
        </button>
      </div>
      {page === 'settings' ? (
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
            Choose research sources. Studio reads your global OpenCode definitions and signs in separately.
            Results go to the selected agent and private run record.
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
                      <b>{s.name}</b>
                      <small>
                        {s.missing
                          ? 'Missing ' + s.missing
                          : state?.connected
                            ? `${state.tools.length} tools available`
                            : state?.reason ||
                              `${s.transport}${s.disabled_in_open_code ? ' · disabled in OpenCode' : ''}`}
                      </small>
                    </span>
                  </label>
                  <button
                    title={state?.tools?.join(' · ')}
                    className="outline"
                    disabled={!enabled || state?.loading || !!s.missing}
                    onClick={() => connect(s.name, s.requires_sign_in && !state?.connected)}
                  >
                    {state?.loading ? (
                      <LoaderCircle className="spin" />
                    ) : state?.connected ? (
                      <CheckCircle2 />
                    ) : (
                      <Plug />
                    )}
                    {state?.connected ? 'Retest' : s.requires_sign_in ? 'Sign in' : 'Test'}
                  </button>
                </div>
              )
            })}
          </div>
          {!setup.sources.length && (
            <p>
              <Unplug /> No imported MCPs. Set open_code_config in Studio settings or configure XDG_CONFIG_HOME.
            </p>
          )}
          <div className="path-box">{setup.open_code_file}</div>
        </>
      )}
      {error && (
        <div className="warning">
          <CircleAlert />
          {error}
        </div>
      )}
      <div className="footer">
        <button onClick={close}>Cancel</button>
        <button className="primary" onClick={save}>
          <Check /> Save preferences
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
