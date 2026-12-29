import { useContext, useId, useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import {
  AlarmClock,
  ArchiveX,
  BetweenHorizontalStart,
  Check,
  CheckCheck,
  CircleCheck,
  ExternalLink,
  GripVertical,
  History,
  Link,
  MapPin,
  Minus,
  Plus,
  PanelRightOpen,
  PictureInPicture2,
  Pencil,
  Pin,
  PinOff,
  Reply,
  Sparkles,
  ThumbsUp,
  TriangleAlert,
} from './icons'
import { ago, external, notify, pretty, type Anchor, type Comment, type Chat, type View } from './api'
import {
  AttentionRow,
  citationLabel,
  evidenceProblem,
  judgmentLabel,
  Remind,
  type Attention,
  type Judgment,
} from './attention'
import { firstName, plain } from './changes'
import type { AttentionMark } from './layout'
import { followDrag } from './drag'
import { Markdown } from './markdown'
import { annotationTitle, authorKinds, AuthorFace, lines, located, tone } from './annotations'
import { useCard, type CardMemory, type Unsaved } from './notebook'
import { TalkStrip, type Talk } from './questions'
import { gravityOf, speakerOf, writerOf, type Speaker } from './speakers'
import type { LaterCheck } from './triage'
import { ApproveToo, Habits, Reword, WritingBox, type WritingHandle } from './writing'

export function commentsFor(view: View, positions?: any[], destination?: number): Comment[] {
  const s = view.session,
    me = s.local_identity?.id,
    unread = s.threads.unread || s.threads.last_deltas || {}
  const own = new Map<number, string>(),
    // Local drafts by the message they became, so an agent keeps its name on Azure.
    posted = new Map<string, any>()
  for (const [id, d] of Object.entries<any>(s.draft_operations)) {
    if (d.published_thread_id && d.operation_type === 'comment') own.set(d.published_thread_id, id)
    if (d.published_comment_id)
      posted.set(`${d.published_thread_id || d.thread_id}:${d.published_comment_id}`, d)
  }
  const replies = (...keys: string[]) =>
    new Set(keys.flatMap((k) => (unread[k] || []).map((d: any) => d.thread_id)))
  const toMe = replies('reply_to_ai', 'reply_to_human'),
    any = replies('reply_to_ai', 'reply_to_human', 'reply_in_others_thread', 'new_thread_others')
  const threads: Comment[] = (positions || s.threads.items)
    .filter((t: any) => !t.is_deleted)
    .map((t: any): Comment => {
      const said = t.comments.filter((c: any) => !c.is_deleted),
        first = said[0]
      const origin = s.draft_operations[own.get(t.id) ?? '']
      const speakers = new Map<number, Speaker>(
        said.map((m: any, i: number) => [
          m.id,
          speakerOf(m, me, posted.get(`${t.id}:${m.id}`) ?? (i ? undefined : origin)),
        ]),
      )
      const starter = first && speakers.get(first.id)
      const agent = starter && ['reviewer', 'external_ai'].includes(starter.kind) && !starter.id
      const voices = [...new Map([...speakers.values()].map((v) => [v.key, v])).values()]
      const mine = !!me && first?.author.id?.toLowerCase() === me.toLowerCase()
      const left = t.line_start == null && t.left_line_start != null
      const mapped = t.tracking?.tracked_iteration || t.tracking?.original_iteration
      return {
        id: `thread:${t.id}`,
        kind: 'thread',
        raw: t,
        author: starter?.name || 'Deleted',
        authorKind: starter?.kind,
        voices,
        speakers,
        postedBy: agent ? (mine ? 'you' : first.author.name) : undefined,
        severity: origin?.finding?.severity,
        file: t.file_path,
        start: left ? t.left_line_start : t.line_start,
        end: left ? t.left_line_end : t.line_end,
        col_start: left ? t.left_col_start : t.col_start,
        col_end: left ? t.left_col_end : t.col_end,
        side: left ? 'left' : 'right',
        body: first?.body || '',
        when: t.updated_at || first?.created_at,
        status: t.status,
        unread: any.has(t.id),
        stale: !!(t.line_start || t.left_line_start) && !!mapped && mapped !== (destination || s.iteration.id),
        toMe: toMe.has(t.id),
        draftId: own.get(t.id),
        mine: mine || own.has(t.id),
      }
    })
    .sort(
      (a: Comment, b: Comment) =>
        Number(b.toMe) - Number(a.toMe) ||
        Number(b.unread) - Number(a.unread) ||
        Number(closedThread(a.status)) - Number(closedThread(b.status)),
    )
  return [
    ...Object.entries<any>(s.draft_operations)
      .filter(([, d]) => d.status !== 'submitted')
      .map(([id, d]): Comment => {
        const writer = writerOf(d, me)
        return {
          id,
          raw: d,
          kind: 'draft',
          author: writer.name,
          ai: d.author === 'ai',
          authorKind: writer.kind,
          voices: [writer],
          severity: d.finding?.severity,
          file: d.file_path,
          start: d.line_start,
          end: d.line_end,
          col_start: d.col_start,
          col_end: d.col_end,
          side: d.side || 'right',
          body: d.body || d.note || '',
          when: d.updated_at || d.created_at,
          status: d.status,
          mine: true,
          stale: d.outdated,
          title:
            d.operation_type === 'thread_status_change'
              ? `Set thread #${d.thread_id} to ${pretty(d.to_thread_status)}`
              : d.operation_type === 'comment_reaction'
                ? `${pretty(d.reaction)} comment in thread #${d.thread_id}`
                : d.thread_id
                  ? `Reply to #${d.thread_id}`
                  : undefined,
        }
      }),
    ...threads,
  ]
}
const closedThread = (s: string) => ['closed', 'fixed', 'wont_fix', 'by_design'].includes(s)
export type Write = (action: string, args: Record<string, unknown>) => Promise<boolean>
export function Composer({
  anchor,
  write,
  close,
  value = '',
  id,
  thread,
  parent,
  commit,
  base,
  local = false,
  memory,
  hint,
  focus = true,
  approved = false,
  about,
  restore,
}: {
  hint?: string
  anchor?: Partial<Anchor>
  write: Write
  close: () => void
  value?: string
  id?: string
  thread?: number
  parent?: number
  commit?: string
  base?: number
  local?: boolean
  memory?: CardMemory
  /** Only one copy of a card takes the cursor. */
  focus?: boolean
  /** The draft being edited was approved already, and stays so. */
  approved?: boolean
  /** The message a reply answers. */
  about?: string
  /** Bring back what was typed, after it was put away by mistake. */
  restore?: (text: string) => void
}) {
  const box = useRef<WritingHandle>(null)
  const [own] = useState<CardMemory>({})
  const note = memory ?? own
  const remember = useCard(note)
  const body = note.text ?? value
  const habits = useContext(Habits)
  const ready = !local && (note.approve ?? (approved || habits.settings.approve_on_save))
  const [busy, setBusy] = useState(false),
    [preview, see] = useState(false),
    [general, setGeneral] = useState(!!(note as Partial<Unsaved>).general)
  /** What an AI that helps with the wording gets to know. */
  const context = {
    file: anchor?.file,
    lines: anchor?.start ? lines(anchor as Anchor) : undefined,
    code: anchor?.text?.slice(0, 3000),
    answers: about?.slice(0, 2000),
  }
  function cancel() {
    const typed = note.text
    close()
    if (restore && typed?.trim() && typed !== value)
      notify('Your text was discarded', false, { label: 'Undo', run: () => restore(typed) })
  }
  async function save() {
    if (!body.trim() || busy) return
    if (id && body === value && ready === approved) return close()
    setBusy(true)
    // The same words are not an edit. Only whether it may go out has changed.
    const action = !id
      ? thread
        ? 'reply'
        : 'create'
      : body !== value
        ? 'edit'
        : ready
          ? 'approve'
          : 'unapprove'
    const ok = await write(action, {
      ...(general ? {} : anchor),
      body,
      id,
      thread,
      parent,
      commit,
      from: base,
      approve: ready,
      conversation: note.from?.topic,
      message: note.from?.message,
    })
    setBusy(false)
    if (ok) close()
  }
  return (
    <div className="composer" onClick={(e) => e.stopPropagation()}>
      <div className="mini-header">
        {id
          ? 'Edit draft'
          : thread
            ? `Reply · #${thread}`
            : anchor?.start
              ? `${anchor.side === 'left' ? 'Original · ' : ''}${lines(anchor)}`
              : local
                ? 'Private note'
                : 'New draft'}
        <span className="grow" />
        <button
          className="text-btn"
          onClick={() => {
            see(!preview)
            if (preview) requestAnimationFrame(() => box.current?.focus())
          }}
        >
          {preview ? 'Write' : 'Preview'}
        </button>
      </div>
      {note.from && (
        <button
          className="text-btn came-from"
          title="Back to the conversation this was written from"
          onClick={() => habits.converse?.(note.from!.topic)}
        >
          <Sparkles />
          <span className="crop">From “{note.from.name}”</span>
        </button>
      )}
      {hint && <small className="wait">{hint}</small>}
      {!id && !thread && !local && !anchor?.start && anchor?.file && (
        <label className="check">
          <input
            type="checkbox"
            checked={general}
            onChange={(e) => {
              setGeneral(e.target.checked)
              ;(note as Partial<Unsaved>).general = e.target.checked
            }}
          />
          General comment · no file
        </label>
      )}
      {preview && (
        <Markdown
          source={body}
          discussion
          suggestion={
            !local && commit && anchor?.start && anchor.side !== 'left' && !general
              ? {
                  url: habits.url,
                  file: anchor.file!,
                  start: anchor.start,
                  end: anchor.end || anchor.start,
                  commit,
                }
              : undefined
          }
        />
      )}
      {/* It stays behind the preview: Ctrl+Z still works afterwards, and so does a wording that is on its way. */}
      <div className="writer" hidden={preview}>
        <WritingBox
          box={box}
          label="Comment text"
          placeholder={local ? 'Leave a note…   Markdown supported' : 'Write a comment…   @ to mention someone'}
          value={body}
          focus={focus}
          file={anchor?.file}
          near={anchor?.text}
          context={context}
          change={(text) => remember({ text })}
          keys={(e) => {
            if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) {
              e.preventDefault()
              void save()
            }
            if (e.key === 'Escape') cancel()
          }}
        >
          {(state) => <Reword {...state} box={box} context={context} />}
        </WritingBox>
      </div>
      {!!note.notes?.length && (
        <ul className="second-look" aria-label="Before you save it">
          {note.notes.map((text, i) => (
            <li key={i}>
              <TriangleAlert />
              {text}
            </li>
          ))}
        </ul>
      )}
      <div className="footer">
        {!local && (
          <ApproveToo
            checked={ready}
            change={(approve) => {
              remember({ approve })
              // An edit is about this one draft. A new comment says how you like to work.
              if (!id) habits.change({ approve_on_save: approve })
            }}
          />
        )}
        <span className="acts">
          <button onClick={cancel}>Cancel</button>
          <button className="primary" disabled={!body.trim() || busy} onClick={save}>
            {local ? 'Save note' : ready ? 'Save & approve' : id ? 'Save edit' : 'Save draft'}
          </button>
        </span>
      </div>
    </div>
  )
}

/** What a private conversation about a comment, or about one reply to it, starts from. */
export function chatAbout(c: Comment, reply?: any): Chat {
  return reply
    ? {
        topic: `${c.id}:${reply.id}`,
        title: `Reply by ${reply.author.name}`,
        comment: { ...c, body: reply.body, run: undefined, finding: undefined, roles: undefined },
        parent: reply.id,
      }
    : {
        topic: c.id,
        title: c.kind === 'thread' ? 'Discussion' : c.title || `About ${c.author}’s comment`,
        comment: c,
        role: c.kind !== 'thread' && c.roles?.length ? 'origin' : undefined,
      }
}

export type CardActions = {
  /** Your private conversations by the comment they are about, replies included. */
  talks: Map<string, Talk[]>
  /** The conversation behind a comment, by the draft it was. */
  behind: Map<string, Talk>
  converse: (talk: Talk) => void
  /** A file's name, with as much of its folder as it takes to tell it from the others. */
  fileName: (path: string) => string
  judgments: Map<number, Judgment>
  attention: Map<string, Attention>
  markAttention: (id: string, mark?: AttentionMark) => void
  /** What the latest review made of drafts for earlier versions. */
  later: Map<string, LaterCheck>
  /** A finding has become a draft, so its card has done its job. */
  drafted: (c: Comment) => void
  openThread: (thread: number) => void
  evidence: (run: string, id: string, locator?: string) => void
  destination?: number
  replies: Record<string, boolean>
  setReplies: (id: string, open: boolean) => void
  historic?: (c: Comment) => void
  originalIteration: (c: Comment) => number | undefined
  collapsed: Set<string>
  minimize: (id: string, value: boolean) => void
  /** Floating notes that stay in view when their line scrolls away. */
  pinned: Set<string>
  pin: (id: string, value: boolean) => void
  /** Comments that arrived since the last look, by thread. */
  fresh: Map<number, Set<number>>
  mineOnly: boolean
  memory: Map<string, CardMemory>
  /** Show the card under its line, or put it back in the panel. */
  inline: (c: Comment) => void
  hovered: string[]
  hover: (id?: string) => void
  write: Write
  view: View
  focus: (c: Comment) => void
  ask: (chat: Chat) => void
  proof: (c: Comment) => void
  detach: (c: Comment, x: number, y: number) => void
  markRead: (thread: number, through: number) => void
  rate: (c: Comment) => void
  openDraft: (id: string) => void
  reanchor?: (c: Comment) => void
}

/** Long text starts folded in the list, so one comment can't push the others away. */
function Folded({ open, show, children }: { open: boolean; show: () => void; children: ReactNode }) {
  const box = useRef<HTMLDivElement>(null)
  const [long, set] = useState(false)
  useLayoutEffect(() => {
    const text = box.current!.firstElementChild!
    const observer = new ResizeObserver(() => set(text.getBoundingClientRect().height > 226))
    observer.observe(text)
    return () => observer.disconnect()
  }, [])
  const folded = long && !open
  return (
    <>
      <div ref={box} className={'card-body' + (folded ? ' folded' : '')}>
        <div>{children}</div>
      </div>
      {folded && (
        <button className="text-btn unfold" onClick={show}>
          Show all
        </button>
      )}
    </>
  )
}

/** The words a draft reply, status change or like answers. */
function Quoted({ draft, view, org }: { draft: any; view: View; org?: string }) {
  const thread = view.session.threads.items.find((t: any) => t.id === draft.thread_id)
  const said = thread?.comments.filter((c: any) => !c.is_deleted) ?? []
  const target = draft.comment_id || draft.parent_comment_id
  const message = said.find((c: any) => c.id === target) ?? said[0]
  if (!message) return null
  const who = speakerOf(message, view.session.local_identity?.id)
  return (
    <blockquote className="quoted">
      <AuthorFace kind={who.kind} name={who.name} id={who.id} org={org} size={18} />
      <span>
        <b>{who.kind === 'you' ? 'You' : firstName(who.name)}</b> {plain(String(message.body)).slice(0, 220)}
      </span>
    </blockquote>
  )
}

export function Card({
  comment: c,
  actions: a,
  selected,
  detached = false,
  note = false,
  inline = false,
}: {
  comment: Comment
  actions: CardActions
  selected: boolean
  detached?: boolean
  /** A single floating note, which can be pinned. */
  note?: boolean
  inline?: boolean
}) {
  const memory = a.memory.get(c.id) ?? {}
  a.memory.set(c.id, memory)
  const remember = useCard(memory)
  const seat = useId()
  const minimized = a.collapsed.has(c.id)
  const mode = memory.mode || ''
  // A card that was read stays open, so the next one doesn't jump when it folds.
  if (selected) memory.open = true
  const open = !!memory.open || inline || detached
  const news = c.kind === 'thread' ? a.fresh.get(c.raw.id) : undefined
  const showReplies = a.replies[c.id] ?? (inline || selected || !!c.unread || !!news?.size)
  const set = (next: string) =>
    remember({
      mode: next,
      seat,
      text: next === memory.mode ? memory.text : undefined,
      approve: next === memory.mode ? memory.approve : undefined,
      from: next === memory.mode ? memory.from : undefined,
      notes: next === memory.mode ? memory.notes : undefined,
    })
  const d = c.raw,
    draft = c.kind === 'draft',
    thread = c.kind === 'thread',
    finding = c.kind === 'finding',
    /** A point the latest review confirmed again but nobody has drafted yet. */
    unwritten = finding && !!c.earlier,
    ready = draft && c.status === 'pending',
    local = a.view.document
  const identity = a.view.session.local_identity?.id
  const messages = thread
    ? d.comments.filter(
        (item: any) =>
          !item.is_deleted &&
          (!a.mineOnly || (identity && item.author.id?.toLowerCase() === identity.toLowerCase())),
      )
    : []
  const root = thread && a.mineOnly ? messages[0] : undefined
  const threadId = thread ? d.id : d.thread_id
  const speaker = (m: any) => c.speakers?.get(m.id) ?? speakerOf(m, identity)
  const who: Speaker = root ? speaker(root) : (c.voices?.[0] ?? { key: '', kind: 'unknown', name: c.author })
  const author = who.name || c.author
  const org: string | undefined = a.view.capabilities?.remote ? a.view.session.provider.organization : undefined
  const pinned = a.pinned.has(c.id)
  const judgment = thread ? a.judgments.get(d.id) : undefined
  const priority = a.attention.get(c.id)
  const check = draft && c.stale ? a.later.get(c.id) : undefined
  const gravity = gravityOf(c)
  const changedSince =
    judgment && (!judgment.thread_version || judgment.thread_version !== a.view.thread_versions?.[d.id])
  const mappedVersion = d.tracking?.tracked_iteration || d.tracking?.original_iteration
  const written = c.stale && !c.atOrigin ? a.originalIteration(c) : undefined
  const away = !!c.stale && !c.atOrigin
  const placed = !!c.file && located(c)
  const status = thread
    ? pretty(c.status)
    : c.stale
      ? written
        ? `From v${written}`
        : finding
          ? 'Earlier review'
          : d.thread_id
            ? 'Thread changed'
            : local
              ? 'File changed'
              : 'Older version'
      : ready
        ? 'Approved'
        : local && draft
          ? 'Note'
          : pretty(c.status)
  const suggestion =
    c.file && c.start && c.side === 'right' && !c.stale && !local
      ? {
          url: a.view.session.pull_request.url,
          file: c.file,
          start: c.start,
          end: c.end || c.start,
          commit: a.view.session.iteration.source_commit,
        }
      : undefined
  const showInAzure = (commentId?: number) => {
    const url = new URL(a.view.session.pull_request.url)
    url.searchParams.set('discussionId', String(threadId))
    if (commentId) url.searchParams.set('commentId', String(commentId))
    external(url.href)
  }
  const history = draft ? d : c.draftId ? a.view.session.draft_operations[c.draftId] : undefined
  const talks = a.talks.get(c.id) ?? [],
    source = a.behind.get(draft ? c.id : (c.draftId ?? ''))
  /** How often this was answered before. A conversation is worth coming back to. */
  const answers = (topic: string) => {
    const count = talks.find((t) => t.topic === topic)?.answers
    return (
      !!count && (
        <i className="answers" title={`${count} ${count === 1 ? 'answer' : 'answers'} so far`}>
          {count}
        </i>
      )
    )
  }
  const begin = (e: React.PointerEvent) => {
    e.preventDefault()
    e.stopPropagation()
    const x = e.clientX,
      y = e.clientY
    const rect = e.currentTarget.closest('.floating-note')?.getBoundingClientRect()
    const dx = rect ? x - rect.left : 24,
      dy = rect ? y - rect.top : 24
    let lifted = false
    followDrag(e, (left, top) => {
      lifted ||= Math.abs(left - x) + Math.abs(top - y) > 4
      if (lifted) a.detach(c, left - dx, top - dy)
    })
  }
  function reaction(item: any) {
    const liked = identity && item.likes?.some((l: any) => l.id === identity)
    return (
      <button
        className={'small ' + (liked ? 'purple' : '')}
        title={liked ? 'Remove like' : 'Like'}
        onClick={() =>
          a.write('reaction', { thread: d.id, comment: item.id, reaction: liked ? 'unlike' : 'like' })
        }
      >
        <ThumbsUp />
        {item.likes?.length || ''}
      </button>
    )
  }
  const { from, notes } = memory
  const composer = {
    memory,
    write: a.write,
    focus: !memory.seat || memory.seat === seat,
    // What was begun since stays open, and gets the old text in front of it.
    restore: (text: string) =>
      remember(memory.text?.trim() ? { text: `${text}\n\n${memory.text}` } : { mode, seat, text, from, notes }),
  }
  // A comment shown in its file, or in a review of a single file, needs no name for it.
  const named = !inline && (a.view.session.files.length > 1 || !placed)
  return (
    <article
      className={
        'comment ' +
        (news?.size ? 'has-news ' : '') +
        (selected ? 'chosen ' : '') +
        (ready ? 'approved ' : '') +
        (c.ai ? 'machine ' : '') +
        (away ? 'dated ' : '') +
        (a.hovered.includes(c.id) ? 'linked ' : '') +
        (minimized ? ' minimized' : '')
      }
      data-comment={c.id}
      data-attention={priority?.bucket}
      data-tone={tone(c)}
      data-anchored={!!c.file}
      data-placed={placed || undefined}
      tabIndex={c.file ? 0 : undefined}
      onClick={(e) => {
        if (
          !c.file ||
          (e.target as Element).closest(
            'button, a, input, label, textarea, select, summary, dialog, .snippet-head, .composer',
          )
        )
          return
        const s = document.getSelection()
        if (s && !s.isCollapsed && e.currentTarget.contains(s.anchorNode)) return
        a.focus(c)
      }}
      onKeyDown={(e) => {
        if (c.file && e.currentTarget === e.target && (e.key === 'Enter' || e.key === ' ')) {
          e.preventDefault()
          a.focus(c)
        }
      }}
      onMouseEnter={() => a.hover(c.id)}
      onMouseLeave={() => a.hover()}
    >
      <TalkStrip talks={talks} open={a.converse} />
      <div
        className="comment-head"
        onPointerDown={
          detached && note
            ? (e) => {
                if (e.button === 0 && !(e.target as Element).closest('button, a, select')) begin(e)
              }
            : undefined
        }
      >
        <AuthorFace kind={who.kind} name={author} id={who.id} org={org} size={minimized ? 22 : 32} />
        <div className="who grow">
          <div className="name-line">
            <b className="crop" title={author}>
              {who.kind === 'you' && !local ? 'You' : author}
            </b>
            {['external_ai', 'automation', 'system'].includes(who.kind) && (
              <small className="kind">{authorKinds[who.kind][0]}</small>
            )}
            {c.postedBy && !root && (
              <small title={`${author} wrote this. ${pretty(c.postedBy)} posted it on Azure.`}>
                via {c.postedBy}
              </small>
            )}
            {gravity && (
              <span className="gravity" data-tone={gravity.tone} data-rank={gravity.rank}>
                {gravity.label}
              </span>
            )}
            {news?.has(messages[0]?.id) && <small className="fresh">New</small>}
            <span className="grow" />
            {c.unread && <i className="led" title="Unread activity" aria-label="Unread activity" />}
            {!unwritten && (
              <span
                className="badge"
                data-status={
                  thread ? c.status : c.stale ? 'stale' : ready ? 'approved' : draft ? 'draft' : c.status
                }
                title={
                  thread
                    ? 'Azure status at the last discussion sync'
                    : draft && !c.stale && !ready
                      ? 'Only you can see this until you approve and submit it'
                      : undefined
                }
              >
                {status}
              </span>
            )}
          </div>
          <div className="where">
            {c.ordinal && (
              <button
                className={`annotation-index ${tone(c)}${c.place ? ' tentative' : ''}`}
                title={`${inline ? 'Hide from the text' : 'Show in the text'} · ${annotationTitle(c)}`}
                onClick={() => a.inline(c)}
              >
                {c.ordinal}
              </button>
            )}
            <button
              className="anchor"
              title={
                c.file
                  ? `${away && !c.place ? 'Earlier position · ' : 'Go to '}${c.file} ${lines(c)}`
                  : 'About the whole pull request'
              }
              onClick={() => (thread && c.stale && a.originalIteration(c) ? a.historic?.(c) : a.focus(c))}
            >
              {(named || !c.start) && (
                <span className="crop">{c.file ? a.fileName(c.file) : 'The whole pull request'}</span>
              )}
              {c.start && (
                <b>
                  {c.side === 'left' ? 'Old · ' : ''}
                  {thread && c.stale ? `v${mappedVersion} · ` : ''}
                  {lines(c)}
                </b>
              )}
            </button>
            <time title={new Date(root?.created_at || c.when || '').toLocaleString()}>
              {ago(root?.created_at || c.when)}
            </time>
            {c.private && <small className="private">Private</small>}
          </div>
        </div>
        <span className="card-tools">
          {(placed || inline) && !detached && (
            <button
              className="icon"
              title={inline ? 'Hide from the text' : 'Show in the text'}
              aria-label="Show in the text"
              aria-pressed={inline}
              onClick={() => a.inline(c)}
            >
              <BetweenHorizontalStart />
            </button>
          )}
          {note && (
            <button
              className="icon"
              title={pinned ? 'Let it leave with its line' : 'Keep in view when its line scrolls away'}
              aria-label="Keep in view"
              aria-pressed={pinned}
              onClick={() => a.pin(c.id, !pinned)}
            >
              {pinned ? <PinOff /> : <Pin />}
            </button>
          )}
          {detached ? (
            <button className="icon" title="Return to panel" onClick={() => a.detach(c, -1, -1)}>
              <PanelRightOpen />
            </button>
          ) : (
            <button
              className="icon"
              title="Float comment"
              onClick={(e) => {
                const rect = e.currentTarget.closest('article')!.getBoundingClientRect()
                a.detach(c, inline ? rect.left + 20 : rect.left - 352, rect.top)
              }}
            >
              <PictureInPicture2 />
            </button>
          )}
          <button
            className="icon"
            title={minimized ? 'Expand comment' : 'Minimize comment'}
            onClick={() => a.minimize(c.id, !minimized)}
          >
            {minimized ? <Plus /> : <Minus />}
          </button>
          {threadId && !local && !minimized && (
            <button className="icon" title="Show in Azure DevOps" onClick={() => showInAzure(messages[0]?.id)}>
              <ExternalLink />
            </button>
          )}
          <button title="Drag to arrange" className="drag-card" onPointerDown={begin}>
            <GripVertical />
          </button>
        </span>
      </div>
      {minimized && (
        <button className="compact-thread crop" onClick={() => a.minimize(c.id, false)}>
          {plain(root?.body || c.title || c.body)}
        </button>
      )}
      {!minimized && (
        <>
          {priority && !mode && (!priority.plain || !!priority.marked) && (
            <AttentionRow
              value={priority}
              like={(comment) => a.write('reaction', { thread: d.id, comment, reaction: 'like' })}
              save={(mark) => a.markAttention(c.id, mark)}
              propose={(status) => a.write('state', { thread: d.id, status })}
            />
          )}
          {draft && d.thread_id && <Quoted draft={d} view={a.view} org={org} />}
          {c.title && <strong className="card-title">{c.title}</strong>}
          {away && (
            <div className="anchor-context">
              <span>
                {thread ? (
                  <>
                    Written on v{mappedVersion}. Its place in{' '}
                    {a.destination ? `v${a.destination}` : 'this version'} isn’t confirmed.
                  </>
                ) : finding ? (
                  'This finding is from a different code comparison.'
                ) : d.thread_id ? (
                  'The discussion changed since this draft was prepared. Check it again before you submit it.'
                ) : check ? (
                  <>
                    <b>{check.iteration ? `The v${check.iteration} review` : 'A later review'}:</b>{' '}
                    {check.reason}
                  </>
                ) : (
                  'The file changed since this was written.'
                )}
              </span>
              <span className="context-links">
                {check?.draft && a.view.session.draft_operations[check.draft] && (
                  <button className="text-btn" onClick={() => a.openDraft(check.draft!)}>
                    Show the newer draft
                  </button>
                )}
                {check?.thread && (
                  <button className="text-btn" onClick={() => a.openThread(check.thread!)}>
                    Show discussion #{check.thread}
                  </button>
                )}
                {a.historic && written && (
                  <button
                    className="text-btn"
                    title={`Open v${written}, the version this was written on`}
                    onClick={() => a.historic?.(c)}
                  >
                    <History />
                    Read it on v{written}
                  </button>
                )}
              </span>
            </div>
          )}
          {(c.body || root?.body) && (
            <Folded open={open} show={() => remember({ open: true })}>
              <Markdown source={root?.body || c.body} file={c.file} suggestion={suggestion} discussion />
            </Folded>
          )}
          {open && (finding || !!c.roles?.length || (thread && d.tracking?.original_iteration && !c.stale)) && (
            <small className="provenance">
              {finding && `${pretty(d.concern.category)} · ${Math.round(d.confidence * 100)}% model confidence`}
              {!!c.roles?.length && `${finding ? ' · f' : 'F'}ound by ${c.roles.join(', ')}`}
              {thread &&
                d.tracking?.original_iteration &&
                !c.stale &&
                `Started on v${d.tracking.original_iteration}, ${new Date(d.published_at || c.when).toLocaleString()}`}
            </small>
          )}
          {source && !mode && (
            <button
              className="text-btn came-from"
              title="The conversation this came from. Only you see it"
              onClick={() => a.converse(source)}
            >
              <Sparkles />
              <span className="crop">From “{source.name || source.question || 'a conversation'}”</span>
            </button>
          )}
          {unwritten && (
            <small className="provenance">
              {c.earlier!.length === 1
                ? 'One of your earlier drafts says this. It points at an older version.'
                : `${c.earlier!.length} of your earlier drafts say this. They point at an older version.`}
            </small>
          )}
          {mode === 'history' && (
            <div className="revisions">
              <b>Original</b>
              <Markdown source={history.original_body} file={c.file} discussion />
              {history.edits?.map((rev: any, i: number) => (
                <div key={i}>
                  <b>
                    {pretty(rev.actor)} · {ago(rev.at)}
                  </b>
                  <Markdown source={rev.body} file={c.file} discussion />
                </div>
              ))}
            </div>
          )}
          {draft && c.stale && d.operation_type === 'comment' && priority?.bucket !== 'aside' && (
            <div className="reanchor">
              <MapPin />
              {c.atOrigin ? (
                'This is the original passage. Return to the latest version to move the draft.'
              ) : c.place && !a.reanchor ? (
                <>
                  <span>
                    {c.place.same
                      ? `Its text didn’t change. It’s on ${lines(c)} now.`
                      : `Its text changed. ${lines(c)} is the closest passage.`}
                  </span>
                  <button
                    className="text-btn"
                    onClick={() =>
                      a.write('reanchor', {
                        id: c.id,
                        file: c.file,
                        start: c.start,
                        end: c.end,
                        side: 'right',
                        commit: a.view.session.iteration.source_commit,
                      })
                    }
                  >
                    {c.place.same ? 'Keep it there' : 'Move it there'}
                  </button>
                </>
              ) : a.reanchor ? (
                <button className="text-btn" onClick={() => a.reanchor?.(c)}>
                  Move it to the selected text
                </button>
              ) : (
                'To keep it, select the text it belongs to now.'
              )}
            </div>
          )}
          {thread && messages.length > 1 && (
            <button className="text-btn" onClick={() => a.setReplies(c.id, !showReplies)}>
              {showReplies
                ? 'Hide replies'
                : `Show ${messages.length - 1} ${messages.length === 2 ? 'reply' : 'replies'}`}
            </button>
          )}
          {thread &&
            showReplies &&
            messages.slice(1).map((m: any) => {
              const v = speaker(m)
              return (
                <section className={'reply' + (news?.has(m.id) ? ' new' : '')} key={m.id}>
                  <div className="byline">
                    <AuthorFace kind={v.kind} name={v.name} id={v.id} org={org} size={22} />
                    <b className="crop">{v.kind === 'you' ? 'You' : v.name}</b>
                    <time title={new Date(m.created_at).toLocaleString()}>{ago(m.created_at)}</time>
                    {news?.has(m.id) && <small className="fresh">New</small>}
                    <span className="grow" />
                    <button
                      className="small"
                      title="Show reply in Azure DevOps"
                      onClick={() => showInAzure(m.id)}
                    >
                      <ExternalLink />
                    </button>
                    {reaction(m)}
                  </div>
                  <Markdown source={m.body} file={c.file} suggestion={suggestion} discussion />
                  <button className="small" onClick={() => set('reply:' + m.id)}>
                    <Reply />
                    Reply here
                  </button>
                  <button className="small purple" onClick={() => a.ask(chatAbout(c, m))}>
                    <Sparkles />
                    Ask about reply {answers(`${c.id}:${m.id}`)}
                  </button>
                  {mode === 'reply:' + m.id && (
                    <Composer {...composer} thread={d.id} parent={m.id} about={m.body} close={() => set('')} />
                  )}
                </section>
              )
            })}
          {judgment && (
            <details className="thread-check" onClick={(e) => e.stopPropagation()}>
              <summary>
                <Sparkles /> PowerReviewer · {changedSince ? 'Thread changed' : judgmentLabel(judgment)}
              </summary>
              <small>
                Reviewed v{a.destination} · {judgment.private ? 'Private · ' : ''}
                {changedSince
                  ? 'Based on an earlier exchange'
                  : judgment.revalidated
                    ? 'Rechecked against the saved snapshot'
                    : 'AI assessment, separate from Azure status'}
              </small>
              {judgment.evidence_issue && (
                <p className="assessment-diagnostic">{evidenceProblem(judgment.evidence_issue)}</p>
              )}
              <p>
                {judgment.evidence_issue && 'Unverified assessment: '}
                {judgment.reason}
              </p>
              {judgment.evidence.map((id) => {
                const label = citationLabel(judgment, id)
                return (
                  <button
                    key={id}
                    className="text-btn"
                    title="Inspect evidence"
                    onClick={() => a.evidence(judgment.run, id, label)}
                  >
                    <Link />
                    {label}
                  </button>
                )
              })}
            </details>
          )}
          {thread && c.unread && (
            <button
              className="text-btn"
              onClick={() => a.markRead(d.id, Math.max(...messages.map((i: any) => i.id)))}
            >
              Mark replies read
            </button>
          )}
          {mode === 'edit' && (
            <Composer
              {...composer}
              value={c.body}
              id={c.id}
              approved={ready}
              close={() => set('')}
              local={local}
            />
          )}
          {mode === 'copy' && (
            <Composer
              {...composer}
              write={async (action, args) => {
                const saved = await a.write(action, args)
                if (saved && unwritten) a.drafted(c)
                return saved
              }}
              anchor={{ file: c.file, start: c.start, end: c.end, side: c.side }}
              commit={a.view.session.iteration.source_commit}
              value={c.body}
              local={local}
              close={() => set('')}
            />
          )}
          {mode === 'reply' && (
            <Composer {...composer} thread={d.id} about={messages.at(-1)?.body} close={() => set('')} />
          )}
          <div className="comment-actions">
            {draft && !local && (
              <button
                className={'small ' + (!ready ? 'green' : '')}
                disabled={(c.stale && !ready) || d.submission_in_progress}
                title={c.stale && !ready ? 'Move it to its new place first' : undefined}
                onClick={() => a.write(ready ? 'unapprove' : 'approve', { id: c.id })}
              >
                <Check />
                {ready ? 'Unapprove' : 'Approve'}
              </button>
            )}
            {draft && d.body && !d.submission_in_progress && (
              <button className="small" title="Edit wording" onClick={() => set('edit')}>
                <Pencil />
              </button>
            )}
            {draft && !ready && (
              <button
                className="small danger"
                title="Discard draft"
                onClick={() => a.write('delete', { id: c.id })}
              >
                <ArchiveX />
              </button>
            )}
            {thread && messages[0] && reaction(messages[0])}
            {thread && (
              <button className="small" onClick={() => set('reply')}>
                <Reply />
                Reply
              </button>
            )}
            {thread && (
              <label className="small status-pick" title="Propose a status change">
                <CircleCheck />
                <select
                  aria-label="Thread status"
                  value={d.status}
                  onChange={(e) => a.write('state', { thread: d.id, status: e.target.value })}
                >
                  {['active', 'pending', 'fixed', 'wont_fix', 'by_design', 'closed'].map((t) => (
                    <option key={t} value={t}>
                      {pretty(t)}
                    </option>
                  ))}
                </select>
              </label>
            )}
            {finding && !unwritten && (
              <button className="small" onClick={() => a.rate(c)}>
                Rate
              </button>
            )}
            {finding && c.draftId && (
              <button className="small" onClick={() => a.openDraft(c.draftId!)}>
                View draft
              </button>
            )}
            {finding && !c.draftId && !c.stale && (!c.private || local) && (
              <button className={'small' + (unwritten ? ' green' : '')} onClick={() => set('copy')}>
                <Pencil />
                {local ? 'Keep note' : 'Draft'}
              </button>
            )}
            {history?.original_body && (
              <button className="small" onClick={() => set(mode === 'history' ? '' : 'history')}>
                <History />
                Edited
              </button>
            )}
            <span className="grow" />
            {(c.run || finding) && (
              <button className="small purple" title="Inspect supporting evidence" onClick={() => a.proof(c)}>
                <Link />
                Evidence
              </button>
            )}
            <button
              className="small purple"
              title={answers(c.id) ? 'Continue your private conversation' : undefined}
              onClick={() => a.ask(chatAbout(c))}
            >
              <Sparkles />
              {thread ? 'Ask about thread' : 'Ask'} {answers(c.id)}
            </button>
            {priority &&
              !priority.marked &&
              !priority.until &&
              ['action', 'review'].includes(priority.bucket) && (
                <>
                  <button
                    className="small"
                    aria-label="Mark reviewed"
                    title="Mark reviewed · Hide until the discussion, relevant code or assessment changes"
                    onClick={() => a.markAttention(c.id, priority.stamp)}
                  >
                    <CheckCheck />
                  </button>
                  <Remind stamp={priority.stamp} save={(mark) => a.markAttention(c.id, mark)}>
                    <AlarmClock />
                  </Remind>
                </>
              )}
          </div>
        </>
      )}
    </article>
  )
}
