import { useEffect, useState } from 'react'
import { report } from './api'
import { copyText, sayCopied } from './clipboard'
import { ClipboardPaste, Copy, Scissors } from './icons'
import { Menu, type Spot } from './menu'

type Field = HTMLInputElement | HTMLTextAreaElement
const typed = (field: Field) => !['checkbox', 'radio', 'range', 'button', 'file'].includes(field.type)

/** The right mouse button where nothing else has a menu for it: in a field, on selected text, in code. */
export function TextMenu() {
  const [menu, show] = useState<{ at: Spot; field?: Field; code?: HTMLElement; text: string }>()
  useEffect(() => {
    const open = (e: MouseEvent) => {
      if (e.defaultPrevented || !(e.target instanceof Element)) return
      const near = e.target.closest<Field>('input, textarea'),
        field = near && typed(near) ? near : undefined,
        code =
          e.target.closest('.monaco-editor')?.querySelector<HTMLElement>('.native-edit-context, .inputarea') ??
          undefined
      const page = document.getSelection(),
        text =
          !field && !code && page && !page.isCollapsed && page.containsNode(e.target, true)
            ? page.toString()
            : ''
      if (!field && !code && !text.trim()) return
      e.preventDefault()
      show({ at: { x: e.clientX, y: e.clientY }, field, code, text })
    }
    window.addEventListener('contextmenu', open)
    return () => window.removeEventListener('contextmenu', open)
  }, [])
  if (!menu) return null
  const { field, code, text } = menu,
    chosen = !!field && field.selectionStart !== field.selectionEnd
  const run = (command: 'cut' | 'copy') => {
    ;(field ?? code)?.focus()
    if (document.execCommand(command)) sayCopied()
    else if (text) void copyText(text)
  }
  return (
    <Menu
      anchor={menu.at}
      close={() => show(undefined)}
      label="Text"
      items={[
        !!field &&
          !field.readOnly && {
            label: 'Cut',
            icon: Scissors,
            hint: 'Ctrl+X',
            disabled: !chosen,
            run: () => run('cut'),
          },
        { label: 'Copy', icon: Copy, hint: 'Ctrl+C', disabled: !!field && !chosen, run: () => run('copy') },
        !!field &&
          !field.readOnly && {
            label: 'Paste',
            icon: ClipboardPaste,
            hint: 'Ctrl+V',
            run: () =>
              void navigator.clipboard
                .readText()
                .then((words) => {
                  field.focus()
                  document.execCommand('insertText', false, words)
                })
                .catch(report),
          },
      ]}
    />
  )
}
