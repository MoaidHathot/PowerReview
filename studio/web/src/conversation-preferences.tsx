import type { ReactNode } from 'react'
import type { ConversationSettings, Profile, Setup } from './api'
import { ModelPicker } from './model-picker'

type Layout = ConversationSettings['layout']
const places: Record<Layout, [string, string]> = {
  docked: ['Beside the code', 'A tab for each, where the comments are'],
  floating: ['Over the code', 'A window you can move, one for each'],
  expanded: ['On the whole desk', 'With everything you ever asked here'],
}
/** Studio in a few strokes, with the conversation where it will be. */
function Sketch({ layout }: { layout: Layout }) {
  const sheet = (x: number, y: number, w: number, h: number, on = false) => (
    <rect x={x} y={y} width={w} height={h} rx="2.5" className={on ? 'on' : ''} />
  )
  const lines = (x: number, y: number, widths: number[]): ReactNode =>
    widths.map((w, i) => <path key={i} d={`M${x} ${y + i * 6}h${w}`} />)
  return (
    <svg viewBox="0 0 132 78" className="glyph sketch" aria-hidden="true">
      {sheet(4, 4, 124, 13)}
      {layout === 'expanded' ? (
        <>
          {sheet(4, 20, 34, 54)}
          {lines(9, 28, [22, 16, 24, 12])}
          {sheet(41, 20, 87, 54, true)}
        </>
      ) : (
        <>
          {sheet(4, 20, 22, 54)}
          {lines(8, 28, [13, 9, 12])}
          {sheet(29, 20, 62, 54)}
          {lines(35, 28, [34, 44, 26, 40, 30, 38, 20])}
          {sheet(94, 20, 34, 54, layout === 'docked')}
          {layout === 'floating' && lines(99, 28, [22, 16, 20])}
          {layout === 'floating' && sheet(49, 29, 52, 37, true)}
        </>
      )}
    </svg>
  )
}

/** Preferences for talking with agents. */
export function ConversationPreferences({
  setup,
  value,
  change,
}: {
  setup: Setup
  value: ConversationSettings
  change: (value: Partial<ConversationSettings>) => void
}) {
  const profile = setup.profiles.find((p) => p.name === setup.default_profile) ?? (setup.profiles[0] as Profile)
  return (
    <>
      <fieldset className="places">
        <legend>Where a conversation opens</legend>
        {(Object.keys(places) as Layout[]).map((layout) => {
          const [name, hint] = places[layout]
          return (
            <label key={layout} className={value.layout === layout ? 'on' : ''}>
              <input
                type="radio"
                name="conversation-layout"
                value={layout}
                checked={value.layout === layout}
                onChange={() => change({ layout })}
              />
              <Sketch layout={layout} />
              <b>{name}</b>
              <small>{hint}</small>
            </label>
          )
        })}
      </fieldset>
      <small>
        It’s the same conversation everywhere. The buttons in its head move it, with everything you typed and
        attached.
      </small>
      <label className="check">
        <input type="checkbox" checked={value.team} onChange={(e) => change({ team: e.target.checked })} />
        Whoever answers may ask other agents
      </label>
      <small>
        They only do when a speciality could change the answer, and you see who said what. It takes longer and
        uses more requests. You can decide otherwise in each conversation, behind the name of the agent.
      </small>
      <b>Model</b>
      <ModelPicker
        profile={profile}
        model={value.model ?? ''}
        effort={value.effort ?? ''}
        change={(model, effort) => change({ model: model || null, effort: effort || null })}
      />
      <small>
        For every agent in a conversation. Unless you choose another, it is the model and the reasoning of your
        review profile. Reviews don’t change with this.
      </small>
    </>
  )
}
