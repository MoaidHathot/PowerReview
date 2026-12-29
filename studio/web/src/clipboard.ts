import { notify, report } from './api'

// Programs on Windows expect its line ends, and code in the page has none of them.
export const withLineEnds = (text: string) =>
  /^Win/.test(navigator.platform) ? text.replace(/\r?\n/g, '\r\n') : text
export const sayCopied = (what = 'Copied') => notify(what, false, undefined, 'copied')
/** `said` is empty where the button itself shows that it worked. */
export const copyText = (text: string, said = 'Copied') =>
  navigator.clipboard
    .writeText(withLineEnds(text))
    .then(() => said && sayCopied(said))
    .catch(report)

/** Whether something is selected where the cursor is. Then Ctrl+C is about that and nothing else. */
export function selecting() {
  const box = document.activeElement
  if (box instanceof HTMLTextAreaElement || box instanceof HTMLInputElement)
    return box.selectionStart !== box.selectionEnd
  const page = document.getSelection()
  return !!page && !page.isCollapsed
}
