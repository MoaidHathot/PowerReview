import { createContext } from 'react'
import type { WritingSettings } from './api'

/** What the writer decided once and expects everywhere: in new comments, replies, likes and status changes. */
export const Habits = createContext<{
  settings: WritingSettings
  change: (change: Partial<WritingSettings>) => void
}>({ settings: { approve_on_save: false }, change: () => {} })

/** Saves the walk to the Approve button. Submitting stays a step of its own. */
export function ApproveToo({ checked, change }: { checked: boolean; change: (on: boolean) => void }) {
  return (
    <label
      className="check approve-too"
      title="It's ready to submit as soon as you save it. Nothing leaves this computer before you click Submit review. Studio remembers your choice."
    >
      <input type="checkbox" checked={checked} onChange={(e) => change(e.target.checked)} />
      Approve right away
    </label>
  )
}
