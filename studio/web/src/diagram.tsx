import { useMemo, useState, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import { copyText } from './clipboard'
import { layOut, NotDrawn, type Edge, type End, type Flow, type Node, type Sequence } from './diagram-layout'
import { Braces, Copy, Expand } from './icons'
import { Modal, useRoom } from './ui'

let ruler: CanvasRenderingContext2D | null
function measure(text: string) {
  ruler ??= document.createElement('canvas').getContext('2d')
  if (!ruler) return text.length * 7
  ruler.font = `13px ${getComputedStyle(document.documentElement).getPropertyValue('--ui') || 'sans-serif'}`
  return ruler.measureText(text).width
}

function Words({ x, y, lines, className }: { x: number; y: number; lines: string[]; className?: string }) {
  return (
    <text textAnchor="middle" className={className}>
      {lines.map((line, i) => (
        <tspan key={i} x={x} y={y + (i - (lines.length - 1) / 2) * 17 + 4.5}>
          {line}
        </tspan>
      ))}
    </text>
  )
}
function outline({ x, y, w, h, shape }: Node) {
  const l = x - w / 2,
    r = x + w / 2,
    t = y - h / 2,
    b = y + h / 2
  switch (shape) {
    case 'circle':
    case 'start':
      return <circle cx={x} cy={y} r={w / 2} className={shape} />
    case 'end':
      return (
        <g className="end">
          <circle cx={x} cy={y} r={w / 2} />
          <circle cx={x} cy={y} r={w / 2 - 4} className="start" />
        </g>
      )
    case 'diamond':
      return <path d={`M${x} ${t}L${r} ${y}L${x} ${b}L${l} ${y}Z`} />
    case 'hexagon':
      return <path d={`M${l + 14} ${t}H${r - 14}L${r} ${y}L${r - 14} ${b}H${l + 14}L${l} ${y}Z`} />
    case 'slanted':
      return <path d={`M${l + 12} ${t}H${r}L${r - 12} ${b}H${l}Z`} />
    case 'flag':
      return <path d={`M${l} ${t}H${r}V${b}H${l}L${l + 10} ${y}Z`} />
    case 'store':
      return (
        <>
          <path d={`M${l} ${t + 7}V${b - 7}A${w / 2} 7 0 0 0 ${r} ${b - 7}V${t + 7}`} />
          <ellipse cx={x} cy={t + 7} rx={w / 2} ry="7" />
        </>
      )
    case 'sub':
      return (
        <>
          <rect x={l} y={t} width={w} height={h} />
          <path d={`M${l + 7} ${t}V${b}M${r - 7} ${t}V${b}`} className="open" />
        </>
      )
    default:
      return <rect x={l} y={t} width={w} height={h} rx={shape === 'pill' ? h / 2 : shape === 'round' ? 9 : 3} />
  }
}

/** Curves that leave a box the way the diagram runs. */
function way(points: [number, number][], across: boolean) {
  let d = `M${points[0]}`
  for (let i = 1; i < points.length; i++) {
    const [x0, y0] = points[i - 1],
      [x1, y1] = points[i],
      mx = (x0 + x1) / 2,
      my = (y0 + y1) / 2
    d += across ? `C${mx} ${y0} ${mx} ${y1} ${x1} ${y1}` : `C${x0} ${my} ${x1} ${my} ${x1} ${y1}`
  }
  return d
}
function Tip({ end, points }: { end: End; points: [number, number][] }) {
  if (!end) return null
  const [x, y] = points[points.length - 1],
    [a, b] = points[points.length - 2]
  // An arrow head points the way its curve arrives: along the diagram, not straight at the other box.
  const angle = (Math.atan2(y - b, x - a) * 180) / Math.PI
  return (
    <g transform={`translate(${x} ${y}) rotate(${angle})`} className="tip">
      {end === 'arrow' ? (
        <path d="M0 0L-9 -4.5V4.5Z" />
      ) : end === 'circle' ? (
        <circle cx="-4" r="4" />
      ) : (
        <path d="M-9 -4.5L0 4.5M-9 4.5L0 -4.5" className="open" />
      )}
    </g>
  )
}
function Arrow({ edge, across }: { edge: Edge; across: boolean }) {
  const loop = edge.from === edge.to,
    p = edge.points,
    straight = (a: [number, number], b: [number, number]): [number, number][] =>
      loop
        ? [a, b]
        : [across ? [b[0] - Math.sign(b[0] - a[0]), b[1]] : [b[0], b[1] - Math.sign(b[1] - a[1])], b]
  return (
    <g className="edge" data-look={edge.look}>
      <path d={loop ? `M${p[0]}C${p[1]} ${p[2]} ${p[3]}` : way(p, across)} />
      <Tip end={edge.head} points={straight(p[p.length - 2], p[p.length - 1])} />
      <Tip end={edge.tail} points={straight(p[1], p[0])} />
    </g>
  )
}

function FlowPicture({ flow }: { flow: Flow }) {
  return (
    <>
      {flow.groups.map((g) => (
        <g key={g.id} className="group">
          <rect x={g.x} y={g.y} width={g.w} height={g.h} rx="6" />
          <text x={g.x + 12} y={g.y + 19}>
            {g.title}
          </text>
        </g>
      ))}
      {flow.edges.map((e, i) => (
        <Arrow key={i} edge={e} across={flow.across} />
      ))}
      {flow.nodes.map((n) => (
        <g key={n.id} className="box" data-node={n.id}>
          {outline(n)}
          {!['start', 'end'].includes(n.shape) && (
            <Words x={n.x} y={n.y + (n.shape === 'store' ? 5 : 0)} lines={n.lines} />
          )}
        </g>
      ))}
      {flow.edges.map(
        (e, i) =>
          e.label && (
            <g key={i} className="written">
              <rect
                x={e.label.x - e.label.w / 2}
                y={e.label.y - e.label.h / 2}
                width={e.label.w}
                height={e.label.h}
                rx="3"
              />
              <Words x={e.label.x} y={e.label.y} lines={e.lines} />
            </g>
          ),
      )}
    </>
  )
}
function SequencePicture({ of }: { of: Sequence }) {
  return (
    <>
      {of.people.map((p, i) => (
        <line key={i} className="life" x1={p.x} x2={p.x} y1={p.label.y + p.label.h / 2} y2={of.bottom} />
      ))}
      {of.frames.map((f, i) => (
        <g key={i} className="frame">
          <rect x={f.x} y={f.y} width={f.w} height={f.h} rx="4" />
          {f.title && (
            <text x={f.x + 8} y={f.y + 16}>
              <tspan className="what">{f.title}</tspan> {f.note}
            </text>
          )}
          {f.splits.map((s, j) => (
            <g key={j}>
              <line x1={f.x} x2={f.x + f.w} y1={s.y} y2={s.y} />
              <text x={f.x + 8} y={s.y + 15}>
                {s.note}
              </text>
            </g>
          ))}
        </g>
      ))}
      {of.people.map((p, i) => (
        <g key={i} className="box">
          <rect
            x={p.label.x - p.label.w / 2}
            y={p.label.y - p.label.h / 2}
            width={p.label.w}
            height={p.label.h}
            rx={p.person ? p.label.h / 2 : 3}
          />
          <Words x={p.label.x} y={p.label.y} lines={p.lines} />
        </g>
      ))}
      {of.messages.map((m, i) => {
        const a = of.people[m.from].x,
          b = of.people[m.to].x,
          self = m.from === m.to,
          end: [number, number][] = self
            ? [
                [a + 20, m.y + 15],
                [a + 2, m.y + 15],
              ]
            : [
                [a, m.y],
                [b, m.y],
              ]
        return (
          <g key={i} className="edge" data-look={m.dotted ? 'dotted' : 'solid'}>
            <path d={self ? `M${a} ${m.y}H${a + 28}V${m.y + 15}H${a + 2}` : `M${a} ${m.y}H${b}`} />
            <Tip end={m.head} points={end} />
            <Words x={m.text.x} y={m.text.y} lines={m.lines} className="said" />
          </g>
        )
      })}
      {of.notes.map((n, i) => (
        <g key={i} className="aside">
          <rect x={n.x - n.w / 2} y={n.y - n.h / 2} width={n.w} height={n.h} rx="3" />
          <Words x={n.x} y={n.y} lines={n.lines} />
        </g>
      ))}
    </>
  )
}

function Picture({ drawn, label }: { drawn: Flow | Sequence; label: string }) {
  return (
    <svg
      viewBox={`0 0 ${drawn.width} ${drawn.height}`}
      style={{ width: drawn.width, minWidth: drawn.width * 0.74 }}
      className="glyph diagram"
      role="img"
      aria-label={label}
    >
      {drawn.kind === 'flow' ? <FlowPicture flow={drawn} /> : <SequencePicture of={drawn} />}
    </svg>
  )
}

/** A diagram somebody described in words. If Studio can't draw it, the words are still there. */
export function Diagram({ source }: { source: string }) {
  const [text, show] = useState(false),
    [large, open] = useState(false)
  const [place, room] = useRoom<HTMLElement>(560),
    steps = Math.floor(room / 40)
  const { drawn, problem } = useMemo(() => {
    try {
      const drawn = layOut(source, measure)
      if (drawn.kind !== 'flow' || !drawn.across || drawn.width * 0.85 < room) return { drawn }
      const down = layOut(source, measure, true)
      return { drawn: down.width < drawn.width ? down : drawn }
    } catch (e) {
      return { problem: e instanceof NotDrawn ? e.message : 'Studio couldn’t draw this diagram.' }
    }
  }, [source, steps])
  const label = drawn
    ? drawn.kind === 'flow'
      ? `Diagram: ${drawn.edges.map((e) => `${nameIn(drawn, e.from)} to ${nameIn(drawn, e.to)}${e.lines.length ? ` (${e.lines.join(' ')})` : ''}`).join(', ')}`
      : `Sequence: ${drawn.messages.map((m) => `${drawn.people[m.from].lines.join(' ')} to ${drawn.people[m.to].lines.join(' ')}: ${m.lines.join(' ')}`).join(', ')}`
    : ''
  const tools: ReactNode = (
    <>
      <button title="Copy the text of this diagram" onClick={() => void copyText(source, 'Diagram copied')}>
        <Copy />
      </button>
      {drawn && (
        <button
          title={text ? 'Show the diagram' : 'Show the text of this diagram'}
          aria-pressed={text}
          onClick={() => show(!text)}
        >
          <Braces />
        </button>
      )}
      {drawn && (
        <button title="Show this diagram large" onClick={() => open(true)}>
          <Expand />
        </button>
      )}
    </>
  )
  return (
    <figure className="drawing" ref={place} onClick={(e) => e.stopPropagation()}>
      <div className="snippet-tools">
        <b>Diagram</b>
        <span className="grow" />
        {tools}
      </div>
      {drawn && !text ? (
        <div className="drawing-scroll">
          <Picture drawn={drawn} label={label} />
        </div>
      ) : (
        <pre>
          <code>{source.trim()}</code>
        </pre>
      )}
      {problem && <small>{problem}</small>}
      {large &&
        drawn &&
        createPortal(
          <Modal title="Diagram" close={() => open(false)} wide>
            <div className="drawing-large">
              <Picture drawn={drawn} label={label} />
            </div>
          </Modal>,
          document.body,
        )}
    </figure>
  )
}
const nameIn = (flow: Flow, id: string) => flow.nodes.find((n) => n.id === id)?.lines.join(' ') || id
