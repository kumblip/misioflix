"""Warm own-library return: actual home.js, simulated authenticated API."""
from pathlib import Path
import ast, os, time
from playwright.sync_api import sync_playwright
ROOT=Path(__file__).resolve().parents[1]; WEB=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'
setup=next(ast.literal_eval(n.value) for n in ast.parse((ROOT/'tools/test_own_library_250_browser.py').read_text()).body if isinstance(n,ast.Assign) and any(isinstance(t,ast.Name) and t.id=='setup' for t in n.targets))
ID='a'*32;OTHER='b'*32;SERVER='c'*32;route=f'#/home?mfLibrary={ID}&serverId={SERVER}'
extra=r'''()=>{
 const base=fetch,hash='a'.repeat(64);test.views.forEach(v=>{v.catalogSync=true;v.startupCatalog=true;});
 const rows=Array.from({length:120},(_,i)=>({id:(i+1).toString(16).padStart(32,'0'),type:i%2?'Movie':'Series',title:'Tytuł '+(i+1),anime:true,genres:['Fantasy'],search_titles:[],date_added:String(i),year:'2024',pl_audio:true,en_subtitles:true}));
 test.sync=0;test.access=0;test.holdSync=false;
 const reply=(x,status=200)=>({ok:status===200,status,json:async()=>structuredClone(x)});
 window.fetch=async (url,options={})=>{const path=new URL(String(url),'http://mock.invalid').pathname.replace('/MisioFlix/api','');
  if(path==='/catalog/sync'){test.sync++;const input=JSON.parse(options.body);if(test.holdSync)await new Promise(r=>test.release=r);if(test.deny)return reply({},403);const changed=rows.filter(x=>input.known[x.id]!==hash);return reply(changed.length?{count:rows.length,versions:rows.map(x=>({id:x.id,hash:input.known[x.id]===hash?null:hash})),changed,languageRevision:'1'}:{count:rows.length,unchanged:true,versions:[],changed:[],languageRevision:'1'});}
  if(path==='/catalog/access'){test.access++;const input=JSON.parse(options.body);await new Promise(r=>setTimeout(r,60));return reply({profile:test.uid,allowed:!test.deny,libraries:test.views,languageRevision:'1',malAccount:0,newRoots:!!test.newRoot});}
  return base(url,options);
 };
}'''
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 page=b.new_page(viewport={'width':1528,'height':682});errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
 page.set_content('<html class="misioflix-skin"><body><main id="indexPage"><section>Natywny Home</section></main></body></html>');page.add_style_tag(path=str(WEB/'theme.css'))
 page.evaluate(setup,{'id':ID,'other':OTHER,'added':'d'*32,'server':SERVER,'route':route,'size':120});page.evaluate(extra)
 for js in ['startup.js','marks.js','catalog-rules.js','home.js']:page.add_script_tag(path=str(WEB/js))
 cards=page.locator('.mf-own-library-grid .mf-home-card');cards.first.wait_for(timeout=8000)
 assert page.evaluate('test.sync')==1
 def leave():
  page.evaluate("location.hash='#/home'");page.locator('#mf-home-recommendations').wait_for(state='attached',timeout=8000)
 def back():
  t=time.monotonic();page.evaluate('(r)=>location.hash=r',route);cards.first.wait_for(timeout=8000);return round((time.monotonic()-t)*1000)
 page.wait_for_timeout(600);before=page.evaluate('test.calls.filter(c=>c.path==="/home/library-cards").length')
 leave();elapsed=back();assert page.evaluate('test.access')==1;assert page.evaluate('test.sync')==1
 assert page.evaluate('test.calls.filter(c=>c.path==="/home/library-cards").length')==before, 'warm visible window re-requested cached cards'
 print('PASS 268: warm library first card',elapsed,'ms, no full catalogue sync or repeated card read',flush=True)
 leave();page.evaluate('test.newRoot=true;test.holdSync=true');elapsed=back();page.wait_for_function('typeof test.release==="function"',timeout=8000);assert cards.first.is_visible();page.evaluate('test.release()')
 print('PASS 268: warm library first card',elapsed,'ms, before delayed full reconciliation',flush=True)
 assert not errors,errors
 b.close()
