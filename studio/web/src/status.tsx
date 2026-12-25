import { useRef, useState } from 'react'
import {
  ChevronDown,
  GitMerge,
  GitPullRequest,
  GitPullRequestArrow,
  GitPullRequestClosed,
  GitPullRequestDraft,
  LoaderCircle,
} from './icons'
import { api, notify, type View } from './api'
import { Menu, type MenuItem } from './menu'
import { Confirm } from './dialogs'

export type PrState = 'draft' | 'active' | 'completed' | 'abandoned'
export const prStates: Record<PrState, [string, any]> = {
  draft: ['Draft', GitPullRequestDraft],
  active: ['Active', GitPullRequest],
  completed: ['Merged', GitMerge],
  abandoned: ['Abandoned', GitPullRequestClosed],
}
export const stateOf = (status: string, draft?: boolean): PrState =>
  status === 'completed' || status === 'abandoned' ? status : draft || status === 'draft' ? 'draft' : 'active'

type Action = 'publish' | 'draft' | 'abandon' | 'reactivate'
export type StateResult = { url: string; status: string; draft: boolean; view?: View }
export type StateTarget = { url: string; title: string; number?: number; state: PrState; votes: boolean }
const undo: Record<Action, Action> = {
  publish: 'draft',
  draft: 'publish',
  abandon: 'reactivate',
  reactivate: 'abandon',
}
const done: Record<Action, string> = {
  publish: 'is published. Reviewers can see it’s ready.',
  draft: 'is a draft again.',
  abandon: 'is abandoned.',
  reactivate: 'is active again.',
}

/** Status changes for your own pull requests, shared by the PR header and the lists. */
export function usePrActions(changed: (result: StateResult) => void) {
  const [busy, wait] = useState(''),
    [asking, ask] = useState<{ target: StateTarget; action: Action }>()
  async function apply(target: StateTarget, action: Action, again = true) {
    wait(target.url)
    try {
      const result = await api<StateResult>('pr_state', { url: target.url, action })
      changed(result)
      notify(
        `${target.number ? `#${target.number}` : target.title} ${done[action]}`,
        false,
        again
          ? {
              label: 'Undo',
              run: () => void apply(target, undo[action], false).catch((e) => notify(e.message, true)),
            }
          : undefined,
      )
    } finally {
      wait('')
    }
  }
  const start = (target: StateTarget, action: Action) => {
    // Publishing is one click with an Undo. Losing votes or closing the PR isn't.
    if (action === 'abandon' || (action === 'draft' && target.votes)) ask({ target, action })
    else apply(target, action).catch((e) => notify(e.message, true))
  }
  const items = (target: StateTarget): MenuItem[] =>
    target.state === 'draft'
      ? [
          { label: 'Publish', icon: GitPullRequestArrow, run: () => start(target, 'publish') },
          { label: 'Abandon…', icon: GitPullRequestClosed, danger: true, run: () => start(target, 'abandon') },
        ]
      : target.state === 'active'
        ? [
            {
              label: target.votes ? 'Return to draft…' : 'Return to draft',
              icon: GitPullRequestDraft,
              run: () => start(target, 'draft'),
            },
            {
              label: 'Abandon…',
              icon: GitPullRequestClosed,
              danger: true,
              run: () => start(target, 'abandon'),
            },
          ]
        : target.state === 'abandoned'
          ? [{ label: 'Reactivate', icon: GitPullRequestArrow, run: () => start(target, 'reactivate') }]
          : []
  const dialog = asking && (
    <Confirm
      title={asking.action === 'abandon' ? 'Abandon this pull request?' : 'Return to draft?'}
      label={asking.action === 'abandon' ? 'Abandon' : 'Return to draft'}
      danger={asking.action === 'abandon'}
      close={() => ask(undefined)}
      action={() => apply(asking.target, asking.action)}
    >
      <p>
        <b>{asking.target.title}</b>
      </p>
      <p>
        {asking.action === 'abandon'
          ? 'It closes without merging and leaves everyone’s inbox. The branch and discussions stay, and you can reactivate it later.'
          : 'Azure DevOps clears the votes it already has. Reviewers vote again after you publish.'}
      </p>
    </Confirm>
  )
  return { items, dialog, busy, start }
}

export function PrStatus({
  target,
  mine,
  actions,
}: {
  target: StateTarget
  mine: boolean
  actions: ReturnType<typeof usePrActions>
}) {
  const owner = useRef<HTMLButtonElement>(null)
  const [open, set] = useState(false)
  const [label, Icon] = prStates[target.state]
  const items = mine ? actions.items(target) : []
  if (!items.length)
    return (
      <span className="pr-status" data-state={target.state}>
        <Icon />
        {label}
      </span>
    )
  return (
    <>
      <button
        ref={owner}
        className="pr-status"
        data-state={target.state}
        aria-haspopup="menu"
        aria-expanded={open}
        aria-label={`Status of ${target.number ? `#${target.number}` : target.title}: ${label}`}
        title="Change the status of your pull request"
        disabled={actions.busy === target.url}
        onClick={(e) => {
          e.stopPropagation()
          set(!open)
        }}
      >
        {actions.busy === target.url ? <LoaderCircle className="spin" /> : <Icon />}
        {label}
        <ChevronDown />
      </button>
      {open && <Menu anchor={owner} close={() => set(false)} label="Pull request status" items={items} />}
    </>
  )
}
