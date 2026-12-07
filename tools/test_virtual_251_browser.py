"""Check the virtual row estimate and direction-aware idle fetch in Chromium."""
from pathlib import Path
from playwright.sync_api import sync_playwright
import ast,json,os,subprocess,math
ROOT=Path(__file__).resolve().parents[1]
WEB=Path(os.environ.get('MF_TEST_WEB',ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'))
BASELINE='MF_TEST_WEB' in os.environ
# Use the same synthetic catalogue and auth mocks as the previous integration test.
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
  for script in ('marks.js','catalog-rules.js','home.js'):page.add_script_tag(path=str(WEB/script))
  page.wait_for_function('document.querySelectorAll(".mf-own-library-grid > .mf-home-card").length>=24')
  page.wait_for_timeout(650)
  metric=page.evaluate('''()=>{const grid=document.querySelector('.mf-own-library-grid'),s=getComputedStyle(grid),cols=s.gridTemplateColumns.split(/\\s+/).length,gap=parseFloat(s.rowGap)||0;const top=grid.firstElementChild,bottom=grid.lastElementChild,card=grid.querySelector('.mf-home-card');const nodes=[...grid.querySelectorAll('[data-mf-own-library-index]')];const last=+nodes.at(-1).dataset.mfOwnLibraryIndex;const unknown=Math.ceil(10000/cols)-Math.ceil((last+1)/cols);const estimate=(parseFloat(bottom.style.height)+gap)/unknown-gap;return {cols,estimate,actual:card.getBoundingClientRect().height,unknown};}''')
  print('row estimate:',metric,flush=True)
  if not BASELINE: assert abs(metric['estimate']-metric['actual'])<2,metric
  page.evaluate('document.getElementById("indexPage").scrollTop=document.getElementById("indexPage").scrollHeight')
  page.locator('[data-mf-own-library-index="9999"][data-mf-own-library-item]').wait_for(timeout=15000)
  page.wait_for_timeout(700)
  # Scroll upwards into a wholly uncached region and allow foreground and idle requests.
  page.evaluate('''()=>{const host=document.getElementById('indexPage');host.scrollTop-=host.clientHeight*12;}''')
  page.wait_for_timeout(1300)
  state=page.evaluate('''()=>{const grid=document.querySelector('.mf-own-library-grid'),indices=[...grid.querySelectorAll('[data-mf-own-library-index]')].map(x=>+x.dataset.mfOwnLibraryIndex);return {first:Math.min(...indices),last:Math.max(...indices),requests:test.calls.filter(c=>c.path==='/home/library-cards').map(c=>Math.floor((parseInt(c.ids.split(',')[0],16)-1)/24))};}''')
  prior=math.floor(state['first']/24)-1
  after=math.floor(state['last']/24)+1
  print('upwards window:',state,'prior page:',prior,'following page:',after,flush=True)
  if not BASELINE: assert prior in state['requests'],state
  assert not errors,errors
  browser.close()
