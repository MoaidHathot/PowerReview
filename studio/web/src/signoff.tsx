import { useEffect, useRef, useState } from 'react'
import { ExternalLink, LoaderCircle, RefreshCw } from './icons'
import { ago, api, external, type Voter } from './api'
import { firstName, type Tone } from './changes'
import { VoteGlyph } from './glyphs'
import { Panel } from './menu'
import { Face } from './people'

export type Reviewer = {
  id: string
  name: string
  vote: number
  required: boolean
  declined: boolean
  group: boolean
  me: boolean
}
export const voteText: Record<string, string> = {
  '10': 'Approved',
  '5': 'Approved with suggestions',
  '0': 'No vote yet',
  '-5': 'Waiting for author',
  '-10': 'Rejected',
}

// Discovery and a saved session describe reviewers slightly differently.
export function reviewersOf(list?: (Voter | any)[], me?: string): Reviewer[] {
  return (list ?? [])
    .map((r) => ({
      id: String(r.id ?? ''),
      name: String(r.name || r.display_name || 'Reviewer').replace(/^\[[^\]]*\]\\/, ''),
      vote: r.vote ?? 0,
      required: !!r.is_required,
      declined: !!r.has_declined,
      group: !!r.is_container,
      me: !!me && String(r.id).toLowerCase() === me.toLowerCase(),
    }))
    .sort(
      (a, b) =>
        Number(b.required) - Number(a.required) ||
        Number(!!b.vote) - Number(!!a.vote) ||
        Number(b.me) - Number(a.me) ||
        a.name.localeCompare(b.name),
    )
}

/** A vote as people see it everywhere else in Studio: a stamp and its words. */
export function VoteLabel({ vote, text }: { vote: number; text?: string }) {
  return (
    <span className="vote-label" data-vote={vote}>
      <i className="stamp">
        <VoteGlyph vote={vote} />
      </i>
      {text ?? voteText[String(vote)]}
    </span>
  )
}

export type Verdict = { text: string; detail: string; tone: Tone; rank: number }
/** Where the approval stands, worst news first. Votes describe people; branch
 * policies can still block a PR that everyone approved. */
export function verdict(reviewers: Reviewer[]): Verdict {
  const said = (vote: number) => reviewers.filter((r) => r.vote === vote && !r.declined)
  const names = (rs: Reviewer[]) =>
    rs.length > 2
      ? `${firstName(rs[0].name)} and ${rs.length - 1} others`
      : rs.map((r) => (r.me ? 'You' : firstName(r.name))).join(' and ')
  const rejected = said(-10),
    waiting = said(-5),
    approved = reviewers.filter((r) => r.vote > 0 && !r.declined)
  const required = reviewers.filter((r) => r.required),
    missing = required.filter((r) => r.vote <= 0 || r.declined)
  const tally = required.length ? `${required.length - missing.length} of ${required.length} required` : ''
  if (rejected.length) return { text: 'Rejected', detail: `by ${names(rejected)}`, tone: 'no', rank: 0 }
  if (waiting.length)
    return { text: 'Waiting for author', detail: `${names(waiting)} asked for changes`, tone: 'wait', rank: 1 }
  if (missing.length)
    return {
      text: tally,
      detail: `${names(missing)} still ${missing.length === 1 && !missing[0].me ? 'needs' : 'need'} to approve`,
      tone: '',
      rank: 3,
    }
  if (required.length) return { text: 'Required approvals in', detail: names(approved), tone: 'ok', rank: 5 }
  if (approved.length)
    return { text: `${approved.length} approved`, detail: names(approved), tone: 'ok', rank: 4 }
  return reviewers.length
    ? {
        text: 'No votes yet',
        detail: `${reviewers.length} ${reviewers.length === 1 ? 'reviewer' : 'reviewers'}`,
        tone: '',
        rank: 2,
      }
    : { text: 'No reviewers', detail: '', tone: '', rank: 6 }
}

export function Signature({
  reviewer: r,
  org,
  size = 26,
}: {
  reviewer: Reviewer
  org?: string
  size?: number
}) {
  const state = r.declined ? 'Declined' : (voteText[String(r.vote)] ?? 'Voted')
  return (
    <span
      className={'signature' + (r.required ? ' required' : '') + (r.me ? ' me' : '')}
      data-vote={r.declined ? 'declined' : r.vote}
    >
      <Face
        name={r.name}
        id={r.id}
        org={org}
        size={size}
        kind={r.group ? 'group' : 'person'}
        title={`${r.me ? 'You' : r.name} · ${state}${r.required ? ' · Must approve' : ''}`}
      >
        {(!!r.vote || r.declined) && (
          <i className="stamp" key={String(r.vote)}>
            <VoteGlyph vote={r.vote} declined={r.declined} />
          </i>
        )}
      </Face>
    </span>
  )
}

export function Signatures({
  reviewers,
  org,
  limit = 5,
  size,
}: {
  reviewers: Reviewer[]
  org?: string
  limit?: number
  size?: number
}) {
  // Never let the +N hide someone whose approval is mandatory or who voted.
  const ranked = [...reviewers].sort(
    (a, b) => Number(b.required || !!b.vote || b.me) - Number(a.required || !!a.vote || a.me),
  )
  const shown = new Set(ranked.slice(0, reviewers.length > limit ? limit - 1 : limit))
  const rest = reviewers.filter((r) => !shown.has(r))
  return (
    <span className="signatures">
      {reviewers
        .filter((r) => shown.has(r))
        .map((r) => (
          <Signature key={r.id || r.name} reviewer={r} org={org} size={size} />
        ))}
      {!!rest.length && (
        <span className="more" title={rest.map((r) => r.name).join('\n')}>
          +{rest.length}
        </span>
      )}
    </span>
  )
}

const settled = ['approved', 'succeeded', 'passed', 'notapplicable', 'skipped']
type Check = { kind: string; name: string; state: string; required?: boolean; url?: string; detail?: string }
export function SignOffList({
  reviewers,
  org,
  url,
  checks,
  checked,
  auto = false,
  children,
}: {
  reviewers: Reviewer[]
  org?: string
  url?: string
  auto?: boolean
  checks?: { items: Check[]; warnings: string[]; checked_at: string; commit?: string }
  checked?: (report: any) => void
  children?: React.ReactNode
}) {
  const [busy, wait] = useState(false),
    [error, fail] = useState('')
  const read = async () => {
    if (!url || busy) return
    wait(true)
    fail('')
    try {
      checked?.(await api('checks', { url, details: false }))
    } catch (e: any) {
      fail(e.message)
    } finally {
      wait(false)
    }
  }
  const stale = !checks || Date.now() - Date.parse(checks.checked_at) > 600000
  useEffect(() => {
    if (auto && url && checked && stale) void read()
  }, [url])
  const must = reviewers.filter((r) => r.required),
    others = reviewers.filter((r) => !r.required)
  const person = (r: Reviewer) => (
    <li key={r.id || r.name} data-vote={r.declined ? 'declined' : r.vote}>
      <Signature reviewer={r} org={org} size={30} />
      <span className="grow">
        <b>{r.me ? 'You' : r.name}</b>
        {r.group && <small>Team</small>}
      </span>
      <span className="verdict">{r.declined ? 'Declined' : (voteText[String(r.vote)] ?? 'Voted')}</span>
    </li>
  )
  const policies = (checks?.items ?? []).filter(
    (c) => c.kind === 'policy' && c.state.toLowerCase() !== 'notapplicable',
  )
  const others2 = (checks?.items ?? []).filter((c) => c.kind === 'status' || c.kind === 'build')
  const check = (c: Check, i: number) => {
    const state = c.state.toLowerCase(),
      tone = settled.includes(state)
        ? 'ok'
        : ['rejected', 'broken', 'failed', 'error'].includes(state)
          ? 'no'
          : 'wait'
    return (
      <li key={i} data-tone={tone}>
        <i className="check-dot" />
        <span className="grow">
          <b>{c.name}</b>
          {c.required && <small>Required</small>}
        </span>
        <span className="verdict">
          {state === 'queued' ? 'Not started' : c.state.replace(/([a-z])([A-Z])/g, '$1 $2')}
        </span>
        {c.url && (
          <button className="icon" title={`Open ${c.name}`} onClick={() => external(c.url!)}>
            <ExternalLink />
          </button>
        )}
      </li>
    )
  }
  return (
    <div className="signoff-list">
      {!!must.length && (
        <section>
          <h4>Must approve</h4>
          <ul>{must.map(person)}</ul>
        </section>
      )}
      {!!others.length && (
        <section>
          <h4>{must.length ? 'Also reviewing' : 'Reviewers'}</h4>
          <ul>{others.map(person)}</ul>
        </section>
      )}
      {!reviewers.length && <p className="hint">Nobody has been asked to review this yet.</p>}
      {url && (
        <section>
          <h4>
            Branch policies
            <button className="icon" title="Check policies again" disabled={busy} onClick={read}>
              {busy ? <LoaderCircle className="spin" /> : <RefreshCw />}
            </button>
          </h4>
          {error ? (
            <p className="red">{error}</p>
          ) : !checks ? (
            <p className="hint">{busy ? 'Asking Azure…' : 'Not checked yet.'}</p>
          ) : (
            <>
              <ul>
                {policies.map(check)}
                {others2.map(check)}
              </ul>
              {!policies.length && !others2.length && <p className="hint">No policies or builds apply here.</p>}
              {checks.warnings.map((w) => (
                <small key={w} className="red">
                  {w}
                </small>
              ))}
              <small>
                Checked {ago(checks.checked_at) === 'now' ? 'just now' : `${ago(checks.checked_at)} ago`}
              </small>
            </>
          )}
        </section>
      )}
      {children}
    </div>
  )
}

/** Faces, stamps and one line of plain text. Opens the full list. */
export function SignOff({
  reviewers,
  org,
  label,
  url,
  checks,
  checked,
  limit,
  size,
  compact = false,
  children,
}: {
  reviewers: Reviewer[]
  org?: string
  label: string
  url?: string
  checks?: any
  checked?: (report: any) => void
  limit?: number
  size?: number
  compact?: boolean
  children?: React.ReactNode
}) {
  const owner = useRef<HTMLButtonElement>(null)
  const [open, set] = useState(false)
  const v = verdict(reviewers)
  return (
    <>
      <button
        ref={owner}
        className={'signoff' + (compact ? ' compact' : '')}
        data-tone={v.tone}
        aria-label={label}
        aria-expanded={open}
        title={`${v.text}${v.detail ? ` · ${v.detail}` : ''}`}
        onClick={() => set(!open)}
      >
        {!!reviewers.length && <Signatures reviewers={reviewers} org={org} limit={limit} size={size} />}
        <span className="signoff-text">
          <b>{v.text}</b>
          {!compact && v.detail && <small>{v.detail}</small>}
        </span>
      </button>
      {open && (
        <Panel anchor={owner} close={() => set(false)} label="Approvals" className="signoff-panel" align="end">
          <SignOffList reviewers={reviewers} org={org} url={url} checks={checks} checked={checked} auto>
            {children}
          </SignOffList>
        </Panel>
      )}
    </>
  )
}
