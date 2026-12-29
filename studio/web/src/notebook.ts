import { useSyncExternalStore } from 'react'
import { subjectKey, type Anchor } from './api'

export type CardMemory = {
  mode?: string
  text?: string
  /** Chosen for this text alone. Without it, the usual choice applies. */
  approve?: boolean
  /** Its whole text is on screen. */
  open?: boolean
  /** The copy of the card somebody is writing in. */
  seat?: string
  turn?: number
  /** The conversation it was written from, and what its author has to look at before others read it. */
  from?: { topic: string; name: string; message?: string }
  notes?: string[]
}
/** A comment somebody started and hasn't saved: where it points and what it says. */
export type Unsaved = CardMemory & {
  id: number
  file: string
  anchor?: Anchor
  commit?: string
  comparison?: string
  /** About everything, not about the file it waits in. */
  general?: boolean
}
type Notebook = { cards: Map<string, CardMemory>; files: Map<string, Unsaved> }

// Half-written text outlives its card, file, version and tab. It stays in memory
// only: whether it becomes a draft is still the writer's decision.
const notebooks = new Map<string, Notebook>()
export function notebookFor(url: string) {
  const key = subjectKey(url)
  let book = notebooks.get(key)
  if (!book) notebooks.set(key, (book = { cards: new Map(), files: new Map() }))
  return book
}
let ids = 0
export const blank = (file: string, anchor?: Anchor, commit?: string, comparison?: string): Unsaved => ({
  id: ++ids,
  file,
  anchor,
  commit,
  comparison,
})
export const written = (note?: CardMemory) => !!note?.text?.trim()

// One comment can be on screen twice, in the raw and in the rendered text. Both
// copies read and change the same memory, so they never disagree.
const readers = new Set<() => void>()
const subscribe = (read: () => void) => {
  readers.add(read)
  return () => void readers.delete(read)
}
export function jot(memory: CardMemory, change: Partial<CardMemory>) {
  Object.assign(memory, change)
  memory.turn = (memory.turn ?? 0) + 1
  readers.forEach((read) => read())
}
export function useCard(memory: CardMemory) {
  useSyncExternalStore(subscribe, () => memory.turn ?? 0)
  return (change: Partial<CardMemory>) => jot(memory, change)
}
