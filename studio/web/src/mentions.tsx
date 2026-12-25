import { createContext, useContext, useMemo, useRef, useState } from 'react'
import { AtSign, Search } from './icons'
import { api, type View } from './api'

type Person = { id: string; name: string; unique_name?: string }
const guid = /^[\da-f]{8}-(?:[\da-f]{4}-){3}[\da-f]{12}$/i
const canonical = /@<([\da-f-]{36})>/gi
export const Mentions = createContext<{
  url: string
  people: Map<string, Person>
  remember: (people: Person[]) => void
} | null>(null)

export function useDirectory(view: View) {
  const [extra, add] = useState<Person[]>([])
  return useMemo(() => {
    if (!view.capabilities?.remote) return null
    const s = view.session,
      pr = s.pull_request
    const people = new Map<string, Person>()
    function include(p: any) {
      if (!p?.id || !guid.test(p.id) || p.is_container || !(p.name || p.display_name)) return
      people.set(p.id.toLowerCase(), { id: p.id, name: p.name || p.display_name, unique_name: p.unique_name })
    }
    include(pr.author)
    pr.reviewers.forEach(include)
    include(s.local_identity)
    for (const thread of s.threads.items) {
      Object.values(thread.identities ?? {}).forEach(include)
      for (const c of thread.comments) {
        include(c.author)
        c.likes?.forEach(include)
      }
    }
    extra.forEach(include)
    return { url: pr.url, people, remember: (rows: Person[]) => add((old) => [...old, ...rows]) }
  }, [view, extra])
}

// Keep Azure's ID in the wire text. Names are always inserted as text nodes,
// never interpreted as markup or matched to an account by display name alone.
export function renderMentions(root: DocumentFragment, people?: Map<string, Person>) {
  const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT)
  const nodes: Text[] = []
  while (walker.nextNode())
    if (walker.currentNode.textContent?.includes('@<')) nodes.push(walker.currentNode as Text)
  for (const node of nodes) {
    if (node.parentElement?.closest('code,pre')) continue
    const parts: (string | Node)[] = []
    let end = 0
    for (const m of node.data.matchAll(canonical)) {
      const id = m[1],
        person = people?.get(id.toLowerCase()),
        tag = document.createElement('span')
      tag.className = 'ado-mention'
      tag.title = person?.unique_name || id
      tag.textContent = '@' + (person?.name ?? 'Unknown user')
      parts.push(node.data.slice(end, m.index), tag)
      end = m.index! + m[0].length
    }
    if (end) node.replaceWith(...parts, node.data.slice(end))
  }
}

export function MentionInput({
  value,
  change,
  save,
  close,
  focus = true,
}: {
  value: string
  change: (v: string) => void
  save: () => void
  close: () => void
  focus?: boolean
}) {
  const directory = useContext(Mentions),
    ref = useRef<HTMLTextAreaElement>(null)
  const [query, setQuery] = useState<{ start: number; end: number; term: string }>()
  const [cursor, select] = useState(0),
    [busy, wait] = useState(false),
    [error, fail] = useState('')
  const labels = useRef(new Map<string, string>())
  function label(id: string) {
    const person = directory?.people.get(id.toLowerCase())
    if (!person) return `@<${id}>`
    for (const [name, key] of labels.current) if (key.toLowerCase() === id.toLowerCase()) return name
    const name = person.name.replace(/[\[\]\r\n]/g, ' ')
    let token = `@[${name}]`
    if (labels.current.has(token)) token = `@[${name} · ${id.slice(0, 8)}]`
    labels.current.set(token, id)
    return token
  }
  const visible = value.replace(canonical, (_, id) => label(id))
  const wire = (text: string) =>
    text.replace(/@\[[^\]\n]+\]/g, (token) =>
      labels.current.has(token) ? `@<${labels.current.get(token)}>` : token,
    )
  function input(text: string, at: number) {
    change(wire(text))
    select(0)
    fail('')
    const m = directory && /(?:^|\s)@([^@\[\]<>\n]{0,80})$/.exec(text.slice(0, at))
    setQuery(m ? { term: m[1], start: at - 1 - m[1].length, end: at } : undefined)
  }
  const choices = Array.from(directory?.people.values() ?? [])
    .filter((p) =>
      `${p.name} ${p.unique_name || ''}`.toLowerCase().includes(query?.term.trim().toLowerCase() || ''),
    )
    .slice(0, 8)
  function choose(p: Person) {
    if (!query) return
    const prefix = visible.slice(0, query.start) + label(p.id) + ' '
    change(wire(prefix + visible.slice(query.end)))
    setQuery(undefined)
    requestAnimationFrame(() => {
      ref.current?.focus()
      ref.current?.setSelectionRange(prefix.length, prefix.length)
    })
  }
  async function search() {
    if (!directory || !query) return
    wait(true)
    fail('')
    try {
      const found = await api<Person[]>('people', { url: directory.url, query: query.term.trim() })
      directory.remember(found)
      if (!found.length) fail('No directory matches.')
    } catch (e: any) {
      fail(e.message)
    } finally {
      wait(false)
      ref.current?.focus()
    }
  }
  return (
    <>
      <textarea
        ref={ref}
        autoFocus={focus}
        rows={4}
        aria-label="Comment text"
        placeholder={
          directory ? 'Write a comment…   @ to mention someone' : 'Leave a note…   Markdown supported'
        }
        value={visible}
        onChange={(e) => input(e.target.value, e.target.selectionStart)}
        onClick={() => setQuery(undefined)}
        onKeyDown={(e) => {
          if (e.nativeEvent.isComposing) return
          if (query && e.key === 'Escape') {
            e.preventDefault()
            setQuery(undefined)
            return
          }
          if (query && choices.length && !e.ctrlKey && !e.metaKey) {
            if (['ArrowDown', 'ArrowUp'].includes(e.key)) {
              e.preventDefault()
              select((cursor + (e.key === 'ArrowDown' ? 1 : -1) + choices.length) % choices.length)
              return
            }
            if (e.key === 'Enter' || e.key === 'Tab') {
              e.preventDefault()
              choose(choices[cursor] || choices[0])
              return
            }
          }
          if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) {
            e.preventDefault()
            save()
          }
          if (e.key === 'Escape') close()
          if (['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(e.key)) setQuery(undefined)
        }}
      />
      {query && (
        <div className="mention-list" role="listbox" aria-label="Mention someone">
          {choices.map((p, i) => (
            <button
              key={p.id}
              role="option"
              aria-selected={cursor === i}
              onMouseDown={(e) => e.preventDefault()}
              onClick={() => choose(p)}
            >
              <AtSign />
              <b>{p.name}</b>
              <small className="crop">{p.unique_name || p.id.slice(0, 8)}</small>
            </button>
          ))}
          <button className="text-btn" disabled={query.term.trim().length < 2 || busy} onClick={search}>
            <Search />
            {busy ? 'Searching…' : 'Search organization'}
          </button>
          {error && <small className="red">{error}</small>}
        </div>
      )}
    </>
  )
}
