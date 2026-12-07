"""Actual browser image nodes with intercepted image responses and mock authenticated API."""
from pathlib import Path
from playwright.sync_api import sync_playwright
import ast,os,subprocess
ROOT=Path(__file__).resolve().parents[1]; WEB=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'
fixture=ast.parse((ROOT/'tools/test_own_library_250_browser.py').read_text())
c={n.targets[0].id:ast.literal_eval(n.value) for n in fixture.body if isinstance(n,ast.Assign) and isinstance(n.targets[0],ast.Name) and n.targets[0].id in ('setup','style_script')}
ID='a'*32;OTHER='b'*32;NEW='d'*32;SERVER='c'*32
with sync_playwright() as p:
  b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
  page=b.new_page(viewport={'width':1528,'height':682});errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
  page.route('http://mock.invalid/**',lambda r:r.fulfill(status=200,content_type='image/svg+xml',body='<svg xmlns="http://www.w3.org/2000/svg" width="320" height="480"><rect width="320" height="480" fill="blue"/></svg>'))
  page.set_content('<html class="misioflix-skin"><head><base href="http://mock.invalid/"></head><body><main id="indexPage" style="height:100vh;overflow-y:auto"></main></body></html>')
  page.add_style_tag(path=str(WEB/'theme.css'));page.add_style_tag(content=subprocess.check_output(['node','-e',c['style_script'],str(WEB/'appearance.js'),'1528','682'],text=True))
  page.evaluate(c['setup'],{'id':ID,'other':OTHER,'added':NEW,'server':SERVER,'route':f'#/home?mfLibrary={ID}&serverId={SERVER}','size':10000})
  page.evaluate('''()=>{const f=window.fetch;window.fetch=async(u,o)=>{const r=await f(u,o);if(!String(u).includes('/home/library-cards?')||!r.ok)return r;const items=await r.json();return {...r,json:async()=>items.map(x=>({...x,hasPrimary:true}))};};test.warmed=[];const d=Object.getOwnPropertyDescriptor(HTMLImageElement.prototype,'src');Object.defineProperty(HTMLImageElement.prototype,'src',{...d,set(v){if(this.fetchPriority==='low')test.warmed.push({node:this,url:v});return d.set.call(this,v);}});}''')
  for script in ('marks.js','catalog-rules.js','home.js'):page.add_script_tag(path=str(WEB/script))
  page.locator('[data-mf-own-library-index="0"][data-mf-own-library-item]').wait_for(timeout=15000)
  page.wait_for_function('test.warmed.some(x=>x.node.complete&&x.node.naturalWidth>0)',timeout=12000)
  page.wait_for_timeout(800)
  state=page.evaluate('''()=>{const g=document.querySelector('.mf-own-library-grid');const x=test.warmed.find(x=>x.node.complete&&x.node.naturalWidth>0);test.target=x;return {warm:+g.dataset.mfOwnPosterWarm,started:+g.dataset.mfOwnPosterStarted,active:g.querySelectorAll('.mf-home-card').length,detached:!x.node.isConnected,quality:x.url.endsWith('maxHeight=480&quality=84'),id:x.url.split('/')[2]};}''')
  assert 0<state['warm']<=12 and state['active']<100 and state['detached'] and state['quality'],state
  page.evaluate('''()=>{const g=document.querySelector('.mf-own-library-grid'),h=document.getElementById('indexPage'),cols=getComputedStyle(g).gridTemplateColumns.split(/\\s+/).length,i=parseInt(test.target.url.split('/')[2],16)-1,row=Math.floor(i/cols);h.scrollTop=h.scrollTop+g.getBoundingClientRect().top-h.getBoundingClientRect().top+row*g.getBoundingClientRect().height/Math.ceil(10000/cols)+5;}''')
  page.wait_for_function('test.target.node.isConnected',timeout=8000)
  assert page.evaluate('''()=>+document.querySelector('.mf-own-library-grid').dataset.mfOwnPosterReuse>0&&test.target.node.naturalWidth===320''')
  print('PASS poster node reused, same URL and quality, bounded pool',state,flush=True)
  page.evaluate('''()=>{Object.defineProperty(navigator,'connection',{value:{saveData:true},configurable:true});dispatchEvent(new Event('misioflix-appearance-changed'));}''')
  page.wait_for_function('document.querySelector(".mf-own-library-grid").dataset.mfOwnPosterWarm==="0"')
  started=page.evaluate('test.warmed.length');page.wait_for_timeout(1000);assert page.evaluate('test.warmed.length')==started
  assert not errors,errors
  print('PASS appearance invalidation and saveData suppression',flush=True);b.close()
