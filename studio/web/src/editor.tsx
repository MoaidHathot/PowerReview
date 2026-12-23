import { useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import * as monaco from 'monaco-editor/editor/editor.api.js'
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
import { type Anchor, type Diff, type Mode, type Comment } from './api'
import { Markdown } from './markdown'
import {
  CodeThread,
  SelectionTools,
  fullLine,
  markerTitle,
  tone,
  traceClass,
  type InlineThread,
  type Locate,
  type Surface,
} from './annotations'
import { useReadingPosition } from './reading-position'
import { FileFind } from './file-find'
;(globalThis as any).MonacoEnvironment = { getWorker: () => new Worker('./worker.js', { type: 'module' }) }
const languages: Record<string, string> = {
  cs: 'csharp',
  fs: 'fsharp',
  md: 'markdown',
  markdown: 'markdown',
  ts: 'typescript',
  tsx: 'typescript',
  js: 'javascript',
  jsx: 'javascript',
  py: 'python',
  xml: 'xml',
  props: 'xml',
  csproj: 'xml',
  slnx: 'xml',
  sql: 'sql',
  yml: 'yaml',
  yaml: 'yaml',
  lua: 'lua',
  ps1: 'powershell',
  sh: 'shell',
  cpp: 'cpp',
  h: 'cpp',
  c: 'cpp',
  rs: 'rust',
  go: 'go',
  java: 'java',
  json: 'javascript',
  jsonc: 'javascript',
  html: 'html',
  bicep: 'bicep',
  css: 'css',
}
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
type Props = {
  url: string
  diff: Diff
  mode: Mode
  comments: Comment[]
  onSelect: (s?: Anchor) => void
  onMarker: (id: string, surface: Surface) => void
  onCreate?: (anchor: Anchor) => void
  onHover: (ids: string[]) => void
  hovered: string[]
  thread?: InlineThread
  jump: boolean
  jumped: () => void
  tools?: ReactNode
  focus?: Comment
  selection?: Anchor
  theme: string
  wrap: boolean
  hidden: boolean
}
const text = (s: string | null) => (s || '').replace(/\r\n?/g, '\n')

export function Editor({
  url,
  diff,
  mode,
  comments,
  onSelect,
  onMarker,
  onCreate,
  onHover,
  hovered,
  thread,
  jump,
  jumped,
  tools,
  focus,
  selection,
  theme,
  wrap,
  hidden,
}: Props) {
  const box = useRef<HTMLDivElement>(null),
    edit = useRef<Record<string, Pane>>({}),
    latest = useRef({ comments, onMarker, onSelect, onCreate, onHover }),
    location = useRef<Locate>(() => undefined)
  latest.current = { comments, onMarker, onSelect, onCreate, onHover }
  const combined = mode === 'split' || mode === 'inline',
    code = mode !== 'preview'
  const [epoch, refresh] = useState(0)
  const [paper, setPaper] = useState<HTMLElement | null>(null)
  const [search, find] = useState('')
  const lastPane = useRef('right')
  useEffect(() => {
    const show = () => {
      const box = document.querySelector<HTMLInputElement>('.file-find input')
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
  }, [mode])
  const source = useMemo(() => text(diff.right.text), [diff.right.text])
  const markdown = /\.(md|markdown|mdown|mkd)$/i.test(diff.path)
  const raw = markdown && !combined && code ? edit.current.right : undefined
  useReadingPosition(markdown ? source : '', raw, mode === 'both' || mode === 'preview' ? paper : null)
  const surface =
    mode === 'preview' || (mode === 'both' && thread?.surface === 'preview') ? 'preview' : 'source'
  const layout = combined ? mode : code ? 'single' : 'paper'
  useEffect(() => {
    if (!box.current || !code) return
    const dark = theme === 'dark'
    monaco.editor.defineTheme('studio', {
      base: dark ? 'vs-dark' : 'vs',
      inherit: true,
      rules: [{ token: 'comment', fontStyle: 'italic' }],
      colors: {
        'editor.background': dark ? '#171922' : '#ffffff',
        'editorGutter.background': dark ? '#171922' : '#ffffff',
        'editorLineNumber.foreground': dark ? '#797c94' : '#a2a4b0',
        'editor.lineHighlightBackground': dark ? '#222530' : '#f7f7fb',
        'diffEditor.insertedLineBackground': dark ? '#12483277' : '#d9fae5aa',
        'diffEditor.removedLineBackground': dark ? '#65344066' : '#ffe3e8aa',
        'diffEditor.insertedTextBackground': '#24c88632',
        'diffEditor.removedTextBackground': '#f651772e',
        'editor.selectionBackground': '#8972fe50',
        focusBorder: '#00000000',
      },
    })
    monaco.editor.setTheme('studio')
    const language = languages[diff.path.split('.').pop()!.toLowerCase()] || 'plaintext'
    const right = monaco.editor.createModel(source, language)
    const left = monaco.editor.createModel(text(diff.left.text), language)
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
      lineNumbersMinChars: 3,
      scrollBeyondLastLine: false,
      contextmenu: false,
      links: false,
      wordWrap: wrap ? 'on' : 'off',
      padding: { top: 14, bottom: 20 },
      scrollbar: { verticalScrollbarSize: 9, horizontalScrollbarSize: 9 },
      renderLineHighlight: 'line',
      overviewRulerLanes: 1,
      folding: true,
      stickyScroll: { enabled: false },
      matchBrackets: 'always',
      fixedOverflowWidgets: true,
    }
    let dispose: () => void
    if (combined) {
      const d = monaco.editor.createDiffEditor(box.current, {
        ...common,
        originalEditable: false,
        renderSideBySide: mode === 'split',
        useInlineViewWhenSpaceIsLimited: false,
        renderOverviewRuler: false,
        diffWordWrap: wrap ? 'on' : 'off',
        hideUnchangedRegions: { enabled: hidden, contextLineCount: 4 },
      })
      d.setModel({ original: left, modified: right })
      edit.current = { left: d.getOriginalEditor(), right: d.getModifiedEditor() }
      dispose = () => {
        d.setModel(null)
        d.dispose()
      }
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
        const m = pane.getModel()!
        const a = range.startLineNumber,
          b = range.endLineNumber
        const start = bytes(m.getLineContent(a).slice(0, range.startColumn - 1)) + 1
        const end = bytes(m.getLineContent(b).slice(0, range.endColumn - 1)) + 1
        const anchor: Anchor = {
          file: diff.path,
          start: a,
          end: b,
          side,
          col_start: start,
          col_end: end,
          text: m.getValueInRange(range),
          origin: 'source',
        }
        if (create && latest.current.onCreate) return latest.current.onCreate(anchor)
        location.current = () => {
          const bounds = pane.getDomNode()?.getBoundingClientRect(),
            at = pane.getScrolledVisiblePosition(cursor)
          if (!bounds || !at) return
          return {
            x: bounds.left + at.left,
            top: bounds.top + at.top,
            bottom: bounds.top + at.top + at.height,
            above: cursor.lineNumber === a && a !== b,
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
        )
          return clearHover()
        const pos = target.position
        if (!pos) return clearHover()
        const line = pos.lineNumber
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
    refresh((i) => i + 1)
    return () => {
      edit.current = {}
      dispose()
      right.dispose()
      left.dispose()
    }
  }, [diff, layout, theme, wrap, hidden])
  useEffect(() => {
    const remove: (() => void)[] = []
    for (const [side, pane] of Object.entries(edit.current)) {
      const groups = new Map<number, Comment[]>()
      for (const c of comments) {
        if (!c.start || c.side !== side || c.start > pane.getModel()!.getLineCount()) continue
        if (!groups.has(c.start)) groups.set(c.start, [])
        groups.get(c.start)!.push(c)
      }
      for (const [line, group] of groups) {
        const first = group[0],
          button = document.createElement('button')
        button.className = `pin ${tone(first)} ${group.map((c) => traceClass(c.id)).join(' ')}`
        button.textContent = `${first.ordinal}${group.length > 1 ? '+' : ''}`
        button.title = markerTitle(group)
        button.setAttribute('aria-label', button.title)
        button.onmousedown = (e) => {
          e.preventDefault()
          e.stopPropagation()
        }
        button.onclick = () => latest.current.onMarker(first.id, 'source')
        button.onmouseenter = () => latest.current.onHover(group.map((c) => c.id))
        const marker = glyph(button, first.id, () => line)
        pane.addGlyphMarginWidget(marker)
        remove.push(() => {
          if (pane.getModel()) pane.removeGlyphMarginWidget(marker)
        })
      }
    }
    return () => remove.forEach((fn) => fn())
  }, [comments, epoch])
  useEffect(() => {
    const groups = Object.entries(edit.current).map(([side, pane]) => {
      const m = pane.getModel()!
      const marked = comments.filter(
        (c) => !c.stale && c.side === side && c.start && c.start <= m.getLineCount(),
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
              overviewRuler: {
                color: c.ai ? '#8568f8' : '#e78940',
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
    if (jump && focus?.start && !focus.stale && !thread && code) {
      const e = edit.current[focus.side]
      e?.revealLineInCenterIfOutsideViewport(focus.start)
      if (e) jumped()
    }
  }, [jump, focus?.id, epoch])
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
  if (diff.right.binary || diff.left.binary) return <div className="empty">Binary file · No text preview</div>
  return (
    <div
      className={'canvas ' + mode}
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
      {(mode === 'preview' || mode === 'both') && (
        <Markdown
          url={url}
          version={diff.right.revision}
          file={diff.path}
          source={source}
          onReady={setPaper}
          onJump={jump && !code ? jumped : undefined}
          comments={comments}
          selection={selection}
          onSelect={(s, where) => {
            location.current = where
            onSelect(s)
          }}
          onCreate={onCreate}
          hovered={hovered}
          onHover={onHover}
          thread={surface === 'preview' ? thread : undefined}
          focus={focus}
          onMarker={onMarker}
        />
      )}
      {surface === 'source' && thread && edit.current[thread.side] && (
        <CodeThread pane={edit.current[thread.side]} thread={thread} />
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
