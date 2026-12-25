"""Exercise the foreground watcher with an offline PR and a controllable activity feed."""
from datetime import datetime, timedelta, timezone
import json
import os
from pathlib import Path
import subprocess
import tempfile

from studio_contract import browser, CAPTURES, Desk, seed_azure


class ActivityFeed:
    """The real bridge supplies files/layout/Markdown; only the remote reads are scripted."""
    def __init__(self, desk, url):
        self.desk, self.url = desk, url
        self.start = datetime.now(timezone.utc).replace(microsecond=0)
        self.view = desk.request('open', url=url)
        self.s = self.view['session']
        self.s['threads']['synced_at'] = self.at(0)
        self.calls = []
        self.refreshes = 0
        self.view['changes'] = dict(seq=0, seen=0, seen_at=self.at(-7200), unseen=0, items=[])

    def at(self, seconds):
        return (self.start + timedelta(seconds=seconds)).isoformat()

    def note(self, kind, **facts):
        log = self.view['changes']
        log['seq'] += 1
        log['unseen'] += 1
        log['items'].append(dict(dict(seq=log['seq'], kind=kind, at=self.at(len(self.calls)), mine=False, to_me=True), **facts))

    def request(self, method, **args):
        if method == 'changes_seen':
            log = self.view['changes']
            log.update(seen=args['through'], unseen=log['seq'] - args['through'], seen_at=self.at(200))
            return log
        if method == 'init':
            setup = self.desk.request(method)
            setup['settings'].update(discussion_seconds=30, metadata_seconds=75)
            return setup
        if method in ('open', 'session', 'activity', 'refresh'):
            assert args['url'] == self.url
            if method == 'session' and args.get('revision') == self.s['revision']:
                return {'unchanged': True}
            if method == 'activity':
                return self.poll()
            if method == 'refresh':
                self.refreshes += 1
                if self.s['iteration']['id'] == 1:
                    original = self.s['iteration']
                    self.s['review']['iterations'] = [original]
                    self.s['iteration'] = dict(original, id=2)
                self.s['threads']['synced_at'] = self.at(140)
                self.s['revision'] += 1
            return self.view
        assert method not in ('enqueue','chat','submit','vote','iterations','positions','inbox_iterations')
        assert method != 'inbox' or not args.get('refresh')
        return self.desk.request(method, **args)

    def poll(self):
        seconds, due = [(30,60),(60,75),(75,90),(90,130),(130,150)][len(self.calls)]
        self.calls.append(seconds)
        if seconds == 90:
            return dict(paused_until=self.at(due))
        a = dict(checked_at=self.at(seconds), comments=[], resolved=[], reopened=[], reviewers_changed=False)
        thread = self.s['threads']['items'][0]
        if seconds == 30:
            message = dict(thread['comments'][1], id=3, body='New reply on the pinned comparison')
            thread['comments'].append(message)
            self.s['threads']['items'][1]['comments'].append(dict(message,thread_id=13,id=2,body='Second discussion updated'))
            a.update(comments=[12,13])
            self.note('reply', thread=12, comment=3, actor='Alex Chen')
            self.note('reply', thread=13, comment=2, actor='Alex Chen')
        elif seconds == 60:
            thread['status'] = 'fixed'
            a.update(resolved=[12], metadata_error='Temporarily unavailable')
            self.note('status', thread=12, **{'from': 'Active', 'to': 'Fixed'})
        elif seconds == 75:
            self.s['pull_request']['reviewers'][1]['vote'] = 10
            a.update(reviewers_changed=True,new_iteration=2)
            self.note('voted', actor='Avery', actor_id='avery', **{'from': '-5', 'to': '10'})
        elif seconds == 130:
            thread['status'] = 'active'
            a.update(reopened=[12])
            self.note('status', thread=12, **{'from': 'Fixed', 'to': 'Active'})
        self.s['revision'] += 1
        return dict(activity=a, threads=seconds!=75, metadata=seconds in (60,75), view=self.view, next_check=self.at(due))

    def exercise(self, page, click, screen):
        page.evaluate('''start=>{
            window.seconds=0; window.foreground=false; window.minimized=false;
            Date.now=()=>start+seconds*1000;
            Object.defineProperty(document,'hidden',{get:()=>minimized});
            document.hasFocus=()=>foreground;
            window.pollCount=0; const send=window.studioTest;
            window.studioTest=m=>{if(m.method==='activity')pollCount++;return send(m)};
        }''',int(self.start.timestamp()*1000))

        def check(at, expected, foreground=True, hidden=False):
            count=page.evaluate('''([at,fg,h])=>{window.seconds=at;window.foreground=fg;window.minimized=h;
                window.dispatchEvent(new Event('focus'));document.dispatchEvent(new Event('visibilitychange'));
                return pollCount}''',[at,foreground,hidden])
            assert count == expected,(at,count,expected)

        page.locator('.subject',has_text='#4242').click()
        page.locator('.live-state.live').wait_for()
        card=page.locator('.comments [data-comment="thread:12"]')
        card.locator('.markdown p').first.click()
        page.locator('.modified .focus-strip').first.wait_for()
        card.get_by_role('button',name='Reply',exact=True).click()
        text=card.locator('textarea')
        text.fill('Keep my draft during the update')
        check(30,0,foreground=False)
        check(30,0,hidden=True)
        check(30,1)
        card.get_by_text('New reply on the pinned comparison',exact=True).wait_for()
        check(59,1)
        check(60,2)
        news=page.locator('.since button')
        news.filter(has_text='1 resolved').wait_for()
        assert 'Since' in page.locator('.since-when').inner_text()
        page.locator('.live-state.cached').wait_for()
        assert 'Temporarily unavailable' in page.locator('.live-state').get_attribute('title')
        check(74,2)
        check(75,3)
        page.locator('.load-new',has_text='Load v2').wait_for()
        page.locator('.live-state.live').wait_for()
        news.filter(has_text='Avery approved').wait_for()
        page.locator('.head-strip .signoff',has_text='2 approved').wait_for()
        assert page.get_by_label('Destination iteration').locator('option:checked').inner_text().startswith('v1')
        assert page.locator('.modified .focus-strip').count() >= 1
        assert text.input_value() == 'Keep my draft during the update'
        assert text.evaluate('e=>document.activeElement===e')
        screen('live-review')
        card.get_by_text('Hide replies',exact=True).click()
        page.get_by_title('Select vote').click()
        page.locator('dialog[open]').wait_for();check(90,3)
        page.get_by_title('Close dialog').click();check(90,4)
        page.locator('.live-state.throttled').wait_for();check(129,4)
        check(130,5)
        news.filter(has_text='1 reopened').wait_for()
        assert not news.filter(has_text='resolved').count()
        news.filter(has_text='2 replies to you').click()
        page.locator('.modified .focus-strip').first.wait_for()
        card.get_by_text('New reply on the pinned comparison',exact=True).wait_for()
        news.filter(has_text='2 replies to you').click()
        page.locator('[data-comment="thread:13"]').get_by_text('Second discussion updated',exact=True).wait_for()
        assert text.input_value() == 'Keep my draft during the update'
        # New replies carry a mark of their own until they are seen.
        assert card.locator('.reply.new').count()==1
        click('Mark all seen');page.locator('.since').wait_for(state='detached')
        assert not card.locator('.reply.new').count()
        page.locator('.load-new',has_text='Load v2').click()
        page.locator('.load-new').wait_for(state='detached')
        assert page.get_by_label('Destination iteration').locator('option:checked').inner_text().startswith('v2')
        assert self.refreshes==1
        page.keyboard.press('F5');page.get_by_text('Review updated',exact=True).first.wait_for()
        page.get_by_role('button',name='Refresh PR',exact=True).click()
        page.locator('.live-state.live').wait_for()
        assert self.refreshes==3 and self.calls==[30,60,75,90,130]
        page.get_by_title('Close PR view').click();page.locator('.sidebar').wait_for()
        check(210,5)


def main():
    CAPTURES.mkdir(parents=True,exist_ok=True)
    temp=Path(os.environ.get('LOCALAPPDATA',''))/'Temp/opencode'
    with tempfile.TemporaryDirectory(dir=temp if temp.exists() else None) as tmp:
        root=Path(tmp);cfg=root/'PowerReview';cfg.mkdir()
        env=dict(os.environ,XDG_CONFIG_HOME=tmp,XDG_DATA_HOME=tmp,POWERREVIEW_WORKSPACE='default',
                 POWERREVIEW_STUDIO_CONFIG=str(cfg/'studio.json'),STUDIO_TEST_OFFLINE='')
        (cfg/'studio.json').write_text(json.dumps(dict(refresh_minutes=0,connections=[],theme='light')))
        (cfg/'powerreview.json').write_text(json.dumps(dict(auth=dict(azdo=dict(method='pat',pat_env_var='STUDIO_TEST_OFFLINE')))))
        def git(*args):subprocess.run(['git',*args],cwd=root,env=env,check=True,capture_output=True)
        git('init','-b','main');git('config','user.name','Studio');git('config','user.email','test@example.org')
        src=root/'Checkout.cs';src.write_text('class Stock {}\n');git('add',src.name);git('commit','-m','initial')
        src.write_text(''.join(f'var stock{n} = {n};\n' for n in range(1,131)));git('add',src.name)
        desk=Desk(env)
        try:
            local=desk.request('local',path=tmp,mode='staged')
            url=seed_azure(desk.request('open',url=local)['session'],cfg/'sessions')
            assert desk.request('activity',url=url)['skipped']
            feed=ActivityFeed(desk,url)
            browser(feed,url,None,CAPTURES,scenario=feed.exercise)
            assert desk.request('traffic')['requests']==0
        finally:desk.close()
        print('Active PR watcher passed: focus, visibility, dialog, throttling, separate deadlines, drafts, pinned source, refresh and F5.')


if __name__=='__main__':main()
