"""Desktop bridge and browser UX tests. Uses disposable repositories and no remote PR writes."""
import json
import mimetypes
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import threading
import time

ROOT = Path(__file__).resolve().parents[1]
WEB = ROOT / 'studio/web/dist'
DLL = ROOT / 'studio/src/Studio.Core/bin/Release/net10.0/Studio.Core.dll'
CAPTURES = ROOT / 'studio/artifacts/screens'


def fixture_agent():
    job = json.loads(input())
    role, data = job['role'], job['input']
    if role == 'ask':
        result = dict(text='The existing collection is materialized. I would keep the short circuit.',
                      evidence=['p1'], proposed_body='Could we keep the short circuit here?',
                      exhibits=[dict(kind='bar', title='Predicate evaluations', columns=['Case','Calls'], rows=[['Early','1'],['Full','25']], evidence='p1')])
    elif role == 'verifier':
        result = dict(state='confirmed', confidence=0.98, evidence=['p1'], reason='The full collection is traversed.')
    elif role == 'planner':
        result = dict(intent='Iteration', slices=[dict(topic='Orders',parts=[p['id'] for p in data['brief']['parts']])])
    elif role == 'reconciler':
        result = dict(pairs=[])
    elif role == 'followup':
        result = dict(outcome='needs_human',action='none',reason='Inspect.',confidence=0,evidence=[])
    else:
        rows = data['parts']
        result = dict(summary='Inspected all',examined=[x['id'] for x in rows],concerns=[])
        if role=='whole' and rows and rows[0]['location']['resource'].endswith('.cs'):
            result['concerns'].append(dict(title='Avoid the second pass', condition='For a large order,',claim='the entire list is scanned.',
                impact='More predicates are evaluated.',recommendation='Use Any instead.',severity='medium',category='performance',
                location=dict(resource=rows[0]['location']['resource'],start=6,end=6,aspect='right'),evidence=['p1']))
    print(json.dumps(dict(result=result)), flush=True)


class Desk:
    def __init__(self, env):
        self.proc = subprocess.Popen(['dotnet',str(DLL)],cwd=ROOT,env=env,stdin=subprocess.PIPE,stdout=subprocess.PIPE,text=True,encoding='utf-8')
        self.lock=threading.Lock()
        self.counter=0
    def request(self, method, **params):
        with self.lock:
            self.counter+=1
            self.proc.stdin.write(json.dumps(dict(id=self.counter,method=method,params=params))+'\n')
            self.proc.stdin.flush()
            result=json.loads(self.proc.stdout.readline())
            assert result['id']==self.counter
            if 'error' in result: raise ValueError(result['error'])
            return result['data']
    def close(self):
        self.proc.stdin.close(); self.proc.wait(timeout=20)


def browser(desk, url, doc, output):
    from playwright.sync_api import sync_playwright
    def call(msg):
        method=msg['method']
        try:
            if method in ['ready','window','external']: data=True
            elif method=='browse': data=str(doc)
            else: data=desk.request(method,**msg['params'])
            return dict(id=msg['id'],data=data)
        except ValueError as exc: return dict(id=msg['id'],error=str(exc))

    def serve(route):
        path=route.request.url.split('https://studio.powerreview.local/')[-1]
        file=(WEB/path).resolve()
        if not file.is_relative_to(WEB) or not file.is_file(): return route.abort()
        route.fulfill(path=file,content_type='text/javascript' if file.suffix=='.js' else mimetypes.guess_type(file)[0] or 'application/octet-stream')

    with sync_playwright() as pw:
        engine=pw.chromium.launch(channel='msedge' if os.name=='nt' else None, headless=True)
        page=engine.new_page(viewport=dict(width=1440,height=915))
        page.set_default_timeout(10000)
        page.route('**/*',serve)
        page.expose_function('studioTest', call)
        errors=[]
        page.on('pageerror',lambda e:errors.append(str(e)))
        page.on('console',lambda m:print('Browser:',m.text[:320]) if m.type=='error' else None)
        def screen(name):
            page.evaluate('document.fonts.ready');page.screenshot(path=str(output/(name+'.png')))
        def click(name): page.get_by_role('button',name=name,exact=True).first.click()
        try:
            page.goto('https://studio.powerreview.local/index.html')
            page.locator('.sidebar').wait_for()
            click('Review history');page.locator('.subject').first.wait_for();screen('history')
            page.locator('.subject').filter(has_text='Orders').first.click()
            page.locator('.monaco-diff-editor').first.wait_for()
            page.get_by_text('Check the return value.',exact=True).wait_for()
            screen('diff')
            page.get_by_title('Edit wording').first.click()
            page.locator('.composer textarea').fill('What should happen when the list is empty?')
            click('Save edit');page.get_by_text('Edited',exact=True).first.click()
            page.locator('.revisions').get_by_text('Check the return value.', exact=True).wait_for()
            page.get_by_text('Edited',exact=True).first.click()
            click('Approve');page.get_by_text('Unapprove',exact=True).first.wait_for();click('Unapprove')
            page.get_by_role('button',name='Inline',exact=True).click();page.locator('.canvas.inline').wait_for()
            page.get_by_role('button',name='Code',exact=True).click();page.locator('.canvas.code').wait_for()
            page.locator('.comment .small.purple').filter(has_text='Ask').first.click()
            page.locator('.prompt textarea').fill('Could you rewrite that?');page.locator('.prompt textarea').press('Enter')
            page.get_by_text('Preview wording').wait_for();screen('conversation');click('Preview wording');click('Apply to draft')
            page.get_by_title('Back to discussions').click();page.get_by_text('Could we keep the short circuit here?',exact=True).first.wait_for()
            page.get_by_title('Close PR view').click();click('Open review');page.get_by_text('Text or Markdown file').click()
            page.locator('.preview-pane h1').wait_for()
            page.locator('.preview-pane strong').first.evaluate('''el=>{const r=document.createRange();r.selectNodeContents(el.querySelector('span').firstChild);const sel=window.getSelection();sel.removeAllRanges();sel.addRange(r);el.dispatchEvent(new MouseEvent('mouseup',{bubbles:true}))}''')
            click('Note');page.locator('.composer textarea').fill('Clarify the boundary.');click('Save note')
            page.locator('.paper-pin').first.wait_for();page.locator('.monaco-editor .pin').first.wait_for()
            assert page.locator('.preview-pane table').count()==1
            assert page.get_by_text('Submit review',exact=False).count()==0
            screen('markdown');page.get_by_role('button',name='Rendered',exact=True).click()
            page.locator('.canvas.preview').wait_for();page.set_viewport_size(dict(width=1010,height=660));screen('compact')
            assert page.evaluate('document.body.scrollWidth<=window.innerWidth')
            page.get_by_title('Close PR view').click();click('Local files');page.get_by_title('Save for later').first.click();click('Saved')
            page.locator('.subject').first.wait_for()
            assert not errors,errors
        except Exception:
            print('Errors:',errors); print(ascii(page.locator('body').inner_text()[-1100:]));screen('failure');raise
        finally: engine.close()


def main():
    CAPTURES.mkdir(exist_ok=True,parents=True)
    with tempfile.TemporaryDirectory() as tmp:
        root=Path(tmp); cfg=root/'PowerReview';cfg.mkdir()
        (cfg/'studio.json').write_text(json.dumps({'concurrency':1,'refresh_minutes':0,'connections':[]}))
        profile=dict(agents={'default':dict(runtime='test')},processes={'test':[sys.executable,str(Path(__file__).resolve()),'--agent']})
        (cfg/'powerreviewer.json').write_text(json.dumps(dict(profiles=dict(default=profile))))
        env=dict(os.environ,XDG_CONFIG_HOME=tmp,XDG_DATA_HOME=tmp)
        for var in ['POWERREVIEW_STUDIO_CONFIG','POWERREVIEW_WORKSPACE','POWERREVIEWER_OPENCODE_CONFIG']: env.pop(var,None)
        document=root/'Checkout policy.md'
        document.write_text('# Checkout policy\n\nOrders must include **at least one item** to enter checkout.\n\n## Handling quantities\n\n| Case | Expected |\n|---|---|\n| Empty | Reject |\n| 1 to 100 | Accept |\n\n> The shipping address is optional for digital products.\n\n```cs\nreturn order.Items.Any();\n```\n',encoding='utf-8')
        repo=root/'Orders';repo.mkdir()
        def git(*args):subprocess.run(['git',*args],cwd=repo,env=env,capture_output=True,check=True)
        git('init','-b','main');git('config','user.name','Studio');git('config','user.email','test@example.org')
        src=repo/'Checkout.cs'
        src.write_text('namespace Shop;\n\npublic static class Checkout\n{\n    public static bool Ready(Order order) =>\n        order.Items.Any();\n}\n')
        git('add','.');git('commit','-m','initial')
        src.write_text(src.read_text().replace('Any()','Count() > 0'));git('add','.')
        d=Desk(env)
        try:
            init=d.request('init');assert init['settings']['concurrency']==1
            url=d.request('local',path=str(repo),mode='staged');view=d.request('open',url=url)
            s=view['session'];assert not view['capabilities']['remote']
            origin=d.request('draft',url=url,action='create',revision=s['revision'],file='Checkout.cs',start=6,end=6,side='right',body='Check the return value.',commit=s['iteration']['source_commit'])
            try:d.request('draft',url=url,action='approve',id=origin['id'],revision=s['revision']);assert False
            except ValueError:pass
            if '--browser' in sys.argv: browser(d,url,document,CAPTURES)
            doc=d.request('document',path=str(document));other=d.request('open',url=doc['address']);assert other['document']
            if '--browser' in sys.argv:
                note=next(iter(other['session']['draft_operations'].values()));assert note['line_start']==3 and note['col_start']==23,note
            for addr in (url,doc['address']):d.request('enqueue',assignment={'address':addr,'title':'Review','mode':'drafts'})
            first=d.request('queue');assert len(first)==2 and sum(j['state']=='running' for j in first)<=1
            deadline=time.time()+50
            while time.time()<deadline:
                jobs=d.request('queue')
                assert sum(j['state']=='running' for j in jobs)<=1
                if all(j['state']=='complete' for j in jobs):break
                if any(j['state']=='failed' for j in jobs):raise AssertionError(jobs)
                time.sleep(.15)
            else: raise AssertionError(jobs)
            assert len(d.request('runs',url=url))==1
            assert len(d.request('runs',url=doc['address']))==1
            ops=d.request('session',url=url)['session']['draft_operations'];assert any(draft['author']=='ai' for draft in ops.values())
            if '--browser' in sys.argv:assert ops[origin['id']]['original_body']=='Check the return value.'
            d.request('save',url=url,value=True)
        finally:d.close()
        d=Desk(env)
        try:
            assert d.request('session',url=url)['saved']
            assert len(d.request('queue'))==2
            d.request('discard',url=doc['address']);assert document.exists()
        finally:d.close()
        print('Studio contract passed: real Git, optimistic drafts, local documents, queue, restore and discard.')


if __name__=='__main__':
    if '--agent' in sys.argv:fixture_agent()
    else:main()
