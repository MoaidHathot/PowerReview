import { compareWords } from './words'

/** What happened to a part of a document. `format` is the same words in another dress. */
export type ChangeKind = 'added' | 'modified' | 'removed' | 'moved' | 'format'
export type Tracking = {
  /** The source of both versions, for line numbers. */
  before: string
  after: string
  show: ReadonlySet<ChangeKind>
  /** Fold what stayed the same. */
  only?: boolean
  /** The removed lines can be commented on. */
  comment?: boolean
}
type Block = {
  kind: string
  /** A run of words directly in a list item has no element of its own. */
  el?: HTMLElement
  nodes: Node[]
  text: string
  sign: string
  words: Map<string, number>
  size: number
}
type Step = { was?: Block; is?: Block; same?: boolean }

const blocky = new Set(
  'P UL OL TABLE PRE BLOCKQUOTE DIV H1 H2 H3 H4 H5 H6 HR DL DT DD DETAILS SECTION FIGURE LI TR'.split(' '),
)
const kindOf = (el: HTMLElement) => {
  const tag = el.tagName
  if (tag === 'P' || tag === 'DT' || tag === 'DD') return 'text'
  if (/^H\d$/.test(tag)) return 'heading'
  if (tag === 'UL' || tag === 'OL') return 'list'
  return tag.toLowerCase()
}
// Pictures arrive as their bytes. Comparing those finds a new picture under an old name.
function brief(value: string) {
  if (value.length < 300) return value
  let hash = 0
  for (let i = 0; i < value.length; i++) hash = (Math.imul(hash, 31) + value.charCodeAt(i)) | 0
  return `${value.length}:${hash}`
}
/** What a reader would see of it. Line breaks in the source and the wrappers around words don't count. */
function signOf(node: Node): string {
  if (node.nodeType === Node.TEXT_NODE) return (node as Text).data
  if (!(node instanceof HTMLElement)) return node.textContent ?? ''
  const inner = Array.from(node.childNodes, signOf).join('')
  // Blank lines between items put their words into paragraphs. It is still the same list.
  if (node.tagName === 'P' && node.parentElement?.tagName === 'LI') return inner + ' '
  if (node.tagName === 'SPAN' && !node.className) return inner
  const facts = ['href', 'src', 'class', 'type', 'checked', 'start', 'colspan', 'rowspan']
    .filter((name) => node.hasAttribute(name))
    .map((name) => `${name}=${brief(node.getAttribute(name)!)}`)
  return `<${node.tagName} ${facts.join(' ')}>${inner}</>`
}
const calm = (sign: string) =>
  sign
    .replace(/\s+/g, ' ')
    .replace(/ (?=<\/>)/g, '')
    .trim()
/** The words in it, with a space between cells, items and paragraphs. */
function wordsIn(nodes: Node[]) {
  let text = ''
  for (const top of nodes) {
    const walker = document.createTreeWalker(top, NodeFilter.SHOW_TEXT | NodeFilter.SHOW_ELEMENT)
    for (let node: Node | null = top; node; node = walker.nextNode())
      if (node.nodeType === Node.TEXT_NODE)
        text += node.parentElement?.closest('button, .snippet-head') ? '' : (node as Text).data
      else if (blocky.has((node as Element).tagName) || /^T[DH]$/.test((node as Element).tagName)) text += ' '
  }
  return text
}
function blockOf(nodes: Node[], el?: HTMLElement): Block {
  const kind = el ? kindOf(el) : 'text',
    text = wordsIn(nodes)
  const raw = kind === 'text' && el ? Array.from(el.childNodes, signOf).join('') : nodes.map(signOf).join(''),
    words = new Map<string, number>()
  let size = 0
  for (const word of text.match(/[\p{L}\p{N}_]+/gu) ?? []) {
    words.set(word, (words.get(word) ?? 0) + 1)
    size++
  }
  return {
    kind,
    el,
    nodes,
    text,
    words,
    size,
    sign: kind + (kind === 'pre' ? raw : calm(raw)),
  }
}
function blocksOf(parent: HTMLElement): Block[] {
  const found: Block[] = []
  let run: Node[] = []
  const flush = () => {
    const kept = run
    run = []
    if (kept.some((n) => n.textContent?.trim() || n instanceof HTMLElement)) found.push(blockOf(kept))
  }
  for (const node of Array.from(parent.childNodes))
    if (node instanceof HTMLElement && blocky.has(node.tagName)) {
      flush()
      if (node.textContent?.trim() || node.tagName === 'HR' || node.querySelector('img, input'))
        found.push(blockOf([node], node))
    } else if (node.nodeType !== Node.COMMENT_NODE) run.push(node)
  flush()
  return found
}

/** The pairs of equal things in both lists, in order. Longer ones count for more. */
function equals(a: string[], b: string[], weight: (i: number) => number = () => 1): [number, number][] {
  let start = 0,
    end = 0
  while (start < a.length && start < b.length && a[start] === b[start]) start++
  while (end < a.length - start && end < b.length - start && a[a.length - 1 - end] === b[b.length - 1 - end])
    end++
  const pairs: [number, number][] = []
  for (let i = 0; i < start; i++) pairs.push([i, i])
  const n = a.length - start - end,
    m = b.length - start - end
  if (n && m && n * m <= 4_000_000) {
    const width = m + 1,
      best = new Float32Array((n + 1) * width)
    for (let i = n - 1; i >= 0; i--)
      for (let j = m - 1; j >= 0; j--)
        best[i * width + j] =
          a[start + i] === b[start + j]
            ? best[(i + 1) * width + j + 1] + weight(start + i)
            : Math.max(best[(i + 1) * width + j], best[i * width + j + 1])
    for (let i = 0, j = 0; i < n && j < m; )
      if (a[start + i] === b[start + j]) pairs.push([start + i++, start + j++])
      else if (best[(i + 1) * width + j] >= best[i * width + j + 1]) i++
      else j++
  }
  for (let i = end; i > 0; i--) pairs.push([a.length - i, b.length - i])
  return pairs
}
const least: Record<string, number> = {
  list: 0.2,
  table: 0.15,
  pre: 0.2,
  blockquote: 0.25,
  div: 0.2,
  tr: 0.35,
  heading: 0.34,
}
/** How much two parts have in common, or 0 if one isn't a new version of the other. */
function likeness(a: Block, b: Block) {
  if (a.kind !== b.kind) return 0
  let common = 0
  for (const [word, n] of a.words) common += Math.min(n, b.words.get(word) ?? 0)
  let share = a.size + b.size ? (2 * common) / (a.size + b.size) : a.kind === 'text' ? 0 : 0.5
  if (a.kind === 'tr') {
    // The first cell usually names the row.
    const key = (r: Block) => r.el!.firstElementChild?.textContent?.trim()
    if (key(a) && key(a) === key(b)) share += 0.5
  }
  return share >= (least[a.kind] ?? 0.4) ? share : 0
}
function align(a: Block[], b: Block[]): Step[] {
  const steps: Step[] = []
  const gap = (i: number, iEnd: number, j: number, jEnd: number) => {
    const n = iEnd - i,
      m = jEnd - j,
      width = m + 1
    if (n && m && n * m <= 40_000) {
      const like = new Float32Array(n * m),
        best = new Float32Array((n + 1) * width)
      for (let x = n - 1; x >= 0; x--)
        for (let y = m - 1; y >= 0; y--) {
          const s = (like[x * m + y] = likeness(a[i + x], b[j + y]))
          best[x * width + y] = Math.max(
            best[(x + 1) * width + y],
            best[x * width + y + 1],
            s ? best[(x + 1) * width + y + 1] + s : 0,
          )
        }
      let x = 0,
        y = 0
      const came: Step[] = []
      while (x < n && y < m) {
        const s = like[x * m + y]
        if (s && Math.abs(best[x * width + y] - best[(x + 1) * width + y + 1] - s) < 1e-4) {
          steps.push(...came.splice(0), { was: a[i + x++], is: b[j + y++] })
        } else if (best[(x + 1) * width + y] >= best[x * width + y + 1]) steps.push({ was: a[i + x++] })
        else came.push({ is: b[j + y++] })
      }
      while (x < n) steps.push({ was: a[i + x++] })
      steps.push(...came)
      while (y < m) steps.push({ is: b[j + y++] })
      return
    }
    for (; i < iEnd; i++) steps.push({ was: a[i] })
    for (; j < jEnd; j++) steps.push({ is: b[j] })
  }
  let i = 0,
    j = 0
  const pairs = equals(
    a.map((x) => x.sign),
    b.map((x) => x.sign),
    (n) => 1 + Math.min(a[n].size, 40) / 10,
  )
  for (const [x, y] of pairs) {
    gap(i, x, j, y)
    steps.push({ was: a[x], is: b[y], same: true })
    i = x + 1
    j = y + 1
  }
  gap(i, a.length, j, b.length)
  return steps
}

type Edit = { at: number; end: number } | { at: number; gone: string; line?: boolean }
/** Mark words where they stand. What is gone is no text in the page: it can't be selected, found or commented on, and
 * the places of everything else stay what they were. */
function applyEdits(root: Node[], edits: Edit[]) {
  const texts: { node: Text; start: number }[] = []
  let length = 0
  for (const top of root) {
    const walker = document.createTreeWalker(top, NodeFilter.SHOW_TEXT)
    for (let node = top.nodeType === 3 ? top : walker.nextNode(); node; node = walker.nextNode()) {
      texts.push({ node: node as Text, start: length })
      length += (node as Text).data.length
    }
  }
  const ends = texts.map((t) => t.start + t.node.data.length)
  for (const edit of [...edits].reverse())
    if ('gone' in edit) {
      const del = document.createElement(edit.line ? 'span' : 'del')
      del.className = edit.line ? 'gone-line' : 'gone-word'
      del.dataset.text = edit.gone
      del.setAttribute('role', 'deletion')
      del.setAttribute('aria-label', `Removed: ${edit.gone.trim()}`)
      const left = edit.line ? -1 : texts.findIndex((t, i) => t.start < edit.at && edit.at <= ends[i])
      if (left >= 0) {
        const { node, start } = texts[left]
        if (node.data.length > edit.at - start) node.splitText(edit.at - start)
        node.after(del)
        continue
      }
      const at = texts.findIndex((t, i) => t.start <= edit.at && edit.at < ends[i])
      if (at < 0) {
        const last = texts.at(-1)?.node
        if (last) (last.parentElement?.tagName === 'INS' ? last.parentElement : last).after(del)
        else root[0]?.parentNode?.insertBefore(del, root[0])
        continue
      }
      const { node, start } = texts[at]
      if (start < edit.at) {
        if (node.data.length > edit.at - start) node.splitText(edit.at - start)
        node.after(del)
      } else (node.parentElement?.tagName === 'INS' ? node.parentElement : node).before(del)
    } else
      for (let i = texts.length - 1; i >= 0; i--) {
        const { node, start } = texts[i],
          from = Math.max(edit.at, start) - start,
          to = Math.min(edit.end, ends[i]) - start
        if (from >= to) continue
        if (to < node.data.length) node.splitText(to)
        const part = from ? node.splitText(from) : node,
          ins = document.createElement('ins')
        ins.className = 'came-word'
        part.replaceWith(ins)
        ins.append(part)
      }
}
const spaced = (nodes: Node[]) =>
  nodes
    .map((n) => n.textContent ?? '')
    .join('')
    .replace(/\s/g, ' ')
const count = (text: string) => text.match(/[\p{L}\p{N}_]+/gu)?.length ?? 0
/** The words that changed. A single word that happens to be in both of two rewritten passages only makes them harder to read. */
export function wordEdits(before: string, after: string, base = 0): Edit[] {
  const parts: { same: string; gone: string; came: string }[] = []
  for (const { text, sign } of compareWords(before, after)) {
    const last = parts.at(-1)
    if (!sign) parts.push({ same: text, gone: '', came: '' })
    else {
      const part = last && !last.same ? last : { same: '', gone: '', came: '' }
      if (part !== last) parts.push(part)
      if (sign === '-') part.gone += text
      else part.came += text
    }
  }
  for (let i = 1; i < parts.length - 1; ) {
    const [a, x, b] = [parts[i - 1], parts[i], parts[i + 1]],
      changed = Math.min(count(a.gone + ' ' + a.came), count(b.gone + ' ' + b.came))
    if (x.same && !a.same && !b.same && count(x.same) <= (changed >= 5 ? 2 : changed >= 2 ? 1 : 0)) {
      parts.splice(i - 1, 3, { same: '', gone: a.gone + x.same + b.gone, came: a.came + x.same + b.came })
      if (i > 1) i--
    } else i++
  }
  const edits: Edit[] = []
  let at = base
  for (const { same, gone, came } of parts) {
    if (gone) edits.push({ at, gone })
    if (came) edits.push({ at, end: at + came.length })
    at += same.length + came.length
  }
  return edits
}

const plural = (n: number, one: string, many = one + 's') => `${n} ${n === 1 ? one : many}`

/** Write the differences between two rendered documents into the newer one. Returns how many there are. */
export function trackChanges(older: HTMLElement, newer: HTMLElement, options: Tracking): number {
  const { show } = options
  let last = 0
  const lineAt = (source: string) => {
    const starts = [0]
    for (let i = source.indexOf('\n'); i >= 0; i = source.indexOf('\n', i + 1)) starts.push(i + 1)
    return (at: number) => {
      let lo = 0,
        hi = starts.length
      while (lo + 1 < hi) {
        const mid = (lo + hi) >>> 1
        if (starts[mid] <= at) lo = mid
        else hi = mid
      }
      return lo + 1
    }
  }
  const oldLine = lineAt(options.before),
    newLine = lineAt(options.after)
  function span(nodes: Node[], line: (at: number) => number): [number, number] | undefined {
    let from = Infinity,
      to = -1
    for (const node of nodes) {
      const own =
        node instanceof HTMLElement ? [node, ...node.querySelectorAll<HTMLElement>('[data-pr-start]')] : []
      for (const el of own) {
        if (el.dataset.prStart == null) continue
        from = Math.min(from, Number(el.dataset.prStart))
        to = Math.max(to, Number(el.dataset.prEnd))
      }
    }
    return to < 0 ? undefined : [line(from), line(Math.max(from, to - 1))]
  }
  function mark(el: HTMLElement, kind: ChangeKind, number: number, title?: string, was?: Node[]) {
    el.dataset.change = String(number)
    el.dataset.kind = kind
    const lines = span([el], newLine)
    if (lines) el.dataset.lines = lines.join('-')
    const before = was && span(was, oldLine)
    if (before) el.dataset.was = before.join('-')
    if (title) el.title = title
  }
  /** Something to put a mark on: the element, or a wrapper around what has none. */
  function holder(b: Block) {
    if (b.el && b.kind !== 'pre') return b.el
    const box = document.createElement(b.kind === 'pre' ? 'div' : 'span')
    b.nodes[0].parentNode!.insertBefore(box, b.nodes[0])
    box.append(...b.nodes)
    return box
  }
  function clean(nodes: Node[]) {
    return nodes.map((n) => {
      const copy = n.cloneNode(true)
      if (copy instanceof HTMLElement)
        for (const el of [copy, ...copy.querySelectorAll<HTMLElement>('*')]) {
          for (const name of ['id', 'data-pr-start', 'data-pr-end', 'data-pr-text']) el.removeAttribute(name)
          if (el instanceof HTMLAnchorElement && el.getAttribute('href')?.startsWith('#'))
            el.removeAttribute('href')
        }
      return copy
    })
  }
  function remark(lines: [number, number]) {
    const button = document.createElement('button')
    button.className = 'gone-comment'
    button.dataset.old = lines.join('-')
    button.textContent = 'Comment on it'
    button.title = `Comment on the removed ${lines[0] === lines[1] ? `line ${lines[0]}` : `lines ${lines.join('–')}`}`
    return button
  }
  const names: Record<string, string> = { table: 'table', pre: 'code', list: 'list', blockquote: 'quote' }
  function goneBlocks(items: Block[], number: number, label?: string) {
    const nodes = items.flatMap((b) => b.nodes),
      lines = span(nodes, oldLine),
      short =
        !label &&
        items.length === 1 &&
        ['text', 'heading'].includes(items[0].kind) &&
        items[0].text.length <= 260 &&
        !nodes.some((n) => n instanceof HTMLElement && n.querySelector('img'))
    const box = document.createElement(short ? 'div' : 'details')
    box.className = 'gone' + (short ? ' short' : '')
    box.dataset.change = String(number)
    box.dataset.kind = 'removed'
    if (lines) box.dataset.was = lines.join('-')
    const body = document.createElement('div')
    body.className = 'gone-body'
    body.append(...clean(nodes))
    if (lines && options.comment) body.append(remark(lines))
    if (short) box.append(body)
    else {
      const summary = document.createElement('summary'),
        kinds = [...new Set(items.flatMap((b) => (names[b.kind] ? [names[b.kind]] : [])))],
        words = wordsIn(nodes).replace(/\s+/g, ' ').trim()
      const head = document.createElement('b'),
        quiet = document.createElement('small'),
        crop = document.createElement('span')
      head.textContent = label ?? 'Removed'
      quiet.textContent = [lines && plural(lines[1] - lines[0] + 1, 'line'), kinds.join(' and ')]
        .filter(Boolean)
        .join(' · ')
      crop.textContent = words.slice(0, 160)
      summary.append(head, quiet, crop)
      box.append(summary, body)
    }
    return box
  }
  function goneItem(b: Block, number: number, tag: 'li' | 'tr', columns?: (number | undefined)[]) {
    const box = document.createElement(tag)
    box.className = 'gone'
    box.dataset.change = String(number)
    box.dataset.kind = 'removed'
    if (tag === 'tr' && columns) {
      const cells = Array.from(b.el!.children)
      for (const from of columns) {
        const cell = document.createElement('td')
        if (from != null && cells[from]) cell.append(...clean(Array.from(cells[from].childNodes)))
        box.append(cell)
      }
    } else box.append(...clean(Array.from(b.el!.childNodes)))
    const lines = span([b.el!], oldLine)
    if (lines) box.dataset.was = lines.join('-')
    if (lines && options.comment) (tag === 'tr' ? (box.lastElementChild ?? box) : box).append(remark(lines))
    if (lines)
      box.title = `Removed. It was ${lines[0] === lines[1] ? `line ${lines[0]}` : `lines ${lines.join('–')}`}`
    return box
  }

  /** Words, links, pictures and ticks in one paragraph or cell. */
  function inline(was: Node[], is: Node[]): { kind: ChangeKind; title?: string; pictures: Node[] } | undefined {
    const parts = <T extends Element>(nodes: Node[], selector: string) =>
      nodes.flatMap((n) =>
        n instanceof HTMLElement
          ? ([...(n.matches(selector) ? [n] : []), ...n.querySelectorAll(selector)] as unknown as T[])
          : [],
      )
    const before = spaced(was),
      after = spaced(is)
    let title: string | undefined
    const links = parts<HTMLAnchorElement>(was, 'a[href]')
    for (const link of parts<HTMLAnchorElement>(is, 'a[href]')) {
      const same = links.filter((l) => l.textContent === link.textContent)
      if (!same.length || same.some((l) => l.getAttribute('href') === link.getAttribute('href'))) continue
      if (show.has('modified')) {
        link.classList.add('retargeted')
        link.title = `This link went somewhere else before: ${same[0].getAttribute('href')}`
      }
      title = 'A link leads somewhere else'
    }
    const sources = (nodes: Node[]) =>
        parts<HTMLImageElement>(nodes, 'img').map((i) => i.getAttribute('src') ?? i.alt),
      [old, now] = [sources(was), sources(is)]
    const pictures = parts<HTMLImageElement>(was, 'img').filter(
      (i) => !now.includes(i.getAttribute('src') ?? i.alt),
    )
    if (pictures.length || now.some((s) => !old.includes(s))) title = 'The picture changed'
    const ticks = (nodes: Node[]) =>
        parts<HTMLInputElement>(nodes, 'input').map((i) => i.hasAttribute('checked')),
      [off, on] = [ticks(was), ticks(is)]
    if (on.length === off.length && on.some((t, i) => t !== off[i]))
      title = on.some((t, i) => t && !off[i]) ? 'Ticked off' : 'No longer ticked off'
    if (before.trim() !== after.trim()) {
      if (show.has('modified')) applyEdits(is, wordEdits(before, after))
      return { kind: 'modified', title, pictures }
    }
    return { kind: title ? 'modified' : 'format', title: title ?? 'Only its formatting changed', pictures }
  }
  const previous = (pictures: Node[], number: number) =>
    goneBlocks([blockOf(pictures)], number, pictures.length === 1 ? 'Previous picture' : 'Previous pictures')

  function code(was: Block, is: Block, number: number) {
    const of = (b: Block) => b.el!.querySelector<HTMLElement>('code') ?? b.el!,
      box = holder(is)
    mark(box, 'modified', number, undefined, was.nodes)
    if (of(is).className === 'language-mermaid') {
      box.title = 'The diagram changed'
      box.after(goneBlocks([was], number, 'Previous diagram'))
      return
    }
    const a = of(was).textContent!.replace(/\n$/, '').split('\n'),
      b = of(is).textContent!.replace(/\n$/, '').split('\n'),
      starts: number[] = [],
      edits: Edit[] = []
    b.reduce((at, line, i) => ((starts[i] = at), at + line.length + 1), 0)
    let i = 0,
      j = 0
    for (const [x, y] of [...equals(a, b, (n) => (a[n].trim() ? 1 : 0.1)), [a.length, b.length]]) {
      // As many new lines as old ones are usually the same lines, edited.
      const paired = x - i === y - j
      for (let n = 0; n < Math.max(x - i, paired ? 0 : y - j); n++) {
        if (!paired) break
        const [p, q] = [a[i + n], b[j + n]],
          words = Math.max(count(p), count(q)),
          kept = compareWords(p, q).reduce((t, w) => t + (w.sign ? 0 : count(w.text)), 0)
        if (words && kept * 2 >= words) edits.push(...wordEdits(p, q, starts[j + n]))
        else
          edits.push(
            { at: starts[j + n], gone: p || ' ', line: true },
            { at: starts[j + n], end: starts[j + n] + q.length },
          )
      }
      if (!paired) {
        const at = starts[j] ?? of(is).textContent!.length
        if (x > i) edits.push({ at, gone: a.slice(i, x).join('\n') || ' ', line: true })
        for (; j < y; j++) if (b[j]) edits.push({ at: starts[j], end: starts[j] + b[j].length })
      }
      i = x + 1
      j = y + 1
    }
    applyEdits([of(is)], edits)
    // Another language, or the white space at the end.
    if (!edits.length) mark(box, 'format', number, 'Only its formatting changed')
  }

  function table(was: Block, is: Block) {
    const rows = (b: Block) =>
        Array.from(b.el!.querySelectorAll<HTMLElement>('tr')).map((tr) => blockOf([tr], tr)),
      heads = (r?: Block) => Array.from(r?.el!.children ?? [], (c) => c.textContent!.trim())
    const a = rows(was),
      b = rows(is),
      [oldHeads, newHeads] = [heads(a[0]), heads(b[0])]
    const columns: (number | undefined)[] = newHeads.map(() => undefined)
    for (const [x, y] of equals(oldHeads, newHeads)) columns[y] = x
    // A column that was only renamed still has its place.
    if (oldHeads.length === newHeads.length)
      columns.forEach((c, i) => {
        if (c == null && !columns.includes(i)) columns[i] = i
      })
    const lost = oldHeads.filter((_, i) => !columns.includes(i))
    if (lost.length && show.has('removed'))
      is.el!.before(
        goneBlocks(
          [was],
          ++last,
          `Without the ${lost.length === 1 ? 'column' : 'columns'} ${lost.map((h) => `“${h}”`).join(', ')}`,
        ),
      )
    const steps: Step[] =
      a.length && b.length
        ? [{ was: a[0], is: b[0], same: a[0].sign === b[0].sign }, ...align(a.slice(1), b.slice(1))]
        : align(a, b)
    const body = is.el!.querySelector('tbody') ?? is.el!
    follow(steps, {
      gone: (items, number, next) => {
        for (const item of items) {
          const row = goneItem(item, number, 'tr', columns)
          if (next?.el) next.el.before(row)
          else body.append(row)
        }
      },
      changed: (old, now, number) => {
        const cells = Array.from(old.el!.children),
          kinds: ChangeKind[] = []
        Array.from(now.el!.children).forEach((cell, i) => {
          const from = columns[i] == null ? undefined : cells[columns[i]!]
          if (!from) {
            cell.classList.add('came-cell')
            return kinds.push('modified')
          }
          if (calm(signOf(from)) === calm(signOf(cell))) return
          const found = inline(Array.from(from.childNodes), Array.from(cell.childNodes))
          if (!found) return
          kinds.push(found.kind)
          if (found.kind === 'modified') cell.classList.add('changed-cell')
          if (found.title && found.kind === 'modified') (cell as HTMLElement).title = found.title
        })
        if (!kinds.length) return false
        const kind = kinds.includes('modified') ? 'modified' : 'format'
        if (show.has(kind)) mark(now.el!, kind, number, undefined, old.nodes)
        return show.has(kind)
      },
    })
  }

  type Place = {
    gone: (items: Block[], number: number, next?: Block) => void
    changed: (was: Block, is: Block, number: number) => boolean
  }
  /** Go through a list of steps, and count what belongs together once. */
  function follow(steps: Step[], place: Place) {
    let gone: Block[] = [],
      group = 0
    const flush = (next?: Block) => {
      if (gone.length && show.has('removed')) place.gone(gone, (group ||= ++last), next)
      gone = []
    }
    for (const { was, is, same } of steps) {
      if (was && !is) {
        gone.push(was)
        continue
      }
      flush(is)
      if (!was) {
        if (!show.has('added')) continue
        mark(holder(is!), 'added', (group ||= ++last))
        continue
      }
      group = 0
      if (!same && place.changed(was, is!, last + 1)) last++
    }
    flush()
  }

  function compare(oldParent: HTMLElement, newParent: HTMLElement, top = false) {
    let steps = align(blocksOf(oldParent), blocksOf(newParent))
    if (top) {
      // The same long passage, gone here and new there, was moved. Said twice, nobody knows which one it was.
      const alone = (side: 'was' | 'is') => {
        const seen = new Map<string, Block | null>()
        for (const s of steps) {
          const b = s[side]
          if (b && !(s.was && s.is) && b.text.length >= 40) seen.set(b.sign, seen.has(b.sign) ? null : b)
        }
        return seen
      }
      const left = alone('was'),
        came = alone('is'),
        moved = new Set<Block>()
      for (const [sign, b] of came) {
        const from = left.get(sign)
        if (!b || !from) continue
        moved.add(b).add(from)
      }
      steps = steps.flatMap((s) => {
        if (s.was && !s.is && moved.has(s.was)) return []
        if (s.is && !s.was && moved.has(s.is) && show.has('moved')) {
          const from = span(left.get(s.is.sign)!.nodes, oldLine)
          mark(
            holder(s.is),
            'moved',
            ++last,
            `Moved${from ? ` from line ${from[0]}` : ''}. Its words are the same`,
            left.get(s.is.sign)!.nodes,
          )
          return [{ was: s.is, is: s.is, same: true }]
        }
        return s.is && !s.was && moved.has(s.is) ? [{ was: s.is, is: s.is, same: true }] : [s]
      })
    }
    const list = newParent.tagName === 'UL' || newParent.tagName === 'OL'
    follow(steps, {
      gone: (items, number, next) => {
        const boxes = list ? items.map((b) => goneItem(b, number, 'li')) : [goneBlocks(items, number)]
        const before = next?.nodes[0]
        for (const box of boxes)
          if (before?.parentNode) before.parentNode.insertBefore(box, before)
          else newParent.append(box)
      },
      changed: (was, is, number) => {
        const before = last
        if (['list', 'li', 'blockquote', 'div', 'dl', 'section', 'details', 'figure'].includes(is.kind)) {
          compare(was.el!, is.el!)
          if (last > before || !show.has('format')) return false
          if (was.text.replace(/\s+/g, ' ') !== is.text.replace(/\s+/g, ' ')) return false
          mark(is.el!, 'format', number, 'Only its formatting changed')
          return true
        }
        if (is.kind === 'table') {
          table(was, is)
          return false
        }
        if (is.kind === 'pre') {
          if (!show.has('modified')) return false
          code(was, is, number)
          return true
        }
        const inner = (b: Block) => (b.el ? Array.from(b.el.childNodes) : b.nodes),
          target = holder(is),
          found = inline(inner(was), is.el ? Array.from(target.childNodes) : is.nodes)
        if (!found || !show.has(found.kind)) return false
        mark(target, found.kind, number, found.title, was.nodes)
        if (found.pictures.length && show.has('removed')) {
          const box = previous(found.pictures, number)
          // A paragraph can't hold it.
          ;(target.tagName === 'SPAN' ? target.parentElement! : target).after(box)
        }
        return true
      },
    })
  }
  compare(older, newer, true)
  if (options.only && last) fold(newer, newLine)
  return last
}

/** Keep what changed, one passage around it and the headings above it. The rest is one click away. */
function fold(root: HTMLElement, line: (at: number) => number) {
  const blocks = Array.from(root.children) as HTMLElement[],
    keep = blocks.map((el) => el.matches('[data-change]') || !!el.querySelector('[data-change]'))
  const changed = [...keep],
    above: number[] = []
  blocks.forEach((el, i) => {
    const level = /^H(\d)$/.test(el.tagName) ? Number(el.tagName[1]) : 0
    if (level) {
      while (above.length && Number(blocks[above.at(-1)!].tagName[1]) >= level) above.pop()
      above.push(i)
    }
    if (!changed[i]) return
    for (const n of above) keep[n] = true
    if (i) keep[i - 1] = true
    if (i + 1 < blocks.length) keep[i + 1] = true
  })
  for (let i = 0; i < blocks.length; ) {
    if (keep[i]) {
      i++
      continue
    }
    let end = i
    while (end < blocks.length && !keep[end]) end++
    const group = blocks.slice(i, end),
      heads = group.filter((el) => /^H\d$/.test(el.tagName)).map((el) => el.textContent!.trim()),
      from = group.find((el) => el.dataset.prStart != null),
      to = [...group].reverse().find((el) => el.dataset.prEnd != null)
    i = end
    if (!from || !to) continue
    const box = document.createElement('details'),
      summary = document.createElement('summary'),
      n = line(Number(to.dataset.prEnd) - 1) - line(Number(from.dataset.prStart)) + 1
    box.className = 'still'
    summary.textContent = [
      plural(n, 'unchanged line'),
      heads.slice(0, 3).join(', ') + (heads.length > 3 ? '…' : ''),
    ]
      .filter(Boolean)
      .join(' · ')
    group[0].before(box)
    box.append(summary, ...group)
  }
}

const tidy = (text: string) => text.replace(/\s+/g, ' ').trim()
/** A name for a change that stays the same as long as its words do. No words are in it. */
function keyOf(...parts: string[]) {
  let a = 0x811c9dc5,
    b = 0x1b873593
  for (const letter of parts.join('\u0001')) {
    const code = letter.codePointAt(0)!
    a = Math.imul(a ^ code, 0x01000193)
    b = Math.imul(b ^ code, 0x5bd1e995) + 0x2f
  }
  return (a >>> 0).toString(36) + (b >>> 0).toString(36)
}
/** What stood here, or what stands here now, read from the marks. */
function side(el: HTMLElement, kind: ChangeKind, old: boolean) {
  if (el.classList.contains('gone')) return old ? wordsIn([el.querySelector('.gone-body') ?? el]) : ''
  if (kind === 'added' && old) return ''
  const copy = el.cloneNode(true) as HTMLElement
  copy.querySelectorAll('.gone, .snippet-head').forEach((e) => e.remove())
  if (old) {
    copy.querySelectorAll('ins, .came-cell').forEach((e) => e.remove())
    copy
      .querySelectorAll<HTMLElement>('.gone-word, .gone-line')
      .forEach((e) => e.replaceWith(e.dataset.text + (e.className === 'gone-line' ? '\n' : '')))
  }
  return wordsIn([copy])
}
type Lines = [number, number]
/** One change between two versions of a file. */
export type FileChange = {
  /** Tells it from the others, also in another session. */
  key: string
  kind: ChangeKind
  section: string
  words: string
  was: string
  now: string
  lines?: Lines
  wasLines?: Lines
}
export type TrackedChange = FileChange & { number: number; els: HTMLElement[] }
const joined = (a?: Lines, b?: Lines): Lines | undefined =>
  a && b ? [Math.min(a[0], b[0]), Math.max(a[1], b[1])] : (a ?? b)
/** The changes in a page, in reading order, with the heading each is under. */
export function listChanges(root: HTMLElement): TrackedChange[] {
  const found = new Map<number, TrackedChange>()
  let section = ''
  for (const el of root.querySelectorAll<HTMLElement>('h1,h2,h3,h4,h5,h6,[data-change]')) {
    if (/^H\d$/.test(el.tagName) && !el.closest('.gone')) section = tidy(side(el, 'modified', false))
    const number = Number(el.dataset.change)
    if (!number) continue
    const kind = el.dataset.kind as ChangeKind,
      lines = el.dataset.lines?.split('-').map(Number) as Lines | undefined,
      wasLines = el.dataset.was?.split('-').map(Number) as Lines | undefined,
      was = tidy(side(el, kind, true)),
      now = tidy(side(el, kind, false)),
      known = found.get(number)
    if (!known) {
      found.set(number, { number, key: '', kind, section, words: '', was, now, lines, wasLines, els: [el] })
      continue
    }
    known.els.push(el)
    // Replaced: something went and something came.
    if (known.kind !== kind) known.kind = 'modified'
    known.was = tidy(`${known.was} ${was}`)
    known.now = tidy(`${known.now} ${now}`)
    known.lines = joined(known.lines, lines)
    known.wasLines = joined(known.wasLines, wasLines)
  }
  return named([...found.values()])
}
/** Give each a key, and its first words. The same words in the same section twice are two changes. */
function named<T extends FileChange>(changes: T[]): T[] {
  const seen = new Map<string, number>()
  for (const c of changes) {
    const key = keyOf(c.section, c.was, c.now),
      n = (seen.get(key) ?? 0) + 1
    seen.set(key, n)
    c.key = n > 1 ? `${key}.${n}` : key
    c.words = (c.now || c.was).slice(0, 90)
    c.was = c.was.slice(0, 1600)
    c.now = c.now.slice(0, 1600)
  }
  return changes
}
/** The same for a file that is read by its lines. */
export function lineChanges(before: string, after: string): FileChange[] {
  const a = before.split('\n'),
    b = after.split('\n'),
    found: FileChange[] = []
  let i = 0,
    j = 0
  for (const [x, y] of [...equals(a, b, (n) => (a[n].trim() ? 1 : 0.1)), [a.length, b.length]]) {
    if (x > i || y > j) {
      const was = a.slice(i, x).join('\n'),
        now = b.slice(j, y).join('\n')
      if (was.trim() || now.trim())
        found.push({
          key: '',
          kind: x === i ? 'added' : y === j ? 'removed' : 'modified',
          section: '',
          words: '',
          was,
          now,
          lines: y > j ? [j + 1, y] : undefined,
          wasLines: x > i ? [i + 1, x] : undefined,
        })
    }
    i = x + 1
    j = y + 1
  }
  named(found)
  for (const c of found) c.words = tidy((c.now.trim() ? c.now : c.was).trim().split('\n')[0]).slice(0, 90)
  return found
}
/** Open whatever hides it. */
export function reveal(node: Node | null) {
  for (let el = node instanceof HTMLElement ? node : node?.parentElement; el; el = el.parentElement)
    if (el instanceof HTMLDetailsElement && !el.open) el.open = true
}
