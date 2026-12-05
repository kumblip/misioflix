"""Real Chromium canvas + click targets and production queue, synthetic DOM only."""
from pathlib import Path
from playwright.sync_api import sync_playwright
import json, os
root=Path(__file__).resolve().parents[2]
web=root/'src/Jellyfin.Plugin.MisioFlix/Web'
source=(web/'client.js').read_text()
source=source[:source.rindex("  if(document.readyState==='loading')")]+"  window.queueTest={queueMetadata,metadataCache,accountGuard,metadataPaintQueue};\n})();"
with sync_playwright() as p:
    browser=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
    page=browser.new_page()
    page.set_content('<html><body><main id="grid"></main></body></html>')
    module=(root/'experiments/card-engine/card-engine.mjs').read_text().replace('export ','')
    page.add_script_tag(content=module+'\nwindow.engine={compose,mountCard,mountVirtualGrid};')
    r=page.evaluate('''async()=>{const layout={width:160,height:240,revision:'test'};const blob=await engine.compose(layout,[{kind:'rect',x:0,y:0,width:160,height:240,color:'#123456'},{kind:'text',x:8,y:8,text:'ANIME',font:'16px sans-serif',color:'white'}]);const bitmap=await createImageBitmap(blob);const dimensions=[bitmap.width,bitmap.height];bitmap.close();const actions=[];const card=engine.mountCard(document.querySelector('#grid'),{blob,layout,zones:[{x:0,y:0,width:100,height:100,label:'Informacje',action:'info'}],label:'Test',onAction:a=>actions.push(a)});card.root.querySelector('button').click();const nodes=card.root.querySelectorAll('*').length;card.dispose();return {dimensions,nodes,actions,removed:!card.root.isConnected};}''')
    assert r=={'dimensions':[160,240],'nodes':2,'actions':['info'],'removed':True},r
    print('PASS real Canvas bitmap, accessible click, disposal:',r)
    page.evaluate("""async()=>{const c=document.querySelector('#grid');c.style.cssText='height:300px;overflow:auto;width:800px';const layout={width:100,height:90,revision:'test'};const blob=await engine.compose(layout,[{kind:'rect',x:0,y:0,width:100,height:90,color:'red'}]);window.gridEngine=engine.mountVirtualGrid(c,{models:Array.from({length:10000},(_,i)=>i),columns:5,rowHeight:100,render:async i=>({blob,layout,zones:[],label:String(i),onAction(){}})});}""")
    page.wait_for_function("document.querySelectorAll('#grid article').length===25")
    page.evaluate("document.querySelector('#grid').scrollTop=150000")
    page.wait_for_function("document.querySelectorAll('#grid article').length===35 && !!document.querySelector('#grid article[aria-label=\"7500\"]')")
    page.evaluate("gridEngine.dispose();document.querySelector('#grid').removeAttribute('style')")
    assert page.locator('#grid article').count()==0
    print('PASS virtual grid: 10,000 models, 25 then 35 mounted, jump to row 1500, disposal')
    page.add_script_tag(path=str(web/'marks.js'))
    page.add_script_tag(content="window.token='one';window.ApiClient={accessToken:()=>window.token};")
    page.add_script_tag(content=source)
    r=page.evaluate('''()=>{const q=queueTest;q.accountGuard();const grid=document.querySelector('#grid');for(let i=1;i<=100;i++){const id=i.toString(16).padStart(32,'0');const c=document.createElement('article');c.className='card';c.dataset.id=id;c.dataset.type='Series';c.innerHTML='<div class="cardBox"><div class="cardScalable"><div class="cardImageContainer"></div></div></div>';grid.append(c);q.metadataCache.set(id,{id,type:'Series',anime:false,year:2025});q.queueMetadata(c);q.queueMetadata(c);}return {pending:q.metadataPaintQueue.size,painted:grid.querySelectorAll('[data-mf-overlay-ready]').length};}''')
    assert r=={'pending':100,'painted':0},r
    page.wait_for_function("document.querySelectorAll('[data-mf-overlay-ready]').length===100")
    r=page.evaluate('''()=>{const q=queueTest;const c=document.querySelector('.card');q.queueMetadata(c);window.token='two';q.accountGuard();return {pending:q.metadataPaintQueue.size,cache:q.metadataCache.size};}''')
    assert r=={'pending':0,'cache':0},r
    print('PASS real production metadata queue: 100 cards, duplicate coalescing, asynchronous painting, account invalidation')
    browser.close()
