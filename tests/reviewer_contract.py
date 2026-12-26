"""Real PowerReview and PowerReviewer processes, disposable Git/config, no live model unless --live."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile


def emit(value):
    print(json.dumps(value), flush=True)


def mcp_fixture():
    for line in sys.stdin:
        message = json.loads(line)
        method = message['method']
        if 'id' not in message:
            continue
        if method == 'initialize':
            result = dict(protocolVersion='2025-06-18', capabilities={'tools': {}}, serverInfo=dict(name='clock', version='1'))
        elif method == 'tools/list':
            result = dict(tools=[dict(name='lookup', description='Look up clock', inputSchema={'type': 'object'},
                                      annotations={'readOnlyHint': True})])
        elif method == 'tools/call':
            result = dict(content=[dict(type='text', text='The wire unit is milliseconds.')])
        else:
            emit(dict(jsonrpc='2.0', id=message['id'], error=dict(code=-32601, message='Method not found')))
            continue
        emit(dict(jsonrpc='2.0', id=message['id'], result=result))


def agent():
    def observe(tool, **arguments):
        emit(dict(tool=tool, arguments=arguments))
        return json.loads(input())['evidence']

    assert os.environ.get('DOTNET_ADD_GLOBAL_TOOLS_TO_PATH') == 'false', 'Nothing a review starts may change the registered PATH'
    job = json.loads(input())
    role, data = job['role'], job['input']
    if role == 'planner':
        result = dict(intent='Check clock contract', slices=[dict(topic='Order clock', parts=['p1', 'p2'])])
    elif role == 'reconciler':
        result = {'pairs': []}
    elif role == 'ask':
        assert 'experiment' not in [t['name'] for t in job['tools']] or 'overlay' in data
        result = dict(text='Overlay: ' + str(data.get('overlay')), evidence=[])
    elif role == 'verifier':
        assert 'milliseconds' in json.dumps(data)
        result = dict(state='confirmed', reason='Different time units', confidence=.99, evidence=['p2'])
    elif role == 'followup':
        assert data['parts'] and 'ToUnixTimeMilliseconds' in data['parts'][0]['text']
        assert 'ToUnixTimeSeconds' in data['delta']
        issue, = data['issues']
        key, = [row['key'] for row in json.loads(observe('review_history')['result']['content'])['issues'] if row['title'] == issue['concern']['title']]
        assert 'Outdated' in observe('prior_finding',key=key)['result']['content']
        result = dict(checks=[dict(issue=issue['issue'], outcome='addressed', action='none', reason='The producer now uses milliseconds.',
                                   confidence=.99, evidence=[data['parts'][0]['id']])])
    else:
        findings = []
        if role == 'investigator' and 'ToUnixTimeSeconds' in json.dumps(data['parts']):
            assert job['settings']['instructions'] == 'Check time units.'
            assert observe('source_search', query='OriginalClock')['result']['content'].find('Clock.cs') >= 0
            assert 'milliseconds' in observe('docs_lookup')['result']['content']
            assert 'time' in observe('context_read', name='team')['result']['content']
            observed = observe('experiment', recipe='compare', hypothesis='Does source differ?', compare_base=True,
                               edits=[{'path':'Orders.cs', 'replace':'ToUnixTimeSeconds()', 'content':'ToUnixTimeMilliseconds()'}])
            rows = json.loads(observed['result']['content'])['measurements']
            assert len({row['output'] for row in rows}) == 3
            snippet = observe('experiment',recipe='snippet',hypothesis='Can I run without the repository?',
                              edits=[{'path':'sample.py','content':'import os\nassert not os.path.exists("Orders.cs")\nprint(6 * 7)'}])
            trial, = json.loads(snippet['result']['content'])['measurements']
            assert trial['variant'] == 'scratch' and trial['exit_code'] == 0 and trial['output'].strip() == '42'
            findings.append(dict(title='Expiry', condition='For a new order,', claim='the value is in seconds.',
                                 impact='The milliseconds consumer sees immediate expiry.', recommendation='Convert to milliseconds.',
                                 category='correctness', severity='high', evidence=['p2', 'p1'],
                                 location=dict(resource='Orders.cs', start=2, end=2, aspect='right')))
        result = dict(summary='checked', examined=[p['id'] for p in data['parts']], concerns=findings)
    emit(dict(result=result, input_tokens=5, output_tokens=2))


def main():
    platform = ['dotnet', str(Path(sys.argv[1]).resolve())]
    tool = ['dotnet', str(Path(sys.argv[2]).resolve())]
    live = '--live' in sys.argv
    script = str(Path(__file__).resolve())
    with tempfile.TemporaryDirectory() as temp:
        # GitHub's temp folder on Windows has a short name, and .NET writes it out in full.
        root = Path(temp).resolve()
        env = dict(os.environ, XDG_DATA_HOME=str(root), XDG_CONFIG_HOME=str(root))
        repo = root / 'Orders'
        repo.mkdir()

        def run(cmd, stdin=None, timeout=60):
            p = subprocess.run(cmd, cwd=repo, env=env, text=True, encoding='utf-8', capture_output=True, input=stdin, timeout=timeout)
            if live and p.returncode != 0:
                print('Events before failure:', [json.loads(f.read_text())['step'] for f in sorted(root.glob('**/runs/*/events/*.json'))])
            assert p.returncode == 0, (cmd, p.stderr[-2000:])
            return p.stdout

        def git(*args):
            run(['git', *args])

        git('init', '-b', 'main')
        git('config', 'user.email', 'review@example.test')
        git('config', 'user.name', 'Review fixture')
        (repo / 'Clock.cs').write_text('public class OriginalClock {}\n')
        (repo / 'Contract.cs').write_text('public record Order(long Expires);\n')
        orders = repo / 'Orders.cs'
        orders.write_text('public static class Orders {\n public static Order Create() => new(0);\n}\n')
        git('add', '.')
        git('commit', '-m', 'base')
        git('checkout', '-b', 'feature')
        (repo / 'Contract.cs').write_text('public record Order(long Expires) {\n public bool Expired() => System.DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() > Expires;\n}\n')
        orders.write_text('public static class Orders {\n public static Order Create() => new(System.DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 60);\n}\n')
        git('commit', '-am', 'Add order expiry')
        orders.write_text('uncommitted edit\n')
        if not live:
            config = root / 'PowerReview'
            config.mkdir()
            (config / 'style.md').write_text('Check time units.')
            profile = dict(processes={'fixture':[sys.executable, script, '--agent']}, strategy=dict(reproduce_previous_experiments=True),
                           agents={'default':dict(runtime='fixture', instructions='file:style.md')},
                           references=[dict(name='team',path='style.md',private=False)],
                           mcp=[dict(name='docs',command=sys.executable,arguments=[script, '--mcp'],tools=['lookup'],private=False)],
                           temp_directory='scratch folder', experiments=dict(recipes={'compare':['git','hash-object','Orders.cs']},
                               scratch_recipes={'snippet':[sys.executable,'sample.py']}))
            missing = dict(agents={'default':dict(instructions='file:unavailable.md')})
            config.joinpath('powerreviewer.json').write_text(json.dumps(dict(profiles={'team':profile,'other':missing},
                bindings=[dict(match=dict(repository='Orders',module='pr'),profile='team')])))
        result = json.loads(run(tool + ['review','--workspace','lab','--base','main','--head','feature','--drafts'], timeout=300))
        key = result['run_id']
        print('Review:', result['summary'], result['usage'], [f['concern']['title'] for f in result['findings']])
        assert len(result['plan']['slices']) > 0 and len(result['coverage']) == 2
        assert orders.read_text() == 'uncommitted edit\n'
        assessments = json.loads(run(platform + ['assessments','--workspace','lab']))
        assert len(assessments) == 1 and assessments[0]['origin']['execution_id'] == key
        drafts = json.loads(run(platform + ['drafts', '--workspace', 'lab']))
        assert len(drafts) == len(result['receipt']['draft_ids'])
        assert all(d['author'] == 'Ai' and d['status'] == 'Draft' for d in drafts.values())
        if live:
            print('Independent observations:', len(result['observations']), 'Drafts:', len(drafts), 'Limitations:', result['limitations'])
            print('Evidence:', [e['tool'] for e in map(lambda f: json.loads(f.read_text()),root.glob('**/runs/*/evidence/*.json'))])
            return
        # The binding adds the team's rules on top of the selected base, which keeps its name.
        assert len(drafts) == 1 and result['reviewer'] == 'PowerReviewer/default'

        def cli(*args, stdin=None):
            return json.loads(run(tool + list(args) + ['--workspace','lab'], stdin))

        # Adding explicit clocks to a previously implicit budget must not invalidate
        # the execution identity or create a second delivery receipt.
        config_file = config / 'powerreviewer.json'
        before = config_file.read_text()
        with_clocks = json.loads(before)
        with_clocks['profiles']['team']['budget'] = dict(seconds=7200, agent_seconds=2400, parallelism=3)
        with_clocks['timeouts'] = dict(mcp_setup_seconds=20, cleanup_seconds=3)
        config_file.write_text(json.dumps(with_clocks))
        assert cli('resume',key) == result
        config_file.write_text(before)
        assert cli('status',key)['latest']['kind'] == 'completed'
        assert cli('list')[0]['id'] == key
        labels = root / 'labels.json'
        labels.write_text(json.dumps(dict(run_id=key,known_issues=['clock','other'],labels=[dict(finding='f1',issue='clock',useful=True)],cost=2)))
        score = cli('grade',key,'--labels',str(labels))
        assert score['known_recall'] == .5 and score['rated_precision'] == 1 and score['cost_per_useful_issue'] == 2
        assert cli('replay',key,'--from','render')['usage']['agent_calls'] == 0
        assert cli('show',key)['receipt']['draft_ids'] == list(drafts)
        assert cli('explain',key,'--finding','f1')['issue']['state'] == 'confirmed'
        assert 'new selection' in cli('ask',key,'--question','Why?', '--overlay-stdin',stdin='new selection')['summary']
        evidence = cli('evidence',key)
        exp = next(e for e in evidence if e['result']['source'] == 'experiment:compare')
        scratch = next(e for e in evidence if e['result']['source'] == 'scratch:snippet')
        def power(*args):
            return json.loads(run(platform + list(args) + ['--workspace','lab']))
        artifacts = power('artifacts','list','--all')
        assert len(artifacts) == 2
        assert {a['artifact']['owner']['execution'] for a in artifacts} == {key}
        assert {a['artifact']['owner']['assignment'] for a in artifacts} == {'slice-1'}
        source = next(Path(a['artifact']['directory']) / 'sources/sample.py' for a in artifacts
                      if (Path(a['artifact']['directory']) / 'sources/sample.py').exists())
        assert 'print(6 * 7)' in source.read_text()
        sample = cli('playground',key,'--experiment',scratch['id'],'--file','sample.py')
        assert sample['variant'] == 'scratch' and 'print(6 * 7)' in Path(sample['path']).read_text()
        assert not (Path(sample['directory']) / 'Orders.cs').exists()
        fresh = cli('reproduce',key,'--experiment',exp['id'])
        assert len(fresh['measurements']) == 3
        copy = cli('playground',key,'--experiment',exp['id'],'--file','Orders.cs')
        assert (config / 'scratch folder') in Path(copy['directory']).parents
        assert 'ToUnixTimeMilliseconds()' in Path(copy['path']).read_text()
        assert 'uncommitted edit' in orders.read_text()
        Path(copy['path']).write_text('manual edit')
        edited = copy
        override = root / 'override path'
        copy = cli('playground',key,'--file','Orders.cs','--temp-dir',str(override))
        assert override in Path(copy['directory']).parents
        with subprocess.Popen(tool + ['mcp','--workspace','lab'], cwd=repo, env=env, text=True, encoding='utf-8',
                              stdin=subprocess.PIPE,stdout=subprocess.PIPE) as proc:
            def rpc(method, params, idx):
                msg = dict(jsonrpc='2.0', method=method, params=params)
                if idx is not None:
                    msg['id'] = idx
                proc.stdin.write(json.dumps(msg) + '\n')
                proc.stdin.flush()
                if idx is not None:
                    return json.loads(proc.stdout.readline())['result']

            rpc('initialize', dict(protocolVersion='2025-06-18',capabilities={},clientInfo=dict(name='fixture',version='1')),1)
            rpc('notifications/initialized',{},None)
            names = {t['name'] for t in rpc('tools/list',{},2)['tools']}
            assert 'review_report' in names and 'submit' not in names
            read = rpc('tools/call',dict(name='review_report', arguments=dict(runId=key)),3)
            assert json.loads(read['content'][0]['text'])['run_id'] == key
            proc.stdin.close()
            proc.wait(timeout=10)
        msg = dict(jsonrpc='2.0', id=42, method='report', params={'run':key})
        assert cli('serve',stdin=json.dumps(msg)+'\n')['result'] == result
        second = cli('review','--base','main','--head','feature','--drafts')
        assert second['receipt']['draft_ids'] == [] and second['findings'][0]['state'] == 'confirmed'
        blind = cli('review','--base','main','--head','feature','--independent','--progress')
        assert blind['discussion_revision'] is None and blind['receipt'] is None and len(blind['drafts']) == 1
        baseline = cli('baseline')
        assert len(baseline['runs']) == 1 and baseline['unrated'] == 1 and baseline['rated_precision'] is None
        assert cli('rate',blind['run_id'],'--finding','f1','--rating','needs_investigation')['rating'] == 'needs_investigation'
        assert cli('grade',blind['run_id'])['rated_precision'] is None
        cli('rate',blind['run_id'],'--finding','f1','--rating','excellent','--issue','clock')
        assert cli('baseline')['rated_usefulness'] == 1
        board = cli('workbench',blind['run_id'])
        assert board['report'] == blind and len(board['ratings']) == 1 and len(board['experiments']) == 2
        assert board['ratings'][0]['issue'] == 'clock'
        status = cli('status',blind['run_id'])
        assert status['progress']['completed_slices'] == status['progress']['planned_slices'] == 1
        assert status['progress']['active'] == [] and status['progress']['agent_calls'] == blind['usage']['agent_calls']
        assert len(json.loads(run(platform + ['assessments','--workspace','lab']))) == 2
        assert len(json.loads(run(platform + ['drafts','--workspace','lab']))) == 1
        assert source.exists()
        assert any(a['state']=='modified' for a in power('artifacts','clean','--all','--dry-run'))
        power('close')
        assert not source.exists() and not Path(copy['directory']).exists()
        assert Path(edited['path']).read_text() == 'manual edit'
        assert len(power('artifacts','list','--all')) == 1
        assert cli('show',key) == result
        assert power('artifacts','clean','--all','--id',edited['artifact_id'],'--discard-modified')[0]['state']=='removed'
        orders.write_text('public static class Orders {\n public static Order Create() => new(System.DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 60000);\n}\n')
        git('commit','-am','Use milliseconds for the wire value')
        follow = cli('rereview',key,'--drafts')
        history = cli('history',follow['run_id'])
        previous = next(f for f in history['findings'] if f['run_id']==key)
        assert previous['feedback']['draft_id'] == list(drafts)[0] and previous['feedback']['state']=='Outdated'
        assert previous['anchor_state']=='modified'
        assert any(c['outcome']=='addressed' for c in follow['follow_ups']) and not follow['drafts']
        assert any(t['status']=='reproduced' for c in follow['follow_ups'] for t in c['experiments'])
        assert all(prev['run_id'] != blind['run_id'] for prev in history['reviews'])
        assert cli('history',blind['run_id']) == {'reviews':[], 'findings':[]}
        print('Reviewer contract passed: trusted profile, real Git, tool loop, MCP in/out, experiments, replay, RPC, AI drafts.')


if __name__ == '__main__':
    if sys.argv[1] == '--agent':
        agent()
    elif sys.argv[1] == '--mcp':
        mcp_fixture()
    else:
        main()
