"""Conversations with agents: modes, who answers, teams, questions back to the user, memory, branches and attachments.

The agents are scripted. What each of them was given is written down, so the test can check who knew what.
Name parts on the command line to run only those, e.g. `studio_conversations.py --browser team`.
"""
import base64
import json
import os
from pathlib import Path
import re
import struct
import subprocess
import sys
import tempfile
import time
import zlib

from studio_contract import browser, CAPTURES, Desk, everything, seed_azure, PATIENCE

DESK = 'studio:desk'
PLACE = 'source:Checkout.cs:0:1:right:2:1:4:30'


def script(text):
    """What a scripted agent has to do is written behind an arrow, so the words in front of it read like a real question."""
    words, _, orders = text.partition(' => ')
    return words, json.loads(orders) if orders else {}


def agent():
    job = json.loads(input())
    data, work = job['input'], Path(os.environ['TALK_WORK'])
    if job['id'] == 'compose':
        return write(job, data, work)
    task = (data.get('assignment') or {}).get('task')
    words, orders = script((task or data['question']).split('\n')[0])
    with (work / 'asked.jsonl').open('a', encoding='utf-8') as log:
        print(json.dumps(dict(id=job['id'], role=job['role'], persona=job.get('persona'), model=job['settings']['model'], effort=job['settings'].get('effort'), tools=[t['name'] for t in job['tools']],
                              instructions=job['instructions'], input=data, images=[dict(i, data=len(i['data'])) for i in job.get('images', [])])), file=log)

    def use(tool, **arguments):
        print(json.dumps(dict(tool=tool, arguments=arguments)), flush=True)
        return json.loads(input())
    evidence = []
    if orders.get('read'):
        evidence.append(use('source_read', path=orders['read'], offset=1, limit=20)['evidence']['id'])
    told = [use('consult', agent=who, task=what) for who, what in orders.get('consult', [])]
    if gate := orders.get('gate'):
        deadline = time.monotonic() + 60 * PATIENCE
        while not (work / gate).exists():
            assert time.monotonic() < deadline, gate
            time.sleep(.03)
    if orders.get('fail'):
        raise SystemExit(orders['fail'])
    answer = dict(text=orders.get('text') or f'{job["role"]}: {words}', evidence=evidence)
    if told:
        answer['text'] += ' ' + ' | '.join(t['evidence'].get('text') or 'problem: ' + str(t['evidence'].get('problem')) if 'evidence' in t else 'error: ' + t['error'] for t in told)
    answer.update({k: orders[k] for k in ('ask_user', 'memory', 'title', 'proposed_body', 'exhibits', 'citations') if k in orders})
    print(json.dumps(dict(result=answer)), flush=True)


def write(job, data, work):
    """The writing assistant. What it writes is no part of what it was given: it checks its text against that."""
    pen = work / 'pen.json'
    orders = json.loads(pen.read_text('utf-8')) if pen.exists() else {}
    with (work / 'written.jsonl').open('a', encoding='utf-8') as log:
        print(json.dumps(dict(instructions=job['instructions'], model=job['settings']['model'], effort=job['settings'].get('effort'), tools=len(job['tools']), input=data)), file=log)
    if gate := orders.get('gate'):
        deadline = time.monotonic() + 60 * PATIENCE
        while not (work / gate).exists():
            assert time.monotonic() < deadline, gate
            time.sleep(.03)
    if orders.get('fail'):
        raise SystemExit(orders['fail'])
    print(json.dumps(dict(result=dict(text=orders.get('text') or 'About: ' + data['point'], notes=orders.get('notes')))), flush=True)


def order(words, **orders):
    return f'{words} => {json.dumps(orders)}'


class Case:
    def __init__(self, root, env, work, url, cfg):
        self.root, self.env, self.work, self.url, self.cfg = root, env, work, url, cfg
        self.desk = Desk(env)

    def ask(self, topic, question, url=None, **more):
        return self.desk.request('ask', url=url or self.url, topic=topic, question=question, title=more.pop('title', topic), **more)

    def talk(self, topic, url=None):
        return self.desk.request('conversation', url=url or self.url, topic=topic)

    def row(self, topic, url=None):
        return next((t for t in self.desk.request('questions', urls=[url or self.url]) if t['topic'] == topic), None)

    def change(self, topic, url=None, **what):
        return self.desk.request('conversation_set', url=url or self.url, topic=topic, **what)

    def until(self, ready, what):
        deadline = time.monotonic() + 45 * PATIENCE
        while not (found := ready()):
            assert time.monotonic() < deadline, what() if callable(what) else what
            time.sleep(.05)
        return found

    def answered(self, topic, url=None):
        self.until(lambda: not self.talk(topic, url)['turns'], lambda: f'{topic} was not answered: {self.talk(topic, url)}')
        said = self.talk(topic, url)['messages']
        assert said[-1]['speaker'] != 'You', said[-1]
        return said[-1]

    def say(self, topic, question, url=None, **more):
        self.ask(topic, question, url, **more)
        return self.answered(topic, url)

    def asked(self, start=0):
        return [json.loads(line) for line in (self.work / 'asked.jsonl').read_text('utf-8').splitlines()][start:]

    def pen(self, **orders):
        """What the writing assistant will say from now on."""
        (self.work / 'pen.json').write_text(json.dumps(orders), 'utf-8')

    def compose(self, topic, url=None, says=None, **more):
        """Have something written from a conversation. Returns what came back, and what the model was given."""
        self.pen(**(says or {}))
        self.count = getattr(self, 'count', 0) + 1
        reply = self.desk.request('compose', url=url or self.url, topic=topic, id=f'pen{self.count}', **more)
        return reply, self.written()[-1]

    def written(self):
        return [json.loads(line) for line in (self.work / 'written.jsonl').read_text('utf-8').splitlines()]

    def restart(self):
        self.desk.close()
        self.desk = Desk(self.env)

    def gate(self, name):
        (self.work / name).touch()

    def refused(self, method, **args):
        try:
            self.desk.request(method, **args)
        except ValueError as e:
            return str(e)
        raise AssertionError(f'{method} should have failed')


def picture(width=320, height=180):
    def chunk(kind, data):
        return struct.pack('>I', len(data)) + kind + data + struct.pack('>I', zlib.crc32(kind + data))

    def row(y):
        return b'\0' + b''.join(bytes(((40 + x // 4) % 256, 90 + y // 3, 150 if (x // 40 + y // 40) % 2 else 90)) for x in range(width))
    return b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>2I5B', width, height, 8, 2, 0, 0, 0)) + chunk(b'IDAT', zlib.compress(b''.join(map(row, range(height))))) + chunk(b'IEND', b'')


def speakers(c):
    """Who answers, in which mode, what they see, and that everybody knows who said what."""
    said = c.say('desk~00000001', order('How do others retry?', title='Retries elsewhere'), url=DESK, mode='explore')
    assert (said['speaker'], said['role'], said['mode'], said['version']) == ('Generalist', 'generalist', 'explore', None), said
    call = c.asked()[-1]
    assert call['input']['brief'] is None and call['input']['parts'] == [] and 'No pull request' in call['instructions'] and 'wants to explore' in call['instructions']
    assert call['persona'].startswith('Generalist, one of the AI agents') and 'source_read' not in call['tools'] and 'consult' in call['tools'], call['tools']
    row = c.row('desk~00000001', DESK)
    assert (row['about'], row['name'], row['named'], row['mode'], row['agent'], row['unseen']) == ('General', 'Retries elsewhere', False, 'explore', 'auto', True), row
    # In a review, the same agents see the review unless the user takes it out of sight.
    said = c.say(PLACE, 'What is this?', text='var stock2 = 2;', selection=dict(resource='Checkout.cs', start=2, end=4, aspect='right'), title='Checkout.cs L2–4')
    assert (said['speaker'], said['version'], said['model']) == ('PowerReviewer', 'v1', 'gpt-6.3-astra'), said
    assert c.asked()[-1]['input']['brief'] and 'source_read' in c.asked()[-1]['tools'] and 'wants to know what is true' in c.asked()[-1]['instructions']
    said = c.say(PLACE, 'And in general?', mode='explore', sees=dict(review=False), text='var stock2 = 2;', title='Checkout.cs L2–4')
    call = c.asked()[-1]
    assert said['speaker'] == 'Generalist' and call['input']['brief'] is None and call['input']['selection'] is None
    assert [(m['name'], m['text']) for m in call['input']['materials']] == [('Checkout.cs L2–4', 'var stock2 = 2;')], call['input']['materials']
    assert 'PowerReviewer' not in [t for t in call['instructions'].split()[:4]]
    c.say(PLACE, 'Nothing at all', mode='explore', sees=dict(review=False, place=False), text='var stock2 = 2;')
    assert c.asked()[-1]['input']['materials'] == []
    c.say(PLACE, 'The whole file', mode='explore', sees=dict(review=False, place=False, file=True), file='Checkout.cs')
    assert c.asked()[-1]['input']['materials'][0]['text'].count('\n') == 50
    # Somebody else takes over, and back. Each knows its own words and who said the others.
    said = c.say(PLACE, 'You disagree?', mode='challenge', agent='auto')
    assert said['speaker'] == 'Challenger' and 'to be challenged' in c.asked()[-1]['instructions']
    c.say(PLACE, 'Costs?', agent='performance')
    c.say(PLACE, 'Still sure?', mode='challenge', agent='challenger')
    turns = c.asked()[-1]['input']['conversation']
    assert [(t['speaker'], t.get('to'), t.get('you', False)) for t in turns if t['speaker'] != 'You' or t['text'].startswith(('What', 'You', 'Costs'))] == [
        ('You', 'PowerReviewer', False), ('PowerReviewer', None, False), ('Generalist', None, False), ('Generalist', None, False), ('Generalist', None, False),
        ('You', 'Challenger', False), ('Challenger', None, True), ('You', 'Performance', False), ('Performance', None, False)], turns
    assert turns[0]['mode'] == 'investigate' and turns[0]['version'] == 'v1' and turns[1]['model'] == 'gpt-6.3-astra' and turns[0]['at'].startswith('20')
    # Two conversations about the same lines know nothing of each other.
    said = c.say(PLACE + '~00000002', 'Something else about it', agent='tests', alone=True)
    assert said['speaker'] == 'Tests' and c.asked()[-1]['input']['conversation'] == [] and 'consult' not in c.asked()[-1]['tools'] and 'Answer alone' in c.asked()[-1]['instructions']
    assert {t['topic'] for t in c.desk.request('questions', urls=[c.url])} >= {PLACE, PLACE + '~00000002'}
    # A discussion can be talked about without the review, too.
    c.say('thread:12', 'Who is right?', mode='explore', sees=dict(review=False))
    assert 'Can we stop early?' in c.asked()[-1]['input']['materials'][0]['text']
    assert 'explore, investigate' in c.refused('ask', url=c.url, topic='review', question='x', mode='shout')
    c.ask('review', 'Who are you?', agent='nobody')
    c.until(lambda: not c.talk('review')['turns'], 'unknown agent')
    assert 'Unknown agent' in c.talk('review')['messages'][-1]['error']


def team(c):
    """Agents ask each other. The user sees who was asked what, live and afterwards."""
    start = len(c.asked())
    c.ask('thread:13', order('Is it worth it?', read='Checkout.cs', gate='lead', consult=[['performance', order('What does it cost?', text='Two ms.', gate='perf', read='Checkout.cs')], ['Tests', order('Is it covered?', fail='No.')], ['nobody', 'Hello?']]))
    c.until(lambda: (r := c.row('thread:13')) and (r['team'], r['step']) == (['Performance'], 'Asking Performance'), lambda: f"a specialist at work: {c.row('thread:13')}")
    c.until(lambda: len(c.desk.request('conversation_working', url=c.url, topic='thread:13')['turns'][0]['lanes'][1]['beats']) == 1, 'what it read')
    lanes = c.talk('thread:13')['turns'][0]['lanes']
    assert [(l['name'], l['task'], l['ended']) for l in lanes] == [('PowerReviewer', None, None), ('Performance', lanes[1]['task'], None)] and lanes[1]['task'].startswith('What does it cost?')
    assert [(b['kind'], b['text']) for l in lanes for b in l['beats']] == [('code', 'Checkout.cs')] * 2, lanes
    c.gate('perf')
    c.gate('lead')
    said = c.answered('thread:13')
    assert said['text'] == 'ask: Is it worth it? Two ms. | problem: Agent closed without a result. Its last words: No. | error: ArgumentException', said['text']
    assert [(t['role'], t['name'], t['text'], t['problem']) for t in said['answer']['team']] == [('performance', 'Performance', 'Two ms.', None), ('tests', 'Tests', '', 'Agent closed without a result. Its last words: No.')]
    assert [r['label'] for r in said['answer']['team'][0]['citations']] == ['Checkout.cs'] and said['answer']['contributors'] == ['ask', 'performance', 'tests']
    helper = next(a for a in c.asked(start) if a['role'] == 'performance')
    assert helper['input']['assignment']['asked_by'] == 'PowerReviewer' and 'consult' not in helper['tools'] and helper['id'] == 'consult-1'
    # What a specialist said stays its own when it is asked directly later.
    c.say('thread:13', 'Tell me more', agent='performance')
    turn = next(t for t in c.asked()[-1]['input']['conversation'] if t.get('consulted'))
    assert turn['consulted'] == [dict(speaker='Performance', task=turn['consulted'][0]['task'], text='Two ms.', you=True)] and not turn.get('you')


def questions(c):
    """An agent can ask the user something. It waits, also over a restart, until somebody deals with it."""
    ask = dict(question='How many orders a day?', why='It decides whether a cache pays off.', options=['Hundreds', 'Millions'])
    said = c.say('thread:14', order('Do we need a cache?', ask_user=ask, title='Caching orders'))
    assert said['answer']['inquiry'] == ask and said['resolved'] is None
    c.desk.request('conversation_seen', url=c.url, topic='thread:14')
    c.restart()
    waiting = lambda: [t['topic'] for t in c.desk.request('questions', urls=[]) if t['asks'] and not t['later']]
    assert waiting() == ['thread:14'] and c.row('thread:14')['asks'] == 'How many orders a day?', 'It waits although it was read'
    # Later is not never.
    c.change('thread:14', later=True)
    assert waiting() == [] and c.row('thread:14')['asks'] and c.row('thread:14')['later']
    c.change('thread:14', later=False)
    said = c.say('thread:14', order('Millions'), reply=said['id'])
    assert waiting() == [] and [m['resolved'] for m in c.talk('thread:14')['messages'] if m['answer'] and m['answer'].get('inquiry')] == ['answered']
    turns = c.asked()[-1]['input']['conversation']
    assert turns[-1]['text'].endswith('Asked the user: How many orders a day?'), turns
    assert c.talk('thread:14')['messages'][-2]['reply']
    c.say('thread:14', order('And now?', ask_user=dict(question='Which region?')))
    c.change('thread:14', dismiss=True)
    assert waiting() == [] and c.talk('thread:14')['messages'][-1]['resolved'] == 'dismissed'
    # Whoever already asked the next question isn't waiting to be asked.
    c.ask('thread:14', order('First', gate='slow', ask_user=dict(question='Really?')))
    c.ask('thread:14', order('Second', gate='slow'))
    c.gate('slow')
    c.answered('thread:14')
    assert waiting() == []


def memory(c):
    """What a conversation has established stays short, belongs to it, and the user has the last word."""
    c.say('desk~0000000a', order('Settle it', memory=['We cache for a minute.', 'Alex decides.']), url=DESK, mode='explore')
    assert c.talk('desk~0000000a', DESK)['memory'] == ['We cache for a minute.', 'Alex decides.']
    c.ask('desk~0000000a', order('Go on', gate='memory', memory=['We cache for a minute.', 'Alex decides.', 'Redis is out.']), url=DESK)
    c.until(lambda: c.asked()[-1]['input']['question'].startswith('Go on'), 'start')
    assert c.asked()[-1]['input']['memory'] == ['We cache for a minute.', 'Alex decides.']
    c.change('desk~0000000a', DESK, memory=['We cache for a minute.', 'Sam decides.'])
    c.gate('memory')
    c.answered('desk~0000000a', DESK)
    assert c.talk('desk~0000000a', DESK)['memory'] == ['We cache for a minute.', 'Redis is out.', 'Sam decides.'], 'A correction isn’t undone by an answer that didn’t know about it'
    c.say('desk~0000000a', 'Nothing new', url=DESK)
    assert len(c.talk('desk~0000000a', DESK)['memory']) == 3
    c.change('desk~0000000a', DESK, memory=[])
    assert c.talk('desk~0000000a', DESK)['memory'] == []


def order_of_things(c):
    """Names, pins, settled and deleted conversations, branches, unsent text and search."""
    topic = 'desk~0000000b'
    c.say(topic, order('One about penguins', title='Birds'), url=DESK)
    first = c.talk(topic, DESK)['messages'][-1]['id']
    c.say(topic, order('Two about whales', title='Mammals', memory=['Whales are no fish.']), url=DESK)
    assert c.row(topic, DESK)['name'] == 'Birds', 'A name an agent proposed doesn’t change with every answer'
    c.change(topic, DESK, name='Animals', pinned=True)
    c.say(topic, order('Three', title='Else'), url=DESK)
    assert (c.row(topic, DESK)['name'], c.row(topic, DESK)['pinned']) == ('Animals', True)
    c.change(topic, DESK, settled=True)
    assert c.row(topic, DESK)['settled'] and not c.row(topic, DESK)['unseen']
    c.say(topic, 'Four', url=DESK)
    assert not c.row(topic, DESK)['settled'], 'Going on opens it again'
    # A branch shares the beginning and nothing after it.
    branch = c.desk.request('conversation_branch', url=DESK, topic=topic, message=first)['topic']
    assert branch != topic and branch.startswith('desk~') and c.row(branch, DESK)['from'] == topic and c.row(branch, DESK)['name'] == 'Animals · branch'
    assert [m['text'] for m in c.talk(branch, DESK)['messages'][::2]] == ['One about penguins => {"title": "Birds"}'] and c.talk(branch, DESK)['memory'] == []
    c.say(branch, 'Elsewhere', url=DESK)
    assert len(c.asked()[-1]['input']['conversation']) == 2 and len(c.talk(topic, DESK)['messages']) == 8
    whole = c.desk.request('conversation_branch', url=DESK, topic=branch)['topic']
    assert len(c.talk(whole, DESK)['messages']) == 4
    c.desk.request('conversation_delete', url=DESK, topic=whole)
    assert c.row(whole, DESK) is None and c.talk(whole, DESK)['messages'] == []
    # Typed and not sent.
    c.change(topic, DESK, unsent='Half a thou')
    c.change('desk~0000000c', DESK, unsent='Not even started')
    c.restart()
    assert c.talk(topic, DESK)['unsent'] == 'Half a thou' and c.row(topic, DESK)['unsent'] and c.talk('desk~0000000c', DESK)['unsent'] == 'Not even started'
    c.say(topic, 'Half a thought', url=DESK)
    assert c.talk(topic, DESK)['unsent'] is None
    # Everything is found again, by words that can be apart.
    found = c.desk.request('conversations', words='whales penguins')
    assert [f['talk']['topic'] for f in found] == [topic] and 'whales' in found[0]['found'], found
    assert len(c.desk.request('conversations')) >= 5 and not c.desk.request('conversations', words='penguins giraffes')
    c.ask(topic, order('Busy', gate='busy'), url=DESK)
    assert 'Stop the answer first' in c.refused('conversation_delete', url=DESK, topic=topic)
    c.gate('busy')
    c.answered(topic, DESK)


def attachments(c):
    """Pictures and texts go to the agent, stay in sight for the rest of the conversation, and leave with it."""
    give = lambda name, data: c.desk.request('attach', name=name, data=base64.b64encode(data).decode())
    image, note = give('sketch.png', picture()), give('spec.md', 'Orders may wait a day.\n'.encode())
    assert (image['mime'], note['mime'], note['size']) == ('image/png', 'text/markdown', 23)
    assert give('again.png', picture())['id'] == image['id'], 'Stored once'
    assert 'neither a picture nor text' in c.refused('attach', name='tool.exe', data=base64.b64encode(b'MZ\x90\0\3').decode())
    assert 'is empty' in c.refused('attach', name='x.txt', data=base64.b64encode(b' \n').decode())
    topic = 'desk~0000000d'
    c.say(topic, 'What does it say?', url=DESK, attachments=[image, note])
    call = c.asked()[-1]
    assert [i['name'] for i in call['images']] == ['sketch.png'] and [(m['name'], m['text'], m['evidence']) for m in call['input']['materials']] == [('spec.md', 'Orders may wait a day.\n', 'attached:spec.md')]
    said = c.say(topic, order('Go on', citations=[dict(evidence='attached:spec.md', label='The spec')]), url=DESK)
    call = c.asked()[-1]
    assert len(call['images']) == 1 and len(call['input']['materials']) == 1 and call['input']['conversation'][0]['text'].endswith('(attached: sketch.png, spec.md)')
    assert [r['label'] for r in said['answer']['citations']] == ['The spec']
    assert c.desk.request('attachment', id=note['id'])['text'] == 'Orders may wait a day.\n' and c.desk.request('attachment', id=image['id'])['mime'] == 'image/png'
    c.say('review', 'With the review', attachments=[note])
    assert c.asked()[-1]['input']['materials'][0]['name'] == 'spec.md' and c.asked()[-1]['input']['brief']
    kept = lambda: {f.name for f in (c.root / 'PowerReview/studio/attachments').iterdir()}
    for f in (c.root / 'PowerReview/studio/attachments').iterdir():
        os.utime(f, (time.time() - 4 * 86400,) * 2)
    c.desk.request('conversation_delete', url=DESK, topic=topic)
    assert kept() == {note['id']}, 'Another conversation still uses it'
    assert 'isn’t' in c.refused('attachment', id=image['id']) or "isn't" in c.refused('attachment', id=image['id'])


def defaults(c):
    """How conversations start is a setting, in the window and in studio.json."""
    settings = c.desk.request('init')['settings']
    assert settings['conversations'] == dict(layout='docked', team=True, model=None, effort=None)
    agents = c.desk.request('init')['agents']
    assert [a['name'] for a in agents][:3] == ['Generalist', 'PowerReviewer', 'Researcher'] and all(a['good'] for a in agents)
    assert {'generalist', 'challenger', 'performance'} <= set(c.desk.request('review_setup', url=DESK)['talking_roles'])
    c.desk.request('settings', settings=dict(settings, conversations=dict(layout='floating', team=False, model='small', effort='low')))
    c.say('desk~0000000e', 'Alone?', url=DESK)
    call = c.asked()[-1]
    assert (call['model'], call['effort']) == ('small', 'low') and 'consult' not in call['tools'], call
    said = c.say('desk~0000000e', 'With others, and another model', url=DESK, alone=False, model='big')
    assert (c.asked()[-1]['model'], c.asked()[-1]['effort']) == ('big', None) and 'consult' in c.asked()[-1]['tools'] and said['model'] == 'big'
    assert 'docked, floating or expanded' in c.refused('settings', settings=dict(settings, conversations=dict(layout='sideways')))
    c.desk.request('settings', settings=settings)
    # What a review is offered doesn't change with who can talk.
    assert 'generalist' not in c.desk.request('review_setup', url=c.url)['agents']


def drafting(c):
    """A comment, a reply or a conclusion is written from what was said, for the user to change. It knows how they write."""
    topic = 'source:Checkout.cs:0:1:right:16:0:18:0'
    first = c.say(topic, order('Is it released?', text='No. `stock17` stays for 15 minutes.'), text='var stock16 = 16;', title='Checkout.cs L16–18')
    last = c.say(topic, order('Sure?', text='Yes. Nobody calls `Release`.', memory=['It stays for 15 minutes.'], read='Checkout.cs'))
    place = dict(file='Checkout.cs', start=16, end=18, code='var stock16 = 16; // on hand\nvar stock17 = 17; // on hand\nvar stock18 = 18; // on hand', before='var stock15 = 15; // on hand', after='var stock19 = 19; // on hand')
    text, given = c.compose(topic, place=place, suggest=True, says=dict(text='Who releases `stock17`? It stays for 15 minutes.', notes=['Nobody ran it.']))
    assert (text['text'], text['notes'], text['model']) == ('Who releases `stock17`? It stays for 15 minutes.', ['Nobody ran it.'], 'gpt-6.3-astra'), text
    data = given['input']
    assert data['point'] == 'Yes. Nobody calls `Release`.' and [t['speaker'] for t in data['conversation']] == ['You', 'PowerReviewer'] * 2, data
    assert data['place']['lines'] == '16–18' and data['place']['code_before'] == 'var stock15 = 15; // on hand' and data['subject'] == 'Check inventory before checkout' and data['known'] == ['It stays for 15 minutes.']
    assert given['tools'] == 0 and given['effort'] is None and 'one ```suggestion block' in given['instructions']
    # An earlier answer can be the point, and then nobody has said anything after it.
    text, given = c.compose(topic, message=first['id'], point='for 15 minutes', approach='question', voice='short', evidence=False, says=dict(text='Is 15 minutes on purpose?'))
    assert given['input']['point'] == 'for 15 minutes' and len(given['input']['conversation']) == 2 and 'at most 30 words' in given['instructions'] and 'Ask. One question' in given['instructions'] and given['input']['place'] is None
    # What nobody said is written again, and named if it stays.
    before = len(c.written())
    text, given = c.compose(topic, says=dict(text='Call `ReleaseAll` within 99 seconds.'))
    assert len(c.written()) == before + 2 and [n.split(' is ')[0] for n in text['notes']] == ['`ReleaseAll`', 'The number 99'], text
    # How the user writes: their own words here and in other recent reviews, never those of an agent under their name.
    path = c.cfg / 'sessions/azdo_example_team_commerce_4243.json'
    other = json.loads(path.read_text('utf-8'))
    def item(cid, who, body):
        return dict(id=cid, thread_id=70 + cid, author=dict(name=who, id='me' if who == 'You' else who.lower()), body=body, created_at=f'2026-10-0{cid}T10:00:00Z', updated_at='2026-10-09T10:00:00Z')
    bodies = [('You', 'nit: this reads better as a pattern, @<11111111-1122-3344-5566-778899001122>'), ('You', 'Could we stop as soon as one is found?\n\n```csharp\nbreak;\n```'), ('You', '<!-- powerreview-agent: Bot -->\nThis should be a pattern match instead.'),
              ('Dana', 'I would rather keep the loop as it is, for now.'), ('You', 'Done.'), ('You', 'An agent wrote this one, and it was posted for me.')]
    other['threads']['items'] = [dict(id=70 + n, status='Active', comments=[item(n, *b)]) for n, b in enumerate(bodies, 1)]
    other['draft_operations'] = dict(posted=dict(operation_type='Comment', status='Submitted', author='Ai', body=bodies[5][1], published_thread_id=76, created_at='2026-10-06T10:00:00Z', updated_at='2026-10-06T10:00:00Z'))
    path.write_text(json.dumps(other), 'utf-8')
    samples = c.compose(topic)[1]['input']['samples']
    assert samples == ['Could we stop as soon as one is found?\n\n[code]', 'nit: this reads better as a pattern, @someone'], samples
    # A reply knows the discussion, and which message it is for.
    c.say('thread:12~0000000d', 'Who is right?')
    reply, given = c.compose('thread:12~0000000d', thread=12, kind='reply', focus=1, says=dict(text='Not as discussed.'))
    assert [(r['author'], r.get('you', False), r.get('answer', False)) for r in given['input']['discussion']] == [('You', True, True), ('Alex Chen', False, False)], given['input']['discussion']
    assert 'reply in discussion' in given['instructions'] and reply['notes'] == []
    assert 'no longer available' in c.refused('compose', url=c.url, topic='thread:12~0000000d', id='x', thread=99, kind='reply')
    # What others can't open is worth a word, unless only the user will read it.
    c.say(topic, order('Which way?', ask_user=dict(question='Left or right?')))
    assert c.row(topic)['asks'] == 'Left or right?'
    note = c.desk.request('attach', name='secret plan.md', data=base64.b64encode(b'# Plan\n\nShip on Friday.\n').decode())
    c.say(topic + '~0000000e', order('When?', text='On Friday.', citations=[dict(evidence='attached:secret plan.md', label='The plan')]), attachments=[note])
    assert '“The plan”' in c.compose(topic + '~0000000e', says=dict(text='Friday?'))[0]['notes'][0]
    # A conclusion is about all of it, the user's last word included, and it is theirs to change.
    said, given = c.compose(topic + '~0000000e', kind='conclusion')
    assert said['notes'] == [] and 'weeks later' in given['instructions'] and given['input']['samples'] is None
    c.change(topic, conclusion=' Nobody releases it. We ask Alex. ', settled=True)
    row = c.row(topic)
    assert row['conclusion'] == 'Nobody releases it. We ask Alex.' and row['settled'] and row['concluded'] and not row['asks']
    assert c.talk(topic)['messages'][-1]['resolved'] == 'dismissed', 'A settled conversation asks nothing any more'
    assert [r['found'] for r in c.desk.request('conversations', words='ask alex')] == ['Nobody releases it. We ask Alex.']
    assert 'Shorten' in c.refused('conversation_set', url=c.url, topic=topic, conclusion='x' * 4001)
    branch = c.desk.request('conversation_branch', url=c.url, topic=topic)['topic']
    assert c.row(branch)['conclusion'] is None and c.row(branch)['wrote'] is None
    c.change(topic, conclusion='')
    assert c.row(topic)['conclusion'] is None and c.row(topic)['concluded'] is None
    # The comment that comes out of it leads back to it.
    session = c.desk.request('session', url=c.url)['session']
    made = c.desk.request('draft', url=c.url, revision=session['revision'], action='create', body='Who releases it?', file='Checkout.cs', start=16, end=18, commit=session['iteration']['source_commit'], conversation=topic, message=last['id'])
    assert c.row(topic)['wrote'] == [dict(draft=made['id'], message=last['id'])], c.row(topic)['wrote']
    c.desk.request('draft', url=c.url, revision=made['view']['session']['revision'], action='edit', id=made['id'], body='Who releases it, and when?', conversation=topic)
    assert c.row(topic)['wrote'] == [dict(draft=made['id'], message=None)]
    # Rewritten in another conversation, it belongs to that one.
    again = c.desk.request('draft', url=c.url, revision=c.desk.request('session', url=c.url)['session']['revision'], action='edit', id=made['id'], body='Who releases it?', conversation=branch, message=last['id'])
    assert c.row(topic)['wrote'] == [] and c.row(branch)['wrote'] == [dict(draft=made['id'], message=last['id'])] and again['id'] == made['id']
    c.desk.request('draft', url=c.url, revision=again['view']['session']['revision'], action='delete', id=made['id'])
    # In general conversations there is nothing to comment on, but they can end as well.
    c.say('desk~0000000f', 'What is a hold?', url=DESK)
    said, given = c.compose('desk~0000000f', url=DESK, kind='conclusion')
    assert said['text'] == 'About: generalist: What is a hold?' and given['input']['subject'] is None
    # Nothing to write from.
    c.ask('desk~00000010', order('Later?', gate='much later'), url=DESK)
    assert 'no answer' in c.refused('compose', url=DESK, topic='desk~00000010', id='x') and "isn't there" in c.refused('compose', url=c.url, topic=topic, id='x', message='gone')
    c.gate('much later')
    c.answered('desk~00000010', DESK)
    assert 'Unknown way' in c.refused('compose', url=c.url, topic=topic, id='x', voice='pirate')
    # Stop means now.
    c.pen(gate='never')
    slow = c.desk.send('compose', url=c.url, topic=topic, id='slow', instruction='Slowly')
    c.until(lambda: c.written()[-1]['input']['instruction'] == 'Slowly', 'a slow text')
    c.desk.request('reword_stop', id='slow')
    try:
        c.desk.receive(slow)
        raise AssertionError('It was stopped.')
    except ValueError as e:
        assert 'Stopped' in str(e), e
    c.pen()


def soon(page, ready, what):
    """Wait in a way that lets the page go on: it talks to this process."""
    deadline = time.monotonic() + 20 * PATIENCE
    while not (found := ready()):
        assert time.monotonic() < deadline, what
        page.wait_for_timeout(50)
    return found


def quiet(c):
    """Whatever earlier parts left behind has been read and answered."""
    for t in c.desk.request('conversations'):
        t = t['talk']
        c.desk.request('conversation_seen', url=t['url'], topic=t['topic'])
        if t['asks']:
            c.change(t['topic'], t['url'], dismiss=True)


def enter(page):
    page.locator('.subject', has_text='#4242').click()
    page.locator('.modified .view-line').first.wait_for()
    page.wait_for_timeout(400)


def drag(page, first, last):
    # From top to bottom. The editor adds lines to its page in the order they come into view.
    rows = sorted((r for r in (line.bounding_box() for line in page.locator('.modified .view-line').all()) if r), key=lambda r: r['y'])
    a, b = rows[first - 1], rows[last - 1]
    page.mouse.move(a['x'] + 2, a['y'] + 10)
    page.mouse.down()
    page.mouse.move(b['x'] + 120, b['y'] + 10, steps=6)
    page.mouse.up()
    page.locator('.selection-menu').wait_for()


class Panel:
    """One conversation on screen, wherever it is."""
    def __init__(self, page, frame='.inspector'):
        self.page, self.at = page, page.locator(frame)
        self.box = self.at.locator('.prompt textarea')

    def ask(self, words, **orders):
        self.box.fill(order(words, **orders) if orders else words)
        self.box.press('Enter')
        self.at.locator('.message.me', has_text=words).last.wait_for()
        assert self.box.input_value() == ''

    def hear(self, words):
        self.at.locator('.message:not(.me, .pending)', has_text=words).last.wait_for(timeout=30000 * PATIENCE)

    def mode(self, name=None):
        radio = self.at.get_by_role('radio', name=name) if name else self.at.locator('.ways-switch [aria-checked=true]')
        if name:
            radio.click()
        return radio.get_attribute('aria-label')

    def whom(self):
        button = self.at.get_by_label('Who should answer')
        return button.inner_text().strip(), button.get_attribute('title')

    def sights(self):
        """What is in sight, and what could be."""
        return [(s.inner_text().strip(), 'ghost' in s.get_attribute('class')) for s in self.at.locator('.sights .sight').all() if s.inner_text().strip()]


def paste(area, name, mime, data):
    area.evaluate("""(area,[name,mime,data])=>{const bytes=Uint8Array.from(atob(data),c=>c.charCodeAt(0)),t=new DataTransfer();t.items.add(new File([bytes],name,{type:mime}));
        area.dispatchEvent(new ClipboardEvent('paste',{clipboardData:t,bubbles:true,cancelable:true}))}""", [name, mime, base64.b64encode(data).decode()])


def talking(c):
    """Asking about code, switching who answers and how, and several conversations as tabs."""
    quiet(c)
    def scenario(page, click, screen):
        enter(page)
        p = Panel(page)
        drag(page, 2, 4)
        page.locator('.selection-menu').get_by_role('button', name='Ask', exact=True).click()
        p.at.locator('.chat-focus .code-lines', has_text='stock2').wait_for()
        assert p.mode() == 'Investigate' and p.whom() == ('Auto', 'PowerReviewer leads, and asks others when it helps')
        assert p.sights() == [('#4242 + repository', False), ('L2–4', False)], p.sights()
        # Exploring starts with an open mind: the review steps out of sight, and somebody else leads.
        p.mode('Explore')
        assert p.sights()[0] == ('#4242 + repository', True) and p.whom()[1].startswith('Generalist') and p.box.get_attribute('placeholder') == 'What if…'
        p.mode('Investigate')
        assert p.sights()[0] == ('#4242 + repository', False)
        # Whoever decides that themselves isn't overruled.
        p.at.locator('.sight', has_text='#4242').get_by_title('Take it out of sight').click()
        p.mode('Explore')
        p.mode('Investigate')
        assert p.sights()[0] == ('#4242 + repository', True)
        p.at.locator('.sight.ghost', has_text='#4242').click()
        # What is typed right after Enter is the next question.
        p.box.fill('What is this?')
        p.box.press('Enter')
        page.keyboard.type('Next')
        p.at.locator('.message.me', has_text='What is this?').wait_for()
        assert p.box.input_value() == 'Next', p.box.input_value()
        p.box.fill('')
        p.hear('ask: What is this?')
        assert p.at.locator('.talk-tab.on').inner_text().strip() == 'What is this?', 'Until somebody names it, the question does'
        # @ chooses who answers and leaves no text. Another agent takes over, and later comes back.
        p.box.press_sequentially('@perf')
        page.get_by_role('listbox', name='Ask an agent').get_by_role('option', name='Performance').wait_for()
        screen('talk-choose-agent')
        p.box.press('Enter')
        assert p.box.input_value() == '' and p.whom() == ('Performance', 'Performance answers')
        p.ask('Costs?')
        p.hear('performance: Costs?')
        assert p.at.locator('.to').last.inner_text() == 'to Performance' and p.at.locator('.handover').last.inner_text() == 'Performance takes over'
        p.at.locator('.turn[data-last]').get_by_role('button', name='Challenge').click()
        p.hear('challenger: Challenge this.')
        assert p.mode() == 'Challenge' and p.at.locator('.handover').last.inner_text() == 'Challenger takes the other side'
        assert c.asked()[-1]['input']['conversation'][-1]['speaker'] == 'Performance'
        p.box.press_sequentially('@powerr')
        p.box.press('Enter')
        p.mode('Investigate')
        p.ask('Settled?', title='Reading stock')
        p.hear('ask: Settled?')
        assert p.at.locator('.handover').last.inner_text() == 'Back to PowerReviewer'
        p.at.locator('.talk-tab.on', has_text='Reading stock').wait_for()
        assert p.at.locator('.way').all_inner_texts() == ['Challenge', 'Investigate'], 'Only a change of mind is worth a word'

        # A branch takes the beginning along and leaves everything else where it was.
        first = p.at.locator('.turn.agent').first
        first.hover()
        first.get_by_title('Go on from here in a conversation of its own').click()
        p.at.locator('.branched', has_text='Reading stock').wait_for()
        assert p.at.locator('.message').count() == 2 and p.at.locator('.talk-tab').count() == 2
        p.ask('Somewhere else')
        p.hear('ask: Somewhere else')
        # What was typed, attached and chosen waits in each tab.
        p.box.fill('Half a thou')
        paste(p.box, 'image.png', 'image/png', picture())
        p.at.locator('.sight.file', has_text='Pasted picture').wait_for()
        p.mode('Challenge')
        p.at.locator('.talk-tab', has_text='Reading stock').first.get_by_role('tab').click()
        p.at.locator('.message.me', has_text='Costs?').wait_for()
        assert (p.box.input_value(), p.mode(), p.at.locator('.sight.file').count()) == ('', 'Investigate', 0), (p.box.input_value(), p.mode(), p.at.locator('.sight.file').count())
        p.at.locator('.talk-tab', has_text='branch').get_by_role('tab').click()
        p.at.locator('.branched').wait_for()
        assert (p.box.input_value(), p.mode(), p.at.locator('.sight.file').count()) == ('Half a thou', 'Challenge', 1), (p.box.input_value(), p.mode(), p.at.locator('.sight.file').count())
        screen('talk-tabs')
        # A closed tab is only put away.
        p.at.locator('.talk-tab.on .tab-close').click()
        assert p.at.locator('.talk-tab').count() == 1
        p.at.locator('.switcher').click()
        page.get_by_role('dialog', name='Conversations').locator('.talk', has_text='branch').click()
        assert p.box.input_value() == 'Half a thou'

        # Name it, pin it, put it away, delete it.
        more = p.at.get_by_title('More for this conversation')
        more.click()
        page.get_by_role('menuitem', name='Rename').click()
        name = page.get_by_label('Name of this conversation')
        name.fill('A side street')
        name.press('Enter')
        p.at.locator('.talk-tab.on', has_text='A side street').wait_for()
        more.click()
        page.get_by_role('menuitem', name='Settled. Put it away').click()
        soon(page, lambda: any(t['settled'] and t['name'] == 'A side street' for t in c.desk.request('questions', urls=[c.url])), 'settled')
        more.click()
        page.get_by_role('menuitem', name='Delete…').click()
        page.locator('dialog').get_by_role('button', name='Delete', exact=True).click()
        p.at.locator('.talk-tab', has_text='A side street').wait_for(state='detached')
        assert not any(t['name'] == 'A side street' for t in c.desk.request('questions', urls=[c.url]))

        # The arrow beside Ask: an idea, something general, or this code for another conversation.
        page.get_by_title('Back to discussions').click()

        def also(item):
            page.get_by_label('More ways to ask').click()
            page.get_by_role('menuitem', name=item).click()
        page.locator('.modified .pin.chat').wait_for()
        also('Explore an idea')
        assert p.mode() == 'Explore' and p.sights() == [('#4242 + repository', True), ('L2–4', False), ('Checkout.cs', True)], p.sights()
        p.ask('A cache?')
        p.hear('generalist: A cache?')
        assert c.asked()[-1]['input']['brief'] is None and c.asked()[-1]['input']['materials'][0]['text'].startswith('var stock2')
        p.at.get_by_role('button', name='Check against the PR').click()
        p.hear('ask: Hold this against this pull request')
        assert c.asked()[-1]['input']['brief'] and p.sights()[0] == ('#4242 + repository', False)
        assert not p.at.locator('.turn[data-last]').get_by_role('button', name='Check against the PR').count()
        page.get_by_title('Back to discussions').click()
        also('Ask something general')
        assert p.sights() == [('#4242 + repository', True), ('L2–4', True), ('Checkout.cs', True)] and p.whom()[1].startswith('Generalist')
        p.ask('What is a stock?')
        p.hear('generalist: What is a stock?')
        page.get_by_title('Back to discussions').click()
        also('Add to “What is a stock?”')
        p.at.locator('.sight.file', has_text='Checkout.cs L2–4').wait_for()
        p.ask('And this?')
        p.hear('generalist: And this?')
        assert 'var stock2 = 2;' in c.asked()[-1]['input']['materials'][0]['text'] and c.asked()[-1]['input']['materials'][0]['name'] == 'Checkout.cs L2–4'
        # Ctrl+I asks about the selection from anywhere.
        page.get_by_title('Back to discussions').click()
        page.keyboard.press('Control+i')
        p.at.locator('.message', has_text='Settled?').first.wait_for()
        page.get_by_title('Close PR view').click()
    browser(c.desk, c.url, None, CAPTURES, scenario=scenario)


def frames(c):
    """The same conversation beside the code, over it, and on the whole desk."""
    quiet(c)
    def scenario(page, click, screen):
        enter(page)
        docked, window, desk = Panel(page), Panel(page, '.floating-talk'), Panel(page, '.talk-room')
        page.get_by_label('Ask PowerReviewer').click()
        docked.ask('Is it slow?', title='Speed')
        docked.hear('ask: Is it slow?')
        docked.box.fill('And if it')
        docked.at.get_by_title('Float it over the code').click()
        window.at.wait_for()
        assert window.box.input_value() == 'And if it' and not page.locator('.inspector .talk-tabs').count() and page.locator('.comments').is_visible()
        head, place = window.at.locator('.talk-head'), lambda: tuple(round(window.at.bounding_box()[k]) for k in ('x', 'y', 'width', 'height'))

        def pull(x, y, dx, dy):
            page.mouse.move(x, y)
            page.mouse.down()
            page.mouse.move(x + dx / 2, y + dy / 2)
            page.mouse.move(x + dx, y + dy)
            page.mouse.up()
            page.wait_for_timeout(120)
        x, y, w, h = place()
        pull(x + 180, y + 14, -120, 30)
        assert place() == (x - 120, y + 30, w, h), (place(), (x, y, w, h))
        x, y, w, h = place()
        pull(x + w - 1, y + h - 1, 60, -50)
        assert place() == (x, y, w + 60, h - 50), place()
        pull(x + 1, y + 200, 5000, 0)
        assert place()[0] + place()[2] == x + w + 60 and place()[2] == 336, 'It stays wide enough to read, and its other edge stays put'
        x, y, w, h = place()
        head.focus()
        page.keyboard.press('ArrowLeft')
        page.keyboard.press('Shift+ArrowDown')
        page.wait_for_timeout(100)
        assert place() == (x - 24, y, w, h + 24), place()
        screen('talk-floating')
        # A second one. The one that is used lies on top.
        page.locator('.comments [data-comment="thread:12"]').get_by_role('button', name='Ask about thread').click()
        docked.at.get_by_title('Float it over the code').click()
        windows = page.locator('.floating-talk')
        assert windows.count() == 2
        order_of = lambda: [int(w.evaluate('e=>getComputedStyle(e).zIndex')) for w in windows.all()]
        titles = lambda: [w.get_attribute('aria-label') for w in sorted(windows.all(), key=lambda w: int(w.evaluate('e=>getComputedStyle(e).zIndex')))]
        assert titles()[-1] != 'Speed' and len(set(order_of())) == 2
        other = page.locator('.floating-talk:not([aria-label="Speed"])').bounding_box()
        pull(other['x'] + 180, other['y'] + 14, -500, 260)
        page.locator('.floating-talk[aria-label="Speed"] .talk-head').click(position=dict(x=20, y=12))
        assert titles()[-1] == 'Speed'
        page.locator('.floating-talk:not([aria-label="Speed"])').get_by_title('Put it away. You find it in the list').click()
        # Leaving the review takes its windows along, and coming back brings them back.
        page.locator('.home-tab button').click()
        assert not windows.first.is_visible()
        page.locator('.tab', has_text='Check inventory').get_by_role('tab').click()
        window.at.wait_for()
        assert windows.count() == 1 and window.box.input_value() == 'And if it', (windows.count(), window.box.input_value())

        window.at.get_by_title('Give it the whole desk').click()
        desk.at.wait_for()
        assert desk.box.input_value() == 'And if it' and not windows.count() and not page.locator('.viewer').is_visible()
        assert desk.at.locator('.talk-index .talk[aria-current]').inner_text().startswith('Speed')
        # Whatever is opened meanwhile opens here as well.
        desk.at.locator('.talk-index').get_by_role('button', name='New conversation').click()
        desk.at.locator('.opening-line h3', has_text='A second pair of eyes.').wait_for()
        desk.at.get_by_role('button', name='Where is the riskiest line?').click()
        assert desk.box.input_value().startswith('Where is the riskiest part')
        desk.ask('Whales are no fish')
        desk.hear('ask: Whales are no fish')
        search = desk.at.get_by_placeholder('Search what was said')
        search.fill('whales')
        desk.at.locator('.talk-index .asked-for', has_text='Whales').wait_for()
        assert desk.at.locator('.talk-index .talk').count() == 1
        search.fill('giraffes')
        desk.at.get_by_text('Nobody said that. Yet.').wait_for()
        search.fill('')
        desk.at.locator('.talk-index .talk', has_text='Speed').click()
        assert desk.box.input_value() == 'And if it'
        screen('talk-desk')
        desk.at.get_by_title('Float it over the code').click()
        window.at.wait_for()
        assert not desk.at.count() and page.locator('.viewer').is_visible() and window.box.input_value() == 'And if it'
        window.at.get_by_title('Give it the whole desk').click()
        desk.at.get_by_title('Back to the code').click()
        assert page.locator('.viewer').is_visible() and not desk.at.count()
        page.get_by_label('Ask PowerReviewer').click()
        assert docked.box.input_value() == 'And if it' and docked.at.locator('.talk-tab.on', has_text='Speed').count()
        docked.box.fill('')

        # Somebody who prefers windows gets them right away.
        page.get_by_title('Settings', exact=True).click()
        page.locator('dialog').get_by_role('button', name='Conversations', exact=True).click()
        page.locator('.places label', has_text='Over the code').click()
        screen('talk-preferences')
        click('Save preferences')
        page.locator('dialog').wait_for(state='detached')
        page.get_by_title('Back to discussions').click()
        drag(page, 8, 9)
        page.locator('.selection-menu').get_by_role('button', name='Ask', exact=True).click()
        page.locator('.floating-talk .chat-focus', has_text='stock8').wait_for()
        page.locator('.floating-talk').get_by_title('Put it away. You find it in the list').click()
        c.desk.request('settings', settings=dict(c.desk.request('init')['settings'], conversations=dict(layout='docked', team=True)))
        page.get_by_title('Close PR view').click()
    browser(c.desk, c.url, None, CAPTURES, scenario=scenario)


def working(c):
    """Who does what, while it happens and afterwards."""
    quiet(c)
    def scenario(page, click, screen):
        enter(page)
        p = Panel(page)
        page.get_by_label('Ask PowerReviewer').click()
        p.at.locator('.talk-tabs > [title="New conversation"]').click()
        p.ask('Worth it?'
, read='Checkout.cs', consult=[['performance', order('What does it cost?', text='Two **ms**.', gate='live', read='Checkout.cs')], ['tests', order('Covered?', fail='No.')]], text='Yes.')
        open_ = p.at.locator('.lanes[data-open]')
        open_.locator('.lane[data-state=working]', has_text='Performance').wait_for()
        open_.locator('.beats li', has_text='Checkout.cs').wait_for()
        p.at.locator('.message.pending .doing', has_text='Asking Performance').wait_for()
        assert p.at.locator('.message.pending .beats li').count() == 1
        screen('talk-team')
        # A second question waits its turn, and can be taken back.
        p.ask('And then?')
        p.at.locator('.in-line', has_text='Next in line').get_by_role('button', name='Take it back').click()
        p.at.locator('.in-line').wait_for(state='detached')
        soon(page, lambda: p.box.input_value() == 'And then?', 'It can be changed and asked again')
        assert not p.at.locator('.message', has_text='And then?').count()
        p.box.fill('')
        c.gate('live')
        p.hear('Yes.')
        lanes = p.at.locator('.lanes .lane')
        assert lanes.count() == 2 and not open_.count() and lanes.nth(1).get_attribute('data-state') == 'failed'
        lanes.first.locator('summary').click()
        assert lanes.first.locator('.markdown strong').inner_text() == 'ms' and lanes.first.locator('.citation', has_text='Checkout.cs').is_visible()
        lanes.first.locator('.citation').click()
        page.locator('dialog .code-lines').first.wait_for()
        page.keyboard.press('Escape')
        page.locator('dialog[open]').wait_for(state='detached')
        page.get_by_title('Close PR view').click()
    browser(c.desk, c.url, None, CAPTURES, scenario=scenario)


def waiting(c):
    """An agent that needs the user says so everywhere, until somebody deals with it."""
    quiet(c)
    ask = dict(question='How many orders a day?', why='It decides whether a cache pays off.', options=['Hundreds', 'Millions'])

    def scenario(page, click, screen):
        enter(page)
        p = Panel(page)
        drag(page, 11, 12)
        page.locator('.selection-menu').get_by_role('button', name='Ask', exact=True).click()
        p.ask('Do we need a cache?', ask_user=ask, title='Caching')
        slip = p.at.locator('.asks-you')
        slip.get_by_text('How many orders a day?').wait_for(timeout=30000 * PATIENCE)
        assert p.box.get_attribute('placeholder') == 'Answer PowerReviewer, or go on with something else'
        page.get_by_title('Back to discussions').click()
        chip = page.locator('.asking[data-state=needs]')
        chip.get_by_text('An agent asks you', exact=True).wait_for()
        assert page.locator('.queue-counter.needs', has_text='An agent needs you').is_visible()
        assert page.locator('.tab.on .ai-asks').is_visible() and page.locator('.file .ai-asks').is_visible() and page.locator('.inspector-tabs .ask .ai-asks').is_visible()
        pin = page.locator('.modified .pin.chat[data-state=needs]')
        pin.wait_for()
        screen('talk-needs-review')
        # On Home: in the sentence, in a box of its own that folds, and in the rail.
        page.locator('.home-tab button').click()
        page.locator('.brief button', has_text='1 agent needs you').wait_for()
        box = page.get_by_role('region', name='Waiting for you')
        assert 'How many orders a day?' in box.inner_text() and page.locator('.sidebar button', has_text='Conversations').locator('.led').is_visible()
        screen('talk-needs-home')
        box.locator('.waiting-head').click()
        assert '1 question for you' in box.inner_text() and not box.locator('li').count()
        assert 'waiting' in c.desk.request('init')['inbox_view']['collapsed']
        box.locator('.waiting-head').click()
        box.locator('li', has_text='Caching').get_by_role('button').click()
        slip.wait_for()
        # Later is a word it understands.
        slip.get_by_role('button', name='Later').click()
        slip.get_by_text('PowerReviewer still wants to know').wait_for()
        chip.wait_for(state='detached')
        page.locator('.queue-counter.needs').wait_for(state='detached')
        slip.get_by_role('button', name='Show').click()
        chip.wait_for()
        # A suggestion is one key away.
        p.box.press('Alt+2')
        p.hear('ask: Millions')
        assert p.at.locator('.message.me').last.inner_text().endswith('Millions') and not slip.count() and p.at.locator('.was-asked', has_text='How many orders a day?').is_visible()
        chip.wait_for(state='detached')
        assert c.asked()[-1]['input']['conversation'][-1]['text'].endswith('Asked the user: How many orders a day?')
        # From the mark beside the line, and with words of one's own.
        p.ask('Once more', ask_user=dict(question='Which region?'))
        slip.get_by_text('Which region?').wait_for(timeout=30000 * PATIENCE)
        page.get_by_title('Back to discussions').click()
        page.locator('.modified .pin.chat[data-state=needs]').click()
        slip.get_by_title('Never mind. The agent goes on without it').click()
        slip.wait_for(state='detached')
        p.at.locator('.was-asked', has_text='you let it go').wait_for()
        page.get_by_title('Close PR view').click()
        page.locator('.brief').wait_for()
        assert not page.locator('.waiting-for-you[data-needs]').count()
    browser(c.desk, c.url, None, CAPTURES, scenario=scenario)


def composing(c):
    """A comment, a reply and a new wording come out of a conversation, open where they belong and lead back to it."""
    quiet(c)

    def scenario(page, click, screen):
        enter(page)
        p = Panel(page)
        box = page.locator('.composer')
        words = lambda: box.locator('textarea').input_value()

        def draft(where=None, *choices, wish=None, turn=None):
            """Open the panel at an answer, choose, and have it written."""
            turn = turn or p.at.locator('.turn.agent').last
            turn.hover()
            turn.get_by_role('button', name='Draft comment').click()
            panel = page.get_by_role('dialog', name='Draft a comment')
            if where:
                panel.locator('.draft-where label', has_text=where).click()
            for choice in choices:
                panel.get_by_role('radio', name=choice, exact=True).click()
            if wish:
                panel.get_by_label('Anything else').fill(wish)
            return panel

        def write_it(panel):
            panel.get_by_role('button', name='Write it').click()
            panel.wait_for(state='detached')
        drag(page, 16, 18)
        page.locator('.selection-menu').get_by_role('button', name='Ask', exact=True).click()
        p.ask('Is it released?', text='No. `stock17` stays for 15 minutes, as in Checkout.cs:30. Checkout.cs 7 times more.', title='Holds')
        p.hear('stays for 15 minutes')
        panel = draft()
        # The passage first, then what the answer names. A number that counts something is no line.
        assert [t.split('\n')[0] for t in panel.locator('.draft-where label').all_inner_texts()] == ['Checkout.cs L16–18', 'Checkout.cs L30', 'The whole pull request', 'All of Checkout.cs'], panel.inner_text()
        assert not panel.get_by_role('radio', name='Answer', exact=True).count(), 'Only a reply can answer'
        page.keyboard.press('Escape')
        # Written while its author types something else. It waits, and nobody's words end up in another box.
        c.pen(text='Who releases `stock17`?', notes=['Nobody ran it.'], gate='pen1')
        panel = draft(None, 'Question', 'Short', wish='Not longer than a tweet')
        panel.get_by_label('Say what shows it').uncheck()
        panel.get_by_label('Anything else').press('Enter')
        strip = p.at.locator('.pen-strip')
        strip.get_by_text('Writing your comment').wait_for()
        p.box.fill('My next thought')
        c.gate('pen1')
        strip.get_by_text('Your comment is ready').wait_for()
        page.locator('.toast', has_text='Your comment is ready · Holds').wait_for()
        assert not box.count() and p.box.input_value() == 'My next thought'
        given = c.written()[-1]
        assert given['input']['place']['lines'] == '16–18' and given['input']['place']['code'].splitlines()[1] == 'var stock17 = 17; // on hand' and given['input']['place']['code_after'].startswith('var stock19'), given['input']['place']
        assert given['input']['instruction'] == 'Not longer than a tweet' and 'Ask. One question' in given['instructions'] and 'at most 30 words' in given['instructions'] and 'Leave out how it was found' in given['instructions']
        strip.get_by_role('button', name='Show it').click()
        box.wait_for()
        assert words() == 'Who releases `stock17`?' and box.locator('.second-look').inner_text() == 'Nobody ran it.' and box.locator('.mini-header').inner_text().startswith('L16–18')
        assert not strip.count() and not page.locator('.toast', has_text='is ready').count() and p.box.input_value() == 'My next thought'
        view, card = page.locator('.editor-host').bounding_box(), box.bounding_box()
        assert view['y'] <= card['y'] and card['y'] + card['height'] <= view['y'] + view['height'], ('All of it is on screen', view, card)
        screen('draft-comment')
        box.get_by_role('button', name='Save draft').click()
        box.wait_for(state='detached')
        # Whoever is still talking stays there. The comment and the conversation lead to each other.
        out = p.at.locator('.came-out', has_text='Your comment on L16–18 · Draft')
        out.click()
        saved = page.locator('.inline-thread .comment', has_text='Who releases')
        saved.locator('.came-from', has_text='From “Holds”').click()
        out.wait_for()
        p.box.fill('')

        # How it sounds is remembered. A part of the answer can be the point, and older text in the file is kept.
        page.locator('.modified .view-line', has_text='stock12').click(position=dict(x=40, y=8))
        page.keyboard.press('Control+Enter')
        box.locator('textarea').fill('Half a comment')
        c.pen(text='Only the timeout?')
        word = p.at.locator('.message:not(.me) code', has_text='stock17').last
        word.dblclick()
        panel = draft('Checkout.cs L30')
        assert panel.get_by_role('radio', name='What fits').get_attribute('aria-checked') == 'true', 'What it becomes depends on what was said'
        assert panel.locator('.draft-point').inner_text().strip() == 'stock17' and panel.get_by_role('radio', name='Short', exact=True).get_attribute('aria-checked') == 'true' and not panel.get_by_label('Say what shows it').is_checked()
        panel.get_by_role('radio', name='My voice', exact=True).click()
        write_it(panel)
        strip.get_by_role('button', name='Show it').click()
        soon(page, lambda: box.count() and words().startswith('Only the timeout?'), 'the comment on line 30')
        assert words() == 'Only the timeout?\n\nHalf a comment' and box.locator('.mini-header').inner_text().startswith('L30') and c.written()[-1]['input']['point'] == 'stock17'
        # Moved to other lines, it still knows where it came from, and so does Undo.
        page.locator('.home-tab button').click()
        page.locator('.tab', has_text='Check inventory').get_by_role('tab').click()
        soon(page, lambda: words().startswith('Only the timeout?'), 'it is still there')
        box.get_by_role('button', name='Cancel').click()
        box.wait_for(state='detached')
        page.locator('.toast', has_text='Your text was discarded').get_by_role('button', name='Undo').click()
        soon(page, lambda: box.count() and words().startswith('Only the timeout?'), 'Undo')
        assert box.locator('.came-from').count() == 1
        box.get_by_role('button', name='Cancel').click()
        box.wait_for(state='detached')

        # About everything: in the panel, without a file.
        c.pen(text='Can we split this?')
        write_it(draft('The whole pull request'))
        box.wait_for()
        assert page.get_by_label('General comment').is_checked() and words() == 'Can we split this?' and c.written()[-1]['input']['place'] is None
        box.get_by_role('button', name='Save draft').click()
        general = page.locator('.comments .comment', has_text='Can we split this?')
        general.get_by_text('The whole pull request').wait_for()

        # It fails, is tried again, and is stopped.
        general.locator('.came-from').click()
        c.pen(fail='The model is away.')
        write_it(draft('The whole pull request'))
        strip.get_by_text('The model is away.').wait_for()
        c.pen(text='Second try', gate='never')
        strip.get_by_role('button', name='Try again').click()
        strip.get_by_text('Writing your comment').wait_for()
        strip.get_by_role('button', name='Stop').click()
        strip.wait_for(state='detached')
        assert not page.locator('.toast', has_text='No comment').count()

        # In another file, and while another page is in front.
        c.pen(text='Is that so?', gate='pen2')
        p.ask('And the notes?', text='Look at Notes.md:300.')
        p.hear('Look at Notes.md')
        write_it(draft('Notes.md L300'))
        c.gate('pen2')
        box.wait_for()
        assert 'Notes.md L300 doesn’t exist' in box.locator('.second-look').inner_text() and page.locator('.file.chosen').inner_text().startswith('Notes.md')
        box.get_by_role('button', name='Cancel').click()
        page.get_by_label('Ask PowerReviewer').click()
        c.pen(text='Is that so?', gate='pen3')
        p.ask('And above?', text='Look at Notes.md:3.')
        p.hear('Look at Notes.md:3')
        write_it(draft('Notes.md L3'))
        page.locator('.home-tab button').click()
        c.gate('pen3')
        page.locator('.toast', has_text='Your comment is ready').get_by_role('button', name='Show it').click()
        box.wait_for()
        assert words() == 'Is that so?' and page.locator('.file.chosen').inner_text().startswith('Notes.md') and box.locator('.mini-header').inner_text().startswith('L3')
        box.get_by_role('button', name='Cancel').click()

        # A reply opens in its discussion, and knows whom it answers.
        page.get_by_title('Back to discussions').click()
        everything(page)
        page.locator('.comments [data-comment="thread:12"]').get_by_role('button', name='Ask about thread').click()
        p.ask('Who is right?', text='You are.')
        p.hear('You are.')
        c.pen(text='An empty order stops earlier.')
        panel = draft(None, 'Answer')
        assert panel.locator('.draft-where label.on').inner_text().startswith('Reply to Alex')
        write_it(panel)
        reply = page.locator('.comments [data-comment="thread:12"] .composer')
        reply.wait_for()
        assert reply.locator('.mini-header').inner_text().startswith('Reply · #12') and reply.locator('textarea').input_value() == 'An empty order stops earlier.'
        assert [r['author'] for r in c.written()[-1]['input']['discussion']] == ['You', 'Alex Chen'] and 'Answer what was asked' in c.written()[-1]['instructions']
        reply.get_by_role('button', name='Cancel').click()

        # One's own draft gets a new wording in its own card, and shows what it said before.
        mine = page.locator('.inline-thread .comment', has_text='Who releases')
        mine.get_by_role('button', name='Ask', exact=False).last.click()
        p.ask('Too short?', text='Say when.')
        p.hear('Say when.')
        c.pen(text='Who releases `stock17`, and when?')
        write_it(draft('Rewrite your draft'))
        edit = page.locator('.inline-thread .comment .composer')
        edit.wait_for()
        assert 'one ```suggestion block' in c.written()[-1]['instructions'], 'A draft can keep its suggestion'
        assert edit.locator('.mini-header').inner_text().startswith('Edit draft') and edit.locator('textarea').input_value() == 'Who releases `stock17`, and when?' and c.written()[-1]['input']['current'] == 'Who releases `stock17`?'
        edit.get_by_role('button', name='Save edit').click()
        page.locator('.inline-thread .comment', has_text='and when?').locator('.came-from').wait_for()
        c.pen()
        page.get_by_title('Close PR view').click()
    browser(c.desk, c.url, None, CAPTURES, scenario=scenario)


def concluding(c):
    """How a conversation ended: summed up, changed and saved, shown where it ended and in every list."""
    quiet(c)

    def scenario(page, click, screen):
        page.get_by_role('button', name='Conversations', exact=True).click()
        p = Panel(page, '.of-page')
        p.at.locator('.opening-line').wait_for()
        assert p.at.get_by_title('More for this conversation').is_disabled()
        p.ask('Queue or cache?', text='A cache.', title='Queue or cache')
        p.hear('A cache.')
        assert not p.at.get_by_role('button', name='Draft comment').count(), 'There is nothing to comment on'

        def wrap(item='Write down what came of it'):
            p.at.get_by_title('More for this conversation').click()
            page.get_by_role('menuitem', name=item).click()
            return page.locator('dialog', has_text='What came of it?')
        dialog = wrap()
        c.pen(text='A cache, because orders are read often.', gate='sum')
        dialog.get_by_role('button', name='Sum it up for me').click()
        dialog.get_by_text('Reading it all again').wait_for()
        c.gate('sum')
        text = dialog.get_by_label('What came of it')
        soon(page, lambda: text.input_value() == 'A cache, because orders are read often.', 'a conclusion')
        text.press('End')
        text.press_sequentially(' Sam agrees.')
        screen('talk-conclude')
        dialog.get_by_role('button', name='Save', exact=True).click()
        end = p.at.get_by_role('region', name='What came of it')
        end.get_by_text('A cache, because orders are read often. Sam agrees.').wait_for()
        settled = p.at.locator('.talk-index h4 button', has_text='Settled')
        settled.click()
        row = p.at.locator('.talk-index .talk', has_text='Queue or cache')
        assert row.locator('.concluded').inner_text().strip() == 'A cache, because orders are read often. Sam agrees.'
        # Going on opens it again. What it came to stays where it was, above what follows.
        p.ask('And on Sundays?')
        p.hear('And on Sundays?')
        order_of = p.at.locator('.conversation').inner_text()
        assert order_of.index('A cache.') < order_of.index('Sam agrees.') < order_of.index('And on Sundays?')
        end.get_by_title('Change it').click()
        dialog.get_by_label('What came of it').fill('')
        dialog.get_by_role('button', name='Remove it').click()
        end.wait_for(state='detached')
        # Closing the dialog also stops whoever is reading.
        c.pen(gate='never')
        before = len(c.written())
        wrap().get_by_role('button', name='Sum it up for me').click()
        soon(page, lambda: len(c.written()) > before, 'somebody reads it')
        page.keyboard.press('Escape')
        dialog.wait_for(state='detached')
        c.pen()
        wrap().get_by_role('button', name='Sum it up for me').click()
        soon(page, lambda: dialog.get_by_label('What came of it').input_value().startswith('About:'), 'the next one is not blocked')
        page.keyboard.press('Escape')
    browser(c.desk, c.url, None, CAPTURES, scenario=scenario)


FLOW = '```mermaid\nflowchart LR\n  A[Order] -->|now| B[(Stock)]\n  A --> C{Paid?}\n```'


def desk(c):
    """The page for conversations that belong to no review, with pictures, charts, diagrams and a memory."""
    quiet(c)
    def scenario(page, click, screen):
        def there():
            page.get_by_role('button', name='Conversations', exact=True).click()
            page.locator('.of-page').wait_for()
        there()
        p = Panel(page, '.of-page')
        p.at.locator('.opening-line h3', has_text='Nothing is decided yet.').wait_for()
        assert p.sights() == [('Attach', True)] and p.whom()[1].startswith('Generalist')
        # A starter leaves the part that only the user knows selected.
        p.at.get_by_role('button', name='Weigh two designs').click()
        page.wait_for_timeout(200)
        page.keyboard.type('a queue and a cache.')
        assert 'two designs: a queue and a cache. Which one' in p.box.input_value(), p.box.input_value()
        p.box.fill('')
        # Everything can be put on the table: from a file, the clipboard, or dropped.
        with page.expect_file_chooser() as chooser:
            p.at.get_by_label('Attach').click()
        chooser.value.set_files([dict(name='plan.md', mimeType='text/markdown', buffer=b'# Plan\n\nShip on Friday.\n'), dict(name='big.png', mimeType='image/png', buffer=picture(3000, 200))])
        p.at.locator('.sight.file', has_text='big.png').wait_for()
        p.at.locator('.ask-box').evaluate("""box=>{const t=new DataTransfer();t.items.add(new File(['a,b\\n1,2\\n'],'orders.csv',{type:'text/csv'}));
            for(const k of ['dragover','drop'])box.dispatchEvent(new DragEvent(k,{dataTransfer:t,bubbles:true,cancelable:true}))}""")
        p.at.locator('.sight.file', has_text='orders.csv').wait_for()
        p.at.locator('.sight.file', has_text='orders.csv').get_by_title('Remove orders.csv').click()
        figures = [dict(kind='line', title='Load', columns=['Orders', 'ms'], rows=[['1', '2'], ['1000', '40'], ['100000', '900']], basis='estimated', note='Linear'),
                   dict(kind='bar', title='Made up', columns=['Shop', 'min'], rows=[['A', '10'], ['B', '20']], basis='measured', evidence='nowhere'),
                   dict(kind='table', title='Plain', columns=['Name', 'n'], rows=[['x', '1']], basis='illustrative')]
        p.ask('When do we ship?', title='The plan', text='On **Friday**.\n\n' + FLOW, exhibits=figures, memory=['We ship on Friday.', 'Alex decides.'], citations=[dict(evidence='attached:plan.md', label='The plan')])
        p.hear('On Friday.')
        given = c.asked()[-1]
        assert [i['name'] for i in given['images']] == ['big.png'] and [m['name'] for m in given['input']['materials']] == ['plan.md'], given['input']['materials']
        size = p.at.locator('.message.me .attached img').evaluate('async i=>{await i.decode();return [i.naturalWidth,i.naturalHeight]}')
        assert size == [2200, 147], size
        p.at.locator('.message .drawing svg.diagram').wait_for()
        assert [f.inner_text() for f in p.at.locator('.figure .basis').all()] == ['Estimated', 'Source missing', 'Example']
        plot = p.at.locator('.plot svg').first
        assert plot.evaluate('e=>Math.abs(e.getBoundingClientRect().width-e.viewBox.baseVal.width)<2'), 'Words in a chart keep their size'
        p.at.locator('.figure', has_text='Load').get_by_role('button', name='Show numbers').click()
        assert p.at.locator('.figure', has_text='Load').locator('td').count() == 6
        screen('talk-page')
        p.at.locator('.message').get_by_role('button', name='The plan').click()
        page.locator('dialog', has_text='Ship on Friday.').wait_for()
        page.keyboard.press('Escape')
        page.locator('dialog[open]').wait_for(state='detached')
        # What everybody agreed on can be corrected.
        memory = p.at.locator('.material .memory')
        memory.locator('li', has_text='Alex decides.').hover()
        memory.locator('li', has_text='Alex decides.').get_by_title("That's not so").click()
        memory.get_by_label('Something the agents should know').fill('Sam decides.')
        memory.get_by_label('Something the agents should know').press('Enter')
        memory.locator('li', has_text='Sam decides.').wait_for()
        soon(page, lambda: [t for t in c.desk.request('questions', urls=[DESK]) if t['name'] == 'The plan'], 'the plan')
        topic = next(t['topic'] for t in c.desk.request('questions', urls=[DESK]) if t['name'] == 'The plan')
        assert c.talk(topic, DESK)['memory'] == ['We ship on Friday.', 'Sam decides.']
        # Half a thought survives another page, and a restart.
        p.box.fill('Not yet finished')
        page.locator('.sidebar button', has_text='AI reviews').click()
        there()
        assert p.box.input_value() == 'Not yet finished' and p.at.locator('.talk-name', has_text='The plan').is_visible()
        soon(page, lambda: c.talk(topic, DESK)['unsent'] == 'Not yet finished', 'unsent text on disk')
        # A conversation of a review goes on in that review.
        search = p.at.get_by_placeholder('Search what was said')
        search.fill('cache')
        p.at.locator('.talk-index .talk', has_text='Checkout.cs L11–12').click()
        page.locator('.cockpit .inspector .message', has_text='Do we need a cache?').first.wait_for()
        page.get_by_title('Close PR view').click()

    def after(page, click, screen):
        page.get_by_role('button', name='Conversations', exact=True).click()
        page.locator('.talk-index .talk', has=page.locator('b', has_text=re.compile('^The plan$'))).click()
        page.locator('.message:not(.me)', has_text='On Friday.').wait_for()
        soon(page, lambda: page.locator('.prompt textarea').input_value() == 'Not yet finished', 'It is typed in again after a restart')
    browser(c.desk, c.url, None, CAPTURES, scenario=scenario)
    c.restart()
    browser(c.desk, c.url, None, CAPTURES, scenario=after)


def moving_on(c):
    """The code changes while a conversation rests. It says so, finds its passage again, and goes on."""
    quiet(c)
    c.desk.request('document', path=str(c.root / 'Notes.md'))
    def scenario(page, click, screen):
        click('Local files')
        page.locator('.pr-row', has_text='staged').locator('.subject').first.click()
        page.locator('.modified .view-line').first.wait_for()
        page.wait_for_timeout(400)
        p = Panel(page)
        drag(page, 20, 21)
        page.locator('.selection-menu').get_by_role('button', name='Ask', exact=True).click()
        p.ask('Is this right?')
        p.hear('ask: Is this right?')
        source = c.root / 'Checkout.cs'
        source.write_text('// A new first line\n// and another\n' + source.read_text())
        subprocess.run(['git', 'add', 'Checkout.cs'], cwd=c.root, env=c.env, check=True)
        page.keyboard.press('F5')
        note = p.at.locator('.moved-on.warning', has_text='The code moved on since you opened this.')
        note.wait_for()
        p.box.fill('And now?')
        assert p.at.get_by_title('Send').is_disabled()
        page.locator('.modified .view-line', has_text='A new first line').wait_for()
        pin = page.locator('.modified .pin.chat')
        soon(page, lambda: 'L22–23' in (pin.first.get_attribute('title') or ''), 'its mark moves along')
        note.get_by_role('button', name='Go on with v2').click()
        p.at.locator('.sight', has_text='L22–23').wait_for()
        assert p.at.locator('.chat-focus .code-lines i').first.get_attribute('data-line') == '22' and not note.count()
        p.box.press('Enter')
        p.hear('ask: And now?')
        assert c.asked()[-1]['input']['selection']['start'] == 22

        def change(text):
            source.write_text(text)
            subprocess.run(['git', 'add', 'Checkout.cs'], cwd=c.root, env=c.env, check=True)
            page.keyboard.press('F5')
            note.wait_for()

        def draft():
            turn = p.at.locator('.turn.agent').last
            turn.hover()
            turn.get_by_role('button', name='Draft comment').click()
            return page.get_by_role('dialog', name='Draft a comment')
        # A comment is about the code as it is now. The lines are found again, and the agents can look first.
        change('// A third\n' + source.read_text())
        panel = draft()
        panel.get_by_text('You talked about v2. The lines are the same in v3.').wait_for()
        assert panel.locator('.draft-where label.on').inner_text().startswith('Checkout.cs L23–24')
        c.pen(text='Still true?')
        panel.get_by_role('button', name='Write it').click()
        box = page.locator('.composer')
        box.wait_for()
        assert box.locator('.mini-header').inner_text().startswith('L23–24') and 'The code went on' in c.written()[-1]['instructions'] and c.written()[-1]['input']['place']['code'].startswith('var stock20')
        box.get_by_role('button', name='Cancel').click()
        change(source.read_text().replace('var stock20 = 20;', 'var stock20 = 0;'))
        panel = draft()
        panel.get_by_text('These lines changed since v2. It becomes a comment on the file.').wait_for()
        screen('draft-moved')
        panel.get_by_role('button', name='Write it').click()
        box.wait_for()
        assert 'different now' in box.locator('.second-look').inner_text() and box.locator('.mini-header').inner_text().startswith('New draft')
        box.get_by_role('button', name='Cancel').click()
        page.get_by_label('Ask PowerReviewer').click()
        draft().get_by_role('button', name='Check it against v4 first').click()
        p.hear('ask: The code changed since we talked about it.')
        assert c.asked()[-1]['input']['brief'] and not note.count() and 'v4' in p.at.locator('.message.me').last.inner_text()
        # The code moves on while the text is being written. It opens at the same lines, wherever they are by then.
        page.get_by_title('Back to discussions').click()
        # It opened where the reader was. The first lines are further up.
        def up():
            box = page.locator('.source-pane').bounding_box()
            page.mouse.move(box['x'] + box['width'] * .75, box['y'] + 200)
            page.mouse.wheel(0, -3000)
            return page.locator('.modified .view-line', has_text='A third').count()
        page.locator('.modified .view-line', has_text='var stock20 = 0;').wait_for()
        soon(page, up, 'the top of the file')
        drag(page, 8, 9)
        page.locator('.selection-menu').get_by_role('button', name='Ask', exact=True).click()
        p.ask('These two?')
        p.hear('ask: These two?')
        c.pen(text='Which one?', gate='moving')
        draft().get_by_role('button', name='Write it').click()
        soon(page, lambda: c.written()[-1]['input']['place']['lines'] == '8–9', 'the text is being written')
        change('// A fourth\n' + source.read_text())
        c.gate('moving')
        box.wait_for()
        assert box.locator('.mini-header').inner_text().startswith('L9–10') and not box.locator('.second-look').count(), box.inner_text()
        assert box.locator('textarea').input_value() == 'Which one?'
        box.get_by_role('button', name='Cancel').click()
        page.get_by_title('Close PR view').click()

        # In a document of one's own it is a note, and nobody has to understand it but its author.
        page.locator('.subject', has_text='Notes').first.click()
        page.locator('.preview-pane li', has_text='First reason').evaluate('''el=>{const r=document.createRange();r.selectNodeContents(el);const s=window.getSelection();
            s.removeAllRanges();s.addRange(r);el.dispatchEvent(new MouseEvent('mouseup',{bubbles:true}))}''')
        page.get_by_role('button', name='Ask', exact=True).first.click()
        p.ask('Why first?', text='It is read most.')
        p.hear('It is read most.')
        turn = p.at.locator('.turn.agent').last
        turn.hover()
        turn.get_by_role('button', name='Write a note').click()
        panel = page.get_by_role('dialog', name='Write a note')
        assert [t.split('\n')[0] for t in panel.locator('.draft-where label').all_inner_texts()] == ['Notes.md L5', 'The whole document'], panel.inner_text()
        c.pen(text='Read most, so first.')
        panel.get_by_role('button', name='Write it').click()
        box.wait_for()
        assert 'note to themselves' in c.written()[-1]['instructions'] and c.written()[-1]['input']['samples'] is None and not box.get_by_label('Approve right away').count()
        box.get_by_role('button', name='Save note').click()
        p.at.locator('.came-out', has_text='Your note on L5').wait_for()
        c.pen()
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
        env = dict(os.environ, XDG_CONFIG_HOME=tmp, XDG_DATA_HOME=tmp, POWERREVIEW_WORKSPACE='default', TALK_WORK=str(work),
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
        notes = root / 'Notes.md'
        notes.write_text('# Stock\n\nIt is read once per order.\n\n- First reason\n- Second reason\n')
        git('add', source.name, notes.name)
        d = Desk(env)
        url = seed_azure(d.request('open', url=d.request('local', path=tmp, mode='staged'))['session'], cfg / 'sessions')
        d.close()
        only = [name for name in sys.argv[1:] if not name.startswith('-')]
        case = Case(root, env, work, url, cfg)
        try:
            server = (speakers, team, questions, memory, order_of_things, attachments, defaults, drafting)
            for part in (*server, talking, frames, working, waiting, composing, concluding, desk, moving_on):
                if only and part.__name__ not in only or part not in server and '--browser' not in sys.argv:
                    continue
                part(case)
                print('  passed:', part.__name__, flush=True)
            assert case.desk.request('traffic')['requests'] == 0
        finally:
            case.desk.close()
    print('Conversations passed: modes and speakers, teams, questions to the user, memory, branches and search, attachments, defaults, comments and conclusions, and all of it on screen.')


if __name__ == '__main__':
    agent() if '--agent' in sys.argv else main()
