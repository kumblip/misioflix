"""Exercise the two real carousel loaders, rendering and horizontal window.
Network is intercepted; no real Jellyfin or claims about its response latency.
"""
from pathlib import Path
import json, os, subprocess
from playwright.sync_api import sync_playwright
ROOT=Path(__file__).resolve().parents[1]
WEB=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'
source=(WEB/'home.js').read_text()
start=source.index("  if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',start,{once:true});")
source=source[:start]+'''  homeRoot=document.querySelector('main');owner=currentToken();
const ids=n=>Array.from({length:n},(_,i)=>({id:(i+1).toString(16).padStart(32,'0'),date_added:String(n-i).padStart(6,'0')}));
window.makeTest=(proposal,n)=>{
 if(window.row)window.row.rail?.clear();homeRoot.replaceChildren();test.size=n;test.calls=[];clearRecommendationCardCache();
 const area=own('div','mf-home-rows'+(proposal?' mf-home-recommendations':''));homeRoot.appendChild(area);
 const pool=ids(n),row=proposal?recommendationShelf('Test',pool):shelfShell({id:'a'.repeat(32),name:'Test',category:'anime',href:''});
 if(proposal){row.mode='latest';row.ordered=pool;row.base=pool;row.needsLoad=true;}
 area.appendChild(row.section);window.row=row;return proposal?loadRecommendationPage(row,true):loadShelf(row,'latest',true);
};
window.nextTest=()=>shelfNextPage(row);window.resetTest=()=>row.isGenre?row.mfSwap('latest'):loadShelf(row,'latest',true);
window.filterTest=()=>updateRecommendationRow(row,ids(5));window.removeTest=()=>{row.rail?.clear();row.section.remove()};
})();'''
setup='''()=>{window.test={token:'token',calls:[],size:1000,fail:false};window.ApiClient={accessToken:()=>test.token,getCurrentUserId:()=> 'e'.repeat(32),serverId:()=> 'c'.repeat(32)};
window.fetch=async (url,options)=>{const u=new URL(String(url),'http://mock.invalid'),s=Number(u.searchParams.get('startIndex')||0),n=Number(u.searchParams.get('limit')||25),shelf=u.pathname.endsWith('/shelf');const ids=shelf?Array.from({length:Math.min(n,test.size-s)},(_,i)=>(s+i+1).toString(16).padStart(32,'0')):(u.searchParams.get('ids')||'').split(',');test.calls.push({path:u.pathname,ids,s,n});const items=ids.map(id=>({id,title:'Tytuł '+parseInt(id,16),description:'Opis testowy '.repeat(parseInt(id,16)%5+1),type:'Series',anime:true,year:2024,seasons:2,episodes:24,hasPrimary:false,genres:['Akcja'],watchStatus:'unwatched'}));const status=test.fail?502:200;test.fail=false;return {ok:status===200,status,json:async()=>shelf?{items,hasMore:s+items.length<test.size,nextStartIndex:s+items.length}:items};};location.hash='#/home';}'''
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 for view,w,h in [('desktop',1528,682),('tablet',768,1024),('phonePortrait',390,844),('phoneLandscape',844,390)]:
  page=b.new_page(viewport={'width':w,'height':h},reduced_motion='reduce');errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
  page.set_content('<html class="misioflix-skin"><body><main class="mf-home-0412"></main></body></html>');page.add_style_tag(path=str(WEB/'theme.css'))
  for cat in ['proposalRail','libraryRail']:
   css=subprocess.check_output(['node','-e',"const a=require(process.argv[1]);let [v,c]=JSON.parse(process.argv[2]);process.stdout.write(a.cssFor(v,c,a.defaults(v,c)))",str(WEB/'appearance.js'),json.dumps([view,cat])],text=True);page.add_style_tag(content=css)
  page.evaluate(setup)
  for js in ['marks.js','catalog-rules.js']:page.add_script_tag(path=str(WEB/js))
  page.add_script_tag(content=source)
  for proposal in [False,True]:
   size=1000 if view=='desktop' else 250
   page.evaluate('([proposal,size])=>makeTest(proposal,size)',[proposal,size]);rail=page.locator('.mf-home-shelf-scroll');cards=rail.locator('.mf-home-card');cards.first.wait_for()
   assert cards.count()==10,(view,proposal,cards.count())
   dim=cards.first.locator('.mf-home-poster').bounding_box();assert dim['width']>0
   page.evaluate('async()=>{while(row.hasMore)await nextTest()}')
   page.wait_for_function('row.scroll.dataset.mfVirtualRailTotal===String(test.size)')
   page.wait_for_timeout(100)
   counts=[cards.count()];assert counts[0]<96,(view,proposal,counts)
   now=cards.first.locator('.mf-home-poster').bounding_box();assert abs(dim['width']-now['width'])<1.5 and abs(dim['height']-now['height'])<1.5,(view,proposal,dim,now)
   assert cards.first.locator('.mf-home-card-title').inner_text()=='Tytuł 1'
   page.evaluate('row.scroll.scrollLeft=row.scroll.scrollWidth-row.scroll.clientWidth');page.wait_for_function('Array.from(row.scroll.querySelectorAll(".mf-home-card-title")).some(n=>n.textContent==="Tytuł "+test.size)')
   page.wait_for_timeout(80);counts.append(cards.count());assert cards.last.locator('.mf-home-card-title').inner_text()==f'Tytuł {size}'
   # return to an earlier page without refetching from the API
   requests=page.evaluate('test.calls.length');page.evaluate('row.scroll.scrollLeft=0');page.wait_for_function('row.scroll.querySelector(".mf-home-card-title").textContent==="Tytuł 1"');page.wait_for_timeout(80);counts.append(cards.count());assert page.evaluate('test.calls.length')==requests
   assert max(counts)<96,counts
   # Preserve focus on a retained off-window card.
   first=cards.first.locator('.mf-home-card-info-button');first.focus();page.evaluate('row.scroll.scrollLeft=row.scroll.scrollWidth-row.scroll.clientWidth');page.wait_for_timeout(120)
   assert page.evaluate('document.activeElement?.classList.contains("mf-home-card-info-button")'),(view,proposal,'focus lost')
   page.evaluate('document.activeElement.blur();row.scroll.scrollLeft=0');page.wait_for_timeout(120)
   # Recalculate actual track dimensions after appearance changes.
   custom_css=subprocess.check_output(['node','-e',"const a=require(process.argv[1]);let [v,c]=JSON.parse(process.argv[2]);process.stdout.write(a.cssFor(v,c,{...a.defaults(v,c),tile:60,orientation:'horizontal',gap:125}))",str(WEB/'appearance.js'),json.dumps([view,'proposalRail' if proposal else 'libraryRail'])],text=True)
   style_tag=page.add_style_tag(content=custom_css)
   page.evaluate('window.dispatchEvent(new Event("misioflix-appearance-changed"))');page.wait_for_timeout(100)
   page.evaluate('row.scroll.scrollLeft=row.scroll.scrollWidth-row.scroll.clientWidth');page.wait_for_function('Array.from(row.scroll.querySelectorAll(".mf-home-card-title")).some(n=>n.textContent==="Tytuł "+test.size)');page.wait_for_timeout(80)
   assert cards.count()<100
   if proposal:
    page.evaluate('filterTest()');assert page.evaluate('!row.scroll.dataset.mfVirtualRailTotal')
    page.evaluate('resetTest()');page.wait_for_function('!row.busy');assert cards.count()==5
   else:
    page.evaluate('resetTest()');assert cards.count()==10;assert page.evaluate('!row.scroll.dataset.mfVirtualRailTotal')
   page.evaluate('removeTest()');style_tag.evaluate('(node)=>node.remove()');assert not errors,errors
   print('PASS',view,'proposal' if proposal else 'library',size,'peak sampled',max(counts),'requests',requests,flush=True)
  if view=='desktop':
   for proposal in [False,True]:
    page.evaluate('proposal=>makeTest(proposal,160)',proposal)
    # Use real scroll events to cross the activation threshold, not direct calls.
    for _ in range(6):
     before=page.evaluate('row.offset');page.evaluate('row.scroll.scrollLeft=row.scroll.scrollWidth-row.scroll.clientWidth')
     page.wait_for_function('previous=>row.offset>previous&&!row.busy',arg=before)
    assert page.evaluate('row.offset===160&&!row.hasMore&&row.scroll.dataset.mfVirtualRailTotal==="160"')
    page.evaluate('removeTest()')
   assert not errors,errors
   print('PASS automatic paging across threshold, both carousels',flush=True)
  page.close()
 b.close()
