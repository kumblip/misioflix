"""Chromium diagnostics smoke/regression with synthetic catalogue (no HTTP transport), not Jellyfin."""
from pathlib import Path
from playwright.sync_api import sync_playwright
import json,os
ROOT=Path(__file__).resolve().parents[1]
W=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'
VERSION=json.loads((ROOT/'meta.json').read_text())['version']
with sync_playwright() as p:
    browser=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
    for width,height in [(390,844),(1440,900)]:
        page=browser.new_page(viewport={'width':width,'height':height},accept_downloads=True);errors=[];page.on('pageerror',lambda error:errors.append(str(error)))
        page.set_content('<!doctype html><html><body><main id="grid"></main></body></html>');page.evaluate("location.hash='/list?parentId=PRIVATE-ID'")
        page.evaluate("window.owner='PRIVATE-USER';window.ApiClient={getCurrentUserId:()=>owner,serverId:()=> 'PRIVATE-SERVER',accessToken:()=> 'PRIVATE-TOKEN'}")
        page.add_script_tag(path=str(W/'diagnostics.js'));page.add_script_tag(path=str(W/'marks.js'))
        assert page.locator('#mf-diagnostics-recorder').count()==0
        assert page.evaluate('MisioFlixDiagnosticSession.snapshot().performance.timeline.length')==0
        page.evaluate('MisioFlixDiagnosticSession.setEnabled(true)');assert page.locator('#mf-diagnostics-recorder').count()==1
        page.evaluate('''async()=>{const grid=document.querySelector('#grid');const observer=new MutationObserver(records=>{const done=MisioFlixDiagnosticSession.observerStart('client.MutationObserver.3',records);done?.();});observer.observe(grid,{childList:true});for(let batch=0;batch<15;batch++){const end=MisioFlixDiagnosticSession.start('library-scroll.loadMore');MisioFlixDiagnosticSession.library('request',batch*100);const f=document.createDocumentFragment();for(let i=0;i<100;i++){const c=document.createElement('div');c.className='card';c.dataset.id='PRIVATE-ITEM';c.dataset.mfLibraryInfiniteCard='1';c.innerHTML='<div class="cardBox"><div class="playedIndicator">✓</div><div class="mf-native-overlay"></div></div>';f.append(c);}grid.append(f);MisioFlixDiagnosticSession.library('append',(batch+1)*100,100,100);end();}MisioFlixDiagnosticSession.library('request',100);await new Promise(r=>setTimeout(r,150));const t=performance.now();while(performance.now()-t<100){};window.dispatchEvent(new Event('error'));observer.disconnect();}''')
        page.wait_for_timeout(500);page.get_by_role('button',name='Zacięcie',exact=True).click();r=page.evaluate('MisioFlixDiagnosticSession.snapshot()');perf=r['performance'];assert perf['timeline'][-1]['dom']['extraCards']==1500
        assert any(x['key'].endswith('library.event.request') and x.get('repeatedOffsets')==1 for x in perf['work']);assert any(x['key'].endswith('client.MutationObserver.3') and x.get('records',0)>0 for x in perf['work']);assert any(x['event']=='lag' for x in perf['markers']);assert any(x['activity']['longTasks']>0 for x in perf['timeline'])
        assert 'PRIVATE-' not in json.dumps(r);assert 'misioflix-test.invalid' not in json.dumps(r)
        with page.expect_download() as download:page.get_by_role('button',name='JSON',exact=True).click()
        with open(download.value.path()) as f:assert json.load(f)['performance']['pluginVersion']==VERSION
        page.get_by_role('button',name='Stop',exact=True).click();assert page.locator('#mf-diagnostics-recorder').count()==0
        assert page.evaluate('MisioFlixDiagnosticSession.snapshot().performance.active')==False
        page.evaluate('MisioFlixDiagnosticSession.reset()');assert page.locator('#mf-diagnostics-recorder').count()==1
        page.evaluate("owner='ANOTHER';MisioFlixDiagnosticSession.snapshot()")
        assert page.locator('#mf-diagnostics-recorder').count()==0;assert page.evaluate('MisioFlixDiagnosticSession.snapshot().performance.timeline.length')==0
        assert not errors,errors
        print(f'PASS {width}x{height}: 1500 cards, long task, observer, duplicates, marker, local JSON, stop/reset/account switch, privacy')
        page.close()
    browser.close()

