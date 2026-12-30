"""Edge interaction contract for the line editor and the synchronized Markdown reader."""
import json
import os
from pathlib import Path
import subprocess
import tempfile

from studio_contract import arrange, browser, CAPTURES, Desk, everything, seed_azure


def exercise(page, click, screen):
    def settled():
        page.evaluate('new Promise(r => requestAnimationFrame(() => requestAnimationFrame(() => requestAnimationFrame(r))))')

    def line(n, pane='.modified'):
        return page.locator(pane+' .view-line').filter(has_text=f'item{n:03}').first

    def near(item):
        rect = item.bounding_box()
        bar = page.get_by_role('toolbar', name='Selection actions').bounding_box()
        assert abs(bar['y'] - rect['y']) < 75, (bar, rect)
        assert 0 <= bar['x'] <= page.viewport_size['width'] - bar['width']

    page.locator('.subject').filter(has_text='#4242').click()
    everything(page)
    code = page.locator('.modified')
    code.locator('.pin.ai').wait_for()
    page.keyboard.press('Control+f');page.get_by_label('Find in file').fill('item083')
    page.locator('.modified .file-hit.current').first.wait_for()
    page.get_by_label('Find in file').fill('item001');settled();page.keyboard.press('Escape')
    arrange(page,'Short');assert page.locator('.comments .comment.minimized').count()==4
    assert code.locator('.pin').count()==2
    arrange(page,'Whole');arrange(page,'All floating');assert page.locator('.float-stack .comment').count()==4
    click('Return all');page.locator('.float-stack').wait_for(state='detached')
    page.get_by_label('Filter comments').select_option('My comments')
    assert page.locator('.comments .comment').count()==2
    assert page.get_by_text('The order may be empty.',exact=True).count(),'A discussion is always read as a whole'
    page.get_by_label('Filter comments').select_option('All')
    page.get_by_title('Show in Azure DevOps',exact=True).first.click()
    page.locator('.comments .ado-mention').first.wait_for()
    assert page.locator('.comments .ado-mention').first.inner_text()=='@Alex Chen'
    assert code.locator('.pin').count() == 2, 'A multiline range must have only one marker'
    assert 'AI draft' in code.locator('.pin.ai').get_attribute('title')
    assert 'L6–9' in code.locator('.pin.you').get_attribute('title')
    line(8).hover(position=dict(x=60, y=9))
    page.locator('.inspector [data-comment="thread:12"].linked').wait_for()
    page.locator('.inspector .comment.machine').hover()
    code.locator('.ai.focus-strip').first.wait_for()
    screen('annotations')
    # Multiple anchored conversations at L6 must reserve distinct view zones
    # even when their ranges overlap and one is a multiline comment.
    arrange(page,'All in the text')
    page.locator('.code-thread [data-comment="thread:12"]').wait_for()
    page.locator('.code-thread [data-comment="thread:13"]').wait_for()
    settled()
    zones = page.locator('.code-thread').evaluate_all('''nodes=>nodes.map(n=>n.getBoundingClientRect()).sort((a,b)=>a.y-b.y).map(r=>[r.y,r.bottom])''')
    assert len(zones)==3 and zones[0][1]<=zones[1][0]+1,zones
    arrange(page,'Reset layout')
    code.locator('.pin.you').click()
    inline = page.locator('.code-thread')
    inline.get_by_text('The order may be empty.', exact=True).wait_for()
    settled()
    assert inline.get_attribute('data-after-line') == '9'
    assert line(9).bounding_box()['y'] < inline.bounding_box()['y'] < line(10).bounding_box()['y']
    assert inline.bounding_box()['y'] + inline.bounding_box()['height'] <= line(10).bounding_box()['y'] + 2
    screen('inline-thread')
    inline.locator('.thread-switch button').last.click()
    inline.get_by_text('Consider the other case.', exact=False).wait_for()
    inline.locator('.thread-switch button').first.click()
    inline.get_by_role('button', name='Reply', exact=True).click()
    inline.locator('textarea').fill('Keep this while moving')
    inline.get_by_title('Float comment').click()
    floating = page.locator('.floating-note')
    assert floating.locator('textarea').input_value() == 'Keep this while moving'
    floating.get_by_title('Minimize comment').click()
    floating.get_by_title('Expand comment').click()
    assert floating.locator('textarea').input_value() == 'Keep this while moving'
    floating.get_by_title('Return to panel').click()
    assert page.locator('.inspector .comment textarea').input_value() == 'Keep this while moving'
    click('Cancel')
    line(4).hover(position=dict(x=80, y=10))
    code.locator('.line-plus').click()
    inline.locator('textarea').fill('Whole line via plus @Alex')
    inline.get_by_role('option',name='Alex Chen',exact=False).click()
    assert '@[Alex Chen]' in inline.locator('textarea').input_value()
    screen('line-comment')
    page.keyboard.press('Control+Enter')
    inline.locator('.comment').filter(has_text='Whole line via plus').wait_for();inline.get_by_label('Show in the text').click()
    page.locator('.inspector .comment').filter(has_text='Whole line via plus').wait_for()
    page.locator('.original .line-numbers').filter(has_text='5').first.click()
    inline.get_by_text('Original · L5').wait_for()
    inline.locator('textarea').fill('Left line via number')
    click('Save draft')
    inline.get_by_text('Left line via number', exact=True).wait_for();inline.get_by_label('Show in the text').click()
    line(3).click(position=dict(x=36,y=10))
    page.keyboard.press('Control+Enter')
    inline.locator('.mini-header').filter(has_text='L3').wait_for()
    click('Cancel')
    line(12).click(position=dict(x=36,y=10))
    page.keyboard.press('Shift+End')
    near(line(12));screen('selection-code')
    click('Comment');inline.locator('textarea').fill('Only the selected text')
    click('Save draft');inline.get_by_text('Only the selected text',exact=True).wait_for()
    page.get_by_title('Close PR view').click()
    click('Open review');page.get_by_text('Text or Markdown file').click()
    paper = page.locator('.preview-pane')
    paper.locator('h1').wait_for();page.locator('.source-pane .monaco-editor').wait_for()
    settled()
    def section(n):
        return paper.locator('h2').filter(has_text=f'Section {n:03}')

    def top():return paper.evaluate('p=>p.scrollTop')
    def scroll_to(n):
        section(n).evaluate('h=>h.scrollIntoView({block:"start"})')
        settled()

    scroll_to(18)
    raw = page.locator('.source-pane')
    raw.locator('.view-line').filter(has_text='Section 018').first.wait_for()
    screen('markdown-linked')
    raw.locator('.view-line').filter(has_text='Section 018').first.click()
    page.keyboard.press('Control+End');settled()
    assert paper.evaluate('p=>p.scrollHeight-p.clientHeight-p.scrollTop') < 5
    page.keyboard.press('Control+Home');settled()
    assert abs(paper.locator('h1').bounding_box()['y']-paper.bounding_box()['y'])<26
    scroll_to(9)
    selection = section(9).locator('span').first
    selection.dblclick()
    near(selection);screen('selection-paper')
    click('Note');paper.locator('.paper-thread textarea').fill('Remember this heading')
    click('Save note');paper.locator('.paper-thread').get_by_text('Remember this heading',exact=True).wait_for()
    paper.locator('.paper-pin').first.click();paper.locator('.paper-thread').wait_for(state='detached')
    section(9).locator('span').first.hover(position=dict(x=20,y=8))
    page.locator('.inspector .comment.linked').wait_for()
    paper.locator('.paper-pin').first.click()
    paper.locator('.paper-thread').get_by_text('Remember this heading',exact=True).wait_for()
    screen('inline-paper')
    # Raw and rendered text show the same comment, and either one puts it back.
    page.locator('.code-thread').get_by_text('Remember this heading',exact=True).wait_for()
    page.locator('.code-thread').get_by_label('Show in the text').click()
    page.locator('.inline-thread').first.wait_for(state='detached')
    click('Rendered');page.locator('.source-pane').wait_for(state='detached')
    page.keyboard.press('Control+f');page.get_by_label('Find in file').fill('Review the details')
    page.locator('.file-find small').filter(has_text='1/40').wait_for()
    page.get_by_title('Next match').click()
    assert page.evaluate('Array.from(CSS.highlights.get("file-current"))[0].toString()')=='Review the details'
    screen('find-rendered');page.get_by_title('Close search').click()
    scroll_to(24);start=top();assert start>1000
    section(25).locator('span').first.dblclick();settled()
    assert abs(top()-start)<3, (top(),start)
    near(section(25));screen('rendered-only')
    click('Raw + rendered');raw.locator('.view-line').filter(has_text='Section 024').first.wait_for()
    page.set_viewport_size(dict(width=960,height=640));settled();screen('annotation-compact')
    assert abs(section(24).bounding_box()['y']-paper.bounding_box()['y'])<35
    scroll_to(17)
    raw.locator('.view-line').filter(has_text='Section 017').first.wait_for()
    click('Rendered')
    section(17).locator('span').first.dblclick()
    click('Note');paper.locator('.paper-thread textarea').fill('Second heading')
    click('Save note');paper.locator('.paper-thread',has_text='Second heading').wait_for()
    arrange(page,'All in the text');paper.locator('.paper-thread').nth(1).wait_for(state='attached')
    paper.locator('.paper-thread',has_text='Second heading').wait_for()
    scroll_to(9)
    paper.locator('.paper-thread',has_text='Remember this heading').wait_for()
    assert paper.locator('.paper-thread').count()==2
    arrange(page,'Reset layout')
    page.locator('.comments .comment',has_text='Second heading').locator('.markdown p').click()
    page.wait_for_function('''() => {const row=[...document.querySelectorAll('.preview-pane h2')].find(h=>h.innerText.includes('Section 017'));
        const pane=row.closest('.preview-pane').getBoundingClientRect();const r=row.getBoundingClientRect();return r.y>=pane.y && r.bottom<=pane.bottom}''')


def main():
    CAPTURES.mkdir(parents=True,exist_ok=True)
    with tempfile.TemporaryDirectory() as tmp:
        root=Path(tmp);cfg=root/'PowerReview';cfg.mkdir()
        env=dict(os.environ,XDG_CONFIG_HOME=tmp,XDG_DATA_HOME=tmp,POWERREVIEW_WORKSPACE='default',
                 POWERREVIEW_STUDIO_CONFIG=str(cfg/'studio.json'),STUDIO_TEST_OFFLINE='')
        (cfg/'studio.json').write_text(json.dumps(dict(connections=[],refresh_minutes=0,theme='dark')))
        (cfg/'powerreview.json').write_text(json.dumps(dict(auth=dict(azdo=dict(method='pat',pat_env_var='STUDIO_TEST_OFFLINE')))))
        doc=root/'Review.md'
        doc.write_text('# Decisions\n\n'+''.join(f'## Section {n:03}\n\nReview the **details** for each order.\n\n| Item | Status |\n|---|---|\n| {n} | Available |\n\n' for n in range(1,41)),encoding='utf-8')
        def git(*args):subprocess.run(['git',*args],cwd=root,env=env,capture_output=True,check=True)
        git('init','-b','main');git('config','user.name','Studio');git('config','user.email','test@example.org')
        src=root/'Checkout.cs'
        src.write_text(''.join(f'var item{n:03} = Load({n});\n' for n in range(1,100)))
        git('add',src.name);git('commit','-m','initial')
        src.write_text(src.read_text().replace('Load(', 'Fetch('));git('add',src.name)
        d=Desk(env)
        try:
            local=d.request('local',path=str(root),mode='staged')
            url=seed_azure(d.request('open',url=local)['session'],cfg/'sessions')
            session=cfg/'sessions/azdo_example_team_commerce_4242.json'
            s=json.loads(session.read_text())
            s['threads']['items'][0]['line_end']=9
            alex='11111111-1122-3344-5566-778899001122'
            s['pull_request']['author']['id']=alex
            s['threads']['items'][1]['comments'][0]['body']='Consider the other case. @<'+alex+'>'
            session.write_text(json.dumps(s))
            op=d.request('draft',url=url,action='create',revision=s['revision'],file=src.name,start=13,end=16,side='right',body='Consider loading these items together.')
            s=json.loads(session.read_text())
            s['draft_operations'][op['id']].update(author='Ai',author_name='PowerReviewer / tests')
            session.write_text(json.dumps(s))
        finally:d.close()
        d=Desk(env)
        try:
            browser(d,url,doc,CAPTURES,scenario=exercise)
            notes={o['body'].strip():o for o in d.request('session',url=url)['session']['draft_operations'].values()}
            for body,side,line in [('Whole line via plus @<'+alex+'>','right',4),('Left line via number','left',5)]:
                row=notes[body]
                assert row['side']==side and row['line_start']==row['line_end']==line and not row.get('col_start')
            assert notes['Only the selected text']['col_start']>1
        finally:d.close()
    print('Studio annotation contract passed: inline and floating discussions, review anchors, shortcuts and two-way Markdown scrolling.')


if __name__=='__main__':main()
