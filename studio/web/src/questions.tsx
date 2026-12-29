import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { AgentFace, leadOf, whoIs, type Agent, type Thinking } from './agents'
import { ago, api, notify, subjectKey, withdraw, type Chat } from './api'
import { AiAsks, AiMark, AiWorking } from './glyphs'
import { plain } from './changes'
import { ChevronRight, CircleAlert, Clock, Flag, Pin, Square, X } from './icons'
import { Panel } from './menu'
import { clock } from './progress'

/** Conversations that belong to no review live here. */
export const deskUrl = 'studio:desk'
/** What the agents get to see. */
export type Sees = { review: boolean; place: boolean; file: boolean }
/** What it takes to open a conversation again without the comment it started from. */
export type Place = Pick<
  Chat,
  'title' | 'anchor' | 'role' | 'parent' | 'commit' | 'basis' | 'destination' | 'historical' | 'run' | 'finding'
> & {
  version?: number
  /** How it was going: a conversation goes on the way it was left. */
  sees?: Sees
  alone?: boolean
  model?: string
  effort?: string
  profile?: string
}
/** A private conversation: what it is about, whether an answer is on its way, and whether one waits to be read. */
export type Talk = {
  url: string
  topic: string
  /** The place it is about, such as a file and its lines. */
  title: string
  /** What it is about, in a few words. */
  name?: string
  named?: boolean
  /** The pull request or document. */
  about: string
  at: string
  answers: number
  unseen: boolean
  error?: string
  place?: Place
  state?: 'working' | 'waiting'
  /** The last thing asked. */
  question?: string
  step?: string
  started?: string
  waiting: number
  mode?: Thinking
  agent?: string
  /** The conversation it branched off from. */
  from?: string
  pinned?: boolean
  settled?: boolean
  /** What an agent needs to know before it can go on. */
  asks?: string
  /** You will get to that question. It no longer counts as waiting. */
  later?: boolean
  /** Something typed here was never sent. */
  unsent?: boolean
  /** What came of it, and when that was written down. */
  conclusion?: string
  concluded?: string
  /** Comments that came out of it, by draft, with the answer each was written from. */
  wrote?: { draft: string; message?: string }[]
  /** Who is helping with the answer right now. */
  team?: string[]
}

/** How a conversation was left. It outlives its frame, so moving it to another one or looking at a second loses nothing. */
export type Left = {
  mode?: Thinking
  sees?: Sees
  /** Whoever answers, with everything decided about that. */
  who?: any
  attached?: any[]
  decided?: boolean
  /** What was said, as far as it was read. */
  said?: any
  /** Where the reader was, unless that was the end. */
  top?: number
}

const keyOf = (t: { url: string; topic: string }) => `${subjectKey(t.url)}|${t.topic}`
/** Any number of conversations can be about one place. The first is called like the place itself. */
export const placeOf = (topic: string) => topic.replace(/~[0-9a-f]{8}$/, '')
export const anotherAbout = (topic: string) =>
  `${placeOf(topic)}~${Array.from(crypto.getRandomValues(new Uint8Array(4)), (n) => n.toString(16).padStart(2, '0')).join('')}`

/** Every private conversation this window knows about. Questions are answered in the background, so this is how
 * a comment, a tab and the header learn that an answer is on its way or has arrived. */
export function useQuestions(urls: string[], open: (talk: Talk) => void) {
  const [talks, set] = useState<Talk[]>([])
  const known = useRef<Map<string, Talk> | undefined>(undefined),
    reading = useRef(new Set<string>()),
    drafts = useRef(new Map<string, string>()),
    leftovers = useRef(new Map<string, Left>()),
    saving = useRef(new Map<string, number>()),
    latest = useRef({ urls, open })
  latest.current = { urls, open }
  const seen = (t: Talk) => {
    t.unseen = false
    withdraw(keyOf(t))
    void api('conversation_seen', { url: t.url, topic: t.topic }).catch(() => {})
  }
  const load = useCallback(async () => {
    const list = await api<Talk[]>('questions', { urls: [deskUrl, ...latest.current.urls] })
    const before = known.current
    known.current = new Map(list.map((t) => [keyOf(t), t]))
    for (const t of list) {
      const old = before?.get(keyOf(t))
      // Read elsewhere, or asked again: what the message said no longer holds.
      if (old?.unseen && !t.unseen) withdraw(keyOf(t))
      if (!t.unseen) continue
      if (reading.current.has(keyOf(t)) && document.hasFocus()) {
        seen(t)
        continue
      }
      if (!old?.state || (t.answers === old.answers && t.error === old.error)) continue
      const name = t.name || t.title || t.about,
        go = {
          label: t.error ? 'See why' : t.asks ? 'Answer' : 'Read it',
          run: () => latest.current.open(t),
        }
      const short = (text: string) => (text.length > 150 ? text.slice(0, 149).trimEnd() + '…' : text)
      // The whole reason is in the conversation.
      if (t.error) notify(`No answer · ${name}: ${short(t.error)}`, true, go, keyOf(t))
      else if (t.asks) notify(`You are asked · ${short(t.asks)}`, false, go, keyOf(t))
      else notify(`Answer ready · ${name}`, false, go, keyOf(t))
    }
    set((old) => (JSON.stringify(old) === JSON.stringify(list) ? old : list))
  }, [])
  const busy = talks.some((t) => t.state)
  useEffect(() => {
    let live = true,
      timer = 0
    const tick = async () => {
      await load().catch(() => {})
      // Nothing changes by itself while no question is open.
      if (live && busy) timer = window.setTimeout(tick, 1200)
    }
    void tick()
    const now = () => void load().catch(() => {})
    window.addEventListener('focus', now)
    return () => {
      live = false
      window.clearTimeout(timer)
      window.removeEventListener('focus', now)
    }
  }, [busy, urls.join('\n'), load])
  return useMemo(
    () => ({
      talks,
      refresh: load,
      of: (url: string) => talks.filter((t) => subjectKey(t.url) === subjectKey(url)),
      // What was read last counts, not what was on screen when somebody clicked: a branch is a moment old when it opens.
      find: (url: string, topic: string) => known.current?.get(keyOf({ url, topic })),
      /** A conversation is on screen. Its answers are read as they arrive, until this is undone. */
      read: (url: string, topic: string) => {
        const key = keyOf({ url, topic })
        reading.current.add(key)
        const t = known.current?.get(key)
        if (t?.unseen) {
          seen(t)
          set((old) => old.map((o) => (keyOf(o) === key ? { ...o, unseen: false } : o)))
        }
        return () => void reading.current.delete(key)
      },
      /** What was being written in a conversation, for when the reader comes back to it, also after a restart. */
      draft: (url: string, topic: string) => drafts.current.get(keyOf({ url, topic })),
      keep: (url: string, topic: string, text: string) => {
        const key = keyOf({ url, topic })
        if ((drafts.current.get(key) ?? '') === text) return
        drafts.current.set(key, text)
        window.clearTimeout(saving.current.get(key))
        const save = () => {
          saving.current.delete(key)
          void api('conversation_set', { url, topic, unsent: drafts.current.get(key) ?? '' }).catch(() => {})
        }
        // Sending empties the box, and the server knows about that already.
        if (text) saving.current.set(key, window.setTimeout(save, 700))
        else save()
      },
      /** How it was left. The record can be written to. */
      left: (url: string, topic: string) => {
        const key = keyOf({ url, topic })
        if (!leftovers.current.has(key)) leftovers.current.set(key, {})
        return leftovers.current.get(key)!
      },
      forget: (url: string, topic: string) => {
        const key = keyOf({ url, topic })
        window.clearTimeout(saving.current.get(key))
        leftovers.current.delete(key)
        drafts.current.delete(key)
      },
      reset: () => {
        known.current = undefined
        leftovers.current.clear()
        reading.current.clear()
        drafts.current.clear()
        set([])
      },
    }),
    [talks, load],
  )
}
export type Questions = ReturnType<typeof useQuestions>

/** How a set of conversations stands, for one line of text. */
export function tally(talks: Talk[]) {
  const working = talks.filter((t) => t.state === 'working'),
    needs = talks.filter((t) => t.asks && !t.later && !t.state),
    unseen = talks.filter((t) => t.unseen && !t.state && !needs.includes(t))
  return {
    working,
    /** Agents that can't go on without the user. */
    needs,
    /** Questions still without an answer, including those in line behind another. */
    open: working.length + talks.reduce((n, t) => n + t.waiting, 0),
    failed: unseen.filter((t) => t.error),
    answered: unseen.filter((t) => !t.error),
    /** Whatever deserves a look now, the most urgent first. */
    news: [...needs, ...talks.filter((t) => t.state), ...unseen],
  }
}
/** One word for how a conversation stands. Styles and tests go by it. */
export const standing = (t: Talk) =>
  t.state ??
  (t.asks && !t.later ? 'needs' : t.unseen ? (t.error ? 'failed' : 'answered') : t.settled ? 'settled' : 'read')

/** A running clock that keeps itself up to date. */
export function Timer({ since }: { since: string }) {
  const [now, set] = useState(Date.now())
  useEffect(() => {
    const t = setInterval(() => set(Date.now()), 1000)
    return () => clearInterval(t)
  }, [])
  return <time>{clock((now - Date.parse(since)) / 1000)}</time>
}

export function TalkMark({ talk, size = 17 }: { talk: Talk; size?: number }) {
  switch (standing(talk)) {
    case 'working':
      return <AiWorking size={size} className="ai-text" />
    case 'waiting':
      return <Clock className="ai-text" />
    case 'needs':
      return <AiAsks size={size} className="need-text" />
    case 'failed':
      return <CircleAlert className="no" />
    default:
      return <AiMark size={size} className={talk.unseen ? 'ai-text' : 'quiet'} />
  }
}

/** The same as a single sign, for a comment that has only one line. */
export function TalkSign({ talks = [] }: { talks?: Talk[] }) {
  const lead = tally(talks).news[0]
  return lead ? <TalkMark talk={lead} size={15} /> : null
}
const asking = (n: number) => (n === 1 ? 'An agent asks you' : `${n} agents ask you`)

/** What a comment's own conversations are doing, across the top of its card. */
export function TalkStrip({ talks, open }: { talks: Talk[]; open: (talk: Talk) => void }) {
  const { needs, open: waiting, failed, answered, news } = tally(talks)
  const lead = news[0]
  if (!lead) return null
  const state = standing(lead)
  return (
    <button
      className="talk-strip"
      data-state={state === 'waiting' ? 'working' : state}
      title="Open this private conversation"
      onClick={(e) => {
        e.stopPropagation()
        open(lead)
      }}
    >
      <TalkMark talk={lead} size={15} />
      {state === 'needs' ? (
        <>
          <b>{asking(needs.length)}</b>
          <span className="crop">{lead.asks}</span>
          <span className="grow" />
          <span className="go">Answer</span>
          <ChevronRight />
        </>
      ) : lead.state ? (
        <>
          <b>
            {waiting > 1
              ? `Answering ${waiting} questions`
              : lead.state === 'working'
                ? 'Answering'
                : 'Question in line'}
          </b>
          <span className="crop">{lead.step}</span>
          <span className="grow" />
          {lead.started && <Timer since={lead.started} />}
        </>
      ) : (
        <>
          <b>
            {failed.length
              ? 'No answer'
              : answered.length > 1
                ? `${answered.length} new answers`
                : 'New answer'}
          </b>
          <span className="crop">{lead.error}</span>
          <span className="grow" />
          <span className="go">{failed.length ? 'See why' : 'Read it'}</span>
          <ChevronRight />
        </>
      )}
    </button>
  )
}

const rank = { needs: 0, working: 1, waiting: 2, failed: 3, answered: 3, read: 4, settled: 5 }
/** What needs you first, then what is new, then what you pinned, then by time. */
export const byUrgency = (a: Talk, b: Talk) =>
  rank[standing(a)] - rank[standing(b)] || +!!b.pinned - +!!a.pinned || b.at.localeCompare(a.at)

/** Conversations as rows: what each is about, who answers, and where it stands. */
export function TalkList({
  talks,
  open,
  name = (t) => t.title || 'Private conversation',
  about = false,
  current,
  refresh,
  agents = [],
  found,
}: {
  talks: Talk[]
  open: (talk: Talk) => void
  /** The place a conversation is about. */
  name?: (talk: Talk) => string
  /** Say which review each belongs to. */
  about?: boolean
  current?: string
  refresh: () => Promise<void>
  agents?: Agent[]
  /** Where the words somebody looked for are. */
  found?: Map<string, string>
}) {
  return (
    <ul className="talks">
      {[...talks].sort(byUrgency).map((t) => {
        const state = standing(t),
          place = name(t),
          hit = found?.get(`${t.url}|${t.topic}`)
        const who = whoIs(
          agents,
          '',
          t.agent && t.agent !== 'auto'
            ? t.agent
            : leadOf(t.mode ?? 'investigate', t.place?.sees?.review ?? t.url !== deskUrl),
        )
        return (
          <li key={keyOf(t)} data-state={state}>
            <button
              className="talk"
              aria-current={(t.topic === current && t.url === talks[0]?.url) || undefined}
              onClick={() => open(t)}
            >
              {state === 'read' || state === 'settled' ? (
                <AgentFace role={who.role} name={who.name} size={22} />
              ) : (
                <TalkMark talk={t} />
              )}
              <span className="grow">
                <b className="crop">{t.name || t.question || place}</b>
                <small className="crop">{[place, about && t.about].filter(Boolean).join(' · ')}</small>
                {hit ? (
                  <span className="crop asked-for">{hit}</span>
                ) : t.conclusion && !t.state && state !== 'needs' ? (
                  <span className="asked-for concluded" title={plain(t.conclusion)}>
                    <Flag />
                    <span className="crop">{plain(t.conclusion)}</span>
                  </span>
                ) : (
                  state !== 'needs' &&
                  t.name &&
                  t.question && <span className="crop asked-for">{t.question}</span>
                )}
                <small className="crop standing">
                  {state === 'needs' ? (
                    t.asks
                  ) : t.state ? (
                    <>
                      {t.state === 'working' ? t.step : 'Waiting for its turn'}
                      {t.started && (
                        <>
                          {' · '}
                          <Timer since={t.started} />
                        </>
                      )}
                      {t.waiting > 0 && t.state === 'working' && ` · ${t.waiting} more in line`}
                    </>
                  ) : t.unseen ? (
                    t.error || 'New answer'
                  ) : (
                    [
                      t.asks && 'Waits for your answer',
                      t.settled && 'Settled',
                      `${t.answers} ${t.answers === 1 ? 'answer' : 'answers'}`,
                      ago(t.at),
                      t.unsent && 'unsent text',
                    ]
                      .filter(Boolean)
                      .join(' · ')
                  )}
                </small>
              </span>
              {t.pinned && <Pin className="pinned" />}
            </button>
            {t.state && (
              <button
                className="icon"
                title={
                  t.state === 'working'
                    ? t.waiting
                      ? 'Stop, and take back the rest'
                      : 'Stop'
                    : t.waiting > 1
                      ? 'Take them back'
                      : 'Take it back'
                }
                onClick={() =>
                  api('stop', { url: t.url, topic: t.topic })
                    .then(refresh)
                    .catch((e) => notify(e.message, true))
                }
              >
                {t.state === 'working' ? <Square /> : <X />}
              </button>
            )}
          </li>
        )
      })}
    </ul>
  )
}

/** Beside what the AI made of this version: who needs you, what is being answered right now, and what came back. */
export function Asking({
  talks,
  open,
  name,
  refresh,
  agents,
}: {
  talks: Talk[]
  open: (talk: Talk) => void
  name: (talk: Talk) => string
  refresh: () => Promise<void>
  agents: Agent[]
}) {
  const owner = useRef<HTMLButtonElement>(null)
  const [list, show] = useState(false)
  const { needs, open: waiting, failed, answered, news } = tally(talks)
  const lead = news[0]
  if (!lead) return null
  const state = standing(lead)
  const go = (t: Talk) => {
    show(false)
    open(t)
  }
  return (
    <>
      <button
        ref={owner}
        className="asking"
        data-state={
          state === 'waiting' ? 'working' : state === 'failed' && answered.length ? 'answered' : state
        }
        aria-expanded={news.length > 1 ? list : undefined}
        aria-label="Your questions"
        title={news.length > 1 ? 'Show your questions' : `Open the conversation · ${lead.name || name(lead)}`}
        onClick={() => (news.length > 1 ? show(!list) : go(lead))}
      >
        <TalkMark talk={lead} size={19} />
        <span className="signoff-text">
          <b>
            {needs.length
              ? asking(needs.length)
              : waiting
                ? waiting === 1
                  ? 'Answering you'
                  : `Answering ${waiting} questions`
                : answered.length
                  ? answered.length === 1
                    ? 'New answer'
                    : `${answered.length} new answers`
                  : failed.length === 1
                    ? 'No answer'
                    : `${failed.length} without an answer`}
          </b>
          <small className="crop">
            {needs.length ? (
              lead.asks
            ) : lead.state ? (
              <>
                {lead.step ?? 'Waiting for its turn'}
                {lead.started && (
                  <>
                    {' · '}
                    <Timer since={lead.started} />
                  </>
                )}
              </>
            ) : news.length === 1 ? (
              lead.name || name(lead)
            ) : (
              'Choose one to read'
            )}
          </small>
        </span>
      </button>
      {list && (
        <Panel anchor={owner} close={() => show(false)} label="Your questions" className="tray" align="end">
          <TalkList talks={news} open={go} name={name} refresh={refresh} agents={agents} />
        </Panel>
      )}
    </>
  )
}
