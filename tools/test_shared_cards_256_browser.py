"""Chromium, production loaders and renderers; mocked API and fingerprints.
No live Jellyfin integration or measured server CPU/transfer claim.
"""
from pathlib import Path
import ast, os
from playwright.sync_api import sync_playwright
ROOT=Path(__file__).resolve().parents[1]; WEB=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'
# Reuse the five-surface fixture without executing its original runner.
fixture=ast.parse((ROOT/'tools/test_shared_posters_252_browser.py').read_text())
setup=next(ast.literal_eval(n.value) for n in fixture.body if isinstance(n,ast.Assign) and any(isinstance(t,ast.Name) and t.id=='setup' for t in n.targets))
source=(WEB/'home.js').read_text();start=source.index("  if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',start,{once:true});")
source=source[:start]+'''  owner=currentToken();
const host=document.querySelector('main'),lib='a'.repeat(32),id=n=>n.toString(16).padStart(32,'0');
function shell(){homeRoot=own('section','mf-home-0412');homeHost=host;host.append(homeRoot);homeRoot.append(own('button','','Otwórz'));}
window.openLib=()=>{location.hash=ownLibraryHref(lib);mountOwnLibraryPage(host,ownLibraryRoute());};
window.closeLib=()=>{closeOwnLibraryPage();location.hash='#/home';};
window.openRail=async proposal=>{shell();const area=own('div','mf-home-rows'+(proposal?' mf-home-recommendations':''));homeRoot.appendChild(area);const pool=Array.from({length:10},(_,i)=>({id:id(i+1)}));const r=proposal?recommendationShelf('Test',pool):shelfShell({id:lib,name:'Test',category:'anime',href:''});if(proposal){r.mode='latest';r.ordered=pool;r.base=pool;r.needsLoad=true;}area.append(r.section);return proposal?loadRecommendationPage(r,true):loadShelf(r,'latest',true);};
window.closeRail=unmountHome;
window.openPopup=lib=>{shell();openRecommendationListing({genre:'Test',isLibrary:lib,mode:'latest',ordered:Array.from({length:10},(_,i)=>({id:id(i+1)}))});};
window.closePopup=()=>{closeSearch();unmountHome();};
window.cardStats=sharedCardStats;window.readTest=request;
})();'''
extra=r'''()=>{
 const base=window.fetch,lib='a'.repeat(32),other='b'.repeat(32);test.syncCalls=[];test.changed=false;test.omit=false;test.denyBatch=false;
 const hash=item=>{let h=2166136261;for(const c of JSON.stringify(item))h=Math.imul(h^c.charCodeAt(0),16777619);return (h>>>0).toString(16).padStart(8,'0').repeat(8);};
 const result=data=>({ok:true,status:200,json:async()=>structuredClone(data)});
 window.fetch=async (url,options)=>{
  const u=new URL(String(url),'http://mock.invalid'),path=u.pathname.replace('/MisioFlix/api','');
  if(!['/home/library-cards','/home/recommendation-cards','/home/shelf','/home/shelves'].includes(path))return base(url,options);
  const batch=path==='/home/shelves',shelf=path==='/home/shelf',known=new Map((u.searchParams.get('known')||'').split(',').filter(Boolean).map(s=>s.split(':')));
  const raw=await base(batch?'/MisioFlix/api/home/shelf?libraryId='+lib:url,options);if(!raw.ok)return raw;
  const data=await raw.json(),rows=(batch||shelf?data.items:data).filter(x=>!test.omit||!x.id.endsWith('02')).map(x=>test.changed&&x.id.endsWith('01')?{...x,title:'Nowy tytuł',watchStatus:'watched',userRating:9}:x);
  if(!u.searchParams.has('cardSync'))return raw;
  const pack=rows=>{const unchanged=[],changed=[];for(const item of rows){const h=hash(item);if(known.get(item.id)===h)unchanged.push(item.id);else changed.push({hash:h,item});}return {cardSync:1,unchanged,changed};};
  const packShelf=(id,rows)=>({libraryId:id,libraryName:'Test',mode:'latest',startIndex:0,hasMore:false,nextStartIndex:rows.length,order:rows.map(x=>x.id),cardPayload:pack(rows)});
  const payload=batch?{cardSync:1,shelves:[packShelf(lib,rows.slice().reverse()),...(test.denyBatch?[]:[packShelf(other,rows.slice(0,2))])]}:shelf?packShelf(lib,rows):pack(rows);
  const parts=batch?payload.shelves.map(x=>x.cardPayload):[shelf?payload.cardPayload:payload];test.syncCalls.push({path,known:known.size,confirmed:parts.reduce((n,x)=>n+x.unchanged.length,0),changed:parts.reduce((n,x)=>n+x.changed.length,0)});
  return result(payload);
 };
}'''
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox']);page=b.new_page(viewport={'width':1528,'height':682});errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
 page.route('http://mock.invalid/**',lambda r:r.fulfill(status=200,content_type='image/svg+xml',body='<svg xmlns="http://www.w3.org/2000/svg" width="320" height="480"/>'))
 page.set_content('<html class="misioflix-skin"><head><base href="http://mock.invalid/"></head><body><main id="indexPage"></main></body></html>');page.add_style_tag(path=str(WEB/'theme.css'));page.evaluate(setup);page.evaluate(extra)
 for js in ['marks.js','catalog-rules.js']:page.add_script_tag(path=str(WEB/js))
 page.add_script_tag(content=source)
 selector='.mf-home-card-title';page.evaluate('openLib()');page.wait_for_function('document.querySelectorAll(".mf-own-library-grid .mf-home-card-title").length===10',timeout=10000)
 assert page.evaluate('cardStats().received===10');page.evaluate('closeLib()')
 for label,op,close in [('proposal rail','openRail(true)','closeRail()'),('library rail','openRail(false)','closeRail()'),('library popup','openPopup(true)','closePopup()'),('proposal popup','openPopup(false)','closePopup()')]:
  before=page.evaluate('cardStats().confirmed');page.evaluate(op);page.wait_for_function('document.querySelectorAll(".mf-home-card-title").length===10',timeout=10000)
  assert page.evaluate('cardStats().confirmed')==before+10,(label,page.evaluate('cardStats()'))
  page.evaluate(close);print('PASS confirmed ten cards:',label,flush=True)
 page.evaluate('openLib()');page.wait_for_function('document.querySelectorAll(".mf-own-library-grid .mf-home-card-title").length===10');assert page.evaluate('cardStats().confirmed')==50;page.evaluate('closeLib()')
 # Batch carries the exact server ordering and omits inaccessible libraries.
 page.evaluate('test.denyBatch=true');result=page.evaluate('readTest("/home/shelves?ids="+"a".repeat(32)+","+"b".repeat(32))');assert len(result)==1 and result[0]['items'][0]['title']=='Tytuł 10'
 page.evaluate('test.changed=true;test.omit=true;openRail(true)');page.wait_for_function('Array.from(document.querySelectorAll(".mf-home-card-title")).some(n=>n.textContent==="Nowy tytuł")');assert page.locator(selector).count()==9;page.evaluate('closeRail()')
 assert page.evaluate('cardStats().omitted>=1');page.evaluate('test.uid="f".repeat(32);cardStats()');assert page.evaluate('cardStats().size')==0
 assert not errors,errors
 print('PASS all five surfaces, exact server batch order, changed rating/status, omitted item, user isolation',page.evaluate('test.syncCalls'),flush=True);b.close()
