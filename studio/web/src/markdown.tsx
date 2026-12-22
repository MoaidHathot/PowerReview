import { useEffect, useState, useRef } from 'react'
import DOMPurify from 'dompurify'
import { api, external, useLoad, type Anchor, type Comment } from './api'

const byteLength = (s: string) => new TextEncoder().encode(s).length
function point(source: string, at: number) {
  const before = source.slice(0, at),
    last = before.lastIndexOf('\n')
  return { line: before.split('\n').length, col: byteLength(before.slice(last + 1)) + 1 }
}
function offset(source: string, line: number, col?: number) {
  const lines = source.split('\n')
  let n = lines.slice(0, line - 1).reduce((i, s) => i + s.length + 1, 0)
  if (col) {
    let b = 1
    for (const ch of lines[line - 1] || '') {
      if (b >= col) break
      b += byteLength(ch)
      n += ch.length
    }
  } else n += (lines[line - 1] || '').length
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
  if (!el || !root.contains(el)) return null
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
type Props = {
  source: string
  discussion?: boolean
  url?: string
  version?: string
  file?: string
  comments?: Comment[]
  selection?: Anchor
  focus?: Comment
  onSelect?: (s: Anchor) => void
  onMarker?: (id: string) => void
}
export function Markdown({
  source,
  discussion = false,
  url,
  version,
  file = '',
  comments,
  focus,
  onSelect,
  onMarker,
  selection,
}: Props) {
  const root = useRef<HTMLDivElement>(null),
    [ticks, save] = useState<{ id: string; top: number; count: number }[]>([])
  const { value: html, error } = useLoad(async () => {
    const fragment = DOMPurify.sanitize(await api<string>('markdown', { text: source, discussion }), {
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
            ],
            ALLOW_DATA_ATTR: false,
            ALLOW_ARIA_ATTR: false,
          }
        : {}),
      FORBID_TAGS: ['style', 'script', 'iframe', 'form', 'button', 'object', 'embed'],
      FORBID_ATTR: ['style', 'srcset', 'target'],
      RETURN_DOM_FRAGMENT: true,
    })
    if (!fragment) return ''
    for (const checkbox of fragment.querySelectorAll('input')) {
      checkbox.type = 'checkbox'
      checkbox.disabled = true
    }
    for (const link of fragment.querySelectorAll('a'))
      if (!/^(https?:|#)/i.test(link.getAttribute('href') || '')) link.removeAttribute('href')
    let imageBytes = 0
    await Promise.all(
      Array.from(fragment.querySelectorAll('img')).map(async (img, index) => {
        const src = img.getAttribute('src') || ''
        if (/^data:image\/(?:png|jpeg|webp|gif);base64,/.test(src)) return
        img.removeAttribute('src')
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
    const box = document.createElement('div')
    box.append(fragment)
    return box.innerHTML
  }, [source, url, version, file, discussion])
  function select() {
    const s = document.getSelection(),
      box = root.current
    if (!box || !onSelect || !s || s.isCollapsed || !s.rangeCount) return
    const r = s.getRangeAt(0)
    const from = anchorAt(box, source, r.startContainer, r.startOffset, false),
      to = anchorAt(box, source, r.endContainer, r.endOffset, true)
    if (from == null || to == null || from >= to) return
    const a = point(source, from),
      b = point(source, to)
    onSelect({
      file,
      start: a.line,
      end: b.line,
      col_start: a.col,
      col_end: b.col,
      side: 'right',
      text: source.slice(from, to),
      origin: 'preview',
    })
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
      const regular: Range[] = [],
        hot: Range[] = [],
        pins = new Map<number, { id: string; top: number; count: number }>()
      const marks: ((Anchor & { id?: string }) | Comment)[] =
        selection?.origin === 'source' ? [...comments, selection] : comments
      for (const c of marks) {
        if (!c.start || ('stale' in c && c.stale) || c.side !== 'right') continue
        const from = offset(source, c.start, c.col_start || 1),
          to = offset(source, c.end || c.start, c.col_end)
        let first = true
        for (const { el, start, end } of leaves) {
          if (end <= from || start >= to) continue
          const r = document.createRange()
          if (el.tagName === 'IMG') r.selectNode(el)
          else r.selectNodeContents(el)
          const content = el.tagName === 'PRE' ? el.querySelector('code') || el : el
          if (content.firstChild?.nodeType === 3 && content.childNodes.length === 1) {
            const len = content.firstChild.textContent?.length || 0
            r.setStart(content.firstChild, Math.min(len, Math.max(0, from - start)))
            r.setEnd(content.firstChild, Math.min(len, Math.max(0, to - start)))
          }
          ;(!c.id || focus?.id === c.id ? hot : regular).push(r)
          if (first && c.id) {
            const top = Math.round(
              r.getBoundingClientRect().top - box.parentElement!.getBoundingClientRect().top,
            )
            const existing = pins.get(top)
            pins.set(top, {
              id: focus?.id === c.id ? c.id : existing?.id || c.id,
              top,
              count: (existing?.count || 0) + 1,
            })
            first = false
          } else if (first && !c.id) {
            el.scrollIntoView({ block: 'nearest' })
            first = false
          }
        }
      }
      const css = CSS as any,
        H = (window as any).Highlight
      if (css.highlights && H) {
        css.highlights.set('comments', new H(...regular))
        css.highlights.set('current-comment', new H(...hot))
      }
      save([...pins.values()])
    }
    update()
    const observer = new ResizeObserver(update)
    observer.observe(box)
    return () => {
      observer.disconnect()
      ;(CSS as any).highlights?.delete('comments')
      ;(CSS as any).highlights?.delete('current-comment')
    }
  }, [html, source, comments, focus, selection])
  useEffect(() => {
    if (focus && html) {
      const el = root.current?.parentElement?.querySelector<HTMLElement>(
        `[data-marker="${CSS.escape(focus.id)}"]`,
      )
      el?.scrollIntoView({ block: 'nearest' })
    }
  }, [focus?.id, html, ticks])
  return (
    <div className={onSelect ? 'preview-pane' : 'md-compact'}>
      <div className="page-sheet">
        <div
          ref={root}
          className="markdown"
          onMouseUp={select}
          onKeyUp={select}
          onClick={(e) => {
            const target = e.target as HTMLElement,
              link = target.closest('a')
            if (link) {
              e.preventDefault()
              if (link.hash && link.getAttribute('href')?.startsWith('#'))
                root.current?.querySelector('#' + CSS.escape(link.hash.slice(1)))?.scrollIntoView()
              else if (/^https?:/i.test(link.getAttribute('href') || '')) external(link.href)
              return
            }
            if (!onSelect || !document.getSelection()?.isCollapsed) return
            const el = target.closest<HTMLElement>('[data-pr-start]')
            if (!el) return
            const from = Number(el.dataset.prStart),
              to = Number(el.dataset.prEnd),
              a = point(source, from),
              b = point(source, to)
            onSelect({
              file,
              start: a.line,
              end: b.line,
              col_start: a.col,
              col_end: b.col,
              side: 'right',
              text: source.slice(from, to),
              origin: 'preview',
            })
          }}
          dangerouslySetInnerHTML={{ __html: html || '' }}
        />
        {ticks.map((t) => (
          <button
            key={t.top}
            title="Show annotations"
            style={{ top: t.top }}
            data-marker={t.id}
            className="paper-pin"
            onClick={() => onMarker?.(t.id)}
          >
            {t.count}
          </button>
        ))}
        {error && <p className="warning">{error}</p>}
      </div>
    </div>
  )
}
