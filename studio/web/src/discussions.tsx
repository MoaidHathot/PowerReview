import { useState } from 'react'
import {
  ArchiveX,
  Check,
  CircleCheck,
  ExternalLink,
  GripVertical,
  History,
  Link,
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
} from './icons'
import { ago, external, nameOf, pretty, type Anchor, type Comment, type Chat, type View } from './api'
import { MentionInput } from './mentions'
import {
  AttentionRow,
  citationLabel,
  evidenceProblem,
  judgmentLabel,
  type Attention,
  type Judgment,
} from './attention'
import type { AttentionMark } from './layout'
import { followDrag } from './drag'
import { Markdown } from './markdown'
import { annotationTitle, lines, tone, identify, authorKind, authorKinds, AuthorFace } from './annotations'
import type { CardMemory } from './notebook'

export function commentsFor(view: View, positions?: any[], destination?: number): Comment[] {
  const s = view.session,
    me = s.local_identity?.id,
    unread = s.threads.unread || s.threads.last_deltas || {}
  const own = new Map<number, string>()
  for (const [id, d] of Object.entries<any>(s.draft_operations))
    if (d.published_thread_id && d.operation_type === 'comment') own.set(d.published_thread_id, id)
  const replies = (...keys: string[]) =>
    new Set(keys.flatMap((k) => (unread[k] || []).map((d: any) => d.thread_id)))
  const toMe = replies('reply_to_ai', 'reply_to_human'),
    any = replies('reply_to_ai', 'reply_to_human', 'reply_in_others_thread', 'new_thread_others')
  const threads: Comment[] = (positions || s.threads.items)
    .filter((t: any) => !t.is_deleted)
    .map((t: any) => {
      const first = t.comments.find((c: any) => !c.is_deleted)
      const left = t.line_start == null && t.left_line_start != null
      const mapped = t.tracking?.tracked_iteration || t.tracking?.original_iteration
      return {
        id: `thread:${t.id}`,
        kind: 'thread',
        raw: t,
        author: first?.author.name || 'Deleted',
        authorKind:
          own.has(t.id) && s.draft_operations[own.get(t.id)!]?.author === 'ai'
            ? 'reviewer'
            : identify(first, me),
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
        mine: (!!me && first?.author.id?.toLowerCase() === me.toLowerCase()) || own.has(t.id),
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
      .map(
        ([id, d]): Comment => ({
          id,
          raw: d,
          kind: 'draft',
          author: d.author_name || (d.author === 'ai' ? 'AI reviewer' : 'You'),
          ai: d.author === 'ai',
          authorKind: d.author === 'ai' ? 'reviewer' : 'you',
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
        }),
      ),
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
}) {
  const [body, set] = useState(memory?.text ?? value),
    [busy, setBusy] = useState(false),
    [preview, see] = useState(false),
    [general, setGeneral] = useState(false)
  async function save() {
    if (!body.trim() || busy) return
    setBusy(true)
    const ok = await write(id ? 'edit' : thread ? 'reply' : 'create', {
      ...(general ? {} : anchor),
      body,
      id,
      thread,
      parent,
      commit,
      from: base,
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
        <button className="text-btn" onClick={() => see(!preview)}>
          {preview ? 'Write' : 'Preview'}
        </button>
      </div>
      {hint && <small className="wait">{hint}</small>}
      {!id && !thread && !local && !anchor?.start && anchor?.file && (
        <label className="check">
          <input type="checkbox" checked={general} onChange={(e) => setGeneral(e.target.checked)} />
          General comment · no file
        </label>
      )}
      {preview ? (
        <Markdown source={body} discussion />
      ) : (
        <MentionInput
          value={body}
          save={save}
          close={close}
          change={(text) => {
            if (memory) memory.text = text
            set(text)
          }}
        />
      )}
      <div className="footer">
        <button onClick={close}>Cancel</button>
        <button className="primary" disabled={!body.trim() || busy} onClick={save}>
          {local ? 'Save note' : id ? 'Save edit' : 'Save draft'}
        </button>
      </div>
    </div>
  )
}

export type CardActions = {
  judgments: Map<number, Judgment>
  attention: Map<string, Attention>
  markAttention: (id: string, mark?: AttentionMark) => void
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
  const minimized = a.collapsed.has(c.id)
  const [mode, setMode] = useState(memory.mode || '')
  const news = c.kind === 'thread' ? a.fresh.get(c.raw.id) : undefined
  const showReplies = a.replies[c.id] ?? (inline || selected || !!c.unread || !!news?.size)
  function set(next: string) {
    if (next !== memory.mode) memory.text = undefined
    memory.mode = next
    setMode(next)
  }
  const d = c.raw,
    draft = c.kind === 'draft',
    thread = c.kind === 'thread',
    finding = c.kind === 'finding',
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
  const kind = root ? identify(root, identity) : authorKind(c)
  const author: string = root?.author.name || c.author
  const org: string | undefined = a.view.capabilities?.remote ? a.view.session.provider.organization : undefined
  const pinned = a.pinned.has(c.id)
  const judgment = thread ? a.judgments.get(d.id) : undefined
  const priority = a.attention.get(c.id)
  const changedSince =
    judgment && (!judgment.thread_version || judgment.thread_version !== a.view.thread_versions?.[d.id])
  const mappedVersion = d.tracking?.tracked_iteration || d.tracking?.original_iteration
  const status = thread
    ? pretty(c.status)
    : c.stale
      ? finding
        ? 'Earlier review'
        : d.thread_id
          ? 'Thread changed'
          : local
            ? 'File changed'
            : 'Check location'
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
  const talk = () =>
    a.ask({
      topic: c.id,
      title: thread ? 'Discussion' : c.title || `About ${c.author}’s comment`,
      comment: c,
      role: !thread && c.roles?.length ? 'origin' : undefined,
    })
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
  return (
    <article
      className={
        'comment ' +
        (news?.size ? 'has-news ' : '') +
        (selected && !a.hovered.length ? 'chosen ' : '') +
        (ready ? 'approved ' : '') +
        (c.ai ? 'machine ' : '') +
        (a.hovered.includes(c.id) ? 'linked ' : '') +
        (minimized ? ' minimized' : '')
      }
      data-comment={c.id}
      data-attention={priority?.bucket}
      data-tone={tone(c)}
      data-anchored={!!c.file}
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
        <AuthorFace
          kind={kind}
          name={author}
          id={(root ?? messages[0])?.author.id}
          org={org}
          size={minimized ? 20 : 26}
        />
        <span className="who">
          <b className="crop" title={author}>
            {author}
          </b>
          {kind !== 'person' && kind !== 'unknown' && !author.startsWith(authorKinds[kind][0]) && (
            <small className="kind">{authorKinds[kind][0]}</small>
          )}
          <time title={new Date(root?.created_at || c.when || '').toLocaleString()}>
            {ago(root?.created_at || c.when)}
          </time>
          {news?.has(messages[0]?.id) && <small className="fresh">New</small>}
        </span>
        <span className="grow" />
        {c.unread && <i className="led" title="Unread activity" aria-label="Unread activity" />}
        <span
          className="badge"
          data-status={thread ? c.status : c.stale ? 'stale' : ready ? 'approved' : 'draft'}
          title={thread ? 'Azure status at the last discussion sync' : undefined}
        >
          {status}
        </span>
        <span className="card-tools">
          {threadId && !local && !minimized && (
            <button className="icon" title="Show in Azure DevOps" onClick={() => showInAzure(messages[0]?.id)}>
              <ExternalLink />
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
          <button
            className="icon"
            title={minimized ? 'Expand comment' : 'Minimize comment'}
            onClick={() => a.minimize(c.id, !minimized)}
          >
            {minimized ? <Plus /> : <Minus />}
          </button>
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
          {inline && (
            <button className="icon" title="Collapse inline comment" onClick={() => a.inline(c)}>
              <PanelRightOpen />
            </button>
          )}
          <button title="Drag to arrange" className="drag-card" onPointerDown={begin}>
            <GripVertical />
          </button>
        </span>
      </div>
      <div className="where">
        {c.ordinal && (
          <button
            className="annotation-index"
            title={`${inline ? 'Collapse inline' : 'Show inline'} · ${annotationTitle(c)}`}
            onClick={() => a.inline(c)}
          >
            {c.ordinal}
          </button>
        )}
        <button
          className="anchor"
          title={
            c.file
              ? `${c.stale && !c.atOrigin ? 'Earlier position · ' : 'Go to '}${c.file} ${lines(c)}`
              : 'General comment'
          }
          onClick={() => (thread && c.stale && a.originalIteration(c) ? a.historic?.(c) : a.focus(c))}
        >
          <span className="crop">{c.file ? nameOf(c.file) : 'General'}</span>
          {c.start && (
            <b>
              {c.side === 'left' ? 'Old · ' : ''}
              {thread && c.stale ? `v${mappedVersion} · ` : ''}
              {lines(c)}
            </b>
          )}
        </button>
        <span className="grow" />
        {c.private && <small className="private">Private</small>}
        {history?.original_body && !minimized && (
          <button className="small" onClick={() => set(mode === 'history' ? '' : 'history')}>
            <History />
            Edited
          </button>
        )}
      </div>
      {minimized && (
        <button className="compact-thread crop" onClick={() => a.minimize(c.id, false)}>
          {root?.body || c.title || c.body}
        </button>
      )}
      {!minimized && (
        <>
          {priority && !mode && (
            <AttentionRow
              value={priority}
              like={(comment) => a.write('reaction', { thread: d.id, comment, reaction: 'like' })}
              save={(mark) => a.markAttention(c.id, mark)}
              propose={(status) => a.write('state', { thread: d.id, status })}
            />
          )}
          {finding && (
            <small>
              {pretty(d.concern.severity)} · {pretty(d.concern.category)} · {Math.round(d.confidence * 100)}%
              model confidence
            </small>
          )}
          {!!c.roles?.length && <small>Investigated by {c.roles.join(' · ')}</small>}
          {c.title && <strong className="card-title">{c.title}</strong>}
          {c.stale && !c.atOrigin && (thread || finding || d.thread_id || a.originalIteration(c)) && (
            <div className="anchor-context">
              {thread ? (
                <>
                  <b>
                    <History /> Earlier line · v{mappedVersion}
                  </b>
                  <span>
                    No confirmed position in {a.destination ? `v${a.destination}` : 'this version'}. Replies and
                    status are from the last sync.
                  </span>
                </>
              ) : finding ? (
                'This finding is from a different code comparison.'
              ) : d.thread_id ? (
                'The discussion changed since this draft was prepared. Reassess it before submission.'
              ) : null}
              {a.historic && a.originalIteration(c) && (
                <button className="text-btn" onClick={() => a.historic?.(c)}>
                  Open original iteration · v{a.originalIteration(c)}
                </button>
              )}
            </div>
          )}
          {thread && d.tracking?.original_iteration && !c.stale && (
            <small>
              v{d.tracking.original_iteration}
              {d.tracking.tracked_iteration && d.tracking.tracked_iteration !== d.tracking.original_iteration
                ? ` → v${d.tracking.tracked_iteration}`
                : ''}{' '}
              · {new Date(d.published_at || c.when).toLocaleString()}
            </small>
          )}
          {c.body && (
            <Markdown source={root?.body || c.body} file={c.file} suggestion={suggestion} discussion />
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
          {draft && c.stale && d.operation_type === 'comment' && (
            <div className="warning">
              {c.atOrigin ? (
                'Viewing the original passage. Return to latest to re-anchor this draft.'
              ) : a.reanchor ? (
                <button onClick={() => a.reanchor?.(c)}>Anchor to selected text · reset approval</button>
              ) : (
                'Select the current passage to re-anchor this draft.'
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
            messages.slice(1).map((m: any) => (
              <section className={'reply' + (news?.has(m.id) ? ' new' : '')} key={m.id}>
                <div className="byline">
                  <AuthorFace
                    kind={identify(m, identity)}
                    name={m.author.name}
                    id={m.author.id}
                    org={org}
                    size={20}
                  />
                  <b className="crop">{m.author.name}</b>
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
                <button
                  className="small purple"
                  onClick={() =>
                    a.ask({
                      topic: `${c.id}:${m.id}`,
                      title: `Reply by ${m.author.name}`,
                      comment: { ...c, body: m.body, run: undefined, finding: undefined, roles: undefined },
                      parent: m.id,
                    })
                  }
                >
                  <Sparkles />
                  Ask about reply
                </button>
                {mode === 'reply:' + m.id && (
                  <Composer memory={memory} write={a.write} thread={d.id} parent={m.id} close={() => set('')} />
                )}
              </section>
            ))}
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
          <div className="comment-actions">
            {draft && !local && (
              <button
                className={'small ' + (!ready ? 'green' : '')}
                disabled={(c.stale && !ready) || d.submission_in_progress}
                onClick={() => a.write(ready ? 'unapprove' : 'approve', { id: c.id })}
              >
                <Check />
                {ready ? 'Unapprove' : 'Approve'}
              </button>
            )}
            {draft && !ready && d.body && (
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
            {finding && (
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
              <button className="small" onClick={() => set('copy')}>
                <Pencil />
                {local ? 'Keep note' : 'Draft'}
              </button>
            )}
            {(c.run || finding) && (
              <button className="small purple" title="Inspect supporting evidence" onClick={() => a.proof(c)}>
                <Link />
                Evidence
              </button>
            )}
            <span className="grow" />
            <button className="small purple" onClick={talk}>
              <Sparkles />
              {thread ? 'Ask about thread' : 'Ask'}
            </button>
          </div>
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
              memory={memory}
              write={a.write}
              value={c.body}
              id={c.id}
              close={() => set('')}
              local={local}
            />
          )}
          {mode === 'copy' && (
            <Composer
              memory={memory}
              write={a.write}
              anchor={{ file: c.file, start: c.start, end: c.end, side: c.side }}
              commit={a.view.session.iteration.source_commit}
              value={c.body}
              local={local}
              close={() => set('')}
            />
          )}
          {mode === 'reply' && <Composer memory={memory} write={a.write} thread={d.id} close={() => set('')} />}
        </>
      )}
    </article>
  )
}
