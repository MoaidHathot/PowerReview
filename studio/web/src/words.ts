/** What changed between two texts, word by word. Words that stay together are shown together. */
export type Piece = { text: string; sign?: '+' | '-' }

const tokens = (text: string) => text.match(/\s+|[\p{L}\p{N}_'’]+|[^\s\p{L}\p{N}_]/gu) ?? []

export function compareWords(before: string, after: string): Piece[] {
  const a = tokens(before),
    b = tokens(after)
  let start = 0,
    end = 0
  while (start < a.length && start < b.length && a[start] === b[start]) start++
  while (end < a.length - start && end < b.length - start && a[a.length - 1 - end] === b[b.length - 1 - end])
    end++
  const x = a.slice(start, a.length - end),
    y = b.slice(start, b.length - end),
    pieces: Piece[] = []
  const add = (text: string, sign?: '+' | '-') => {
    const last = pieces[pieces.length - 1]
    if (last && last.sign === sign) last.text += text
    else if (text) pieces.push({ text, sign })
  }
  add(a.slice(0, start).join(''))
  if (x.length * y.length > 4_000_000) {
    add(x.join(''), '-')
    add(y.join(''), '+')
  } else {
    // The longest run of words both have, found from the end so it can be read from the start.
    const width = y.length + 1,
      best = new Uint32Array((x.length + 1) * width)
    for (let i = x.length - 1; i >= 0; i--)
      for (let j = y.length - 1; j >= 0; j--)
        best[i * width + j] =
          x[i] === y[j]
            ? best[(i + 1) * width + j + 1] + (x[i].trim() ? 2 : 1)
            : Math.max(best[(i + 1) * width + j], best[i * width + j + 1])
    let gone = '',
      came = ''
    const flush = () => {
      add(gone, '-')
      add(came, '+')
      gone = came = ''
    }
    for (let i = 0, j = 0; i < x.length || j < y.length; ) {
      if (i < x.length && j < y.length && x[i] === y[j]) {
        // One space between two changed words belongs to the change.
        const lone =
          !x[i].trim() && (gone || came) && i + 1 < x.length && j + 1 < y.length && x[i + 1] !== y[j + 1]
        if (lone) {
          gone += x[i]
          came += y[j]
        } else {
          flush()
          add(x[i])
        }
        i++
        j++
      } else if (j >= y.length || (i < x.length && best[(i + 1) * width + j] >= best[i * width + j + 1]))
        gone += x[i++]
      else came += y[j++]
    }
    flush()
  }
  add(a.slice(a.length - end).join(''))
  return pieces
}
