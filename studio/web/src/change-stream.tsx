import { useEffect, useLayoutEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { ChevronDown, ChevronRight, FileCode2, Maximize2, MessageSquare, RotateCw } from './icons'
import { api, nameOf, pretty, type Diff } from './api'
import type { StreamSize } from './editor'
import { learn } from './vocabulary'

type Change = { path: string; change_type: string; original_path?: string }
type Result = { diff?: Diff; error?: string }
type Listener = (result: Result) => void

// Keep a small cache for this comparison only. A fast scroll drops queued reads
// before they reach the bridge; at most two files may be loading at once.
class FileWindow {
  constructor(private read: (path: string) => Promise<Diff>) {}
  private waiting = new Map<string, Listener>()
  private pending = new Set<string>()
  private cache = new Map<string, Diff>()
  private bytes = 0
  watch(path: string, callback: Listener) {
    const hit = this.cache.get(path)
    if (hit) {
      this.cache.delete(path)
      this.cache.set(path, hit)
      callback({ diff: hit })
    } else {
      this.waiting.set(path, callback)
      this.drain()
    }
    return () => {
      if (this.waiting.get(path) === callback) this.waiting.delete(path)
    }
  }
  private drain() {
    for (const path of this.waiting.keys()) {
      if (this.pending.size >= 2) break
      if (this.pending.has(path)) continue
      this.pending.add(path)
      const size = (d: Diff) => 2 * ((d.left.text?.length || 0) + (d.right.text?.length || 0))
      this.read(path)
        .then(
          (diff) => {
            this.cache.set(path, diff)
            this.bytes += size(diff)
            while (this.cache.size > 12 || this.bytes > 16_000_000) {
              const [key, old] = this.cache.entries().next().value!
              this.cache.delete(key)
              this.bytes -= size(old)
            }
            this.waiting.get(path)?.({ diff })
          },
          (error) => this.waiting.get(path)?.({ error: error.message || 'File unavailable' }),
        )
        .finally(() => {
          this.pending.delete(path)
          this.waiting.delete(path)
          this.drain()
        })
    }
  }
}

type Props = {
  url: string
  from?: number
  to?: number
  files: Change[]
  active: string
  request?: { path: string }
  jump?: string
  counts: Map<string, number>
  locked: boolean
  activate: (path: string) => void
  single: (path: string) => void
  checkbox: (path: string) => ReactNode
  render: (diff: Diff, measure: (s: StreamSize) => void) => ReactNode
}

function FileBlock({
  item,
  near,
  window: loader,
  stream,
}: {
  item: Change
  near: boolean
  window: FileWindow
  stream: Props
}) {
  const [collapsed, fold] = useState(false),
    [result, set] = useState<Result>(),
    [attempt, retry] = useState(0)
  const [size, report] = useState<StreamSize>({ height: 262 })
  const { path } = item,
    active = stream.active === path,
    count = stream.counts.get(path) ?? 0
  const mounted = !collapsed && (near || active)
  useLayoutEffect(() => {
    if (stream.request?.path === path) fold(false)
  }, [stream.request, path])
  useEffect(() => {
    if (!mounted) {
      set(undefined)
      return
    }
    return loader.watch(path, set)
  }, [loader, path, mounted, attempt])
  const binary = result?.diff?.left.binary || result?.diff?.right.binary
  return (
    <section className={'change-block' + (active ? ' current' : '')} data-stream-file={path}>
      <div className="change-head">
        <button
          className="stream-name grow"
          aria-expanded={!collapsed}
          title={path}
          onClick={() => fold(!collapsed)}
          disabled={active && stream.locked}
        >
          {collapsed ? <ChevronRight /> : <ChevronDown />}
          <FileCode2 />
          <span className="grow">
            <b className="crop">{nameOf(path)}</b>
            <small className="crop">
              {item.original_path && item.original_path !== path ? `${item.original_path} → ` : ''}
              {path}
            </small>
          </span>
        </button>
        {size.added != null ? (
          <span className="stream-stats">
            <span>{size.added ? `+${size.added}` : ''}</span>
            <span>{size.removed ? `−${size.removed}` : ''}</span>
          </span>
        ) : (
          <small className="stream-label">{pretty(item.change_type)}</small>
        )}
        {count > 0 && (
          <span title="Matching comments" className="stream-count">
            <MessageSquare />
            {count}
          </span>
        )}
        {stream.checkbox(path)}
        <button
          className="open-file"
          title={`Open ${path} in single-file view`}
          onClick={() => stream.single(path)}
        >
          <Maximize2 />
          <span>Open file</span>
        </button>
      </div>
      {!collapsed && (
        <div
          className="change-body"
          style={{ height: result?.error || binary ? 85 : size.height }}
          onPointerDownCapture={() => {
            if (!active) stream.activate(path)
          }}
        >
          {result?.error ? (
            <div className="stream-message">
              <span>{result.error}</span>
              <button
                className="outline"
                onClick={() => {
                  set(undefined)
                  retry((n) => n + 1)
                }}
              >
                <RotateCw />
                Retry
              </button>
            </div>
          ) : binary ? (
            <div className="stream-message">Binary file · No text preview</div>
          ) : mounted && result?.diff ? (
            stream.render(result.diff, report)
          ) : (
            <div className="stream-message">{near ? 'Loading changes…' : ''}</div>
          )}
        </div>
      )}
    </section>
  )
}

export function ChangeStream(props: Props) {
  const { url, from, to, files, active, request } = props
  const host = useRef<HTMLDivElement>(null),
    initial = useRef(active),
    explicit = useRef(false)
  const [near, update] = useState<Set<string>>(() => new Set([active]))
  const loader = useMemo(
    () =>
      new FileWindow(async (file) => {
        const diff = await api<Diff>('diff', { url, file, from, to })
        learn(url, diff)
        return diff
      }),
    [url, from, to],
  )
  const paths = JSON.stringify(files.map((f) => f.path))
  useLayoutEffect(() => {
    const box = host.current!,
      visible = new Set<string>()
    if (!props.locked && files.length && !files.some((item) => item.path === active)) {
      box.scrollTop = 0
      props.activate(files[0].path)
    }
    const observer = new IntersectionObserver(
      (entries) => {
        for (const e of entries) {
          const path = (e.target as HTMLElement).dataset.streamFile!
          if (e.isIntersecting) visible.add(path)
          else visible.delete(path)
        }
        update(new Set(visible))
      },
      { root: box, rootMargin: '480px 0px' },
    )
    for (const block of box.querySelectorAll('.change-block')) observer.observe(block)
    return () => observer.disconnect()
  }, [paths])
  const answered = useRef<unknown>(null)
  useLayoutEffect(() => {
    // Returning to this tab runs layout effects again. The reader's own scroll
    // position is still right then, so follow each request only once.
    if (answered.current === (request ?? undefined)) return
    answered.current = request
    const box = host.current!
    const path = request?.path || initial.current
    const block = Array.from(box.querySelectorAll<HTMLElement>('.change-block')).find(
      (b) => b.dataset.streamFile === path,
    )
    explicit.current = !!block
    if (!block) return
    box.scrollTop = block.offsetTop - 8
    // A deferred alignment can expand an unchanged region after the editor's
    // initial reveal. Keep the requested line anchored through those reflows,
    // but hand control back as soon as the reader scrolls, clicks or searches.
    const settle = () => {
      if (!explicit.current || !block.isConnected) return
      const target = props.jump && block.querySelector<HTMLElement>('.focus-strip')
      if (target) {
        const delta = target.getBoundingClientRect().top - box.getBoundingClientRect().top
        if (delta < 60 || delta > box.clientHeight - 35)
          box.scrollTop += delta - Math.max(80, box.clientHeight * 0.32)
      } else if (!props.jump) box.scrollTop = block.offsetTop - 8
    }
    const observer = new ResizeObserver(settle)
    for (const section of box.querySelectorAll('.change-block')) {
      observer.observe(section)
      if (section === block) break
    }
    return () => observer.disconnect()
  }, [request])
  const follow = () => {
    explicit.current = false
  }
  return (
    <div
      className="change-stream"
      ref={host}
      tabIndex={0}
      aria-label="All changed files"
      onWheelCapture={follow}
      onInputCapture={follow}
      onKeyDownCapture={follow}
      onPointerDownCapture={follow}
      onScroll={(e) => {
        const box = e.currentTarget
        if (
          explicit.current ||
          props.locked ||
          box.querySelector('.composer textarea:focus,.file-find input:focus')
        )
          return
        const blocks = box.querySelectorAll<HTMLElement>('.change-block')
        let index = 0
        if (box.scrollHeight - box.clientHeight - box.scrollTop < 2 && box.scrollTop > 0)
          index = blocks.length - 1
        else while (index + 1 < blocks.length && blocks[index + 1].offsetTop < box.scrollTop + 65) index++
        const path = blocks[index]?.dataset.streamFile
        if (path && path !== active) props.activate(path)
      }}
    >
      {files.map((item) => (
        <FileBlock item={item} stream={props} key={item.path} near={near.has(item.path)} window={loader} />
      ))}
      {!files.length && <div className="stream-message">No matching files in this comparison.</div>}
    </div>
  )
}
