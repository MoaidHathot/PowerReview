/** Follow one drag across the whole window, so nothing it passes over can stop
 * it. `move` runs at most once per frame. Browsers fold the last movement into
 * the release, so letting go is a move too. A plain click never calls `move`.
 * Returns a way to end the drag early. */
export function followDrag(
  start: { clientX: number; clientY: number },
  move: (x: number, y: number) => void,
  done?: () => void,
) {
  let x = start.clientX,
    y = start.clientY,
    frame = 0,
    moved = false,
    over = false
  const track = (e: PointerEvent) => {
    moved ||= e.clientX !== x || e.clientY !== y
    x = e.clientX
    y = e.clientY
  }
  const apply = () => {
    frame = 0
    move(x, y)
  }
  const follow = (e: PointerEvent) => {
    // The button came up where this window couldn't see it.
    if (!(e.buttons & 1)) return finish()
    e.preventDefault()
    e.stopPropagation()
    track(e)
    if (moved) frame ||= requestAnimationFrame(apply)
  }
  const release = (e: PointerEvent) => {
    track(e)
    finish()
  }
  const finish = () => {
    if (over) return
    over = true
    window.removeEventListener('pointermove', follow, true)
    window.removeEventListener('pointerup', release, true)
    window.removeEventListener('pointercancel', finish)
    window.removeEventListener('blur', finish)
    cancelAnimationFrame(frame)
    if (moved) apply()
    done?.()
  }
  window.addEventListener('pointermove', follow, true)
  window.addEventListener('pointerup', release, true)
  window.addEventListener('pointercancel', finish)
  window.addEventListener('blur', finish)
  return finish
}
