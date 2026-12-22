import { useEffect, useRef, useState } from 'react'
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
  onMarker: (id: string) => void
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
  focus,
  selection,
  theme,
  wrap,
  hidden,
}: Props) {
  const box = useRef<HTMLDivElement>(null),
    edit = useRef<Record<string, Pane>>({}),
    latest = useRef({ comments, onMarker, onSelect })
  latest.current = { comments, onMarker, onSelect }
  const combined = mode === 'split' || mode === 'inline',
    code = mode !== 'preview'
  const [epoch, refresh] = useState(0)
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
    const right = monaco.editor.createModel(text(diff.right.text), language)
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
      function selected(range: monaco.IRange) {
        const m = pane.getModel()!
        const a = range.startLineNumber,
          b = range.endLineNumber
        const start = bytes(m.getLineContent(a).slice(0, range.startColumn - 1)) + 1
        const end = bytes(m.getLineContent(b).slice(0, range.endColumn - 1)) + 1
        latest.current.onSelect({
          file: diff.path,
          start: a,
          end: b,
          side,
          col_start: start,
          col_end: end,
          text: m.getValueInRange(range),
          origin: 'source',
        })
      }
      pane.onDidChangeCursorSelection((e) => {
        if (pane.hasTextFocus() && !e.selection.isEmpty()) selected(e.selection)
      })
      pane.onMouseDown((event) => {
        const line = event.target.position?.lineNumber
        if (!line) return
        if (
          event.target.type === monaco.editor.MouseTargetType.GUTTER_GLYPH_MARGIN ||
          event.target.type === monaco.editor.MouseTargetType.GUTTER_LINE_NUMBERS
        ) {
          const match = latest.current.comments.find((c) => c.side === side && c.start === line && !c.stale)
          if (match) latest.current.onMarker(match.id)
          else selected(new monaco.Range(line, 1, line, pane.getModel()!.getLineMaxColumn(line)))
        }
      })
      pane.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.Enter, () => {
        const r = pane.getSelection()
        if (r) selected(r)
      })
    }
    refresh((i) => i + 1)
    return () => {
      edit.current = {}
      dispose()
      right.dispose()
      left.dispose()
    }
  }, [diff, mode, theme, wrap, hidden])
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
          return {
            range: new monaco.Range(a, col, b, end),
            options: {
              isWholeLine: !c.col_start,
              glyphMarginClassName:
                'pin trace-' +
                c.id.replace(/[^\w-]/g, '_') +
                ' ' +
                (c.ai ? 'ai' : '') +
                (focus?.id === c.id ? ' focused' : ''),
              glyphMarginHoverMessage: { value: `${c.author} · ${c.status}` },
              className: focus?.id === c.id ? 'focus-strip' : 'note-strip',
              overviewRuler: { color: '#8568f8', position: monaco.editor.OverviewRulerLane.Full },
            },
          }
        }),
      )
    })
    return () => groups.forEach((d) => d.clear())
  }, [comments, focus, epoch])
  useEffect(() => {
    if (focus?.start && !focus.stale) {
      const e = edit.current[focus.side]
      e?.revealLineInCenter(focus.start)
    }
  }, [focus?.id, focus?.start, epoch])
  useEffect(() => {
    if (mode !== 'both' || !selection || selection.origin !== 'preview') return
    const pane = edit.current.right,
      m = pane?.getModel()
    if (!m) return
    const { start, end, col_start, col_end } = selection
    if (end > m.getLineCount()) return
    const range = new monaco.Range(
      start,
      utf16(m.getLineContent(start), col_start || 1) + 1,
      end,
      utf16(m.getLineContent(end), col_end || 1) + 1,
    )
    const highlighted = pane.createDecorationsCollection([{ range, options: { className: 'focus-strip' } }])
    pane.revealRangeInCenterIfOutsideViewport(range)
    return () => highlighted.clear()
  }, [selection, epoch, mode])
  if (diff.right.binary || diff.left.binary) return <div className="empty">Binary file · No text preview</div>
  return (
    <div className={'canvas ' + mode}>
      {code && <div ref={box} className="source-pane" />}
      {(mode === 'preview' || mode === 'both') && (
        <Markdown
          url={url}
          version={diff.right.revision}
          file={diff.path}
          source={text(diff.right.text)}
          comments={comments}
          selection={selection}
          onSelect={onSelect}
          focus={focus}
          onMarker={onMarker}
        />
      )}
    </div>
  )
}
