"""Chromium regression: admin-provided API, reload, atomic report download, privacy.
HTTP transport and tab storage are simulated in Chromium; no real Jellyfin server is required or claimed.
"""
from pathlib import Path
from playwright.sync_api import sync_playwright
import json, os
ROOT=Path(__file__).resolve().parents[1]
JS=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web/diagnostics.js'
BASE='http://127.0.0.1:8765'
with sync_playwright() as p:
    browser=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
    page=browser.new_page(accept_downloads=True)
    errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
    def document(checkpoint=None):
        page.set_content('<!doctype html><html><body><main></main></body></html>')
        page.evaluate("""saved=>{const values=new Map();if(saved)values.set('mf-diagnostics-v3',saved);Object.defineProperty(window,'sessionStorage',{configurable:true,value:{getItem:k=>values.get(k)??null,setItem:(k,v)=>values.set(k,String(v)),removeItem:k=>values.delete(k)}});window.testRequests=[];window.fetch=async(url,opts)=>{testRequests.push([opts.method,url,opts.headers.Authorization]);return {ok:true,json:async()=>({enabled:false,stopReason:'user',metrics:[{operation:'watchlist',meanMs:250,sampleCount:2,totalCount:2,maxMs:400,p95Ms:400}],apiErrors:0})};};}""",checkpoint)
        page.add_script_tag(path=str(JS))
    document()
    assert page.evaluate('MisioFlixDiagnosticSession.snapshot().performance.active') is False
    assert page.evaluate('MisioFlixDiagnosticSession.setEnabled(true)') is False
    assert page.evaluate('MisioFlixDiagnosticSession.snapshot().session.lifecycle.at(-1).code')=='api-client-unavailable'
    # No ApiClient global; the admin page supplies a live getter.
    page.evaluate('''() => {let api={getCurrentUserId:()=> 'PRIVATE-USER',serverId:()=> 'PRIVATE-SERVER',accessToken:()=> 'PRIVATE-TOKEN',getUrl:p=>'http://127.0.0.1:8765/'+p};window.testBind=()=>MisioFlixDiagnosticSession.bindApi(()=>api);window.testEnable=()=>MisioFlixDiagnosticSession.setEnabled(true,()=>api);}''')
    assert page.evaluate('testEnable()') is True
    assert page.locator('#mf-diagnostics-recorder').count()==1
    page.evaluate('''()=>{location.hash='/home';const end=MisioFlixDiagnosticSession.start('catalog');end();MisioFlixDiagnosticSession.mark('lag');}''')
    page.wait_for_timeout(100)
    page.evaluate('MisioFlixDiagnosticSession.snapshot()')
    assert page.evaluate('sessionStorage.getItem("mf-diagnostics-v3")') is not None
    assert 'PRIVATE-' not in page.evaluate('sessionStorage.getItem("mf-diagnostics-v3")')
    page.evaluate("window.dispatchEvent(new Event('pagehide'))")
    checkpoint=page.evaluate('sessionStorage.getItem("mf-diagnostics-v3")')
    page.reload();document(checkpoint)
    assert page.evaluate('MisioFlixDiagnosticSession.snapshot().performance.active') is False
    page.evaluate('''()=>{const api={getCurrentUserId:()=> 'PRIVATE-USER',serverId:()=> 'PRIVATE-SERVER',accessToken:()=> 'PRIVATE-TOKEN',getUrl:p=>'http://127.0.0.1:8765/'+p};MisioFlixDiagnosticSession.bindApi(()=>api);}''')
    report=page.evaluate('MisioFlixDiagnosticSession.snapshot()')
    assert report['performance']['active'] is True
    assert len(report['session']['previousSegments'])==1
    assert any(m['event']=='lag' for m in report['session']['previousSegments'][0]['performance']['markers'])
    assert any(x['code']=='page-restored' for x in report['session']['lifecycle'])
    assert page.locator('#mf-diagnostics-recorder').count()==1
    page.evaluate('''()=>{const end=MisioFlixDiagnosticSession.start('filterChange');const t=performance.now();while(performance.now()-t<110){};end();}''')
    page.wait_for_timeout(200)
    report=page.evaluate('MisioFlixDiagnosticSession.snapshot()')
    assert any(x['kind']=='operation' for x in report['performance']['incidents'])
    with page.expect_download() as downloaded:page.get_by_role('button',name='Zakończ i pobierz raport').click()
    with open(downloaded.value.path()) as f:report=json.load(f)
    assert report['serverStopConfirmed'] is True
    assert report['server']['metrics'][0]['operation']=='watchlist'
    assert report['browser']['session']['state']=='finished'
    assert report['browser']['performance']['active'] is False
    assert report['browser']['session']['summary']['samples']>1
    requests=page.evaluate('testRequests')
    assert len(requests)==1 and requests[0][0]=='POST' and 'capture=true' in requests[0][1]
    assert 'Token="PRIVATE-TOKEN"' in requests[0][2]
    assert 'PRIVATE-' not in json.dumps(report) and '127.0.0.1:8765' not in json.dumps(report)
    # Re-download uses preserved capture, not a second destructive stop.
    with page.expect_download() as downloaded:page.evaluate('MisioFlixDiagnosticSession.finish()')
    with open(downloaded.value.path()) as f:again=json.load(f)
    assert again['server']['metrics']==report['server']['metrics'] and page.evaluate('testRequests.length')==1
    # Account switch discards the browser session and cannot restore prior user data.
    page.evaluate('''()=>MisioFlixDiagnosticSession.bindApi(()=>({getCurrentUserId:()=> 'OTHER',serverId:()=> 'PRIVATE-SERVER',accessToken:()=> 'NEW-TOKEN'}))''')
    assert page.evaluate('MisioFlixDiagnosticSession.snapshot().performance.timeline.length')==0
    assert page.evaluate('sessionStorage.getItem("mf-diagnostics-v3")') is None
    assert not errors,errors
    print('PASS 244: admin-provided API, failed-start reason, same-tab reload, automatic incidents, atomic report, re-export, account isolation and privacy')
    browser.close()
