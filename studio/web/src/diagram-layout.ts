// The part of Mermaid that agents and people use most: flowcharts, state diagrams and sequences. Everything is laid
// out here, without a library, and anything this doesn't know is shown as the text it is.

export type Shape =
  | 'box'
  | 'round'
  | 'pill'
  | 'circle'
  | 'diamond'
  | 'hexagon'
  | 'store'
  | 'sub'
  | 'flag'
  | 'slanted'
  | 'start'
  | 'end'
export type Place = { x: number; y: number; w: number; h: number }
export type Node = Place & { id: string; lines: string[]; shape: Shape; group?: string }
export type End = 'arrow' | 'cross' | 'circle' | undefined
export type Edge = {
  from: string
  to: string
  lines: string[]
  look: 'solid' | 'dotted' | 'thick' | 'hidden'
  head: End
  tail: End
  /** Where it runs, from one box to the other. */
  points: [number, number][]
  label?: Place
}
export type Group = Place & { id: string; title: string; parent?: string }
export type Flow = {
  kind: 'flow'
  nodes: Node[]
  edges: Edge[]
  groups: Group[]
  across: boolean
  width: number
  height: number
}

export type Line = { x: number; label: Place; lines: string[]; person: boolean }
export type Message = {
  from: number
  to: number
  y: number
  lines: string[]
  dotted: boolean
  head: End
  text: Place
}
export type Frame = Place & { title: string; note: string; splits: { y: number; note: string }[] }
export type Sequence = {
  kind: 'sequence'
  people: Line[]
  messages: Message[]
  notes: (Place & { lines: string[] })[]
  frames: Frame[]
  bottom: number
  width: number
  height: number
}

export class NotDrawn extends Error {}

type Measure = (text: string) => number
const lineHeight = 17,
  mostNodes = 70

/** Labels can hold line breaks, HTML and icon names. Only the words matter here. */
function words(text: string) {
  return text
    .trim()
    .replace(/^"([\s\S]*)"$/, '$1')
    .replace(/^`([\s\S]*)`$/, '$1')
    .replace(/<br\s*\/?>|\\n/gi, '\n')
    .replace(/<\/?[a-z][^>]*>/gi, '')
    .replace(/\bfa[bsrl]?:fa-[\w-]+\s*/g, '')
    .replace(/#(quot|amp|lt|gt|nbsp|(\d+));/g, (_, name, code) =>
      code ? String.fromCodePoint(+code) : ({ quot: '"', amp: '&', lt: '<', gt: '>', nbsp: ' ' } as any)[name],
    )
    .replace(
      /&(quot|amp|lt|gt|nbsp);/g,
      (_, name) => ({ quot: '"', amp: '&', lt: '<', gt: '>', nbsp: ' ' })[name as 'amp']!,
    )
    .replace(/\*\*|__/g, '')
    .trim()
}
function wrap(text: string, most: number, measure: Measure) {
  const lines: string[] = []
  for (const part of text.split('\n')) {
    let line = ''
    for (const word of part.split(/\s+/)) {
      const longer = line ? line + ' ' + word : word
      if (line && measure(longer) > most) {
        lines.push(line)
        line = word
      } else line = longer
    }
    lines.push(line)
  }
  return lines.filter((l, i) => l || (i > 0 && i < lines.length - 1)).slice(0, 8)
}
const sized = (lines: string[], measure: Measure) => ({
  w: Math.max(0, ...lines.map(measure)),
  h: lines.length * lineHeight,
})

/** @param upright There is little room beside each other, so the diagram runs down instead. */
export function layOut(source: string, measure: Measure, upright = false): Flow | Sequence {
  const lines = source
    .replace(/^---\n[\s\S]*?\n---\n/, '')
    .replace(/%%\{[\s\S]*?\}%%/g, '')
    .split(/\r?\n/)
    .map((l) => l.replace(/(^|\s)%%.*$/, '').trim())
    .filter(Boolean)
  const head = lines.shift() ?? '',
    turned = (way: string) => (upright && (way === 'LR' || way === 'RL') ? 'TB' : way)
  if (/^sequenceDiagram\b/.test(head)) return sequence(lines, measure)
  const flow = /^(?:flowchart|graph)\b[\w-]*\s*(TB|TD|BT|LR|RL)?\s*;?\s*(.*)$/.exec(head)
  if (flow)
    return arrange(readFlow(flow[2] ? [flow[2], ...lines] : lines, measure), turned(flow[1] ?? 'TB'), measure)
  if (/^stateDiagram(-v2)?\b/.test(head)) {
    const { graph, way } = readStates(lines, measure)
    return arrange(graph, turned(way), measure)
  }
  throw new NotDrawn(
    `Studio draws flowcharts, sequences and state diagrams, not “${head.split(/\s/)[0] || 'this'}”.`,
  )
}

type Graph = { nodes: Map<string, Node>; edges: Edge[]; groups: Map<string, Group> }
const openings: [string, string[], Shape][] = [
  ['(((', [')))'], 'circle'],
  ['((', ['))'], 'circle'],
  ['([', ['])'], 'pill'],
  ['[[', [']]'], 'sub'],
  ['[(', [')]'], 'store'],
  ['[/', ['/]', '\\]'], 'slanted'],
  ['[\\', ['\\]', '/]'], 'slanted'],
  ['{{', ['}}'], 'hexagon'],
  ['[', [']'], 'box'],
  ['(', [')'], 'round'],
  ['{', ['}'], 'diamond'],
  ['>', [']'], 'flag'],
]
const ends: Record<string, End> = { '>': 'arrow', '<': 'arrow', x: 'cross', o: 'circle' }

function blank(): Graph {
  return { nodes: new Map(), edges: [], groups: new Map() }
}
function node(g: Graph, id: string, measure: Measure, text?: string, shape?: Shape, group?: string) {
  let n = g.nodes.get(id)
  if (!n) {
    if (g.nodes.size >= mostNodes) throw new NotDrawn('This diagram is too large to be drawn here.')
    g.nodes.set(id, (n = { id, lines: [], shape: 'box', x: 0, y: 0, w: 0, h: 0 }))
    if (text === undefined) text = id
  }
  if (group && !n.group) n.group = group
  if (shape) n.shape = shape
  if (text !== undefined) n.lines = wrap(words(text), 190, measure)
  const { w, h } = sized(n.lines, measure)
  ;[n.w, n.h] =
    n.shape === 'diamond'
      ? [w + h + 34, h + w * 0.28 + 26]
      : n.shape === 'circle'
        ? [Math.max(w, h) + 22, Math.max(w, h) + 22]
        : n.shape === 'start' || n.shape === 'end'
          ? [16, 16]
          : [
              w + (n.shape === 'hexagon' || n.shape === 'slanted' ? 46 : n.shape === 'sub' ? 40 : 28),
              h + (n.shape === 'store' ? 30 : 18),
            ]
  return n
}
function edge(
  g: Graph,
  from: string,
  to: string,
  more: Partial<Edge>,
  text: string | undefined,
  measure: Measure,
) {
  if (g.edges.length >= mostNodes * 2) throw new NotDrawn('This diagram is too large to be drawn here.')
  g.edges.push({
    from,
    to,
    look: 'solid',
    head: 'arrow',
    tail: undefined,
    points: [],
    ...more,
    lines: text?.trim() ? wrap(words(text), 150, measure) : [],
  })
}

function readFlow(lines: string[], measure: Measure): Graph {
  const g = blank(),
    open: string[] = []
  for (const whole of lines)
    for (const line of splitStatements(whole)) {
      if (/^(classDef|class|style|linkStyle|click|direction|accTitle|accDescr)\b/.test(line)) continue
      const sub = /^subgraph\b\s*(.*)$/.exec(line)
      if (sub) {
        const named = /^([\w.-]+)\s*\[([\s\S]*)\]$/.exec(sub[1].trim())
        const id = named?.[1] ?? (words(sub[1]) || `group${g.groups.size}`)
        g.groups.set(id, {
          id,
          title: words(named?.[2] ?? sub[1]),
          parent: open.at(-1),
          x: 0,
          y: 0,
          w: 0,
          h: 0,
        })
        open.push(id)
        continue
      }
      if (/^end\b/.test(line)) {
        open.pop()
        continue
      }
      statement(g, line, open.at(-1), measure)
    }
  // An arrow to a whole group ends at its nearest box.
  for (const e of g.edges)
    for (const side of ['from', 'to'] as const)
      if (g.groups.has(e[side]) && !members(g, e[side]).includes(e[side])) {
        const inside = members(g, e[side])
        g.nodes.delete(e[side])
        if (inside.length) e[side] = side === 'to' ? inside[0] : inside[inside.length - 1]
      }
  g.edges = g.edges.filter((e) => g.nodes.has(e.from) && g.nodes.has(e.to))
  if (!g.nodes.size) throw new NotDrawn('There is nothing to draw in this diagram.')
  return g
}
function members(g: Graph, group: string): string[] {
  return [...g.nodes.values()]
    .filter((n) => {
      for (let at = n.group; at; at = g.groups.get(at)?.parent) if (at === group) return true
      return false
    })
    .map((n) => n.id)
}
/** A semicolon ends a statement, unless it is part of a label. */
function splitStatements(line: string) {
  const parts: string[] = []
  let quoted = false,
    from = 0
  for (let i = 0; i < line.length; i++) {
    if (line[i] === '"') quoted = !quoted
    if (line[i] === ';' && !quoted && !/[#&]\w+$/.test(line.slice(from, i))) {
      parts.push(line.slice(from, i))
      from = i + 1
    }
  }
  return [...parts, line.slice(from)].map((p) => p.trim()).filter(Boolean)
}

function statement(g: Graph, line: string, group: string | undefined, measure: Measure) {
  let rest = line,
    before: string[] | undefined,
    link: { more: Partial<Edge>; text?: string } | undefined
  while (rest) {
    const here: string[] = []
    do {
      rest = rest.replace(/^\s*&?\s*/, '')
      const id = /^[\p{L}\p{N}_$@.\/*]+(?:-(?=[\p{L}\p{N}_])[\p{L}\p{N}_.]+)*/u.exec(rest)?.[0]
      if (!id) throw new NotDrawn(`Studio couldn’t read “${line}”.`)
      rest = rest.slice(id.length)
      let text: string | undefined, shape: Shape | undefined
      const opened = openings.find(([open]) => rest.startsWith(open))
      if (opened) {
        const body = rest.slice(opened[0].length),
          quoted = /^\s*"([^"]*)"\s*/.exec(body)
        const from = quoted ? quoted[0].length : 0,
          close = opened[1]
            .map((c) => [body.indexOf(c, from), c] as const)
            .filter(([at]) => at >= 0)
            .sort((a, b) => a[0] - b[0])[0]
        if (!close) throw new NotDrawn(`A box isn’t closed in “${line}”.`)
        text = quoted ? quoted[1] : body.slice(0, close[0])
        shape = opened[2]
        rest = body.slice(close[0] + close[1].length)
      }
      rest = rest.replace(/^:::[\w-]+/, '')
      node(g, id, measure, text, shape, group)
      here.push(id)
    } while (/^\s*&/.test(rest))
    if (before && link)
      for (const a of before) for (const b of here) edge(g, a, b, link.more, link.text, measure)
    rest = rest.trim()
    if (!rest) return
    const piped = /^(<|[ox](?=[-=]))?(~~~|--+|==+|-\.+-)([>ox](?=\s|\|))?\s*\|([^|]*)\|/.exec(rest),
      inline = /^(<|[ox](?=[-=]))?(--|==|-\.)\s*([^\s\-=.>|][^>|]*?)\s*(--+|==+|\.+-)([>ox](?=\s|$))?/.exec(
        rest,
      ),
      plain = /^(<|[ox](?=[-=]))?(~~~|--+|==+|-\.+-)([>ox](?=\s|$)|>)?/.exec(rest)
    const found = piped ?? inline ?? plain
    if (!found) throw new NotDrawn(`Studio couldn’t read “${line}”.`)
    const line_ = found[2]
    link = {
      more: {
        look: line_.startsWith('=')
          ? 'thick'
          : line_.startsWith('-.')
            ? 'dotted'
            : line_ === '~~~'
              ? 'hidden'
              : 'solid',
        head: ends[(found === inline ? found[5] : found[3]) ?? ''],
        tail: ends[found[1] ?? ''],
      },
      text: found === piped ? found[4] : found === inline ? found[3] : undefined,
    }
    rest = rest.slice(found[0].length)
    before = here
  }
}

function readStates(lines: string[], measure: Measure) {
  const g = blank(),
    open: string[] = []
  let way = 'TB',
    note = false
  const state = (id: string, side: 'from' | 'to') => {
    const group = open.at(-1)
    if (id === '[*]')
      return node(g, `${side}:${group ?? ''}`, measure, '', side === 'from' ? 'start' : 'end', group).id
    if (g.groups.has(id)) return id
    return node(g, id, measure, undefined, g.nodes.has(id) ? undefined : 'round', group).id
  }
  for (const line of lines) {
    if (note) {
      note = !/^end note\b/.test(line)
      continue
    }
    let match: RegExpExecArray | null
    if ((match = /^direction\s+(TB|BT|LR|RL)/.exec(line))) way = open.length ? way : match[1]
    else if (/^note\b/.test(line)) note = !line.includes(':')
    else if (/^(hide|scale|classDef|class|style|accTitle|accDescr|--)/.test(line)) continue
    else if (line === '}') open.pop()
    else if ((match = /^state\s+(?:"([^"]*)"\s+as\s+)?([\w-]+)\s*(<<\w+>>)?\s*(\{)?$/.exec(line))) {
      const [, text, id, special, body] = match
      if (body) {
        g.groups.set(id, { id, title: words(text ?? id), parent: open.at(-1), x: 0, y: 0, w: 0, h: 0 })
        open.push(id)
      } else
        node(
          g,
          id,
          measure,
          special ? '' : (text ?? id),
          special === '<<choice>>' ? 'diamond' : 'round',
          open.at(-1),
        )
    } else if ((match = /^(\[\*\]|[\w-]+)\s*-->\s*(\[\*\]|[\w-]+)\s*(?::\s*(.*))?$/.exec(line)))
      edge(g, state(match[1], 'from'), state(match[2], 'to'), {}, match[3], measure)
    else if ((match = /^([\w-]+)\s*:\s*(.*)$/.exec(line)))
      node(g, match[1], measure, match[2], 'round', open.at(-1))
    else if (/^[\w-]+$/.test(line)) state(line, 'from')
    else throw new NotDrawn(`Studio couldn’t read “${line}”.`)
  }
  for (const e of g.edges)
    for (const side of ['from', 'to'] as const) {
      const inside = g.groups.has(e[side]) ? members(g, e[side]) : []
      if (inside.length) e[side] = side === 'to' ? inside[0] : inside[inside.length - 1]
    }
  g.edges = g.edges.filter((e) => g.nodes.has(e.from) && g.nodes.has(e.to))
  if (!g.nodes.size) throw new NotDrawn('There is nothing to draw in this diagram.')
  return { graph: g, way }
}

type Slot = {
  id: string
  rank: number
  at: number
  pos: number
  size: number
  depth: number
  group?: string
  node?: Node
  /** The arrow whose words stand here. */
  says?: Edge
  up: Slot[]
  down: Slot[]
}

/** Layers from the first box to the last. Within a layer, boxes move to where their neighbours are. */
function arrange(g: Graph, way: string, measure: Measure): Flow {
  const across = way === 'LR' || way === 'RL',
    nodes = [...g.nodes.values()]
  const slots = new Map<string, Slot>(
    nodes.map((n) => [
      n.id,
      {
        id: n.id,
        rank: 0,
        at: 0,
        pos: 0,
        size: across ? n.h : n.w,
        depth: across ? n.w : n.h,
        group: n.group,
        node: n,
        up: [],
        down: [],
      },
    ]),
  )
  // An arrow that closes a circle points back. It is laid out the other way round and drawn as it was meant.
  const out = new Map<string, Edge[]>()
  for (const e of g.edges) if (e.from !== e.to) out.set(e.from, [...(out.get(e.from) ?? []), e])
  const state = new Map<string, 1 | 2>(),
    back = new Set<Edge>(),
    order: string[] = []
  const visit = (id: string) => {
    state.set(id, 1)
    for (const e of out.get(id) ?? []) {
      if (state.get(e.to) === 1) back.add(e)
      else if (!state.has(e.to)) visit(e.to)
    }
    state.set(id, 2)
    order.unshift(id)
  }
  const entered = new Set(g.edges.filter((e) => e.from !== e.to).map((e) => e.to))
  for (const n of nodes) if (!entered.has(n.id) && !state.has(n.id)) visit(n.id)
  for (const n of nodes) if (!state.has(n.id)) visit(n.id)
  const links = g.edges
    .filter((e) => e.from !== e.to)
    .map((e) => ({ e, a: slots.get(back.has(e) ? e.to : e.from)!, b: slots.get(back.has(e) ? e.from : e.to)! }))
  // Words on an arrow get a layer between those of the boxes, so they keep apart the way boxes do.
  const step = links.some(({ e }) => e.lines.length) ? 2 : 1
  const position = new Map(order.map((id, i) => [id, i]))
  for (const { a, b } of [...links].sort((x, y) => position.get(x.a.id)! - position.get(y.a.id)!))
    b.rank = Math.max(b.rank, a.rank + step)
  // Whatever only leads somewhere stands right before it.
  for (const s of slots.values()) {
    const next = links.filter((l) => l.a === s)
    if (next.length && !links.some((l) => l.b === s)) s.rank = Math.min(...next.map((l) => l.b.rank)) - step
  }

  const layers: Slot[][] = []
  const put = (s: Slot) => (layers[s.rank] ??= []).push(s)
  for (const id of order) put(slots.get(id)!)
  const routes = links.map(({ e, a, b }) => {
    const via: Slot[] = []
    let last = a
    const middle = (a.rank + b.rank) / 2,
      words = (middle - a.rank) % 2 ? middle : middle - 1
    for (let rank = a.rank + 1; rank < b.rank; rank++) {
      const said = e.lines.length > 0 && rank === words ? sized(e.lines, measure) : undefined
      const bend: Slot = {
        id: `${e.from}>${e.to}@${rank}`,
        rank,
        at: 0,
        pos: 0,
        size: said ? (across ? said.h + 4 : said.w + 10) : 6,
        depth: said ? (across ? said.w + 12 : said.h + 4) : 0,
        group: a.group === b.group ? a.group : undefined,
        says: said && e,
        up: [last],
        down: [],
      }
      last.down.push(bend)
      put(bend)
      via.push(bend)
      last = bend
    }
    last.down.push(b)
    b.up.push(last)
    return { e, a, b, via }
  })
  for (let i = 0; i < layers.length; i++) layers[i] ??= []
  const number = () => layers.forEach((layer) => layer.forEach((s, i) => (s.at = i)))
  number()
  const crossings = () => {
    let n = 0
    for (const layer of layers) {
      const pairs = layer.flatMap((s) => s.down.map((d) => [s.at, d.at]))
      for (let i = 0; i < pairs.length; i++)
        for (let j = i + 1; j < pairs.length; j++)
          if ((pairs[i][0] - pairs[j][0]) * (pairs[i][1] - pairs[j][1]) < 0) n++
    }
    return n
  }
  let best = layers.map((l) => [...l]),
    fewest = crossings()
  const mean = (list: Slot[], otherwise: number) =>
    list.length ? list.reduce((n, s) => n + s.at, 0) / list.length : otherwise
  for (let sweep = 0; sweep < 16 && fewest > 0; sweep++) {
    const down = sweep % 2 === 0
    for (const layer of down ? layers : [...layers].reverse()) {
      const wish = new Map(layer.map((s) => [s, mean(down ? s.up : s.down, s.at)]))
      // Boxes of one group stay beside each other.
      const groups = new Map<string, number[]>()
      for (const s of layer) if (s.group) groups.set(s.group, [...(groups.get(s.group) ?? []), wish.get(s)!])
      const lead = (s: Slot) => {
        const all = s.group && groups.get(s.group)
        return all ? all.reduce((a, b) => a + b, 0) / all.length : wish.get(s)!
      }
      layer.sort(
        (a, b) =>
          lead(a) - lead(b) ||
          (a.group ?? '').localeCompare(b.group ?? '') ||
          wish.get(a)! - wish.get(b)! ||
          a.at - b.at,
      )
      layer.forEach((s, i) => (s.at = i))
    }
    const now = crossings()
    if (now < fewest) [fewest, best] = [now, layers.map((l) => [...l])]
  }
  best.forEach((layer, i) => (layers[i] = layer))
  number()

  const apart = (a: Slot, b: Slot) =>
    (a.size + b.size) / 2 + (a.node && b.node ? 26 : 18) + (a.group !== b.group ? 26 : 0)
  for (const layer of layers)
    for (let i = 1; i < layer.length; i++) layer[i].pos = layer[i - 1].pos + apart(layer[i - 1], layer[i])
  for (let round = 0; round < 24; round++) {
    const down = round % 2 === 0
    for (const layer of down ? layers : [...layers].reverse())
      settle(layer, (s) => (round < 20 ? (down ? s.up : s.down) : [...s.up, ...s.down]), apart)
  }

  if (g.groups.size) keepOut()

  // Between two layers there is room for arrows and for the names of groups.
  const deep = layers.map((layer) => Math.max(0, ...layer.map((s) => s.depth))),
    starts: number[] = []
  let next = 0
  for (let i = 0; i < layers.length; i++) {
    starts[i] = next
    next += deep[i] + 40 / step + (g.groups.size && !across ? 24 / step : 0)
  }
  const end = (starts.at(-1) ?? 0) + (deep.at(-1) ?? 0),
    turned = way === 'BT' || way === 'RL'
  const main = (s: Slot) => {
    const at = starts[s.rank] + deep[s.rank] / 2
    return turned ? end - at : at
  }
  const point = (s: Slot): [number, number] => (across ? [main(s), s.pos] : [s.pos, main(s)])
  for (const s of slots.values()) if (s.node) [s.node.x, s.node.y] = point(s)

  const direction = turned ? -1 : 1
  for (const { e, a, b, via } of routes) {
    const A = a.node!,
      B = b.node!,
      out: [number, number] = across ? [A.x + (direction * A.w) / 2, A.y] : [A.x, A.y + (direction * A.h) / 2],
      into: [number, number] = across ? [B.x - (direction * B.w) / 2, B.y] : [B.x, B.y - (direction * B.h) / 2]
    e.points = [out, ...via.map(point), into]
    if (back.has(e)) e.points.reverse()
  }
  // Two arrows between the same boxes run beside each other instead of on top of each other.
  const twins = new Map<string, Edge[]>()
  for (const { e, via } of routes)
    if (!via.length) {
      const key = [e.from, e.to].sort().join('>')
      twins.set(key, [...(twins.get(key) ?? []), e])
    }
  for (const same of twins.values())
    if (same.length > 1)
      same.forEach((e, i) => {
        const shift = (i - (same.length - 1) / 2) * 30
        e.points = e.points.map(([x, y]) => (across ? [x, y + shift / 2] : [x + shift, y]))
      })
  for (const e of g.edges)
    if (e.from === e.to) {
      const n = g.nodes.get(e.from)!,
        r = n.x + n.w / 2
      e.points = [
        [r, n.y - 7],
        [r + 26, n.y - 7],
        [r + 26, n.y + 7],
        [r, n.y + 7],
      ]
    }
  for (const e of g.edges)
    if (e.lines.length) {
      const { w, h } = sized(e.lines, measure),
        own = routes.find((r) => r.e === e)?.via.find((s) => s.says)
      const [x, y] = own ? point(own) : [e.points[1][0] + w / 2 + 6, (e.points[1][1] + e.points[2][1]) / 2]
      e.label = { x, y, w: w + 8, h: h + 2 }
    }

  /** A box that doesn't belong to a group moves aside, and everything beyond it along with it. */
  function keepOut() {
    for (const id of g.groups.keys()) {
      const inside = new Set(members(g, id)),
        own = [...slots.values()].filter((s) => inside.has(s.id))
      if (!own.length) continue
      const low = Math.min(...own.map((s) => s.pos - s.size / 2)) - (across ? 40 : 22),
        high = Math.max(...own.map((s) => s.pos + s.size / 2)) + 22,
        ranks = own.map((s) => s.rank)
      for (const layer of layers.slice(Math.min(...ranks), Math.max(...ranks) + 1))
        for (const side of [-1, 1]) {
          const strangers = layer.filter(
            (s) =>
              (s.node || s.says) &&
              !inside.has(s.id) &&
              s.group !== id &&
              (s.pos - (low + high) / 2) * side > 0,
          )
          const over = Math.max(
            0,
            ...strangers.map((s) => (side < 0 ? s.pos + s.size / 2 - low : high - s.pos + s.size / 2)),
          )
          if (!over) continue
          const nearest = Math.min(...strangers.map((s) => s.pos * side))
          for (const s of layer) if (s.pos * side >= nearest) s.pos += over * side
        }
    }
  }

  // Groups are drawn around what is in them, the innermost first.
  const groups = [...g.groups.values()].filter((group) => members(g, group.id).length)
  for (const group of [...groups].sort((a, b) => depthOf(g, b.id) - depthOf(g, a.id))) {
    const inside: Place[] = [
      ...nodes.filter((n) => n.group === group.id),
      ...groups.filter((o) => o.parent === group.id).map(centred),
    ]
    const left = Math.min(...inside.map((n) => n.x - n.w / 2)) - 14,
      top = Math.min(...inside.map((n) => n.y - n.h / 2)) - (group.title ? 30 : 14),
      right = Math.max(...inside.map((n) => n.x + n.w / 2), left + measure(group.title) + 14) + 14,
      bottom = Math.max(...inside.map((n) => n.y + n.h / 2)) + 14
    Object.assign(group, { x: left, y: top, w: right - left, h: bottom - top })
  }
  const shown = g.edges.filter((e) => e.look !== 'hidden')
  const boxes: Place[] = [
    ...nodes,
    ...groups.map(centred),
    ...shown.flatMap((e) => [
      ...(e.label ? [e.label] : []),
      ...e.points.map(([x, y]) => ({ x, y, w: 4, h: 4 })),
    ]),
  ]
  const left = Math.min(...boxes.map((b) => b.x - b.w / 2)) - 10,
    top = Math.min(...boxes.map((b) => b.y - b.h / 2)) - 10,
    right = Math.max(...boxes.map((b) => b.x + b.w / 2)) + 10,
    bottom = Math.max(...boxes.map((b) => b.y + b.h / 2)) + 10
  const move = (p: Place) => ((p.x -= left), (p.y -= top))
  ;[...nodes, ...groups, ...shown.flatMap((e) => e.label ?? [])].forEach(move)
  for (const e of shown) e.points = e.points.map(([x, y]) => [x - left, y - top])
  return {
    kind: 'flow',
    nodes,
    edges: shown,
    groups: groups.sort((a, b) => depthOf(g, a.id) - depthOf(g, b.id)),
    across,
    width: right - left,
    height: bottom - top,
  }
}
const centred = (g: Group): Place => ({ x: g.x + g.w / 2, y: g.y + g.h / 2, w: g.w, h: g.h })
function depthOf(g: Graph, id: string) {
  let n = 1
  for (let at = g.groups.get(id)?.parent; at; at = g.groups.get(at)?.parent) n++
  return n
}
/** Put every box of a layer where its neighbours are, as near as the boxes beside it allow. */
function settle(layer: Slot[], near: (s: Slot) => Slot[], apart: (a: Slot, b: Slot) => number) {
  const blocks: { sum: number; weight: number; count: number }[] = []
  const offsets: number[] = []
  layer.forEach((s, i) => {
    offsets[i] = i ? offsets[i - 1] + apart(layer[i - 1], s) : 0
    const list = near(s)
        .map((n) => n.pos)
        .sort((a, b) => a - b),
      middle = list.length >> 1
    const wish = !list.length ? s.pos : list.length % 2 ? list[middle] : (list[middle - 1] + list[middle]) / 2,
      weight = !list.length ? 0.2 : s.node ? 1 : 4
    blocks.push({ sum: (wish - offsets[i]) * weight, weight, count: 1 })
    // Whoever would overlap moves together from now on.
    while (blocks.length > 1) {
      const b = blocks[blocks.length - 1],
        a = blocks[blocks.length - 2]
      if (a.sum / a.weight <= b.sum / b.weight) break
      blocks.pop()
      Object.assign(a, { sum: a.sum + b.sum, weight: a.weight + b.weight, count: a.count + b.count })
    }
  })
  let i = 0
  for (const b of blocks) for (let n = 0; n < b.count; n++, i++) layer[i].pos = b.sum / b.weight + offsets[i]
}

function sequence(lines: string[], measure: Measure): Sequence {
  type Person = { id: string; lines: string[]; person: boolean }
  const people: Person[] = [],
    index = new Map<string, number>()
  const who = (id: string, text?: string, person = false) => {
    id = id.trim()
    let at = index.get(id)
    if (at === undefined) {
      if (people.length >= 14) throw new NotDrawn('This diagram has too many participants to be drawn here.')
      index.set(id, (at = people.length))
      people.push({ id, lines: wrap(words(text ?? id), 130, measure), person })
    } else if (text !== undefined) people[at] = { id, lines: wrap(words(text), 130, measure), person }
    return at
  }
  type Row =
    | { kind: 'message'; from: number; to: number; lines: string[]; dotted: boolean; head: End }
    | { kind: 'note'; from: number; to: number; side: 'over' | 'left' | 'right'; lines: string[] }
    | { kind: 'open' | 'split'; title: string; note: string }
    | { kind: 'close' }
  const rows: Row[] = []
  let numbered = 0
  for (const line of lines) {
    let match: RegExpExecArray | null
    if ((match = /^(?:create\s+)?(participant|actor)\s+(.+?)(?:\s+as\s+(.+))?$/.exec(line)))
      who(match[2], match[3] ?? match[2], match[1] === 'actor')
    else if (/^autonumber\b/.test(line)) numbered = 1
    else if (/^(activate|deactivate|destroy|title|accTitle|accDescr|links?|box|properties)\b/.test(line))
      continue
    else if ((match = /^note\s+(over|left of|right of)\s+([^:]+):\s*(.*)$/i.exec(line))) {
      const ids = match[2].split(',').map((id) => who(id)),
        side = match[1].toLowerCase().split(' ')[0] as 'over'
      rows.push({
        kind: 'note',
        side,
        from: Math.min(...ids),
        to: Math.max(...ids),
        lines: wrap(words(match[3]), 200, measure),
      })
    } else if ((match = /^(loop|alt|opt|par|critical|break|rect)\b\s*(.*)$/.exec(line)))
      rows.push({
        kind: 'open',
        title: match[1] === 'rect' ? '' : match[1],
        note: match[1] === 'rect' ? '' : words(match[2]),
      })
    else if ((match = /^(else|and|option)\b\s*(.*)$/.exec(line)))
      rows.push({ kind: 'split', title: match[1], note: words(match[2]) })
    else if (/^end\b/.test(line)) rows.push({ kind: 'close' })
    else if (
      (match = /^(.+?)\s*(<<)?(-->>|->>|-->|->|--x|-x|--\)|-\))\s*[+-]?\s*([^:]+?)\s*(?::\s*(.*))?$/.exec(line))
    ) {
      const text = (numbered ? `${numbered++}. ` : '') + (match[5] ?? '')
      rows.push({
        kind: 'message',
        from: who(match[1]),
        to: who(match[4]),
        lines: text.trim() ? wrap(words(text), 240, measure) : [],
        dotted: match[3].startsWith('--'),
        head: match[3].endsWith('x') ? 'cross' : /[>)]{2}$|\)$/.test(match[3]) ? 'arrow' : undefined,
      })
    } else throw new NotDrawn(`Studio couldn’t read “${line}”.`)
    if (rows.length > 120) throw new NotDrawn('This diagram is too long to be drawn here.')
  }
  if (!people.length) throw new NotDrawn('There is nothing to draw in this diagram.')

  // Columns are as far apart as the words between them need.
  const box = people.map((p) => ({
    w: Math.max(64, sized(p.lines, measure).w + 24),
    h: sized(p.lines, measure).h + 14,
  }))
  const gaps = people.slice(1).map((_, i) => (box[i].w + box[i + 1].w) / 2 + 24)
  let before = 0,
    after = 0
  for (const r of rows)
    if (r.kind === 'message') {
      const need = sized(r.lines, measure).w + 26,
        [a, b] = [Math.min(r.from, r.to), Math.max(r.from, r.to)]
      if (a === b) {
        if (a < gaps.length) gaps[a] = Math.max(gaps[a], need + 34)
        else after = Math.max(after, need + 24)
        continue
      }
      const have = gaps.slice(a, b).reduce((n, g) => n + g, 0)
      if (have < need) for (let i = a; i < b; i++) gaps[i] += (need - have) / (b - a)
    } else if (r.kind === 'note' && r.side !== 'over') {
      const need = sized(r.lines, measure).w + 34
      if (r.side === 'left')
        r.from > 0
          ? (gaps[r.from - 1] = Math.max(gaps[r.from - 1], need + 12))
          : (before = Math.max(before, need))
      else
        r.from < gaps.length
          ? (gaps[r.from] = Math.max(gaps[r.from], need + 12))
          : (after = Math.max(after, need))
    }
  const xs = [14 + Math.max(box[0].w / 2, before)]
  gaps.forEach((g) => xs.push(xs.at(-1)! + g))
  const top = 10,
    tall = Math.max(...box.map((b) => b.h))
  let y = top + tall + 16,
    width = xs.at(-1)! + Math.max(box.at(-1)!.w / 2, after) + 14
  const messages: Message[] = [],
    notes: Sequence['notes'] = [],
    frames: Frame[] = [],
    open: { frame: Frame; from: number; to: number }[] = []
  const reach = (...at: number[]) =>
    open.forEach((o) => ((o.from = Math.min(o.from, ...at)), (o.to = Math.max(o.to, ...at))))
  for (const r of rows) {
    if (r.kind === 'message') {
      const { w, h } = sized(r.lines, measure),
        self = r.from === r.to,
        [a, b] = [xs[r.from], xs[r.to]]
      y += h + 14
      messages.push({
        ...r,
        y,
        text: { x: self ? a + 34 + w / 2 : (a + b) / 2, y: self ? y - h / 2 + 8 : y - 5 - h / 2, w, h },
      })
      if (self) y += 16
      reach(a - 20, b + 20, ...(self ? [a + w + 44] : []))
      width = Math.max(width, self ? a + w + 58 : 0)
    } else if (r.kind === 'note') {
      const { w, h } = sized(r.lines, measure),
        middle =
          r.side === 'over'
            ? (xs[r.from] + xs[r.to]) / 2
            : xs[r.from] + (r.side === 'left' ? -1 : 1) * (w / 2 + 22),
        size = r.side === 'over' ? Math.max(w + 20, xs[r.to] - xs[r.from] + 40) : w + 20
      y += 12
      notes.push({ x: middle, y: y + (h + 10) / 2, w: size, h: h + 10, lines: r.lines })
      y += h + 10
      reach(middle - size / 2 - 8, middle + size / 2 + 8)
      width = Math.max(width, middle + size / 2 + 14)
    } else if (r.kind === 'open') {
      y += 16
      open.push({
        frame: { x: 0, y, w: 0, h: 0, title: r.title, note: r.note, splits: [] },
        from: Infinity,
        to: -Infinity,
      })
      y += 20
    } else if (r.kind === 'split' && open.length) {
      y += 14
      open.at(-1)!.frame.splits.push({ y, note: r.note })
      y += 16
    } else if (r.kind === 'close' && open.length) {
      const { frame, from, to } = open.pop()!
      y += 12
      const [a, b] = Number.isFinite(from)
        ? [from, Math.max(to, from + measure(`${frame.title} ${frame.note}`) + 40)]
        : [xs[0] - 20, xs.at(-1)! + 20]
      Object.assign(frame, { x: a, w: b - a, h: y - frame.y })
      frames.push(frame)
      reach(a - 8, b + 8)
      width = Math.max(width, b + 10)
    }
  }
  const left = Math.min(0, ...frames.map((f) => f.x - 6), ...notes.map((n) => n.x - n.w / 2 - 6))
  if (left < 0) {
    xs.forEach((_, i) => (xs[i] -= left))
    messages.forEach((m) => (m.text.x -= left))
    notes.forEach((n) => (n.x -= left))
    frames.forEach((f) => (f.x -= left))
    width -= left
  }
  return {
    kind: 'sequence',
    people: people.map((p, i) => ({
      x: xs[i],
      lines: p.lines,
      person: p.person,
      label: { x: xs[i], y: top + tall / 2, w: box[i].w, h: tall },
    })),
    messages,
    notes,
    frames: frames.reverse(),
    bottom: y + 18,
    width,
    height: y + 26,
  }
}
