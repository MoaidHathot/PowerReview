"""An older location with current replies. Exercise the real chat request with a synthetic agent."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time
from functools import partial
from studio_contract import browser, CAPTURES, Desk, seed_azure, PATIENCE

# Holds the next question back until the test lets it go.
HOLD='''()=>{const send=window.studioTest;window.studioTest=m=>m.method==='ask'?new Promise(done=>window.release=()=>{
window.studioTest=send;done(send(m))}):send(m)}'''


def exercise(work, page, click, screen):
    page.locator('.subject',has_text='#4242').click()
    card=page.locator('.comments [data-comment="thread:12"]')
    page.locator('.ai-status',has_text='No AI review yet').get_by_text('v10',exact=True).wait_for()
    page.get_by_label('Review coverage',exact=True).click()
    page.locator('.coverage-body',has_text='2 current reviewer votes').wait_for()
    screen('no-review-recorded');page.get_by_title('Close dialog').click()
    card.locator('.badge',has_text='Fixed').first.wait_for()
    card.get_by_text('Written on v4.',exact=False).wait_for()
    assert 'Its place in v10 isn’t confirmed' in card.inner_text()
    assert 'Outdated' not in card.inner_text()
    assert not page.locator('.pin.trace-thread_12').count()
    screen('earlier-line')
    card.get_by_role('button',name='Ask about thread').click()
    panel=page.locator('.chat-focus')
    panel.get_by_text('Whole discussion',exact=True).first.wait_for()
    assert 'role comes first' in panel.locator('blockquote').inner_text()
    assert 'Code v10' in panel.inner_text() and 'Fixed' in panel.inner_text()
    screen('ask-thread')
    panel.locator('summary').click()
    panel.get_by_role('button',name='Reply 1').click()
    assert 'Confirm permissions too.' in panel.locator('blockquote').inner_text()
    panel.locator('summary').click()
    page.get_by_label('Checks').select_option('test')
    page.locator('.prompt textarea').fill('Check discussion with a reply in focus')
    page.locator('.prompt textarea').press('Enter')
    page.get_by_text('Checked the reply and the original concern on v10',exact=True).wait_for(timeout=20000*PATIENCE)
    page.get_by_text('No check was recorded for this answer.',exact=True).wait_for()
    assert page.get_by_label('Checks').input_value()=='auto'
    # A question that fails keeps its place: one copy on screen, one on disk, and one click asks it again.
    # Whatever was typed meanwhile stays in the box.
    box=page.locator('.prompt textarea');retry=page.locator('.unanswered');again=retry.get_by_role('button',name='Try again')
    mine=page.locator('.message.me',has_text='Check discussion again');answers=page.get_by_text('Checked the reply and the original concern on v10',exact=True)
    (work/'unavailable').touch()
    page.evaluate(HOLD);box.fill('Check discussion again');box.press('Enter')
    assert not mine.count() and page.get_by_title('Send').is_disabled()
    box.fill('And one more thing');page.evaluate('release()')
    retry.get_by_text('Agent closed without a result.',exact=False).wait_for()
    assert box.input_value()=='And one more thing' and mine.count()==1
    screen('ask-failed')
    # The same after coming back to it later, along with what was being written.
    page.get_by_title('Back to discussions').click()
    card.get_by_role('button',name='Ask about thread').click()
    retry.get_by_text('Agent closed without a result.',exact=False).wait_for()
    assert box.input_value()=='And one more thing' and mine.count()==1
    again.click();page.locator('.message.pending').wait_for()
    assert not retry.count(),'While it is asked again, the failure is history'
    retry.get_by_text('Agent closed without a result.',exact=False).wait_for()
    assert box.input_value()=='And one more thing' and mine.count()==1
    (work/'unavailable').unlink();again.click()
    answers.nth(1).wait_for(timeout=20000*PATIENCE)
    assert mine.count()==1 and not retry.count() and box.input_value()=='And one more thing'
    box.fill('')
    page.get_by_title('Back to discussions').click()
    card.get_by_role('button',name='Ask about reply').first.click()
    panel.get_by_text('Reply in focus',exact=True).wait_for()
    page.get_by_title('Close PR view').click()


def main():
    CAPTURES.mkdir(parents=True, exist_ok=True)
    temp=Path(os.environ.get('LOCALAPPDATA',''))/'Temp/opencode'
    with tempfile.TemporaryDirectory(dir=temp if temp.exists() else None) as tmp:
        root=Path(tmp);cfg=root/'PowerReview';cfg.mkdir();work=root/'agent';work.mkdir()
        env=dict(os.environ,XDG_CONFIG_HOME=tmp,XDG_DATA_HOME=tmp,POWERREVIEW_WORKSPACE='default',
                 POWERREVIEW_STUDIO_CONFIG=str(cfg/'studio.json'),STUDIO_TEST_OFFLINE='',STUDIO_RECOVERY_TEST=str(work))
        (cfg/'studio.json').write_text(json.dumps(dict(refresh_minutes=0,connections=[],theme='dark')))
        (cfg/'powerreview.json').write_text(json.dumps(dict(auth=dict(azdo=dict(method='pat',pat_env_var='STUDIO_TEST_OFFLINE')))))
        agent=Path(__file__).resolve().with_name('studio_contract.py')
        profile=dict(agents={'default':dict(runtime='test')}, processes={'test':[sys.executable,str(agent),'--agent']})
        (cfg/'powerreviewer.json').write_text(json.dumps(dict(profiles={'default':profile})))
        def git(*args):subprocess.run(['git',*args],cwd=root,env=env,check=True,capture_output=True)
        git('init','-b','main');git('config','user.name','Studio');git('config','user.email','test@example.org')
        src=root/'Checkout.cs';src.write_text('class Stock {}\n');git('add',src.name);git('commit','-m','initial')
        src.write_text(''.join(f'var stock{n} = {n};\n' for n in range(1,101)));git('add',src.name)
        d=Desk(env)
        try:
            local=d.request('local',path=tmp,mode='staged');url=seed_azure(d.request('open',url=local)['session'],cfg/'sessions')
            path=cfg/'sessions/azdo_example_team_commerce_4242.json';s=json.loads(path.read_text());s['iteration']['id']=10
            s['review']['iterations']=[dict(s['iteration'],id=n) for n in range(1,11)]
            thread=s['threads']['items'][0];thread.update(status='Fixed', tracking=dict(original_iteration=4,original_base=4))
            opening,reply=thread['comments'];opening['body']='Was initialization ordered before assigning permissions?'
            reply.update(body='Confirm permissions too.',parent_comment_id=1)
            thread['comments'].extend([dict(reply,id=3,body='removed message',is_deleted=True),dict(reply,id=4,body='Yes, the role comes first now.')])
            path.write_text(json.dumps(s));browser(d,url,None,CAPTURES,scenario=partial(exercise,work))
            saved=d.request('conversation',url=url,topic='thread:12')
            assert [m['speaker'] for m in saved['messages']]==['You','PowerReviewer']*2 and not saved['responding'],saved
            # Stop reaches a hanging answer, and says so in our words instead of .NET's.
            (work/'block').touch();calls=(work/'calls.txt').read_text()
            def tell(number,method,**params):
                d.proc.stdin.write(json.dumps(dict(id=number,method=method,params=dict(params,url=url,topic='thread:12')))+'\n');d.proc.stdin.flush()
            tell(-1,'chat',question='Check discussion until stopped')
            deadline=time.monotonic()+20*PATIENCE
            while (work/'calls.txt').read_text()==calls:
                assert time.monotonic()<deadline,'The agent did not start';time.sleep(.05)
            tell(-2,'stop')
            replies={r['id']:r for r in (json.loads(d.proc.stdout.readline()) for _ in range(2))}
            assert replies[-1]['error']=='You stopped this answer.' and replies[-2]['data'],replies
            (work/'block').unlink()
            opening['body']+=' more text'*5000
            path.write_text(json.dumps(s))
            result=d.request('chat',url=url,topic='thread:12:2',question='Check discussion with oversized opening')
            assert 'Checked the reply' in result[-1]['text']
            assert d.request('traffic')['requests']==0
        finally:d.close()
    print('Thread status, old line, reply focus, pinned code, deletion and long thread context passed.')


if __name__=='__main__':main()
