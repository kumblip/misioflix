"""Same-origin multi-tab recording, late joins, final export and account isolation."""
from pathlib import Path
from playwright.sync_api import sync_playwright
import json, os
JS=Path(__file__).resolve().parents[1]/'src/Jellyfin.Plugin.MisioFlix/Web/diagnostics.js'
with sync_playwright() as p:
    browser=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
    ctx=browser.new_context(accept_downloads=True)
    ctx.route('http://127.0.0.1:8765/**',lambda r:r.fulfill(status=200,content_type='text/html',body='<html><body></body></html>'))
    errors=[]
    def tab(route,user='user-a'):
        page=ctx.new_page();page.on('pageerror',lambda e:errors.append(str(e)));page.goto('http://127.0.0.1:8765/web/#/'+route)
        page.evaluate('''user=>{window.ApiClient={getCurrentUserId:()=>user,serverId:()=> 'server-a',accessToken:()=> 'secret-token',getUrl:p=>'http://127.0.0.1:8765/'+p};window.fetch=async()=>({ok:true,json:async()=>({enabled:false,metrics:[]})});}''',user)
        page.add_script_tag(path=str(JS));return page
    admin=tab('dashboard');existing=tab('home');foreign=tab('home','user-b')
    assert admin.evaluate('MisioFlixDiagnosticSession.setEnabled(true)')
    existing.wait_for_function('MisioFlixDiagnosticSession.snapshot().performance.active')
    late=tab('mixed?topParentId=123');late.wait_for_function('MisioFlixDiagnosticSession.snapshot().performance.active')
    assert not foreign.evaluate('MisioFlixDiagnosticSession.snapshot().performance.active')
    late.evaluate("MisioFlixDiagnosticSession.mark('lag')")
    with admin.expect_download() as downloaded:admin.evaluate('()=>{void MisioFlixDiagnosticSession.finish()}')
    report=json.loads(Path(downloaded.value.path()).read_text());tabs=report['tabs']
    assert len(tabs['otherTabs'])==2,tabs
    assert not tabs['missingFinal'],tabs
    assert all(t['final'] for t in tabs['otherTabs'])
    assert any(m['event']=='lag' for t in tabs['otherTabs'] for m in t['browser']['performance']['markers'])
    assert not existing.evaluate('MisioFlixDiagnosticSession.snapshot().performance.active')
    assert not late.evaluate('MisioFlixDiagnosticSession.snapshot().performance.active')
    assert 'secret-token' not in json.dumps(report)
    assert not errors,errors
    print('PASS 245: existing and late tabs, separate accounts, final multi-tab report')
    browser.close()
