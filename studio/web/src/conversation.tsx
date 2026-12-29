import { useContext, useEffect, useLayoutEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { AgentFace, thinking, whoIs, type Agent, type Thinking } from './agents'
import {
  api,
  nameOf,
  notify,
  pretty,
  report,
  useInputs,
  useLoad,
  type Anchor,
  type Chat,
  type Profile,
  type Setup,
  type View,
} from './api'
import { AuthorFace, lines, relocate } from './annotations'
import { AskBox, Thumb, type Attached, type Inquiry, type Who } from './ask-box'
import { plain } from './changes'
import { copyText } from './clipboard'
import type { Write } from './discussions'
import {
  beginPen,
  Conclude,
  DraftPanel,
  dropPen,
  Outcome,
  PenStrips,
  type Drafting,
  type Target,
} from './drafting'
import { checkName, CodeLines, outcomeOf, type Proof, type Trial } from './evidence'
import { Figure, type FigureData } from './figures'
import {
  BookOpenText,
  Check,
  ChevronDown,
  CheckCheck,
  CircleHelp,
  Copy,
  Ellipsis,
  FileCode2,
  Flag,
  FlaskConical,
  Globe,
  History,
  Link,
  MessageSquarePlus,
  Package,
  Paperclip,
  Pencil,
  PenLine,
  Pin,
  PinOff,
  RotateCcw,
  Search,
  Split,
  Square,
  Swords,
  Trash2,
  Wand2,
  X,
} from './icons'
import { Markdown } from './markdown'
import { Menu } from './menu'
import { Face } from './people'
import { deskUrl, Timer, type Questions, type Sees } from './questions'
import { speakerOf } from './speakers'
import { Modal } from './ui'
import { ApproveToo, Habits, Reword, WritingBox, type WritingHandle } from './writing'

type Ref = { evidence: string; label: string; locator?: string | null }
type Consultation = {
  role: string
  name: string
  task: string
  text: string
  citations: Ref[]
  problem?: string | null
  exhibits?: FigureData[] | null
  seconds: number
}
export type Answer = {
  text: string
  proposed_body?: string | null
  citations: Ref[]
  exhibits: FigureData[]
  contributors: string[]
  also_read?: Ref[] | null
  team?: Consultation[] | null
  inquiry?: Inquiry | null
  memory?: string[] | null
}
export type Message = {
  id: string
  speaker: string
  text: string
  at: string
  run?: string | null
  answer?: Answer | null
  trials?: Trial[] | null
  csharp_requested?: boolean
  error?: string | null
  role?: string | null
  to?: string | null
  mode?: Thinking | null
  shown?: string[] | null
  attachments?: Attached[] | null
  model?: string | null
  effort?: string | null
  version?: string | null
  seconds?: number | null
  resolved?: 'answered' | 'dismissed' | null
}
type Beat = { kind: string; text: string; at: string }
type Lane = {
  id: string
  role: string
  name: string
  task?: string | null
  step: string
  started: string
  ended?: string | null
  beats: Beat[]
}
type Turn = { id: string; step: string; started?: string | null; lanes?: Lane[] }
/** What was said, which questions are still on their way, and what everybody agreed on so far. */
type State = { messages: Message[]; turns: Turn[]; memory: string[]; unsent?: string | null }

/** Where a conversation is on screen. */
export type Frame = 'docked' | 'floating' | 'expanded' | 'page'

const long = (seconds: number) =>
  seconds < 60
    ? `${Math.max(1, Math.round(seconds))} s`
    : `${Math.floor(seconds / 60)} min ${Math.round(seconds % 60)} s`
const signs: Record<string, any> = {
  code: FileCode2,
  search: Search,
  check: FlaskConical,
  research: Globe,
  package: Package,
  file: Paperclip,
  review: History,
}
/** Taking over is worth a word. Whoever takes the other side gets a different one. */
const handover = (role: string, name: string, before: boolean) =>
  role === 'challenger' ? `${name} takes the other side` : before ? `Back to ${name}` : `${name} takes over`

export function asMarkdown(title: string, messages: Message[]) {
  return [
    `# ${title}`,
    ...messages.map((m) => {
      const who = m.speaker + (m.to && m.to !== 'auto' ? ` → ${m.to}` : ''),
        team = m.answer?.team?.map((t) =>
          `> **${t.name}** on “${t.task}”: ${t.text || t.problem}`.replace(/\n/g, '\n> '),
        )
      return [`**${who}** · ${new Date(m.at).toLocaleString()}`, m.text, ...(team ?? [])].join('\n\n')
    }),
  ].join('\n\n---\n\n')
}

/** Ways to begin. What the user has to fill in is marked with an ellipsis. */
const openers: Record<'desk' | 'review' | 'passage', Record<Thinking, [string, string][]>> = {
  desk: {
    explore: [
      [
        'Weigh two designs',
        'I’m torn between two designs: … Which one would you take, and what would change your mind?',
      ],
      [
        'Talk me out of a rewrite',
        'I want to rewrite … because it hurts. Talk me out of it, or make the case better than I can.',
      ],
      ['Find prior art', 'Who has solved … before, and what did they regret?'],
    ],
    investigate: [
      ['What changed in an SDK?', 'What changed in … between the last two versions, and what breaks?'],
      [
        'How does this API really behave?',
        'What does … do when it fails? Quote the documentation, and test it if that settles it.',
      ],
      [
        'Explain it with a picture',
        'Explain … to somebody new to it. Draw what is easier to see than to read.',
      ],
    ],
    challenge: [
      ['Here is my plan. Break it.', 'My plan: … What breaks first?'],
      ['Rehearse a hard review', 'You are the reviewer who doesn’t like this design: … What do you ask me?'],
    ],
  },
  review: {
    explore: [
      ['How else could this be built?', 'How else could this change be built, and what would each way cost?'],
      [
        'What does it make harder?',
        'What does this change make easier a year from now, and what does it make harder?',
      ],
    ],
    investigate: [
      [
        'Where is the riskiest line?',
        'Where is the riskiest part of this change, and what would show that it goes wrong?',
      ],
      ['What isn’t covered by a test?', 'Which behavior of this change isn’t covered by a test?'],
      ['Walk me through it', 'Walk me through this change in the order that makes it easiest to understand.'],
    ],
    challenge: [
      ['What did nobody think of?', 'What did the author and the reviewers not think of?'],
      ['Argue against merging it', 'Make the strongest honest case for not merging this.'],
    ],
  },
  passage: {
    explore: [
      ['How else could this be written?', 'How else could this be written, and which way would you take?'],
      [
        'Is this the right place for it?',
        'Is this the right place for this code, or does it belong somewhere else?',
      ],
    ],
    investigate: [
      ['Is this correct?', 'Is this correct? Look at who calls it and what they expect.'],
      ['What breaks if I change it?', 'Who depends on this, and what breaks if it changes?'],
      ['Explain it', 'Explain what this does and why it is needed.'],
    ],
    challenge: [
      ['Find an input that breaks it', 'Find an input or a situation that breaks this.'],
      ['Is it needed at all?', 'What if this code didn’t exist? Make the case.'],
    ],
  },
}

function References({ items, open }: { items: Ref[]; open: (r: Ref) => void }) {
  return (
    <div className="cite-list">
      {items.map((r, i) => (
        <button key={i} className="citation" title={r.locator || r.label} onClick={() => open(r)}>
          <Link />
          {r.label}
        </button>
      ))}
    </div>
  )
}

/** What another agent added. It branches off before the answer and joins it again. */
function Opinion({ item, open }: { item: Consultation; open: (r: Ref) => void }) {
  return (
    <details className="lane" data-state={item.problem ? 'failed' : 'done'}>
      <summary title={item.task}>
        <AgentFace role={item.role} name={item.name} size={20} />
        <b>{item.name}</b>
        <span className="crop">{item.problem ? 'had nothing to say' : plain(item.task.split('\n')[0])}</span>
        <small>{long(item.seconds)}</small>
        <ChevronDown />
      </summary>
      <div className="lane-body">
        <blockquote>{item.task}</blockquote>
        {item.problem ? <p className="red">{item.problem}</p> : <Markdown source={item.text} discussion />}
        {item.exhibits?.map((f, i) => (
          <Figure key={i} figure={f} proof={(evidence) => open({ evidence, label: f.title })} />
        ))}
        {!!item.citations.length && <References items={item.citations} open={open} />}
      </div>
    </details>
  )
}

function Trail({ beats }: { beats: Beat[] }) {
  return (
    <ul className="beats">
      {beats.map((b, i) => {
        const Icon = signs[b.kind] ?? BookOpenText
        return (
          <li key={i}>
            <Icon />
            <span className="crop">{b.text}</span>
          </li>
        )
      })}
    </ul>
  )
}
/** An answer in the making: what each agent has done, and what it is doing now. */
function Working({
  turn,
  step,
  agents,
  stop,
}: {
  turn: Turn
  step?: string
  agents: Agent[]
  stop: () => void
}) {
  const [lead, ...helpers] = turn.lanes ?? []
  const [all, show] = useState(false)
  const beats = lead?.beats ?? [],
    who = whoIs(agents, lead?.name ?? 'PowerReviewer', lead?.role)
  return (
    <>
      {!!helpers.length && (
        <div className="lanes" data-open={helpers.some((h) => !h.ended) || undefined}>
          {helpers.map((h) => (
            <div className="lane" key={h.id} data-state={h.ended ? 'done' : 'working'} title={h.task ?? ''}>
              <div className="lane-head">
                <AgentFace role={h.role} name={h.name} size={20} busy={!h.ended} />
                <b>{h.name}</b>
                <span className="crop">{h.ended ? plain((h.task ?? '').split('\n')[0]) : h.step}</span>
                {h.ended ? <Check /> : <Timer since={h.started} />}
              </div>
              {!h.ended && !!h.beats.length && <Trail beats={h.beats.slice(-2)} />}
            </div>
          ))}
        </div>
      )}
      <div className="turn agent" data-last>
        <AgentFace role={who.role} name={who.name} size={28} busy />
        <div className="message pending" role="status">
          <div className="byline">
            <b>{who.name}</b>
            <span className="crop doing">{step || turn.step}</span>
            <Timer since={turn.started!} />
            <span className="grow" />
            <button className="small" onClick={stop}>
              <Square />
              Stop
            </button>
          </div>
          {beats.length > 3 && (
            <button className="text-btn" onClick={() => show(!all)}>
              {all ? 'Show less' : `${beats.length - 3} earlier steps`}
            </button>
          )}
          {!!beats.length && <Trail beats={all ? beats : beats.slice(-3)} />}
        </div>
      </div>
    </>
  )
}

/** What the conversation has established. The agents keep it, and whoever knows better corrects it. */
function Memory({ points, change }: { points: string[]; change: (points: string[]) => void }) {
  const [adding, add] = useState('')
  return (
    <section className="memory" aria-label="What we know">
      <h4>
        What we know
        <small title="The agents keep this list and read it before they answer. Correct it, and they go by your version.">
          <CircleHelp />
        </small>
      </h4>
      <ul>
        {points.map((p) => (
          <li key={p}>
            <span>{p}</span>
            <button
              className="icon"
              title="That's not so"
              onClick={() => change(points.filter((x) => x !== p))}
            >
              <X />
            </button>
          </li>
        ))}
      </ul>
      {!points.length && <p className="quiet">Nothing is settled yet.</p>}
      <form
        onSubmit={(e) => {
          e.preventDefault()
          if (adding.trim()) change([...points, adding.trim()])
          add('')
        }}
      >
        <input
          aria-label="Something the agents should know"
          placeholder="Something they should know…"
          maxLength={300}
          value={adding}
          onChange={(e) => add(e.target.value)}
        />
      </form>
    </section>
  )
}

/** The comment, discussion or passage a conversation is about, at the root of everything said in it. */
function Origin({
  chat,
  view,
  exchange,
  target,
  focusId,
  focus,
  version,
  status,
  org,
  me,
}: {
  chat: Chat
  view?: View
  exchange: any[]
  target?: any
  focusId?: number
  focus: (id?: number) => void
  version?: number
  /** How the discussion stands now. */
  status: string
  org?: string
  me?: any
}) {
  const c = chat.comment,
    discussion = exchange.length > 0,
    quoted = target ?? exchange.at(-1),
    speaker = quoted && speakerOf(quoted, me?.id)
  const passage = useMemo(() => {
    const text = chat.anchor?.text
      ?.replace(/\r?\n$/, '')
      .split(/\r?\n/)
      .slice(0, 40)
    if (!text) return
    // In the middle of a file everything is indented. Here that would only push it out of sight.
    const deep = Math.min(...text.filter((l) => l.trim()).map((l) => /^[ \t]*/.exec(l)![0].length)),
      first = chat.anchor!.start
    return text.map((l, i) => ({
      text: Number.isFinite(deep) ? l.slice(deep) : l,
      now: first ? String(first + i) : '',
    }))
  }, [chat.anchor])
  if (!discussion && !c && !passage) return null
  return (
    <div className="chat-focus">
      {discussion ? (
        <>
          <div className="thread-context-title">
            <b>
              {target ? (target === exchange[0] ? 'Opening comment' : 'Reply in focus') : 'Whole discussion'}
            </b>
            <span className="grow" />
            <span className={'badge ' + (status === 'fixed' ? 'teal' : '')}>{pretty(status)}</span>
          </div>
          <small>
            Code v{version} · {exchange.length} {exchange.length === 1 ? 'message' : 'messages'}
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
      ) : c ? (
        <>
          <span>{chat.title}</span>
          {c.run ? (
            <small>Using original snapshot · {c.profile || 'PowerReviewer'}</small>
          ) : (
            c.ai && <small>Discussing an external draft with PowerReviewer</small>
          )}
          {c.body && <blockquote>{c.body}</blockquote>}
        </>
      ) : view?.document || chat.anchor?.origin === 'preview' ? (
        <blockquote>{chat.anchor!.text}</blockquote>
      ) : (
        <CodeLines lines={passage!} file={chat.anchor!.file} />
      )}
    </div>
  )
}

/** What an agent needs to know. It hangs from its answer like a slip to tear off and send back. */
function Slip({
  asks,
  speaker,
  later,
  blocked,
  answer,
  settle,
}: {
  asks: Inquiry
  speaker: string
  later?: boolean
  blocked: boolean
  answer: (text: string) => void
  /** Never mind, or later. */
  settle: (how: 'dismiss' | 'later' | 'now') => void
}) {
  return (
    <section className="asks-you" data-later={later || undefined} aria-label={`${speaker} asks you`}>
      <div className="byline">
        <b>{later ? `${speaker} still wants to know` : `${speaker} asks you`}</b>
        <span className="grow" />
        <button
          className="text-btn"
          title={later ? 'Show it again' : 'It stays here, but stops calling for you'}
          onClick={() => settle(later ? 'now' : 'later')}
        >
          {later ? 'Show' : 'Later'}
        </button>
        <button
          className="icon"
          title="Never mind. The agent goes on without it"
          onClick={() => settle('dismiss')}
        >
          <X />
        </button>
      </div>
      <p>{asks.question}</p>
      {!later && asks.why && <small>{asks.why}</small>}
      {!later && !!asks.options?.length && (
        <div className="options">
          {asks.options.map((o, i) => (
            <button key={o} disabled={blocked} title={`Alt+${i + 1}`} onClick={() => answer(o)}>
              <kbd>{i + 1}</kbd>
              {o}
            </button>
          ))}
        </div>
      )}
    </section>
  )
}

/** The words somebody selected in an answer. */
function markedIn(turn: Element | null) {
  const s = document.getSelection()
  return s && !s.isCollapsed && turn?.contains(s.anchorNode) && turn.contains(s.focusNode)
    ? s.toString().trim()
    : ''
}

/** Rename a conversation in place. An agent proposes its first name. */
function NameBox({
  value,
  otherwise,
  save,
  close,
}: {
  value?: string
  otherwise: string
  save: (name: string) => void
  close: () => void
}) {
  const [text, edit] = useState(value ?? '')
  const done = () => {
    if (text.trim() !== (value ?? '')) save(text.trim())
    close()
  }
  return (
    <input
      className="talk-name"
      aria-label="Name of this conversation"
      autoFocus
      maxLength={100}
      placeholder={otherwise}
      value={text}
      onChange={(e) => edit(e.target.value)}
      onBlur={done}
      onKeyDown={(e) => {
        if (e.key === 'Enter') done()
        if (e.key === 'Escape') {
          e.preventDefault()
          e.stopPropagation()
          close()
        }
      }}
    />
  )
}

export function Conversation({
  url,
  setup,
  chat,
  view,
  write,
  proof,
  iteration,
  questions,
  place,
  frame,
  tools,
  go,
  converse,
  another,
  gone,
  drafting,
  idle,
}: {
  url: string
  setup: Setup
  chat: Chat
  /** The review it belongs to. Conversations on the desk have none. */
  view?: View
  write?: Write
  proof: (p: Proof) => void
  iteration?: string
  questions: Questions
  /** The place it is about, in a few words. */
  place: string
  frame: Frame
  /** What the frame around it can do. */
  tools?: ReactNode
  /** Show the place in the code. */
  go?: () => void
  /** Go on with another conversation of this review. */
  converse: (topic: string) => void
  /** Start another one about the same place. */
  another?: () => void
  /** It was deleted. */
  gone: () => void
  /** What it takes to write a comment from what was said. Without a review there is nowhere to put one. */
  drafting?: Drafting
  /** What else is there, as long as nothing was said here. */
  idle?: ReactNode
}) {
  const topic = chat.topic,
    talk = questions.find(url, topic),
    desk = url === deskUrl,
    agents = setup.agents,
    kept = questions.left(url, topic)
  const [state, set] = useState<State | undefined>(kept.said),
    [input, type] = useState(() => questions.draft(url, topic) ?? chat.begin ?? ''),
    [sending, send] = useState(false),
    [preview, change] = useState<string>(),
    [menu, showMenu] = useState(false),
    [naming, rename] = useState(false),
    [concluding, conclude] = useState(false),
    [drafted, draft] = useState<{ m: Message; point?: string; targets: Target[] }>(),
    [deleting, confirm] = useState(false)
  const scroller = useRef<HTMLDivElement>(null),
    box = useRef<HTMLDivElement>(null),
    more = useRef<HTMLButtonElement>(null),
    drafter = useRef<HTMLElement>(null),
    marked = useRef(''),
    wording = useRef<WritingHandle>(null)
  const { messages = [], turns = [], memory = [] } = state ?? {}
  // It goes on the way it was left, unless it was opened to do something else.
  const start = () => {
    const left = talk?.place
    return {
      mode: chat.mode ?? talk?.mode ?? (desk ? 'explore' : 'investigate'),
      sees: { review: !desk, place: true, file: false, ...left?.sees, ...chat.sees },
      who: {
        agent: talk?.agent || chat.role || 'auto',
        alone: left?.alone ?? !setup.settings.conversations.team,
        trial: 'auto',
        model: left?.model ?? '',
        effort: left?.effort ?? '',
        profile: left?.profile ?? '',
      } as Who,
    }
  }
  const [mode, setMode] = useState<Thinking>(() => kept.mode ?? start().mode),
    [sees, setSees] = useState<Sees>(() => kept.sees ?? start().sees),
    [who, setWho] = useState<Who>(() => kept.who ?? start().who),
    [attached, attach] = useState<Attached[]>(kept.attached ?? [])
  /** Somebody decided about the review themselves. Another way of thinking doesn't change that. */
  const decided = useRef(kept.decided ?? !!chat.sees),
    known = useRef(!!talk || !!chat.mode || !!kept.mode)
  useEffect(() => {
    if (known.current || !talk) return
    // Right after a start, the list of conversations can come later than the conversation.
    known.current = true
    const { mode, sees, who } = start()
    setMode(mode)
    setSees(sees)
    setWho(who)
  }, [talk])
  useEffect(() => {
    Object.assign(kept, { mode, sees, who, attached, decided: decided.current, said: state })
  })
  useInputs(() => {
    if (chat.bring?.length)
      attach((old) => [...old, ...chat.bring!.filter((b) => !old.some((a) => a.id === b.id))])
  }, [chat.bring])
  // It is about the code somebody was looking at. That can move on while the conversation rests.
  const [moved, moveOn] = useState<Partial<Chat>>()
  useInputs(() => moveOn(undefined), [chat])
  const here: Partial<Chat> = { ...chat, ...moved },
    { commit, anchor, basis, destination, historical } = here

  const c = chat.comment
  const thread =
    c?.kind === 'thread'
      ? view?.session.threads.items.find((t: any) => t.id === c.raw.id && !t.is_deleted)
      : undefined
  const exchange: any[] = thread?.comments.filter((m: any) => !m.is_deleted) ?? []
  const [focusId, focus] = useState(chat.parent)
  const target = exchange.find((m) => m.id === focusId)
  const me = view?.session.local_identity,
    org = view?.capabilities?.remote ? view.session.provider.organization : undefined
  const missing = c?.kind === 'thread' && !!view && (!exchange.length || (!!focusId && !target)),
    older = !!view && !!commit && commit !== view.session.iteration.source_commit,
    codeChanged = older && sees.review && !historical,
    blocked = sending || (missing && sees.place) || codeChanged
  const original = thread ? undefined : c
  const base = who.profile || original?.profile || setup.default_profile
  const profile =
    useLoad(() => api<Profile>('review_setup', { url, profile: base }), [url, base, setup]).value ??
    setup.profiles.find((p) => p.name === base)
  const crew = useMemo(() => {
    const own = (profile?.agents ?? []).filter((r) => r !== 'default' && !agents.some((a) => a.role === r))
    return [...agents, ...own.map((r) => whoIs(agents, r, r))]
  }, [profile, agents])
  const lead =
    who.agent === 'origin'
      ? (original?.roles?.[0] ?? 'ask')
      : who.agent !== 'auto'
        ? who.agent
        : mode === 'challenge'
          ? 'challenger'
          : sees.review
            ? 'ask'
            : 'generalist'
  const checks = profile?.talking_roles?.includes(lead) || who.agent === 'origin' ? (profile?.checks ?? []) : []

  useEffect(() => questions.keep(url, topic, input), [url, topic, input])
  // The shared list notices every change. What was said is only read again then.
  useInputs(
    (current) => {
      api<State>('conversation', { url, topic })
        .then((v) => {
          if (!current()) return
          set(v)
          // Typed before a restart, and never sent.
          if (v.unsent && questions.draft(url, topic) === undefined) type((now) => now || v.unsent!)
        })
        .catch(report)
    },
    [url, topic, talk?.at, talk?.answers, talk?.error, talk?.state, talk?.started, talk?.waiting],
  )
  const working = turns.some((t) => t.started)
  useEffect(() => {
    if (!working) return
    // What the agents are doing right now, for as long as somebody can see it.
    const timer = window.setInterval(() => {
      if (document.hidden) return
      api<{ turns: Turn[] }>('conversation_working', { url, topic })
        .then((v) =>
          set((old) => (old && v.turns.length === old.turns.length ? { ...old, turns: v.turns } : old)),
        )
        .catch(() => {})
    }, 900)
    return () => window.clearInterval(timer)
  }, [working, url, topic])
  const startTyping = () => box.current?.querySelector('textarea')?.focus()
  useEffect(() => {
    startTyping()
    let forget = questions.read(url, topic)
    const read = () => {
      forget()
      forget = questions.read(url, topic)
    }
    window.addEventListener('focus', read)
    return () => {
      window.removeEventListener('focus', read)
      forget()
    }
  }, [url, topic])

  /** The reader is at the end and wants to stay there. */
  const atEnd = useRef(kept.top === undefined)
  useLayoutEffect(() => {
    const node = scroller.current
    if (!node) return
    if (!atEnd.current && kept.top !== undefined && messages.length) node.scrollTop = kept.top
    let last = node.scrollTop
    const keep = () => {
      // Before anything was said there is no end to look at, only a beginning.
      if (atEnd.current) node.scrollTop = messages.length ? node.scrollHeight : 0
    }
    const scroll = () => {
      // Text that is still being rendered moves the end away. Only scrolling back means leaving it.
      if (node.scrollHeight - node.clientHeight - node.scrollTop < 5) atEnd.current = true
      else if (node.scrollTop < last) atEnd.current = false
      last = node.scrollTop
      kept.top = atEnd.current ? undefined : last
    }
    // Markdown and evidence receipts finish rendering after a turn arrives.
    // Keep the latest answer visible, unless the reader is looking at an earlier one.
    keep()
    const observer = new ResizeObserver(keep)
    observer.observe(node)
    for (const child of node.children) observer.observe(child)
    node.addEventListener('scroll', scroll)
    return () => {
      observer.disconnect()
      node.removeEventListener('scroll', scroll)
    }
  }, [messages, turns.length])

  const reviewName =
      desk || !view
        ? undefined
        : view.document
          ? 'This document'
          : view.session.pull_request.id
            ? `#${view.session.pull_request.id} + repository`
            : 'These changes',
    /** The same in short. The head says which file it is. */
    aim = anchor && !c ? lines(anchor) || nameOf(anchor.file) : undefined,
    about = c
      ? thread
        ? 'This discussion'
        : 'This comment'
      : anchor
        ? [nameOf(anchor.file), lines(anchor)].filter(Boolean).join(' ')
        : undefined,
    file = c?.file || anchor?.file

  function think(next: Thinking) {
    setMode(next)
    // Exploring starts with an open mind, and finding out what is true starts with the code. Both stay a choice.
    if (!desk && !decided.current && next !== 'challenge')
      setSees((s) => ({ ...s, review: next !== 'explore' }))
    startTyping()
  }
  async function ask(
    text: string,
    how: {
      again?: Message
      reply?: string
      mode?: Thinking
      sees?: Partial<Sees>
      agent?: string
      /** Another version than the one this was about. */
      at?: Partial<Chat>
    } = {},
  ) {
    const question = text.trim(),
      way = how.again?.mode ?? how.mode ?? mode,
      eyes = { ...sees, ...how.sees },
      agent = how.again?.to ?? how.agent ?? who.agent,
      { commit, anchor, basis, destination, historical } = { ...here, ...how.at }
    if (!question || (how.at ? sending : blocked)) return false
    send(true)
    if (!how.again) atEnd.current = true
    const shown = [
      eyes.review &&
        reviewName &&
        reviewName + (view?.session.iteration.id ? ` · v${destination || view.session.iteration.id}` : ''),
      eyes.place && about,
      eyes.file && !eyes.review && file && nameOf(file),
      ...attached.map((a) => a.name),
    ].filter(Boolean)
    try {
      set(
        await api<State>('ask', {
          url,
          topic,
          question,
          again: how.again?.id,
          reply: how.reply,
          mode: way,
          agent,
          alone: who.alone,
          sees: eyes,
          shown,
          attachments: how.again ? undefined : attached,
          model: who.model || undefined,
          effort: who.effort || undefined,
          title: place,
          place: {
            title: chat.title,
            anchor,
            role: chat.role,
            parent: focusId,
            commit,
            basis,
            destination,
            historical,
            version: destination || view?.session.iteration.id || undefined,
            run: c?.run ?? chat.run,
            finding: c?.finding ?? chat.finding,
            sees: eyes,
            alone: who.alone,
            model: who.model || undefined,
            effort: who.effort || undefined,
            profile: who.profile || undefined,
          },
          profile: who.profile || original?.profile || undefined,
          selection: anchor && {
            resource: anchor.file,
            start: anchor.start,
            end: anchor.end,
            aspect: anchor.side,
          },
          text: anchor?.text,
          file,
          run: thread ? undefined : (c?.run ?? chat.run),
          finding: thread ? undefined : (c?.finding ?? chat.finding),
          focus_comment: thread ? (focusId ?? 0) : undefined,
          request_check: !!checks.length && who.trial === 'test',
          disable_checks: who.trial === 'off',
          from: basis,
          to: destination,
          source: commit,
          iteration,
        }),
      )
      if (!how.again) attach([])
      if (who.trial === 'test') setWho((w) => ({ ...w, trial: 'auto' }))
      await questions.refresh()
      return true
    } catch (e) {
      report(e)
      return false
    } finally {
      send(false)
    }
  }
  const say = async () => {
    const text = input
    // Whoever types on right away writes the next question, not more of this one.
    type('')
    // Answering an open question and going on are the same thing here.
    if (!(await ask(text, { reply: asks?.id }))) type((now) => (now.trim() ? `${text}\n\n${now}` : text))
  }
  const stop = (id: string) =>
    api<State>('stop', { url, topic, id }).then(set).then(questions.refresh).catch(report)
  /** What was asked too early goes back into the box, unless something else is being written there. */
  const takeBack = (m: Message) =>
    stop(m.id).then(() => {
      type((now) => now.trim() || m.text)
      if (m.attachments?.length) attach((old) => (old.length ? old : m.attachments!))
      startTyping()
    })
  const arrange = (what: Record<string, unknown>) =>
    api<State>('conversation_set', { url, topic, ...what })
      .then(async (v) => {
        set(v)
        await questions.refresh()
        return true
      })
      .catch((e) => {
        report(e)
        return false
      })
  const branch = (message?: string) =>
    api<{ topic: string }>('conversation_branch', { url, topic, message })
      .then(async (v) => {
        await questions.refresh()
        converse(v.topic)
        notify('A new branch. The conversation it came from stays as it is.')
      })
      .catch(report)
  const evidence = (m: Message) => (r: Ref) =>
    r.evidence.startsWith('attached:')
      ? void showAttached(r.label)
      : proof({ run: m.run!, evidence: r.evidence, locator: r.locator ?? undefined })
  const everything = messages.flatMap((m) => m.attachments ?? [])
  const [reading, readText] = useState<{ item: Attached; text?: string; src?: string }>()
  async function openAttachment(item: Attached) {
    try {
      const { mime, data, text } = await api('attachment', { id: item.id })
      readText({ item, text: text ?? undefined, src: data ? `data:${mime};base64,${data}` : undefined })
    } catch (e) {
      report(e)
    }
  }
  const showAttached = (name: string) => {
    const item = everything.find((a) => a.name === name) ?? everything[0]
    if (item) void openAttachment(item)
  }

  const waiting = [...messages].reverse().find((m) => m.answer?.inquiry && !m.resolved),
    asks =
      waiting && !turns.length
        ? {
            ...waiting.answer!.inquiry!,
            id: waiting.id,
            speaker: waiting.speaker,
            later: talk?.later,
          }
        : undefined

  /** A draft of one's own can take the new words. Anything else gets a comment or a reply. */
  const own =
    c?.kind === 'draft' &&
    ['draft', 'pending'].includes(c.status) &&
    c.raw.body &&
    !c.raw.submission_in_progress
  const habits = useContext(Habits)
  const [choice, approveToo] = useState<boolean>(),
    approve =
      !view?.document && (choice ?? ((own && c?.status === 'pending') || habits.settings.approve_on_save))
  async function apply() {
    if (!write) return
    const done = own
      ? await write('edit', { id: c!.id, body: preview, approve })
      : c?.kind === 'thread'
        ? await write('reply', { thread: c.raw.id, parent: focusId, body: preview, approve })
        : await write('create', {
            ...anchor,
            file: anchor?.file || c?.file || '',
            start: anchor?.start || c?.start,
            end: anchor?.end || c?.end,
            side: anchor?.side || c?.side || 'right',
            body: preview,
            commit,
            from: basis,
            approve,
          })
    if (done) change(undefined)
  }

  /** The code went on while this conversation rested. The passage goes along if it is still there. */
  async function catchUp() {
    const now = {
      commit: view!.session.iteration.source_commit,
      basis: undefined,
      destination: undefined,
      historical: false,
    }
    let next: Partial<Chat> = now
    if (anchor?.text && !c)
      try {
        const diff = await api('diff', { url, file: anchor.file })
        const found = relocate((anchor.side === 'left' ? diff.left : diff.right).text ?? '', anchor)
        if (!found) notify('Those lines are different now. The agents still see them as they were.')
        next = {
          ...now,
          anchor:
            found ??
            ({
              ...anchor,
              start: undefined,
              end: undefined,
              col_start: undefined,
              col_end: undefined,
            } as unknown as Anchor),
        }
      } catch (e) {
        report(e)
        return
      }
    moveOn(next)
    return next
  }

  /** A comment, a reply or a new wording, written from this answer. */
  function compose(owner: HTMLElement, m: Message) {
    const point = marked.current || markedIn(owner.closest('.turn'))
    marked.current = ''
    if (drafted) return draft(undefined)
    drafter.current = owner
    draft({ m, point: point || undefined, targets: drafting!.targets(m, { anchor, commit, parent: focusId }) })
  }
  /** What was said may be about code that is gone. Then the agents look again before anybody writes about it. */
  async function recheck() {
    draft(undefined)
    const at = await catchUp()
    if (!at) return
    setMode('investigate')
    setSees((s) => ({ ...s, review: true }))
    const version = view!.session.iteration.id
    await ask(
      `The code changed since we talked about it. Does this still hold${version ? ` in v${version}` : ''}, and if so, where?`,
      { mode: 'investigate', sees: { review: true }, agent: 'auto', at },
    )
  }

  // The transcript changes when somebody says something, not with every key. What its buttons do is looked up when they are used.
  const act = useRef({
    ask,
    stop,
    takeBack,
    branch,
    arrange,
    evidence,
    openAttachment,
    compose,
    conclude,
    drafting,
    setSees,
    setMode,
  })
  act.current = {
    ask,
    stop,
    takeBack,
    branch,
    arrange,
    evidence,
    openAttachment,
    compose,
    conclude,
    drafting,
    setSees,
    setMode,
  }
  /** Where a question stands. An answer always follows its own question. */
  function afterwards(m: Message, i: number) {
    if (m.speaker !== 'You') return null
    const turn = turns.find((t) => t.id === m.id)
    if (turn?.started)
      return (
        <Working
          turn={turn}
          step={talk?.state === 'working' ? talk.step : undefined}
          agents={crew}
          stop={() => act.current.stop(m.id)}
        />
      )
    if (turn)
      return (
        <div className="in-line">
          {turns.some((t) => t.started) ? 'Next in line' : 'Waits for a free agent'}
          <button className="text-btn" onClick={() => void act.current.takeBack(m)}>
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
        <button
          className="outline"
          disabled={blocked}
          onClick={() => void act.current.ask(m.text, { again: m })}
        >
          <RotateCcw />
          Try again
        </button>
      </div>
    )
  }

  function transcript() {
    let speaker = '',
      way: string | null | undefined = undefined
    const heard = new Set<string>(),
      /** It ended here. What was said afterwards stands below. */
      end = !talk?.conclusion
        ? -1
        : talk.concluded
          ? messages.filter((m) => Date.parse(m.at) <= Date.parse(talk.concluded!)).length - 1
          : messages.length - 1
    return messages.map((m, i) => {
      const mine = m.speaker === 'You',
        agent = mine ? undefined : whoIs(crew, m.speaker, m.role ?? undefined),
        last = i === messages.length - 1
      const changed = mine && m.mode && m.mode !== way && (way !== undefined || m.mode !== 'investigate')
      if (mine) way = m.mode ?? way
      const taking =
        agent && speaker && speaker !== agent.role
          ? handover(agent.role, agent.name, heard.has(agent.role))
          : ''
      if (agent) {
        speaker = agent.role
        heard.add(agent.role)
      }
      const to =
        mine && m.to && m.to !== 'auto'
          ? whoIs(crew, m.to, m.to === 'origin' ? original?.roles?.[0] : m.to)
          : undefined
      const Way = m.mode ? thinking[m.mode].icon : undefined
      /** The agents answered without looking at the review. */
      const apart = !desk && !!view && agent && !messages[i - 1]?.shown?.some((s) => s.startsWith(reviewName!)),
        quote = last ? '' : `\n\n> ${plain(m.text).slice(0, 300)}`
      // A check has its own receipt, unless the agent has something to say about it.
      const shown = (ref: Ref) =>
        !m.trials?.some(
          (check) =>
            check.evidence === ref.evidence &&
            checkName(check.recipe).toLowerCase() === ref.label.toLowerCase(),
        )
      const cited = m.answer?.citations?.filter(shown) ?? [],
        read = m.answer?.also_read?.filter(shown) ?? [],
        wrote = (talk?.wrote ?? [])
          .filter((w) => w.message === m.id)
          .flatMap((w) => {
            const comment = act.current.drafting?.comment(w.draft)
            return comment ? [{ id: w.draft, label: comment.label }] : []
          })
      return (
        <div key={m.id} className="exchange">
          {taking && <div className="handover">{taking}</div>}
          {!!m.answer?.team?.length && (
            <div className="lanes">
              {m.answer.team.map((t, j) => (
                <Opinion key={j} item={t} open={(r) => act.current.evidence(m)(r)} />
              ))}
            </div>
          )}
          <div
            className={'turn ' + (mine ? 'you' : 'agent')}
            data-last={(last && !turns.length && i !== end) || undefined}
          >
            {mine ? (
              <Face size={28} name={me?.display_name || 'You'} id={me?.id} org={org} />
            ) : (
              <AgentFace role={agent!.role} name={agent!.name} size={28} />
            )}
            <div className={'message ' + (mine ? 'me' : '')}>
              <div className="byline">
                <b>{mine ? 'You' : agent!.name}</b>
                {to && (
                  <span className="to">
                    to <b>{to.name}</b>
                  </span>
                )}
                {changed && Way && (
                  <span className="way" data-mode={m.mode}>
                    <Way />
                    {thinking[m.mode!].label}
                  </span>
                )}
                <small
                  title={[
                    new Date(m.at).toLocaleString(),
                    m.model,
                    m.effort,
                    m.shown?.length && `Saw ${m.shown.join(', ')}`,
                  ]
                    .filter(Boolean)
                    .join('\n')}
                >
                  {m.at && new Date(m.at).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}
                  {!!m.seconds && ` · ${long(m.seconds)}`}
                  {!mine &&
                    m.version &&
                    view &&
                    m.version !== `v${view.session.iteration.id}` &&
                    ` · about ${m.version}`}
                </small>
              </div>
              <Markdown source={m.text} discussion />
              {!!m.attachments?.length && (
                <div className="attached">
                  {m.attachments.map((a) => (
                    <button
                      key={a.id}
                      title={a.name}
                      data-picture={a.mime.startsWith('image/') || undefined}
                      onClick={() => void act.current.openAttachment(a)}
                    >
                      <Thumb item={a} size={72} />
                      <span className="crop">{a.name}</span>
                    </button>
                  ))}
                </div>
              )}
              {m.answer?.exhibits?.map((f, j) => (
                <Figure key={j} figure={f} proof={(e) => proof({ run: m.run!, evidence: e })} />
              ))}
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
              {!m.answer?.team && m.answer && m.answer.contributors.length > 1 && (
                <small>
                  Consulted{' '}
                  {m.answer.contributors
                    .slice(1)
                    .map((r) => whoIs(crew, r, r).name)
                    .join(', ')}
                </small>
              )}
              {!!cited.length && <References items={cited} open={(r) => act.current.evidence(m)(r)} />}
              {!!read.length && (
                <details className="also-read">
                  <summary>
                    Also read {read.length} {cited.length ? 'more' : read.length === 1 ? 'source' : 'sources'}
                  </summary>
                  <References items={read} open={(r) => act.current.evidence(m)(r)} />
                </details>
              )}
              {m.answer?.inquiry && m.resolved && (
                <small className="was-asked">
                  Asked you: {m.answer.inquiry.question} {m.resolved === 'dismissed' && '· you let it go'}
                </small>
              )}
              {m.answer?.proposed_body &&
                (write ? (
                  <button className="outline" onClick={() => change(m.answer!.proposed_body!)}>
                    <Wand2 />
                    Preview wording
                  </button>
                ) : (
                  <div className="wording-box">
                    <Markdown source={m.answer.proposed_body} discussion />
                    <button className="text-btn" onClick={() => void copyText(m.answer!.proposed_body!)}>
                      <Copy />
                      Copy this wording
                    </button>
                  </div>
                ))}
              {!mine && (
                <div className="acts" role="group" aria-label="What to do with this answer">
                  {drafting && (
                    <button
                      title={`Write a ${drafting.document ? 'note' : 'comment'} from this answer, or from the part of it you select`}
                      aria-expanded={drafted?.m.id === m.id}
                      // A click takes the selection away before anybody hears of the click.
                      onPointerDown={(e) => (marked.current = markedIn(e.currentTarget.closest('.turn')))}
                      onClick={(e) => act.current.compose(e.currentTarget, m)}
                    >
                      <Pencil />
                      <span>{drafting.document ? 'Write a note' : 'Draft comment'}</span>
                    </button>
                  )}
                  {apart && (
                    <button
                      title="Let the agents hold this against the code of this review"
                      disabled={blocked}
                      onClick={() => {
                        act.current.setSees((s) => ({ ...s, review: true }))
                        act.current.setMode('investigate')
                        void act.current.ask(
                          `Hold this against ${view.document ? 'this document' : 'this pull request'}: what applies, what doesn’t, and what would have to change?${quote}`,
                          { mode: 'investigate', sees: { review: true }, agent: 'auto' },
                        )
                      }}
                    >
                      <FileCode2 />
                      <span>Check against {view.document ? 'the document' : 'the PR'}</span>
                    </button>
                  )}
                  {agent!.role !== 'challenger' && (
                    <button
                      title="Somebody takes the other side"
                      disabled={blocked}
                      onClick={() => {
                        act.current.setMode('challenge')
                        void act.current.ask(`Challenge this.${quote}`, { mode: 'challenge', agent: 'auto' })
                      }}
                    >
                      <Swords />
                      <span>Challenge</span>
                    </button>
                  )}
                  <button
                    title="Go on from here in a conversation of its own"
                    onClick={() => void act.current.branch(m.id)}
                  >
                    <Split />
                    <span>Branch</span>
                  </button>
                  <button title="Copy this answer" onClick={() => void copyText(m.text)}>
                    <Copy />
                    <span>Copy</span>
                  </button>
                </div>
              )}
              {wrote.map((w) => (
                <button
                  key={w.id}
                  className="text-btn came-out"
                  onClick={() => act.current.drafting?.comment(w.id)?.go()}
                >
                  <PenLine />
                  <span className="crop">{w.label}</span>
                </button>
              ))}
              {asks?.id === m.id && (
                <Slip
                  asks={asks}
                  speaker={agent!.name}
                  later={asks.later}
                  blocked={blocked}
                  answer={(text) => void act.current.ask(text, { reply: m.id })}
                  settle={(how) =>
                    void act.current.arrange(how === 'dismiss' ? { dismiss: true } : { later: how === 'later' })
                  }
                />
              )}
            </div>
          </div>
          {afterwards(m, i)}
          {i === end && (
            <Outcome text={talk!.conclusion!} at={talk!.concluded} edit={() => act.current.conclude(true)} />
          )}
        </div>
      )
    })
  }
  const said = useMemo(transcript, [
    messages,
    turns,
    talk?.step,
    crew,
    blocked,
    asks?.id,
    asks?.later,
    view?.session.iteration.id,
    view?.session.revision,
    me?.id,
    !!write,
    !!drafting,
    drafted?.m.id,
    talk?.wrote,
    talk?.conclusion,
    talk?.concluded,
  ])

  const { title, idea, icon: Sign } = thinking[mode]
  const empty = !!state && !messages.length
  const starters: [string, string][] = thread
    ? [
        [
          'Does the code address the concern?',
          'Check the original concern against the replies and this version of the code. What is fixed, what remains, and what evidence supports that?',
        ],
        ...(exchange.length > 1
          ? ([['Check the latest reply against the diff.', 'Check the latest reply against the diff.']] as [
              string,
              string,
            ][])
          : []),
        ['Suggest a concise follow-up reply.', 'Suggest a concise follow-up reply.'],
      ]
    : openers[desk ? 'desk' : anchor && sees.place ? 'passage' : 'review'][mode]
  const sources = useMemo(() => {
    const seen = new Map<string, { ref: Ref; run: Message }>()
    for (const m of messages)
      for (const ref of [...(m.answer?.citations ?? []), ...(m.answer?.team ?? []).flatMap((t) => t.citations)])
        if (!seen.has(ref.label)) seen.set(ref.label, { ref, run: m })
    return [...seen.values()]
  }, [messages])
  const members = [
    ...new Set(
      messages
        .filter((m) => m.speaker !== 'You')
        .flatMap((m) => [
          whoIs(crew, m.speaker, m.role ?? undefined).role,
          ...(m.answer?.team ?? []).map((t) => t.role),
        ]),
    ),
  ]
  const wide = frame === 'expanded' || frame === 'page',
    from = talk?.from && questions.find(url, talk.from)
  const composer = (
    <div className="chat-compose" ref={box}>
      {(codeChanged || (older && historical && sees.review)) && (
        <div className={codeChanged ? 'warning moved-on' : 'moved-on'}>
          <span>
            {codeChanged
              ? 'The code moved on since you opened this.'
              : `This is about v${destination ?? 'an earlier version'}.`}
          </span>
          <button className={codeChanged ? 'outline' : 'text-btn'} onClick={() => void catchUp()}>
            {view!.session.iteration.id
              ? `Go on with v${view!.session.iteration.id}`
              : 'Go on with the code as it is now'}
          </button>
        </div>
      )}
      {!!drafting?.pens.length && (
        <PenStrips
          pens={drafting.pens}
          again={(pen) => {
            dropPen(pen)
            void beginPen(
              { ...pen, commit: drafting.now },
              { document: drafting.document, remote: !!view?.capabilities?.remote },
            )
          }}
        />
      )}
      {turns.length > 0 && <small className="keep-reading">Keep reading. You’ll see when it’s answered.</small>}
      <AskBox
        text={input}
        type={type}
        send={() => void say()}
        blocked={blocked}
        placeholder={
          asks && !asks.later
            ? `Answer ${asks.speaker}, or go on with something else`
            : turns.length
              ? 'Ask the next question. It waits its turn.'
              : undefined
        }
        mode={mode}
        think={think}
        who={{ ...who, profile: base }}
        whom={(next) => {
          setWho((w) => ({ ...w, ...next }))
          startTyping()
        }}
        agents={crew}
        original={original?.roles?.[0]}
        checks={checks}
        setup={setup}
        profile={profile}
        url={desk ? undefined : url}
        sees={sees}
        look={(next) => {
          if (next.review !== undefined) decided.current = true
          setSees((s) => ({ ...s, ...next }))
        }}
        review={reviewName}
        place={aim ?? about}
        file={file && nameOf(file)}
        near={anchor?.text}
        attached={attached}
        attach={attach}
        earlier={new Set(everything.map((a) => a.id)).size}
        asks={asks?.later ? undefined : asks}
        answer={(text) => void ask(text, { reply: asks?.id })}
      />
    </div>
  )
  return (
    <div className="assistant" data-frame={frame}>
      <header
        className="talk-head"
        tabIndex={frame === 'floating' ? 0 : undefined}
        aria-label={frame === 'floating' ? 'Move this conversation with the arrow keys' : undefined}
      >
        <div className="grow">
          {naming ? (
            <NameBox
              value={talk?.name}
              otherwise={place}
              save={(name) => void arrange({ name })}
              close={() => rename(false)}
            />
          ) : (
            // Docked, its tab says the name already.
            frame !== 'docked' && (
              <b
                className="talk-name crop"
                title={talk ? 'Double-click to rename' : undefined}
                onDoubleClick={() => talk && rename(true)}
              >
                {talk?.name || talk?.question || 'New conversation'}
              </b>
            )
          )}
          {!naming && (
            <span className="talk-place">
              {go ? (
                <button className="text-btn crop" title="Show it in the code" onClick={go}>
                  {place}
                </button>
              ) : (
                <span className="crop">{place}</span>
              )}
            </span>
          )}
        </div>
        {wide && members.length > 0 && (
          <span className="table-of" title="Everybody who took part">
            <Face size={24} name={me?.display_name || 'You'} id={me?.id} org={org} />
            {members.slice(0, 6).map((r) => {
              const a = whoIs(crew, r, r)
              return <AgentFace key={r} role={a.role} name={a.name} size={24} />
            })}
          </span>
        )}
        <button
          ref={more}
          className="icon"
          title="More for this conversation"
          aria-expanded={menu}
          disabled={!talk}
          onClick={() => showMenu(!menu)}
        >
          <Ellipsis />
        </button>
        {menu && talk && (
          <Menu
            anchor={more}
            align="end"
            close={() => showMenu(false)}
            label="Conversation"
            items={[
              { label: 'Rename', icon: Pencil, run: () => rename(true) },
              {
                label: talk.conclusion ? 'Change what came of it…' : 'Write down what came of it…',
                icon: Flag,
                disabled: !talk.answers,
                run: () => conclude(true),
              },
              {
                label: talk.pinned ? 'Unpin' : 'Pin to the top',
                icon: talk.pinned ? PinOff : Pin,
                run: () => void arrange({ pinned: !talk.pinned }),
              },
              {
                label: talk.settled ? 'Open it again' : 'Settled. Put it away',
                icon: talk.settled ? RotateCcw : CheckCheck,
                run: () => void arrange({ settled: !talk.settled }),
              },
              { label: 'Branch off', icon: Split, disabled: !talk.answers, run: () => void branch() },
              !!another && { label: 'Another one about this', icon: MessageSquarePlus, run: another },
              {
                label: 'Copy as Markdown',
                icon: Copy,
                run: () => void copyText(asMarkdown(talk.name || place, messages), 'Conversation copied'),
              },
              'line',
              {
                label: 'Delete…',
                icon: Trash2,
                danger: true,
                disabled: turns.length > 0,
                run: () => confirm(true),
              },
            ]}
          />
        )}
        {tools}
      </header>
      <div className="talk-body">
        <div className="talk-main">
          <div className="conversation" ref={scroller}>
            {from && (
              <button className="branched text-btn" onClick={() => converse(from.topic)}>
                <Split />
                Branched off from “{from.name || from.title}”
              </button>
            )}
            <Origin
              chat={{ ...chat, anchor }}
              view={view}
              exchange={exchange}
              target={target}
              focusId={focusId}
              focus={focus}
              version={destination || view?.session.iteration.id}
              status={thread?.status ?? c?.raw.status}
              org={org}
              me={me}
            />
            {!wide && memory.length > 0 && (
              <details className="memory-fold">
                <summary>What we know · {memory.length}</summary>
                <Memory points={memory} change={(memory) => void arrange({ memory })} />
              </details>
            )}
            {missing && sees.place && (
              <div className="warning">
                The selected message is no longer available. Reopen the discussion to ask with fresh context.
              </div>
            )}
            {empty && (
              <div className="opening-line" data-mode={mode}>
                <Sign className="watermark" aria-hidden />
                <h3>{thread ? 'What do you make of it?' : title}</h3>
                {!thread && <p>{idea}</p>}
                <div className="question-ideas">
                  <small>Start with a question</small>
                  {starters.map(([idea, words]) => (
                    <button
                      key={idea}
                      onClick={() => {
                        type(words)
                        // Whatever is left for the user to say is selected, so typing fills it in.
                        requestAnimationFrame(() => {
                          startTyping()
                          const at = words.indexOf('…'),
                            field = box.current?.querySelector('textarea')
                          if (at >= 0) field?.setSelectionRange(at, at + 1)
                        })
                      }}
                    >
                      {idea}
                    </button>
                  ))}
                </div>
                {idle}
              </div>
            )}
            {said}
          </div>
          {composer}
        </div>
        {wide && messages.length > 0 && (
          <aside className="material">
            <Memory points={memory} change={(memory) => void arrange({ memory })} />
            {!!sources.length && (
              <section aria-label="Sources">
                <h4>What it rests on</h4>
                {sources.map(({ ref, run }) => (
                  <button
                    key={ref.label}
                    className="citation"
                    title={ref.locator || ref.label}
                    onClick={() => evidence(run)(ref)}
                  >
                    <Link />
                    {ref.label}
                  </button>
                ))}
              </section>
            )}
            {!!everything.length && (
              <section aria-label="Attachments">
                <h4>On the table</h4>
                <div className="attached">
                  {everything
                    .filter((a, i) => everything.findIndex((b) => b.id === a.id) === i)
                    .map((a) => (
                      <button
                        key={a.id}
                        title={a.name}
                        data-picture={a.mime.startsWith('image/') || undefined}
                        onClick={() => void openAttachment(a)}
                      >
                        <Thumb item={a} size={64} />
                        <span className="crop">{a.name}</span>
                      </button>
                    ))}
                </div>
              </section>
            )}
          </aside>
        )}
      </div>
      {drafted && drafting && (
        <DraftPanel
          anchor={drafter}
          close={() => draft(undefined)}
          url={url}
          targets={drafted.targets}
          now={drafting.now}
          version={drafting.version}
          spoke={drafted.m.version}
          point={drafted.point}
          manner={drafting.manner}
          document={drafting.document}
          recheck={() => void recheck()}
          begin={(wish) => {
            draft(undefined)
            drafting.begin({ ...wish, message: drafted.m.id }, talk?.name || talk?.question || place)
          }}
        />
      )}
      {concluding && (
        <Conclude
          url={url}
          topic={topic}
          value={talk?.conclusion ?? ''}
          settled={!!talk?.settled}
          close={() => conclude(false)}
          save={(conclusion, settled) => arrange({ conclusion, settled })}
        />
      )}
      {deleting && (
        <Modal title="Delete this conversation?" close={() => confirm(false)}>
          <p>
            “{talk?.name || place}” with {messages.length} {messages.length === 1 ? 'message' : 'messages'} will
            be gone. Comments you wrote from it stay. If you only want it out of the way, settle it instead.
          </p>
          <div className="footer">
            <button onClick={() => confirm(false)}>Keep it</button>
            <button
              className="danger"
              onClick={() =>
                api('conversation_delete', { url, topic })
                  .then(() => {
                    gone()
                    questions.forget(url, topic)
                    return questions.refresh()
                  })
                  .catch(report)
              }
            >
              <Trash2 />
              Delete
            </button>
          </div>
        </Modal>
      )}
      {reading && (
        <Modal title={reading.item.name} close={() => readText(undefined)} wide>
          {reading.src ? (
            <img className="attached-picture" src={reading.src} alt={reading.item.name} />
          ) : (
            <CodeLines
              lines={(reading.text ?? '').split(/\r?\n/).map((text, i) => ({ text, now: String(i + 1) }))}
              file={reading.item.name}
            />
          )}
        </Modal>
      )}
      {preview !== undefined && view ? (
        <Modal title="Review proposed wording" close={() => change(undefined)}>
          <div className="prompt">
            <WritingBox
              box={wording}
              label="Comment text"
              rows={7}
              focus
              file={file}
              near={anchor?.text}
              context={{ file, code: anchor?.text?.slice(0, 3000) }}
              value={preview}
              change={change}
            >
              {(state) => (
                <Reword {...state} box={wording} context={{ file, code: anchor?.text?.slice(0, 3000) }} />
              )}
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
                historical ||
                commit !== view.session.iteration.source_commit
              }
            >
              <Check />
              {own
                ? c!.status === 'pending'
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
