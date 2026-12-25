import { useEffect, useRef, useState } from 'react'
import { RefreshCw } from './icons'
import { ago, api, type Settings, type View } from './api'

type Activity = {
  checked_at: string
  comments: number[]
  resolved: number[]
  reopened: number[]
  reviewers_changed: boolean
  new_iteration?: number
  superseded?: boolean
  discussion_error?: string
  metadata_error?: string
}
type Result = {
  activity?: Activity
  view?: View
  paused_until?: string
  next_check?: string
  threads?: boolean
  metadata?: boolean
}

export function useLiveReview(
  url: string,
  view: View,
  settings: Settings,
  busy: boolean,
  install: (v: View) => void,
) {
  const seconds = settings.discussion_seconds,
    metadata = settings.metadata_seconds
  const enabled =
    !!view.capabilities?.remote && view.session.pull_request.status === 'active' && !!(seconds || metadata)
  const [last, checked] = useState(view.session.threads.synced_at as string | undefined)
  const [newer, offered] = useState<number>()
  const [failure, fail] = useState('')
  const [discussionError, discussionsFailed] = useState<string>()
  const [metadataError, metadataFailed] = useState<string>()
  const problem = [
    failure,
    seconds && discussionError && `Discussions: ${discussionError}`,
    metadata && metadataError && `Votes and iterations: ${metadataError}`,
  ]
    .filter(Boolean)
    .join(' · ')
  const [pause, paused] = useState(0),
    [checking, wait] = useState(false)
  const [now, time] = useState(Date.now)
  const state = useRef({ busy, install })
  state.current = { busy, install }
  const next = useRef(0),
    visited = useRef(false),
    ask = useRef(async () => {})
  const cadence = Math.min(seconds || Infinity, metadata || Infinity) * 1000
  useEffect(() => {
    next.current = 0
    wait(false)
    if (!enabled) return
    let live = true,
      running = false
    const check = async () => {
      const at = Date.now()
      if (
        document.hidden ||
        !document.hasFocus() ||
        running ||
        state.current.busy ||
        document.querySelector('dialog[open]')
      )
        return
      time(at)
      if (at < next.current || at < pause) return
      running = true
      wait(true)
      next.current = at + cadence
      try {
        const result = await api<Result>('activity', { url })
        if (!live) return
        if (result.next_check) next.current = Date.parse(result.next_check)
        if (result.paused_until) paused(Date.parse(result.paused_until))
        const a = result.activity
        if (!a || a.superseded) return
        if (result.threads) discussionsFailed(a.discussion_error)
        if (result.metadata) metadataFailed(a.metadata_error)
        if ((result.threads && !a.discussion_error) || (result.metadata && !a.metadata_error))
          checked(a.checked_at)
        fail('')
        if (a.new_iteration) offered(a.new_iteration)
        if (result.view) state.current.install(result.view)
      } catch (e: any) {
        if (live) fail(e.message)
      } finally {
        running = false
        if (live) wait(false)
      }
    }
    ask.current = check
    const timer = window.setInterval(check, 5000)
    window.addEventListener('focus', check)
    document.addEventListener('visibilitychange', check)
    return () => {
      live = false
      clearInterval(timer)
      window.removeEventListener('focus', check)
      document.removeEventListener('visibilitychange', check)
    }
  }, [url, enabled, seconds, metadata, pause, view.session.iteration.id])
  useEffect(() => {
    // Coming back to this tab: ask now instead of on the next tick. The host
    // still enforces both minimum intervals, whatever asks.
    if (visited.current && enabled) void ask.current()
    visited.current = true
  }, [])
  const current = view.session.iteration.id
  const status =
    busy || checking
      ? 'Refreshing'
      : pause > now
        ? 'Throttled'
        : !enabled || problem || view.warning || !last
          ? 'Cached'
          : 'Live'
  const age = last ? Math.max(0, Math.floor((now - Date.parse(last)) / 1000)) : null
  return {
    status,
    newer: newer && newer > current ? newer : undefined,
    problem,
    pause,
    last,
    age,
    failed: (message: string) => fail(message),
    updated: (v: View) => {
      checked(v.session.threads.synced_at)
      fail('')
      discussionsFailed(undefined)
      metadataFailed(undefined)
      if (newer && v.session.iteration.id >= newer) offered(undefined)
      time(Date.now())
      next.current = Date.now() + cadence
    },
  }
}

/** Is this the current PR? A coloured dot, an age and one click to ask again. */
export function LiveState({
  live,
  busy,
  refresh,
}: {
  live: ReturnType<typeof useLiveReview>
  busy: boolean
  refresh: () => void
}) {
  // Seconds matter while it is live. After a night away, hours or a date do.
  const age = live.age == null ? '' : live.age < 60 ? `${live.age}s` : ago(live.last)
  const message =
    live.status === 'Throttled'
      ? `Azure requested a pause until ${new Date(live.pause).toLocaleTimeString()}`
      : live.problem
  return (
    <button
      className={'live-state ' + live.status.toLowerCase()}
      disabled={busy}
      onClick={refresh}
      aria-label="Refresh PR"
      title={`${message || (live.last ? `Last successful check: ${new Date(live.last).toLocaleString()}` : 'No remote observation yet')}\nRefresh review · F5`}
    >
      <RefreshCw className={busy ? 'spin' : ''} />
      <i />
      <span>
        {live.status}
        {age && ` · ${age}${/\d[smhd]$/.test(age) ? ' ago' : ''}`}
      </span>
    </button>
  )
}
