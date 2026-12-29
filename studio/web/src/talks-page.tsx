import { useEffect, useMemo, useState } from 'react'
import { api, report, subjectKey, type Chat, type Settings, type Setup, type WritingSettings } from './api'
import { Conversation } from './conversation'
import { ProofDialog, type Proof } from './evidence'
import { anotherAbout, deskUrl, type Questions, type Talk } from './questions'
import { TalkIndex, talkName } from './talks'
import { Habits } from './writing'

const fresh = (): Chat => ({ topic: anotherAbout('desk'), title: 'General' })

/** Every conversation there is. Those that belong to no review happen right here, the others in their review. */
export default function ConversationsPage({
  setup,
  questions,
  chat,
  open,
  converse,
  prefer,
}: {
  setup: Setup
  questions: Questions
  /** The one being read. It is remembered while other pages are open. */
  chat?: Chat
  open: (chat: Chat) => void
  /** Go on with one of a review, in that review. */
  converse: (talk: Talk) => void
  prefer: (change: Partial<Settings>) => void
}) {
  const [all, set] = useState<Talk[]>([]),
    [proof, showProof] = useState<Proof>(),
    [blank] = useState(fresh)
  const current = chat ?? blank
  useEffect(() => {
    if (!chat) open(blank)
  }, [chat])
  // The shared list knows what goes on now. Everything older is only asked for here.
  useEffect(() => {
    let live = true
    api<{ talk: Talk }[]>('conversations')
      .then((rows) => {
        if (live) set(rows.map((r) => r.talk))
      })
      .catch(report)
    return () => {
      live = false
    }
  }, [questions.talks])
  const talks = useMemo(() => {
    const key = (t: Talk) => `${subjectKey(t.url)}|${t.topic}`
    return [...new Map([...all, ...questions.talks].map((t) => [key(t), t])).values()]
  }, [all, questions.talks])
  const habits = useMemo(
    () => ({
      url: '',
      files: [],
      settings: setup.settings.writing,
      change: (writing: Partial<WritingSettings>) =>
        prefer({ writing: { ...setup.settings.writing, ...writing } }),
    }),
    [setup],
  )
  return (
    <Habits.Provider value={habits}>
      <section className="talk-room of-page">
        <TalkIndex
          talks={talks}
          agents={setup.agents}
          about
          current={current.topic}
          name={(t) => (t.url === deskUrl ? '' : t.title)}
          open={(t) => (t.url === deskUrl ? open({ topic: t.topic, title: 'General' }) : converse(t))}
          start={() => open(fresh())}
          refresh={questions.refresh}
        />
        <Conversation
          key={current.topic}
          url={deskUrl}
          chat={current}
          setup={setup}
          questions={questions}
          frame="page"
          place={talkName(current)}
          proof={showProof}
          converse={(topic) => open({ topic, title: 'General' })}
          gone={() => open(fresh())}
        />
      </section>
      {proof && <ProofDialog item={proof} url={deskUrl} close={() => showProof(undefined)} />}
    </Habits.Provider>
  )
}
