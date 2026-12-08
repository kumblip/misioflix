"""Chromium: preserve a recording over a temporary identity gap and navigation.
The sessionStorage fixture is in-memory; real browser durability is not claimed.
"""
from pathlib import Path
from playwright.sync_api import sync_playwright
import os, json
JS=Path(__file__).resolve().parents[1]/'src/Jellyfin.Plugin.MisioFlix/Web/diagnostics.js'
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox']);page=b.new_page();errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
 def init(checkpoint=None,token='SECRET-TOKEN'):
  page.set_content('<html><body></body></html>')
  page.evaluate('''({checkpoint,token})=>{location.hash='/home';const values=new Map();if(checkpoint)values.set('mf-diagnostics-v3',checkpoint);Object.defineProperty(window,'sessionStorage',{configurable:true,value:{getItem:k=>values.get(k)??null,setItem:(k,v)=>values.set(k,String(v)),removeItem:k=>values.delete(k)}});window.test={uid:'PRIVATE-USER',token};window.ApiClient={getCurrentUserId:()=>test.uid,serverId:()=> 'PRIVATE-SERVER',accessToken:()=>test.token,getUrl:p=>'/'+p};}''',{'checkpoint':checkpoint,'token':token})
  page.add_script_tag(path=str(JS))
 init();assert page.evaluate('MisioFlixDiagnosticSession.setEnabled(true)')
 page.evaluate('MisioFlixDiagnosticSession.mark("lag")')
 page.evaluate('test.token="";window.dispatchEvent(new Event("pagehide"));window.dispatchEvent(new Event("pageshow"))')
 assert page.evaluate('MisioFlixDiagnosticSession.snapshot().session.state')=='waiting-identity'
 assert page.evaluate('!!sessionStorage.getItem("mf-diagnostics-v3")')
 assert page.locator('#mf-diagnostics-recorder').count()==0
 page.evaluate('test.token="SECRET-TOKEN";window.dispatchEvent(new Event("pageshow"))')
 report=page.evaluate('MisioFlixDiagnosticSession.snapshot()');assert report['performance']['active'];assert len(report['session']['previousSegments'])==1
 assert any(x['event']=='lag' for x in report['session']['previousSegments'][0]['performance']['markers']);assert page.locator('#mf-diagnostics-recorder').count()==1
 page.evaluate('window.dispatchEvent(new Event("pagehide"))');checkpoint=page.evaluate('sessionStorage.getItem("mf-diagnostics-v3")');assert 'PRIVATE-' not in checkpoint and 'SECRET-' not in checkpoint
 page.reload();init(checkpoint,token='');assert page.evaluate('!!sessionStorage.getItem("mf-diagnostics-v3")');assert not page.evaluate('MisioFlixDiagnosticSession.snapshot().performance.active')
 page.evaluate('test.token="SECRET-TOKEN";window.dispatchEvent(new Event("pageshow"))');report=page.evaluate('MisioFlixDiagnosticSession.snapshot()');assert report['performance']['active'];assert len(report['session']['previousSegments'])>=2
 page.evaluate('test.uid="OTHER-ACCOUNT";window.dispatchEvent(new Event("pageshow"))');assert not page.evaluate('MisioFlixDiagnosticSession.snapshot().performance.active');assert page.evaluate('sessionStorage.getItem("mf-diagnostics-v3")') is None
 assert page.evaluate('MisioFlixDiagnosticSession.setEnabled(true)');page.evaluate('test.token="";location.hash="/login";window.dispatchEvent(new Event("hashchange"))');assert page.evaluate('sessionStorage.getItem("mf-diagnostics-v3")') is None
 assert not errors,errors;print('PASS 256: temporary token loss, pageshow recovery, reload with delayed token, segment/marker retention, account isolation, explicit login, no private identifiers',flush=True);b.close()
