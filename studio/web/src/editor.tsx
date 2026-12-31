import { useEffect, useLayoutEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import * as monaco from 'monaco-editor/editor/editor.api.js'
import { createPortal } from 'react-dom'
import '../node_modules/monaco-editor/esm/vs/base/browser/ui/codicons/codicon/codicon.css'
import 'monaco-editor/editor/browser/coreCommands.js'
import 'monaco-editor/editor/contrib/find/browser/findController.js'
import 'monaco-editor/editor/contrib/tokenization/browser/tokenization.js'
import 'monaco-editor/editor/contrib/folding/browser/folding.js'
import 'monaco-editor/languages/definitions/csharp/register.js'
import 'monaco-editor/languages/definitions/fsharp/register.js'
import 'monaco-editor/languages/definitions/markdown/register.js'
import 'monaco-editor/languages/definitions/python/register.js'
import 'monaco-editor/languages/definitions/xml/register.js'
import 'monaco-editor/languages/definitions/yaml/register.js'
import 'monaco-editor/languages/definitions/typescript/register.js'
import 'monaco-editor/languages/definitions/javascript/register.js'
import 'monaco-editor/languages/definitions/sql/register.js'
import 'monaco-editor/languages/definitions/powershell/register.js'
import 'monaco-editor/languages/definitions/lua/register.js'
import 'monaco-editor/languages/definitions/cpp/register.js'
import 'monaco-editor/languages/definitions/java/register.js'
import 'monaco-editor/languages/definitions/go/register.js'
import 'monaco-editor/languages/definitions/rust/register.js'
import 'monaco-editor/languages/definitions/bicep/register.js'
import 'monaco-editor/languages/definitions/shell/register.js'
import 'monaco-editor/languages/definitions/css/register.js'
import 'monaco-editor/languages/definitions/html/register.js'
import { isDark, type Anchor, type Diff, type Mode, type Comment } from './api'
import { registerPane } from './surfaces'
import { Markdown, type Before } from './markdown'
import {
  CodeThread,
  SelectionTools,
  fullLine,
  located,
  loudFirst,
  markerTitle,
  Marker,
  tone,
  traceClass,
  type InlineThread,
  type Locate,
  type Surface,
} from './annotations'
import { selecting, withLineEnds } from './clipboard'
import { useReadingPosition } from './reading-position'
import { FileFind, centerStreamLine } from './file-find'
import type { BookmarkPosition } from './layout'
import type { Spot } from './menu'
import { languageOf, showDiff } from './snippets'
import { Separator } from './split'
;(globalThis as any).MonacoEnvironment = { getWorker: () => new Worker('./worker.js', { type: 'module' }) }
export const bytes = (s: string) => new TextEncoder().encode(s).length
export function utf16(line: string, col: number) {
  let at = 1
  let units = 0
  for (const point of line) {
    if (at >= col) break
    at += bytes(point)
    units += point.length
  }
  return units
}
type Pane = monaco.editor.IStandaloneCodeEditor
export type StreamSize = { height: number; added?: number; removed?: number }
type Props = {
  measure?: (value: StreamSize) => void
  active?: boolean
  url: string
  diff: Diff
  mode: Mode
  comments: Comment[]
  onSelect: (s?: Anchor) => void
  onMarker: (id: string, surface: Surface, group: string[]) => void
  onCreate?: (anchor: Anchor) => void
  /** The right mouse button on the selected lines, on another line, or on lines that were removed. */
  onMenu: (at: Spot, anchor: Anchor) => void
  /** Ctrl+C has put code on the clipboard. */
  onCopied: () => void
  onHover: (ids: string[]) => void
  hovered: string[]
  threads: InlineThread[]
  initialPosition?: BookmarkPosition
  remember: (value: BookmarkPosition) => void
  jump: boolean
  jumped: () => void
  tools?: ReactNode
  focus?: Comment
  selection?: Anchor
  theme: string
  wrap: boolean
  hidden: boolean
  /** Share of the width given to raw text beside its rendered page. */
  split?: number | null
  onSplit?: (share?: number) => void
  /** Show in rendered text what changed. Only documents have one, and only if there is something to compare with. */
  /** Lines to light up, without anything to do with them. */
  lit?: { side: string; start: number; end: number }
  tracked?: Omit<Before, 'source' | 'version' | 'file' | 'at' | 'point'>
}
const text = (s: string | null) => (s || '').replace(/\r\n?/g, '\n')

export function Editor({
  measure,
  active = true,
  url,
  diff,
  mode,
  comments,
  onSelect,
  onMarker,
  onCreate,
  onMenu,
  onCopied,
  onHover,
  hovered,
  threads,
  initialPosition,
  remember,
  jump,
  jumped,
  tools,
  focus,
  selection,
  theme,
  wrap,
  hidden,
  split: share,
  onSplit,
  tracked,
  lit,
}: Props) {
  // A cleared size is saved as null, so a default parameter isn't enough.
  const split = share ?? 0.5
  const host = useRef<HTMLDivElement>(null),
    box = useRef<HTMLDivElement>(null),
    edit = useRef<Record<string, Pane>>({}),
    compared = useRef<monaco.editor.IStandaloneDiffEditor>(undefined),
    /** The code that was selected last. */
    picked = useRef<{ pane: Pane; range: monaco.IRange }>(undefined),
    latest = useRef({ comments, onMarker, onSelect, onCreate, onCopied, onHover, selection, follow }),
    location = useRef<Locate>(() => undefined)
  latest.current = { comments, onMarker, onSelect, onCreate, onCopied, onHover, selection, follow }
  /** The pointer is on a line of the source. Light up what became of it in the rendered text. */
  function follow(line?: number, gone?: [number, number]) {
    if (!paper || !tracked) return
    const covers = (range: string | undefined, a: number, b = a) => {
      const [from, to] = range?.split('-').map(Number) ?? []
      return from <= b && a <= to
    }
    for (const el of paper.querySelectorAll<HTMLElement>('[data-change]')) {
      const old = el.classList.contains('gone')
      el.classList.toggle(
        'change-hover',
        gone ? covers(el.dataset.was, ...gone) : !!line && !old && covers(el.dataset.lines, line),
      )
    }
  }
  const comparing = !!tracked && !diff.left.missing && (mode === 'both' || mode === 'preview')
  const combined = mode === 'split' || mode === 'inline' || (mode === 'both' && comparing),
    code = mode !== 'preview'
  const [epoch, refresh] = useState(0)
  const [aligned, align] = useState<Diff>()
  const [glyphs, setGlyphs] = useState<{ node: HTMLButtonElement; group: Comment[] }[]>([])
  const [paper, setPaper] = useState<HTMLElement | null>(null)
  const [search, find] = useState('')
  const lastPane = useRef('right')
  useEffect(() => {
    if (!active) {
      find('')
      return
    }
    const show = () => {
      const box = host.current?.querySelector<HTMLInputElement>('.file-find input')
      if (box) {
        box.focus()
        box.select()
        return
      }
      find(mode === 'preview' ? 'rendered' : lastPane.current)
    }
    const key = (e: KeyboardEvent) => {
      if (!(e.ctrlKey || e.metaKey) || e.key.toLowerCase() !== 'f' || document.querySelector('dialog[open]'))
        return
      e.preventDefault()
      e.stopPropagation()
      show()
    }
    window.addEventListener('studio-find', show)
    window.addEventListener('keydown', key, true)
    return () => {
      window.removeEventListener('studio-find', show)
      window.removeEventListener('keydown', key, true)
    }
  }, [mode, active])
  // Selected lines stay highlighted while somebody writes about them or clicks beside the code. The browser only
  // copies where the cursor is, so Ctrl+C would do nothing just when it looks as if it should.
  useEffect(() => {
    if (!active) return
    const copy = (e: ClipboardEvent) => {
      if (document.querySelector('dialog[open]')) return
      if (e.defaultPrevented) {
        if (host.current?.contains(e.target as Node)) latest.current.onCopied()
        return
      }
      if (selecting()) return
      const pane = picked.current?.pane,
        range = pane?.getModel() && pane.getSelection()
      const text =
        range && !range.isEmpty() ? pane!.getModel()!.getValueInRange(range) : latest.current.selection?.text
      if (!text) return
      e.clipboardData?.setData('text/plain', withLineEnds(text))
      e.preventDefault()
      latest.current.onCopied()
    }
    window.addEventListener('copy', copy)
    return () => window.removeEventListener('copy', copy)
  }, [active])
  // Putting a selection away takes its highlight along. What still looks selected is what gets copied.
  useLayoutEffect(() => {
    if (selection || !active || !picked.current) return
    const { pane, range } = picked.current,
      now = pane.getModel() && pane.getSelection()
    picked.current = undefined
    if (now && !now.isEmpty() && now.equalsRange(range)) pane.setPosition(now.getPosition())
  }, [selection])
  const source = useMemo(() => text(diff.right.text), [diff.right.text])
  const originalSource = useMemo(() => text(diff.left.text), [diff.left.text])
  const [stepped, trace] = useState<[number, number]>(),
    [beneath, point] = useState<[number, number]>(),
    traced = beneath ?? stepped
  const raw = code ? (edit.current.right ?? edit.current.left) : undefined
  useReadingPosition(
    diff.right.missing && !combined ? originalSource : source,
    measure ? undefined : raw,
    mode === 'both' || mode === 'preview' ? paper : null,
    initialPosition,
    remember,
  )
  // Both texts show a comment. One that is being written stays where it started,
  // and only the pane that was clicked scrolls to it.
  /** Old lines that one column shows after a line. */
  function goneAt(after: number): [number, number] | undefined {
    const c = compared.current
      ?.getLineChanges()
      ?.find(
        (c) =>
          c.originalEndLineNumber && c.modifiedStartLineNumber - (c.modifiedEndLineNumber ? 1 : 0) === after,
      )
    return c && [c.originalStartLineNumber, c.originalEndLineNumber]
  }
  const shownIn = (pane: Surface) =>
    threads
      .filter((t) => mode !== 'both' || !t.fresh || t.surface === pane)
      .map((t) => (mode === 'both' && t.surface !== pane ? { ...t, reveal: false } : t))
  const layout = combined ? mode : code ? 'single' : 'paper'
  useEffect(() => {
    if (!box.current || !code) return
    const dark = isDark(theme)
    // The code sits on the same sheet as the rest of the page.
    const css = getComputedStyle(document.documentElement),
      ink = (name: string, fallback: string) => css.getPropertyValue(name).trim() || fallback
    const sheet = ink('--code', dark ? '#191d1d' : '#ffffff')
    monaco.editor.defineTheme('studio', {
      base: dark ? 'vs-dark' : 'vs',
      inherit: true,
      rules: [{ token: 'comment', fontStyle: 'italic' }],
      colors: {
        'editor.background': sheet,
        'editorGutter.background': sheet,
        'editorLineNumber.foreground': ink('--code-number', dark ? '#6f7a76' : '#9aa19c'),
        'editor.lineHighlightBackground': ink('--code-line', dark ? '#20262600' : '#f3f4f000'),
        'editor.lineHighlightBorder': '#00000000',
        'diffEditor.insertedLineBackground': dark ? '#1e4a3352' : '#d8f3e1aa',
        'diffEditor.removedLineBackground': dark ? '#5a2a2a5c' : '#ffe2deaa',
        'diffEditor.insertedTextBackground': dark ? '#3fb67a2e' : '#6fce9444',
        'diffEditor.removedTextBackground': dark ? '#e0685a38' : '#f0938744',
        'diffEditor.diagonalFill': dark ? '#ffffff0a' : '#0000000d',
        'editor.selectionBackground': dark ? '#5c8fb866' : '#a9cdeb99',
        'editorOverviewRuler.border': '#00000000',
        'scrollbarSlider.background': dark ? '#ffffff1c' : '#0000001f',
        'scrollbarSlider.hoverBackground': dark ? '#ffffff30' : '#00000033',
        focusBorder: '#00000000',
      },
    })
    monaco.editor.setTheme('studio')
    const language = languageOf(diff.path)
    const right = monaco.editor.createModel(source, language)
    const left = monaco.editor.createModel(originalSource, language)
    const common: monaco.editor.IStandaloneEditorConstructionOptions = {
      automaticLayout: true,
      readOnly: true,
      domReadOnly: true,
      minimap: { enabled: false },
      fontFamily: 'Cascadia Code, Consolas, monospace',
      fontSize: 13,
      lineHeight: 22,
      theme: 'studio',
      fontLigatures: true,
      glyphMargin: true,
      lineNumbersMinChars: 4,
      scrollBeyondLastLine: false,
      contextmenu: false,
      links: false,
      wordWrap: wrap ? 'on' : 'off',
      padding: { top: 14, bottom: 20 },
      scrollbar: { verticalScrollbarSize: 9, horizontalScrollbarSize: 9, alwaysConsumeMouseWheel: !measure },
      renderLineHighlight: 'line',
      overviewRulerLanes: 1,
      folding: true,
      stickyScroll: { enabled: false },
      matchBrackets: 'always',
      fixedOverflowWidgets: true,
    }
    let dispose: () => void
    let comparison: monaco.editor.IStandaloneDiffEditor | undefined
    if (combined) {
      const d = monaco.editor.createDiffEditor(box.current, {
        ...common,
        originalEditable: false,
        // A new file has nothing to sit beside, so it gets the whole width.
        renderSideBySide: mode === 'split' && !diff.left.missing,
        useInlineViewWhenSpaceIsLimited: false,
        renderOverviewRuler: false,
        diffWordWrap: wrap ? 'on' : 'off',
        hideUnchangedRegions: { enabled: hidden && mode !== 'both', contextLineCount: 4 },
      })
      dispose = showDiff(d, left, right)
      comparison = d
      compared.current = d
      edit.current = { left: d.getOriginalEditor(), right: d.getModifiedEditor() }
    } else {
      const original = diff.right.missing
      const e = monaco.editor.create(box.current, { ...common, model: original ? left : right })
      edit.current = { [original ? 'left' : 'right']: e }
      dispose = () => e.dispose()
    }
    for (const [side, pane] of Object.entries(edit.current)) {
      const add = (line: number) =>
        latest.current.onCreate?.(
          fullLine(diff.path, side, line, pane.getModel()!.getLineContent(line), 'source'),
        )
      function selected(range: monaco.IRange, cursor: monaco.IPosition, create = false) {
        const anchor = passage(diff.path, side, pane, range),
          first = range.startLineNumber
        if (create && latest.current.onCreate) return latest.current.onCreate(anchor)
        picked.current = { pane, range }
        location.current = () => {
          const bounds = pane.getDomNode()?.getBoundingClientRect(),
            at = pane.getScrolledVisiblePosition(cursor)
          if (!bounds || !at) return
          return {
            x: bounds.left + at.left,
            top: bounds.top + at.top,
            bottom: bounds.top + at.top + at.height,
            above: cursor.lineNumber === first && first !== range.endLineNumber,
          }
        }
        latest.current.onSelect(anchor)
      }
      pane.onDidChangeCursorSelection((e) => {
        if (!pane.hasTextFocus()) return
        if (e.selection.isEmpty()) latest.current.onSelect()
        else selected(e.selection, e.selection.getPosition())
      })
      let plusLine = 0
      const plus = document.createElement('button')
      plus.className = 'line-plus'
      plus.textContent = '+'
      plus.onmousedown = (e) => {
        e.preventDefault()
        e.stopPropagation()
      }
      plus.onclick = () => {
        if (plusLine) add(plusLine)
      }
      const widget = glyph(plus, 'add', () => plusLine)
      function movePlus(line: number) {
        if (plusLine === line) return
        const previous = plusLine
        plusLine = line
        if (!line) {
          pane.removeGlyphMarginWidget(widget)
          return
        }
        plus.title = `Comment on line ${line} · Ctrl+Enter`
        if (previous) pane.layoutGlyphMarginWidget(widget)
        else pane.addGlyphMarginWidget(widget)
      }
      function clearHover() {
        movePlus(0)
        latest.current.follow()
        latest.current.onHover([])
      }
      pane.onMouseLeave(clearHover)
      pane.onDidScrollChange((e) => {
        if (e.scrollTopChanged || e.scrollLeftChanged) clearHover()
      })
      pane.onMouseMove(({ target, event }) => {
        if (event.browserEvent.buttons & 1) return clearHover()
        if (target.element === plus) return
        if (
          target.type === monaco.editor.MouseTargetType.CONTENT_VIEW_ZONE ||
          target.type === monaco.editor.MouseTargetType.GUTTER_VIEW_ZONE
        ) {
          clearHover()
          const gone = goneAt(target.detail.afterLineNumber)
          if (gone) latest.current.follow(undefined, gone)
          return
        }
        const pos = target.position
        if (!pos) return clearHover()
        const line = pos.lineNumber
        if (side === 'right') latest.current.follow(line)
        const nearby = latest.current.comments.filter(
          (c) => c.side === side && c.start && c.start <= line && (c.end || c.start) >= line,
        )
        movePlus(latest.current.onCreate && !nearby.some((c) => c.start === line) ? line : 0)
        const col =
          nearby.length && target.type === monaco.editor.MouseTargetType.CONTENT_TEXT
            ? bytes(
                pane
                  .getModel()!
                  .getLineContent(line)
                  .slice(0, pos.column - 1),
              ) + 1
            : 0
        latest.current.onHover(
          nearby
            .filter(
              (c) =>
                !col ||
                ((line !== c.start || !c.col_start || col >= c.col_start) &&
                  (line !== (c.end || c.start) || !c.col_end || col <= c.col_end)),
            )
            .map((c) => c.id),
        )
      })
      pane.onMouseDown((event) => {
        const line = event.target.position?.lineNumber
        if (
          line &&
          latest.current.onCreate &&
          event.target.type === monaco.editor.MouseTargetType.GUTTER_LINE_NUMBERS
        ) {
          event.event.preventDefault()
          add(line)
        }
      })
      pane.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.Enter, () => {
        const r = pane.getSelection()
        if (!r) return
        if (r.isEmpty()) add(r.startLineNumber)
        else selected(r, r.getPosition(), true)
      })
    }
    const listeners: monaco.IDisposable[] = []
    for (const [side, pane] of Object.entries(edit.current)) {
      const node = pane.getDomNode()!
      const row = (c: Comment) => {
        const model = pane.getModel()
        return model && c.start && c.start <= model.getLineCount()
          ? node.getBoundingClientRect().top + pane.getTopForLineNumber(c.start) - pane.getScrollTop() + 11
          : undefined
      }
      const dispose = registerPane({
        kind: 'source',
        side,
        file: diff.path,
        node,
        anchor: (c) => {
          const y = row(c)
          return y == null ? undefined : { x: node.getBoundingClientRect().left + 22, y }
        },
        end: (c) => {
          const y = row(c)
          if (y == null) return
          const box = node.getBoundingClientRect(),
            { contentLeft, contentWidth } = pane.getLayoutInfo(),
            column = pane.getModel()!.getLineMaxColumn(c.start!)
          const first = pane.getScrolledVisiblePosition({ lineNumber: c.start!, column: 1 }),
            last = pane.getScrolledVisiblePosition({ lineNumber: c.start!, column })
          // A wrapped line fills its first row.
          const x = !first || !last || last.top > first.top + 4 ? contentLeft + contentWidth : last.left
          return { x: box.left + Math.min(x, contentLeft + contentWidth), y }
        },
        spine: () => node.getBoundingClientRect().left + pane.getLayoutInfo().contentLeft - 8,
      })
      listeners.push({ dispose })
    }
    let frame = 0
    if (measure) {
      // Monaco normally owns vertical scrolling. In All changes each block
      // instead takes the height of its aligned rows, folds and view zones.
      // Bound very large files so Monaco can still virtualize their lines.
      const panes = Object.values(edit.current)
      const update = () => {
        if (frame) return
        frame = requestAnimationFrame(() => {
          frame = 0
          const changes = comparison?.getLineChanges()
          if (comparison && !changes) return
          const size: StreamSize = {
            height: Math.min(24000, Math.max(65, ...panes.map((p) => p.getContentHeight() + 2))),
          }
          if (changes) {
            size.added = changes.reduce(
              (total, c) => total + Math.max(0, c.modifiedEndLineNumber - c.modifiedStartLineNumber + 1),
              0,
            )
            size.removed = changes.reduce(
              (total, c) => total + Math.max(0, c.originalEndLineNumber - c.originalStartLineNumber + 1),
              0,
            )
          }
          if (diff.left.missing) size.removed = 0
          if (diff.right.missing) size.added = 0
          measure(size)
          align(diff)
        })
      }
      align(undefined)
      for (const pane of panes)
        listeners.push(pane.onDidContentSizeChange(update), pane.onDidChangeHiddenAreas(update))
      if (comparison) listeners.push(comparison.onDidUpdateDiff(update))
      update()
    }
    refresh((i) => i + 1)
    return () => {
      cancelAnimationFrame(frame)
      listeners.forEach((listener) => listener.dispose())
      edit.current = {}
      compared.current = picked.current = undefined
      dispose()
      right.dispose()
      left.dispose()
    }
  }, [diff, layout, theme, wrap, hidden, measure])
  useEffect(() => {
    const remove: (() => void)[] = []
    const next: typeof glyphs = []
    for (const [side, pane] of Object.entries(edit.current)) {
      const groups = new Map<number, Comment[]>()
      for (const c of comments) {
        if (!c.start || c.side !== side || c.start > pane.getModel()!.getLineCount()) continue
        if (!groups.has(c.start)) groups.set(c.start, [])
        groups.get(c.start)!.push(c)
      }
      for (const [line, found] of groups) {
        const group = loudFirst(found)
        const first = group[0],
          button = document.createElement('button')
        button.className = `pin ${tone(first)}${first.place ? ' tentative' : ''}${first.quiet ? ' quiet' : ''} ${group.map((c) => traceClass(c.id)).join(' ')}`
        next.push({ node: button, group })
        if (first.kind === 'talk') button.dataset.state = first.status
        button.title = markerTitle(group)
        button.setAttribute('aria-label', button.title)
        button.onmousedown = (e) => {
          e.preventDefault()
          e.stopPropagation()
        }
        button.onclick = () =>
          latest.current.onMarker(
            first.id,
            'source',
            group.map((c) => c.id),
          )
        button.onmouseenter = () => latest.current.onHover(group.map((c) => c.id))
        const marker = glyph(button, first.id, () => line)
        pane.addGlyphMarginWidget(marker)
        remove.push(() => {
          if (pane.getModel()) pane.removeGlyphMarginWidget(marker)
        })
      }
    }
    setGlyphs(next)
    return () => remove.forEach((fn) => fn())
  }, [comments, epoch])
  const opened = threads.map((t) => t.id).join('\n')
  useEffect(() => {
    const open = opened.split('\n')
    for (const { node, group } of glyphs)
      node.setAttribute('aria-expanded', String(group.some((c) => open.includes(c.id))))
  }, [glyphs, opened])
  useEffect(() => {
    const groups = Object.entries(edit.current).map(([side, pane]) => {
      const m = pane.getModel()!
      const marked = comments.filter(
        (c) =>
          located(c) &&
          c.side === side &&
          c.start! <= m.getLineCount() &&
          (!c.quiet || hovered.includes(c.id) || focus?.id === c.id),
      )
      return pane.createDecorationsCollection(
        marked.map((c) => {
          const a = c.start!,
            b = Math.min(m.getLineCount(), c.end || a),
            col = c.col_start ? utf16(m.getLineContent(a), c.col_start) + 1 : 1
          const end = c.col_end ? utf16(m.getLineContent(b), c.col_end) + 1 : m.getLineMaxColumn(b)
          const active = hovered.length ? hovered.includes(c.id) : focus?.id === c.id
          return {
            range: new monaco.Range(a, col, b, end),
            options: {
              isWholeLine: !c.col_start,
              linesDecorationsClassName: `anchor-rail ${tone(c)}`,
              linesDecorationsTooltip: markerTitle([c]),
              className: `note-strip ${tone(c)}${active ? ' focus-strip' : ''}${a !== b ? ' multi' : ''}`,
              overviewRuler:
                c.kind === 'talk'
                  ? undefined
                  : {
                      color:
                        getComputedStyle(document.documentElement)
                          .getPropertyValue(`--pin-${tone(c)}`)
                          .trim() || '#7cc0f5',
                      position: monaco.editor.OverviewRulerLane.Full,
                    },
            },
          }
        }),
      )
    })
    return () => groups.forEach((d) => d.clear())
  }, [comments, focus, hovered, epoch])
  useEffect(() => {
    if (
      !epoch ||
      (measure && aligned !== diff) ||
      !jump ||
      !focus?.start ||
      !located(focus) ||
      !code ||
      focus.file !== diff.path
    )
      return
    const pane = edit.current[focus.side],
      model = pane?.getModel(),
      line = focus.start
    if (!model || line > model.getLineCount()) return
    const end = Math.min(model.getLineCount(), focus.end || line)
    const range = new monaco.Range(
      line,
      focus.col_start ? utf16(model.getLineContent(line), focus.col_start) + 1 : 1,
      end,
      focus.col_end ? utf16(model.getLineContent(end), focus.col_end) + 1 : model.getLineMaxColumn(end),
    )
    // Wait for the target model, its diff alignment and restored view zones.
    if (measure && hidden) {
      // Monaco reveals just the surrounding unchanged region when the cursor
      // moves. Switching off folding globally would expand every other file.
      pane.setPosition({ lineNumber: end, column: 1 })
      pane.setPosition({ lineNumber: line, column: range.startColumn })
    }
    let center = 0
    const frame = requestAnimationFrame(() => {
      if (pane.getModel() !== model) return
      if (end - line > pane.getLayoutInfo().height / 24)
        pane.revealLineNearTop(line, monaco.editor.ScrollType.Immediate)
      else pane.revealRangeInCenter(range, monaco.editor.ScrollType.Immediate)
      if (measure)
        center = requestAnimationFrame(() => {
          if (pane.getModel() !== model) return
          centerStreamLine(pane, line)
          jumped()
        })
      else jumped()
    })
    return () => {
      cancelAnimationFrame(frame)
      cancelAnimationFrame(center)
    }
  }, [jump, focus?.id, epoch, diff, code, aligned, measure, hidden])
  useEffect(() => {
    if (!selection || (selection.origin !== 'preview' && selection.col_start)) return
    const pane = edit.current[selection.side],
      m = pane?.getModel()
    if (!m) return
    const { start, end, col_start, col_end } = selection
    if (end > m.getLineCount()) return
    const range = new monaco.Range(
      start,
      utf16(m.getLineContent(start), col_start || 1) + 1,
      end,
      col_end ? utf16(m.getLineContent(end), col_end) + 1 : m.getLineMaxColumn(end),
    )
    const highlighted = pane.createDecorationsCollection([
      { range, options: { className: 'passage-strip', isWholeLine: !col_start } },
    ])
    return () => highlighted.clear()
  }, [selection, epoch, mode])
  // The change being looked at in the rendered text, in its source.
  useEffect(() => {
    const pane = traced && edit.current.right,
      model = pane?.getModel()
    if (!pane || !model || traced[0] > model.getLineCount()) return
    const lines = pane.createDecorationsCollection([
      {
        range: new monaco.Range(traced[0], 1, Math.min(traced[1], model.getLineCount()), 1),
        options: { isWholeLine: true, linesDecorationsClassName: 'change-trace', className: 'change-traced' },
      },
    ])
    return () => lines.clear()
  }, [traced, epoch])
  useEffect(() => {
    const pane = lit && edit.current[lit.side],
      model = pane?.getModel()
    if (!lit || !pane || !model || lit.start > model.getLineCount()) return
    const lines = pane.createDecorationsCollection([
      {
        range: new monaco.Range(lit.start, 1, Math.min(lit.end, model.getLineCount()), 1),
        options: { isWholeLine: true, linesDecorationsClassName: 'change-trace', className: 'change-traced' },
      },
    ])
    return () => lines.clear()
  }, [lit?.side, lit?.start, lit?.end, epoch])
  if (diff.right.binary || diff.left.binary) return <div className="empty">Binary file · No text preview</div>
  /** What the right mouse button is about: the selection under it, or else its line. */
  function under(node: Element, { x, y }: Spot): Anchor | undefined {
    if (node.closest('.preview-pane'))
      return selection?.origin === 'preview' && !document.getSelection()?.isCollapsed ? selection : undefined
    const [side, pane] = Object.entries(edit.current).find(([, p]) => p.getDomNode()?.contains(node)) ?? []
    const target = pane?.getTargetAtClientPoint(x, y),
      { CONTENT_VIEW_ZONE, GUTTER_VIEW_ZONE, CONTENT_TEXT, CONTENT_EMPTY } = monaco.editor.MouseTargetType
    if (!side || !pane || !target) return
    if (target.type === CONTENT_VIEW_ZONE || target.type === GUTTER_VIEW_ZONE) {
      // One column shows removed lines between the others. They belong to the old text.
      const after = target.detail.afterLineNumber,
        gone = goneAt(after),
        old = edit.current.left?.getModel()
      if (!['inline', 'both'].includes(mode) || !gone || !old) return
      const [a, b] = gone
      return passage(diff.path, 'left', edit.current.left, new monaco.Range(a, 1, b, old.getLineMaxColumn(b)))
    }
    const line = target.position?.lineNumber,
      now = pane.getSelection()
    if (!line) return
    const inside =
      target.type === CONTENT_TEXT || target.type === CONTENT_EMPTY
        ? now?.containsPosition(target.position!)
        : now && line >= now.startLineNumber && line <= now.endLineNumber
    if (now && !now.isEmpty() && inside) return passage(diff.path, side, pane, now)
    pane.focus()
    pane.setPosition(target.position!)
    return fullLine(diff.path, side, line, pane.getModel()!.getLineContent(line), 'source')
  }
  return (
    <div
      ref={host}
      className={'canvas ' + mode}
      style={
        mode === 'both' ? { gridTemplateColumns: `minmax(0, ${split}fr) minmax(0, ${1 - split}fr)` } : undefined
      }
      onContextMenu={(e) => {
        const node = e.target as Element,
          at = { x: e.clientX, y: e.clientY }
        if (node.closest('.inline-thread, .file-find, .selection-menu, .snippet-head')) return
        const anchor = under(node, at)
        if (!anchor) return
        e.preventDefault()
        onMenu(at, anchor)
      }}
      onPointerDownCapture={(e) => {
        const node = e.target as Element
        if (!node.closest('.file-find'))
          lastPane.current = node.closest('.preview-pane')
            ? 'rendered'
            : node.closest('.original')
              ? 'left'
              : 'right'
      }}
    >
      {search && (
        <FileFind
          panes={code ? edit.current : {}}
          paper={mode === 'preview' || mode === 'both' ? paper : null}
          scope={search}
          close={() => find('')}
        />
      )}
      {code && <div ref={box} className="source-pane" />}
      {mode === 'both' && onSplit && (
        <Separator
          label="Resize raw and rendered text"
          side="left"
          className="middle"
          style={{ left: `${split * 100}%` }}
          size={() => box.current!.getBoundingClientRect().width}
          min={host.current ? Math.min(220, host.current.clientWidth * 0.2) : 220}
          max={() => host.current!.clientWidth * 0.8}
          resize={(width) => onSplit(Math.round((width / host.current!.clientWidth) * 1000) / 1000)}
          reset={() => onSplit(undefined)}
        />
      )}
      {code && glyphs.map(({ node, group }) => createPortal(<Marker items={group} />, node, group[0].id))}
      {(mode === 'preview' || mode === 'both') && (
        <Markdown
          url={url}
          version={diff.right.revision}
          file={diff.path}
          source={source}
          onReady={setPaper}
          before={
            comparing
              ? {
                  source: originalSource,
                  version: diff.left.revision,
                  file: diff.left.path,
                  at: trace,
                  point,
                  ...tracked!,
                }
              : undefined
          }
          onJump={jump && !code ? jumped : undefined}
          comments={comments}
          selection={selection}
          onSelect={(s, where) => {
            if (where) location.current = where
            onSelect(s)
          }}
          onCreate={onCreate}
          hovered={hovered}
          onHover={onHover}
          threads={shownIn('preview')}
          focus={focus}
          onMarker={onMarker}
        />
      )}
      {code &&
        shownIn('source').map(
          (t) => edit.current[t.side] && <CodeThread key={t.id} pane={edit.current[t.side]} thread={t} />,
        )}
      {selection && tools && (
        <SelectionTools
          locate={location.current}
          pane={selection.origin === 'source' ? edit.current[selection.side] : undefined}
        >
          {tools}
        </SelectionTools>
      )}
    </div>
  )
}

/** The part of a file somebody picked, counted the way comments are: columns in bytes. */
function passage(file: string, side: string, pane: Pane, range: monaco.IRange): Anchor {
  const m = pane.getModel()!
  const column = (line: number, at: number) => bytes(m.getLineContent(line).slice(0, at - 1)) + 1
  return {
    file,
    side,
    start: range.startLineNumber,
    end: range.endLineNumber,
    col_start: column(range.startLineNumber, range.startColumn),
    col_end: column(range.endLineNumber, range.endColumn),
    text: m.getValueInRange(range),
    origin: 'source',
  }
}

function glyph(button: HTMLButtonElement, id: string, line: () => number): monaco.editor.IGlyphMarginWidget {
  return {
    getId: () => `studio-${id}`,
    getDomNode: () => button,
    getPosition: () => ({
      lane: monaco.editor.GlyphMarginLane.Center,
      zIndex: 5,
      range: new monaco.Range(line(), 1, line(), 1),
    }),
  }
}
