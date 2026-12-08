"""Isolated actual window/FrameBatch/shared poster code, real Chromium DOM, mocked cards.
Not a Jellyfin integration test. Optional MF_PREVIOUS_WEB points to a 262 Web tree.
"""
from pathlib import Path
import os, json
from playwright.sync_api import sync_playwright
root=Path(__file__).resolve().parents[1]
web=root/'src/Jellyfin.Plugin.MisioFlix/Web'
def extract(text,a,b):
 return text[text.index(a):text.index(b,text.index(a)+len(a))]
def run(browser,tree,new):
 page=browser.new_page(viewport={'width':1000,'height':660});errs=[];page.on('pageerror',lambda e:errs.append(str(e)))
 page.set_content('''<style>body{margin:0}#scroll{height:620px;overflow-y:auto}#grid{display:grid;grid-template-columns:repeat(7,minmax(0,1fr));gap:10px}.mf-own-library-spacer{grid-column:1/-1}.card{height:250px;overflow:hidden}.mf-home-cover{width:40px;height:60px}</style><div id="scroll"><div id="grid"></div></div><button id="more" hidden></button><span id="status"></span>''')
 home=(tree/'home.js').read_text();client=(web/'client.js').read_text()
 code=extract(client,'  if(!window.MisioFlixFrameBatch','  // One observer for body-wide')
 code+='''\n(()=>{let owner='token-a',ident='server/profile-a/token-a',pressureUntil=0,cardInfoOpener=null,live=true;
 const adaptiveMetrics=new Proxy({}, {get:(t,k)=>t[k]??0});const adaptiveObserver=true;
 const adaptiveDelay=()=>Math.max(0,pressureUntil-Date.now());const adaptiveNoteCpu=()=>{};
 const registryIdentity=()=>ident,currentToken=()=>owner,compactId=x=>String(x||''),validId=x=>/^[a-f0-9]{32}$/.test(x);
 const own=(tag,cls)=>{let n=document.createElement(tag);n.className=cls||'';return n;};
 const imageFor=dto=>'data:image/svg+xml,'+encodeURIComponent('<svg xmlns="http://www.w3.org/2000/svg" width="40" height="60"><rect width="40" height="60" fill="navy"/><!--'+dto.id+'--></svg>');
 const rows=Array.from({length:603},(_,i)=>({id:(i+1).toString(16).padStart(32,'0')}));let requests=0,active=0,maxActive=0,rendered=0,denied=0;
 '''+extract(home,'  const sharedPosters=new Map()','  function ensureHomeCollectionPreviewObserver()')+extract(home,'  let retainedFilterCards=0;','  const ownLibraryPositions=new Map();')+'''
 const grid=document.getElementById('grid'),scroll=document.getElementById('scroll');
 const render=(dto,prepared)=>{rendered++;let n=own('article','card');n.dataset.profile=dto.profile;n.textContent=dto.id;const url=imageFor(dto),img=prepared||takeSharedPoster(url)||own('img','mf-home-cover');if(!img.getAttribute('src'))img.src=url;trackPoster(img,url);n.append(img);return n;};
 const fetchBatch=(ids,signal)=>{requests++;active++;maxActive=Math.max(maxActive,active);return new Promise((resolve,reject)=>{let done=false;const finish=()=>{if(done)return;done=true;active--;signal.removeEventListener('abort',abort);};const timer=setTimeout(()=>{finish();resolve(ids.map(id=>({id,hasPrimary:true,profile:ident})));},40);const abort=()=>{clearTimeout(timer);finish();reject(Error('aborted'));};signal.addEventListener('abort',abort,{once:true});if(signal.aborted)abort();});};
 const win=ownLibraryWindow(grid,document.getElementById('more'),document.getElementById('status'),()=>live,fetchBatch,()=>denied++,{render});win.reset(rows);
 const state=()=>({rendered,requests,active,maxActive,denied,mounted:grid.querySelectorAll('.card').length,visible:[...grid.querySelectorAll('[data-mf-own-library-index]')].filter(n=>{const r=n.getBoundingClientRect();return r.bottom>0&&r.top<620;}).map(n=>({index:Number(n.dataset.mfOwnLibraryIndex),card:n.classList.contains('card')})),poster:sharedPosterStats(),adaptive:{...adaptiveMetrics},height:scroll.scrollHeight,work:{...windowWork260}});
 window.harness={state,pressure(ms){pressureUntil=Date.now()+ms;},jump(row){scroll.scrollTop=260*row;},clear(){window.dispatchEvent(new Event('misioflix-personal-rating-changed'));},switchProfile(){live=false;ident='server/profile-b/token-b';owner='token-b';win.dispose();return sharedPosterStats();},dispose(){win.dispose();}};
 })();'''
 page.add_script_tag(content=code)
 page.wait_for_function("document.querySelector('[data-mf-own-library-index=\"0\"][data-mf-own-library-item]')")
 page.wait_for_timeout(500)
 # Populate nearby data; jump past the card pool and return several times.
 for row in (0,6,12,18,24,18,12,6,0):
  page.evaluate('(r)=>harness.jump(r)',row);page.wait_for_timeout(125)
 page.wait_for_timeout(450)
 pre=page.evaluate('harness.state()')
 page.evaluate('harness.pressure(2500)')
 for row in (2,4,6,8,10,8,6,4,2,0):
  page.evaluate('(r)=>harness.jump(r)',row);page.wait_for_timeout(65)
 page.wait_for_timeout(300)
 mid=page.evaluate('harness.state()')
 assert mid['visible'] and all(x['card'] for x in mid['visible']),mid
 page.wait_for_timeout(2300)
 restored=page.evaluate('harness.state()')
 assert restored['visible'] and all(x['card'] for x in restored['visible']),restored
 assert restored['maxActive']<=1 and not restored['denied'] and not errs,(restored,errs)
 if new:
  assert restored['mounted']>=mid['mounted'],(mid,restored)
 # Pool invalidation should preserve authorized detached images, not private card DOM.
 page.evaluate('harness.jump(12)');page.wait_for_timeout(500)
 before=page.evaluate('harness.state()');page.evaluate('harness.clear()');after=page.evaluate('harness.state()')
 if new:assert after['poster']['offers']>before['poster']['offers'],(before,after)
 # Session change must invalidate image cache; no old account image survives.
 switched=page.evaluate('harness.switchProfile()');assert switched['size']==0,switched
 result={'pressureRenderDelta':mid['rendered']-pre['rendered'],'pressureMounted':mid['mounted'],'restoredMounted':restored['mounted'],'maxConcurrent':restored['maxActive'],'pressureDeferred':mid['adaptive'].get('overscanMountDeferred',0),'posterOffersBefore':before['poster']['offers'],'posterOffersAfter':after['poster']['offers'],'height':restored['height']}
 page.close();return result
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 if os.environ.get('MF_PREVIOUS_WEB'):
  print('262 isolated',json.dumps(run(b,Path(os.environ['MF_PREVIOUS_WEB']),False)),flush=True)
 print('263 isolated',json.dumps(run(b,web,True)),flush=True);b.close()
