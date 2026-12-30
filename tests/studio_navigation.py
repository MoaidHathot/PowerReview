"""Cross-file navigation and saved layout on isolated Git objects and a synthetic PR."""
import json
import os
from pathlib import Path
import subprocess
import tempfile

from studio_contract import arrange, browser, CAPTURES, Desk, everything, listen, seed_azure


def layout(page, click, screen):
    page.locator('.subject').filter(has_text='#4242').click()
    everything(page)
    a = page.locator('.comments [data-comment="thread:12"]')
    b = page.locator('.comments [data-comment="thread:17"]')
    page.locator('.modified .pin').first.wait_for()
    page.locator('.file-name', has_text='A.cs').click()
    page.locator('.modified .view-line').first.wait_for()
    assert page.locator('.comments .comment').count() == 5
    listen(page,'PowerReviewer','GitOps (Git LowPriv)')
    assert page.locator('.comments .comment').count() == 2
    assert page.locator('.modified .pin.you:not(.quiet)').count() == 0 and page.locator('.modified .pin.you.quiet').count()
    b.locator('code[data-syntax="csharp"]').nth(1).wait_for()
    assert page.evaluate('CSS.highlights.get("snippet-keyword").size') > 0
    b.get_by_title('Expand code snippet').first.click()
    page.locator('.snippet-editor .view-line').first.wait_for()
    screen('expanded-snippet')
    page.locator('dialog').get_by_title('Close dialog').click()
    assert 'A.cs' in page.locator('.file.chosen').inner_text()
    b.locator('p').first.click()
    page.locator('.file.chosen',has_text='B.cs').wait_for()
    page.locator('.modified .view-line').filter(has_text='value102').first.wait_for()
    page.locator('.modified .focus-strip').first.wait_for()
    assert page.locator('.modified .pin.external_ai').count()==1
    assert page.locator('.modified .focus-strip').count() == 3
    screen('cross-file')
    b.get_by_title('Compare with current code').click()
    page.locator('dialog .original .view-line',has_text='value102').first.wait_for()
    page.locator('dialog .modified .view-line',has_text='Validate').first.wait_for()
    screen('compare-suggestion');page.get_by_title('Close dialog').click()
    listen(page)
    page.get_by_role('button',name='Current file',exact=False).first.click()
    assert page.locator('.comments .comment').count()==1
    click('Code')
    page.locator('.file-name',has_text='A.cs').click()
    a.wait_for();assert page.locator('.comments .comment').count()==3
    arrange(page,'All in the text')
    page.locator('.code-thread').nth(2).wait_for(state='attached')
    page.locator('.code-thread [data-comment="thread:12"]').wait_for()
    page.locator('.code-thread [data-comment="thread:12"]').get_by_text('Hide replies').click()
    screen('inline-all')
    page.locator('.code-thread [data-comment="thread:12"]').get_by_title('Float comment').click()
    page.locator('.floating-note [data-comment="thread:12"]').wait_for()
    page.locator('.floating-note').get_by_title('Minimize comment').click()
    assert page.locator('.code-thread').count()==2
    page.locator('.file-name',has_text='B.cs').click()
    page.locator('.canvas.code').wait_for();assert not page.locator('.floating-note').count()
    page.locator('.file-name',has_text='A.cs').click()
    page.locator('.floating-note .minimized').wait_for()
    page.locator('.code-thread').nth(1).wait_for(state='attached')
    page.get_by_label('Resize inspector').press('ArrowLeft')
    assert page.locator('.inspector').bounding_box()['width'] > 400
    page.get_by_title('Close PR view').click()
    page.locator('.sidebar').wait_for()


def reopen(page, click, screen):
    page.locator('.subject').filter(has_text='#4242').click()
    # Sections that were opened stay open the next time.
    page.get_by_role('button',name='All discussions',exact=True).click()
    page.get_by_label('Sort comments').select_option('place')
    page.locator('.floating-note .minimized').wait_for()
    page.locator('.floating-note').get_by_title('Expand comment').click()
    page.locator('.floating-note').get_by_text('Show 1 reply').wait_for()
    page.locator('.floating-note').get_by_title('Minimize comment').click()
    assert page.locator('.inspector').bounding_box()['width'] > 400
    page.locator('.code-thread').nth(1).wait_for(state='attached')
    assert page.get_by_role('button',name='Current file',exact=False).first.get_attribute('aria-pressed')=='true'
    screen('layout-restored');arrange(page,'Reset layout')
    assert not page.locator('.floating-note, .inline-thread').count()
    page.get_by_role('button',name='Current file',exact=False).first.click()
    page.locator('.comments [data-comment="thread:17"] .anchor').click()
    page.locator('.canvas.code .view-line',has_text='value102').first.wait_for()
    page.locator('.file-name',has_text='A.cs').click()
    page.locator('.modified .pin').first.wait_for()
    page.locator('.file-name',has_text='B.cs').click()
    page.locator('.canvas.code .view-line',has_text='value102').first.wait_for()
    arrange(page,layout='markers')
    assert not page.locator('.comments [data-comment="thread:17"]').count()
    page.locator('.pin.external_ai').first.click()
    page.locator('.inline-thread [data-comment="thread:17"]').wait_for()
    arrange(page,layout='sidebar')
    listen(page,'PowerReviewer','GitOps (Git LowPriv)')
    page.keyboard.press('Alt+ArrowDown')
    page.locator('.file.chosen',has_text='A.cs').wait_for()
    page.locator('.modified .ai.focus-strip').first.wait_for()
    page.keyboard.press('Alt+ArrowUp')
    page.locator('.file.chosen',has_text='B.cs').wait_for()
    page.locator('.canvas.code .focus-strip').first.wait_for()
    listen(page)
    page.keyboard.press('Alt+ArrowDown')
    page.locator('.file.chosen',has_text='C.cs').wait_for()
    page.locator('.original .view-line',has_text='old92').first.wait_for()
    page.locator('.original .focus-strip').first.wait_for()
    # Traverse an entire comparison, including a rename alias and a left anchor.
    for filename, label in [('A.cs','L6'),('A.cs','L13'),('A.cs','L24'),('B.cs','L102'),('C.cs','L92')]:
        page.keyboard.press('Alt+ArrowDown')
        page.locator('.file.chosen',has_text=filename).wait_for()
        page.locator('.comments .chosen .anchor',has_text=label).wait_for()
    page.get_by_role('button',name='Current file',exact=False).first.click()
    arrange(page,layout='inline')
    page.locator('.code-thread [data-comment="thread:14"]').wait_for()
    arrange(page,layout='sidebar')
    # A number shows its comment in the text in every layout, and hides it again.
    page.locator('.original .pin').first.click()
    page.locator('.inline-thread [data-comment="thread:14"]').wait_for()
    page.locator('.original .pin').first.click()
    page.locator('.comments .comment[data-comment="thread:14"]').wait_for()
    assert not page.locator('.inline-thread').count()
    arrange(page,layout='floating')
    page.locator('.float-stack [data-comment="thread:14"]').wait_for()
    header=page.locator('.stack-head').bounding_box()
    page.mouse.move(header['x']+25,header['y']+9);page.mouse.down();page.mouse.move(1090,470);page.mouse.up()
    page.set_viewport_size(dict(width=960,height=640))
    page.wait_for_function('''()=>{const r=document.querySelector('.float-stack').getBoundingClientRect();
                            return r.right<=innerWidth && r.bottom<=innerHeight}''')
    screen('compact-stack')
    click('Return all')
    arrange(page,layout='sidebar')
    page.get_by_title('Close PR view').click()


def main():
    CAPTURES.mkdir(parents=True,exist_ok=True)
    temp=Path(os.environ.get('LOCALAPPDATA', ''))/'Temp/opencode'
    with tempfile.TemporaryDirectory(dir=temp if temp.exists() else None) as tmp:
        root=Path(tmp);cfg=root/'PowerReview';cfg.mkdir()
        env=dict(os.environ,XDG_CONFIG_HOME=tmp,XDG_DATA_HOME=tmp,POWERREVIEW_WORKSPACE='default',
                 POWERREVIEW_STUDIO_CONFIG=str(cfg/'studio.json'),STUDIO_TEST_OFFLINE='')
        (cfg/'studio.json').write_text(json.dumps(dict(refresh_minutes=0,connections=[],theme='dark')))
        (cfg/'powerreview.json').write_text(json.dumps(dict(auth=dict(azdo=dict(method='pat',pat_env_var='STUDIO_TEST_OFFLINE')))))
        def git(*args):subprocess.run(['git',*args],cwd=root,env=env,check=True,capture_output=True)
        git('init','-b','main');git('config','user.name','Studio');git('config','user.email','test@example.org')
        for f in ('A.cs','B.cs'):(root/f).write_text('class Test {}\n')
        (root/'C.cs').write_text(''.join(f'var old{n} = {n};\n' for n in range(1,131)))
        git('add','*.cs');git('commit','-m','initial')
        for f in ('A.cs','B.cs'):(root/f).write_text(''.join(f'var value{n} = {n};\n' for n in range(1,131)))
        (root/'C.cs').write_text('class New {}\n')
        git('add','*.cs')
        d=Desk(env)
        try:
            local=d.request('local',path=tmp,mode='staged')
            url=seed_azure(d.request('open',url=local)['session'],cfg/'sessions')
            path=cfg/'sessions/azdo_example_team_commerce_4242.json'
            s=json.loads(path.read_text());items=s['threads']['items']
            next(f for f in s['files'] if f['path']=='B.cs')['original_path']='src/Former.cs'
            items[0].update(file_path='A.cs');items[1].update(file_path='A.cs',line_start=13,line_end=13)
            items[2].update(file_path='C.cs',left_line_start=92,left_line_end=93)
            items[2]['comments'][0]['author']['name']='Other reviewer'
            body='PR Assistant\n\nAI Code Review\n\nCheck the supplied keys.\n\n```\n'+('public int Key => 10;\n'*18)+'```\n\n```suggestion\nValidate(keys);\n```'
            items.append(dict(id=17,file_path=r'\src\Former.cs',line_start=102,line_end=104,status='Fixed',comments=[dict(id=1,thread_id=17,body=body,author=dict(name='GitOps (Git LowPriv)',id='agent'))]))
            path.write_text(json.dumps(s))
            op=d.request('draft',url=url,action='create',revision=s['revision'],file='A.cs',start=24,end=25,side='right',body='Check the quantities.')
            s=json.loads(path.read_text());s['draft_operations'][op['id']].update(author='Ai',author_name='PowerReviewer')
            path.write_text(json.dumps(s))
        finally:d.close()
        for scenario in (layout,reopen):
            d=Desk(env)
            try:
                revision=d.request('session',url=url)['session']['revision']
                browser(d,url,None,CAPTURES,scenario=scenario)
                assert d.request('traffic')['requests']==0
                assert d.request('session',url=url)['session']['revision']==revision
            finally:d.close()
        stored=next((cfg/'studio').glob('layout-*.json')).read_text()
        assert 'Validate(keys)' not in stored and 'Can we stop early?' not in stored
        print('Cross-file jumps, snippet highlighting and comparison, multi-inline layout, scope and restart persistence passed.')


if __name__=='__main__':main()
