"""Synthetic origin, actual module Worker/IndexedDB if available. No production parity claim."""
from pathlib import Path
from playwright.sync_api import sync_playwright
import os,json,subprocess
root=Path(__file__).resolve().parents[1];exp=root/'experiments/card-engine';web=root/'src/Jellyfin.Plugin.MisioFlix/Web'
contexts=json.loads(subprocess.check_output(['node','-e',"const a=require(process.argv[1]);const out=[];for(const view of ['phonePortrait','phoneLandscape','tablet','desktop'])for(const category of ['libraryRail','libraryPopup','proposalRail','proposalPopup','library']){const settings=a.defaults(view,category);out.push({view,category,ready:true,settings,geometry:a.dimensions(view,category,settings),dpr:1.25})}console.log(JSON.stringify(out))",str(web/'appearance.js')],text=True))
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox']);page=b.new_page();errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
 # A routed synthetic HTTP origin, no access to external web or real Jellyfin.
 def route(r):
  name=r.request.url.rsplit('/',1)[-1];file=exp/name
  if name.endswith('.mjs') and file.is_file():r.fulfill(status=200,content_type='text/javascript',body=file.read_text())
  elif name=='':r.fulfill(status=200,content_type='text/html',body='<html><body></body></html>')
  else:r.fulfill(status=404,body='not found')
 page.route('http://mf-lab.invalid/**',route)
 page.goto('http://mf-lab.invalid/')
 page.evaluate('''async contexts=>{window.contexts=contexts;window.R=await import('./runtime.mjs');window.A=await import('./appearance-bound.mjs');}''',contexts)
 result=page.evaluate('''async()=>{const disk=new R.PersistentBitmapCache({name:'mf-lab260-test'});let context=contexts[0],authorization=0,allowed=true,revision='r1';let runtime;const lab=new A.AppearanceBoundLab({context:()=>context,authorize:async id=>{authorization++;return allowed?{scope:'test-server/user',model:{id,revision},commands:[{kind:'rect',x:0,y:0,width:160,height:240,color:'#123456'}]}:null;},persistent:disk,runtimeFactory:o=>runtime=new R.CardRuntime(o)});const opts={width:160,height:240,themeRevision:'t1',fontRevision:'f1'};const a=await lab.prepare('id',context.category,opts);const img=await createImageBitmap(a.blob),dims=[img.width,img.height];img.close();let worker=!!runtime.compositor.worker;await lab.prepare('id',context.category,opts);const stats=runtime.stats;context=contexts[1];await lab.prepare('id',context.category,opts);const changed=runtime.stats.rendered;await lab.dispose();await disk.close();return {dims,worker,stats,changed,authorization};}''')
 assert result['dims']==[200,300] and result['worker'] and result['changed']==2 and result['stats']['ram']==1 and result['authorization']==6 and result['stats']['cacheErrors']==0,result
 print('PASS actual module Worker, PNG dimensions, RAM reuse, distinct surface',result,flush=True)
 page.reload()
 result=page.evaluate('''async contexts=>{const R=await import('./runtime.mjs'),A=await import('./appearance-bound.mjs'),disk=new R.PersistentBitmapCache({name:'mf-lab260-test'});let runtime,c=contexts[0],allowed=true,calls=0;const lab=new A.AppearanceBoundLab({context:()=>c,authorize:async id=>{calls++;return allowed?{scope:'test-server/user',model:{id,revision:'r1'},commands:[{kind:'rect',x:0,y:0,width:160,height:240,color:'#123456'}]}:null},persistent:disk,runtimeFactory:o=>runtime=new R.CardRuntime(o)});const opts={width:160,height:240,themeRevision:'t1',fontRevision:'f1'};await lab.prepare('id',c.category,opts);allowed=false;let denied=false;try{await lab.prepare('id',c.category,opts)}catch{denied=true}const result={stats:runtime.stats,denied,calls};await lab.dispose({purge:true});await disk.close();return result;}''',contexts)
 assert result['stats']['disk']==1 and result['stats']['rendered']==0 and result['denied'] and result['calls']==3,result
 print('PASS real IndexedDB reuse across reload and denied authorization',result,flush=True)
 assert not errors,errors;b.close()
