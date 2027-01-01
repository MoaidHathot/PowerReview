import { useEffect, useRef, useState } from 'react'
import { Check, FileText, Moon, Plus, Settings2, Sun, X } from './icons'
import { ago, api, isDark, useLoad, type Job, type Row, type Setup } from './api'
import { AiAsks, AiMark, AiWorking } from './glyphs'
import { pages } from './inbox'
import { Panel } from './menu'
import { Face } from './people'
import { prStates, stateOf, type PrState } from './status'
import { Mark, Modal, WindowButtons } from './ui'

export type TabInfo = {
  key: string
  url: string
  title: string
  number?: number
  loading?: boolean
  state?: PrState
  news?: number
  job?: Job
  /** Your questions about it that are being answered, and answers you haven't read. */
  asking?: number
  answers?: number
  /** Agents in it that can't go on without you. */
  needs?: number
  /** Whose pull request it is. A face is found faster than a title. */
  author?: { name: string; id?: string; org?: string }
}

export function TitleBar({
  tabs,
  at,
  home,
  waiting,
  go,
  close,
  open,
  setup,
  settings,
  tray,
}: {
  tabs: TabInfo[]
  at: string
  home: string
  waiting: number
  go: (key: string) => void
  close: (key: string) => void
  open: () => void
  setup: Setup
  settings: () => void
  tray: React.ReactNode
}) {
  const strip = useRef<HTMLDivElement>(null)
  useEffect(() => {
    strip.current?.querySelector('.tab.on')?.scrollIntoView({ block: 'nearest', inline: 'nearest' })
  }, [at, tabs.length])
  return (
    <header className="titlebar">
      <button
        className="brand"
        title={`PowerReviewer Studio v${setup.version} · ${setup.build}`}
        aria-label="Home"
        onClick={() => go('')}
      >
        <Mark size={19} />
        <span className="version-tag">v{setup.version}</span>
      </button>
      <div className="tab-strip" ref={strip} role="tablist" aria-label="Open reviews">
        <div className={'tab home-tab' + (at === '' ? ' on' : '')}>
          <button role="tab" aria-selected={at === ''} onClick={() => go('')} title="Your lists · Ctrl+1">
            <b>{home}</b>
            {waiting > 0 && <span className="news-count">{waiting}</span>}
          </button>
        </div>
        {tabs.map((t, i) => {
          const progress = t.job?.state === 'running' ? t.job.progress : undefined
          const [, Icon] = t.state ? prStates[t.state] : ['', undefined]
          return (
            <div
              key={t.key}
              className={'tab' + (at === t.key ? ' on' : '') + (t.job ? ' working' : '')}
              data-state={t.state}
              onAuxClick={(e) => {
                if (e.button === 1) {
                  e.preventDefault()
                  close(t.key)
                }
              }}
            >
              <button
                role="tab"
                aria-selected={at === t.key}
                onClick={() => go(t.key)}
                title={`${t.number ? `#${t.number} · ` : ''}${t.title}${i < 8 ? ` · Ctrl+${i + 2}` : ''}`}
              >
                {t.author ? (
                  <Face name={t.author.name} id={t.author.id} org={t.author.org} size={20} />
                ) : (
                  !/^https?:/i.test(t.url) && <FileText />
                )}
                {t.state && t.state !== 'active' && Icon && <Icon />}
                <b>{t.title}</b>
                {!!t.needs && (
                  <span className="news-count" title="An agent asks you something">
                    <AiAsks size={15} />
                  </span>
                )}
                {!t.needs && !!t.asking && <AiWorking size={14} className="ai-text" />}
                {!t.needs && !t.asking && !!t.answers && (
                  <span className="news-count ai-text" title="New answers to your questions">
                    <AiMark size={13} />
                    {t.answers}
                  </span>
                )}
                {!!t.news && at !== t.key && <span className="news-count">{t.news}</span>}
              </button>
              <button
                className="tab-close"
                title={at === t.key ? 'Close PR view · keep drafts · Ctrl+W' : `Close ${t.title}`}
                onClick={() => close(t.key)}
              >
                <X />
              </button>
              {(t.loading || t.job) && (
                <i
                  className={'tab-progress' + (t.loading ? ' loading' : '')}
                  style={
                    progress?.planned
                      ? { width: `${Math.max(4, (progress.completed / progress.planned) * 100)}%` }
                      : undefined
                  }
                />
              )}
            </div>
          )
        })}
      </div>
      <button
        className="icon open-new"
        title="Open a PR, link or local file · Ctrl+K"
        aria-label="Open review"
        onClick={open}
      >
        <Plus />
      </button>
      <span className="drag" />
      {tray}
      <button className="icon" title="Settings" onClick={settings}>
        <Settings2 />
      </button>
      <WindowButtons />
    </header>
  )
}

const nav = [
  pages.inbox,
  pages.mine,
  pages.saved,
  pages.history,
  pages.dismissed,
  pages.local,
  pages.talks,
  pages.runs,
]

export function Rail({
  setup,
  page,
  go,
  counts,
  news,
  repositories,
  repository,
  modal,
  theme,
  change,
}: {
  setup: Setup
  page: string
  go: (page: string) => void
  counts: Record<string, number>
  /** Lists with something waiting in them. */
  news: Record<string, boolean>
  repositories: [string, number][]
  repository: (name: string) => void
  modal: (name: string) => void
  theme: string
  change: (theme: string) => void
}) {
  return (
    <aside className="sidebar">
      <nav aria-label="Review lists">
        {nav.map((name) => (
          <button
            key={name}
            className={page === name ? 'active' : ''}
            aria-current={page === name ? 'page' : undefined}
            aria-label={name}
            onClick={() => go(name)}
          >
            {name}
            {news[name] && page !== name && <i className="led" title="Something new here" />}
            {!!counts[name] && <span className="count">{counts[name]}</span>}
          </button>
        ))}
      </nav>
      <div className="repo-heading">
        <h2>Repositories</h2>
        <button
          className="text-btn"
          title="Manage repository subscriptions and Inbox filters"
          onClick={() => modal('repositories')}
        >
          Manage
        </button>
      </div>
      <div className="repos">
        {repositories.map(([name, count]) => (
          <button key={name} title={name} onClick={() => repository(name)}>
            <span className="crop">{name}</span>
            <span className="count">{count}</span>
          </button>
        ))}
        {!setup.projects.length && !repositories.length && (
          <button onClick={() => modal('settings')}>
            <Plus />
            Add project
          </button>
        )}
      </div>
      <div className="grow" />
      <button onClick={() => modal('sources')}>
        Connections{setup.sources.length > 0 && <span className="count">{setup.sources.length}</span>}
      </button>
      <button onClick={() => modal('settings')}>Preferences</button>
      <div className="rail-foot">
        <Workspaces setup={setup} />
        <button
          className="icon"
          title={isDark(theme) ? 'Use the light appearance' : 'Use the dark appearance'}
          aria-label="Toggle theme"
          onClick={() => change(isDark(theme) ? 'light' : 'dark')}
        >
          {isDark(theme) ? <Sun /> : <Moon />}
        </button>
      </div>
    </aside>
  )
}

type Space = { name: string; reviews: number; runs: number; used?: string; current: boolean }
let enter: (name: string) => void = () => {}
export const onWorkspace = (go: (name: string) => void) => {
  enter = go
}
function Workspaces({ setup }: { setup: Setup }) {
  const owner = useRef<HTMLButtonElement>(null)
  const [open, set] = useState(false)
  return (
    <>
      <button
        ref={owner}
        className="space"
        aria-label="Workspace"
        aria-expanded={open}
        title="Which set of local drafts and AI reviews you are using"
        onClick={() => set(!open)}
      >
        <small>Workspace</small>
        <b className="crop">{setup.workspace}</b>
      </button>
      {open && (
        <Panel anchor={owner} close={() => set(false)} label="Workspaces" className="space-panel">
          <SpaceList setup={setup} close={() => set(false)} />
        </Panel>
      )}
    </>
  )
}
function SpaceList({ setup, close }: { setup: Setup; close: () => void }) {
  const { value, error } = useLoad(() => api<Space[]>('workspaces'), [])
  const spaces =
    value ??
    [setup.workspace, ...setup.workspaces.filter((w) => w !== setup.workspace)].map(
      (name) => ({ name, reviews: 0, runs: 0, current: name === setup.workspace }) as Space,
    )
  return (
    <>
      <h3>Workspaces</h3>
      <p>
        A workspace is a private desk on this computer: its own drafts, AI reviews and read marks. The pull
        requests are the same everywhere. Most people only need <b>default</b>. A second one keeps an experiment
        or a fresh, independent review apart.
      </p>
      <ul>
        {spaces.map((w) => (
          <li key={w.name}>
            <button
              disabled={w.current}
              onClick={() => {
                close()
                enter(w.name)
              }}
            >
              <span className="grow">
                <b>{w.name}</b>
                <small>
                  {value
                    ? `${w.reviews} saved ${w.reviews === 1 ? 'PR' : 'PRs'} · ${w.runs} AI ${w.runs === 1 ? 'run' : 'runs'}${w.used ? ` · used ${ago(w.used) === 'now' ? 'just now' : ago(w.used)}` : ''}`
                    : 'Counting…'}
                </small>
              </span>
              {w.current && <Check />}
            </button>
          </li>
        ))}
      </ul>
      {error && <small className="red">{error}</small>}
    </>
  )
}

const shortcuts: [string, [string, string][]][] = [
  [
    'Anywhere',
    [
      ['Ctrl+K', 'Open a PR, link or local file'],
      ['Ctrl+Tab', 'Next open review'],
      ['Ctrl+1 … 9', 'Your lists, then each open review'],
      ['Alt+←', 'Back to where you were'],
      ['Ctrl+W', 'Close this review'],
      ['F5', 'Refresh'],
    ],
  ],
  [
    'In a list',
    [
      ['j / k', 'Move down or up'],
      ['o', 'Open'],
      ['a', 'Run an AI review, or show its progress'],
      ['s', 'Save for later'],
      ['e', 'Dismiss from the inbox'],
      ['x', 'Select'],
      ['/', 'Search'],
    ],
  ],
  [
    'In a review',
    [
      ['Alt+↓ / Alt+↑', 'Next or previous comment'],
      ['F8', 'Mark this as looked at and go on, when catching up'],
      ['F7 / Shift+F7', 'Next or previous change in a document that shows them'],
      ['Ctrl+Enter', 'Comment on the selection or line'],
      ['Ctrl+I', 'Ask about the selection, or go on with your last conversation'],
      ['Ctrl+C', 'Copy the selected lines. The right mouse button has more'],
      ['Ctrl+F', 'Find in file'],
      ['Esc', 'Close the panel or composer'],
    ],
  ],
  [
    'In a conversation',
    [
      ['Enter', 'Ask. Shift+Enter starts a new line'],
      ['@', 'Choose who answers'],
      ['Alt+1 … 6', 'Answer an agent with one of its suggestions'],
      ['Ctrl+V', 'Attach a picture or a file from the clipboard'],
      ['← ↑ → ↓', 'Move a floating one by its title. With Shift, change its size'],
    ],
  ],
  [
    'While you write',
    [
      ['Tab', 'Take the suggested name, file or label'],
      ['Ctrl+Space', 'Suggest something here'],
      ['Ctrl+Shift+Space', 'Let the AI finish the sentence'],
      ['Ctrl+.', 'Correct the typo here, or the next one'],
      ['@', 'Mention someone'],
      ['Ctrl+Enter', 'Save the comment'],
    ],
  ],
]
export function Shortcuts({ close }: { close: () => void }) {
  return (
    <Modal title="Keyboard shortcuts" close={close} wide>
      <div className="shortcuts">
        {shortcuts.map(([name, rows]) => (
          <section key={name}>
            <h4>{name}</h4>
            <dl>
              {rows.map(([keys, text]) => (
                <div key={keys}>
                  <dt>
                    <kbd>{keys}</kbd>
                  </dt>
                  <dd>{text}</dd>
                </div>
              ))}
            </dl>
          </section>
        ))}
      </div>
    </Modal>
  )
}

export const railCounts = (all: Row[], inbox: Row[], dismissed: number, running: number, waiting: number) => ({
  [pages.inbox]: inbox.length,
  [pages.mine]: all.filter(
    (r) => r.mine && stateOf(r.status) !== 'completed' && stateOf(r.status) !== 'abandoned',
  ).length,
  [pages.saved]: all.filter((r) => r.saved).length,
  [pages.dismissed]: dismissed,
  [pages.talks]: waiting,
  [pages.runs]: running,
})
