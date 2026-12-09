"""Integrated Home return, with real rail loaders and simulated scoped access."""
from pathlib import Path
import ast,os,subprocess,time
from playwright.sync_api import sync_playwright
ROOT=Path(__file__).resolve().parents[1]; WEB=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'
setup=next(ast.literal_eval(n.value) for n in ast.parse((ROOT/'tools/test_own_library_250_browser.py').read_text()).body if isinstance(n,ast.Assign) and any(isinstance(t,ast.Name) and t.id=='setup' for t in n.targets))
ID='a'*32;OTHER='b'*32;SERVER='c'*32
extra=r'''({id,other})=>{
 const base=fetch;test.shelfReads=[];test.grants=[];test.deny=false;
 const cards=(lib,start,n)=>Array.from({length:Math.max(0,Math.min(n,(lib===id?160:20)-start))},(_,i)=>({id:(start+i+1+(lib===id?0:lib==='collections'?10000:20000)).toString(16).padStart(32,'0'),type:lib==='collections'?'BoxSet':'Series',title:'Karta '+(start+i+1),description:'Opis',anime:lib===id,hasPrimary:false,genres:['Fantasy'],watchStatus:'unwatched'}));
 const data=(lib,s,n,mode)=>{const items=cards(lib,s,n);return {libraryId:lib,mode,startIndex:s,items,nextStartIndex:s+items.length,hasMore:s+items.length<(lib===id?160:20)}};
 const reply=x=>({ok:true,status:200,json:async()=>structuredClone(x)});
 window.fetch=async (url,options={})=>{const u=new URL(String(url),'http://mock.invalid'),path=u.pathname.replace('/MisioFlix/api','');
 if(path==='/home/shelves'){const ids=u.searchParams.get('ids').split(',');test.shelfReads.push(...ids);return reply(ids.map(lib=>data(lib,0,10,'latest')));}
 if(path==='/home/shelf'||path==='/home/collections'){const lib=path.endsWith('/collections')?'collections':u.searchParams.get('libraryId');test.shelfReads.push(lib);return reply(data(lib,Number(u.searchParams.get('startIndex')||0),Number(u.searchParams.get('limit')||10),u.searchParams.get('mode')||'latest'));}
 if(path==='/catalog/shelf-access'){const body=JSON.parse(options.body);test.grants.push(body);return reply({profile:test.uid,libraries:test.views,allowed:Object.fromEntries(Object.keys(body.groups).map(lib=>[lib,!test.deny])),languageRevision:'1',malAccount:0});}
 return base(url,options);
 };
}'''
source=(WEB/'home.js').read_text(); marker="  if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',start,{once:true});"
source=source.replace(marker,'''  window.testRail=id=>rows.get(id);window.testNext=id=>shelfNextPage(rows.get(id));
'''+marker)
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox']);page=b.new_page(viewport={'width':1528,'height':682},reduced_motion='reduce');errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
 page.set_content('<html class="misioflix-skin"><body><main id="indexPage"><section>Natywny Home</section></main></body></html>');page.add_style_tag(path=str(WEB/'theme.css'))
 page.add_style_tag(content=subprocess.check_output(['node','-e',"const a=require(process.argv[1]);process.stdout.write(a.cssFor('desktop','libraryRail',a.defaults('desktop','libraryRail')))",str(WEB/'appearance.js')],text=True))
 page.evaluate(setup,{'id':ID,'other':OTHER,'added':'d'*32,'server':SERVER,'route':'#/home','size':160});page.evaluate(extra,{'id':ID,'other':OTHER})
 for js in ['startup.js','marks.js','catalog-rules.js']:page.add_script_tag(path=str(WEB/js))
 page.add_script_tag(content=source)
 page.locator('.mf-home-content-mode-toggle').click();rail=page.locator(f'[data-mf-library="{ID}"] .mf-home-shelf-scroll');rail.locator('.mf-home-card').first.wait_for(timeout=10000)
 coll=page.locator('[data-mf-library="collections"]');coll.scroll_into_view_if_needed();coll.locator('.mf-home-card').first.wait_for(timeout=10000)
 page.evaluate('async id=>{while(testRail(id).hasMore)await testNext(id)}',ID)
 page.wait_for_function('id=>testRail(id).scroll.dataset.mfVirtualRailTotal==="160"',arg=ID)
 rail.scroll_into_view_if_needed();rail.evaluate('e=>e.scrollLeft=e.scrollWidth-e.clientWidth');page.wait_for_function('id=>testRail(id).scroll.textContent.includes("Karta 160")',arg=ID)
 saved=rail.evaluate('e=>e.scrollLeft');assert saved>1000;before=page.evaluate('test.shelfReads.length')
 page.evaluate("location.hash='#/details?id=11111111111111111111111111111111'");page.locator('#mf-home-rows').wait_for(state='detached',timeout=8000)
 t=time.monotonic();page.evaluate("location.hash='#/home'");rail.locator('.mf-home-card').first.wait_for(timeout=10000)
 page.wait_for_function('id=>testRail(id)?.scroll.textContent.includes("Karta 160")',arg=ID,timeout=8000)
 elapsed=round((time.monotonic()-t)*1000);assert abs(rail.evaluate('e=>e.scrollLeft')-saved)<50,(saved,rail.evaluate('e=>e.scrollLeft'))
 coll.scroll_into_view_if_needed();coll.locator('.mf-home-card').first.wait_for(timeout=10000)
 assert page.evaluate('test.shelfReads.length')==before,(before,page.evaluate('test.shelfReads'))
 assert page.evaluate('test.grants.some(x=>x.groups.collections)&&test.grants.some(x=>Object.keys(x.groups["'+ID+'"]||{}).length===160)')
 assert not errors,errors
 # Move to a distant rail with earlier rails outside the viewport. Snapshot
 # reserved heights must keep its vertical anchor before all earlier pages load.
 target=page.locator(f'[data-mf-library="{OTHER}"]');target.scroll_into_view_if_needed();target.locator('.mf-home-card').first.wait_for(timeout=10000)
 page.evaluate('window.scrollTo(0,document.documentElement.scrollHeight)');page.wait_for_timeout(150)
 top=target.evaluate('e=>e.getBoundingClientRect().top');y=page.evaluate('scrollY');assert y>100
 page.evaluate("location.hash='#/details?id=11111111111111111111111111111111'");page.locator('#mf-home-rows').wait_for(state='detached',timeout=8000)
 page.evaluate("window.scrollTo(0,0);location.hash='#/home'");target.locator('.mf-home-card').first.wait_for(timeout=10000);page.wait_for_timeout(200)
 restored=target.evaluate('e=>e.getBoundingClientRect().top');assert abs(restored-top)<50,(y,top,restored,page.evaluate('scrollY'))
 assert not errors,errors
 print('PASS 268 Complete: vertical anchor',round(top),'→',round(restored),'px',flush=True)
 print('PASS 268 Complete: 160 loaded cards, deep horizontal position, global collections, no repeated shelf reads, visible after',elapsed,'ms',flush=True)
 b.close()
