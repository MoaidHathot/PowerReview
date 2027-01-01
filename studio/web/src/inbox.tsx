import { useEffect, useMemo, useRef, useState } from 'react'
import {
  Archive,
  ArchiveRestore,
  ArrowDown,
  ArrowUp,
  Bookmark,
  ChevronDown,
  ChevronRight,
  Copy,
  Ellipsis,
  ExternalLink,
  Eye,
  FileText,
  Inbox as InboxIcon,
  LoaderCircle,
  RefreshCw,
  Sparkles,
  Trash2,
  TriangleAlert,
} from './icons'
import {
  ago,
  api,
  external,
  pretty,
  report,
  useInputs,
  type Inbox as Feed,
  type InboxView,
  type Job,
  type Row,
} from './api'
import { digest } from './changes'
import { copyText } from './clipboard'
import { reportLabel } from './coverage'
import { DiscardSessions } from './inbox-actions'
import { Menu, type MenuItem, type Spot } from './menu'
import { Face } from './people'
import { tally, type Talk } from './questions'
import { RunProgress, type Runs } from './runs'
import { reviewersOf, SignOff, verdict } from './signoff'
import { PrStatus, prStates, stateOf, type StateTarget, usePrActions, type StateResult } from './status'
import { Empty, Loading, SearchBox } from './ui'
import type { QueueTarget } from './dialogs'

export const pages = {
  inbox: 'Inbox',
  mine: 'My pull requests',
  history: 'Review history',
  saved: 'Saved',
  dismissed: 'Dismissed',
  local: 'Local files',
  talks: 'Conversations',
  runs: 'AI reviews',
} as const

const filters = ['All', 'AI ready', 'New', 'Replies', 'Updated', 'Required', 'Merged'] as const
type Filter = (typeof filters)[number]
const sorts: Record<InboxView['sort'], string> = {
  attention: 'Needs attention',
  updated: 'Last updated',
  created: 'Created',
  title: 'Title',
  author: 'Author',
  signoff: 'Approvals',
  changes: 'New changes',
}
const groups: Record<InboxView['group'], string> = {
  none: 'No grouping',
  repository: 'Repository',
  author: 'Author',
  status: 'Status',
}
// The first click on a heading shows what people usually want from it.
const startsDescending = (sort: InboxView['sort']) =>
  ['updated', 'created', 'changes', 'attention'].includes(sort)
const plural = (n: number, one: string, many = one + 's') => `${n} ${n === 1 ? one : many}`

// Most rows have no news. A quiet column makes the ones that do stand out.
const unchanged = (
  <span role="img" aria-label="Nothing new" title="Nothing new since you looked">
    –
  </span>
)

export const targetOf = (r: Row): StateTarget => ({
  url: r.url,
  title: r.title,
  number: r.number,
  state: stateOf(r.status),
  votes: !!r.reviewers?.some((v) => v.vote),
})

/** Reading a pull request lowers its rank, but the row you clicked should still
 * be where you left it. Rows keep their places until `key` changes: another list
 * or sorting, or fresh data from Azure. A row only moves when it is new here or
 * gains `weight`, like a reply or AI results, and then to where it belongs. */
function useSteadyOrder(
  rows: Row[],
  compare: (a: Row, b: Row) => number,
  weight: (r: Row) => number,
  key: string,
) {
  const kept = useRef({ key: '', weights: new Map<string, number>() })
  const known = kept.current.key === key ? kept.current.weights : new Map<string, number>()
  const place = new Map([...known.keys()].map((url, i) => [url, i]))
  const stays = (r: Row) => weight(r) <= (known.get(r.url) ?? -1)
  const sorted = [...rows].sort(compare)
  const result = known.size
    ? sorted.filter(stays).sort((a, b) => place.get(a.url)! - place.get(b.url)!)
    : [...sorted]
  if (known.size)
    for (const r of sorted) {
      if (stays(r)) continue
      const next = result.findIndex((other) => compare(r, other) < 0)
      result.splice(next < 0 ? result.length : next, 0, r)
    }
  kept.current = { key, weights: new Map(result.map((r) => [r.url, weight(r)])) }
  return result
}

type Props = {
  page: string
  rows: Row[]
  runs: Runs
  view: InboxView
  arrange: (view: InboxView) => void
  feed: Feed
  busy: boolean
  synced?: Date
  opening: string
  restricted?: { label: string; edit: () => void }
  /** Repository rules. Changing them clears the selection, so nothing hidden stays picked. */
  rules: unknown
  open: (row: Row) => void
  openJob: (job: Job, results?: boolean) => void
  track: (id: string) => void
  run: (targets: QueueTarget[]) => void
  save: (row: Row) => Promise<void>
  dismiss: (rows: Row[], restore: boolean) => Promise<void>
  seen: (row: Row) => void
  changed: (result: StateResult) => void
  refresh: () => void
  discarded: () => void
  settings: () => void
  request?: { filter?: string; query?: string; at: number }
}

export function ReviewList(props: Props) {
  const { page, rows, runs, view, feed, busy } = props
  const [filter, filterBy] = useState<Filter>('All'),
    [query, search] = useState(''),
    [selected, choose] = useState<string[]>([]),
    [cursor, moveTo] = useState(''),
    [menu, showMenu] = useState<{ row: Row; at: Spot }>(),
    [discard, setDiscard] = useState<Row[]>(),
    [warn, showWarnings] = useState(false)
  const list = useRef<HTMLDivElement>(null),
    find = useRef<HTMLDivElement>(null)
  const actions = usePrActions(props.changed)
  const mine = page === pages.mine,
    inbox = page === pages.inbox,
    dismissed = page === pages.dismissed
  // Only a different list starts over. Coming back from a review finds this one
  // filtered, searched and selected as it was left.
  useInputs(() => {
    filterBy('All')
    search('')
    choose([])
    moveTo('')
  }, [page])
  useInputs(() => choose([]), [props.rules])
  useInputs(() => {
    if (!props.request) return
    filterBy((props.request.filter as Filter) ?? 'All')
    search(props.request.query ?? '')
  }, [props.request?.at])

  const ready = (r: Row) => !!runs.ready(r.url)
  const matches: Record<Filter, (r: Row) => boolean> = {
    All: () => true,
    'AI ready': ready,
    New: (r) => r.fresh,
    Replies: (r) => r.unread > 0,
    Updated: (r) => r.changed || !!r.changes?.items.some((c) => c.kind === 'pushed'),
    Required: (r) => r.reasons.includes('required'),
    Merged: (r) => r.status === 'completed',
  }
  const text = query.trim().toLowerCase()
  const found = rows.filter(
    (r) => !text || `${r.title} ${r.author} ${r.repo} ${r.number}`.toLowerCase().includes(text),
  )
  const shown = found.filter(matches[filter])
  // Azure remembers no reading order, so rank by who is waiting for whom.
  const attention = (r: Row) =>
    (ready(r) ? 64 : 0) +
    (r.unread ? 32 : 0) +
    (r.changes?.unseen ? 16 : 0) +
    (r.changed ? 8 : 0) +
    (r.reasons.includes('required') && !r.vote ? 4 : 0) +
    (r.reasons.includes('mentioned') ? 2 : 0) +
    (r.fresh ? 1 : 0)
  const updates = (r: Row) => (r.changes?.unseen ?? 0) + r.unread
  const orders: Record<InboxView['sort'], (a: Row, b: Row) => number> = {
    attention: (a, b) => attention(a) - attention(b),
    title: (a, b) => a.title.localeCompare(b.title, undefined, { numeric: true, sensitivity: 'base' }),
    author: (a, b) => a.author.localeCompare(b.author),
    signoff: (a, b) =>
      verdict(reviewersOf(a.reviewers, a.myId)).rank - verdict(reviewersOf(b.reviewers, b.myId)).rank,
    changes: (a, b) => updates(a) - updates(b),
    updated: (a, b) => (a.touched || '').localeCompare(b.touched || ''),
    created: (a, b) => (a.created || '').localeCompare(b.created || ''),
  }
  const direction = view.descending ? -1 : 1
  const compare = (a: Row, b: Row) =>
    orders[view.sort](a, b) * direction ||
    (b.touched || '').localeCompare(a.touched || '') ||
    a.url.localeCompare(b.url)
  const matching = new Set(shown.map((r) => r.url))
  const ordered = useSteadyOrder(
    rows,
    compare,
    { attention, changes: updates }[view.sort as string] ?? (() => 0),
    [page, view.sort, view.descending, props.synced?.getTime()].join(),
  ).filter((r) => matching.has(r.url))
  // Two projects can each have a repository called Commerce, and two people can
  // share a name. Group by identity and show the name.
  const groupOf = (r: Row): [string, string] =>
    view.group === 'repository'
      ? [r.repositoryKey || r.repo, r.repo]
      : view.group === 'author'
        ? [r.authorId || r.author, r.author || 'Unknown author']
        : [stateOf(r.status), prStates[stateOf(r.status)][0]]
  const sections = new Map<string, { name: string; members: Row[] }>()
  if (view.group === 'none' || (page === pages.local && view.group !== 'author'))
    sections.set('', { name: '', members: ordered })
  else
    for (const r of ordered) {
      const [key, name] = groupOf(r)
      const section = sections.get(key)
      if (section) section.members.push(r)
      else sections.set(key, { name, members: [r] })
    }
  const shared = new Set([...sections.values()].map((g) => g.name).filter((n, i, all) => all.indexOf(n) !== i))
  const folded = new Set(view.collapsed ?? [])
  const visible = [...sections].flatMap(([key, { members }]) =>
    key && folded.has(`${view.group}:${key}`) ? [] : members,
  )
  const picked = ordered.filter((r) => selected.includes(r.url)),
    removable = picked.filter((r) => r.session)
  const sortBy = (sort: InboxView['sort']) =>
    props.arrange({
      ...view,
      sort,
      descending: sort === 'attention' ? true : view.sort === sort ? !view.descending : startsDescending(sort),
    })
  const fold = (group: string) => {
    const key = `${view.group}:${group}`
    props.arrange({
      ...view,
      collapsed: folded.has(key) ? [...folded].filter((k) => k !== key) : [...folded, key].slice(-200),
    })
  }
  const toggle = (r: Row) =>
    choose((old) => (old.includes(r.url) ? old.filter((u) => u !== r.url) : [...old, r.url]))
  const review = (r: Row) => {
    const running = runs.running(r.url)
    if (running) props.track(running.id)
    else props.run([r])
  }

  const latest = useRef({ visible, cursor, dismissed, menu: !!menu })
  latest.current = { visible, cursor, dismissed, menu: !!menu }
  useEffect(() => {
    const key = (e: KeyboardEvent) => {
      const target = e.target as HTMLElement
      if (
        e.ctrlKey ||
        e.metaKey ||
        e.altKey ||
        latest.current.menu ||
        document.querySelector('dialog[open], .panel:popover-open')
      )
        return
      if (target.closest?.('input:not([type=checkbox]), textarea, select, [contenteditable]')) {
        if (e.key === 'Escape') target.blur()
        return
      }
      const { visible, cursor } = latest.current
      const at = visible.findIndex((r) => r.url === cursor),
        row = visible[at]
      const act: Record<string, (() => void) | undefined> = {
        j: () => moveTo(visible[Math.min(visible.length - 1, at + 1)]?.url ?? ''),
        k: () => moveTo(visible[Math.max(0, at < 0 ? visible.length - 1 : at - 1)]?.url ?? ''),
        o: row && (() => props.open(row)),
        x: row && (() => toggle(row)),
        a: row && (() => review(row)),
        s: row && (() => void props.save(row).catch(report)),
        e:
          row && !row.local && (inbox || dismissed)
            ? () => void props.dismiss([row], dismissed).catch(report)
            : undefined,
        '/': () => find.current?.querySelector('input')?.focus(),
      }
      act.ArrowDown = act.j
      act.ArrowUp = act.k
      if (e.key === 'Enter' && !target.closest?.('button, a')) act.Enter = act.o
      const run = act[e.key]
      if (!run) return
      e.preventDefault()
      run()
    }
    window.addEventListener('keydown', key)
    return () => window.removeEventListener('keydown', key)
  })
  useEffect(() => {
    if (cursor) list.current?.querySelector('.pr-row.at')?.scrollIntoView({ block: 'nearest' })
  }, [cursor])

  const items = (r: Row): (MenuItem | 'line' | false | undefined)[] => [
    { label: 'Open', hint: 'o', run: () => props.open(r) },
    !r.local && { label: 'Open in Azure DevOps', icon: ExternalLink, run: () => external(r.url) },
    !r.local && {
      label: 'Copy link',
      icon: Copy,
      run: () => void copyText(r.url, 'Link copied'),
    },
    'line',
    {
      label: runs.running(r.url) ? 'Show AI progress' : 'Run AI review…',
      icon: Sparkles,
      hint: 'a',
      run: () => review(r),
    },
    !!r.changes?.unseen && { label: 'Mark changes seen', icon: Eye, run: () => props.seen(r) },
    {
      label: r.saved ? 'Remove from saved' : 'Save for later',
      icon: Bookmark,
      hint: 's',
      run: () => void props.save(r).catch(report),
    },
    'line',
    ...(r.mine ? actions.items(targetOf(r)) : []),
    'line',
    !r.local &&
      (inbox || dismissed) && {
        label: dismissed ? 'Restore to inbox' : 'Dismiss from inbox',
        icon: dismissed ? ArchiveRestore : Archive,
        hint: 'e',
        run: () => void props.dismiss([r], dismissed).catch(report),
      },
    r.session &&
      !inbox && { label: 'Discard saved review…', icon: Trash2, danger: true, run: () => setDiscard([r]) },
  ]

  const heading = (label: string, sort: InboxView['sort'], className = '') => (
    <button
      className={className + (view.sort === sort ? ' sorted' : '')}
      aria-label={`Sort by ${label}`}
      aria-pressed={view.sort === sort}
      onClick={() => sortBy(sort)}
    >
      {label}
      {view.sort === sort && (view.descending ? <ArrowDown /> : <ArrowUp />)}
    </button>
  )

  function news(r: Row) {
    const result = runs.ready(r.url),
      running = runs.running(r.url),
      recent = runs.latest(r.url)
    const phrases = digest(r.changes)
    if (r.unread && !phrases.some((p) => p.text.endsWith('to you')))
      phrases.unshift({ text: `${plural(r.unread, 'unread reply', 'unread replies')}`, tone: 'need' })
    if (r.changed && !phrases.some((p) => p.text.includes('→') || p.text === 'New push'))
      phrases.push({ text: 'New push', tone: 'need' })
    const failed = recent && !running && !recent.has_report && recent.error
    return (
      <div className="news">
        {running && (
          <button className="ai-line" title="Show AI progress" onClick={() => props.track(running.id)}>
            <RunProgress job={running} />
          </button>
        )}
        {result && (
          <button
            className="ai-line ready-badge"
            title="View AI results"
            onClick={() => props.openJob(result, true)}
          >
            <Sparkles />
            {result.incomplete ? 'Partial AI results' : 'AI results are in'}
            {result.progress?.iteration && ` · v${result.progress.iteration}`}
          </button>
        )}
        {!!phrases.length && (
          <span className="phrases">
            {phrases.slice(0, 3).map((p) => (
              <span key={p.text} data-tone={p.tone}>
                {p.text}
              </span>
            ))}
            {phrases.length > 3 && (
              <span
                title={phrases
                  .slice(3)
                  .map((p) => p.text)
                  .join('\n')}
              >
                +{phrases.length - 3}
              </span>
            )}
          </span>
        )}
        {!running && !result && !phrases.length && (
          <span className="quiet">
            {r.fresh
              ? 'Not opened yet'
              : r.local
                ? ''
                : failed
                  ? ''
                  : recent?.has_report
                    ? reportLabel(r, recent)
                    : unchanged}
          </span>
        )}
        {failed && (
          <button className="ai-line failed" title={recent.error} onClick={() => props.track(recent.id)}>
            <TriangleAlert />
            AI review {pretty(recent.state).toLowerCase()}
          </button>
        )}
      </div>
    )
  }

  function line(r: Row) {
    const picked = selected.includes(r.url),
      wants = ready(r) || r.unread > 0 || !!r.changes?.unseen
    const [label, Icon] = r.local ? ['Local', FileText] : prStates[stateOf(r.status)]
    return (
      <div
        key={r.url}
        className={
          'pr-row' +
          (picked ? ' pick' : '') +
          (ready(r) ? ' awaiting' : '') +
          (cursor === r.url ? ' at' : '') +
          (wants ? ' wants' : '')
        }
        data-state={r.local ? 'local' : stateOf(r.status)}
        onContextMenu={(e) => {
          e.preventDefault()
          moveTo(r.url)
          showMenu({ row: r, at: { x: e.clientX, y: e.clientY } })
        }}
      >
        <input aria-label={'Select ' + r.title} type="checkbox" checked={picked} onChange={() => toggle(r)} />
        <button className="subject" onClick={() => props.open(r)} title={r.title}>
          {props.opening === r.url ? <LoaderCircle className="spin" /> : !mine && <Icon aria-label={label} />}
          <span className="grow">
            <b>{r.title}</b>
            <small className="crop">
              {!!r.number && <span>#{r.number}</span>}
              {view.group !== 'repository' && r.repo && <span>{r.repo}</span>}
              {r.iteration ? <span>v{r.iteration}</span> : null}
              {r.draftCount > 0 && <span>{plural(r.draftCount, 'draft')}</span>}
              {r.reasons.includes('required') && !r.mine && (
                <span className="wants-you">needs your approval</span>
              )}
              {r.reasons.includes('mentioned') && <span className="wants-you">@mention</span>}
              {inbox && r.reasons.length === 1 && r.reasons[0] === 'repository' && (
                <span title="You subscribed to all active PRs in this repository">via subscription</span>
              )}
              {r.mergeStatus === 'conflicts' && <span className="no">conflicts</span>}
              {r.build === 'failed' && <span className="no">build failed</span>}
              {r.saved && (
                <span className="saved" title="Saved for later">
                  <Bookmark fill="currentColor" /> saved
                </span>
              )}
            </small>
          </span>
        </button>
        {mine ? (
          <div className="state-cell">
            <PrStatus target={targetOf(r)} mine actions={actions} />
          </div>
        ) : (
          <div className="person">
            {(r.author || r.local) && (
              <Face name={r.author || 'You'} id={r.authorId} org={r.organization} size={24} />
            )}
            <span className="crop">{r.author || (r.session ? 'Saved review' : '')}</span>
          </div>
        )}
        <div className="signoff-cell">
          {r.local ? (
            <span className="quiet">Private</span>
          ) : (
            <SignOff
              compact
              label={`Votes for #${r.number}`}
              reviewers={reviewersOf(r.reviewers, r.myId)}
              org={r.organization}
              limit={5}
              size={24}
            >
              {r.latestVote && (
                <small>
                  Latest vote: {r.latestVote.id === r.myId ? 'you' : r.latestVote.name}, {ago(r.latestVote.at)}{' '}
                  ago
                </small>
              )}
            </SignOff>
          )}
        </div>
        {news(r)}
        <div className="row-dates">
          <time dateTime={r.touched} title={r.touched && `Updated ${new Date(r.touched).toLocaleString()}`}>
            {ago(r.touched) || '—'}
          </time>
          <time dateTime={r.created} title={r.created && `Created ${new Date(r.created).toLocaleString()}`}>
            {r.created ? ago(r.created) : '—'}
          </time>
        </div>
        <div className="actions">
          <button
            className={'icon' + (r.saved ? ' on' : '')}
            title={r.saved ? 'Remove from saved' : 'Save for later'}
            onClick={() => props.save(r).catch(report)}
          >
            <Bookmark fill={r.saved ? 'currentColor' : 'none'} />
          </button>
          <button
            className="icon"
            title={runs.running(r.url) ? 'View review progress' : 'Queue AI review'}
            onClick={() => review(r)}
          >
            <Sparkles />
          </button>
          {(inbox || dismissed) && !r.local && (
            <button
              className="icon"
              title={
                dismissed
                  ? 'Restore to inbox'
                  : 'Dismiss from inbox until a new @mention or direct review request'
              }
              onClick={() => props.dismiss([r], dismissed).catch(report)}
            >
              {dismissed ? <ArchiveRestore /> : <Archive />}
            </button>
          )}
          <button
            className="icon"
            title="More actions"
            aria-haspopup="menu"
            onClick={(e) => {
              const box = e.currentTarget.getBoundingClientRect()
              showMenu({ row: r, at: { x: box.right - 230, y: box.bottom + 4 } })
            }}
          >
            <Ellipsis />
          </button>
        </div>
      </div>
    )
  }

  return (
    <>
      <div className="feed-meta">
        <div className="tabs" role="group" aria-label="Filter reviews">
          {filters
            .filter((f) => f !== 'Merged' || !inbox)
            .map((f) => {
              const n = found.filter(matches[f]).length
              // An empty filter is not an offer.
              if (!n && f !== 'All' && filter !== f) return null
              return (
                <button
                  key={f}
                  className={filter === f ? 'selected' : ''}
                  aria-pressed={filter === f}
                  onClick={() => filterBy(f)}
                >
                  {f}
                  {(n > 0 || f === 'All') && (
                    <span className={f === 'AI ready' && n ? 'ready-count' : ''}>{n}</span>
                  )}
                </button>
              )
            })}
        </div>
        <div className="grow" />
        <div ref={find}>
          <SearchBox placeholder="Search reviews" value={query} change={search} />
        </div>
        <label className="pick-one">
          Group
          <select
            aria-label="Group reviews"
            value={view.group}
            onChange={(e) => props.arrange({ ...view, group: e.target.value as InboxView['group'] })}
          >
            {Object.entries(groups).map(([id, label]) => (
              <option key={id} value={id}>
                {label}
              </option>
            ))}
          </select>
        </label>
        <label className="pick-one">
          Sort
          <select
            aria-label="Sort reviews"
            value={view.sort}
            onChange={(e) => {
              const sort = e.target.value as InboxView['sort']
              props.arrange({ ...view, sort, descending: startsDescending(sort) })
            }}
          >
            {Object.entries(sorts).map(([id, label]) => (
              <option key={id} value={id}>
                {label}
              </option>
            ))}
          </select>
        </label>
        <button className="icon" title="Refresh inbox · F5" disabled={busy} onClick={props.refresh}>
          <RefreshCw className={busy ? 'spin' : ''} />
        </button>
      </div>
      {feed.warnings.length > 0 && (
        <button className="warning inline-warning" onClick={() => showWarnings(!warn)}>
          <TriangleAlert />
          {warn
            ? feed.warnings.join(' • ')
            : `${plural(feed.warnings.length, 'discovery notice')} · View details`}
        </button>
      )}
      <section className={'board' + (mine ? ' of-mine' : '') + (selected.length ? ' picking' : '')}>
        <div className="pr-row labels">
          <input
            aria-label="Select visible reviews"
            type="checkbox"
            checked={visible.length > 0 && visible.every((r) => selected.includes(r.url))}
            onChange={(e) => choose(e.target.checked ? visible.map((r) => r.url) : [])}
          />
          {heading('Pull request', 'title')}
          {mine ? <span>Status</span> : heading('Author', 'author')}
          {heading('Approvals', 'signoff')}
          {heading('Since you looked', 'changes')}
          <span className="date-heads">
            {heading('Updated', 'updated')}
            {heading('Created', 'created')}
          </span>
          <span />
        </div>
        <div className="records" ref={list}>
          {[...sections].map(([key, { name, members }]) => {
            const closed = !!key && folded.has(`${view.group}:${key}`),
              waiting = members.filter((r) => ready(r) || r.unread || r.changes?.unseen).length
            return (
              <section key={key} aria-label={name || undefined}>
                {name && (
                  <h3 className="group-head">
                    <button
                      aria-expanded={!closed}
                      onClick={() => fold(key)}
                      title={closed ? `Show ${name}` : `Hide ${name}`}
                    >
                      {closed ? <ChevronRight /> : <ChevronDown />}
                      {view.group === 'author' && (
                        <Face name={name} id={members[0].authorId} org={members[0].organization} size={20} />
                      )}
                      <span>{name}</span>
                      {shared.has(name) && view.group === 'repository' && (
                        <small>
                          {members[0].organization} / {members[0].project}
                        </small>
                      )}
                      <small>{members.length}</small>
                      {closed && !!waiting && <small className="wants-you">{waiting} with news</small>}
                    </button>
                  </h3>
                )}
                {!closed && members.map(line)}
              </section>
            )
          })}
          {!ordered.length &&
            (busy && !rows.length ? (
              <Loading text="Looking for reviews…" />
            ) : (
              <Empty
                title={
                  query || filter !== 'All'
                    ? 'Nothing matches'
                    : inbox
                      ? 'Nobody is waiting on you'
                      : 'Nothing here yet'
                }
                icon={InboxIcon}
              >
                {query || filter !== 'All' ? (
                  <>
                    {inbox && !found.length && (
                      <p>Search covers your Inbox. Open any PR with Ctrl+K or subscribe to its repository.</p>
                    )}
                    <button
                      className="outline"
                      onClick={() => {
                        filterBy('All')
                        search('')
                      }}
                    >
                      Clear filters
                    </button>
                    {inbox && !found.length && (
                      <button className="text-btn" onClick={props.settings}>
                        Manage inbox repositories
                      </button>
                    )}
                  </>
                ) : dismissed ? (
                  'Dismissed PRs return when you are mentioned again or added as a reviewer.'
                ) : (
                  <>
                    <p>
                      {inbox
                        ? 'Open a PR with Ctrl+K or subscribe to all active PRs in a repository.'
                        : 'Open a PR or a local file with Ctrl+K.'}
                    </p>
                    <button className="outline" onClick={props.settings}>
                      {inbox ? 'Manage inbox repositories' : 'Configure discovery'}
                    </button>
                  </>
                )}
              </Empty>
            ))}
        </div>
        <div className="feed-footer">
          {picked.length ? (
            <>
              <b>{picked.length} selected</b>
              <button className="text-btn" onClick={() => choose([])}>
                Clear
              </button>
              <span className="grow" />
              {inbox || dismissed ? (
                <button
                  className="outline"
                  onClick={() =>
                    props
                      .dismiss(picked, dismissed)
                      .then(() => choose([]))
                      .catch(report)
                  }
                >
                  {dismissed ? <ArchiveRestore /> : <Archive />}
                  {dismissed ? 'Restore to inbox' : 'Dismiss from inbox'}
                </button>
              ) : (
                removable.length > 0 && (
                  <button className="outline danger" onClick={() => setDiscard(removable)}>
                    <Trash2 />
                    Discard {removable.length} {removable.length === 1 ? 'session' : 'sessions'}
                  </button>
                )
              )}
              <button className="primary" onClick={() => props.run(picked)}>
                <Sparkles />
                Review selected
              </button>
            </>
          ) : (
            <>
              {plural(ordered.length, 'review')}
              {inbox && props.restricted && (
                <button className="text-btn" onClick={props.restricted.edit}>
                  {props.restricted.label}
                </button>
              )}
              <span className="grow" />
              <span className="keys">
                <kbd>j</kbd>
                <kbd>k</kbd> move <kbd>o</kbd> open <kbd>a</kbd> AI review <kbd>?</kbd> all shortcuts
              </span>
              {feed.traffic?.paused_until && Date.parse(feed.traffic.paused_until) > Date.now() && (
                <small className="red">
                  Azure paused until {new Date(feed.traffic.paused_until).toLocaleTimeString()}
                </small>
              )}
              <span>
                {busy
                  ? 'Refreshing…'
                  : props.synced
                    ? `Refreshed ${props.synced.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}`
                    : 'Local data'}
              </span>
            </>
          )}
        </div>
      </section>
      {menu && (
        <Menu
          anchor={menu.at}
          close={() => showMenu(undefined)}
          label={`Actions for ${menu.row.title}`}
          items={items(menu.row)}
        />
      )}
      {actions.dialog}
      {discard && (
        <DiscardSessions
          items={discard}
          close={() => setDiscard(undefined)}
          done={(removed) => {
            choose((old) => old.filter((id) => !removed.includes(id)))
            props.discarded()
          }}
        />
      )}
    </>
  )
}

/** The state of the desk in a sentence. Each number is also the filter for it. */
export function Brief({
  rows,
  runs,
  page,
  talks,
  filter,
  tray,
  conversations,
}: {
  rows: Row[]
  runs: Runs
  page: string
  talks: Talk[]
  filter: (name: string) => void
  tray: () => void
  conversations: () => void
}) {
  const parts = useMemo(() => {
    const { needs, answered } = tally(talks)
    const replies = rows.reduce((n, r) => n + r.unread, 0),
      pushed = rows.filter((r) => r.changed || r.changes?.items.some((c) => c.kind === 'pushed')).length,
      fresh = rows.filter((r) => r.fresh).length,
      ready = rows.filter((r) => runs.ready(r.url)).length,
      running = rows.filter((r) => runs.running(r.url)).length,
      approved =
        page === pages.mine
          ? rows.filter(
              (r) =>
                ['ok'].includes(verdict(reviewersOf(r.reviewers, r.myId)).tone) &&
                stateOf(r.status) === 'active',
            ).length
          : 0,
      returned =
        page === pages.mine
          ? rows.filter(
              (r) =>
                ['wait', 'no'].includes(verdict(reviewersOf(r.reviewers, r.myId)).tone) &&
                stateOf(r.status) === 'active',
            ).length
          : 0
    return [
      needs.length && {
        n: needs.length,
        text: needs.length === 1 ? 'agent needs you' : 'agents need you',
        tone: 'need',
        go: 'talks',
      },
      replies && {
        n: replies,
        text: replies === 1 ? 'reply to you' : 'replies to you',
        tone: 'need',
        go: 'Replies',
      },
      returned && {
        n: returned,
        text: `of yours ${returned === 1 ? 'needs' : 'need'} changes`,
        tone: 'wait',
        go: '',
      },
      ready && {
        n: ready,
        text: ready === 1 ? 'AI review ready' : 'AI reviews ready',
        tone: 'ai',
        go: 'AI ready',
      },
      answered.length && {
        n: answered.length,
        text: answered.length === 1 ? 'new answer' : 'new answers',
        tone: 'ai',
        go: 'talks',
      },
      pushed && {
        n: pushed,
        text: `${pushed === 1 ? 'PR has' : 'PRs have'} new commits`,
        tone: '',
        go: 'Updated',
      },
      approved && { n: approved, text: 'approved', tone: 'ok', go: '' },
      fresh && { n: fresh, text: 'not opened yet', tone: '', go: 'New' },
      running && {
        n: running,
        text: `AI ${running === 1 ? 'review is' : 'reviews are'} running`,
        tone: 'ai',
        go: 'tray',
      },
    ].filter(Boolean) as { n: number; text: string; tone: string; go: string }[]
  }, [rows, runs, page, talks])
  if (!rows.length && !parts.length)
    return (
      <p className="brief">
        {page === pages.inbox
          ? 'A clear desk. Enjoy it while it lasts.'
          : page === pages.talks
            ? 'Nobody waits for an answer. Ask something.'
            : ''}
      </p>
    )
  if (!parts.length)
    return (
      <p className="brief">
        <strong>{rows.length}</strong>{' '}
        {page === pages.inbox
          ? 'open. Nothing new since you last looked.'
          : page === pages.mine
            ? 'of yours. All quiet.'
            : 'here.'}
      </p>
    )
  const shown = parts.slice(0, 4)
  return (
    <p className="brief">
      {shown.map((p, i) => (
        <span key={p.text}>
          {i > 0 && (i === shown.length - 1 ? ' and ' : ', ')}
          {p.go ? (
            <button
              data-tone={p.tone}
              onClick={() => (p.go === 'tray' ? tray() : p.go === 'talks' ? conversations() : filter(p.go))}
            >
              <strong>{p.n}</strong> {p.text}
            </button>
          ) : (
            <span data-tone={p.tone} className="brief-fact">
              <strong>{p.n}</strong> {p.text}
            </span>
          )}
        </span>
      ))}
      .
    </p>
  )
}

export function useSavedView(initial: InboxView) {
  const [view, set] = useState(initial)
  const arrange = (next: InboxView) => {
    set(next)
    api('inbox_view', { view: next }).catch(report)
  }
  return [view, arrange, set] as const
}
