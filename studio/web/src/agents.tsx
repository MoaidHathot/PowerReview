import type { ReactNode } from 'react'
import { AiMark, type GlyphProps } from './glyphs'
import { Compass, Microscope, Swords } from './icons'

export type Agent = { role: string; name: string; good: string }
/** How the user wants to think. */
export type Thinking = 'explore' | 'investigate' | 'challenge'

export const thinking: Record<
  Thinking,
  { label: string; hint: string; icon: any; placeholder: string; title: string; idea: string }
> = {
  explore: {
    label: 'Explore',
    hint: 'Think out loud. Options and what they cost, no verdict.',
    icon: Compass,
    placeholder: 'What if…',
    title: 'Nothing is decided yet.',
    idea: 'Try an idea before anybody has to review it. The agents see only what you put in front of them.',
  },
  investigate: {
    label: 'Investigate',
    hint: 'Find out what is true. Reads the code and tests claims.',
    icon: Microscope,
    placeholder: 'What do you want to know?',
    title: 'A second pair of eyes.',
    idea: 'Ask about a decision, request another pass or have an agent try something. Keep reading meanwhile: the answer finds you.',
  },
  challenge: {
    label: 'Challenge',
    hint: 'Prove it wrong. Counterexamples first, politeness second.',
    icon: Swords,
    placeholder: 'What should fall apart?',
    title: 'Convinced? Good. Let’s test that.',
    idea: 'Somebody takes the other side and attacks the claim, not the person. If it holds, you’ll hear that too.',
  },
}
export const ways = Object.keys(thinking) as Thinking[]

/** PowerReviewer's margin note with another sign cut out of it for each agent. The one who checks has the check. */
const signs: Record<string, string> = {
  generalist: 'M12.4 5.5v7.6M8.9 7.4l7 3.8M15.9 7.4l-7 3.8',
  researcher:
    'M12.5 7.3C11 6 9 5.8 7.2 6v6.3c1.8-.2 3.8 0 5.3 1.2 1.5-1.2 3.5-1.4 5.3-1.2V6c-1.8-.2-3.8 0-5.3 1.3Zm0 0v6',
  architect: 'M12.5 5v2M12.5 7l-3.9 6.4M12.5 7l3.9 6.4M9.9 11.3h5.2',
  correctness: 'M8 7.6h9M8 11.2h9',
  challenger: 'M8 7.6h9M8 11.2h9M15.4 5.2l-5.8 8.4',
  performance: 'M7.5 12.9a5.2 5.2 0 1 1 10 0M12.4 12.6l2.7-3.8',
  compatibility: 'M7.6 7.5h9.2l-2.1-2M17.4 11.3H8.2l2.1 2',
  tests: 'M10.6 5.2v3.1l-3 4.9h9.8l-3-4.9V5.2M9.5 5.2h6',
  editor: 'M8.2 13.2l.9-3.1 5.7-5 2.1 2.4-5.7 5Z',
}
const shape = 'M3 3h13.2C20.5 3 23 5.5 23 9.3s-2.5 6.3-6.8 6.3h-5.1L3 22Z'

export function AgentMark({
  role,
  name = '',
  size = 24,
  busy,
  className = '',
}: GlyphProps & { role: string; name?: string; busy?: boolean }) {
  const own = role === 'ask' || passes.includes(role)
  if (own && !busy) return <AiMark size={size} className={className} />
  const sign = own ? 'm7.7 8.9 3.3 3.3 5.6-6' : signs[role]
  return (
    <svg
      width={size}
      height={size}
      viewBox="0 0 24 24"
      className={`glyph agent-mark ${busy ? 'ai-working' : ''} ${className}`}
      aria-hidden="true"
    >
      <path fill="currentColor" d={shape} />
      {sign ? (
        <path className="stroke" d={sign} pathLength={busy ? 1 : undefined} />
      ) : (
        // An agent from the user's own configuration has no sign, but a name.
        <text className="letters" x="12.6" y="12.6" textAnchor="middle">
          {(name || role).slice(0, 2).toUpperCase()}
        </text>
      )}
    </svg>
  )
}

/** Machines are square, and every agent wears its own sign. */
export function AgentFace({
  role,
  name,
  size = 26,
  busy,
  children,
}: {
  role: string
  name: string
  size?: number
  busy?: boolean
  children?: ReactNode
}) {
  return (
    <span className="face" data-kind="ai" data-agent={role} style={{ width: size, height: size }} title={name}>
      <AgentMark role={role} name={name} size={size * 0.66} busy={busy} />
      {children}
    </span>
  )
}

/** What a review looks at itself. These passes have no name of their own: it is PowerReviewer who speaks. */
const passes = ['whole', 'investigator', 'verifier', 'integrator', 'article', 'followup']
/** Conversations from before agents had names called them by their role. */
export function whoIs(agents: Agent[], speaker: string, role?: string): Agent {
  const key = role ?? (speaker === 'PowerReviewer' ? 'ask' : speaker)
  // Whoever raised the point. The list of conversations doesn't know which specialist that was.
  if (key === 'origin') return { role: 'whole', name: 'PowerReviewer', good: 'Raised this point' }
  if (passes.includes(key)) return { role: key, name: 'PowerReviewer', good: 'The review itself' }
  return (
    agents.find((a) => a.role === key) ??
    agents.find((a) => a.name === speaker) ?? {
      role: key,
      name: speaker[0]?.toUpperCase() + speaker.slice(1).replace(/[-_]/g, ' '),
      good: '',
    }
  )
}
/** Who answers when the user leaves it to Studio. The same rule as on the server. */
export const leadOf = (mode: Thinking, review: boolean) =>
  mode === 'challenge' ? 'challenger' : review ? 'ask' : 'generalist'
