"""Full own-library renderer: actual Chromium long task and mocked slow API.
Tests scheduling and resource priority, not real GPU or network throughput.
"""
from pathlib import Path
from playwright.sync_api import sync_playwright
import ast,os,subprocess
ROOT=Path(__file__).resolve().parents[1]; WEB=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'
fixture=ast.parse((ROOT/'tools/test_own_library_250_browser.py').read_text())
c={n.targets[0].id:ast.literal_eval(n.value) for n in fixture.body if isinstance(n,ast.Assign) and isinstance(n.targets[0],ast.Name) and n.targets[0].id in ('setup','style_script')}
ID='a'*32;SERVER='c'*32
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 page=b.new_page(viewport={'width':1528,'height':682});errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
 page.route('http://mock.invalid/**',lambda r:r.fulfill(status=200,content_type='image/svg+xml',body='<svg xmlns="http://www.w3.org/2000/svg" width="320" height="480"><rect width="320" height="480" fill="blue"/></svg>'))
 page.set_content('<html class="misioflix-skin"><head><base href="http://mock.invalid/"></head><body><main id="indexPage" style="height:100vh;overflow-y:auto"></main></body></html>')
 page.add_style_tag(path=str(WEB/'theme.css'));page.add_style_tag(content=subprocess.check_output(['node','-e',c['style_script'],str(WEB/'appearance.js'),'1528','682'],text=True))
 page.evaluate(c['setup'],{'id':ID,'other':'b'*32,'added':'d'*32,'server':SERVER,'route':f'#/home?mfLibrary={ID}&serverId={SERVER}','size':10000})
 page.evaluate('''()=>{const f=window.fetch;test.delayOne=false;window.fetch=async(u,o)=>{const r=await f(u,o);if(!String(u).includes('/home/library-cards?')||!r.ok)return r;if(test.delayOne){test.delayOne=false;await new Promise(r=>setTimeout(r,700));}const items=await r.json();return {...r,json:async()=>items.map(x=>({...x,hasPrimary:true}))};};}''')
 for script in ('marks.js','catalog-rules.js','home.js'):page.add_script_tag(path=str(WEB/script))
 page.locator('[data-mf-own-library-index="0"][data-mf-own-library-item]').wait_for(timeout=15000)
 page.wait_for_function('document.querySelector(".mf-own-library-grid").dataset.mfOwnPosterStarted>0',timeout=15000)
 page.wait_for_function('MisioFlixAdaptiveStats().cpuHoldMs===0&&MisioFlixAdaptiveStats().readHoldMs===0')
 assert page.evaluate('MisioFlixAdaptiveStats().observer')
 # A real browser long task, not a call to an exposed test-only setter.
 page.evaluate('''()=>{setTimeout(()=>{const start=performance.now();while(performance.now()-start<180){};},50);}''')
 page.wait_for_function('MisioFlixAdaptiveStats().cpuHoldMs>1000',timeout=8000)
 jump='''i=>{const h=document.getElementById('indexPage'),g=document.querySelector('.mf-own-library-grid'),cols=getComputedStyle(g).gridTemplateColumns.split(/\\s+/).length,n=Math.ceil(10000/cols);h.scrollTop=h.scrollTop+g.getBoundingClientRect().top-h.getBoundingClientRect().top+Math.floor(i/cols)*g.getBoundingClientRect().height/n+5;}'''
 page.evaluate('''()=>{test.before=+document.querySelector('.mf-own-library-grid').dataset.mfOwnPosterStarted;test.delayOne=true;}''');page.evaluate(jump,5000)
 page.wait_for_function('MisioFlixAdaptiveStats().slowReads>0',timeout=10000)
 page.wait_for_function('''()=>{const g=document.querySelector('.mf-own-library-grid');const cards=[...g.querySelectorAll('[data-mf-own-library-item]')];return cards.some(c=>+c.dataset.mfOwnLibraryIndex>4900&&+c.dataset.mfOwnLibraryIndex<5100)}''',timeout=10000)
 assert page.evaluate('MisioFlixAdaptiveStats().readHoldMs>0||MisioFlixAdaptiveStats().cpuHoldMs>0')
 assert page.evaluate('''()=>+document.querySelector('.mf-own-library-grid').dataset.mfOwnPosterStarted===test.before''')
 before=page.evaluate('MisioFlixAdaptiveStats()');assert before['dataConstrained']>0 or before['posterDeferred']>0,before
 # Prepared posters recover automatically after a quiet period. No change to actual card sizing/quality.
 page.wait_for_function('''()=>+document.querySelector('.mf-own-library-grid').dataset.mfOwnPosterStarted>test.before''',timeout=15000)
 assert page.evaluate('''()=>[...document.querySelectorAll('.mf-own-library-grid .mf-home-cover')].every(x=>x.getAttribute('src').endsWith('maxHeight=480&quality=84'))''')
 assert page.evaluate('document.querySelectorAll(".mf-own-library-grid .mf-home-card").length<100')
 assert not errors,errors
 print('PASS actual long task and slow API: priority cards arrive while optional poster prep deferred, automatic recovery',before,flush=True)
 b.close()
