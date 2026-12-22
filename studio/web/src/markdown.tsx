import {useEffect,useState,useRef} from 'react'
import DOMPurify from 'dompurify'
import {api, external, useLoad, type Anchor,type Comment} from './api'

const byteLength=(s:string)=>new TextEncoder().encode(s).length
function point(source:string,at:number){const before=source.slice(0,at),last=before.lastIndexOf('\n');return {line:before.split('\n').length,col:byteLength(before.slice(last+1))+1}}
function offset(source:string,line:number,col?:number){
  const lines=source.split('\n');let n=lines.slice(0,line-1).reduce((i,s)=>i+s.length+1,0)
  if(col){let b=1;for(const ch of lines[line-1]||''){if(b>=col)break;b+=byteLength(ch);n+=ch.length}}
  else n+=(lines[line-1]||'').length
  return n
}
function startOf(el:HTMLElement,source:string){
  const start=Number(el.dataset.prStart),finish=Number(el.dataset.prEnd)
  const idx=source.slice(start,finish).indexOf(el.textContent||'')
  return start+Math.max(idx,0)
}
function anchorAt(root:HTMLElement,source:string,node:Node,index:number,end:boolean){
  const el=(node.nodeType===3?node.parentElement:node as HTMLElement)?.closest<HTMLElement>('[data-pr-start]')
  if(!el||!root.contains(el))return null
  if(node.nodeType===Node.TEXT_NODE){
    const r=document.createRange();r.selectNodeContents(el);r.setEnd(node,index)
    return Math.min(Number(el.dataset.prEnd),startOf(el,source)+r.toString().length)
  }
  const next=node.childNodes[end?index-1:index] as HTMLElement|undefined
  const mark=next?.dataset?.prStart?next:el
  return Number(end?mark.dataset.prEnd:mark.dataset.prStart)
}
type Props={source:string;file?:string;comments?:Comment[];focus?:Comment;onSelect?:(s:Anchor)=>void;onMarker?:(id:string)=>void}
export function Markdown({source,file='',comments,focus,onSelect,onMarker}:Props){
  const root=useRef<HTMLDivElement>(null),[ticks,save]=useState<{id:string;top:number;count:number}[]>([])
  const {value:html,error}=useLoad(async()=>DOMPurify.sanitize(await api<string>('markdown',{text:source}),{
    FORBID_TAGS:['style','script','iframe','form','input','button','object','embed'], FORBID_ATTR:['style','srcset','target'],
    ALLOWED_URI_REGEXP:/^(?:(?:https?|mailto):|#|data:image\/(?:png|jpeg|webp|gif);base64,)/i
  }),[source])
  function select(){
    const s=document.getSelection(),box=root.current
    if(!box||!onSelect||!s||s.isCollapsed||!s.rangeCount)return
    const r=s.getRangeAt(0)
    const from=anchorAt(box,source,r.startContainer,r.startOffset,false),to=anchorAt(box,source,r.endContainer,r.endOffset,true)
    if(from==null||to==null||from>=to)return
    const a=point(source,from),b=point(source,to)
    onSelect({file,start:a.line,end:b.line,col_start:a.col,col_end:b.col,side:'right',text:source.slice(from,to)})
  }
  useEffect(()=>{
    const box=root.current
    if(!box||!comments||!html)return
    const leaves=Array.from(box.querySelectorAll<HTMLElement>('[data-pr-text],code[data-pr-start],pre[data-pr-start],img[data-pr-start]'))
    const update=()=>{
      const regular:Range[]=[],hot:Range[]=[],pins=new Map<number,{id:string;top:number;count:number}>()
      for(const c of comments){
        if(!c.start||c.stale||c.side!=='right')continue
        const from=offset(source,c.start,c.col_start||1),to=offset(source,c.end||c.start,c.col_end)
        let first=true
        for(const el of leaves){
          const start=startOf(el,source),end=Number(el.dataset.prEnd)
          if(end<=from||start>=to)continue
          const r=document.createRange();r.selectNodeContents(el)
          if(el.firstChild?.nodeType===3&&el.childNodes.length===1){
            const len=el.firstChild.textContent?.length||0
            r.setStart(el.firstChild,Math.min(len,Math.max(0,from-start)));r.setEnd(el.firstChild,Math.min(len,Math.max(0,to-start)))
          }
          ;(focus?.id===c.id?hot:regular).push(r)
          if(first){
            const top=Math.round(r.getBoundingClientRect().top-box.getBoundingClientRect().top)
            const existing=pins.get(top);pins.set(top,{id:existing?.id||c.id,top,count:(existing?.count||0)+1});first=false
          }
        }
      }
      const css=CSS as any,H=(window as any).Highlight
      if(css.highlights&&H){css.highlights.set('comments',new H(...regular));css.highlights.set('current-comment',new H(...hot))}
      save([...pins.values()])
    }
    update();const observer=new ResizeObserver(update);observer.observe(box)
    return ()=>{observer.disconnect();(CSS as any).highlights?.delete('comments');(CSS as any).highlights?.delete('current-comment')}
  },[html,source,comments,focus])
  useEffect(()=>{if(focus&&html){const el=root.current?.parentElement?.querySelector<HTMLElement>(`[data-marker="${CSS.escape(focus.id)}"]`);el?.scrollIntoView({block:'center'})}},[focus,html])
  return <div className={onSelect?'preview-pane':'md-compact'}><div className="page-sheet">
    <div ref={root} className="markdown" onMouseUp={select} onKeyUp={select} onClick={e=>{
      const target=e.target as HTMLElement,link=target.closest('a');if(link){e.preventDefault();if(link.hash&&link.getAttribute('href')?.startsWith('#'))root.current?.querySelector('#'+CSS.escape(link.hash.slice(1)))?.scrollIntoView();else external(link.href);return}
      if(!onSelect||!document.getSelection()?.isCollapsed)return
      const el=target.closest<HTMLElement>('[data-pr-start]');if(!el)return
      const from=Number(el.dataset.prStart),to=Number(el.dataset.prEnd),a=point(source,from),b=point(source,to)
      onSelect({file,start:a.line,end:b.line,col_start:a.col,col_end:b.col,side:'right',text:source.slice(from,to)})
    }} dangerouslySetInnerHTML={{__html:html||''}}/>
    {ticks.map(t=><button key={t.top} style={{top:t.top}} data-marker={t.id} className="paper-pin" onClick={()=>onMarker?.(t.id)}>{t.count}</button>)}
    {error&&<p className="warning">{error}</p>}
  </div></div>
}
