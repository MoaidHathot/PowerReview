import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { ago, api, notify, subjectKey, withdraw, type Chat } from './api'
import { AiMark, AiWorking } from './glyphs'
import { ChevronRight, CircleAlert, Clock, Square, X } from './icons'
import { Panel } from './menu'
import { clock } from './progress'

/** What it takes to open a conversation again without the comment it started from. */
export type Place = Pick<
  Chat,
  'title' | 'anchor' | 'role' | 'parent' | 'commit' | 'basis' | 'destination' | 'historical' | 'run' | 'finding'
> & { version?: number }
/** A private conversation: what it is about, whether an answer is on its way, and whether one waits to be read. */
export type Talk = {
  url: string
  topic: string
  title: string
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
}

const keyOf = (t: { url: string; topic: string }) => `${subjectKey(t.url)}|${t.topic}`

/** Every private conversation this window knows about. Questions are answered in the background, so this is how
 * a comment, a tab and the header learn that an answer is on its way or has arrived. */
export function useQuestions(urls: string[], open: (talk: Talk) => void) {
  const [talks, set] = useState<Talk[]>([])
  const known = useRef<Map<string, Talk> | undefined>(undefined),
    reading = useRef(''),
    drafts = useRef(new Map<string, string>()),
    latest = useRef({ urls, open })
  latest.current = { urls, open }
  const seen = (t: Talk) => {
    t.unseen = false
    withdraw(keyOf(t))
    void api('conversation_seen', { url: t.url, topic: t.topic }).catch(() => {})
  }
  const load = useCallback(async () => {
    const list = await api<Talk[]>('questions', { urls: latest.current.urls })
    const before = known.current
    known.current = new Map(list.map((t) => [keyOf(t), t]))
    for (const t of list) {
      const old = before?.get(keyOf(t))
      // Read elsewhere, or asked again: what the message said no longer holds.
      if (old?.unseen && !t.unseen) withdraw(keyOf(t))
      if (!t.unseen) continue
      if (reading.current === keyOf(t) && document.hasFocus()) {
        seen(t)
        continue
      }
      if (!old?.state || (t.answers === old.answers && t.error === old.error)) continue
      const name = t.title || t.about,
        go = { label: t.error ? 'See why' : 'Read it', run: () => latest.current.open(t) }
      // The whole reason is in the conversation.
      const why = t.error && t.error.length > 150 ? t.error.slice(0, 149).trimEnd() + '…' : t.error
      if (t.error) notify(`No answer · ${name}: ${why}`, true, go, keyOf(t))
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
      find: (url: string, topic: string) => talks.find((t) => keyOf(t) === keyOf({ url, topic })),
      /** The conversation on screen. Its answers are read as they arrive. */
      read: (url?: string, topic = '') => {
        reading.current = url ? keyOf({ url, topic }) : ''
        const t = url ? known.current?.get(reading.current) : undefined
        if (!t?.unseen) return
        seen(t)
        set((old) => old.map((o) => (keyOf(o) === keyOf(t) ? { ...o, unseen: false } : o)))
      },
      /** What was being written in a conversation, for when the reader comes back to it. */
      draft: (url: string, topic: string) => drafts.current.get(keyOf({ url, topic })) ?? '',
      keep: (url: string, topic: string, text: string) => {
        if (text) drafts.current.set(keyOf({ url, topic }), text)
        else drafts.current.delete(keyOf({ url, topic }))
      },
      reset: () => {
        known.current = undefined
        reading.current = ''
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
    unseen = talks.filter((t) => t.unseen && !t.state)
  return {
    working,
    /** Questions still without an answer, including those in line behind another. */
    open: working.length + talks.reduce((n, t) => n + t.waiting, 0),
    failed: unseen.filter((t) => t.error),
    answered: unseen.filter((t) => !t.error),
    /** Whatever deserves a look now. */
    news: [...talks.filter((t) => t.state), ...unseen],
  }
}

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
  return talk.state === 'working' ? (
    <AiWorking size={size} className="ai-text" />
  ) : talk.state ? (
    <Clock className="ai-text" />
  ) : talk.unseen && talk.error ? (
    <CircleAlert className="no" />
  ) : (
    <AiMark size={size} className={talk.unseen ? 'ai-text' : 'quiet'} />
  )
}

/** The same as a single sign, for a comment that has only one line. */
export function TalkSign({ talks = [] }: { talks?: Talk[] }) {
  const { working, news } = tally(talks),
    lead = working[0] ?? news[0]
  return lead ? <TalkMark talk={lead} size={15} /> : null
}

/** What a comment's own conversations are doing, across the top of its card. */
export function TalkStrip({ talks, open }: { talks: Talk[]; open: (talk: Talk) => void }) {
  const { working, open: waiting, failed, answered, news } = tally(talks)
  const lead = working[0] ?? news[0]
  if (!lead) return null
  return (
    <button
      className="talk-strip"
      data-state={lead.state ? 'working' : failed.length ? 'failed' : 'answered'}
      title="Open this private conversation"
      onClick={(e) => {
        e.stopPropagation()
        open(lead)
      }}
    >
      <TalkMark talk={lead} size={15} />
      {lead.state ? (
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

/** Conversations as rows: what each is about, and where it stands. */
export function TalkList({
  talks,
  open,
  name = (t) => t.title || 'Private conversation',
  about = false,
  current,
  refresh,
}: {
  talks: Talk[]
  open: (talk: Talk) => void
  name?: (talk: Talk) => string
  /** Say which review each belongs to. */
  about?: boolean
  current?: string
  refresh: () => Promise<void>
}) {
  const order = (t: Talk) => (t.state === 'working' ? 0 : t.state ? 1 : t.unseen ? 2 : 3)
  return (
    <ul className="talks">
      {[...talks]
        .sort((a, b) => order(a) - order(b) || b.at.localeCompare(a.at))
        .map((t) => (
          <li key={keyOf(t)} data-state={t.state ?? (t.unseen ? (t.error ? 'failed' : 'answered') : 'read')}>
            <button className="talk" aria-current={t.topic === current || undefined} onClick={() => open(t)}>
              <TalkMark talk={t} />
              <span className="grow">
                <b className="crop">{name(t)}</b>
                {about && <small className="crop">{t.about}</small>}
                {t.question && <span className="crop asked-for">{t.question}</span>}
                <small className="crop">
                  {t.state ? (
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
                    `${t.answers} ${t.answers === 1 ? 'answer' : 'answers'} · ${ago(t.at)}`
                  )}
                </small>
              </span>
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
        ))}
    </ul>
  )
}

/** Beside what the AI made of this version: what it is answering for you right now, and what came back. */
export function Asking({
  talks,
  open,
  name,
  refresh,
}: {
  talks: Talk[]
  open: (talk: Talk) => void
  name: (talk: Talk) => string
  refresh: () => Promise<void>
}) {
  const owner = useRef<HTMLButtonElement>(null)
  const [list, show] = useState(false)
  const { working, open: waiting, failed, answered, news } = tally(talks)
  const lead = working[0] ?? news[0]
  if (!lead) return null
  const go = (t: Talk) => {
    show(false)
    open(t)
  }
  return (
    <>
      <button
        ref={owner}
        className="asking"
        data-state={lead.state ? 'working' : failed.length && !answered.length ? 'failed' : 'answered'}
        aria-expanded={news.length > 1 ? list : undefined}
        aria-label="Your questions"
        title={news.length > 1 ? 'Show your questions' : `Open the conversation · ${name(lead)}`}
        onClick={() => (news.length > 1 ? show(!list) : go(lead))}
      >
        <TalkMark talk={lead} size={19} />
        <span className="signoff-text">
          <b>
            {waiting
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
            {lead.state ? (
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
              name(lead)
            ) : (
              'Choose one to read'
            )}
          </small>
        </span>
      </button>
      {list && (
        <Panel anchor={owner} close={() => show(false)} label="Your questions" className="tray" align="end">
          <TalkList talks={news} open={go} name={name} refresh={refresh} />
        </Panel>
      )}
    </>
  )
}
