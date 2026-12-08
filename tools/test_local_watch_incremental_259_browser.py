"""Real DOM, authenticated API mock, no live playback or server writes."""
from pathlib import Path
import os
from playwright.sync_api import sync_playwright
ROOT=Path(__file__).resolve().parents[1]; WEB=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 page=b.new_page(viewport={'width':1400,'height':900});errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
 page.set_content('<html><body><main class="mf-own-library-root"><div id="grid" style="display:grid;grid-template-columns:repeat(8,100px)"></div></main><div id="probe"></div></body></html>')
 page.evaluate('''()=>{window.requests=[];window.testUid='a'.repeat(32);window.ApiClient={getCurrentUserId:()=>testUid,accessToken:()=>testUid,serverId:()=> 'server'};window.fetch=async url=>{const ids=new URL(url,'http://mock.invalid').searchParams.get('ids').split(',');requests.push(ids);return {ok:true,json:async()=>ids.map(id=>({id,type:'Series',watchStatus:testUid[0]==='a'?'unwatched':'watched',count:testUid[0]==='a'?2:3,round:3}))};};window.addCard=(i)=>{const c=document.createElement('article');c.className='mf-home-card';const a=document.createElement('a');a.className='mf-home-poster';a.dataset.mfLocalId=i.toString(16).padStart(32,'0');a.style.cssText='display:block;width:90px;height:80px';c.append(a);document.querySelector('#grid').append(c);return a;};for(let i=1;i<=40;i++)addCard(i); }''')
 for name in ('catalog-rules.js','local-watch.js'):page.add_script_tag(path=str(WEB/name))
 page.wait_for_function("document.querySelectorAll('[data-mf-round-count=\"2\"]').length===40")
 page.wait_for_timeout(900)
 before=page.evaluate('MisioFlixLocalWatchScanStats()');assert page.evaluate('requests.length')==1
 page.evaluate('''()=>{for(let i=0;i<50;i++)document.querySelector('#probe').append(document.createElement('span'));document.querySelector('.mf-home-poster').append(Object.assign(document.createElement('span'),{className:'mf-language-flags'}));}''')
 page.wait_for_timeout(700)
 after=page.evaluate('MisioFlixLocalWatchScanStats()');assert after['full']==before['full'] and after['partial']==before['partial'],(before,after)
 page.evaluate('addCard(1).id="new-poster"')
 page.wait_for_function('document.querySelector("#new-poster").dataset.mfRoundCount==="2"')
 after=page.evaluate('MisioFlixLocalWatchScanStats()');assert after['partial']==before['partial']+1 and after['candidates']==before['candidates']+1,(before,after)
 assert page.evaluate('requests.length')==1
 print('PASS 40 mounted cards, unrelated DOM ignored, one added poster painted from authorized cache',before,after,flush=True)
 page.evaluate('''()=>{document.querySelector('#new-poster').dataset.mfLocalId='f'.repeat(32);}''')
 page.wait_for_function('requests.some(r=>r.includes("f".repeat(32)))')
 page.wait_for_function('document.querySelector("#new-poster").dataset.mfRoundCount==="2"')
 page.evaluate('document.querySelector("#new-poster").removeAttribute("data-mf-local-id")')
 page.wait_for_function('!document.querySelector("#new-poster").hasAttribute("data-mf-round-count")')
 page.evaluate('''()=>{testUid='b'.repeat(32);document.querySelector('#probe').append(document.createElement('span'));}''')
 page.wait_for_function("document.querySelectorAll('[data-mf-round-count=\"3\"]').length===40")
 assert not errors,errors
 print('PASS changed ID, lost identity, user switch and full refresh',flush=True)
 b.close()
