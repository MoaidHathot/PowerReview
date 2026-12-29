import { useEffect, useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import { X, Search, LoaderCircle, TriangleAlert, Check, Minus, Square } from './icons'
import { api, report, type ToastAction } from './api'
import { AiMark } from './glyphs'

/** The logo: a margin note with its check cut out of it. */
export function Mark({ size = 30 }: { size?: number }) {
  return <AiMark size={size} className="mark" />
}
export function WindowButtons() {
  return (
    <div className="sys">
      {[
        ['minimize', Minus],
        ['maximize', Square],
        ['close', X],
      ].map(([action, I]: any) => (
        <button title={action} key={action} onClick={() => api('window', { action }).catch(report)}>
          <I size={action === 'maximize' ? 12 : 16} />
        </button>
      ))}
    </div>
  )
}
export function Modal({
  title,
  children,
  close,
  wide = false,
}: {
  title: string
  children: ReactNode
  close: () => void
  wide?: boolean
}) {
  const ref = useRef<HTMLDialogElement>(null),
    content = useRef<HTMLDivElement>(null)
  useEffect(() => {
    const el = ref.current!
    // Opening moves focus to the first control, the close button, and a field
    // can't take focus before that. Hand it over now, so pasting works at once.
    el.showModal()
    const wanted = el.querySelector<HTMLElement>('[data-autofocus]') ?? content.current
    wanted?.focus({ preventScroll: true })
    return () => el.close()
  }, [])
  return (
    <dialog
      ref={ref}
      className={wide ? 'wide' : ''}
      onCancel={(e) => {
        // React passes this on from a dialog or file picker inside, and only that one closes.
        if (e.target !== e.currentTarget) return
        e.preventDefault()
        close()
      }}
      onClick={(e) => {
        if (e.currentTarget === e.target) close()
      }}
    >
      <div className="dialog-content" ref={content} tabIndex={-1}>
        <div className="heading">
          <h2>{title}</h2>
          <button title="Close dialog" className="icon" onClick={close}>
            <X />
          </button>
        </div>
        {children}
      </div>
    </dialog>
  )
}
export function Empty({ icon: Icon, title, children }: { icon: any; title: string; children?: ReactNode }) {
  return (
    <div className="empty">
      <Icon />
      <h3>{title}</h3>
      <div>{children}</div>
    </div>
  )
}
/** The width something really has, for pictures that can't just be scaled: their words would shrink along. */
export function useRoom<T extends HTMLElement>(otherwise: number) {
  const ref = useRef<T>(null)
  const [room, set] = useState(otherwise)
  useLayoutEffect(() => {
    const look = () => {
      // Behind another tab there is no width at all.
      if (ref.current?.clientWidth) set(ref.current.clientWidth)
    }
    look()
    const observer = new ResizeObserver(look)
    observer.observe(ref.current!)
    return () => observer.disconnect()
  }, [])
  return [ref, room] as const
}
export function Loading({ text = 'Loading…' }: { text?: string }) {
  return (
    <div className="loading">
      <LoaderCircle className="spin" />
      {text}
    </div>
  )
}
export function SearchBox({
  value,
  change,
  placeholder,
}: {
  value: string
  change: (s: string) => void
  placeholder: string
}) {
  return (
    <label className="search">
      <Search />
      <input type="search" placeholder={placeholder} value={value} onChange={(e) => change(e.target.value)} />
    </label>
  )
}
type Note = { id: number; text: string; error: boolean; action?: ToastAction; about?: string }
let notes = 0
/** Short messages at the bottom of the window. The newest three stay readable,
 * so a finished review can't push away an Undo. */
export function Toast() {
  const [list, set] = useState<Note[]>([])
  const drop = (id: number) => set((old) => old.filter((n) => n.id !== id))
  useEffect(() => {
    const timers = new Set<number>()
    const receive = (e: any) => {
      const note: Note = { ...e.detail, id: ++notes }
      const others = (n: Note) => n.text !== note.text && (!note.about || n.about !== note.about)
      if (!note.text) return set((old) => (old.every(others) ? old : old.filter(others)))
      set((old) => [...old.filter(others), note].slice(-3))
      const timer = window.setTimeout(
        () => {
          timers.delete(timer)
          drop(note.id)
        },
        note.error ? 10000 : note.action ? 9000 : 4500,
      )
      timers.add(timer)
    }
    window.addEventListener('toast', receive)
    return () => {
      timers.forEach((t) => clearTimeout(t))
      window.removeEventListener('toast', receive)
    }
  }, [])
  return (
    <div className="toasts" role="status">
      {list.map((n) => (
        <div key={n.id} className={'toast' + (n.error ? ' bad' : '')}>
          {n.error ? <TriangleAlert /> : <Check />}
          <span>{n.text}</span>
          {n.action && (
            <button
              className="toast-action"
              onClick={() => {
                drop(n.id)
                n.action!.run()
              }}
            >
              {n.action.label}
            </button>
          )}
          <button title="Dismiss message" onClick={() => drop(n.id)}>
            <X />
          </button>
        </div>
      ))}
    </div>
  )
}
