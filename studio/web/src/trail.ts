/** A place inside a rendered page. */
export type ReadingSpot = { file: string; top: number }
type Page = {
  file: string
  top: () => number
  /** Scroll there. Back takes one jump away, forward makes it again. */
  go: (top: number, back: boolean) => void
}
type History = { leap: (from: ReadingSpot) => void; back: () => void }

// Following a link inside a document is a step like opening a review, so both are in one history. The window keeps
// it; the page only says where it was and goes where it is told.
let page: Page | undefined
let wanted: { spot: ReadingSpot; back: boolean } | undefined
let history: History | undefined
const readers = new Set<(file: string) => void>()

export const keepTrail = (h: History) => void (history = h)
export const reading = (): ReadingSpot | undefined => page && { file: page.file, top: page.top() }
export function leap() {
  const from = reading()
  if (from) history?.leap(from)
}
export const leapBack = () => history?.back()

export function openPage(next: Page) {
  page = next
  if (wanted?.spot.file === next.file) {
    const { spot, back } = wanted
    wanted = undefined
    next.go(spot.top, back)
  }
  return () => {
    if (page === next) page = undefined
  }
}
/** Go back to a place, even if its file has to be opened first. */
export function revisit(spot: ReadingSpot, back: boolean) {
  if (page?.file === spot.file) return page.go(spot.top, back)
  wanted = { spot, back }
  readers.forEach((open) => open(spot.file))
}
/** Whoever can open files hears which one is wanted, also when that was before it was there. */
export function onRevisit(open: (file: string) => void) {
  readers.add(open)
  if (wanted) open(wanted.spot.file)
  return () => void readers.delete(open)
}
/** The place can't be reached, so nothing should jump there later. */
export const giveUp = () => void (wanted = undefined)
