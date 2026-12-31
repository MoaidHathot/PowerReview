import { useCallback, useLayoutEffect, useRef, useState } from 'react'
import { api, report, type Mode, type View } from './api'
import type { Surface } from './annotations'
import type { Sort } from './triage'
import type { TrackedView } from './change-nav'

/** Where comments live until someone places them one by one. */
export const layouts = {
  sidebar: ['In the panel', 'Beside the code'],
  inline: ['In the text', 'Under the lines they are about'],
  floating: ['Floating', 'In a stack you can move'],
  markers: ['Numbers only', 'Click one to read its comment'],
} as const
export type LayoutChoice = keyof typeof layouts
// `mixed` is an older name for the panel. Arrangements saved under it stay valid.
export type CommentLayout = LayoutChoice | 'mixed'
export const layoutChoice = (layout: CommentLayout = 'mixed'): LayoutChoice =>
  layout === 'mixed' ? 'sidebar' : layout
/** How much of a comment is on screen. */
export const densities = {
  expanded: ['Whole', 'The discussion and what you can do'],
  minimized: ['Short', 'Who, how it stands and the first words'],
  compact: ['One line', 'A list to look through'],
} as const
export type Density = keyof typeof densities
export type Placement = { surface: Surface | 'panel'; group?: string[] }
export type Point = [number, number]
export type AttentionMark = { version: string; assessment?: string; until?: number }
export type BookmarkPosition = { line: number; bottom: boolean; left?: number }
type Deck = {
  inline?: Record<string, Placement>
  floats?: Record<string, Point>
  pinned?: string[]
  stack?: string[]
  stackPosition?: Point
  /** Written by older versions. */
  minimized?: string[]
  density?: Record<string, Density>
  replies?: Record<string, boolean>
}
type Reader = { mode?: Mode; wrap?: boolean; hidden?: boolean }
type Panes = {
  continuous?: boolean
  streamReader?: Reader
  layout?: CommentLayout
  fileOnly?: boolean
  left?: boolean
  /** The file list in a review with a single file. */
  single?: boolean
  right?: boolean
  width?: number
  treeWidth?: number
  split?: number
  sort?: Sort
  /** For comments in the panel nobody opened or closed one by one. */
  density?: Density
  /** Comment sections somebody opened or closed. */
  sections?: Record<string, boolean>
  /** How comments from conversations sound. */
  draft?: import('./drafting').Manner
}
type Review = {
  attention?: Record<string, AttentionMark>
  file?: string
  files?: Record<string, string>
  readers?: Record<string, Reader>
  decks?: Record<string, Deck>
  positions?: Record<string, BookmarkPosition>
  /** How a document is read, whichever versions are compared. */
  pages?: Record<string, Page>
  /** How far the reader is with what changed since the last review. */
  trail?: import('./catch-up').Trail
}
type Page = { tracked?: boolean; mode?: Mode; view?: TrackedView }
export type Layout = { panes: Panes; review: Review }

declare global {
  interface Window {
    studioArrangement?: () => Layout & { url: string; through?: number }
  }
}

// Presentation is separate from the revisioned review session. Only identifiers,
// preferences and coordinates are stored; never source, draft or comment bodies.
export function useReviewLayout(
  url: string,
  view: View,
  from?: number,
  to?: number,
  witnessed: () => number | undefined = () => undefined,
) {
  const seen = useRef(witnessed)
  seen.current = witnessed
  const [panes, setPanes] = useState<Panes>(view.layout?.panes ?? {})
  const [review, setReview] = useState<Review>(view.layout?.review ?? {})
  const positions = useRef<Record<string, BookmarkPosition>>({ ...review.positions })
  const latest = useRef({ review, panes })
  const timer = useRef<number | undefined>(undefined)
  const snapshot = useCallback(() => {
    const { panes, review } = latest.current
    return { url, panes, review: { ...review, positions: positions.current } }
  }, [url])
  const save = useCallback(() => {
    if (timer.current === undefined) return
    window.clearTimeout(timer.current)
    timer.current = undefined
    api('arrange', snapshot()).catch(report)
  }, [snapshot])
  const schedule = useCallback(() => {
    window.clearTimeout(timer.current)
    timer.current = window.setTimeout(save, 200)
  }, [save])
  useLayoutEffect(() => {
    if (latest.current.review !== review || latest.current.panes !== panes) {
      latest.current = { review, panes }
      schedule()
    }
  }, [review, panes, schedule])
  useLayoutEffect(() => {
    // WebView2 can be disposed before pagehide on Alt+F4. The native host reads
    // the last snapshot before disposing the web view and workspace, together
    // with how far into the change history the reader got.
    window.studioArrangement = () => ({ ...snapshot(), through: seen.current() })
    window.addEventListener('pagehide', save)
    window.addEventListener('blur', save)
    return () => {
      delete window.studioArrangement
      window.removeEventListener('pagehide', save)
      window.removeEventListener('blur', save)
      save()
    }
  }, [save, snapshot])
  const destination = to || (view.capabilities?.remote && view.session.iteration.id) || view.comparison
  const comparison = JSON.stringify([from || 0, destination])
  const file = review.files?.[comparison] ?? review.file ?? ''
  const layout = panes.layout ?? 'mixed'
  const keyFor = (path: string) => JSON.stringify([from || 0, destination, path])
  const key = keyFor(file)
  const reader = review.readers?.[key] ?? {}
  function updateReader(patch: Reader, path = file) {
    const k = keyFor(path)
    setReview((old) => ({ ...old, readers: { ...old.readers, [k]: { ...old.readers?.[k], ...patch } } }))
  }
  function cards(panel: string, runId?: string, path = file) {
    const scope = JSON.stringify([keyFor(path), panel === 'Agent' ? runId || 'agent' : 'discuss', layout])
    const deck = review.decks?.[scope] ?? {}
    const update = (change: Partial<Deck> | ((old: Deck) => Deck)) =>
      setReview((prev) => {
        const old = prev.decks?.[scope] ?? {}
        const next = typeof change === 'function' ? change(old) : { ...old, ...change }
        return { ...prev, decks: { ...prev.decks, [scope]: next } }
      })
    return { deck, update }
  }
  const remember = useCallback(
    (position: BookmarkPosition) => {
      positions.current[key] = position
      schedule()
    },
    [key, schedule],
  )
  return {
    attention: review.attention,
    markAttention: (id: string, mark?: AttentionMark) =>
      setReview((old) => {
        const attention = { ...old.attention }
        if (mark) attention[id] = mark
        else delete attention[id]
        return { ...old, attention }
      }),
    comparison,
    panes,
    layout,
    options: (change: Panes) => setPanes((old) => ({ ...old, ...change })),
    cards,
    reader,
    readerOf: (path: string) => review.readers?.[keyFor(path)] ?? {},
    updateReader,
    trail: review.trail,
    follow: (trail: Review['trail']) => setReview((old) => ({ ...old, trail })),
    pageOf: (path: string): Page => review.pages?.[path] ?? {},
    updatePage: (path: string, change: Page) =>
      setReview((old) => ({ ...old, pages: { ...old.pages, [path]: { ...old.pages?.[path], ...change } } })),
    file,
    choose: (file: string) =>
      setReview((old) => ({
        ...old,
        file: from || to ? old.file : file,
        files: { ...old.files, [comparison]: file },
      })),
    key,
    initialPosition: positions.current[key],
    /** Where somebody is in what is on screen, and a place to begin in what comes next. */
    positionOf: (key: string) => positions.current[key],
    begin: (key: string, position: BookmarkPosition) => void (positions.current[key] = position),
    remember,
  }
}
