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
 # Actual own-library route; no document reload.
 def leave():
  page.evaluate(f"location.hash='#/home?mfLibrary={ID}&serverId={SERVER}'")
  page.locator('.mf-own-library-grid .mf-home-card').first.wait_for(timeout=8000)
 def back():
  page.evaluate("location.hash='#/home'")
  cards.first.wait_for(timeout=8000)
 leave();back()
 assert page.evaluate('test.validate')==1, page.evaluate('test.initial')
 assert page.evaluate("test.initial.filter(x=>x==='startup').length")==1
 assert cards.locator('.mf-home-card-title').all_text_contents()==order
 print('PASS 267: automatic watch index, return validation, stable order',flush=True)
 leave()
 page.evaluate("""()=>{const row=test.rows.find(r=>r.title===%s);row.personal.rating=3;const removed=test.rows.findLastIndex(r=>r.id!==row.id);test.rows.splice(removed,1);test.rows.push({...structuredClone(row),id:'f'.repeat(32),title:'Nowa pozycja',date_added:'0'});} """ % __import__('json').dumps(order[0]))
 back();assert page.evaluate('test.validate')==2
 page.wait_for_function("Array.from(document.querySelectorAll('#mf-home-recommendations [title=\"Moja ocena Jellyfin\"]')).some(x=>x.textContent.trim()==='3')",timeout=8000)
 print('PASS 267: changed rating, added and removed row delta accepted',flush=True)
 page.evaluate("test.uid='d'.repeat(32);test.rows.forEach(r=>r.personal.rating=6);document.dispatchEvent(new Event('viewshow'))")
 page.wait_for_function("test.initial.filter(x=>x==='startup').length===2",timeout=8000)
 cards.first.wait_for(timeout=8000)
 assert page.evaluate('test.validate')==2
 assert all(x.strip()=='6' for x in cards.locator('[title="Moja ocena Jellyfin"]').all_text_contents())
 assert not errors,errors
 print('PASS 267: same-token profile switch does not reuse private baseline',flush=True)
 b.close()
