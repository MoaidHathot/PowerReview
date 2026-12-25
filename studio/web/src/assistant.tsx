import { useEffect, useRef, useState } from 'react'
import {
  ArrowUp,
  ArrowLeft,
  Check,
  Sparkles,
  Link,
  ExternalLink,
  Square,
  LoaderCircle,
  Wand2,
  FileCode,
  FlaskConical,
  RotateCcw,
} from './icons'
import {
  api,
  report,
  pretty,
  nameOf,
  external,
  useLoad,
  type Chat,
  type Setup,
  type View,
  type Profile,
} from './api'
import { Face } from './people'
import { Empty, Loading, Modal } from './ui'
import { AuthorFace } from './annotations'
import { plain } from './changes'
import { Markdown } from './markdown'
import { EvidenceCode } from './snippets'
import { speakerOf } from './speakers'
import type { Write } from './discussions'

function Exhibit({ data }: { data: any }) {
  const values = data.rows.map((r: any) => parseFloat(r[1]))
  const max = Math.max(...values.filter(Number.isFinite).map(Math.abs), 1)
  return (
    <figure className="exhibit">
      <figcaption>{data.title}</figcaption>
      {data.kind === 'bar' && values.every(Number.isFinite) && (
        <div className="bars">
          {data.rows.map((row: any, i: number) => (
            <div key={i}>
              <span>{row[0]}</span>
              <div>
                <i style={{ width: (Math.abs(values[i]) / max) * 100 + '%' }} />
              </div>
              <b>{row[1]}</b>
            </div>
          ))}
        </div>
      )}
      <table>
        <thead>
          <tr>
            {data.columns.map((c: string, i: number) => (
              <th key={i}>{c}</th>
            ))}
          </tr>
        </thead>
        <tbody>
          {data.rows.map((r: any, i: number) => (
            <tr key={i}>
              {r.map((v: string, j: number) => (
                <td key={j}>{v}</td>
              ))}
            </tr>
          ))}
        </tbody>
      </table>
    </figure>
  )
}

function EvidenceEntry({ item, locator }: { item: any; locator?: string }) {
  const result = item.result,
    content = result.content
  let structured: any
  try {
    structured = JSON.parse(content)
  } catch {}
  const urls = Array.from(
    new Set<string>(
      [result.source, content, item.input?.url, item.input?.arguments?.source]
        .filter(Boolean)
        .flatMap((s) => String(s).match(/https?:\/\/[^\s"<>\\)\]]+/g) || []),
    ),
  )
  const excerpt = structured?.text || structured?.content || structured?.transcript || content
  const snippet = typeof excerpt === 'string' ? excerpt : JSON.stringify(excerpt, null, 2)
  const where = locator || item.input?.query || item.input?.heading || item.input?.arguments?.at
  const quote = String(where || '').match(/[“"]([^”"]+)[”"]/)?.[1] || String(where || '')
  const offset = quote ? snippet.toLowerCase().indexOf(quote.toLowerCase()) : -1
  function jump(url: string) {
    if (offset >= 0 && !url.includes('#') && url === structured?.url)
      return external(url + '#:~:text=' + encodeURIComponent(quote))
    const time = String(where || '').match(/\b(?:(\d+):)?(\d{1,2}):(\d{2})\b/)
    if (time && /^https?:\/\/(?:www\.)?(?:youtu\.be|youtube\.com)\//i.test(url)) {
      const u = new URL(url)
      u.searchParams.set('t', String(Number(time[1] || 0) * 3600 + Number(time[2]) * 60 + Number(time[3])))
      return external(u.href)
    }
    return external(url)
  }
  const rows = Array.isArray(structured) ? structured : structured?.rows
  const columns =
    Array.isArray(rows) && rows[0] && typeof rows[0] === 'object' ? Object.keys(rows[0]).slice(0, 8) : []
  return (
    <div className="proof-card">
      <div className="byline">
        <Link />
        <b>{result.source}</b>
        {result.private && <span className="badge">Private</span>}
      </div>
      <small>
        {item.tool} · {item.assignment} · {new Date(item.observed_at).toLocaleString()}
      </small>
      {where && <p className="locator">Look for: {String(where)}</p>}
      {urls
        .slice(0, 12)
        .filter((url) => !result.assets?.some((a: any) => a.url === url))
        .map((url) => (
          <button key={url} className="text-btn url" onClick={() => jump(url)}>
            <ExternalLink />
            {url}
          </button>
        ))}
      {result.assets?.map((asset: any, i: number) => (
        <figure key={i}>
          {asset.kind === 'image' && asset.data && /^image\/(png|jpeg|webp)$/.test(asset.mime_type) && (
            <img src={`data:${asset.mime_type};base64,${asset.data}`} alt={asset.title} />
          )}
          {asset.url && /^https?:/i.test(asset.url) && (
            <button className="text-btn url" title={asset.url} onClick={() => jump(asset.url)}>
              <ExternalLink />
              {asset.title}
            </button>
          )}
          <figcaption>{asset.locator || asset.url || asset.title}</figcaption>
        </figure>
      ))}
      {Array.isArray(structured?.measurements) &&
        structured.measurements.every((m: any) => m && typeof m.elapsed_ms === 'number') && (
          <Exhibit
            data={{
              title: String(structured.hypothesis || 'Measurements'),
              kind: 'bar',
              columns: ['Variant', 'Process ms', 'Exit code'],
              rows: structured.measurements.map((m: any) => [
                String(m.variant),
                m.elapsed_ms,
                String(m.exit_code),
              ]),
            }}
          />
        )}
      {columns.length > 0 && (
        <Exhibit
          data={{
            title: 'Observed data',
            columns,
            rows: rows.slice(0, 50).map((r: any) => columns.map((c) => String(r?.[c] ?? ''))),
          }}
        />
      )}
      <pre>
        {offset >= 0 ? (
          <>
            {snippet.slice(0, offset)}
            <mark
              ref={(el) => {
                if (el) el.parentElement!.scrollTop = el.offsetTop - el.parentElement!.offsetTop - 60
              }}
            >
              {snippet.slice(offset, offset + quote.length)}
            </mark>
            {snippet.slice(offset + quote.length)}
          </>
        ) : (
          snippet
        )}
      </pre>
    </div>
  )
}

export type Proof = { run: string; finding?: string; evidence?: string; locator?: string }
export function ProofDialog({ url, item, close }: { url: string; item: Proof; close: () => void }) {
  const { value, error } = useLoad<any>(
    () => api('evidence', { url, id: item.run, finding: item.finding, evidence: item.evidence }),
    [url, item],
  )
  return (
    <Modal title="Evidence trail" close={close} wide>
      {error ? (
        <div className="warning">{error}</div>
      ) : !value ? (
        <Loading />
      ) : (
        <>
          {value.issue && (
            <>
              <h3>{value.issue.concern.title}</h3>
              <Markdown source={value.issue.reason} />
              <p className="hint">
                {pretty(value.issue.state)} · {Math.round(value.issue.confidence * 100)}% model confidence ·{' '}
                {value.observations?.length} observation{value.observations?.length === 1 ? '' : 's'}
              </p>
            </>
          )}
          {value.parts?.map((p: any) => (
            <div key={p.id} className="proof-card">
              <b>
                <FileCode /> {p.location.resource}:{p.location.start}–{p.location.end}
              </b>
              {item.locator && <p className="locator">Look for: {item.locator}</p>}
              {value.issue?.concern?.citations
                ?.filter((c: any) => c.evidence === p.id)
                .map((c: any, j: number) => (
                  <p className="locator" key={j}>
                    {c.label} · {c.locator}
                  </p>
                ))}
              <EvidenceCode text={p.text} file={p.location.resource} />
            </div>
          ))}
          {value.issue?.concern?.exhibits?.map((v: any, i: number) => <Exhibit key={i} data={v} />)}
          {value.evidence?.map((e: any) => (
            <EvidenceEntry
              item={e}
              key={e.id}
              locator={
                item.locator || value.issue?.concern?.citations?.find((c: any) => c.evidence === e.id)?.locator
              }
            />
          ))}
          {!value.parts?.length && !value.evidence?.length && <small>No supporting material attached.</small>}
        </>
      )}
    </Modal>
  )
}

export function Assistant({
  url,
  setup,
  chat,
  close,
  write,
  proof,
  view,
  iteration,
}: {
  url: string
  setup: Setup
  chat: Chat
  close: () => void
  write: Write
  proof: (p: Proof) => void
  view: View
  iteration: string
}) {
  const [messages, setMessages] = useState<any[]>([]),
    [input, set] = useState(chat.prompt || ''),
    [busy, wait] = useState(false),
    [error, fail] = useState('')
  const [profile, profileSet] = useState(''),
    [agent, agentSet] = useState(chat.role || ''),
    [preview, change] = useState<string>()
  const scroller = useRef<HTMLDivElement>(null),
    box = useRef<HTMLTextAreaElement>(null)
  const c = chat.comment
  const discussion =
    c?.kind === 'thread'
      ? view.session.threads.items.find((t: any) => t.id === c.raw.id && !t.is_deleted)
      : undefined
  const exchange: any[] = discussion?.comments.filter((m: any) => !m.is_deleted) ?? []
  const [focusId, focus] = useState(chat.parent)
  const target = exchange.find((m) => m.id === focusId)
  const quoted = target ?? exchange.at(-1)
  const me = view.session.local_identity,
    org = view.capabilities?.remote ? view.session.provider.organization : undefined
  const speaker = quoted && speakerOf(quoted, me?.id)
  const missing = c?.kind === 'thread' && (!exchange.length || (!!focusId && !target))
  const threadScope = chat.destination || view.session.iteration.id
  const codeChanged = !!chat.commit && !chat.historical && chat.commit !== view.session.iteration.source_commit
  const original = discussion ? undefined : c
  const [trial, setTrial] = useState('auto')
  const base = profile || original?.profile || setup.default_profile
  const reviewSetup = useLoad(() => api<Profile>('review_setup', { url, profile: base }), [url, base, setup])
  const selected = reviewSetup.value ?? setup.profiles.find((p) => p.name === base)
  const roles = Array.from(new Set([...(selected?.agents || []), ...(original?.roles || [])])).filter(
    (r) => r !== 'default',
  )
  const actor = agent === 'origin' ? original?.roles?.[0] || 'ask' : agent || 'ask'
  const canTest = selected?.scratch_csharp && selected.experiment_roles.includes(actor)
  const topic = chat.topic
  const last = messages.at(-1)
  const unanswered: string = !busy && last?.speaker === 'You' ? last.text : ''
  const currentTurn = useRef(0)
  useEffect(() => {
    const token = currentTurn.current
    let live = true,
      timer: number | undefined
    async function restore() {
      const state = await api('chat_state', { url, topic })
      if (!live || currentTurn.current !== token) return
      setMessages(state.messages)
      wait(state.responding)
      if (state.responding) timer = window.setTimeout(() => restore().catch(report), 1400)
    }
    void restore().catch(report)
    box.current?.focus()
    return () => {
      live = false
      clearTimeout(timer)
    }
  }, [url, topic])
  useEffect(() => {
    const node = scroller.current
    if (!node) return
    let pinned = true
    const follow = () => {
      if (pinned) node.scrollTop = node.scrollHeight
    }
    const scroll = () => {
      pinned = node.scrollHeight - node.clientHeight - node.scrollTop < 5
    }
    // Markdown and evidence receipts finish rendering after a turn arrives.
    // Keep the latest answer visible until the reader scrolls back.
    follow()
    const observer = new ResizeObserver(follow)
    observer.observe(node)
    for (const child of node.children) observer.observe(child)
    node.addEventListener('scroll', scroll)
    return () => {
      observer.disconnect()
      node.removeEventListener('scroll', scroll)
    }
  }, [messages, busy])
  async function send(text = input) {
    const question = text.trim()
    if (!question || busy || missing || codeChanged) return
    currentTurn.current++
    fail('')
    // Asking again must not wipe something else that is being written.
    set((draft) => (draft.trim() === question ? '' : draft))
    wait(true)
    if (question !== unanswered) setMessages((m) => [...m, { speaker: 'You', text: question }])
    try {
      const result = await api('chat', {
        url,
        topic,
        question,
        profile: profile || undefined,
        agent: agent || undefined,
        selection: chat.anchor && {
          resource: chat.anchor.file,
          start: chat.anchor.start,
          end: chat.anchor.end,
          aspect: chat.anchor.side,
        },
        text: chat.anchor?.text,
        run: discussion ? undefined : c?.run,
        finding: discussion ? undefined : c?.finding,
        focus_comment: discussion ? (focusId ?? 0) : undefined,
        request_csharp: !!canTest && trial === 'test',
        disable_csharp: trial === 'off',
        from: chat.basis,
        to: chat.destination,
        source: chat.commit,
        iteration,
      })
      setMessages(result)
      if (trial === 'test') setTrial('auto')
    } catch (e: any) {
      fail(e.message)
      set((draft) => draft || question)
    } finally {
      wait(false)
    }
  }
  async function apply() {
    if (c?.kind === 'draft' && c.status === 'draft' && c.raw.body) {
      if (await write('edit', { id: c.id, body: preview })) change(undefined)
    } else if (c?.kind === 'thread') {
      if (await write('reply', { thread: c.raw.id, parent: focusId, body: preview })) change(undefined)
    } else if (
      await write('create', {
        ...chat.anchor,
        file: chat.anchor?.file || c?.file || '',
        start: chat.anchor?.start || c?.start,
        end: chat.anchor?.end || c?.end,
        side: chat.anchor?.side || c?.side || 'right',
        body: preview,
        commit: chat.commit,
        from: chat.basis,
      })
    )
      change(undefined)
  }
  return (
    <div className="assistant">
      <div className="section-heading">
        <button className="icon" title="Back to discussions" onClick={close}>
          <ArrowLeft />
        </button>
        <b>Private conversation</b>
        <span className="grow" />
        <Sparkles className="purple" />
      </div>
      <div className="chat-focus">
        {discussion ? (
          <>
            <div className="thread-context-title">
              <b>
                {target ? (target === exchange[0] ? 'Opening comment' : 'Reply in focus') : 'Whole discussion'}
              </b>
              <span className="grow" />
              <span className={'badge ' + (discussion.status === 'fixed' ? 'teal' : '')}>
                {pretty(discussion.status)}
              </span>
            </div>
            <small>
              {c?.file ? `${nameOf(c.file)} · ` : ''}Code v{threadScope} · {exchange.length}{' '}
              {exchange.length === 1 ? 'message' : 'messages'}
              {c?.stale ? ' · Earlier line' : ''}
            </small>
            {exchange.length > 1 && target !== exchange[0] && (
              <span className="thread-opening" title={exchange[0].body}>
                Concern · {plain(exchange[0].body)}
              </span>
            )}
            {speaker && (
              <div className="byline">
                <AuthorFace kind={speaker.kind} name={speaker.name} id={speaker.id} org={org} size={20} />
                <b>{speaker.name}</b>
                {!target && exchange.length > 1 && <small>Latest reply</small>}
              </div>
            )}
            <blockquote>{plain(quoted?.body ?? '')}</blockquote>
            <details className="thread-transcript">
              <summary>Review context & choose focus</summary>
              <p>
                Includes the opening concern, replies, status and selected code version. Long conversations
                prioritize the opening, focus and latest reply.
              </p>
              <button aria-pressed={!focusId} onClick={() => focus(undefined)}>
                Whole discussion
              </button>
              {exchange.map((m, i) => (
                <section key={m.id}>
                  <button aria-pressed={m.id === focusId} onClick={() => focus(m.id)}>
                    {i === 0 ? 'Opening comment' : `Reply ${i}`} · {m.author.name}
                  </button>
                  <Markdown source={m.body} file={c?.file} discussion />
                </section>
              ))}
            </details>
          </>
        ) : (
          <>
            <span>{chat.title}</span>
            {c?.run ? (
              <small>Using original snapshot · {c.profile || 'PowerReviewer'}</small>
            ) : (
              c?.ai && <small>Discussing an external draft with PowerReviewer</small>
            )}
            {chat.anchor?.file && (
              <small>
                {nameOf(chat.anchor.file)} · {chat.anchor.start}–{chat.anchor.end}
              </small>
            )}
            {(chat.anchor?.text || c?.body) && <blockquote>{chat.anchor?.text || c?.body}</blockquote>}
          </>
        )}
      </div>
      <div className="conversation" ref={scroller}>
        {missing || codeChanged ? (
          <div className="warning">
            {missing ? 'The selected message is no longer available.' : 'The displayed code changed.'} Reopen
            the discussion to ask with fresh context.
          </div>
        ) : discussion && !messages.length ? (
          <div className="question-ideas">
            <small>Start with a question</small>
            {[
              'Does the code address the concern?',
              'Check the latest reply against the diff.',
              'Suggest a concise follow-up reply.',
            ]
              .filter((_, i) => i !== 1 || exchange.length > 1)
              .map((idea, i) => (
                <button
                  key={idea}
                  onClick={() => {
                    set(
                      i === 0
                        ? 'Check the original concern against the replies and this version of the code. What is fixed, what remains, and what evidence supports that?'
                        : idea,
                    )
                    box.current?.focus()
                  }}
                >
                  {idea}
                </button>
              ))}
          </div>
        ) : (
          !messages.length && (
            <Empty icon={Sparkles} title="A second pair of eyes.">
              Ask about a decision, request another pass or have an agent try an experiment. The conversation
              stays here.
            </Empty>
          )
        )}
        {messages.map((m, i) => (
          <div key={m.id || i} className={'message ' + (m.speaker === 'You' ? 'me' : '')}>
            <div className="byline">
              {m.speaker === 'You' ? (
                <Face size={22} name={me?.display_name || 'You'} id={me?.id} org={org} />
              ) : (
                <Face size={22} kind="ai" name={m.speaker} />
              )}
              <b>{m.speaker}</b>
              <small>
                {m.at && new Date(m.at).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}
              </small>
            </div>
            <Markdown source={m.text} />
            {m.trials?.map((check: any) => (
              <button
                className="trial-receipt"
                key={check.evidence}
                onClick={() => proof({ run: m.run, evidence: check.evidence })}
              >
                <FlaskConical />
                {check.recipe === 'scratch:csharp' ? 'C# check' : check.recipe} ·{' '}
                {check.succeeded === true
                  ? 'Ran successfully'
                  : check.succeeded === false
                    ? 'Failed'
                    : 'Inspect output'}{' '}
                · Evidence
              </button>
            ))}
            {m.csharp_requested && !m.trials?.some((check: any) => check.recipe === 'scratch:csharp') && (
              <small className="red">No C# experiment was recorded for this answer.</small>
            )}
            {m.answer?.contributors?.length > 1 && <small>Consulted {m.answer.contributors.join(', ')}</small>}
            {m.answer?.exhibits?.map((ex: any, j: number) => <Exhibit key={j} data={ex} />)}
            <div className="cite-list">
              {m.answer?.citations?.map((ref: any, j: number) => (
                <button
                  key={j}
                  className="citation"
                  title={ref.label}
                  onClick={() => proof({ run: m.run, evidence: ref.evidence, locator: ref.locator })}
                >
                  <Link />
                  {ref.label}
                </button>
              ))}
            </div>
            {m.answer?.proposed_body && (
              <button className="outline" onClick={() => change(m.answer.proposed_body)}>
                <Wand2 />
                Preview wording
              </button>
            )}
          </div>
        ))}
        {busy && (
          <div className="loading">
            <LoaderCircle className="spin" />
            Investigating…
          </div>
        )}
        {unanswered && (
          <div className="warning unanswered">
            {error || 'No answer to this yet.'}
            <button className="outline" disabled={missing || codeChanged} onClick={() => send(unanswered)}>
              <RotateCcw />
              Try again
            </button>
          </div>
        )}
      </div>
      <div className="chat-compose">
        <div className="chat-controls">
          {setup.profiles.length > 1 && (
            <select
              aria-label="Conversation profile"
              value={base}
              onChange={(e) => {
                profileSet(e.target.value)
                agentSet('')
                setTrial('auto')
              }}
            >
              {setup.profiles.map((p) => (
                <option key={p.name}>{p.name}</option>
              ))}
            </select>
          )}
          <select aria-label="Responding agent" value={agent} onChange={(e) => agentSet(e.target.value)}>
            <option value="">PowerReviewer</option>
            {!!original?.roles?.length && <option value="origin">Original · {original.roles[0]}</option>}
            {roles.map((r) => (
              <option key={r}>{r}</option>
            ))}
          </select>
          {canTest && (
            <select
              aria-label="C# checks"
              disabled={busy}
              title="Run self-contained C# in a temporary folder as your Windows user"
              value={trial}
              onChange={(e) => setTrial(e.target.value)}
            >
              <option value="auto">C# · Auto</option>
              <option value="test">Test with C#</option>
              <option value="off">C# · Off</option>
            </select>
          )}
        </div>
        {canTest && trial !== 'off' && (
          <small>
            {trial === 'test'
              ? 'Request a C# experiment with this question.'
              : 'The agent can run C# locally when useful.'}
          </small>
        )}
        {!!selected?.rules.length && <small>Rules · {selected.rules.join(' → ')}</small>}
        <div className="prompt">
          <textarea
            ref={box}
            rows={3}
            placeholder="Ask anything about this review…"
            value={input}
            onChange={(e) => set(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing) {
                e.preventDefault()
                send()
              }
            }}
          />
          {busy ? (
            <button title="Stop" className="primary" onClick={() => api('stop', { url, topic }).catch(report)}>
              <Square />
            </button>
          ) : (
            <button
              title="Send"
              className="primary"
              disabled={!input.trim() || missing || codeChanged}
              onClick={() => send()}
            >
              <ArrowUp />
            </button>
          )}
        </div>
        <small>Enter to send · Shift + Enter for a new line</small>
      </div>
      {preview !== undefined ? (
        <Modal title="Review proposed wording" close={() => change(undefined)}>
          <textarea rows={9} value={preview} onChange={(e) => change(e.target.value)} />
          {c?.private && (
            <p className="warning">Based on private evidence. Keep this wording in your conversation.</p>
          )}
          <div className="footer">
            <button onClick={() => change(undefined)}>Cancel</button>
            <button
              className="primary"
              onClick={apply}
              disabled={
                !preview?.trim() ||
                (!!c?.stale && c.kind !== 'thread') ||
                missing ||
                !!c?.private ||
                chat.historical ||
                chat.commit !== view.session.iteration.source_commit
              }
            >
              <Check />
              {c?.kind === 'draft' && c.status === 'draft'
                ? 'Apply to draft'
                : c?.kind === 'thread'
                  ? 'Draft reply'
                  : view.document
                    ? 'Keep note'
                    : 'Save as draft'}
            </button>
          </div>
        </Modal>
      ) : null}
    </div>
  )
}
