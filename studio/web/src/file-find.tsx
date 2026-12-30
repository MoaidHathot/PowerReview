import { useEffect, useRef, useState } from 'react'
import { ArrowDown, ArrowUp, CaseSensitive, X } from './icons'
import { reveal } from './tracked'
import type { editor } from 'monaco-editor/editor/editor.api.js'

export function centerStreamLine(pane: editor.ICodeEditor, line: number) {
  const node = pane.getDomNode(),
    stream = node?.closest<HTMLElement>('.change-stream')
  if (!stream || !node) return
  pane.layout()
  stream.scrollTop +=
    node.getBoundingClientRect().top -
    stream.getBoundingClientRect().top +
    pane.getTopForLineNumber(line) -
    pane.getScrollTop() -
    Math.max(85, stream.clientHeight * 0.32)
}

/** Bring a line of the long page into view, and again whenever folded code around
 * it opens or its file changes height. The reader's next move ends that. */
function holdStreamLine(pane: editor.ICodeEditor, line: number) {
  const node = pane.getDomNode(),
    stream = node?.closest<HTMLElement>('.change-stream')
  if (!node || !stream) return
  let frame = 0
  const center = () => {
    cancelAnimationFrame(frame)
    frame = requestAnimationFrame(() => centerStreamLine(pane, line))
  }
  const size = new ResizeObserver(center)
  size.observe(node)
  const folds = pane.onDidChangeHiddenAreas(center)
  const moves = ['wheel', 'pointerdown', 'keydown']
  const release = () => {
    cancelAnimationFrame(frame)
    size.disconnect()
    folds.dispose()
    for (const move of moves) stream.removeEventListener(move, release, true)
  }
  for (const move of moves) stream.addEventListener(move, release, { capture: true, passive: true })
  return release
}

// Match across inline Markdown formatting, but never across paragraphs, table
// cells or embedded discussions. Highlight ranges without rewriting the DOM.
function renderedMatches(paper: HTMLElement, text: string, sensitive: boolean) {
  const root = paper.querySelector('.markdown')!
  const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT)
  const blocks = new Map<Element, Text[]>()
  while (walker.nextNode()) {
    const node = walker.currentNode as Text,
      el = node.parentElement!
    if (el.closest('.inline-thread, .snippet-head, .gone, .still > summary') || !node.length) continue
    const block = el.closest('p,li,td,th,h1,h2,h3,h4,h5,h6,pre,blockquote') || el
    if (!blocks.has(block)) blocks.set(block, [])
    blocks.get(block)!.push(node)
  }
  const found: Range[] = []
  const literal = new RegExp(text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'), sensitive ? 'gu' : 'giu')
  for (const nodes of blocks.values()) {
    const value = nodes.map((n) => n.data).join('')
    for (const match of value.matchAll(literal)) {
      const range = document.createRange()
      let start = match.index!,
        end = start + match[0].length
      for (const node of nodes) {
        if (start >= 0 && start < node.length) range.setStart(node, start)
        if (end <= node.length) {
          range.setEnd(node, end)
          break
        }
        start -= node.length
        end -= node.length
      }
      found.push(range)
      if (found.length >= 2000) return found
    }
  }
  return found
}

export function FileFind({
  panes,
  paper,
  scope,
  close,
}: {
  panes: Record<string, editor.ICodeEditor>
  paper: HTMLElement | null
  scope: string
  close: () => void
}) {
  const [text, change] = useState(''),
    [matchCase, toggle] = useState(false),
    [index, go] = useState(0),
    [count, total] = useState(0)
  const [area, setArea] = useState(scope)
  const input = useRef<HTMLInputElement>(null)
  const targets = [...Object.keys(panes), ...(paper ? ['rendered'] : [])]
  const target = targets.includes(area) ? area : targets[0]
  const pane = panes[target]
  useEffect(() => {
    if (!text) {
      total(0)
      return
    }
    if (pane) {
      const model = pane.getModel()
      if (!model) return
      const matches = model.findMatches(text, false, false, matchCase, null, false, 2000)
      total(matches.length)
      const marks = pane.createDecorationsCollection(
        matches.map(({ range }, i) => ({
          range,
          options: { inlineClassName: i === index ? 'file-hit current' : 'file-hit' },
        })),
      )
      let release: (() => void) | undefined
      if (matches[index]) {
        const range = matches[index].range
        pane.setPosition(range.getStartPosition())
        pane.revealRangeInCenter(range)
        release = holdStreamLine(pane, range.startLineNumber)
      }
      return () => {
        release?.()
        marks.clear()
      }
    }
    if (!paper) return
    const matches = renderedMatches(paper, text, matchCase)
    total(matches.length)
    const css = (CSS as any).highlights,
      H = (window as any).Highlight
    if (css && H) {
      css.set('file-hits', new H(...matches))
      if (matches[index]) css.set('file-current', new H(matches[index]))
    }
    if (matches[index]) {
      reveal(matches[index].startContainer)
      const rect = matches[index].getBoundingClientRect()
      paper.scrollTop += rect.top - paper.getBoundingClientRect().top - paper.clientHeight * 0.4
    }
    return () => {
      css?.delete('file-hits')
      css?.delete('file-current')
    }
  }, [text, matchCase, index, pane, paper])
  const step = (d: number) => {
    if (count) go((index + d + count) % count)
  }
  return (
    <div
      className="file-find"
      role="search"
      onKeyDown={(e) => {
        if (e.key === 'Escape') {
          e.preventDefault()
          close()
        }
        if (e.key === 'Enter' && e.target === input.current) {
          e.preventDefault()
          step(e.shiftKey ? -1 : 1)
        }
      }}
    >
      <input
        autoFocus
        ref={input}
        aria-label="Find in file"
        placeholder="Find in file"
        value={text}
        onChange={(e) => {
          change(e.target.value)
          go(0)
        }}
      />
      {targets.length > 1 && (
        <select
          aria-label="Search in"
          value={target}
          onChange={(e) => {
            setArea(e.target.value)
            go(0)
          }}
        >
          {targets.map((t) => (
            <option key={t} value={t}>
              {t === 'left' ? 'Original' : t === 'right' ? 'Source' : 'Rendered'}
            </option>
          ))}
        </select>
      )}
      <small aria-live="polite">
        {count ? index + 1 : 0}/{count}
        {count === 2000 ? ' +' : ''}
      </small>
      <button
        title="Match case"
        aria-pressed={matchCase}
        onClick={() => {
          toggle(!matchCase)
          go(0)
        }}
      >
        <CaseSensitive />
      </button>
      <button title="Previous match" disabled={!count} onClick={() => step(-1)}>
        <ArrowUp />
      </button>
      <button title="Next match" disabled={!count} onClick={() => step(1)}>
        <ArrowDown />
      </button>
      <button title="Close search" onClick={close}>
        <X />
      </button>
    </div>
  )
}
