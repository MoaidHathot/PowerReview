import { useEffect, useLayoutEffect, useRef, useState, type RefObject } from 'react'
import { createPortal } from 'react-dom'
import * as monaco from 'monaco-editor/editor/editor.api.js'
import { Copy, Expand, GitCompare, Search, WrapText } from './icons'
import { api, report, type Diff } from './api'
import { copyText } from './clipboard'
import { Diagram } from './diagram'
import { Modal } from './ui'

const extensions: Record<string, string> = {
  cs: 'csharp',
  'c#': 'csharp',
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
  bash: 'shell',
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
export function languageOf(path: string, hint = '') {
  const name = hint && hint !== 'suggestion' ? hint.toLowerCase() : path.split('.').pop()?.toLowerCase() || ''
  return Object.hasOwn(extensions, name)
    ? extensions[name]
    : Object.values(extensions).includes(name)
      ? name
      : 'plaintext'
}
/** Show two texts in a diff editor and return how to let go of them. Given plain
 * models, Monaco makes a view model it never releases: that leaks, and a diff
 * still being computed fails instead of being cancelled. So own it here. */
export function showDiff(
  editor: monaco.editor.IStandaloneDiffEditor,
  original: monaco.editor.ITextModel,
  modified: monaco.editor.ITextModel,
) {
  const view = editor.createViewModel({ original, modified })
  editor.setModel(view)
  return () => {
    editor.setModel(null)
    view.dispose()
    editor.dispose()
  }
}

export type Suggestion = { url: string; file: string; start: number; end: number; commit: string }

/** Colour code where it stands. Styling the original text nodes preserves Markdown source offsets, browser
 * selections, find-in-file ranges and the safety boundary around rendered HTML. */
export function paintSyntax(
  text: string,
  language: string,
  /** The text node holding a line and column, both counted from zero. */
  place: (line: number, column: number) => [Node, number] | undefined,
  done?: () => void,
) {
  const css = (CSS as any).highlights,
    H = (window as any).Highlight
  if (!css || !H || language === 'plaintext' || text.length > 120000) return
  let disposed = false
  const ranges: [string, Range][] = []
  const paint = async () => {
    await monaco.editor.colorize(' ', language, {})
    if (disposed) return
    const lines = text.split('\n')
    monaco.editor.tokenize(text, language).forEach((tokens, i) => {
      for (const [j, token] of tokens.entries()) {
        const type = token.type.split('.')[0]
        if (!['keyword', 'string', 'comment', 'number', 'type', 'tag', 'attribute', 'regexp'].includes(type))
          continue
        const from = place(i, token.offset),
          to = place(i, tokens[j + 1]?.offset ?? lines[i].length)
        if (!from || !to) continue
        const range = new Range(),
          key = 'snippet-' + type
        range.setStart(...from)
        range.setEnd(...to)
        if (!css.has(key)) css.set(key, new H())
        css.get(key).add(range)
        ranges.push([key, range])
      }
    })
    done?.()
  }
  void paint().catch(() => {
    /* Plain text remains selectable. */
  })
  return () => {
    disposed = true
    for (const [key, r] of ranges) css.get(key)?.delete(r)
  }
}
/** Mark every place a word occurs, without breaking up the text it stands in. */
export function paintMatches(
  lines: string[],
  word: string,
  place: (line: number, column: number) => [Node, number] | undefined,
) {
  const css = (CSS as any).highlights,
    H = (window as any).Highlight
  if (!css || !H || !word) return
  if (!css.has('snippet-match')) css.set('snippet-match', new H())
  const matches = css.get('snippet-match'),
    ranges: Range[] = [],
    find = new RegExp(word.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'), 'gi')
  lines.forEach((text, i) => {
    for (const hit of text.matchAll(find)) {
      const from = place(i, hit.index),
        to = place(i, hit.index + hit[0].length)
      if (!from || !to) continue
      const range = new Range()
      range.setStart(...from)
      range.setEnd(...to)
      matches.add(range)
      ranges.push(range)
    }
  })
  return () => ranges.forEach((r) => matches.delete(r))
}
function useSyntax(code: HTMLElement, text: string, language: string) {
  useEffect(() => {
    // Lines that changed are marked, which leaves the text in several pieces.
    const pieces: { node: Text; from: number }[] = [],
      walker = document.createTreeWalker(code, NodeFilter.SHOW_TEXT)
    let length = 0
    for (let node = walker.nextNode() as Text | null; node; node = walker.nextNode() as Text | null) {
      pieces.push({ node, from: length })
      length += node.length
    }
    if (!pieces.length || length !== text.length) return
    const starts = [0]
    for (const line of text.split('\n')) starts.push(starts[starts.length - 1] + line.length + 1)
    return paintSyntax(
      text,
      language,
      (line, column) => {
        const at = starts[line] + column
        let lo = 0,
          hi = pieces.length
        while (lo + 1 < hi) {
          const mid = (lo + hi) >>> 1
          if (pieces[mid].from <= at) lo = mid
          else hi = mid
        }
        return [pieces[lo].node, Math.min(at - pieces[lo].from, pieces[lo].node.length)]
      },
      () => (code.dataset.syntax = language),
    )
  }, [code, text, language])
}

function Expanded({
  text,
  language,
  before,
  close,
}: {
  text: string
  language: string
  before?: string
  close: () => void
}) {
  const ref = useRef<HTMLDivElement>(null),
    editor = useRef<monaco.editor.IStandaloneCodeEditor | undefined>(undefined)
  const [wrap, toggle] = useState(false)
  useEffect(() => {
    const common = {
      readOnly: true,
      domReadOnly: true,
      automaticLayout: true,
      minimap: { enabled: false },
      scrollBeyondLastLine: false,
      fontSize: 14,
      lineHeight: 23,
      contextmenu: false,
    }
    const model = monaco.editor.createModel(text, language)
    if (before !== undefined) {
      const original = monaco.editor.createModel(before, language),
        d = monaco.editor.createDiffEditor(ref.current!, {
          ...common,
          originalEditable: false,
          renderSideBySide: true,
        })
      const release = showDiff(d, original, model)
      editor.current = d.getModifiedEditor()
      editor.current.focus()
      return () => {
        release()
        original.dispose()
        model.dispose()
      }
    }
    const e = monaco.editor.create(ref.current!, { ...common, model })
    editor.current = e
    e.focus()
    return () => {
      e.dispose()
      model.dispose()
    }
  }, [text, language, before])
  return (
    <Modal
      title={before === undefined ? 'Code snippet' : 'Current code → suggested replacement'}
      close={close}
      wide
    >
      <div className="snippet-tools">
        <b>{language}</b>
        <span className="grow" />
        <button onClick={() => editor.current?.getAction('actions.find')?.run()}>
          <Search />
          Find
        </button>
        {before === undefined && (
          <button
            aria-pressed={wrap}
            onClick={() => {
              editor.current?.updateOptions({ wordWrap: wrap ? 'off' : 'on' })
              toggle(!wrap)
            }}
          >
            <WrapText />
            Wrap
          </button>
        )}
        <CopySnippet text={text} />
      </div>
      <div className="snippet-editor" ref={ref} />
    </Modal>
  )
}
function CopySnippet({ text }: { text: string }) {
  return (
    <button title="Copy code" onClick={() => copyText(text, 'Code copied')}>
      <Copy />
      Copy
    </button>
  )
}
function SnippetBar({
  pre,
  path,
  target,
  name,
}: {
  pre: HTMLElement
  path: string
  target?: Suggestion
  name?: string
}) {
  const code = pre.querySelector('code') || pre,
    text = code.textContent || '',
    hint = code.className.match(/^language-([\w+#.-]+)$/i)?.[1]?.toLowerCase() || ''
  const language = languageOf(path, hint),
    lines = text.trimEnd().split('\n').length
  // Folding a source document would hide its line anchors and search hits.
  const sourceBlock = pre.hasAttribute('data-pr-start')
  const [large, open] = useState<{ before?: string }>(),
    [wrap, toggle] = useState(false),
    [fold, collapse] = useState(!sourceBlock && lines > 14)
  useSyntax(code, text, language)
  useLayoutEffect(() => {
    pre.classList.add('snippet-block')
    pre.classList.toggle('wrapped', wrap)
    pre.classList.toggle('folded', fold)
  }, [pre, wrap, fold])
  async function compare() {
    if (!target) return
    const d = await api<Diff>('diff', { file: target.file, url: target.url })
    const current = d.right.text?.split(/\r?\n/)
    if (!current || d.right.revision !== target.commit || target.end > current.length || target.start < 1)
      throw Error('The target revision changed. Refresh this review first.')
    open({ before: current.slice(target.start - 1, target.end).join('\n') })
  }
  return (
    <div className="snippet-tools" onClick={(e) => e.stopPropagation()}>
      <b>{name ?? (language === 'csharp' ? 'C#' : language === 'plaintext' ? 'Text' : language)}</b>
      {!sourceBlock && lines > 6 && (
        <button onClick={() => collapse(!fold)}>{fold ? `Show ${lines} lines` : 'Collapse'}</button>
      )}
      <span className="grow" />
      {hint === 'suggestion' && target && (
        <button title="Compare with current code" onClick={() => compare().catch(report)}>
          <GitCompare />
          Compare
        </button>
      )}
      <button title="Wrap snippet" aria-pressed={wrap} onClick={() => toggle(!wrap)}>
        <WrapText />
      </button>
      <CopySnippet text={text} />
      <button title="Expand code snippet" onClick={() => open({})}>
        <Expand />
        Expand
      </button>
      {large &&
        createPortal(
          <Expanded
            text={text.replace(/\r?\n$/, '')}
            before={large.before}
            language={language}
            close={() => open(undefined)}
          />,
          document.body,
        )}
    </div>
  )
}

export function Snippets({
  root,
  html,
  file,
  target,
  name,
}: {
  root: RefObject<HTMLElement | null>
  html?: string
  file: string
  target?: Suggestion
  /** Shown instead of the language. */
  name?: string
}) {
  const [slots, set] = useState<{ host: HTMLElement; pre: HTMLElement; diagram?: string }[]>([])
  useLayoutEffect(() => {
    if (!root.current || !html) return
    const slots = Array.from(root.current.querySelectorAll<HTMLElement>('pre'))
      .filter((el) => !el.closest('.inline-thread') || el.closest('.markdown') === root.current)
      .map((pre) => {
        const host = document.createElement('div'),
          code = pre.querySelector('code.language-mermaid')
        host.className = code ? 'drawing-host' : 'snippet-head'
        pre.classList.toggle('drawn', !!code)
        pre.before(host)
        return { host, pre, diagram: code?.textContent ?? undefined }
      })
    set(slots)
    return () => slots.forEach((s) => s.host.remove())
  }, [root, html])
  return slots.map(({ pre, host, diagram }, i) =>
    createPortal(
      diagram === undefined ? (
        <SnippetBar pre={pre} path={file} target={target} name={name} />
      ) : (
        <Diagram source={diagram} />
      ),
      host,
      String(i),
    ),
  )
}

export function EvidenceCode({ text, file, name }: { text: string; file: string; name?: string }) {
  const root = useRef<HTMLDivElement>(null)
  return (
    <>
      <div ref={root}>
        <pre>
          <code>{text}</code>
        </pre>
      </div>
      {/* After the element it looks into, which React fills in first. */}
      <Snippets root={root} html={text} file={file} name={name} />
    </>
  )
}
