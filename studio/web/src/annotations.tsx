import { useLayoutEffect, useRef, type ReactNode } from 'react'
import type { editor } from 'monaco-editor/editor/editor.api.js'
import type { Anchor, Comment } from './api'

export type Surface = 'source' | 'preview'
export type InlineThread = { id: string; side: string; line: number; surface: Surface; body: ReactNode }
export type Locate = () => { x: number; top: number; bottom: number; above?: boolean } | undefined
export const lines = (c: Pick<Comment, 'start' | 'end'>) =>
  c.start ? `L${c.start}${c.end && c.end !== c.start ? `–${c.end}` : ''}` : ''
export const tone = (c: Comment) => (c.ai ? 'ai' : 'discussion')
export function annotationTitle(c: Comment) {
  const kind =
    c.kind === 'finding'
      ? 'AI finding'
      : c.ai
        ? 'AI draft'
        : c.kind === 'thread'
          ? 'Discussion'
          : 'Personal draft'
  return `${c.ordinal ? `${c.ordinal} · ` : ''}${kind} · ${c.author} · ${lines(c)}${c.side === 'left' ? ' (original)' : ''}`
}
export function markerTitle(comments: Comment[]) {
  return comments.map(annotationTitle).join('\n') + '\nClick to read inline · Click the line number to comment'
}
export const traceClass = (id: string) => `trace-${id.replace(/[^\w-]/g, '_')}`

// Position relative to the editor viewport, never the window or the bottom bar.
export function SelectionTools({
  locate,
  pane,
  children,
}: {
  locate: Locate
  pane?: editor.ICodeEditor
  children: ReactNode
}) {
  const menu = useRef<HTMLDivElement>(null)
  useLayoutEffect(() => {
    const node = menu.current!,
      host = node.parentElement!
    const place = () => {
      const point = locate(),
        box = host.getBoundingClientRect()
      if (!point || point.bottom < box.top || point.top > box.bottom) {
        node.style.visibility = 'hidden'
        return
      }
      const w = node.offsetWidth,
        h = node.offsetHeight
      const below = point.bottom - box.top + 8,
        above = point.top - box.top - h - 8
      const y = (point.above || below + h > box.height - 5) && above >= 5 ? above : below
      node.style.left = `${Math.max(5, Math.min(box.width - w - 5, point.x - box.left - w / 2))}px`
      node.style.top = `${Math.max(5, Math.min(box.height - h - 5, y))}px`
      node.style.visibility = 'visible'
    }
    place()
    const observer = new ResizeObserver(place)
    observer.observe(host)
    observer.observe(node)
    const scroll = pane?.onDidScrollChange(place)
    host.addEventListener('scroll', place, true)
    return () => {
      observer.disconnect()
      scroll?.dispose()
      host.removeEventListener('scroll', place, true)
    }
  }, [locate, pane])
  return (
    <div
      className="selection-menu"
      ref={menu}
      role="toolbar"
      aria-label="Selection actions"
      onMouseDown={(e) => e.preventDefault()}
    >
      {children}
    </div>
  )
}

// Reserve real space in Monaco's diff layout. The controls live in a sibling
// layer so typing, selection, wheel scrolling and buttons work as ordinary HTML.
export function CodeThread({ pane, thread }: { pane: editor.ICodeEditor; thread: InlineThread }) {
  const ref = useRef<HTMLDivElement>(null)
  useLayoutEffect(() => {
    const el = ref.current!,
      parent = el.parentElement!,
      editor = pane.getDomNode()!
    const model = pane.getModel()
    if (!model) return
    const line = Math.min(model.getLineCount(), thread.line)
    let zoneId = '',
      reveal = true,
      frame = 0
    function layout() {
      const bounds = parent.getBoundingClientRect(),
        rect = editor.getBoundingClientRect()
      const inset = Math.min(38, Math.max(0, rect.width - 310))
      const width = Math.max(286, rect.width - inset - 14)
      el.style.width = `${Math.min(bounds.width - 12, width, 780)}px`
      el.style.left = `${Math.max(6, Math.min(rect.left - bounds.left + inset, bounds.width - el.offsetWidth - 8))}px`
    }
    const zone: editor.IViewZone = {
      afterLineNumber: line,
      heightInPx: 1,
      showInHiddenAreas: true,
      domNode: document.createElement('div'),
      onDomNodeTop: (y) => {
        el.style.top = `${y + editor.getBoundingClientRect().top - parent.getBoundingClientRect().top}px`
      },
    }
    layout()
    zone.heightInPx = el.offsetHeight
    pane.changeViewZones((changes) => {
      zoneId = changes.addZone(zone)
    })
    function measure() {
      const height = el.offsetHeight
      if (height && zone.heightInPx !== height) {
        zone.heightInPx = height
        pane.changeViewZones((changes) => changes.layoutZone(zoneId))
      }
      if (reveal) {
        reveal = false
        const pos = pane.getScrolledVisiblePosition({ lineNumber: line, column: model!.getLineMaxColumn(line) })
        if (pos) {
          const overflow = pos.top + pos.height + height + 16 - parent.clientHeight
          if (overflow > 0 || pos.top < 0)
            pane.setScrollTop(pane.getScrollTop() + Math.min(overflow, pos.top - 28))
        }
        el.querySelector('textarea')?.focus({ preventScroll: true })
      }
    }
    frame = requestAnimationFrame(measure)
    const resize = new ResizeObserver(measure)
    resize.observe(el)
    const listener = pane.onDidLayoutChange(layout)
    return () => {
      cancelAnimationFrame(frame)
      listener.dispose()
      resize.disconnect()
      if (pane.getModel()) pane.changeViewZones((changes) => changes.removeZone(zoneId))
    }
  }, [pane, thread.id, thread.line])
  return (
    <div
      className="inline-thread code-thread"
      ref={ref}
      data-after-line={thread.line}
      onWheel={(event) => {
        if (event.ctrlKey || !event.deltaY) return
        for (
          let node = event.target as HTMLElement;
          node && node !== event.currentTarget;
          node = node.parentElement!
        ) {
          if (
            node.scrollHeight > node.clientHeight &&
            (event.deltaY < 0 ? node.scrollTop > 0 : node.scrollTop + node.clientHeight < node.scrollHeight - 1)
          )
            return
        }
        pane.setScrollTop(pane.getScrollTop() + event.deltaY)
      }}
    >
      {thread.body}
    </div>
  )
}

export function fullLine(file: string, side: string, line: number, text: string, origin: Surface): Anchor {
  return { file, side, start: line, end: line, text, origin }
}
