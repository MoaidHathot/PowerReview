"""The workbench around a review: tabs, live AI status, dividers, lists, own PR status, news, faces and floating notes.

Name scenarios on the command line to run only those, e.g. `studio_workbench.py notes`.
Runs the real bridge on disposable Git objects. Azure, photos and the review queue are scripted; nothing leaves the machine.
"""
import base64
import copy
from datetime import datetime, timedelta, timezone
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

from studio_contract import browser, CAPTURES, Desk, DOT, everything, seed_azure

BASE = 'https://dev.azure.com/example/team/_git/Commerce/pullrequest/'
FACE = '3f2504e0-4f89-11d3-9a0c-0305e82c3301'
PLAIN = '3f2504e0-4f89-11d3-9a0c-0305e82c3302'
SETTLE = 'new Promise(done=>requestAnimationFrame(()=>requestAnimationFrame(()=>requestAnimationFrame(done))))'


class Bench:
    """Everything local is real. Remote answers come from here and are recorded."""
    def __init__(self, desk, sessions):
        self.desk = desk
        self.sessions = sessions
        self.jobs = []
        self.asked = []
        self.states = []
        self.refuse = None
        self.leftovers = 0

    def job(self, state='running', number=4242, **progress):
        now = datetime.now(timezone.utc)
        p = dict(iteration='1', phase='Investigating', planned=8, completed=3, active=['a', 'b'], last=now.isoformat(), wait_seconds=0, restored=0,
                 agents=4, tools=9, experiments=0, retries=0, slices=[])
        p.update(progress)
        return dict(id=f'job-{state}', state=state, incomplete=False, ready=state == 'complete', has_report=False, external=False, seconds=7200, agent_seconds=2400,
                    attempt=1, profile='default', model='gpt-6.3-astra', created=(now - timedelta(minutes=2)).isoformat(), started=(now - timedelta(minutes=1)).isoformat(),
                    ended=now.isoformat() if state == 'complete' else None, progress=p,
                    assignment=dict(address=BASE.replace('dev.azure.com/example', 'example.visualstudio.com') + str(number), title='Check inventory before checkout'))

    def request(self, method, **a):
        if method == 'queue':
            return copy.deepcopy(self.jobs)
        if method == 'path_leftovers':
            return self.leftovers
        if method == 'path_cleanup':
            if self.refuse:
                raise ValueError(self.refuse)
            self.leftovers = 0
            return 1
        if method == 'faces':
            self.asked += a['ids']
            return {i: 'data:image/png;base64,' + DOT if i == FACE else None for i in a['ids']}
        if method == 'pr_state':
            self.states.append((a['url'].rsplit('/', 1)[-1], a['action']))
            if self.refuse:
                raise ValueError(self.refuse)
            # The engine saves what Azure confirmed before it answers.
            abandoned, draft = a['action'] == 'abandon', a['action'] == 'draft'
            file = self.sessions / f"azdo_example_team_commerce_{self.states[-1][0]}.json"
            s = json.loads(file.read_text('utf-8'))
            s['pull_request'].update(status='Abandoned' if abandoned else 'Active', is_draft=draft)
            s['revision'] += 1
            file.write_text(json.dumps(s), encoding='utf-8')
            return dict(url=a['url'], status='abandoned' if abandoned else 'active', draft=draft, at=datetime.now(timezone.utc).isoformat(),
                        view=self.desk.request('session', url=a['url']))
        assert method not in ('vote', 'submit', 'activity', 'refresh', 'enqueue', 'chat', 'checks'), method
        return self.desk.request(method, **a)


def leftovers(bench):
    def scenario(page, click, screen):
        # Entries that C# experiments of earlier versions left in the PATH go when the user says so.
        offer = page.locator('dialog[open]', has_text='Clean up your Windows PATH?')
        assert not offer.count()
        bench.leftovers = 140
        page.reload()
        offer.get_by_text('140 are still listed', exact=False).wait_for()
        screen('path-offer')
        offer.get_by_role('button', name='Not now').click()
        offer.wait_for(state='detached')
        assert bench.leftovers == 140
        bench.leftovers = 1
        page.reload()
        offer.get_by_text('One is still listed', exact=False).wait_for()
        bench.refuse = 'Access to the registry key is denied.'
        offer.get_by_role('button', name='Remove 1 entry').click()
        offer.get_by_text(bench.refuse, exact=True).wait_for()
        bench.refuse = None
        offer.get_by_role('button', name='Remove 1 entry').click()
        offer.wait_for(state='detached')
        page.locator('.toast', has_text='Your PATH is clean again').wait_for()
        page.reload()
        page.locator('.subject', has_text='#4242').wait_for()
        assert bench.leftovers == 0 and not offer.count()
    return scenario


def row(page, number):
    return page.locator('.pr-row', has_text=f'#{number}')


def tab(page, text):
    return page.locator('.tab', has_text=text)


def tabs(bench):
    def scenario(page, click, screen):
        # Ctrl+K goes straight to the address box.
        page.locator('.subject', has_text='#4242').wait_for()
        page.keyboard.press('Control+k')
        page.locator('dialog[open]').wait_for()
        assert page.evaluate("document.activeElement.placeholder") == 'Paste a link or type #12345'
        page.keyboard.press('Escape')
        page.locator('.subject', has_text='#4242').click()
        code = page.locator('.modified .view-line', has_text='stock1 ')
        code.first.wait_for()
        everything(page)
        card = page.locator('.comments [data-comment="thread:12"]')
        card.get_by_role('button', name='Reply', exact=True).click()
        card.locator('textarea').fill('Half a thought')
        page.locator('.modified .view-line').first.click()
        page.keyboard.press('Control+End')
        last = page.locator('.modified .view-line', has_text='stock130 ')
        last.first.wait_for()
        # The queue opens over the review instead of replacing it.
        page.locator('.queue-counter', has_text='1 AI review running').click()
        tray = page.get_by_role('dialog', name='AI reviews')
        tray.get_by_text('Investigating 3 of 8', exact=False).wait_for()
        assert page.locator('.review-head').is_visible()
        screen('workbench-tray')
        tray.get_by_role('button', name='All AI reviews', exact=False).click()
        page.locator('.runs .job').wait_for()
        assert not page.locator('.review-head').is_visible() and tab(page, 'Check inventory').is_visible()
        # Back means where you were, exactly as you left it.
        page.keyboard.press('Alt+ArrowLeft')
        last.first.wait_for()
        assert card.locator('textarea').input_value() == 'Half a thought'
        assert page.locator('.home-tab').inner_text().split()[0] == 'Inbox'
        page.keyboard.press('Alt+ArrowRight')
        page.locator('.runs .job').wait_for()
        tab(page, 'Check inventory').locator('[role=tab]').click()
        last.first.wait_for()
        # A second review gets its own tab. Neither disturbs the other.
        page.keyboard.press('Control+1')
        page.locator('.sidebar button', has_text='Review history').click()
        page.locator('.subject', has_text='#4300').click()
        page.locator('.review-title h1', has_text='Ship the ledger').wait_for()
        assert page.locator('.tab').count() == 3
        page.keyboard.press('Control+2')
        page.locator('.review-title h1:visible', has_text='Check inventory').wait_for()
        last.first.wait_for()
        page.keyboard.press('Control+Tab')
        page.locator('.review-title h1:visible', has_text='Ship the ledger').wait_for()
        page.keyboard.press('Control+w')
        page.locator('.review-title h1:visible', has_text='Check inventory').wait_for()
        assert page.locator('.tab').count() == 2
        assert card.locator('textarea').input_value() == 'Half a thought'
        # Even a closed tab gives back what was being written.
        page.get_by_title('Close PR view').click()
        page.locator('.sidebar').wait_for()
        page.keyboard.press('Control+1')
        page.locator('.sidebar button', has_text='Inbox').first.click()
        page.locator('.subject', has_text='#4242').click()
        everything(page)
        assert card.locator('textarea').input_value() == 'Half a thought'
        click('Cancel')
    return scenario


def restarted(page, click, screen):
    # The strip survives a restart; a review loads when its tab is opened.
    tab(page, 'Check inventory').wait_for()
    assert page.locator('.sidebar').is_visible() and page.locator('.cockpit').count() == 0
    tab(page, 'Check inventory').locator('[role=tab]').click()
    page.locator('.modified .view-line').first.wait_for()
    page.get_by_title('Close PR view').click()


def live(bench):
    def scenario(page, click, screen):
        bench.jobs = []
        page.reload()
        page.locator('.subject', has_text='#4242').click()
        status = page.locator('.ai-status')
        status.get_by_text('No AI review yet').wait_for()
        page.locator('.inspector-tabs button', has_text='Agent').click()
        # Started elsewhere, under the other name of the same organization.
        bench.jobs = [bench.job()]
        status.get_by_text('Investigating 3 of 8').wait_for()
        assert not page.locator('.run-ai').count(), 'A pull request cannot race its own review'
        assert tab(page, 'Check inventory').locator('.tab-progress').is_visible()
        bench.jobs = [bench.job(completed=5)]
        status.get_by_text('Investigating 5 of 8').wait_for()
        screen('workbench-live')
        page.keyboard.press('Control+1')
        news = row(page, 4242).locator('.news')
        news.get_by_text('Investigating 5 of 8', exact=False).wait_for()
        page.locator('.brief button', has_text='AI review is running').wait_for()
        bench.jobs = [bench.job(completed=7)]
        news.get_by_text('Investigating 7 of 8', exact=False).wait_for()
        bench.jobs = [bench.job('failed')]
        bench.jobs[0].update(error='The model endpoint closed the connection.')
        news.get_by_text('AI review failed').wait_for()
        page.keyboard.press('Control+2')
        status.get_by_text('The model endpoint closed the connection.').wait_for()
        page.get_by_role('button', name='Retry review…').wait_for()
        page.get_by_title('Close PR view').click()
    return scenario


def drag(page, handle, by):
    box = page.get_by_label(handle).bounding_box()
    x, y = box['x'] + box['width'] / 2, box['y'] + 160
    page.mouse.move(x, y)
    page.mouse.down()
    for i in range(1, 9):
        page.mouse.move(x + by * i / 8, y + i)
    page.mouse.up()
    page.evaluate(SETTLE)


def dividers(page, click, screen):
    # Losing pointer capture in the middle of a drag must not end it.
    page.evaluate('''()=>{Element.prototype.setPointerCapture=function(){};Element.prototype.hasPointerCapture=()=>false;
        window.addEventListener('pointermove',e=>e.target.dispatchEvent(new PointerEvent('lostpointercapture',{bubbles:true})),true)}''')
    page.locator('.subject', has_text='#4242').click()
    page.locator('.modified .view-line').first.wait_for()
    def width(name):
        return page.locator(name).bounding_box()['width']
    a, b = width('.inspector'), width('.explorer')
    drag(page, 'Resize inspector', -130)
    assert abs(width('.inspector') - a - 130) < 3, (a, width('.inspector'))
    drag(page, 'Resize file list', 90)
    assert abs(width('.explorer') - b - 90) < 3, (b, width('.explorer'))
    assert not page.evaluate('document.documentElement.dataset.resizing')
    # A quick drag delivers its last step only with the release. A click is no drag.
    quick = '''([label,by])=>{const h=document.querySelector(`[aria-label="${label}"]`),r=h.getBoundingClientRect(),x=r.x+r.width/2,y=r.y+90;
        const send=(type,x,buttons)=>h.dispatchEvent(new PointerEvent(type,{bubbles:true,cancelable:true,clientX:x,clientY:y,button:0,buttons}));
        send('pointerdown',x,1);send('pointermove',x+by/2,1);send('pointerup',x+by,0)}'''
    page.evaluate(quick, ['Resize inspector', 60])
    page.evaluate(SETTLE)
    assert abs(width('.inspector') - a - 70) < 3, (a, width('.inspector'))
    page.evaluate(quick, ['Resize inspector', -60])
    page.get_by_label('Resize file list').dblclick()
    page.evaluate(SETTLE)
    assert abs(width('.explorer') - b) < 3 and abs(width('.inspector') - a - 130) < 3
    page.get_by_label('Resize file list').click()
    page.evaluate(SETTLE)
    assert not page.locator('.explorer').evaluate('e=>e.style.width'), 'A click leaves the responsive width alone'
    page.locator('.file-name', has_text='Guide.md').click()
    page.locator('.canvas.both .preview-pane h1').wait_for()
    left = width('.source-pane')
    drag(page, 'Resize raw and rendered text', 150)
    assert abs(width('.source-pane') - left - 150) < 4, (left, width('.source-pane'))
    page.locator('.inspector-tabs button', has_text='Discuss').click()
    screen('workbench-dividers')
    page.get_by_title('Close PR view').click()
    page.locator('.sidebar').wait_for()
    page.locator('.subject', has_text='#4242').click()
    page.locator('.canvas.both .preview-pane h1').wait_for()
    assert abs(width('.inspector') - a - 130) < 3 and abs(width('.source-pane') - left - 150) < 4, 'Sizes are remembered'
    page.get_by_label('Resize raw and rendered text').press('Enter')
    page.get_by_title('Close PR view').click()


def lists(page, click, screen):
    page.locator('.sidebar button', has_text='Review history').click()
    titles = page.locator('.subject b')
    page.locator('.group-head').first.wait_for()
    page.get_by_label('Group reviews').select_option('author')
    groups = page.locator('.group-head button > span:not(.face)')
    names = groups.all_inner_texts()
    assert names.count('Alex Chen') == 1 and names.count('You') == 1, names
    page.get_by_label('Group reviews').select_option('status')
    assert 'Draft' in groups.all_inner_texts() and 'Merged' in groups.all_inner_texts()
    page.get_by_label('Group reviews').select_option('none')
    assert not page.locator('.group-head').count()
    click('Sort by Pull request')
    names = titles.all_inner_texts()
    assert names == sorted(names, key=str.casefold), names
    click('Sort by Pull request')
    assert titles.all_inner_texts() == names[::-1]
    click('Sort by Created')
    dates = [t.get_attribute('datetime') for t in page.locator('.row-dates time:last-child').all()]
    assert dates == sorted(dates, reverse=True), dates
    page.get_by_label('Group reviews').select_option('repository')
    page.locator('.group-head button', has_text='Commerce').click()
    page.locator('.subject', has_text='Check inventory').wait_for(state='detached')
    # The arrangement is kept. Keyboard control works from anywhere in a list.
    page.reload()
    page.locator('.sidebar button', has_text='Review history').click()
    page.locator('.group-head button[aria-expanded=false]').click()
    page.locator('.subject', has_text='Check inventory').wait_for()
    page.keyboard.press('j')
    page.keyboard.press('j')
    page.keyboard.press('k')
    assert page.locator('.pr-row.at').count() == 1 and page.locator('.pr-row:not(.labels)').first.get_attribute('class').find(' at') > 0
    page.keyboard.press('x')
    page.locator('.feed-footer', has_text='1 selected').wait_for()
    page.keyboard.press('x')
    page.keyboard.press('/')
    page.keyboard.type('ledger')
    page.locator('.subject', has_text='Check inventory').wait_for(state='detached')
    assert titles.all_inner_texts() == ['Ship the ledger']
    # Reading one and coming back leaves the list as it was.
    titles.first.click()
    page.locator('.review-title h1', has_text='Ship the ledger').wait_for()
    page.keyboard.press('Alt+ArrowLeft')
    page.locator('.subject').first.wait_for()
    assert titles.all_inner_texts() == ['Ship the ledger'] and page.get_by_placeholder('Search reviews').input_value() == 'ledger'
    page.locator('.tab-close').click()
    page.keyboard.press('/')
    page.keyboard.press('Escape')
    page.locator('.subject', has_text='#4242').wait_for()
    page.locator('.subject', has_text='#4242').click(button='right')
    page.get_by_role('menuitem', name='Copy link').wait_for()
    screen('workbench-menu')
    page.keyboard.press('Escape')
    page.get_by_role('menu').wait_for(state='detached')
    # Reading a pull request lowers its rank. It still waits where it was clicked.
    page.get_by_label('Group reviews').select_option('none')
    page.get_by_label('Sort reviews').select_option('attention')
    names = titles.all_inner_texts()
    assert names[0] == 'Check inventory before checkout', names
    titles.first.click()
    page.get_by_role('button', name='Mark replies read').click()
    page.get_by_role('button', name='Mark replies read').wait_for(state='detached')
    page.keyboard.press('Alt+ArrowLeft')
    row(page, 4242).locator('.news').get_by_label('Nothing new').wait_for()
    assert titles.all_inner_texts() == names
    page.locator('.tab-close').click()
    page.keyboard.press('Control+1')
    page.get_by_label('Workspace', exact=True).click()
    page.get_by_role('dialog', name='Workspaces').get_by_text('6 saved PRs', exact=False).wait_for()
    screen('workbench-workspaces')


def status(bench):
    def scenario(page, click, screen):
        mine = page.locator('.sidebar button', has_text='My pull requests')
        mine.click()
        state = row(page, 4300).locator('button.pr-status')
        assert state.inner_text() == 'Draft'
        state.click()
        page.get_by_role('menuitem', name='Publish').click()
        page.locator('.toast', has_text='#4300 is published').wait_for()
        assert state.inner_text() == 'Active' and bench.states == [('4300', 'publish')]
        click('Undo')
        page.locator('.toast', has_text='#4300 is a draft again').wait_for()
        assert state.inner_text() == 'Draft' and bench.states[-1] == ('4300', 'draft')
        # Closing a pull request, or dropping the votes it has, asks first.
        state.click()
        screen('workbench-status')
        page.get_by_role('menuitem', name='Abandon').click()
        page.locator('dialog').get_by_role('button', name='Cancel').click()
        assert len(bench.states) == 2
        voted = row(page, 4301).locator('button.pr-status')
        voted.click()
        page.get_by_role('menuitem', name='Return to draft').click()
        page.locator('dialog', has_text='clears the votes').get_by_role('button', name='Cancel').click()
        assert len(bench.states) == 2
        bench.refuse = 'Azure DevOps refused the change.'
        voted.click()
        page.get_by_role('menuitem', name='Abandon').click()
        page.locator('dialog').get_by_role('button', name='Abandon', exact=True).click()
        page.locator('dialog .warning', has_text='refused the change').wait_for()
        page.locator('dialog').get_by_role('button', name='Cancel').click()
        assert voted.inner_text() == 'Active'
        bench.refuse = None
        # The same control sits in the open review. Other people's PRs only show their status.
        page.locator('.subject', has_text='#4300').click()
        head = page.locator('.review-head button.pr-status')
        head.click()
        page.get_by_role('menuitem', name='Abandon').click()
        page.locator('dialog').get_by_role('button', name='Abandon', exact=True).click()
        page.locator('.toast', has_text='#4300 is abandoned').wait_for()
        page.keyboard.press('Control+1')
        row(page, 4300).locator('button.pr-status', has_text='Abandoned').wait_for()
        page.locator('.sidebar button', has_text='Inbox').first.click()
        page.locator('.subject', has_text='#4242').click()
        page.locator('.review-head span.pr-status', has_text='Active').wait_for()
        page.locator('.head-strip .signoff').filter(visible=True).click()
        panel = page.get_by_role('dialog', name='Approvals')
        panel.get_by_role('heading', name='Must approve').wait_for()
        assert 'Avery' in panel.locator('section').first.inner_text()
        assert page.locator('.head-strip .signature.required').filter(visible=True).count() == 1
        screen('workbench-approvals')
        page.keyboard.press('Escape')
        while page.locator('.tab-close').count():
            page.locator('.tab-close').first.click()
    return scenario


def news(bench, change):
    def scenario(page, click, screen):
        cell = row(page, 4242).locator('.news')
        page.locator('.subject', has_text='#4242').click()
        page.locator('.modified .view-line').first.wait_for()
        assert not page.locator('.since').count(), 'The first look is a baseline'
        page.keyboard.press('Control+1')
        change()
        page.reload()
        cell.get_by_text('1 reply to you').wait_for()
        assert 'Avery approved' in cell.inner_text() and '1 like' in cell.inner_text()
        assert row(page, 4242).get_attribute('class').find('wants') > 0
        assert tab(page, 'Check inventory').locator('.news-count').inner_text() == '3'
        screen('workbench-news')
        page.locator('.subject', has_text='#4242').click()
        strip = page.locator('.since')
        strip.get_by_role('button', name='1 reply to you').click()
        fresh = page.locator('.comments [data-comment="thread:12"] .reply.new')
        fresh.get_by_text('Reordered, please look again.').wait_for()
        strip.get_by_role('button', name='All activity').click()
        feed = page.locator('.activity-feed')
        assert feed.locator('li.new').count() == 3
        assert 'Alex liked your comment' in feed.inner_text() and 'Avery approved' in feed.inner_text()
        assert 'Reordered, please look again.' in feed.inner_text(), 'Entries quote the comment they are about'
        screen('workbench-activity')
        # A glance is not a visit. Reading for a while is.
        page.keyboard.press('Control+1')
        assert '1 reply to you' in cell.inner_text()
        page.keyboard.press('Control+2')
        strip.wait_for()
        page.evaluate('()=>{const now=Date.now;Date.now=()=>now()+6000}')
        page.keyboard.press('Control+1')
        cell.get_by_text('unread reply').wait_for()
        assert 'approved' not in cell.inner_text()
        page.keyboard.press('Control+2')
        strip.wait_for(state='detached')
        feed.get_by_text('Nothing new since', exact=False).wait_for()
        assert not feed.locator('li.new').count() and feed.locator('li').count() == 3
        page.locator('.inspector-tabs button', has_text='Discuss').click()
        page.get_by_title('Close PR view').click()
    return scenario


def faces(bench):
    def scenario(page, click, screen):
        author = row(page, 4242).locator('.person .face')
        author.locator('img').wait_for()
        assert bench.asked.count(FACE) == 1 and 'me' not in bench.asked, 'One request serves every face; ids that are not people are never sent'
        assert row(page, 4242).locator('.signature .face', has_text='A').count() == 1, 'No photo: initials'
        page.locator('.subject', has_text='#4242').click()
        page.locator('.head-facts .author img').wait_for()
        tab(page, 'Check inventory').locator('.face img').wait_for()
        everything(page)
        page.locator('.comments [data-comment="thread:12"] .reply .face img').wait_for()
        assert bench.asked.count(FACE) == 1
        page.get_by_title('Close PR view').click()
    return scenario


def notes(page, click, screen):
    page.locator('.subject', has_text='#4242').click()
    everything(page)
    page.locator('.file-name', has_text='Guide.md').click()
    paper = page.locator('.preview-pane')
    paper.locator('h1').wait_for()
    page.locator('.comments [data-comment="thread:30"] .markdown p').first.click()
    page.locator('.source-pane .focus-strip').first.wait_for()
    page.locator('.comments [data-comment="thread:30"]').get_by_title('Float comment').click()
    note = page.locator('.floating-note')
    chip = page.locator('.edge-chip')
    tail = page.locator('.notes .tail')

    def place(selector):
        """Put the note in the middle of a pane."""
        pane = page.locator(selector).bounding_box()
        head = note.locator('.comment-head').bounding_box()
        x, y = head['x'] + 70, head['y'] + 12
        page.mouse.move(x, y)
        page.mouse.down()
        page.mouse.move(pane['x'] + pane['width'] / 2 - 110, pane['y'] + 430, steps=6)
        page.mouse.up()
        page.evaluate(SETTLE)

    def start():
        page.evaluate(SETTLE)
        d = tail.get_attribute('d') or ''
        return float(d[1:].split(',')[0]) if d else None

    def inside(selector, x):
        box = page.locator(selector).bounding_box()
        return box['x'] - 12 <= x <= box['x'] + box['width'] + 12

    def scroll(amount):
        # Monaco moves one notch of 50px per wheel event, whatever its size.
        page.locator('.source-pane').hover(position=dict(x=30, y=400))
        for _ in range(max(1, abs(amount) // 50)):
            page.mouse.wheel(0, 40 if amount > 0 else -40)
        page.wait_for_timeout(120)

    # The pane under the note owns the line, however far the reader scrolls.
    for pane in ('.source-pane', '.preview-pane'):
        place(pane)
        assert note.is_visible()
        seen = []
        for amount in (40, 40, 40, -40, -40, -40):
            scroll(amount)
            x = start()
            if x is not None:
                seen.append(x)
        assert len(seen) >= 4 and all(inside(pane, x) for x in seen), (pane, seen)
    screen('workbench-note')
    # Its line scrolls away and takes the note along. A small marker says where to.
    scroll(1500)
    note.wait_for(state='hidden')
    chip.filter(visible=True).wait_for()
    assert chip.get_attribute('data-where').startswith('above') and start() is None
    screen('workbench-note-away')
    chip.click()
    note.wait_for()
    # Pinned, it stays and its tail points the way.
    note.get_by_label('Keep in view').click()
    scroll(1500)
    chip.filter(visible=True).wait_for()
    assert note.is_visible() and start() is not None
    end = page.evaluate('''()=>{const p=document.querySelector('.notes .tail');const c=document.querySelector('.edge-chip').getBoundingClientRect();
        const m=p.getAttribute('d').slice(1).split(/[A-Z,]/).map(Number);return [m[0]-c.right,m[1]-c.top,c.height]}''')
    assert abs(end[0]) < 40 and 0 <= end[1] <= end[2], end
    screen('workbench-note-pinned')
    note.get_by_label('Keep in view').click()
    note.wait_for(state='hidden')
    scroll(-3000)
    note.wait_for()
    # Nothing disappears while it is being written in.
    note.get_by_role('button', name='Reply', exact=True).click()
    note.locator('textarea').fill('Still typing')
    scroll(1500)
    page.evaluate(SETTLE)
    assert note.is_visible()
    note.get_by_role('button', name='Cancel', exact=True).click()
    note.wait_for(state='hidden')
    chip.click()
    note.get_by_title('Return to panel').click()
    # Lifted from the panel with its line out of sight, it waits until you've been there.
    scroll(1500)
    page.locator('.comments [data-comment="thread:30"]').get_by_title('Float comment').click()
    page.evaluate(SETTLE)
    assert note.is_visible() and chip.is_visible()
    note.get_by_title('Return to panel').click()
    page.get_by_title('Close PR view').click()


def unsaved(page, click, screen):
    page.locator('.subject', has_text='#4242').click()
    page.locator('.file-name', has_text='Checkout.cs').click()
    line = page.locator('.modified .view-line', has_text='stock3 ')
    page.locator('.modified .view-line').first.wait_for()
    pane = page.locator('.modified').bounding_box()
    page.mouse.click(pane['x'] + 200, pane['y'] + 200)
    page.keyboard.press('Control+Home')
    line.first.wait_for()
    page.locator('.modified .line-numbers').filter(has_text='3').first.click()
    composer = page.locator('.code-thread textarea')
    composer.fill('Should this be a constant?')
    page.locator('.file-name', has_text='Guide.md').click()
    page.locator('.preview-pane h1').wait_for()
    page.locator('.file', has_text='Checkout.cs').locator('.unsaved').wait_for()
    screen('workbench-unsaved')
    page.locator('.file-name', has_text='Checkout.cs').click()
    composer.wait_for()
    assert composer.input_value() == 'Should this be a constant?'
    assert 'L3' in page.locator('.code-thread .mini-header').inner_text()
    assert not page.locator('.unsaved').count()
    # Reading something else in the panel doesn't put it away either.
    page.locator('.inspector-tabs button', has_text='Details').click()
    assert composer.input_value() == 'Should this be a constant?'
    page.keyboard.press('Control+1')
    page.keyboard.press('Control+2')
    composer.wait_for()
    click('Cancel')
    page.locator('.file-name', has_text='Guide.md').click()
    page.locator('.file-name', has_text='Checkout.cs').click()
    line.first.wait_for()
    assert not composer.count() and not page.locator('.unsaved').count()
    page.get_by_title('Close PR view').click()


def main():
    CAPTURES.mkdir(parents=True, exist_ok=True)
    temp = Path(os.environ.get('LOCALAPPDATA', '')) / 'Temp/opencode'
    with tempfile.TemporaryDirectory(dir=temp if temp.exists() else None) as tmp:
        root = Path(tmp)
        cfg = root / 'PowerReview'
        cfg.mkdir()
        env = dict(os.environ, XDG_CONFIG_HOME=tmp, XDG_DATA_HOME=tmp, POWERREVIEW_WORKSPACE='default',
                   POWERREVIEW_STUDIO_CONFIG=str(cfg / 'studio.json'), STUDIO_TEST_OFFLINE='')
        (cfg / 'studio.json').write_text(json.dumps(dict(refresh_minutes=0, connections=[], theme='dark', comment_layout='sidebar', projects=['example/team'])))
        (cfg / 'powerreview.json').write_text(json.dumps(dict(auth=dict(azdo=dict(method='pat', pat_env_var='STUDIO_TEST_OFFLINE')))))

        def git(*args):
            subprocess.run(['git', *args], cwd=root, env=env, check=True, capture_output=True)
        git('init', '-b', 'main')
        git('config', 'user.name', 'Studio')
        git('config', 'user.email', 'test@example.org')
        (root / 'Checkout.cs').write_text('class Stock {}\n')
        (root / 'Guide.md').write_text('# Old\n')
        git('add', 'Checkout.cs', 'Guide.md')
        git('commit', '-m', 'initial')
        (root / 'Checkout.cs').write_text(''.join(f'var stock{n} = {n};\n' for n in range(1, 131)))
        (root / 'Guide.md').write_text('# Checkout guide\n\n' + ''.join(f'## Step {n}\n\nConfirm that step {n} is complete before the order moves on.\n\n' for n in range(1, 60)))
        git('add', 'Checkout.cs', 'Guide.md')
        path = cfg / 'sessions/azdo_example_team_commerce_4242.json'

        def edit(change):
            s = json.loads(path.read_text('utf-8'))
            change(s)
            s['revision'] += 1
            path.write_text(json.dumps(s), encoding='utf-8')

        d = Desk(env)
        try:
            local = d.request('local', path=tmp, mode='staged')
            seed_azure(d.request('open', url=local)['session'], cfg / 'sessions')

            def people(s):
                s['pull_request']['author'].update(id=FACE)
                s['pull_request']['reviewers'][1].update(id=PLAIN, is_required=True)
                for t in s['threads']['items'][:1]:
                    t['comments'][1]['author']['id'] = FACE
                s['threads']['items'].append(dict(id=30, status='Active', file_path='Guide.md', line_start=11, line_end=11, comments=[dict(
                    id=1, thread_id=30, author=dict(name='Alex Chen', id=FACE), body='Which step does this block?', created_at=s['created_at'], updated_at=s['updated_at'])]))
            edit(people)
            for number in (4243, 4244):
                merged = cfg / f'sessions/azdo_example_team_commerce_{number}.json'
                merged.write_text(merged.read_text('utf-8').replace('"alex"', f'"{FACE}"'), encoding='utf-8')
            # Two pull requests of my own: a draft, and one with a vote to lose.
            for number, title, draft, vote in ((4300, 'Ship the ledger', True, 0), (4301, 'Retire the old cart', False, 10)):
                s = json.loads(path.read_text('utf-8'))
                s['id'] = f'azdo_example_team_commerce_{number}'
                s['pull_request'].update(id=number, url=BASE + str(number), title=title, is_draft=draft, created_at=f'2026-11-0{number % 7 + 1}T10:00:00Z',
                                         author=dict(name='You', id='me'), reviewers=[dict(name='Avery', id=PLAIN, vote=vote)])
                s['threads'] = {'items': []}
                (cfg / f"sessions/{s['id']}.json").write_text(json.dumps(s), encoding='utf-8')
        finally:
            d.close()

        def reply():
            def change(s):
                s['pull_request']['reviewers'][1]['vote'] = 10
                first = s['threads']['items'][0]
                first['comments'][0]['likes'] = [dict(id=FACE, name='Alex Chen')]
                first['comments'].append(dict(id=3, thread_id=12, author=dict(name='Alex Chen', id=FACE), body='Reordered, please look again.', created_at=s['created_at'], updated_at=s['updated_at']))
            edit(change)

        only = [name for name in sys.argv[1:] if not name.startswith('-')]

        def run(scenario, jobs=None):
            if only and scenario.__name__ not in only:
                return
            d = Desk(env)
            try:
                bench = Bench(d, cfg / 'sessions')
                bench.jobs = [bench.job()] if jobs else []
                browser(bench, BASE + '4242', None, CAPTURES, scenario=scenario(bench) if scenario.__name__ in ('tabs', 'live', 'status', 'faces', 'leftovers') else scenario)
                assert d.request('traffic')['requests'] == 0
            finally:
                d.close()
            print('  passed:', scenario.__name__, flush=True)
        run(leftovers)
        run(faces)
        run(tabs, jobs=True)
        if not only:
            saved = json.loads((cfg / 'studio/tabs.json').read_text())
            assert [t['number'] for t in saved] == [4242], saved
        run(restarted)
        for scenario in (live, dividers, notes, unsaved):
            run(scenario)
        if not only or 'news' in only:
            d = Desk(env)
            try:
                bench = Bench(d, cfg / 'sessions')
                browser(bench, BASE + '4242', None, CAPTURES, scenario=news(bench, reply))
            finally:
                d.close()
            print('  passed: news', flush=True)
        # These two change what the others rely on: replies get read, a draft gets abandoned.
        run(lists)
        run(status)
        assert 'please look again' not in ''.join(f.read_text('utf-8') for f in (cfg / 'studio').glob('changes-*.json'))
        assert 'Half a thought' not in ''.join(f.read_text('utf-8') for f in (cfg / 'studio').glob('*.json')), 'Unsaved text stays in memory'
    print('Workbench passed: PATH clean-up, tabs and return, live AI status, dividers, grouping and sorting, own PR status, news, faces, notes and unsaved text.')


if __name__ == '__main__':
    main()
