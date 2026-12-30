"""Verify local triage, version boundaries and reminder wake-up in installed Edge."""
import json
import os
from pathlib import Path
import subprocess
import tempfile

from studio_contract import browser, CAPTURES, Desk, everything, seed_azure


class Assessed:
    # The bridge owns the session, drafts and saved layout. Only report results
    # are synthetic; no external agent or Azure operation is required.
    def __init__(self, desk, url, versions):
        self.desk = desk
        view = desk.request('session', url=url)
        def verdict(tid, outcome, action='none', issue=None):
            return dict(thread_id=tid,thread_version=versions[str(tid)],outcome=outcome,action=action,
                        evidence_issue=issue,reason='Checked the changed line.',evidence=['p6'],
                        citations=[dict(id='p6',file='Checkout.cs',lines='105,139-147')])
        self.report = dict(version=view['comparison'], run_id='current', findings=[],drafts=[],thread_reviews=[
            verdict(12,'addressed'),verdict(13,'partially_addressed','reopen'),
            verdict(14,'needs_human',issue='invalid_locator'),verdict(16,'needs_human'),verdict(17,'addressed','resolve')])
        self.rows=[dict(id='independent',version=view['comparison'],independent=True,completed=True,origins={},judgments=[]),
                   dict(id='current',version=view['comparison'],completed=True,origins={},judgments=self.report['thread_reviews'])]

    def request(self,method,**args):
        if method=='runs':return self.rows
        if method=='report':return {'report':self.report if args['id']=='current' else None}
        assert method not in ('vote','submit','ack','activity','refresh','enqueue','chat')
        return self.desk.request(method,**args)


def enter(page):
    page.locator('.subject',has_text='#4242').click()
    page.locator('.inbox-switch button[aria-pressed=true]',has_text='All').wait_for()
    page.locator('.inbox-switch button',has_text='Needs me').click()
    page.locator('.assessment-issues-link').wait_for()
    return page.get_by_label('Filter comments',exact=True)


def card(page,tid):return page.locator(f'.comments [data-comment="thread:{tid}"]')


def leave(page):
    page.get_by_title('Close PR view').click();page.locator('.sidebar').wait_for()


def initial(page,click,screen):
    choose=enter(page)
    card(page,13).get_by_text('Reopen recommended',exact=True).wait_for()
    card(page,17).get_by_text('Resolve recommended',exact=True).wait_for()
    assert not card(page,12).count() and not card(page,14).count() and not card(page,15).count()
    assert page.locator('.comments .comment').count()==5
    screen('attention')
    page.locator('.assessment-issues-link').click()
    card(page,14).locator('.thread-check summary').click()
    assert 'cited file, side or lines' in card(page,14).inner_text()
    assert page.locator('.comments .comment').count()==1
    choose.select_option('done')
    card(page,12).get_by_text('Addressed · no action required').wait_for()
    card(page,12).locator('.thread-check summary').click()
    card(page,12).get_by_text('Checkout.cs:105,139-147',exact=True).wait_for()
    screen('attention-done')
    choose.select_option('waiting');card(page,15).wait_for()
    assert page.locator('.comments .comment').count()==1
    choose.select_option('action');assert page.locator('.comments .comment').count()==3
    choose.select_option('review');assert page.locator('.comments .comment').count()==2
    card(page,16).get_by_role('button',name='Mark reviewed',exact=True).click()
    assert not card(page,16).count()
    card(page,19).get_by_label('Remind me later').select_option('hour')
    choose.select_option('later');card(page,19).get_by_role('button',name='Restore').wait_for()
    everything(page)
    assert page.locator('.comments .comment').count()==9
    card(page,13).get_by_role('button',name='Mark reviewed',exact=True).click()
    card(page,17).get_by_role('button',name='Mark reviewed',exact=True).click()
    leave(page)


def restored(page,click,screen):
    choose=enter(page)
    assert page.locator('.comments .comment').count()==1
    assert page.locator('.comments .comment').first.get_attribute('data-attention')=='action'
    choose.select_option('done');card(page,16).get_by_role('button',name='Restore').click()
    choose.select_option('review');card(page,16).wait_for()
    card(page,16).get_by_role('button',name='Mark reviewed',exact=True).click()
    choose.select_option('later');card(page,19).wait_for()
    page.evaluate('''()=>{const at=Date.now();Date.now=()=>at+3601000;window.dispatchEvent(new Event('focus'))}''')
    card(page,19).wait_for(state='detached')
    choose.select_option('review');card(page,19).get_by_text('Reminder due').wait_for()
    page.set_viewport_size(dict(width=960,height=640));screen('attention-compact')
    leave(page)


def changed(page,click,screen):
    choose=enter(page)
    card(page,13).get_by_text('Changed since your review').wait_for()
    assert not card(page,17).count(), 'An unrelated reply must not reset another mark'
    choose.select_option('done');card(page,17).get_by_role('button',name='Restore').click()
    choose.select_option('action');card(page,17).get_by_role('button',name='Draft resolution').click()
    card(page,17).get_by_text('Set the discussion to Fixed').wait_for()
    leave(page)


def code_changed(page,click,screen):
    enter(page)
    card(page,16).get_by_text('Changed since your review').wait_for()
    leave(page)


def main():
    CAPTURES.mkdir(parents=True,exist_ok=True)
    temp=Path(os.environ.get('LOCALAPPDATA',''))/'Temp/opencode'
    with tempfile.TemporaryDirectory(dir=temp if temp.exists() else None) as tmp:
        root=Path(tmp);cfg=root/'PowerReview';cfg.mkdir()
        env=dict(os.environ,XDG_CONFIG_HOME=tmp,XDG_DATA_HOME=tmp,POWERREVIEW_WORKSPACE='default',
                 POWERREVIEW_STUDIO_CONFIG=str(cfg/'studio.json'),STUDIO_TEST_OFFLINE='')
        (cfg/'studio.json').write_text(json.dumps(dict(refresh_minutes=0,connections=[],theme='dark')))
        (cfg/'powerreview.json').write_text(json.dumps(dict(auth=dict(azdo=dict(method='pat',pat_env_var='STUDIO_TEST_OFFLINE')))))
        def git(*args):subprocess.run(['git',*args],cwd=root,env=env,check=True,capture_output=True)
        git('init','-b','main');git('config','user.name','Studio');git('config','user.email','test@example.org')
        src=root/'Checkout.cs';src.write_text('class Stock {}\n');git('add',src.name);git('commit','-m','initial')
        src.write_text(''.join(f'var stock{n} = {n};\n' for n in range(1,151)));git('add',src.name)
        d=Desk(env)
        try:
            local=d.request('local',path=tmp,mode='staged');url=seed_azure(d.request('open',url=local)['session'],cfg/'sessions')
            path=cfg/'sessions/azdo_example_team_commerce_4242.json';s=json.loads(path.read_text())
            def message(tid,author='me',cid=1):
                return dict(id=cid,thread_id=tid,author=dict(id=author,name='You' if author=='me' else 'Alex Chen',kind='person'),
                    body=f'Confirm that check {tid} runs before accepting the order.',created_at=s['created_at'],updated_at=s['updated_at'])
            s['threads']['items']=[dict(id=i,file_path='Checkout.cs',line_start=i,line_end=i,
                status='Fixed' if i in (12,13,14,18) else 'Active',comments=[message(i,'author' if i in (18,19) else 'me')]) for i in range(12,20)]
            s['threads']['items'][-1]['comments'][0]['mentioned_ids']=['me']
            s['threads']['unread']=None;s['files'][0]['object_id']='a'*40
            path.write_text(json.dumps(s))
            d.request('draft',url=url,action='create',revision=s['revision'],file='Checkout.cs',start=8,end=8,side='right',body='One local draft.')
            view=d.request('session',url=url);versions=view['thread_versions'];revision=view['session']['revision']
        finally:d.close()
        for scenario in (initial,restored,changed,code_changed):
            if scenario in (changed,code_changed):
                s=json.loads(path.read_text())
                if scenario==changed:s['threads']['items'][1]['comments'].append(message(13,'author',2))
                else:s['files'][0]['object_id']='b'*40
                path.write_text(json.dumps(s))
            d=Desk(env)
            try:
                browser(Assessed(d,url,versions),url,None,CAPTURES,scenario=scenario)
                assert d.request('traffic')['requests']==0
                session=d.request('session',url=url)['session']
                if scenario in (initial,restored):assert session['revision']==revision
                if scenario==changed:
                    assert len(session['draft_operations'])==2
                    assert session['threads']['items'][5]['status']=='active'
            finally:d.close()
        assert 'Confirm that check' not in next((cfg/'studio').glob('layout-*.json')).read_text()
    print('Attention contract passed: actions, review, waiting, done, diagnostics, reminders, restore, reactivation and approval-gated proposals.')


if __name__=='__main__':main()
