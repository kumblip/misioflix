"""Visual audit of the EXPERIMENTAL subset; differences are expected, never enable replacement."""
from pathlib import Path
from playwright.sync_api import sync_playwright
from PIL import Image,ImageChops
import os,subprocess,json,base64,io
root=Path(__file__).resolve().parents[1];exp=root/'experiments/card-engine';web=root/'src/Jellyfin.Plugin.MisioFlix/Web'
engine=(exp/'card-engine.mjs').read_text().replace('export ','');worker=(exp/'worker.mjs').read_text().replace("import {compose} from './card-engine.mjs';",'');runtime=(exp/'runtime.mjs').read_text().replace("import {cacheKey,BitmapCache,compose} from './card-engine.mjs';",'').replace('export ','').replace("new URL('./worker.mjs',import.meta.url)","window.testWorkerUrl").replace("type='module'","type='classic'");lab=(exp/'appearance-bound.mjs').read_text().replace("import {CardRuntime} from './runtime.mjs';",'').replace('export ','')
home=(web/'home.js').read_text();home=home[:home.rindex("  if(document.readyState==='loading')")]+"  window.MisioFlixAppearanceCard=renderCard;\n})();"
poster=Image.new('RGB',(180,270));poster.putdata([(x*255//179,y*255//269,120) for y in range(270) for x in range(180)]);bio=io.BytesIO();poster.save(bio,format='PNG');uri='data:image/png;base64,'+base64.b64encode(bio.getvalue()).decode()
views=[('phonePortrait',390,844),('phoneLandscape',844,390),('tablet',768,1024),('desktop',1528,682)];cats=['libraryRail','proposalRail','libraryPopup','proposalPopup','library']
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox']);results=[]
 for view,w,h in views:
  page=b.new_page(viewport={'width':w,'height':h},device_scale_factor=1);page.set_content('<html class="misioflix-skin"><body><div id="fixture"></div><style id="testcss"></style></body></html>');page.add_style_tag(path=str(web/'theme.css'));page.add_style_tag(path=str(web/'language-flags.css'))
  page.add_script_tag(path=str(web/'marks.js'));page.add_script_tag(path=str(web/'catalog-rules.js'));page.add_script_tag(content=home);page.add_script_tag(content=engine+'\n'+runtime+'\n'+lab+'\nwindow.R={WorkerCompositor,captureStaticCandidate};');page.evaluate('code=>window.testWorkerUrl=URL.createObjectURL(new Blob([code],{type:"text/javascript"}))',engine+'\n'+worker)
  for cat in cats:
   css=subprocess.check_output(['node','-e',"const a=require(process.argv[1]),v=process.argv[2],c=process.argv[3];const s={...a.defaults(v,c),tile:115,orientation:v==='phonePortrait'?'vertical':'horizontal',showdescription:false,frame:130};process.stdout.write(a.cssFor(v,c,s,false,c==='library'))",str(web/'appearance.js'),view,cat],text=True)
   if cat=='library':markup='<div class="mf-own-library-root"><div class="mf-own-library-grid" id="target"></div></div>'
   elif cat.endswith('Rail'):markup='<div class="mf-home-0412" id="mf-home-0412"><section class="mf-home-shelf '+('mf-home-genre-shelf' if cat=='proposalRail' else '')+'" '+('data-mf-library="test"' if cat=='libraryRail' else '')+'><div id="target" class="mf-home-shelf-scroll mf-native-play-container"></div></section></div>'
   else:markup='<section class="mf-home-recommendation-dialog" aria-label="'+('Przefiltrowana biblioteka: Test' if cat=='libraryPopup' else 'Wszystkie propozycje: Test')+'"><div id="target" class="mf-home-recommendation-grid"></div></section>'
   page.evaluate('''({css,markup,uri})=>{document.querySelector('#testcss').textContent=css;document.querySelector('#fixture').innerHTML=markup;const c=MisioFlixAppearanceCard({id:'a'.repeat(32),serverId:'b'.repeat(32),title:'Tytuł próbny',anime:true,type:'Series',year:2024,seasons:3,episodes:25,malRating:8,genres:['Akcja','Fantasy'],description:'Opis testowy',previewImage:uri,flags:{pl:'both',en:'subtitles'},roundState:'watched',full:2,rewatch:1},true);document.querySelector('#target').append(c);window.card=c;}''',{'css':css,'markup':markup,'uri':uri})
   page.wait_for_function('card.querySelector("img")?.complete&&card.querySelector("img").naturalWidth>0')
   ref=Image.open(io.BytesIO(page.locator('#target .mf-home-card').screenshot(animations='disabled'))).convert('RGB')
   candidate=page.evaluate('''async()=>{const scene=R.captureStaticCandidate(card),w=new R.WorkerCompositor();let messages=0;w.worker?.addEventListener('message',()=>messages++);const blob=await w.render({width:scene.width,height:scene.height,revision:'audit'},scene.commands,{dpr:1});const bytes=Array.from(new Uint8Array(await blob.arrayBuffer()));w.dispose();return {bytes,unsupported:scene.unsupported,messages,commands:scene.commands.length};}''')
   im=Image.open(io.BytesIO(bytes(candidate['bytes']))).convert('RGB');assert candidate['messages']==1 and candidate['commands']>=2 and candidate['unsupported'],candidate.keys()
   # Different fractional raster bounds are also a parity failure; compare overlap for diagnostic only.
   cw,ch=min(ref.width,im.width),min(ref.height,im.height);diff=ImageChops.difference(ref.crop((0,0,cw,ch)),im.crop((0,0,cw,ch)));different=sum(1 for v in diff.getdata() if v!=(0,0,0));assert different>0
   results.append((view,cat,round(different/(cw*ch)*100,1)))
  page.close()
 print('AUDIT: 20 real HTML reference contexts, experimental PNGs produced by actual Worker; exact parity NOT achieved',results,flush=True);b.close()
