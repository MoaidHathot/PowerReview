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

from studio_contract import browser, CAPTURES, Desk, everything, seed_azure

BEFORE = ''.join(f'\tvar stock{n} = {n}; // on hand\n' for n in range(1, 31))
AFTER = BEFORE.replace(''.join(f'\tvar stock{n} = {n}; // on hand\n' for n in (5, 6, 7)), '\tvar merged = Combine(5, 6, 7);\n').replace('\tvar stock20 = 20; // on hand\n', '')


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
        pick = lambda: drag(page, row('stock2'), row('stock4'), stop=400)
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
        page.locator('.selection-menu').get_by_role('button', name='Ask').click()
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


class Case:
    """One disposable workspace: a pull request with removed lines, and a Markdown file."""
    def __init__(self, tmp):
        root = self.root = Path(tmp)
        cfg = self.cfg = root / 'PowerReview'
        cfg.mkdir()
        self.env = dict(os.environ, XDG_CONFIG_HOME=tmp, XDG_DATA_HOME=tmp, POWERREVIEW_WORKSPACE='default',
                        POWERREVIEW_STUDIO_CONFIG=str(cfg / 'studio.json'), STUDIO_TEST_OFFLINE='')
        (cfg / 'studio.json').write_text(json.dumps(dict(refresh_minutes=0, connections=[], theme='dark')))
        (cfg / 'powerreview.json').write_text(json.dumps(dict(auth=dict(azdo=dict(method='pat', pat_env_var='STUDIO_TEST_OFFLINE')))))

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
            for part in (copying,):
                if only and part.__name__ not in only or part in (copying,) and '--browser' not in sys.argv:
                    continue
                part(case)
                print('  passed:', part.__name__, flush=True)
            assert case.desk.request('traffic')['requests'] == 0
        finally:
            case.desk.close()
    print('Writing passed: copying code from every view.')


if __name__ == '__main__':
    main()
