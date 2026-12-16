"""Real preview editor and native ornament adapter, isolated from server playback."""
from pathlib import Path
import os
from playwright.sync_api import sync_playwright
W=Path(__file__).resolve().parents[1]/'src/Jellyfin.Plugin.MisioFlix/Web'
home=(W/'home.js').read_text();home=home[:home.rindex("  if(document.readyState==='loading')")]+'''  window.MisioFlixAppearanceCard=renderCard;window.MisioFlixAppearanceToolbar=()=>shelfToolbar({label:"Podgląd",mode:"latest"}).tools;window.liveCard=makeCard;\n})();'''
client=(W/'client.js').read_text();client=client[:client.rindex("  if(document.readyState==='loading')")]+"  window.liveOverlay=attachOverlay;\n})();"
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 for w,h in [(390,844),(844,390),(768,1024),(1900,900)]:
  page=b.new_page(viewport={'width':w,'height':h});errors=[];page.on('pageerror',lambda e: errors.append(str(e)))
  page.set_content('''<html class="misioflix-skin mf-native-library-route"><body><div class="itemsContainer" style="display:grid"><div id="live" class="card" data-id="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb" data-mf-card="1" data-type="Series" data-mf-seasons="2" data-mf-episodes="24" data-mf-year="2024" data-mf-user-rating="8" data-mf-member-collection-count="3" data-mf-genres="Akcja|Fantasy|Komedia|Dramat|Magia"><div class="cardBox"><div class="cardScalable"><div class="cardPadder"></div><a class="cardImageContainer"></a></div></div></div></div></body></html>''')
  for name in ['theme.css','language-flags.css']:page.add_style_tag(path=str(W/name))
  page.evaluate('''() => {window.ApiClient={getCurrentUserId:()=> 'a'.repeat(32),accessToken:()=> 'token'};window.saved=null;window.fetch=async (url,opts)=>{if(opts.method==='POST')window.saved=JSON.parse(opts.body).appearance;return {ok:true,json:async()=>({appearance:window.saved})}};}''')
  page.add_script_tag(path=str(W/'marks.js'));page.add_script_tag(content=home);page.add_script_tag(content=client);page.evaluate("liveOverlay(document.querySelector('#live'))");page.add_script_tag(path=str(W/'appearance.js'));page.evaluate('window.MisioFlixAppearance.open()');page.wait_for_selector('.mf-ap-dialog')
  category=page.locator('.mf-ap-top select').nth(1);grid=page.locator('.mf-ap-preview-grid').first
  for cat in ['libraryRail','proposalRail','libraryPopup','proposalPopup','library']:
   category.select_option(cat)
   assert grid.locator('[data-mf-preview-card]').count()>=12
   assert grid.locator('[data-id],[data-mf-item-id],[data-mf-mal-id],[data-mf-local-id],a[href]').count()==0,(w,cat)
   assert grid.locator('.mf-language-flags-item[data-language="pl"]').count()>0
   assert grid.locator('.mf-native-overlay' if cat=='library' else '.mf-home-poster').count()>0
   assert grid.locator('.mf-native-detail-play' if cat=='library' else '.mf-home-native-play').first.evaluate('e=>e.closest("[inert]")!==null')
  native=grid.locator('.card').nth(1)
  assert native.locator('.mf-native-stats').inner_text()==page.locator('#live .mf-native-stats').inner_text()
  ratio=grid.locator('.cardScalable').first.evaluate('e=>{const r=e.getBoundingClientRect();return r.height/r.width}')
  assert abs(ratio-1.5)<.06,(w,ratio)
  page.locator('summary').get_by_text('Oznaczenia i liczniki na plakatach',exact=True).click()
  slider=page.get_by_role('slider',name='Wielkość liczników',exact=True)
  slider.evaluate('(e)=>{e.value=137;e.dispatchEvent(new Event("input",{bubbles:true}));e.dispatchEvent(new Event("change",{bubbles:true}))}')
  assert native.locator('.mf-native-stat-season').evaluate('e=>getComputedStyle(e).zoom')=='1.37'
  assert page.locator('#live .mf-native-stat-season').evaluate('e=>getComputedStyle(e).zoom')=='1'
  page.get_by_role('button',name='Moja ocena MAL',exact=True).click()
  assert grid.locator('.mf-native-stat[title="Moja ocena MAL"]').first.evaluate('e=>getComputedStyle(e).display')=='none'
  assert native.locator('.mf-native-stat[title="Moja ocena Jellyfin"]').evaluate('e=>getComputedStyle(e).display')!='none'
  category.select_option('libraryPopup');page.locator('summary').get_by_text('Okno popoutu — rozmiar i tło',exact=True).click()
  stack=page.locator('.mf-ap-preview-stack');before=stack.evaluate('e=>e.getBoundingClientRect().width');frame=page.locator('.mf-ap-preview-frame');frameBefore=frame.evaluate('e=>e.getBoundingClientRect().width')
  page.get_by_role('slider',name='Szerokość okna',exact=True).evaluate('(e)=>{e.value=75;e.dispatchEvent(new Event("input",{bubbles:true}));e.dispatchEvent(new Event("change",{bubbles:true}))}')
  after=stack.evaluate('e=>e.getBoundingClientRect().width');assert .72<after/before<.78,(w,before,after)
  assert abs(frame.evaluate('e=>e.getBoundingClientRect().width')-frameBefore)<2
  category.select_option('library');assert grid.locator('.mf-native-stat-season').first.evaluate('e=>getComputedStyle(e).zoom')=='1.37'
  assert grid.locator('.mf-native-stat[title="Moja ocena MAL"]').first.evaluate('e=>getComputedStyle(e).display')=='none'
  page.get_by_role('button',name='Zapisz',exact=True).click();page.wait_for_function("document.querySelector('.mf-ap-status').textContent.includes('Zapisano')")
  assert page.locator('#live .mf-native-stat-season').evaluate('e=>getComputedStyle(e).zoom')=='1.37'
  assert not errors,errors
  print('PASS',w,h,'all five preview categories, native ratio and labels, shared scale, hide MAL, popup width, isolation until save',flush=True)
  page.close()
 b.close()
