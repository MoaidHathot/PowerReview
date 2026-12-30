import { createContext, useContext, useEffect, useState } from 'react'
import { ago, api, external, notify, useLoad } from './api'
import { ExternalLink, FileText, Film, Image as Picture, X } from './icons'
import { Modal } from './ui'

/** A picture or a file in a comment: `attachment:` while it waits here with its draft, an address once it is on Azure. */
export type ShownFile = { source: string; name: string }
export const Files = createContext<{
  url?: string
  /** Comments of this review go to Azure DevOps, so they can take files along. */
  send?: boolean
  look?: (file: ShownFile) => void
}>({})

const waiting = /(!?)\[([^\]\n]*)\]\(attachment:([0-9a-f]{16})\/([\w.-]+)\)/g
/** The files that wait in a text, each once per place. */
export const filesIn = (text: string) =>
  Array.from(text.matchAll(waiting), (m) => ({
    match: m[0],
    picture: !!m[1],
    name: m[2] || m[4],
    source: `attachment:${m[3]}/${m[4]}`,
  }))
// Sanitizers only let web addresses through, and nothing is ever loaded from this one.
const stand = 'https://attachment.invalid/'
export const addressable = (text: string) => text.replaceAll('](attachment:', `](${stand}`)
/** The file behind an address in a rendered comment, if Studio has to fetch it itself. */
export function fileAt(address: string): string | undefined {
  if (address.startsWith(stand)) return 'attachment:' + address.slice(stand.length)
  if (
    /^https?:\/\/[^/]+\/.*\/_apis\/git\/repositories\/[^/]+\/pullRequests\/\d+\/attachments\/[^/?#]+/i.test(
      address,
    )
  )
    return address
}
export const isVideo = (name: string) => /\.(mp4|mov|webm)$/i.test(name)
export const nameAt = (source: string) => {
  const last = source.split(/[?#]/)[0].split('/').at(-1)!
  try {
    return decodeURIComponent(last)
  } catch {
    return last
  }
}

type Loaded = { src: string; mime: string }
const loaded = new Map<string, Promise<Loaded>>()
export function loadFile(url: string, source: string): Promise<Loaded> {
  const key = `${url}|${source}`,
    known = loaded.get(key)
  if (known) return known
  const local = /^attachment:([0-9a-f]{16})\/(.+)$/.exec(source)
  const next = (
    local
      ? api<{ mime: string; data: string }>('staged', { id: local[1], name: local[2] })
      : api<{ mime: string; data: string }>('pr_file', { url, source })
  ).then(({ mime, data }) => {
    const bytes = Uint8Array.from(atob(data), (c) => c.charCodeAt(0))
    return { mime, src: URL.createObjectURL(new Blob([bytes], { type: mime })) }
  })
  loaded.set(key, next)
  next.catch(() => loaded.delete(key))
  if (loaded.size > 60) {
    const [oldest, file] = loaded.entries().next().value!
    loaded.delete(oldest)
    void file.then(({ src }) => URL.revokeObjectURL(src)).catch(() => {})
  }
  return next
}

const base64 = (blob: Blob) =>
  new Promise<string>((resolve, reject) => {
    const reader = new FileReader()
    reader.onload = () => resolve(String(reader.result).split(',')[1] ?? '')
    reader.onerror = () => reject(reader.error)
    reader.readAsDataURL(blob)
  })
/** Keep files for a comment. Returns what to write for each. Nothing is sent before the comment is. */
export async function stage(files: File[]) {
  const texts: string[] = []
  for (const file of files)
    try {
      if (file.size > 25_000_000) throw new Error(`${file.name} is larger than 25 MB.`)
      const name = file.name === 'image.png' ? 'screenshot.png' : file.name
      texts.push((await api<{ text: string }>('stage', { name, data: await base64(file) })).text)
    } catch (e: any) {
      notify(e.message ?? String(e), true)
    }
  return texts
}
/** Files on the clipboard, unless they only picture the text that is there as well, as with cells from Excel. */
export const pastedFiles = (data: DataTransfer) =>
  data.types.includes('text/plain') ? [] : Array.from(data.files)

/** What goes out with a text, below the box it is written in. */
export function FileStrip({ text, remove }: { text: string; remove: (match: string) => void }) {
  const { url = '', look } = useContext(Files),
    files = filesIn(text)
  if (!files.length) return null
  return (
    <ul className="file-strip" aria-label="Files in this comment">
      {files.map(({ match, name, source, picture }, i) => (
        <li key={source + i}>
          <button className="file-look" title={`Look at ${name}`} onClick={() => look?.({ source, name })}>
            {picture ? <Thumb url={url} source={source} /> : isVideo(name) ? <Film /> : <FileText />}
            <span className="crop">{name}</span>
          </button>
          <button className="icon" title={`Remove ${name}`} onClick={() => remove(match)}>
            <X />
          </button>
        </li>
      ))}
    </ul>
  )
}
function Thumb({ url, source }: { url: string; source: string }) {
  const { value } = useLoad(() => loadFile(url, source), [url, source])
  return value ? <img src={value.src} alt="" /> : <Picture />
}

/** One picture or recording as large as the window allows. A click shows a picture in its own size. */
export function FileViewer({ file, url, close }: { file: ShownFile; url: string; close: () => void }) {
  const { value, error } = useLoad(() => loadFile(url, file.source), [url, file.source])
  const [full, zoom] = useState(false),
    [broken, setBroken] = useState(false)
  useEffect(() => zoom(false), [file])
  const online = /^https?:/.test(file.source)
  return (
    <Modal title={file.name} close={close} wide>
      <div className="file-viewer" data-full={full || undefined}>
        {error || broken ? (
          <p className="warning">
            {broken ? 'This recording can’t be played here.' : `This file can’t be shown. ${error}`}
          </p>
        ) : !value ? (
          <p className="loading">Loading…</p>
        ) : value.mime.startsWith('image/') ? (
          <img
            src={value.src}
            alt={file.name}
            title={full ? 'Fit it into the window' : 'Show it in its own size'}
            onClick={() => zoom(!full)}
          />
        ) : value.mime.startsWith('video/') ? (
          <video src={value.src} controls autoPlay onError={() => setBroken(true)} />
        ) : (
          <p>{online ? 'Open it in your browser to read it.' : 'It goes to Azure DevOps with the comment.'}</p>
        )}
      </div>
      {online && (
        <div className="footer">
          <button className="outline" onClick={() => external(file.source)}>
            Open in the browser <ExternalLink />
          </button>
        </div>
      )}
    </Modal>
  )
}

type Attached = { name: string; url: string; created_at: string; author: string }
/** Everything attached to the pull request, in comments or on its own. */
export function AttachedFiles({ url }: { url: string }) {
  const { look } = useContext(Files)
  const { value, error } = useLoad(() => api<Attached[]>('pr_files', { url }), [url])
  if (error) return <small className="attached-none">The attached files can’t be listed right now.</small>
  if (!value?.length) return null
  return (
    <section>
      <h4>Attached files · {value.length}</h4>
      {value.map((f) => (
        <button
          className="line-item attached-file"
          key={f.url}
          onClick={() =>
            /\.(png|jpe?g|gif)$/i.test(f.name) || isVideo(f.name)
              ? look?.({ source: f.url, name: f.name })
              : external(f.url)
          }
        >
          {isVideo(f.name) ? <Film /> : /\.(png|jpe?g|gif|ico)$/i.test(f.name) ? <Picture /> : <FileText />}
          <span className="grow crop">
            {f.name}
            <small>{[f.author, f.created_at && ago(f.created_at)].filter(Boolean).join(' · ')}</small>
          </span>
        </button>
      ))}
    </section>
  )
}
