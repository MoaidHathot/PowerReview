import { useEffect, useState, useRef, useLayoutEffect, useMemo, useContext } from 'react'
import { Mentions, renderMentions } from './mentions'
import { Snippets, type Suggestion } from './snippets'
import { createPortal } from 'react-dom'
import { lineStarts } from './reading-position'
import { registerPane } from './surfaces'
import { ArrowLeft, X } from './icons'
import { leap, leapBack, openPage } from './trail'
import { addressable, fileAt, Files, isVideo, loadFile, nameAt } from './files'
import { ChangeNav, usualKinds, type ChangeTrail, type TrackedView } from './change-nav'
import { reveal, trackChanges } from './tracked'
import DOMPurify from 'dompurify'
import { api, external, useLoad, type Anchor, type Comment } from './api'
import {
  fullLine,
  InlineBody,
  located,
  loudFirst,
  markerTitle,
  Marker,
  tone,
  traceClass,
  type InlineThread,
  type Locate,
  type Surface,
} from './annotations'

/** The name a link points at. Links to headings in other languages are escaped. */
const fragment = (hash: string) => {
  try {
    return decodeURIComponent(hash.slice(1))
  } catch {
    return hash.slice(1)
  }
}
const byteLength = (s: string) => new TextEncoder().encode(s).length
// Passages are marked in the colour of whoever comments on them, like the numbers.
const clearPassages = (css?: Map<string, unknown>) => {
  for (const name of [...(css?.keys() ?? [])]) if (/^(comment|current)-/.test(name)) css!.delete(name)
}
function point(source: string, starts: number[], at: number) {
  let lo = 0,
    hi = starts.length
  while (lo + 1 < hi) {
    const mid = (lo + hi) >>> 1
    if (starts[mid] <= at) lo = mid
    else hi = mid
  }
  return { line: lo + 1, col: byteLength(source.slice(starts[lo], at)) + 1 }
}
function offset(source: string, starts: number[], line: number, col?: number) {
  let n = starts[line - 1] ?? source.length
  const end = starts[line] == null ? source.length : starts[line] - 1
  if (col) {
    let b = 1
    for (const ch of source.slice(n, end)) {
      if (b >= col) break
      b += byteLength(ch)
      n += ch.length
    }
  } else n = end
  return n
}
function startOf(el: HTMLElement, source: string) {
  const start = Number(el.dataset.prStart),
    finish = Number(el.dataset.prEnd)
  const idx = source.slice(start, finish).indexOf(el.textContent || '')
  return start + Math.max(idx, 0)
}
function anchorAt(root: HTMLElement, source: string, node: Node, index: number, end: boolean) {
  const el = (node.nodeType === 3 ? node.parentElement : (node as HTMLElement))?.closest<HTMLElement>(
    '[data-pr-start]',
  )
  // What was removed is no part of this version.
  if (!el || !root.contains(el) || (node instanceof Element ? node : node.parentElement)?.closest('.gone'))
    return null
  if (node.nodeType === Node.TEXT_NODE) {
    const r = document.createRange()
    r.selectNodeContents(el)
    r.setEnd(node, index)
    return Math.min(Number(el.dataset.prEnd), startOf(el, source) + r.toString().length)
  }
  const next = node.childNodes[end ? index - 1 : index] as HTMLElement | undefined
  const mark = next?.dataset?.prStart ? next : el
  return Number(end ? mark.dataset.prEnd : mark.dataset.prStart)
}
/** The text node with a letter, and its place there. Marks split the words of a passage into several nodes. */
function letterAt(root: Node, at: number, end = false): [Node, number] | undefined {
  const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT)
  let last: Text | undefined
  for (let node = walker.nextNode() as Text | null; node; node = walker.nextNode() as Text | null) {
    if (end ? at <= node.length : at < node.length) return [node, at]
    at -= node.length
    last = node
  }
  return last && [last, last.length]
}
type Props = {
  suggestion?: Suggestion
  source: string
  discussion?: boolean
  url?: string
  version?: string
  file?: string
  comments?: Comment[]
  selection?: Anchor
  focus?: Comment
  /** Without a place, nothing is selected any more. */
  onSelect?: (s?: Anchor, where?: Locate) => void
  onMarker?: (id: string, surface: Surface, group: string[]) => void
  onCreate?: (s: Anchor) => void
  onReady?: (el: HTMLElement | null) => void
  onJump?: () => void
  onHover?: (ids: string[]) => void
  hovered?: string[]
  threads?: InlineThread[]
  /** The version it is compared with. Its differences are shown where they are. */
  before?: Before
}
/** Markdig marks a diagram for Mermaid's own script, which isn't here. As code it keeps its text, and Snippets draws it. */
function drawable(fragment: DocumentFragment) {
  for (const el of fragment.querySelectorAll<HTMLElement>('div.mermaid, pre.mermaid')) {
    const pre = document.createElement('pre'),
      code = document.createElement('code')
    code.className = 'language-mermaid'
    code.textContent = el.textContent
    for (const name of ['data-pr-start', 'data-pr-end'])
      if (el.hasAttribute(name)) pre.setAttribute(name, el.getAttribute(name)!)
    pre.append(code)
    el.replaceWith(pre)
  }
}
const unsafe = {
  FORBID_TAGS: ['style', 'script', 'iframe', 'form', 'button', 'object', 'embed'],
  FORBID_ATTR: ['style', 'srcset', 'target'],
}
/** A document as a page nobody looks at, to compare it with another version. */
export async function hiddenPage(source: string) {
  const box = document.createElement('div'),
    fragment = DOMPurify.sanitize(await api<string>('markdown', { text: source, discussion: false }), {
      ...unsafe,
      RETURN_DOM_FRAGMENT: true,
    })
  if (!fragment) return box
  drawable(fragment)
  for (const link of fragment.querySelectorAll('a'))
    if (!/^(https?:|#)/i.test(link.getAttribute('href') || '')) link.removeAttribute('href')
  for (const img of fragment.querySelectorAll('img')) {
    const src = img.getAttribute('src') || '',
      stand = document.createElement(/^https?:/i.test(src) ? 'a' : 'img')
    // Nothing is loaded for a page that isn't shown.
    if (stand instanceof HTMLAnchorElement) {
      stand.setAttribute('href', src)
      stand.textContent = img.alt || 'View hosted image'
    } else {
      stand.setAttribute('alt', src)
      stand.className = src
    }
    img.replaceWith(stand)
  }
  box.append(fragment)
  return box
}
export type Before = {
  source: string
  version: string
  file: string
  label: string
  view: TrackedView
  look: (view: TrackedView) => void
  at: (lines?: [number, number]) => void
  /** The lines of the change under the pointer. */
  point: (lines?: [number, number]) => void
  trail?: ChangeTrail
}
function PaperThread({
  box,
  html,
  last,
  thread,
}: {
  box: HTMLElement
  html: string
  last: number
  thread: InlineThread
}) {
  const [host] = useState(() => document.createElement('div'))
  useLayoutEffect(() => {
    let block: HTMLElement | null = null
    for (const candidate of box.querySelectorAll<HTMLElement>('[data-pr-start]')) {
      if (Number(candidate.dataset.prStart) > last) continue
      if (candidate.closest('.gone')) continue
      const parent = candidate.closest<HTMLElement>('table, pre, li, p, h1, h2, h3, h4, h5, h6, blockquote')
      if (parent) block = parent
    }
    host.className = 'inline-thread paper-thread'
    host.dataset.afterLine = String(thread.line)
    if (thread.tone) host.dataset.tone = thread.tone
    if (!block) box.append(host)
    else if (block.tagName === 'LI') block.append(host)
    else {
      // Several anchors can finish inside one rendered paragraph or table.
      // Inserting blindly after the block reverses their order.
      while (
        block.nextElementSibling instanceof HTMLElement &&
        block.nextElementSibling.classList.contains('paper-thread') &&
        Number(block.nextElementSibling.dataset.afterLine) <= thread.line
      )
        block = block.nextElementSibling
      block.after(host)
    }
    reveal(host.parentElement)
    const frame = thread.reveal
      ? requestAnimationFrame(() => {
          const scroller = box.closest<HTMLElement>('.preview-pane')!
          const rect = host.getBoundingClientRect(),
            viewport = scroller.getBoundingClientRect()
          if (rect.bottom > viewport.bottom || rect.top < viewport.top)
            scroller.scrollTop += rect.top - viewport.top - 54
          if (thread.fresh) host.querySelector('textarea')?.focus({ preventScroll: true })
        })
      : 0
    return () => {
      cancelAnimationFrame(frame)
      host.remove()
    }
  }, [box, html, last, thread.id, thread.line, host])
  return createPortal(<InlineBody thread={thread} />, host)
}
export function Markdown({
  suggestion,
  source,
  discussion = false,
  url,
  version,
  file = '',
  comments,
  focus,
  onSelect,
  onMarker,
  onReady,
  onJump,
  onHover,
  hovered,
  onCreate,
  threads,
  selection,
  before,
}: Props) {
  const root = useRef<HTMLDivElement>(null),
    /** The words of each comment's passage, as far as its first rows need them. */
    passages = useRef(new Map<string, Range[]>()),
    [ticks, save] = useState<{ items: Comment[]; top: number }[]>([])
  const directory = useContext(Mentions)
  const people = discussion && source.includes('@') ? directory?.people : undefined
  const starts = useMemo(() => lineStarts(source), [source])
  const [plus, setPlus] = useState<{ line: number; top: number }>()
  const shown = (before?.view.show ?? usualKinds).join(),
    only = !!before?.view.only,
    remark = !!onCreate
  const prepare = async (source: string, version?: string, file = '') => {
    const text = discussion ? addressable(source.replace(/@<([\da-f-]{36})>/gi, '@&lt;$1&gt;')) : source
    const fragment = DOMPurify.sanitize(await api<string>('markdown', { text, discussion }), {
      ...(discussion
        ? {
            ALLOWED_TAGS: [
              'a',
              'span',
              'small',
              'p',
              'b',
              'i',
              'em',
              'strong',
              'u',
              'del',
              's',
              'ins',
              'code',
              'pre',
              'blockquote',
              'kbd',
              'mark',
              'br',
              'hr',
              'div',
              'ol',
              'ul',
              'li',
              'dl',
              'dt',
              'dd',
              'details',
              'summary',
              'table',
              'caption',
              'thead',
              'tbody',
              'tfoot',
              'th',
              'tr',
              'td',
              'h1',
              'h2',
              'h3',
              'h4',
              'h5',
              'h6',
              'sub',
              'sup',
              'img',
              'input',
            ],
            ALLOWED_ATTR: [
              'href',
              'src',
              'title',
              'alt',
              'colspan',
              'rowspan',
              'checked',
              'disabled',
              'type',
              'open',
              'class',
            ],
            ALLOW_DATA_ATTR: false,
            ALLOW_ARIA_ATTR: false,
          }
        : {}),
      ...unsafe,
      RETURN_DOM_FRAGMENT: true,
    })
    const box = document.createElement('div')
    if (!fragment) return box
    drawable(fragment)
    if (discussion) {
      for (const el of fragment.querySelectorAll('[class]'))
        if (el.tagName !== 'CODE' || !/^language-[\w+#.-]+$/.test(el.className)) el.removeAttribute('class')
      renderMentions(fragment, people)
    }
    for (const checkbox of fragment.querySelectorAll('input')) {
      checkbox.type = 'checkbox'
      checkbox.disabled = true
    }
    for (const link of fragment.querySelectorAll('a'))
      if (!/^(https?:|#)/i.test(link.getAttribute('href') || '')) link.removeAttribute('href')
      else if (discussion) {
        const attached = fileAt(link.getAttribute('href')!)
        if (!attached) continue
        link.dataset.file = attached
        link.className = 'file-link' + (isVideo(nameAt(attached)) ? ' video' : '')
      }
    let imageBytes = 0
    await Promise.all(
      Array.from(fragment.querySelectorAll('img')).map(async (img, index) => {
        const src = img.getAttribute('src') || ''
        if (/^data:image\/(?:png|jpeg|webp|gif);base64,/.test(src)) return
        img.removeAttribute('src')
        const attached = discussion && fileAt(src)
        if (attached) {
          // It takes a moment, and nobody has to wait for it to read the text.
          img.dataset.file = attached
          img.className = 'shown-file'
          return
        }
        if (/^https?:/i.test(src)) {
          const link = document.createElement('a')
          link.href = src
          link.textContent = img.alt || 'View hosted image'
          img.replaceWith(link)
          return
        }
        if (url && version && src && index < 24) {
          try {
            const data = await api<string>('image', { url, file, version, source: src })
            imageBytes += data.length
            if (imageBytes <= 24_000_000) img.src = data
          } catch {
            img.title = 'Image unavailable at this revision'
          }
        }
      }),
    )
    box.append(fragment)
    return box
  }
  const { value: next, error } = useLoad(async () => {
    const [box, old] = await Promise.all([
      prepare(source, version, file),
      before && prepare(before.source, before.version, before.file),
    ])
    if (old)
      trackChanges(old, box, {
        before: before!.source,
        after: source,
        show: new Set(shown.split(',') as any),
        only,
        comment: remark,
      })
    return box.innerHTML
  }, [
    source,
    url,
    version,
    file,
    discussion,
    people,
    before?.source,
    before?.version,
    before?.file,
    before && `${shown}|${only}|${remark}`,
  ])
  // The same text with other marks takes a moment. Until then the page stays as it is, and so does the reader.
  const last = useRef<{ source: string; file: string; html: string }>(undefined)
  if (next != null) last.current = { source, file, html: next }
  const html =
    next ?? (last.current?.source === source && last.current.file === file ? last.current.html : undefined)
  // Replacing the rendered tree on every cursor/hover change invalidates the
  // browser selection, highlight ranges, scroll anchors and open inline replies.
  const markup = useMemo(() => ({ __html: html || '' }), [html])
  useLayoutEffect(() => {
    if (!onReady || !html) return
    onReady(root.current?.closest<HTMLElement>('.preview-pane') ?? null)
    return () => onReady(null)
  }, [onReady, html])
  useLayoutEffect(() => {
    const node = onSelect && html ? root.current?.closest<HTMLElement>('.preview-pane') : undefined
    if (!node) return
    return registerPane({
      kind: 'preview',
      side: 'right',
      file,
      node,
      anchor: (c) => {
        const box = node.querySelector(`.paper-pin.${traceClass(c.id)}`)?.getBoundingClientRect()
        return box && { x: box.right, y: box.top + box.height / 2 }
      },
      end: (c) => {
        const rows = (passages.current.get(c.id) ?? [])
          .flatMap((range) => [...range.getClientRects()])
          .filter((r) => r.width)
        if (!rows.length) return
        const top = Math.min(...rows.map((r) => r.top)),
          first = rows.filter((r) => r.top < top + 6)
        return { x: Math.max(...first.map((r) => r.right)), y: top + first[0].height / 2 }
      },
      spine: () => (root.current?.getBoundingClientRect().left ?? 0) - 10,
    })
  }, [html, file, !!onSelect])
  const { url: review = '', look } = useContext(Files)
  useEffect(() => {
    let live = true
    for (const img of root.current?.querySelectorAll<HTMLImageElement>('img[data-file]') ?? [])
      loadFile(review, img.dataset.file!).then(
        ({ src, mime }) => {
          if (live && mime.startsWith('image/')) img.src = src
        },
        (e) => {
          if (!live) return
          img.title = `This picture can’t be shown. ${e.message ?? e}`
          img.classList.add('missing')
        },
      )
    return () => void (live = false)
  }, [html, review])
  /** How many links were followed inside this page and can be taken back. */
  const [jumps, setJumps] = useState(0)
  useEffect(() => setJumps(0), [file])
  useLayoutEffect(() => {
    const node = onSelect && html ? root.current?.closest<HTMLElement>('.preview-pane') : undefined
    if (!node) return
    let frame = 0
    const stop = () => cancelAnimationFrame(frame)
    const close = openPage({
      file,
      top: () => node.scrollTop,
      go: (top, back) => {
        setJumps((n) => Math.max(0, n + (back ? -1 : 1)))
        stop()
        // A page that has just been opened still grows, and finds its own last position first.
        let tries = 24
        const move = () => {
          if (Math.abs(node.scrollTop - top) > 1) node.scrollTop = top
          if (--tries) frame = requestAnimationFrame(move)
        }
        move()
      },
    })
    for (const name of ['wheel', 'pointerdown', 'keydown']) node.addEventListener(name, stop, { passive: true })
    return () => {
      stop()
      close()
      for (const name of ['wheel', 'pointerdown', 'keydown']) node.removeEventListener(name, stop)
    }
  }, [html, file, !!onSelect])
  function select() {
    const s = document.getSelection(),
      box = root.current
    if (!box || !onSelect || !s || s.isCollapsed || !s.rangeCount) return
    const r = s.getRangeAt(0).cloneRange()
    const from = anchorAt(box, source, r.startContainer, r.startOffset, false),
      to = anchorAt(box, source, r.endContainer, r.endOffset, true)
    if (from == null || to == null || from >= to) return
    const a = point(source, starts, from),
      b = point(source, starts, to)
    const above = s.focusNode === r.startContainer && s.focusOffset === r.startOffset
    onSelect(
      {
        file,
        start: a.line,
        end: b.line,
        col_start: a.col,
        col_end: b.col,
        side: 'right',
        text: source.slice(from, to),
        origin: 'preview',
      },
      () => {
        const rects = r.getClientRects()
        const rect = rects[above ? 0 : rects.length - 1]
        return rect
          ? { x: above ? rect.left : rect.right, top: rect.top, bottom: rect.bottom, above }
          : undefined
      },
    )
  }
  useEffect(() => {
    const box = root.current
    if (!box || !comments || !html) return
    const leaves = Array.from(
      box.querySelectorAll<HTMLElement>(
        '[data-pr-text],code[data-pr-start],pre[data-pr-start],img[data-pr-start]',
      ),
    ).map((el) => ({ el, start: startOf(el, source), end: Number(el.dataset.prEnd) }))
    const update = () => {
      const marked = new Map<string, Range[]>(),
        pins = new Map<number, { items: Comment[]; top: number }>()
      passages.current.clear()
      const marks: ((Anchor & { id?: string }) | Comment)[] =
        selection?.origin === 'source' ? [...comments, selection] : comments
      const pin = (top: number, c: Comment) => {
        const existing = [...pins.values()].find((p) => Math.abs(p.top - top) < 18)
        if (existing) existing.items.push(c)
        else pins.set(top, { items: [c], top })
      }
      for (const c of marks) {
        if (!c.start || ('kind' in c && !located(c)) || c.side !== 'right') continue
        const from = offset(source, starts, c.start, c.col_start || 1),
          to = offset(source, starts, c.end || c.start, c.col_end)
        const hot = !c.id || (hovered?.length ? hovered.includes(c.id) : focus?.id === c.id),
          name = `${hot ? 'current' : 'comment'}-${'kind' in c ? tone(c) : 'selection'}`,
          ranges = 'kind' in c && c.quiet && !hot ? [] : (marked.get(name) ?? [])
        if (hot || !('kind' in c) || !c.quiet) marked.set(name, ranges)
        let first = true
        for (const { el, start, end } of leaves) {
          if (end <= from || start >= to) continue
          const r = document.createRange()
          if (el.tagName === 'IMG') r.selectNode(el)
          else r.selectNodeContents(el)
          const content = el.tagName === 'PRE' ? el.querySelector('code') || el : el
          if (el.tagName !== 'IMG') {
            const len = content.textContent?.length || 0,
              a = letterAt(content, Math.min(len, Math.max(0, from - start))),
              b = letterAt(content, Math.min(len, Math.max(0, to - start)), true)
            if (a && b) {
              r.setStart(...a)
              r.setEnd(...b)
            }
          }
          ranges.push(r)
          const passage = c.id ? (passages.current.get(c.id) ?? []) : []
          if (c.id && passage.length < 24) passages.current.set(c.id, [...passage, r])
          if (first && 'kind' in c) {
            // Folded away, its number waits beside the fold.
            const shut = el.closest<HTMLDetailsElement>('details:not([open])')
            const top = Math.round(
              (shut ?? r).getBoundingClientRect().top - box.parentElement!.getBoundingClientRect().top,
            )
            pin(top, c)
            first = false
          }
        }
        // Empty lines, table separators, Markdown delimiters and other hidden
        // source spans have no rendered glyph. Pin the gap, not unrelated text.
        if (first && 'kind' in c) {
          const next = leaves.find((leaf) => leaf.start >= from)
          const y = next?.el.getBoundingClientRect().top ?? box.getBoundingClientRect().bottom
          pin(Math.max(0, Math.round(y - box.parentElement!.getBoundingClientRect().top - 12)), c)
        }
      }
      const css = (CSS as any).highlights,
        H = (window as any).Highlight
      clearPassages(css)
      if (css && H)
        for (const [name, ranges] of marked) {
          const passage = new H(...ranges)
          passage.priority = name.startsWith('current') ? 1 : 0
          css.set(name, passage)
        }
      save([...pins.values()].map((p) => ({ ...p, items: loudFirst(p.items) })))
    }
    update()
    const observer = new ResizeObserver(update)
    observer.observe(box)
    return () => {
      observer.disconnect()
      clearPassages((CSS as any).highlights)
    }
  }, [html, source, comments, focus, selection, hovered, threads?.length])
  useEffect(() => {
    if (!focus || !html || !onJump) return
    const el = root.current?.parentElement?.querySelector<HTMLElement>(`.paper-pin.${traceClass(focus.id)}`)
    if (!el) return
    if (focus.start) {
      const at = offset(source, starts, focus.start, focus.col_start || 1)
      for (const part of root.current!.querySelectorAll<HTMLElement>('.still [data-pr-start]'))
        if (Number(part.dataset.prStart) <= at && at < Number(part.dataset.prEnd)) reveal(part)
    }
    el.scrollIntoView({ block: 'center' })
    onJump()
  }, [focus?.id, html, ticks, onJump])
  const pointed = useRef('')
  /** Its source lights up beside it. */
  function pointChange(target?: EventTarget) {
    const lines =
      (target as HTMLElement | undefined)?.closest<HTMLElement>('[data-change]')?.dataset.lines ?? ''
    if (!before || lines === pointed.current) return
    pointed.current = lines
    before.point(lines ? (lines.split('-').map(Number) as [number, number]) : undefined)
  }
  function hover(e: React.MouseEvent) {
    pointChange(e.target)
    if (!onHover || e.buttons || !root.current) return
    const el = (e.target as HTMLElement).closest<HTMLElement>('[data-pr-start]')
    const caret = document.caretRangeFromPoint(e.clientX, e.clientY)
    const index =
      caret && el && el.contains(caret.startContainer)
        ? anchorAt(root.current, source, caret.startContainer, caret.startOffset, false)
        : null
    if (!el || index == null) {
      setPlus(undefined)
      onHover([])
      return
    }
    const { line, col } = point(source, starts, index)
    const matches =
      comments?.filter(
        (c) =>
          c.side === 'right' &&
          c.start &&
          line >= c.start &&
          line <= (c.end || c.start) &&
          (c.start !== line || !c.col_start || col >= c.col_start) &&
          ((c.end || c.start) !== line || !c.col_end || col <= c.col_end),
      ) || []
    onHover(matches.map((c) => c.id))
    if (!onCreate) return
    const top = Math.round(
      (caret?.getBoundingClientRect().top || el.getBoundingClientRect().top) -
        root.current.parentElement!.getBoundingClientRect().top,
    )
    if (ticks.some((t) => Math.abs(t.top - top) < 20)) setPlus(undefined)
    else setPlus((old) => (old?.line === line && old.top === top ? old : { line, top }))
  }
  return (
    <div
      className={onSelect ? 'preview-pane' : 'md-compact'}
      onMouseLeave={() => {
        setPlus(undefined)
        pointChange()
        onHover?.([])
      }}
    >
      <div className="page-sheet">
        <div
          ref={root}
          className="markdown"
          onMouseMove={onHover ? hover : undefined}
          onMouseUp={select}
          onKeyUp={select}
          onClick={(e) => {
            const target = e.target as HTMLElement,
              old = target.closest<HTMLElement>('.gone-comment')?.dataset.old
            if (old && before) {
              const [start, end] = old.split('-').map(Number)
              return onCreate?.({
                file,
                side: 'left',
                start,
                end,
                text: before.source
                  .split('\n')
                  .slice(start - 1, end)
                  .join('\n'),
                origin: 'source',
              })
            }
            const link = target.closest('a'),
              shown = target.closest<HTMLElement>('[data-file]')
            if (shown && look && (!link || isVideo(nameAt(shown.dataset.file!)))) {
              e.preventDefault()
              e.stopPropagation()
              const source = shown.dataset.file!
              return look({ source, name: shown.getAttribute('alt') || shown.textContent || nameAt(source) })
            }
            if (link) {
              e.preventDefault()
              if (shown?.dataset.file!.startsWith('attachment:'))
                return look?.({ source: shown.dataset.file!, name: shown.textContent || 'File' })
              if (link.hash && link.getAttribute('href')?.startsWith('#')) {
                const target = root.current?.querySelector('#' + CSS.escape(fragment(link.hash)))
                if (!target) return
                if (onSelect) {
                  leap()
                  setJumps((n) => n + 1)
                }
                reveal(target)
                target.scrollIntoView()
              } else if (/^https?:/i.test(link.getAttribute('href') || '')) external(link.href)
              return
            }
            // Only words somebody marked are a selection. A click just lets go of the last one.
            if (document.getSelection()?.isCollapsed) onSelect?.()
          }}
          dangerouslySetInnerHTML={markup}
        />
        <Snippets root={root} html={html} file={file} target={suggestion} />
        {html &&
          root.current &&
          threads?.map((thread) => (
            <PaperThread
              key={thread.id}
              thread={thread}
              html={html}
              last={offset(source, starts, thread.line)}
              box={root.current!}
            />
          ))}
        {plus && onCreate && (
          <button
            className="paper-add"
            title={`Comment on line ${plus.line}`}
            style={{ top: plus.top }}
            onClick={() =>
              onCreate(
                fullLine(
                  file,
                  'right',
                  plus.line,
                  source.slice(starts[plus.line - 1], offset(source, starts, plus.line)),
                  'preview',
                ),
              )
            }
          >
            +
          </button>
        )}
        {ticks.map((t) => (
          <button
            key={t.top}
            title={markerTitle(t.items)}
            style={{ top: t.top }}
            data-marker={t.items[0].id}
            data-state={t.items[0].kind === 'talk' ? t.items[0].status : undefined}
            aria-expanded={t.items.some((c) => threads?.some((open) => open.id === c.id))}
            className={`paper-pin ${tone(t.items[0])}${t.items[0].place ? ' tentative' : ''}${t.items[0].quiet ? ' quiet' : ''} ${t.items.map((c) => traceClass(c.id)).join(' ')}`}
            onMouseEnter={() => onHover?.(t.items.map((c) => c.id))}
            onClick={() =>
              onMarker?.(
                t.items[0].id,
                'preview',
                t.items.map((c) => c.id),
              )
            }
          >
            <Marker items={t.items} />
          </button>
        ))}
        {error && <p className="warning">{error}</p>}
      </div>
      {before && html != null && (
        <ChangeNav
          root={root}
          html={html}
          label={before.label}
          view={before.view}
          look={before.look}
          at={before.at}
          trail={before.trail}
        />
      )}
      {jumps > 0 && (
        <div className="jumped-here" role="group" aria-label="After following a link">
          <button title="Back · Alt+Left, or the back button of your mouse" onClick={leapBack}>
            <ArrowLeft />
            Back to where you were
          </button>
          <button aria-label="Stay here" title="Stay here" onClick={() => setJumps(0)}>
            <X />
          </button>
        </div>
      )}
    </div>
  )
}
