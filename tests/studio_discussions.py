"""Reading and answering a long discussion: whole threads, where a comment stays, what the text still shows, and the way back after a link.

The pull request has the shape of a real one: a single Markdown file, several people, and an AI that proposes replies, likes and
new states for their threads. Name parts on the command line to run only those. Nothing leaves the machine.
"""
import base64
import json
import os
from pathlib import Path
import subprocess
import sys
import struct
import tempfile
import time
import zlib

from studio_contract import arrange, browser, CAPTURES, Desk, listen, PATIENCE, seed_azure

MAJA = '3f2504e0-4f89-11d3-9a0c-0305e82c3301'
NOAM = '3f2504e0-4f89-11d3-9a0c-0305e82c3302'
SETTLE = 'new Promise(done=>requestAnimationFrame(()=>requestAnimationFrame(()=>requestAnimationFrame(()=>requestAnimationFrame(done)))))'
PARTS = 40
ATTACHED = 'https://dev.azure.com/example/p1/_apis/git/repositories/r1/pullRequests/4242/attachments/'


def picture(colour, width=320, height=180):
    def chunk(kind, data):
        return struct.pack('>I', len(data)) + kind + data + struct.pack('>I', zlib.crc32(kind + data))
    rows = b''.join(b'\0' + bytes(colour) * width for _ in range(height))
    return b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', width, height, 8, 2, 0, 0, 0)) + chunk(b'IDAT', zlib.compress(rows)) + chunk(b'IEND', b'')


class Bench:
    """The real bridge, with a private conversation about one comment on top."""
    def __init__(self, desk, url, path):
        self.desk, self.url, self.path, self.talks, self.fetched = desk, url, path, [], []

    def request(self, method, **args):
        # What Azure would answer.
        if method == 'pr_files':
            return [dict(name='shot-01234567.png', url=ATTACHED + 'shot-01234567.png', created_at='2026-12-29T10:00:00Z', author='Maja Lind', author_id=MAJA),
                    dict(name='steps.pdf', url=ATTACHED + 'steps.pdf', created_at='2026-12-28T10:00:00Z', author='Noam Adar', author_id=NOAM)]
        if method == 'pr_file':
            self.fetched.append(args['source'])
            if args['source'].endswith('gone.png'):
                raise ValueError('It was deleted.')
            video = args['source'].endswith('.mp4')
            return dict(name='x', mime='video/mp4' if video else 'image/png', data=base64.b64encode(b'no real recording' if video else picture((90, 160, 220))).decode())
        found = self.desk.request(method, **args)
        return found + self.talks if method == 'questions' else found

    def send(self, method, **args):
        return self.desk.send(method, **args)

    def receive(self, *args, **more):
        return self.desk.receive(*args, **more)

    def session(self):
        return self.desk.request('session', url=self.url)['session']


def soon(page, check, what=''):
    """The page's calls are answered by this process, so waiting has to let it work."""
    deadline = time.monotonic() + 8 * PATIENCE
    while not (found := check()):
        assert time.monotonic() < deadline, what() if callable(what) else what
        page.wait_for_timeout(40)
    return found


def card(page, key):
    return page.locator(f'.comments [data-comment="{key}"]')


def inline(page, key):
    return page.locator(f'.paper-thread [data-comment="{key}"]')


def pin(page, key):
    return page.locator(f'.preview-pane .paper-pin[data-marker="{key}"]')


def enter(page, mode='Rendered'):
    page.locator('.subject', has_text='#4242').click()
    page.locator('.preview-pane h1').wait_for()
    page.locator('.comments .comment').first.wait_for()
    if mode:
        page.get_by_role('button', name=mode, exact=True).click()
        page.locator('.canvas.preview h1').wait_for()
    page.evaluate(SETTLE)


def leave(page):
    page.get_by_title('Close PR view').click()
    page.locator('.sidebar').wait_for()


def reading(bench):
    """A click selects nothing, and following a link inside the document can be taken back."""
    def scenario(page, click, screen):
        enter(page)
        paper, bar = page.locator('.preview-pane'), page.locator('.selection-menu')
        words = paper.locator('p', has_text='Part 2 says')
        words.click()
        page.evaluate(SETTLE)
        assert not bar.count(), 'Nothing is selected, so there is nothing to do with it'
        words.dblclick()
        bar.wait_for()
        paper.locator('p', has_text='Part 3 says').click()
        bar.wait_for(state='detached')
        words.dblclick()
        bar.wait_for()
        page.keyboard.press('Escape')
        bar.wait_for(state='detached')
        assert page.evaluate('getSelection().isCollapsed')

        def top():
            return paper.evaluate('p=>p.scrollTop')
        def mouse(button):
            page.evaluate("b=>window.dispatchEvent(new MouseEvent('mouseup',{button:b,bubbles:true}))", button)
        def at(value):
            soon(page, lambda: abs(top() - value) < 3, lambda: f'{top()} instead of {value}')
        paper.evaluate('p=>p.scrollTop=60')
        page.evaluate(SETTLE)
        start = top()
        paper.get_by_role('link', name='Go to part 30').click()
        back = page.get_by_role('button', name='Back to where you were')
        back.wait_for()
        first = top()
        assert first > start + 600
        screen('reading-jumped')
        paper.get_by_role('link', name='and on to part 12').click()
        second = soon(page, lambda: abs(top() - first) > 200 and top(), 'The second link leads somewhere else')
        mouse(3)
        at(first)
        assert back.count(), 'There is one more step to take back'
        mouse(3)
        at(start)
        back.wait_for(state='detached')
        assert page.locator('.cockpit').count(), 'Still in the review'
        mouse(4)
        at(first)
        page.keyboard.press('Alt+ArrowRight')
        at(second)
        page.keyboard.press('Alt+ArrowLeft')
        at(first)
        back.click()
        at(start)
        # The next step back is the list, as before.
        mouse(3)
        page.locator('.subject', has_text='#4242').wait_for()
        mouse(4)
        page.locator('.preview-pane h1').wait_for()
        # Beside the raw text both follow, and the raw text alone brings the page back.
        click('Raw + rendered')
        page.locator('.source-pane .view-line').first.wait_for()
        page.evaluate(SETTLE)
        paper.evaluate('p=>p.scrollTop=40')
        page.evaluate(SETTLE)
        paper.get_by_role('link', name='Go to part 30').click()
        page.locator('.source-pane .view-line', has_text='Part 30').first.wait_for()
        click('Code')
        page.locator('.preview-pane').wait_for(state='detached')
        page.keyboard.press('Alt+ArrowLeft')
        page.locator('.preview-pane h1').wait_for()
        at(40)
        leave(page)
    return scenario


def talking(bench):
    """A comment and the private conversation about it share a name. Each button still opens what it says."""
    def scenario(page, click, screen):
        bench.talks = [dict(url=bench.url, topic=key, title='', name=name, about='Write the design', at='2026-12-29T10:00:00Z', answers=2, unseen=False, waiting=0,
                            agent='origin', mode='investigate', place=dict(title=name)) for key, name in (('ai-1', 'Is that so?'), ('thread:21', 'About the state'))]
        enter(page)
        for key in ('ai-1', 'thread:21'):
            row = card(page, key)
            row.locator('.agent-mark, .glyph').first.wait_for()
            assert 'UN' not in row.locator('svg text').all_inner_texts()
            row.hover()
            row.get_by_label('Show in the text').click()
            inline(page, key).wait_for()
            assert not page.locator('.talk-tabs').count(), 'The conversation stays closed'
            pin(page, key).click()
            inline(page, key).wait_for(state='detached')
            card(page, key).wait_for()
        bench.talks = []
        leave(page)
    return scenario


def replying(bench):
    """The box for an answer has room, also at the end of a long thread in a small window."""
    def scenario(page, click, screen):
        page.set_viewport_size(dict(width=1120, height=640))
        enter(page)
        card(page, 'thread:21').hover()
        card(page, 'thread:21').get_by_label('Show in the text').click()
        thread = inline(page, 'thread:21')
        thread.get_by_role('button', name='Reply', exact=True).click()
        box = thread.locator('.composer')
        box.wait_for()
        page.evaluate(SETTLE)
        screen('reading-reply')

        def fits():
            area, save, frame = (thread.locator(s).bounding_box() for s in ('.composer textarea', '.composer .primary', ':scope'))
            assert area['height'] >= 60, area
            assert frame['y'] <= save['y'] and save['y'] + save['height'] <= frame['y'] + frame['height'] + 1, (save, frame)
            assert area['y'] + area['height'] <= save['y'] + 1, (area, save)
        frame = thread.bounding_box()
        assert box.bounding_box()['y'] >= frame['y'] - 1, 'It scrolled into view'
        fits()
        thread.locator('textarea').fill('\n'.join(f'Line {n} of a long answer.' for n in range(30)))
        page.evaluate(SETTLE)
        area, save = (thread.locator(s).bounding_box() for s in ('.composer textarea', '.composer .primary'))
        assert 100 < area['height'] < 340 and save['y'] + save['height'] <= frame['y'] + frame['height'] + 1, (area, save, frame)
        click('Cancel')
        page.set_viewport_size(dict(width=1440, height=915))
        leave(page)
    return scenario


def section(page, key):
    return page.locator(f'.comment-group[data-section="{key}"]')


def threads(bench):
    """A discussion is one card: what was said, what is prepared for it, and what goes out next."""
    def scenario(page, click, screen):
        enter(page)
        # Everything is there from the start, whoever wrote it and however it ended.
        assert page.get_by_role('button', name='All discussions').get_attribute('aria-pressed') == 'true'
        for tid in (21, 22, 23, 24):
            card(page, f'thread:{tid}').wait_for()
        whole = card(page, 'thread:21')
        text = whole.inner_text()
        for words in ('We should preserve the state.', 'Agree.', 'Added a task for the activation API.', 'Like Noam’s message', 'The task covers the request.'):
            assert words in text, (words, text)
        like = whole.locator('[data-comment="like"]')
        assert like.locator('.badge').inner_text() == 'Suggested'
        assert not page.locator('.comment-group > .comment[data-comment="like"]').count(), 'It is no comment of its own'
        assert not page.locator('.quoted').count()
        # A like stands under its message, and an answer comes last.
        whole.get_by_role('button', name='Reply', exact=True).click()
        whole.locator('.composer textarea').fill('The new table is enough for now.')
        whole.get_by_label('Approve right away').check()
        whole.get_by_role('button', name='Save & approve').click()
        ready = section(page, 'ready')
        ready.locator('[data-comment="thread:21"]').wait_for()
        reply = whole.locator('.response', has_text='The new table is enough')
        assert reply.locator('.badge').inner_text() == 'Approved' and whole.locator('.composer').count() == 0
        order = whole.locator('.reply').evaluate_all("rows=>rows.map(r=>r.dataset.comment??'said')")
        assert order[:3] == ['said', 'said', 'like'] and len(order) == 4, order
        assert page.locator('.comment-group').first.get_attribute('data-section') == 'ready'
        screen('discussion-whole')
        for sort in ('newest', 'place', 'severity', 'relevance'):
            page.get_by_label('Sort comments').select_option(sort)
            assert page.locator('.comment-group').first.get_attribute('data-section') == 'ready', sort
        page.get_by_label('Filter comments').select_option('Approved')
        assert page.locator('.comments .comment').count() == 1 and 'Agree.' in whole.inner_text(), 'Still the whole discussion'
        page.get_by_label('Filter comments').select_option('My comments')
        assert 'Agree.' in whole.inner_text()
        page.get_by_label('Filter comments').select_option('All')
        # Its wording can change in place, and Unapprove takes it off the pile.
        reply.get_by_title('Edit wording').click()
        whole.locator('.response textarea').fill('The small table is enough for now.')
        whole.locator('.response').get_by_role('button', name='Save & approve').click()
        small = whole.locator('.response', has_text='The small table')
        small.wait_for()
        op = next(o for o in bench.session()['draft_operations'].values() if o.get('body') == 'The small table is enough for now.')
        assert op['status'].lower() == 'pending' and op['operation_type'].lower() == 'reply' and op['thread_id'] == 21, op
        small.get_by_role('button', name='Unapprove').click()
        ready.wait_for(state='detached')
        like.get_by_role('button', name='Approve', exact=True).click()
        ready.locator('[data-comment="like"].approved').wait_for()
        like.get_by_role('button', name='Unapprove').click()
        ready.wait_for(state='detached')
        # Whoever takes part can be picked, also from the shorter list where nothing of theirs waits.
        page.locator('.inbox-switch button', has_text='Needs me').click()
        assert not card(page, 'thread:23').count()
        listen(page, 'Maja Lind')
        assert page.locator('.comments .comment').count() == 1
        page.get_by_role('button', name='All discussions').click()
        for tid in (21, 22, 23):
            card(page, f'thread:{tid}').wait_for()
        assert not card(page, 'thread:24').count() and 'We should preserve' in whole.inner_text()
        listen(page)
        small.get_by_title('Discard draft').click()
        small.wait_for(state='detached')
        assert like.count() == 1
        leave(page)
    return scenario


def staying(bench):
    """A comment stays where it was written, and the text keeps a hint of every other."""
    def scenario(page, click, screen):
        enter(page)
        page.locator('.preview-pane p', has_text='Part 5 says').dblclick()
        page.locator('.selection-menu').get_by_role('button', name='Comment').click()
        page.locator('.paper-thread textarea').fill('Say who is told.')
        page.locator('.paper-thread').get_by_label('Approve right away').check()
        page.locator('.paper-thread').get_by_role('button', name='Save & approve').click()
        here = page.locator('.paper-thread .comment', has_text='Say who is told.')
        here.wait_for()
        key = here.get_attribute('data-comment')
        assert pin(page, key).locator('.ready').count(), 'The number says that it is approved'
        page.locator('.comments .pin-trail', has_text='Say who is told.').get_by_text('In the text').wait_for()
        screen('discussion-stays')
        here.get_by_role('button', name='Unapprove').click()
        here.get_by_role('button', name='Approve', exact=True).click()
        here.get_by_role('button', name='Unapprove').wait_for()
        # On Azure it has another name. It stays where it was written.
        page.evaluate(SETTLE)
        stored = json.loads(bench.path.read_text('utf-8'))
        op = stored['draft_operations'][key]
        op.update(status='Submitted', published_thread_id=50, published_comment_id=1)
        stored['threads']['items'].append(dict(id=50, status='Active', file_path='Design.md', line_start=op['line_start'], line_end=op['line_end'], comments=[
            dict(id=1, thread_id=50, author=dict(id='me', name='You', kind='person'), body=op['body'], created_at=op['created_at'], updated_at=op['updated_at'])]))
        stored['revision'] += 1
        bench.path.write_text(json.dumps(stored), 'utf-8')
        page.locator('.paper-thread [data-comment="thread:50"]').wait_for()
        page.locator('.paper-thread').get_by_label('Show in the text').click()
        here.wait_for(state='detached')
        # What is done is still hinted at.
        done = pin(page, 'thread:22')
        assert 'quiet' in done.get_attribute('class') and 'Closed in Azure' in done.get_attribute('title') and 'Maja Lind' in done.get_attribute('title')
        assert not done.inner_text().strip()
        assert 'quiet' not in pin(page, 'ai-1').get_attribute('class')
        card(page, 'ai-1').hover()
        card(page, 'ai-1').get_by_label('Show in the text').click()
        inline(page, 'ai-1').get_by_label('Mark reviewed').click()
        inline(page, 'ai-1').wait_for(state='detached')
        assert 'Reviewed by you' in pin(page, 'ai-1').get_attribute('title') and 'quiet' in pin(page, 'ai-1').get_attribute('class')
        page.mouse.move(5, 5)
        screen('discussion-hints')
        # Left out of the list, it still opens in the text, and the list stays as it is.
        page.locator('.inbox-switch button', has_text='Needs me').click()
        assert not card(page, 'ai-1').count()
        soon(page, lambda: 'Not in this list' in pin(page, 'ai-1').get_attribute('title'))
        pin(page, 'ai-1').click()
        inline(page, 'ai-1').get_by_text('The limit is missing here.').wait_for()
        assert page.locator('.inbox-switch button', has_text='Needs me').get_attribute('aria-pressed') == 'true'
        pin(page, 'ai-1').click()
        inline(page, 'ai-1').wait_for(state='detached')
        page.get_by_role('button', name='All discussions').click()
        card(page, 'ai-1').get_by_role('button', name='Restore').click()
        soon(page, lambda: 'quiet' not in pin(page, 'ai-1').get_attribute('class'), 'It counts again')
        # Marked as reviewed, a discussion takes along what is prepared for it.
        card(page, 'thread:21').get_by_label('Mark reviewed').click()
        soon(page, lambda: 'quiet' in pin(page, 'thread:21').get_attribute('class'))
        card(page, 'thread:21').get_by_role('button', name='Restore').click()
        soon(page, lambda: 'quiet' not in pin(page, 'thread:21').get_attribute('class'))
        leave(page)
    return scenario


def density(bench):
    """Whole, short or one line: for all, or for one."""
    def scenario(page, click, screen):
        enter(page)

        def choose(name):
            page.get_by_title('Arrange comments').click()
            page.get_by_role('dialog', name='Arrange comments').get_by_role('button', name=name, exact=True).click()
        choose('One line')
        rows = page.locator('.comments .comment.compact')
        soon(page, lambda: rows.count() == 6, rows.count)
        assert all(r.bounding_box()['height'] < 40 for r in rows.all())
        line = card(page, 'thread:21')
        assert '2' in line.locator('.replies').inner_text() and line.locator('.author-face').count() == 2
        assert line.locator('.prepared').count() == 1 and card(page, 'thread:22').locator('.settled').count() == 1
        assert '@Maja Lind could this be simpler?' in card(page, 'thread:24').inner_text()
        screen('discussion-lines')
        # The one being read is open. The next one closes it.
        line.locator('.line').click()
        line.get_by_text('Agree.').wait_for()
        card(page, 'thread:23').locator('.line').click()
        card(page, 'thread:23').get_by_text('It retries.').wait_for()
        assert 'compact' in line.get_attribute('class')
        # Unless something is being written in it.
        card(page, 'thread:23').get_by_role('button', name='Reply', exact=True).click()
        card(page, 'thread:23').locator('textarea').fill('How often?')
        line.locator('.line').click()
        line.get_by_text('Agree.').wait_for()
        assert card(page, 'thread:23').locator('textarea').input_value() == 'How often?'
        card(page, 'thread:23').get_by_role('button', name='Cancel').click()
        line.hover()
        line.get_by_title('Minimize comment').click()
        soon(page, lambda: 'compact' in line.get_attribute('class'))
        # In the text it is whole, however short the list is.
        line.locator('.annotation-index').click()
        inline(page, 'thread:21').get_by_text('Agree.').wait_for()
        page.locator('.comments .pin-trail').click()
        choose('Short')
        soon(page, lambda: page.locator('.comments .comment.minimized').count() == 6)
        screen('discussion-short')
        choose('Whole')
        soon(page, lambda: not page.locator('.comments .comment:is(.minimized, .compact)').count())
        line.hover()
        line.get_by_title('Minimize comment').click()
        assert 'minimized' in line.get_attribute('class') and page.locator('.comments .minimized').count() == 1
        line.hover()
        line.get_by_title('Only one line').click()
        assert 'compact' in line.get_attribute('class')
        line.locator('.line').click()
        line.get_by_text('Agree.').wait_for()
        choose('One line')
        soon(page, lambda: rows.count() >= 5)
        leave(page)
        enter(page, None)
        assert rows.count() == 6, 'The choice is kept'
        choose('Whole')
        leave(page)
    return scenario


PASTE = """([data,name,type,text])=>{const box=document.querySelector('.composer textarea'),dt=new DataTransfer(),bytes=Uint8Array.from(atob(data),c=>c.charCodeAt(0));
    dt.items.add(new File([bytes],name,{type}));if(text)dt.setData('text/plain',text);
    return box.dispatchEvent(new ClipboardEvent('paste',{clipboardData:dt,bubbles:true,cancelable:true}))}"""


def files(bench):
    """Pictures and files in comments: added, seen, taken out again, and announced before they go anywhere."""
    def scenario(page, click, screen):
        enter(page)
        # Others attached a picture, a recording and one that is gone.
        thread = card(page, 'thread:22')
        shown = thread.locator('img.shown-file').first
        soon(page, lambda: shown.evaluate('i=>i.naturalWidth') == 320)
        soon(page, lambda: thread.locator('img.missing').count() == 1)
        assert 'It was deleted.' in thread.locator('img.missing').get_attribute('title')
        assert not thread.locator('img[src^="http"]').count(), 'Nothing is loaded around the bridge'
        shown.click()
        page.locator('.file-viewer img').wait_for()
        screen('file-viewer')
        page.locator('.file-viewer img').click()
        assert page.locator('.file-viewer').get_attribute('data-full') == 'true'
        page.get_by_title('Close dialog').click()
        thread.locator('.file-link.video').click()
        page.locator('.file-viewer').wait_for()
        page.get_by_text('This recording can’t be played here.').wait_for()
        page.get_by_role('button', name='Open in the browser').wait_for()
        page.get_by_title('Close dialog').click()

        # Paste a screenshot into an answer.
        thread = card(page, 'thread:24')
        thread.get_by_role('button', name='Reply', exact=True).click()
        box = page.locator('.composer textarea')
        box.fill('It looks like this:')
        shot = base64.b64encode(picture((200, 90, 90))).decode()
        assert page.evaluate(PASTE, [shot, 'image.png', 'image/png', 'Cells from a table']), 'Text on the clipboard is pasted as text'
        assert not page.evaluate(PASTE, [shot, 'image.png', 'image/png', ''])
        strip = page.locator('.file-strip li')
        strip.first.wait_for()
        text = box.input_value()
        assert text.startswith('It looks like this:\n![screenshot.png](attachment:') and text.endswith('/screenshot.png)'), text
        soon(page, lambda: strip.locator('img').count() == 1)
        # Files from a dialog. What Azure doesn't take is refused with a reason, and the others arrive.
        page.locator('.composer input[type=file]').set_input_files([
            dict(name='run [1].txt', mimeType='text/plain', buffer=b'It ran.'), dict(name='tool.exe', mimeType='application/octet-stream', buffer=b'MZ'),
            dict(name='fake.png', mimeType='image/png', buffer=b'no picture')])
        soon(page, lambda: strip.count() == 2)
        page.locator('.toast', has_text='isn’t a PNG picture').or_(page.locator('.toast', has_text="isn't a PNG picture")).wait_for()
        assert '[run (1).txt](attachment:' in box.input_value() and '/run-1.txt)' in box.input_value(), box.input_value()
        screen('file-composer')
        page.locator('.composer').get_by_role('button', name='Preview').click()
        soon(page, lambda: page.locator('.composer img.shown-file').evaluate('i=>i.naturalWidth') == 320)
        page.locator('.composer').get_by_role('button', name='Write').click()
        strip.nth(1).get_by_title('Remove').or_(strip.nth(1).locator('.icon')).first.click()
        soon(page, lambda: strip.count() == 1)
        assert 'run-1.txt' not in box.input_value()
        box.press('Control+z')
        soon(page, lambda: strip.count() == 2)
        page.locator('.composer').get_by_label('Approve right away').check()
        page.locator('.composer').get_by_role('button', name='Save & approve').click()
        answer = thread.locator('.response')
        soon(page, lambda: answer.locator('img.shown-file').count() == 1 and answer.locator('img.shown-file').evaluate('i=>i.naturalWidth') == 320)
        assert answer.locator('.file-link', has_text='run (1).txt').count() == 1
        body = next(o['body'] for o in bench.session()['draft_operations'].values() if 'It looks like this' in (o.get('body') or ''))
        assert body.count('](attachment:') == 2, body
        page.locator('.review-head button', has_text='Submit review').click()
        page.get_by_text('2 files go to Azure DevOps with it.', exact=False).wait_for()
        screen('file-submission')
        page.locator('dialog').get_by_role('button', name='Cancel').click()
        # The whole list is in Details.
        page.locator('.inspector-tabs button', has_text='Details').click()
        page.locator('.attached-file', has_text='steps.pdf').wait_for()
        assert page.locator('.attached-file').count() == 2
        screen('file-details')
        page.locator('.attached-file', has_text='shot-').click()
        page.locator('.file-viewer img').wait_for()
        page.get_by_title('Close dialog').click()
        assert len(bench.fetched) == len(set(bench.fetched)) + bench.fetched.count(ATTACHED + 'gone.png') - 1, bench.fetched
        leave(page)
    return scenario


def fixture(desk, path, root):
    local = desk.request('local', path=str(root), mode='staged')
    url = seed_azure(desk.request('open', url=local)['session'], path.parent)
    s = json.loads(path.read_text('utf-8'))
    at, commit = s['updated_at'], s['iteration']['source_commit']
    people = dict(me='You', **{MAJA: 'Maja Lind', NOAM: 'Noam Adar'})

    def line(part):
        return 5 + 4 * part

    def thread(tid, part, status, *said):
        return dict(id=tid, status=status, file_path='Design.md', line_start=line(part), line_end=line(part), published_at=at, comments=[
            dict(id=i, thread_id=tid, author=dict(id=who, name=people[who], kind='person'), body=body, created_at=at, updated_at=at) for i, (who, body) in enumerate(said, 1)])

    def draft(kind='Comment', **more):
        return dict(dict(operation_type=kind, status='Draft', author='Ai', author_name='PowerReviewer/default', side='right', created_at=at, updated_at=at, outdated=False, reviewed_commit=commit), **more)
    s['pull_request'].update(title='Write the design', author=dict(name='Noam Adar', id=NOAM))
    s['threads'] = dict(items=[
        thread(21, 3, 'Active', ('me', 'We should preserve the state. We can create a small table for it.'), (MAJA, 'Agree.'), (NOAM, 'Added a task for the activation API.' + ' It keeps the state.' * 30)),
        thread(22, 6, 'Fixed', (MAJA, f'Name the owner of this step.\n\n![shot]({ATTACHED}shot-01234567.png)\n\n![old]({ATTACHED}gone.png)\n\n[the run]({ATTACHED}run.mp4)'), (NOAM, 'Done.')),
        thread(23, 9, 'Active', (MAJA, 'What happens after a timeout?'), (NOAM, 'It retries.')),
        thread(24, 12, 'Active', ('me', f'@<{MAJA}> could this be simpler?'))], unread={})
    s['draft_operations'] = {
        'ai-1': draft(file_path='Design.md', line_start=line(15), line_end=line(15), body='The limit is missing here.'),
        'like': draft('CommentReaction', thread_id=21, comment_id=3, reaction='Like', note='The task covers the request.'),
        'mine': draft(file_path='Design.md', line_start=line(18), line_end=line(18), body='Mention the fallback.', author='User', author_name=None),
    }
    path.write_text(json.dumps(s), encoding='utf-8')
    return url


def main():
    CAPTURES.mkdir(parents=True, exist_ok=True)
    temp = Path(os.environ.get('LOCALAPPDATA', '')) / 'Temp/opencode'
    only = [name for name in sys.argv[1:] if not name.startswith('-')]
    for part in (reading, talking, replying, threads, staying, density, files):
        if only and part.__name__ not in only:
            continue
        with tempfile.TemporaryDirectory(dir=temp if temp.exists() else None) as tmp:
            root = Path(tmp)
            cfg = root / 'PowerReview'
            cfg.mkdir()
            env = dict(os.environ, XDG_CONFIG_HOME=tmp, XDG_DATA_HOME=tmp, POWERREVIEW_WORKSPACE='default', POWERREVIEW_STUDIO_CONFIG=str(cfg / 'studio.json'), STUDIO_TEST_OFFLINE='')
            (cfg / 'studio.json').write_text(json.dumps(dict(refresh_minutes=0, connections=[], theme='dark')))
            (cfg / 'powerreview.json').write_text(json.dumps(dict(auth=dict(azdo=dict(method='pat', pat_env_var='STUDIO_TEST_OFFLINE')))))

            def git(*args):
                subprocess.run(['git', *args], cwd=root, env=env, check=True, capture_output=True)
            git('init', '-b', 'main')
            git('config', 'user.name', 'Studio')
            git('config', 'user.email', 'test@example.org')
            (root / 'Design.md').write_text('# Old\n')
            git('add', 'Design.md')
            git('commit', '-m', 'initial')
            text = ['# Design', '', 'Start here. [Go to part 30](#part-30) when in a hurry.', '']
            for n in range(1, PARTS + 1):
                text += [f'## Part {n}', '', f'Part {n} says what the service does next, in order.' + (' Read [and on to part 12](#part-12).' if n == 30 else ''), '']
            (root / 'Design.md').write_text('\n'.join(text))
            git('add', 'Design.md')
            path = cfg / 'sessions/azdo_example_team_commerce_4242.json'
            desk = Desk(env)
            try:
                url = fixture(desk, path, root)
            finally:
                desk.close()
            desk = Desk(env)
            try:
                bench = Bench(desk, url, path)
                browser(bench, url, root / 'Design.md', CAPTURES, scenario=part(bench))
            finally:
                desk.close()
        print(f'{part.__name__} passed', flush=True)
    print('Studio discussion contract passed.')


if __name__ == '__main__':
    main()
