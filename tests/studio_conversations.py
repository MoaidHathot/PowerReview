"""Conversations with agents: modes, who answers, teams, questions back to the user, memory, branches and attachments.

The agents are scripted. What each of them was given is written down, so the test can check who knew what.
Name parts on the command line to run only those, e.g. `studio_conversations.py --browser team`.
"""
import base64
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

DESK = 'studio:desk'
PLACE = 'source:Checkout.cs:0:1:right:2:1:4:30'


def script(text):
    """What a scripted agent has to do is written behind an arrow, so the words in front of it read like a real question."""
    words, _, orders = text.partition(' => ')
    return words, json.loads(orders) if orders else {}


def agent():
    job = json.loads(input())
    data, work = job['input'], Path(os.environ['TALK_WORK'])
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
        return b'\0' + b''.join(bytes((40 + x // 4, 90 + y // 3, 150 if (x // 40 + y // 40) % 2 else 90)) for x in range(width))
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
    row = c.until(lambda: (r := c.row('thread:13')) and r['team'] and r, 'a specialist at work')
    assert row['team'] == ['Performance'] and row['step'] == 'Asking Performance', row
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
        git('add', source.name)
        d = Desk(env)
        url = seed_azure(d.request('open', url=d.request('local', path=tmp, mode='staged'))['session'], cfg / 'sessions')
        d.close()
        only = [name for name in sys.argv[1:] if not name.startswith('-')]
        case = Case(root, env, work, url, cfg)
        try:
            for part in (speakers, team, questions, memory, order_of_things, attachments, defaults):
                if only and part.__name__ not in only:
                    continue
                part(case)
                print('  passed:', part.__name__, flush=True)
            assert case.desk.request('traffic')['requests'] == 0
        finally:
            case.desk.close()
    print('Conversations passed: modes and speakers, teams, questions to the user, memory, branches and search, attachments and defaults.')


if __name__ == '__main__':
    agent() if '--agent' in sys.argv else main()
