"""Actual LocalWatch in Chromium, delayed authenticated mock; not a Jellyfin integration test."""
from pathlib import Path
import os
from playwright.sync_api import sync_playwright
WEB=Path(__file__).resolve().parents[1]/'src/Jellyfin.Plugin.MisioFlix/Web'
def run(browser, web, new):
 p=browser.new_page(viewport={'width':1400,'height':900}); errors=[];p.on('pageerror',lambda e:errors.append(str(e)))
 p.set_content('<main class="mf-own-library-root"><div id="grid" style="display:grid;grid-template-columns:repeat(12,65px)"></div></main><div id="probe"></div>')
 p.evaluate('''()=>{window.requests=[];window.testUid='a'.repeat(32);window.ApiClient={getCurrentUserId:()=>testUid,accessToken:()=>testUid,serverId:()=> 'server'};window.MisioFlixCatalogRules={roundState:(state,count)=>state};window.fetch=async (url,options)=>{const ids=new URL(url,'http://mock.invalid').searchParams.get('ids').split(',');const uid=testUid;requests.push({ids,uid});await new Promise(r=>setTimeout(r,250));return {ok:true,json:async()=>ids.map(id=>({id,type:'Series',watchStatus:uid[0]==='a'?'unwatched':'watched',count:uid[0]==='a'?2:3,round:3}))};};window.addCard=i=>{const c=document.createElement('article');c.className='mf-home-card';const a=document.createElement('a');a.className='mf-home-poster';a.dataset.mfLocalId=i.toString(16).padStart(32,'0');a.style.cssText='display:block;width:60px;height:40px';c.append(a);document.querySelector('#grid').append(c);return a;};for(let i=1;i<=40;i++)addCard(i);}''')
 p.add_script_tag(path=str(web/'local-watch.js'))
 p.wait_for_function('document.querySelectorAll(\'[data-mf-round-count="2"]\').length===40');p.wait_for_timeout(1000)
 before=p.evaluate('MisioFlixLocalWatchScanStats()');assert p.evaluate('requests.length')==1
 print('initial',web.name,before,flush=True)
 if new:
  assert before['full']==1,before
  p.evaluate('''()=>{for(let i=41;i<=140;i++)addCard(i);}''')
  p.wait_for_function('document.querySelectorAll(\'[data-mf-round-count="2"]\').length===140');p.wait_for_timeout(700)
  assert p.evaluate('requests.length')==3,p.evaluate('requests.length')
  p.evaluate('addCard(141)');p.wait_for_function('requests.length===4')
  p.evaluate('''()=>{document.querySelector('#grid article:last-child').remove();addCard(142);testUid='b'.repeat(32);document.querySelector('#probe').append(document.createElement('span'));}''')
  p.wait_for_function('document.querySelectorAll(\'[data-mf-round-count="3"]\').length===141')
  assert p.evaluate('document.querySelectorAll(\'[data-mf-round-count="2"]\').length')==0
  assert not errors,errors
  print('PASS 140 cards in bounded batches, late response rejected after profile switch; no stale badges',flush=True)
 p.close();return before
with sync_playwright() as pw:
 b=pw.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 if os.environ.get('MF_PREVIOUS_WEB'):run(b,Path(os.environ['MF_PREVIOUS_WEB']),False)
 run(b,WEB,True);b.close()
