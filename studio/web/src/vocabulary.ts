import { nameOf, subjectKey, type Diff } from './api'

/** Something to finish a word with. */
export type Completion = {
  label: string
  /** What goes into the comment. */
  text: string
  kind: 'name' | 'file' | 'label' | 'snippet'
  detail?: string
}
type Book = {
  /** Every name in the code somebody opened, and the files it is in. */
  names: Map<string, Set<string>>
  /** The words those names are made of. A comment may use them too. */
  parts: Set<string>
  seen: Map<string, string>
}
const books = new Map<string, Book>()
function bookOf(url: string) {
  const key = subjectKey(url)
  let book = books.get(key)
  if (!book) books.set(key, (book = { names: new Map(), parts: new Set(), seen: new Map() }))
  return book
}

const word = /[\p{L}_$][\p{L}\p{N}_$]{2,79}/gu
const keywords = new Set(
  'abstract and async await base bool break byte case catch char class const continue decimal def default del delegate double elif else enum event except explicit export extends extern false False finally fixed float for foreach from function get global goto implements implicit import init int interface internal is lambda let lock long namespace new None not null object operator out override params partial pass private protected public raise readonly record ref required return sbyte sealed self set short sizeof static string struct super switch this throw true True try typeof uint ulong unchecked undefined unsafe ushort using var virtual void volatile where while with yield'.split(
    ' ',
  ),
)
const partsOf = (name: string) => name.match(/\p{Lu}?\p{Ll}+|\p{Lu}+(?!\p{Ll})|\d+/gu) ?? []
/** Nobody would write it like this outside of code. */
const coded = (name: string) => /[\p{Ll}\d]\p{Lu}|\p{Lu}{2}\p{Ll}|[_$]|\p{L}\d/u.test(name)
const idle = (run: () => void) =>
  window.requestIdleCallback ? window.requestIdleCallback(run, { timeout: 1500 }) : window.setTimeout(run, 60)

/** Remember the names in a file that was just opened. Nothing is fetched for this. */
export function learn(url: string, diff: Diff) {
  const book = bookOf(url),
    version = `${diff.left.revision} ${diff.right.revision}`
  if (book.seen.get(diff.path) === version) return
  book.seen.set(diff.path, version)
  idle(() => {
    const count = new Map<string, number>()
    for (const text of [diff.right.text, diff.left.text])
      for (const [name] of (text ?? '').slice(0, 500000).matchAll(word))
        count.set(name, (count.get(name) ?? 0) + 1)
    for (const [name, times] of count) {
      if (keywords.has(name)) continue
      const places = book.names.get(name)
      if (places) places.add(diff.path)
      else book.names.set(name, new Set([diff.path]))
      // A comment in the code can have typos of its own, so a plain word has to occur more often to count.
      if (coded(name) || times > 2) for (const part of partsOf(name)) book.parts.add(part.toLowerCase())
    }
  })
}
/** A word the code of this review uses is no typo. */
export const familiar = (url: string, text: string) => bookOf(url).parts.has(text.toLowerCase())

const labels: [string, string][] = [
  ['nit', 'A detail. Fine to leave as it is'],
  ['question', 'You want to understand'],
  ['suggestion', 'Another way to do it'],
  ['issue', 'Something is wrong'],
  ['bug', 'It fails, and you can say when'],
  ['praise', 'Something you like'],
  ['note', 'Good to know'],
  ['blocker', 'This has to change before it merges'],
  ['security', 'A risk'],
]

export function complete({
  url,
  typed,
  file,
  files,
  near = '',
  snippets,
  code,
  first,
  asked,
}: {
  url: string
  typed: string
  /** The file the comment is about, and every other file in the review. */
  file?: string
  files: string[]
  /** The lines it is about. Their names are the likeliest. */
  near?: string
  snippets: Record<string, string>
  /** Inside `backticks`. */
  code: boolean
  /** Nothing else is on this line yet. */
  first: boolean
  /** Ctrl+Space. Otherwise only offer what is likely. */
  asked: boolean
}): Completion[] {
  const low = typed.toLowerCase(),
    found: (Completion & { score: number })[] = []
  const match = (name: string) => {
    if (name === typed) return 0
    if (!typed) return asked ? 10 : 0
    if (name.startsWith(typed)) return 100
    const lower = name.toLowerCase()
    if (lower.startsWith(low)) return 85
    // gba finds GetBlobsAsync.
    if (
      low.length > 1 &&
      lower[0] === low[0] &&
      partsOf(name)
        .map((p) => p[0])
        .join('')
        .toLowerCase()
        .startsWith(low)
    )
      return 65
    return low.length > 2 && lower.includes(low) ? 35 : 0
  }
  if (!code) {
    for (const [name, text] of Object.entries(snippets)) {
      const score = match(name)
      if (score > 80 || (asked && score))
        found.push({ kind: 'snippet', label: name, text, detail: text, score: score + 60 })
    }
    if (first)
      for (const [i, [name, detail]] of labels.entries()) {
        const score = match(name)
        if ((score > 80 && typed.length > 1) || (asked && score))
          found.push({
            kind: 'label',
            label: name + ':',
            text: name + ': ',
            detail,
            score: score + 30 - i / 10,
          })
      }
  }
  // Ordinary words shouldn't bring up a list all the time. A capital inside, or a longer start, is a better sign.
  const likely = /[\p{Lu}\d_]/u.test(typed.slice(1)) ? 2 : /^\p{Lu}/u.test(typed) ? 3 : 4
  if (asked || typed.length >= (code ? 1 : likely)) {
    const close = new Set(near.match(word) ?? [])
    for (const [name, places] of bookOf(url).names) {
      const score = match(name)
      if (!score || (!code && !asked && (!coded(name) || score < 60)) || (!typed && !close.has(name))) continue
      const here = !!file && places.has(file)
      found.push({
        kind: 'name',
        label: name,
        text: name,
        detail: here
          ? 'This file'
          : nameOf([...places][0]) + (places.size > 1 ? ` and ${places.size - 1} more` : ''),
        score: score + (close.has(name) ? 25 : here ? 12 : 0) + (coded(name) ? 5 : 0) - name.length / 20,
      })
    }
    if (typed)
      for (const path of files) {
        const name = nameOf(path),
          score = match(name)
        if (score > (asked || code ? 0 : 80))
          found.push({
            kind: 'file',
            label: name,
            text: name,
            detail: path === name ? 'File' : path,
            score: score - 4,
          })
      }
  }
  const taken = new Set<string>()
  return found
    .sort((a, b) => b.score - a.score || a.label.length - b.label.length || a.label.localeCompare(b.label))
    .filter((c) => !taken.has(c.label) && taken.add(c.label))
    .slice(0, 8)
}
