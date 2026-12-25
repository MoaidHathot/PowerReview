import { useEffect, useLayoutEffect, useRef, useState, type RefObject } from 'react'
import { createPortal } from 'react-dom'
import * as monaco from 'monaco-editor/editor/editor.api.js'
import { Copy, Expand, GitCompare, Search, WrapText } from './icons'
import { api, notify, report, type Diff } from './api'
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

// Style the original text nodes, preserving Markdown source offsets, browser
// selections, find-in-file ranges, and the safety boundary around rendered HTML.
function useSyntax(code: HTMLElement, text: string, language: string) {
  useEffect(() => {
    const node = code.firstChild,
      css = (CSS as any).highlights,
      H = (window as any).Highlight
    if (
      !node ||
      node.nodeType !== Node.TEXT_NODE ||
      code.childNodes.length !== 1 ||
      !css ||
      !H ||
      language === 'plaintext' ||
      text.length > 120000
    )
      return
    let disposed = false
    const ranges: [string, Range][] = []
    const highlight = async () => {
      await monaco.editor.colorize(' ', language, {})
      if (disposed) return
      let start = 0
      const lines = text.split('\n')
      monaco.editor.tokenize(text, language).forEach((tokens, i) => {
        for (const [j, token] of tokens.entries()) {
          const type = token.type.split('.')[0]
          if (!['keyword', 'string', 'comment', 'number', 'type', 'tag', 'attribute', 'regexp'].includes(type))
            continue
          const range = new Range(),
            key = 'snippet-' + type
          range.setStart(node, start + token.offset)
          range.setEnd(node, start + (tokens[j + 1]?.offset ?? lines[i].length))
          if (!css.has(key)) css.set(key, new H())
          css.get(key).add(range)
          ranges.push([key, range])
        }
        start += lines[i].length + 1
      })
      code.dataset.syntax = language
    }
    void highlight().catch(() => {
      /* Plain text remains selectable. */
    })
    return () => {
      disposed = true
      for (const [key, r] of ranges) css.get(key)?.delete(r)
    }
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
    <button
      title="Copy code"
      onClick={() =>
        navigator.clipboard
          .writeText(text)
          .then(() => notify('Code copied'))
          .catch(report)
      }
    >
      <Copy />
      Copy
    </button>
  )
}
function SnippetBar({ pre, path, target }: { pre: HTMLElement; path: string; target?: Suggestion }) {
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
      <b>{language === 'csharp' ? 'C#' : language === 'plaintext' ? 'Text' : language}</b>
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
}: {
  root: RefObject<HTMLElement | null>
  html?: string
  file: string
  target?: Suggestion
}) {
  const [slots, set] = useState<{ host: HTMLElement; pre: HTMLElement }[]>([])
  useLayoutEffect(() => {
    if (!root.current || !html) return
    const slots = Array.from(root.current.querySelectorAll<HTMLElement>('pre'))
      .filter((el) => !el.closest('.inline-thread') || el.closest('.markdown') === root.current)
      .map((pre) => {
        const host = document.createElement('div')
        host.className = 'snippet-head'
        pre.before(host)
        return { host, pre }
      })
    set(slots)
    return () => slots.forEach((s) => s.host.remove())
  }, [root, html])
  return slots.map(({ pre, host }, i) =>
    createPortal(<SnippetBar pre={pre} path={file} target={target} />, host, String(i)),
  )
}

export function EvidenceCode({ text, file }: { text: string; file: string }) {
  const root = useRef<HTMLDivElement>(null)
  return (
    <div ref={root}>
      <pre>
        <code>{text}</code>
      </pre>
      <Snippets root={root} html={text} file={file} />
    </div>
  )
}
