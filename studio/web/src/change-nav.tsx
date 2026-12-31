import { useEffect, useRef, useState, type RefObject } from 'react'
import { ArrowDown, ArrowUp, Check, ChevronDown, MessageCircleQuestion } from './icons'
import { Panel } from './menu'
import { listChanges, reveal, type ChangeKind, type TrackedChange } from './tracked'

/** What the reader wants to see of the differences between two versions of a document. */
export type TrackedView = { show?: ChangeKind[]; only?: boolean }
/** What the reader has looked at, and where the list of what is left wants to go. */
export type ChangeTrail = {
  looked: ReadonlySet<string>
  see: (key: string) => void
  /** Go to this one. A new object asks again. */
  seek?: { key: string }
  explain: (key: string) => void
}
export const usualKinds: ChangeKind[] = ['added', 'modified', 'moved', 'removed']
const kinds: [ChangeKind, string][] = [
  ['added', 'Added'],
  ['modified', 'Changed'],
  ['moved', 'Moved'],
  ['removed', 'Removed'],
  ['format', 'Only formatting'],
]

/** From one change to the next, and all of them by section. */
export function ChangeNav({
  root,
  html,
  label,
  view,
  look,
  at,
  trail,
}: {
  root: RefObject<HTMLElement | null>
  html: string
  /** Which versions, such as v19 → v20. */
  label: string
  view: TrackedView
  look: (view: TrackedView) => void
  /** The lines of the change being looked at. */
  at: (lines?: [number, number]) => void
  trail?: ChangeTrail
}) {
  const [found, set] = useState<TrackedChange[]>([]),
    [current, choose] = useState(-1),
    [open, show] = useState(false)
  const owner = useRef<HTMLButtonElement>(null),
    shown = view.show ?? usualKinds
  useEffect(() => {
    set(root.current ? listChanges(root.current) : [])
    choose(-1)
    return () => at(undefined)
  }, [html])
  function go(index: number) {
    const change = found[index],
      pane = root.current?.closest<HTMLElement>('.preview-pane')
    if (!change || !pane) return
    root.current!.querySelectorAll('.change-now').forEach((el) => el.classList.remove('change-now'))
    change.els.forEach((el) => el.classList.add('change-now'))
    reveal(change.els[0].parentElement)
    pane.scrollTop +=
      change.els[0].getBoundingClientRect().top - pane.getBoundingClientRect().top - pane.clientHeight * 0.28
    const lines = change.els
      .map((el) => el.dataset.lines?.split('-').map(Number))
      .filter((l) => l !== undefined)
    at(lines.length ? [Math.min(...lines.map((l) => l[0])), Math.max(...lines.map((l) => l[1]))] : undefined)
    choose(index)
  }
  function step(by: number) {
    if (!found.length) return
    if (current >= 0) return go((current + by + found.length) % found.length)
    // The first step starts from what is being read, not from the top of the document.
    const pane = root.current!.closest<HTMLElement>('.preview-pane')!.getBoundingClientRect(),
      next = found.findIndex((c) => c.els[0].getBoundingClientRect().bottom > pane.top + 4)
    go(by > 0 ? Math.max(next, 0) : ((next < 0 ? found.length : next) - 1 + found.length) % found.length)
  }
  // Somebody who stays with a change has read it. Flicking past it isn't reading.
  const key = found[current]?.key,
    see = useRef(trail?.see)
  see.current = trail?.see
  useEffect(() => {
    if (!key) return
    const timer = window.setTimeout(() => see.current?.(key), 1200)
    return () => window.clearTimeout(timer)
  }, [key])
  const sought = useRef<ChangeTrail['seek']>(undefined)
  useEffect(() => {
    const { seek } = trail ?? {}
    if (!seek || seek === sought.current || !found.length) return
    const index = found.findIndex((c) => c.key === seek.key)
    if (index < 0) return
    sought.current = seek
    // The page finds its own place first when it has just been opened.
    const timer = window.setTimeout(() => go(index), 60)
    return () => window.clearTimeout(timer)
  }, [trail?.seek, found])
  const stepping = useRef(step)
  stepping.current = step
  useEffect(() => {
    const key = (e: KeyboardEvent) => {
      if (e.key !== 'F7' || e.ctrlKey || e.altKey || e.metaKey || document.querySelector('dialog[open]')) return
      e.preventDefault()
      e.stopPropagation()
      stepping.current(e.shiftKey ? -1 : 1)
    }
    window.addEventListener('keydown', key, true)
    return () => window.removeEventListener('keydown', key, true)
  }, [])
  const sections: [string, [TrackedChange, number][]][] = []
  found.forEach((c, i) => {
    if (sections.at(-1)?.[0] !== c.section) sections.push([c.section, []])
    sections.at(-1)![1].push([c, i])
  })
  return (
    <div className="change-nav" role="group" aria-label="Changes in this document">
      <button ref={owner} aria-expanded={open} title={`All changes, ${label}`} onClick={() => show(!open)}>
        <b>
          {!found.length
            ? 'No changes to show'
            : current < 0
              ? `${found.length} ${found.length === 1 ? 'change' : 'changes'}`
              : `${current + 1} of ${found.length}`}
        </b>
        <small>{label}</small>
        <ChevronDown />
      </button>
      <button title="Previous change · Shift+F7" disabled={!found.length} onClick={() => step(-1)}>
        <ArrowUp />
      </button>
      <button title="Next change · F7" disabled={!found.length} onClick={() => step(1)}>
        <ArrowDown />
      </button>
      {trail && key && (
        <button
          title="Before, after and why"
          aria-label="Before, after and why"
          onClick={() => trail.explain(key)}
        >
          <MessageCircleQuestion />
        </button>
      )}
      {open && (
        <Panel anchor={owner} close={() => show(false)} label="Changes" className="change-list" align="end">
          <div className="change-kinds">
            {kinds.map(([kind, name]) => (
              <label key={kind} className="check" data-kind={kind}>
                <input
                  type="checkbox"
                  checked={shown.includes(kind)}
                  onChange={(e) =>
                    look({
                      ...view,
                      show: e.target.checked ? [...shown, kind] : shown.filter((k) => k !== kind),
                    })
                  }
                />
                {name}
              </label>
            ))}
            <label className="check only">
              <input
                type="checkbox"
                checked={!!view.only}
                onChange={(e) => look({ ...view, only: e.target.checked })}
              />
              Fold what stayed the same
            </label>
          </div>
          <div className="scroll">
            {sections.map(([section, items], n) => (
              <section key={n}>
                {section && <h4 className="crop">{section}</h4>}
                {items.map(([c, i]) => (
                  <button
                    key={c.number}
                    data-kind={c.kind}
                    aria-current={i === current || undefined}
                    title={kinds.find(([k]) => k === c.kind)![1]}
                    onClick={() => {
                      show(false)
                      go(i)
                    }}
                  >
                    <i />
                    <span className="crop grow">{c.words || 'A picture'}</span>
                    {trail?.looked.has(c.key) && <Check aria-label="Looked at" />}
                  </button>
                ))}
              </section>
            ))}
          </div>
        </Panel>
      )}
    </div>
  )
}
