"""Which comment first, whose, and where: relevance, later verdicts on old drafts, authors, comments in the text and the line that ties them to it.

Name scenarios on the command line to run only those. Two finished reviews are written to disk as the reviewer leaves them,
so the bridge draws its own conclusions. Nothing leaves the machine.
"""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

from studio_contract import arrange, browser, CAPTURES, Desk, everything, listen, seed_azure

OLD, NEW = 'a' * 32, 'b' * 32
ALEX = '3f2504e0-4f89-11d3-9a0c-0305e82c3301'
SETTLE = 'new Promise(done=>requestAnimationFrame(()=>requestAnimationFrame(()=>requestAnimationFrame(()=>requestAnimationFrame(done)))))'
REVIEWER = 'PowerReviewer/default'


def finding(key, title, severity, file, line, relations=(), observations=()):
    return dict(id=key, state='confirmed', reason='Checked against the source.', confidence=.95, private=False, observations=list(observations),
                relations=[dict(kind=k, target=t, reason='Same point.') for k, t in relations],
                concern=dict(title=title, condition=f'{title} happens.', claim='The guide leaves it open.', impact='Orders can stall.', recommendation='Say who decides.',
                             severity=severity, category='correctness', location=dict(resource=file, start=line, end=line, aspect='right'), evidence=['p1']))


def write_runs(folder, url, comparison):
    """Version 2 left six drafts. The latest review checked each of them again."""
    def write(run, iteration, version, started, **report):
        at = folder / run
        at.mkdir(parents=True)
        target = dict(module='pr', address=url, workspace='default', snapshot=run)
        (at / 'run.json').write_text(json.dumps(dict(id=run, started=started, reviewer=REVIEWER, configuration_id='test', request=dict(target=target, profile='default', delivery='drafts'))))
        (at / 'subject.json').write_text(json.dumps(dict(version=version, snapshot=run, title='Check inventory', overview='', parts=[], references=[],
                                                         metadata=dict(kind='pr', url=url, iteration=str(iteration), source='c' * 40))))
        body = dict(run_id=run, reviewer=REVIEWER, version=version, snapshot=run, conclusion='concerns', summary='1/1 parts reviewed.', plan=dict(intent='Check it', slices=[]),
                    coverage=[dict(part='p1', state='reviewed')], observations=[], drafts=[], limitations=[], discussion_revision=1, follow_ups=[])
        body.update(report)
        (at / 'report.json').write_text(json.dumps(body))
    titles = ['Fixed', 'Again one', 'Again two', 'Covered', 'Talked about', 'Still open']
    first = [finding(f'f{i + 1}', t, 'medium', 'Guide.md', 5 + 4 * i) for i, t in enumerate(titles)]
    write(OLD, 2, 'older', '2026-12-20T10:00:00Z', findings=first, drafts=[dict(finding=f['id'], body=f['concern']['title']) for f in first],
          receipt=dict(draft_ids=[f'old-{i + 1}' for i in range(6)], assessment_id=OLD))

    def check(i, outcome, current=None):
        return dict(previous=f'{OLD}:f{i}', title=titles[i - 1], current_finding=current, outcome=outcome, action='none', reason=f'About {titles[i - 1]}.', confidence=.9,
                    evidence=['p1'], thread=None, thread_state=None, message=None, experiments=[], private=False)
    seen = [dict(id=f'slice-{n}:1', assignment=f'slice-{n}', private=False, concern=finding('x', 'x', 'low', 'Guide.md', 3)['concern']) for n in (1, 2)]
    write(NEW, 3, comparison, '2026-12-21T10:00:00Z', plan=dict(intent='Check it', slices=[dict(topic='a', parts=['p1'], role=r) for r in ('tests', 'security')]), observations=seen,
          findings=[finding('g1', 'New and severe', 'high', 'Guide.md', 9, observations=['slice-1:1', 'slice-2:1']),
                    finding('g2', 'Said twice before', 'medium', 'Guide.md', 13, [('previously_addressed', 'draft:default:old-2')], ['slice-1:1']),
                    finding('g3', 'Known discussion', 'medium', 'Guide.md', 21, [('additional_evidence', 'thread:12')])],
          drafts=[dict(finding='g1', body='New and severe')], receipt=dict(draft_ids=['new-1'], assessment_id=NEW),
          follow_ups=[check(1, 'addressed'), check(2, 'still_applies', 'g2'), check(3, 'partially_addressed', 'g2'), check(4, 'still_applies', 'g1'),
                      check(5, 'still_applies', 'g3'), check(6, 'partially_addressed')])


def section(page, key):
    return page.locator(f'.comment-group[data-section="{key}"]')


def titles(page):
    return page.locator('.group-bar button > span').all_inner_texts()


def card(page, key):
    return page.locator(f'.comments [data-comment="{key}"]')


def enter(page):
    page.locator('.subject', has_text='#4242').click()
    page.locator('.comments .comment').first.wait_for()
    page.locator('.inbox-switch button').first.click()
    page.locator('.modified .view-line, .preview-pane h1').first.wait_for()


HOLD = '''()=>{const send=window.studioTest,held=[];window.studioTest=m=>m.method==='runs'?new Promise(done=>held.push(()=>done(send(m)))):send(m);
    window.release=()=>{window.studioTest=send;held.forEach(go=>go())}}'''


def relevance(desk, url):
    def scenario(page, click, screen):
        # Until the reviews have been read nobody can say what still matters, so nothing is claimed or shuffled.
        page.evaluate(HOLD)
        page.locator('.subject', has_text='#4242').click()
        page.locator('.modified .view-line, .preview-pane h1').first.wait_for()
        page.get_by_text('Checking what the AI reviewed…').wait_for()
        assert not page.locator('.comments .comment').count() and not page.locator('.group-bar').count()
        assert page.locator('.inbox-switch').inner_text().split() == ['Needs', 'me', 'All'], page.locator('.inbox-switch').inner_text()
        assert not any(c.isdigit() for c in page.locator('.inspector-tabs button', has_text='Discuss').inner_text())
        page.locator('.inspector-tabs button', has_text='Agent').click()
        assert not page.get_by_text('No PowerReviewer run yet').count()
        page.locator('.inspector-tabs button', has_text='Discuss').click()
        page.evaluate('window.release()')
        page.locator('.comments .comment').first.wait_for()
        assert not page.locator('.comments > .loading').count()
        page.get_by_title('Close PR view').click()
        enter(page)
        assert titles(page) == ['People waiting for you', 'AI comments to decide on', 'Your drafts', 'From earlier versions', 'Set aside'], titles(page)
        # Severity leads, whether an agent stored it or only wrote it down.
        names = section(page, 'review').locator('.comment').evaluate_all('n=>n.map(e=>e.dataset.comment)')
        assert names == ['principal', 'new-1', f'{NEW}:g2', 'security'], names
        assert section(page, 'review').locator('.gravity').all_inner_texts() == ['Bug', 'High', 'Medium', 'Suggestion']
        # Drafts for version 2: one is still open, five have nothing left to say.
        left = section(page, 'earlier')
        assert left.locator('.comment').count() == 1 and 'Partly fixed in v3' in left.inner_text() and 'The v3 review: About Still open.' in left.inner_text()
        aside = section(page, 'aside')
        assert not aside.locator('.comment').count()
        note = aside.locator('.aside-note').inner_text()
        assert '2 listed again above' in note and '1 fixed since' in note and '1 already discussed' in note and '1 said by a newer draft' in note, note
        assert page.locator('.inbox-switch button').first.inner_text().split() == ['Needs', 'me', '7']
        screen('triage')
        aside.locator('.group-bar button').click()
        for key, words in (('old-1', 'Fixed in v3'), ('old-2', 'Listed again for v3'), ('old-4', 'A newer draft says this'), ('old-5', 'Already discussed in #12')):
            assert words in card(page, key).inner_text(), key
        card(page, 'old-4').get_by_role('button', name='Show the newer draft').click()
        page.locator('.comments [data-comment="new-1"].chosen').wait_for()
        card(page, 'old-5').get_by_role('button', name='Show discussion #12').click()
        page.locator('.comments [data-comment="thread:12"].chosen').wait_for()
        # A jump keeps the list on one file when that file has the comment.
        page.locator('.file-name', has_text='Guide.md').click()
        page.get_by_role('button', name='Current file', exact=True).click()
        page.locator('.inspector-tabs button', has_text='Agent').click()
        page.locator('.comments .comment', has_text='New and severe').get_by_role('button', name='View draft').click()
        page.locator('.comments [data-comment="new-1"].chosen').wait_for()
        assert page.get_by_role('button', name='Current file', exact=True).get_attribute('aria-pressed') == 'true'
        assert not card(page, 'principal').count()
        page.get_by_role('button', name='Current file', exact=True).click()
        page.locator('.inbox-switch button').first.click()
        screen('triage-aside')
        before = desk.request('session', url=url)['session']
        aside.get_by_role('button', name='Discard all 5').click()
        aside.wait_for(state='detached')
        after = desk.request('session', url=url)['session']
        assert set(before['draft_operations']) - set(after['draft_operations']) == {f'old-{i}' for i in range(1, 6)} and after['revision'] == before['revision'] + 1
        click('Undo')
        aside.wait_for()
        assert set(desk.request('session', url=url)['session']['draft_operations']) == set(before['draft_operations'])
        # A point nobody drafted becomes a draft of yours, on the current lines.
        point = card(page, f'{NEW}:g2')
        assert '2 of your earlier drafts say this' in point.inner_text()
        point.get_by_role('button', name='Draft', exact=True).click()
        assert 'Said twice before happens.' in point.locator('textarea').input_value()
        click('Save draft')
        point.wait_for(state='detached')
        section(page, 'mine').locator('.comment', has_text='Said twice before happens.').wait_for()
        assert section(page, 'mine').locator('.comment').count() == 2
        # Approving takes a comment off the list of decisions. It waits with the others that are ready.
        left = section(page, 'review').locator('.comment').count()
        card(page, 'new-1').get_by_role('button', name='Approve', exact=True).click()
        section(page, 'ready').locator('[data-comment="new-1"]').wait_for()
        assert section(page, 'review').locator('.comment').count() == left - 1
        assert titles(page) == ['Approved, ready to submit', 'People waiting for you', 'AI comments to decide on', 'Your drafts', 'From earlier versions', 'Set aside'], titles(page)
        card(page, 'new-1').get_by_role('button', name='Unapprove', exact=True).click()
        section(page, 'ready').wait_for(state='detached')
        # Other orders, each under headings of its own. What is set aside stays last.
        order = page.get_by_label('Sort comments')
        order.select_option('severity')
        assert titles(page) == ['High', 'Medium', 'Low', 'Not graded', 'Set aside'], titles(page)
        section(page, 'grade:0').locator('.group-bar button').click()
        assert not section(page, 'grade:0').locator('.comment').count()
        order.select_option('newest')
        assert titles(page) == ['Today', 'Set aside'] and section(page, 'day:0').locator('.comment').count(), 'Each order folds on its own'
        order.select_option('place')
        assert titles(page) == ['Checkout.cs', 'Guide.md', 'Set aside'], titles(page)
        lines = section(page, 'file:Guide.md').locator('.anchor b').all_inner_texts()
        assert lines == sorted(lines, key=lambda t: int(t[1:].split('–')[0])), lines
        section(page, 'file:Guide.md').locator('.group-bar button').click()
        assert not section(page, 'file:Guide.md').locator('.comment').count()
        order.select_option('relevance')
        # Folding a section keeps the keys away from it.
        section(page, 'people').locator('.group-bar button').click()
        page.keyboard.press('Alt+ArrowDown')
        page.locator('.comments [data-comment="principal"].chosen').wait_for()
        section(page, 'people').locator('.group-bar button').click()
        page.get_by_title('Close PR view').click()
    return scenario


def authors(page, click, screen):
    enter(page)
    everything(page)
    faces = page.locator('.voice').evaluate_all('n=>n.map(e=>e.getAttribute("aria-label"))')
    assert faces[:2] == ['You', 'PowerReviewer'] and {'Principal Engineer', 'Security Expert', 'Alex Chen'} <= set(faces), faces
    # An agent keeps its name when somebody posts its words, here or on another computer.
    listen(page, 'Principal Engineer')
    assert {c.get_attribute('data-comment') for c in page.locator('.comments .comment').all()} == {'principal', 'thread:40'}
    assert 'Principal Engineer' in card(page, 'thread:40').inner_text() and 'via you' in card(page, 'thread:40').inner_text()
    screen('triage-agent')
    listen(page, 'Security Expert')
    assert {c.get_attribute('data-comment') for c in page.locator('.comments .comment').all()} == {'security', 'thread:41'}
    assert 'via Alex Chen' in card(page, 'thread:41').inner_text() and 'powerreview-agent' not in card(page, 'thread:41').inner_text()
    # A person is found in every discussion they spoke in.
    listen(page, 'Alex Chen')
    assert card(page, 'thread:12').count() == 1 and not card(page, 'thread:41').count()
    listen(page)
    page.get_by_label('Choose authors').click()
    panel = page.get_by_role('dialog', name='Authors')
    screen('triage-authors')
    panel.get_by_role('button', name='security', exact=False).click()
    assert page.locator('.comments .comment').count() == 1 and card(page, 'new-1').count() == 1
    panel.get_by_role('button', name='tests', exact=False).click()
    assert page.locator('.comments .comment').count() == 2, 'Choices of one kind add up'
    panel.get_by_role('button', name='Show everyone').click()
    page.keyboard.press('Escape')
    panel.wait_for(state='detached')
    page.get_by_title('Close PR view').click()


def in_text(page, click, screen):
    enter(page)
    everything(page)
    page.locator('.file-name', has_text='Guide.md').click()
    paper = page.locator('.preview-pane')
    paper.locator('h1').wait_for()
    page.locator('.source-pane .view-line').first.wait_for()
    pin = paper.locator('.paper-pin[data-marker="new-1"]')
    raw, rendered = page.locator('.code-thread [data-comment="new-1"]'), page.locator('.paper-thread [data-comment="new-1"]')
    # The number toggles the comment, in both texts at once, whatever the layout.
    for layout in ('sidebar', 'markers'):
        arrange(page, layout=layout)
        pin.click()
        raw.wait_for()
        rendered.wait_for()
        assert page.locator('.pin-trail').count() == 1 and not card(page, 'new-1').count()
        number = page.locator('.source-pane .pin[aria-expanded=true]')
        assert pin.get_attribute('aria-expanded') == 'true' and number.count() == 1, 'An open number looks pressed in both texts'
        pin.click()
        raw.wait_for(state='detached')
        assert pin.get_attribute('aria-expanded') == 'false' and not number.count()
        assert not rendered.count() and not page.locator('.pin-trail').count()
        assert card(page, 'new-1').count() == (layout != 'markers')
    arrange(page, layout='inline')
    raw.wait_for()
    pin.click()
    card(page, 'new-1').wait_for()
    assert not raw.count() and not rendered.count(), 'The same number hides a comment that started in the text'
    arrange(page, layout='sidebar')
    # The words of a comment carry the colour of whoever wrote it.
    passages = page.evaluate('[...CSS.highlights].filter(([n])=>/^(comment|current)-/.test(n)).map(([n,h])=>[n,Array.from(h,String).join(" ")])')
    assert any(name.endswith('-ai') and 'Step 4' in words for name, words in passages), passages
    assert any(name.endswith('-you') and 'Step 1' in words for name, words in passages), passages
    # One comment, two copies: what is written in one is in the other, and the cursor stays put.
    card(page, 'thread:12').hover()
    status = card(page, 'thread:12').locator('.badge').bounding_box()
    top = page.evaluate('([x,y])=>document.elementFromPoint(x,y).className', [status['x'] + status['width'] - 4, status['y'] + status['height'] / 2])
    assert 'badge' in top, top
    card(page, 'thread:12').get_by_label('Show in the text').click()
    raw, rendered = page.locator('.code-thread [data-comment="thread:12"]'), page.locator('.paper-thread [data-comment="thread:12"]')
    raw.wait_for()
    rendered.get_by_role('button', name='Reply', exact=True).click()
    page.keyboard.type('Said once')
    assert rendered.locator('textarea').input_value() == raw.locator('textarea').input_value() == 'Said once'
    assert page.evaluate("!!document.activeElement.closest('.paper-thread')")
    screen('triage-both')
    raw.get_by_role('button', name='Cancel', exact=True).click()
    assert not page.locator('.inline-thread textarea').count()
    raw.get_by_label('Show in the text').click()
    card(page, 'thread:12').wait_for()
    # A comment being written stays where it was started.
    paper.locator('p', has_text='Step 2 is').first.hover()
    paper.locator('.paper-add').click()
    paper.locator('.paper-thread textarea').wait_for()
    assert page.locator('.inline-thread textarea').count() == 1
    click('Cancel')
    # A file with nothing to compare it to gets the whole width.
    page.locator('.file-name', has_text='New.cs').click()
    page.locator('.modified .view-line', has_text='fresh').first.wait_for()
    assert page.locator('.modified').bounding_box()['width'] > page.locator('.source-pane').bounding_box()['width'] * .9
    page.locator('.file-name', has_text='Checkout.cs').click()
    page.locator('.modified .view-line', has_text='var stock').first.wait_for()
    assert page.locator('.modified').bounding_box()['width'] < page.locator('.source-pane').bounding_box()['width'] * .6
    page.locator('.file-name', has_text='Guide.md').click()
    # From another file, the card takes you there and opens in place.
    card(page, 'principal').get_by_label('Show in the text').click()
    page.locator('.file.chosen', has_text='Checkout.cs').wait_for()
    page.locator('.code-thread [data-comment="principal"]').wait_for()
    screen('triage-elsewhere')
    page.locator('.code-thread').get_by_label('Show in the text').click()
    page.get_by_title('Close PR view').click()


LEAD = '''key=>{const g=document.querySelector(`[data-lead="${key}"]`);if(!g)return null;
    const n=(g.querySelector('.tail').getAttribute('d')||'').match(/-?[\\d.]+/g)?.map(Number)||[];
    const sign=document.querySelector(`[data-sign="${key}"]`),box=sign.getBoundingClientRect(),dot=g.querySelector('circle');
    return {start:n.slice(0,2),where:sign.dataset.where,sign:[box.x,box.y,box.width,box.height],text:sign.innerText.trim(),shown:getComputedStyle(sign).visibility=='visible',
        dot:[+dot.getAttribute('cx'),+dot.getAttribute('cy'),+dot.getAttribute('r')]}}'''


def lines(page, click, screen):
    def lead(key):
        page.evaluate(SETTLE)
        return page.evaluate(LEAD, key)
    enter(page)
    everything(page)
    arrange(page, layout='sidebar')
    page.locator('.file-name', has_text='Guide.md').click()
    page.locator('.preview-pane h1').wait_for()
    card(page, 'new-1').locator('.anchor').click()
    page.locator('.source-pane .focus-strip').first.wait_for()
    card(page, 'new-1').hover()
    seen = lead('new-1')
    box = card(page, 'new-1').bounding_box()
    words = page.locator('.preview-pane .paper-pin[data-marker="new-1"]').bounding_box()
    assert seen['where'] == 'here' and not seen['shown'] and seen['dot'][2] > 0, seen
    assert abs(seen['start'][0] - box['x']) < 2 and box['y'] <= seen['start'][1] <= box['y'] + box['height']
    assert abs(seen['dot'][1] - words['y'] - words['height'] / 2) < 14 and words['x'] < seen['dot'][0] < box['x'], (seen, words)
    screen('triage-line')
    # Out of sight, the line says which way. Leaving the card takes it away.
    page.locator('.preview-pane').evaluate('p=>p.scrollTop=p.scrollHeight')
    card(page, 'new-1').hover()
    seen = lead('new-1')
    assert seen['where'] == 'above' and seen['shown'] and seen['text'] == 'L9', seen
    screen('triage-line-above')
    page.locator('.review-title').hover()
    page.evaluate(SETTLE)
    assert not page.locator('.leads').count()
    # In another file: the line names it, and so does the list of files.
    card(page, 'principal').hover()
    seen = lead('principal')
    assert seen['where'] == 'file' and 'Checkout.cs' in seen['text'] and seen['shown'], seen
    assert 'Checkout.cs' in page.locator('.file.linked').inner_text()
    # Pointing at the words finds the card too.
    card(page, 'new-1').locator('.anchor').click()
    page.locator('.source-pane .view-line', has_text='Step 4 is').first.hover(position=dict(x=30, y=8))
    page.wait_for_timeout(250)
    assert lead('new-1')['where'] == 'here'
    # With every file in one scroll, the line still finds the right one.
    click('All changes')
    page.locator('.change-block').nth(1).wait_for()
    card(page, 'principal').locator('.anchor').click()
    page.locator('.change-block.current', has_text='Checkout.cs').locator('.focus-strip').first.wait_for()
    page.wait_for_timeout(300)
    card(page, 'principal').hover()
    seen = lead('principal')
    strip = page.locator('.change-block.current .modified .focus-strip').first.bounding_box()
    assert seen['where'] == 'here' and abs(seen['dot'][1] - strip['y'] - strip['height'] / 2) < 14, (seen, strip)
    click('One file')
    page.get_by_title('Close PR view').click()


THEN = ['# Plan', '', 'Check the stock before the order is paid.', '', 'Repeat this step.', 'Then close the order.', '',
        'Send one message to the customer when the parcel leaves the building.', '', 'Remove the old queue.', '']
NOW = ['# Plan', '', 'Start with the easy part.', 'Repeat this step.', 'Pack the goods.', '', '  Check the stock before the order is paid.', '', 'Repeat this step.',
       'Then close the order.', '', 'Send one short message to the customer as soon as the parcel leaves the building.', '', 'Archive the order.', '']


def places(desk, url):
    """A push outdated four drafts on one file. Two passages only moved or were indented, one was reworded, one is gone."""
    def scenario(page, click, screen):
        page.locator('.sidebar button', has_text='Review history').click()
        page.locator('.subject', has_text='#4260').click()
        page.locator('.file-name', has_text='Plan.md').first.click()
        page.locator('.preview-pane h1').wait_for()
        everything(page)
        arrange(page, layout='sidebar')
        assert card(page, 'twin').locator('.anchor').inner_text().split() == ['prod/Plan.md', 'L2'], 'Two files with one name show their folders'
        assert card(page, 'moved').locator('.anchor').inner_text().split() == ['Plan.md', 'L7']
        card(page, 'moved').get_by_text('Its text didn’t change. It’s on L7 now.').wait_for()
        assert 'L9' in card(page, 'repeated').locator('.anchor').inner_text(), 'The lines around a repeated line tell which one is meant'
        assert 'Its text changed. L12 is the closest passage.' in card(page, 'reworded').inner_text()
        assert 'select the text it belongs to now' in card(page, 'gone').inner_text() and not card(page, 'gone').locator('.annotation-index').count()
        # They have a number and a line like any comment, only sketched.
        assert page.locator('.preview-pane .paper-pin.tentative').count() == 3
        # They are found a moment later, so they count on from the numbers already there.
        assert sorted(page.locator('.preview-pane .paper-pin.tentative').all_inner_texts()) == ['2', '3', '4'], page.locator('.preview-pane .paper-pin').all_inner_texts()
        card(page, 'reworded').locator('.anchor').click()
        page.locator('.source-pane .focus-strip').first.wait_for()
        card(page, 'reworded').hover()
        page.evaluate(SETTLE)
        assert page.evaluate(LEAD, 'reworded')['where'] == 'here'
        screen('triage-places')
        # What the filter hides is left alone, and moving a draft doesn't change the filter.
        listen(page, 'Principal Engineer')
        page.get_by_role('button', name='Current file', exact=True).click()
        assert not section(page, 'earlier').locator('.aside-note').count()
        card(page, 'reworded').get_by_role('button', name='Move it there').click()
        section(page, 'review').locator('[data-comment="reworded"].chosen').wait_for()
        assert page.locator('.voice[aria-label="Principal Engineer"]').get_attribute('aria-pressed') == 'true'
        assert page.get_by_role('button', name='Current file', exact=True).get_attribute('aria-pressed') == 'true'
        page.get_by_role('button', name='Current file', exact=True).click()
        listen(page)
        section(page, 'earlier').get_by_role('button', name='Keep both').click()
        page.locator('.toast', has_text='2 drafts moved to v3').wait_for()
        page.locator('.comment-group[data-section=review] .comment').nth(4).wait_for()
        assert page.locator('.preview-pane .paper-pin.tentative').count() == 0
        ops = desk.request('session', url=url)['session']['draft_operations']
        assert {k: (o['line_start'], o['outdated']) for k, o in ops.items()} == dict(moved=(7, False), repeated=(9, False), reworded=(12, False), gone=(10, True), twin=(2, False), last=(14, False))
        assert all(o['status'] == 'draft' for o in ops.values()), 'Moving a draft never approves it'
        page.get_by_title('Close PR view').click()
    return scenario


def main():
    CAPTURES.mkdir(parents=True, exist_ok=True)
    temp = Path(os.environ.get('LOCALAPPDATA', '')) / 'Temp/opencode'
    only = [name for name in sys.argv[1:] if not name.startswith('-')]
    with tempfile.TemporaryDirectory(dir=temp if temp.exists() else None) as tmp:
        root = Path(tmp)
        cfg = root / 'PowerReview'
        cfg.mkdir()
        env = dict(os.environ, XDG_CONFIG_HOME=tmp, XDG_DATA_HOME=tmp, POWERREVIEW_WORKSPACE='default', POWERREVIEW_STUDIO_CONFIG=str(cfg / 'studio.json'), STUDIO_TEST_OFFLINE='')
        (cfg / 'studio.json').write_text(json.dumps(dict(refresh_minutes=0, connections=[], theme='wine', comment_layout='sidebar')))
        (cfg / 'powerreview.json').write_text(json.dumps(dict(auth=dict(azdo=dict(method='pat', pat_env_var='STUDIO_TEST_OFFLINE')))))

        def git(*args):
            subprocess.run(['git', *args], cwd=root, env=env, check=True, capture_output=True)
        git('init', '-b', 'main')
        git('config', 'user.name', 'Studio')
        git('config', 'user.email', 'test@example.org')
        (root / 'Checkout.cs').write_text('class Stock {}\n')
        (root / 'Guide.md').write_text('# Old\n')
        (root / 'Plan.md').write_text('# Old\n')
        git('add', 'Checkout.cs', 'Guide.md', 'Plan.md')
        git('commit', '-m', 'initial')
        # Version 2 of the plan, as a commit no branch points at any more.
        (root / 'Plan.md').write_text('\n'.join(THEN))
        git('commit', '-am', 'version 2')
        earlier = subprocess.run(['git', 'rev-parse', 'HEAD'], cwd=root, env=env, check=True, capture_output=True, text=True).stdout.strip()
        git('reset', '--hard', 'HEAD~1')
        (root / 'Plan.md').write_text('\n'.join(NOW))
        (root / 'Checkout.cs').write_text(''.join(f'var stock{n} = {n};\n' for n in range(1, 91)))
        (root / 'Guide.md').write_text('# Checkout guide\n\n' + ''.join(f'Step {n} is short.\n\n' for n in range(1, 90)))
        (root / 'New.cs').write_text('var fresh = true;\n')
        git('add', 'Checkout.cs', 'Guide.md', 'New.cs', 'Plan.md')
        path = cfg / 'sessions/azdo_example_team_commerce_4242.json'
        d = Desk(env)
        try:
            local = d.request('local', path=tmp, mode='staged')
            url = seed_azure(d.request('open', url=local)['session'], cfg / 'sessions')
            s = json.loads(path.read_text('utf-8'))
            commit, at = s['iteration']['source_commit'], s['updated_at']

            def draft(name, file, line, body, run=None, severity=None, outdated=False, **more):
                op = dict(operation_type='Comment', status='Draft', author='Ai', author_name=name, file_path=file, line_start=line, line_end=line, side='right', body=body,
                          created_at=at, updated_at=at, outdated=outdated, reviewed_commit='c' * 40 if outdated else commit)
                if run:
                    op.update(origin=dict(client_id='powerreviewer', reviewer_id=REVIEWER, execution_id=run), finding=dict(severity=severity, category='correctness', confidence=.9),
                              anchor=dict(file=file, side='right', start=line, end=line, commit=op['reviewed_commit'], iteration=2 if outdated else 3, basis='current'))
                op.update(more)
                return op

            def said(tid, cid, author, name, body):
                return dict(id=cid, thread_id=tid, author=dict(id=author, name=name, kind='person'), body=body, created_at=at, updated_at=at)
            s['iteration']['id'] = 3
            s['review']['iterations'] = [dict(s['iteration'], id=n) for n in (1, 2, 3)]
            s['draft_operations'] = {f'old-{i}': draft(REVIEWER, 'Guide.md', 1 + 4 * i, f'Draft {i} for version 2.', OLD, 'medium', True) for i in range(1, 7)}
            s['draft_operations'].update({
                'new-1': draft(REVIEWER, 'Guide.md', 9, 'New and severe happens.', NEW, 'high'),
                'principal': draft('Principal Engineer', 'Checkout.cs', 40, '`bug:` **The count can go negative.** Check it before the subtraction.'),
                'security': draft('Security Expert', 'Checkout.cs', 12, 'suggestion (least privilege): Read the stock with a narrower role.'),
                'own': draft('You', 'Guide.md', 3, 'Shorten this step.', author='User'),
                'posted': draft('Principal Engineer', 'Checkout.cs', 20, 'Name the unit.', status='Submitted', published_thread_id=40, published_comment_id=1)})
            s['threads']['items'][0].update(file_path='Guide.md', line_start=21, line_end=21)
            s['threads']['items'][0]['comments'][1]['author']['id'] = ALEX
            s['threads']['items'] += [
                dict(id=40, status='Active', file_path='Checkout.cs', line_start=20, line_end=20, comments=[said(40, 1, 'me', 'You', 'Name the unit.')]),
                dict(id=41, status='Active', file_path='Checkout.cs', line_start=12, line_end=12, comments=[said(41, 1, ALEX, 'Alex Chen', '<!-- powerreview-agent: Security Expert -->\nWho can call this?')])]
            path.write_text(json.dumps(s), encoding='utf-8')
            s['id'] = 'azdo_example_team_commerce_4260'
            s['pull_request'].update(id=4260, url=url.replace('4242', '4260'), title='Plan the parcels')
            s['threads'] = {'items': []}
            s['draft_operations'] = {key: draft(name, 'Plan.md', line, f'About line {line}.', outdated=True, reviewed_commit=earlier)
                                     for key, line, name in (('moved', 3, 'Security Expert'), ('repeated', 5, 'Principal Engineer'), ('reworded', 8, 'Principal Engineer'), ('gone', 10, 'Principal Engineer'))}
            s['draft_operations']['reworded']['line_end'] = 9  # The blank line after it is no part of the match.
            s['draft_operations']['last'] = draft('Security Expert', 'Plan.md', 14, 'Say where.')
            s['draft_operations']['twin'] = draft('Security Expert', 'prod/Plan.md', 2, 'The same step in production.')
            s['files'].append(dict(next(f for f in s['files'] if f['path'] == 'Plan.md'), path='prod/Plan.md'))
            (path.parent / f"{s['id']}.json").write_text(json.dumps(s), encoding='utf-8')
            comparison = d.request('session', url=url)['comparison']
        finally:
            d.close()
        write_runs(cfg / 'powerreviewer/runs', url, comparison)
        # A damaged report hides itself, never the others.
        broken = cfg / 'powerreviewer/runs' / ('d' * 32)
        broken.mkdir()
        (broken / 'run.json').write_text((cfg / f'powerreviewer/runs/{OLD}/run.json').read_text().replace(OLD, 'd' * 32))
        (broken / 'report.json').write_text('{"run_id": ')
        for scenario in (relevance, authors, in_text, lines, places):
            if only and scenario.__name__ not in only:
                continue
            d = Desk(env)
            try:
                at = url.replace('4242', '4260') if scenario is places else url
                browser(d, url, None, CAPTURES, scenario=scenario(d, at) if scenario in (relevance, places) else scenario)
                assert d.request('traffic')['requests'] == 0
            finally:
                d.close()
            print('  passed:', scenario.__name__, flush=True)
        stored = ''.join(f.read_text('utf-8') for f in (cfg / 'studio').glob('*.json'))
        assert 'Said once' not in stored and 'severe happens' not in stored, 'Layout keeps identifiers, never words'
        panes = json.loads((cfg / 'studio/review-panes.json').read_text('utf-8'))
        assert panes['sections'].get('grade:0') is False and not any(k.startswith('file:') for k in panes['sections']), 'Folded files belong to one review'
    print('Triage passed: relevance, later verdicts, authors and agents, comments in both texts and lines to the words.')


if __name__ == '__main__':
    main()
