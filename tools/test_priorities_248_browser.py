"""Synthetic Chromium test of real queues, native count fallback and paw pixel parity.
No external server. Pause automatic queue timers only to deterministically test reprioritization.
Usage: python tools/test_priorities_248_browser.py [path-to-previous-marks.js]
"""
from pathlib import Path
import os, sys, io
from PIL import Image, ImageChops
from playwright.sync_api import sync_playwright
W=Path(__file__).resolve().parents[1]/'src/Jellyfin.Plugin.MisioFlix/Web'
source=(W/'client.js').read_text()
source=source[:source.rindex("  if(document.readyState==='loading')")]+'''  schedule=()=>{};scheduleMetadataPaint=()=>{};
  window.paintOrder=[];const realUseMetadata=useMetadata;useMetadata=(card,...rest)=>{paintOrder.push(cards.indexOf(card));return realUseMetadata(card,...rest);};
  window.q={queueMetadata,metadataCache,accountGuard,metadataPaintQueue,drainMetadataPaint,
    flushMetadata,priorityVisible,priorityTracked,prioritizeMetadata,
    pauseFetch:()=>{hydrationBusy=true;},resumeFetch:()=>{hydrationBusy=false;}};
})();'''
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 page=b.new_page(viewport={'width':1000,'height':650})
 page.set_content('<html class="misioflix-skin"><body><div id="deck"></div></body></html>')
 page.add_style_tag(path=str(W/'theme.css'))
 page.add_style_tag(content='#deck{display:block!important}#deck .card{display:block!important;position:relative!important;width:200px!important;height:150px!important;margin:0!important}#deck .cardScalable{height:100px!important}')
 page.add_script_tag(path=str(W/'marks.js'))
 page.add_script_tag(content="window.token='one';window.ApiClient={accessToken:()=>window.token};")
 page.add_script_tag(content=source)
 page.evaluate('''()=>{location.hash='/tv?topParentId='+ 'a'.repeat(32);q.accountGuard();window.add=(i)=>{const c=document.createElement('article');c.className='card';c.dataset.id=i.toString(16).padStart(32,'0');c.dataset.type='Series';c.innerHTML='<div class="cardBox"><div class="cardScalable"><div class="cardImageContainer"></div></div><div class="cardText-first">Tytuł</div></div>';document.querySelector('#deck').append(c);return c;};window.cards=Array.from({length:80},(_,i)=>add(i+1));for(const c of cards){q.metadataCache.set(c.dataset.id,{id:c.dataset.id,type:'Series',anime:true,episodes:12});q.queueMetadata(c);}cards[60].scrollIntoView();}''')
 # accountGuard replaces the WeakSet, so observe the actual viewport via position and await IO delivery.
 page.wait_for_timeout(200)
 r=page.evaluate('''()=>{q.drainMetadataPaint();return {painted:paintOrder.slice(),tracked:q.priorityTracked.size}}''')
 assert r['painted'] and r['painted'][0]==60 and all(59<=i<=65 for i in r['painted'][:min(5,len(r['painted']))]),r
 print('PASS warm queue prioritizes viewport after jump:',r,flush=True)
 page.evaluate('''()=>{cards[10].scrollIntoView();}''');page.wait_for_timeout(200)
 r=page.evaluate('''()=>{paintOrder.length=0;q.drainMetadataPaint();return paintOrder.slice()}''')
 assert r and r[0]==10 and all(9<=i<=15 for i in r[:min(5,len(r))]),r
 print('PASS reprioritizes pending warm cards on reverse jump:',r,flush=True)
 page.evaluate('''()=>{for(let i=0;i<100&&q.metadataPaintQueue.size;i++)q.drainMetadataPaint();}''')
 assert page.evaluate('cards.every(c=>c.dataset.mfOverlayReady)&&q.priorityTracked.size===0')
 print('PASS remaining warm queue drains and unobserves cards',flush=True)
 # Cold batch: viewport must be included before the old backlog, with an old job reserved.
 page.evaluate('''()=>{window.requests=[];window.fetch=(url)=>new Promise(resolve=>requests.push({url,resolve}));q.pauseFetch();document.querySelector('#deck').replaceChildren();window.cards=Array.from({length:80},(_,i)=>add(i+101));for(const c of cards)q.queueMetadata(c);cards[60].scrollIntoView();}''')
 page.wait_for_timeout(200)
 page.evaluate('''()=>{q.resumeFetch();void q.flushMetadata();}''');page.wait_for_function('requests.length===1')
 r=page.evaluate('''()=>decodeURIComponent(requests[0].url.split('ids=')[1]).split(',').map(x=>parseInt(x,16))''')
 assert len(r)==18 and 161 in r and 101 in r,r
 print('PASS cold batch includes current viewport and oldest pending ID:',r,flush=True)
 page.evaluate("requests[0].resolve({ok:false,status:403})")
 page.wait_for_function("document.documentElement.classList.contains('mf-overlay-unavailable')")
 assert page.evaluate("q.priorityTracked.size===0 && cards.every(c=>c.dataset.mfOverlayUnavailable==='1')")
 page.evaluate("token='two';q.accountGuard()")
 assert page.evaluate("!document.documentElement.classList.contains('mf-overlay-unavailable')")
 print('PASS failed request restores native fallback, clears priority jobs and account state',flush=True)
 # Early native badge suppression is restricted to series/season in known Anime view.
 page.set_content('''<html class="misioflix-skin mf-modern-mixed-route"><body><div id="mixed" data-title="Anime PL"><div class="itemsContainer"><div id="series" class="card" data-type="Series"><span class="countIndicator">12</span></div><div id="season" class="card" data-type="Season"><span class="countIndicator">5</span></div><div id="box" class="card" data-type="BoxSet"><span class="countIndicator">4</span></div><div id="movie" class="card" data-type="Movie"><span class="countIndicator">1</span></div></div></div></body></html>''')
 page.add_style_tag(path=str(W/'theme.css'))
 def visible(id):return page.locator('#'+id+' .countIndicator').evaluate("el=>getComputedStyle(el).display!=='none'")
 assert not visible('series') and not visible('season') and visible('box') and visible('movie')
 page.locator('#series').evaluate("el=>el.dataset.mfOverlayUnavailable='1'");assert visible('series')
 page.locator('#series').evaluate("el=>{delete el.dataset.mfOverlayUnavailable;el.dataset.mfOverlayReady='1'}");assert visible('series')
 page.locator('#mixed').evaluate("el=>el.dataset.title='Seriale PL'");assert visible('season')
 page.locator('#mixed').evaluate("el=>el.dataset.title='Anime PL'");page.locator('html').evaluate("el=>el.classList.add('mf-overlay-unavailable')");assert visible('season')
 print('PASS early count suppression, non-anime and collection fallback',flush=True)
 # Compare old ellipse markup to the same shapes via SVG use.
 if len(sys.argv)>1:
  old=Path(sys.argv[1]).read_text()
  new=(W/'marks.js').read_text()
  for dpr in [1,1.25,2]:
   pg=b.new_page(viewport={'width':600,'height':320},device_scale_factor=dpr)
   def render(src):
    pg.set_content('<html><body style="margin:0;background:#201022"><div id="paws" style="display:grid;grid-template-columns:repeat(4,110px);align-items:center;gap:8px;padding:8px"></div></body></html>')
    pg.add_script_tag(content=src)
    pg.evaluate('''()=>{const host=document.querySelector('#paws');for(const size of [12,16,24,48,96])for(const color of Object.values(MisioFlixMarks.colors)){const icon=MisioFlixMarks.paw(document,color,'mf-paw');icon.style.width=size+'px';icon.style.height=size+'px';host.append(icon);}}''')
    return Image.open(io.BytesIO(pg.screenshot())).convert('RGB')
   before=render(old);after=render(new);diff=ImageChops.difference(before,after)
   pixels=list(diff.get_flattened_data() if hasattr(diff,'get_flattened_data') else diff.getdata());changed=sum(any(x) for x in pixels);max_delta=max(max(x) for x in pixels)
   # Compare actual raster output, not merely path strings.
   assert changed==0,(dpr,changed,max_delta)
   print('PASS paw raster DPR',dpr,'changed pixels',changed,'max channel delta',max_delta,flush=True);pg.close()
 b.close()
