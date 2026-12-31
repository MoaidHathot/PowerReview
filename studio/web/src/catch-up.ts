import type { Change, Comment, Run, View } from './api'
import type { Attention, Judgment } from './attention'
import { api, useInputs } from './api'
import { hiddenPage } from './markdown'
import { lineChanges, listChanges, trackChanges, type FileChange } from './tracked'
import { usualKinds } from './change-nav'
import { useState } from 'react'

/** Where a review was left. It has names of changes and discussions, never their words. */
export type Trail = {
  /** The version the reader knew. */
  from: number
  at?: string
  looked: string[]
  /** The version it ended with. A newer one begins the next trail. */
  finished?: number
  finished_at?: string
}
export type Basis = { from: number; at?: string; looked: string[]; finished?: boolean }

/** The version to compare with, and since when: where the reader finished, or else where they were seen last. */
export function basisOf(trail: Trail | undefined, view: View): Basis | undefined {
  const latest = Number(view.session.iteration.id) || 0
  if (!latest) return
  if (trail && trail.from < latest) {
    if (trail.finished === undefined) return { from: trail.from, at: trail.at, looked: trail.looked }
    if (trail.finished >= latest)
      return { from: trail.from, at: trail.finished_at, looked: trail.looked, finished: true }
    return { from: trail.finished, at: trail.finished_at, looked: [] }
  }
  if (trail?.finished !== undefined && trail.finished >= latest)
    return { from: trail.from, at: trail.finished_at, looked: trail.looked, finished: true }
  const pushed = view.changes?.items.find((c) => c.kind === 'pushed' && c.seq > view.changes!.seen)
  const known = Number(pushed?.from) || 0
  if (known && known < latest) return { from: known, at: view.changes?.seen_at, looked: [] }
  const read = Object.values<any>(view.session.review.checkpoints ?? {})
    .map((c) => Number(c?.iteration) || 0)
    .filter((n) => n && n < latest)
  if (read.length) return { from: Math.max(...read), looked: [] }
  // Whoever commented on a version has seen it.
  const me = view.session.local_identity?.id?.toLowerCase(),
    spoke = [
      ...view.session.threads.items
        .filter((t: any) => me && t.comments[0]?.author?.id?.toLowerCase() === me)
        .map((t: any) => Number(t.tracking?.original_iteration) || 0),
      ...Object.values<any>(view.session.draft_operations)
        .filter((d) => d.author === 'user')
        .map((d) => Number(d.anchor?.iteration) || 0),
    ].filter((n) => n && n < latest)
  if (spoke.length) return { from: Math.max(...spoke), looked: [] }
}

export type ChangedFile = {
  path: string
  /** Read by its sections, not by its lines. */
  page: boolean
  /** `new`, `deleted` or `binary` stand for the whole file. */
  whole?: 'new' | 'deleted' | 'binary'
  changes: FileChange[]
}
export type Progress = { files?: ChangedFile[]; more?: number; error?: string }
const most = 60
const known = new Map<string, Promise<{ files: ChangedFile[]; more: number }>>()
const isPage = (path: string) => /\.(md|markdown|mdown|mdx)$/i.test(path)

async function changesIn(url: string, file: any, from: number): Promise<ChangedFile> {
  const diff = await api('diff', { url, file: file.path, from }),
    { left, right } = diff,
    page = isPage(file.path),
    text = (s: string | null) => (s ?? '').replace(/\r\n?/g, '\n')
  const whole =
    left.binary || right.binary ? 'binary' : left.missing ? 'new' : right.missing ? 'deleted' : undefined
  if (whole)
    return {
      path: file.path,
      page,
      whole,
      changes: [
        {
          key: `${whole}:${String(right.missing ? left.revision : right.revision).slice(0, 12)}`,
          kind: whole === 'new' ? 'added' : whole === 'deleted' ? 'removed' : 'modified',
          section: '',
          words: { new: 'A new file', deleted: 'The file was deleted', binary: 'A file without text' }[whole],
          was: '',
          now: '',
        },
      ],
    }
  const [before, after] = [text(left.text), text(right.text)]
  if (!page) return { path: file.path, page, changes: lineChanges(before, after) }
  const [older, newer] = await Promise.all([hiddenPage(before), hiddenPage(after)])
  trackChanges(older, newer, { before, after, show: new Set(usualKinds) })
  return {
    path: file.path,
    page,
    changes: listChanges(newer).map(({ els: _, number: __, ...change }) => change),
  }
}
async function changesSince(url: string, from: number) {
  const all = await api<any[]>('files', { url, from }),
    files: ChangedFile[] = []
  let next = 0
  await Promise.all(
    Array.from({ length: 4 }, async () => {
      while (next < Math.min(all.length, most)) {
        const at = next++
        files[at] = await changesIn(url, all[at], from)
      }
    }),
  )
  return { files: files.filter((f) => f.changes.length), more: Math.max(0, all.length - most) }
}
/** What changed in the files since a version. It is worked out once, when somebody wants to see it. */
export function useChangesSince(
  url: string,
  from: number | undefined,
  latest: number,
  commit: string,
  wanted: boolean,
  turn: number,
): Progress {
  const [state, set] = useState<Progress>({})
  useInputs(
    (current) => {
      // Nothing was pushed since then.
      if (from === latest) return set({ files: [] })
      set({})
      if (!from || !wanted) return
      const key = `${url}|${from}|${commit}`
      let work = known.get(key)
      if (!work) {
        known.set(key, (work = changesSince(url, from)))
        work.catch(() => known.delete(key))
        if (known.size > 8) known.delete(known.keys().next().value!)
      }
      work.then(
        (found) => current() && set(found),
        (e) => current() && set({ error: e.message }),
      )
    },
    [url, from, latest, commit, wanted, turn],
  )
  return state
}

export type Standing = 'open' | 'partly' | 'unclear' | 'touched' | 'claimed' | 'addressed'
export type Concern = { comment: Comment; standing: Standing; says: string; why?: string }
const closed = ['closed', 'fixed', 'wont_fix', 'by_design']
export const overlap = (a?: [number, number], b?: [number, number]) =>
  !!a && !!b && a[0] <= b[1] && b[0] <= a[1]
export const rangeOf = (c: Comment): [number, number] | undefined =>
  c.start && c.side !== 'left' && !c.stale ? [c.start, c.end || c.start] : undefined

/** What became of the points the reader made. Only a check of this version says that one is settled: a status on Azure
 * says that somebody thinks so. */
export function concernsOf(
  comments: Comment[],
  judgments: Map<number, Judgment>,
  view: View,
  since: string | undefined,
  files: ChangedFile[] | undefined,
): Concern[] {
  const latest = `v${view.session.iteration.id}`,
    after = since ? Date.parse(since) : 0,
    moved = new Set(
      (view.changes?.items ?? [])
        .filter((c: Change) => c.kind === 'status' && c.thread && Date.parse(c.at) >= after)
        .map((c) => c.thread),
    )
  const order: Standing[] = ['open', 'partly', 'unclear', 'touched', 'claimed', 'addressed']
  return comments
    .flatMap((comment): Concern[] => {
      if (comment.kind !== 'thread' || !comment.mine) return []
      const id = comment.raw.id,
        row = judgments.get(id),
        check =
          row && !row.evidence_issue && row.thread_version && row.thread_version === view.thread_versions?.[id]
            ? row
            : undefined,
        shut = closed.includes(comment.status)
      const say = (standing: Standing, says: string): Concern[] => [
        { comment, standing, says, why: check?.reason },
      ]
      if (check && ['still_applies', 'regressed'].includes(check.outcome))
        return say(
          'open',
          check.outcome === 'regressed' ? `Broken again in ${latest}` : `Still applies in ${latest}`,
        )
      if (check?.outcome === 'partially_addressed') return say('partly', `Partly addressed in ${latest}`)
      if (shut && !moved.has(id)) return []
      if (check && ['addressed', 'obsolete'].includes(check.outcome))
        return say('addressed', check.outcome === 'obsolete' ? 'No longer relevant' : `Addressed in ${latest}`)
      if (check?.outcome === 'needs_human') return say('unclear', 'Needs your judgment')
      if (shut) return say('claimed', `Marked resolved. Not checked on ${latest}`)
      const lines = rangeOf(comment)
      return files?.some((f) => f.path === comment.file && f.changes.some((c) => overlap(c.lines, lines)))
        ? say('touched', `Its lines changed. Not checked on ${latest}`)
        : say('open', 'Open')
    })
    .sort((a, b) => order.indexOf(a.standing) - order.indexOf(b.standing))
}

/** A discussion counts as new again when somebody writes in it. */
export const threadKey = (c: Comment) =>
  c.kind === 'thread' ? `t:${c.raw.id}:${c.raw.comments?.at(-1)?.id ?? 0}` : `d:${c.id}`
export const changeKey = (path: string, key: string) => `c:${path}:${key}`

export type Remaining = {
  key: string
  text: string
  tone: 'need' | 'wait' | 'ok'
  go?: 'people' | 'concerns' | 'fresh' | 'changes' | 'submit' | 'details' | 'review'
}
/** What stands between the reader and an approval, from what is known here. */
export function remaining({
  view,
  attention,
  comments,
  waiting,
  concerns,
  unread,
  run,
  checks,
}: {
  view: View
  attention: Map<string, Attention>
  comments: Comment[]
  waiting: Comment[]
  concerns: Concern[]
  /** Changes nobody looked at, or nothing while they are being worked out. */
  unread?: number
  /** A finished review of this version. */
  run?: Run
  checks?: any
}): Remaining[] {
  const s = view.session,
    latest = `v${s.iteration.id}`,
    list: Remaining[] = [],
    some = (n: number, one: string, many: string) => `${n} ${n === 1 ? one : many}`
  const of = (...standing: Standing[]) => concerns.filter((c) => standing.includes(c.standing)).length
  const open = of('open', 'partly'),
    unchecked = of('unclear', 'touched', 'claimed')
  list.push(
    waiting.length
      ? {
          key: 'people',
          text: some(waiting.length, 'discussion waits', 'discussions wait') + ' for your answer',
          tone: 'need',
          go: 'people',
        }
      : { key: 'people', text: 'Nobody waits for your answer', tone: 'ok' },
    open
      ? {
          key: 'open',
          text: some(open, 'of your points is', 'of your points are') + ' still open',
          tone: 'need',
          go: 'concerns',
        }
      : {
          key: 'open',
          text: concerns.length ? 'None of your points is known to be open' : 'You have no open points',
          tone: 'ok',
        },
  )
  if (unchecked)
    list.push({
      key: 'unchecked',
      text: some(unchecked, 'of your points', 'of your points') + ' may be settled, but nobody checked',
      tone: 'wait',
      go: 'concerns',
    })
  if (unread !== undefined)
    list.push(
      unread
        ? {
            key: 'changes',
            text: some(unread, 'change', 'changes') + ' you haven’t looked at',
            tone: 'need',
            go: 'changes',
          }
        : { key: 'changes', text: 'You looked at everything that changed', tone: 'ok' },
    )
  const drafts = comments.filter((c) => c.kind === 'draft' && !c.stale),
    undecided = drafts.filter(
      (c) => c.ai && c.status === 'draft' && attention.get(c.id)?.bucket === 'action',
    ).length,
    ready = drafts.filter((c) => c.status === 'pending').length
  if (undecided)
    list.push({
      key: 'undecided',
      text: some(undecided, 'AI suggestion', 'AI suggestions') + ' to decide on',
      tone: 'wait',
      go: 'fresh',
    })
  if (ready)
    list.push({
      key: 'ready',
      text: some(ready, 'approved comment', 'approved comments') + ' not submitted yet',
      tone: 'wait',
      go: 'submit',
    })
  list.push(
    run
      ? { key: 'ai', text: `The AI reviewed ${latest}`, tone: 'ok' }
      : { key: 'ai', text: `The AI hasn’t reviewed ${latest}`, tone: 'wait', go: 'review' },
  )
  if (/conflict/i.test(s.pull_request.merge_status ?? ''))
    list.push({ key: 'conflicts', text: 'It has merge conflicts', tone: 'need', go: 'details' })
  const fits = checks && (!checks.commit || checks.commit === s.iteration.source_commit)
  const failed = fits
    ? checks.items.filter((c: any) => c.required && /reject|fail|error|broken/i.test(c.state)).length
    : 0
  list.push(
    failed
      ? {
          key: 'checks',
          text: some(failed, 'required check', 'required checks') + ' failed',
          tone: 'need',
          go: 'details',
        }
      : fits
        ? { key: 'checks', text: 'No required check failed', tone: 'ok' }
        : {
            key: 'checks',
            text: `Builds and policies of ${latest} aren’t loaded`,
            tone: 'wait',
            go: 'details',
          },
  )
  return list
}
