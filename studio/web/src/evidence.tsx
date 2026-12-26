import { useEffect, useLayoutEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import {
  BookOpenText,
  Braces,
  ChevronRight,
  CircleAlert,
  Clock,
  Copy,
  ExternalLink,
  FileCode,
  FlaskConical,
  Globe,
  Package,
  Search,
} from './icons'
import { api, external, nameOf, notify, pretty, report, useLoad } from './api'
import { Markdown } from './markdown'
import { EvidenceCode, languageOf, paintMatches, paintSyntax } from './snippets'
import { Loading, Modal } from './ui'

const copy = (text: string) =>
  navigator.clipboard
    .writeText(text)
    .then(() => notify('Copied'))
    .catch(report)

/** Read JSON that was cut off by closing what was still open, and says whether that was needed. A tool can answer
 * twice, with data and then with text. Those become a list, or one when they say the same. */
export function readJson(text: string): { value: any; cut: boolean } | undefined {
  const source = text.replace(/\n\[truncated\]$/, '').trim()
  if (!/^[[{]/.test(source)) return
  try {
    return { value: JSON.parse(source), cut: false }
  } catch {}
  const open: string[] = []
  let quoted = false,
    escaped = false,
    /** The last place where everything read so far was complete. */
    whole = 0,
    rest: string[] = []
  for (let i = 0; i < source.length; i++) {
    const c = source[i]
    if (quoted) {
      if (escaped) escaped = false
      else if (c === '\\') escaped = true
      else if (c === '"') quoted = false
      continue
    }
    if (c === '"') quoted = true
    else if (c === '{' || c === '[') open.push(c === '{' ? '}' : ']')
    else if ((c === '}' || c === ']') && (open.pop(), !open.length)) {
      let first: any
      try {
        first = JSON.parse(source.slice(0, i + 1))
      } catch {
        return
      }
      const after = source.slice(i + 1).trim(),
        next = readJson(after) ?? { value: after, cut: false }
      const same = JSON.stringify(next.value) === JSON.stringify(first)
      return same ? { value: first, cut: false } : { value: [first, next.value], cut: next.cut }
    }
    if (',{}[]'.includes(c)) {
      whole = c === ',' ? i : i + 1
      rest = [...open]
    }
  }
  const end = (left: string[]) => [...left].reverse().join('')
  const attempts = quoted
    ? [source.replace(/\\(?:u[\da-f]{0,3})?$/i, '') + '"' + end(open), source.slice(0, whole) + end(rest)]
    : [source + end(open), source.slice(0, whole) + end(rest)]
  for (const attempt of attempts)
    try {
      return { value: JSON.parse(attempt), cut: true }
    } catch {}
}

/** JSON people can read: coloured, folded where it is long, text with its real line breaks. */
export function JsonView({ value, depth = 0 }: { value: any; depth?: number }) {
  const [all, more] = useState(false)
  if (value === null || typeof value === 'boolean') return <i className="j-word">{String(value)}</i>
  if (typeof value === 'number') return <i className="j-number">{value}</i>
  if (typeof value === 'string') {
    const inside = value.length > 1 && value.length < 60000 ? readJson(value) : undefined
    if (inside && typeof inside.value === 'object' && depth < 12)
      return <JsonView value={inside.value} depth={depth + 1} />
    if (/^https?:\/\/\S+$/.test(value))
      return (
        <button className="j-link" onClick={() => external(value)}>
          {value}
        </button>
      )
    const long = value.length > 700 && !all,
      shown = long ? value.slice(0, 600) + '…' : value
    return (
      <>
        {/\n/.test(value.trim()) ? (
          <pre className="j-text">{shown}</pre>
        ) : (
          <span className="j-string">{shown}</span>
        )}
        {long && (
          <button className="text-btn" onClick={() => more(true)}>
            Show all {value.length.toLocaleString()} characters
          </button>
        )}
      </>
    )
  }
  const list = Array.isArray(value),
    entries: [string, any][] = list ? value.map((v: any, i: number) => [String(i), v]) : Object.entries(value)
  if (!entries.length) return <span className="j-empty">{list ? 'empty list' : 'empty'}</span>
  const rows = (
    <div className="j-rows">
      {(all ? entries : entries.slice(0, 60)).map(([key, v]) => (
        <div key={key}>
          <span className="j-key">{list ? Number(key) + 1 : key}</span>
          <JsonView value={v} depth={depth + 1} />
        </div>
      ))}
      {entries.length > 60 && !all && (
        <button className="text-btn" onClick={() => more(true)}>
          Show {entries.length - 60} more
        </button>
      )}
    </div>
  )
  if (!depth) return <div className="json-view">{rows}</div>
  return (
    <details className="j-fold" open={depth < 3 && entries.length <= 12}>
      <summary>
        {list
          ? `${entries.length} ${entries.length === 1 ? 'item' : 'items'}`
          : entries
              .slice(0, 4)
              .map(([k]) => k)
              .join(', ') + (entries.length > 4 ? ', …' : '')}
      </summary>
      {rows}
    </details>
  )
}

type Line = { text: string; was?: string; now?: string; sign?: string }
/** The harness numbers the lines it shows an agent. Give them back their gutter. */
export function numbered(text: string): Line[] | undefined {
  const lines = text.replace(/\r?\n$/, '').split(/\r?\n/)
  const read = lines.map((line): Line | undefined => {
    const change = /^([ +-]) (\d+|-):(\d+|-)(?: (.*))?$/.exec(line)
    if (change)
      return {
        sign: change[1].trim(),
        was: change[2].replace('-', ''),
        now: change[3].replace('-', ''),
        text: change[4] ?? '',
      }
    const plain = /^(\d+): ?(.*)$/.exec(line)
    return plain ? { now: plain[1], text: plain[2] } : undefined
  })
  return read.length && read.every(Boolean) ? (read as Line[]) : undefined
}

/** Lines of code with their numbers, coloured like the editor. The cited ones are marked and scrolled to. */
export function CodeLines({
  lines,
  file,
  cited,
  find = '',
}: {
  lines: Line[]
  file: string
  cited?: [number, number]
  /** A word to mark wherever it occurs. */
  find?: string
}) {
  const box = useRef<HTMLDivElement>(null)
  const both = lines.some((l) => l.was !== undefined),
    counted = lines.some((l) => l.now !== undefined),
    signed = lines.some((l) => l.sign)
  useEffect(() => {
    const rows = box.current!.querySelectorAll('code'),
      text = lines.map((l) => l.text)
    const place = (line: number, column: number): [Node, number] | undefined => {
      const node = rows[line]?.firstChild
      return node ? [node, column] : undefined
    }
    const colours = paintSyntax(text.join('\n'), languageOf(file), place),
      matches = paintMatches(text, find, place)
    return () => {
      colours?.()
      matches?.()
    }
  }, [lines, file, find])
  useLayoutEffect(() => {
    const first = box.current!.querySelector<HTMLElement>('.cited')
    // Two lines of what leads up to it.
    if (first) box.current!.scrollTop = first.offsetTop - first.offsetHeight * 2
  }, [lines, cited?.[0]])
  return (
    <div className={'code-lines' + (both ? ' both' : '')} ref={box} tabIndex={0}>
      {lines.map((l, i) => {
        const at = Number(l.now || l.was)
        return (
          <div
            key={i}
            className={
              (l.sign === '+' ? 'added' : l.sign === '-' ? 'removed' : '') +
              (cited && at >= cited[0] && at <= cited[1] ? ' cited' : '')
            }
          >
            <span className="gutter">
              {both && <i data-line={l.was} />}
              {counted && <i data-line={l.now} />}
              {signed && <i className="sign" data-line={l.sign === '-' ? '−' : l.sign} />}
            </span>
            <code>{l.text}</code>
          </div>
        )
      })}
    </div>
  )
}

function Edit({ file, before, after }: { file: string; before: string; after: string }) {
  const lines = useMemo(() => {
    const signed = (text: string, sign: string) =>
      text ? text.split(/\r?\n/).map((line): Line => ({ text: line, sign })) : []
    return [...signed(before, '-'), ...signed(after, '+')]
  }, [before, after])
  return <CodeLines lines={lines} file={file} />
}
function Source({ text, file, cited }: { text: string; file: string; cited?: [number, number] }) {
  const lines = useMemo(() => numbered(text), [text])
  return lines ? (
    <CodeLines lines={lines} file={file} cited={cited} />
  ) : (
    <EvidenceCode text={text} file={file} />
  )
}
const citedLines = (where?: string): [number, number] | undefined => {
  const match = /\b(?:lines?|L)\s*(\d+)(?:\s*[-–]\s*(\d+))?/i.exec(where || '')
  return match ? [Number(match[1]), Number(match[2] || match[1])] : undefined
}

function Bars({ rows }: { rows: { label: string; value: number; text: string }[] }) {
  const max = Math.max(...rows.map((r) => Math.abs(r.value))) || 1
  return (
    <div className="bars">
      {rows.map((r, i) => (
        <div key={i}>
          <span>{r.label}</span>
          <div>
            <i style={{ width: (Math.abs(r.value) / max) * 100 + '%' }} />
          </div>
          <b>{r.text}</b>
        </div>
      ))}
    </div>
  )
}
export function Exhibit({ data }: { data: any }) {
  const bars = data.rows.map((r: any) => ({ label: r[0], value: parseFloat(r[1]), text: r[1] }))
  const numbers = data.columns.map((_: any, j: number) =>
    data.rows.every((r: any) => r[j] != null && String(r[j]).trim() !== '' && Number.isFinite(Number(r[j]))),
  )
  return (
    <figure className="exhibit">
      <figcaption>{data.title}</figcaption>
      {data.kind === 'bar' && bars.length > 1 && bars.every((b: any) => Number.isFinite(b.value)) && (
        <Bars rows={bars} />
      )}
      <table>
        <thead>
          <tr>
            {data.columns.map((c: string, i: number) => (
              <th key={i} className={numbers[i] ? 'number' : ''}>
                {c}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {data.rows.map((r: any, i: number) => (
            <tr key={i}>
              {r.map((v: string, j: number) => (
                <td key={j} className={numbers[j] ? 'number' : ''}>
                  {v}
                </td>
              ))}
            </tr>
          ))}
        </tbody>
      </table>
    </figure>
  )
}

export type Trial = { evidence: string; recipe: string; succeeded?: boolean | null; problem?: string | null }
const languages: Record<string, string> = {
  csharp: 'C#',
  powershell: 'PowerShell',
  python: 'Python',
  javascript: 'JavaScript',
}
export function checkName(recipe: string) {
  const name = recipe.slice(recipe.indexOf(':') + 1)
  return `${(recipe.startsWith('scratch:') && languages[name]) || pretty(name)} check`
}
/** How a check went, in words that don't mistake a missing package for an answer. */
export function outcomeOf(trial: Pick<Trial, 'succeeded' | 'problem'>) {
  const [word, tone, why] =
    trial.problem === 'packages'
      ? [
          'Couldn’t run',
          'wait',
          'A package it needs isn’t available here, so it never started. This says nothing about the claim.',
        ]
      : trial.problem === 'build'
        ? ['Didn’t compile', 'wait', 'The program has an error, so the claim wasn’t tested.']
        : trial.problem === 'syntax' || trial.problem === 'start'
          ? [
              'Didn’t start',
              'wait',
              (trial.problem === 'syntax' ? 'The script has a syntax error' : 'Windows couldn’t start it') +
                ', so the claim wasn’t tested.',
            ]
          : trial.problem === 'time'
            ? [
                'Ran out of time',
                'wait',
                'It was still running when its time was up. This is what it had printed by then.',
              ]
            : trial.succeeded
              ? ['Ran successfully', 'ok', '']
              : trial.succeeded === false
                ? [
                    'Ended with an error',
                    'no',
                    'It ran, then stopped with an error. That can be the result, or a mistake in the check itself.',
                  ]
                : ['See its output', '', '']
  return { word, tone, why }
}
// Until 0.12.1 the reason wasn't recorded, and all checks were C#. What .NET printed still tells.
function problemOf(m: any): string {
  if (m.problem || m.exit_code === 0) return m.problem || ''
  const text = String(m.output)
  return text.includes('error NU1')
    ? 'packages'
    : text.includes('The build failed. Fix the build errors and run again.')
      ? 'build'
      : ''
}

/** What a program printed. Build tools repeat themselves, so the same complaint shows once. */
function Printed({ text }: { text: string }) {
  const lines = useMemo(() => {
    const seen = new Map<string, { text: string; tone: string; times: number }>(),
      out: { text: string; tone: string; times: number }[] = []
    const clean = text
      .replace(/\u001b\[[\d;]*m/g, '')
      // The trial's own folder is gone and only gets in the way.
      .replace(/(?:[A-Z]:)?[^\s"'()]*[\\/]powerreviewer-[\w.]+[\\/]/gi, '')
      .trim()
    for (const line of clean.split(/(?:\r?\n){2,}|\r?\n/)) {
      const tone = /\b(?:error|exception|fail(?:ed|ure)?|traceback)\b/i.test(line)
        ? 'no'
        : /\bwarn(?:ing)?\b/i.test(line)
          ? 'wait'
          : ''
      const old = tone ? seen.get(line) : undefined
      if (old) old.times++
      else {
        const next = { text: line, tone, times: 1 }
        if (tone) seen.set(line, next)
        out.push(next)
      }
    }
    return out
  }, [text])
  if (lines.length === 1 && !lines[0].text) return <p className="hint">It printed nothing.</p>
  return (
    <pre className="printed" tabIndex={0}>
      {lines.map((l, i) => (
        <span key={i} data-tone={l.tone || undefined}>
          {l.text || ' '}
          {l.times > 1 && <b title={`Printed ${l.times} times`}>×{l.times}</b>}
          {'\n'}
        </span>
      ))}
    </pre>
  )
}

const seconds = (ms: number) => (ms < 1000 ? `${ms} ms` : `${(ms / 1000).toFixed(ms < 10000 ? 1 : 0)} s`)
function Check({ item, data }: { item: any; data: any }) {
  const runs: any[] = data.measurements,
    single = runs.length === 1
  const label: Record<string, string> = {
    base: 'Before the change',
    source: 'This change',
    variant: 'With the edit',
  }
  const problem = runs.map(problemOf).find(Boolean)
  const outcome = outcomeOf({ problem, succeeded: runs.length > 0 && runs.every((m) => m.exit_code === 0) })
  return (
    <>
      <div className="check-outcome" data-tone={outcome.tone}>
        <b>{outcome.word}</b>
        {outcome.why && <span>{outcome.why}</span>}
      </div>
      {data.hypothesis && (
        <section>
          <h4>What it was meant to show</h4>
          <p>{data.hypothesis}</p>
        </section>
      )}
      {!single && (
        <section>
          <h4>How long each took</h4>
          <Bars
            rows={runs.map((m) => ({
              label: label[m.variant] ?? pretty(m.variant),
              value: m.elapsed_ms,
              text: seconds(m.elapsed_ms),
            }))}
          />
        </section>
      )}
      {runs.map((m, i) => (
        <section key={i}>
          <h4>
            {single ? 'What it printed' : (label[m.variant] ?? pretty(m.variant))}
            <small>
              <Clock /> {seconds(m.elapsed_ms)}
              {problemOf(m) !== 'time' && ` · exit code ${m.exit_code}`}
            </small>
          </h4>
          <Printed text={String(m.output)} />
        </section>
      ))}
      {item.input?.edits?.map((edit: any, i: number) =>
        edit.replace ? (
          <section key={i}>
            <h4>
              What it changed <small>{edit.path}</small>
            </h4>
            <Edit file={edit.path} before={edit.replace} after={edit.content} />
          </section>
        ) : (
          <section key={i}>
            <h4>The program</h4>
            <EvidenceCode text={edit.content} file={edit.path} name={edit.path} />
          </section>
        ),
      )}
      {data.environment && <small>{data.environment}</small>}
    </>
  )
}

function Hits({ text, query }: { text: string; query?: string }) {
  const files = useMemo(() => {
    const found = new Map<string, Line[]>()
    for (const row of text
      .replace(/\n\[truncated\]$/, '')
      .split('\n')
      .filter(Boolean)) {
      const hit = /^[\da-f]{7,64}:(.+?):(\d+):(.*)$/.exec(row),
        path = hit ? hit[1] : row
      if (!found.has(path)) found.set(path, [])
      if (hit) found.get(path)!.push({ now: hit[2], text: hit[3].trim() })
    }
    return [...found]
  }, [text])
  if (!files.length)
    return <p className="hint">Nothing in the repository matches. That can be the answer too.</p>
  return (
    <div className="hits">
      {files.map(([path, rows]) => (
        <div key={path}>
          <b title={path}>
            {nameOf(path)} <small>{path.slice(0, -nameOf(path).length - 1)}</small>
          </b>
          {!!rows.length && <CodeLines lines={rows} file={path} find={query} />}
        </div>
      ))}
    </div>
  )
}

/** Where a file is, unless its name says it all. */
const folder = (path: string) => (path === nameOf(path) ? undefined : path)

type Doc = { title?: string; url?: string; text: string }
/** Research tools answer in many shapes. Find the passages meant for reading. */
function documents(value: any, depth = 0, found: Doc[] = []): Doc[] {
  if (depth === 1 && typeof value === 'string' && value.length > 200) found.push({ text: value })
  if (!value || typeof value !== 'object' || depth > 5 || found.length >= 12) return found
  if (!Array.isArray(value)) {
    const text = ['markdown', 'text', 'content', 'transcript', 'body', 'snippet', 'summary']
      .map((k) => value[k])
      .find((v) => typeof v === 'string' && v.trim().length > 40)
    if (text) {
      const name = ['title', 'name', 'subject', 'heading']
        .map((k) => value[k])
        .find((v) => typeof v === 'string')
      const url = ['url', 'webUrl', 'web_url', 'link', 'source']
        .map((k) => value[k])
        .find((v) => /^https?:\/\//.test(v))
      found.push({ title: name, url, text })
      return found
    }
  }
  for (const v of Object.values(value)) documents(v, depth + 1, found)
  return found
}

function Picture({ asset }: { asset: any }) {
  const [large, open] = useState(false)
  const src = `data:${asset.mime_type};base64,${asset.data}`
  return (
    <>
      <button className="picture" title="Look closer" onClick={() => open(true)}>
        <img src={src} alt={asset.title} />
      </button>
      {large && (
        <Modal
          title={[asset.title || 'Picture', asset.locator].filter(Boolean).join(' · ')}
          close={() => open(false)}
          wide
        >
          <img className="picture-large" src={src} alt={asset.title} />
        </Modal>
      )}
    </>
  )
}

const address = (url: string) => url.replace(/[.,;:!?)\]'"]+$/, '')
function describe(item: any): { icon: any; title: string; detail?: string } {
  const input = item.input ?? {},
    source = String(item.result.source)
  switch (item.tool) {
    case 'experiment':
      return { icon: FlaskConical, title: checkName(source) }
    case 'source_read':
      return { icon: FileCode, title: nameOf(source), detail: folder(source) }
    case 'source_search':
      return {
        icon: Search,
        title: input.paths ? `Files named like “${input.query}”` : `Search for “${input.query}”`,
      }
    case 'part_read':
      return { icon: FileCode, title: 'Changed lines' }
    case 'mcp_research':
    case 'mcp_catalog':
      return {
        icon: Globe,
        title: pretty(String(input.server || source)),
        detail: input.tool && pretty(input.tool),
      }
    case 'documentation_read':
      return { icon: BookOpenText, title: source }
    case 'nuget_inspect':
      return { icon: Package, title: `${input.package ?? source} ${input.version ?? ''}` }
    default:
      return {
        icon: Braces,
        title: pretty(source.replace(/^[\w-]+:/, '')) || pretty(item.tool),
        detail: pretty(item.tool),
      }
  }
}

/** One thing an agent looked at or tried, shown as what it is. The record behind it is one click away. */
export function EvidenceEntry({
  item,
  locator,
  open: start = true,
}: {
  item: any
  locator?: string
  open?: boolean
}) {
  const [open, toggle] = useState(start),
    [raw, show] = useState(false)
  const { result, input } = item,
    content = String(result.content)
  const read = useMemo(() => readJson(content), [content]),
    data = read?.value
  const { icon: Icon, title, detail } = describe(item)
  const where = locator || input?.heading || input?.arguments?.at
  const quote = String(where || '').match(/[“"]([^”"]+)[”"]/)?.[1]
  const cut = read ? read.cut : /\n\[truncated\]$/.test(content)
  const assets: any[] = result.assets ?? [],
    pictures = assets.filter(
      (a) => a.kind === 'image' && a.data && /^image\/(png|jpeg|webp)$/.test(a.mime_type),
    )
  function jump(url: string) {
    if (quote && !url.includes('#') && url === data?.url)
      return external(url + '#:~:text=' + encodeURIComponent(quote))
    const time = String(where || '').match(/\b(?:(\d+):)?(\d{1,2}):(\d{2})\b/)
    if (time && /^https?:\/\/(?:www\.)?(?:youtu\.be|youtube\.com)\//i.test(url)) {
      const u = new URL(url)
      u.searchParams.set('t', String(Number(time[1] || 0) * 3600 + Number(time[2]) * 60 + Number(time[3])))
      return external(u.href)
    }
    return external(url)
  }
  let body: ReactNode,
    docs: Doc[] = []
  if (item.tool === 'experiment' && Array.isArray(data?.measurements)) body = <Check item={item} data={data} />
  else if (item.tool === 'source_read' && typeof data?.content === 'string')
    body = (
      <CodeLines
        file={result.source}
        cited={citedLines(where)}
        lines={data.content
          .replace(/\r?\n$/, '')
          .split(/\r?\n/)
          .map((text: string, i: number) => ({ text, now: String((data.offset ?? 1) + i) }))}
      />
    )
  else if (item.tool === 'part_read' && typeof data?.text === 'string')
    body = <Source text={data.text} file={data.location?.resource ?? ''} cited={citedLines(where)} />
  else if (item.tool === 'source_search') body = <Hits text={content} query={input?.query} />
  else if (
    data !== undefined &&
    !['mcp_catalog', 'part_list', 'context_list'].includes(item.tool) &&
    (docs = documents(data)).length
  )
    body = docs.map((d, i) => (
      <section key={i} className="passage">
        {(d.title || d.url) && (
          <h4>
            {d.url ? (
              <button className="text-btn" onClick={() => jump(d.url!)}>
                <ExternalLink />
                {d.title || d.url}
              </button>
            ) : (
              d.title
            )}
          </h4>
        )}
        <Markdown source={d.text} />
      </section>
    ))
  else if (data !== undefined) {
    const table = Array.isArray(data) ? data : data?.rows
    const columns =
      Array.isArray(table) && table[0] && typeof table[0] === 'object' && !Array.isArray(table[0])
        ? Object.keys(table[0]).slice(0, 8)
        : []
    body =
      columns.length &&
      table.every((r: any) => Object.values(r ?? {}).every((v) => typeof v !== 'object' || v === null)) ? (
        <Exhibit
          data={{
            title: `${table.length} ${table.length === 1 ? 'row' : 'rows'}`,
            columns,
            rows: table.slice(0, 50).map((r: any) => columns.map((c) => String(r?.[c] ?? ''))),
          }}
        />
      ) : (
        <JsonView value={data} />
      )
  } else if (
    /^\s*#{1,4} |\n#{1,4} |\n[-*] |\]\(https?:/.test(content) ||
    /\.(md|markdown)$/i.test(result.source)
  )
    body = <Markdown source={content.replace(/\n\[truncated\]$/, '')} />
  else body = <EvidenceCode text={content.replace(/\n\[truncated\]$/, '')} file={String(result.source)} />
  const links = Array.from(
    new Set<string>(
      [
        result.source,
        input?.url,
        input?.arguments?.source,
        input?.arguments?.url,
        data?.url,
        !docs.length && data === undefined && item.tool !== 'source_search' ? content : '',
      ]
        .filter(Boolean)
        .flatMap((s) => String(s).match(/https?:\/\/[^\s"<>\\)\]]+/g) || [])
        .map(address),
    ),
  )
    .filter((url) => !assets.some((a) => a.url === url) && !docs.some((d) => d.url === url))
    .slice(0, 8)
  const place =
    data?.location && `${nameOf(data.location.resource)} ${data.location.start}–${data.location.end}`
  const at = place ? folder(data.location.resource) : detail
  return (
    <article className={'proof-card' + (open ? ' open' : '')}>
      <header>
        <button className="proof-title" aria-expanded={open} onClick={() => toggle(!open)}>
          <ChevronRight className="fold" />
          <Icon />
          <b className="crop">{place || title}</b>
          {at && <small className="crop">{at}</small>}
        </button>
        {result.private && <span className="badge">Private</span>}
        <small title={`Recorded for ${item.assignment ?? 'the review'}`}>
          {new Date(item.observed_at).toLocaleString(undefined, {
            month: 'short',
            day: 'numeric',
            hour: '2-digit',
            minute: '2-digit',
          })}
        </small>
        {open && (
          <>
            <button
              className="icon"
              title="Copy"
              onClick={() => copy(raw && read ? JSON.stringify(data, null, 2) : content)}
            >
              <Copy />
            </button>
            <button
              className="icon"
              title={raw ? 'Back to the readable view' : 'Show the record itself'}
              aria-label="Raw data"
              aria-pressed={raw}
              onClick={() => show(!raw)}
            >
              <Braces />
            </button>
          </>
        )}
      </header>
      {open && (
        <div className="proof-body">
          {where && !raw && (
            <p className="locator">
              {/^https?:\/\//.test(String(where)) ? (
                <button className="text-btn url" onClick={() => external(String(where))}>
                  <ExternalLink />
                  {String(where)}
                </button>
              ) : (
                <>Cited: {String(where)}</>
              )}
            </p>
          )}
          {!raw && !!pictures.length && (
            <div className={'pictures' + (pictures.length > 1 ? ' several' : '')}>
              {pictures.map((asset: any, i: number) => (
                <figure key={i}>
                  <Picture asset={asset} />
                  <figcaption>{asset.locator || asset.title}</figcaption>
                </figure>
              ))}
            </div>
          )}
          {!raw &&
            assets
              .filter((asset) => /^https?:/i.test(asset.url))
              .map((asset, i) => (
                <div key={i} className="source-link">
                  <button className="text-btn url" title={asset.url} onClick={() => jump(asset.url)}>
                    <ExternalLink />
                    {asset.title}
                  </button>
                  {asset.locator && <small>{asset.locator}</small>}
                </div>
              ))}
          {raw ? (
            <JsonView
              value={{ asked: input, source: result.source, version: result.version, answer: data ?? content }}
            />
          ) : (
            body
          )}
          {!raw &&
            links.map((url) => (
              <button key={url} className="text-btn url" onClick={() => jump(url)}>
                <ExternalLink />
                {url}
              </button>
            ))}
          {cut && (
            <p className="hint">
              <CircleAlert /> Long results are cut when they are recorded. This is the first part.
            </p>
          )}
        </div>
      )}
    </article>
  )
}

export type Proof = { run: string; finding?: string; evidence?: string; locator?: string }
export function ProofDialog({ url, item, close }: { url: string; item: Proof; close: () => void }) {
  const { value, error } = useLoad<any>(
    () => api('evidence', { url, id: item.run, finding: item.finding, evidence: item.evidence }),
    [url, item],
  )
  const total = (value?.parts?.length ?? 0) + (value?.evidence?.length ?? 0)
  return (
    <Modal title="Evidence" close={close} wide>
      {error ? (
        <div className="warning">{error}</div>
      ) : !value ? (
        <Loading />
      ) : (
        <div className="proof">
          {value.issue && (
            <>
              <h3>{value.issue.concern.title}</h3>
              <Markdown source={value.issue.reason} />
              <p className="hint">
                {pretty(value.issue.state)} · {Math.round(value.issue.confidence * 100)}% model confidence ·{' '}
                {value.observations?.length} observation{value.observations?.length === 1 ? '' : 's'}
              </p>
            </>
          )}
          {value.parts?.map((p: any) => {
            const cited: any[] = (value.issue?.concern?.citations ?? []).filter((c: any) => c.evidence === p.id)
            return (
              <article key={p.id} className="proof-card open">
                <header>
                  <span className="proof-title">
                    <FileCode />
                    <b>
                      {nameOf(p.location.resource)} {p.location.start}–{p.location.end}
                    </b>
                    <small className="crop">{folder(p.location.resource)}</small>
                  </span>
                </header>
                <div className="proof-body">
                  {[item.locator, ...cited.map((c) => [c.label, c.locator].filter(Boolean).join(' · '))]
                    .filter(Boolean)
                    .map((where, j) => (
                      <p className="locator" key={j}>
                        Cited: {where}
                      </p>
                    ))}
                  <Source
                    text={p.text}
                    file={p.location.resource}
                    cited={[item.locator, ...cited.map((c) => c.locator)].map(citedLines).find(Boolean)}
                  />
                </div>
              </article>
            )
          })}
          {value.issue?.concern?.exhibits?.map((v: any, i: number) => <Exhibit key={i} data={v} />)}
          {value.evidence?.map((e: any, i: number) => (
            <EvidenceEntry
              item={e}
              key={e.id}
              open={total <= 3 || i === 0}
              locator={
                item.locator || value.issue?.concern?.citations?.find((c: any) => c.evidence === e.id)?.locator
              }
            />
          ))}
          {!total && <small>No supporting material attached.</small>}
        </div>
      )}
    </Modal>
  )
}
