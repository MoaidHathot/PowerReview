import { useState } from 'react'
import {
  AlertCircle,
  LoaderCircle,
  Trash2,
  CircleCheck,
  CircleX,
  Clock3,
  MessageCircleCheck,
  CircleDashed,
  CircleMinus,
} from 'lucide-react'
import { api, notify, ago, type Row } from './api'
import { Modal, Avatar } from './ui'

export const voteLabel = (v?: number) =>
  v === 10
    ? 'Approved'
    : v === 5
      ? 'Approved with suggestions'
      : v === -5
        ? 'Waiting for author'
        : v === -10
          ? 'Rejected'
          : 'No vote'
export function Vote({
  value,
  declined,
  required,
  caption,
}: {
  value?: number
  declined?: boolean
  required?: boolean
  caption?: string
}) {
  const Icon = declined
    ? CircleMinus
    : value === 10
      ? CircleCheck
      : value === 5
        ? MessageCircleCheck
        : value === -5
          ? Clock3
          : value === -10
            ? CircleX
            : CircleDashed
  const label = caption || (declined ? 'Declined' : !value && required ? 'Required' : voteLabel(value))
  return (
    <span
      className={
        'decision ' +
        (declined ? '' : value === -5 ? 'waiting' : value === -10 ? 'red' : value && value > 0 ? 'green' : '')
      }
      title={label}
    >
      <Icon />
      {label}
    </span>
  )
}
const date = (v?: string) => (v ? new Date(v).toLocaleString() : '')
export function VoteSummary({ row: r }: { row: Row }) {
  const [open, set] = useState(false)
  const votes = (r.reviewers || []).filter((v) => v.id !== r.myId && v.vote)
  const mostRecent = r.latestVote
  const detail = mostRecent
    ? `${mostRecent.id === r.myId ? 'You' : mostRecent.name}: ${voteLabel(mostRecent.vote)}`
    : votes.length === 1
      ? `${votes[0].display_name || votes[0].name}: ${voteLabel(votes[0].vote)}`
      : votes.length
        ? `${votes.length} others voted`
        : 'No other votes'
  if (r.local) return <span className="subtle">Private</span>
  return (
    <>
      <button
        className="vote-summary"
        aria-label={'Votes for #' + r.number}
        title={'You: ' + voteLabel(r.vote) + '\n' + detail}
        onClick={() => set(true)}
      >
        <b className="crop">
          <Vote value={r.vote} />
        </b>
        <small className="crop">{detail}</small>
      </button>
      {open && (
        <Modal title={'Votes · #' + r.number} close={() => set(false)}>
          <p>{r.title}</p>
          <small>
            Created {date(r.created)} · Updated {date(r.touched)} · {r.iteration || 'Unknown'} iterations
          </small>
          {mostRecent && (
            <div className="summary-box">
              Latest vote · {detail}
              <small> · {date(mostRecent.at)}</small>
            </div>
          )}
          <div className="person">
            <Avatar name="You" />
            <b className="grow">You</b>
            <Vote value={r.vote} />
          </div>
          {(r.reviewers || [])
            .filter((v) => v.id !== r.myId)
            .map((v, i) => (
              <div key={v.id || i} className="person">
                <Avatar name={v.display_name || v.name || 'Reviewer'} />
                <b className="grow">
                  {v.display_name || v.name}
                  {v.is_required ? ' · required' : ''}
                </b>
                <Vote value={v.vote} declined={v.has_declined} />
              </div>
            ))}
          {!mostRecent && (
            <small>Current votes. Azure has not supplied a timestamp for the latest decision.</small>
          )}
        </Modal>
      )}
    </>
  )
}

export function Dates({ row }: { row: Row }) {
  return (
    <div className="row-dates">
      <time dateTime={row.touched} title={'Updated ' + date(row.touched)}>
        {ago(row.touched) || '—'}
      </time>
      <time dateTime={row.created} title={'Created ' + date(row.created)}>
        {row.created ? ago(row.created) : '—'}
      </time>
    </div>
  )
}

export function DiscardSessions({
  items,
  close,
  done,
}: {
  items: Row[]
  close: () => void
  done: (urls: string[]) => void
}) {
  const [busy, wait] = useState(false),
    [count, processed] = useState(0),
    [failures, failed] = useState<string[]>([])
  const drafts = items.reduce((n, r) => n + r.draftCount, 0)
  async function discard() {
    wait(true)
    const removed: string[] = [],
      errors: string[] = []
    for (const row of items) {
      try {
        await api('discard', { url: row.url, revision: row.revision })
        removed.push(row.url)
      } catch (e: any) {
        errors.push(`${row.title}: ${e.message}`)
      }
      processed((n) => n + 1)
    }
    done(removed)
    wait(false)
    if (errors.length) {
      failed(errors)
      return
    }
    notify(`${removed.length} ${removed.length === 1 ? 'session' : 'sessions'} discarded`)
    close()
  }
  return (
    <Modal
      title={
        failures.length
          ? 'Some sessions were kept'
          : items.length === 1
            ? 'Discard this session?'
            : `Discard ${items.length} sessions?`
      }
      close={() => {
        if (!busy) close()
      }}
    >
      {failures.length ? (
        <>
          <p>{count - failures.length} discarded. Check these sessions:</p>
          {failures.map((message, i) => (
            <div key={i} className="warning">
              <AlertCircle />
              {message}
            </div>
          ))}
        </>
      ) : (
        <>
          <p>
            Remove local sessions, {drafts} unpublished drafts, private conversations and eligible work files.
            Published feedback, reviewer reports and original files stay intact.
          </p>
          <div className="discard-list">
            {items.map((row) => (
              <div key={row.url}>
                {row.number ? `#${row.number} · ` : ''}
                {row.title}
                {row.draftCount ? ` · ${row.draftCount} drafts` : ''}
              </div>
            ))}
          </div>
          {busy && <progress value={count} max={items.length} />}
        </>
      )}
      <div className="footer">
        <button disabled={busy} onClick={close}>
          {failures.length ? 'Close' : 'Cancel'}
        </button>
        {!failures.length && (
          <button className="primary destructive" disabled={busy} onClick={discard}>
            {busy ? <LoaderCircle className="spin" /> : <Trash2 />}
            {items.length === 1 ? 'Discard session' : `Discard ${items.length} sessions`}
          </button>
        )}
      </div>
    </Modal>
  )
}
