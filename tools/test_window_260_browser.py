"""Actual home + appearance; mock API, real Chromium layout, no live server benchmark."""
from pathlib import Path
import ast,os
from playwright.sync_api import sync_playwright
root=Path(__file__).resolve().parents[1];web=root/'src/Jellyfin.Plugin.MisioFlix/Web';fixture=ast.parse((root/'tools/test_own_library_250_browser.py').read_text());setup=next(ast.literal_eval(n.value) for n in fixture.body if isinstance(n,ast.Assign) and isinstance(n.targets[0],ast.Name) and n.targets[0].id=='setup')
ID='a'*32;OTHER='b'*32;NEW='d'*32;SERVER='c'*32
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox']);page=b.new_page(viewport={'width':1528,'height':682});errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
 page.set_content('<html class="misioflix-skin"><body><main id="indexPage" style="height:100vh;overflow-y:auto"></main></body></html>');page.add_style_tag(path=str(web/'theme.css'));page.add_style_tag(path=str(web/'language-flags.css'))
 page.evaluate(setup,{'id':ID,'other':OTHER,'added':NEW,'server':SERVER,'route':f'#/home?mfLibrary={ID}&serverId={SERVER}','size':603})
 page.evaluate('''()=>{const f=fetch,id='a'.repeat(32);test.preference={templates:[{id,name:'Test',views:{desktop:{library:{tile:125,orientation:'horizontal',roundMode:'rewatch'},libraryRail:{tile:80},proposalRail:{tile:90},libraryPopup:{tile:110},proposalPopup:{tile:120}},phonePortrait:{library:{tile:85,showdescription:false}}}}],active:{desktop:id,phonePortrait:id}};window.fetch=async(u,o={})=>{if(String(u).includes('/home/preferences'))return {ok:true,status:200,json:async()=>({appearance:test.preference,pins:[],genres:[],libraries:null,genreOrder:[]})};return f(u,o);};}''')
 for name in ('catalog-rules.js','marks.js','client.js','home.js','appearance.js','mal.js','local-watch.js','language-flags.js'):page.add_script_tag(path=str(web/name))
 card=page.locator('.mf-own-library-grid .mf-home-card').first;card.wait_for(timeout=15000)
 page.wait_for_function('MisioFlixAppearance.renderContext("library").ready')
 page.wait_for_function('Math.abs(document.querySelector(".mf-own-library-grid .mf-home-card").getBoundingClientRect().width-378)<2')
 result=page.evaluate('''()=>({settings:['libraryRail','proposalRail','libraryPopup','proposalPopup','library'].map(c=>MisioFlixAppearance.renderContext(c).settings.tile),ratio:getComputedStyle(document.querySelector('.mf-own-library-grid .mf-home-poster')).aspectRatio})''')
 assert result=={'settings':[80,90,110,120,125],'ratio':'16 / 9'},result
 # Change device class while keeping template; layout must remeasure in place.
 page.set_viewport_size({'width':390,'height':844});page.wait_for_function('MisioFlixAppearance.renderContext("library").ready&&MisioFlixAppearance.renderContext("library").view==="phonePortrait"')
 page.wait_for_function('getComputedStyle(document.querySelector(".mf-own-library-grid .mf-home-poster")).aspectRatio==="2 / 3"')
 assert page.evaluate('MisioFlixAppearance.renderContext("library").settings.tile')==85
 page.evaluate('''()=>{const h=document.getElementById('indexPage');h.scrollTop=h.scrollHeight;}''');page.locator('[data-mf-own-library-index="602"][data-mf-own-library-item]').wait_for(timeout=15000)
 page.evaluate('document.getElementById("indexPage").scrollTop=0');page.locator('[data-mf-own-library-index="0"][data-mf-own-library-item]').wait_for(timeout=15000)
 stats=page.evaluate('({window:MisioFlixWindowWorkStats(),client:MisioFlixClientScanStats(),mal:MisioFlixMalPaintStats()})');assert stats['window']['completed']>0 and stats['window']['observerHeights']>0 and stats['client']['ownedBatchesSkipped']>0,stats
 # Account transitions must not report the old settings as ready.
 assert page.evaluate('()=>{test.token="new-token";test.uid="f".repeat(32);return !MisioFlixAppearance.renderContext("library").ready}')
 assert not errors,errors;print('PASS independent five surface settings, template, orientation/DPR-safe window, device change, last/first item, account readiness',result,stats,flush=True);b.close()
