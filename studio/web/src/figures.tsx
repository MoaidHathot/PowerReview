import { useMemo, useRef, useState } from 'react'
import { Link, TriangleAlert } from './icons'
import { useRoom } from './ui'

export type FigureData = {
  title: string
  kind: 'table' | 'bar' | 'line' | 'scatter'
  columns: string[]
  rows: string[][]
  evidence?: string | null
  basis?: 'measured' | 'estimated' | 'illustrative' | null
  note?: string | null
}

/** "1,200 ms" and "-3.5" are numbers. "v3" and "" are not. */
const numberIn = (text: string) => {
  const match = /^\s*[-−+]?\d[\d,_ ]*(?:\.\d+)?(?:e[-+]?\d+)?/i.exec(String(text ?? ''))
  return match ? Number(match[0].replace(/[,_ ]/g, '').replace('−', '-')) : NaN
}
const short = (n: number) =>
  Math.abs(n) >= 1e4 || (n && Math.abs(n) < 0.01)
    ? new Intl.NumberFormat('en-US', { notation: 'compact', maximumSignificantDigits: 3 }).format(n)
    : new Intl.NumberFormat('en-US', { maximumFractionDigits: 2 }).format(n)

type Scale = { at: (v: number) => number; ticks: number[]; log: boolean }
/** Round numbers along an axis. Values that grow by factors get an axis that does too. */
function scale(values: number[], from: number, to: number, zero: boolean): Scale {
  let min = Math.min(...values),
    max = Math.max(...values)
  if (min > 0 && max / min >= 200) {
    const a = Math.floor(Math.log10(min)),
      b = Math.max(a + 1, Math.ceil(Math.log10(max))),
      every = Math.ceil((b - a) / 6)
    return {
      log: true,
      ticks: Array.from({ length: Math.floor((b - a) / every) + 1 }, (_, i) => 10 ** (a + i * every)),
      at: (v) => from + ((Math.log10(Math.max(v, 10 ** a)) - a) / (b - a)) * (to - from),
    }
  }
  if (zero) [min, max] = [Math.min(0, min), Math.max(0, max)]
  if (min === max) [min, max] = [min - 1, max + 1]
  const rough = (max - min) / 4,
    unit = 10 ** Math.floor(Math.log10(rough)),
    step = [1, 2, 2.5, 5, 10].map((n) => n * unit).find((n) => n >= rough)!
  const low = Math.floor(min / step) * step,
    high = Math.ceil(max / step) * step
  return {
    log: false,
    ticks: Array.from(
      { length: Math.round((high - low) / step) + 1 },
      (_, i) => +(low + i * step).toPrecision(12),
    ),
    at: (v) => from + ((v - low) / (high - low)) * (to - from),
  }
}

// Series are told apart by shape as well. Not everybody sees every colour.
const dots = [
  (x: number, y: number) => <circle cx={x} cy={y} r="3.6" />,
  (x: number, y: number) => <rect x={x - 3.3} y={y - 3.3} width="6.6" height="6.6" />,
  (x: number, y: number) => <path d={`M${x} ${y - 4.6}l4.6 4.6-4.6 4.6-4.6-4.6Z`} />,
  (x: number, y: number) => <path d={`M${x} ${y - 4.4}l4.4 7.8h-8.8Z`} />,
]
const edge = { top: 20, right: 14, bottom: 40, left: 46 }

function Plot({ figure }: { figure: FigureData }) {
  const box = useRef<SVGSVGElement>(null)
  const [place, wide] = useRoom<HTMLDivElement>(560),
    high = wide < 420 ? 208 : 250
  const [near, point] = useState<number>()
  const plot = useMemo(() => {
    const names = figure.rows.map((r) => r[0]),
      xs = names.map(numberIn),
      numeric = xs.every(Number.isFinite),
      series = figure.columns
        .slice(1)
        .map((name, j) => ({ name, values: figure.rows.map((r) => numberIn(r[j + 1])) }))
    const ys = series.flatMap((s) => s.values).filter(Number.isFinite)
    if (!ys.length) return
    const right = wide - edge.right,
      bottom = high - edge.bottom
    const y = scale(ys, bottom, edge.top, true),
      x = numeric
        ? scale(xs, edge.left, right, false)
        : {
            log: false,
            ticks: [],
            at: (i: number) => edge.left + ((i + 0.5) / names.length) * (right - edge.left),
          }
    return { names, xs: numeric ? xs : names.map((_, i) => i), numeric, series, x, y, right, bottom }
  }, [figure, wide, high])
  if (!plot) return null
  const { names, xs, numeric, series, x, y, right, bottom } = plot,
    line = figure.kind === 'line'
  const follow = (e: React.PointerEvent) => {
    const rect = box.current!.getBoundingClientRect(),
      at = ((e.clientX - rect.left) / rect.width) * wide
    point(xs.reduce((best, v, i) => (Math.abs(x.at(v) - at) < Math.abs(x.at(xs[best]) - at) ? i : best), 0))
  }
  const unit = series.length === 1 ? series[0].name : /\(([^)]+)\)\s*$/.exec(series[0].name)?.[1]
  // Names are written out as long as they fit beside each other.
  const every = Math.ceil((Math.max(...names.map((n) => n.length)) * 6.4 * names.length) / (right - edge.left))
  return (
    <div className="plot" ref={place}>
      <svg
        ref={box}
        viewBox={`0 0 ${wide} ${high}`}
        height={high}
        className="glyph"
        role="img"
        aria-label={`${figure.title}. ${series.map((s) => s.name).join(', ')} by ${figure.columns[0]}.`}
        onPointerMove={follow}
        onPointerLeave={() => point(undefined)}
      >
        {y.ticks.map((t) => (
          <g key={t} className="grid">
            <line x1={edge.left} x2={right} y1={y.at(t)} y2={y.at(t)} />
            <text x={edge.left - 8} y={y.at(t) + 4} textAnchor="end">
              {short(t)}
            </text>
          </g>
        ))}
        {numeric
          ? x.ticks.map((t) => (
              <text key={t} className="tick" x={x.at(t)} y={bottom + 17} textAnchor="middle">
                {short(t)}
              </text>
            ))
          : names.map(
              (n, i) =>
                i % every === 0 && (
                  <text key={i} className="tick" x={x.at(i)} y={bottom + 17} textAnchor="middle">
                    {n.length > 18 ? n.slice(0, 17) + '…' : n}
                  </text>
                ),
            )}
        <text className="axis" x={(edge.left + right) / 2} y={high - 5} textAnchor="middle">
          {figure.columns[0]}
          {x.log && ' · log scale'}
        </text>
        {unit && (
          <text className="axis" x={edge.left - 8} y={edge.top - 4} textAnchor="start">
            {unit}
            {y.log && ' · log scale'}
          </text>
        )}
        {near != null && (
          <line className="here" x1={x.at(xs[near])} x2={x.at(xs[near])} y1={edge.top} y2={bottom} />
        )}
        {series.map((s, j) => {
          const seen = xs.flatMap((v, i) =>
            Number.isFinite(s.values[i]) ? [[x.at(v), y.at(s.values[i]), i]] : [],
          )
          return (
            <g key={s.name} data-series={j % 5}>
              {line && (
                <polyline
                  points={[...seen]
                    .sort((a, b) => a[0] - b[0])
                    .map(([a, b]) => `${a},${b}`)
                    .join(' ')}
                />
              )}
              {(!line || seen.length <= 40) &&
                seen.map(([a, b, i]) => (
                  <g key={i} className={near === i ? 'near' : undefined}>
                    {dots[j % dots.length](a, b)}
                  </g>
                ))}
            </g>
          )
        })}
      </svg>
      <div className="legend">
        {near != null ? (
          <>
            <b>{names[near]}</b>
            {series.map((s, j) => (
              <span key={s.name} data-series={j % 5}>
                <i />
                {series.length > 1 && s.name + ' '}
                {figure.rows[near][j + 1]}
              </span>
            ))}
          </>
        ) : (
          series.length > 1 &&
          series.map((s, j) => (
            <span key={s.name} data-series={j % 5}>
              <i />
              {s.name}
            </span>
          ))
        )}
      </div>
    </div>
  )
}

function Bars({ figure }: { figure: FigureData }) {
  const series = figure.columns.slice(1),
    values = figure.rows.map((r) => series.map((_, j) => numberIn(r[j + 1]))),
    max = Math.max(...values.flat().filter(Number.isFinite).map(Math.abs)) || 1
  return (
    <>
      <div className="bars">
        {figure.rows.map((r, i) => (
          <div key={i}>
            <span>{r[0]}</span>
            <div className="stack">
              {series.map((name, j) => (
                <i
                  key={j}
                  data-series={series.length > 1 ? j % 5 : undefined}
                  title={`${name}: ${r[j + 1]}`}
                  style={{ width: ((Math.abs(values[i][j]) || 0) / max) * 100 + '%' }}
                />
              ))}
            </div>
            <b>{r.slice(1).join(' · ')}</b>
          </div>
        ))}
      </div>
      {series.length > 1 && (
        <div className="legend">
          {series.map((name, j) => (
            <span key={name} data-series={j % 5}>
              <i />
              {name}
            </span>
          ))}
        </div>
      )}
    </>
  )
}

function Grid({ figure }: { figure: FigureData }) {
  const numbers = figure.columns.map((_, j) => figure.rows.every((r) => Number.isFinite(numberIn(r[j]))))
  return (
    <div className="grid-scroll">
      <table>
        <thead>
          <tr>
            {figure.columns.map((c, i) => (
              <th key={i} className={numbers[i] ? 'number' : ''}>
                {c}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {figure.rows.map((r, i) => (
            <tr key={i}>
              {r.map((v, j) => (
                <td key={j} className={numbers[j] ? 'number' : ''}>
                  {v}
                </td>
              ))}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

/** Where the numbers come from is part of the picture. A made-up example must never pass for a measurement. */
const stamps = {
  measured: ['Measured', 'ok', 'An agent measured this here. Open the evidence to see how.'],
  estimated: ['Estimated', 'wait', 'Calculated or judged by an agent, not measured.'],
  illustrative: ['Example', '', 'Made up to explain something. These aren’t real numbers.'],
} as const

export function Figure({ figure, proof }: { figure: FigureData; proof?: (evidence: string) => void }) {
  const drawn =
    figure.kind !== 'table' &&
    figure.rows.length > 1 &&
    figure.rows.some((r) => r.slice(1).some((v) => Number.isFinite(numberIn(v))))
  const [table, show] = useState(!drawn)
  const [word, tone, why] = figure.basis
    ? stamps[figure.basis]
    : ['Source missing', 'no', 'The agent called this measured, but there is no record of a measurement.']
  return (
    <figure className="exhibit figure">
      <figcaption>
        <b>{figure.title}</b>
        <span className="basis" data-tone={tone} title={why}>
          {!figure.basis && <TriangleAlert />}
          {word}
        </span>
      </figcaption>
      {drawn && !table && (figure.kind === 'bar' ? <Bars figure={figure} /> : <Plot figure={figure} />)}
      {table && <Grid figure={figure} />}
      <div className="figure-foot">
        {figure.note && <small className="grow">{figure.note}</small>}
        {!figure.note && <span className="grow" />}
        {figure.evidence && proof && (
          <button className="text-btn" onClick={() => proof(figure.evidence!)}>
            <Link />
            How it was measured
          </button>
        )}
        {drawn && (
          <button className="text-btn" aria-pressed={table} onClick={() => show(!table)}>
            {table ? 'Show chart' : 'Show numbers'}
          </button>
        )}
      </div>
    </figure>
  )
}
