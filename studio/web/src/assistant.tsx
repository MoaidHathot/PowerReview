import { useContext, useEffect, useLayoutEffect, useRef, useState } from 'react'
import {
  ArrowLeft,
  ArrowUp,
  Check,
  FlaskConical,
  Layers,
  Link,
  RotateCcw,
  Sparkles,
  Square,
  Wand2,
  X,
} from './icons'
import {
  api,
  nameOf,
  pretty,
  report,
  useInputs,
  useLoad,
  type Chat,
  type Profile,
  type Setup,
  type View,
} from './api'
import { AuthorFace, lines } from './annotations'
import { plain } from './changes'
import type { Write } from './discussions'
import { checkName, Exhibit, outcomeOf, type Proof, type Trial } from './evidence'
import { AiWorking } from './glyphs'
import { Markdown } from './markdown'
import { Panel } from './menu'
import { Face } from './people'
import { TalkList, Timer, type Questions, type Talk } from './questions'
import { speakerOf } from './speakers'
import { Empty, Modal } from './ui'
import { ApproveToo, Habits, Reword, WritingBox, type WritingHandle } from './writing'

type Message = {
  id: string
  speaker: string
  text: string
  at: string
  run?: string
  answer?: any
  trials?: Trial[]
  csharp_requested?: boolean
  error?: string
}
/** What was said, and which questions are still on their way. */
type Conversation = { messages: Message[]; turns: { id: string; step: string; started?: string }[] }

/** How lists name a conversation once its comment is no longer in front of the reader. */
export function talkName(chat: Pick<Chat, 'topic' | 'title' | 'comment' | 'anchor'>) {
  const c = chat.comment,
    at = c?.file ? c : chat.anchor?.file ? chat.anchor : undefined
  const place = at && [nameOf(at.file!), lines(at)].filter(Boolean).join(' ')
  if (chat.topic === 'review') return 'The whole review'
  const who = c && (c.author === 'You' ? 'your comment' : `${c.author}’s comment`)
  return (
    [who ? who[0].toUpperCase() + who.slice(1) : undefined, place].filter(Boolean).join(' · ') || chat.title
  )
}

export function Assistant({
  url,
  setup,
  chat,
  close,
  write,
  proof,
  view,
  iteration,
  questions,
  others,
  name,
  converse,
}: {
  url: string
  setup: Setup
  chat: Chat
  close: () => void
  write: Write
  proof: (p: Proof) => void
  view: View
  iteration: string
  questions: Questions
  /** Every conversation in this review. */
  others: Talk[]
  name: (talk: Talk) => string
  converse: (talk: Talk) => void
}) {
  const [conversation, set] = useState<Conversation>(),
    [input, type] = useState(() => questions.draft(url, chat.topic)),
    [sending, send] = useState(false)
  const [profile, profileSet] = useState(''),
    [agent, agentSet] = useState(chat.role || ''),
    [preview, change] = useState<string>()
  const scroller = useRef<HTMLDivElement>(null),
    prompt = useRef<HTMLDivElement>(null),
    wording = useRef<WritingHandle>(null),
    switcher = useRef<HTMLButtonElement>(null)
  const [switching, show] = useState(false)
  const c = chat.comment
  const discussion =
    c?.kind === 'thread'
      ? view.session.threads.items.find((t: any) => t.id === c.raw.id && !t.is_deleted)
      : undefined
  const exchange: any[] = discussion?.comments.filter((m: any) => !m.is_deleted) ?? []
  const [focusId, focus] = useState(chat.parent)
  const target = exchange.find((m) => m.id === focusId)
  const quoted = target ?? exchange.at(-1)
  const me = view.session.local_identity,
    org = view.capabilities?.remote ? view.session.provider.organization : undefined
  const speaker = quoted && speakerOf(quoted, me?.id)
  const missing = c?.kind === 'thread' && (!exchange.length || (!!focusId && !target))
  const threadScope = chat.destination || view.session.iteration.id
  const codeChanged = !!chat.commit && !chat.historical && chat.commit !== view.session.iteration.source_commit
  const original = discussion ? undefined : c
  const [trial, setTrial] = useState('auto')
  const base = profile || original?.profile || setup.default_profile
  const reviewSetup = useLoad(() => api<Profile>('review_setup', { url, profile: base }), [url, base, setup])
  const selected = reviewSetup.value ?? setup.profiles.find((p) => p.name === base)
  const roles = Array.from(new Set([...(selected?.agents || []), ...(original?.roles || [])])).filter(
    (r) => r !== 'default',
  )
  const actor = agent === 'origin' ? original?.roles?.[0] || 'ask' : agent || 'ask'
  const checks = selected?.experiment_roles.includes(actor) ? (selected.checks ?? []) : []
  const topic = chat.topic
  const talk = questions.find(url, topic)
  useEffect(() => questions.keep(url, topic, input), [url, topic, input])
  const { messages = [], turns = [] } = conversation ?? {}
  // The shared list notices every change. What was said is only read again then.
  useInputs(
    (current) => {
      api<Conversation>('conversation', { url, topic })
        .then((v) => current() && set(v))
        .catch(report)
    },
    [url, topic, talk?.at, talk?.answers, talk?.error, talk?.state, talk?.started, talk?.waiting],
  )
  /** What an AI that helps with the wording gets to know. */
  const about = { file: c?.file ?? chat.anchor?.file, code: chat.anchor?.text?.slice(0, 3000) }
  const startTyping = () => prompt.current?.querySelector('textarea')?.focus()
  useEffect(() => {
    startTyping()
    const read = () => questions.read(url, topic)
    read()
    window.addEventListener('focus', read)
    return () => {
      window.removeEventListener('focus', read)
      questions.read()
    }
  }, [url, topic])
  /** The reader is at the end and wants to stay there. */
  const atEnd = useRef(true)
  useLayoutEffect(() => {
    const node = scroller.current
    if (!node) return
    let last = node.scrollTop
    const follow = () => {
      if (atEnd.current) node.scrollTop = node.scrollHeight
    }
    const scroll = () => {
      // Text that is still being rendered moves the end away. Only scrolling back means leaving it.
      if (node.scrollHeight - node.clientHeight - node.scrollTop < 5) atEnd.current = true
      else if (node.scrollTop < last) atEnd.current = false
      last = node.scrollTop
    }
    // Markdown and evidence receipts finish rendering after a turn arrives.
    // Keep the latest answer visible, unless the reader is looking at an earlier one.
    follow()
    const observer = new ResizeObserver(follow)
    observer.observe(node)
    for (const child of node.children) observer.observe(child)
    node.addEventListener('scroll', scroll)
    return () => {
      observer.disconnect()
      node.removeEventListener('scroll', scroll)
    }
  }, [messages, turns.length])
  async function ask(again?: Message) {
    const question = (again?.text ?? input).trim()
    if (!question || sending || missing || codeChanged) return
    send(true)
    if (!again) atEnd.current = true
    try {
      set(
        await api<Conversation>('ask', {
          url,
          topic,
          question,
          again: again?.id,
          title: talkName(chat),
          place: {
            title: chat.title,
            anchor: chat.anchor,
            role: chat.role,
            parent: focusId,
            commit: chat.commit,
            basis: chat.basis,
            destination: chat.destination,
            historical: chat.historical,
            version: view.session.iteration.id || undefined,
            run: c?.run ?? chat.run,
            finding: c?.finding ?? chat.finding,
          },
          profile: profile || undefined,
          agent: agent || undefined,
          selection: chat.anchor && {
            resource: chat.anchor.file,
            start: chat.anchor.start,
            end: chat.anchor.end,
            aspect: chat.anchor.side,
          },
          text: chat.anchor?.text,
          run: discussion ? undefined : (c?.run ?? chat.run),
          finding: discussion ? undefined : (c?.finding ?? chat.finding),
          focus_comment: discussion ? (focusId ?? 0) : undefined,
          request_check: !!checks.length && trial === 'test',
          disable_checks: trial === 'off',
          from: chat.basis,
          to: chat.destination,
          source: chat.commit,
          iteration,
        }),
      )
      // Asking again leaves whatever is being written alone.
      type((draft) => (draft.trim() === question ? '' : draft))
      if (trial === 'test') setTrial('auto')
      await questions.refresh()
    } catch (e) {
      report(e)
    } finally {
      send(false)
    }
  }
  const stop = (id: string) =>
    api<Conversation>('stop', { url, topic, id }).then(set).then(questions.refresh).catch(report)
  /** A draft of one's own can take the new words. Anything else gets a comment or a reply. */
  const own =
    c?.kind === 'draft' &&
    ['draft', 'pending'].includes(c.status) &&
    c.raw.body &&
    !c.raw.submission_in_progress
  const habits = useContext(Habits)
  const [choice, approveToo] = useState<boolean>(),
    approve = !view.document && (choice ?? ((own && c.status === 'pending') || habits.settings.approve_on_save))
  async function apply() {
    if (own) {
      if (await write('edit', { id: c.id, body: preview, approve })) change(undefined)
    } else if (c?.kind === 'thread') {
      if (await write('reply', { thread: c.raw.id, parent: focusId, body: preview, approve })) change(undefined)
    } else if (
      await write('create', {
        ...chat.anchor,
        file: chat.anchor?.file || c?.file || '',
        start: chat.anchor?.start || c?.start,
        end: chat.anchor?.end || c?.end,
        side: chat.anchor?.side || c?.side || 'right',
        body: preview,
        commit: chat.commit,
        from: chat.basis,
        approve,
      })
    )
      change(undefined)
  }
  /** Where a question stands. An answer always follows its own question. */
  function afterwards(m: Message, i: number) {
    if (m.speaker !== 'You') return null
    const turn = turns.find((t) => t.id === m.id)
    if (turn?.started)
      return (
        <div className="message pending" role="status">
          <div className="byline">
            <span className="face" data-kind="ai" style={{ width: 22, height: 22 }}>
              <AiWorking size={14} />
            </span>
            <b>{(talk?.state === 'working' && talk.step) || turn.step}</b>
            <Timer since={turn.started} />
            <span className="grow" />
            <button className="small" onClick={() => stop(m.id)}>
              <Square />
              Stop
            </button>
          </div>
        </div>
      )
    if (turn)
      return (
        <div className="in-line">
          {turns.some((t) => t.started) ? 'Next in line' : 'Waits for a free agent'}
          <button className="text-btn" onClick={() => stop(m.id)}>
            <X />
            Take it back
          </button>
        </div>
      )
    const next = messages[i + 1]
    if ((next && next.speaker !== 'You') || (next && !m.error)) return null
    return (
      <div className="warning unanswered">
        {m.error || 'No answer to this yet.'}
        <button className="outline" disabled={sending || missing || codeChanged} onClick={() => ask(m)}>
          <RotateCcw />
          Try again
        </button>
      </div>
    )
  }
  const rest = others.filter((t) => t.topic !== topic),
    news = rest.filter((t) => t.state || t.unseen).length
  // Without a conversation about the whole review, this is where all the others are found.
  const home = topic === 'review' && !!conversation && !messages.length && !!rest.length
  return (
    <div className="assistant">
      <div className="section-heading">
        <button className="icon" title="Back to discussions" onClick={close}>
          <ArrowLeft />
        </button>
        <b>Private conversation</b>
        <span className="grow" />
        {!!rest.length && !home && (
          <button
            ref={switcher}
            className="text-btn switcher"
            data-news={news > 0 || undefined}
            aria-expanded={switching}
            title="Your other conversations in this review"
            onClick={() => show(!switching)}
          >
            <Layers />
            {rest.length} {rest.length === 1 ? 'other' : 'others'}
          </button>
        )}
        {switching && (
          <Panel anchor={switcher} close={() => show(false)} label="Conversations" className="tray" align="end">
            <TalkList
              talks={others}
              current={topic}
              name={name}
              refresh={questions.refresh}
              open={(t) => {
                show(false)
                if (t.topic !== topic) converse(t)
              }}
            />
          </Panel>
        )}
      </div>
      <div className="chat-focus">
        {discussion ? (
          <>
            <div className="thread-context-title">
              <b>
                {target ? (target === exchange[0] ? 'Opening comment' : 'Reply in focus') : 'Whole discussion'}
              </b>
              <span className="grow" />
              <span className={'badge ' + (discussion.status === 'fixed' ? 'teal' : '')}>
                {pretty(discussion.status)}
              </span>
            </div>
            <small>
              {c?.file ? `${nameOf(c.file)} · ` : ''}Code v{threadScope} · {exchange.length}{' '}
              {exchange.length === 1 ? 'message' : 'messages'}
              {c?.stale ? ' · Earlier line' : ''}
            </small>
            {exchange.length > 1 && target !== exchange[0] && (
              <span className="thread-opening" title={exchange[0].body}>
                Concern · {plain(exchange[0].body)}
              </span>
            )}
            {speaker && (
              <div className="byline">
                <AuthorFace kind={speaker.kind} name={speaker.name} id={speaker.id} org={org} size={20} />
                <b>{speaker.name}</b>
                {!target && exchange.length > 1 && <small>Latest reply</small>}
              </div>
            )}
            <blockquote>{plain(quoted?.body ?? '')}</blockquote>
            <details className="thread-transcript">
              <summary>Review context & choose focus</summary>
              <p>
                Includes the opening concern, replies, status and selected code version. Long conversations
                prioritize the opening, focus and latest reply.
              </p>
              <button aria-pressed={!focusId} onClick={() => focus(undefined)}>
                Whole discussion
              </button>
              {exchange.map((m, i) => (
                <section key={m.id}>
                  <button aria-pressed={m.id === focusId} onClick={() => focus(m.id)}>
                    {i === 0 ? 'Opening comment' : `Reply ${i}`} · {m.author.name}
                  </button>
                  <Markdown source={m.body} file={c?.file} discussion />
                </section>
              ))}
            </details>
          </>
        ) : (
          <>
            <span>{chat.title}</span>
            {c?.run ? (
              <small>Using original snapshot · {c.profile || 'PowerReviewer'}</small>
            ) : (
              c?.ai && <small>Discussing an external draft with PowerReviewer</small>
            )}
            {chat.anchor?.file && (
              <small>
                {nameOf(chat.anchor.file)} · {chat.anchor.start}–{chat.anchor.end}
              </small>
            )}
            {(chat.anchor?.text || c?.body) && <blockquote>{chat.anchor?.text || c?.body}</blockquote>}
          </>
        )}
      </div>
      <div className="conversation" ref={scroller}>
        {missing || codeChanged ? (
          <div className="warning">
            {missing ? 'The selected message is no longer available.' : 'The displayed code changed.'} Reopen
            the discussion to ask with fresh context.
          </div>
        ) : !conversation ? null : discussion && !messages.length ? (
          <div className="question-ideas">
            <small>Start with a question</small>
            {[
              'Does the code address the concern?',
              'Check the latest reply against the diff.',
              'Suggest a concise follow-up reply.',
            ]
              .filter((_, i) => i !== 1 || exchange.length > 1)
              .map((idea, i) => (
                <button
                  key={idea}
                  onClick={() => {
                    type(
                      i === 0
                        ? 'Check the original concern against the replies and this version of the code. What is fixed, what remains, and what evidence supports that?'
                        : idea,
                    )
                    startTyping()
                  }}
                >
                  {idea}
                </button>
              ))}
          </div>
        ) : home ? (
          <section className="ask-home">
            <h3>Your conversations here</h3>
            <TalkList talks={rest} name={name} refresh={questions.refresh} open={converse} />
          </section>
        ) : (
          !messages.length && (
            <Empty icon={Sparkles} title="A second pair of eyes.">
              Ask about a decision, request another pass or have an agent try an experiment. Keep reading
              meanwhile: the answer finds you.
            </Empty>
          )
        )}
        {messages.map((m, i) => {
          // A check has its own receipt, unless the agent has something to say about it.
          const shown = (ref: any) =>
            !m.trials?.some(
              (check) =>
                check.evidence === ref.evidence &&
                checkName(check.recipe).toLowerCase() === ref.label.toLowerCase(),
            )
          const cited = m.answer?.citations?.filter(shown) ?? [],
            read = m.answer?.also_read?.filter(shown) ?? []
          const reference = (ref: any, j: number) => (
            <button
              key={j}
              className="citation"
              title={ref.locator || ref.label}
              onClick={() => proof({ run: m.run!, evidence: ref.evidence, locator: ref.locator })}
            >
              <Link />
              {ref.label}
            </button>
          )
          return (
            <div key={m.id}>
              <div className={'message ' + (m.speaker === 'You' ? 'me' : '')}>
                <div className="byline">
                  {m.speaker === 'You' ? (
                    <Face size={22} name={me?.display_name || 'You'} id={me?.id} org={org} />
                  ) : (
                    <Face size={22} kind="ai" name={m.speaker} />
                  )}
                  <b>{m.speaker}</b>
                  <small>
                    {m.at && new Date(m.at).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}
                  </small>
                </div>
                <Markdown source={m.text} />
                {m.trials?.map((check) => {
                  const { word, tone, why } = outcomeOf(check)
                  return (
                    <button
                      className="trial-receipt"
                      data-tone={tone}
                      key={check.evidence}
                      title={why || 'See the program and what it printed'}
                      onClick={() => proof({ run: m.run!, evidence: check.evidence })}
                    >
                      <FlaskConical />
                      {checkName(check.recipe)} · <b>{word}</b>
                      <span>{check.succeeded ? 'See it' : 'See why'}</span>
                    </button>
                  )
                })}
                {m.csharp_requested && !m.trials?.some((check) => check.recipe.startsWith('scratch:')) && (
                  <small className="red">No check was recorded for this answer.</small>
                )}
                {m.answer?.contributors?.length > 1 && (
                  <small>Consulted {m.answer.contributors.join(', ')}</small>
                )}
                {m.answer?.exhibits?.map((ex: any, j: number) => <Exhibit key={j} data={ex} />)}
                {!!cited.length && <div className="cite-list">{cited.map(reference)}</div>}
                {!!read.length && (
                  <details className="also-read">
                    <summary>
                      Also read {read.length} {cited.length ? 'more' : read.length === 1 ? 'source' : 'sources'}
                    </summary>
                    <div className="cite-list">{read.map(reference)}</div>
                  </details>
                )}
                {m.answer?.proposed_body && (
                  <button className="outline" onClick={() => change(m.answer.proposed_body)}>
                    <Wand2 />
                    Preview wording
                  </button>
                )}
              </div>
              {afterwards(m, i)}
            </div>
          )
        })}
      </div>
      <div className="chat-compose">
        <div className="chat-controls">
          {setup.profiles.length > 1 && (
            <select
              aria-label="Conversation profile"
              value={base}
              onChange={(e) => {
                profileSet(e.target.value)
                agentSet('')
                setTrial('auto')
              }}
            >
              {setup.profiles.map((p) => (
                <option key={p.name}>{p.name}</option>
              ))}
            </select>
          )}
          <select aria-label="Responding agent" value={agent} onChange={(e) => agentSet(e.target.value)}>
            <option value="">PowerReviewer</option>
            {!!original?.roles?.length && <option value="origin">Original · {original.roles[0]}</option>}
            {roles.map((r) => (
              <option key={r}>{r}</option>
            ))}
          </select>
          {!!checks.length && (
            <select
              aria-label="Checks"
              title={`The agent can write a small ${checks.join(', ')} program and run it to test a claim. Windows keeps it from changing anything outside its own folder.`}
              value={trial}
              onChange={(e) => setTrial(e.target.value)}
            >
              <option value="auto">Checks · Auto</option>
              <option value="test">Run a check</option>
              <option value="off">Checks · Off</option>
            </select>
          )}
        </div>
        {!!checks.length && trial === 'test' && (
          <small>
            The next answer has to test its claim in {checks.join(', ').replace(/, ([^,]*)$/, ' or $1')}.
          </small>
        )}
        {!!selected?.rules.length && <small>Rules · {selected.rules.join(' → ')}</small>}
        <div className="prompt" ref={prompt}>
          <WritingBox
            label="Your question"
            rows={3}
            people={false}
            placeholder={
              turns.length ? 'Ask the next question. It waits its turn.' : 'Ask anything about this review…'
            }
            file={c?.file ?? chat.anchor?.file}
            near={chat.anchor?.text}
            value={input}
            change={type}
            keys={(e) => {
              if (e.key === 'Enter' && !e.shiftKey) {
                e.preventDefault()
                void ask()
              }
            }}
          />
          <button
            title="Send"
            className="primary"
            disabled={!input.trim() || sending || missing || codeChanged}
            onClick={() => ask()}
          >
            <ArrowUp />
          </button>
        </div>
        <small>
          {turns.length
            ? 'Keep reading. You’ll see when it’s answered.'
            : 'Enter to send · Shift + Enter for a new line'}
        </small>
      </div>
      {preview !== undefined ? (
        <Modal title="Review proposed wording" close={() => change(undefined)}>
          <div className="prompt">
            <WritingBox
              box={wording}
              label="Comment text"
              rows={7}
              focus
              file={c?.file ?? chat.anchor?.file}
              near={chat.anchor?.text}
              context={about}
              value={preview}
              change={change}
            >
              {(state) => <Reword {...state} box={wording} context={about} />}
            </WritingBox>
          </div>
          {c?.private && (
            <p className="warning">Based on private evidence. Keep this wording in your conversation.</p>
          )}
          <div className="footer">
            {!view.document && (
              <ApproveToo
                checked={approve}
                change={(on) => {
                  approveToo(on)
                  if (!own) habits.change({ approve_on_save: on })
                }}
              />
            )}
            <span className="grow" />
            <button onClick={() => change(undefined)}>Cancel</button>
            <button
              className="primary"
              onClick={apply}
              disabled={
                !preview?.trim() ||
                (!!c?.stale && c.kind !== 'thread') ||
                missing ||
                !!c?.private ||
                chat.historical ||
                chat.commit !== view.session.iteration.source_commit
              }
            >
              <Check />
              {own
                ? c.status === 'pending'
                  ? 'Apply to comment'
                  : 'Apply to draft'
                : c?.kind === 'thread'
                  ? 'Draft reply'
                  : view.document
                    ? 'Keep note'
                    : approve
                      ? 'Save & approve'
                      : 'Save as draft'}
            </button>
          </div>
        </Modal>
      ) : null}
    </div>
  )
}
