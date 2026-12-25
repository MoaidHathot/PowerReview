import { useEffect, useRef, type ReactNode, type RefObject } from 'react'
import { ArrowDown, ArrowUp, Grip, PanelRight } from './icons'
import type { Comment } from './api'
import { lines, tone } from './annotations'
import { followDrag } from './drag'
import type { Point } from './layout'
import { paneFor, type Box } from './surfaces'

const clamp = (value: number, low: number, high: number) => Math.max(low, Math.min(value, Math.max(low, high)))

// Leave the marker, run down the empty column beside the text, then turn into
// the note. A diagonal across the page would cover the words being discussed.
function tail(from: { x: number; y: number }, spine: number, note: Box) {
  if (from.x > note.left - 4 && from.x < note.right + 4 && from.y > note.top && from.y < note.bottom) return
  const right = note.left > from.x,
    edge = right ? note.left : note.right,
    y = clamp(from.y, note.top + 18, note.bottom - 18)
  const s = Math.sign(y - from.y),
    turn = right ? Math.min(spine, edge - 10) : spine,
    r = Math.min(7, Math.abs(y - from.y) / 2)
  const path =
    Math.abs(y - from.y) < 3
      ? `M${from.x},${y}H${edge}`
      : `M${from.x},${from.y}H${turn - r}Q${turn},${from.y} ${turn},${from.y + s * r}V${y - s * r}Q${turn},${y} ${turn + (right ? r : -r)},${y}H${edge}`
  return { path, edge, y }
}

/** Comments lifted off the side panel. A note follows its line: it leaves with
 * the line and returns with it, unless the reader pins it in view. A note that
 * was just lifted stays until its line has been on screen once. */
export function Notes({
  root,
  notes,
  pinned,
  lifted,
  go,
  children,
}: {
  root: RefObject<HTMLElement | null>
  notes: { comment: Comment; at: Point }[]
  pinned: Set<string>
  lifted: RefObject<Set<string>>
  go: (c: Comment) => void
  children: (c: Comment) => ReactNode
}) {
  const layer = useRef<HTMLDivElement>(null)
  const latest = useRef({ notes, pinned })
  latest.current = { notes, pinned }
  const ids = notes.map((n) => n.comment.id).join('\n')
  useEffect(() => {
    if (!notes.length) return
    let frame = 0
    const trace = () => {
      frame = requestAnimationFrame(trace)
      const host = layer.current
      if (!host || !root.current) return
      const stacked = new Map<string, number>()
      for (const { comment: c } of latest.current.notes) {
        const key = CSS.escape(c.id)
        const note = host.querySelector<HTMLElement>(`[data-note="${key}"]`),
          line = host.querySelector<SVGGElement>(`[data-tail="${key}"]`),
          chip = host.querySelector<HTMLElement>(`[data-chip="${key}"]`)
        if (!note || !line || !chip) continue
        const box = note.getBoundingClientRect(),
          place = c.start && (!c.stale || c.atOrigin) ? paneFor(root.current, box, c) : undefined,
          anchor = place?.pane.anchor(c)
        let where = 'free',
          drawn: ReturnType<typeof tail>
        if (place && anchor) {
          const { top, bottom, left } = place.box
          where = anchor.y < top + 4 ? 'above' : anchor.y > bottom - 12 ? 'below' : 'here'
          const from =
            where === 'here'
              ? anchor
              : { x: Math.max(left + 14, anchor.x), y: where === 'above' ? top + 15 : bottom - 15 }
          if (where !== 'here') {
            const edge = `${where}:${Math.round(left)}`,
              n = stacked.get(edge) ?? 0
            stacked.set(edge, n + 1)
            chip.style.transform = `translate(${Math.round(left + 6 + n * 58)}px, ${Math.round(from.y - 11)}px)`
          }
          // Never take away a note somebody is writing in.
          const writing =
            note.contains(document.activeElement) && !!document.activeElement?.closest('.composer')
          if (where === 'here') lifted.current.delete(c.id)
          const stays =
            where === 'here' || latest.current.pinned.has(c.id) || lifted.current.has(c.id) || writing
          if (!stays) where += ' gone'
          else
            drawn = tail(
              where === 'here' ? from : { ...from, x: from.x + 40 },
              Math.max(place.pane.spine(), from.x + 12),
              box,
            )
        }
        if (note.dataset.where !== where) note.dataset.where = where
        if (chip.dataset.where !== where) chip.dataset.where = where
        const [halo, path] = line.children,
          dot = line.lastElementChild!
        for (const p of [halo, path]) p.setAttribute('d', drawn?.path ?? '')
        dot.setAttribute('r', drawn ? '3' : '0')
        if (drawn) {
          dot.setAttribute('cx', String(drawn.edge))
          dot.setAttribute('cy', String(drawn.y))
        }
      }
    }
    trace()
    return () => cancelAnimationFrame(frame)
  }, [ids])
  if (!notes.length) return null
  return (
    <div className="notes" ref={layer}>
      <svg aria-hidden="true">
        {notes.map(({ comment: c }) => (
          <g key={c.id} data-tail={c.id} data-tone={tone(c)}>
            <path className="halo" />
            <path className="tail" />
            <circle />
          </g>
        ))}
      </svg>
      {notes.map(({ comment: c }) => (
        <button
          key={c.id}
          className="edge-chip"
          data-chip={c.id}
          data-tone={tone(c)}
          title={`Go to ${lines(c)} · ${c.author}`}
          onClick={() => go(c)}
        >
          <ArrowUp className="up" />
          <ArrowDown className="down" />
          {c.ordinal ?? lines(c)}
        </button>
      ))}
      {notes.map(({ comment: c, at: [rx, ry] }) => {
        const x = Math.max(6, rx * (window.innerWidth - 348)),
          y = 98 + ry * (window.innerHeight - 243)
        return (
          <div
            key={c.id}
            className="floating-note"
            data-note={c.id}
            style={{
              left: `min(${x}px, 100vw - 350px)`,
              top: `min(${y}px, 100vh - 135px)`,
              maxHeight: `min(62vh, max(127px, 100vh - ${y + 8}px))`,
              maxWidth: `min(610px, max(340px, 100vw - ${x + 8}px))`,
            }}
          >
            {children(c)}
          </div>
        )
      })}
    </div>
  )
}

/** A movable stack of every matching comment. It belongs to no single line, so it stays put. */
export function FloatingStack({
  close,
  children,
  at,
  moved,
}: {
  close: () => void
  children: ReactNode
  at?: Point
  moved: (point: Point) => void
}) {
  const pos = {
    left: Math.min(window.innerWidth - 360, at?.[0] ?? Math.max(6, window.innerWidth * 0.5 - 185)),
    top: Math.min(window.innerHeight - 120, at?.[1] ?? 145),
  }
  return (
    <section
      className="float-stack"
      style={{
        left: `min(${pos.left}px, 100vw - 360px)`,
        top: `min(${pos.top}px, 100vh - 155px)`,
        maxHeight: `min(71vh, max(148px, 100vh - ${pos.top + 7}px))`,
      }}
    >
      <div
        className="stack-head"
        onPointerDown={(e) => {
          if (e.button !== 0 || (e.target as HTMLElement).closest('button')) return
          e.preventDefault()
          const bounds = e.currentTarget.parentElement!.getBoundingClientRect(),
            dx = e.clientX - bounds.left,
            dy = e.clientY - bounds.top
          followDrag(e, (x, y) =>
            moved([clamp(x - dx, 0, window.innerWidth - 360), clamp(y - dy, 46, window.innerHeight - 120)]),
          )
        }}
      >
        <Grip /> Floating comments <span className="grow" />
        <button className="text-btn" onClick={close}>
          <PanelRight />
          Return all
        </button>
      </div>
      <div className="scroll">{children}</div>
    </section>
  )
}
