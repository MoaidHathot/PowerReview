"""Edge contract: six changed files in one scroll surface with real Monaco diffs."""
import os
import json
from pathlib import Path
import subprocess
import tempfile
from studio_contract import browser, CAPTURES, Desk, seed_azure


def stream(page,click,screen):
    def frames():
        page.evaluate('new Promise(done=>requestAnimationFrame(()=>requestAnimationFrame(()=>requestAnimationFrame(done))))')
    def revealed(selector):
        page.wait_for_function('''selector=>{const stream=document.querySelector('.change-stream').getBoundingClientRect();
            const line=document.querySelector('.current .modified '+selector)?.getBoundingClientRect();
            return line && line.top>=stream.top+40 && line.bottom<=stream.bottom}''',arg=selector)
    page.locator('.subject',has_text='#4242').click()
    page.locator('.canvas.split .modified .view-line').first.wait_for()
    click('All changes')
    scroll=page.locator('.change-stream')
    blocks=scroll.locator('.change-block')
    assert blocks.count()==6
    blocks.nth(1).locator('.stream-stats').wait_for()
    frames()
    first=blocks.first.locator('.change-body')
    height=first.bounding_box()['height']
    assert 40<height<650,height
    frames();assert first.bounding_box()['height']==height
    assert '+1' in blocks.first.locator('.stream-stats').inner_text()
    assert scroll.locator('.monaco-diff-editor').count()<6,'Do not initialize the entire PR before scrolling'
    screen('all-changes')
    page.mouse.move(first.bounding_box()['x']+90,first.bounding_box()['y']+35)
    page.mouse.wheel(0,round(height+68))
    page.wait_for_function('()=>document.querySelector(".change-stream").scrollTop>80')
    page.locator('.file.chosen',has_text='02.bicep').wait_for()
    blocks.nth(1).locator('.stream-name').click()
    assert not blocks.nth(1).locator('.change-body').count()
    page.locator('.file-name',has_text='02.bicep').click()
    blocks.nth(1).locator('.change-body').wait_for()
    page.get_by_label('Mark deploy/02.bicep reviewed',exact=True).click()
    page.locator('.file-review.done input[aria-label="Reviewed deploy/02.bicep"]').wait_for()
    page.locator('.comments [data-comment="thread:13"] .markdown p').first.click()
    destination=blocks.nth(4)
    target=destination.locator('.modified .view-line',has_text='value102').first
    target.wait_for();destination.locator('.modified .focus-strip').first.wait_for();frames()
    revealed('.focus-strip')
    rect=target.bounding_box();host=scroll.bounding_box()
    assert host['y']+40 <= rect['y'] <= host['y']+host['height']-12, (rect,host)
    destination.locator('.modified .pin').first.click()
    destination.locator('.code-thread .comment').wait_for();frames()
    screen('stream-jump')
    destination.locator('.code-thread').get_by_title('Collapse inline comment').click()
    page.keyboard.press('Control+f')
    page.get_by_label('Find in file').fill('value38')
    destination.locator('.modified .file-hit.current').first.wait_for();frames()
    revealed('.file-hit.current')
    hit=destination.locator('.modified .file-hit.current').first.bounding_box()
    assert host['y']+45<=hit['y']<host['y']+host['height'], (hit,host)
    page.keyboard.press('Escape')
    page.locator('.file-name',has_text='05.cs').click()
    destination.locator('.open-file').click()
    page.locator('.change-stream').wait_for(state='detached');page.locator('.file.chosen',has_text='05.cs').wait_for()
    page.locator('.canvas.split .view-line').first.wait_for()
    click('All changes')
    page.locator('.comments [data-comment="thread:14"] .markdown p').first.click()
    blocks.nth(2).locator('.modified .focus-strip').first.wait_for()
    revealed('.focus-strip')
    folded=blocks.nth(2).locator('.modified .view-line',has_text='value41').first.bounding_box()
    assert host['y']+45<=folded['y']<host['y']+host['height'],(folded,host)
    page.locator('.file-name',has_text='06.md').click()
    blocks.nth(5).locator('.stream-stats').wait_for();frames()
    page.get_by_label('Inline',exact=True).click()
    blocks.nth(5).locator('.canvas.inline').wait_for()
    page.get_by_placeholder('Filter files…').fill('06.md')
    assert blocks.count()==1
    page.set_viewport_size(dict(width=960,height=640));frames();screen('stream-compact')
    assert page.evaluate('document.body.scrollWidth<=innerWidth')
    page.get_by_title('Close PR view').click();page.locator('.sidebar').wait_for()


def restored(page,click,screen):
    page.locator('.subject',has_text='#4242').click()
    page.locator('.change-stream .current .canvas.inline').wait_for()
    assert page.get_by_role('button',name='All changes',exact=True).get_attribute('aria-pressed')=='true'
    assert page.get_by_label('Reviewed deploy/02.bicep',exact=True).is_checked()
    click('One file');page.locator('.change-stream').wait_for(state='detached')
    page.get_by_title('Close PR view').click()


def main():
    CAPTURES.mkdir(parents=True,exist_ok=True)
    temp=Path(os.environ.get('LOCALAPPDATA',''))/'Temp/opencode'
    with tempfile.TemporaryDirectory(dir=temp if temp.exists() else None) as tmp:
        root=Path(tmp);cfg=root/'PowerReview';cfg.mkdir();(root/'deploy').mkdir()
        env=dict(os.environ,XDG_CONFIG_HOME=tmp,XDG_DATA_HOME=tmp,POWERREVIEW_WORKSPACE='default',
                 POWERREVIEW_STUDIO_CONFIG=str(cfg/'studio.json'),STUDIO_TEST_OFFLINE='')
        (cfg/'studio.json').write_text(json.dumps(dict(refresh_minutes=0,connections=[],theme='dark')))
        (cfg/'powerreview.json').write_text(json.dumps(dict(auth=dict(azdo=dict(method='pat',pat_env_var='STUDIO_TEST_OFFLINE')))))
        def git(*args):subprocess.run(['git',*args],cwd=root,env=env,check=True,capture_output=True)
        git('init','-b','main');git('config','user.name','Studio');git('config','user.email','test@example.org')
        files=['deploy/'+s for s in ('01.bicep','02.bicep','03.cs','04.cs','05.cs','06.md')]
        for f in files:(root/f).write_text(''.join(f'var value{n} = {n};\n' for n in range(1,141)))
        git('add','deploy');git('commit','-m','initial')
        for f in files:
            p=root/f;p.write_text(p.read_text().replace('= 102;', '= 204;'))
        git('add','deploy')
        d=Desk(env)
        try:
            local=d.request('local',path=tmp,mode='staged');url=seed_azure(d.request('open',url=local)['session'],cfg/'sessions')
            path=cfg/'sessions/azdo_example_team_commerce_4242.json';s=json.loads(path.read_text())
            for i,row in enumerate(s['threads']['items'][:2]):row.update(file_path=files[4*i],line_start=102,line_end=102)
            s['threads']['items'][2].update(file_path=files[2],line_start=41,line_end=41)
            path.write_text(json.dumps(s))
        finally:d.close()
        for scenario in (stream,restored):
            d=Desk(env)
            try:
                browser(d,url,None,CAPTURES,scenario=scenario)
                assert d.request('traffic')['requests']==0
            finally:d.close()
    print('All changes passed: natural scrolling, folding, tracked line reveal, review marks, filters, single file and restore.')


if __name__=='__main__':main()
