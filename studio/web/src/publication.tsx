import { useState } from 'react'
import { LoaderCircle, Paperclip, RefreshCw, Send, SquareCheckBig } from './icons'
import { api, notify, type Comment } from './api'
import { Modal } from './ui'
import { filesIn } from './files'
import { Markdown } from './markdown'
import type { Write } from './discussions'

type Preview = { revision: number; operations: { id: string; blocked: boolean }[] }
type Props = {
  url: string
  preview: Preview
  revision: number
  drafts: Comment[]
  write: Write
  load: () => Promise<void>
  close: () => void
}

// Each confirmation binds a fixed set of IDs to a server-side revision. Items
// created by a background review must never silently join the user's selection.
export function Submission({ url, preview, revision, drafts, write, load, close }: Props) {
  const [plan, update] = useState(preview),
    [busy, wait] = useState(false),
    [publishing, setPublishing] = useState(false),
    [error, fail] = useState('')
  const [ids, select] = useState(() => preview.operations.filter((o) => !o.blocked).map((o) => o.id))
  const changed = revision !== plan.revision
  const files = new Set(
    drafts.filter((c) => ids.includes(c.id)).flatMap((c) => filesIn(c.body).map((f) => f.source)),
  ).size
  const blocked = plan.operations.filter((o) => o.blocked).map((o) => o.id)
  async function refresh(adding?: string) {
    const next = await api<Preview>('preview', { url })
    select((old) =>
      next.operations.filter((o) => !o.blocked && (o.id === adding || old.includes(o.id))).map((o) => o.id),
    )
    update(next)
    await load()
  }
  async function perform(f: () => Promise<void>) {
    if (busy) return
    wait(true)
    fail('')
    try {
      await f()
    } catch (e: any) {
      fail(e.message)
    } finally {
      wait(false)
    }
  }
  async function submit() {
    setPublishing(true)
    const result = await api('submit', { url, ids, revision: plan.revision }).finally(() =>
      setPublishing(false),
    )
    await load()
    if (result.failed) {
      fail(
        `${result.submitted} submitted · ${result.failed} failed. ${result.errors.map((x: any) => x.error).join(' ')}`,
      )
      await refresh()
    } else {
      close()
      notify(`${result.submitted} submitted to Azure DevOps`)
    }
  }
  return (
    <Modal
      title="Submit review"
      close={() => {
        if (!busy) close()
      }}
      wide
    >
      <p>Approve drafts here and select the items to publish. Your vote is separate.</p>
      {publishing && (
        <div className="warning">
          <LoaderCircle className="spin" />
          Waiting for Azure DevOps to confirm {ids.length} selected operations…
        </div>
      )}
      {changed && !busy && (
        <div className="warning">
          The review changed.{' '}
          <button onClick={() => perform(() => refresh())}>
            <RefreshCw />
            Refresh preview
          </button>
        </div>
      )}
      {!drafts.length && <p>No unpublished drafts.</p>}
      <div className="submission-list">
        {[...drafts.filter((c) => c.status === 'pending'), ...drafts.filter((c) => c.status !== 'pending')].map(
          (c) => {
            const ready = c.status === 'pending',
              locked = blocked.includes(c.id)
            return (
              <div key={c.id} className="choice">
                <input
                  type="checkbox"
                  aria-label={'Include ' + (c.title || c.file || 'general comment')}
                  disabled={!ready || locked || busy || changed}
                  checked={ids.includes(c.id)}
                  onChange={(e) => select(e.target.checked ? [...ids, c.id] : ids.filter((id) => id !== c.id))}
                />
                <div className="grow">
                  <b>
                    {c.title || c.file || 'General'}
                    {c.start ? ' · L' + c.start : ''}
                  </b>
                  <small>
                    {c.author}
                    {c.raw.original_body ? ' · edited' : ''}
                    {c.stale ? (c.raw.thread_id ? ' · discussion changed' : ' · check the location') : ''}
                    {locked ? ' · blocked' : ''}
                  </small>
                  <Markdown source={c.body} discussion file={c.file} />
                </div>
                <button
                  className="outline"
                  disabled={busy || changed || c.raw.submission_in_progress || (!ready && c.stale)}
                  onClick={() =>
                    perform(async () => {
                      if (await write(ready ? 'unapprove' : 'approve', { id: c.id })) await refresh(c.id)
                      else fail('Review changed. Refresh the preview and try again.')
                    })
                  }
                >
                  {ready ? (
                    <>
                      <SquareCheckBig />
                      Unapprove
                    </>
                  ) : (
                    'Approve'
                  )}
                </button>
              </div>
            )
          },
        )}
      </div>
      {files > 0 && (
        <p className="files-along">
          <Paperclip />
          {files === 1 ? '1 file goes' : `${files} files go`} to Azure DevOps with{' '}
          {ids.length === 1 ? 'it' : 'them'}. Everyone who can read the pull request can open{' '}
          {files === 1 ? 'it' : 'them'}.
        </p>
      )}
      {!!blocked.length && (
        <div className="warning">
          Blocked items are excluded. Check changed discussions, earlier line locations or unconfirmed
          submissions.
        </div>
      )}
      {error && <div className="warning">{error}</div>}
      <div className="footer">
        <button disabled={busy} onClick={close}>
          Cancel
        </button>
        <button className="primary" disabled={!ids.length || busy || changed} onClick={() => perform(submit)}>
          <Send />
          Submit {ids.length} approved
        </button>
      </div>
    </Modal>
  )
}
