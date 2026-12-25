import { useRef, useState } from 'react'
import { followDrag } from './drag'

export type VersionMark = { id: number; discussions: number; ai?: 'full' | 'partial' }
type Pick = (from: number | undefined, to: number | undefined) => void

/** The life of a pull request as a scale. A click shows one version against its
 * base; dragging across the scale compares two versions. */
function Scale({
  versions,
  latest,
  newest,
  from,
  to,
  seen,
  pick,
}: {
  versions: VersionMark[]
  latest: number
  newest?: number
  from?: number
  to?: number
  seen?: number
  pick: Pick
}) {
  const track = useRef<HTMLDivElement>(null)
  const [span, drag] = useState<[number, number]>()
  const [hover, point] = useState<number>()
  const last = Math.max(newest ?? 0, latest)
  const at = (id: number) => ((id - 1) / (last - 1)) * 100
  const idAt = (x: number) => {
    const box = track.current!.getBoundingClientRect()
    return Math.max(1, Math.min(latest, Math.round(((x - box.left) / Math.max(1, box.width)) * (last - 1)) + 1))
  }
  const shown: [number, number] = span ?? [from ?? 0, to ?? latest]
  const [a, b] = [Math.min(...shown), Math.max(...shown)]
  const marks = new Map(versions.map((v) => [v.id, v]))
  const most = Math.max(1, ...versions.map((v) => v.discussions))
  const step = last > 60 ? 20 : last > 24 ? 10 : 5
  const about = hover ? marks.get(hover) : undefined
  function begin(e: React.PointerEvent) {
    if (e.button !== 0) return
    e.preventDefault()
    const start = idAt(e.clientX)
    let end = start
    drag([start, start])
    followDrag(
      e,
      (x) => {
        end = idAt(x)
        drag([start, end])
      },
      () => {
        drag(undefined)
        const [low, high] = [Math.min(start, end), Math.max(start, end)]
        pick(low === high ? undefined : low, high === latest ? undefined : high)
      },
    )
  }
  return (
    <div
      className="ruler"
      ref={track}
      role="group"
      aria-label="Versions"
      style={{ maxWidth: `${(last - 1) * 74}px` }}
      onPointerDown={begin}
      onPointerMove={(e) => point(idAt(e.clientX))}
      onPointerLeave={() => point(undefined)}
      title={
        hover
          ? `v${hover}${about?.ai ? (about.ai === 'full' ? ' · AI reviewed' : ' · partly AI reviewed') : ''}${about?.discussions ? ` · ${about.discussions} ${about.discussions === 1 ? 'discussion' : 'discussions'} started` : ''}\nClick to view · Drag to compare`
          : undefined
      }
    >
      {seen != null && seen < latest && !from && !to && !span && (
        <i className="ruler-unread" style={{ left: `${at(seen)}%`, width: `${at(latest) - at(seen)}%` }} />
      )}
      {(a > 0 || span) && (
        <i
          className="ruler-range"
          style={{ left: `${at(Math.max(1, a))}%`, width: `${at(b) - at(Math.max(1, a))}%` }}
        />
      )}
      {Array.from({ length: last }, (_, i) => i + 1).map((id) => {
        const mark = marks.get(id),
          major = id === 1 || id === last || id === b || id % step === 0,
          crowded = id !== last && id !== b && (last - id < step * 0.45 || Math.abs(b - id) < step * 0.45)
        return (
          <span
            key={id}
            className={
              'tick' + (major ? ' major' : '') + (id > latest ? ' ahead' : '') + (id === b ? ' now' : '')
            }
            style={{ left: `${at(id)}%` }}
          >
            {!!mark?.discussions && (
              <i className="talk" style={{ height: `${3 + Math.round((mark.discussions / most) * 7)}px` }} />
            )}
            {mark?.ai && <i className={'read ' + mark.ai} />}
            {major && !crowded && <b>{id === b || id === last ? `v${id}` : id}</b>}
          </span>
        )
      })}
      <span className="needle" style={{ left: `${at(b)}%` }} />
    </div>
  )
}

/** Which two versions are on screen. The scale shows the history at a glance;
 * the lists say the same thing exactly and work from the keyboard. */
export function Versions({
  ids,
  marks,
  current,
  newer,
  from,
  to,
  seen,
  pick,
}: {
  ids: number[]
  marks: VersionMark[]
  current: number
  newer?: number
  from?: number
  to?: number
  seen?: number
  pick: Pick
}) {
  return (
    <div className="versions">
      <select
        aria-label="Base iteration"
        title="Compare from"
        value={from || ''}
        onChange={(e) => pick(+e.target.value || undefined, to)}
      >
        <option value="">Base</option>
        {ids
          .filter((id) => id < (to || current))
          .map((id) => (
            <option key={id} value={id}>
              v{id}
            </option>
          ))}
      </select>
      <span className="subtle">→</span>
      <select
        aria-label="Destination iteration"
        title="Compare to"
        value={to || ''}
        onChange={(e) => {
          const next = +e.target.value || undefined
          pick(from && from >= (next || current) ? undefined : from, next)
        }}
      >
        <option value="">
          v{current} · {newer ? 'loaded' : 'latest'}
        </option>
        {ids
          .filter((id) => id !== current)
          .map((id) => (
            <option key={id} value={id}>
              v{id}
            </option>
          ))}
      </select>
      {Math.max(current, newer ?? 0) > 1 && (
        <Scale versions={marks} latest={current} newest={newer} from={from} to={to} seen={seen} pick={pick} />
      )}
    </div>
  )
}
