import { ExternalLink, Plug } from './icons'
import { ago, external, pretty, readable, type View } from './api'
import type { Write } from './discussions'
import { AttachedFiles } from './files'
import { Markdown } from './markdown'
import { Face } from './people'
import { SignOffList, type Reviewer } from './signoff'
import { agentName } from './speakers'

const date = (at?: string) =>
  at ? new Date(at).toLocaleDateString(undefined, { year: 'numeric', month: 'short', day: 'numeric' }) : ''

/** Everything about the pull request that isn't its code or its conversations. */
export function About({
  view,
  url,
  reviewers,
  checks,
  checked,
  write,
  connections,
}: {
  view: View
  url: string
  reviewers: Reviewer[]
  checks?: any
  checked: (report: any) => void
  write: Write
  connections: () => void
}) {
  const s = view.session,
    pr = s.pull_request,
    remote = !!view.capabilities?.remote,
    org = remote ? s.provider.organization : undefined
  const discarded = Object.entries<any>(s.deleted_drafts || {})
  return (
    <div className="scroll details">
      <h3>{pr.title}</h3>
      <div className="person">
        <Face name={pr.author.name || 'You'} id={pr.author.id} org={org} size={28} />
        <span className="grow">
          <b>{pr.author.name || 'You'}</b>
          {remote && <small>opened this {date(pr.created_at) || 'pull request'}</small>}
        </span>
        {remote && (
          <button className="text-btn" onClick={() => external(url)}>
            Azure DevOps <ExternalLink />
          </button>
        )}
      </div>
      <Markdown source={pr.description || 'No description provided.'} discussion />
      {remote && <AttachedFiles url={url} />}
      {!!pr.work_items?.length && (
        <section>
          <h4>Linked work items</h4>
          {pr.work_items.map((w: any) => (
            <button className="line-item" key={w.id} onClick={() => external(w.url)}>
              <span className="grow">
                <b>#{w.id}</b> {w.title}
              </span>
              <ExternalLink />
            </button>
          ))}
        </section>
      )}
      {remote && (
        <SignOffList
          reviewers={reviewers}
          org={org}
          url={pr.status === 'active' ? url : undefined}
          checks={checks}
          checked={checked}
        />
      )}
      {!!s.assessments?.length && (
        <section>
          <h4>Review workflows</h4>
          {s.assessments.map((a: any, i: number) => (
            <div className="line-item" key={i}>
              <span className="grow">
                <b>{agentName(a.origin.reviewer_id || a.origin.client_id)}</b>
                <small>{readable(a.result.summary)}</small>
              </span>
            </div>
          ))}
        </section>
      )}
      {!!discarded.length && (
        <section>
          <h4>Discarded drafts</h4>
          {discarded.map(([id, d]) => (
            <div key={id} className="line-item">
              <span className="grow">{d.body || d.note || pretty(d.operation_type)}</span>
              <button className="text-btn" onClick={() => write('restore', { id })}>
                Restore
              </button>
            </div>
          ))}
        </section>
      )}
      {!!s.history?.length && (
        <details className="log">
          <summary>What PowerReview did here · {Math.min(30, s.history.length)}</summary>
          {s.history
            .slice(-30)
            .reverse()
            .map((e: any, i: number) => (
              <div className="line-item" key={i}>
                <span className="grow crop">
                  {pretty(e.kind)} <small>{e.origin?.reviewer_id || e.actor}</small>
                </span>
                <time>{ago(e.at)}</time>
              </div>
            ))}
        </details>
      )}
      <button className="text-btn" onClick={connections}>
        <Plug />
        Evidence connections
      </button>
    </div>
  )
}
