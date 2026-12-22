import {useEffect, useMemo, useRef, useState, type CSSProperties} from 'react'
import {ArrowLeft, ArrowUp, ArrowDown, Check, CheckCheck, ChevronDown, ChevronRight, FileCode2, FileText, Folder, History, MessageSquare,
  ArrowUpRight, ExternalLink, Sparkles, RefreshCw, PanelLeft, PanelRight, LoaderCircle, Pencil, Plus, Send, X, Link, CircleCheck,
  CheckCircle, Minimize2, MessageCircle, Grip, BookOpen, GitBranch, GitPullRequest, RotateCcw, Bot, Eye, ListChecks, Clipboard, TriangleAlert,
  Trash2, Bookmark, AlignLeft, Columns2, BookOpenText, WrapText, Braces, SquareSplitHorizontal, CircleDot, Info, Clock, ChevronsUpDown} from 'lucide-react'
import {api,report,notify,pretty,external,sourceLink,short,active,ago,nameOf,type Anchor,type Chat,type Comment,type Diff,type Job,type Mode,type Setup,type View} from './api'
import {Avatar,Modal,Empty,Loading} from './ui'
import {Confirm,type QueueTarget} from './dialogs'
import {Editor} from './editor'
import {Card,Composer,commentsFor,type CardActions,type Write} from './discussions'
import {Markdown} from './markdown'
import {Assistant,ProofDialog,type Proof} from './assistant'

type Props={url:string;setup:Setup;jobs:Job[];stamp:number;close:()=>void;run:(targets:QueueTarget[],previous?:string)=>void;settings:()=>void}
const votes:Record<string,string>={approve:'Approve',approve_with_suggestions:'Approve with suggestions',wait_for_author:'Wait for author',reject:'Reject',no_vote:'Reset vote'}
const modes:Record<Mode,[string,any]>={split:['Side by side',Columns2],inline:['Inline',AlignLeft],code:['Code',Braces],preview:['Rendered',BookOpenText],both:['Raw + rendered',SquareSplitHorizontal]}
const closed=['closed','fixed','wont_fix','by_design']
function clean(s:string){return s?.replace(/^refs\/heads\//,'')}
function of(md:string){return /\.(md|markdown|mdown|mdx)$/i.test(md)}
const fileDir=(path:string)=>path.substring(0,path.lastIndexOf('/'))||'/'

export default function Cockpit({url,setup,jobs,close,stamp,run,settings}:Props){
  const [view,setView]=useState<View>(),[error,fail]=useState(''),[file,fileSet]=useState(''),[diff,pair]=useState<Diff>(),[diffError,broke]=useState('')
  const [history,iterations]=useState<any[]>([]), [from,base]=useState<number>(),[to,dest]=useState<number>(),[historicalFiles,setChanges]=useState<any[]>()
  const [mode,display]=useState<Mode>('split'),[wrap,wrapping]=useState(false),[hidden,fold]=useState(false),[left,tree]=useState(true),[right,inspect]=useState(true)
  const [panel,tab]=useState('Discuss'),[filter,filterBy]=useState('All'),[fileOnly,only]=useState(false),[selection,select]=useState<Anchor>(),[creating,compose]=useState(false)
  const [chosen,focus]=useState(''),[floats,position]=useState<Record<string,[number,number]>>({}),[text,search]=useState(''),[collapsed,toggle]=useState<string[]>([])
  const [chat,ask]=useState<Chat>(),[proof,showProof]=useState<Proof>(),[busy,wait]=useState(false),[preview,submitPreview]=useState<any>(),[vote,voting]=useState('')
  const [runs,setRuns]=useState<any[]>([]),[runId,pickRun]=useState(''),[board,setBoard]=useState<any>(),[rev,bump]=useState(0),[checks,setChecks]=useState<any>()
  const s=view?.session, pr=s?.pull_request, local=!view?.capabilities?.remote, doc=!!view?.document, working=jobs.find(j=>j.assignment.address===url&&active(j))
  const historic=!!to&&to!==s?.iteration.id,compare=!!from||historic
  const files:any[]=compare?(historicalFiles||[]):s?.files||[]
  const selectedRun=runs.find(r=>r.id===runId)
  const install=(v:View)=>setView(prev=>prev&&prev.session.revision>v.session.revision?prev:v)
  const load=async()=>{try{install(await api('session',{url}))}catch(e:any){fail(e.message)}}
  useEffect(()=>{load();const tick=setInterval(()=>{if(!document.hidden)load()},5000);return ()=>clearInterval(tick)},[url])
  useEffect(()=>{let live=true;api<any[]>('runs',{url}).then(data=>{if(!live)return;setRuns(data);pickRun(old=>old&&data.find(r=>r.id===old)?old:data.find(r=>r.completed)?.id||'')}).catch(report);return()=>{live=false}},[url,stamp,s?.assessments?.length,rev])
  useEffect(()=>{if(!runId)return;let live=true;setBoard(undefined);api('report',{url,id:runId}).then(b=>{if(live)setBoard(b)}).catch(report);return()=>{live=false}},[runId,stamp,rev])
  useEffect(()=>{if(!s)return;const map=new Map<number,any>();for(const item of [...s.review.iterations,s.iteration])if(item.id)map.set(item.id,item)
    iterations([...map.values()].sort((a,b)=>a.id-b.id));if(!local&&map.size<s.iteration.id)api('iterations',{url}).then(iterations).catch(report)
  },[s?.iteration.source_commit])
  useEffect(()=>{if(!compare)return;let active=true;setChanges(undefined);api('files',{url,from,to}).then(v=>{if(active)setChanges(v)}).catch(e=>{if(active){report(e);setChanges([])}});return()=>{active=false}},[from,to,s?.iteration.source_commit])
  useEffect(()=>{if(!s||compare&&!historicalFiles)return;if(!files.some(f=>f.path===file))choose(files[0]?.path||'')},[s?.iteration.source_commit,historicalFiles,compare])
  useEffect(()=>{if(!file||!s)return;let live=true;pair(undefined);broke('');select(undefined);compose(false)
    api<Diff>('diff',{url,file,from,to}).then(d=>{if(live)pair(d)}).catch(e=>{if(live)broke(e.message)})
    return()=>{live=false}
  },[url,file,from,to,s?.iteration.source_commit,s?.iteration.target_commit])
  function choose(path:string){fileSet(path);focus('');select(undefined);compose(false);position({});display(of(path)?'both':local&&(!s?.local_review||doc)?'code':'split')}
  const receiptLinks=useMemo(()=>{
    const out:Record<string,string>={}
    board?.report?.receipt?.draft_ids?.forEach((id:string,i:number)=>{out[id]=board.report.drafts[i]?.finding})
    return out
  },[board])
  const comments=useMemo<Comment[]>(()=>{
    if(!view)return []
    const all=commentsFor(view)
    for(const item of all){
      if(item.kind==='draft'&&item.raw.origin?.client_id==='powerreviewer'){
        item.run=item.raw.origin.execution_id;item.finding=receiptLinks[item.id]
      }
      if(item.kind==='thread'){
        const hit=Object.entries<any>(s.draft_operations).find(([,d])=>d.published_thread_id===item.raw.id&&d.origin?.client_id==='powerreviewer')
        if(hit){item.run=hit[1].origin.execution_id;item.finding=receiptLinks[hit[0]]}
      }
    }
    return all
  },[view,receiptLinks])
  const findings=useMemo<Comment[]>(()=>board?.report?.findings?.map((f:any)=>({
    id:`${runId}:${f.id}`,kind:'finding',run:runId,finding:f.id,title:f.concern.title,author:board.status.run.reviewer,raw:f,
    body:`${f.concern.condition} ${f.concern.claim} ${f.concern.impact}\n\n${f.concern.recommendation}`,ai:true,status:f.state,when:board.status.run.started,
    file:f.concern.location.resource,start:f.concern.location.start,end:f.concern.location.end,side:f.concern.location.aspect||'right',
    stale:doc?board.version!==s?.iteration.source_commit:board.metadata.source!==s?.iteration.source_commit}))||[],[board,s?.iteration.source_commit])
  const drafts=comments.filter(c=>c.kind==='draft'),pending=drafts.filter(c=>c.status==='pending'), unapproved=drafts.filter(c=>c.status==='draft')
  const toDisplay=panel==='Agent'?findings:comments
  const inFile=useMemo(()=>toDisplay.filter(c=>c.file===file&&!historic),[toDisplay,file,historic])
  const focused=toDisplay.find(c=>c.id===chosen)
  const visible=toDisplay.filter(c=>(!fileOnly||c.file===file)&&(filter==='All'||(filter==='Drafts'&&c.kind==='draft')||(filter==='To me'&&c.toMe)||
    (filter==='Other replies'&&c.unread&&!c.toMe)||(filter==='Resolved'&&closed.includes(c.status))||(filter==='My threads'&&c.kind==='thread'&&c.mine)||
    (filter==='Unresolved'&&['active','pending'].includes(c.status)&&c.kind==='thread')||(filter==='Approved'&&c.status==='pending'&&c.kind==='draft')))
  function selectPanel(name:string){tab(name);inspect(true);filterBy('All');ask(undefined);position({})}
  function talk(c:Chat){inspect(true);ask(c)}
  function navigate(c:Comment){
    if(c.file&&c.file!==file&&files.some(f=>f.path===c.file))choose(c.file)
    focus(c.id);inspect(true);requestAnimationFrame(()=>document.querySelector(`[data-comment="${CSS.escape(c.id)}"]`)?.scrollIntoView({block:'nearest'}))
  }
  function next(direction:number){if(!visible.length)return;const i=visible.findIndex(c=>c.id===chosen);navigate(visible[(i<0?0:(i+direction+visible.length)%visible.length)])}
  function marker(id:string){ask(undefined);filterBy('All');inspect(true);const c=toDisplay.find(c=>c.id===id);if(c)navigate(c)}
  async function refresh(){wait(true);try{install(await api('refresh',{url}));bump(x=>x+1);notify('Review updated')}catch(e){report(e)}finally{wait(false)}}
  const write:Write=async(action,args)=>{
    try{const result=await api('draft',{url,revision:s.revision,action,...args});install(result.view)
      if(action==='create'||action==='reply'){selectPanel('Discuss');filterBy('Drafts');only(false);focus(result.id)}
      if(action==='delete')notify('Draft discarded');return true
    }catch(e){report(e);load();return false}
  }
  async function proofFor(c:Comment){
    let id=c.finding
    if(c.run&&!id){const data=await api('report',{url,id:c.run});const r=data.report;id=r.drafts[r.receipt?.draft_ids.indexOf(c.id)]?.finding}
    if(c.run)showProof({run:c.run,finding:id})
  }
  function detach(c:Comment,x:number,y:number){position(old=>{const v={...old};if(x===-1&&y===-1)delete v[c.id];else v[c.id]=[Math.min(window.innerWidth-348,Math.max(6,x)),Math.min(window.innerHeight-145,Math.max(98,y))];return v})}
  async function markRead(thread:number,through:number){await api('ack',{url,thread,through});await load()}
  const [grading,grade]=useState<Comment>()
  const actions:CardActions={write,view:view!,focus:navigate,ask:talk,proof:c=>proofFor(c).catch(report),detach,markRead:(t,m)=>markRead(t,m).catch(report),rate:grade}
  const [advanced,options]=useState(false)
  if(error)return <Empty icon={TriangleAlert} title="Review unavailable">{error}<br/><button onClick={close}>Back to inbox</button></Empty>
  if(!s||!view)return <Loading text="Reading workspace…"/>
  const reviewed:string[]=s.review.reviewed_files||[], title=pr.title,repository=s.provider.repository
  const start=()=>run([{url,title,local,file:doc}],selectedRun&&!selectedRun.independent&&!selectedRun.parent?selectedRun.id:undefined)
  const versions=history.length?history:[s.iteration]
  const md=of(file)
  function create(current?:Anchor){select(current);compose(true);selectPanel('Discuss');only(false)}
  const grouped=new Map<string,any[]>()
  for(const f of files.filter(x=>x.path.toLowerCase().includes(text.toLowerCase()))){const dir=fileDir(f.path);if(!grouped.has(dir))grouped.set(dir,[]);grouped.get(dir)!.push(f)}
  const menu=(<div className="tabs inspector-tabs">{['Discuss','Agent','Details'].map(n=><button className={!chat&&panel===n?'selected':''} key={n} onClick={()=>selectPanel(n)}>{n}{n==='Discuss'&&<span>{comments.length}</span>}</button>)}<span className="grow"/><button title="Ask PowerReviewer" className={'icon '+(chat?'purple':'')} onClick={()=>talk({topic:'review',title:pr.title})}><Sparkles/></button></div>)
  return <main className="cockpit">
    <div className="review-head">
      <button className="icon outline" onClick={close} title="Close PR view · keep drafts"><ArrowLeft/></button>
      <div className="review-title grow"><small>{repository} {pr.id>0&&<> / #{pr.id} <span className={'badge '+(pr.status==='completed'?'violet':'teal')}>{pr.status==='completed'?'Merged':pretty(pr.status)}</span></>}
        {pr.source_branch&&<span className="crop">{clean(pr.source_branch)} → {clean(pr.target_branch)}</span>}</small><h2 className="crop" title={title}>{title}</h2></div>
      {!local&&<button title="Open in Azure DevOps" className="icon" onClick={()=>external(url)}><ExternalLink/></button>}
      <button title="Refresh review" className="icon" disabled={busy} onClick={refresh}><RefreshCw className={busy?'spin':''}/></button>
      <button className="outline accent" disabled={!!working} title={working?.activity} onClick={start}>{working?<LoaderCircle className="spin"/>:<Sparkles/>}{working?pretty(working.state):'Run review'}</button>
      {!local&&<><button className="outline" title="Select vote" onClick={()=>voting(s.vote||'approve')}><CircleCheck/>{s.vote?votes[s.vote]:'Vote'}<ChevronDown/></button>
        <button className="primary" onClick={()=>api('preview',{url}).then(submitPreview).catch(report)}><Send/>Submit review <span>{pending.length}</span></button></>}
      {local&&<span className="badge">Local only</span>}
    </div>
    <div className={'workspace '+(!left?'no-left ':'')+(!right?'no-right':'')}>
      {left&&<aside className="explorer">
        <div className="section-heading"><b>{doc?'Document':'Changes'}</b><span className="count">{files.length}</span><span className="grow"/><button title="Hide files" className="icon" onClick={()=>tree(false)}><PanelLeft/></button></div>
        {!doc&&<><div className="version-select"><label>From<select value={from||''} onChange={e=>base(+e.target.value||undefined)}><option value="">Base</option>{versions.filter(i=>i.id<(to||s.iteration.id)).map(i=><option key={i.id} value={i.id}>v{i.id}</option>)}</select></label><ArrowRightIcon/><label>To<select value={to||''} onChange={e=>{const n=+e.target.value;dest(n||undefined);if(from&&from>=(n||s.iteration.id))base(undefined)}}><option value="">v{s.iteration.id} · latest</option>{versions.filter(i=>i.id!==s.iteration.id).map(i=><option key={i.id} value={i.id}>v{i.id}</option>)}</select></label></div>
          <div className="progress"><i style={{width:`${reviewed.length/Math.max(1,s.files.length)*100}%`}}/></div><small className="caption">{reviewed.length} of {s.files.length} files reviewed</small></>}
        <input className="filter" type="search" value={text} onChange={e=>search(e.target.value)} placeholder="Filter files…"/>
        <div className="file-list">{[...grouped].map(([dir,items])=><section key={dir}>
          {dir!=='/'&&<button className="dir" title={dir} onClick={()=>toggle(prev=>prev.includes(dir)?prev.filter(v=>v!==dir):[...prev,dir])}>{collapsed.includes(dir)?<ChevronRight/>:<ChevronDown/>}<Folder/><span>{dir}</span></button>}
          {!collapsed.includes(dir)&&items.map(f=>{
            const count=comments.filter(c=>c.file===f.path).length
            return <div key={f.path} className={'file '+(file===f.path?'chosen':'')}>
              <button className="file-name" title={f.path} onClick={()=>choose(f.path)}>{of(f.path)?<FileText/>:<FileCode2/>}<span className="crop">{nameOf(f.path)}</span></button>
              {!!count&&<small className="purple">{count}</small>}
              {!doc&&<button className={'mark '+(reviewed.includes(f.path)?'done':f.change_type)} title={reviewed.includes(f.path)?'Mark unreviewed':'Mark reviewed'} disabled={compare}
                onClick={()=>api('reviewed',{url,file:f.path,value:!reviewed.includes(f.path)}).then(load).catch(report)}>{reviewed.includes(f.path)?<Check/>:f.change_type[0].toUpperCase()}</button>}
            </div>})}
        </section>)}{!files.length&&<small className="caption">{compare&&!historicalFiles?'Loading comparison…':'No changed files'}</small>}</div>
        <button className="summary-btn" onClick={()=>selectPanel('Details')}><Info/>Review details<ChevronRight/></button>
      </aside>}
      <section className="viewer">
        <div className="viewer-bar">
          {!left&&<button className="icon" title="Show files" onClick={()=>tree(true)}><PanelLeft/></button>}
          <b className="crop grow" title={file}>{file?nameOf(file):'Changes'}</b>
          <div className="segmented">{(Object.keys(modes) as Mode[]).filter(k=>md?(!doc||!['split','inline'].includes(k)):!['preview','both'].includes(k)&&(!doc||k==='code')).map(k=>{
            const [label,Icon]=modes[k];return <button key={k} className={mode===k?'on':''} aria-label={label} title={label} onClick={()=>display(k)}><Icon/><span>{label}</span></button>
          })}</div>
          {['split','inline'].includes(mode)&&<button title="Fold unchanged lines" className={'icon '+(hidden?'purple':'')} onClick={()=>fold(!hidden)}><ChevronsUpDown/></button>}
          <button title="Wrap lines" className={'icon '+(wrap?'purple':'')} onClick={()=>wrapping(!wrap)}><WrapText/></button>
          <button title="Toggle inspector" className="icon" onClick={()=>inspect(!right)}><PanelRight/></button>
        </div>
        {compare&&<div className="history-strip"><History/> {from?`v${from}`:'Base'} → v{to||s.iteration.id} · Historical comparison <button className="text-btn" onClick={()=>{base(undefined);dest(undefined)}}>Return to latest</button></div>}
        <div className="editor-host">{diffError?<Empty icon={TriangleAlert} title="Couldn't load file">{diffError}</Empty>:!file?<Empty icon={FileText} title="No file selected">Open a file from Changes.</Empty>:diff?
          <Editor diff={diff} mode={mode} comments={inFile} onSelect={select} onMarker={marker} focus={focused?.file===file?focused:undefined} theme={setup.settings.theme} wrap={wrap} hidden={hidden}/>:<Loading text="Preparing comparison…"/>}
          {selection&&!creating&&<div className="selection-menu"><b>L{selection.start}{selection.end!==selection.start?`–${selection.end}`:''}</b>
            {!historic&&<button onClick={()=>create(selection)}><MessageSquare/>{doc?'Note':'Comment'}</button>}
            <button onClick={()=>talk({topic:`source:${file}:${from||0}:${to||s.iteration.id}:${selection.side}:${selection.start}:${selection.end}`,title:'Selected passage',anchor:selection})}><Sparkles/>Ask</button>
            <button title="Clear selection" onClick={()=>select(undefined)}><X/></button></div>}
        </div>
        <div className="statusline"><span className="crop">{file}</span><span className="grow"/><span>{short(diff?.right.revision||'')}</span><span>{inFile.length} comments</span></div>
      </section>
      {right&&<aside className="inspector">{menu}
        {chat?<Assistant key={chat.topic} chat={chat} url={url} setup={setup} close={()=>ask(undefined)} write={write} view={view} proof={showProof} iteration={`${from||'base'} to ${to||s.iteration.id}`}/>:panel==='Details'?<div className="scroll details">
          <h3>{title}</h3><div className="person"><Avatar name={pr.author.name||'You'}/>{pr.author.name||'You'}</div>
          <Markdown source={pr.description||'No description provided.'}/>
          {!local&&<button className="text-btn" onClick={()=>external(url)}>Azure DevOps <ExternalLink/></button>}
          {!!pr.work_items?.length&&<><h4>Linked work items</h4>{pr.work_items.map((w:any)=><button className="choice" key={w.id} onClick={()=>external(w.url)}>#{w.id} {w.title}<ExternalLink/></button>)}</>}
          {!!pr.reviewers.length&&<><h4>Reviewers</h4>{pr.reviewers.map((r:any,i:number)=><div className="person" key={i}><Avatar size={22} name={r.name}/><span className="grow crop">{r.name}</span><small>{r.vote===10?'Approved':r.vote===5?'Suggestions':r.vote===-5?'Waiting':r.vote===-10?'Rejected':r.is_required?'Required':'Pending'}</small></div>)}</>}
          {!local&&<><h4>Policy & tests</h4><button className="outline" onClick={()=>api('checks',{url}).then(setChecks).catch(report)}><RefreshCw/>Load checks</button>{(checks||s.checks)?.items?.map((i:any,n:number)=><div key={n} className="choice"><b>{i.name}</b><small>{i.state}</small></div>)}</>}
          <h4>Review timeline</h4>{s.history.slice(-30).reverse().map((e:any,i:number)=><div className="activity-row" key={i}>{pretty(e.kind)} <span className="grow crop">{e.origin?.reviewer_id||e.actor}</span><time>{ago(e.at)}</time></div>)}
          <button className="outline" onClick={settings}><Sparkles/>Evidence connections</button>
        </div>:<>
          {panel==='Agent'?<div className="agent-header">
            <select value={runId} aria-label="Review run" onChange={e=>pickRun(e.target.value)}>{runs.map(r=><option value={r.id} key={r.id}>{r.reviewer} · {ago(r.started)}{r.completed?'':' (running)'}</option>)}</select>
            {board?.report&&<><p>{board.report.summary}</p>{board.report.limitations.map((msg:string)=><small className="red" key={msg}>{msg}</small>)}
            <button className="text-btn" onClick={()=>showProof({run:runId})}><Link/>Browse all evidence</button></>}
            {working&&<p><LoaderCircle className="spin"/> {working.activity}</p>}</div>:<div className="discuss-bar">
            <select aria-label="Filter comments" value={filter} onChange={e=>filterBy(e.target.value)}>{['All','To me','Other replies','My threads','Unresolved','Resolved','Drafts','Approved'].map(f=><option key={f}>{f}</option>)}</select>
            <label className="check"><input type="checkbox" checked={fileOnly} onChange={e=>only(e.target.checked)}/>File</label><span className="grow"/>
            <button className="icon" title="Previous comment" onClick={()=>next(-1)}><ArrowUp/></button><button className="icon" title="Next comment" onClick={()=>next(1)}><ArrowDown/></button>
            <button className="icon" title="Add draft" disabled={historic} onClick={()=>create(selection)}><Plus/></button>
          </div>}
          {creating&&<Composer anchor={selection||{file}} commit={s.iteration.source_commit} base={from} write={write} close={()=>{compose(false);select(undefined)}} local={doc}/>}
          {!!Object.keys(floats).length&&<button className="text-btn" onClick={()=>position({})}><RotateCcw/>Reset layout</button>}
          <div className="scroll comments">{visible.map(c=>floats[c.id]?<button className="pin-trail" key={c.id} onClick={()=>detach(c,-1,-1)}><Grip/>{c.author} · L{c.start||'—'} · Return</button>:
            <Card key={c.id} comment={c} actions={actions} selected={c.id===chosen}/>)}
            {panel==='Agent'&&board?.report?.follow_ups?.map((f:any)=><div className="comment" key={f.previous}><small>{pretty(f.outcome)} · {pretty(f.action)}</small><b>{f.title}</b><p>{f.reason}</p>{f.message&&<blockquote>{f.message}</blockquote>}</div>)}
            {!visible.length&&!creating&&<Empty icon={panel==='Agent'?Bot:MessageSquare} title={panel==='Agent'?'No findings here':'No conversations here'}>{panel==='Agent'?<button className="outline" onClick={start}>Run PowerReviewer</button>:'Select text or click a line number to start a conversation.'}</Empty>}
          </div>
          <div className="inspector-footer"><button className="outline fill" onClick={()=>talk({topic:'review',title})}><Sparkles/> Ask PowerReviewer</button></div>
        </>}
      </aside>}
    </div>
    {Object.entries(floats).map(([id,[x,y]])=>{const c=toDisplay.find(c=>c.id===id);return c&&<div key={id} className="floating-note" style={{left:x,top:y}}><Card comment={c} actions={actions} selected={chosen===id} detached/></div>})}
    {proof&&<ProofDialog item={proof} url={url} close={()=>showProof(undefined)}/>}
    {grading&&<Modal title="Rate this finding" close={()=>grade(undefined)}><p>{grading.title}</p>{['excellent','useful','valid_but_unnecessary','incorrect','duplicate','needs_investigation'].map(v=><button className="choice" key={v} onClick={()=>api('rate',{url,id:grading.run,finding:grading.finding,rating:v}).then(()=>{grade(undefined);notify('Rating saved');bump(n=>n+1)}).catch(report)}>{pretty(v)}</button>)}</Modal>}
    {vote&&<Confirm title="Cast your review vote" close={()=>voting('')} label="Send vote" action={async()=>{install(await api('vote',{url,vote,revision:s.revision}));notify('Vote recorded')}}>
      <p>Vote on #{pr.id}. This leaves unsubmitted drafts in your workspace.</p>
      {Object.entries(votes).map(([id,label])=><label className="choice" key={id}><input type="radio" name="vote" checked={vote===id} onChange={()=>voting(id)}/>{label}</label>)}
    </Confirm>}
    {preview&&<Modal title="Submit review" close={()=>submitPreview(undefined)}>
      <p>Only approved operations will be submitted. {unapproved.length} drafts still need a decision.</p>
      {drafts.map(c=><div key={c.id} className="choice"><span className="grow"><b>{c.title||c.file||'General'}</b><small>{c.body.slice(0,250)}</small></span>
        <button className="outline" disabled={c.stale} onClick={async()=>{if(await write(c.status==='draft'?'approve':'unapprove',{id:c.id}))submitPreview(await api('preview',{url}))}}>{c.status==='draft'?'Approve':'Unapprove'}</button></div>)}
      {preview.operations.some((i:any)=>i.blocked)&&<div className="warning">Some items are blocked. Resolve them before submitting.</div>}
      <div className="footer"><button onClick={()=>submitPreview(undefined)}>Cancel</button><button className="primary" disabled={!preview.operations.length||busy||preview.operations.some((o:any)=>o.blocked)} onClick={async()=>{
        wait(true);try{const results=await api('submit',{url,ids:preview.operations.map((o:any)=>o.id),revision:preview.revision});notify(`${results.submitted} submitted · ${results.failed} failed`,!!results.failed);submitPreview(undefined);await load()}catch(e){report(e)}finally{wait(false)}
      }}><Send/>Submit {preview.operations.length} approved</button></div>
    </Modal>}
  </main>
}

function ArrowRightIcon(){return <span className="subtle">→</span>}
