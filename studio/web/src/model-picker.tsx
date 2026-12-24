import { useEffect, useId, useRef, useState } from 'react'
import { Check, ChevronDown, RefreshCw, Search } from 'lucide-react'
import { api, useLoad, type Model, type Profile } from './api'

function tokens(n?: number) {
  return n ? new Intl.NumberFormat('en-US', { notation: 'compact', maximumFractionDigits: 2 }).format(n) : '—'
}

export function ModelPicker({
  url,
  profile,
  model,
  effort,
  change,
}: {
  url?: string
  profile: Profile
  model: string
  effort: string
  change: (model: string, effort: string) => void
}) {
  const [reload, retry] = useState(0),
    [open, show] = useState(false),
    [query, search] = useState(''),
    [index, highlight] = useState(0)
  const list = useId(),
    box = useRef<HTMLInputElement>(null)
  const { value: catalog, error } = useLoad(
    () => api<Model[]>('models', { profile: profile.name, url, reload: !!reload }),
    [profile.name, url, reload],
  )
  const id = model || profile.model || 'auto'
  const chosen = catalog?.find((m) => m.id === id)
  const options = [
    { id: '', name: `Use profile · ${profile.model || 'auto'}`, efforts: [] } as Model,
    ...(catalog || []),
  ].filter((m) => `${m.name} ${m.id} ${m.vendor || ''}`.toLowerCase().includes(query.trim().toLowerCase()))
  const manual =
    query.trim() && !options.some((m) => m.id === query.trim()) && (!catalog || profile.runtime !== 'copilot')
  if (manual) options.push({ id: query.trim(), name: `Use ${query.trim()}`, efforts: [] })
  const select = (value: string) => {
    change(value, value === model ? effort : '')
    show(false)
    search('')
    highlight(0)
    box.current?.blur()
  }
  useEffect(() => {
    if (open) document.getElementById(`${list}-${index}`)?.scrollIntoView({ block: 'nearest' })
  }, [open, index, list])
  const supports = !!chosen?.efforts.length && id !== 'auto'
  useEffect(() => {
    if (catalog && effort && !chosen?.efforts.includes(effort)) change(model, '')
  }, [catalog, model, effort])
  const defaultEffort = (!model && profile.effort) || chosen?.default_effort
  return (
    <div className="model-options">
      <div
        className="model-control"
        onBlur={(e) => {
          if (!e.currentTarget.contains(e.relatedTarget)) {
            show(false)
            search('')
          }
        }}
      >
        <label htmlFor={list + '-query'}>Model</label>
        <div className="model-input">
          <Search />
          <input
            ref={box}
            id={list + '-query'}
            role="combobox"
            aria-label="Review model"
            aria-expanded={open}
            aria-controls={list}
            aria-autocomplete="list"
            aria-activedescendant={open ? `${list}-${index}` : undefined}
            autoComplete="off"
            placeholder={open ? 'Search models by name or vendor' : `Use profile · ${profile.model}`}
            value={open ? query : model ? chosen?.name || model : `Use profile · ${profile.model}`}
            onFocus={() => {
              show(true)
              highlight(0)
            }}
            onChange={(e) => {
              search(e.target.value)
              show(true)
              highlight(0)
            }}
            onKeyDown={(e) => {
              if (e.key === 'Escape' && open) {
                e.preventDefault()
                e.stopPropagation()
                box.current?.blur()
              }
              if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
                e.preventDefault()
                show(true)
                highlight(Math.max(0, Math.min(options.length - 1, index + (e.key === 'ArrowDown' ? 1 : -1))))
              }
              if (e.key === 'Enter' && open && options[index]) {
                e.preventDefault()
                select(options[index].id)
              }
            }}
          />
          <button
            type="button"
            title="Show model catalog"
            onMouseDown={(e) => e.preventDefault()}
            onClick={() => (open ? box.current?.blur() : box.current?.focus())}
          >
            <ChevronDown />
          </button>
        </div>
        {open && (
          <div className="model-list" id={list} role="listbox" aria-label="Available models">
            {options.map((m, i) => (
              <button
                key={m.id}
                type="button"
                role="option"
                id={`${list}-${i}`}
                tabIndex={-1}
                aria-selected={m.id === model}
                className={index === i ? 'highlighted' : ''}
                onMouseDown={(e) => e.preventDefault()}
                onClick={() => select(m.id)}
              >
                <span className="grow">
                  <b>{m.name}</b>
                  <small>
                    {m.vendor || m.id || 'Follow repository rules'}
                    {m.default_effort ? ` · ${m.default_effort} default` : ''}
                    {m.vision ? ' · vision' : ''}
                  </small>
                </span>
                {m.context && <span className="model-size">{tokens(m.context)} context</span>}
                {m.id === model && <Check />}
              </button>
            ))}
            {!options.length && <small>{catalog ? 'No matching model' : 'Loading models…'}</small>}
          </div>
        )}
      </div>
      <label>
        Reasoning
        <select
          aria-label="Reasoning"
          disabled={!supports}
          value={supports ? effort : ''}
          onChange={(e) => change(model, e.target.value)}
        >
          <option value="">
            {id === 'auto'
              ? 'Auto · model decides'
              : defaultEffort
                ? `Default · ${defaultEffort}`
                : 'Model default'}
          </option>
          {chosen?.efforts.map((a) => (
            <option key={a} value={a}>
              {a}
            </option>
          ))}
        </select>
      </label>
      <div className="model-info">
        <small>
          {error
            ? `Catalog unavailable: ${error}`
            : !catalog
              ? 'Reading model catalog…'
              : id === 'auto'
                ? 'Auto routes the request and selects reasoning. Pick a specific model to override effort.'
                : chosen
                  ? `${tokens(chosen.context)} context · ${tokens(chosen.max_output)} max output${chosen.multiplier != null ? ` · ${chosen.multiplier}×` : ''}${chosen.vision ? ' · vision' : ''}${!supports ? ' · no reasoning override' : ''}`
                  : 'Configured model outside the catalog.'}
        </small>
        <button title="Refresh model catalog" className="icon" onClick={() => retry((n) => n + 1)}>
          <RefreshCw />
        </button>
      </div>
    </div>
  )
}
