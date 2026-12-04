"""Exercise the shared real Home controls and pointer handlers with stub page sources."""
from pathlib import Path
from playwright.sync_api import sync_playwright
import os
ROOT=Path(__file__).resolve().parents[1]
WEB=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'
source=(WEB/'home.js').read_text()
helpers=source[source.index('  const shelfSortModes='):source.index('  // One authenticated index per Home mount.')]
script='''(() => {
const own=(tag,cls='',text)=>{const e=document.createElement(tag);e.className=cls;if(text!==undefined)e.textContent=text;return e};
const append=(e,...nodes)=>{nodes.forEach(n=>e.appendChild(n));return e};
const nativeItemsContainer=cls=>own('div',cls);
const calls=[];window.calls=calls;
async function loadShelf(row,mode,reset){calls.push(['library',mode,reset]);row.hasMore=false;}
async function loadRecommendationPage(row,reset){calls.push(['proposal',row.mode,reset]);row.hasMore=false;}
'''+helpers+'''
window.make=(kind)=>{
 const section=own('section','mf-home-shelf');document.body.replaceChildren(section);
 const row=standardShelfControls(section,own('div','mf-home-shelf-heading'),own('h2','','Test'),{label:'Test',history:kind!=='collections',mode:kind==='proposal'?'random':'latest',message:'Loading'});
 row.isGenre=kind==='proposal';row.busy=false;row.hasMore=true;
 row.scroll.style.cssText='width:100%;display:flex;overflow-x:auto;scroll-behavior:auto;scroll-snap-type:none;gap:8px;';row.scroll.replaceChildren(...Array.from({length:24},()=>{const a=own('a','card','Card');a.href='#card';a.style.cssText='display:block;flex:0 0 130px;height:80px';return a}));
 row.scroll.scrollBy=({left})=>{row.scroll.scrollLeft+=left};
 connectShelfNavigation(row.scroll,row);connectShelfSort(row,mode=>{row.mode=mode;syncShelfSort(row);calls.push(['sort',mode]);});window.row=row;calls.length=0;return row;
};window.syncBusy=busy=>setShelfSortBusy(window.row,busy);
})();'''
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 for w,h in [(390,844),(844,390),(768,1024),(1900,900)]:
  page=b.new_page(viewport={'width':w,'height':h},reduced_motion='reduce');page.set_content('<html class="misioflix-skin"><body></body></html>');page.add_script_tag(content=script)
  for kind in ['library','proposal','collections']:
   page.evaluate('(k)=>{window.make(k)}',kind)
   assert page.locator('.mf-home-actions button').count()==(4 if kind=='collections' else 6)
   assert page.locator('.mf-home-view-active').inner_text()==('Losuj ↻' if kind=='proposal' else 'Ostatnio dodane')
   page.locator('.mf-home-latest').click();assert page.locator('.mf-home-latest').get_attribute('aria-pressed')=='true'
   page.evaluate('syncBusy(true)');assert page.locator('.mf-home-latest').is_disabled();page.evaluate('syncBusy(false)')
   page.locator('.mf-home-nav').last.click();assert page.evaluate('row.scroll.scrollLeft')>0
   page.evaluate('row.scroll.scrollLeft=row.scroll.scrollWidth-row.scroll.clientWidth-180');page.wait_for_timeout(100)
   assert page.evaluate('calls.filter(x=>x[0]==="library"||x[0]==="proposal")')==[[('proposal' if kind=='proposal' else 'library'),'latest',False]]
   page.locator('.mf-home-nav').first.click();assert page.evaluate('row.scroll.scrollLeft')<page.evaluate('row.scroll.scrollWidth-row.scroll.clientWidth-180')
  page.evaluate('window.make("library");row.hasMore=false');sc=page.locator('.mf-home-shelf-scroll');bb=sc.bounding_box();x=bb['x']+min(230,bb['width']-20);y=bb['y']+30
  page.mouse.move(x,y);page.mouse.down();page.mouse.move(x-100,y,steps=6);page.mouse.up();assert page.evaluate('row.scroll.scrollLeft')>60;assert page.evaluate('location.hash')==''
  print('PASS',w,h,'shared controls, sort, pagination, arrows, drag',flush=True);page.close()
 b.close()
