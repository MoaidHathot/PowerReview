import { useState } from 'react'
import { Plus, Search, X } from 'lucide-react'
import { nameOf, repositoryPolicy, type Policy, type InboxRepositories } from './api'

const scopeOf = (key: string) => key.slice(0, key.lastIndexOf('/'))
const entries = (rules: InboxRepositories) => [
  ...(rules.include ?? rules.exclude ?? []),
  ...Object.keys(rules.policies ?? {}),
]
const labels: Record<Policy, string> = {
  all: 'All matching PRs',
  direct: 'Direct assignments & mentions',
  personal: 'Personal requests',
  mentions: 'Mentions only',
  hidden: 'Hidden',
}

export function RepositorySettings({
  repositories,
  projects,
  rules,
  change,
}: {
  repositories: string[]
  projects: string[]
  rules: InboxRepositories
  change: (rules: InboxRepositories) => void
}) {
  const [query, search] = useState('')
  const [adding, add] = useState(false)
  const [name, setName] = useState('')
  const [project, setProject] = useState(projects.length === 1 ? projects[0] : '')
  // Keep manually entered repositories available for undo, even without a PR.
  const [manual, remember] = useState(() => entries(rules))
  const known = new Map([...manual, ...repositories].map((key) => [key.toLowerCase(), key]))
  const keys = [...known.values()]
  const scopes = new Set([...projects, ...keys.map(scopeOf)])
  const policy = repositoryPolicy(rules)
  const showNew = rules.include == null
  const action = showNew ? 'Hide' : 'Show'
  const matches = keys
    .filter((key) => key.toLowerCase().includes(query.trim().toLowerCase()))
    .sort((a, b) => nameOf(a).localeCompare(nameOf(b)) || a.localeCompare(b))

  function update(key: string, value: Policy) {
    const keep = (k: string) => k.toLowerCase() !== key.toLowerCase()
    const next = (rules.include ?? rules.exclude ?? []).filter(keep)
    const overrides = Object.fromEntries(Object.entries(rules.policies || {}).filter(([k]) => keep(k)))
    if (value !== 'all' && value !== 'hidden') overrides[key] = value
    else if ((value === 'all') !== showNew) next.push(key)
    change({
      ...(showNew ? { exclude: next } : { include: next }),
      policies: Object.keys(overrides).length ? overrides : undefined,
      include_unknown: !!rules.include_unknown,
    })
  }

  return (
    <>
      <p>
        Personal requests include @mentions and individual requests attributed to a person. Direct assignments
        also include automated requests. Ctrl+K always opens a PR.
      </p>
      <div className="repo-controls">
        <label className="check grow">
          <input
            type="checkbox"
            checked={showNew}
            onChange={() =>
              change({
                ...(showNew
                  ? { include: keys.filter((k) => policy(k) === 'all') }
                  : { exclude: keys.filter((k) => policy(k) === 'hidden') }),
                policies: rules.policies,
                include_unknown: !!rules.include_unknown,
              })
            }
          />
          Show newly discovered repositories
        </label>
        <small>
          {keys.filter((k) => policy(k) !== 'hidden').length} of {keys.length} shown
        </small>
        <button className="text-btn" onClick={() => change({ exclude: [] })}>
          Show all
        </button>
        <button className="text-btn" onClick={() => change({ include: [] })}>
          Hide all
        </button>
      </div>
      {adding ? (
        <form
          className="repo-add"
          onSubmit={(e) => {
            e.preventDefault()
            const path = `${project.trim()}/${name.trim()}`
            const key = known.get(path.toLowerCase()) ?? path
            if (!known.has(path.toLowerCase())) remember([...manual, key])
            update(key, showNew ? 'hidden' : 'all')
            search(nameOf(key))
            add(false)
          }}
        >
          <div className="config-row">
            <label className="grow">
              Azure project
              <input
                list="inbox-projects"
                required
                placeholder="organization/project"
                value={project}
                onChange={(e) => setProject(e.target.value)}
              />
            </label>
            <datalist id="inbox-projects">
              {[...scopes].map((scope) => (
                <option key={scope} value={scope} />
              ))}
            </datalist>
            <label className="grow">
              Repository name
              <input autoFocus required value={name} onChange={(e) => setName(e.target.value)} />
            </label>
            <button className="outline" disabled={!name.trim() || !project.trim()}>
              {action} repository
            </button>
            <button className="icon" type="button" title="Cancel adding repository" onClick={() => add(false)}>
              <X />
            </button>
          </div>
          <small>Use the exact repository name, even if it has no PRs yet.</small>
        </form>
      ) : (
        <div className="repo-controls">
          <div className="inline-field grow">
            <Search />
            <input
              aria-label="Search repositories"
              placeholder="Search repositories or projects"
              value={query}
              onChange={(e) => search(e.target.value)}
            />
            {query && (
              <button className="icon" title="Clear search" onClick={() => search('')}>
                <X />
              </button>
            )}
          </div>
          <button
            className="outline"
            onClick={() => {
              setName(query.trim())
              add(true)
            }}
          >
            <Plus /> {action} by name
          </button>
        </div>
      )}
      <div className="repo-options">
        {matches.map((key) => (
          <label className="check" key={key}>
            <span className="grow">
              <b>{nameOf(key)}</b>
              <small>{scopeOf(key)}</small>
            </span>
            <select
              aria-label={`Inbox policy for ${key}`}
              value={policy(key)}
              onChange={(e) => update(key, e.target.value as Policy)}
            >
              {Object.entries(labels).map(([id, label]) => (
                <option key={id} value={id}>
                  {label}
                </option>
              ))}
            </select>
          </label>
        ))}
        {!matches.length && (
          <p>
            {query
              ? 'No matching repositories.'
              : 'Repositories from discovery and saved reviews will appear here.'}
          </p>
        )}
      </div>
      <label className="check">
        <input
          type="checkbox"
          checked={!!rules.include_unknown}
          onChange={(e) => change({ ...rules, include_unknown: e.target.checked })}
        />
        Include unverified direct assignments in Personal requests
      </label>
    </>
  )
}
