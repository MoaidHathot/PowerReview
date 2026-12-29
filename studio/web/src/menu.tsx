import { useLayoutEffect, useRef, useState, type ReactNode, type RefObject } from 'react'
import { createPortal } from 'react-dom'

export type Spot = { x: number; y: number }
type PanelProps = {
  anchor: RefObject<HTMLElement | null> | Spot
  close: () => void
  children: ReactNode
  label: string
  className?: string
  align?: 'start' | 'end'
  role?: 'dialog' | 'menu'
}

/** An open dialog makes everything outside of it unreachable, so a panel for something in it has to be in it too. */
const openDialog = () => Array.from(document.querySelectorAll('dialog[open]')).at(-1)

/** A small panel next to the control that opened it. It stays inside the window,
 * closes on Escape or an outside click, and hands focus back. */
export function Panel({
  anchor,
  close,
  children,
  label,
  className = '',
  align = 'start',
  role = 'dialog',
}: PanelProps) {
  const ref = useRef<HTMLDivElement>(null)
  const [host] = useState(() => openDialog() ?? document.body)
  const latest = useRef(close)
  latest.current = close
  useLayoutEffect(() => {
    const node = ref.current!,
      owner = 'current' in anchor ? anchor.current : null,
      before = document.activeElement as HTMLElement | null
    node.showPopover()
    const place = () => {
      const from =
        'current' in anchor
          ? owner?.getBoundingClientRect()
          : ({ left: anchor.x, right: anchor.x, top: anchor.y, bottom: anchor.y } as DOMRect)
      if (!from) return
      const w = node.offsetWidth,
        h = node.offsetHeight,
        gap = 'current' in anchor ? 5 : 1
      const left = align === 'end' ? from.right - w : from.left
      const below = from.bottom + gap,
        above = from.top - h - gap
      node.style.left = `${Math.max(8, Math.min(left, window.innerWidth - w - 8))}px`
      node.style.top = `${Math.max(8, below + h > window.innerHeight - 8 && above > 8 ? above : Math.min(below, window.innerHeight - h - 8))}px`
    }
    place()
    const first = node.querySelector<HTMLElement>('[data-autofocus], [role=menuitem]:not(:disabled)')
    ;(first ?? node).focus({ preventScroll: true })
    const observer = new ResizeObserver(place)
    observer.observe(node)
    const outside = (e: PointerEvent) => {
      const target = e.target as Node
      // The owner toggles itself. Closing here as well would reopen the panel.
      if (!node.contains(target) && !owner?.contains(target)) latest.current()
    }
    const key = (e: KeyboardEvent) => {
      if (e.key !== 'Escape' || !(openDialog() ?? document.body).contains(node)) return
      e.preventDefault()
      e.stopPropagation()
      latest.current()
    }
    window.addEventListener('pointerdown', outside, true)
    window.addEventListener('keydown', key, true)
    window.addEventListener('resize', place)
    return () => {
      // A hidden tab keeps its page but not its open panels.
      if (node.matches(':popover-open')) node.hidePopover()
      latest.current()
      observer.disconnect()
      window.removeEventListener('pointerdown', outside, true)
      window.removeEventListener('keydown', key, true)
      window.removeEventListener('resize', place)
      if (node.contains(document.activeElement) || document.activeElement === document.body)
        (owner?.isConnected ? owner : before)?.focus?.({ preventScroll: true })
    }
  }, [])
  return createPortal(
    <div
      ref={ref}
      popover="manual"
      role={role}
      aria-label={label}
      tabIndex={-1}
      className={'panel ' + className}
      onClick={(e) => e.stopPropagation()}
      onContextMenu={(e) => e.preventDefault()}
    >
      {children}
    </div>,
    host,
  )
}

export type MenuItem = {
  label: string
  icon?: any
  hint?: string
  danger?: boolean
  disabled?: boolean
  run: () => void
}
export function Menu({
  items,
  close,
  ...panel
}: { items: (MenuItem | false | undefined | 'line')[] } & Omit<PanelProps, 'children' | 'role'>) {
  const list = items.filter(Boolean) as (MenuItem | 'line')[]
  return (
    <Panel {...panel} close={close} role="menu" className={'menu ' + (panel.className ?? '')}>
      <div
        onKeyDown={(e) => {
          if (!['ArrowDown', 'ArrowUp', 'Home', 'End', 'Tab'].includes(e.key)) return
          e.preventDefault()
          const rows = Array.from(
            e.currentTarget.querySelectorAll<HTMLElement>('[role=menuitem]:not(:disabled)'),
          )
          const at = rows.indexOf(document.activeElement as HTMLElement)
          const next =
            e.key === 'Home'
              ? 0
              : e.key === 'End'
                ? rows.length - 1
                : (at + (e.key === 'ArrowUp' || (e.key === 'Tab' && e.shiftKey) ? -1 : 1) + rows.length) %
                  rows.length
          rows[next]?.focus()
        }}
      >
        {list.map((item, i) =>
          item === 'line' ? (
            i > 0 && i < list.length - 1 && list[i - 1] !== 'line' && <hr key={i} />
          ) : (
            <button
              key={item.label}
              role="menuitem"
              className={item.danger ? 'danger' : ''}
              disabled={item.disabled}
              onClick={() => {
                close()
                item.run()
              }}
            >
              {item.icon ? <item.icon /> : <span className="no-icon" />}
              <span className="grow">{item.label}</span>
              {item.hint && <kbd>{item.hint}</kbd>}
            </button>
          ),
        )}
      </div>
    </Panel>
  )
}
