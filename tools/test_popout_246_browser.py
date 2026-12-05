"""Large popout regression: actual stylesheet + generated appearance rules, no Jellyfin backend."""
from pathlib import Path
import subprocess,json,os
from playwright.sync_api import sync_playwright
WEB=Path(__file__).resolve().parents[1]/'src/Jellyfin.Plugin.MisioFlix/Web'
CARD='<article class="mf-home-card mf-home-genre-card mf-native-play-card"><div class="mf-home-play-poster-wrap"><a class="mf-home-poster"><span class="mf-home-kind">ANIME</span></a><button class="mf-home-native-play">Play</button></div><div class="mf-home-card-body"><div class="mf-home-card-title-row"><a class="mf-home-card-title">Tytuł</a><button class="mf-home-card-info-button">i</button></div></div></article>'
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 for view,w,h in [('desktop',1823,758),('tablet',768,1024),('phonePortrait',390,844),('phoneLandscape',844,390)]:
  page=b.new_page(viewport={'width':w,'height':h})
  for cat,label in [('proposalPopup','Wszystkie propozycje: Akcja'),('libraryPopup','Przefiltrowana biblioteka: Anime PL')]:
   page.set_content(f'<html class="misioflix-skin"><body><div class="mf-home-search-overlay"><section class="mf-home-search-dialog mf-home-recommendation-dialog" aria-label="{label}"><header class="mf-home-search-modal-header">Akcja</header><main class="mf-home-search-modal-main"><p class="mf-home-search-summary">Wyniki</p><div class="mf-home-search-grid mf-home-recommendation-grid mf-native-play-container">{CARD*300}</div><p class="mf-home-search-status">Koniec listy</p></main></section></div></body></html>')
   page.add_style_tag(path=str(WEB/'theme.css'))
   css=subprocess.check_output(['node','-e',"const a=require(process.argv[1]);let [v,c]=JSON.parse(process.argv[2]);process.stdout.write(a.cssFor(v,c,a.defaults(v,c)))",str(WEB/'appearance.js'),json.dumps([view,cat])],text=True)
   page.add_style_tag(content=css)
   result=page.evaluate('''() => {const grid=document.querySelector('.mf-home-recommendation-grid'),scroller=grid.parentElement, cards=[...grid.children],rects=cards.map(c=>c.getBoundingClientRect());let overlap=0;for(let i=1;i<rects.length;i++){let a=rects[i];for(let j=0;j<i;j++){let b=rects[j];if(Math.abs(a.left-b.left)<1&&a.top<b.bottom-1)overlap++;}}let poster=cards[0].querySelector('.mf-home-poster').getBoundingClientRect();return {overlap,posterH:poster.height,posterW:poster.width,gridHeight:grid.clientHeight,scrollHeight:scroller.scrollHeight,viewport:scroller.clientHeight};}''')
   assert result['overlap']==0,(view,cat,result)
   assert result['posterH']>result['posterW'],(view,cat,result)
   assert result['scrollHeight']>result['viewport']*2,(view,cat,result)
   print('PASS',view,cat,result,flush=True)
  page.close()
 b.close()
