"""Reproducible mock-API scroll stress; compares the previous Web tree if supplied."""
from pathlib import Path
import ast, os, subprocess
from playwright.sync_api import sync_playwright
root=Path(__file__).resolve().parents[1]
web=root/'src/Jellyfin.Plugin.MisioFlix/Web'
fixture=ast.parse((root/'tools/test_own_library_250_browser.py').read_text())
constants={node.targets[0].id:ast.literal_eval(node.value) for node in fixture.body if isinstance(node,ast.Assign) and isinstance(node.targets[0],ast.Name) and node.targets[0].id in ('setup','style_script')}
ID='a'*32;OTHER='b'*32;NEW='d'*32;SERVER='c'*32
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 trees=[Path(os.environ['MF_PREVIOUS_WEB']),web] if os.environ.get('MF_PREVIOUS_WEB') else [web]
 for tree in trees:
  page=b.new_page(viewport={'width':1528,'height':682});errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
  page.set_content('<html class="misioflix-skin"><body><main id="indexPage" style="height:100vh;overflow-y:auto"></main></body></html>')
  page.add_style_tag(path=str(tree/'theme.css'))
  page.add_style_tag(content=subprocess.check_output(['node','-e',constants['style_script'],str(tree/'appearance.js'),'1528','682'],text=True))
  page.evaluate(constants['setup'],{'id':ID,'other':OTHER,'added':NEW,'server':SERVER,'route':f'#/home?mfLibrary={ID}&serverId={SERVER}','size':603})
  page.evaluate(r'''()=>{const original=window.fetch;test.started=0;test.done=0;test.active=0;test.maxConcurrent=0;test.aborted=0;
    window.fetch=async(url,options={})=>{if(!String(url).includes('/home/library-cards?'))return original(url,options);
      test.started++;test.active++;test.maxConcurrent=Math.max(test.active,test.maxConcurrent);
      try{await new Promise((resolve,reject)=>{const s=options.signal;if(s?.aborted){reject(new DOMException('Aborted','AbortError'));return;}
        const abort=()=>{clearTimeout(timer);reject(new DOMException('Aborted','AbortError'));};const timer=setTimeout(()=>{s?.removeEventListener('abort',abort);resolve();},150);s?.addEventListener('abort',abort,{once:true});});
        const r=await original(url,options);if(r.ok)test.done++;return r;
      }catch(e){if(e.name==='AbortError')test.aborted++;throw e;}finally{test.active--;}};}''')
  for name in ('marks.js','catalog-rules.js','client.js','home.js'):page.add_script_tag(path=str(tree/name))
  page.locator('[data-mf-own-library-index="0"][data-mf-own-library-item]').wait_for(timeout=15000)
  page.wait_for_timeout(850)
  # Same rapid jumps and direction reversals; stable target must finish.
  page.evaluate('''async()=>{const h=document.getElementById('indexPage'),g=document.querySelector('.mf-own-library-grid'),step=g.querySelector('.mf-home-card').getBoundingClientRect().height+12;
    for(const n of [6,12,18,24,30,36,42,38,34,30,26,22,18,14,10,6,0,20,40,60,80,40,10,0]){h.scrollTop=step*n;await new Promise(r=>setTimeout(r,36));}
    h.scrollTop=h.scrollHeight;
  }''')
  page.locator('[data-mf-own-library-index="602"][data-mf-own-library-item]').wait_for(timeout=15000)
  page.wait_for_timeout(1300)
  state=page.evaluate('''()=>({started:test.started,done:test.done,aborted:test.aborted,active:test.active,maxConcurrent:test.maxConcurrent,work:MisioFlixWindowWorkStats(),mounted:document.querySelectorAll('.mf-own-library-grid .mf-home-card').length})''')
  assert state['maxConcurrent']<=1 and state['active']==0 and state['mounted']<100 and not errors,(state,errors)
  if tree==web:
   w=state['work'];assert w['cancelVisibleNear']+w['cancelVisibleFar']==w['canceled'],w
   assert w['cancelForeground']+w['cancelSpeculative']==w['canceled']+w['scopeCanceled'],w
  print('PASS',tree,state,flush=True)
  page.close()
 b.close()
