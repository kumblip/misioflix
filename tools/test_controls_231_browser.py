"""Optional real-renderer Chromium smoke test. No server or real playback."""
from pathlib import Path
import os
from playwright.sync_api import sync_playwright
W=Path(__file__).resolve().parents[1]/'src/Jellyfin.Plugin.MisioFlix/Web'
home=(W/'home.js').read_text();home=home[:home.rindex("  if(document.readyState==='loading')")]+"  window.MisioFlixAppearanceCard=makeCard;window.testWatchlist=makeWatchlistCard;window.testResume=resumeTile;\n})();"
client=(W/'client.js').read_text();client=client[:client.rindex("  if(document.readyState==='loading')")]+"  window.testNative=card=>{attachOverlay(card);attachDescription(card,'Przykładowy opis');makeNativeLibraryInfo(card);decorateDetailPlay(card);};\n})();"
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 for w,h in [(390,844),(844,390),(768,1024),(1900,900)]:
  page=b.new_page(viewport={'width':w,'height':h});errors=[];page.on('pageerror',lambda e: errors.append(str(e)))
  page.set_content('''<html class="misioflix-skin mf-native-library-route"><body><div class="mf-home-0412"><section class="mf-home-shelf" data-mf-library="lib"><div id="rail" class="mf-home-shelf-scroll mf-native-play-container"></div></section><section class="mf-home-resume-shelf"><div id="resume" class="mf-home-resume-items mf-native-play-container"></div></section><div id="watchlist"></div></div><div class="itemsContainer"><div id="native" class="card" data-id="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb" data-mf-card="1" data-type="Series" data-mf-genres="Akcja|Dokumentalny" data-mf-year="2024"><div class="cardBox"><div class="cardScalable" style="width:140px;height:210px"><a class="cardImageContainer"></a><button class="itemAction" data-action="resume"></button></div><div class="cardText-first">Serial</div></div></div></div></body></html>''')
  for f in ['theme.css','language-flags.css']:page.add_style_tag(path=str(W/f))
  page.evaluate('''() => {location.hash='/mixed?parentId='+ 'd'.repeat(32);window.ApiClient={getCurrentUserId:()=> 'a'.repeat(32),accessToken:()=> 'token',serverId:()=> 'e'.repeat(32)};window.fetch=async()=>({ok:true,json:async()=>({appearance:null})});}''')
  page.add_script_tag(path=str(W/'marks.js'));page.add_script_tag(content=home);page.add_script_tag(content=client)
  page.evaluate('''() => {const item={id:'c'.repeat(32),serverId:'e'.repeat(32),type:'Series',title:'Test',year:2024,genres:['Akcja','Dokumentalny'],description:'Przykładowy opis'};document.querySelector('#rail').append(MisioFlixAppearanceCard(item));document.querySelector('#watchlist').append(testWatchlist(item));document.querySelector('#resume').append(testResume({item,resumeId:'f'.repeat(32),resumeType:'Episode',season:1,episode:2,positionTicks:123}));testNative(document.querySelector('#native'));}''')
  for sel in ['#rail .mf-home-native-play','#native .mf-native-detail-play','#watchlist .mf-home-native-play','#resume .mf-home-native-play']:
   assert page.locator(sel+' .play_arrow').count()==1,sel
   assert page.locator(sel).get_attribute('data-action')=='resume',sel
  assert page.locator('#resume .mf-home-native-play').evaluate('e=>getComputedStyle(e).display')=='none'
  assert page.locator('#resume .mf-home-resume-info').get_attribute('href').endswith('c'*32) or 'c'*32 in page.locator('#resume .mf-home-resume-info').get_attribute('href')
  assert page.locator('#rail .mf-home-card-info-button').count()==1
  assert page.locator('#native .mf-native-info-button').count()==1
  assert page.locator('#rail .mf-home-genre').all_text_contents()==page.locator('#native .mf-native-genre').all_text_contents()==['Akcja','Dokumentalny']
  assert page.locator('#watchlist .mf-home-genres').count()==0
  assert page.locator('#watchlist .mf-home-watchlist-genres').text_content()=='akcja · dokumentalny'
  assert page.locator('#native .mf-native-description').text_content()==page.locator('#rail .mf-home-card-desc').text_content()
  page.add_script_tag(path=str(W/'appearance.js'));page.evaluate('window.MisioFlixAppearance.open()');page.wait_for_selector('.mf-ap-dialog')
  preview=page.locator('#mf-appearance-preview .mf-home-native-play').first
  assert preview.locator('.play_arrow').count()==1 and preview.get_attribute('data-action') is None
  assert not errors,errors
  print(f'PASS {w}x{h}: Home/native Play, resume link and hidden Play, watchlist variant, genres, descriptions, inert preview',flush=True);page.close()
 b.close()
