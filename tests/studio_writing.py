"""Taking code along and writing about it: copying, approving while saving, spelling, completion and rewording.

Everything runs on disposable data. The agent that rewords is scripted. Headless Edge has a clipboard of its own, so the
one of whoever runs this stays as it is.
Name parts on the command line to run only those, e.g. `studio_writing.py --browser copying`.
"""
import ctypes
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time

from studio_contract import browser, CAPTURES, Desk, everything, PATIENCE, seed_azure

BEFORE = ''.join(f'\tvar stock{n} = {n}; // on hand\n' for n in range(1, 31))
AFTER = BEFORE.replace(''.join(f'\tvar stock{n} = {n}; // on hand\n' for n in (5, 6, 7)), '\tvar merged = Combine(5, 6, 7);\n').replace('\tvar stock20 = 20; // on hand\n', '') + '\tawait store.GetBlobsAsync(prefix, cancellationToken);\n'


def agent():
    """Rewords the way the text asks for. What it was given is written down for the test."""
    job = json.loads(input())
    data, work = job['input'], Path(os.environ['WRITING_WORK'])
    text = data['text']
    with (work / 'asked.jsonl').open('a', encoding='utf-8') as log:
        print(json.dumps(dict(data, role=job['role'], effort=job['settings'].get('effort'), tools=len(job['tools']))), file=log)
    if 'gate' in text:
        for _ in range(int(600 * PATIENCE)):
            if (work / 'gate').exists():
                break
            time.sleep(.05)
    if 'broken' in text:
        raise SystemExit('The model is away.')
    if 'wish' not in data:
        more = next((rest for start, rest in {'stop when': 'the token is cancelled?', 'call `Combine`': 'twice?'}.items() if text.endswith(start)), '')
        return print(json.dumps(dict(result=dict(text=more, new_word=True))), flush=True)
    for old, new in (('realy', 'really'), ('itterate', 'iterate'), ('dont', "don't"), ('teh', 'the'), ('maybe we should', 'We should')):
        text = text.replace(old, new)
    if data.get('instruction'):
        text = data['instruction'] + ': ' + text
    print(json.dumps(dict(result=dict(text=text))), flush=True)


def clipboard():
    """How often anything was put on the clipboard of Windows."""
    return ctypes.windll.user32.GetClipboardSequenceNumber() if os.name == 'nt' else 0


def pasted(page):
    """What the clipboard holds, read the way a person would: by pasting it."""
    page.evaluate("const t=document.createElement('textarea');t.id='paste';t.style='position:fixed;left:0;bottom:0;width:1px;height:1px;opacity:.01';document.body.append(t);t.focus()")
    page.keyboard.press('Control+v')
    page.wait_for_timeout(80)
    text = page.locator('#paste').input_value()
    page.evaluate("document.querySelector('#paste').remove()")
    return text


def drag(page, first, last, start=2, stop=200):
    """Select from one line to another with the mouse."""
    a, b = first.bounding_box(), last.bounding_box()
    page.mouse.move(a['x'] + start, a['y'] + 10)
    page.mouse.down()
    page.mouse.move(a['x'] + start + 20, a['y'] + 10, steps=3)
    page.mouse.move(b['x'] + stop, b['y'] + 10, steps=6)
    page.mouse.up()
    page.locator('.selection-menu').wait_for()


def copying(c):
    """Whatever looks selected can be copied, wherever the cursor is."""
    three = '\tvar stock2 = 2; // on hand\n\tvar stock3 = 3; // on hand\n\tvar stock4 = 4; // on hand'

    def scenario(page, click, screen):
        def row(text, pane='.modified'):
            return page.locator(f'.canvas {pane} .view-line', has_text=text).first

        def copy():
            page.keyboard.press('Control+c')
            return pasted(page)

        def choose(name):
            page.get_by_role('menuitem', name=name).click()
            page.locator('.menu').wait_for(state='detached')
            page.wait_for_timeout(150)  # The browser writes to its clipboard in the background.

        page.locator('.subject', has_text='#4242').click()
        row('stock2').wait_for()
        page.wait_for_timeout(400)
        pick = lambda: drag(page, row('stock2'), row('stock4'), stop=262)
        pick()
        assert copy() == three, 'From the code itself'
        pick()
        page.locator('.selection-menu').get_by_role('button', name='Comment').click()
        box = page.locator('.composer textarea')
        box.wait_for()
        assert copy() == three, 'While writing about the lines'
        page.locator('.toast', has_text='Copied').wait_for()
        box.fill('Only these words')
        box.press('Control+a')
        assert copy() == 'Only these words', 'Text selected in the box comes first'
        page.locator('.composer').get_by_role('button', name='Cancel').click()
        pick()
        page.locator('.selection-menu').get_by_role('button', name='Ask', exact=True).click()
        page.locator('.prompt textarea').wait_for()
        assert copy() == three, 'While asking about them'
        page.get_by_title('Back to discussions').click()
        page.locator('.scroll.comments').click(position=dict(x=4, y=4))
        assert copy() == three, 'After a click beside the code'
        page.locator('.selection-menu').get_by_role('button', name='Copy').click()
        page.locator('.selection-menu .lucide-check').wait_for()
        screen('copy-toolbar')
        assert pasted(page) == three
        page.locator('.selection-menu').get_by_title('Clear selection').click()
        page.locator('.selection-menu').wait_for(state='detached')
        page.locator('.canvas .selected-text').first.wait_for(state='detached')  # Nothing looks selected any more.

        # The right mouse button: on the selection, on another line, and on lines that are gone.
        pick()
        row('stock3').click(button='right')
        menu = page.locator('.menu')
        assert menu.get_by_role('menuitem').all_inner_texts()[0].startswith('Copy L2–4'), menu.inner_text()
        screen('copy-menu')
        choose('Copy with file and lines')
        assert pasted(page) == f'`Checkout.cs` L2–4 (v1)\n\n```csharp\n{three}\n```\n', pasted(page)
        row('stock3').click(button='right')
        choose('Copy link')
        assert pasted(page) == c.url + '?path=%2FCheckout.cs&line=2', pasted(page)
        row('stock9').click(button='right')
        assert menu.get_by_role('menuitem').all_inner_texts()[0].startswith('Copy L7'), menu.inner_text()
        choose('Copy L7')
        assert pasted(page) == '\tvar stock9 = 9; // on hand'
        click('Inline')
        gone = page.locator('.canvas .line-delete .view-line')
        gone.nth(2).wait_for()
        page.wait_for_timeout(300)
        gone.nth(1).click(button='right')
        screen('copy-removed')
        choose('Copy removed L5–7')
        assert pasted(page) == '\tvar stock5 = 5; // on hand\n\tvar stock6 = 6; // on hand\n\tvar stock7 = 7; // on hand'
        gone.nth(1).click(button='right')
        choose('Comment on L5–7')
        page.locator('.composer .mini-header', has_text='Original · L5–7').wait_for()
        assert page.locator('.canvas.split').count(), 'Old lines have their own column'
        page.locator('.composer').get_by_role('button', name='Cancel').click()
        page.get_by_title('Close PR view').click()

        click('Local files')
        page.locator('.subject', has_text='staged').first.click()
        page.locator('.file', has_text='Notes.md').first.click()
        point = page.locator('.preview-pane li').first
        point.wait_for()
        page.wait_for_timeout(300)
        point.dblclick(position=dict(x=20, y=9))
        page.locator('.selection-menu').wait_for()
        assert copy().strip() == 'First'  # Windows takes the space after a word along.
        point.dblclick(position=dict(x=20, y=9))
        point.click(button='right', position=dict(x=20, y=9))
        choose('Copy L5')
        assert pasted(page).strip() == 'First', 'Rendered text is copied as it reads'
        page.get_by_title('Close PR view').click()
    before = clipboard()
    browser(c.desk, c.url, None, CAPTURES, scenario=scenario)
    assert clipboard() == before, 'The clipboard of Windows was used'


def approving(c):
    """A comment can be ready to submit the moment it is saved. Only its writer decides that, and nothing is submitted."""
    def draft(action, approve=None, **more):
        view = c.desk.request('session', url=c.url)
        flag = {} if approve is None else dict(approve=approve)
        result = c.desk.request('draft', url=c.url, revision=view['session']['revision'], action=action, **flag, **more)
        return result['id'], result.get('waits'), result['view']['session']['draft_operations'].get(result['id'])
    line = dict(file='Checkout.cs', start=2, end=2, side='right')
    plain, _, saved = draft('create', body='Plain', **line)
    assert saved['status'] == 'draft'
    ready, waits, saved = draft('create', True, body='Ready', **line)
    assert (saved['status'], waits) == ('pending', None)
    # An approved comment stays approved when its writer edits it, unless they say otherwise. Its history keeps both.
    _, _, saved = draft('edit', True, id=ready, body='Ready, and clearer')
    assert (saved['status'], saved['body'], saved['original_body'], len(saved['edits'])) == ('pending', 'Ready, and clearer', 'Ready', 1), saved
    assert draft('edit', False, id=ready, body='Not yet')[2]['status'] == 'draft'
    assert draft('reply', True, thread=12, body='Thanks')[2]['status'] == 'pending'
    assert draft('state', True, thread=13, status='active')[2]['status'] == 'pending'
    assert draft('reaction', True, thread=12, comment=2, reaction='unlike')[2]['status'] == 'pending'
    # The code moved on. The words are saved, and the comment waits for its new place.
    c.desk.close()
    stored = c.cfg / 'sessions/azdo_example_team_commerce_4242.json'
    session = json.loads(stored.read_text('utf-8'))
    session['draft_operations'][plain]['outdated'] = True
    stored.write_text(json.dumps(session), 'utf-8')
    c.desk = Desk(c.env)
    _, waits, saved = draft('edit', True, id=plain, body='Still about old lines')
    assert (saved['status'], saved['body']) == ('draft', 'Still about old lines') and 'Re-anchor' in waits, (waits, saved)
    for key in list(c.desk.request('session', url=c.url)['session']['draft_operations']):
        if c.desk.request('session', url=c.url)['session']['draft_operations'][key]['status'] == 'pending':
            draft('unapprove', id=key)
        draft('delete', id=key)
    assert not c.desk.request('init')['settings']['writing']['approve_on_save'], 'Approving stays a step of its own until somebody asks'

    def scenario(page, click, screen):
        def row(text):
            return page.locator('.canvas .modified .view-line', has_text=text).first

        def comment(text):
            row(text).click()
            page.keyboard.press('Control+Enter')
            page.locator('.composer textarea').wait_for()
            return page.locator('.composer')
        page.locator('.subject', has_text='#4242').click()
        row('stock2').wait_for()
        everything(page)
        box = comment('stock2')
        approve = box.get_by_label('Approve right away')
        assert not approve.is_checked() and box.get_by_role('button', name='Save draft').is_visible()
        box.locator('textarea').fill('Why start at two?')
        approve.check()
        screen('approve-on-save')
        box.get_by_role('button', name='Save & approve').click()
        card = page.locator('.inline-thread .comment.approved', has_text='Why start at two?')
        card.wait_for()
        assert page.get_by_role('button', name='Submit review 1').is_enabled()
        # The choice stays, for replies and decisions as well.
        thread = page.locator('.comments [data-comment="thread:12"]')
        thread.get_by_role('button', name='Reply', exact=True).click()
        assert thread.get_by_label('Approve right away').is_checked()
        thread.locator('.composer textarea').fill('It can, now.')
        thread.get_by_role('button', name='Save & approve').click()
        thread.locator('.response.approved', has_text='It can, now.').wait_for()
        page.locator('.comments [data-comment="thread:13"]').get_by_label('Thread status').select_option('active')
        page.locator('.toast', has_text='Approved. Submit your review to apply it on Azure.').wait_for()
        page.get_by_role('button', name='Submit review 3').wait_for()
        # Approved words can be edited where they stand.
        card.get_by_title('Edit wording').click()
        assert card.get_by_label('Approve right away').is_checked()
        card.locator('textarea').fill('Why does it start at two?')
        card.get_by_role('button', name='Save & approve').click()
        card = page.locator('.inline-thread .comment.approved', has_text='Why does it start at two?')
        card.wait_for()
        card.get_by_title('Edit wording').click()
        card.get_by_label('Approve right away').uncheck()
        card.get_by_role('button', name='Save edit').click()
        page.get_by_role('button', name='Submit review 2').wait_for()
        edited = page.locator('.inline-thread .comment', has_text='Why does it start at two?')
        assert 'approved' not in edited.get_attribute('class') and edited.get_by_role('button', name='Edited').is_visible()
        assert comment('stock3').get_by_label('Approve right away').is_checked(), 'One edit says nothing about new comments'
        page.locator('.composer').get_by_role('button', name='Cancel').click()
        page.get_by_title('Settings', exact=True).click()
        click('Writing')
        habit = page.get_by_label('Approve what I write as soon as I save it')
        assert habit.is_checked()
        habit.uncheck()
        click('Save preferences')
        page.locator('dialog').wait_for(state='detached')
        assert not comment('stock3').get_by_label('Approve right away').is_checked()
        page.locator('.composer').get_by_role('button', name='Cancel').click()
        page.get_by_title('Close PR view').click()
    if '--browser' in sys.argv:
        browser(c.desk, c.url, None, CAPTURES, scenario=scenario)
        kept = {o['body']: o['status'] for o in c.desk.request('session', url=c.url)['session']['draft_operations'].values() if o.get('body')}
        assert kept == {'Why does it start at two?': 'draft', 'It can, now.': 'pending'}, kept
    # studio.json can set it for every new workspace, and old files without it still work.
    c.configure(writing=dict(approve_on_save=True))
    (c.root / 'PowerReview/studio/preferences.json').unlink()
    c.restart()
    assert c.desk.request('init')['settings']['writing']['approve_on_save'] is True
    c.configure()
    c.restart()


def composing(page, line='stock2'):
    """A comment box on one line, empty."""
    page.locator('.canvas .modified .view-line', has_text=line).first.click()
    page.keyboard.press('Control+Enter')
    box = page.locator('.composer')
    box.locator('textarea').wait_for()
    return box, box.locator('textarea')


def enter(page):
    page.locator('.subject', has_text='#4242').click()
    page.locator('.canvas .modified .view-line', has_text='stock2').first.wait_for()
    page.wait_for_timeout(700)  # The names in the code are read when the page has a moment.


def spelling(c):
    """Typos are found on this computer. Code and names aren't typos, and nothing changes unless its writer picks it."""
    info = c.desk.request('init')
    if not info['spelling_active']:
        assert c.desk.request('spelling', text='realy') == []
        print('  no spelling dictionary on this computer')
        return
    wrong = lambda text: [(text[m['start']:m['start'] + m['length']], m['repeated']) for m in c.desk.request('spelling', text=text)]
    assert wrong('Do we realy itterate? See `Colection`, src/Reposotory.cs and https://example.org/lisst.') == [('realy', False), ('itterate', False)]
    assert wrong('The the async enum deserializes args. GetBlobsAsync uses OOM and IAsyncEnumerable. We asked Xyzzyq.') == [('the', True)]
    assert wrong('```csharp\nvar itterate = Colection();\n```\nteh `x` teh') == [('teh', False), ('teh', False)], 'Code between two words keeps them apart'
    assert c.desk.request('spelling', text='realy')[0]['suggestions'][0] == 'really'

    def scenario(page, click, screen):
        enter(page)
        box, area = composing(page)
        marks = page.locator('.composer .under u')
        area.press_sequentially('Do we realy need `GetBlobsAsync` to itterate over the the stock2 list')
        marks.nth(2).wait_for()
        assert marks.all_inner_texts() == ['realy', 'itterate', 'the'], marks.all_inner_texts()
        # The squiggle sits under its word: the hidden text breaks its lines where the box does.
        same = page.evaluate("""()=>{const a=document.querySelector('.composer textarea'),u=document.querySelector('.composer .under');
            const s=e=>{const c=getComputedStyle(e);return [c.fontFamily,c.fontSize,c.lineHeight,c.letterSpacing,c.paddingLeft,e.clientWidth]};return [s(a),s(u),a.scrollHeight,u.scrollHeight]}""")
        assert same[0] == same[1] and abs(same[2] - same[3]) <= 1, same
        assert box.locator('.typos').inner_text().startswith('3 typos')
        screen('writing-typos')
        word = marks.first.bounding_box()
        page.mouse.click(word['x'] + word['width'] / 2, word['y'] + 8, button='right')
        menu = page.locator('.writing-menu')
        menu.get_by_role('menuitem', name='really', exact=True).wait_for()
        screen('writing-menu')
        menu.get_by_role('menuitem', name='really', exact=True).click()
        assert area.input_value().startswith('Do we really need')
        page.keyboard.press('Control+z')
        assert area.input_value().startswith('Do we realy need'), 'A correction can be taken back'
        page.keyboard.press('Control+y')
        marks.nth(1).wait_for()
        # Cut, copy and paste, also after a menu had the focus.
        kept = area.input_value()
        for name, left in (('Copy', kept), ('Cut', ''), ('Paste', kept)):
            area.press('Control+a')
            area.click(button='right', position=dict(x=20, y=8))
            menu.get_by_role('menuitem', name=name).click()
            page.wait_for_timeout(150)
            assert area.input_value() == left, (name, area.input_value())
        area.press('Control+a')
        box.get_by_role('button', name='Paraphrase selection').wait_for()
        marks.nth(1).wait_for()
        # From the keyboard, and into the user's own dictionary.
        area.press('Control+Home')
        page.keyboard.press('Control+.')
        menu.get_by_role('menuitem', name='Add “itterate” to your dictionary').click()
        page.wait_for_timeout(700)
        assert marks.all_inner_texts() == ['the']
        box.get_by_role('button', name='Fix it').click()
        assert area.input_value() == 'Do we really need `GetBlobsAsync` to itterate over the stock2 list', area.input_value()
        # The cursor stays where it was, and the names of the fixes are gone with them.
        area.fill('We realy need teh lock')
        marks.nth(1).wait_for()
        area.evaluate('e=>e.setSelectionRange(13,13)')
        box.get_by_role('button', name='Fix all').click()
        assert area.input_value() == 'We really need the lock' and area.evaluate('e=>[e.selectionStart,e.selectionEnd]') == [14, 14]
        # The word somebody is still typing isn't wrong yet, and looking away from one keeps it.
        area.press('Control+End')
        area.press_sequentially(' wrogn')
        page.wait_for_timeout(500)
        assert not marks.count()
        page.wait_for_timeout(1300)
        assert marks.all_inner_texts() == ['wrogn']
        page.keyboard.press('Control+.')
        menu.get_by_role('menuitem', name='Ignore it here').click()
        page.wait_for_timeout(300)
        assert not marks.count()
        box.get_by_role('button', name='Cancel').click()

        page.get_by_title('Settings', exact=True).click()
        click('Writing')
        page.locator('.taught .chip', has_text='itterate').wait_for()
        screen('writing-preferences')
        # A menu for something inside a dialog can be used, and Esc closes that menu only.
        snippets = page.get_by_placeholder('tests: Could you add a test for this?')
        snippets.fill('why: What if it is empty?')
        snippets.press('Control+a')
        snippets.click(button='right')
        page.get_by_role('menuitem', name='Copy').click()
        page.wait_for_timeout(120)
        snippets.click(button='right')
        page.locator('.menu').wait_for()
        page.keyboard.press('Escape')
        page.locator('.menu').wait_for(state='detached')
        assert page.locator('dialog[open]').count() == 1
        snippets.fill('')
        snippets.press('Control+v')
        assert snippets.input_value() == 'why: What if it is empty?'
        snippets.fill('')
        page.get_by_label('Underline typos').uncheck()
        page.locator('.taught .chip', has_text='itterate').click()
        click('Save preferences')
        page.locator('dialog').wait_for(state='detached')
        box, area = composing(page)
        area.fill('realy')
        page.wait_for_timeout(1800)
        assert not marks.count() and c.desk.request('words') == []
        box.get_by_role('button', name='Cancel').click()
        page.get_by_title('Close PR view').click()
    if '--browser' in sys.argv:
        browser(c.desk, c.url, None, CAPTURES, scenario=scenario)
    settings = c.desk.request('init')['settings']
    c.desk.request('settings', settings=dict(settings, writing=dict(settings['writing'], spelling=True)))
    # The user's own words live with Studio, not in the dictionary all programs share.
    c.desk.request('words', add=['itterate'])
    c.restart()
    assert c.desk.request('spelling', text='itterate') == [] and c.desk.request('words', remove=['ITTERATE']) == []


def completing(c):
    """Names from the code, files, labels and snippets, offered where the cursor is."""
    settings = c.desk.request('init')['settings']
    c.desk.request('settings', settings=dict(settings, writing=dict(settings['writing'], snippets={'tests': 'Could you add a test for this?'})))
    try:
        c.desk.request('settings', settings=dict(settings, writing=dict(settings['writing'], snippets={'x' * 50: 'too long a name'})))
        assert False
    except ValueError as e:
        assert 'snippet' in str(e)

    def scenario(page, click, screen):
        enter(page)
        box, area = composing(page)
        offers = page.locator('.offers')
        options = offers.get_by_role('option')
        area.press_sequentially('Does it stop when the canc')
        offers.wait_for()
        assert options.first.inner_text().split('\n')[0] == 'cancellationToken', options.all_inner_texts()
        screen('writing-names')
        page.keyboard.press('Tab')
        assert area.input_value() == 'Does it stop when the `cancellationToken`', area.input_value()
        assert not offers.count()
        page.keyboard.press('Control+z')
        assert area.input_value() == 'Does it stop when the canc'
        page.wait_for_timeout(80)
        # Enter ends the line, because nobody chose anything yet. Esc only hides the list.
        area.press_sequentially('e')
        offers.wait_for()
        page.keyboard.press('Enter')
        assert area.input_value() == 'Does it stop when the cance\n' and not offers.count()
        area.press_sequentially('Call GBA')
        offers.wait_for()
        page.keyboard.press('Escape')
        assert not offers.count() and area.is_visible()
        page.keyboard.press('Control+Space')
        page.keyboard.press('Enter')
        assert area.input_value().endswith('Call `GetBlobsAsync`'), area.input_value()
        # Inside backticks every name counts, and they are closed once.
        area.press_sequentially(' or `Comb')
        offers.wait_for()
        page.keyboard.press('Tab')
        assert area.input_value().endswith(' or `Combine`')
        area.press_sequentially(' in Note')
        page.keyboard.press('Control+Space')
        assert options.filter(has_text='Notes.md').count() == 1
        options.filter(has_text='Notes.md').click()
        assert area.input_value().endswith(' in `Notes.md`')
        # At the start of a line: labels, which also set how serious a comment is, and the writer's own snippets.
        area.fill('')
        area.press_sequentially('sug')
        options.filter(has_text='suggestion:').wait_for()
        page.keyboard.press('Tab')
        assert area.input_value() == 'suggestion: '
        area.press('Control+a')
        page.keyboard.press('Delete')
        page.keyboard.press('Control+Space')
        offers.wait_for()
        assert {'tests', 'nit:', 'question:'} <= {t.split('\n')[0] for t in options.all_inner_texts()}, options.all_inner_texts()
        screen('writing-labels')
        options.filter(has_text='Could you add a test').click()
        assert area.input_value() == 'Could you add a test for this?'
        # Ordinary prose stays quiet.
        area.fill('')
        area.press_sequentially('This is what the code does, and it is fine.')
        assert not offers.count()
        box.get_by_role('button', name='Cancel').click()
        # Esc puts the comment away, not what was typed in it.
        box, area = composing(page, 'stock4')
        area.fill('Took me a while to write')
        area.press('Escape')
        box.wait_for(state='detached')
        page.locator('.toast', has_text='Your text was discarded').get_by_role('button', name='Undo').click()
        assert area.input_value() == 'Took me a while to write' and page.locator('.composer .mini-header', has_text='L4').count()
        box.get_by_role('button', name='Cancel').click()
        page.locator('.file', has_text='Notes.md').click()
        page.locator('.preview-pane li').first.wait_for()
        page.locator('.toast', has_text='Your text was discarded').get_by_role('button', name='Undo').click()
        box.locator('.mini-header', has_text='L4').wait_for()
        assert area.input_value() == 'Took me a while to write', 'It goes back to its own file'
        area.fill('')
        area.press('Escape')
        box.wait_for(state='detached')
        assert not page.locator('.toast', has_text='Your text was discarded').count()
        # The right mouse button works in every other field, and on text somebody selected.
        find = page.get_by_placeholder('Filter files')
        find.fill('Check')
        find.press('Control+a')
        find.click(button='right')
        page.get_by_role('menuitem', name='Copy').click()
        find.fill('')
        find.click(button='right')
        assert page.get_by_role('menuitem', name='Cut').is_disabled()
        page.keyboard.press('Escape')
        find.press('Control+v')
        assert find.input_value() == 'Check'
        find.fill('')
        everything(page)
        said = page.locator('.comments [data-comment="thread:12"] .markdown p').first
        said.dblclick()
        said.click(button='right')
        assert not page.locator('.menu').count(), 'Beside the words there is only a line break to copy'
        said.dblclick(position=dict(x=12, y=9))
        said.click(button='right', position=dict(x=12, y=9))
        page.get_by_role('menuitem', name='Copy').click()
        page.wait_for_timeout(100)
        assert pasted(page).strip() == 'Can'
        # Questions know the names too.
        page.get_by_label('Ask PowerReviewer').click()
        question = page.locator('.prompt textarea')
        question.press_sequentially('What cancels canc')
        offers.wait_for()
        page.keyboard.press('Tab')
        assert question.input_value() == 'What cancels `cancellationToken`'
        page.get_by_title('Close PR view').click()
    browser(c.desk, c.url, None, CAPTURES, scenario=scenario)


def rewording(c):
    """A wording is a suggestion. However long it takes, it never replaces what somebody typed meanwhile."""
    asked = lambda: [json.loads(line) for line in (c.work / 'asked.jsonl').read_text('utf-8').splitlines()]
    plain = c.desk.request('reword', url=c.url, id='a', text='Do we realy itterate?', style='fix')
    assert plain['text'] == 'Do we really iterate?' and plain['notes'] == [] and asked()[0]['tools'] == 0
    assert asked()[0]['effort'] is None and asked()[0]['role'] == 'writing assistant'
    assert c.desk.request('reword', url=c.url, id='b', text='maybe we should cache this')['notes'] == ['It sounds more certain than before.']
    for bad in (dict(text=' '), dict(text='x', style='shout'), dict(text='broken')):
        try:
            c.desk.request('reword', url=c.url, id='c', **bad)
            assert False, bad
        except ValueError as e:
            assert str(e), bad

    def scenario(page, click, screen):
        enter(page)
        box, area = composing(page)
        card = page.locator('.reworded')
        shown = card.locator('.wording')
        assert box.get_by_role('button', name='Paraphrase', exact=True).is_disabled()
        area.fill('Do we realy need to itterate here?')
        box.get_by_role('button', name='Paraphrase', exact=True).click()
        shown.wait_for()
        assert (shown.locator('del').all_inner_texts(), shown.locator('ins').all_inner_texts()) == (['realy', 'itterate'], ['really', 'iterate'])
        assert area.input_value() == 'Do we realy need to itterate here?', 'Nothing changes by itself'
        screen('writing-paraphrase')
        sent = asked()[-1]
        assert sent['context']['file'] == 'Checkout.cs' and 'stock2' in sent['context']['code'] and sent['context']['lines'] == 'L2', sent
        card.get_by_role('button', name='Hide changes').click()
        assert shown.inner_text() == 'Do we really need to iterate here?'
        card.get_by_role('button', name='Use it').click()
        assert area.input_value() == 'Do we really need to iterate here?' and not card.count()
        box.get_by_role('button', name='Undo').click()
        assert area.input_value() == 'Do we realy need to itterate here?'
        # Typing goes on while the model thinks. Only the old words are replaced, wherever they are by then.
        area.fill('The gate: we realy wait.')
        box.get_by_role('button', name='Paraphrase', exact=True).click()
        card.locator('.ai-working').wait_for()
        area.press('Control+End')
        area.press_sequentially(' And one more thing.')
        area.press('Control+Home')
        area.press_sequentially('First: ')
        (c.work / 'gate').touch()
        card.get_by_role('button', name='Use it').click()
        assert area.input_value() == 'First: The gate: we really wait. And one more thing.', area.input_value()
        # A look at the preview meanwhile changes nothing, and Ctrl+Z still works after it.
        (c.work / 'gate').unlink()
        area.fill('One gate that realy opens.')
        box.get_by_role('button', name='Paraphrase', exact=True).click()
        card.locator('.ai-working').wait_for()
        box.get_by_role('button', name='Preview').click()
        box.locator('.markdown', has_text='One gate').wait_for()
        assert not area.is_visible() and not card.is_visible()
        (c.work / 'gate').touch()
        box.get_by_role('button', name='Write', exact=True).click()
        card.get_by_role('button', name='Use it').click()
        assert area.input_value() == 'One gate that really opens.'
        page.keyboard.press('Control+z')
        assert area.input_value() == 'One gate that realy opens.' and not box.get_by_role('button', name='Undo').count()
        # If the words themselves changed, it says so before it replaces anything.
        (c.work / 'gate').unlink()
        area.fill('The gate: we realy wait.')
        box.get_by_role('button', name='Paraphrase', exact=True).click()
        card.locator('.ai-working').wait_for()
        area.press('Control+End')
        area.press('Backspace')
        area.press_sequentially(' longer.')
        (c.work / 'gate').touch()
        card.get_by_text('You changed your text since.', exact=False).wait_for()
        card.get_by_title('Keep my text').click()
        assert area.input_value() == 'The gate: we realy wait longer.'
        # Only the selected words, in another way, and with a wish of one's own.
        area.fill('Keep this.\nWe realy itterate.')
        area.press('Control+End')
        area.press('Shift+Home')
        box.get_by_role('button', name='Paraphrase selection').wait_for()
        box.get_by_label('Ways to paraphrase').click()
        ways = page.get_by_role('dialog', name='Ways to paraphrase')
        screen('writing-ways')
        ways.get_by_role('button', name='Shorter').click()
        card.locator('.byline b', has_text='Shorter').wait_for()
        card.get_by_role('button', name='Use it').click()
        assert area.input_value() == 'Keep this.\nWe really iterate.', area.input_value()
        assert asked()[-1]['text'] == 'We realy itterate.' and 'few words' in asked()[-1]['wish']
        box.get_by_label('Ways to paraphrase').click()
        ways.get_by_label('How it should read').fill('Like a pirate')
        ways.get_by_role('button', name='Go').click()
        shown.filter(has_text='Like a pirate').wait_for()
        card.get_by_title('Keep my text').click()
        # What could have changed the meaning is pointed out. A failure says why.
        area.fill('maybe we should cache this')
        box.get_by_role('button', name='Paraphrase', exact=True).click()
        card.get_by_text('It sounds more certain than before.').wait_for()
        screen('writing-second-look')
        card.get_by_title('Keep my text').click()
        area.fill('This one is broken')
        box.get_by_role('button', name='Paraphrase', exact=True).click()
        card.get_by_text('The model is away.', exact=False).wait_for()
        card.get_by_title('Keep my text').click()
        area.fill('This reads well.')
        box.get_by_role('button', name='Paraphrase', exact=True).click()
        card.get_by_text('It reads fine as it is.').wait_for()
        card.get_by_title('Keep my text').click()
        (c.work / 'gate').unlink()
        area.fill('The gate is closed.')
        box.get_by_role('button', name='Paraphrase', exact=True).click()
        card.get_by_role('button', name='Stop').click()
        assert not card.count() and box.get_by_role('button', name='Paraphrase', exact=True).is_enabled()
        box.get_by_role('button', name='Cancel').click()
        page.get_by_title('Close PR view').click()
    if '--browser' in sys.argv:
        browser(c.desk, c.url, None, CAPTURES, scenario=scenario)


def finishing(c):
    """An AI can suggest how a sentence goes on. It is grey text that isn't there before somebody takes it."""
    asked = lambda: [d for d in map(json.loads, (c.work / 'asked.jsonl').read_text('utf-8').splitlines()) if 'wish' not in d]
    goes_on = lambda text, **more: c.desk.request('continue', url=c.url, id='a', text=text, **more)
    assert goes_on('Should we stop when') == ' the token is cancelled?' and goes_on('No idea') == '' and goes_on(' ') == ''
    assert asked()[-1]['tools'] == 0 and asked()[-1]['effort'] is None

    def scenario(page, click, screen):
        enter(page)
        box, area = composing(page)
        ghost = page.locator('.composer .ghost')
        area.press_sequentially('Should we stop when')
        page.wait_for_timeout(1500)
        assert not ghost.count() and len(asked()) == 2, 'Nobody asked for it'
        page.keyboard.press('Control+Shift+Space')
        ghost.filter(has_text='the token is cancelled?').wait_for()
        assert area.input_value() == 'Should we stop when'
        assert asked()[-1]['context']['file'] == 'Checkout.cs' and 'stock2' in asked()[-1]['context']['code']
        screen('writing-finish')
        # Typing the same words keeps the rest. Tab takes it, and Ctrl+Z gives it back.
        area.press_sequentially(' the to')
        assert ghost.inner_text().startswith('ken is cancelled?'), ghost.inner_text()
        page.keyboard.press('Tab')
        assert area.input_value() == 'Should we stop when the token is cancelled?' and not ghost.count()
        page.keyboard.press('Control+z')
        assert area.input_value() == 'Should we stop when the to'
        # Other words, or Esc, and it is gone. The comment stays.
        area.fill('Should we stop when')
        for away in (lambda: page.keyboard.press('Escape'), lambda: area.press_sequentially(' it')):
            page.keyboard.press('Control+Shift+Space')
            ghost.filter(has_text='the token').wait_for()
            away()
            assert not ghost.count() and area.is_visible()
        # Also from the menu, wherever the cursor was. Without an idea, it says so.
        area.fill('Why do we call `Combine`')
        area.press('Home')
        box.get_by_label('Ways to paraphrase').click()
        page.get_by_role('button', name='Finish my sentence').click()
        ghost.filter(has_text='twice?').wait_for()
        page.keyboard.press('Tab')
        assert area.input_value() == 'Why do we call `Combine` twice?'
        area.fill('Something else')
        page.keyboard.press('Control+Shift+Space')
        page.locator('.toast', has_text='Nothing comes to mind').wait_for()
        assert not ghost.count()
        box.get_by_role('button', name='Cancel').click()
        # By itself only after somebody switched it on.
        page.get_by_title('Settings', exact=True).click()
        click('Writing')
        page.get_by_label('Suggest how my sentence goes on when I pause').check()
        click('Save preferences')
        page.locator('dialog').wait_for(state='detached')
        box, area = composing(page)
        area.press_sequentially('Should we stop when')
        ghost.filter(has_text='the token').wait_for()
        page.keyboard.press('Tab')
        before = len(asked())
        page.wait_for_timeout(1300)
        assert len(asked()) == before, 'A finished sentence needs nothing'
        box.get_by_role('button', name='Cancel').click()
        page.get_by_title('Close PR view').click()
    if '--browser' in sys.argv:
        browser(c.desk, c.url, None, CAPTURES, scenario=scenario)
        assert c.desk.request('init')['settings']['writing']['continuation'] is True


class Case:
    """One disposable workspace: a pull request with removed lines, and a Markdown file."""
    def configure(self, **more):
        (self.cfg / 'studio.json').write_text(json.dumps(dict(refresh_minutes=0, connections=[], theme='dark', **more)))

    def restart(self):
        self.desk.close()
        self.desk = Desk(self.env)
    def __init__(self, tmp):
        root = self.root = Path(tmp)
        cfg = self.cfg = root / 'PowerReview'
        cfg.mkdir()
        self.work = root / 'work'
        self.work.mkdir()
        self.env = dict(os.environ, WRITING_WORK=str(self.work), XDG_CONFIG_HOME=tmp, XDG_DATA_HOME=tmp, POWERREVIEW_WORKSPACE='default',
                        POWERREVIEW_STUDIO_CONFIG=str(cfg / 'studio.json'), STUDIO_TEST_OFFLINE='')
        self.configure()
        (cfg / 'powerreview.json').write_text(json.dumps(dict(auth=dict(azdo=dict(method='pat', pat_env_var='STUDIO_TEST_OFFLINE')))))
        profile = dict(agents={'default': dict(runtime='scripted', effort='xhigh')}, processes={'scripted': [sys.executable, str(Path(__file__).resolve()), '--agent']})
        (cfg / 'powerreviewer.json').write_text(json.dumps(dict(profiles={'default': profile})))

        def git(*args):
            subprocess.run(['git', *args], cwd=root, env=self.env, check=True, capture_output=True)
        git('init', '-b', 'main')
        git('config', 'user.name', 'Studio')
        git('config', 'user.email', 'test@example.org')
        (root / 'Checkout.cs').write_text(BEFORE)
        git('add', 'Checkout.cs')
        git('commit', '-m', 'initial')
        (root / 'Checkout.cs').write_text(AFTER)
        (root / 'Notes.md').write_text('# Checkout policy\n\nThe stock is read once per order.\n\n- First **reason**\n- Second reason\n')
        git('add', 'Checkout.cs', 'Notes.md')
        desk = Desk(self.env)
        self.url = seed_azure(desk.request('open', url=desk.request('local', path=tmp, mode='staged'))['session'], cfg / 'sessions')
        desk.close()
        self.desk = Desk(self.env)


def main():
    CAPTURES.mkdir(parents=True, exist_ok=True)
    temp = Path(os.environ.get('LOCALAPPDATA', '')) / 'Temp/opencode'
    only = [name for name in sys.argv[1:] if not name.startswith('-')]
    with tempfile.TemporaryDirectory(dir=temp if temp.exists() else None, ignore_cleanup_errors=True) as tmp:
        case = Case(tmp)
        try:
            for part in (copying, approving, spelling, completing, rewording, finishing):
                if only and part.__name__ not in only or part in (copying, completing) and '--browser' not in sys.argv:
                    continue
                part(case)
                print('  passed:', part.__name__, flush=True)
            assert case.desk.request('traffic')['requests'] == 0
        finally:
            case.desk.close()
    print('Writing passed: copying code, approving while saving, spelling, completion, rewording and finishing sentences.')


if __name__ == '__main__':
    agent() if '--agent' in sys.argv else main()
