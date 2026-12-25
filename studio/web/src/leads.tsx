import { useEffect, useRef, type RefObject } from 'react'
import { lines, tone } from './annotations'
import type { Comment } from './api'
import { ArrowDown, ArrowUp, FileText } from './icons'
import { paneFor, type Box } from './surfaces'

const clamp = (value: number, low: number, high: number) => Math.max(low, Math.min(value, Math.max(low, high)))

// Leave the card, run along the gap between the panes and turn into the empty
// space after the passage, so the line never crosses the words it points at.
function route(from: { x: number; y: number }, gap: number, to: { x: number; y: number }) {
  const rise = to.y - from.y
  if (Math.abs(rise) < 3) return `M${from.x},${from.y}H${to.x}`
  const s = Math.sign(rise),
    r = Math.min(7, Math.abs(rise) / 2, Math.max(0, from.x - gap), Math.max(0, gap - to.x))
  return `M${from.x},${from.y}H${gap + r}Q${gap},${from.y} ${gap},${from.y + s * r}V${to.y - s * r}Q${gap},${to.y} ${gap - r},${to.y}H${to.x}`
}

/** Ties a comment in the panel to its words while either one is under the
 * pointer. When the words are out of sight, the line ends in a marker that says
 * which way they are. */
export function Leads({
  root,
  comments,
  fileName,
}: {
  root: RefObject<HTMLElement | null>
  comments: Comment[]
  fileName: (path: string) => string
}) {
  const layer = useRef<HTMLDivElement>(null)
  const latest = useRef(comments)
  latest.current = comments
  const ids = comments.map((c) => c.id).join('\n')
  useEffect(() => {
    if (!ids) return
    let frame = 0
    const trace = () => {
      frame = requestAnimationFrame(trace)
      const host = layer.current,
        list = root.current?.querySelector<HTMLElement>('.inspector .comments')
      if (!host || !list || !root.current) return
      const view = list.getBoundingClientRect(),
        gap = list.closest('.inspector')!.getBoundingClientRect().left - 4
      for (const c of latest.current) {
        const key = CSS.escape(c.id)
        const line = host.querySelector<SVGGElement>(`[data-lead="${key}"]`),
          sign = host.querySelector<HTMLElement>(`[data-sign="${key}"]`),
          card = list.querySelector<HTMLElement>(`[data-comment="${key}"]`)
        if (!line || !sign) continue
        const box = card?.getBoundingClientRect()
        let path = '',
          where = '',
          tip: { x: number; y: number } | undefined
        if (box && box.bottom > view.top + 12 && box.top < view.bottom - 12) {
          const from = { x: box.left, y: clamp(box.top + 28, view.top + 10, view.bottom - 10) }
          const place = paneFor(root.current, box, c)
          let end = place?.pane.end(c),
            field: Box | undefined = place?.box
          if (!place) {
            // Its file is further along this scroll, or not open at all.
            const block = root.current.querySelector(`[data-stream-file="${CSS.escape(c.file || '')}"]`),
              viewer = root.current.querySelector('.editor-host')?.getBoundingClientRect(),
              at = block?.getBoundingClientRect()
            field = viewer
            if (at && viewer) end = { x: viewer.right, y: at.bottom < viewer.top + 60 ? -1e6 : 1e6 }
          }
          if (field) {
            where = !end
              ? 'file'
              : end.y < field.top + 4
                ? 'above'
                : end.y > field.bottom - 6
                  ? 'below'
                  : 'here'
            if (where === 'here') tip = { x: clamp(end!.x + 9, field.left + 20, field.right - 12), y: end!.y }
            else {
              const y =
                where === 'file'
                  ? clamp(from.y, field.top + 18, field.bottom - 18)
                  : where === 'above'
                    ? field.top + 20
                    : field.bottom - 20
              const left = field.right - 22 - sign.offsetWidth
              sign.style.transform = `translate(${Math.round(left)}px, ${Math.round(y - 12)}px)`
              tip = { x: left + sign.offsetWidth, y }
            }
            path = route(from, gap, tip)
          }
        }
        if (sign.dataset.where !== where) sign.dataset.where = where
        const [halo, stroke, dot] = line.children
        for (const p of [halo, stroke]) p.setAttribute('d', path)
        dot.setAttribute('r', where === 'here' ? '3.5' : '0')
        if (tip) {
          dot.setAttribute('cx', String(tip.x))
          dot.setAttribute('cy', String(tip.y))
        }
      }
    }
    trace()
    return () => cancelAnimationFrame(frame)
  }, [ids])
  if (!comments.length) return null
  return (
    <div className="leads" ref={layer} aria-hidden="true">
      <svg>
        {comments.map((c) => (
          <g key={c.id} data-lead={c.id} data-tone={tone(c)}>
            <path className="halo" />
            <path className="tail" />
            <circle />
          </g>
        ))}
      </svg>
      {comments.map((c) => (
        <span key={c.id} className="lead-sign" data-sign={c.id} data-tone={tone(c)}>
          <ArrowUp className="up" />
          <ArrowDown className="down" />
          <FileText className="elsewhere" />
          <i>{c.file && fileName(c.file)}</i> {lines(c)}
        </span>
      ))}
    </div>
  )
}
