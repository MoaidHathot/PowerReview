import { useState } from 'react'
import { Plus, Search, X } from './icons'
import {
  nameOf,
  pretty,
  repositoryPolicy,
  type InboxRepositories,
  type Policy,
  type Setup,
  type SubscriptionChange,
} from './api'

const scopeOf = (key: string) => key.slice(0, key.lastIndexOf('/'))
const entries = (rules: InboxRepositories) => [
  ...(rules.include ?? rules.exclude ?? []),
  ...Object.keys(rules.policies ?? {}),
]
const labels: Record<Policy, string> = {
  all: 'No filter',
  direct: 'Direct assignments & mentions',
  personal: 'Personal requests',
  mentions: 'Mentions only',
  hidden: 'Hidden',
}

export function RepositorySettings({
  setup,
  repositories,
  projects,
  addProject,
  changes,
  changeSubscriptions,
  rules,
  change,
}: {
  setup: Setup
  repositories: string[]
  projects: string[]
  addProject: (project: string) => void
  changes: SubscriptionChange[]
  changeSubscriptions: (edits: SubscriptionChange[]) => void
  rules: InboxRepositories
  change: (rules: InboxRepositories) => void
}) {
  const [query, search] = useState('')
  const [adding, add] = useState<'filter' | 'subscribe'>()
  const [name, setName] = useState('')
  const choices = projects.length ? projects : setup.projects
  const [project, setProject] = useState(choices.length === 1 ? choices[0] : '')
  const subscriptions = new Map(setup.subscriptions.map((s) => [s.key.toLowerCase(), s]))
  const pending = new Map(changes.map((c) => [c.key.toLowerCase(), c.subscribe]))
  // Keep manually entered repositories available for undo, even without a PR.
  const [manual, remember] = useState(() => entries(rules))
  const names = [
    ...manual,
    ...setup.subscriptions.map((s) => s.key),
    ...changes.map((c) => c.key),
    ...repositories,
  ]
  const known = new Map(names.map((key) => [key.toLowerCase(), key]))
  const keys = [...known.values()]
  const scopes = new Set([...choices, ...keys.map(scopeOf)])
  const policy = repositoryPolicy(rules)
  const showNew = rules.include == null
  const action = showNew ? 'Hide' : 'Show'
  const path = `${project.trim().replace(/\/+$/, '')}/${name.trim()}`
  const custom = adding === 'subscribe' && subscriptions.get(path.toLowerCase())?.editable === false
  const matches = keys
    .filter((key) => key.toLowerCase().includes(query.trim().toLowerCase()))
    .sort((a, b) => nameOf(a).localeCompare(nameOf(b)) || a.localeCompare(b))

  function start(mode: 'filter' | 'subscribe') {
    setName(query.trim())
    add(mode)
  }

  function subscribe(key: string, value: boolean) {
    const id = key.toLowerCase()
    const next = changes.filter((c) => c.key.toLowerCase() !== id)
    if (value !== subscriptions.has(id)) next.push({ key, subscribe: value })
    changeSubscriptions(next)
  }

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
        By default, PowerReview finds review requests and @mentions. Subscribe to <b>All active PRs</b> to
        include unassigned PRs across workspaces. <b>Inbox filters</b> apply only in this workspace.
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
        <button className="text-btn" title="Clear all Inbox filters" onClick={() => change({ exclude: [] })}>
          Show all
        </button>
        <button
          className="text-btn"
          title="Hide all repositories and keep subscriptions"
          onClick={() => change({ include: [] })}
        >
          Hide all
        </button>
      </div>
      {adding ? (
        <form
          className="repo-add"
          onSubmit={(e) => {
            e.preventDefault()
            const key = known.get(path.toLowerCase()) ?? path
            if (!known.has(path.toLowerCase())) remember([...manual, key])
            if (adding === 'subscribe') subscribe(key, true)
            else update(key, showNew ? 'hidden' : 'all')
            search(nameOf(key))
            add(undefined)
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
              <input
                autoFocus
                required
                pattern="[^\/]+"
                value={name}
                onChange={(e) => setName(e.target.value)}
              />
            </label>
            <button className="outline" disabled={!name.trim() || !project.trim() || custom}>
              {adding === 'subscribe' ? 'Subscribe' : `${action} repository`}
            </button>
            <button
              className="icon"
              type="button"
              title="Cancel adding repository"
              onClick={() => add(undefined)}
            >
              <X />
            </button>
          </div>
          <small>
            {custom
              ? 'This repository has a custom rule. Edit it in powerreview.json.'
              : adding === 'subscribe'
                ? 'Subscribe to all active PRs using the exact Azure repository name.'
                : 'Use the exact repository name, even if it has no PRs yet.'}
          </small>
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
          <button className="text-btn" onClick={() => start('filter')}>
            {action} by name
          </button>
          <button className="outline" onClick={() => start('subscribe')}>
            <Plus /> Subscribe by name
          </button>
        </div>
      )}
      <div className="repo-options">
        {matches.length ? (
          <table aria-label="Repository subscriptions and Inbox filters">
            <thead>
              <tr>
                <th>Repository</th>
                <th>Subscription</th>
                <th>Inbox filter</th>
              </tr>
            </thead>
            <tbody>
              {matches.map((key) => {
                const id = key.toLowerCase()
                const rule = subscriptions.get(id)
                const subscribed = pending.get(id) ?? rule?.scope === 'all'
                const scope = scopeOf(key)
                const outside =
                  projects.length > 0 && !projects.some((p) => p.toLowerCase() === scope.toLowerCase())
                const filter = policy(key)
                return (
                  <tr key={id}>
                    <th scope="row">
                      <b>{nameOf(key)}</b>
                      <small>{scope}</small>
                      {outside && subscribed && (
                        <small className="repo-note">
                          Outside this workspace.{' '}
                          <button className="text-btn" onClick={() => addProject(scope)}>
                            Add project
                          </button>
                        </small>
                      )}
                    </th>
                    <td>
                      {rule && !rule.editable ? (
                        <span title={setup.subscription_file}>
                          {rule.scope === 'all' ? 'Custom rule' : pretty(rule.scope)}
                          <small>Set in powerreview.json</small>
                        </span>
                      ) : (
                        <select
                          aria-label={`Subscription for ${key}`}
                          value={subscribed ? 'all' : 'none'}
                          onChange={(e) => subscribe(key, e.target.value === 'all')}
                        >
                          <option value="none">No subscription</option>
                          <option value="all">All active PRs</option>
                        </select>
                      )}
                    </td>
                    <td>
                      <select
                        aria-label={`Inbox policy for ${key}`}
                        value={filter}
                        onChange={(e) => update(key, e.target.value as Policy)}
                      >
                        {Object.entries(labels).map(([id, label]) => (
                          <option key={id} value={id}>
                            {label}
                          </option>
                        ))}
                      </select>
                      {subscribed && filter !== 'all' && (
                        <small className="repo-note">
                          {filter === 'hidden'
                            ? 'Hidden in this workspace'
                            : 'Choose No filter to see all active PRs'}
                        </small>
                      )}
                    </td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        ) : (
          <p>
            {query
              ? 'No matching repositories.'
              : 'Subscribe by name or open a PR with Ctrl+K to add a repository.'}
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
      <details className="strategy-guide">
        <summary>Which PRs reach my Inbox?</summary>
        <p>
          Without a subscription, PowerReview looks for assignments to you and your teams, @mentions and saved
          reviews. No filter shows everything it finds. Your own PRs appear in My pull requests.
        </p>
        <p>
          Personal requests include @mentions and individual requests from a person. Direct assignments also
          include automated requests. Ctrl+K always opens a PR.
        </p>
        <p>Studio checks one subscription per project on each refresh. Edit custom rules in this file:</p>
        <div className="path-box">{setup.subscription_file}</div>
      </details>
    </>
  )
}
