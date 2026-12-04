"""Exercise production modal shell, pagination and native-feed primitives in Chromium.
Uses synthetic authorized rows, not a running Jellyfin server."""
from pathlib import Path
import os
from playwright.sync_api import sync_playwright
ROOT=Path(__file__).resolve().parents[1]
WEB=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'
source=(WEB/'home.js').read_text()
def cut(a,b):
    i=source.index(a);return source[i:source.index(b,i+len(a))]
helpers=cut('  function createListingShell(','  function catalogGenres(')
listing=cut('  function openRecommendationListing(','  function recommendationShelf(')
script='''(() => {
const own=(tag,cls='',text)=>{const e=document.createElement(tag);e.className=cls;if(text!==undefined)e.textContent=text;return e};
const append=(e,...nodes)=>{nodes.forEach(n=>e.appendChild(n));return e};
const nativeItemsContainer=cls=>own('div',cls+' mf-native-play-container');
const homeRoot=document.querySelector('main'),epoch=1,isCurrent=x=>x===epoch,compactId=x=>x;
let activeSearch=null,searchModal=null,hold=false,fail=false,release=null;
const closeCardInfo=()=>{},customSortLabel=x=>x;
const makeCard=item=>{const e=own('article','mf-home-card',item.id);e.dataset.id=item.id;e.style.minHeight='120px';return e};
const historyCard=makeCard;
let calls=[];
async function recommendationCards(ids,alive){calls.push(ids.slice());if(fail){fail=false;throw Error('test');}if(hold){await new Promise(r=>release=r);}return ids.map(id=>({id}));}
'''+helpers+listing+'''
window.openTest=(isLibrary,count,mode='latest')=>{document.querySelector('#opener').focus();calls=[];openRecommendationListing({genre:'Przykład',isLibrary,mode,ordered:Array.from({length:count},(_,i)=>({id:String(i)}))});};
window.testApi={get calls(){return calls},get active(){return !!activeSearch},hold(v){hold=v},fail(){fail=true},release(){release?.()},close:closeSearch};
window.shellTest=(name)=>{closeSearch();const opener=document.querySelector('#opener');opener.focus();const {overlay,dialog,header,main,close}=createListingShell(name);main.append(own('p','','Treść'));mountListing({overlay,opener},close);};
})();'''
with sync_playwright() as p:
    browser=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
    for w,h in [(390,844),(844,390),(768,1024),(1900,900)]:
        page=browser.new_page(viewport={'width':w,'height':h})
        page.set_content('<html class="misioflix-skin"><body><main><button id="opener">Otwórz</button></main></body></html>')
        page.add_style_tag(content=(WEB/'theme.css').read_text())
        # Avoid immediate intersection on wide screens; explicit scroll tests below.
        page.add_style_tag(content='.mf-home-search-modal-main{max-height:240px!important;overflow-y:auto!important}.mf-home-recommendation-grid{display:block!important}.mf-home-card{height:120px!important;width:100%!important}')
        page.add_script_tag(path=str(WEB/'marks.js'));page.add_script_tag(content=script)
        for lib in [True,False]:
            page.evaluate('(v)=>openTest(v,53)',lib)
            grid=page.locator('.mf-home-recommendation-grid');cards=grid.locator('.mf-home-card')
            cards.nth(23).wait_for();assert cards.count()==24
            assert page.locator('[role=dialog]').get_attribute('aria-label')==('Przefiltrowana biblioteka: ' if lib else 'Wszystkie propozycje: ')+'Przykład'
            page.locator('.mf-home-search-modal-main').evaluate('(e)=>{e.scrollTop=e.scrollHeight;e.dispatchEvent(new Event("scroll"));}')
            cards.nth(47).wait_for();assert cards.count()==48
            page.locator('.mf-home-search-modal-main').evaluate('(e)=>{e.scrollTop=e.scrollHeight;e.dispatchEvent(new Event("scroll"));}')
            cards.nth(52).wait_for();assert cards.count()==53
            assert page.evaluate('testApi.calls.map(a=>a.length)')==[24,24,5]
            assert page.evaluate('Array.from(document.querySelectorAll(".mf-home-card"),e=>e.dataset.id)')==list(map(str,range(53)))
            page.locator('.mf-home-search-close').click();assert page.locator('.mf-home-search-overlay').count()==0
            assert page.evaluate('document.activeElement.id')=='opener'
        # Retry after failed request; same offset, no skip.
        page.evaluate('testApi.fail();openTest(true,25)')
        page.get_by_text('Spróbuj ponownie',exact=True).wait_for();page.get_by_text('Spróbuj ponownie',exact=True).click()
        page.locator('.mf-home-card').nth(23).wait_for();assert page.evaluate('testApi.calls[0][0]===testApi.calls[1][0]')
        page.evaluate('testApi.close()')
        # Delayed response after closing cannot paint another dialog.
        page.evaluate('testApi.hold(true);openTest(true,25);testApi.close();shellTest("Historia oglądania");testApi.release();testApi.hold(false)')
        page.wait_for_timeout(80);assert page.locator('.mf-home-card').count()==0
        assert page.locator('[role=dialog]').get_attribute('aria-label')=='Historia oglądania'
        page.locator('.mf-home-search-overlay').evaluate('(e)=>e.click()');assert page.locator('.mf-home-search-overlay').count()==0
        # Native library shares the observer and end calculation, keeping its own route/request guards.
        assert page.evaluate('MisioFlixMarks.nearFeedEnd({scrollHeight:1000,scrollTop:300,clientHeight:400},300)')
        assert not page.evaluate('MisioFlixMarks.nearFeedEnd({scrollHeight:1000,scrollTop:299,clientHeight:400},300)')
        assert page.evaluate('''() => new Promise(resolve=>{const el=document.createElement('div');document.body.appendChild(el);const obs=MisioFlixMarks.observeFeed(el,()=>{obs.disconnect();el.remove();resolve(true)},{root:null});})''')
        print('PASS',w,h,'library/proposal, 24+24+5, retry, close, stale response, shared observer',flush=True)
        page.close()
    browser.close()
