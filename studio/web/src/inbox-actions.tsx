import { useState } from 'react'
import { AlertCircle, LoaderCircle, Trash2 } from './icons'
import { api, notify, type Row } from './api'
import { Modal } from './ui'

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
