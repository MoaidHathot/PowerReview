import { useRef, useState } from 'react'
import { AuthorFace, authorKinds } from './annotations'
import type { Comment } from './api'
import { UsersRound, X } from './icons'
import { Panel } from './menu'
import type { Speaker } from './speakers'
import { whole } from './triage'

/** Which voices to listen to. An empty list means everyone. Choices of one kind
 * add up; different kinds narrow each other down. */
export type Facets = { voices: string[]; runs: string[]; roles: string[] }
export const everyone: Facets = { voices: [], runs: [], roles: [] }
export const picky = (f: Facets) => f.voices.length + f.runs.length + f.roles.length

/** A discussion is heard as a whole if anyone in it is. */
export const heard = (c: Comment, f: Facets) => whole(c).some((x) => speaks(x, f))
function speaks(c: Comment, f: Facets) {
  return (
    (!f.voices.length || !!c.voices?.some((v) => f.voices.includes(v.key))) &&
    (!f.runs.length || (!!c.run && f.runs.includes(c.run))) &&
    (!f.roles.length || !!c.roles?.some((r) => f.roles.includes(r)))
  )
}

type Counted<T> = { value: T; count: number }
function tally<T>(items: Comment[], of: (c: Comment) => [string, T][], keep: string[]) {
  const all = new Map<string, Counted<T>>()
  for (const c of items)
    for (const [key, value] of of(c)) {
      const known = all.get(key)
      if (known) known.count++
      else all.set(key, { value, count: 1 })
    }
  return [...all].filter(([key, v]) => v.count || keep.includes(key))
}
const once = (values: (string | undefined)[]) =>
  [...new Set(values)].flatMap((v): [string, string][] => (v ? [[v, v]] : []))
const groupOf = (v: Speaker) =>
  ['you', 'person', 'unknown'].includes(v.kind)
    ? 'People'
    : ['reviewer', 'external_ai'].includes(v.kind)
      ? 'AI agents'
      : 'Automation'
const order = (v: Speaker) =>
  v.kind === 'you'
    ? 0
    : v.kind === 'reviewer'
      ? 1
      : v.kind === 'external_ai'
        ? 2
        : groupOf(v) === 'People'
          ? 3
          : 4

/** The people and agents in this list. One click hears only them. */
export function Voices({
  items,
  chosen,
  choose,
  org,
  runLabel,
}: {
  /** Everything the other filters let through. */
  items: Comment[]
  chosen: Facets
  choose: (f: Facets) => void
  org?: string
  runLabel: (run: string) => string
}) {
  const owner = useRef<HTMLButtonElement>(null)
  const [open, set] = useState(false)
  const unique = (c: Comment) => [
    ...new Map(whole(c).flatMap((x) => (x.voices ?? []).map((v) => [v.key, v] as const))).entries(),
  ]
  const voices = tally(items, unique, chosen.voices).sort(
    ([, a], [, b]) =>
      order(a.value) - order(b.value) || b.count - a.count || a.value.name.localeCompare(b.value.name),
  )
  const runs = tally(items, (c) => once(whole(c).map((x) => x.run)), chosen.runs)
  const roles = tally(items, (c) => once(whole(c).flatMap((x) => x.roles)), chosen.roles).sort(
    ([, a], [, b]) => b.count - a.count,
  )
  const active = picky(chosen)
  if (voices.length < 2 && roles.length < 2 && !active) return null
  const flip = (kind: keyof Facets, key: string) =>
    choose({
      ...chosen,
      [kind]: chosen[kind].includes(key) ? chosen[kind].filter((k) => k !== key) : [...chosen[kind], key],
    })
  const comments = (n: number) => `${n} ${n === 1 ? 'comment' : 'comments'}`
  const groups = ['People', 'AI agents', 'Automation'].map(
    (name) => [name, voices.filter(([, v]) => groupOf(v.value) === name)] as const,
  )
  return (
    <div className="voices" role="group" aria-label="Filter by author">
      {voices.length > 1 && (
        <div className={'voice-faces' + (chosen.voices.length ? ' picking' : '')}>
          {voices.map(([key, { value: v, count }]) => (
            <button
              key={key}
              className="voice"
              aria-label={v.kind === 'you' ? 'You' : v.name}
              aria-pressed={chosen.voices.includes(key)}
              title={`${v.kind === 'you' ? 'You' : v.name} · ${comments(count)}`}
              onClick={() => flip('voices', key)}
            >
              <AuthorFace kind={v.kind} name={v.name} id={v.id} org={org} size={24} />
            </button>
          ))}
        </div>
      )}
      <button
        ref={owner}
        className={'icon voices-more' + (active ? ' on' : '')}
        title="People, agents and specialists"
        aria-label="Choose authors"
        aria-expanded={open}
        onClick={() => set(!open)}
      >
        <UsersRound />
        {!!active && <span>{active}</span>}
      </button>
      {/* One chosen face is let go by clicking it again. */}
      {active > chosen.voices.length || active > 1 ? (
        <button className="icon" title="Show everyone" onClick={() => choose(everyone)}>
          <X />
        </button>
      ) : null}
      {open && (
        <Panel anchor={owner} close={() => set(false)} label="Authors" className="voices-panel" align="end">
          {!!active && (
            <button className="outline small" onClick={() => choose(everyone)}>
              Show everyone
            </button>
          )}
          {groups.map(
            ([name, members]) =>
              !!members.length && (
                <section key={name}>
                  <h4>
                    {name}
                    {members.length > 1 && (
                      <button
                        className="text-btn"
                        onClick={() => choose({ ...chosen, voices: members.map(([key]) => key) })}
                      >
                        All of them
                      </button>
                    )}
                  </h4>
                  {members.map(([key, { value: v, count }]) => (
                    <label key={key} className="voice-row">
                      <input
                        type="checkbox"
                        checked={chosen.voices.includes(key)}
                        onChange={() => flip('voices', key)}
                      />
                      <AuthorFace kind={v.kind} name={v.name} id={v.id} org={org} size={24} />
                      <span className="grow crop">{v.kind === 'you' ? 'You' : v.name}</span>
                      {v.kind === 'external_ai' && v.id && <small>{authorKinds[v.kind][0]}</small>}
                      <span className="count">{count}</span>
                    </label>
                  ))}
                </section>
              ),
          )}
          {(runs.length > 1 || !!chosen.runs.length) && (
            <section>
              <h4>From which AI review</h4>
              {runs.map(([key, { count }]) => (
                <label key={key} className="voice-row">
                  <input
                    type="checkbox"
                    checked={chosen.runs.includes(key)}
                    onChange={() => flip('runs', key)}
                  />
                  <span className="grow crop">{runLabel(key)}</span>
                  <span className="count">{count}</span>
                </label>
              ))}
            </section>
          )}
          {(roles.length > 1 || !!chosen.roles.length) && (
            <section>
              <h4>Found by which specialist</h4>
              <div className="role-chips">
                {roles.map(([key, { count }]) => (
                  <button
                    key={key}
                    aria-pressed={chosen.roles.includes(key)}
                    onClick={() => flip('roles', key)}
                  >
                    {key} <span className="count">{count}</span>
                  </button>
                ))}
              </div>
            </section>
          )}
        </Panel>
      )}
    </div>
  )
}
