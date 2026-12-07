"""Exercise the injected flags script with real Chromium, mocked authenticated API.
Set MF_TEST_WEB to the previous Web directory to obtain a comparative baseline.
No live server or actual network speed is inferred from this fixture.
"""
from pathlib import Path
from playwright.sync_api import sync_playwright
import os
ROOT=Path(__file__).resolve().parents[1]
WEB=Path(os.environ.get('MF_TEST_WEB',ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'))
BASELINE='MF_TEST_WEB' in os.environ
with sync_playwright() as p:
  browser=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
  page=browser.new_page(viewport={'width':1200,'height':800})
  errors=[];page.on('pageerror',lambda e: errors.append(str(e)))
  page.set_content('''<main class="mf-own-library-root"><div id="cards" style="display:grid;grid-template-columns:repeat(12,60px)"></div></main>''')
  page.evaluate('''()=>{
    window.test={calls:[],scans:0,revision:'1',token:'a',hold:false};
    window.ApiClient={accessToken:()=>test.token};
    window.MisioFlixDiagnosticSession={start:n=>{if(n==='language-flags.scan')test.scans++;return ()=>{};}};
    window.addTestCard=i=>{const card=document.createElement('article');card.className='mf-home-card';const poster=document.createElement('a');poster.className='mf-home-poster';poster.style.cssText='display:block;width:60px;height:60px';poster.dataset.mfLanguageId=i.toString(16).padStart(32,'0');card.append(poster);document.getElementById('cards').append(card);};
    for(let i=1;i<=24;i++)addTestCard(i);
    window.fetch=async(url,options)=>{const ids=new URL(url,'http://mock.invalid').searchParams.get('ids').split(',');const revision=test.revision,token=test.token;test.calls.push({ids,revision,token});if(test.hold){await new Promise(r=>test.release=r);test.hold=false;}
      if(ids.length>12)return {ok:false,status:400};
      return {ok:true,headers:{get:()=>revision},json:async()=>ids.map(id=>({id,pl:revision==='1'?'audio':'both',en:'subtitles'}))};};
  }''')
  page.add_script_tag(path=str(WEB/'marks.js'));page.add_script_tag(path=str(WEB/'language-flags.js'))
  page.wait_for_function('document.querySelectorAll(".mf-language-flags").length===24',timeout=12000)
  page.wait_for_timeout(450)
  cold=page.evaluate('test.calls.map(x=>x.ids.length)')
  print('cold 24 cards, batches:',cold,'scans:',page.evaluate('test.scans'),flush=True)
  if not BASELINE: assert cold==[12,12],cold
  # Repeated unrelated layout and badge DOM mutations should not rescan own-library posters.
  page.evaluate('test.scans=0')
  for _ in range(5):
    page.evaluate('()=>{const span=document.createElement("span");document.querySelector(".mf-home-poster").append(span);span.remove();}')
    page.wait_for_timeout(60)
  scans=page.evaluate('test.scans');print('unrelated mutation scans:',scans,flush=True)
  if not BASELINE: assert scans==0,scans
  # Externally announced revision while an earlier response is pending: the old
  # result must never overwrite new badges. Also tests new card discovery.
  page.evaluate('test.hold=true;addTestCard(25)')
  page.wait_for_function('typeof test.release==="function"')
  page.evaluate('''()=>{test.revision='2';dispatchEvent(new CustomEvent('misioflix-language-index-revision',{detail:{revision:'2'}}));test.release();}''')
  page.wait_for_function('document.querySelectorAll(".mf-language-flags").length===25 && [...document.querySelectorAll(".mf-language-flags-item[data-language=pl]")].every(x=>x.getAttribute("data-mode")==="both" || x.title.includes("audio")&&x.title.includes("napisy"))',timeout=15000)
  print('PASS index revision, newly mounted card and in-flight stale response',flush=True)
  assert not errors,errors
  browser.close()
