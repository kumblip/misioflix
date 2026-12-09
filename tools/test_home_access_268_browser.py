"""Home navigation and delta protocol in real Chromium, with a simulated API."""
from pathlib import Path
import ast, os
from playwright.sync_api import sync_playwright
ROOT=Path(__file__).resolve().parents[1]; WEB=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'
def fixture(name,var):
 return next(ast.literal_eval(n.value) for n in ast.parse((ROOT/'tools'/name).read_text()).body if isinstance(n,ast.Assign) and any(isinstance(t,ast.Name) and t.id==var for t in n.targets))
setup=fixture('test_own_library_250_browser.py','setup')
extra=fixture('test_startup_snapshot_266_browser.py','extra')
# Keep a single source of DTO shapes; expose mutable server rows to the test.
extra=extra.replace('const response=x=>', 'test.rows=rows;test.hydrated=[];test.statusReads=0;test.validate=0;const response=x=>')
extra=extra.replace("const ids=u.searchParams.get('ids').split(',');return response(rows.filter", "const ids=u.searchParams.get('ids').split(',');test.hydrated.push(...ids);return response(rows.filter")
extra=extra.replace('watchlist:list,versions,snapshot:',"watchlist:list,versions:Object.fromEntries(rows.map(r=>[r.id,r.personal.rating===8?hash:'b'.repeat(64)])),snapshot:")
extra=extra.replace("if(path==='/catalog/startup/refresh'){", """if(path==='/home/recommendation-watch-status'){test.statusReads++;return response(Object.fromEntries(rows.map((r,i)=>[r.id,{anime:false,watchStatus:i%2?'watched':'unwatched'}])));}
  if(path==='/catalog/startup/validate'){
   test.validate++;const known=JSON.parse(options.body).known;
   const current=Object.fromEntries(rows.map(r=>[r.id,r.personal.rating===8?hash:'b'.repeat(64)]));
   const changed=rows.filter(r=>known[r.id]!==current[r.id]),removed=Object.keys(known).filter(id=>!current[id]);
   return response({profile:test.uid,unchanged:!changed.length&&!removed.length,count:rows.length,changed,removed,versions:Object.fromEntries(changed.map(r=>[r.id,current[r.id]])),genres:{anime:[],media:['Fantasy']},languageRevision:'1',watchlist:list,snapshot:false,mal:{...packet,full:false,entries:{},versions:{}}});
  }
  if(path==='/catalog/startup/refresh'){""")
extra=extra.replace("if(path==='/catalog/startup/validate'){", """if(path==='/catalog/access'){
   test.access=(test.access||0)+1;const input=JSON.parse(options.body);await new Promise(r=>setTimeout(r,60));
   return response({profile:test.uid,allowed:input.ids.every(id=>rows.some(r=>r.id===id)),libraries:test.views,languageRevision:'1',malAccount:42,newRoots:rows.some(r=>!input.ids.includes(r.id))});
  }
  if(path==='/catalog/startup/validate'){""")
extra=extra.replace("test.initial.push('refresh');test.refreshInput", "test.initial.push('refresh');if(test.holdRefresh)await new Promise(r=>test.releaseRefresh=r);test.refreshInput")
ID='a'*32;OTHER='b'*32;SERVER='c'*32
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 page=b.new_page(viewport={'width':1528,'height':682});errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
 page.set_content('<html class="misioflix-skin"><body><main id="indexPage"><section>Natywny Home</section></main></body></html>');page.add_style_tag(path=str(WEB/'theme.css'))
 page.evaluate(setup,{'id':ID,'other':OTHER,'added':'d'*32,'server':SERVER,'route':'#/home','size':120});page.evaluate(extra,'cold')
 for js in ['startup.js','marks.js','catalog-rules.js','home.js']:page.add_script_tag(path=str(WEB/js))
 cards=page.locator('#mf-home-recommendations .mf-home-card')
 cards.first.wait_for(timeout=8000)
 page.wait_for_function('window.MisioFlixWatchIndexStats?.().entries===40',timeout=12000)
 assert page.evaluate('test.statusReads')==1
 toggle=page.locator('.mf-home-proposal-filter-control .mf-home-watch-toggle')
 toggle.click();page.wait_for_timeout(150);assert page.evaluate('test.statusReads')==1
 for _ in range(3):toggle.click();page.wait_for_timeout(100)
 page.wait_for_function("test.initial.includes('refresh')",timeout=12000)
 order=cards.locator('.mf-home-card-title').all_text_contents();assert order
 # The same client returns from its own library. Do not release metadata
 # synchronization until the first visible card is already restored.
 def leave():
  page.evaluate(f"location.hash='#/home?mfLibrary={ID}&serverId={SERVER}'")
  page.locator('.mf-own-library-grid .mf-home-card').first.wait_for(timeout=8000)
 def back():
  import time
  t=time.monotonic();page.evaluate("location.hash='#/home'")
  cards.first.wait_for(timeout=8000);return round((time.monotonic()-t)*1000)
 leave()
 page.evaluate("test.holdRefresh=true;test.beforeRefresh=test.initial.filter(x=>x==='refresh').length;test.beforeCards=test.hydrated.length")
 elapsed=back()
 assert page.evaluate('test.access')==1, page.evaluate('test.initial')
 assert page.evaluate('test.validate')==0, page.evaluate('test.initial')
 assert page.evaluate("test.initial.filter(x=>x==='startup').length")==1
 assert cards.locator('.mf-home-card-title').all_text_contents()==order
 assert page.evaluate('test.hydrated.length===test.beforeCards')
 print('PASS 268: warm first card in',elapsed,'ms, no full catalog or card reads',flush=True)
 # Age the cache without a real five-minute delay. Hold the card request
 # deliberately: previous pages and their order must already be visible.
 leave();page.evaluate("test.clock=Date.now;Date.now=()=>test.clock()+360000;test.beforeCards=test.hydrated.length")
 elapsed=back();assert cards.locator('.mf-home-card-title').all_text_contents()==order
 assert page.evaluate('test.hydrated.length===test.beforeCards')
 page.wait_for_function('test.hydrated.length>test.beforeCards',timeout=8000)
 page.evaluate('Date.now=test.clock')
 print('PASS 268: aged proposal cards restored before selective refresh',elapsed,'ms',flush=True)

 # Add a new root, forcing a deferred full reconciliation, held by the mock.
 leave();page.evaluate("test.rows.push({...structuredClone(test.rows[0]),id:'f'.repeat(32),title:'Nowa pozycja'});test.holdRefresh=true")
 elapsed=back();assert page.evaluate('test.access')==3
 assert page.evaluate('test.validate')==0
 page.wait_for_function('typeof test.releaseRefresh==="function"',timeout=12000)
 assert cards.first.is_visible();page.evaluate('test.releaseRefresh()')
 print('PASS 268: first card in',elapsed,'ms before held metadata refresh',flush=True)
 # Missing authorized ID must use verified fallback, not optimistic render.
 leave();page.evaluate("test.rows.pop();test.rows.shift();test.holdRefresh=false")
 back();assert page.evaluate('test.validate')==1
 assert not errors,errors
 print('PASS 268: missing ID forced canonical validation',flush=True)
 b.close()
