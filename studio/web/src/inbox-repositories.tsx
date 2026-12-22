import { useState } from 'react'
import { EyeOff, Plus, Search, X } from 'lucide-react'
import { nameOf, repositoryVisibility, type InboxRepositories } from './api'

const scopeOf = (key: string) => key.slice(0, key.lastIndexOf('/'))
const entries = (rules: InboxRepositories) => rules.include ?? rules.exclude ?? []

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
  const shown = repositoryVisibility(rules)
  const showNew = rules.include == null
  const action = showNew ? 'Hide' : 'Show'
  const matches = keys
    .filter((key) => key.toLowerCase().includes(query.trim().toLowerCase()))
    .sort((a, b) => nameOf(a).localeCompare(nameOf(b)) || a.localeCompare(b))

  function update(key: string, visible: boolean) {
    const next = entries(rules).filter((k) => k.toLowerCase() !== key.toLowerCase())
    if (visible !== showNew) next.push(key)
    change(showNew ? { exclude: next } : { include: next })
  }

  return (
    <>
      <p>
        Checked repositories appear in your inbox. You can always open or queue a PR by URL or number with
        Ctrl+K.
      </p>
      <div className="repo-controls">
        <label className="check grow">
          <input
            type="checkbox"
            checked={showNew}
            onChange={() =>
              change(showNew ? { include: keys.filter(shown) } : { exclude: keys.filter((k) => !shown(k)) })
            }
          />
          Show newly discovered repositories
        </label>
        <small>
          {keys.filter(shown).length} of {keys.length} shown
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
            update(key, !showNew)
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
            <input
              type="checkbox"
              aria-label={`Show ${key} in inbox`}
              checked={shown(key)}
              onChange={(e) => update(key, e.target.checked)}
            />
            <span className="grow">
              <b>{nameOf(key)}</b>
              <small>{scopeOf(key)}</small>
            </span>
            {!shown(key) && (
              <span className="badge">
                <EyeOff /> Hidden
              </span>
            )}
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
    </>
  )
}
