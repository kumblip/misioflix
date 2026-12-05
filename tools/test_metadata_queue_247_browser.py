"""Chromium: real production metadata queue, React mount guard and account isolation.
Uses synthetic cards/HTTP, never contacts a Jellyfin server.
Disables the unrelated global decoration timer to isolate metadata requests."""
from pathlib import Path
import os, json
from playwright.sync_api import sync_playwright
WEB=Path(__file__).resolve().parents[1]/'src/Jellyfin.Plugin.MisioFlix/Web'
source=(WEB/'client.js').read_text()
source=source[:source.rindex("  if(document.readyState==='loading')")]+"  schedule=()=>{}; window.q={queueMetadata,metadataCache,accountGuard,metadataPaintQueue,mixedDecorationsAllowed};\n})();"
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 page=b.new_page(viewport={'width':1528,'height':682})
 page.set_content('<html class="misioflix-skin"><body><div id="mixed"><div class="itemsContainer" id="native"></div><div class="mf-library-extra-deck" id="extra"></div></div></body></html>')
 page.add_style_tag(path=str(WEB/'theme.css'))
 page.add_script_tag(path=str(WEB/'marks.js'))
 page.add_script_tag(content="window.token='one';window.ApiClient={accessToken:()=>window.token};")
 page.add_script_tag(content=source)
 r=page.evaluate('''()=>{location.hash='/mixed?topParentId='+ 'a'.repeat(32);q.accountGuard();const native=document.querySelector('#native'),extra=document.querySelector('#extra');let reads=0;const orig=native.getClientRects.bind(native);native.getClientRects=()=>{reads++;return orig();};window.reads=()=>reads;window.addCard=(i,host=extra)=>{const id=i.toString(16).padStart(32,'0');const c=document.createElement('article');c.className='card';c.dataset.id=id;c.dataset.type='Series';c.dataset.mfLibraryInfiniteCard='1';c.innerHTML='<div class="cardBox"><div class="cardScalable"><div class="cardImageContainer"></div></div><div class="cardText-first">Tytuł</div></div>';host.append(c);return c;};addCard(999,native);for(let i=1;i<=100;i++){const c=addCard(i);const id=c.dataset.id;q.metadataCache.set(id,{id,type:'Series',anime:true,year:2025,malId:i,genres:['Akcja'],episodes:12});q.queueMetadata(c);q.queueMetadata(c);}return {pending:q.metadataPaintQueue.size,painted:extra.querySelectorAll('[data-mf-overlay-ready]').length,reads:reads};}''')
 assert r=={'pending':100,'painted':0,'reads':0},r
 page.wait_for_function("document.querySelectorAll('#extra [data-mf-overlay-ready]').length===100",timeout=15000)
 r=page.evaluate('''()=>({reads:reads(),overlays:document.querySelectorAll('#extra .mf-native-overlay').length,genres:document.querySelector('#extra .card').dataset.mfGenres})''')
 assert r['overlays']==100 and r['genres']=='Akcja' and r['reads']<100,r
 print('PASS deferred 100 warm cards, mount gate, overlays and reduced geometry reads',r,flush=True)
 # Mock the authenticated request; a new card for the same ID while it is in flight must not trigger a second request.
 page.evaluate('''()=>{window.requests=[];window.fetch=(url,options)=>new Promise(resolve=>requests.push({url,resolve}));window.cold=addCard(200);q.queueMetadata(cold);}''')
 page.wait_for_function('requests.length===1')
 page.evaluate('''()=>{window.duplicate=addCard(200);q.queueMetadata(duplicate);requests[0].resolve({ok:true,json:async()=>[{id:cold.dataset.id,type:'Series',year:2025,anime:true,episodes:12}]});}''')
 page.wait_for_function('cold.dataset.mfOverlayReady && duplicate.dataset.mfOverlayReady')
 page.wait_for_timeout(200)
 assert page.evaluate('requests.length')==1,page.evaluate('requests.map(r=>r.url)')
 print('PASS duplicate joins an in-flight metadata batch',flush=True)
 # Changing accounts while a request is outstanding cannot paint the old response.
 page.evaluate('''()=>{window.old=addCard(201);q.queueMetadata(old);}''')
 page.wait_for_function('requests.length===2')
 page.evaluate('''()=>{token='two';q.accountGuard();window.fresh=addCard(202);q.queueMetadata(fresh);requests[1].resolve({ok:true,json:async()=>[{id:old.dataset.id,type:'Series',year:1999}]});}''')
 page.wait_for_function('requests.length===3')
 page.evaluate('''()=>requests[2].resolve({ok:true,json:async()=>[{id:fresh.dataset.id,type:'Series',year:2026}]})''')
 page.wait_for_function('fresh.dataset.mfOverlayReady')
 assert page.evaluate('!q.metadataCache.has(old.dataset.id) && !old.dataset.mfOverlayReady && fresh.dataset.mfYear === "2026"')
 print('PASS account change discards stale response and continues queue',flush=True)
 b.close()
