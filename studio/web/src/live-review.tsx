import { useEffect, useRef, useState } from 'react'
import { ArrowUpRight, CircleCheck, MessageSquare } from 'lucide-react'
import { api, type Settings, type View } from './api'

type Activity = {
  checked_at: string
  comments: number[]
  resolved: number[]
  reopened: number[]
  reviewers_changed: boolean
  new_iteration?: number
  superseded?: boolean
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
  const [notice, show] = useState<Activity>()
  const [problem, fail] = useState(view.warning || '')
  const [pause, paused] = useState(0),
    [checking, wait] = useState(false)
  const [now, time] = useState(Date.now)
  const state = useRef({ busy, install })
  state.current = { busy, install }
  const next = useRef(0)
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
        checked(a.checked_at)
        fail('')
        if (result.view) state.current.install(result.view)
        show((old) => {
          const merge = (previous: number[] = [], more: number[]) => Array.from(new Set([...previous, ...more]))
          const changes = {
            ...a,
            comments: merge(old?.comments, a.comments),
            resolved: merge(old?.resolved, a.resolved).filter((id) => !a.reopened.includes(id)),
            reopened: merge(old?.reopened, a.reopened).filter((id) => !a.resolved.includes(id)),
            reviewers_changed: !!old?.reviewers_changed || a.reviewers_changed,
            new_iteration: a.new_iteration || old?.new_iteration,
          }
          return changes.comments.length ||
            changes.resolved.length ||
            changes.reopened.length ||
            changes.reviewers_changed ||
            changes.new_iteration
            ? changes
            : undefined
        })
      } catch (e: any) {
        if (live) fail(e.message)
      } finally {
        running = false
        if (live) wait(false)
      }
    }
    // The host also enforces the two separate minimum intervals, including
    // when multiple focus/visibility events arrive together.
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
  const status =
    busy || checking
      ? 'Refreshing'
      : pause > now
        ? 'Throttled'
        : !enabled || problem || !last
          ? 'Cached'
          : 'Live'
  const age = last ? Math.max(0, Math.floor((now - Date.parse(last)) / 1000)) : null
  return {
    status,
    notice,
    problem,
    pause,
    last,
    age,
    clear: () => show(undefined),
    failed: (message: string) => fail(message),
    updated: (v: View) => {
      checked(v.session.threads.synced_at)
      fail(v.warning || '')
      show(undefined)
      time(Date.now())
      next.current = Date.now() + cadence
    },
  }
}

export function LiveBar({
  live,
  go,
  refresh,
  details,
}: {
  live: ReturnType<typeof useLiveReview>
  go: (id: number) => void
  refresh: () => void
  details: () => void
}) {
  const a = live.notice
  const message =
    live.status === 'Throttled'
      ? `Azure requested a pause until ${new Date(live.pause).toLocaleTimeString()}`
      : live.problem
  return (
    <div className="live-bar" aria-live="polite">
      <span
        className={'live-state ' + live.status.toLowerCase()}
        title={
          message ||
          (live.last
            ? `Last successful check: ${new Date(live.last).toLocaleString()}`
            : 'No remote observation yet')
        }
      >
        <i />
        {live.status}
        {live.age != null && ` · ${live.age < 60 ? `${live.age}s` : `${Math.floor(live.age / 60)}m`} ago`}
      </span>
      {message && (
        <span title={message} className="crop red">
          {message}
        </span>
      )}
      {a && (
        <>
          {!!a.comments.length && (
            <button onClick={() => go(a.comments[0])}>
              <MessageSquare />
              {a.comments.length} new or edited
            </button>
          )}
          {!!a.resolved.length && (
            <button onClick={() => go(a.resolved[0])}>
              <CircleCheck />
              {a.resolved.length} resolved
            </button>
          )}
          {!!a.reopened.length && (
            <button onClick={() => go(a.reopened[0])}>{a.reopened.length} reopened</button>
          )}
          {a.reviewers_changed && <button onClick={details}>Reviewers or votes changed</button>}
          {a.new_iteration && (
            <button className="text-btn" onClick={refresh}>
              Load v{a.new_iteration} <ArrowUpRight />
            </button>
          )}
          <button className="small" onClick={live.clear}>
            Dismiss notice
          </button>
        </>
      )}
    </div>
  )
}
