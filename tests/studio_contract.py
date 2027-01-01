"""Desktop bridge and browser UX tests. Uses disposable repositories and no remote PR writes."""
import base64
import json
import mimetypes
import os
from pathlib import Path
import shutil
import sqlite3
import subprocess
import sys
import tempfile
import threading
import time

ROOT = Path(__file__).resolve().parents[1]
WEB = ROOT / 'studio/web/dist'
DLL = ROOT / 'studio/src/Studio.Core/bin/Release/net10.0/Studio.Core.dll'
CAPTURES = ROOT / 'studio/artifacts/screens'
# Shared CI machines take several times as long for the same work.
PATIENCE=4 if os.environ.get('CI') else 1
DOT = 'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a0r8AAAAASUVORK5CYII='


def fixture_mcp():
    """Simulate the two response formats offered by installed research tools."""
    if os.environ.get('STUDIO_EXPECT_MCP_CWD') and not Path('opencode.jsonc').is_file():
        raise RuntimeError('MCP started outside the configured working folder')
    behavior=os.environ.get('STUDIO_MCP_FIXTURE')
    for line in sys.stdin:
        command = json.loads(line)
        if 'id' not in command:
            continue
        if command['method'] == 'initialize':
            result = dict(protocolVersion='2025-06-18', capabilities={'tools': {}},
                          serverInfo={'name': 'Test media', 'version': '1'})
        elif command['method'] == 'tools/list':
            if behavior=='unresponsive':continue
            result = {'tools': [dict(name=name, description='Read test data', inputSchema={'type': 'object'})
                                for name in ['info', 'frames', 'deps-install', 'queue-run']]}
            if behavior=='empty':result['tools']=[]
            if behavior=='signin':
                print('401 Unauthorized (private server output)',file=sys.stderr,flush=True)
                result['tools']=[]
            if behavior=='restricted':result['tools']=[dict(name='delete_item',description='Should not be exposed',inputSchema={'type':'object'})]
        elif command['method'] == 'tools/call':
            assert command['params']['name'] == 'frames'
            result = {'content': [dict(type='text', text=json.dumps({'url':'https://example.org/video', 'title':'Test recording'})),
                                  dict(type='image', data=DOT, mimeType='image/png')]}
        else:
            print(json.dumps(dict(jsonrpc='2.0', id=command['id'], error=dict(code=-32601, message='Method not found'))),flush=True)
            continue
        print(json.dumps(dict(id=command['id'], jsonrpc='2.0', result=result)), flush=True)


def fixture_agent():
    def use(name, **arguments):
        print(json.dumps(dict(tool=name, arguments=arguments)), flush=True)
        reply = json.loads(input())
        if 'error' in reply:raise RuntimeError((name,reply['error']))
        return reply['evidence']

    job = json.loads(input())
    role, data = job['role'], job['input']
    if 'STUDIO_RECOVERY_TEST' in os.environ:
        work=Path(os.environ['STUDIO_RECOVERY_TEST'])
        with (work/'calls.txt').open('a',encoding='utf-8') as calls:
            print(job['id'],file=calls)
        if job['id'] in ('whole','ask') and (work/'block').exists():
            # Simulate a hung provider after planning. Cancellation kills this worker.
            sys.stdin.readline()
            raise SystemExit(2)
        if job['id'] in ('whole','ask') and (work/'unavailable').exists():
            raise SystemExit(3)
    if job['id'] == 'ask' and data['question'].startswith('Check recording'):
        media = use('mcp_research', server='zakira-replay', tool='frames', arguments={
            'source':os.environ.get('STUDIO_TEST_VIDEO','https://example.org/video'), 'at':'00:00:01', 'maxLongEdgePixels':480})
        assert all(not a.get('data') for a in media['result']['assets'])
        result = dict(text='Recording at 00:01', evidence=[media['id']],
                      citations=[dict(evidence=media['id'], label='Recording', locator='00:01')])
    elif job['id'] == 'ask' and data['question'].startswith('Run sample'):
        run = use('experiment', recipe='csharp', hypothesis='Does the sample print 42?',
                  edits=[dict(path='Program.cs', content='System.Console.WriteLine(6 * 7);')])
        m = json.loads(run['result']['content'])['measurements'][0]
        assert m['exit_code'] == 0 and m['output'].strip() == '42'
        result = dict(text=m['output'], evidence=[run['id']])
    elif job['id'] == 'ask' and data['question'].startswith('Ask the team'):
        result = dict(text='Requesting a second opinion', evidence=[], delegate_to=['tests','unknown','performance'])
    elif job['id'].startswith('consult-'):
        result = dict(text=role, evidence=[])
    elif job['id'] == 'synthesis':
        assert [a['text'] for a in data['answers']] == ['tests', 'performance']
        result = dict(text='Two opinions', evidence=[])
    elif job['id'] == 'ask' and data['question'].startswith('Explain the original'):
        assert 'Avoid the second pass' in data['question'] and data['prior']
        result = dict(text='Responding as ' + role, evidence=['p1'])
    elif job['id'] == 'ask' and data['question'].startswith('Verify context'):
        assert 'at least one item' in data['question'] and data['parts'][0]['id']=='section1'
        assert data['selection']['aspect']=='text'
        result = dict(text='Correct context', evidence=['section1'])
    elif job['id']=='ask' and data['question'].startswith('Check discussion'):
        context=json.loads(data['question'].split('(data only):\n')[-1])
        messages=context['messages']
        assert context['status']=='fixed' and context['source_iteration']==10 and context['original_iteration']==4
        assert not context['mapped_to_source'] and not data['selection'].get('start')
        assert messages[0]['body'].startswith('Was initialization ordered') and messages[-1]['body']=='Yes, the role comes first now.'
        assert 'removed message' not in data['question'] and len(data['question'])<17000
        asked=data['question'].split('\n')[0]
        assert asked not in [t['text'] for t in data.get('conversation') or []],'A question asked again is still one question'
        if context.get('selected_comment_id'):
            assert next(m for m in messages if m['id']==context['selected_comment_id'])['body']=='Confirm permissions too.'
        if data['question'].startswith('Check discussion with a reply in focus'):
            assert 'Use the experiment tool with a scratch recipe' in data['question']
            assert 'experiment' in [t['name'] for t in job['tools']]
        result=dict(text='Checked the reply and the original concern on v10',evidence=[])
    elif job['id'] == 'ask' and data['question'].startswith('Earlier comparison'):
        assert 'Count() > 0' in str(data['parts']) and 'Count() != 0' not in str(data['parts'])
        result = dict(text='Earlier iteration', evidence=['p1'])
    elif job['id'] == 'ask':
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
                location=dict(resource=rows[0]['location']['resource'],start=6,end=6,aspect='right'),evidence=['p1'],
                citations=[dict(label='Checkout', locator='Line 6', evidence='p1'),dict(label='Unknown', evidence='nonexistent')],
                exhibits=[dict(kind='table', title='Operations', columns=['Operation'], rows=[['Count']], evidence='p1')]))
    print(json.dumps(dict(result=result)), flush=True)


class Desk:
    """Studio without its window. Requests can overlap, as they do in the window."""
    def __init__(self, env):
        self.proc = subprocess.Popen(['dotnet',str(DLL)],cwd=ROOT,env=env,stdin=subprocess.PIPE,stdout=subprocess.PIPE,text=True,encoding='utf-8')
        self.arrived=threading.Condition()
        self.counter,self.replies,self.ended=0,{},False
        threading.Thread(target=self._read,daemon=True).start()
    def _read(self):
        for line in self.proc.stdout:
            reply=json.loads(line)
            with self.arrived:
                self.replies[reply['id']]=reply
                self.arrived.notify_all()
        with self.arrived:
            self.ended=True
            self.arrived.notify_all()
    def send(self, method, **params):
        with self.arrived:
            self.counter+=1
            self.proc.stdin.write(json.dumps(dict(id=self.counter,method=method,params=params))+'\n')
            self.proc.stdin.flush()
            return self.counter
    def receive(self, ticket, wait=True):
        """The answer to a request. Without waiting, None while there is none yet."""
        with self.arrived:
            while ticket not in self.replies:
                if self.ended: raise RuntimeError('Studio ended without an answer.')
                if not wait: return None
                self.arrived.wait(1)
            reply=self.replies.pop(ticket)
        if 'error' in reply: raise ValueError(reply['error'])
        return reply
    def request(self, method, **params):
        return self.receive(self.send(method,**params))['data']
    def close(self):
        self.proc.stdin.close(); self.proc.wait(timeout=20*PATIENCE)


def seed_azure(s,folder):
    """Synthetic hosted discussions on the disposable Git objects. No provider access."""
    s=json.loads(json.dumps(s))
    s.update(id='azdo_example_team_commerce_4242', local_review=None, draft_operations={}, history=[],
             provider=dict(type='AzDo',organization='example',project='team',repository='Commerce'),
             local_identity=dict(id='me', display_name='You', unique_name='user@example.org'))
    url='https://dev.azure.com/example/team/_git/Commerce/pullrequest/4242'
    s['pull_request'].update(id=4242,url=url,title='Check inventory before checkout', status='Active',
        author=dict(name='Alex Chen',id='alex'),description='Check the **available stock** first.',
        created_at='2026-10-04T16:02:12Z', reviewers=[dict(name='You',id='me',vote=5),dict(name='Avery',id='avery',vote=-5)],
        work_items=[dict(id=27,title='Checkout reliability',url='https://example.org/27')])
    s['git']['strategy']='Cwd'
    for f in s['files']:f['change_type']='Edit'
    def item(tid,cid,aid,name,body,liked=False):
        return dict(id=cid,thread_id=tid,author=dict(name=name,id=aid),body=body,
                    likes=[dict(name='You',id='me')] if liked else [],created_at=s['created_at'],updated_at=s['updated_at'])
    s['threads']['items']=[dict(id=12,status='Active',file_path='Checkout.cs',line_start=6,line_end=6,
        comments=[item(12,1,'me','You','Can we stop early?'),item(12,2,'alex','Alex Chen','The order may be empty.',True)]),
        dict(id=13,status='WontFix',file_path='Checkout.cs',line_start=6,line_end=6,
             comments=[item(13,1,'me','You','Consider the other case.')]),
        dict(id=14,status='Closed',comments=[item(14,1,'bot','GitOps (Git LowPriv)',
            '<span style="font-weight:600" class="selection-menu">PR Assistant</span>\n\n<small><span>AI Code Review</span> · Iteration 1</small>\n\nThere is no AI feedback.\n\n<details><summary>View PR assistant info</summary>\n\n**About the review**\n\n</details>\n\n<script>window.bad=true</script>')])]
    s['threads']['unread']=dict(reply_to_human=[dict(thread_id=12,comment_id=2,body='The order may be empty.')])
    (folder/(s['id']+'.json')).write_text(json.dumps(s),encoding='utf-8')
    for number in (4243,4244):
        s['id']='azdo_example_team_commerce_'+str(number)
        s['pull_request'].update(id=number,url=url.replace('4242',str(number)),status='Completed', title='Merged checkout '+str(number))
        s['threads']={'items':[]}
        (folder/(s['id']+'.json')).write_text(json.dumps(s),encoding='utf-8')
    return url


def everything(page):
    """All discussions, including the sections that start folded."""
    page.get_by_role('button',name='All discussions',exact=True).filter(visible=True).click()
    folded=page.locator('.group-bar button[aria-expanded=false]').filter(visible=True)
    while folded.count():folded.first.click()


def listen(page,*names):
    """Hear only these authors. No names means everyone."""
    faces=page.locator('.voice').filter(visible=True)
    for face in [f for f in faces.all() if f.get_attribute('aria-pressed')=='true']:face.click()
    for name in names:page.locator(f'.voice[aria-label="{name}"]').filter(visible=True).click()


def arrange(page, action=None, layout=None):
    """Where comments live on screen sits behind one button in the discussion bar."""
    page.get_by_title('Arrange comments').click()
    panel=page.get_by_role('dialog',name='Arrange comments')
    if layout:
        panel.locator(f'input[value="{layout}"]').check()
        page.keyboard.press('Escape')
    else:panel.get_by_role('button',name=action,exact=True).click()
    panel.wait_for(state='detached')


def browser(desk, url, doc, output, after=False, recovery=False, scenario=None):
    from playwright.sync_api import sync_playwright
    remote=[]
    def call(msg):
        method=msg['method']
        try:
            if method in ['ready','window','external','attention']: data=True
            elif method=='browse': data=str(doc)
            elif method=='models':data=[dict(id='auto', name='Auto', efforts=[]),
                dict(id='gpt-6.3-astra',name='GPT-6.3 Astra',efforts=['medium','xhigh','max'],default_effort='medium'),dict(id='test-large',name='Example Large',
                vendor='Example',context=1050000,max_output=128000,default_effort='medium',efforts=['medium','max'],vision=True)]
            elif method in ['vote','submit']:
                p=msg['params']
                assert p['url'].startswith('https://dev.azure.com/example/')
                remote.append((method,p))
                data=desk.request('session',url=p['url']) if method=='vote' else {'submitted':len(p['ids']),'failed':0}
            elif method=='~later':
                reply=desk.receive(msg['params']['ticket'],wait=False)
                if reply is None: return dict(later=msg['params']['ticket'])
                data=reply['data']
            # A model takes its time. The page has to stay usable meanwhile, and so does this test.
            elif method in ['reword','continue','compose']: return dict(later=desk.send(method,**msg['params']))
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
        # Like the window, which lets Studio's own menus paste.
        page=engine.new_page(viewport=dict(width=1440,height=915),permissions=['clipboard-read','clipboard-write'])
        page.set_default_timeout(10000*PATIENCE)
        page.route('**/*',serve)
        page.expose_function('studioTest', call)
        page.add_init_script("""const ask=window.studioTest
            window.studioTest=async m=>{let r=await ask(m)
              while(r?.later){await new Promise(f=>setTimeout(f,60));r=await ask({id:m.id,method:'~later',params:{ticket:r.later}})}
              return r}""")
        errors=[]
        page.on('pageerror',lambda e:errors.append(str(e)))
        page.on('console',lambda m:print('Browser:',m.text[:320]) if m.type=='error' else None)
        def screen(name):
            page.evaluate('document.fonts.ready');page.screenshot(path=str(output/(name+'.png')),animations='disabled')
        def click(name): page.get_by_role('button',name=name,exact=True).first.click()
        try:
            page.goto('https://studio.powerreview.local/index.html')
            page.locator('.sidebar').wait_for()
            assert page.locator('.version-tag').inner_text()=='v'+desk.request('init')['version']
            if scenario:
                scenario(page,click,screen)
                assert not errors,errors
                return
            if recovery:
                page.locator('.sidebar button',has_text='AI reviews').click()
                click('Resume / retry…');page.get_by_text('2 saved steps available',exact=True).wait_for()
                assert '120 min total · 40 min per assignment' in page.locator('.recovery-card').inner_text()
                screen('resume');click('Resume review')
                page.get_by_text('2 steps restored',exact=True).wait_for()
                page.get_by_role('button',name='Run again',exact=True).last.wait_for()
                screen('restored');assert not errors,errors
                return
            if after:
                click('Review history')
                page.locator('.subject').filter(has_text='Orders').first.click()
                machine=page.locator('.comment.machine').first
                status=page.locator('.ai-status')
                status.get_by_text('New AI results',exact=True).wait_for();screen('ai-results');status.click()
                status.get_by_text('AI reviewed',exact=True).wait_for();assert 'v1' in status.inner_text()
                page.get_by_label('Review coverage',exact=True).click()
                page.locator('.coverage-body',has_text='1/1 parts checked').wait_for()
                screen('review-coverage');page.get_by_title('Close dialog').click()
                click('View progress · Complete')
                page.get_by_text('Investigations ·',exact=False).wait_for();screen('progress');click('Close')
                page.locator('.inspector-tabs button',has_text='Discuss').click()
                machine.get_by_text('Evidence',exact=True).click()
                page.locator('.proof-card').first.wait_for()
                page.get_by_text('Operations',exact=True).first.wait_for()
                assert {i.get_attribute('data-line') for i in page.locator('.proof-card .cited i').all()}>={'6'},'The cited line is marked'
                screen('evidence');page.get_by_title('Close dialog').click()
                ask=machine.locator('.small.purple',has_text='Ask');assert ask.locator('.answers').inner_text()=='1';ask.click()
                assert page.get_by_label('Who should answer').inner_text().strip()=='Original'
                page.get_by_text('Responding as whole').wait_for()
                page.locator('.inspector-tabs button',has_text='Agent').click()
                page.get_by_text('Avoid the second pass',exact=True).wait_for()
                assert not page.get_by_role('button',name='Current file',exact=True).count(),'One file is always the current one'
                page.locator('.comments .comment .card-title').first.click()
                page.locator('.canvas.code .ai.focus-strip').first.wait_for()
                arrange(page,'All in the text');page.locator('.code-thread .card-title').first.wait_for()
                screen('agent-current-file')
                page.locator('.inspector-tabs button',has_text='Discuss').click()
                assert not page.locator('.code-thread').count()
                page.locator('.inspector-tabs button',has_text='Agent').click()
                page.locator('.code-thread .card-title').first.wait_for()
                arrange(page,'Reset layout')
                page.get_by_title('Close PR view').click()
                click('Open review');page.get_by_placeholder('Paste a link or type #12345').fill('#4242')
                click('Queue instead');page.get_by_text('Run PowerReviewer',exact=True).wait_for()
                page.get_by_text('calendar: Set STUDIO_FAKE_TENANT first.',exact=False).first.wait_for()
                assert page.get_by_role('radio',name='Automatic',exact=True).is_checked()
                assert page.get_by_label('Let agents test a claim',exact=False).is_checked()
                assert not page.get_by_label('Strategy',exact=True).count()
                page.get_by_role('radio',name='Deep',exact=True).check()
                assert not page.locator('.review-custom').evaluate('e=>e.open')
                screen('strategies')
                page.locator('.delivery-grid input[value="independent"]').check()
                screen('review-output')
                page.locator('.delivery-grid input[value="drafts"]').check()
                page.locator('.review-custom summary').click()
                assert 'gpt-6.3-astra' in page.get_by_label('Review model').input_value()
                assert page.get_by_label('Review profile').locator('option').count()==2
                page.get_by_label('Review profile').select_option('short')
                page.locator('details.time-budget summary').click()
                assert page.get_by_label('Review limit · minutes').input_value()=='75'
                assert page.get_by_label('Per assignment · minutes').input_value()=='12'
                page.get_by_label('Per assignment · minutes').fill('10')
                page.get_by_text('Reset to profile limits',exact=False).click()
                assert page.get_by_label('Per assignment · minutes').input_value()=='12'
                page.get_by_label('Review profile').select_option('default')
                assert page.get_by_label('Tool calls · whole run').input_value()=='512'
                page.get_by_role('button',name='Large review',exact=False).click()
                assert page.get_by_label('Tool calls · whole run').input_value()=='1024'
                page.get_by_text('Reset to profile limits',exact=False).click()
                page.get_by_label('Review model').fill('auto')
                page.locator('.model-list').get_by_role('option',name='Auto',exact=False).first.click()
                assert page.get_by_label('Reasoning',exact=True).is_disabled()
                page.get_by_label('Review model').fill('Large')
                page.get_by_role('option',name='Example Large',exact=False).wait_for();screen('models')
                page.get_by_role('option',name='Example Large',exact=False).click()
                assert page.get_by_label('Reasoning',exact=True).is_enabled()
                page.get_by_label('Reasoning',exact=True).select_option('max')
                page.get_by_label('Specialist').select_option('performance');page.get_by_label('Specialist').select_option('tests')
                assert page.get_by_label('Review limit · minutes').input_value()=='120'
                assert page.get_by_label('Per assignment · minutes').input_value()=='40'
                page.get_by_label('Review limit · minutes').fill('150')
                click('Manage connections');page.locator('dialog').last.get_by_role('button',name='Cancel',exact=True).click()
                assert page.get_by_label('Reasoning',exact=True).input_value()=='max'
                assert page.get_by_label('Review limit · minutes').input_value()=='150'
                screen('options');click('Cancel')
                click('Local files');page.locator('.pr-row').filter(has_text=doc.name).get_by_title('Queue AI review').click()
                page.locator('.review-custom summary').click()
                page.get_by_role('radio',name='Deep',exact=True).check()
                page.get_by_label('Specialist').select_option('performance');click('Queue review')
                page.get_by_text('Run PowerReviewer',exact=True).wait_for(state='detached')
                page.locator('.sidebar button',has_text='AI reviews').click();page.locator('.job').first.wait_for();screen('queue')
                assert not errors,errors
                return
            page.locator('.subject').filter(has_text='#4242').wait_for();screen('inbox')
            assert page.locator('.row-dates time').nth(1).get_attribute('datetime').startswith('2026-10-04')
            click('Votes for #4242');votes=page.get_by_role('dialog',name='Approvals')
            votes.get_by_text('Approved with suggestions',exact=True).wait_for();votes.get_by_text('Waiting for author',exact=True).wait_for();screen('votes')
            page.keyboard.press('Escape');votes.wait_for(state='detached')
            click('Review history');page.locator('.feed-meta .tabs button',has_text='Merged').click()
            page.get_by_label('Select visible reviews').check();click('Discard 2 sessions');screen('bulk')
            page.locator('dialog').get_by_role('button',name='Discard 2 sessions').click()
            page.get_by_text('2 sessions discarded').wait_for()
            assert len(desk.request('inbox')['sessions'])==2
            page.locator('.sidebar button',has_text='Inbox').first.click()
            page.get_by_label('Toggle theme').click()
            page.locator('html[data-theme=dark]').wait_for();screen('midnight')
            page.get_by_label('Toggle theme').click()
            page.locator('html[data-theme=light]').wait_for()
            page.locator('.subject').filter(has_text='#4242').click()
            page.get_by_text('The order may be empty.',exact=True).wait_for()
            everything(page)
            gitops=page.locator('[data-comment="thread:14"]')
            gitops.get_by_text('AI agent',exact=True).wait_for()
            gitops.locator('summary').click();gitops.locator('strong').get_by_text('About the review').wait_for()
            assert gitops.locator('.markdown [style], .markdown .selection-menu, .markdown script').count()==0
            assert not page.evaluate('window.bad');screen('discussion')
            page.get_by_label('Filter comments').select_option(label='To me');assert page.locator('.comment').count()==1
            page.get_by_label('Filter comments').select_option(label='My resolved');page.get_by_text('Consider the other case.').wait_for()
            page.get_by_label('Filter comments').select_option(label='All')
            page.get_by_title('Remove like').click()
            answers=page.locator('.comments [data-comment="thread:12"] .response')
            answers.get_by_text('Unlike Alex’s message').wait_for();click('Approve')
            page.get_by_label('Filter comments').select_option(label='All')
            page.get_by_label('Thread status').first.select_option('fixed')
            answers.get_by_text('Set the discussion to Fixed').wait_for();page.get_by_label('Filter comments').select_option(label='All')
            click('Reply here');page.locator('.composer textarea').fill('Thanks for checking.');click('Save draft')
            page.get_by_text('Thanks for checking.').first.wait_for()
            page.get_by_title('Select vote').click();page.get_by_label('Wait for author').check();click('Send vote')
            page.locator('.review-head button',has_text='Submit review').click()
            page.locator('.submission-list .choice').filter(has_text='Thanks for checking.').get_by_text('Approve',exact=True).click()
            page.get_by_text('Submit 2 approved').wait_for();screen('submission')
            page.locator('.submission-list .choice').filter(has_text='Unlike').locator('input').uncheck();click('Submit 1 approved')
            page.get_by_text('1 submitted to Azure DevOps').wait_for()
            assert remote[0][0]=='vote' and remote[0][1]['vote']=='wait_for_author'
            assert remote[1][0]=='submit' and len(remote[1][1]['ids'])==1
            reply=desk.request('session',url=remote[1][1]['url'])['session']['draft_operations'][remote[1][1]['ids'][0]]
            assert reply['parent_comment_id']==2 and reply['thread_id']==12
            page.locator('.inspector-tabs button',has_text='Details').click();page.get_by_text('available stock',exact=True).wait_for()
            page.get_by_text('Checkout reliability',exact=False).wait_for()
            page.get_by_title('Close PR view').click()
            click('Review history');page.locator('.subject').first.wait_for();screen('history')
            page.locator('.subject').filter(has_text='Orders').first.click()
            page.locator('.monaco-diff-editor').first.wait_for()
            page.get_by_text('Check the return value.',exact=True).wait_for()
            page.get_by_label('Current file reviewed').click()
            # A single file needs no list. It is one click away and shows the same mark.
            assert not page.locator('.explorer').count();click('Show files')
            page.locator('.file-review.done input[aria-label="Reviewed Checkout.cs"]').wait_for()
            screen('diff')
            handle=page.get_by_title('Drag to arrange').first.bounding_box()
            page.mouse.move(handle['x']+4,handle['y']+4);page.mouse.down();page.mouse.move(660,420,steps=8);page.mouse.up()
            page.locator('.notes .tail[d^="M"]').wait_for(state='attached')
            screen('detached');arrange(page,'Reset layout');assert not page.locator('.floating-note').count()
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
            assert page.locator('.preview-pane img').evaluate('async image=>{await image.decode();return image.naturalWidth}')==1
            assert page.locator('.preview-pane input[type=checkbox]').is_disabled()
            page.locator('.preview-pane strong').first.evaluate('''el=>{const r=document.createRange();r.selectNodeContents(el.querySelector('span').firstChild);const sel=window.getSelection();sel.removeAllRanges();sel.addRange(r);el.dispatchEvent(new MouseEvent('mouseup',{bubbles:true}))}''')
            click('Note');page.locator('.composer textarea').fill('Clarify the boundary.');click('Save note')
            page.locator('.paper-pin').first.wait_for();page.locator('.monaco-editor .pin').first.wait_for()
            page.locator('.paper-thread').get_by_label('Show in the text').click();page.locator('.inline-thread').first.wait_for(state='detached')
            assert page.locator('.preview-pane table').count()==1
            assert page.get_by_text('Submit review',exact=False).count()==0
            screen('markdown')
            page.locator('.source-pane .view-lines').first.click()
            page.keyboard.press('Control+Home');page.keyboard.press('Shift+End')
            click('Note');page.locator('.composer textarea').fill('Review the heading.');click('Save note')
            page.locator('.paper-pin').nth(1).wait_for()
            assert 'Checkout policy' in page.evaluate('[...CSS.highlights].filter(([name])=>name.startsWith("current-")).flatMap(([,h])=>Array.from(h,r=>r.toString())).join("")')
            page.locator('.preview-pane strong').last.evaluate('''el=>{const n=el.querySelector('span').firstChild; const r=document.createRange();r.setStart(n,n.data.indexOf('international'));r.setEnd(n,n.data.length);const sel=window.getSelection();sel.removeAllRanges();sel.addRange(r);el.dispatchEvent(new MouseEvent('mouseup',{bubbles:true}))}''')
            click('Note');page.locator('.composer textarea').fill('Unicode anchor.');click('Save note')
            page.get_by_text('Unicode anchor.', exact=True).wait_for()
            page.get_by_role('button',name='Rendered',exact=True).click()
            page.locator('.canvas.preview').wait_for();page.set_viewport_size(dict(width=1010,height=660));screen('compact')
            assert page.evaluate('document.body.scrollWidth<=window.innerWidth')
            page.get_by_title('Close PR view').click()
            # In a small window every heading still stands over its own column.
            click('Review history');page.locator('.records .pr-row').first.wait_for()
            heads,cells=[page.locator(s).first.evaluate('n=>{const at=i=>n.children[i].getBoundingClientRect();return [at(1).left,at(3).left,at(4).left,at(5).right].map(Math.round)}') for s in ('.pr-row.labels','.records .pr-row')]
            assert all(abs(a-b)<4 for a,b in zip(heads,cells)),(heads,cells)
            click('Local files');page.get_by_title('Save for later').first.click();click('Saved')
            page.locator('.subject').first.wait_for()
            page.locator('.sidebar button',has_text='Connections').click()
            page.get_by_text('Missing STUDIO_FAKE_TENANT').wait_for();click('Test');page.get_by_text('2 tools available').wait_for();click('Cancel')
            click('Preferences');click('Startup & paths')
            page.get_by_label('Startup workspace',exact=True).fill('default')
            page.get_by_label('Default comment layout').select_option('sidebar')
            assert page.get_by_label('Default comment order').input_value()=='relevance';page.get_by_label('Default comment order').select_option('severity')
            page.get_by_label('Start with current file only').check()
            page.get_by_label('Reviewer configuration',exact=True).fill('powerreviewer.json')
            page.get_by_label('Research connection catalog',exact=True).fill('../opencode/opencode.jsonc')
            click('+ Add repository');page.get_by_label('Repository key').fill('Commerce');page.get_by_label('Checkout path').fill('../Orders')
            screen('settings');click('Save preferences & studio.json')
            page.locator('dialog').wait_for(state='detached')
            assert json.loads((doc.parent/'PowerReview/studio.json').read_text())['repositories']['Commerce']=='../Orders'
            saved_layout=json.loads((doc.parent/'PowerReview/studio.json').read_text())
            assert saved_layout['comment_layout']=='sidebar' and saved_layout['current_file_only'] and saved_layout['comment_sort']=='severity'
            assert not errors,errors
        except Exception:
            print('Errors:',errors); print(ascii(page.locator('body').inner_text()[-1100:]));screen('failure');raise
        finally: engine.close()


def progress_ui(page,click,screen):
    click('Local files');page.locator('.subject').filter(has_text='Orders').first.click()
    # The file list was opened in the first scenario and is still open.
    page.get_by_text('Changed since v1',exact=True).wait_for()
    page.locator('.ai-status',has_text='Last AI · v1').wait_for()
    page.get_by_label('Review coverage',exact=True).click()
    page.locator('.coverage-body',has_text='No matching run').wait_for()
    page.get_by_title('Close dialog').click()
    assert not page.get_by_label('Current file reviewed').is_checked()
    page.get_by_label('Review progress filter').select_option('Changed')
    screen('changed-file')
    page.get_by_role('button',name='Read it on v1').first.click()
    page.locator('.history-strip',has_text='Base → v1').wait_for()
    page.locator('.modified .focus-strip').first.wait_for()
    assert page.get_by_label('Current file reviewed').is_disabled()
    screen('original-iteration');click('Return to latest')
    click('Compare v1 → v2')
    assert page.get_by_label('Current file reviewed').is_disabled()
    click('Return to latest')
    page.get_by_label('Reviewed Checkout.cs').click()
    page.locator('.rereview').wait_for(state='detached')
    assert page.get_by_label('Current file reviewed').is_checked()


def wait_job(desk, key, timeout=30*PATIENCE):
    deadline=time.monotonic()+timeout
    while time.monotonic()<deadline:
        job=next(j for j in desk.request('queue') if j['id']==key)
        if job['state'] not in ('queued','running'):return job
        time.sleep(.1)
    raise AssertionError('Job did not finish: '+key)


def repository_ui(page,click,screen):
    def row(number):return page.locator('.subject').filter(has_text='#'+str(number))
    def policy(key):return page.get_by_label('Inbox policy for '+key,exact=True)
    row(4569).wait_for()
    assert not row(4242).count() and not row(4567).count()
    filters=page.locator('.feed-meta .tabs button')
    assert filters.first.inner_text().split()==['All','3'] and not filters.filter(has_text='Replies').count()
    # A list opens grouped by repository; any heading sorts it and the choice is kept.
    # Two of these are called Commerce but belong to different projects.
    groups=[' '.join(t.split()) for t in page.locator('.group-head').all_inner_texts()]
    assert sorted(groups)==['Commerce another / team 1','Commerce example / other 1','Orders 1'],groups
    click('My pull requests');row(4568).wait_for()
    click('Saved');row(4242).wait_for()
    click('Review history');row(4242).wait_for()
    page.locator('.sidebar button',has_text='Inbox').first.click()
    click('Manage')
    assert policy('example/team/Commerce').input_value()=='hidden'
    assert policy('example/other/Commerce').input_value()=='all'
    policy('example/team/Commerce').select_option('personal')
    click('Save preferences');page.locator('dialog').wait_for(state='detached')
    row(4567).wait_for();assert not row(4242).count()
    click('Manage');assert policy('example/team/Commerce').input_value()=='personal'
    screen('inbox-repositories')
    policy('example/team/Commerce').select_option('all');click('Save preferences')
    row(4242).wait_for();row(4567).wait_for()
    page.get_by_label('Select visible reviews').check()
    click('Preferences');click('Inbox repositories')
    policy('example/team/Commerce').select_option('hidden')
    page.get_by_label('Search repositories').fill('Inventory')
    click('Hide by name');page.get_by_label('Azure project',exact=True).fill('example/team')
    assert page.get_by_label('Repository name').input_value()=='Inventory'
    page.set_viewport_size(dict(width=950,height=620));screen('hide-by-name')
    click('Hide repository');assert policy('example/team/Inventory').input_value()=='hidden'
    page.get_by_label('Save all tabs').check();click('Save preferences & studio.json')
    row(4242).wait_for(state='detached');assert not row(4567).count()
    assert not page.get_by_text('Review selected',exact=True).count()
    page.reload();row(4569).wait_for();click('Manage')
    assert policy('example/team/Inventory').input_value()=='hidden'
    click('Hide all');policy('example/team/Orders').select_option('all');click('Save preferences')
    row(4570).wait_for(state='detached');assert page.locator('.subject').count()==1
    assert page.locator('.repos button .crop').all_inner_texts()==['Orders']
    click('Open review');page.get_by_placeholder('Paste a link or type #12345').fill('#4242')
    click('Queue instead');page.get_by_text('Run PowerReviewer',exact=True).wait_for();click('Cancel')
    click('Open review');page.get_by_placeholder('Paste a link or type #12345').fill('https://example.visualstudio.com/team/_git/Commerce/pullrequest/4242')
    click('Open pull request');page.get_by_title('Close PR view').click()
    row(4569).wait_for();assert not row(4242).count()


def subscription_ui(page,click,screen):
    def subscription(key):return page.get_by_label('Subscription for '+key,exact=True)
    def policy(key):return page.get_by_label('Inbox policy for '+key,exact=True)
    orders='example/team/Orders'
    inventory='example/other/Inventory'
    click('Manage inbox repositories')
    assert subscription(orders).input_value()=='none' and policy(orders).input_value()=='direct'
    assert subscription('example/team/Commerce').input_value()=='all'
    assert not subscription('example/team/Contracts').count()
    page.locator('tr',has_text='Contracts').get_by_text('Set in powerreview.json').wait_for()
    subscription(orders).select_option('all');click('Cancel')
    click('Manage');assert subscription(orders).input_value()=='none'
    subscription(orders).select_option('all')
    assert policy(orders).input_value()=='direct'
    page.get_by_text('Choose No filter to see all active PRs').wait_for()
    page.get_by_label('Search repositories').fill('Inventory');click('Subscribe by name')
    page.get_by_label('Azure project',exact=True).fill('example/other')
    click('Subscribe');assert subscription(inventory).input_value()=='all'
    page.locator('.repo-options').get_by_role('button',name='Add project').click()
    page.locator('dialog .tabs').get_by_role('button',name='Workspace',exact=True).click();click('Inbox repositories')
    assert subscription(inventory).input_value()=='all' and subscription(orders).input_value()=='all'
    assert not page.locator('.repo-options button',has_text='Add project').count()
    page.get_by_text('2 subscription changes',exact=False).wait_for()
    screen('repository-subscriptions')
    click('Save preferences');page.locator('dialog').wait_for(state='detached')
    page.reload();click('Manage');click('Hide all')
    assert policy(inventory).input_value()=='hidden' and subscription(inventory).input_value()=='all'
    click('Show all');assert policy(inventory).input_value()=='all' and subscription(orders).input_value()=='all'
    subscription(orders).select_option('none');subscription(orders).select_option('all')
    assert not page.locator('dialog .footer [role=status]').count()
    click('Cancel')


def subscribed_pr_ui(page,click,screen):
    page.locator('.subject',has_text='#4569').get_by_text('via subscription').wait_for()
    page.get_by_placeholder('Search reviews').fill('97531')
    click('Manage inbox repositories')
    assert page.get_by_label('Subscription for example/team/Orders',exact=True).input_value()=='all'
    click('Cancel')


def subscription_contract(root,env):
    """Shared discovery rules and workspace filters have independent lifetimes."""
    work=root/'subscription-test';cfg=work/'PowerReview';cfg.mkdir(parents=True)
    file=cfg/'powerreview.json'
    env=dict(env,XDG_DATA_HOME=str(work),XDG_CONFIG_HOME=str(work),STUDIO_TEST_OFFLINE='')
    settings=dict(projects=[],connections=[],theme='light',concurrency=1,refresh_minutes=0)
    def rule(repo,project='team',**extra):
        return dict(organization='example',project=project,repository=repo,scope='all') | extra
    def edit(key,subscribe=True):return dict(key=key,subscribe=subscribe)
    d=Desk(env)
    try:
        d.request('settings',settings=settings)
        assert not file.exists(), 'Saving workspace preferences must not create powerreview.json'
        result=d.request('settings',settings=settings,subscription_changes=[edit('example/team/Commerce')])
        assert result['projects']==['example/team'] and result['subscriptions']==[dict(key='example/team/Commerce',scope='all',editable=True)]
        assert json.loads(file.read_text())==dict(discovery=dict(repositories=[rule('Commerce')]))
        assert d.request('inbox')['available_repositories']==['example/team/Commerce']
    finally:d.close()

    server='https://server.example.test/tfs/collection'
    custom=[rule('Contracts',scope='paths',paths=['/models/**']),rule('Legacy',enabled=False),
            rule('Release',target_branches=['release/**']),rule('NoDrafts',include_drafts=False)]
    shared=dict(git=dict(strategy='Worktree'),providers=dict(azdo=dict(profiles=[dict(organization=server)])),
        auth=dict(azdo=dict(method='pat',pat_env_var='STUDIO_TEST_OFFLINE')),unrelated={'keep':['exact',2]},
        discovery=dict(query_strategy='targeted',activity_budget=7,repositories=[rule('Commerce'),*custom]))
    file.write_text(json.dumps(shared));original=file.read_bytes()
    settings.update(projects=['example/team'],inbox_repositories=dict(policies={'example/team/Orders':'direct'}))
    d=Desk(env)
    try:
        info=d.request('settings',settings=settings)
        assert Path(info['subscription_file'])==file and file.read_bytes()==original
        assert all(not item['editable'] for item in info['subscriptions'][1:])
        assert '/models/**' not in json.dumps(info) and 'STUDIO_TEST_OFFLINE' not in json.dumps(info)
        for invalid in [[edit('example/team/'+r['repository'],False)] for r in custom]+[
                [edit('org/repo')],[edit('org/p/Repo'),edit('ORG/P/REPO')],[edit('https://unknown/tfs/team/Test')]]:
            try:d.request('settings',settings=settings,subscription_changes=invalid);assert False,invalid
            except ValueError:pass
            assert file.read_bytes()==original
        if '--browser' in sys.argv:browser(d,None,None,CAPTURES,scenario=subscription_ui)
        else:d.request('settings',settings=dict(settings,projects=['example/team','example/other']),
            subscription_changes=[edit('example/team/Orders'),edit('example/other/Inventory')])
        shared['discovery']['repositories'] += [rule('Orders'),rule('Inventory','other')]
        assert json.loads(file.read_text())==shared
        assert d.request('init')['settings']['projects']==['example/team','example/other']
        assert 'subscriptions' not in json.loads((cfg/'studio/preferences.json').read_text()) and not (cfg/'studio.json').exists()
    finally:d.close()
    d=Desk(env)
    try:
        assert len(d.request('init')['subscriptions'])==len(custom)+3
        # A different editor's unrelated changes survive. A competing subscription edit needs a reload.
        shared['unrelated']['keep'].append(3);file.write_text(json.dumps(shared))
        d.request('settings',settings=settings,subscription_changes=[edit('EXAMPLE/team/COMMERCE',False),edit(server+'/team/Build')])
        shared['discovery']['repositories'].pop(0)
        shared['discovery']['repositories'].append(rule('Build',organization=server))
        assert json.loads(file.read_text())==shared
        shared['discovery']['repositories'].append(rule('External'));file.write_text(json.dumps(shared))
        try:d.request('settings',settings=settings,subscription_changes=[edit('example/team/Orders',False)]);assert False
        except ValueError as e:assert 'changed' in str(e)
        assert json.loads(file.read_text())==shared
        assert d.request('init')['subscriptions'][-1]['key']=='example/team/External'
    finally:d.close()


def dismissal_ui(page,click,screen):
    def row(number):return page.locator('.pr-row').filter(has_text='#'+str(number))
    row(4242).get_by_title('Dismiss from inbox',exact=False).click()
    row(4242).wait_for(state='detached')
    row(4567).locator('input').check();row(4569).locator('input').check();click('Dismiss from inbox')
    row(4569).wait_for(state='detached');assert page.locator('.subject').count()==2
    page.reload();row(4570).wait_for();assert not row(4242).count() and not row(4567).count()
    click('Saved');row(4242).wait_for()
    page.locator('.sidebar button',has_text='Dismissed').click()
    row(4567).wait_for();assert page.locator('.subject').count()==3
    screen('dismissed');row(4242).get_by_title('Restore to inbox').click()
    row(4242).wait_for(state='detached')
    page.locator('.sidebar button',has_text='Inbox').first.click()
    row(4242).wait_for();assert not row(4569).count()


def inbox_contract(root,env):
    """Exercise a real workspace, saved session and cached Azure discovery, offline."""
    work=root/'inbox-test';cfg=work/'PowerReview';studio=cfg/'studio'
    for folder in [studio,cfg/'sessions',cfg/'discovery']:folder.mkdir(parents=True)
    shutil.copy(root/'PowerReview/sessions/azdo_example_team_commerce_4242.json',cfg/'sessions')
    shutil.copy(root/'PowerReview/powerreviewer.json',cfg)
    env=dict(env,XDG_DATA_HOME=str(work),XDG_CONFIG_HOME=str(work),STUDIO_TEST_OFFLINE='')
    (cfg/'powerreview.json').write_text(json.dumps(dict(auth=dict(azdo=dict(method='pat',pat_env_var='STUDIO_TEST_OFFLINE')))))
    projects=['example/team','example/other','another/team']
    legacy=dict(projects=projects,connections=[],theme='dark',concurrency=1,refresh_minutes=0)
    (studio/'preferences.json').write_text(json.dumps(legacy))
    (cfg/'studio.json').write_text(json.dumps(dict(inbox_repositories=dict(exclude=[' EXAMPLE/team/COMMERCE ','example/team/Commerce']),repositories={'Commerce':'../../Orders'})))
    counts={}
    def pr(number,repo,scope=projects[0],reasons=('team',),unread=0):
        org,project=scope.split('/')
        url=f'https://dev.azure.com/{scope}/_git/{repo}/pullrequest/{number}'
        counts[url]=dict(commit='abc',count=7)
        return dict(Url=url,Organization=org,Project=project,Repository=repo,Id=number,Title=f'Review {repo} in {project}',Author='Alex',
            Created='2026-10-15T15:00:00Z',MyId='me',Reasons=reasons,Unread=unread,Commit='abc')
    items=[pr(4567,'Commerce',reasons=['assigned','mentioned','required','rereview'],unread=5),pr(4568,'Commerce',reasons=['mine']),
           pr(4569,'Orders'),pr(4570,'Commerce',projects[1]),pr(4571,'Commerce',projects[2])]
    old=dict(ThreadId=12,CommentId=1,At='2020-10-01T00:00:00Z',Author='Alex',Url=items[0]['Url'])
    items[0]['Mentions']=[old]
    db=cfg/'discovery/inbox.db'
    with sqlite3.connect(db) as con:
        con.execute('CREATE TABLE projects(channel,org COLLATE NOCASE,project COLLATE NOCASE,owner,version,snapshot,PRIMARY KEY(channel,org,project))')
        for scope in projects:
            org,project=scope.split('/')
            snap=dict(Organization=org,Project=project,Owner='me',Version=1,Items={r['Id']:r for r in items if (r['Organization'],r['Project'])==(org,project)})
            con.execute('INSERT INTO projects VALUES(?,?,?,?,?,?)',('default',org,project,'me',1,json.dumps(snap)))
    con.close()
    (studio/'iteration-counts.json').write_text(json.dumps(counts))
    url='https://dev.azure.com/example/team/_git/Commerce/pullrequest/4242'
    d=Desk(env)
    try:
        settings=d.request('init')['settings']
        assert settings['inbox_repositories']=={'exclude':['EXAMPLE/team/COMMERCE']}
        assert settings['discussion_seconds']==settings['metadata_seconds']==0
        # A first subscription must not replace the project inferred from the saved review.
        extra='example/other/NewRepo'
        info=d.request('settings',settings=dict(settings,projects=[]),subscription_changes=[dict(key=extra,subscribe=True)])
        assert set(info['projects'])=={'example/team','example/other'}
        d.request('settings',settings=settings,subscription_changes=[dict(key=extra,subscribe=False)])
        def filter_repo(mode,unknown=False):
            rules=dict(policies={'example/team/Orders':mode}, include_unknown=unknown)
            d.request('settings',settings=dict(legacy,inbox_repositories=rules))
            return any(i['id']==4569 for i in d.request('inbox')['items'])
        assert not filter_repo('direct'), 'Team assignment alone is not a direct request'
        def assignment(origin,reasons=None):
            with sqlite3.connect(db) as con:
                snap=json.loads(con.execute('SELECT snapshot FROM projects WHERE org="example" AND project="team"').fetchone()[0])
                snap['Items']['4569'].update(ReviewerOrigin=origin,Reasons=reasons or (['team'] if not origin else ['assigned']))
                con.execute('UPDATE projects SET snapshot=? WHERE org="example" AND project="team"',(json.dumps(snap),))
            con.close()
        assignment('automatic');assert filter_repo('direct') and not filter_repo('personal',True)
        assignment('unknown');assert not filter_repo('personal') and filter_repo('personal',True)
        assignment('manual');assert filter_repo('personal') and not filter_repo('mentions')
        # Dropping the subscription should hide a cached repository-only PR immediately, even offline.
        assignment(None,['repository'])
        for subscribed in (True,False):
            d.request('settings',settings=settings,subscription_changes=[dict(key='example/team/Orders',subscribe=subscribed)])
            assert any(i['id']==4569 for i in d.request('inbox')['items'])==subscribed
            if subscribed and '--browser' in sys.argv:browser(d,url,None,CAPTURES,scenario=subscribed_pr_ui)
        assignment('manual',['assigned','repository']);assert filter_repo('direct')
        assignment(None);d.request('settings',settings=settings)
        assert d.request('resolve',reference='#4242')==url and d.request('open',url=url)['session']['pull_request']['id']==4242
        d.request('save',url=url,value=True)
        for refresh in (False,True):
            feed=d.request('inbox',refresh=refresh)
            assert {i['id'] for i in feed['items']}=={4568,4569,4570,4571},feed['warnings']
            assert len(feed['available_repositories'])==4 and len(feed['iterations'])==3
            assert len(feed['sessions'])==1 and feed['visits'][url]['saved']
            if refresh:assert all(i['stale'] for i in feed['items'])
        for invalid in [dict(exclude=['Commerce']),dict(include=[],exclude=[])]:
            try:d.request('settings',settings=dict(legacy,inbox_repositories=invalid));assert False
            except ValueError as e:assert 'inbox' in str(e).lower()
        d.request('settings',settings=dict(legacy,inbox_repositories=dict(include=[])))
        assert not d.request('inbox_iterations')
        assert [i['id'] for i in d.request('inbox')['items']]==[4568]
        d.request('settings',settings=settings)
        if '--browser' in sys.argv:
            browser(d,url,None,CAPTURES,scenario=repository_ui)
            defaults=json.loads((cfg/'studio.json').read_text())
            assert defaults['repositories']=={'Commerce':'../../Orders'}
            assert defaults['inbox_repositories']==dict(exclude=['example/team/Commerce','example/team/Inventory'])
        else:d.request('settings',settings=dict(legacy,inbox_repositories=dict(include=['example/team/Orders'])))
    finally:d.close()
    d=Desk(env)
    try:
        assert d.request('init')['settings']['inbox_repositories']==dict(include=['example/team/Orders'])
        assert {i['id'] for i in d.request('inbox')['items']}=={4568,4569}
        d.request('settings',settings=dict(legacy,inbox_repositories=dict(exclude=[])))
        assert len(d.request('inbox')['items'])==5
        if '--browser' in sys.argv:browser(d,url,None,CAPTURES,scenario=dismissal_ui)
        else:d.request('dismiss',urls=[items[0]['Url'],items[2]['Url']])
    finally:d.close()
    d=Desk(env)
    try:
        def discover(number,**updates):
            with sqlite3.connect(db) as con:
                snap=json.loads(con.execute('SELECT snapshot FROM projects WHERE org="example" AND project="team"').fetchone()[0])
                snap['Items'][str(number)].update(updates)
                con.execute('UPDATE projects SET snapshot=? WHERE org="example" AND project="team"',(json.dumps(snap),))
            con.close()
            return {r['id'] for r in d.request('inbox')['dismissed']}
        assert len(d.request('inbox',refresh=True)['dismissed'])==2
        assert {i['id'] for i in d.request('inbox')['items']}=={4568,4570,4571}
        # An edit to an old mention, the existing assignment and ordinary replies don't bring it back.
        later='2099-01-01T00:00:00Z'
        assert discover(4567,ObservedAt=later,Mentions=[dict(old,At=later)],Commit='new',Unread=8)=={4567,4569}
        assert discover(4569,ObservedAt=later,Reasons=['team','required','replies'])=={4567,4569}
        assert discover(4569,Reasons=['assigned'],Stale=True)=={4567,4569}
        assert discover(4569,Stale=False)=={4567}
        assert not discover(4567,Mentions=[old,dict(old,CommentId=2,At=later)])
        d.request('dismiss',urls=[items[0]['Url']])
        assert discover(4567,Reasons=['team'],Mentions=[])=={4567}
        assert not discover(4567,ObservedAt='2099-01-02T00:00:00Z',Reasons=['assigned'])
        assert d.request('open',url=url)['saved']
        # Pin the disposable Azure comparison via the same path as a discussion.
        snapshot=d.request('chat',url=url,topic='review',question='Check the condition')[-1]['source']
        assert not d.request('queue'), 'A chat should not be listed as a review'
    finally:d.close()
    external_review_contract(work,env,url,snapshot)


def external_review_contract(work,env,url,snapshot):
    # No Studio process exists when the CLI executes. The fixture profile uses a
    # local test worker and the pinned snapshot instead of an Azure refresh.
    cli=['dotnet',str(DLL.with_name('PowerReviewer.dll'))]
    def invoke(*args):
        result=subprocess.run([*cli,*args,'--workspace','default'],cwd=work,env=env,capture_output=True,text=True,encoding='utf-8',timeout=30*PATIENCE)
        assert result.returncode==0,result.stderr
        return json.loads(result.stdout)
    args=[url,'--snapshot',snapshot,'--independent','--quiet']
    invoke('plan',*args)
    report=invoke('review',*args)
    run=report['run_id']
    def review_ui(page,click,screen):
        page.locator('.queue-counter.ready',has_text='1 AI result ready').wait_for()
        assert '#4242' in page.locator('.subject').first.inner_text()
        assert page.locator('.pr-row.awaiting').count()==1
        screen('ai-ready')
        page.locator('.feed-meta button',has_text='AI ready').click()
        assert page.locator('.subject').count()==1
        page.get_by_title('View AI results').click()
        page.get_by_text('Avoid the second pass',exact=True).first.wait_for()
        assert page.get_by_label('Review run',exact=True).input_value()==run
        screen('ai-report');page.get_by_title('Close PR view').click()
        page.locator('.sidebar button',has_text='AI reviews').click()
        page.locator('.job').get_by_text('Open PR',exact=True).wait_for();screen('external-queue')
        assert not page.locator('.job').get_by_text('Cancel',exact=True).count()
        click('Open PR');page.get_by_title('Close PR view').click()
        page.locator('.job .job-state').click();page.locator('dialog').get_by_text('Open PR',exact=True).wait_for()
        screen('external-details');page.locator('dialog').get_by_text('Open PR',exact=True).click()
        page.get_by_title('Close PR view').click()
        page.set_viewport_size(dict(width=950,height=620));screen('compact-queue')
        click('View results');page.locator('.agent-header').wait_for()
        assert page.get_by_label('Review run',exact=True).input_value()==run
        page.locator('.queue-counter.ready').wait_for(state='detached')
        assert not page.locator('.report-attention').count()
        page.get_by_title('Close PR view').click()
    d=Desk(env)
    try:
        job,=d.request('queue')
        assert job['external'] and job['run']==run and job['ready'] and job['state']=='complete',job
        assert job['activity']==report['summary'] and job['assignment']['address']==url and job['progress']['agents']>0
        assert d.request('report',url=url,id=run)['report']['run_id']==run
        if '--browser' in sys.argv:browser(d,url,None,CAPTURES,scenario=review_ui)
        else:d.request('review_seen',id=run)
    finally:d.close()
    # A finished review is summed up once. Later starts never go through its events again.
    events=next(work.glob(f'**/runs/{run}/events'));events.rename(events.with_name('read'))
    d=Desk(env)
    try:
        again=d.request('queue')[0]
        assert not again['ready'] and again['progress']==job['progress'] and again['started']==job['started'] and again['ended']==job['ended'],(again,job)
        events.with_name('read').rename(events)
        (work/'block').touch()
        p=subprocess.Popen([*cli,'review',*args],env=dict(env,STUDIO_RECOVERY_TEST=str(work)),cwd=work,
                           stdout=subprocess.PIPE,stderr=subprocess.PIPE,text=True,encoding='utf-8')
        try:
            live=json.loads(p.stderr.readline())['run_id']
            assert live!=run
            job=d.request('queue')[0]
            assert job['run']==live and job['state']=='running' and not job['ready'],job
            invoke('cancel',live)
            p.communicate(timeout=15*PATIENCE)
            assert d.request('queue')[0]['state']=='cancelled'
        finally:
            if p.poll() is None:p.kill();p.wait()
            (work/'block').unlink()
        invoke('resume',live,'--quiet')
        jobs=d.request('queue')
        assert len(jobs)==2 and jobs[0]['state']=='complete' and jobs[0]['ready'] and not jobs[1]['ready']
        assert jobs[0]['attempt']==2
        assert not (work/'PowerReview/studio/queue.json').exists()
        if '--browser' in sys.argv:
            # Exercise the decision UI with separate local actions. The real
            # harness-to-session handoff is checked by PersonalThreadTests.
            def stage(action,**options):
                revision=d.request('session',url=url)['session']['revision']
                return d.request('draft',url=url,revision=revision,thread=13,action=action,**options)['id']
            reopen=stage('state',status='active')
            reply=stage('reply',body='Proposed reply from follow-up')
            path=work/'PowerReview/powerreviewer/runs'/live/'report.json'
            synthetic=json.loads(path.read_text(encoding='utf8'))
            version=d.request('session',url=url)['thread_versions']['13']
            decision=dict(thread_id=13,thread_version=version,thread_state='WontFix',original_iteration=1,
                subject='Consider the other case.',outcome='still_applies',confidence=.94,reason='Missing guard.',
                location=dict(resource='Checkout.cs',start=6,end=6,aspect='right'),evidence=['p1'],action='reopen',
                reply='Proposed reply from follow-up',target_comment=None)
            synthetic.update(thread_reviews=[decision],limitations=['verify:f4: Agent call limit reached (64).'],
                drafts=[dict(finding='thread:13:decision',reply_to='thread:13',thread_action='reopen',body='Missing guard.'),
                        dict(finding='thread:13:reply',reply_to='thread:13',thread_action='reply',body=decision['reply'])],
                receipt=dict(draft_ids=[reopen,reply],assessment_id=live))
            path.write_text(json.dumps(synthetic),encoding='utf8')
    finally:d.close()
    if '--browser' in sys.argv:
        d=Desk(env)
        try:browser(d,url,None,CAPTURES,scenario=decision_ui)
        finally:d.close()


def decision_ui(page,click,screen):
    page.locator('.queue-counter.ready').wait_for()
    page.get_by_title('View AI results').click()
    page.get_by_text('Closed in Azure · concern remains',exact=True).wait_for()
    # A prior complete review and a newer partial review cover this same version.
    page.locator('.ai-status',has_text='AI reviewed · Latest run partial').wait_for()
    page.locator('.inspector-tabs button',has_text='Discuss').click()
    everything(page)
    check=page.locator('.comment[data-comment="thread:13"] .thread-check')
    check.locator('summary').click();assert 'Missing guard.' in check.inner_text()
    assert 'Thread changed' not in check.inner_text()
    page.locator('.inspector-tabs button',has_text='Agent').click()
    page.locator('.limit-reason').get_by_text('Partial review',exact=True).wait_for()
    page.locator('.limit-reason summary').click()
    assert 'Agent call limit reached (64)' in page.locator('.limit-reason').inner_text()
    assert 'v1' in page.get_by_label('Review run',exact=True).locator('option:checked').inner_text()
    screen('follow-up')
    click('Approve reopen');page.get_by_text('Unapprove reopen',exact=True).wait_for()
    page.locator('.thread-verdict').get_by_text('Discard',exact=True).click()
    page.locator('.thread-verdict').get_by_text('Discarded').wait_for()
    page.locator('.review-head button',has_text='Submit review').click()
    proposed=page.locator('.submission-list .choice').filter(has_text='Set thread #13 to Active')
    assert proposed.locator('input').is_checked()
    assert not page.locator('.submission-list').get_by_text('Proposed reply from follow-up').count()
    page.get_by_title('Close dialog').click()


def recovery_contract(root, env):
    work=root/'resume-test';work.mkdir()
    cfg=work/'PowerReview';cfg.mkdir()
    (cfg/'studio.json').write_text(json.dumps(dict(refresh_minutes=0,connections=[])))
    profile=dict(agents={'default':dict(runtime='test',effort='xhigh')},
                 processes={'test':[sys.executable,str(Path(__file__).resolve()),'--agent']})
    config=cfg/'powerreviewer.json'
    def configure(value):config.write_text(json.dumps(dict(profiles={'default':value})))
    configure({**profile,'budget':dict(max_agents=64,max_tools=128)})
    env=dict(env,XDG_DATA_HOME=str(work),XDG_CONFIG_HOME=str(work),STUDIO_RECOVERY_TEST=str(work))
    doc=work/'Resume.md';original='# First\nRead the source\n\n# Second\nCheck results.\n'
    doc.write_text(original)
    d=Desk(env)
    try:
        info=d.request('init');defaults=next(p for p in info['profiles'] if p['name']=='default')
        assert (defaults['model'],defaults['effort'],defaults['seconds'],defaults['agent_seconds'])==('gpt-6.3-astra','xhigh',7200,2400)
        address=d.request('document',path=str(doc))['address']
        (work/'block').touch()
        queued=d.request('enqueue',assignment=dict(address=address,title='Check the guide',mode='report',seconds=4,agent_seconds=1200))
        key=queued['id'];first=wait_job(d,key)
        assert first['state']=='timed_out' and first['progress']['completed']==1,first
        assert first['seconds']==4 and first['progress']['restored']==0
        (work/'block').unlink()
    finally:d.close()
    configure({**profile,'agents':{'default':dict(runtime='test',model='different-model')}})
    d=Desk(env)
    try:
        assert not d.request('recovery',id=key)['available']
        try:d.request('resume',id=key);assert False
        except ValueError as e:assert 'settings' in str(e)
    finally:d.close()
    # After a timeout people raise every limit they can find. The saved steps must
    # survive that. Call allowances still belong to the original run.
    configure({**profile,'budget':dict(max_agents=512,max_tools=1024,seconds=7200,agent_seconds=2400,parallelism=5)})
    d=Desk(env)
    try:
        doc.write_text('Changed');d.request('refresh',url=address)
        assert not d.request('recovery',id=key)['available']
        doc.write_text(original);d.request('refresh',url=address)
        saved=d.request('recovery',id=key)
        assert saved['available'] and saved['checkpoints']==2 and saved['seconds']==7200 and saved['agent_seconds']==2400,saved
        if '--browser' in sys.argv:browser(d,address,doc,CAPTURES,recovery=True)
        else:d.request('resume',id=key)
        second=wait_job(d,key)
        assert second['state']=='complete' and second['attempt']==2 and second['run']==first['run'],second
        assert second['progress']['restored']==2 and second['seconds']==7200 and second['agent_seconds']==2400,second
        assert (second['max_agents'],second['max_tools'])==(64,128)
        assert len(d.request('runs',url=address))==1
        calls=(work/'calls.txt').read_text().splitlines()
        assert calls.count('plan')==calls.count('slice-1')==1 and calls.count('whole')==2,calls
        try:d.request('resume',id=key);assert False
        except ValueError:pass
        (work/'unavailable').touch()
        interrupted=d.request('enqueue',assignment=dict(address=address,title='Transient failure',mode='report'))
        failed=wait_job(d,interrupted['id'])
        assert failed['state']=='failed' and d.request('recovery',id=interrupted['id'])['available'],failed
        (work/'unavailable').unlink()
        d.request('resume',id=interrupted['id'],seconds=8000,agent_seconds=1600)
        recovered=wait_job(d,interrupted['id'])
        assert recovered['state']=='complete' and recovered['progress']['restored']==2,recovered
        assert recovered['run']==failed['run'] and recovered['seconds']==8000 and recovered['agent_seconds']==1600
        # A run is on disk before the queue knows its ID. It must never show up twice.
        for i in range(6):
            started=d.request('enqueue',assignment=dict(address=address,title=f'Quick {i}',mode='independent'))
            while True:
                rows=d.request('queue')
                assert not any(r['external'] for r in rows),[(r['id'],r['state'],r['run'],r['started']) for r in rows]
                if next(r for r in rows if r['id']==started['id'])['state'] not in ('queued','running'):break
    finally:d.close()


def connector_contract(root,env):
    work=root/'connector checks';cfg=work/'PowerReview';cfg.mkdir(parents=True)
    (cfg/'studio.json').write_text(json.dumps(dict(refresh_minutes=0,connections=[])))
    (work/'opencode').mkdir()
    def local(behavior,**overrides):
        server=dict(type='local',command=[sys.executable,str(Path(__file__).resolve()),'--mcp'],protocol='legacy',
                    cwd='{env:XDG_CONFIG_HOME}/opencode',environment={'STUDIO_MCP_FIXTURE':behavior,'STUDIO_EXPECT_MCP_CWD':'1'})
        return {**server,**overrides}
    servers={'enghub':local('unresponsive',timeout=dict(catalog=300)), 'teams':local('empty'),
             'me':local('restricted'), 'calendar':local('signin'), 'mail':local('empty',cwd='{env:XDG_CONFIG_HOME}/absent')}
    (work/'opencode/opencode.jsonc').write_text(json.dumps(dict(mcp=dict(timeout=dict(catalog=3500),servers=servers))))
    d=Desk(dict(env,XDG_CONFIG_HOME=str(work),XDG_DATA_HOME=str(work)))
    try:
        limits={c['name']:c['catalog_milliseconds'] for c in d.request('init')['sources']}
        assert limits['enghub']==300 and limits['teams']==3500
        for name,expected in [('mail','mail.cwd'),('enghub','listing tools timed out'),('teams','returned no tools'),('me','read-only research'),('calendar','sign-in challenge')]:
            result=d.request('connect',id=name)
            assert not result['connected'] and expected in result['reason'],result
            assert 'private server output' not in result['reason']
    finally:d.close()
    # Only a trusted single-backend, public-client registration can become a
    # native Mofta7 source. Never start a local proxy or open a login in this test.
    definition=dict(type='local',cwd='{env:XDG_CONFIG_HOME}/opencode',
                    command=['dnx','McpProxy@1.22.0','--yes','--','--config','enghub.mcp-proxy.json'])
    (cfg/'connections.json').write_text(json.dumps(dict(mcp=dict(servers={'enghub':definition}))))
    backend=dict(type='http',url='https://mcp.eng.ms/',auth=dict(type='InteractiveBrowser',deferConnection=True,
        azureAd=dict(clientId='${STUDIO_FAKE_CLIENT}',tenantId='${STUDIO_FAKE_TENANT}',redirectUri='http://localhost',scopes=['api://unavailable/read'])))
    for extra in ({}, {'filters':['restricted']}):
        (work/'opencode/enghub.mcp-proxy.json').write_text(json.dumps(dict(mcp=dict(enghub={**backend,**extra}))))
        d=Desk(dict(env,XDG_CONFIG_HOME=str(work),XDG_DATA_HOME=str(work)))
        try:
            info=d.request('init');source,=info['sources']
            assert Path(info['open_code_file'])==cfg/'connections.json'
            assert source['requires_sign_in']==(not extra), source
            if not extra:assert source['missing'] in ('STUDIO_FAKE_CLIENT','STUDIO_FAKE_TENANT')
        finally:d.close()


def main():
    CAPTURES.mkdir(exist_ok=True,parents=True)
    with tempfile.TemporaryDirectory() as tmp:
        root=Path(tmp); cfg=root/'PowerReview';cfg.mkdir()
        (cfg/'studio.json').write_text(json.dumps({'concurrency':1,'refresh_minutes':0,'connections':['zakira-replay','calendar']}))
        server = dict(type='local', command=[sys.executable, str(Path(__file__).resolve()), '--mcp'])
        if os.name == 'nt':
            # Same Windows launch shape as dnx.cmd on a desktop with a long PATH.
            tools = root / 'Local tools'
            tools.mkdir()
            (tools/'studio-fixture.cmd').write_text(f'@"{sys.executable}" "{Path(__file__).resolve()}" --mcp\n')
            server = dict(type='local', command=['studio-fixture'],
                          environment={'PATH': str(tools) + ';' + 'C:\\long-test-path;' * 520})
        server.update(cwd='{env:XDG_CONFIG_HOME}/opencode')
        server.setdefault('environment',{})['STUDIO_EXPECT_MCP_CWD']='true'
        settings = dict(mcp=dict(servers={'zakira-replay':server, 'calendar':dict(type='remote', disabled=True,
                        url='https://example.org/{env:STUDIO_FAKE_TENANT}/calendar', oauth={}), 'other':server}))
        (root/'opencode').mkdir()
        (root/'opencode/opencode.jsonc').write_text('// test configuration\n'+json.dumps(settings))
        profile=dict(agents={'default':dict(runtime='test')},processes={'test':[sys.executable,str(Path(__file__).resolve()),'--agent']})
        short={**profile,'budget':dict(seconds=4500,agent_seconds=720,parallelism=2)}
        (cfg/'powerreviewer.json').write_text(json.dumps(dict(profiles=dict(default=profile,short=short),
            timeouts=dict(connection_check_seconds=10,model_discovery_seconds=8,mcp_catalog_seconds=25,experiment_seconds=90))))
        env=dict(os.environ,XDG_CONFIG_HOME=tmp,XDG_DATA_HOME=tmp)
        for var in ['POWERREVIEW_STUDIO_CONFIG','POWERREVIEW_WORKSPACE','POWERREVIEWER_OPENCODE_CONFIG','STUDIO_TEST_VIDEO','STUDIO_FAKE_TENANT']: env.pop(var,None)
        (root/'review.png').write_bytes(base64.b64decode(DOT))
        document=root/'Checkout policy.md'
        document.write_text('# Checkout policy\n\nOrders must include **at least one item** to enter checkout.\n\n## Handling quantities\n\n| Case | Expected |\n|---|---|\n| Empty | Reject |\n| 1 to 100 | Accept |\n\n> The shipping address is optional for digital products.\n\n```cs\nreturn order.Items.Any();\n```\n',encoding='utf-8')
        with document.open('a',encoding='utf-8') as stream:
            stream.write('\n![Review figure](review.png)\n\nPlease **check 😄 international** orders.\n\n- [x] Completed\n\n[Guide](https://example.org/docs)\n')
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
            defaults=next(p for p in init['profiles'] if p['name']=='default')
            assert (defaults['max_agents'],defaults['max_tools'],defaults['parallelism'])==(256,512,3)
            assert 'calendar: Set STUDIO_FAKE_TENANT first.' in d.request('connection_checks')
            assert len(init['sources'])==2
            connected=d.request('connect',id='zakira-replay')
            assert set(connected['tools'])=={'info','frames'},connected
            assert d.request('connect',id='calendar')['reason']=='Set STUDIO_FAKE_TENANT first.'
            url=d.request('local',path=str(repo),mode='staged');view=d.request('open',url=url)
            s=view['session'];assert not view['capabilities']['remote']
            hosted=seed_azure(s,cfg/'sessions')
            assert d.request('resolve',reference='https://example.visualstudio.com/team/_git/Commerce/pullrequest/4242?discussionId=12')==hosted
            assert d.request('resolve',reference='#4242')==hosted
            origin=d.request('draft',url=url,action='create',revision=s['revision'],file='Checkout.cs',start=6,end=6,side='right',body='Check the return value.',commit=s['iteration']['source_commit'])
            try:d.request('draft',url=url,action='approve',id=origin['id'],revision=s['revision']);assert False
            except ValueError:pass
            if '--browser' in sys.argv: browser(d,url,document,CAPTURES)
            doc=d.request('document',path=str(document));other=d.request('open',url=doc['address']);assert other['document']
            if '--browser' in sys.argv:
                note=next(n for n in other['session']['draft_operations'].values() if n['body']=='Clarify the boundary.')
                assert note['line_start']==3 and note['col_start']==23,note
                unicode=next(n for n in other['session']['draft_operations'].values() if n['body']=='Unicode anchor.')
                assert unicode['col_start']==len('Please **check 😄 '.encode('utf-8'))+1,unicode
            addr=doc['address']
            asset=d.request('image',url=addr,file=document.name,version=doc['version'],source='review.png')
            assert asset=='data:image/png;base64,'+DOT
            for path in ['../review.png', 'file:other.png', '%2e%2e/file.png']:
                try:d.request('image',url=addr,file=document.name,version=doc['version'],source=path);assert False
                except ValueError:pass
            for op in ['vote','preview','submit']:
                try:d.request(op,url=addr,ids=['op'],revision=0,vote='approve');assert False
                except ValueError as exc: assert 'active Azure' in str(exc)
            context=d.request('chat',url=addr,topic='selection',question='Verify context',text='at least one item',
                              selection=dict(resource=document.name,start=3,end=3,aspect='right'))[-1]
            assert context['text']=='Correct context'
            delegated=d.request('chat',url=addr,topic='selection',question='Ask the team')[-1]
            assert delegated['answer']['contributors']==['ask','tests','performance']
            media=d.request('chat',url=addr,topic='review',question='Check recording')[-1]
            assert media['answer']['citations'],media['text']
            saved=d.request('evidence',url=addr,id=media['run'],evidence=media['answer']['citations'][0]['evidence'])['evidence'][0]['result']
            assert saved['private'] and saved['assets'][0]['data']==DOT and saved['assets'][1]['url']=='https://example.org/video'
            sample=d.request('chat',url=addr,topic='review',question='Run sample')[-1]
            assert sample['text'].strip()=='42' and sample['answer']['citations'][0]['label']=='C# check',sample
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
            assert all('calendar: Set STUDIO_FAKE_TENANT first.' in j['warnings'] for j in jobs)
            assert all(j['progress']['completed']==j['progress']['planned'] for j in jobs)
            assert len(d.request('runs',url=doc['address']))==1
            ops=d.request('session',url=url)['session']['draft_operations'];assert any(draft['author']=='ai' for draft in ops.values())
            key=next(key for key,v in ops.items() if v['author']=='ai')
            run=d.request('runs',url=url)[0]
            finding=next(k for k,v in run['origins'].items() if v['draft']==key)
            assert run['origins'][finding]['roles']==['whole']
            why=d.request('chat',url=url,topic=key,question='Explain the original finding',run=run['id'],agent='origin')[-1]
            assert why['text']=='Responding as whole'
            issue=d.request('evidence',url=url,id=run['id'],finding=finding)['issue']['concern']
            assert len(issue['citations'])==1 and issue['exhibits'][0]['title']=='Operations'
            if '--browser' in sys.argv:assert ops[origin['id']]['original_body']=='Check the return value.'
            d.request('save',url=url,value=True)
        finally:d.close()
        d=Desk(env)
        try:
            assert d.request('session',url=url)['saved']
            assert len(d.request('queue'))==2
            if '--browser' in sys.argv:
                browser(d,url,document,CAPTURES,after=True)
                deadline=time.time()+25
                while time.time()<deadline:
                    latest=d.request('queue')[0]
                    if latest['state']=='complete':break
                    assert latest['state'] not in ['cancelled','failed'],latest
                    time.sleep(.15)
                else:raise AssertionError(latest)
                assert latest['assignment']['agent']=='performance' and latest['assignment']['depth']=='deep'
            settings=d.request('init')['settings']
            d.request('settings', settings={**settings,'concurrency':2})
            jobs=[d.request('enqueue',assignment=dict(address=a,title='Concurrent',mode='report')) for a in (url,doc['address'])]
            live=d.request('queue')
            assert len([j for j in live if j['state']=='running'])==2,live
            waiting=d.request('enqueue',assignment=dict(address=url,title='Same review',mode='report',strategy='whole_only'))
            assert next(j for j in d.request('queue') if j['id']==waiting['id'])['state']=='queued'
            d.request('cancel',id=waiting['id'])
            deadline=time.time()+35
            while time.time()<deadline:
                states={j['id']:j['state'] for j in d.request('queue')}
                assert states[waiting['id']]=='cancelled'
                if all(states[j['id']]=='complete' for j in jobs):break
                assert 'failed' not in states.values(),states
                time.sleep(.15)
            else:raise AssertionError(states)
            src.write_text(src.read_text().replace('Count() > 0','Count() != 0'))
            git('add','.')
            before=d.request('session',url=url)
            if '--browser' not in sys.argv:d.request('reviewed',url=url,file='Checkout.cs',value=True,comparison=before['comparison'])
            assert 'Checkout.cs' in d.request('session',url=url)['session']['review']['reviewed_files']
            current=d.request('refresh',url=url)['session']
            assert current['iteration']['id']==2
            assert current['review']['reviewed_files']==[] and current['review']['changed_since_review']==['Checkout.cs']
            assert current['review']['checkpoints']['Checkout.cs']['iteration']==1
            try:d.request('reviewed',url=url,file='Checkout.cs',value=True,comparison=before['comparison']);assert False
            except ValueError as exc:assert 'comparison changed' in str(exc)
            if '--browser' in sys.argv:browser(d,url,document,CAPTURES,scenario=progress_ui)
            else:d.request('reviewed',url=url,file='Checkout.cs',value=True)
            progress=d.request('session',url=url)['session']['review']
            assert progress['checkpoints']['Checkout.cs']['iteration']==2 and not progress['changed_since_review']
            assert progress['agent_checkpoints']==current['review']['agent_checkpoints']
            current=d.request('session',url=url)['session']
            chat=d.request('chat',url=url,topic='history',question='Earlier comparison',to=1,source=s['iteration']['source_commit'])[-1]
            assert chat['text']=='Earlier iteration',chat['text']
            assert d.request('session',url=url)['session']['iteration']['id']==2
            anchored=d.request('draft',action='reanchor',url=url,id=origin['id'],revision=current['revision'],file='Checkout.cs',
                               start=6,end=6,col_start=9,col_end=14,commit=current['iteration']['source_commit'])['view']['session']['draft_operations'][origin['id']]
            assert not anchored['outdated'] and anchored['col_start']==9 and anchored['previous_anchors']
            assert len(d.request('conversation',url=doc['address'],topic='selection')['messages'])==4
            d.request('discard',url=doc['address']);assert document.exists()
            assert not d.request('conversation',url=doc['address'],topic='selection')['messages']
            assert not [t for t in d.request('questions') if t['url']==doc['address']],'Discarding a document forgets its conversations'
        finally:d.close()
        subscription_contract(root,env)
        inbox_contract(root,env)
        connector_contract(root,env)
        recovery_contract(root,env)
        print('Studio contract passed: repository subscriptions and filters, dismissals, CLI runs, AI ready, Git, iterations, notes, delegates, evidence, experiments, queue, restart, discard and recovery.')


if __name__=='__main__':
    if '--agent' in sys.argv:
        try:fixture_agent()
        except Exception:
            import traceback
            print(json.dumps(dict(result=dict(text=traceback.format_exc(),evidence=[]))),flush=True)
    elif '--mcp' in sys.argv:fixture_mcp()
    else:main()
