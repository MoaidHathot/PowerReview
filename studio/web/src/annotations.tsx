import { createContext, useContext, useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import type { editor } from 'monaco-editor/editor/editor.api.js'
import type { Anchor, Comment } from './api'
import { AlarmClock, Bot, Check, Cog, Info, UserRound, UserRoundCheck, Sparkles, CircleHelp } from './icons'
import { AiAsks, AiMark, AiWorking } from './glyphs'
import { Face } from './people'
import { isReady } from './triage'

export type Surface = 'source' | 'preview'
export type InlineThread = {
  id: string
  side: string
  line: number
  /** The pane it was opened in. Raw and rendered text both show it. */
  surface: Surface
  body: ReactNode
  reveal?: boolean
  /** Being written, so it stays in the pane where the writing started. */
  fresh?: boolean
  /** Whose colour the card wears. */
  tone?: string
}
// Allocate space for every anchor, but defer expensive Markdown/Monaco content
// until the card approaches the viewport. Never evict an in-progress editor.
export function InlineBody({ thread }: { thread: InlineThread }) {
  const ref = useRef<HTMLDivElement>(null)
  const [ready, render] = useState(!!thread.reveal)
  useLayoutEffect(() => {
    if (!ref.current || ready) return
    const observer = new IntersectionObserver(
      (rows) => {
        if (rows.some((r) => r.isIntersecting)) render(true)
      },
      { rootMargin: '620px' },
    )
    observer.observe(ref.current)
    return () => observer.disconnect()
  }, [ready])
  return ready || thread.reveal ? <>{thread.body}</> : <div ref={ref} className="thread-placeholder" />
}
export type Locate = () => { x: number; top: number; bottom: number; above?: boolean } | undefined
/** Does this comment point at lines of the version on screen? */
export const located = (c: Pick<Comment, 'start' | 'stale' | 'atOrigin' | 'place'>) =>
  !!c.start && (!c.stale || !!c.atOrigin || !!c.place)
export const lines = (c: Pick<Comment, 'start' | 'end'>) =>
  c.start ? `L${c.start}${c.end && c.end !== c.start ? `–${c.end}` : ''}` : ''
/** Where a passage is now, by its words. Words that occur twice, or hardly say anything, could be anywhere. */
export function relocate(source: string, at: Anchor): Anchor | undefined {
  const text = source.replace(/\r\n?/g, '\n'),
    sought = (at.text ?? '').replace(/\r\n?/g, '\n').replace(/\n$/, '')
  if (sought.trim().length < 6) return
  const first = text.indexOf(sought)
  if (first < 0 || text.indexOf(sought, first + 1) >= 0) return
  const start = text.slice(0, first).split('\n').length
  return { ...at, start, end: start + sought.split('\n').length - 1, col_start: undefined, col_end: undefined }
}
export const authorKinds = {
  you: ['You', UserRoundCheck],
  person: ['Person', UserRound],
  reviewer: ['PowerReviewer', Sparkles],
  external_ai: ['AI agent', Bot],
  automation: ['Automation', Cog],
  system: ['System', Info],
  unknown: ['Unknown', CircleHelp],
} as const
export type AuthorKind = keyof typeof authorKinds
export function identify(message: any, me?: string): AuthorKind {
  const author = message?.author
  if (me && author?.id?.toLowerCase() === me.toLowerCase()) return 'you'
  if (author?.kind === 'external_ai') return 'external_ai'
  // Old snapshots predate provider descriptors. Require both the service name
  // and the assistant's signature; prose alone cannot change a person's badge.
  if (!author?.kind && /^GitOps \(Git LowPriv\)$/i.test(author?.name || ''))
    return /PR Assistant/i.test(message.body) && /AI Code Review/i.test(message.body)
      ? 'external_ai'
      : 'automation'
  if (author?.kind === 'automation' || author?.kind === 'group') return 'automation'
  if (author?.kind === 'system') return 'system'
  if (author?.kind === 'person' || author?.unique_name?.includes('@')) return 'person'
  return 'unknown'
}
export function authorKind(c: Comment): AuthorKind {
  return c.authorKind || (c.ai ? 'reviewer' : c.mine ? 'you' : 'unknown')
}
/** Who wrote this. People have faces, reviewers and automation have marks. */
export function AuthorFace({
  kind,
  name,
  id,
  org,
  size = 24,
}: {
  kind: AuthorKind
  name: string
  id?: string
  org?: string
  size?: number
}) {
  const person = kind === 'you' || kind === 'person' || kind === 'unknown'
  return (
    <span className={'author-face ' + kind}>
      <Face
        name={name}
        id={id}
        org={org}
        size={size}
        kind={
          person ? 'person' : kind === 'reviewer' ? 'ai' : kind === 'external_ai' ? 'other_ai' : 'automation'
        }
        title={authorKinds[kind][0] === name ? name : `${name} · ${authorKinds[kind][0]}`}
      />
    </span>
  )
}
/** What your private conversations about each comment are doing, for its number in the text. */
export const AskedAbout = createContext<Map<string, 'needs' | 'working' | 'failed' | 'answered'>>(new Map())
// Shape says who (round: a person, square: a machine), the number says which.
export function Marker({ items }: { items: Comment[] }) {
  const asked = useContext(AskedAbout)
  // Only a conversation is here: the note itself, with the sign for how it stands.
  if (items[0].kind === 'talk') {
    const Sign = { needs: AiAsks, working: AiWorking, waiting: AiWorking }[items[0].status] ?? AiMark
    return <Sign size={18} />
  }
  const state = items.map((c) => asked.get(c.id)).find(Boolean)
  const news = items.some((c) => c.unread)
  // Nobody has to look at it now. What is left says that there was a comment, and by whom.
  if (items[0].quiet)
    return (
      <>
        {items[0].quiet.startsWith('Snoozed') && <AlarmClock className="snoozed" />}
        {!state && news && <i className="unread" />}
        {state && <i className="asked" data-state={state} />}
      </>
    )
  return (
    <>
      {items[0].ordinal}
      {items.length > 1 && '+'}
      {items.some(isReady) && (
        <i className="ready">
          <Check />
        </i>
      )}
      {!state && news && <i className="unread" />}
      {state && <i className="asked" data-state={state} />}
    </>
  )
}
/** What still needs somebody goes in front where several comments share a place. */
export const loudFirst = (items: Comment[]) =>
  items.some((c) => c.quiet) ? [...items].sort((a, b) => Number(!!a.quiet) - Number(!!b.quiet)) : items
export const tone = (c: Comment) => {
  if (c.kind === 'talk') return 'chat'
  const kind = authorKind(c)
  return kind === 'reviewer' ? 'ai' : kind === 'person' ? 'discussion' : kind
}
export function annotationTitle(c: Comment) {
  if (c.kind === 'talk') return `Your conversation · ${c.title} · ${lines(c)}`
  const kind =
    c.kind === 'finding'
      ? 'AI finding'
      : c.ai
        ? 'AI draft'
        : c.kind === 'thread'
          ? 'Discussion'
          : 'Personal draft'
  return `${c.ordinal ? `${c.ordinal} · ` : ''}${authorKinds[authorKind(c)][0]} · ${kind} · ${c.author} · ${lines(c)}${c.side === 'left' ? ' (original)' : ''}${isReady(c) ? ' · Approved' : ''}${c.quiet ? ` · ${c.quiet}` : ''}`
}
export function markerTitle(comments: Comment[]) {
  return (
    comments.map(annotationTitle).join('\n') +
    (comments[0].kind === 'talk' ? '\nClick to open it' : '\nClick to show or hide it in the text')
  )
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
      reveal = thread.reveal,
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
        if (thread.fresh) el.querySelector('textarea')?.focus({ preventScroll: true })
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
      data-tone={thread.tone}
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
      <InlineBody thread={thread} />
    </div>
  )
}

export function fullLine(file: string, side: string, line: number, text: string, origin: Surface): Anchor {
  return { file, side, start: line, end: line, text, origin }
}
