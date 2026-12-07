"""Integrated DOM reuse test; mock catalogue/API, not real Jellyfin or image transfer."""
from pathlib import Path
from playwright.sync_api import sync_playwright
import ast,os,subprocess
ROOT=Path(__file__).resolve().parents[1]
WEB=Path(os.environ.get('MF_TEST_WEB',ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'))
fixture=ast.parse((ROOT/'tools/test_own_library_250_browser.py').read_text())
constants={node.targets[0].id:ast.literal_eval(node.value) for node in fixture.body if isinstance(node,ast.Assign) and isinstance(node.targets[0],ast.Name) and node.targets[0].id in ('setup','style_script')}
ID='a'*32;OTHER='b'*32;NEW='d'*32;SERVER='c'*32
with sync_playwright() as p:
  browser=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
  page=browser.new_page(viewport={'width':1528,'height':682})
  errors=[];page.on('pageerror',lambda e: errors.append(str(e)))
  page.set_content('<html class="misioflix-skin"><body><main id="indexPage" style="height:100vh;overflow-y:auto"></main></body></html>')
  page.add_style_tag(path=str(WEB/'theme.css'))
  page.add_style_tag(content=subprocess.check_output(['node','-e',constants['style_script'],str(WEB/'appearance.js'),'1528','682'],text=True))
  page.evaluate(constants['setup'],{'id':ID,'other':OTHER,'added':NEW,'server':SERVER,'route':f'#/home?mfLibrary={ID}&serverId={SERVER}','size':10000})
  page.evaluate('''()=>{test.renders=0;window.MisioFlixDiagnosticSession={start:n=>{if(n==='home.renderCard')test.renders++;return ()=>{};}};}''')
  for script in ('marks.js','catalog-rules.js','home.js','language-flags.js','local-watch.js'):page.add_script_tag(path=str(WEB/script))
  card=page.locator('[data-mf-own-library-index="0"][data-mf-own-library-item]')
  card.wait_for(timeout=15000);card.locator('.mf-language-flags').wait_for(timeout=10000)
  page.wait_for_function('document.querySelector(`[data-mf-own-library-index="0"] .mf-home-poster`)?.getAttribute("data-mf-round-count")==="2"')
  page.wait_for_timeout(500)
  page.evaluate('''()=>{test.first=document.querySelector('[data-mf-own-library-index="0"]');test.flag=test.first.querySelector('.mf-language-flags');test.savedRenders=test.renders;document.getElementById('indexPage').scrollTop=2200;}''')
  page.wait_for_function('!test.first.isConnected && document.querySelectorAll(".mf-own-library-grid .mf-home-card").length>=18')
  page.wait_for_timeout(600)
  page.evaluate('document.getElementById("indexPage").scrollTop=0');card.wait_for(timeout=10000)
  page.wait_for_timeout(600)
  state=page.evaluate('''()=>{const grid=document.querySelector('.mf-own-library-grid'),first=grid.querySelector('[data-mf-own-library-index="0"]');return {same:first===test.first,sameFlag:first.querySelector('.mf-language-flags')===test.flag,round:first.querySelector('.mf-home-poster').dataset.mfRoundCount,reused:Number(grid.dataset.mfOwnLibraryReuse),pool:Number(grid.dataset.mfOwnLibraryRecycled),mounted:grid.querySelectorAll('.mf-home-card').length,renders:test.renders};}''')
  print('REUSE',state,flush=True)
  if 'MF_TEST_WEB' not in os.environ:
    assert state['same'] and state['sameFlag'] and state['round']=='2' and state['reused']>0 and state['pool']<=48 and state['mounted']<100,state
    # A revision / appearance event invalidates the detached pool, not active DOM.
    page.evaluate('document.getElementById("indexPage").scrollTop=2200');page.wait_for_function('!test.first.isConnected')
    page.evaluate('dispatchEvent(new Event("misioflix-appearance-changed"))')
    page.wait_for_function('document.querySelector(".mf-own-library-grid").dataset.mfOwnLibraryRecycled==="0"')
    page.evaluate('document.getElementById("indexPage").scrollTop=0');card.wait_for(timeout=10000)
    assert page.evaluate('document.querySelector(\'[data-mf-own-library-index="0"]\')!==test.first')
    assert card.locator('.mf-home-card-title').inner_text()=='Tytuł 1'
    card.locator('.mf-home-card-info-button').click();page.wait_for_function('!!document.querySelector(".mf-home-card-info-active")')
    print('PASS reuse invalidation and card info control',flush=True)
  assert not errors,errors
  browser.close()
