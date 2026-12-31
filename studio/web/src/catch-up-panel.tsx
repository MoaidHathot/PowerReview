import { useEffect, useRef, useState, type ReactNode } from 'react'
import { AuthorFace, lines, tone } from './annotations'
import type { Comment } from './api'
import {
  changeKey,
  overlap,
  rangeOf,
  threadKey,
  type Basis,
  type ChangedFile,
  type Concern,
  type Progress,
  type Remaining,
} from './catch-up'
import { firstName, plain } from './changes'
import {
  Check,
  ChevronDown,
  ChevronRight,
  CircleCheck,
  CircleDashed,
  LoaderCircle,
  MapPin,
  Sparkles,
  SquareCheckBig,
  TriangleAlert,
} from './icons'
import { OneLine } from './discussions'
import type { Speaker } from './speakers'
import type { FileChange } from './tracked'

export type StepOf =
  | { id: string; kind: 'people' | 'concerns' | 'fresh'; comment: Comment; concern?: Concern }
  | { id: string; kind: 'changes'; file: ChangedFile; change: FileChange }
type Group = StepOf['kind']
const titles: Record<Group, string> = {
  people: 'Waiting for your answer',
  concerns: 'Your points',
  fresh: 'New from the AI',
  changes: 'What changed',
}
/** Everything worth a look, in the order it deserves one. */
export function stepsOf(
  waiting: Comment[],
  concerns: Concern[],
  fresh: Comment[],
  files: ChangedFile[],
): StepOf[] {
  return [
    ...waiting.map((comment): StepOf => ({ id: threadKey(comment), kind: 'people', comment })),
    ...concerns.map(
      (concern): StepOf => ({
        id: threadKey(concern.comment),
        kind: 'concerns',
        comment: concern.comment,
        concern,
      }),
    ),
    ...fresh.map((comment): StepOf => ({ id: threadKey(comment), kind: 'fresh', comment })),
    ...files.flatMap((file) =>
      file.changes.map(
        (change): StepOf => ({ id: changeKey(file.path, change.key), kind: 'changes', file, change }),
      ),
    ),
  ]
}

/** A review that goes on where it stopped: what happened since, one thing after the other, and what is left before a vote. */
export function CatchUp({
  basis,
  latest,
  choose,
  steps,
  concerns,
  progress,
  again,
  left,
  remaining,
  org,
  fileName,
  comments,
  at,
  go,
  look,
  card,
  ask,
  comment,
  act,
  finish,
  vote,
  verdict,
}: {
  basis: Basis
  latest: number
  /** Compare with another version. */
  choose: (from: number) => void
  steps: StepOf[]
  concerns: Concern[]
  progress: Progress
  again: () => void
  left: StepOf[]
  remaining: Remaining[]
  org?: string
  fileName: (path: string) => string
  /** Discussions on the lines of this version. */
  comments: Comment[]
  /** The step being looked at. */
  at?: string
  go: (step: StepOf) => void
  look: (ids: string[], seen: boolean) => void
  card: (c: Comment) => ReactNode
  ask: (step: StepOf & { kind: 'changes' }, related: Comment[]) => void
  comment?: (step: StepOf & { kind: 'changes' }) => void
  act: (what: NonNullable<Remaining['go']>) => void
  finish: () => void
  vote?: () => void
  /** Ask an agent whether it is ready. */
  verdict: () => void
}) {
  const root = useRef<HTMLDivElement>(null)
  const [folded, fold] = useState<Partial<Record<Group, boolean>>>({}),
    [other, showOther] = useState<string>()
  const looked = new Set(basis.looked),
    current = steps.find((s) => s.id === at),
    after = current ? left.find((s) => steps.indexOf(s) > steps.indexOf(current)) : undefined,
    next = after ?? left.find((s) => s.id !== at)
  useEffect(() => showOther(undefined), [at])
  useEffect(() => {
    root.current?.querySelector('.step[aria-current]')?.scrollIntoView({ block: 'nearest' })
  }, [at])
  const of = (kind: Group) => steps.filter((s) => s.kind === kind),
    changes = of('changes') as (StepOf & { kind: 'changes' })[],
    sections = new Set(changes.map((s) => `${s.file.path}\n${s.change.section}`)).size,
    standing = (...of: Concern['standing'][]) => concerns.filter((c) => of.includes(c.standing)).length
  const tiles: [number, string, Group, string?][] = [
    [of('people').length, 'waiting for you', 'people', 'need'],
    [standing('open'), 'still open', 'concerns', 'no'],
    [standing('partly'), 'partly addressed', 'concerns', 'wait'],
    [standing('unclear', 'touched', 'claimed'), 'to check', 'concerns', 'wait'],
    [standing('addressed'), 'addressed', 'concerns', 'ok'],
    [of('fresh').length, 'new from the AI', 'fresh', 'ai'],
    [sections, sections === 1 ? 'section changed' : 'sections changed', 'changes'],
  ]
  const show = (kind: Group) => {
    fold((old) => ({ ...old, [kind]: false }))
    requestAnimationFrame(() =>
      root.current
        ?.querySelector(`[data-steps="${kind}"]`)
        ?.scrollIntoView({ block: 'start', behavior: 'smooth' }),
    )
  }
  const advance = () => {
    if (current) look([current.id], true)
    if (next) go(next)
  }
  const stepping = useRef(advance)
  stepping.current = advance
  useEffect(() => {
    const key = (e: KeyboardEvent) => {
      if (
        e.key !== 'F8' ||
        e.ctrlKey ||
        e.altKey ||
        e.metaKey ||
        e.shiftKey ||
        document.querySelector('dialog[open]')
      )
        return
      e.preventDefault()
      e.stopPropagation()
      stepping.current()
    }
    window.addEventListener('keydown', key, true)
    return () => window.removeEventListener('keydown', key, true)
  }, [])
  const needs = remaining.filter((r) => r.tone === 'need').length,
    waits = remaining.filter((r) => r.tone === 'wait').length,
    done = steps.length - left.length
  function row(step: StepOf) {
    const on = step.id === at,
      seen = looked.has(step.id)
    return (
      <li key={step.id} className={'step' + (seen ? ' seen' : '')} aria-current={on || undefined}>
        <div className="step-line">
          <button
            className="look-tick"
            role="checkbox"
            aria-checked={seen}
            aria-label="Looked at"
            title={seen ? 'Looked at. Click to come back to it later' : 'Mark as looked at'}
            onClick={() => look([step.id], !seen)}
          >
            {seen ? <Check /> : <CircleDashed />}
          </button>
          <button className="step-go" onClick={() => go(step)}>
            {step.kind === 'changes' ? (
              <>
                <i className="rail" data-kind={step.change.kind} />
                <span className="crop grow">{step.change.words || 'A picture'}</span>
                <small>{lines({ start: (step.change.lines ?? step.change.wasLines)?.[0] })}</small>
              </>
            ) : (
              <OneLine comment={step.comment} org={org} />
            )}
          </button>
        </div>
        {step.kind === 'concerns' && step.concern && (
          <p className="standing" data-standing={step.concern.standing}>
            {step.concern.says}
            {on && step.concern.why && <span>{step.concern.why}</span>}
          </p>
        )}
        {on && (step.kind === 'changes' ? detail(step) : <div className="step-card">{card(step.comment)}</div>)}
      </li>
    )
  }
  /** Before, after and why. */
  function detail(step: StepOf & { kind: 'changes' }) {
    const { change, file } = step,
      here = comments.filter((c) => c.kind === 'thread' && c.file === file.path),
      related = here.filter((c) => overlap(change.lines, rangeOf(c)))
    return (
      <div className="step-detail">
        {change.was && (
          <div className="was">
            <b>Before</b>
            <p>{change.was}</p>
          </div>
        )}
        {change.now && (
          <div className="now">
            <b>{change.was ? 'After' : 'New'}</b>
            <p>{change.now}</p>
          </div>
        )}
        {!change.was && !change.now && <p>{change.words}.</p>}
        <div className="why">
          <b>Why</b>
          {related.length ? (
            related.map((c) => {
              const last: Speaker | undefined = [...(c.speakers?.values() ?? [])].at(-1),
                said = c.raw.comments.filter((m: any) => !m.is_deleted).at(-1)
              return (
                <div key={c.id} data-tone={tone(c)}>
                  <button
                    className="because"
                    aria-expanded={other === c.id}
                    onClick={() => showOther(other === c.id ? undefined : c.id)}
                  >
                    {last && <AuthorFace kind={last.kind} name={last.name} id={last.id} org={org} size={20} />}
                    <span>
                      <b>{last?.kind === 'you' ? 'You' : firstName(last?.name)}</b>{' '}
                      {plain(String(said?.body ?? c.body)).slice(0, 180)}
                    </span>
                  </button>
                  {other === c.id && <div className="step-card">{card(c)}</div>}
                </div>
              )
            })
          ) : (
            <p className="hint">No discussion is on these lines.</p>
          )}
        </div>
        <div className="step-acts">
          <button className="small" onClick={() => go(step)}>
            <MapPin />
            Show it
          </button>
          {comment && !file.whole && (
            <button className="small" onClick={() => comment(step)}>
              Comment
            </button>
          )}
          <span className="grow" />
          {!file.whole && (
            <button
              className="small purple"
              title="The agents get both versions and the discussions on these lines"
              onClick={() => ask(step, related)}
            >
              <Sparkles />
              Ask about this change
            </button>
          )}
        </div>
      </div>
    )
  }
  function group(kind: Group, body: ReactNode, count: number) {
    const rows = steps.filter((s) => s.kind === kind),
      open = !folded[kind] || rows.some((s) => s.id === at)
    if (!count) return null
    return (
      <section data-steps={kind} aria-label={titles[kind]}>
        <h4>
          <button aria-expanded={open} onClick={() => fold((old) => ({ ...old, [kind]: open }))}>
            {open ? <ChevronDown /> : <ChevronRight />}
            {titles[kind]}
            <small>
              {rows.filter((s) => looked.has(s.id)).length} of {rows.length}
            </small>
          </button>
        </h4>
        {open && body}
      </section>
    )
  }
  return (
    <div className="catch-up" ref={root}>
      <header>
        <h3>{basis.finished ? 'You are up to date' : 'Since your last review'}</h3>
        <label className="versions-since">
          <select
            aria-label="Since version"
            value={basis.from}
            onChange={(e) => choose(Number(e.target.value))}
          >
            {basis.from >= latest && <option value={basis.from}>v{basis.from}</option>}
            {Array.from({ length: latest - 1 }, (_, i) => latest - 1 - i).map((n) => (
              <option key={n} value={n}>
                v{n}
              </option>
            ))}
          </select>
          → v{latest}
          {basis.at && (
            <small>
              {new Date(basis.at).toLocaleDateString(undefined, {
                weekday: 'short',
                month: 'short',
                day: 'numeric',
              })}
            </small>
          )}
        </label>
        <div className="tiles">
          {tiles
            .filter(([n]) => n)
            .map(([n, label, kind, tint]) => (
              <button key={label} data-tone={tint} onClick={() => show(kind)}>
                <b>{n}</b>
                {label}
              </button>
            ))}
        </div>
        {steps.length > 0 && (
          <div className="trail-bar">
            <progress max={steps.length} value={done} aria-label="Looked at" />
            <small>
              {done} of {steps.length} looked at
            </small>
            {left.length || current ? (
              <button
                className="primary"
                title={next ? 'Mark this one and go on · F8' : 'Mark this one · F8'}
                onClick={advance}
              >
                {current ? (next ? 'Next' : 'Done with this') : done ? 'Go on' : 'Start'}
              </button>
            ) : (
              <CircleCheck className="all-seen" aria-label="You looked at everything" />
            )}
          </div>
        )}
      </header>
      {group('people', <ol>{of('people').map(row)}</ol>, of('people').length)}
      {group('concerns', <ol>{of('concerns').map(row)}</ol>, of('concerns').length)}
      {group('fresh', <ol>{of('fresh').map(row)}</ol>, of('fresh').length)}
      {progress.error ? (
        <p className="trail-note">
          The changes couldn’t be loaded. {progress.error}{' '}
          <button className="text-btn" onClick={again}>
            Try again
          </button>
        </p>
      ) : !progress.files ? (
        <p className="trail-note" role="status">
          <LoaderCircle className="spin" /> Comparing the files…
        </p>
      ) : (
        group(
          'changes',
          <>
            {progress.files.map((file) => {
              const rows = changes.filter((s) => s.file === file),
                parts: [string, typeof rows][] = []
              for (const s of rows)
                if (parts.at(-1)?.[0] === s.change.section) parts.at(-1)![1].push(s)
                else parts.push([s.change.section, [s]])
              return (
                <div key={file.path}>
                  {progress.files!.length > 1 && <h5 title={file.path}>{fileName(file.path)}</h5>}
                  {parts.map(([section, items], i) => (
                    <div key={i}>
                      {section && <h6 className="crop">{section}</h6>}
                      <ol>{items.map(row)}</ol>
                    </div>
                  ))}
                </div>
              )
            })}
            {!!progress.more && (
              <p className="trail-note">{progress.more} more files changed. Read them under All changes.</p>
            )}
          </>,
          changes.length,
        )
      )}
      {progress.files && !changes.length && (
        <p className="trail-note">The files are the same as in v{basis.from}.</p>
      )}
      <section className="before-vote" aria-label="Before you approve">
        <h4>
          {needs
            ? `${needs === 1 ? 'One thing speaks' : `${needs} things speak`} against approving now`
            : waits
              ? 'Nothing known speaks against approving'
              : 'Nothing left that Studio knows of'}
        </h4>
        <ul>
          {remaining.map((r) => (
            <li key={r.key} data-tone={r.tone}>
              {r.tone === 'ok' ? <CircleCheck /> : r.tone === 'need' ? <TriangleAlert /> : <CircleDashed />}
              <span className="grow">{r.text}</span>
              {r.go && (
                <button
                  className="text-btn"
                  onClick={() =>
                    ['people', 'concerns', 'fresh', 'changes'].includes(r.go!)
                      ? show(r.go as Group)
                      : act(r.go!)
                  }
                >
                  {{ submit: 'Submit', details: 'Details', review: 'Run it' }[r.go as string] ?? 'Show'}
                </button>
              )}
            </li>
          ))}
        </ul>
        <div className="verdict-acts">
          <button
            className="small purple"
            title="It gets this list and what changed. You decide what to send"
            onClick={verdict}
          >
            <Sparkles />
            Ask for a second opinion
          </button>
          <span className="grow" />
          {vote && <button onClick={vote}>Vote…</button>}
          <button
            className="outline"
            disabled={!!basis.finished}
            title={`Next time, Studio starts from v${latest}. Files you looked at completely are marked as reviewed. Nothing is sent`}
            onClick={finish}
          >
            <SquareCheckBig />
            {basis.finished ? `Finished with v${latest}` : `Finish with v${latest}`}
          </button>
        </div>
      </section>
    </div>
  )
}
