"""Coming back to a review: what happened since, one thing after the other, what is left before a vote, and going on where it stopped.

A push, replies, a resolved discussion and an AI review of the new version are seeded. Nothing leaves the machine.
"""
import json
import os
from pathlib import Path
import subprocess
import tempfile

from studio_contract import browser, CAPTURES, Desk, seed_azure
from studio_tracked import NEW, OLD, SETTLE, soon

ALEX = '3f2504e0-4f89-11d3-9a0c-0305e82c3301'


class Bench:
    """The real bridge. Azure's part, which files a version changed, is answered here, and so is the finished AI review."""
    def __init__(self, desk, url, line):
        self.desk, self.url, self.line, self.asked, self.votes = desk, url, line, [], 0

    def request(self, method, **args):
        if args.get('from') is not None and method in ('files', 'positions', 'diff'):
            assert args['from'] in (1, 2) and args.get('to') is None, args
            if method == 'files':
                self.asked.append(args['from'])
                return self.desk.request('session', url=self.url)['session']['files']
            if method == 'positions':
                return self.desk.request('session', url=self.url)['session']['threads']['items']
            return self.desk.request('diff', url=self.url, file=args['file'])
        if method == 'runs':
            view = self.desk.request('session', url=self.url)
            row = lambda tid, outcome, reason: dict(thread_id=tid, thread_version=view['thread_versions'][str(tid)], outcome=outcome, action='none', reason=reason, evidence=['p1'])
            return [dict(id='r' * 32, reviewer='PowerReviewer/default', profile='default', started='2026-12-30T10:00:00Z', version=view['comparison'], iteration='2', completed=True,
                         running=False, independent=False, origins={}, judgments=[row(32, 'addressed', 'The table keeps it now.'), row(33, 'partially_addressed', 'The owner is still missing.')])]
        if method == 'report':
            return {}
        return self.desk.request(method, **args)

    def send(self, method, **args):
        return self.desk.send(method, **args)

    def receive(self, *args, **more):
        return self.desk.receive(*args, **more)


def first(bench):
    def scenario(page, click, shot):
        panel, nav = page.locator('.catch-up'), page.locator('.change-nav')

        def enter():
            page.locator('.subject', has_text='#4242').click()
            page.locator('.preview-pane h1, .modified .view-line').first.wait_for()
            page.locator('.since').get_by_role('button', name='Catch up').click()
            panel.wait_for()
            page.locator('[data-steps=changes] .step').first.wait_for()

        def tile(label):
            return int(panel.locator('.tiles button', has_text=label).locator('b').inner_text())

        def step(words):
            return panel.locator('.step', has_text=words)
        enter()
        assert panel.get_by_label('Since version').input_value() == '1' and '→ v2' in panel.locator('.versions-since').inner_text()
        assert (tile('waiting for you'), tile('partly'), tile('to check')) == (1, 1, 1), panel.locator('.tiles').inner_text()
        # What a check of this version says counts. A status on Azure is only what somebody thinks.
        assert tile('still open') == 1 and tile('addressed') == 1 if panel.locator('.tiles button', has_text='addressed').count() == 1 else True
        assert 'Addressed in v2' in step('Keep the state').inner_text() and 'Partly addressed in v2' in step('Who owns').inner_text()
        assert 'Marked resolved. Not checked on v2' in step('Is the old mode').inner_text() and step('Part 3 could').locator('.standing').inner_text() == 'Open'
        assert not step('Between other people').count(), 'Only the points of the reader'
        # Changes of every file, by section or by line.
        words = panel.locator('[data-steps=changes]').inner_text()
        for expected in ('Design.md', 'Limits', 'Steps', 'Code.cs', 'var stock3 = 33;', 'New.md', 'A new file'):
            assert expected in words, (expected, words)
        total = panel.locator('.step').count()
        assert f'0 of {total} looked at' in panel.locator('.trail-bar').inner_text()
        left = panel.locator('.before-vote')
        assert '1 discussion waits for your answer' in left.inner_text() and '2 of your points are still open' in left.inner_text() and 'The AI reviewed v2' in left.inner_text(), left.inner_text()
        page.evaluate(SETTLE)
        shot('catch-up')
        # One after the other. The discussion can be answered right here.
        panel.get_by_role('button', name='Start').click()
        now = panel.locator('.step[aria-current]')
        now.locator('.step-card .comment', has_text='Because of the slow store.').wait_for()
        now.get_by_role('button', name='Reply', exact=True).click()
        now.locator('textarea').fill('Then say so in the text.')
        now.get_by_role('button', name='Save draft').click()
        soon(page, lambda: any(o.get('body') == 'Then say so in the text.' for o in bench.desk.request('session', url=bench.url)['session']['draft_operations'].values()))
        if not panel.count():
            page.locator('.inspector-tabs button', has_text='Activity').click()
            panel.wait_for()
        page.keyboard.press('F8')
        soon(page, lambda: f'1 of {total} looked at' in panel.locator('.trail-bar').inner_text(), panel.locator('.trail-bar').inner_text)
        # A change leads to its place between the two versions, with what was said about it.
        step('It retries failed').locator('.step-go').click()
        nav.get_by_text('v1 → v2').wait_for()
        soon(page, lambda: page.locator('.preview-pane .change-now', has_text='five').count() == 1, 'It is shown in the document')
        detail = panel.locator('.step-detail')
        assert 'up to three times' in detail.locator('.was').inner_text() and 'up to five times' in detail.locator('.now').inner_text()
        assert 'Because of the slow store.' in detail.locator('.why').inner_text(), detail.locator('.why').inner_text()
        page.evaluate(SETTLE)
        shot('catch-up-change')
        detail.locator('.because').click()
        detail.locator('.step-card .comment', has_text='Why three times?').wait_for()
        detail.get_by_role('button', name='Ask about this change').click()
        page.locator('.prompt textarea').wait_for()
        assert 'settle what was discussed' in page.locator('.prompt textarea').input_value()
        page.locator('.sight.file', has_text='Design.md v1 to v2').wait_for()
        page.get_by_title('Back to discussions').click()
        panel.wait_for()
        # Reading it in the document counts as well, and the document can ask for the reason.
        page.keyboard.press('F7')
        soon(page, lambda: page.locator('.preview-pane tr.change-now', has_text='Retries').count() == 1)
        soon(page, lambda: 'seen' in step('Retries 5').get_attribute('class'), 'Staying with a change is reading it')
        nav.get_by_label('Before, after and why').click()
        soon(page, lambda: 'Retries' in panel.locator('.step[aria-current]').inner_text())
        assert 'No discussion is on these lines.' in panel.locator('.step-detail').inner_text()
        # It stays in the view the document is read in.
        click('Rendered')
        page.get_by_label('Base iteration').select_option('')
        page.locator('.canvas h1').first.wait_for()
        click('Rendered')
        step('Check the stock').locator('.step-go').click()
        nav.get_by_text('v1 → v2').wait_for()
        soon(page, lambda: page.locator('.canvas.preview .change-now', has_text='once').count() == 1)
        assert all(r.bounding_box()['height'] < 58 for r in left.locator('li').all())
        # Code is shown by its lines.
        step('var stock3 = 33;').locator('.step-go').click()
        page.locator('.canvas.split .modified .view-line', has_text='stock3').first.wait_for()
        page.locator('.modified .change-traced').first.wait_for()
        # It goes on where it stopped, also after the news was seen.
        for row in panel.locator('.step:not(.seen) .look-tick').all()[::-1][:3]:
            row.click()
        done = panel.locator('.trail-bar small').inner_text()
        page.wait_for_timeout(400)
        page.locator('.inspector-tabs button', has_text='Activity').wait_for()
        page.get_by_role('button', name='Mark all seen').first.click()
        page.get_by_title('Close PR view').click()
        page.locator('.subject', has_text='#4242').click()
        page.get_by_text('You haven’t finished v1 → v2').wait_for()
        page.locator('.since').get_by_role('button', name='Catch up').click()
        page.locator('[data-steps=changes] .step').first.wait_for()
        assert panel.locator('.trail-bar small').inner_text() == done, (panel.locator('.trail-bar small').inner_text(), done)
        layout = ''.join(p.read_text('utf-8') for p in bench.store.glob('layout-*.json'))
        assert '"trail"' in layout and 'retries failed' not in layout and 'stock3' not in layout, 'Only names of changes are kept'
        # A second opinion gets the facts, and nothing is sent by itself.
        panel.get_by_role('button', name='Ask for a second opinion').click()
        page.locator('.sight.file', has_text='What is left before v2').wait_for()
        assert not page.locator('.message').count()
        page.get_by_title('Back to discussions').click()
        # Finishing is a step of its own, and can be taken back.
        for row in panel.locator('.step:not(.seen) .look-tick').all()[::-1]:
            row.click()
        soon(page, lambda: f'{total} of {total} looked at' in panel.locator('.trail-bar').inner_text(), panel.locator('.trail-bar').inner_text)
        assert 'You looked at everything that changed' in left.inner_text()
        panel.get_by_role('button', name='Finish with v2').click()
        panel.get_by_text('You are up to date').wait_for()
        soon(page, lambda: set(bench.desk.request('session', url=bench.url)['session']['review']['reviewed_files']) == {'Design.md', 'Code.cs', 'New.md'})
        assert not page.locator('.since .catch-up-now').count()
        shot('catch-up-done')
        click('Undo')
        panel.get_by_text('Since your last review').wait_for()
        panel.get_by_role('button', name='Finish with v2').click()
        panel.get_by_text('You are up to date').wait_for()
        page.set_viewport_size(dict(width=1010, height=660))
        assert page.evaluate('document.querySelector(".catch-up").scrollWidth<=document.querySelector(".catch-up").clientWidth+1')
        page.set_viewport_size(dict(width=1440, height=915))
        page.get_by_title('Close PR view').click()
    return scenario


def later(bench):
    """A newer version begins where the last review ended."""
    def scenario(page, click, shot):
        page.locator('.subject', has_text='#4242').click()
        page.locator('.since').get_by_role('button', name='Catch up').click()
        panel = page.locator('.catch-up')
        panel.wait_for()
        assert panel.get_by_label('Since version').input_value() == '2' and '→ v3' in panel.locator('.versions-since').inner_text()
        soon(page, lambda: 2 in bench.asked, 'Only what is new since then is compared')
        assert not panel.locator('.step.seen', has_text='Retries').count()
        panel.locator('.before-vote', has_text='The AI reviewed v3').wait_for()
        page.get_by_title('Close PR view').click()
    return scenario


def main():
    CAPTURES.mkdir(parents=True, exist_ok=True)
    temp = Path(os.environ.get('LOCALAPPDATA', '')) / 'Temp/opencode'
    with tempfile.TemporaryDirectory(dir=temp if temp.exists() else None) as tmp:
        root = Path(tmp)
        cfg = root / 'PowerReview'
        cfg.mkdir()
        env = dict(os.environ, XDG_CONFIG_HOME=tmp, XDG_DATA_HOME=tmp, POWERREVIEW_WORKSPACE='default', POWERREVIEW_STUDIO_CONFIG=str(cfg / 'studio.json'), STUDIO_TEST_OFFLINE='')
        (cfg / 'studio.json').write_text(json.dumps(dict(refresh_minutes=0, connections=[], theme=os.environ.get('STUDIO_TEST_THEME', 'dark'))))
        (cfg / 'powerreview.json').write_text(json.dumps(dict(auth=dict(azdo=dict(method='pat', pat_env_var='STUDIO_TEST_OFFLINE')))))

        def git(*args):
            subprocess.run(['git', *args], cwd=root, env=env, check=True, capture_output=True)

        def write(name, text):
            (root / name).write_text(text, encoding='utf-8', newline='\n')
        git('init', '-b', 'main')
        git('config', 'user.name', 'Studio')
        git('config', 'user.email', 'test@example.org')
        code = ''.join(f'var stock{n} = {n};\n' for n in range(1, 40))
        write('Design.md', OLD)
        write('Code.cs', code)
        git('add', '.gitignore' if (root / '.gitignore').exists() else 'Design.md', 'Code.cs')
        git('commit', '-m', 'initial')
        write('Design.md', NEW)
        write('Code.cs', code.replace('stock3 = 3;', 'stock3 = 33;'))
        write('New.md', '# Notes\n\nAll of this is new.\n')
        git('add', 'Design.md', 'Code.cs', 'New.md')
        path = cfg / 'sessions/azdo_example_team_commerce_4242.json'

        def store(change):
            s = json.loads(path.read_text('utf-8'))
            change(s)
            s['revision'] += 1
            path.write_text(json.dumps(s), encoding='utf-8')
        line = lambda words: next(i for i, text in enumerate(NEW.split('\n'), 1) if words in text)
        desk = Desk(env)
        try:
            local = desk.request('local', path=str(root), mode='staged')
            url = seed_azure(desk.request('open', url=local)['session'], path.parent)
            seeded = json.loads(path.read_text('utf-8'))
            at, commit = seeded['updated_at'], seeded['iteration']['source_commit']

            def thread(tid, words, *said, status='Active'):
                return dict(id=tid, status=status, file_path='Design.md', line_start=line(words), line_end=line(words), published_at=at, comments=[
                    dict(id=n, thread_id=tid, author=dict(id=who, name='You' if who == 'me' else 'Alex Chen', kind='person'), body=body, created_at=at, updated_at=at) for n, (who, body) in enumerate(said, 1)])

            def before(s):
                s['iteration'].update(id=1, source_commit='a' * 40)
                s['review']['iterations'] = [dict(s['iteration'])]
                s['threads'] = dict(unread={}, items=[
                    thread(30, 'retries failed', ('me', 'Why three times?')), thread(31, 'Batch size', ('me', 'Is the old mode still needed?')),
                    thread(32, 'keeps the state', ('me', 'Keep the state somewhere safe.')), thread(33, 'the list', ('me', 'Who owns this?')),
                    thread(34, 'Part 3 stays', ('me', 'Part 3 could be shorter.')), thread(35, 'Part 4 stays', (ALEX, 'Between other people.'))])
            store(before)
            desk.request('session', url=url)  # What Studio saw the last time.

            def pushed(s):
                s['iteration'].update(id=2, source_commit=commit)
                s['review']['iterations'] = [dict(s['iteration'], id=n) for n in (1, 2)]
                threads = {t['id']: t for t in s['threads']['items']}
                threads[30]['comments'].append(dict(id=2, thread_id=30, author=dict(id=ALEX, name='Alex Chen', kind='person'), body='Because of the slow store.', created_at=at, updated_at=at))
                threads[31]['status'] = 'Fixed'
            store(pushed)
        finally:
            desk.close()
        for scenario in (first, later):
            if scenario is later:
                def again(s):
                    s['iteration']['id'] = 3
                    s['review']['iterations'] = [dict(s['iteration'], id=n) for n in (1, 2, 3)]
                store(again)
            desk = Desk(env)
            try:
                bench = Bench(desk, url, line)
                bench.store = cfg / 'studio'
                browser(bench, url, None, CAPTURES, scenario=scenario(bench))
            finally:
                desk.close()
            print(f'{scenario.__name__} passed', flush=True)
    print('Catching up passed: what is new, whose points are settled, steps, before and after, what is left, finishing and going on.')


if __name__ == '__main__':
    main()
