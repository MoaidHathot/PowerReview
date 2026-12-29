"""Private questions in the background: several per conversation, many conversations at once, checks in several languages.

The agent is scripted and answers only when the test opens its gate. PowerShell and C# checks are real processes.
Name parts on the command line to run only those, e.g. `studio_questions.py --browser reading`.
"""
import base64
import hashlib
import json
import os
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import time
import zlib

from studio_contract import browser, CAPTURES, Desk, everything, seed_azure, PATIENCE

URL = 'https://dev.azure.com/example/team/_git/Commerce/pullrequest/4242'


def agent():
    assert os.environ.get('DOTNET_ADD_GLOBAL_TOOLS_TO_PATH') == 'false', 'Nothing Studio starts may change the registered PATH'
    job = json.loads(input())
    data, work = job['input'], Path(os.environ['QUESTIONS_WORK'])

    def use(tool, **arguments):
        print(json.dumps(dict(tool=tool, arguments=arguments)), flush=True)
        reply = json.loads(input())
        assert 'evidence' in reply, reply
        return reply['evidence']
    question = data['question'].split('\n')[0]
    word, _, rest = question.partition(' ')
    word, name = word.rstrip(':'), rest.split(':')[0]
    evidence, citations = [], []
    if word == 'Hold':
        deadline = time.monotonic() + 60 * PATIENCE
        while not (work / name).exists():
            assert time.monotonic() < deadline, name
            time.sleep(.03)
        heard = [t['text'] for t in data.get('conversation') or []]
        text = f'Answer {name}. Earlier: {" / ".join(heard) or "nothing"}. Code: {"new" if "stock200" in json.dumps(data["parts"]) else "as asked"}.'
    elif word == 'Break':
        if (work / 'broken').exists():
            raise SystemExit(3)
        text = 'Answer after a failure.'
    elif word == 'Check':
        recipe, file, code = dict(
            powershell=('powershell', 'check.ps1', "$sum = (1..10 | Measure-Object -Sum).Sum\n\"The sum is $sum\"\ntry { 'x' | Set-Content (Join-Path $env:SystemDrive 'Users\\Public\\powerreviewer-probe.txt') -ErrorAction Stop; 'wrote outside' } catch { 'refused outside' }"),
            broken=('csharp', 'Program.cs', 'int answer = "text";\nSystem.Console.WriteLine(answer);'),
            python=('python', 'check.py', 'print(sum(range(11)))'),
            javascript=('javascript', 'check.mjs', 'console.log([1,2,3].map(n => n * 2).join())'))[name]
        seen = use('experiment', recipe=recipe, hypothesis='The sum of one to ten is 55, whatever adds it up.', edits=[dict(path=file, content=code)])
        m = json.loads(seen['result']['content'])['measurements'][0]
        text = f"{m.get('problem') or 'ran'} {m['exit_code']}: {m['output'].strip()}"
        evidence.append(seen['id'])
    elif word == 'Study':
        code = use('source_read', path='Checkout.cs', offset=1, limit=40)
        hits = use('source_search', query='stock1')
        part = use('part_read', id='p1')
        use('context_list')
        text = 'The stock is read once per order.'
        citations.append(dict(evidence=code['id'], label='Where the stock is read', locator='Lines 6–9'))
        evidence.append(hits['id'])
    else:
        text = 'Noted.'
    print(json.dumps(dict(result=dict(text=text, evidence=evidence, citations=citations))), flush=True)


class Case:
    def __init__(self, root, env, work, url, local):
        self.root, self.env, self.work, self.url, self.local = root, env, work, url, local
        self.desk = Desk(env)

    def ask(self, topic, question, url=None, **more):
        return self.desk.request('ask', url=url or self.url, topic=topic, question=question, title=topic, **more)

    def talk(self, topic, url=None):
        return self.desk.request('conversation', url=url or self.url, topic=topic)

    def talks(self, *urls):
        return {t['topic']: t for t in self.desk.request('questions', urls=list(urls))}

    def until(self, ready, what):
        deadline = time.monotonic() + 45 * PATIENCE
        while not (found := ready()):
            assert time.monotonic() < deadline, what
            time.sleep(.05)
        return found

    def answered(self, topic, count=1, url=None):
        def ready():
            c = self.talk(topic, url)
            return c if sum(m['speaker'] != 'You' for m in c['messages']) >= count and not c['turns'] else None
        return self.until(ready, f'{topic} was not answered: {self.talk(topic, url)}')

    def restart(self):
        self.desk.close()
        self.desk = Desk(self.env)

    def gate(self, name):
        (self.work / name).touch()


def background(c):
    """Order within a conversation, parallel work across them, and the limit."""
    started = time.monotonic()
    first = c.ask('thread:12', 'Hold one: the opening concern')
    c.ask('thread:12', 'Hold two: and the reply')
    c.ask('thread:13', 'Hold three: elsewhere')
    c.ask('review', 'Hold four: the whole change')
    c.ask('source:selection', 'Hold five: one passage')
    assert time.monotonic() - started < 5 * PATIENCE, 'Asking must not wait for answers'
    assert first['responding'] and first['messages'][0]['text'].startswith('Hold one')

    def states():
        return {t: (v['state'], v['waiting']) for t, v in c.talks().items()}
    c.until(lambda: states().get('review') == ('working', 0), states())
    assert states() == {'thread:12': ('working', 1), 'thread:13': ('working', 0), 'review': ('working', 0), 'source:selection': ('waiting', 1)}, (states(), c.talk('thread:12'))
    # Taken back before anybody answered, a conversation never was.
    c.ask('source:gone', 'Hold never: on second thought')
    assert states()['source:gone'] == ('waiting', 1)
    assert not c.desk.request('stop', url=c.url, topic='source:gone')['messages'] and 'source:gone' not in c.talks(c.url)
    # The first answer frees its place for the question behind it, which hears that answer.
    c.gate('one')
    c.until(lambda: len(c.talk('thread:12')['messages']) == 3, 'first answer')
    said = c.talk('thread:12')
    assert [m['speaker'] for m in said['messages']] == ['You', 'PowerReviewer', 'You'], 'An answer follows its own question'
    c.gate('two')
    said = c.answered('thread:12', 2)
    assert 'Hold one: the opening concern / Answer one' in said['messages'][3]['text'], said['messages'][3]['text']
    for name in ('three', 'four', 'five'):
        c.gate(name)
    for topic in ('thread:13', 'review', 'source:selection'):
        c.answered(topic)
    talks = c.talks()
    assert all(t['unseen'] and t['state'] is None for t in talks.values()) and talks['thread:12']['answers'] == 2, talks
    c.desk.request('conversation_seen', url=c.url, topic='thread:12')
    assert 'thread:12' not in c.talks() and c.talks(c.url)['thread:12']['answers'] == 2


def lifecycle(c):
    """Failures stay where they were asked, waiting questions can be taken back, and closing says so."""
    (c.work / 'broken').touch()
    c.ask('thread:14', 'Break: first try')
    c.until(lambda: not c.talk('thread:14')['turns'], 'failure')
    c.ask('thread:14', 'Hold later: a different one')
    c.gate('later')
    said = c.answered('thread:14')['messages']
    assert [m.get('error') and m['error'][:12] for m in said] == ['Agent closed', None, None], said
    (c.work / 'broken').unlink()
    c.ask('thread:14', 'Break: first try', again=said[0]['id'])
    said = c.answered('thread:14', 2)['messages']
    assert [m['speaker'] for m in said] == ['You', 'PowerReviewer', 'You', 'PowerReviewer'] and said[1]['text'].startswith('Answer after') and not said[0]['error']

    c.ask('thread:14', 'Hold never: stopped')
    waiting = c.ask('thread:14', 'Hold never: taken back')['messages'][-1]['id']
    c.until(lambda: c.talk('thread:14')['turns'][0]['started'], 'start')
    left = c.desk.request('stop', url=c.url, topic='thread:14', id=waiting)
    assert not any('taken back' in m['text'] for m in left['messages']) and len(left['turns']) == 1
    c.desk.request('stop', url=c.url, topic='thread:14', id=left['turns'][0]['id'])
    c.until(lambda: not c.talk('thread:14')['turns'], 'stop')
    assert c.talk('thread:14')['messages'][-1]['error'] == 'You stopped this answer.' and not c.talks(c.url)['thread:14']['unseen']

    # Stopping a whole conversation doesn't start its next question instead.
    for n in range(3):
        c.ask('thread:14', f'Hold never: all of them {n}')
    c.until(lambda: c.talk('thread:14')['turns'][0]['started'], 'start')
    c.desk.request('stop', url=c.url, topic='thread:14')
    c.until(lambda: not c.talk('thread:14')['turns'], 'stop all')
    said = c.talk('thread:14')['messages']
    assert said[-1]['text'].endswith('all of them 0') and said[-1]['error'] == 'You stopped this answer.' and c.talks(c.url)['thread:14']['question'].endswith('all of them 0')

    c.ask('review', 'Hold never: when Studio closes')
    c.ask('review', 'Hold never: still in line')
    c.until(lambda: c.talk('review')['turns'][0]['started'], 'start')
    c.restart()
    assert [m['error'] for m in c.talk('review')['messages'][-2:]] == ['Studio closed before this was answered.'] * 2
    assert c.talks()['review']['unseen'] and not c.talk('review')['responding']
    # A crash can't write that down. The next start does.
    c.desk.request('conversation_seen', url=c.url, topic='review')
    c.ask('thread:14', 'Hold never: when the power fails')
    c.ask('thread:14', 'Hold never: right behind it')
    c.until(lambda: c.talk('thread:14')['turns'][0]['started'], 'start')
    c.desk.proc.kill()
    c.desk.proc.wait()
    c.desk = Desk(c.env)
    lost = c.talks()['thread:14']
    assert lost['unseen'] and lost['error'] == 'Studio closed before this was answered.' and lost['state'] is None, lost
    assert [m['error'] for m in c.talk('thread:14')['messages'][-3:]] == ['You stopped this answer.'] + ['Studio closed before this was answered.'] * 2
    c.desk.request('conversation_seen', url=c.url, topic='thread:14')
    c.restart()
    assert 'thread:14' not in c.talks(), 'It says so once'


def pinned(c):
    """A question is about the code its author saw, however long it waits."""
    c.desk.request('settings', settings=dict(c.desk.request('init')['settings'], question_concurrency=1))
    c.ask('review', 'Hold slow: keeps the only place', url=c.local)
    c.ask('source:pinned', 'Hold old: about this version', url=c.local)
    time.sleep(1.5)
    source = c.root / 'Checkout.cs'
    before = source.read_text()
    source.write_text(before + 'var stock200 = 200;\n')
    subprocess.run(['git', 'add', 'Checkout.cs'], cwd=c.root, env=c.env, check=True)
    c.desk.request('refresh', url=c.local)
    c.ask('source:after', 'Hold old: about the new version', url=c.local)
    c.gate('slow')
    c.gate('old')
    old, new = c.answered('source:pinned', url=c.local)['messages'], c.answered('source:after', url=c.local)['messages']
    assert 'Code: as asked' in old[1]['text'] and 'Code: new' in new[1]['text'], (old[1]['text'], new[1]['text'])
    assert old[0]['source'] != new[0]['source']
    try:
        c.desk.request('settings', settings=dict(c.desk.request('init')['settings'], question_concurrency=9))
        assert False
    except ValueError as e:
        assert '1–8' in str(e)
    c.desk.request('settings', settings=dict(c.desk.request('init')['settings'], question_concurrency=3))


def checks(c):
    """Every language installed here, protected, with a reason when a program never got to answer."""
    offered = c.desk.request('review_setup', url=c.url)['checks']
    assert offered[:2] == ['C#', 'PowerShell'], offered
    c.ask('thread:13', 'Check powershell: sum')
    c.ask('thread:12', 'Check broken: compile')
    shell, broken = c.answered('thread:13', 2)['messages'][-1], c.answered('thread:12', 3)['messages'][-1]
    assert shell['text'].startswith('ran 0: The sum is 55') and 'refused outside' in shell['text'], shell['text']
    assert [(t['recipe'], t['succeeded'], t['problem']) for t in shell['trials'] + broken['trials']] == [('scratch:powershell', True, ''), ('scratch:csharp', False, 'build')]
    for language, expected in (('Python', '55'), ('JavaScript', '2,4,6')):
        if language in offered:
            c.ask('review', f'Check {language.lower()}: sum')
            text = c.answered('review', 1 + sum(m['speaker'] != 'You' for m in c.talk('review')['messages']))['messages'][-1]['text']
            assert text == f'ran 0: {expected}', text
    # Conversations from before 0.13 say "Failed" and cite "p1". They read like new ones, and stay that way.
    c.ask('thread:13', 'Study: the stock')
    study = c.answered('thread:13', 3)['messages'][-1]
    answer = study['answer']
    assert [r['label'] for r in answer['citations']] == ['Where the stock is read'], answer
    assert {r['label'] for r in answer['also_read']} == {'Search for “stock1”', 'Checkout.cs 1–50'} and len(answer['also_read']) == 2, answer
    # Without citations, an answer still shows what it rests on.
    assert [r['label'] for r in shell['answer']['citations']] == ['PowerShell check'] and not shell['answer']['also_read'], shell['answer']
    saved = next(f for f in (c.root / 'PowerReview/studio').glob('conversation-*.json') if 'Study: the stock' in f.read_text('utf-8'))
    old = json.loads(saved.read_text('utf-8'))
    for m in old:
        for t in m.get('trials') or []:
            t.pop('problem')
        if m.get('answer'):
            cited, read = m['answer']['citations'], m['answer'].pop('also_read')
            names = {'Checkout.cs 1–50': 'p1', 'PowerShell check': 'scratch:powershell'}
            m['answer']['citations'] = [dict(r, label=names.get(r['label'], r['label'])) for r in cited + read]
    saved.write_text(json.dumps(old), 'utf-8')
    said = c.talk('thread:13')['messages']
    assert all(t['problem'] == '' for m in said for t in m['trials'] or [])
    # What the agent cited stays in sight. Its number for a changed file, or for a check, becomes a name.
    assert [r['label'] for r in said[-1]['answer']['also_read']] == ['Checkout.cs 1–50'], said[-1]['answer']
    assert ['PowerShell check'] in [[r['label'] for r in m['answer']['citations']] for m in said if m['answer']]
    assert not {'"p1"', '"scratch:powershell"'} & {'"' + r['label'] + '"' for m in json.loads(saved.read_text('utf-8')) if m.get('answer') for r in m['answer']['citations']}


def reading(c):
    """The same through the page: strips on comments, the chip in the header, tabs, the tray and the evidence."""
    def scenario(page, click, screen):
        def card(number):
            return page.locator(f'.comments [data-comment="thread:{number}"]')
        page.locator('.subject', has_text='#4242').click()
        page.locator('.modified .view-line').first.wait_for()
        everything(page)
        chip = page.locator('.asking')
        # What earlier parts of this suite left behind is news too. Read it all first.
        while chip.count():
            chip.click()
            if page.get_by_role('dialog', name='Your questions').count():
                page.locator('.talks .talk').first.click()
            page.locator('.assistant').wait_for()
            page.wait_for_timeout(250)
            page.get_by_title('Back to discussions').click()
            page.wait_for_timeout(250)
        assert not page.locator('.talk-strip').count() and not page.locator('.asked').count()

        def ask(number, *questions):
            card(number).get_by_role('button', name='Ask about thread').click()
            box = page.locator('.prompt textarea')
            for q in questions:
                box.fill(q)
                box.press('Enter')
                page.locator('.message.me', has_text=q).wait_for()
                assert not box.input_value()
        ask(12, 'Hold ui-one: is the order right?', 'Hold ui-two: and who checks it?')
        page.locator('.message.pending').wait_for()
        page.locator('.in-line', has_text='Next in line').wait_for()
        screen('ask-in-line')
        # Leave. Both questions stay visible on the comment, in the header, on its tab and beside its number.
        page.get_by_title('Back to discussions').click()
        card(12).locator('.talk-strip', has_text='Answering 2 questions').wait_for()
        ask(13, 'Hold ui-three: another comment meanwhile')
        page.get_by_title('Back to discussions').click()
        chip.get_by_text('Answering 3 questions', exact=True).wait_for()
        assert page.locator('.queue-counter', has_text='Answering 3 questions').is_visible()
        assert page.locator('.inspector-tabs .ask .ai-working').is_visible() and page.locator('.tab.on .ai-working').is_visible()
        page.locator('.modified .pin .asked[data-state=working]').first.wait_for()
        screen('answering')
        chip.click()
        panel = page.get_by_role('dialog', name='Your questions')
        assert panel.locator('.talk').count() == 2 and '1 more in line' in panel.inner_text() and 'another comment meanwhile' in panel.inner_text()
        screen('your-questions')
        page.keyboard.press('Escape')
        # Answers arrive while you do something else.
        c.gate('ui-three')
        page.locator('.toast', has_text='Answer ready').wait_for()
        card(13).locator('.talk-strip[data-state=answered]', has_text='New answer').wait_for()
        assert card(12).locator('.talk-strip[data-state=working]').is_visible()
        page.locator('.titlebar .home-tab button').click()
        c.gate('ui-one')
        c.gate('ui-two')
        page.locator('.queue-counter.ready', has_text='2 new answers').wait_for(timeout=20000 * PATIENCE)
        assert page.locator('.tab', has_text='Check inventory').locator('.news-count.ai-text').inner_text().strip() == '2'
        screen('answers-elsewhere')
        page.locator('.queue-counter').click()
        page.locator('.tray .talk', has_text='Checkout.cs').first.click()
        page.locator('.assistant').wait_for()
        page.locator('.conversation .message', has_text='Answer ui-').first.wait_for()
        chip.get_by_text('New answer', exact=True).wait_for()
        chip.click()
        chip.wait_for(state='detached')
        page.locator('.message', has_text='Answer ui-').first.wait_for()
        page.get_by_title('Back to discussions').click()
        assert not page.locator('.talk-strip').count()
        assert card(12).get_by_role('button', name='Ask about thread').inner_text().split()[-1].isdigit(), 'A comment remembers that you asked'
        # A failure is news as well, with its reason and one click to try again.
        (c.work / 'broken').touch()
        ask(13, 'Break: on purpose')
        page.get_by_title('Back to discussions').click()
        strip = card(13).locator('.talk-strip[data-state=failed]')
        strip.get_by_text('Agent closed without a result.').wait_for()
        screen('no-answer')
        (c.work / 'broken').unlink()
        strip.click()
        page.locator('.unanswered').last.get_by_role('button', name='Try again').click()
        page.locator('.message', has_text='Answer after a failure.').last.wait_for(timeout=20000 * PATIENCE)
        page.locator('.toast.bad').first.wait_for(state='detached', timeout=5000 * PATIENCE)  # What it said no longer holds.
        # One conversation leads to the others.
        page.locator('.switcher').click()
        page.get_by_role('dialog', name='Conversations').locator('.talk', has_text='The whole review').click()
        page.locator('.talk-place', has_text='The whole review').wait_for()

        # What a check was, in words, with its program and output.
        page.get_by_title('Back to discussions').click()
        ask(13, 'Check powershell: once more', 'Check broken: once more', 'Study: the stock again')
        receipts = page.locator('.trial-receipt')
        receipts.filter(has_text='PowerShell check').last.get_by_text('Ran successfully').wait_for(timeout=30000 * PATIENCE)
        receipts.filter(has_text='C# check').last.get_by_text('Didn’t compile').wait_for(timeout=30000 * PATIENCE)
        page.locator('.message.pending, .in-line').first.wait_for(state='detached', timeout=30000 * PATIENCE)
        page.locator('.also-read').last.locator('summary').click()
        screen('ask-receipts')
        dialog = page.locator('dialog[open]')

        def close():
            dialog.get_by_title('Close dialog').click()
            dialog.wait_for(state='detached')
        receipts.filter(has_text='PowerShell check').last.click()
        dialog.locator('.check-outcome', has_text='Ran successfully').wait_for()
        assert 'refused outside' in dialog.locator('.printed').inner_text() and dialog.locator('.snippet-head', has_text='check.ps1').is_visible()
        assert not dialog.locator('.bars').count(), 'One program has nothing to be compared with'
        screen('evidence-check')
        dialog.get_by_label('Raw data').click()
        dialog.locator('.json-view .j-key', has_text='hypothesis').first.wait_for()
        screen('evidence-raw')
        close()
        receipts.filter(has_text='C# check').last.click()
        dialog.locator('.check-outcome', has_text='The program has an error, so the claim wasn’t tested.').wait_for()
        assert 'powerreviewer-' not in dialog.locator('.printed').inner_text() and '\\r' not in dialog.locator('.printed').inner_text()
        screen('evidence-broken-check')
        close()
        page.locator('.also-read').last.locator('.citation', has_text='Checkout.cs 1–50').click()
        assert dialog.locator('.code-lines .added .sign').first.get_attribute('data-line') == '+' and dialog.locator('.code-lines .removed .sign').get_attribute('data-line') == '−'
        screen('evidence-changed-lines')
        close()
        page.locator('.citation', has_text='Where the stock is read').last.click()
        dialog.locator('.code-lines .cited').nth(3).wait_for()
        assert [r.get_attribute('data-line') for r in dialog.locator('.code-lines .cited i').all()] == ['6', '7', '8', '9']
        # It opens at the cited lines, and a file without a folder is named once.
        assert dialog.locator('.code-lines').evaluate("e=>{const b=e.getBoundingClientRect(),r=e.querySelector('.cited').getBoundingClientRect();return r.top>=b.top&&r.bottom<=b.bottom}")
        assert dialog.locator('.proof-title').inner_text().strip() == 'Checkout.cs'
        screen('evidence-code')
        close()
        page.locator('.also-read').last.locator('.citation', has_text='Search for').click()
        dialog.locator('.hits .code-lines').wait_for()
        assert page.evaluate("[...CSS.highlights.get('snippet-match')].map(r=>r.toString())") == ['stock1'] * 11
        screen('evidence-search')
        close()

        # Whoever reads back isn't pulled away when an answer arrives. Asking leads to the end again.
        said, box = page.locator('.conversation'), page.locator('.prompt textarea')
        box.fill('Hold ui-four: while I read back')
        box.press('Enter')
        page.locator('.message.pending').wait_for()
        said.evaluate('e=>{e.scrollTop=0}')
        page.wait_for_timeout(200)
        c.gate('ui-four')
        page.locator('.message', has_text='Answer ui-four').wait_for(timeout=20000 * PATIENCE)
        page.wait_for_timeout(300)
        assert said.evaluate('e=>e.scrollTop') < 5
        box.fill('Anything: and now')
        box.press('Enter')
        page.locator('.message', has_text='Noted.').last.wait_for(timeout=20000 * PATIENCE)
        page.wait_for_timeout(300)
        assert said.evaluate('e=>e.scrollHeight-e.clientHeight-e.scrollTop') < 5
        page.get_by_title('Close PR view').click()
    browser(c.desk, c.url, None, CAPTURES, scenario=scenario)


def picture(width=640, height=360):
    """A PNG like a frame of a recording, without any library."""
    def chunk(kind, data):
        return struct.pack('>I', len(data)) + kind + data + struct.pack('>I', zlib.crc32(kind + data))

    def row(y):
        return b'\0' + b''.join(bytes((40 + x // 8, 70 + y // 4, 110 if (x // 64 + y // 60) % 2 else 160)) for x in range(width))
    return base64.b64encode(b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>2I5B', width, height, 8, 2, 0, 0, 0)) +
                            chunk(b'IDAT', zlib.compress(b''.join(map(row, range(height))))) + chunk(b'IEND', b'')).decode()


def material(c):
    """Whatever an agent brings back is shown as what it is. These records are written the way a review saves them."""
    before = sum(m['speaker'] != 'You' for m in c.talk('thread:12')['messages'])
    c.ask('thread:12', 'Anything: a place for the material')
    run = c.answered('thread:12', before + 1)['messages'][-1]['run']
    evidence = c.root / 'PowerReview/powerreviewer/runs' / run / 'evidence'
    evidence.mkdir(exist_ok=True)
    cited = []

    def record(label, tool, source, content, asked=None, **more):
        content = content if isinstance(content, str) else json.dumps(content)
        key = hashlib.sha256((label + content).encode()).hexdigest()
        (evidence / f'{key}.json').write_text(json.dumps(dict(id=key, tool=tool, input=asked or {}, observed_at='2026-12-26T09:00:00+00:00', assignment='ask',
                                                             result=dict(source=source, content=content, private=False, **more))), 'utf-8')
        cited.append(dict(evidence=key, label=label))
    video = 'https://www.youtube.com/watch?v=dQw4w9WgXcQ'
    record('Recording', 'mcp_research', video, dict(success=True, url=video, title='Design review', frames=[dict(id='frame-1', at='12:34')]),
           dict(server='zakira-replay', tool='frames', arguments=dict(source=video, at='12:34')),
           assets=[dict(title='Frame 1', kind='image', mime_type='image/png', data=picture(), locator='12:34'), dict(title='Design review', kind='link', url=video, locator='At 12:34')])
    record('Three frames', 'mcp_research', video, dict(success=True), dict(server='zakira-replay', tool='frames'),
           assets=[dict(title=f'Frame {n}', kind='image', mime_type='image/png', data=picture(320, 180), locator=f'{n}:00') for n in (1, 2, 3)])
    docs = dict(results=[dict(title='Retry guidance', url='https://learn.microsoft.com/azure/retry', content='## Retries\n\nUse **exponential** back-off:\n\n```csharp\nvar delay = TimeSpan.FromSeconds(2);\n```\n'),
                         dict(title='Limits', url='https://learn.microsoft.com/azure/limits', content='A client may send 1,200 requests per minute before it is slowed down.')])
    record('Documentation', 'mcp_research', 'microsoft-learn', docs, dict(server='microsoft-learn', tool='microsoft_docs_search'))
    # A server can answer with data and then with the same thing as text.
    record('Said twice', 'mcp_research', 'microsoft-learn', json.dumps(docs) + '\n' + json.dumps(docs, indent=2), dict(server='microsoft-learn', tool='microsoft_docs_search'))
    record('Orders', 'mcp_research', 'orders', [dict(id=n, region=r, waits=w) for n, r, w in ((1, 'West US', .4), (2, 'North Europe', 2.5), (3, 'East Asia', 1.1))], dict(server='orders', tool='list_orders'))
    record('Settings', 'mcp_research', 'settings', dict(service='checkout', limits=dict(agents=256, tools=512, ratio=.5), enabled=True, owner=None,
           portal='https://portal.azure.com/', notes='First line\nSecond line', regions=['West US', 'North Europe'], empty=[]), dict(server='settings', tool='get_settings'))
    record('Cut off', 'source_read', 'src/deep/Long.cs', json.dumps(dict(path='src/deep/Long.cs', content='\n'.join(f'var line{n} = "{n}";' for n in range(300)), offset=1))[:4000] + '\n[truncated]')
    record('Link first', 'mcp_research', 'wiki', '[The design](https://example.com/design) explains why.\n\n- It says **once** per order.\n', dict(server='wiki', tool='read_page'))
    # What C# checks recorded until 0.12.1 when nuget.org was blocked.
    complaint = 'C:\\Users\\me\\AppData\\Local\\Temp\\powerreviewer-abc.def\\Program.cs.csproj : error NU1301: Unable to load the service index for source https://api.nuget.org/v3/index.json.\n'
    record('Old check', 'experiment', 'scratch:csharp', dict(hypothesis='Codes differ only in case.', environment='Windows', artifact_id=None,
           measurements=[dict(variant='scratch', version='', exit_code=1, elapsed_ms=19600, output=complaint * 4 + '\n\nThe build failed. Fix the build errors and run again.\n')]),
           dict(recipe='csharp', hypothesis='Codes differ only in case.', edits=[dict(path='Program.cs', content='Console.WriteLine("a" == "A");\n// ' + 'a long line ' * 60 + '\n' * 3 + 'Console.WriteLine();\n' * 20)]))
    record('Comparison', 'experiment', 'experiment:benchmark', dict(hypothesis='Reading once is faster.', environment='Windows', measurements=[
           dict(variant=v, version='', exit_code=0, elapsed_ms=ms, output=f'{ms} ms') for v, ms in (('base', 4200), ('source', 2100), ('variant', 900))]),
           dict(recipe='benchmark', edits=[dict(path='Checkout.cs', replace='Read(); Read();', content='Read();')]))
    saved = next(f for f in (c.root / 'PowerReview/studio').glob('conversation-*.json') if run in f.read_text('utf-8'))
    said = json.loads(saved.read_text('utf-8'))
    said[-1]['answer']['citations'] = cited
    saved.write_text(json.dumps(said), 'utf-8')

    def scenario(page, click, screen):
        page.locator('.subject', has_text='#4242').click()
        page.locator('.modified .view-line').first.wait_for()
        everything(page)
        page.locator('.comments [data-comment="thread:12"]').get_by_role('button', name='Ask about thread').click()
        dialog = page.locator('dialog[open]')

        def show(label, name=None, close=True):
            page.locator('.cite-list .citation', has_text=label).last.click()
            dialog.locator('.proof-body').wait_for()
            if name:
                screen('evidence-' + name)

        def close():
            page.keyboard.press('Escape')
            dialog.wait_for(state='detached')
        show('Recording')
        image = dialog.locator('.picture img')
        assert image.evaluate('async image=>{await image.decode();return image.naturalWidth}') == 640
        assert dialog.locator('.text-btn.url', has_text='Design review').is_visible() and '12:34' in dialog.inner_text()
        screen('evidence-recording')
        image.click()
        page.locator('.picture-large').wait_for()
        screen('evidence-picture')
        page.keyboard.press('Escape')
        page.locator('.picture-large').wait_for(state='detached')
        assert dialog.locator('.picture').is_visible(), 'Closing the picture leaves its evidence open'
        close()
        show('Three frames', 'frames')
        tops = {round(b['y']) for b in (p.bounding_box() for p in dialog.locator('.picture').all())}
        assert dialog.locator('.picture').count() == 3 and len(tops) == 1, tops
        close()
        show('Documentation', 'documentation')
        assert dialog.locator('.passage').count() == 2 and dialog.locator('.passage h2', has_text='Retries').is_visible() and dialog.locator('.passage strong').inner_text() == 'exponential'
        close()
        show('Said twice')
        assert dialog.locator('.passage').count() == 2
        close()
        show('Orders', 'table')
        assert dialog.locator('.exhibit tbody tr').count() == 3 and dialog.locator('.exhibit th').all_inner_texts() == ['id', 'region', 'waits']
        assert dialog.locator('.exhibit th.number').all_inner_texts() == ['id', 'waits']
        close()
        show('Settings', 'json')
        view = dialog.locator('.json-view')
        assert view.locator('.j-number').all_inner_texts() == ['256', '512', '0.5'] and view.locator('.j-word').all_inner_texts() == ['true', 'null']
        assert view.locator('.j-text').inner_text() == 'First line\nSecond line' and view.locator('.j-link').is_visible() and view.locator('.j-empty').is_visible()
        dialog.get_by_label('Raw data').click()
        view.locator('.j-key', has_text='asked').wait_for()
        close()
        for label in ('Recording', 'Documentation', 'Orders', 'Settings', 'Cut off', 'Comparison'):
            show(label)
            assert dialog.locator('.proof').evaluate('e=>e.scrollWidth<=e.clientWidth'), label + ' is wider than its dialog'
            close()
        show('Cut off', 'cut')
        assert dialog.locator('.code-lines code').count() > 50 and dialog.get_by_text('Long results are cut').is_visible()
        assert dialog.locator('.proof-title small').inner_text() == 'src/deep/Long.cs'
        close()
        show('Link first')
        assert dialog.locator('.markdown a').inner_text() == 'The design' and dialog.locator('.markdown li strong').is_visible()
        close()
        show('Old check', 'old-check')
        assert 'Couldn’t run' in dialog.locator('.check-outcome').inner_text() and 'says nothing about the claim' in dialog.locator('.check-outcome').inner_text()
        assert dialog.locator('.printed b').inner_text() == '×4' and 'powerreviewer-abc' not in dialog.locator('.printed').inner_text()
        card, expand = dialog.locator('.proof-card').bounding_box(), dialog.get_by_role('button', name='Expand').bounding_box()
        assert expand['x'] + expand['width'] <= card['x'] + card['width'], 'A long line stays inside the card, and its tools in reach'
        close()
        show('Comparison', 'comparison')
        assert dialog.locator('.bars b').all_inner_texts() == ['4.2 s', '2.1 s', '900 ms'] and not dialog.locator('table').count()
        for heading in ('Before the change', 'This change', 'With the edit', 'What it changed'):
            assert dialog.locator('h4', has_text=heading).count() == 1, heading
        assert [r.get_attribute('data-line') for r in dialog.locator('.code-lines .sign').all()] == ['−', '+'] and dialog.locator('.code-lines .removed').inner_text() == 'Read(); Read();'
        close()
        page.evaluate("document.documentElement.dataset.theme='light'")
        for label, name in (('Recording', 'recording-light'), ('Settings', 'json-light'), ('Old check', 'old-check-light'), ('Comparison', 'comparison-light')):
            show(label, name)
            close()
        screen('ask-material-light')
        page.get_by_title('Close PR view').click()
    browser(c.desk, c.url, None, CAPTURES, scenario=scenario)


def passage(c):
    """A question about selected text has no comment to come back to. The header and the Ask tab lead to it."""
    note = c.root / 'Notes.md'
    note.write_text('# Checkout policy\n\nThe stock is read once per order.\n\n- First reason\n- Second reason\n')
    c.desk.request('document', path=str(note))

    def scenario(page, click, screen):
        def ask(place, question):
            page.locator('.preview-pane li', has_text=place).evaluate('''el=>{const r=document.createRange();r.selectNodeContents(el);const s=window.getSelection();
                s.removeAllRanges();s.addRange(r);el.dispatchEvent(new MouseEvent('mouseup',{bubbles:true}))}''')
            page.get_by_role('button', name='Ask', exact=True).first.click()
            page.locator('.chat-focus blockquote', has_text=place).wait_for()
            page.locator('.prompt textarea').fill(question)
            page.locator('.prompt textarea').press('Enter')
            page.locator('.message.me', has_text=question).wait_for()
            page.get_by_title('Back to discussions').click()
        click('Local files')
        page.locator('.subject', has_text='Notes').first.click()
        page.locator('.preview-pane h1').wait_for()
        ask('First reason', 'Hold first-reason: still true?')
        ask('Second reason', 'Hold second-reason: and this one?')
        chip = page.locator('.head-actions .asking')
        chip.get_by_text('Answering 2 questions', exact=True).wait_for()
        clipped = chip.locator('.signoff-text').evaluate("e=>{const b=e.closest('button').getBoundingClientRect(),r=e.getBoundingClientRect();return r.top<b.top||r.bottom>b.bottom}")
        assert not clipped, 'Both lines fit'
        screen('document-asking')
        # The tab goes on with the last conversation. The other one has a tab beside it, and a new one shows both.
        page.get_by_label('Ask PowerReviewer').click()
        page.locator('.talk-tab.on', has_text='and this one?').wait_for()
        assert page.locator('.talk-tab').count() == 2
        page.get_by_title('New conversation').click()
        home = page.locator('.ask-home')
        home.locator('.talk').nth(1).wait_for()
        assert 'Notes.md L5' in home.inner_text() and 'Notes.md L6' in home.inner_text() and page.locator('.switcher').inner_text().strip() == '2'
        screen('ask-home')
        c.gate('second-reason')
        home.locator('[data-state=answered]', has_text='and this one?').wait_for(timeout=20000 * PATIENCE)
        home.locator('.talk', has_text='and this one?').click()
        page.locator('.chat-focus blockquote', has_text='Second reason').wait_for()
        page.locator('.message', has_text='Answer second-reason').wait_for()
        # A question about everything belongs to the same place, and the others stay one click away.
        page.locator('.talk-tab', has_text='New conversation').get_by_role('tab').click()
        page.locator('.prompt textarea').fill('Anything: about the whole document')
        page.locator('.prompt textarea').press('Enter')
        page.locator('.message', has_text='Noted.').wait_for(timeout=20000 * PATIENCE)
        assert not home.count() and page.locator('.switcher').inner_text().strip() == '3'
        c.gate('first-reason')
        chip.get_by_text('New answer', exact=True).wait_for(timeout=20000 * PATIENCE)
        chip.click()
        page.locator('.message', has_text='Answer first-reason').wait_for()
        page.get_by_title('Close PR view').click()
    browser(c.desk, c.url, None, CAPTURES, scenario=scenario)


def main():
    CAPTURES.mkdir(parents=True, exist_ok=True)
    temp = Path(os.environ.get('LOCALAPPDATA', '')) / 'Temp/opencode'
    with tempfile.TemporaryDirectory(dir=temp if temp.exists() else None, ignore_cleanup_errors=True) as tmp:
        root = Path(tmp)
        cfg, work = root / 'PowerReview', root / 'gates'
        cfg.mkdir()
        work.mkdir()
        env = dict(os.environ, XDG_CONFIG_HOME=tmp, XDG_DATA_HOME=tmp, POWERREVIEW_WORKSPACE='default', QUESTIONS_WORK=str(work),
                   POWERREVIEW_STUDIO_CONFIG=str(cfg / 'studio.json'), STUDIO_TEST_OFFLINE='')
        (cfg / 'studio.json').write_text(json.dumps(dict(refresh_minutes=0, connections=[], theme='dark')))
        (cfg / 'powerreview.json').write_text(json.dumps(dict(auth=dict(azdo=dict(method='pat', pat_env_var='STUDIO_TEST_OFFLINE')))))
        profile = dict(agents={'default': dict(runtime='scripted')}, processes={'scripted': [sys.executable, str(Path(__file__).resolve()), '--agent']})
        (cfg / 'powerreviewer.json').write_text(json.dumps(dict(profiles={'default': profile})))

        def git(*args):
            subprocess.run(['git', *args], cwd=root, env=env, check=True, capture_output=True)
        git('init', '-b', 'main')
        git('config', 'user.name', 'Studio')
        git('config', 'user.email', 'test@example.org')
        source = root / 'Checkout.cs'
        source.write_text('class Stock {}\n')
        git('add', source.name)
        git('commit', '-m', 'initial')
        source.write_text(''.join(f'var stock{n} = {n}; // on hand\n' for n in range(1, 51)))
        git('add', source.name)
        d = Desk(env)
        local = d.request('local', path=tmp, mode='staged')
        url = seed_azure(d.request('open', url=local)['session'], cfg / 'sessions')
        d.close()
        probe = Path(os.environ.get('PUBLIC', root)) / 'powerreviewer-probe.txt'
        only = [name for name in sys.argv[1:] if not name.startswith('-')]
        case = Case(root, env, work, url, local)
        try:
            for part in (background, lifecycle, checks, reading, material, passage, pinned):
                if only and part.__name__ not in only or part in (reading, material, passage) and '--browser' not in sys.argv:
                    continue
                part(case)
                print('  passed:', part.__name__, flush=True)
            assert case.desk.request('traffic')['requests'] == 0 and not probe.exists()
        finally:
            for gate in ('never',):
                case.gate(gate)
            case.desk.close()
            probe.unlink(missing_ok=True)
    print('Questions passed: order, parallel work, failures, taking back, closing, pinned code, checks in several languages, indicators and evidence.')


if __name__ == '__main__':
    agent() if '--agent' in sys.argv else main()
