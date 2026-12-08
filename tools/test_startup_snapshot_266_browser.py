"""Full Home entry point in Chromium, simulated Jellyfin API (not a NAS benchmark)."""
from pathlib import Path
import ast, os
from playwright.sync_api import sync_playwright
ROOT=Path(__file__).resolve().parents[1]; WEB=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'
fixture=ast.parse((ROOT/'tools/test_own_library_250_browser.py').read_text())
setup=next(ast.literal_eval(n.value) for n in fixture.body if isinstance(n,ast.Assign) and any(isinstance(t,ast.Name) and t.id=='setup' for t in n.targets))
ID='a'*32;OTHER='b'*32;SERVER='c'*32
extra=r'''mode=>{
 const base=window.fetch;test.initial=[];test.views.forEach(v=>v.startupCatalog=true);
 const rows=Array.from({length:40},(_,i)=>({id:(i+1).toString(16).padStart(32,'0'),type:'Movie',anime:false,title:'Film '+(i+1),genres:['Fantasy'],library_ids:[test.views[1].id],date_added:String(40-i),year:'2024',pl_audio:true,en_subtitles:true,personal:{nativeKnown:true,rating:8,nativeStatus:'unwatched',nativePlayCount:0,positionTicks:0,lastPlayed:'',favorite:false,localState:null,completedCount:null,round:null,hasLocalActivity:null,malPending:null,malStatus:null}}));
 const response=x=>({ok:true,status:200,json:async()=>structuredClone(x)}),hash='a'.repeat(64),versions=Object.fromEntries(rows.map(r=>[r.id,hash]));
 const list={[rows[0].id]:'2026-12-01T10:00:00Z'};
 const packet={account:42,complete:true,full:true,asOf:'2026-12-01T10:00:00Z',count:1,entries:{42:{mal_id:42,status:'watching',score:8}},versions:{42:hash},removed:[]};
 window.MisioFlixStartupMalGeneration=()=>0;
 window.MisioFlixApplyStartupMal=(x,g)=>{test.mal=x;return {account:x.account,versions:x.versions,changed:false,changedIds:[]};};
 window.fetch=async (url,options={})=>{const u=new URL(String(url),'http://mock.invalid'),path=u.pathname.replace('/MisioFlix/api','');
  if(path==='/home/preferences')return response({pins:[],genres:['Fantasy'],libraries:null,genreOrder:[]});
  if(path==='/catalog/startup'){
   test.initial.push('startup');await new Promise(r=>setTimeout(r,mode==='warm'?1400:100));
   return response({profile:test.uid,items:rows,genres:{anime:[],media:['Fantasy']},languageRevision:'1',watchlist:list,versions,snapshot:mode==='warm'||mode==='personal',mal:packet});
  }
  if(path==='/catalog/startup/refresh'){
   test.initial.push('refresh');test.refreshInput=JSON.parse(options.body);test.cardsBeforeRefresh=document.querySelectorAll('#mf-home-recommendations .mf-home-card').length;
   if(mode==='delta'){await new Promise(r=>test.releaseDelta=r);const removed=rows.pop();return response({profile:test.uid,unchanged:false,count:rows.length,changed:[],removed:[removed.id],versions:{},genres:{anime:[],media:['Fantasy']},languageRevision:'1',mal:{...packet,full:false,entries:{},versions:{}}});}
   if(mode==='personal'){await new Promise(r=>test.releaseDelta=r);const id=test.firstCard.dataset.id||test.firstCard.dataset.mfItemId||test.firstCard.querySelector('[data-id]')?.dataset.id;const row=rows.find(r=>r.id===id)||rows.find(r=>test.firstCard.textContent.includes(r.title));if(!row)throw Error('Missing fixture card');row.personal={...row.personal,rating:3};test.changedId=row.id;return response({profile:test.uid,unchanged:false,count:rows.length,changed:[row],removed:[],versions:{[row.id]:'b'.repeat(64)},genres:{anime:[],media:['Fantasy']},languageRevision:'1',mal:{...packet,full:false,entries:{},versions:{}}});}
   return response({profile:test.uid,unchanged:true,mal:{...packet,full:false,entries:{},versions:{}}});
  }
  if(path==='/home/watchlist/ready'){test.initial.push('ready');return response(mode==='warm'?{ready:true,items:list}:{ready:false});}
  if(path==='/home/watchlist'){test.initial.push('watchlist');return response(list);}
  if(path==='/home/recommendation-cards'){const ids=u.searchParams.get('ids').split(',');return response(rows.filter(r=>ids.includes(r.id)).map(r=>({...r,description:'Opis',hasPrimary:false,userRating:r.personal.rating,watchStatus:'unwatched'})));}
  return base(url,options);
 };
}'''
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 for mode in ('cold','warm','delta','personal'):
  page=b.new_page(viewport={'width':1528,'height':682});errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
  page.set_content('<html class="misioflix-skin"><body><main id="indexPage"><section>Natywny Home</section></main></body></html>');page.add_style_tag(path=str(WEB/'theme.css'))
  page.evaluate(setup,{'id':ID,'other':OTHER,'added':'d'*32,'server':SERVER,'route':'#/home','size':120});page.evaluate(extra,mode)
  for js in ['startup.js','marks.js','catalog-rules.js','home.js']:page.add_script_tag(path=str(WEB/js))
  page.locator('.mf-home-watchlist-shelf').wait_for(state='visible',timeout=8000)
  if mode=='warm':assert page.locator('#mf-home-recommendations .mf-home-card').count()==0,'watchlist waited for slow catalogue'
  page.locator('#mf-home-recommendations .mf-home-card').first.wait_for(timeout=8000)
  page.evaluate("test.firstCard=document.querySelector('#mf-home-recommendations .mf-home-card');test.neighbor=test.firstCard.nextElementSibling")
  page.wait_for_function("test.initial.includes('refresh')",timeout=12000)
  assert page.evaluate('test.cardsBeforeRefresh')>0,'refresh started before first cards'
  assert page.evaluate('test.refreshInput.recheckCatalog')==(mode in ('warm','personal'))
  assert page.evaluate('Object.keys(test.refreshInput.known).length')==40
  if mode in ('delta','personal'):page.evaluate('test.releaseDelta()')
  page.wait_for_timeout(600)
  if mode=='personal':
   page.wait_for_function("Array.from(document.querySelectorAll('#mf-home-recommendations [title=\"Moja ocena Jellyfin\"]')).some(x=>x.textContent.trim()==='3')",timeout=8000)
   assert page.evaluate('test.neighbor.isConnected'), 'personal-only delta discarded unrelated card'
  if mode not in ('delta','personal'):assert page.evaluate("test.firstCard===document.querySelector('#mf-home-recommendations .mf-home-card')"),'unchanged sync replaced first card'
  assert page.evaluate('test.initial')==['ready','startup','refresh'],(mode,page.evaluate('test.initial'))
  assert not errors,errors
  print('PASS 266 Home:',mode,page.evaluate('test.initial'),flush=True);page.close()
 b.close()
