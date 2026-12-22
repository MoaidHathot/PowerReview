import { useEffect, useRef, useState, type ReactNode } from 'react'
import { X, Search, LoaderCircle, TriangleAlert, Check, Sparkles, Minus, Square } from 'lucide-react'
import { api, report } from './api'

export function Mark({ size = 30 }: { size?: number }) {
  return (
    <svg width={size} height={size} viewBox="0 0 32 32" fill="none" aria-hidden="true">
      <path d="M5 4.5h13c5 0 8.5 3.1 8.5 7.8s-3.5 7.8-8.5 7.8h-5L5 28V4.5Z" fill="currentColor" />
      <path
        d="m10 12 3.1 3.1L20 8.2"
        stroke="var(--rail)"
        strokeWidth="2.6"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
      <path d="m25 17 1.8 4.3L31 23l-4.2 1.7L25 29l-1.8-4.3L19 23l4.2-1.7Z" fill="#a696ff" />
    </svg>
  )
}
export function Avatar({ name, ai, size = 30 }: { name: string; ai?: boolean; size?: number }) {
  const initials = (name || 'Unknown')
    .trim()
    .split(/[\s._@-]+/)
    .slice(0, 2)
    .map((n) => n[0])
    .join('')
    .toUpperCase()
  const color = [...initials].reduce((n, c) => n + c.charCodeAt(0), 1) % 6
  return (
    <span
      className={`avatar a${color} ${ai ? 'bot' : ''}`}
      style={{ width: size, height: size, fontSize: size * 0.34 }}
      title={name}
    >
      {ai ? <Sparkles size={size * 0.54} /> : initials}
    </span>
  )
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
  const ref = useRef<HTMLDialogElement>(null)
  useEffect(() => {
    const el = ref.current!
    el.showModal()
    return () => el.close()
  }, [])
  return (
    <dialog
      ref={ref}
      className={wide ? 'wide' : ''}
      onCancel={(e) => {
        e.preventDefault()
        close()
      }}
      onClick={(e) => {
        if (e.currentTarget === e.target) close()
      }}
    >
      <div className="dialog-content">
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
      <div className="empty-icon">
        <Icon size={24} />
      </div>
      <h3>{title}</h3>
      <div>{children}</div>
    </div>
  )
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
export function Toast() {
  const [message, set] = useState<{ text: string; error: boolean }>()
  useEffect(() => {
    let timer: number
    const receive = (e: any) => {
      set(e.detail)
      clearTimeout(timer)
      timer = window.setTimeout(() => set(undefined), e.detail.error ? 10000 : 4100)
    }
    window.addEventListener('toast', receive)
    return () => {
      clearTimeout(timer)
      window.removeEventListener('toast', receive)
    }
  }, [])
  return message ? (
    <div className={'toast ' + (message.error ? 'bad' : '')} role="status">
      {message.error ? <TriangleAlert /> : <Check />}
      {message.text}
      <button onClick={() => set(undefined)}>
        <X />
      </button>
    </div>
  ) : null
}
