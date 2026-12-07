"""Production renderer & virtual window, intercepted authenticated API; no real Jellyfin.
Only the test exports a private entry point in lieu of mounting the entire Home.
"""
from pathlib import Path
import json, os, subprocess
from playwright.sync_api import sync_playwright
ROOT=Path(__file__).resolve().parents[1]
WEB=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'
source=(WEB/'home.js').read_text()
start=source.index("  if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',start,{once:true});")
source=source[:start]+'''  homeRoot=document.querySelector('main');owner=currentToken();
  window.openTest=(lib,size,mode='latest')=>{document.querySelector('#opener').focus();openRecommendationListing({genre:'Przykład',isLibrary:lib,mode,ordered:Array.from({length:size},(_,i)=>({id:(i+1).toString(16).padStart(32,'0')}))});};
  window.closeTest=closeSearch;window.clearTest=clearRecommendationCardCache;
})();'''
setup='''()=>{window.test={token:'token',calls:[],delay:0,fail:false,deny:false};window.ApiClient={accessToken:()=>test.token,getCurrentUserId:()=> 'e'.repeat(32),serverId:()=> 'c'.repeat(32)};
window.fetch=async (url,options)=>{const u=new URL(String(url),'http://mock.invalid'),ids=(u.searchParams.get('ids')||'').split(',');test.calls.push({path:u.pathname,ids});if(test.delay)await new Promise(r=>setTimeout(r,test.delay));const status=test.deny?403:test.fail?502:200;test.fail=false;return {ok:status===200,status,json:async()=>ids.map(id=>({id,title:'Tytuł '+parseInt(id,16),description:'Opis testowy',type:'Series',anime:true,year:2024,seasons:2,episodes:24,hasPrimary:false,genres:['Akcja'],watchStatus:'unwatched'}))};};location.hash='#/home';}'''
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 for view,w,h in [('desktop',1528,682),('tablet',768,1024),('phonePortrait',390,844),('phoneLandscape',844,390)]:
  page=b.new_page(viewport={'width':w,'height':h});errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
  page.set_content('<html class="misioflix-skin"><body><main><button id="opener">Otwórz</button></main></body></html>')
  page.add_style_tag(path=str(WEB/'theme.css'))
  for cat in ['proposalPopup','libraryPopup']:
   css=subprocess.check_output(['node','-e',"const a=require(process.argv[1]);let [v,c]=JSON.parse(process.argv[2]);process.stdout.write(a.cssFor(v,c,a.defaults(v,c)))",str(WEB/'appearance.js'),json.dumps([view,cat])],text=True)
   page.add_style_tag(content=css)
  page.evaluate(setup)
  for js in ['marks.js','catalog-rules.js']:page.add_script_tag(path=str(WEB/js))
  page.add_script_tag(content=source)
  for lib in [True,False]:
   size=10000 if view=='desktop' else 1000
   page.evaluate('lib=>openTest(lib,53,lib?"recent":"latest")',lib)
   old=page.locator('.mf-home-recommendation-grid .mf-home-card').first;old.wait_for();dims=old.locator('.mf-home-poster').bounding_box();page.evaluate('closeTest()')
   page.evaluate('([lib,size])=>{test.calls=[];clearTest();openTest(lib,size,lib?"recent":"latest")}',[lib,size]);grid=page.locator('.mf-virtual-listing-grid');scroller=page.locator('.mf-home-search-modal-main')
   card=lambda i:grid.locator(f'[data-mf-own-library-index="{i}"][data-mf-own-library-item]')
   card(0).wait_for(timeout=15000)
   assert card(0).locator('.mf-home-card-title').inner_text()=='Tytuł 1'
   actual=card(0).locator('.mf-home-poster').bounding_box();assert all(abs(dims[k]-actual[k])<1.5 for k in ['width','height']),(view,lib,dims,actual)
   assert card(0).locator('.mf-home-history-date').count()==int(lib)
   assert page.locator('[role=dialog]').get_attribute('aria-label')==('Przefiltrowana biblioteka: ' if lib else 'Wszystkie propozycje: ')+'Przykład'
   counts=[grid.locator('.mf-home-card').count()]
   scroller.evaluate('(e)=>e.scrollTop=e.scrollHeight');card(size-1).wait_for(timeout=15000)
   assert card(size-1).locator('.mf-home-card-title').inner_text()==f'Tytuł {size}'
   counts.append(grid.locator('.mf-home-card').count());scroller.evaluate('(e)=>e.scrollTop=0');card(0).wait_for(timeout=15000);counts.append(grid.locator('.mf-home-card').count())
   assert max(counts)<100,counts
   requests=page.evaluate('test.calls.filter(c=>c.path.endsWith("recommendation-cards")).length');assert 0<requests<15,requests
   assert grid.evaluate('(g)=>+g.dataset.mfOwnLibraryTotal')==size
   card(0).locator('.mf-home-card-info-button').click();page.wait_for_function('!!document.querySelector(".mf-home-card-info-active")')
   page.evaluate('closeTest()');assert page.locator('.mf-home-search-overlay').count()==0
   assert page.evaluate('document.activeElement.id')=='opener'
   print('PASS',view,'library' if lib else 'proposal',size,'peak cards',max(counts),'requests',requests,flush=True)
  assert not errors,errors
  page.close()
 # Retry, permissions, short-feed fallback and response after modal closes.
 page=b.new_page(viewport={'width':1528,'height':682});errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
 page.set_content('<html class="misioflix-skin"><body><main><button id="opener">Otwórz</button></main></body></html>');page.add_style_tag(path=str(WEB/'theme.css'));page.evaluate(setup)
 for js in ['marks.js','catalog-rules.js']:page.add_script_tag(path=str(WEB/js))
 page.add_script_tag(content=source)
 page.evaluate('test.fail=true;openTest(false,10000)');retry=page.get_by_role('button',name='Spróbuj ponownie');retry.wait_for();retry.click();page.locator('[data-mf-own-library-index="0"][data-mf-own-library-item]').wait_for();page.evaluate('closeTest()')
 page.evaluate('test.deny=true;openTest(true,10000)');page.locator('.mf-home-search-modal-main').evaluate('(e)=>e.scrollTop=e.scrollHeight');page.get_by_text('Brak dostępu do pozycji.',exact=True).wait_for();assert page.locator('.mf-home-card').count()==0;page.evaluate('closeTest();test.deny=false')
 page.evaluate('clearTest();test.calls=[];test.delay=400;openTest(false,10000)');page.wait_for_function('test.calls.some(x=>x.path.endsWith("recommendation-cards"))');page.evaluate('closeTest();openTest(true,5)');page.locator('.mf-home-card').nth(4).wait_for();page.wait_for_timeout(600);assert page.locator('.mf-home-card').count()==5;assert page.locator('.mf-virtual-listing-grid').count()==0
 assert not errors,errors
 print('PASS retry, permission denial, short listing, close during delayed request',flush=True);b.close()
