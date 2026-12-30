import {
  createContext,
  useContext,
  useEffect,
  useId,
  useImperativeHandle,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  type KeyboardEvent,
  type ReactNode,
  type Ref,
  type RefObject,
} from 'react'
import {
  AtSign,
  BookPlus,
  Braces,
  Check,
  ChevronDown,
  ClipboardPaste,
  Copy,
  EyeOff,
  FileCode2,
  RotateCcw,
  Scissors,
  Search,
  Sparkles,
  SpellCheck,
  Square,
  Tag,
  TextQuote,
  TriangleAlert,
  X,
} from './icons'
import { api, notify, report, type WritingSettings } from './api'
import { AgentFace, type Agent } from './agents'
import { AiWorking } from './glyphs'
import { Mentions, type Person } from './mentions'
import { Menu, Panel, type Spot } from './menu'
import { Timer } from './questions'
import { complete, familiar, type Completion } from './vocabulary'
import { compareWords } from './words'

/** What the writer decided once and expects everywhere, and what the review has to offer while they write. */
export const Habits = createContext<{
  settings: WritingSettings
  change: (change: Partial<WritingSettings>) => void
  url: string
  /** Every file in the review. */
  files: string[]
  /** Back to a conversation of this review. */
  converse?: (topic: string) => void
}>({
  settings: { approve_on_save: false, spelling: false, completion: false, continuation: false },
  change: () => {},
  url: '',
  files: [],
})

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

type Typo = { start: number; length: number; repeated: boolean; suggestions: string[] }
/** Typos keep their places while somebody types elsewhere. The word being changed is looked at again. */
function shifted(typos: Typo[], before: string, after: string) {
  let same = 0,
    tail = 0
  const most = Math.min(before.length, after.length)
  while (same < most && before[same] === after[same]) same++
  while (tail < most - same && before[before.length - 1 - tail] === after[after.length - 1 - tail]) tail++
  return typos.flatMap((t) => {
    const end = t.start + t.length
    if (end < same || (end === same && !/[\p{L}\p{N}'’]/u.test(after[same] ?? ''))) return [t]
    if (t.start >= before.length - tail) return [{ ...t, start: t.start + after.length - before.length }]
    return []
  })
}

export type WritingHandle = {
  /** The selected part, or everything. `text` is what gets stored: people by their ID instead of their name. */
  chosen: () => { start: number; end: number; shown: string; text: string }
  shown: () => string
  /** Where some words are now, if they are still there. */
  find: (shown: string, start: number) => number | undefined
  /** Stored text as the box shows it. */
  read: (text: string) => string
  /** Replace a part, or everything. Ctrl+Z takes it back. */
  put: (text: string, start?: number, end?: number) => void
  /** Add something on lines of its own, where the cursor is. */
  insert: (text: string) => void
  undo: () => void
  focus: () => void
}
/** The text and what can be done with it, for whatever is shown below the box. */
export type WritingState = {
  text: string
  typos: number
  fix: () => void
  selected: boolean
  /** Ask the AI how the sentence goes on. */
  finish: () => void
}
type Offer = { kind: 'people' | 'words'; typed: string; start: number; end: number; asked: boolean }
const kinds = { name: Braces, file: FileCode2, label: Tag, snippet: TextQuote }

/** A text box for writing about code. It knows the people and the names in this review, finds typos without
 * sending anything anywhere, and leaves the text alone unless its writer picks something. */
export function WritingBox({
  value,
  change,
  label,
  placeholder,
  rows = 4,
  focus = false,
  keys,
  people = true,
  file,
  near,
  context,
  box,
  children,
}: {
  value: string
  change: (text: string) => void
  label: string
  placeholder?: string
  rows?: number
  focus?: boolean
  /** Keys the box has no use for itself. */
  keys?: (e: KeyboardEvent<HTMLTextAreaElement>) => void
  /** Offer people after an @, or agents. Choosing an agent is a decision and leaves no text. */
  people?: boolean | { list: Agent[]; pick: (role: string) => void }
  file?: string
  /** The code this is about. */
  near?: string
  /** What an AI has to know to finish a sentence here. Without it, none is asked. */
  context?: Record<string, unknown>
  box?: Ref<WritingHandle>
  /** What can be done with the text, shown below it. */
  children?: (state: WritingState) => ReactNode
}) {
  const desk = useContext(Habits),
    directory = useContext(Mentions),
    crew = typeof people === 'object' ? people : undefined
  const ref = useRef<HTMLTextAreaElement>(null),
    layer = useRef<HTMLDivElement>(null)
  const [offer, propose] = useState<Offer>(),
    [cursor, point] = useState(0),
    [moved, setMoved] = useState(false)
  const [searching, wait] = useState(false),
    [error, fail] = useState('')
  const [found, setFound] = useState<Typo[]>([]),
    [ignored, ignore] = useState<string[]>([]),
    [taught, setTaught] = useState(0),
    /** Where the word being typed ends. It isn't wrong before it is finished. */
    [typing, setTyping] = useState(-1),
    [selected, setSelected] = useState(false),
    [menu, show] = useState<{ at: Spot; typo?: Typo }>()
  /** The whole text as an AI would go on with it. Without `full` it is still thinking. */
  const [onward, goOn] = useState<{ full?: string }>(),
    asked = useRef(''),
    list = useId()
  const placing = useRef(false),
    undoing = useRef(false),
    /** The last change was one we typed for the writer. */
    placed = useRef(false),
    pause = useRef(0)

  // The box shows names. What is stored are the IDs Azure needs.
  const tags = useRef(new Map<string, string>())
  function tagOf(id: string) {
    const person = directory?.people.get(id.toLowerCase())
    if (!person) return `@<${id}>`
    for (const [name, key] of tags.current) if (key.toLowerCase() === id.toLowerCase()) return name
    const name = person.name.replace(/[\[\]\r\n]/g, ' ')
    let tag = `@[${name}]`
    if (tags.current.has(tag)) tag = `@[${name} · ${id.slice(0, 8)}]`
    tags.current.set(tag, id)
    return tag
  }
  const reading = (text: string) => text.replace(/@<([\da-f-]{36})>/gi, (_, id) => tagOf(id))
  const storing = (text: string) =>
    text.replace(/@\[[^\]\n]+\]/g, (tag) => (tags.current.has(tag) ? `@<${tags.current.get(tag)}>` : tag))
  const visible = reading(value)

  function consider(text: string, at: number, asked = false) {
    point(0)
    setMoved(false)
    fail('')
    const before = text.slice(0, at),
      who = (crew || (people && directory)) && /(?:^|\s)@([^@\[\]<>\n]{0,80})$/.exec(before)
    if (who) return propose({ kind: 'people', typed: who[1], start: at - 1 - who[1].length, end: at, asked })
    const typed = /[\p{L}\p{N}_$]*$/u.exec(before)![0]
    // Whoever types inside a word isn't finishing it.
    const useful = asked || (desk.settings.completion && !!typed && !/^[\p{L}\p{N}_$]/u.test(text.slice(at)))
    propose(useful ? { kind: 'words', typed, start: at - typed.length, end: at, asked } : undefined)
  }
  function input(text: string, at: number, undone = false) {
    // Taking back what we typed selects what stood there before. The next key would replace it.
    if (undone && placed.current) {
      const node = ref.current!
      // The browser selects it after this event. Our own button knows when that is, and waits for nothing.
      if (!undoing.current)
        requestAnimationFrame(() => node.setSelectionRange(node.selectionEnd, node.selectionEnd))
    }
    placed.current = placing.current
    setSelected(false)
    setFound((old) => shifted(old, visible, text))
    setTyping(at)
    window.clearTimeout(pause.current)
    pause.current = window.setTimeout(() => setTyping(-1), 1200)
    // Typing the very words that were suggested keeps the rest of them.
    if (!onward?.full?.startsWith(text)) hush()
    change(storing(text))
    if (placing.current) propose(undefined)
    else consider(text, at)
  }
  // Written the way a person would type it, so Ctrl+Z takes it back. Setting the value would forget everything before.
  function put(text: string, start = 0, end = ref.current!.value.length) {
    const node = ref.current!
    if (start === end && !text) return
    placing.current = true
    node.focus({ preventScroll: true })
    node.setSelectionRange(start, end)
    if (!document.execCommand(text ? 'insertText' : 'delete', false, text)) {
      node.setRangeText(text, start, end, 'end')
      node.dispatchEvent(new Event('input', { bubbles: true }))
    }
    placing.current = false
  }
  useImperativeHandle(box, () => ({
    chosen() {
      const { selectionStart: a, selectionEnd: b, value } = ref.current!
      const [start, end] = a === b ? [0, value.length] : [a, b],
        shown = value.slice(start, end)
      return { start, end, shown, text: storing(shown) }
    },
    shown: () => ref.current!.value,
    find(shown, start) {
      const now = ref.current!.value
      if (now.slice(start, start + shown.length) === shown) return start
      const at = now.indexOf(shown)
      return at >= 0 && now.indexOf(shown, at + 1) < 0 ? at : undefined
    },
    read: reading,
    put: (text, start, end) => put(reading(text), start, end),
    insert(text) {
      const { value, selectionEnd: at } = ref.current!
      put(
        (at && value[at - 1] !== '\n' ? '\n' : '') + text + (value[at] && value[at] !== '\n' ? '\n' : ''),
        at,
        at,
      )
    },
    undo() {
      const node = ref.current!
      node.focus()
      undoing.current = true
      document.execCommand('undo')
      undoing.current = false
      node.setSelectionRange(node.selectionEnd, node.selectionEnd)
    },
    focus: () => ref.current!.focus(),
  }))

  const before = visible.slice(0, offer?.start ?? 0),
    fenced = (before.match(/^(?:```|~~~)/gm) ?? []).length % 2 === 1,
    ticked = !fenced && (before.slice(before.lastIndexOf('\n') + 1).match(/`/g) ?? []).length % 2 === 1
  const words = useMemo(
    () =>
      offer?.kind === 'words'
        ? complete({
            url: desk.url,
            typed: offer.typed,
            file,
            files: desk.files,
            near,
            snippets: desk.settings.snippets ?? {},
            code: fenced || ticked,
            first: !before.slice(before.lastIndexOf('\n') + 1).trim(),
            asked: offer.asked,
          })
        : [],
    [offer, desk, file, near],
  )
  const persons: Person[] =
    offer?.kind === 'people'
      ? (crew
          ? crew.list.map((a) => ({ id: a.role, name: a.name, unique_name: a.good }))
          : Array.from(directory?.people.values() ?? [])
        )
          .filter((p) =>
            `${p.name} ${p.unique_name || ''}`.toLowerCase().includes(offer.typed.trim().toLowerCase()),
          )
          .slice(0, crew ? 12 : 8)
      : []
  const count = offer?.kind === 'people' ? persons.length : words.length,
    open = !!offer && ((offer.kind === 'people' && !crew) || count > 0)
  function pick(index: number) {
    if (!offer) return
    if (offer.kind === 'people') {
      put(crew ? '' : tagOf(persons[index].id) + ' ', offer.start, offer.end)
      return crew?.pick(persons[index].id)
    }
    const { kind, text } = words[index],
      rest = visible.slice(offer.end)
    // A name from the code looks like code, wherever it is written.
    put(
      kind === 'label' || kind === 'snippet' || fenced
        ? text
        : ticked
          ? text + (/^[^\n`]*`/.test(rest) ? '' : '`')
          : `\`${text}\``,
      offer.start,
      offer.end,
    )
  }
  function hush() {
    if (asked.current) void api('reword_stop', { id: asked.current }).catch(() => {})
    asked.current = ''
    goOn(undefined)
  }
  /** Ask how the sentence goes on. The answer is grey text at the cursor, and Tab takes it. */
  async function finish(quiet = false) {
    const node = ref.current!,
      from = node.value
    if (!context || !from.trim()) return
    hush()
    if (!quiet) {
      propose(undefined)
      node.focus()
      node.setSelectionRange(from.length, from.length)
      goOn({})
    }
    const id = (asked.current = crypto.randomUUID())
    try {
      const more = await api<string>('continue', { url: desk.url, id, text: storing(from), context })
      if (asked.current !== id) return
      asked.current = ''
      goOn(more ? { full: from + more } : undefined)
      if (!more && !quiet) notify('Nothing comes to mind. Write a few more words and ask again.')
    } catch (e) {
      if (asked.current !== id) return
      asked.current = ''
      goOn(undefined)
      if (!quiet) report(e)
    }
  }
  const ghost = onward?.full?.startsWith(visible) && !open ? onward.full.slice(visible.length) : ''
  // Only somebody who stopped in the middle of a sentence may want to hear how it goes on.
  useEffect(() => {
    if (
      !context ||
      !desk.settings.continuation ||
      visible.trim().length < 12 ||
      /[.?!:`~]\s*$|\n\s*$/.test(visible)
    )
      return
    const timer = window.setTimeout(() => {
      const node = ref.current
      if (
        node &&
        document.activeElement === node &&
        node.selectionStart === node.value.length &&
        !asked.current &&
        !onward
      )
        void finish(true)
    }, 900)
    return () => window.clearTimeout(timer)
  }, [visible, desk.settings.continuation])
  async function search() {
    if (!directory || offer?.kind !== 'people') return
    wait(true)
    fail('')
    try {
      const results = await api<Person[]>('people', { url: directory.url, query: offer.typed.trim() })
      directory.remember(results)
      if (!results.length) fail('No directory matches.')
    } catch (e: any) {
      fail(e.message)
    } finally {
      wait(false)
      ref.current?.focus()
    }
  }

  const spelling = desk.settings.spelling
  useEffect(() => {
    if (!spelling || !visible.trim()) return setFound([])
    let live = true
    const timer = window.setTimeout(
      () =>
        api<Typo[]>('spelling', { text: visible }).then(
          (typos) => live && setFound(typos),
          () => {},
        ),
      280,
    )
    return () => {
      live = false
      window.clearTimeout(timer)
    }
  }, [visible, spelling, taught])
  useEffect(() => () => window.clearTimeout(pause.current), [])
  // Not with onSelect: a closing menu gives the focus back while React isn't listening, and it would miss what comes after.
  useEffect(() => {
    const look = () => {
      const node = ref.current
      if (node && document.activeElement === node) setSelected(node.selectionStart !== node.selectionEnd)
    }
    document.addEventListener('selectionchange', look)
    return () => document.removeEventListener('selectionchange', look)
  }, [])
  const names = useMemo(
    () =>
      new Set([...(directory?.people.values() ?? [])].flatMap((p) => p.name.toLowerCase().split(/[^\p{L}]+/u))),
    [directory],
  )
  const typos = found.filter((t) => {
    const text = visible.slice(t.start, t.start + t.length)
    if (t.start + t.length === typing) return false
    return t.repeated || !(ignored.includes(text) || familiar(desk.url, text) || names.has(text.toLowerCase()))
  })
  const mended = typos.filter((t) => t.repeated || t.suggestions.length)
  /** A repeated word goes together with the space before it. */
  const cure = (t: Typo, by = t.suggestions[0] ?? ''): [number, number, string] =>
    t.repeated
      ? [visible.slice(0, t.start).trimEnd().length, t.start + t.length, '']
      : [t.start, t.start + t.length, by]
  function fix() {
    let text = visible,
      at = ref.current!.selectionStart
    for (const t of [...mended].reverse()) {
      const [start, end, by] = cure(t)
      text = text.slice(0, start) + by + text.slice(end)
      if (end <= at) at += by.length - (end - start)
    }
    put(text)
    ref.current!.setSelectionRange(at, at)
  }

  /** Where a letter is on screen. The layer below holds the same text in the same places, and can be asked. */
  function rectAt(offset: number) {
    const walker = document.createTreeWalker(layer.current!, NodeFilter.SHOW_TEXT)
    for (
      let node = walker.nextNode() as Text | null, left = offset;
      node;
      node = walker.nextNode() as Text | null
    ) {
      if (left < node.length) {
        const range = document.createRange()
        range.setStart(node, left)
        range.setEnd(node, left + 1)
        return range.getBoundingClientRect()
      }
      left -= node.length
    }
  }
  const fit = () => {
    const node = ref.current,
      under = layer.current
    if (!node || !under) return
    under.style.width = `${node.clientWidth}px`
    // The box grows with its text. What isn't typed yet needs room as well.
    node.style.minHeight = ''
    if (ghost && under.scrollHeight > node.clientHeight) node.style.minHeight = `${under.scrollHeight + 2}px`
    under.style.height = `${node.clientHeight}px`
    under.scrollTop = node.scrollTop
  }
  useLayoutEffect(fit)
  useLayoutEffect(() => {
    const observer = new ResizeObserver(fit)
    observer.observe(ref.current!)
    return () => observer.disconnect()
  }, [])
  // Without typos or a list at the cursor there is nothing to mark or to measure, so the words are there only once.
  const under: ReactNode[] = []
  let done = 0
  for (const t of typos) {
    if (t.start < done) continue
    under.push(
      visible.slice(done, t.start),
      <u key={t.start} data-twice={t.repeated || undefined}>
        {visible.slice(t.start, t.start + t.length)}
      </u>,
    )
    done = t.start + t.length
  }
  if (typos.length || offer || onward) under.push(visible.slice(done))
  if (ghost)
    under.push(
      <i key="ghost" className="ghost">
        {ghost}
        <kbd>Tab</kbd>
      </i>,
    )
  else if (onward && !onward.full)
    under.push(
      <i key="ghost" className="ghost thinking">
        <b />
        <b />
        <b />
      </i>,
    )
  if (under.length) under.push('\u200b')

  /** Ctrl+. looks at the word under the cursor, or at the next one that needs it. */
  function nextTypo() {
    const at = ref.current!.selectionStart
    const typo =
      typos.find((t) => t.start <= at && at <= t.start + t.length) ??
      typos.find((t) => t.start > at) ??
      typos[0]
    if (!typo) return
    ref.current!.setSelectionRange(typo.start + typo.length, typo.start + typo.length)
    const rect = rectAt(typo.start)
    if (rect) show({ at: { x: rect.left, y: rect.bottom + 3 }, typo })
  }
  function press(e: KeyboardEvent<HTMLTextAreaElement>) {
    if (e.nativeEvent.isComposing) return
    const command = e.ctrlKey || e.metaKey
    if (open) {
      if (e.key === 'Escape') {
        e.preventDefault()
        return propose(undefined)
      }
      if (count && !command && !e.altKey) {
        if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
          e.preventDefault()
          setMoved(true)
          return point((cursor + (e.key === 'ArrowDown' ? 1 : -1) + count) % count)
        }
        // Enter ends a line, unless somebody clearly means the list.
        if (
          (e.key === 'Tab' && !e.shiftKey) ||
          (e.key === 'Enter' && (offer.kind === 'people' || offer.asked || moved))
        ) {
          e.preventDefault()
          return pick(Math.min(cursor, count - 1))
        }
      }
    }
    if (onward && e.key === 'Escape') {
      e.preventDefault()
      return hush()
    }
    if (ghost && e.key === 'Tab' && !e.shiftKey && !command && !e.altKey) {
      e.preventDefault()
      return put(ghost, visible.length, visible.length)
    }
    if (command && e.shiftKey && e.code === 'Space') {
      e.preventDefault()
      return void finish()
    }
    if (command && e.code === 'Space') {
      e.preventDefault()
      return consider(e.currentTarget.value, e.currentTarget.selectionStart, true)
    }
    if (command && e.key === '.') {
      e.preventDefault()
      return nextTypo()
    }
    if (/^(Arrow|Home$|End$|Page)/.test(e.key)) {
      propose(undefined)
      hush()
    }
    keys?.(e)
  }
  function repair(typo: Typo, by?: string) {
    const [start, end, text] = cure(typo, by)
    put(text, start, end)
  }
  function native(command: 'cut' | 'copy') {
    ref.current!.focus()
    document.execCommand(command)
  }
  const wrong = menu?.typo && visible.slice(menu.typo.start, menu.typo.start + menu.typo.length)
  return (
    <>
      <div className="writing">
        <div className="under" ref={layer} aria-hidden="true">
          {under}
        </div>
        <textarea
          ref={ref}
          autoFocus={focus}
          rows={rows}
          spellCheck={false}
          aria-label={label}
          aria-autocomplete="list"
          aria-controls={open ? list : undefined}
          aria-activedescendant={open && count ? `${list}${cursor}` : undefined}
          placeholder={placeholder}
          value={visible}
          onChange={(e) =>
            input(
              e.target.value,
              e.target.selectionStart,
              (e.nativeEvent as InputEvent).inputType === 'historyUndo',
            )
          }
          onKeyDown={press}
          onClick={() => {
            propose(undefined)
            hush()
          }}
          onBlur={() => propose(undefined)}
          onScroll={fit}
          onContextMenu={(e) => {
            e.preventDefault()
            const { selectionStart: a, selectionEnd: b } = e.currentTarget
            show({
              at: { x: e.clientX, y: e.clientY },
              typo: typos.find((t) => t.start <= a && b <= t.start + t.length),
            })
          }}
        />
        {open && (
          <Offers
            id={list}
            place={() => rectAt(offer.start)}
            label={offer.kind !== 'people' ? 'Suggestions' : crew ? 'Ask an agent' : 'Mention someone'}
          >
            {persons.map((p, i) => (
              <button
                key={p.id}
                id={`${list}${i}`}
                role="option"
                aria-selected={cursor === i}
                onClick={() => pick(i)}
              >
                {crew ? <AgentFace role={p.id} name={p.name} size={18} /> : <AtSign />}
                <b className="crop">{p.name}</b>
                <small className="crop">{p.unique_name || p.id.slice(0, 8)}</small>
              </button>
            ))}
            {words.map((c, i) => (
              <Offered key={c.label} id={`${list}${i}`} item={c} on={cursor === i} pick={() => pick(i)} />
            ))}
            {offer.kind === 'people' && !crew && (
              <button
                className="text-btn"
                disabled={offer.typed.trim().length < 2 || searching}
                onClick={search}
              >
                <Search />
                {searching ? 'Searching…' : 'Search organization'}
              </button>
            )}
            {error && <small className="red">{error}</small>}
          </Offers>
        )}
      </div>
      <span className="unseen" role="status">
        {ghost && `${ghost.trim()} · Tab takes it`}
      </span>
      {children?.({ text: visible, typos: typos.length, fix, selected, finish: () => void finish() })}
      {menu && (
        <Menu
          anchor={menu.at}
          close={() => show(undefined)}
          label={wrong ? `“${wrong}”` : 'Text'}
          className="writing-menu"
          items={[
            ...(menu.typo?.repeated
              ? [{ label: 'Remove the repeated word', icon: SpellCheck, run: () => repair(menu.typo!) }]
              : (menu.typo?.suggestions.slice(0, 5) ?? []).map((by, i) => ({
                  label: by,
                  icon: i ? undefined : SpellCheck,
                  run: () => repair(menu.typo!, by),
                }))),
            menu.typo &&
              !menu.typo.repeated &&
              !menu.typo.suggestions.length && { label: 'No suggestions', disabled: true, run: () => {} },
            'line',
            menu.typo &&
              !menu.typo.repeated && {
                label: `Add “${wrong}” to your dictionary`,
                icon: BookPlus,
                run: () =>
                  void api('words', { add: [wrong] })
                    .then(() => setTaught((n) => n + 1))
                    .catch(report),
              },
            menu.typo &&
              !menu.typo.repeated && {
                label: 'Ignore it here',
                icon: EyeOff,
                run: () => ignore((old) => [...old, wrong!]),
              },
            'line',
            { label: 'Cut', icon: Scissors, hint: 'Ctrl+X', disabled: !selected, run: () => native('cut') },
            { label: 'Copy', icon: Copy, hint: 'Ctrl+C', disabled: !selected, run: () => native('copy') },
            {
              label: 'Paste',
              icon: ClipboardPaste,
              hint: 'Ctrl+V',
              run: () => {
                const { selectionStart, selectionEnd } = ref.current!
                void navigator.clipboard
                  .readText()
                  .then((text) => put(text.replace(/\r\n?/g, '\n'), selectionStart, selectionEnd))
                  .catch(report)
              },
            },
          ]}
        />
      )}
    </>
  )
}

function Offered({ id, item, on, pick }: { id: string; item: Completion; on: boolean; pick: () => void }) {
  const Icon = kinds[item.kind]
  return (
    <button id={id} role="option" aria-selected={on} onClick={pick} data-kind={item.kind}>
      <Icon />
      <b className="crop">{item.label}</b>
      <small className="crop">{item.detail}</small>
    </button>
  )
}
/** A list at the cursor. Typing goes on in the box, so it never takes the focus. */
function Offers({
  id,
  place,
  label,
  children,
}: {
  id: string
  place: () => DOMRect | undefined
  label: string
  children: ReactNode
}) {
  const ref = useRef<HTMLDivElement>(null)
  useLayoutEffect(() => {
    const node = ref.current!
    node.showPopover()
    return () => {
      if (node.matches(':popover-open')) node.hidePopover()
    }
  }, [])
  useLayoutEffect(() => {
    const node = ref.current!,
      at = place()
    if (!at) return
    const w = node.offsetWidth,
      h = node.offsetHeight,
      below = at.bottom + 4
    node.style.left = `${Math.max(8, Math.min(at.left - 9, window.innerWidth - w - 8))}px`
    node.style.top = `${below + h > window.innerHeight - 8 && at.top - h - 4 > 8 ? at.top - h - 4 : below}px`
    node.querySelector('[aria-selected=true]')?.scrollIntoView({ block: 'nearest' })
  })
  return (
    <div
      ref={ref}
      id={id}
      popover="manual"
      role="listbox"
      aria-label={label}
      className="panel offers"
      onMouseDown={(e) => e.preventDefault()}
    >
      {children}
    </div>
  )
}

const styles: [string, string, string][] = [
  ['voice', 'Keep my voice', 'Fixes typos and untangles sentences. It still sounds like you.'],
  ['fix', 'Only fix mistakes', 'Spelling, grammar and punctuation. No other word changes.'],
  ['clearer', 'Clearer', 'Easy to understand at first reading.'],
  ['shorter', 'Shorter', 'The same in fewer words.'],
  ['kinder', 'More diplomatic', 'About the code, not the person. The point stays.'],
  ['direct', 'More direct', 'Without detours.'],
]
type Reworded = { text: string; notes: string[]; model: string; effort?: string; seconds: number }
type Job = {
  id: string
  style: string
  instruction?: string
  start: number
  shown: string
  since: string
  result?: Reworded
  error?: string
}
/** The wording is a suggestion beside the text. It never replaces anything by itself, however long it takes. */
export function Reword({
  box,
  text,
  typos,
  fix,
  selected,
  finish,
  context,
}: WritingState & {
  box: RefObject<WritingHandle | null>
  /** What the text is about, so the model understands it. */
  context?: Record<string, unknown>
}) {
  const { url } = useContext(Habits),
    empty = !text.trim()
  const owner = useRef<HTMLButtonElement>(null)
  const [choosing, choose] = useState(false),
    [job, set] = useState<Job>(),
    [wish, setWish] = useState(''),
    [plain, setPlain] = useState(false),
    /** The text right after a wording was used. Later, Undo would take back something else. */
    [used, setUsed] = useState<string>()
  function run(style: string, instruction?: string) {
    const part = box.current!.chosen()
    if (!part.text.trim()) return
    const next: Job = {
      id: crypto.randomUUID(),
      style,
      instruction,
      start: part.start,
      shown: part.shown,
      since: new Date().toISOString(),
    }
    set(next)
    setUsed(undefined)
    choose(false)
    const settle = (end: Partial<Job>) => set((now) => (now?.id === next.id ? { ...now, ...end } : now))
    api<Reworded>('reword', { url, id: next.id, text: part.text, style, instruction, context }).then(
      (result) => settle({ result }),
      (e) => settle({ error: e.message }),
    )
  }
  const stop = () => {
    if (job) void api('reword_stop', { id: job.id }).catch(() => {})
    set(undefined)
  }
  const name = (style: string) => styles.find(([key]) => key === style)?.[1] ?? 'As you asked'
  const { result } = job ?? {}
  const pieces = useMemo(
    () => (job && result && box.current ? compareWords(job.shown, box.current.read(result.text)) : []),
    [result],
  )
  const at = job && result && box.current?.find(job.shown, job.start),
    same = !!result && !pieces.some((p) => p.sign)
  return (
    <>
      <div className="writing-tools">
        <span className="split-btn">
          <button
            className="small purple"
            disabled={empty || (!!job && !result && !job.error)}
            title="An AI rewords this and keeps what you mean and how you say it. You decide whether to use it."
            onClick={() => run('voice')}
          >
            <Sparkles />
            {selected ? 'Paraphrase selection' : 'Paraphrase'}
          </button>
          <button
            ref={owner}
            className="small purple"
            aria-label="Ways to paraphrase"
            aria-expanded={choosing}
            disabled={empty}
            onClick={() => choose(!choosing)}
          >
            <ChevronDown />
          </button>
        </span>
        {choosing && (
          <Panel anchor={owner} close={() => choose(false)} label="Ways to paraphrase" className="ways">
            {styles.map(([key, title, hint]) => (
              <button key={key} onClick={() => run(key)}>
                <b>{title}</b>
                <small>{hint}</small>
              </button>
            ))}
            <form
              onSubmit={(e) => {
                e.preventDefault()
                if (wish.trim()) run('custom', wish.trim())
              }}
            >
              <input
                aria-label="How it should read"
                placeholder="Or say how it should read…"
                value={wish}
                onChange={(e) => setWish(e.target.value)}
              />
              <button className="outline" disabled={!wish.trim()}>
                Go
              </button>
            </form>
            <hr />
            <button
              onClick={() => {
                choose(false)
                finish()
              }}
            >
              <b>
                Finish my sentence <kbd>Ctrl+Shift+Space</kbd>
              </b>
              <small>In grey, at the end of your text. Tab takes it.</small>
            </button>
          </Panel>
        )}
        {used === text && (
          <button
            className="text-btn"
            title="Ctrl+Z does the same"
            onClick={() => {
              box.current!.undo()
              setUsed(undefined)
            }}
          >
            Undo
          </button>
        )}
        <span className="grow" />
        {typos > 0 && (
          <span className="typos">
            {typos} {typos === 1 ? 'typo' : 'typos'}
            <button
              className="text-btn"
              title="Take the best guess for each. Ctrl+. goes through them one by one"
              onClick={fix}
            >
              Fix {typos === 1 ? 'it' : 'all'}
            </button>
          </span>
        )}
      </div>
      {job && (
        <div className="reworded" role="group" aria-label="Paraphrase">
          <div className="byline">
            {result || job.error ? <Sparkles size={15} /> : <AiWorking size={15} />}
            <b>{name(job.style)}</b>
            {!result && !job.error && <Timer since={job.since} />}
            {result && (
              <small title={result.effort ? `${result.model} · ${result.effort}` : result.model}>
                {Math.max(1, Math.round(result.seconds))} s
              </small>
            )}
            <span className="grow" />
            {result && !same && (
              <button className="text-btn" onClick={() => setPlain(!plain)}>
                {plain ? 'Show changes' : 'Hide changes'}
              </button>
            )}
            {!result && !job.error ? (
              <button className="small" onClick={stop}>
                <Square />
                Stop
              </button>
            ) : (
              <button className="icon" title="Keep my text" onClick={() => set(undefined)}>
                <X />
              </button>
            )}
          </div>
          {job.error && <p className="red">{job.error}</p>}
          {result && (
            <>
              <p className="wording">
                {pieces
                  .filter((p) => !plain || p.sign !== '-')
                  .map((p, i) =>
                    p.sign === '-' ? (
                      <del key={i}>{p.text}</del>
                    ) : p.sign && !plain ? (
                      <ins key={i}>{p.text}</ins>
                    ) : (
                      p.text
                    ),
                  )}
              </p>
              {same && <small>It reads fine as it is.</small>}
              {result.notes.map((note) => (
                <small className="wait" key={note}>
                  <TriangleAlert />
                  {note}
                </small>
              ))}
              {at === undefined && !same && (
                <small className="wait">
                  <TriangleAlert />
                  You changed your text since. Using this replaces all of it.
                </small>
              )}
            </>
          )}
          {(result || job.error) && (
            <div className="footer">
              <button onClick={() => run(job.style, job.instruction)}>
                <RotateCcw />
                Try again
              </button>
              {result && !same && (
                <button
                  className="primary"
                  onClick={() => {
                    if (at === undefined) box.current!.put(result.text)
                    else box.current!.put(result.text, at, at + job.shown.length)
                    set(undefined)
                    setUsed(box.current!.shown())
                  }}
                >
                  <Check />
                  Use it
                </button>
              )}
            </div>
          )}
        </div>
      )}
    </>
  )
}
