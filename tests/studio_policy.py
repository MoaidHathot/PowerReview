"""Exercise the same base, repository overrides, depth and tool grants in Studio and PowerReviewer."""
from pathlib import Path
import os
import sys
import json
import tempfile
import subprocess

from studio_contract import browser, CAPTURES, Desk, DLL, wait_job, PATIENCE


def agent():
    job=json.loads(input());data=job['input'];role=job['role']
    tools=[t['name'] for t in job['tools']]
    with open(os.environ['POLICY_LOG'],'a',encoding='utf-8') as log:
        print(json.dumps(dict(id=job['id'],role=role,tools=tools,model=job['settings']['model'],
                              effort=job['settings'].get('effort'),can_delegate=isinstance(data,dict) and bool(data.get('delegate_to')))),file=log)
    if role=='planner':
        assert {s['role'] for s in data['specialists']}>={'performance','tests'}
        result=dict(intent='Exercise callers',slices=[dict(topic='Review together',role='performance',parts=[p['id'] for p in data['brief']['parts']])])
    elif role=='verifier':
        result=dict(state='confirmed',confidence=.95,reason='Confirmed in the fixture',evidence=['p1'])
    elif role=='reconciler':result=dict(pairs=[])
    elif job['id']=='ask':
        assert 'Any versus Count' in job['instructions']
        if data['question'].startswith('Measure'):
            assert 'experiment' in tools
            program='''using System;
using System.Linq;
using System.Collections.Generic;
int inspected=0;
IEnumerable<int> Source() { for(var i=0;i<100;i++){ inspected++; yield return i; } }
_ = Source().Any(); var any=inspected; inspected=0; _=Source().Count();
Console.WriteLine($"Any={any} Count={inspected}");'''
            print(json.dumps(dict(tool='experiment',arguments=dict(recipe='csharp',hypothesis='Count enumerates a lazy source to completion',
                edits=[dict(path='Program.cs',content=program)]))),flush=True)
            observation=json.loads(input())['evidence'];measurement=json.loads(observation['result']['content'])['measurements'][0]
            assert measurement['exit_code']==0 and measurement['output'].strip()=='Any=1 Count=100'
            result=dict(text=measurement['output'].strip(),evidence=[observation['id']])
        else:result=dict(text='Allowed' if 'experiment' in tools else 'Disabled',evidence=[])
    else:
        result=dict(summary='Checked',examined=[p['id'] for p in data['parts']],concerns=[])
        if job['id']=='whole':
            p=data['parts'][0]
            for n,level in [(1,'medium'),(2,'medium'),(3,'low')]:
                result['concerns'].append(dict(title='Same impact',condition='Large input',claim='Repeated enumeration' if n<3 else 'Minor cost elsewhere',impact='Extra work',
                    recommendation='Check once',severity=level,category='performance',location=dict(resource=p['location']['resource'],start=n,end=n,aspect='right'),evidence=[p['id']]))
    print(json.dumps(dict(result=result)),flush=True)


def exercise(page,click,screen):
    click('Local files')
    page.locator('.subject',has_text='Orders').first.click()
    click('Ask PowerReviewer')
    page.get_by_text('Any=1 Count=100',exact=True).wait_for()
    page.locator('.trial-receipt',has_text='Ran successfully').wait_for()
    page.wait_for_timeout(600)
    assert page.locator('.conversation').evaluate('e=>e.scrollHeight-e.clientHeight-e.scrollTop')<5,'The newest answer is in view'
    screen('measured-answer')
    page.locator('.trial-receipt').first.click()
    page.locator('dialog .proof-card').first.wait_for()
    page.get_by_title('Close dialog').click()
    page.get_by_title('Back to discussions').click()
    page.locator('.review-head button',has_text='Run AI review').click()
    page.locator('.review-custom summary').click()
    page.get_by_label('Review profile').select_option('custom')
    active=page.locator('.review-recipe')
    active.get_by_text('Base: custom → Applied: team → Orders',exact=True).wait_for()
    assert 'team-model' in active.inner_text() and 'xhigh' in active.inner_text()
    page.locator('.review-custom summary').click()
    screen('applied-rules')
    click('Cancel')
    page.get_by_title('Close PR view').click()


def main():
    temp=Path(os.environ.get('LOCALAPPDATA',''))/'Temp/opencode'
    with tempfile.TemporaryDirectory(dir=temp if temp.exists() else None) as tmp:
        root=Path(tmp);cfg=root/'PowerReview';cfg.mkdir();repo=root/'Orders';repo.mkdir(); log=root/'log.jsonl'
        env=dict(os.environ,XDG_CONFIG_HOME=tmp,XDG_DATA_HOME=tmp,POWERREVIEW_WORKSPACE='default',POLICY_LOG=str(log),
                 POWERREVIEW_STUDIO_CONFIG=str(cfg/'studio.json'))
        (cfg/'studio.json').write_text(json.dumps(dict(connections=[],refresh_minutes=0)))
        base=dict(agents={'default':dict(runtime='fixture',model='base',effort='high')},
                  processes={'fixture':[sys.executable,str(Path(__file__).resolve()),'--agent']},
                  budget=dict(seconds=7200,agent_seconds=2400,parallelism=3,max_agents=98,max_tools=120))
        profiles={'default':base,'custom':dict(base,agents={'default':dict(runtime='fixture',model='custom',effort='xhigh')}),
                  'team':dict(budget=dict(max_tools=88),agents={'default':dict(model='team-model')}),
                  'no-tools':dict(base,csharp_experiments=False),'scripts':dict(base,check_languages=['powershell'])}
        rules=[dict(match=dict(module='pr'),profile='team'),
               dict(name='Orders',match=dict(repository='orders'),overrides=dict(budget=dict(max_tools=77),agents=dict(performance=dict(instructions='Inspect enumeration.')))),
               dict(match=dict(repository='Different'),overrides=dict(budget=dict(seconds=1)))]
        (cfg/'powerreviewer.json').write_text(json.dumps(dict(profiles=profiles, bindings=rules)))
        def git(*args):subprocess.run(['git',*args],cwd=repo,env=env,check=True,capture_output=True)
        git('init','-b','main');git('config','user.name','Studio');git('config','user.email','test@example.org')
        for f in ('One.cs','Two.cs'):(repo/f).write_text('class Before {}\n')
        git('add','.');git('commit','-m','initial')
        for f in ('One.cs','Two.cs'):(repo/f).write_text('class After {\n    int a;\n    int b;\n}\n')
        git('add','.')
        d=Desk(env)
        try:
            init=d.request('init');assert {p['name'] for p in init['profiles']}==set(profiles)
            url=d.request('local',path=str(repo),mode='staged')
            setup=d.request('review_setup',url=url,profile='custom')
            assert setup['rules']==['team','Orders'],setup
            assert [setup[k] for k in ('model','effort','max_tools','max_agents','seconds','agent_seconds','parallelism')]==['team-model','xhigh',77,98,7200,2400,3]
            assert setup['checks'][:2]==['C#','PowerShell'] and setup['depth']=='automatic' and setup['planning']=='adaptive'
            assert d.request('review_setup',url=url,profile='scripts')['checks']==['PowerShell']
            assert d.request('review_setup',url=url,profile='no-tools')['checks']==[]
            def ask(q,**kwargs):return d.request('chat',url=url,topic='review',question=q,**kwargs)[-1]
            assert ask('No trial needed')['text']=='Allowed'
            assert ask('No trial needed',profile='no-tools')['text']=='Disabled'
            assert ask('No trial needed',disable_checks=True)['text']=='Disabled'
            measured=ask('Measure Any versus Count on a lazy sequence',request_check=True)
            assert measured['text']=='Any=1 Count=100'
            assert measured['csharp_requested'] and measured['trials'][0]['succeeded'] and measured['trials'][0]['recipe']=='scratch:csharp'
            assert 'lazy source' in d.request('evidence',url=url,id=measured['run'],evidence=measured['trials'][0]['evidence'])['evidence'][0]['result']['content']
            if '--browser' in sys.argv:
                CAPTURES.mkdir(exist_ok=True,parents=True)
                browser(d,url,None,CAPTURES,scenario=exercise)
            print('C# trial on a 100-element lazy sequence: Any=1, Count=100 elements visited.')
            for depth in ('focused','automatic','deep'):
                log.write_text('')
                job=d.request('enqueue',assignment=dict(address=url,title='Policy check',mode='report',profile='custom',depth=depth))
                job=wait_job(d,job['id']);assert job['state']=='complete',job
                report=d.request('report',url=url,id=job['run'])['report']
                assert all(c['state']=='reviewed' for c in report['coverage']) and len(report['coverage'])==2
                assert len(report['drafts'])==1 and len(report['findings'])==3, report['summary']
                assert report['usage']['experiments']==0
                calls=[json.loads(line) for line in log.read_text().splitlines()]
                assert all(c['model']=='team-model' and c['effort']=='xhigh' for c in calls)
                assert {'whole','performance','planner','verifier'}<={c['role'] for c in calls}
                assert all('experiment' in c['tools'] for c in calls if c['role'] in ('whole','performance','verifier'))
                assert any(c['id']=='challenge' for c in calls)==(depth=='deep')
                assert next(c for c in calls if c['id']=='whole')['can_delegate']==(depth!='focused')
            settings=init['settings'];d.request('settings',settings=dict(settings,local_experiments=False))
            assert not d.request('review_setup',url=url)['checks']
            assert ask('No trial needed')['text']=='Disabled'
            try:ask('Measure without permission',request_check=True);assert False
            except ValueError as e:assert 'unavailable' in str(e)
            assert not d.request('traffic')['requests']
        finally:d.close()
        log.write_text('')
        p=subprocess.run(['dotnet',str(DLL.with_name('PowerReviewer.dll')),'review',url,'--profile','custom','--depth','deep','--report-only','--quiet'],
                         env=env,cwd=repo,capture_output=True,text=True,encoding='utf8',timeout=35*PATIENCE)
        assert p.returncode==0,p.stderr
        calls=[json.loads(line) for line in log.read_text().splitlines()]
        assert all(c['model']=='team-model' for c in calls) and any(c['id']=='challenge' for c in calls)
        print('Repository layering, base selection, Studio and CLI depth, no-spam drafts, experiments and opt-outs passed.')


if __name__=='__main__':
    if '--agent' in sys.argv:agent()
    else:main()
