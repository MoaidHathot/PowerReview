import { useEffect, useRef, useState, useSyncExternalStore, type RefObject } from 'react'
import {
  ago,
  api,
  nameOf,
  notify,
  subjectKey,
  useLoad,
  withdraw,
  type Anchor,
  type Comment,
  type Diff,
} from './api'
import { lines, located, relocate } from './annotations'
import { firstName } from './changes'
import type { Message } from './conversation'
import { AiWorking } from './glyphs'
import {
  Check,
  FileCode2,
  FileText,
  Flag,
  GitPullRequest,
  Pencil,
  PenLine,
  Reply,
  RotateCcw,
  Sparkles,
  Square,
  TextQuote,
  TriangleAlert,
  X,
} from './icons'
import { Markdown } from './markdown'
import { Panel } from './menu'
import { Timer } from './questions'
import { Modal } from './ui'
import { WritingBox, type WritingHandle } from './writing'

/** Where a text from a conversation goes. */
export type Target = {
  key: string
  kind: 'reply' | 'rewrite' | 'lines' | 'file' | 'review'
  label: string
  /** Why it is offered. */
  hint?: string
  file?: string
  anchor?: Anchor
  /** The version its lines belong to. */
  commit?: string
  /** The discussion it answers, or the draft it replaces. */
  comment?: Comment
  /** The message a reply is for, if that isn't the last one. */
  parent?: number
}
/** How somebody likes their comments. It is remembered from one to the next. What a comment becomes depends on what was
 * said, so that isn't. */
export type Manner = { voice: string; evidence: boolean }
export const usual: Manner = { voice: 'me', evidence: true }
export type Wish = Manner & {
  to: Target
  approach: string
  /** The answer it is written from. */
  message: string
  /** The part of it somebody marked. */
  point?: string
  instruction?: string
}
type Composed = { text: string; notes: string[] }
/** A text on its way from a conversation into a comment. */
export type Pen = {
  id: string
  url: string
  topic: string
  /** What the conversation is called, for the way back from the comment. */
  name: string
  wish: Wish
  /** The version it was written for. */
  commit: string
  since: string
  /** What the agents know of it isn't open to everybody. */
  restricted?: boolean
  result?: Composed & { to: Target }
  error?: string
  /** It came while its author was writing something else, so it waits to be asked for. */
  held?: boolean
  wanted?: boolean
  /** Bring its review to the front. */
  front: () => void
}

// A text can arrive when its conversation is closed, or when another review is in front. It waits here for its place.
const pens = new Map<string, Pen[]>(),
  readers = new Set<() => void>(),
  none: Pen[] = []
const subscribe = (read: () => void) => {
  readers.add(read)
  return () => void readers.delete(read)
}
const of = (url: string) => pens.get(subjectKey(url)) ?? none
function change(url: string, next: (list: Pen[]) => Pen[]) {
  pens.set(subjectKey(url), next(of(url)))
  readers.forEach((read) => read())
}
const update = (pen: Pen, what: Partial<Pen>) =>
  change(pen.url, (list) => list.map((p) => (p.id === pen.id ? { ...p, ...what } : p)))
const waiting = (pen: Pen) => of(pen.url).find((p) => p.id === pen.id)
const about = (pen: Pen) => `pen:${pen.id}`
export const usePens = (url: string) => useSyncExternalStore(subscribe, () => of(url))

export function dropPen(pen: Pen) {
  withdraw(about(pen))
  change(pen.url, (list) => list.filter((p) => p.id !== pen.id))
}
export function stopPen(pen: Pen) {
  void api('reword_stop', { id: pen.id }).catch(() => {})
  dropPen(pen)
}
export const holdPen = (pen: Pen) => update(pen, { held: true })
export function showPen(pen: Pen) {
  update(pen, { held: false, wanted: true })
  pen.front()
}

/** Why a text isn't where its author wanted it. */
const lost = (to: Target, now: string) =>
  to.commit && to.commit !== now
    ? 'The lines you talked about are different now, so this is a comment on the file.'
    : `${to.label} doesn’t exist, so this is a comment on the file.`
const around = 15
/** The lines a comment will be on, as they are in the version it is for, with the code around them. */
async function placeOf(url: string, to: Target, now: string) {
  const anchor = to.anchor
  if (!to.file) return { to }
  if (!anchor?.start) return { to, place: { file: to.file } }
  const diff = await api<Diff>('diff', { url, file: to.file })
  const text = ((anchor.side === 'left' ? diff.left : diff.right).text ?? '').replace(/\r\n?/g, '\n')
  const all = text.split('\n'),
    at = !to.commit || to.commit === now ? anchor : relocate(text, anchor)
  // Nobody knows where they went, or an agent named a line that isn't there. The file is still right.
  if (!at || at.start > all.length)
    return { to: { ...to, kind: 'file' as const, anchor: undefined }, place: { file: to.file, newer: !at } }
  const end = Math.min(all.length, at.end || at.start),
    part = (from: number, until: number) => all.slice(Math.max(0, from), Math.max(0, until)).join('\n'),
    // Whole lines, also when only a part of them is selected: that is what a suggestion replaces.
    code = part(at.start - 1, end)
  return {
    // With their text, the lines can be found again in the next version.
    to: { ...to, commit: now, anchor: { ...at, end, text: at.text || code } },
    place: {
      file: to.file,
      start: at.start,
      end,
      code,
      before: part(at.start - 1 - around, at.start - 1),
      after: part(end, end + around),
      newer: at !== anchor,
    },
  }
}

/** Have it written. It goes on when somebody closes the conversation, and finds its place when it is ready. */
export async function beginPen(
  { url, topic, name, wish, commit, restricted, front }: Omit<Pen, 'id' | 'since'>,
  view: { document: boolean; remote: boolean },
) {
  const pen: Pen = {
    id: crypto.randomUUID(),
    since: new Date().toISOString(),
    url,
    topic,
    name,
    wish,
    commit,
    restricted,
    front,
  }
  change(url, (list) => [...list.filter((p) => !(p.error && p.topic === pen.topic)), pen])
  try {
    const { to, place } = await placeOf(url, wish.to, pen.commit)
    if (!waiting(pen)) return
    const { text, notes } = await api<Composed>('compose', {
      url,
      topic: pen.topic,
      id: pen.id,
      message: wish.message,
      point: wish.point,
      kind: view.document ? 'note' : to.kind === 'reply' || to.kind === 'rewrite' ? to.kind : 'comment',
      approach: wish.approach,
      voice: wish.voice,
      evidence: wish.evidence,
      instruction: wish.instruction,
      place,
      // A draft with a new wording keeps its suggestion.
      suggest:
        view.remote &&
        (to.kind === 'lines' || to.kind === 'rewrite') &&
        !!to.anchor &&
        to.anchor.side !== 'left',
      current: to.kind === 'rewrite' ? to.comment!.raw.body : undefined,
      thread: to.kind === 'reply' ? to.comment!.raw.id : undefined,
      focus: to.parent,
    })
    if (!waiting(pen)) return
    if (to.kind !== wish.to.kind) notes.unshift(lost(wish.to, pen.commit))
    if (restricted && !view.document)
      notes.push('This finding rests on private evidence. Check that you can share what it says.')
    update(pen, { result: { text, notes, to } })
    // The review takes it right away, unless something else is in front or somebody is writing there.
    window.setTimeout(() => {
      if (waiting(pen))
        notify(
          `Your comment is ready · ${pen.name}`,
          false,
          { label: 'Show it', run: () => showPen(pen) },
          about(pen),
        )
    }, 350)
  } catch (e: any) {
    if (!waiting(pen)) return
    update(pen, { error: e.message })
    notify(`No comment · ${e.message}`, true, undefined, about(pen))
  }
}

/** The review moved on while it was written. Its lines are looked for once more before it opens. */
export async function followPen(pen: Pen, now: string) {
  const { to, notes, text } = pen.result!
  const next = await placeOf(pen.url, to, now).catch(() => ({
    to: { ...to, kind: 'file' as const, anchor: undefined },
  }))
  update(pen, {
    commit: now,
    result: { text, to: next.to, notes: next.to.kind === to.kind ? notes : [lost(to, now), ...notes] },
  })
}

/** Lines an answer names, such as `Checkout.cs:18` or a source called "Checkout.cs 16–18". */
function named(m: Message, files: string[]): Anchor[] {
  const found: Anchor[] = [],
    path = '([\\w./\\\\-]*[\\w-]+\\.\\w{1,8})\\b[`*]*',
    range = 'L?(\\d{1,6})(?:\\s*(?:[-–]|to)\\s*L?(\\d{1,6}))?',
    // In a sentence, a number after a file can count anything. In the name of a source it is a line.
    inText = new RegExp(`${path}(?::|#L|,?\\s+(?:lines?\\s+|L(?=\\d)))${range}`, 'g'),
    inSource = new RegExp(`${path}(?::|#L|,?\\s+(?:lines?\\s+)?)${range}`, 'g')
  const texts: [string, RegExp][] = [
    [m.text, inText],
    ...(m.answer?.citations ?? []).map((c): [string, RegExp] => [`${c.label} ${c.locator ?? ''}`, inSource]),
  ]
  for (const [text, search] of texts)
    for (const [, path, from, to] of text.matchAll(search)) {
      const name = path.replaceAll('\\', '/').toLowerCase(),
        hits = files.filter((f) => f.toLowerCase() === name || f.toLowerCase().endsWith('/' + name)),
        start = Number(from),
        end = Number(to ?? from)
      // What an agent read is a page. What it talks about are a few lines.
      if (hits.length !== 1 || !start || end < start || end - start > 40) continue
      if (!found.some((a) => a.file === hits[0] && a.start === start && a.end === end))
        found.push({ file: hits[0], start, end, side: 'right' })
    }
  return found.slice(0, 3)
}

/** What a review lends its conversations, so that comments can come out of them. */
export type Drafting = {
  targets: (m: Message, at: { anchor?: Anchor; commit?: string; parent?: number }) => Target[]
  /** The version a new comment is for. */
  now: string
  version?: number
  document: boolean
  pens: Pen[]
  manner: Manner
  begin: (wish: Wish, name: string) => void
  /** A comment that came out of a conversation, if it is still there. */
  comment: (draft: string) => { label: string; go: () => void } | undefined
}

/** Every place a comment from this answer could go to, the likeliest first. */
export function targetsFor({
  comment,
  anchor,
  commit,
  aside,
  parent,
  message,
  comments,
  selection,
  selectedOn,
  file,
  files,
  resolve,
  now,
  version,
  document,
  remote,
}: {
  /** What the conversation is about: a comment, or lines. */
  comment?: Comment
  anchor?: Anchor
  commit?: string
  /** It was only asked there, and is about something general. */
  aside?: boolean
  parent?: number
  message: Message
  comments: Comment[]
  selection?: Anchor
  /** The version somebody selected it in. */
  selectedOn?: string
  file: string
  files: string[]
  resolve: (path?: string) => string | undefined
  now: string
  version?: number
  document: boolean
  remote: boolean
}) {
  const list: Target[] = [],
    said = document ? 'Note' : 'Comment'
  const add = (t: Target) => {
    if (!list.some((x) => x.key === t.key)) list.push(t)
  }
  const on = (at: Anchor, hint: string, commit = now) => {
    const path = resolve(at.file)
    if (path && at.start)
      add({
        key: `${path}:${at.side}:${at.start}:${at.end || at.start}`,
        kind: 'lines',
        label: `${nameOf(path)} ${lines(at)}`,
        hint,
        file: path,
        anchor: { ...at, file: path },
        commit,
      })
  }
  if (comment?.kind === 'thread') {
    const said = comment.raw.comments.filter((c: any) => !c.is_deleted),
      to = said.find((c: any) => c.id === parent) ?? said.at(-1),
      who = comment.speakers?.get(to?.id)
    add({
      key: comment.id,
      kind: 'reply',
      label:
        who?.kind === 'you' || !to
          ? 'Reply to this discussion'
          : `Reply to ${firstName(who?.name ?? to.author.name)}`,
      hint: `Discussion #${comment.raw.id}`,
      file: located(comment) ? resolve(comment.file) : undefined,
      anchor: located(comment)
        ? { file: comment.file!, start: comment.start!, end: comment.end || comment.start!, side: comment.side }
        : undefined,
      comment,
      parent: parent && parent !== said.at(-1)?.id ? parent : undefined,
    })
  }
  const draft =
    comment?.kind === 'draft' ? comment : comments.find((c) => c.kind === 'draft' && c.id === comment?.draftId)
  if (draft?.raw.body && ['draft', 'pending'].includes(draft.status) && !draft.raw.submission_in_progress)
    add({
      key: draft.id,
      kind: 'rewrite',
      label: draft.ai ? 'Rewrite this draft' : document ? 'Rewrite your note' : 'Rewrite your draft',
      hint: draft.start ? lines(draft) : undefined,
      file: resolve(draft.file),
      anchor:
        located(draft) && draft.file
          ? { file: draft.file, start: draft.start!, end: draft.end || draft.start!, side: draft.side }
          : undefined,
      comment: draft,
    })
  if (anchor?.start) on(anchor, aside ? 'Where you asked' : 'What you talked about', commit)
  else if (comment?.file && located(comment))
    on(
      { file: comment.file, start: comment.start!, end: comment.end || comment.start!, side: comment.side },
      `A ${said.toLowerCase()} of its own`,
    )
  if (selection?.start) on(selection, 'Selected now', selectedOn)
  if (!message.version || message.version === `v${version}`)
    for (const at of named(message, files)) on(at, 'Named in the answer')
  const whole = resolve(comment?.file ?? anchor?.file) ?? file
  if (!document)
    add({
      key: 'review',
      kind: 'review',
      label: remote ? 'The whole pull request' : 'All of these changes',
      hint: 'General comment',
    })
  if (whole)
    add({
      key: whole,
      kind: 'file',
      label: document ? 'The whole document' : `All of ${nameOf(whole)}`,
      hint: `${said} on the file`,
      file: whole,
    })
  return list
}

const icons = { reply: Reply, rewrite: PenLine, lines: TextQuote, file: FileCode2, review: GitPullRequest }
const approaches: [string, string, string][] = [
  [
    'fits',
    'What fits',
    'A question if something is open, a concern if something breaks, a suggestion if there is a better way',
  ],
  ['answer', 'Answer', 'Answers what was asked, in the first sentence'],
  ['question', 'Question', 'Asks what they considered or expect, and says why you ask'],
  ['concern', 'Concern', 'What goes wrong, when, and what that costs'],
  ['suggestion', 'Suggestion', 'What to do instead, and what that gains'],
]
const voices: [string, string, string][] = [
  ['me', 'My voice', 'Written the way you write. It learns that from your own comments'],
  ['short', 'Short', 'One or two sentences'],
  ['kind', 'Diplomatic', 'About the code, not the person'],
  ['direct', 'Direct', 'Without detours'],
]
function Choice({
  label,
  options,
  value,
  pick,
}: {
  label: string
  options: [string, string, string][]
  value: string
  pick: (value: string) => void
}) {
  return (
    <div className="draft-choice">
      <small aria-hidden>{label}</small>
      <div className="segmented" role="radiogroup" aria-label={label}>
        {options.map(([key, name, hint]) => (
          <button
            key={key}
            type="button"
            role="radio"
            aria-checked={value === key}
            className={value === key ? 'on' : ''}
            title={hint}
            onClick={() => pick(key)}
          >
            {name}
          </button>
        ))}
      </div>
    </div>
  )
}

/** Turn an answer into a comment: where it goes, what it becomes and how it sounds. One click if the usual is fine. */
export function DraftPanel({
  anchor,
  close,
  url,
  targets,
  now,
  version,
  spoke,
  point,
  manner,
  begin,
  recheck,
  document,
}: {
  anchor: RefObject<HTMLElement | null>
  close: () => void
  url: string
  targets: Target[]
  /** The version a new comment is for. */
  now: string
  version?: number
  /** The version the answer was about. */
  spoke?: string | null
  /** The part of the answer somebody marked. */
  point?: string
  manner: Manner
  begin: (wish: Omit<Wish, 'message'>) => void
  /** Ask the agents again, about the code as it is now. */
  recheck: () => void
  document: boolean
}) {
  const [key, aim] = useState(targets[0].key),
    [form, become] = useState('fits'),
    [how, set] = useState(manner),
    [wish, say] = useState(''),
    [marked, mark] = useState(point)
  const to = targets.find((t) => t.key === key)!,
    older = !!to.commit && to.commit !== now
  const { value: found } = useLoad(async () => (older ? placeOf(url, to, now) : undefined), [key, older, now])
  const moved = found && (found.to.kind === 'lines' ? lines(found.to.anchor!) : 'gone')
  const fits = approaches.filter(([a]) => a !== 'answer' || to.kind === 'reply'),
    approach = fits.some(([a]) => a === form) ? form : 'fits'
  const go = () => begin({ ...how, approach, to, point: marked, instruction: wish.trim() || undefined })
  return (
    <Panel
      anchor={anchor}
      close={close}
      label={document ? 'Write a note' : 'Draft a comment'}
      className="draft-panel"
    >
      <form
        onSubmit={(e) => {
          e.preventDefault()
          go()
        }}
        onKeyDown={(e) => {
          if (e.key !== 'Enter' || !(e.ctrlKey || e.metaKey)) return
          e.preventDefault()
          go()
        }}
      >
        <div className="draft-where" role="radiogroup" aria-label="Where it goes">
          {targets.map((t) => {
            const Icon = document && t.kind === 'file' ? FileText : icons[t.kind]
            return (
              <label key={t.key} className={t.key === key ? 'on' : ''}>
                <input type="radio" name="draft-target" checked={t.key === key} onChange={() => aim(t.key)} />
                <Icon />
                <b className="crop">
                  {t.key === key && moved && moved !== 'gone' ? `${nameOf(t.file!)} ${moved}` : t.label}
                </b>
                <small className="crop">{t.hint}</small>
              </label>
            )
          })}
        </div>
        {older && moved && (
          <div className={moved === 'gone' ? 'draft-moved warning' : 'draft-moved'}>
            <span>
              {moved === 'gone'
                ? `These lines changed${spoke ? ` since ${spoke}` : ''}. It becomes a comment on the file.`
                : `You talked about ${spoke ?? 'an earlier version'}. The lines are the same in v${version}.`}
            </span>
            <button type="button" className="text-btn" onClick={recheck}>
              Check it against v{version} first
            </button>
          </div>
        )}
        {marked && (
          <blockquote className="draft-point">
            <span>{marked}</span>
            <button type="button" className="icon" title="Use the whole answer" onClick={() => mark(undefined)}>
              <X />
            </button>
          </blockquote>
        )}
        <Choice label="Form" options={fits} value={approach} pick={become} />
        <Choice label="Tone" options={voices} value={how.voice} pick={(voice) => set({ ...how, voice })} />
        <label className="check" title="The caller, the test or the document that shows it, with its link">
          <input
            type="checkbox"
            checked={how.evidence}
            onChange={(e) => set({ ...how, evidence: e.target.checked })}
          />
          Say what shows it
        </label>
        <input
          aria-label="Anything else"
          placeholder="Anything it should or shouldn’t say…"
          value={wish}
          maxLength={2000}
          onChange={(e) => say(e.target.value)}
        />
        <div className="footer">
          <small>You read and change it before you save it.</small>
          <button className="primary" data-autofocus>
            <Pencil />
            Write it
          </button>
        </div>
      </form>
    </Panel>
  )
}

/** Texts from this conversation that are being written, or wait to be read. */
export function PenStrips({ pens, again }: { pens: Pen[]; again: (pen: Pen) => void }) {
  return pens.map((p) => (
    <div
      key={p.id}
      className="pen-strip"
      data-state={p.error ? 'failed' : p.result ? 'ready' : 'writing'}
      role="status"
    >
      {p.error ? <TriangleAlert /> : p.result ? <Check /> : <AiWorking size={16} />}
      <span className="crop">
        <b>{p.error ? 'No comment' : p.result ? 'Your comment is ready' : 'Writing your comment'}</b>{' '}
        {p.error ?? p.wish.to.label}
      </span>
      {!p.error && !p.result && <Timer since={p.since} />}
      {p.error ? (
        <>
          <button className="text-btn" onClick={() => again(p)}>
            <RotateCcw />
            Try again
          </button>
          <button className="icon" title="Never mind" onClick={() => dropPen(p)}>
            <X />
          </button>
        </>
      ) : p.result ? (
        <button className="text-btn" onClick={() => showPen(p)}>
          Show it
        </button>
      ) : (
        <button className="small" onClick={() => stopPen(p)}>
          <Square />
          Stop
        </button>
      )}
    </div>
  ))
}

/** How a conversation ended, where it ended. Whatever was said later comes after it. */
export function Outcome({ text, at, edit }: { text: string; at?: string; edit: () => void }) {
  return (
    <section className="outcome" aria-label="What came of it">
      <span className="flag">
        <Flag />
      </span>
      <div>
        <div className="byline">
          <b>What came of it</b>
          {at && <small title={new Date(at).toLocaleString()}>{ago(at)}</small>}
          <span className="grow" />
          <button className="icon" title="Change it" onClick={edit}>
            <Pencil />
          </button>
        </div>
        <Markdown source={text} discussion />
      </div>
    </section>
  )
}

/** Write down how it ended, for whoever comes back to it. An agent can sum it up, and the user has the last word. */
export function Conclude({
  url,
  topic,
  value,
  settled,
  close,
  save,
}: {
  url: string
  topic: string
  value: string
  settled: boolean
  close: () => void
  /** False if it didn't work. Then the text has to stay. */
  save: (conclusion: string, settled?: boolean) => Promise<boolean>
}) {
  const box = useRef<WritingHandle>(null),
    job = useRef('')
  const [text, type] = useState(value),
    [away, putAway] = useState(!value || settled),
    [since, start] = useState<string>(),
    [error, fail] = useState('')
  const stop = () => {
    if (job.current) void api('reword_stop', { id: job.current }).catch(() => {})
    job.current = ''
    start(undefined)
  }
  useEffect(() => stop, [])
  async function sumUp() {
    const id = (job.current = crypto.randomUUID()),
      before = text
    fail('')
    start(new Date().toISOString())
    try {
      const said = await api<Composed>('compose', { url, topic, id, kind: 'conclusion' })
      if (job.current !== id) return
      const now = box.current!.shown()
      // What somebody typed meanwhile stays. Anything else can be brought back with Ctrl+Z.
      if (now.trim() && now !== before) box.current!.put(`\n\n${said.text}`, now.length, now.length)
      else box.current!.put(said.text)
    } catch (e: any) {
      if (job.current === id) fail(e.message)
    } finally {
      if (job.current === id) {
        job.current = ''
        start(undefined)
      }
    }
  }
  return (
    <Modal title="What came of it?" close={close}>
      <p>Two sentences now save you the whole conversation later. Only you see them.</p>
      <div className="prompt">
        <WritingBox
          box={box}
          label="What came of it"
          placeholder="Decided, found or still open…"
          rows={5}
          focus
          value={text}
          change={type}
        >
          {() => (
            <div className="writing-tools">
              {since ? (
                <>
                  <AiWorking size={15} className="ai-text" />
                  <small>Reading it all again</small>
                  <Timer since={since} />
                  <button className="small" onClick={stop}>
                    <Square />
                    Stop
                  </button>
                </>
              ) : (
                <button
                  className="small purple"
                  title="An AI reads the conversation and says how it ended. You change it"
                  onClick={() => void sumUp()}
                >
                  <Sparkles />
                  Sum it up for me
                </button>
              )}
            </div>
          )}
        </WritingBox>
      </div>
      {error && <p className="red">{error}</p>}
      <div className="footer">
        <label className="check" title="It leaves the lists of what is going on. You find it under Settled">
          <input type="checkbox" checked={away} onChange={(e) => putAway(e.target.checked)} />
          Settled. Put it away
        </label>
        <span className="grow" />
        <button onClick={close}>Cancel</button>
        <button
          className="primary"
          disabled={!text.trim() && !value}
          onClick={() => void save(text.trim(), text.trim() ? away : undefined).then((done) => done && close())}
        >
          <Flag />
          {text.trim() || !value ? 'Save' : 'Remove it'}
        </button>
      </div>
    </Modal>
  )
}
