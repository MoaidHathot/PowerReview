import {useState, type CSSProperties} from 'react'
import {ArchiveX, ArrowDown, ArrowUp, Check, Circle, CircleCheck, ExternalLink, GripHorizontal, History, Link, MapPin, MessageCircle, MoreHorizontal, Pencil, Reply, RotateCcw, Sparkles, ThumbsUp, X} from 'lucide-react'
import {ago, nameOf, pretty, type Anchor,type Comment, type Chat, type View} from './api'
import {Avatar} from './ui'
import {Markdown} from './markdown'

export function commentsFor(view:View):Comment[]{
  const s=view.session,me=s.local_identity?.id,unread=s.threads.unread||{}
  const own=new Set<number>(Object.values<any>(s.draft_operations).map(o=>o.published_thread_id).filter(Boolean))
  const replies=(...keys:string[])=>new Set(keys.flatMap(k=>(unread[k]||[]).map((d:any)=>d.thread_id)))
  const toMe=replies('reply_to_ai','reply_to_human'), any=replies('reply_to_ai','reply_to_human','reply_in_others_thread','new_thread_others')
  const threads:Comment[]=s.threads.items.filter((t:any)=>!t.is_deleted).map((t:any)=>{
    const first=t.comments.find((c:any)=>!c.is_deleted)
    const left=t.line_start==null&&t.left_line_start!=null
    return {id:`thread:${t.id}`,kind:'thread',raw:t,author:first?.author.name||'Deleted',file:t.file_path,
      start:left?t.left_line_start:t.line_start,end:left?t.left_line_end:t.line_end,col_start:left?t.left_col_start:t.col_start,
      col_end:left?t.left_col_end:t.col_end,side:left?'left':'right',body:first?.body||'',when:t.updated_at||first?.created_at,
      status:t.status,unread:any.has(t.id),toMe:toMe.has(t.id),mine:!!me&&first?.author.id===me||own.has(t.id)}
  })
  return [...Object.entries<any>(s.draft_operations).filter(([,d])=>d.status!=='submitted').map(([id,d]):Comment=>({
    id,raw:d,kind:'draft',author:d.author_name||(d.author==='ai'?'AI reviewer':'You'),ai:d.author==='ai',file:d.file_path,
    start:d.line_start,end:d.line_end,col_start:d.col_start,col_end:d.col_end,side:d.side||'right',body:d.body||d.note||'',
    when:d.updated_at,status:d.status,mine:true,stale:d.outdated,
    title:d.operation_type==='thread_status_change'?`Set thread #${d.thread_id} to ${pretty(d.to_thread_status)}`:
      d.operation_type==='comment_reaction'?`${pretty(d.reaction)} comment in thread #${d.thread_id}`:d.thread_id?`Reply to #${d.thread_id}`:undefined
  })),...threads]
}
export type Write=(action:string,args:Record<string,unknown>)=>Promise<boolean>
export function Composer({anchor,write,close,value='',id,thread,commit,base,local=false}:{anchor?:Partial<Anchor>;write:Write;close:()=>void;value?:string;id?:string;thread?:number;commit?:string;base?:number;local?:boolean}){
  const [body,set]=useState(value), [busy,setBusy]=useState(false),[preview,see]=useState(false)
  async function save(){
    if(!body.trim()||busy)return
    setBusy(true);const ok=await write(id?'edit':thread?'reply':'create',{...anchor,body,id,thread,commit,from:base});setBusy(false);if(ok)close()
  }
  return <div className="composer" onClick={e=>e.stopPropagation()}>
    <div className="mini-header">{id?'Edit draft':thread?`Reply · #${thread}`:anchor?.start?`Lines ${anchor.start}–${anchor.end}`:local?'Private note':'New draft'}<span className="grow"/>
      <button className="text-btn" onClick={()=>see(!preview)}>{preview?'Write':'Preview'}</button></div>
    {preview?<Markdown source={body}/>:<textarea autoFocus rows={4} placeholder="Leave a note…   Markdown supported" value={body} onChange={e=>set(e.target.value)} onKeyDown={e=>{if(e.key==='Enter'&&(e.ctrlKey||e.metaKey))save();if(e.key==='Escape')close()}}/>}
    <div className="footer"><button onClick={close}>Cancel</button><button className="primary" disabled={!body.trim()||busy} onClick={save}>{local?'Save note':id?'Save edit':'Save draft'}</button></div>
  </div>
}

export type CardActions={write:Write;view:View;focus:(c:Comment)=>void;ask:(chat:Chat)=>void;proof:(c:Comment)=>void;
  detach:(c:Comment,x:number,y:number)=>void;markRead:(thread:number,through:number)=>void;rate:(c:Comment)=>void}
export function Card({comment:c,actions:a,selected,detached=false}:{comment:Comment;actions:CardActions;selected:boolean;detached?:boolean}){
  const [mode,set]=useState(''),[expanded,expand]=useState(false)
  const d=c.raw, draft=c.kind==='draft', thread=c.kind==='thread', finding=c.kind==='finding', ready=c.status==='pending', local=a.view.document
  const identity=a.view.session.local_identity?.id
  const messages=thread?d.comments.filter((item:any)=>!item.is_deleted):[]
  const talk=()=>a.ask({topic:c.id,title:c.title||`With ${c.author}`,comment:c})
  const begin= (e:React.PointerEvent)=>{
    e.preventDefault();e.stopPropagation();const x=e.clientX,y=e.clientY
    const move=(m:PointerEvent)=>{if(Math.abs(m.clientX-x)+Math.abs(m.clientY-y)>4)a.detach(c,m.clientX-35,m.clientY-18)}
    const end=()=>{window.removeEventListener('pointermove',move);window.removeEventListener('pointerup',end)}
    window.addEventListener('pointermove',move);window.addEventListener('pointerup',end)
  }
  function reaction(item:any){
    const liked=identity&&item.likes?.some((l:any)=>l.id===identity)
    return <button className={'small '+(liked?'purple':'')} title={liked?'Remove like':'Like'} onClick={()=>a.write('reaction',{thread:d.id,comment:item.id,reaction:liked?'unlike':'like'})}><ThumbsUp/>{item.likes?.length||''}</button>
  }
  return <article className={'comment '+(selected?'chosen ':'')+(ready?'approved ':'')+(c.ai?'machine ':'')} data-comment={c.id}>
    <div className="comment-head"><button title="Drag to arrange" className="drag-card" onPointerDown={begin}><GripHorizontal/></button>
      <button className="anchor crop" onClick={()=>a.focus(c)}>{c.file?`${nameOf(c.file)}${c.start?`:${c.start}${c.end&&c.end!==c.start?'-'+c.end:''}`:''}`:'General'}{c.side==='left'?' · original':''}</button>
      <span className="grow"/>{c.unread&&<i className="led"/>}
      <span className={'badge '+(ready?'teal':c.stale?'coral':c.ai?'violet':'')}>{c.stale?'Outdated':ready?'Approved':local&&draft?'Note':pretty(c.status)}</span>
      {detached&&<button className="icon" title="Return to panel" onClick={()=>a.detach(c,-1,-1)}><MapPin/></button>}
    </div>
    <div className="byline"><Avatar size={24} name={c.author} ai={c.ai}/><b className="crop">{c.author}</b>
      {c.ai&&<span className="ai-label">AI</span>}<span className="grow"/><time>{ago(c.when)}</time>{d.original_body&&<button className="small" onClick={()=>set(mode==='history'?'':'history')}><History/>Edited</button>}</div>
    {c.title&&<strong className="card-title">{c.title}</strong>}
    {c.body&&<Markdown source={c.body}/>}
    {mode==='history'&&<div className="revisions"><b>Original</b><Markdown source={d.original_body}/>{d.edits?.map((rev:any,i:number)=><div key={i}><b>{pretty(rev.actor)} · {ago(rev.at)}</b><Markdown source={rev.body}/></div>)}</div>}
    {thread&&messages.length>1&&<button className="text-btn" onClick={()=>expand(!expanded)}>{expanded?'Hide replies':`Show ${messages.length-1} ${messages.length===2?'reply':'replies'}`}</button>}
    {thread&&(expanded||selected)&&messages.slice(1).map((m:any)=><section className="reply" key={m.id}><div className="byline"><Avatar size={22} name={m.author.name}/><b>{m.author.name}</b><span className="grow"/>{reaction(m)}</div><Markdown source={m.body}/></section>)}
    <div className="comment-actions">
      {draft&&!local&&<button className={'small '+(!ready?'green':'')} disabled={c.stale||d.submission_in_progress} onClick={()=>a.write(ready?'unapprove':'approve',{id:c.id})}><Check/>{ready?'Unapprove':'Approve'}</button>}
      {draft&&!ready&&d.body&&<button className="small" title="Edit wording" onClick={()=>set('edit')}><Pencil/></button>}
      {draft&&!ready&&<button className="small danger" title="Discard draft" onClick={()=>a.write('delete',{id:c.id})}><ArchiveX/></button>}
      {thread&&messages[0]&&reaction(messages[0])}
      {thread&&<button className="small" onClick={()=>set('reply')}><Reply/>Reply</button>}
      {thread&&<label className="small status-pick" title="Propose a status change"><CircleCheck/><select aria-label="Thread status" value={d.status} onChange={e=>a.write('state',{thread:d.id,status:e.target.value})}>{['active','pending','fixed','wont_fix','by_design','closed'].map(t=><option key={t} value={t}>{pretty(t)}</option>)}</select></label>}
      {finding&&<button className="small" onClick={()=>a.rate(c)}>Rate</button>}
      {(c.run||finding)&&<button className="small purple" title="Inspect supporting evidence" onClick={()=>a.proof(c)}><Link/>Evidence</button>}
      <span className="grow"/><button className="small purple" onClick={talk}><Sparkles/>Ask</button>
    </div>
    {thread&&c.unread&&<button className="text-btn" onClick={()=>a.markRead(d.id,Math.max(...messages.map((i:any)=>i.id)))}>Mark replies read</button>}
    {mode==='edit'&&<Composer write={a.write} value={c.body} id={c.id} close={()=>set('')} local={local}/>}
    {mode==='reply'&&<Composer write={a.write} thread={d.id} close={()=>set('')}/>}
  </article>
}
