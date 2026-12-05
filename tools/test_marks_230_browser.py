"""Optional Chromium integration test with real renderers, mocked authenticated API."""
from pathlib import Path
import os
from playwright.sync_api import sync_playwright
W=Path(__file__).resolve().parents[1]/'src/Jellyfin.Plugin.MisioFlix/Web'
# Do not mount Jellyfin itself: expose its real rendering functions in a fixture.
home=(W/'home.js').read_text();home=home[:home.rindex("  if(document.readyState==='loading')")]+"  window.MisioFlixAppearanceCard=renderCard;window.MisioFlixAppearanceToolbar=()=>shelfToolbar({label:\"Podgląd\",mode:\"latest\"}).tools;window.testPoster=makePoster;\n})();"
client=(W/'client.js').read_text();client=client[:client.rindex("  if(document.readyState==='loading')")]+"  window.testOverlay=attachOverlay;\n})();"
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 for w,h in [(390,844),(844,390),(768,1024),(1900,900)]:
  page=b.new_page(viewport={'width':w,'height':h});errors=[];page.on('pageerror',lambda e: errors.append(str(e)))
  page.set_content('''<html class="misioflix-skin mf-native-library-route"><body><div class="mf-home-0412"><section class="mf-home-shelf" data-mf-library="lib"><div id="rail" class="mf-home-shelf-scroll mf-native-play-container"></div></section></div><div class="itemsContainer"><div id="native" class="card" data-id="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb" data-mf-card="1" data-type="Series" data-mf-seasons="2" data-mf-episodes="24" data-mf-year="2024" data-mf-user-rating="8" data-mf-member-collection-count="3"><div class="cardScalable"><a class="cardImageContainer"></a></div></div></div></body></html>''')
  for f in ['theme.css','language-flags.css']:page.add_style_tag(path=str(W/f))
  page.evaluate('''() => {window.ApiClient={getCurrentUserId:()=> 'a'.repeat(32),accessToken:()=> 'token'};window.fetch=async (url,opts)=>({ok:true,headers:{get:()=>null},json:async()=>url.includes('language-flags?')?['b','c'].map(x=>({id:x.repeat(32),pl:'both',en:'subtitles'})):{appearance:null}});}''')
  page.add_script_tag(path=str(W/'marks.js'));page.add_script_tag(content=home);page.add_script_tag(content=client)
  page.evaluate('''() => {const card=MisioFlixAppearanceCard({id:'c'.repeat(32),type:'Series',title:'Test',year:2024,seasons:2,episodes:24,userRating:8,memberCollectionCount:3,genres:[]});document.querySelector('#rail').append(card);testOverlay(document.querySelector('#native'));}''')
  page.add_script_tag(path=str(W/'appearance.js'));page.add_script_tag(path=str(W/'language-flags.js'))
  page.evaluate('window.MisioFlixAppearance.open()');page.wait_for_selector('.mf-ap-dialog')
  assert page.locator('#mf-appearance-preview .mf-home-mal-score').count()>=1
  assert page.locator('#mf-appearance-preview .mf-home-stat[title="Moja ocena Jellyfin"]').count()>=1
  assert page.locator('#mf-appearance-preview .mf-language-flags-item[data-language="pl"]').count()>=1
  assert page.locator('#mf-appearance-preview .mf-language-flags-item[data-mode="both"]').count()>=1
  data=page.evaluate('''() => {const sel=['#rail .mf-home-paw','#native .mf-paw','#mf-appearance-preview .mf-mal-rating-paw'];return sel.map(x=>{const p=document.querySelector(x);const path=p.querySelector('path')||document.getElementById('mf-shared-paw-shape-v248').querySelector('path');return {path:path.getAttribute('d'),length:path.getTotalLength(),color:p.style.color,children:p.children.length}})}''')
  assert len({x['path'] for x in data})==1 and all(x['length']>0 for x in data),data
  assert data[0]['color']==data[1]['color'] and all(x['children']==1 for x in data),data
  assert page.locator('#rail .mf-home-member-collection').text_content()=='3📦'
  assert page.locator('#native .mf-native-collection-member').text_content()=='3📦'
  page.evaluate('''window.dispatchEvent(new CustomEvent('misioflix-language-index-revision',{detail:{revision:'123'}}))''')
  page.wait_for_timeout(120)
  assert page.locator('#mf-appearance-preview [data-mf-preview-flags]').count()>=3
  assert not errors,errors
  print(f'PASS {w}x{h}: common SVG/colours, actual Home/native counts, preview MAL/Jellyfin/flags survive revision',flush=True);page.close()
 b.close()
