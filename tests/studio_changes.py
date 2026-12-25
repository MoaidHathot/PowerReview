"""Host contract for change history, saved inbox layout, workspaces and offline photos. No browser or Azure access."""
import json
import os
from pathlib import Path
import subprocess
import tempfile

from studio_contract import Desk, seed_azure


def main():
    temp = Path(os.environ.get('LOCALAPPDATA', '')) / 'Temp/opencode'
    with tempfile.TemporaryDirectory(dir=temp if temp.exists() else None) as tmp:
        root = Path(tmp)
        cfg = root / 'PowerReview'
        cfg.mkdir()
        env = dict(os.environ, XDG_CONFIG_HOME=tmp, XDG_DATA_HOME=tmp, POWERREVIEW_WORKSPACE='default',
                   POWERREVIEW_STUDIO_CONFIG=str(cfg / 'studio.json'), STUDIO_TEST_OFFLINE='')
        (cfg / 'studio.json').write_text(json.dumps(dict(refresh_minutes=0, connections=[], inbox_view=dict(group='author', sort='title', descending=False))))
        (cfg / 'powerreview.json').write_text(json.dumps(dict(auth=dict(azdo=dict(method='pat', pat_env_var='STUDIO_TEST_OFFLINE')))))

        def git(*args):
            subprocess.run(['git', *args], cwd=root, env=env, check=True, capture_output=True)
        git('init', '-b', 'main')
        git('config', 'user.name', 'Studio')
        git('config', 'user.email', 'test@example.org')
        source = root / 'Checkout.cs'
        source.write_text('class Stock {}\n')
        git('add', source.name)
        git('commit', '-m', 'initial')
        source.write_text('class Stock { int count; }\n')
        git('add', source.name)
        path = cfg / 'sessions/azdo_example_team_commerce_4242.json'
        d = Desk(env)
        try:
            local = d.request('local', path=tmp, mode='staged')
            url = seed_azure(d.request('open', url=local)['session'], cfg / 'sessions')
            assert d.request('session', url=local)['changes'] is None, 'Local reviews have no Azure history'
            first = d.request('session', url=url)
            assert first['changes']['unseen'] == 0 and not first['changes']['items'], 'The first look is a baseline, not news'
            assert first['changes']['seen_at'] is None

            def edit(change, bump=True):
                s = json.loads(path.read_text('utf-8'))
                change(s)
                s['revision'] += bump
                path.write_text(json.dumps(s), encoding='utf-8')
                return d.request('session', url=url)['changes']

            def kinds(changes):
                return [c['kind'] for c in changes['items'] if c['seq'] > changes['seen'] and not c['mine']]

            def comment(cid, author, body, likes=()):
                return dict(id=cid, author=dict(id=author, name=author.title()), body=body, likes=[dict(id=p, name=p.title()) for p in likes],
                            created_at='2026-12-24T10:00:00Z', updated_at='2026-12-24T10:00:00Z')

            def news(s):
                threads = {t['id']: t for t in s['threads']['items']}
                threads[12]['comments'][0]['likes'] = [dict(id='alex', name='Alex Chen')]
                threads[12]['comments'] += [comment(3, 'alex', 'Fixed in the next push.'), comment(4, 'me', 'Thanks!')]
                threads[12]['status'] = 'Fixed'
                s['threads']['items'].append(dict(id=20, status='Active', file_path='Checkout.cs', line_start=1, comments=[comment(1, 'sam', 'Naming?')]))
                s['iteration'].update(id=9, source_commit='f' * 40)
                s['pull_request'].update(is_draft=True, merge_status='Conflicts')
                s['pull_request']['reviewers'][1]['vote'] = 10
                s['pull_request']['reviewers'].append(dict(id='sam', name='Sam', is_required=True))
            changes = edit(news)
            assert kinds(changes) == ['pushed', 'drafted', 'conflicts', 'voted', 'reviewer_added', 'liked', 'reply', 'status', 'thread'], kinds(changes)
            assert changes['unseen'] == 9 and len(changes['items']) == 10, 'My own reply is recorded without counting as news'
            row = {c['kind']: c for c in changes['items'] if not c['mine']}
            assert row['liked']['to_me'] and row['liked']['actor'] == 'Alex Chen' and row['liked']['comment'] == 1
            assert row['status']['from'] == 'Active' and row['status']['to'] == 'Fixed' and row['status']['to_me'] and row['status']['actor'] is None
            assert row['voted']['from'] == '-5' and row['voted']['to'] == '10'
            assert row['pushed']['to'] == '9' and row['reviewer_added']['to'] == 'required'
            assert row['reply']['to_me'] and not row['thread']['to_me'], 'A thread between other people is news, but not addressed to me'
            stored = next((cfg / 'studio').glob('changes-*.json')).read_text('utf-8')
            assert 'Fixed in the next push' not in stored and 'Naming?' not in stored, 'Comment text stays in the session'

            # Drafting locally changes the revision, never the history.
            assert edit(lambda s: s['draft_operations'].update(x=dict(operation_type='Comment', body='note', status='Draft')))['unseen'] == 9
            feed = d.request('inbox')
            assert feed['changes'][url]['unseen'] == 9 and all(not c['mine'] for c in feed['changes'][url]['items'])
            assert next(s for s in feed['sessions'] if s['pr_url'] == url)['is_draft'] is True
        finally:
            d.close()

        # History and what was already read survive a restart.
        d = Desk(env)
        try:
            seq = d.request('session', url=url)['changes']['seq']
            partly = d.request('changes_seen', url=url, through=seq - 2)
            assert partly['unseen'] == 2 and partly['seen_at']
            assert d.request('changes_seen', url=url, through=10_000)['unseen'] == 0
            assert d.request('changes_seen', url=url, through=1)['unseen'] == 0, 'An older window cannot make read changes unread'

            # A status I submitted through any PowerReview client is not news to me.
            def submitted(s):
                s['threads']['items'][0]['status'] = 'Active'
                s['draft_operations']['x'] = dict(operation_type='ThreadStatusChange', thread_id=12, to_thread_status='Active', status='Submitted')
            assert edit(submitted)['unseen'] == 0

            # Discussions that could not be read are unknown, not deleted.
            def offline(s):
                s['threads'].update(items=[], snapshot_initialized=False, synced_at=None)
                s['pull_request']['reviewers'][1]['vote'] = None
            assert kinds(edit(offline)) == ['vote_reset']

            assert d.request('init')['inbox_view'] == dict(group='author', sort='title', descending=False, collapsed=None)
            d.request('inbox_view', view=dict(group='repository', sort='updated', descending=True, collapsed=['Commerce']))
            for bad in (dict(group='colour', sort='updated'), dict(group='none', sort='luck')):
                try:
                    d.request('inbox_view', view=bad)
                    raise AssertionError('Invalid layout accepted')
                except ValueError as e:
                    assert 'Group by' in str(e)
            assert d.request('init')['inbox_view']['collapsed'] == ['Commerce']
            settings = d.request('init')['settings']
            for theme in ('graphite', 'wine', 'light', 'dark'):
                assert d.request('settings', settings=dict(settings, theme=theme))['settings']['theme'] == theme
            here, = d.request('workspaces')
            assert here['name'] == 'default' and here['current'] and here['reviews'] == 4 and here['runs'] == 0
            assert d.request('faces', organization='example', ids=['3f2504e0-4f89-11d3-9a0c-0305e82c3301', 'not-a-guid']) == {}, 'Offline is unknown, not photo-less'
            assert not list((cfg / 'studio/faces').iterdir())
            for method, args in (('pr_state', dict(url=url, action='publish')), ('pr_state', dict(url=local, action='publish')), ('changes_seen', dict(url=local, through=1))):
                try:
                    d.request(method, **args)
                    raise AssertionError(method)
                except ValueError:
                    pass
            assert d.request('traffic')['requests'] == 0
            revision = d.request('session', url=url)['session']['revision']
            d.request('discard', url=url, revision=revision)
            assert not list((cfg / 'studio').glob('changes-*.json')) or url not in str(d.request('inbox')['changes'])
        finally:
            d.close()
    print('Change history contract passed: baseline, news, my own actions, restart, partial reads, saved layout, workspaces and offline photos.')


if __name__ == '__main__':
    main()
