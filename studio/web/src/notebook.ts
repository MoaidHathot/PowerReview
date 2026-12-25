import { subjectKey, type Anchor } from './api'

export type CardMemory = { mode?: string; text?: string }
/** A comment somebody started and hasn't saved: where it points and what it says. */
export type Unsaved = CardMemory & {
  id: number
  file: string
  anchor?: Anchor
  commit?: string
  comparison?: string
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
