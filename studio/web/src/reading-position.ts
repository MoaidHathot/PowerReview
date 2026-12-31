import { useLayoutEffect, useRef } from 'react'
import type { editor } from 'monaco-editor/editor/editor.api.js'
import type { BookmarkPosition } from './layout'

export function lineStarts(source: string) {
  const starts = [0]
  for (let i = source.indexOf('\n'); i >= 0; i = source.indexOf('\n', i + 1)) starts.push(i + 1)
  return starts
}

/** Where a line of one version is in another: beside the nearest line that both have exactly once. */
export function carryLine(before: string, after: string, line: number) {
  // The top stays the top, whatever was put above the first line.
  if (before === after || line < 2) return line
  const a = before.split('\n'),
    b = after.split('\n'),
    count = (lines: string[]) => {
      const seen = new Map<string, number>()
      lines.forEach((l, i) => l.trim().length > 3 && seen.set(l, seen.has(l) ? -1 : i))
      return seen
    },
    [old, now] = [count(a), count(b)],
    whole = Math.floor(line) - 1
  for (let d = 0; d < a.length; d++)
    for (const at of d ? [whole - d, whole + d] : [whole]) {
      const text = a[at],
        to = text === undefined || old.get(text) !== at ? undefined : now.get(text)
      if (to !== undefined && to >= 0) return Math.max(1, Math.min(b.length, line + to - at))
    }
  return Math.min(line, b.length)
}

// A source line can be a tall heading, a wrapped row, or invisible Markdown
// syntax. Interpolate between real Markdown source spans rather than percentages.
type Stop = { line: number; raw: number; paper: number }
function map(stops: Stop[], value: number, from: keyof Stop, to: keyof Stop) {
  let lo = 0,
    hi = stops.length - 1
  while (lo + 1 < hi) {
    const mid = (lo + hi) >>> 1
    if (stops[mid][from] <= value) lo = mid
    else hi = mid
  }
  const a = stops[lo],
    b = stops[hi],
    span = b[from] - a[from]
  const ratio = span ? Math.max(0, Math.min(1, (value - a[from]) / span)) : 0
  return a[to] + ratio * (b[to] - a[to])
}

export function useReadingPosition(
  source: string,
  raw: editor.ICodeEditor | undefined,
  paper: HTMLElement | null,
  initial: BookmarkPosition | undefined,
  remember: (value: BookmarkPosition) => void,
) {
  const bookmark = useRef({
    source,
    line: initial?.line ?? 1,
    bottom: initial?.bottom ?? false,
    left: initial?.left ?? 0,
  })
  useLayoutEffect(() => {
    if (!raw && !paper) return
    if (bookmark.current.source !== source) bookmark.current = { source, line: 1, bottom: false, left: 0 }
    const here = bookmark.current
    const starts = lineStarts(source)
    let rawMax = 0,
      paperMax = 0,
      stops: Stop[] = []
    let writingRaw = false,
      writtenPaper = -1,
      frame = 0
    function measure() {
      frame = 0
      rawMax = raw ? Math.max(0, raw.getScrollHeight() - raw.getLayoutInfo().height) : 0
      paperMax = paper ? Math.max(0, paper.scrollHeight - paper.clientHeight) : 0
      stops = [{ line: 1, raw: 0, paper: 0 }]
      if (!paper) return
      const origin = paper.getBoundingClientRect().top - paper.scrollTop
      let n = 0
      for (const el of paper.querySelectorAll<HTMLElement>('[data-pr-start]')) {
        const start = Number(el.dataset.prStart)
        while (n + 1 < starts.length && starts[n + 1] <= start) n++
        const prev = stops[stops.length - 1]
        if (n + 1 <= prev.line || start < starts[n]) continue
        const y = el.getBoundingClientRect().top - origin
        const x = raw?.getTopForLineNumber(n + 1) ?? 0
        if (y >= paperMax || (rawMax && x >= rawMax)) break
        if (y > prev.paper && (!rawMax || x > prev.raw)) stops.push({ line: n + 1, raw: x, paper: y })
      }
      stops.push({ line: starts.length + 1, raw: rawMax, paper: paperMax })
    }
    const schedule = () => {
      if (!frame)
        frame = requestAnimationFrame(() => {
          measure()
          // Wrapping and a resized inspector change the physical heights of both
          // views. Use Monaco's retained top line with the new block positions.
          if (raw && paper && rawMax && paperMax) writePaper(map(stops, raw.getScrollTop(), 'raw', 'paper'))
        })
    }
    const writePaper = (y: number) => {
      if (!paper || !paperMax) return
      paper.scrollTop = y
      writtenPaper = paper.scrollTop
    }
    const writeRaw = (y: number) => {
      if (!raw || !rawMax) return
      writingRaw = true
      try {
        raw.setScrollTop(y)
      } finally {
        writingRaw = false
      }
    }
    function fromPaper() {
      if (!paper || !paperMax || Math.abs(writtenPaper - paper.scrollTop) < 0.5) return
      writtenPaper = -1
      here.line = map(stops, paper.scrollTop, 'paper', 'line')
      here.bottom = paperMax - paper.scrollTop < 1
      remember({ line: here.line, bottom: here.bottom, left: here.left })
      writeRaw(map(stops, paper.scrollTop, 'paper', 'raw'))
    }
    measure()
    // Only restore when mounting a pane. Re-highlighting text or updating a
    // comment must never scroll the pane the reader is interacting with.
    if (here.line > 1 || here.bottom) {
      const line = Math.min(starts.length, Math.floor(here.line))
      writeRaw(here.bottom ? rawMax : (raw?.getTopForLineNumber(line) ?? 0))
      if (paper) writePaper(here.bottom ? paperMax : map(stops, here.line, 'line', 'paper'))
    }
    if (raw && here.left) raw.setScrollLeft(here.left)
    const scroll = raw?.onDidScrollChange((e) => {
      if ((!e.scrollTopChanged && !e.scrollLeftChanged) || writingRaw) return
      here.left = e.scrollLeft
      here.line = raw.getVisibleRanges()[0]?.startLineNumber ?? 1
      here.bottom = rawMax > 0 && rawMax - e.scrollTop < 1
      remember({ line: here.line, bottom: here.bottom, left: here.left })
      if (paper && rawMax) writePaper(map(stops, e.scrollTop, 'raw', 'paper'))
    })
    const layout = raw?.onDidLayoutChange(schedule)
    const size = raw?.onDidContentSizeChange(schedule)
    const observer = new ResizeObserver(schedule)
    if (paper) {
      paper.addEventListener('scroll', fromPaper, { passive: true })
      observer.observe(paper)
      if (paper.firstElementChild) observer.observe(paper.firstElementChild)
    }
    return () => {
      scroll?.dispose()
      layout?.dispose()
      size?.dispose()
      paper?.removeEventListener('scroll', fromPaper)
      observer.disconnect()
      cancelAnimationFrame(frame)
    }
  }, [source, raw, paper])
}
