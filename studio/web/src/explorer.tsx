import type { ReactNode } from 'react'
import { ChevronDown, ChevronRight, PanelLeft, PenLine } from './icons'
import { nameOf, pretty } from './api'
import { TalkSign, type Talk } from './questions'
import { Separator } from './split'

export type FileRow = { path: string; change_type: string; original_path?: string }
type Props = {
  document: boolean
  total: number
  groups: Map<string, FileRow[]>
  active: string
  choose: (path: string) => void
  checkbox: (path: string) => ReactNode
  counts: Map<string, number>
  /** Files with something new in their discussions since the last look. */
  fresh: Set<string>
  /** Files with text that hasn't been saved as a draft. */
  unsaved: Set<string>
  /** Conversations about each file that are being answered, or have something new. */
  talks: Map<string, Talk[]>
  /** Where the comment under the pointer belongs, when that isn't the open file. */
  linked?: string
  changed: Set<string>
  checkpoints?: Record<string, { iteration?: number }>
  comparing: boolean
  loading: boolean
  query: string
  search: (text: string) => void
  filter: string
  filterBy: (name: string) => void
  done: number
  folded: string[]
  fold: (dir: string) => void
  width?: number
  resize: (width?: number) => void
  hide: () => void
}

export function Explorer(p: Props) {
  const percent = (p.done / Math.max(1, p.total)) * 100
  return (
    <aside className="explorer" style={{ width: p.width }}>
      <div className="section-heading">
        <b>{p.document ? 'Document' : 'Changes'}</b>
        <span className="count">{p.total}</span>
        <span className="grow" />
        {!p.document && !p.comparing && (
          <small className="read-count" title="Files you marked reviewed. Independent of AI coverage.">
            {p.done} of {p.total} reviewed
          </small>
        )}
        <button title="Hide files" className="icon" onClick={p.hide}>
          <PanelLeft />
        </button>
      </div>
      {!p.document && !p.comparing && (
        <div className="progress" role="presentation">
          <i style={{ width: `${percent}%` }} />
        </div>
      )}
      <div className="file-filter">
        <input
          type="search"
          value={p.query}
          onChange={(e) => p.search(e.target.value)}
          placeholder="Filter files"
          aria-label="Filter files"
        />
        {!p.document && (
          <select
            aria-label="Review progress filter"
            disabled={p.comparing}
            value={p.comparing ? 'All' : p.filter}
            onChange={(e) => p.filterBy(e.target.value)}
          >
            <option value="All">All files</option>
            <option value="Unreviewed">Unreviewed · {p.total - p.done}</option>
            <option value="Changed">Changed since review · {p.changed.size}</option>
          </select>
        )}
      </div>
      <div className="file-list">
        {[...p.groups].map(([dir, items]) => {
          const closed = p.folded.includes(dir)
          return (
            <section key={dir}>
              {dir !== '/' && (
                <button className="dir" title={dir} aria-expanded={!closed} onClick={() => p.fold(dir)}>
                  {closed ? <ChevronRight /> : <ChevronDown />}
                  <span>
                    <bdi>{dir}</bdi>
                  </span>
                </button>
              )}
              {!closed &&
                items.map((f) => {
                  const count = p.counts.get(f.path) ?? 0,
                    since = p.checkpoints?.[f.path]?.iteration
                  return (
                    <div
                      key={f.path}
                      className={
                        'file' + (p.active === f.path ? ' chosen' : '') + (p.linked === f.path ? ' linked' : '')
                      }
                    >
                      {!p.document && p.checkbox(f.path)}
                      <button
                        className="file-name"
                        title={f.path}
                        aria-current={p.active === f.path || undefined}
                        onClick={() => p.choose(f.path)}
                      >
                        <span className="grow">
                          <span className="crop">{nameOf(f.path)}</span>
                          {!p.comparing && p.changed.has(f.path) && (
                            <small>{since ? `Changed since v${since}` : 'Updated since review'}</small>
                          )}
                        </span>
                      </button>
                      {p.talks.has(f.path) && (
                        <span className="file-talk" title="A private conversation about this file has news">
                          <TalkSign talks={p.talks.get(f.path)} />
                        </span>
                      )}
                      {p.unsaved.has(f.path) && (
                        <span className="unsaved" title="A comment you started here isn't saved">
                          <PenLine />
                        </span>
                      )}
                      {!!count && (
                        <small
                          className={'file-count' + (p.fresh.has(f.path) ? ' new' : '')}
                          title={`${count} ${count === 1 ? 'comment' : 'comments'}${p.fresh.has(f.path) ? ' · new since you looked' : ''}`}
                        >
                          {count}
                        </small>
                      )}
                      {!p.document && (
                        <span className={'mark ' + f.change_type} title={pretty(f.change_type)}>
                          {f.change_type[0].toUpperCase()}
                        </span>
                      )}
                    </div>
                  )
                })}
            </section>
          )
        })}
        {!p.total && (
          <small className="caption">{p.loading ? 'Loading comparison…' : 'No changed files'}</small>
        )}
        {!!p.total && !p.groups.size && (
          <button
            className="text-btn"
            onClick={() => {
              p.search('')
              p.filterBy('All')
            }}
          >
            No matching files · Clear filters
          </button>
        )}
      </div>
      <Separator
        label="Resize file list"
        side="left"
        min={184}
        max={() => Math.min(620, window.innerWidth * 0.4)}
        resize={p.resize}
        reset={() => p.resize(undefined)}
      />
    </aside>
  )
}
