import type { SVGProps } from 'react'

export type GlyphProps = SVGProps<SVGSVGElement> & { size?: number | string }

/** PowerReviewer's own mark: a checked margin note. It replaces the generic
 * "AI sparkles", so everything the reviewer touched looks like its signature. */
export function AiMark({ size = 24, className = '', ...props }: GlyphProps) {
  return (
    <svg
      width={size}
      height={size}
      viewBox="0 0 24 24"
      fill="currentColor"
      className={'glyph ' + className}
      aria-hidden="true"
      {...props}
    >
      <path
        fillRule="evenodd"
        d="M3 3h13.2C20.5 3 23 5.5 23 9.3s-2.5 6.3-6.8 6.3h-5.1L3 22ZM6.9 9.7l2.4 2.4 1.7 1.7 1.6-1.7 4.7-5.1-1.7-1.6-4.7 5.1-2.4-2.4Z"
      />
    </svg>
  )
}

/** The same note while its check is still being written. */
export function AiWorking({ size = 24, className = '', ...props }: GlyphProps) {
  return (
    <svg
      width={size}
      height={size}
      viewBox="0 0 24 24"
      className={'glyph ai-working ' + className}
      aria-hidden="true"
      {...props}
    >
      <path fill="currentColor" d="M3 3h13.2C20.5 3 23 5.5 23 9.3s-2.5 6.3-6.8 6.3h-5.1L3 22Z" />
      <path className="stroke" d="m7.7 8.9 3.3 3.3 5.6-6" pathLength="1" />
    </svg>
  )
}

/** The same note with a question on it: an agent can't go on without you. */
export function AiAsks({ size = 24, className = '', ...props }: GlyphProps) {
  return (
    <svg
      width={size}
      height={size}
      viewBox="0 0 24 24"
      className={'glyph ai-asks ' + className}
      aria-hidden="true"
      {...props}
    >
      <path fill="currentColor" d="M3 3h13.2C20.5 3 23 5.5 23 9.3s-2.5 6.3-6.8 6.3h-5.1L3 22Z" />
      <path className="stroke" d="M10.4 7.5a2.3 2.3 0 1 1 3.4 2.1c-.8.4-1.2.8-1.2 1.6M12.6 12.7v1.3" />
    </svg>
  )
}

const votePaths: Record<string, string> = {
  '10': 'm3 6.3 2.2 2.2L9.2 3.8',
  '5': 'm2.3 5.7 2 2 3.4-4M9.6 8.6v.1',
  '-5': 'M4.2 3.2v5.6M7.8 3.2v5.6',
  '-10': 'm3.3 3.3 5.4 5.4M8.7 3.3 3.3 8.7',
  declined: 'M3 6h6',
}
/** Shape carries the verdict; colour only repeats it. */
export function VoteGlyph({ vote, declined }: { vote: number; declined?: boolean }) {
  const path = votePaths[declined ? 'declined' : String(vote)]
  if (!path) return null
  return (
    <svg viewBox="0 0 12 12" className="vote-glyph" aria-hidden="true">
      <path d={path} />
    </svg>
  )
}
