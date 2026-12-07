"""Integrated virtual library: bilateral data prefetch under mock API delays.
No claim of a real network throughput benchmark or bitmap pre-rendering.
"""
from pathlib import Path
from playwright.sync_api import sync_playwright
import ast,os,subprocess
ROOT=Path(__file__).resolve().parents[1]
WEB=Path(os.environ.get('MF_TEST_WEB',ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'))
fixture=ast.parse((ROOT/'tools/test_own_library_250_browser.py').read_text())
constants={node.targets[0].id:ast.literal_eval(node.value) for node in fixture.body if isinstance(node,ast.Assign) and isinstance(node.targets[0],ast.Name) and node.targets[0].id in ('setup','style_script')}
ID='a'*32;OTHER='b'*32;NEW='d'*32;SERVER='c'*32
coverage=r'''()=>{
 const host=document.getElementById('indexPage'),grid=document.querySelector('.mf-own-library-grid');
 const rect=host.getBoundingClientRect(),cols=getComputedStyle(grid).gridTemplateColumns.split(/\s+/).length;
 const visible=[...grid.querySelectorAll('[data-mf-own-library-index]')].filter(n=>{const r=n.getBoundingClientRect();return r.bottom>rect.top+host.clientTop&&r.top<Math.min(innerHeight,rect.top+host.clientHeight);});
 if(!visible.length||visible.some(n=>!n.dataset.mfOwnLibraryItem))return null;
 const first=Math.floor(+visible[0].dataset.mfOwnLibraryIndex/cols),last=Math.floor(+visible.at(-1).dataset.mfOwnLibraryIndex/cols);
 const ids=new Set(test.done.flatMap(x=>x));const a=Math.max(0,first-3)*cols,b=Math.min(10000,(last+4)*cols);
 const missing=[];for(let i=a;i<b;i++)if(!ids.has((i+1).toString(16).padStart(32,'0')))missing.push(i);
 return {first,last,cols,a,b,missing,active:grid.querySelectorAll('.mf-home-card').length,requests:test.started.length,maxConcurrent:test.maxConcurrent};
}'''
with sync_playwright() as p:
  browser=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
  for delay,height in ((25,682),(150,390),(750,682)):
    page=browser.new_page(viewport={'width':1528,'height':height})
    errors=[];page.on('pageerror',lambda e: errors.append(str(e)))
    page.set_content('<html class="misioflix-skin"><body><main id="indexPage" style="height:100vh;overflow-y:auto"></main></body></html>')
    page.add_style_tag(path=str(WEB/'theme.css'))
    page.add_style_tag(content=subprocess.check_output(['node','-e',constants['style_script'],str(WEB/'appearance.js'),'1528',str(height)],text=True))
    page.evaluate(constants['setup'],{'id':ID,'other':OTHER,'added':NEW,'server':SERVER,'route':f'#/home?mfLibrary={ID}&serverId={SERVER}','size':10000})
    page.evaluate(r'''delay=>{const original=window.fetch;test.started=[];test.done=[];test.active=0;test.maxConcurrent=0;test.aborted=0;
      window.fetch=async(url,options={})=>{if(!String(url).includes('/home/library-cards?'))return original(url,options);
      const ids=new URL(String(url),'http://mock.invalid').searchParams.get('ids').split(',');test.started.push(ids);test.active++;test.maxConcurrent=Math.max(test.active,test.maxConcurrent);
      try{await new Promise((resolve,reject)=>{const signal=options.signal;if(signal?.aborted){reject(new DOMException('Aborted','AbortError'));return;}
        const abort=()=>{clearTimeout(timer);reject(new DOMException('Aborted','AbortError'));};const timer=setTimeout(()=>{signal?.removeEventListener('abort',abort);resolve();},delay);signal?.addEventListener('abort',abort,{once:true});});
        const result=await original(url,options);if(result.ok)test.done.push(ids);return result;
      }catch(e){if(e.name==='AbortError')test.aborted++;throw e;}finally{test.active--;}};}''',delay)
    for script in ('marks.js','catalog-rules.js','home.js'):page.add_script_tag(path=str(WEB/script))
    page.locator('[data-mf-own-library-index="0"][data-mf-own-library-item]').wait_for(timeout=15000)
    page.evaluate(r'''()=>{const h=document.getElementById('indexPage'),g=document.querySelector('.mf-own-library-grid'),s=getComputedStyle(g),cols=s.gridTemplateColumns.split(/\s+/).length,n=Math.ceil(10000/cols),row=Math.floor(n/2)+1;h.scrollTop=h.scrollTop+g.getBoundingClientRect().top-h.getBoundingClientRect().top+row*g.getBoundingClientRect().height/n+5;}''')
    page.wait_for_function(f'()=>{{const x=({coverage})();return x&&x.first>100&&x.missing.length===0}}',timeout=20000)
    state=page.evaluate(coverage)
    assert state['active']<100 and state['maxConcurrent']<=1,state
    # Reverse direction repeatedly within the prepared rows. No placeholders
    # should enter the viewport (sample after the next animation frame).
    page.evaluate('''()=>{test.homeY=document.getElementById('indexPage').scrollTop;test.step=document.querySelector('.mf-own-library-grid .mf-home-card').getBoundingClientRect().height*.75;}''')
    for step in (1,-1,1,-1,0):
      page.evaluate('n=>{document.getElementById("indexPage").scrollTop=test.homeY+n*test.step;}',step)
      page.wait_for_timeout(65)
      assert page.evaluate(coverage) is not None, (delay,step)
    assert not errors,errors
    print('PASS delay',delay,'ms; height',height,'three rows on both sides',state,'rapid reversals without visible placeholders; aborted',page.evaluate('test.aborted'),flush=True)
    page.close()
  browser.close()
