import { useEffect, useMemo, useRef, useState, type PointerEvent, type ReactNode } from 'react'
import { AgentFace, leadOf, whoIs, type Agent } from './agents'
import { ago, api, nameOf, report, useInputs, type Chat, type ConversationSettings } from './api'
import { lines } from './annotations'
import { followDrag } from './drag'
import {
  ArrowLeft,
  ChevronDown,
  ChevronRight,
  Maximize2,
  MessagesSquare,
  PanelRight,
  PictureInPicture2,
  Plus,
  X,
} from './icons'
import { Panel } from './menu'
import {
  byUrgency,
  deskUrl,
  placeOf,
  standing,
  TalkList,
  TalkMark,
  tally,
  type Questions,
  type Talk,
} from './questions'
import { SearchBox } from './ui'

export type Layout = ConversationSettings['layout']
export type Box = { x: number; y: number; w: number; h: number }

/** The place a conversation is about, for when that place isn't in front of the reader. */
export function talkName(chat: Pick<Chat, 'topic' | 'title' | 'comment' | 'anchor'>) {
  const c = chat.comment,
    at = c?.file ? c : chat.anchor?.file ? chat.anchor : undefined,
    topic = placeOf(chat.topic)
  if (topic === 'review') return 'The whole review'
  if (topic === 'idea') return 'A general question'
  if (topic === 'desk') return 'Belongs to no review'
  const place = at && [nameOf(at.file!), lines(at)].filter(Boolean).join(' ')
  const who = c && (c.author === 'You' ? 'your comment' : `${c.author}’s comment`)
  return (
    [who ? who[0].toUpperCase() + who.slice(1) : undefined, place].filter(Boolean).join(' · ') || chat.title
  )
}
/** Its name, or else the last question. Before that there is only the place it is about. */
export const titleOf = (chat: Chat, talk?: Talk) =>
  talk?.name ||
  talk?.question ||
  (!talk && ['review', 'idea', 'desk'].includes(placeOf(chat.topic)) ? 'New conversation' : talkName(chat))

type Shelf = {
  /** In the order of their tabs. */
  chats: Chat[]
  /** The one in front, beside the code or in the workspace. */
  front?: string
  at?: 'docked' | 'expanded'
  /** The one with the highest number lies on top. Their order here never changes: an element that is moved while the
   * mouse button is down doesn't get the click. */
  floats: { topic: string; box: Box; height: number }[]
}
const top = (floats: Shelf['floats']) => Math.max(0, ...floats.map((f) => f.height))
const aloft = (shelf: Shelf, topic: string) => shelf.floats.find((f) => f.topic === topic)
/** Somebody else comes to the front when a conversation leaves its place beside the code. */
function step(shelf: Shelf, topic: string): Shelf {
  if (shelf.front !== topic) return shelf
  const docked = shelf.chats.filter((c) => !aloft(shelf, c.topic)),
    i = docked.findIndex((c) => c.topic === topic),
    next = docked[i + 1] ?? docked[i - 1]
  // The workspace stays open without one. There is a list beside it.
  return { ...shelf, front: next?.topic, at: next || shelf.at === 'expanded' ? shelf.at : undefined }
}

/** The conversations somebody has open in one review, and where each of them is on screen. */
export function useShelf(layout: Layout, spot: (n: number) => Box) {
  const [shelf, set] = useState<Shelf>({ chats: [], floats: [] })
  const { chats, front, at, floats } = shelf
  return {
    ...shelf,
    /** The one being read, unless the panel shows something else. */
    chat: at && chats.find((c) => c.topic === front),
    docked: chats.filter((c) => !aloft(shelf, c.topic)),
    /** Open a conversation where it is, or else where new ones go. Returns that place. */
    show(chat: Chat, where?: Layout) {
      // The workspace covers everything else, so what is opened meanwhile opens in it.
      const frame = where ?? (at === 'expanded' ? 'expanded' : aloft(shelf, chat.topic) ? 'floating' : layout)
      set((old) => {
        const known = old.chats.some((c) => c.topic === chat.topic),
          chats = known ? old.chats.map((c) => (c.topic === chat.topic ? chat : c)) : [...old.chats, chat],
          float = aloft(old, chat.topic),
          others = old.floats.filter((f) => f !== float)
        if (frame !== 'floating') return { chats, front: chat.topic, at: frame, floats: others }
        const rest = step({ ...old, chats }, chat.topic)
        return {
          ...rest,
          // On the desk nobody would see it.
          at: old.at === 'expanded' ? undefined : rest.at,
          floats: float
            ? old.floats.map((f) => (f === float ? { ...f, height: top(old.floats) + 1 } : f))
            : [...old.floats, { topic: chat.topic, box: spot(others.length), height: top(old.floats) + 1 }],
        }
      })
      return frame
    },
    close: (topic: string) =>
      set((old) => ({
        ...step(old, topic),
        chats: old.chats.filter((c) => c.topic !== topic),
        floats: old.floats.filter((f) => f.topic !== topic),
      })),
    /** Back to what was there before. The tabs stay. */
    hide: () => set((old) => (old.at ? { ...old, at: undefined } : old)),
    raise: (topic: string) =>
      set((old) => {
        const float = aloft(old, topic),
          height = top(old.floats)
        return !float || float.height === height
          ? old
          : { ...old, floats: old.floats.map((f) => (f === float ? { ...f, height: height + 1 } : f)) }
      }),
    move: (topic: string, box: Box) =>
      set((old) => ({ ...old, floats: old.floats.map((f) => (f.topic === topic ? { ...f, box } : f)) })),
    floats,
  }
}

/** Where else a conversation can go. It takes everything along. */
export function FrameButtons({
  frame,
  move,
  close,
}: {
  frame: Layout
  move: (to: Layout) => void
  /** Put it away. It stays in the list. */
  close?: () => void
}) {
  return (
    <>
      {frame !== 'docked' && (
        <button className="icon" title="Dock it beside the code" onClick={() => move('docked')}>
          <PanelRight />
        </button>
      )}
      {frame !== 'floating' && (
        <button className="icon" title="Float it over the code" onClick={() => move('floating')}>
          <PictureInPicture2 />
        </button>
      )}
      {frame !== 'expanded' && (
        <button className="icon" title="Give it the whole desk" onClick={() => move('expanded')}>
          <Maximize2 />
        </button>
      )}
      {close && (
        <button
          className="icon"
          title={frame === 'expanded' ? 'Back to the code' : 'Put it away. You find it in the list'}
          onClick={close}
        >
          <X />
        </button>
      )}
    </>
  )
}

/** Every open conversation is a tab. One with news gets a tab as well, wherever it was before. */
export function TalkTabs({
  chats,
  front,
  talks,
  floating,
  agents,
  name,
  show,
  reopen,
  close,
  hide,
  start,
  refresh,
  everywhere,
}: {
  chats: Chat[]
  front?: string
  /** Every conversation in this review. */
  talks: Talk[]
  floating: string[]
  agents: Agent[]
  name: (talk: Talk) => string
  show: (chat: Chat) => void
  reopen: (talk: Talk) => void
  close: (topic: string) => void
  hide: () => void
  start: () => void
  refresh: () => Promise<void>
  /** The page with the conversations of all reviews. */
  everywhere: () => void
}) {
  const strip = useRef<HTMLDivElement>(null),
    owner = useRef<HTMLButtonElement>(null)
  const [list, open] = useState(false)
  const of = new Map(talks.map((t) => [t.topic, t]))
  const elsewhere = tally(talks).news.filter(
    (t) => !floating.includes(t.topic) && !chats.some((c) => c.topic === t.topic),
  )
  useEffect(() => {
    strip.current?.querySelector('.on')?.scrollIntoView({ block: 'nearest', inline: 'nearest' })
  }, [front, chats.length])
  const tab = (topic: string, label: string, talk: Talk | undefined, act: () => void, shut?: () => void) => {
    const state = talk && standing(talk),
      calm = !state || state === 'read' || state === 'settled',
      who = whoIs(
        agents,
        '',
        talk?.agent && talk.agent !== 'auto'
          ? talk.agent
          : leadOf(talk?.mode ?? 'investigate', talk?.place?.sees?.review ?? true),
      )
    return (
      <div
        key={topic}
        className={'talk-tab' + (topic === front ? ' on' : '')}
        data-state={state}
        onAuxClick={(e) => {
          if (e.button !== 1 || !shut) return
          e.preventDefault()
          shut()
        }}
      >
        <button
          role="tab"
          aria-selected={topic === front}
          title={[label, talk?.asks ?? talk?.question].filter(Boolean).join('\n')}
          onClick={act}
        >
          {calm ? <AgentFace role={who.role} name={who.name} size={18} /> : <TalkMark talk={talk} size={16} />}
          <span className="crop">{label}</span>
        </button>
        {shut && (
          <button className="tab-close" title={`Close ${label}`} onClick={shut}>
            <X />
          </button>
        )}
      </div>
    )
  }
  return (
    <div className="talk-tabs">
      <button className="icon" title="Back to discussions" onClick={hide}>
        <ArrowLeft />
      </button>
      <div className="talk-strip-tabs" role="tablist" aria-label="Open conversations" ref={strip}>
        {chats.map((c) => {
          const talk = of.get(c.topic)
          return tab(
            c.topic,
            titleOf(c, talk),
            talk,
            () => show(c),
            () => close(c.topic),
          )
        })}
        {elsewhere.map((t) => tab(t.topic, t.name || t.question || name(t), t, () => reopen(t)))}
      </div>
      <button className="icon" title="New conversation" onClick={start}>
        <Plus />
      </button>
      {talks.length > 0 && (
        <button
          ref={owner}
          className="switcher"
          title="All conversations in this review"
          aria-expanded={list}
          onClick={() => open(!list)}
        >
          <MessagesSquare />
          {talks.length}
        </button>
      )}
      {list && (
        <Panel anchor={owner} close={() => open(false)} label="Conversations" className="tray" align="end">
          <TalkList
            talks={talks}
            agents={agents}
            current={front}
            name={name}
            refresh={refresh}
            open={(t) => {
              open(false)
              reopen(t)
            }}
          />
          <button
            className="tray-all"
            onClick={() => {
              open(false)
              everywhere()
            }}
          >
            Conversations from every review
          </button>
        </Panel>
      )}
    </div>
  )
}

const smallest = { w: 336, h: 300 }
const between = (value: number, low: number, high: number) =>
  Math.max(low, Math.min(value, Math.max(low, high)))
/** Inside the window, below the title bar, and never too small to read. */
function fit({ x, y, w, h }: Box): Box {
  w = between(w, smallest.w, window.innerWidth - 12)
  h = between(h, smallest.h, window.innerHeight - 54)
  return {
    w,
    h,
    x: between(x, 6, window.innerWidth - w - 6),
    y: between(y, 48, window.innerHeight - h - 6),
  }
}
function stretch({ x, y, w, h }: Box, edge: string, dx: number, dy: number): Box {
  const wide = between(w + (edge.includes('e') ? dx : edge.includes('w') ? -dx : 0), smallest.w, 1400),
    tall = between(h + (edge.includes('s') ? dy : edge.includes('n') ? -dy : 0), smallest.h, 1600)
  return {
    w: wide,
    h: tall,
    x: edge.includes('w') ? x + w - wide : x,
    y: edge.includes('n') ? y + h - tall : y,
  }
}

/** A conversation in a window of its own over the code. Its title moves it, its edges change its size, and so do the arrow keys. */
export function FloatingTalk({
  box,
  label,
  top,
  raise,
  moved,
  children,
}: {
  box: Box
  label: string
  /** Its place in the stack. */
  top: number
  raise: () => void
  moved: (box: Box) => void
  children: ReactNode
}) {
  const [at, put] = useState(() => fit(box))
  const now = useRef(at)
  now.current = at
  useEffect(() => {
    const keep = () => put(fit)
    window.addEventListener('resize', keep)
    return () => window.removeEventListener('resize', keep)
  }, [])
  // It follows the pointer by itself. Only where it ends up matters to the rest of the page.
  const change = (next: Box) => put((now.current = fit(next)))
  function drag(e: PointerEvent, edge = '') {
    if (e.button !== 0) return
    e.preventDefault()
    const from = now.current,
      { clientX, clientY } = e
    followDrag(
      e,
      (x, y) => {
        const [dx, dy] = [x - clientX, y - clientY]
        change(edge ? stretch(from, edge, dx, dy) : { ...from, x: from.x + dx, y: from.y + dy })
      },
      () => moved(now.current),
    )
  }
  return (
    <section
      className="floating-talk"
      aria-label={label}
      style={{ left: at.x, top: at.y, width: at.w, height: at.h, zIndex: 60 + top }}
      onPointerDownCapture={raise}
      onPointerDown={(e) => {
        const target = e.target as HTMLElement
        if (target.closest('.talk-head') && !target.closest('button, input')) drag(e)
      }}
      onKeyDown={(e) => {
        const [dx, dy] = {
          ArrowLeft: [-24, 0],
          ArrowRight: [24, 0],
          ArrowUp: [0, -24],
          ArrowDown: [0, 24],
        }[e.key] ?? [0, 0]
        if (!(dx || dy) || !(e.target as HTMLElement).classList.contains('talk-head')) return
        e.preventDefault()
        const { x, y } = now.current
        change(e.shiftKey ? stretch(now.current, 'se', dx, dy) : { ...now.current, x: x + dx, y: y + dy })
        moved(now.current)
      }}
    >
      {children}
      {['n', 's', 'e', 'w', 'ne', 'nw', 'se', 'sw'].map((edge) => (
        <i key={edge} className="edge" data-edge={edge} onPointerDown={(e) => drag(e, edge)} />
      ))}
    </section>
  )
}

/** Conversations in order of how much they want from you, with a search through everything that was ever said. */
export function TalkIndex({
  talks,
  url,
  agents,
  current,
  about,
  name,
  open,
  start,
  refresh,
}: {
  talks: Talk[]
  /** Only this review. Without it, all of them. */
  url?: string
  agents: Agent[]
  current?: string
  about?: boolean
  name?: (talk: Talk) => string
  open: (talk: Talk) => void
  start: () => void
  refresh: () => Promise<void>
}) {
  const [words, search] = useState(''),
    [found, find] = useState<Map<string, string>>(),
    [settled, unfold] = useState(false)
  useInputs(
    (current) => {
      const text = words.trim()
      if (text.length < 2) return find(undefined)
      window.setTimeout(() => {
        if (!current()) return
        api<{ talk: Talk; found?: string }[]>('conversations', { words: text })
          .then((rows) => {
            if (current()) find(new Map(rows.map((r) => [`${r.talk.url}|${r.talk.topic}`, r.found ?? ''])))
          })
          .catch(report)
      }, 160)
    },
    [words],
  )
  const groups = useMemo(() => {
    if (found) return [['', talks.filter((t) => found.has(`${t.url}|${t.topic}`))]] as [string, Talk[]][]
    const today = new Date().toDateString(),
      group = (t: Talk) => {
        const state = standing(t)
        return state === 'needs' || state === 'failed' || state === 'answered'
          ? 'Waiting for you'
          : t.state
            ? 'Being answered'
            : t.settled
              ? 'Settled'
              : t.pinned
                ? 'Pinned'
                : new Date(t.at).toDateString() === today
                  ? 'Today'
                  : 'Earlier'
      }
    return ['Waiting for you', 'Being answered', 'Pinned', 'Today', 'Earlier', 'Settled'].map(
      (title) => [title, talks.filter((t) => group(t) === title)] as [string, Talk[]],
    )
  }, [talks, found])
  const list = (items: Talk[]) => (
    <TalkList
      talks={items}
      agents={agents}
      about={about}
      current={current}
      name={name}
      open={open}
      refresh={refresh}
      found={found}
    />
  )
  return (
    <nav className="talk-index" aria-label="Conversations">
      <div className="talk-index-head">
        <button className="outline" onClick={start}>
          <Plus />
          New conversation
        </button>
        <SearchBox placeholder="Search what was said" value={words} change={search} />
      </div>
      <div className="scroll">
        {groups.map(
          ([title, items]) =>
            !!items.length &&
            (title === 'Settled' ? (
              <section key={title}>
                <h4>
                  <button aria-expanded={settled} onClick={() => unfold(!settled)}>
                    {settled ? <ChevronDown /> : <ChevronRight />}
                    Settled <small>{items.length}</small>
                  </button>
                </h4>
                {settled && list(items)}
              </section>
            ) : (
              <section key={title} data-group={title}>
                {title && <h4>{title}</h4>}
                {list(items)}
              </section>
            )),
        )}
        {found && !groups[0][1].length && <p className="quiet">Nobody said that. Yet.</p>}
        {!found && !talks.length && (
          <p className="quiet">
            {url ? 'Nothing was asked here so far.' : 'Your conversations will be here, also after a restart.'}
          </p>
        )}
      </div>
    </nav>
  )
}

/** What waits for the user in conversations, for the lists on Home. Folded, it is one line. */
export function WaitingForYou({
  talks,
  agents,
  folded,
  fold,
  open,
}: {
  talks: Talk[]
  agents: Agent[]
  folded: boolean
  fold: (folded: boolean) => void
  open: (talk: Talk) => void
}) {
  const { needs, failed, answered } = tally(talks),
    waiting = [...needs, ...failed, ...answered].sort(byUrgency)
  if (!waiting.length) return null
  const faces = [...new Map(waiting.map((t) => [roleOf(t), t])).keys()].slice(0, 4)
  return (
    <section className="waiting-for-you" data-needs={!!needs.length || undefined} aria-label="Waiting for you">
      <button className="waiting-head" aria-expanded={!folded} onClick={() => fold(!folded)}>
        {folded ? <ChevronRight /> : <ChevronDown />}
        <b>{needs.length ? 'Your agents are stuck without you' : 'Your agents are back'}</b>
        <span className="crop">
          {/* The sentence above says so already, unless this is all there is to see. */}
          {folded &&
            [
              needs.length && (needs.length === 1 ? '1 question for you' : `${needs.length} questions for you`),
              answered.length && (answered.length === 1 ? '1 new answer' : `${answered.length} new answers`),
              failed.length && `${failed.length} without an answer`,
            ]
              .filter(Boolean)
              .join(' · ')}
        </span>
        <span className="grow" />
        {folded &&
          faces.map((role) => {
            const who = whoIs(agents, '', role)
            return <AgentFace key={role} role={who.role} name={who.name} size={20} />
          })}
      </button>
      {!folded && (
        <ul>
          {waiting.slice(0, 5).map((t) => (
            <li key={`${t.url}|${t.topic}`} data-state={standing(t)}>
              <button onClick={() => open(t)} title={t.asks ?? t.error ?? t.question}>
                <TalkMark talk={t} size={16} />
                <b className="crop">{t.name || t.question || t.title}</b>
                <span className="crop standing">{t.asks ?? t.error ?? 'New answer'}</span>
                <small className="crop">{t.url === deskUrl ? '' : t.about}</small>
                <time>{ago(t.at)}</time>
              </button>
            </li>
          ))}
          {waiting.length > 5 && <li className="quiet">{waiting.length - 5} more under Conversations</li>}
        </ul>
      )}
    </section>
  )
}
const roleOf = (t: Talk) =>
  t.agent && t.agent !== 'auto'
    ? t.agent
    : leadOf(t.mode ?? 'investigate', t.place?.sees?.review ?? t.url !== deskUrl)

export type { Questions }
