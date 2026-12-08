"""Real Home entry point with mocked Jellyfin and async IndexedDB test double.
Chromium in this environment blocks navigable HTTP/file origins; the database
fixture tests app integration, not the browser's real storage durability.
"""
from pathlib import Path
import ast, os
from playwright.sync_api import sync_playwright
ROOT=Path(__file__).resolve().parents[1]; WEB=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'
fixture=ast.parse((ROOT/'tools/test_own_library_250_browser.py').read_text())
setup=next(ast.literal_eval(n.value) for n in fixture.body if isinstance(n,ast.Assign) and any(isinstance(t,ast.Name) and t.id=='setup' for t in n.targets))
ID='a'*32;OTHER='b'*32;SERVER='c'*32
sync_setup=r'''()=>{
 const dbs=new Map();const op=get=>{const x={};queueMicrotask(()=>{try{x.result=structuredClone(get());x.onsuccess?.()}catch(e){x.onerror?.()}});return x;};
 Object.defineProperty(window,'indexedDB',{configurable:true,value:{open:name=>{const disk=dbs.get(name)||new Map();dbs.set(name,disk);const store={get:k=>op(()=>disk.get(k)),getAll:()=>op(()=>[...disk.values()]),put:v=>disk.set(v.key,structuredClone(v)),delete:k=>disk.delete(k),clear:()=>disk.clear()};const db={transaction:()=>({abort(){},objectStore:()=>store})};const x={result:db};queueMicrotask(()=>x.onsuccess?.());return x;}}});
 const base=window.fetch;test.views.forEach(v=>v.catalogSync=true);test.syncCalls=[];test.denySync=false;test.removeFirst=false;test.holdSync=false;
 const rowHash=row=>{let h=2166136261;for(const c of JSON.stringify(row)){h=Math.imul(h^c.charCodeAt(0),16777619);}return (h>>>0).toString(16).padStart(8,'0').repeat(8);};
 window.fetch=async (url,options={})=>{
  const u=new URL(String(url),'http://mock.invalid');if(!u.pathname.endsWith('/catalog/sync'))return base(url,options);
  const body=JSON.parse(options.body),call={known:Object.keys(body.known).length,lib:body.libraryId};test.syncCalls.push(call);
  if(test.holdSync){await new Promise(r=>test.releaseSync=r);test.holdSync=false;}
  if(test.denySync)return {ok:false,status:403,json:async()=>({})};
  const result=await (await base('/MisioFlix/api/catalog?libraryId='+body.libraryId,options)).json();
  const rows=result.items.filter(r=>!test.removeFirst||r.id!=='0'.repeat(31)+'1').map(r=>({id:r.id,type:r.type,anime:r.anime,title:r.title,search_titles:[],year:String(r.year),genres:r.genres,date_added:r.date_added,last_played:r.last_played,pl_audio:r.pl_audio,pl_subtitles:r.pl_subtitles,en_subtitles:r.en_subtitles,other_audio:r.other_audio}));
  const versions=[],changed=[];for(const row of rows){const hash=rowHash(row),same=body.known[row.id]===hash;versions.push({id:row.id,hash:same?null:hash});if(!same)changed.push(row);}
  const count=versions.length,unchanged=count>0&&changed.length===0&&call.known===count;Object.assign(call,{changed:changed.length,count,unchanged});
  return {ok:true,status:200,json:async()=>({count,unchanged,versions:unchanged?[]:versions,changed,languageRevision:'1'})};
 };
}'''
watch_setup=r'''()=>{
 const base=window.fetch;test.watchCalls=0;test.watchRequests=[];test.changed=false;
 const rows=Array.from({length:40},(_,i)=>({id:(i+1).toString(16).padStart(32,'0'),type:'Movie',anime:false,title:'Film '+(i+1),genres:['Fantasy'],library_ids:[test.views[1].id],date_added:String(40-i),year:'2024',pl_audio:true,en_subtitles:true}));
 const response=x=>({ok:true,status:200,json:async()=>structuredClone(x)});
 window.fetch=async(url,options={})=>{const u=new URL(String(url),'http://mock.invalid'),path=u.pathname.replace('/MisioFlix/api','');
  if(path==='/home/preferences')return response({pins:[],genres:['Fantasy'],libraries:null,genreOrder:[]});
  if(path==='/catalog'&&u.searchParams.get('light')==='true')return response({items:rows,genres:{anime:[],media:['Fantasy']}});
  if(path==='/home/recommendation-cards'){const ids=u.searchParams.get('ids').split(',');return response(rows.filter(r=>ids.includes(r.id)).map(r=>({...r,description:'Opis',hasPrimary:false,watchStatus:'unwatched'})));}
  if(path==='/home/recommendation-watch-status'){test.watchCalls++;const ids=u.searchParams.get('ids')?.split(',')||null;test.watchRequests.push(ids);return response(Object.fromEntries(rows.map((r,i)=>[r.id,{anime:false,watchStatus:i%2||test.changed&&i===0?'watched':'unwatched',localState:i%2||test.changed&&i===0?'watched':'unwatched'}]).filter(([id])=>!ids||ids.includes(id))));}
  return base(url,options);
 };
}'''
def init(page,route,extra):
 page.set_content('<html class="misioflix-skin"><body><main id="indexPage"><section>Natywny Home</section></main></body></html>');page.add_style_tag(path=str(WEB/'theme.css'))
 page.evaluate(setup,{'id':ID,'other':OTHER,'added':'d'*32,'server':SERVER,'route':route,'size':603});page.evaluate(extra)
 for js in ['startup.js','marks.js','catalog-rules.js','home.js']:page.add_script_tag(path=str(WEB/js))
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox']);page=b.new_page(viewport={'width':1528,'height':682});errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
 init(page,f'#/home?mfLibrary={ID}&serverId={SERVER}',sync_setup)
 cards=page.locator('.mf-own-library-grid > .mf-home-card');cards.first.wait_for(timeout=10000)
 assert page.evaluate('test.syncCalls[0].changed')==603
 page.wait_for_timeout(100)
 refresh=page.locator('.mf-own-library-root button',has_text='Odśwież');page.evaluate('test.holdSync=true');refresh.click();page.wait_for_function('!!test.releaseSync');assert cards.count()==0;page.evaluate('test.releaseSync()');cards.first.wait_for(timeout=10000)
 assert page.evaluate('test.syncCalls[1].known===603&&test.syncCalls[1].unchanged&&test.syncCalls[1].changed===0')
 page.evaluate('test.removeFirst=true');refresh.click();page.wait_for_function('test.syncCalls[2]?.count===602');cards.first.wait_for(timeout=10000)
 assert page.locator('.mf-own-library-root .mf-home-search-status').inner_text().endswith('z 602'),page.locator('.mf-own-library-root .mf-home-search-status').inner_text()
 assert page.evaluate('MisioFlixCatalogSyncStats().removedRows===1')
 page.evaluate('test.denySync=true');refresh.click();page.wait_for_function('document.querySelector(".mf-own-library-root .mf-home-search-status").textContent.includes("dostępu")');assert cards.count()==0
 assert not errors,errors;print('PASS real own-library entry, 603 rows, unchanged, removal, no unverified display, denial; mock IndexedDB',flush=True);page.close()
 page=b.new_page(viewport={'width':1528,'height':682});errors=[];page.on('pageerror',lambda e:errors.append(str(e)));init(page,'#/home',watch_setup)
 page.wait_for_function('MisioFlixWatchIndexStats().entries===40',timeout=15000)
 assert page.evaluate('test.watchCalls')==1
 toggle=page.locator('.mf-home-proposal-filter-control .mf-home-watch-toggle');toggle.click();page.wait_for_function('MisioFlixWatchIndexStats().hits>=1');assert toggle.get_attribute('data-mf-watch-mode')=='unwatched';assert page.evaluate('test.watchCalls')==1
 page.evaluate('test.changed=true;window.dispatchEvent(new CustomEvent("misioflix-local-watch-changed",{detail:{complete:true,rows:[{id:"0".repeat(31)+"1",type:"Movie"}]}}))');page.wait_for_function('test.watchCalls===2&&MisioFlixWatchIndexStats().entries===40');assert page.evaluate('test.watchRequests[1].length===1&&MisioFlixWatchIndexStats().partialRows===1')
 page.evaluate('window.dispatchEvent(new CustomEvent("misioflix-local-watch-changed",{detail:{rows:[]}}))');page.wait_for_function('test.watchCalls===3&&MisioFlixWatchIndexStats().entries===40');assert page.evaluate('test.watchRequests[2]===null');assert not errors,errors
 print('PASS real Home watch toggle uses warmed index; complete root change uses targeted patch; ambiguous change uses full read',flush=True);page.close();b.close()
