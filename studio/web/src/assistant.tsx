import {useEffect,useRef,useState} from 'react'
import {ArrowUp, ArrowLeft, X, Check, AlertCircle, Sparkles, Link, FileText, ExternalLink, Square, LoaderCircle, Wand2, FileCode, MessageCircle, Image, Table, RefreshCw} from 'lucide-react'
import {api, report, pretty, nameOf, external, useLoad, type Chat, type Setup,type Comment,type View} from './api'
import {Avatar, Empty, Loading, Modal} from './ui'
import {Markdown} from './markdown'
import type {Write} from './discussions'

function Exhibit({data}:{data:any}){
  const values=data.rows.map((r:any)=>parseFloat(r[1]))
  const max=Math.max(...values.filter(Number.isFinite).map(Math.abs),1)
  return <figure className="exhibit"><figcaption>{data.title}</figcaption>
    {data.kind==='bar'&&values.every(Number.isFinite)&&<div className="bars">{data.rows.map((row:any,i:number)=><div key={i}><span>{row[0]}</span><div><i style={{width:(Math.abs(values[i])/max*100)+'%'}}/></div><b>{row[1]}</b></div>)}</div>}
    <table><thead><tr>{data.columns.map((c:string,i:number)=><th key={i}>{c}</th>)}</tr></thead><tbody>{data.rows.map((r:any,i:number)=><tr key={i}>{r.map((v:string,j:number)=><td key={j}>{v}</td>)}</tr>)}</tbody></table>
  </figure>
}

function EvidenceEntry({item,locator}:{item:any;locator?:string}){
  const result=item.result,content=result.content
  let structured:any
  try{structured=JSON.parse(content)}catch{}
  const urls=Array.from(new Set<string>([result.source,content,item.input?.url].filter(Boolean).flatMap(s=>String(s).match(/https?:\/\/[^\s"<>\\)\]]+/g)||[])))
  const snippet=structured?.content||content
  const where=locator||item.input?.query||item.input?.heading
  const rows=Array.isArray(structured)?structured:structured?.rows
  const columns=Array.isArray(rows)&&rows[0]&&typeof rows[0]==='object'?Object.keys(rows[0]).slice(0,8):[]
  return <div className="proof-card">
    <div className="byline"><Link/><b>{result.source}</b>{result.private&&<span className="badge">Private</span>}</div>
    <small>{item.tool} · {item.assignment} · {new Date(item.observed_at).toLocaleString()}</small>
    {where&&<p className="locator">Look for: {String(where)}</p>}
    {urls.slice(0,12).map(url=><button key={url} className="text-btn url" onClick={()=>external(where&&!url.includes('#')?url+'#:~:text='+encodeURIComponent(where):url)}><ExternalLink/>{url}</button>)}
    {result.assets?.map((asset:any,i:number)=><figure key={i}>{asset.kind==='image'&&asset.data&&/^image\/(png|jpeg|webp)$/.test(asset.mime_type)&&<img src={`data:${asset.mime_type};base64,${asset.data}`} alt={asset.title}/>}
      {asset.url&&<button onClick={()=>external(asset.url)}><ExternalLink/>{asset.title}</button>}<figcaption>{asset.locator||asset.title}</figcaption></figure>)}
    {structured?.measurements&&<Exhibit data={{title:structured.hypothesis,kind:'bar',columns:['Variant','Process ms','Exit code'],rows:structured.measurements.map((m:any)=>[m.variant,m.elapsed_ms,m.exit_code])}}/>}
    {columns.length>0&&<Exhibit data={{title:'Observed data',columns,rows:rows.slice(0,50).map((r:any)=>columns.map(c=>String(r[c])))}}/>}
    <pre>{typeof snippet==='string'?snippet:JSON.stringify(snippet,null,2)}</pre>
  </div>
}

export type Proof={run:string;finding?:string;evidence?:string;locator?:string}
export function ProofDialog({url,item,close}:{url:string;item:Proof;close:()=>void}){
  const {value,error}=useLoad<any>(()=>api('evidence',{url,id:item.run,finding:item.finding,evidence:item.evidence}),[url,item])
  return <Modal title="Evidence trail" close={close} wide>
    {error?<div className="warning">{error}</div>:!value?<Loading/>:<>
      {value.issue&&<><h3>{value.issue.concern.title}</h3><Markdown source={value.issue.reason}/><p className="hint">{pretty(value.issue.state)} · {Math.round(value.issue.confidence*100)}% model confidence · {value.observations?.length} observations</p></>}
      {value.parts?.map((p:any)=><div key={p.id} className="proof-card"><b><FileCode/> {p.location.resource}:{p.location.start}</b><pre>{p.text}</pre></div>)}
      {value.evidence?.map((e:any)=><EvidenceEntry item={e} key={e.id} locator={item.locator}/>)}
      {!value.parts?.length&&!value.evidence?.length&&<small>No supporting material attached.</small>}
    </>}
  </Modal>
}

export function Assistant({url,setup,chat,close,write,proof,view,iteration}:{url:string;setup:Setup;chat:Chat;close:()=>void;write:Write;proof:(p:Proof)=>void;view:View;iteration:string}){
  const [messages,setMessages]=useState<any[]>([]),[input,set]=useState(chat.prompt||''),[busy,wait]=useState(false),[error,fail]=useState('')
  const [profile,profileSet]=useState(''),[agent,agentSet]=useState(chat.role||''),[preview,change]=useState('')
  const scroller=useRef<HTMLDivElement>(null),box=useRef<HTMLTextAreaElement>(null)
  const c=chat.comment
  const roles=setup.profiles.find(p=>p.name===(profile||setup.default_profile))?.agents||[]
  const topic=chat.topic
  useEffect(()=>{api('conversation',{url,topic}).then(setMessages).catch(report);box.current?.focus()},[url,topic])
  useEffect(()=>{scroller.current?.scrollTo({top:scroller.current.scrollHeight})},[messages,busy])
  async function send(){
    if(!input.trim()||busy)return
    const question=input.trim();fail('');set('');wait(true)
    setMessages(m=>[...m,{speaker:'You',text:question}])
    try{
      const result=await api('chat',{url,topic,question,profile:profile||undefined,agent:agent||undefined,
        selection:chat.anchor&&{resource:chat.anchor.file,start:chat.anchor.start,end:chat.anchor.end,aspect:chat.anchor.side},
        text:chat.anchor?.text,run:c?.run,finding:c?.finding,iteration})
      setMessages(result)
    }catch(e:any){fail(e.message)}finally{wait(false)}
  }
  async function apply(){
    if(c?.kind==='draft'&&c.status==='draft'&&c.raw.body){if(await write('edit',{id:c.id,body:preview}))change('')}
    else if(c?.kind==='thread'){if(await write('reply',{thread:c.raw.id,body:preview}))change('')}
    else if(await write('create',{...chat.anchor,file:chat.anchor?.file||c?.file||'',start:chat.anchor?.start||c?.start,
      end:chat.anchor?.end||c?.end,side:chat.anchor?.side||c?.side||'right',body:preview,commit:view.session.iteration.source_commit}))change('')
  }
  return <div className="assistant">
    <div className="section-heading"><button className="icon" title="Back to discussions" onClick={close}><ArrowLeft/></button><b>Private conversation</b><span className="grow"/><Sparkles className="purple"/></div>
    <div className="chat-focus"><span>{chat.title}</span>{chat.anchor?.file&&<small>{nameOf(chat.anchor.file)} · {chat.anchor.start}–{chat.anchor.end}</small>}{(chat.anchor?.text||c?.body)&&<blockquote>{chat.anchor?.text||c?.body}</blockquote>}</div>
    <div className="conversation" ref={scroller}>
      {!messages.length&&<Empty icon={Sparkles} title="A second pair of eyes.">Ask about a decision, request another pass or have an agent try an experiment. The conversation stays here.</Empty>}
      {messages.map((m,i)=><div key={m.id||i} className={'message '+(m.speaker==='You'?'me':'')}>
        <div className="byline"><Avatar size={22} ai={m.speaker!=='You'} name={m.speaker}/><b>{m.speaker}</b><small>{m.at&&new Date(m.at).toLocaleTimeString([], {hour:'2-digit',minute:'2-digit'})}</small></div>
        <Markdown source={m.text}/>
        {m.answer?.contributors?.length>1&&<small>Consulted {m.answer.contributors.join(', ')}</small>}
        {m.answer?.exhibits?.map((ex:any,j:number)=><Exhibit key={j} data={ex}/>)}
        <div className="cite-list">{m.answer?.citations?.map((ref:any,j:number)=><button key={j} className="citation" title={ref.label} onClick={()=>proof({run:m.run,evidence:ref.evidence,locator:ref.locator})}><Link/>{ref.label}</button>)}</div>
        {m.answer?.proposed_body&&<button className="outline" onClick={()=>change(m.answer.proposed_body)}><Wand2/>Preview wording</button>}
      </div>)}
      {busy&&<div className="loading"><LoaderCircle className="spin"/>Investigating…</div>}
      {error&&<div className="warning">{error}</div>}
    </div>
    <div className="chat-compose">
      <div className="chat-controls"><select aria-label="Conversation profile" value={profile} onChange={e=>{profileSet(e.target.value);agentSet('')}}><option value="">Auto profile</option>{setup.profiles.map(p=><option key={p.name}>{p.name}</option>)}</select>
      <select aria-label="Responding agent" value={agent} onChange={e=>agentSet(e.target.value)}><option value="">PowerReviewer</option>{roles.map(r=><option key={r}>{r}</option>)}</select></div>
      <div className="prompt"><textarea ref={box} rows={3} placeholder="Ask anything about this review…" value={input} onChange={e=>set(e.target.value)} onKeyDown={e=>{if(e.key==='Enter'&&!e.shiftKey&&!e.nativeEvent.isComposing){e.preventDefault();send()}}}/>
        {busy?<button title="Stop" className="primary" onClick={()=>api('stop',{url,topic}).catch(report)}><Square/></button>:<button title="Send" className="primary" disabled={!input.trim()} onClick={send}><ArrowUp/></button>}
      </div><small>Enter to send · Shift + Enter for a new line</small>
    </div>
    {preview&&<Modal title="Review proposed wording" close={()=>change('')}><textarea rows={9} value={preview} onChange={e=>change(e.target.value)}/>
      <div className="footer"><button onClick={()=>change('')}>Cancel</button><button className="primary" onClick={apply} disabled={!preview.trim()||!!c?.stale}><Check/>{c?.kind==='draft'&&c.status==='draft'?'Apply to draft':c?.kind==='thread'?'Draft reply':'Save as draft'}</button></div></Modal>}
  </div>
}
