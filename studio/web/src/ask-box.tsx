import { useRef, useState, type Dispatch, type ReactNode, type SetStateAction } from 'react'
import { AgentFace, leadOf, thinking, ways, whoIs, type Agent, type Thinking } from './agents'
import { api, notify, report, type Profile, type Setup } from './api'
import {
  ArrowUp,
  Check,
  ChevronDown,
  FileCode2,
  FileText,
  GitPullRequest,
  Image as Picture,
  Paperclip,
  Plus,
  TextQuote,
  X,
} from './icons'
import { Panel } from './menu'
import { ModelPicker } from './model-picker'
import type { Sees } from './questions'
import { WritingBox } from './writing'

/** A picture or a text that goes along with a question. */
export type Attached = { id: string; name: string; mime: string; size: number }
export type Who = {
  /** A role, `auto`, or the agent that raised a finding. */
  agent: string
  /** Without the others. */
  alone: boolean
  trial: 'auto' | 'test' | 'off'
  model: string
  effort: string
  profile: string
}
/** Something an agent wants to know. */
export type Inquiry = { question: string; why?: string | null; options?: string[] | null }

const base64 = (blob: Blob) =>
  new Promise<string>((resolve, reject) => {
    const reader = new FileReader()
    reader.onload = () => resolve(String(reader.result).split(',')[1] ?? '')
    reader.onerror = () => reject(reader.error)
    reader.readAsDataURL(blob)
  })
/** Models look at pictures in tiles. More than this costs time and shows them nothing new. */
async function fitting(file: Blob) {
  if (!/^image\/(png|jpeg|webp)$/.test(file.type)) return file
  const image = await createImageBitmap(file).catch(() => undefined)
  const most = 2200,
    longest = image ? Math.max(image.width, image.height) : 0
  if (!image || longest <= most) return file
  const canvas = document.createElement('canvas')
  canvas.width = Math.round((image.width * most) / longest)
  canvas.height = Math.round((image.height * most) / longest)
  canvas.getContext('2d')!.drawImage(image, 0, 0, canvas.width, canvas.height)
  return new Promise<Blob>((resolve) => canvas.toBlob((small) => resolve(small ?? file), file.type, 0.92))
}
export async function attachFiles(files: File[]) {
  const done: Attached[] = []
  for (const file of files)
    try {
      const name = file.name === 'image.png' ? 'Pasted picture' : file.name
      done.push(await api<Attached>('attach', { name, data: await base64(await fitting(file)) }))
    } catch (e) {
      report(e)
    }
  return done
}
export const attachText = (name: string, text: string) =>
  base64(new Blob([text])).then((data) => api<Attached>('attach', { name, data }))

export function Thumb({ item, size = 40 }: { item: Attached; size?: number }) {
  const [src, set] = useState(() => pictures.get(item.id))
  const asked = useRef(false)
  if (!item.mime.startsWith('image/')) return <FileText />
  if (!src && !asked.current) {
    asked.current = true
    void api<{ mime: string; data: string }>('attachment', { id: item.id })
      .then(({ mime, data }) => {
        pictures.set(item.id, `data:${mime};base64,${data}`)
        set(pictures.get(item.id))
      })
      .catch(() => {})
  }
  return src ? <img src={src} alt="" style={{ height: size }} /> : <Picture />
}
export const pictures = new Map<string, string>()

function Chip({
  icon: Icon,
  children,
  title,
  remove,
}: {
  icon?: any
  children: ReactNode
  title?: string
  remove?: () => void
}) {
  return (
    <span className="sight" title={title}>
      {Icon && <Icon />}
      <span className="crop">{children}</span>
      {remove && (
        <button title="Take it out of sight" onClick={remove}>
          <X />
        </button>
      )}
    </span>
  )
}

/** Whoever answers, whether others may help, and with which model. One place for all of it. */
function WhoAnswers({
  anchor,
  close,
  who,
  change,
  mode,
  review,
  agents,
  original,
  checks,
  setup,
  profile,
  url,
}: {
  anchor: React.RefObject<HTMLElement | null>
  close: () => void
  who: Who
  change: (who: Partial<Who>) => void
  mode: Thinking
  review: boolean
  agents: Agent[]
  /** The specialist that raised the finding this is about. */
  original?: string
  checks: string[]
  setup: Setup
  profile?: Profile
  url?: string
}) {
  const lead = whoIs(agents, '', leadOf(mode, review)),
    usual = setup.settings.conversations,
    effort = who.effort || (!who.model && (usual.effort || (!usual.model && profile?.effort)))
  const row = (agent: string, face: Agent, name: string, good: string) => (
    <button
      key={agent}
      role="menuitemradio"
      aria-checked={who.agent === agent}
      onClick={() => {
        change({
          agent,
          // Whoever is asked by name is asked alone, until the box below says otherwise.
          alone: agent === 'auto' ? !usual.team : who.agent === 'auto' || who.alone,
        })
        close()
      }}
    >
      <AgentFace role={face.role} name={face.name} size={28} />
      <span>
        <b>{name}</b>
        <small>{good}</small>
      </span>
      {who.agent === agent && <Check />}
    </button>
  )
  return (
    <Panel anchor={anchor} close={close} label="Who should answer" className="who-panel">
      <div role="menu" aria-label="Agents" className="who-list">
        {row('auto', lead, 'Auto', `${lead.name} leads, and asks others when it helps`)}
        {original &&
          row(
            'origin',
            whoIs(agents, original),
            `Original · ${whoIs(agents, original).name}`,
            'Raised this point',
          )}
        {agents.filter((a) => review || a.role !== 'ask').map((a) => row(a.role, a, a.name, a.good))}
      </div>
      <div className="who-more">
        <label className="check">
          <input type="checkbox" checked={!who.alone} onChange={(e) => change({ alone: !e.target.checked })} />
          May ask other agents
        </label>
        {!!checks.length && (
          <label
            title={`A small ${checks.join(', ')} program to test a claim. Windows keeps it from changing anything outside its own folder.`}
          >
            <span>Checks</span>
            <select
              aria-label="Checks"
              value={who.trial}
              onChange={(e) => change({ trial: e.target.value as Who['trial'] })}
            >
              <option value="auto">When they help</option>
              <option value="test">Run one for the next answer</option>
              <option value="off">None</option>
            </select>
          </label>
        )}
        {setup.profiles.length > 1 && (
          <label>
            <span>Profile</span>
            <select
              aria-label="Conversation profile"
              value={who.profile}
              onChange={(e) => change({ profile: e.target.value, agent: 'auto' })}
            >
              {setup.profiles.map((p) => (
                <option key={p.name}>{p.name}</option>
              ))}
            </select>
          </label>
        )}
        {profile && (
          <details className="who-model">
            <summary>
              Model · <b>{who.model || usual.model || profile.model}</b>
              {effort && ` · ${effort}`}
            </summary>
            <ModelPicker
              url={url}
              profile={profile}
              model={who.model}
              effort={who.effort}
              change={(model, effort) => change({ model, effort })}
            />
          </details>
        )}
      </div>
    </Panel>
  )
}

/** Where the user speaks. Everything that decides how the question is understood sits around it. */
export function AskBox({
  text,
  type,
  send,
  blocked,
  placeholder,
  mode,
  think,
  who,
  whom,
  agents,
  original,
  checks,
  setup,
  profile,
  url,
  sees,
  look,
  review,
  place,
  file,
  near,
  attached,
  attach,
  earlier,
  asks,
  answer,
}: {
  text: string
  type: (text: string) => void
  send: () => void
  blocked: boolean
  placeholder?: string
  mode: Thinking
  think: (mode: Thinking) => void
  who: Who
  whom: (who: Partial<Who>) => void
  agents: Agent[]
  original?: string
  checks: string[]
  setup: Setup
  profile?: Profile
  /** Nothing for a conversation that belongs to no review. */
  url?: string
  sees: Sees
  look: (sees: Partial<Sees>) => void
  /** What the review is called on its chip. Without one there is none to show. */
  review?: string
  place?: string
  file?: string
  /** The code this is about. Its names are the likeliest to be typed. */
  near?: string
  attached: Attached[]
  attach: Dispatch<SetStateAction<Attached[]>>
  /** Attached to earlier questions, and still in sight. */
  earlier: number
  /** An agent waits for an answer to this. */
  asks?: Inquiry
  answer: (text: string) => void
}) {
  const owner = useRef<HTMLButtonElement>(null),
    picker = useRef<HTMLInputElement>(null)
  const [choosing, choose] = useState(false),
    [dragging, drag] = useState(false),
    [reading, read] = useState(0)
  const lead = whoIs(
    agents,
    '',
    who.agent === 'auto' ? leadOf(mode, sees.review) : who.agent === 'origin' ? original : who.agent,
  )
  async function add(files: File[]) {
    if (!files.length) return
    if (attached.length + files.length > 8) notify('Up to 8 files go with one question.', true)
    read((n) => n + files.length)
    const done = await attachFiles(files.slice(0, 8 - attached.length))
    read((n) => n - files.length)
    // Reading takes a moment, and others can have been added or removed since.
    attach((old) => [...old, ...done.filter((d) => !old.some((a) => a.id === d.id))].slice(0, 8))
  }
  const Way = thinking[mode].icon
  return (
    <div
      className="ask-box"
      data-mode={mode}
      data-asked={!!asks || undefined}
      data-dragging={dragging || undefined}
      onDragOver={(e) => {
        if (!e.dataTransfer.types.includes('Files')) return
        e.preventDefault()
        drag(true)
      }}
      onDragLeave={(e) => {
        if (!e.currentTarget.contains(e.relatedTarget as Node)) drag(false)
      }}
      onDrop={(e) => {
        e.preventDefault()
        drag(false)
        void add(Array.from(e.dataTransfer.files))
      }}
      onPaste={(e) => {
        const files = Array.from(e.clipboardData.files)
        if (!files.length) return
        e.preventDefault()
        void add(files)
      }}
    >
      <div className="sights" role="group" aria-label="What the agents see">
        {review &&
          (sees.review ? (
            <Chip
              icon={GitPullRequest}
              title="The agents see this review, its discussions and the whole repository"
              remove={() => look({ review: false })}
            >
              {review}
            </Chip>
          ) : (
            <button
              className="sight ghost"
              title="Let the agents see this review and its repository"
              onClick={() => look({ review: true })}
            >
              <Plus />
              {review}
            </button>
          ))}
        {place &&
          (sees.place ? (
            <Chip
              icon={TextQuote}
              title="What this conversation is about"
              remove={() => look({ place: false })}
            >
              {place}
            </Chip>
          ) : (
            <button
              className="sight ghost"
              title="Show it to the agents again"
              onClick={() => look({ place: true })}
            >
              <Plus />
              {place}
            </button>
          ))}
        {file &&
          !sees.review &&
          (sees.file ? (
            <Chip icon={FileCode2} title="The agents see all of this file" remove={() => look({ file: false })}>
              {file}
            </Chip>
          ) : (
            <button
              className="sight ghost"
              title="Let the agents see all of this file"
              onClick={() => look({ file: true })}
            >
              <Plus />
              {file}
            </button>
          ))}
        {earlier > 0 && (
          <Chip icon={Paperclip} title="Attached earlier in this conversation. The agents still see it">
            {earlier} from before
          </Chip>
        )}
        {attached.map((a) => (
          <span className="sight file" key={a.id} title={a.name}>
            <Thumb item={a} size={20} />
            <span className="crop">{a.name}</span>
            <button
              title={`Remove ${a.name}`}
              onClick={() => attach((old) => old.filter((x) => x.id !== a.id))}
            >
              <X />
            </button>
          </span>
        ))}
        {reading > 0 && <span className="sight">Reading…</span>}
        <button
          className="sight ghost"
          title="Attach pictures or text files. You can also paste them or drop them here"
          aria-label="Attach"
          onClick={() => picker.current!.click()}
        >
          <Paperclip />
          {!review && !place && !attached.length && 'Attach'}
        </button>
        <input
          ref={picker}
          type="file"
          multiple
          hidden
          onChange={(e) => {
            void add(Array.from(e.target.files ?? []))
            e.target.value = ''
          }}
        />
      </div>
      <div className="prompt">
        <WritingBox
          label="Your question"
          rows={2}
          people={{
            list: agents.filter((a) => sees.review || a.role !== 'ask'),
            pick: (agent) => whom({ agent, alone: true }),
          }}
          placeholder={placeholder ?? thinking[mode].placeholder}
          file={file}
          near={near}
          value={text}
          change={type}
          keys={(e) => {
            if (e.altKey && asks?.options && /^[1-6]$/.test(e.key) && asks.options[+e.key - 1]) {
              e.preventDefault()
              answer(asks.options[+e.key - 1])
            } else if (e.key === 'Enter' && !e.shiftKey) {
              e.preventDefault()
              if (!blocked) send()
            }
          }}
        />
      </div>
      <div className="ask-controls">
        <div className="segmented ways-switch" role="radiogroup" aria-label="How to think about it">
          {ways.map((w) => {
            const { label, hint, icon: Icon } = thinking[w]
            return (
              <button
                key={w}
                role="radio"
                aria-checked={mode === w}
                className={mode === w ? 'on' : ''}
                title={`${label} · ${hint}`}
                aria-label={label}
                onClick={() => think(w)}
              >
                {mode === w ? <Way /> : <Icon />}
                <span>{label}</span>
              </button>
            )
          })}
        </div>
        <button
          ref={owner}
          className="whom"
          aria-label="Who should answer"
          aria-expanded={choosing}
          title={
            who.agent === 'auto'
              ? `${lead.name} leads${who.alone ? '' : ', and asks others when it helps'}`
              : who.agent === 'origin'
                ? `${lead.name} raised this point and answers for it`
                : `${lead.name} answers${who.alone ? '' : ', and may ask others'}`
          }
          onClick={() => choose(!choosing)}
        >
          <AgentFace role={lead.role} name={lead.name} size={20} />
          <span className="crop">
            {who.agent === 'auto' ? 'Auto' : who.agent === 'origin' ? 'Original' : lead.name}
          </span>
          <ChevronDown />
        </button>
        {choosing && (
          <WhoAnswers
            anchor={owner}
            close={() => choose(false)}
            who={who}
            change={whom}
            mode={mode}
            review={sees.review}
            agents={agents}
            original={original}
            checks={checks}
            setup={setup}
            profile={profile}
            url={url}
          />
        )}
        <span className="grow" />
        <button
          title="Send · Enter"
          aria-label="Send"
          className="primary send"
          disabled={blocked || !text.trim()}
          onClick={send}
        >
          <ArrowUp />
        </button>
      </div>
    </div>
  )
}
