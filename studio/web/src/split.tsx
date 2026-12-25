import { useRef, type CSSProperties } from 'react'
import { followDrag } from './drag'

/** A divider to drag, or to move with the arrow keys. Double-click resets it. */
export function Separator({
  label,
  side,
  size,
  min,
  max,
  resize,
  reset,
  className = '',
  style,
}: {
  className?: string
  style?: CSSProperties
  label: string
  /** The side the pane being resized is on. */
  side: 'left' | 'right'
  /** Defaults to the width of the pane this divider sits in. */
  size?: () => number
  min: number
  max: () => number
  resize: (size: number) => void
  reset: () => void
}) {
  const direction = side === 'left' ? 1 : -1
  const node = useRef<HTMLDivElement>(null)
  const measure = () => size?.() ?? node.current!.parentElement!.getBoundingClientRect().width
  const stop = useRef<(() => void) | undefined>(undefined)
  const clamp = (value: number) => resize(Math.round(Math.max(min, Math.min(value, Math.max(min, max())))))
  function begin(e: React.PointerEvent) {
    if (e.button !== 0) return
    e.preventDefault()
    stop.current?.()
    const from = e.clientX,
      start = measure()
    document.documentElement.dataset.resizing = 'true'
    stop.current = followDrag(
      e,
      (x) => clamp(start + (x - from) * direction),
      () => delete document.documentElement.dataset.resizing,
    )
    ;(e.currentTarget as HTMLElement).focus({ preventScroll: true })
  }
  return (
    <div
      ref={node}
      role="separator"
      aria-label={label}
      aria-orientation="vertical"
      title="Drag to resize · Double-click to reset"
      tabIndex={0}
      style={style}
      className={`resize-bar ${side} ${className}`}
      onDoubleClick={reset}
      onPointerDown={begin}
      onKeyDown={(e) => {
        const step = { ArrowLeft: -24, ArrowRight: 24 }[e.key]
        if (step) clamp(measure() + step * direction)
        else if (e.key === 'Home') clamp(min)
        else if (e.key === 'End') clamp(max())
        else if (e.key === 'Enter') reset()
        else return
        e.preventDefault()
      }}
    />
  )
}
