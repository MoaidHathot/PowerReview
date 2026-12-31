"""What changed in a document, shown in its rendered text.

`engine` runs the comparison alone, on small examples and on hundreds of random ones: marks may never change the text they are in,
and taking them back has to give the older text. `screen` uses it in a pull request. Nothing leaves the machine.
"""
import json
import os
from pathlib import Path
import random
import subprocess
import sys
import tempfile
import time

from studio_contract import browser, CAPTURES, Desk, PATIENCE, seed_azure

WEB = Path(__file__).resolve().parents[1] / 'studio' / 'web'
SETTLE = 'new Promise(done=>requestAnimationFrame(()=>requestAnimationFrame(()=>requestAnimationFrame(()=>requestAnimationFrame(done)))))'

RUN = """([was,is,show,only])=>{const make=h=>{const d=document.createElement('div');d.innerHTML=h;return d};
    const a=make(was),b=make(is),plain=b.textContent,old=a.textContent;
    const n=Tracked.trackChanges(a,b,{before:'',after:'',show:new Set(show),only});
    const kept=b.cloneNode(true);kept.querySelectorAll('.gone,.still>summary').forEach(e=>e.remove());
    // Everything said before is still there to read: the words that stayed, and those that are marked as gone.
    const back=b.cloneNode(true);back.querySelectorAll('.gone-comment,.gone summary,.still>summary').forEach(e=>e.remove());
    back.querySelectorAll('.gone-word').forEach(e=>e.replaceWith(e.dataset.text));back.querySelectorAll('.gone-line').forEach(e=>e.replaceWith(e.dataset.text+'\\n'));
    back.querySelectorAll('ins,[data-kind=added]').forEach(e=>e.remove());
    const reparsed=make(b.innerHTML).innerHTML===b.innerHTML;
    return {n,html:b.innerHTML,plain,kept:kept.textContent,old,back:back.textContent,reparsed,list:Tracked.listChanges(b).map(c=>[c.kind,c.section,c.words])}}"""
ALL = ['added', 'modified', 'moved', 'removed', 'format']


def engine():
    from playwright.sync_api import sync_playwright
    with tempfile.TemporaryDirectory() as tmp, sync_playwright() as pw:
        out = Path(tmp) / 'tracked.js'
        subprocess.run(['node', str(WEB / 'node_modules/esbuild/bin/esbuild'), str(WEB / 'src/tracked.ts'), '--bundle', '--format=iife', '--global-name=Tracked', f'--outfile={out}', '--log-level=error'], check=True)
        chrome = pw.chromium.launch(channel='msedge' if os.name == 'nt' else None, headless=True)
        page = chrome.new_page()
        page.set_content('<body></body>')
        page.add_script_tag(path=str(out))
        place = Path(tmp) / 'place.js'
        subprocess.run(['node', str(WEB / 'node_modules/esbuild/bin/esbuild'), str(WEB / 'src/reading-position.ts'), '--bundle', '--format=iife', '--global-name=Place', f'--outfile={place}', '--log-level=error', '--define:process.env.NODE_ENV="production"'], check=True)
        page.add_script_tag(path=str(place))
        carry = lambda was, now, line: page.evaluate('([a,b,n])=>Place.carryLine(a,b,n)', ['\n'.join(was), '\n'.join(now), line])
        rows = [f'Line number {n}' if n % 3 else '' for n in range(1, 40)]
        assert carry(rows, rows, 17.5) == 17.5 and carry(rows, ['New', '', *rows], 17.5) == 19.5
        assert carry(rows, rows[:9] + rows[14:], 20) == 15 and carry(rows, rows[:9] + rows[14:], 11) in (9, 10, 11), 'A line that is gone leads to its neighbour'
        assert carry(rows, ['Something else'], 30) == 1 and carry(rows, ['New', '', *rows], 1) == 1

        def run(was, now, show=ALL, only=False):
            found = page.evaluate(RUN, [was, now, show, only])
            assert found['kept'] == found['plain'], ('The text itself changed', was, now, found['html'])
            assert found['reparsed'], ('The page would read it differently', found['html'])
            return found

        def kinds(was, now, **more):
            return [k for k, _, _ in run(was, now, **more)['list']]
        p = '<p>The service retries failed operations up to three times before it reports a failure.</p>'
        # Nothing changed, however the source was wrapped.
        assert run(p, p)['n'] == 0
        assert run(p, p.replace('operations up', 'operations\nup'))['n'] == 0
        found = run(p, p.replace('three', 'five'))
        assert found['n'] == 1 and 'data-text="three"' in found['html'] and '<ins class="came-word">five</ins>' in found['html'], found['html']
        # Words in bold, links and code keep their dress.
        found = run('<p>Use <strong>one large</strong> queue.</p>', '<p>Use <strong>one small</strong> queue.</p>')
        assert '<strong>one <del' in found['html'] and '<ins class="came-word">small</ins></strong>' in found['html'], found['html']
        # A rewritten passage isn't a puzzle of single words.
        found = run('<p>We copy each order to a second table and compare them once a night with a script.</p>', '<p>We copy each order with a trigger and never compare anything afterwards by hand.</p>')
        assert found['html'].count('gone-word') <= 3, found['html']
        assert kinds('<p>Alpha beta gamma delta.</p>', '<p>Entirely different words here now.</p>') == ['modified']
        assert kinds('<h2>Kept</h2><p>Gone for good.</p><p>Stays here.</p>', '<h2>Kept</h2><p>Stays here.</p>') == ['removed']
        assert kinds('<p>Stays here.</p>', '<p>Stays here.</p><p>Newly said.</p><p>And more.</p>') == ['added'], 'What was added together is one change'
        # Only a dress, or a link that leads somewhere else.
        assert kinds('<p>Do it now.</p>', '<p>Do it <em>now</em>.</p>') == ['format']
        assert run('<p>Do it now.</p>', '<p>Do it <em>now</em>.</p>', show=ALL[:-1])['n'] == 0
        found = run('<p>See <a href="https://a.example/1">the plan</a>.</p>', '<p>See <a href="https://a.example/2">the plan</a>.</p>')
        assert [k for k, _, _ in found['list']] == ['modified'] and 'retargeted' in found['html'] and 'a.example/1' in found['html']
        found = run('<p>A <img src="data:image/png;base64,AAAA" alt="x"></p>', '<p>A <img src="data:image/png;base64,BBBB" alt="x"></p>')
        assert 'Previous picture' in found['html'] and found['n'] == 1, found
        # Lists: one item changed, one new, one gone, and a level below.
        found = run('<ul><li>Read the order</li><li>Check the stock twice</li><li>Send the parcel<ul><li>By train</li></ul></li><li>Close it</li></ul>',
                    '<ul><li>Read the order</li><li>Check the stock once</li><li>Send the parcel<ul><li>By ship</li></ul></li><li>Tell the customer about it</li></ul>')
        assert [k for k, _, _ in found['list']] == ['modified', 'modified', 'modified'] and '<li class="gone"' in found['html'], found
        found = run('<ol><li><p>One thing first</p></li><li><p>Another thing</p></li></ol>', '<ol><li>One thing first</li><li>Another thing</li></ol>')
        assert found['n'] == 0, ('Tight or loose is no change', found['html'])
        # Tables: a cell, a row, a column.
        def grid(*rows):
            head, *body = rows
            return '<table><thead><tr>' + ''.join(f'<th>{c}</th>' for c in head) + '</tr></thead><tbody>' + ''.join('<tr>' + ''.join(f'<td>{c}</td>' for c in r) + '</tr>' for r in body) + '</tbody></table>'
        found = run(grid(['Name', 'Limit'], ['Retries', '3'], ['Timeout', '30 s'], ['Old', '1']), grid(['Name', 'Limit'], ['Retries', '5'], ['Timeout', '30 s'], ['Batch', '100']))
        assert found['html'].count('changed-cell') == 1 and found['html'].count('<tr class="gone"') == 1 and 'data-kind="added"' in found['html'], found['html']
        found = run(grid(['Name', 'Limit', 'Note'], ['Retries', '3', 'a']), grid(['Name', 'Unit', 'Limit'], ['Retries', 'times', '3']))
        assert 'Without the column “Note”' in found['html'] and found['html'].count('came-cell') == 2 and 'changed-cell' not in found['html'], found['html']
        # Code by its lines.
        found = run('<pre><code class="language-json">{\n  "a": 1,\n  "b": 2\n}\n</code></pre>', '<pre><code class="language-json">{\n  "a": 1,\n  "b": 3,\n  "c": 4\n}\n</code></pre>')
        assert found['n'] == 1 and 'gone-line' in found['html'] and '"a": 1' in found['html'] and '<ins class="came-word">  "c": 4</ins>' in found['html'], found['html']
        found = run('<pre><code class="language-mermaid">A --&gt; B</code></pre>', '<pre><code class="language-mermaid">A --&gt; C</code></pre>')
        assert 'Previous diagram' in found['html'] and '<ins' not in found['html']
        # A long passage that moved is said once.
        long = '<p>Every import keeps its own log, and nobody deletes it before the quarter ends.</p>'
        parts = ''.join(f'<p>Paragraph number {n} says something of its own.</p>' for n in 'abc')
        assert kinds(long + parts, parts + long) == ['moved']
        # What stayed the same can be folded, with the headings above a change kept.
        body = lambda x: '<h1>T</h1>' + ''.join(f'<h2 data-pr-start="{n}" data-pr-end="{n + 1}">S{n}</h2><p data-pr-start="{n}" data-pr-end="{n + 1}">Text {n} here</p><p data-pr-start="{n}" data-pr-end="{n + 1}">More {n} {x if n == 5 else "same"} words</p>' for n in range(9))
        found = run(body('same'), body('other'), only=True)
        assert found['html'].count('<details class="still">') == 2 and [s for _, s, _ in found['list']] == ['S5'], found['html']

        # Whatever people do to a document, its text stays whole, and the older one can be read from the marks.
        rnd = random.Random(1800)
        words = 'the order stock queue retry limit when after each table import keeps only first second never state owner step log'.split()
        say = lambda n: ' '.join(rnd.choice(words) for _ in range(n))

        def part():
            kind = rnd.randrange(6)
            if kind == 0:
                return ('h2', [say(3)])
            if kind == 1:
                return ('ul', [say(rnd.randint(2, 7)) for _ in range(rnd.randint(1, 5))])
            if kind == 2:
                return ('table', [say(2) for _ in range(rnd.randint(1, 5))])
            if kind == 3:
                return ('pre', [say(3) for _ in range(rnd.randint(1, 5))])
            return ('p', [say(rnd.randint(3, 25))])

        def html(doc):
            def one(kind, rows):
                if kind == 'ul':
                    return '<ul>' + ''.join(f'<li>{r}</li>' for r in rows) + '</ul>'
                if kind == 'table':
                    return grid(['Key', 'Value'], *[r.split(' ') for r in rows])
                if kind == 'pre':
                    return '<pre><code>' + '\n'.join(rows) + '\n</code></pre>'
                bits = rows[0].split(' ')
                bits[len(bits) // 2] = f'<strong>{bits[len(bits) // 2]}</strong>'
                return f'<{kind}>' + ' '.join(bits) + f'</{kind}>'
            return ''.join(one(*b) for b in doc)

        def edit(doc):
            doc = [(k, list(r)) for k, r in doc]
            for _ in range(rnd.randint(1, 5)):
                at, what = rnd.randrange(len(doc)), rnd.randrange(4)
                if what == 0 and len(doc) > 1:
                    del doc[at]
                elif what == 1:
                    doc.insert(at, part())
                else:
                    kind, rows = doc[at]
                    row = rnd.randrange(len(rows))
                    bits = rows[row].split(' ')
                    bits[rnd.randrange(len(bits))] = rnd.choice(words)
                    rows[row] = ' '.join(bits)
            return doc
        flat = lambda text: ''.join(text.split())
        for round in range(400):
            was = [part() for _ in range(rnd.randint(1, 12))]
            now = edit(was)
            found = run(html(was), html(now), show=['added', 'modified', 'removed'])
            assert (found['n'] == 0) == (html(was) == html(now)), (round, was, now)
            if not any(k in ('table', 'ul') for k, _ in was + now):
                assert flat(found['back']) == flat(found['old']), (round, was, now, found['html'], found['back'])
        # The same with columns that come and go, and lists inside lists.
        def deep(level=0):
            return '<ul>' + ''.join(f'<li>{say(rnd.randint(1, 5))}{deep(level + 1) if level < 3 and rnd.random() < .4 else ""}</li>' for _ in range(rnd.randint(1, 4))) + '</ul>'
        for round in range(150):
            heads = rnd.sample(['Name', 'Kind', 'Limit', 'Unit', 'Owner', 'Note'], rnd.randint(1, 6))
            other = [h for h in heads if rnd.random() < .7] + rnd.sample(['New', 'Other'], rnd.randint(0, 2)) or ['Only']
            lines = [say(1) for _ in range(rnd.randint(1, 9))]
            wide = lambda cols, keep: grid(cols, *[[k] + [say(rnd.randint(0, 3)) for _ in cols[1:]] for k in lines if rnd.random() < keep])
            run(wide(heads, 1) + deep(), wide(other, .7) + deep())
            run(f'<blockquote>{deep()}<p>{say(5)}</p></blockquote>', f'<blockquote>{deep()}<p>{say(5)}</p></blockquote>')
        # A change has the same name wherever it is found, until its words change.
        a, b = p + parts, p.replace('three', 'five') + parts
        names = lambda x, y: page.evaluate("([a,b,show])=>{const m=h=>{const d=document.createElement('div');d.innerHTML=h;return d};const o=m(a),n=m(b);Tracked.trackChanges(o,n,{before:'',after:'',show:new Set(show)});return Tracked.listChanges(n).map(c=>[c.key,c.was,c.now])}", [x, y, ALL])
        [[key, was_, now_]] = names(a, b)
        assert 'three' in was_ and 'five' in now_ and 'three' not in now_ and 'five' not in was_, (was_, now_)
        assert names(a, '<p>Something else entirely.</p>' + b)[-1][0] == key and names(a, b.replace('five', 'six'))[0][0] != key
        # A long document takes no noticeable time.
        was = [part() for _ in range(900)]
        a, b = html(was), html(edit(was))
        started = time.perf_counter()
        run(a, b)
        assert time.perf_counter() - started < 4 * PATIENCE, time.perf_counter() - started
        chrome.close()


OLD = """# Import tool

This tool copies orders into the new store. It retries failed operations up to three times before it reports a failure.

## Limits

| Setting | Value | Needed |
|---|---|---|
| Retries | 3 | Yes |
| Timeout | 30 seconds | Yes |
| Old mode | on | No |

## Steps

1. Read the order
2. Check the stock twice
3. Send the parcel

## State

The state is kept in memory. It is lost after a crash.

```json
{ "state": "memory" }
```

| Key | Kept |
|---|---|
| order | no |

Nobody has to clean up after an import, because every step can run again.

## Owners

See [the list](https://example.org/old) for names.

""" + ''.join(f'## Part {n}\n\nPart {n} stays exactly as it was.\n\nIt has a second paragraph.\n\n' for n in range(1, 14))
NEW = OLD.replace('up to three times', 'up to five times').replace('| Retries | 3 |', '| Retries | 5 |').replace('| Old mode | on | No |', '| Batch size | 100 | Yes |') \
    .replace('stock twice', 'stock once').replace(OLD[OLD.index('The state is kept'):OLD.index('Nobody has')], 'A table in the store keeps the state.\n\n') \
    .replace('example.org/old', 'example.org/new').replace('Part 9 stays exactly as it was.', 'Part 9 stays exactly as it was.\n\nThis paragraph is new, and a comment can be about it.')


class Bench:
    """The real bridge. Which files a version changed is a question for Azure, so that is answered here."""
    def __init__(self, desk, url):
        self.desk, self.url = desk, url

    def request(self, method, **args):
        if args.get('from') is not None:
            if method == 'files':
                return self.desk.request('session', url=self.url)['session']['files']
            if method == 'positions':
                return []
            if method == 'diff':
                assert (args['from'], args.get('to')) == (1, None), args
                return dict(self.desk.request('diff', url=self.url, file='Design.md'), path=args['file'], base_iteration=1)
        return self.desk.request(method, **args)

    def send(self, method, **args):
        return self.desk.send(method, **args)

    def receive(self, *args, **more):
        return self.desk.receive(*args, **more)


def soon(page, check, what=''):
    deadline = time.monotonic() + 8 * PATIENCE
    while not (found := check()):
        assert time.monotonic() < deadline, what() if callable(what) else what
        page.wait_for_timeout(40)
    return found


def screen(bench):
    def scenario(page, click, shot):
        paper, nav = page.locator('.preview-pane'), page.locator('.change-nav')
        toggle = page.get_by_role('button', name='Changes', exact=True)

        def top():
            return paper.evaluate('p=>p.scrollTop')
        page.locator('.subject', has_text='#4242').click()
        paper.locator('h1').wait_for()
        page.locator('.file-name', has_text='Design.md').click()
        paper.locator('h1', has_text='Import tool').wait_for()
        assert toggle.get_attribute('aria-pressed') == 'false' and not paper.locator('[data-change]').count(), 'It is off until somebody asks'
        click('Rendered')
        page.locator('.canvas.preview h1').wait_for()
        toggle.click()
        nav.wait_for()
        assert paper.locator('.came-word', has_text='five').count() == 1 and paper.locator('.gone-word[data-text="three"]').count() == 1
        assert paper.locator('.changed-cell').inner_text().strip() == '5' and paper.locator('tr.gone', has_text='Old mode').count() == 1
        assert paper.locator('tr[data-kind=added]', has_text='Batch size').count() == 1
        assert paper.locator('li[data-kind], li > [data-kind]').count() == 1
        gone = paper.locator('details.gone').first
        assert 'table' in gone.locator('summary').inner_text() and 'code' in gone.locator('summary').inner_text(), gone.inner_text()
        page.evaluate(SETTLE)
        shot('tracked-rendered')
        gone.locator('summary').click()
        gone.locator('table').wait_for()
        assert paper.locator('.retargeted').count() == 1
        # From one to the next, with keys, buttons and the list.
        total = int(nav.locator('b').inner_text().split()[0])
        assert total == paper.evaluate("p=>new Set([...p.querySelectorAll('[data-change]')].map(e=>e.dataset.change)).size") and total >= 7, total
        paper.evaluate('p=>p.scrollTop=0')
        page.keyboard.press('F7')
        soon(page, lambda: nav.locator('b').inner_text() == f'1 of {total}', nav.inner_text)
        assert 'five' in paper.locator('.change-now').inner_text()
        page.keyboard.press('Shift+F7')
        soon(page, lambda: nav.locator('b').inner_text() == f'{total} of {total}')
        assert 'This paragraph is new' in paper.locator('.change-now').inner_text() and top() > 300
        nav.locator('button').first.click()
        panel = page.get_by_role('dialog', name='Changes')
        assert panel.locator('h4').all_inner_texts() == ['Import tool', 'Limits', 'Steps', 'State', 'Owners', 'Part 9'], panel.locator('h4').all_inner_texts()
        shot('tracked-list')
        panel.get_by_label('Fold what stayed the same').check()
        paper.locator('details.still').first.wait_for()
        assert not paper.get_by_text('Part 2 stays exactly as it was.').is_visible()
        panel.locator('section button', has_text='stock').click()
        shot('tracked-folded')
        # Search and links find what is folded.
        page.keyboard.press('Control+f')
        page.get_by_label('Find in file').fill('Part 2 stays')
        soon(page, lambda: paper.get_by_text('Part 2 stays exactly as it was.').is_visible(), 'The fold opened')
        page.get_by_label('Find in file').fill('Old mode')
        soon(page, lambda: page.locator('.file-find small').inner_text().startswith('0/0'), 'What is gone is not in this version')
        page.get_by_title('Close search').click()
        nav.locator('button').first.click()
        panel.get_by_label('Fold what stayed the same').uncheck()
        panel.get_by_label('Removed').uncheck()
        soon(page, lambda: not paper.locator('.gone').count())
        panel.get_by_label('Removed').check()
        soon(page, lambda: paper.locator('.gone').count())
        page.keyboard.press('Escape')
        # Comments go to the right place, in new words, in changed words, and on what was removed.
        paper.locator('.came-word', has_text='five').dblclick()
        page.locator('.selection-menu').get_by_role('button', name='Comment').click()
        page.locator('.paper-thread textarea').fill('Why five?')
        page.locator('.paper-thread').get_by_role('button', name='Save draft').click()
        page.locator('.paper-thread .comment', has_text='Why five?').wait_for()
        assert page.locator('.paper-thread .comment').count() == 1
        op = next(o for o in bench.request('session', url=bench.url)['session']['draft_operations'].values() if o['body'] == 'Why five?')
        line = NEW.split('\n')[op['line_start'] - 1].encode()
        assert line[op['col_start'] - 1:op['col_end'] - 1].decode().strip() == 'five', op
        # Its words are marked, not the whole passage, although the marks split it up.
        said = page.evaluate('[...CSS.highlights].filter(([n])=>/^(comment|current)-you/.test(n)).flatMap(([,h])=>[...h].map(String)).join("")')
        assert said.strip() == 'five', said
        page.locator('.paper-thread').get_by_label('Show in the text').click()
        # With the source beside it, that becomes a diff, and both show the same place.
        click('Raw + rendered')
        page.locator('.source-pane .monaco-diff-editor').wait_for()
        assert toggle.get_attribute('aria-pressed') == 'true'
        page.locator('.source-pane .line-insert, .source-pane .char-insert').first.wait_for()
        nav.locator('button').first.click()
        panel.locator('section button', has_text='This paragraph is new').click()
        page.locator('.source-pane .view-line', has_text='This paragraph is new').first.wait_for()
        page.locator('.source-pane .change-traced').first.wait_for()
        page.evaluate(SETTLE)
        shot('tracked-both')
        # Pointing at one side shows it on the other, in both directions.
        page.mouse.move(5, 5)
        paper.locator('[data-kind=added]', has_text='This paragraph is new').hover()
        page.locator('.source-pane .change-traced').first.wait_for()
        page.locator('.source-pane .modified .view-line', has_text='This paragraph is new').first.hover(position=dict(x=60, y=8))
        soon(page, lambda: paper.locator('.change-hover', has_text='This paragraph is new').count() == 1, 'The source finds its text')
        page.mouse.move(5, 5)
        soon(page, lambda: not paper.locator('.change-hover').count())
        # Off and on again, the reader stays where they were.
        before = paper.locator('h2', has_text='Part 9').bounding_box()['y']
        toggle.click()
        nav.wait_for(state='detached')
        page.locator('.source-pane .monaco-diff-editor').wait_for(state='detached')
        page.evaluate(SETTLE)
        assert abs(paper.locator('h2', has_text='Part 9').bounding_box()['y'] - before) < 120, (paper.locator('h2', has_text='Part 9').bounding_box(), before)
        toggle.click()
        nav.wait_for()
        row = paper.locator('tr.gone', has_text='Old mode')
        row.scroll_into_view_if_needed()
        row.hover()
        row.locator('.gone-comment').click()
        page.locator('.composer .mini-header', has_text='Original · L11').wait_for()
        page.locator('.composer').get_by_role('button', name='Cancel').click()
        click('Raw + rendered')
        nav.wait_for()
        gone = paper.locator('details.gone').first
        gone.locator('summary').click()
        gone.locator('.gone-comment').last.click()
        page.locator('.composer .mini-header', has_text='Original · L21–').wait_for()
        assert page.locator('.canvas.split').count(), 'Old lines have a column of their own'
        page.locator('.composer').get_by_role('button', name='Cancel').click()
        click('Rendered')
        # Another comparison is read the same way, from the same place.
        page.locator('.canvas.preview h2', has_text='Part 7').evaluate('h=>h.scrollIntoView()')
        page.evaluate(SETTLE)
        height = paper.locator('h2', has_text='Part 7').bounding_box()['y'] - paper.bounding_box()['y']
        page.get_by_label('Base iteration').select_option('1')
        nav.get_by_text('v1 → v2').wait_for()
        soon(page, lambda: abs(paper.locator('h2', has_text='Part 7').bounding_box()['y'] - paper.bounding_box()['y'] - height) < 12,
             lambda: (paper.locator('h2', has_text='Part 7').bounding_box()['y'] - paper.bounding_box()['y'], height))
        assert page.locator('.canvas.preview').count() and paper.locator('.came-word', has_text='five').count() == 1
        page.get_by_label('Base iteration').select_option('')
        # A new file is all addition. The version before says more.
        page.locator('.file-name', has_text='New.md').click()
        paper.locator('h1', has_text='Notes').wait_for()
        toggle.click()
        page.get_by_text('so all of it is an addition', exact=False).wait_for()
        assert not nav.count() and not paper.locator('[data-change]').count()
        page.get_by_role('button', name='Compare v1 → v2').click()
        nav.wait_for()
        page.get_by_title('Close PR view').click()
        # It is kept for this document.
        page.locator('.subject', has_text='#4242').click()
        page.locator('.file-name', has_text='Design.md').click()
        nav.wait_for()
        toggle.click()
        page.get_by_title('Close PR view').click()
    return scenario


def main():
    CAPTURES.mkdir(parents=True, exist_ok=True)
    only = [name for name in sys.argv[1:] if not name.startswith('-')]
    if not only or 'engine' in only:
        engine()
        print('engine passed', flush=True)
    if only and 'screen' not in only:
        return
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
        git('init', '-b', 'main')
        git('config', 'user.name', 'Studio')
        git('config', 'user.email', 'test@example.org')
        (root / 'Design.md').write_text(OLD, encoding='utf-8', newline='\n')
        git('add', 'Design.md')
        git('commit', '-m', 'initial')
        (root / 'Design.md').write_text(NEW, encoding='utf-8', newline='\n')
        (root / 'New.md').write_text('# Notes\n\nAll of this is new.\n', encoding='utf-8', newline='\n')
        git('add', 'Design.md', 'New.md')
        path = cfg / 'sessions/azdo_example_team_commerce_4242.json'
        desk = Desk(env)
        try:
            local = desk.request('local', path=str(root), mode='staged')
            url = seed_azure(desk.request('open', url=local)['session'], path.parent)
            s = json.loads(path.read_text('utf-8'))
            s['threads'] = dict(items=[], unread={})
            s['iteration']['id'] = 2
            s['review']['iterations'] = [dict(s['iteration'], id=n) for n in (1, 2)]
            path.write_text(json.dumps(s), encoding='utf-8')
        finally:
            desk.close()
        desk = Desk(env)
        try:
            bench = Bench(desk, url)
            browser(bench, url, None, CAPTURES, scenario=screen(bench))
        finally:
            desk.close()
    print('Tracked changes passed: words, lists, tables, code, moves and random edits; navigation, folding, comments and both texts.')


if __name__ == '__main__':
    main()
