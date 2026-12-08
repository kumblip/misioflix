"""Full Home entry point in Chromium, simulated Jellyfin API (not a NAS benchmark)."""
from pathlib import Path
import ast, os
from playwright.sync_api import sync_playwright
ROOT=Path(__file__).resolve().parents[1]; WEB=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'
fixture=ast.parse((ROOT/'tools/test_own_library_250_browser.py').read_text())
setup=next(ast.literal_eval(n.value) for n in fixture.body if isinstance(n,ast.Assign) and any(isinstance(t,ast.Name) and t.id=='setup' for t in n.targets))
ID='a'*32;OTHER='b'*32;SERVER='c'*32
extra=r'''mode=>{
 const base=window.fetch;test.initial=[];const rows=Array.from({length:40},(_,i)=>({id:(i+1).toString(16).padStart(32,'0'),type:'Movie',anime:false,title:'Film '+(i+1),genres:['Fantasy'],library_ids:[test.views[1].id],date_added:String(40-i),year:'2024',pl_audio:true,en_subtitles:true}));
 const response=x=>({ok:true,status:200,json:async()=>structuredClone(x)});
 const list={[rows[0].id]:'2026-12-01T10:00:00Z'};
 window.fetch=async (url,options={})=>{const u=new URL(String(url),'http://mock.invalid'),path=u.pathname.replace('/MisioFlix/api','');
  if(path==='/home/preferences')return response({pins:[],genres:mode==='none'?[]:['Fantasy'],libraries:null,genreOrder:[]});
  if(path==='/catalog'&&u.searchParams.get('light')==='true'){
   test.initial.push(u.searchParams.get('includeWatchlist')==='true'?'combined':'catalog');
   await new Promise(r=>setTimeout(r,mode==='warm'?1400:150));
   return response({items:rows,genres:{anime:[],media:['Fantasy']},languageRevision:'1',...(mode==='old'?{}:{watchlist:list})});
  }
  if(path==='/home/watchlist/ready'){test.initial.push('ready');return response(mode==='warm'?{ready:true,items:list}:{ready:false});}
  if(path==='/home/watchlist'){test.initial.push('watchlist');return response(list);}
  if(path==='/home/recommendation-cards'){const ids=u.searchParams.get('ids').split(',');return response(rows.filter(r=>ids.includes(r.id)).map(r=>({...r,description:'Opis',hasPrimary:false,watchStatus:'unwatched'})));}
  return base(url,options);
 };
}'''
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 for mode in ('cold','none','old','warm'):
  page=b.new_page(viewport={'width':1528,'height':682});errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
  page.set_content('<html class="misioflix-skin"><body><main id="indexPage"><section>Natywny Home</section></main></body></html>');page.add_style_tag(path=str(WEB/'theme.css'))
  page.evaluate(setup,{'id':ID,'other':OTHER,'added':'d'*32,'server':SERVER,'route':'#/home','size':120});page.evaluate(extra,mode)
  for js in ['startup.js','marks.js','catalog-rules.js','home.js']:page.add_script_tag(path=str(WEB/js))
  page.locator('.mf-home-watchlist-shelf').wait_for(state='visible',timeout=8000)
  if mode=='warm':assert page.locator('#mf-home-recommendations .mf-home-card').count()==0,'watchlist waited for slow catalogue'
  if mode!='none':page.locator('#mf-home-recommendations .mf-home-card').first.wait_for(timeout=8000)
  page.wait_for_timeout(300)
  expected={'cold':['combined','ready'],'none':['watchlist'],'old':['combined','ready','watchlist'],'warm':['combined','ready']}[mode]
  assert page.evaluate('test.initial')==expected,(mode,page.evaluate('test.initial'))
  assert not errors,errors
  print('PASS full Home entry:',mode,expected,flush=True);page.close()
 b.close()
