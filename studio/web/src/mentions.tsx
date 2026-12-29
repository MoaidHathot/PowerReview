import { createContext, useMemo, useState } from 'react'
import type { View } from './api'

export type Person = { id: string; name: string; unique_name?: string }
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
