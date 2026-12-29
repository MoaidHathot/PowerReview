import { useState } from 'react'
import { api, report, useLoad, type Profile, type Setup, type WritingSettings } from './api'
import { ModelPicker } from './model-picker'

const languageName = (tag: string) => {
  try {
    return new Intl.DisplayNames(undefined, { type: 'language' }).of(tag) ?? tag
  } catch {
    return tag
  }
}
/** One snippet per line, as `name: text`. A line that starts with a space goes on with the text before it. */
const listed = (snippets?: Record<string, string> | null) =>
  Object.entries(snippets ?? {})
    .map(([name, text]) => `${name}: ${text.replace(/\n/g, '\n  ')}`)
    .join('\n')
function read(text: string) {
  const result: Record<string, string> = {}
  let last = ''
  for (const line of text.split('\n')) {
    const [, name, rest] = /^([^:\s][^:]{0,39}):\s?(.*)$/.exec(line) ?? []
    if (name) result[(last = name.trim())] = rest
    else if (last && /^\s/.test(line)) result[last] += '\n' + line.replace(/^ {1,2}/, '')
  }
  return Object.fromEntries(Object.entries(result).filter(([, value]) => value.trim()))
}

/** Preferences for everything that helps while writing a comment. */
export function WritingPreferences({
  setup,
  value,
  change,
}: {
  setup: Setup
  value: WritingSettings
  change: (value: Partial<WritingSettings>) => void
}) {
  const [snippets, setSnippets] = useState(() => listed(value.snippets))
  const words = useLoad(() => api<string[]>('words'), []),
    [removed, remove] = useState<string[]>([])
  const profile = setup.profiles.find((p) => p.name === setup.default_profile) ?? (setup.profiles[0] as Profile)
  const active = value.languages?.length ? value.languages : setup.spelling_active
  const known = (words.value ?? []).filter((w) => !removed.includes(w))
  return (
    <>
      <label className="check">
        <input
          type="checkbox"
          checked={value.approve_on_save}
          onChange={(e) => change({ approve_on_save: e.target.checked })}
        />
        Approve what I write as soon as I save it
      </label>
      <small>
        Comments, replies, likes and status changes of your own then only wait for Submit review. The box beside
        Save does the same while you write. What agents draft still waits for your approval.
      </small>
      <label className="check">
        <input
          type="checkbox"
          checked={value.spelling}
          disabled={!setup.spelling_languages.length}
          onChange={(e) => change({ spelling: e.target.checked })}
        />
        Underline typos
      </label>
      <small>
        {setup.spelling_languages.length
          ? 'Windows checks your text on this computer. Code, names, links and paths are left alone.'
          : 'Windows has no spelling dictionary here. Add a language with “Basic typing” in Windows Settings.'}
      </small>
      {value.spelling && setup.spelling_languages.length > 1 && (
        <fieldset className="languages">
          <legend>Languages</legend>
          {setup.spelling_languages.map((tag) => (
            <label className="check" key={tag}>
              <input
                type="checkbox"
                checked={active.includes(tag)}
                onChange={(e) =>
                  change({ languages: e.target.checked ? [...active, tag] : active.filter((t) => t !== tag) })
                }
              />
              {languageName(tag)}
            </label>
          ))}
          <small>A word is fine if one of them knows it. Without any, Studio follows Windows.</small>
        </fieldset>
      )}
      {!!words.value?.length && (
        <div className="taught">
          <b>Your dictionary</b>
          {known.map((w) => (
            <button
              key={w}
              className="chip"
              title={`Forget “${w}”`}
              onClick={() => {
                remove((old) => [...old, w])
                api('words', { remove: [w] }).catch(report)
              }}
            >
              {w} ×
            </button>
          ))}
          {!known.length && <small>Empty</small>}
        </div>
      )}
      <label className="check">
        <input
          type="checkbox"
          checked={value.completion}
          onChange={(e) => change({ completion: e.target.checked })}
        />
        Finish names from the code, files and labels while I type
      </label>
      <small>Tab takes a suggestion, Esc hides it. Ctrl+Space asks for one at any time.</small>
      <label>
        <span>Snippets · what you write often, one per line as “name: text”</span>
        <textarea
          rows={3}
          placeholder={'tests: Could you add a test for this?\nwhy: What happens when this is empty?'}
          value={snippets}
          onChange={(e) => {
            setSnippets(e.target.value)
            change({ snippets: read(e.target.value) })
          }}
        />
      </label>
      <b>AI help</b>
      <label className="check">
        <input
          type="checkbox"
          checked={value.continuation}
          onChange={(e) => change({ continuation: e.target.checked })}
        />
        Suggest how my sentence goes on when I pause
      </label>
      <small>
        Grey text at the cursor. Tab takes it, and it goes away when you type something else. Every pause asks
        the model below, which can use up requests. Ctrl+Shift+Space asks once, also when this is off.
      </small>
      <ModelPicker
        profile={{ ...profile, effort: undefined }}
        model={value.model ?? ''}
        effort={value.effort ?? ''}
        change={(model, effort) => change({ model: model || null, effort: effort || null })}
      />
      <small>
        For Paraphrase, for finishing sentences and for comments from conversations. Unless you choose another,
        it is the model of your review profile at its own default reasoning: a sentence rarely needs more, and
        you wait less. Your text and the lines it is about are sent to that model.
      </small>
    </>
  )
}
