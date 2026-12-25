import type { Comment } from './api'
import type { Surface } from './annotations'

export type Box = { left: number; right: number; top: number; bottom: number }
export type Spot = { x: number; y: number }
/** A reading surface a note can point at: one side of the source, or the rendered page. */
export type Pane = {
  kind: Surface
  side: string
  file: string
  node: HTMLElement
  /** Where this comment starts, in window coordinates, even when scrolled out of view. */
  anchor: (c: Comment) => Spot | undefined
  /** Where the first line of its passage ends. The space after it is free for a line. */
  end: (c: Comment) => Spot | undefined
  /** An unused column beside the text, where a line can run without crossing words. */
  spine: () => number
}
const panes = new Set<Pane>()
export function registerPane(pane: Pane) {
  panes.add(pane)
  return () => void panes.delete(pane)
}
export function visibleBox(pane: Pane): Box {
  const own = pane.node.getBoundingClientRect(),
    stream = pane.node.closest('.change-stream')?.getBoundingClientRect()
  return {
    left: own.left,
    right: own.right,
    top: Math.max(own.top, stream ? stream.top + 46 : own.top),
    bottom: Math.min(own.bottom, stream?.bottom ?? own.bottom),
  }
}

// The pane under the note decides, never the scroll position. Otherwise the
// line jumps between source and rendered text while the reader scrolls. With
// every file in one scroll, several are on screen: only the comment's own counts.
export function paneFor(root: HTMLElement, note: Box, c: Comment) {
  const x = (note.left + note.right) / 2
  const options = [...panes]
    .filter(
      (p) =>
        root.contains(p.node) &&
        (!c.file || p.file === c.file) &&
        (p.kind === 'preview' ? c.side !== 'left' : p.side === c.side),
    )
    .map((pane) => ({ pane, box: visibleBox(pane) }))
    .filter(({ box }) => box.right - box.left > 40 && box.bottom - box.top > 20)
  const distance = (b: Box) => (x < b.left ? b.left - x : x > b.right ? x - b.right : 0)
  return options.sort((a, b) => distance(a.box) - distance(b.box))[0]
}
