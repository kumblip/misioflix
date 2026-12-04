"""Optional rendering regression; run with Python Playwright and Chromium installed."""
from pathlib import Path
import json, os, subprocess
from playwright.sync_api import sync_playwright
ROOT=Path(__file__).resolve().parents[1]
WEB=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'
colors={'unwatched':'rgb(244, 165, 206)','started':'rgb(230, 162, 60)','watched':'rgb(69, 184, 121)','rewatch-waiting':'rgb(244, 165, 206)','rewatching':'rgb(230, 162, 60)','on_hold':'rgb(147, 147, 157)','dropped':'rgb(224, 68, 68)'}

def frame(page,sel,pseudo):
 return page.locator(sel).evaluate('''(e,p)=>{const a=getComputedStyle(e),b=getComputedStyle(e,p);return {outline:a.outlineStyle,width:a.outlineWidth,offset:a.outlineOffset,outlineColor:a.outlineColor,fill:b.background,content:b.content,padding:b.paddingTop,border:b.borderTopWidth,mask:b.maskComposite,events:b.pointerEvents,radius:b.borderRadius}}''',pseudo)

def rules(view):
 script='''const a=require(process.argv[1]);const v=process.argv[2];console.log(['libraryRail','proposalRail','libraryPopup','proposalPopup','library'].map(c=>a.cssFor(v,c,{...a.defaults(v,c),frame:127,malFrame:50,malOffset:0,radius:150})).join('\\n')+a.cssFor(v,'libraryRail',{...a.defaults(v,'libraryRail'),frame:127,malFrame:50,malOffset:0,radius:150},true));'''
 return subprocess.check_output(['node','-e',script,str(WEB/'appearance.js'),view],text=True)

def home(id):return f'<div class="mf-home-card"><a id="{id}" class="mf-home-poster" data-mf-watch="watched" data-mf-mal-frame="mixed" data-mf-mal-id="1"></a></div>'
def native(id,extra=''):return f'<div class="card" data-mf-card="1" data-mf-anime="1" data-mf-watch="watched" data-mf-mal-frame="mixed" {extra}><div class="cardBox"><div class="cardScalable" id="{id}"><div class="cardImageContainer"></div></div></div></div>'
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 for w,h,v in [(390,844,'phonePortrait'),(844,390,'phoneLandscape'),(768,1024,'tablet'),(1900,900,'desktop')]:
  for mal in (False,True):
   page=b.new_page(viewport={'width':w,'height':h})
   page.set_content(f'''<html class="misioflix-skin mf-native-library-route mf-modern-mixed-route"><body><div class="mf-home-0412"><section class="mf-home-shelf" data-mf-library="lib">{home('rail')}</section><section class="mf-home-genre-shelf">{home('proposal')}</section></div><div class="mf-home-recommendation-dialog" aria-label="Przefiltrowana biblioteka: A">{home('popup')}</div><div class="mf-home-recommendation-dialog" aria-label="Wszystkie propozycje: A">{home('propPopup')}</div><div class="itemsContainer">{native('native')}</div><div id="mf-appearance-preview">{home('preview')}</div><div id="itemDetailPage" class="mf-detail-compact mf-detail-mal-rating" data-mf-mal-watch="watched" data-mf-mal-frame="mixed"><div class="mf-detail-poster-rail"><div class="detailImageContainer" id="detail"></div></div><div id="similarCollapsible"><div class="similarContent">{native('similar')}{native('episode','data-mf-round-episode="1" data-mf-round-state="rewatching"')}{native('unknown')}</div></div></div><span class="mf-home-legend-frame" id="legend" data-mf-round-state="watched"></span></body></html>''')
   page.add_style_tag(path=str(WEB/'theme.css'))
   if mal:page.add_style_tag(path=str(WEB/'mal-frames.css'))
   page.add_style_tag(content=rules(v))
   cards=[(x,'::before') for x in ('rail','proposal','popup','propPopup','preview')]+[('native','::after'),('similar','::after'),('detail','::after'),('legend','::before')]
   for state,color in colors.items():
    for id,pseudo in cards:
     page.locator('#'+id).evaluate('''(e,s)=>{const owner=e.closest('.card')|| (e.id==='detail'?e.closest('#itemDetailPage'):e);owner.dataset.mfRoundState=s;owner.dataset.mfRoundPending='1'}''',state)
     r=frame(page,'#'+id,pseudo)
     assert color in r['fill'],(v,mal,id,state,r)
     if state in ('rewatch-waiting','rewatching','on_hold','dropped'):assert 'linear-gradient' in r['fill'],r
     assert r['content']=='""' and r['border']=='0px' and r['events']=='none' and r['outline']=='solid' and r['outlineColor']=='rgb(211, 139, 255)',(v,id,r)
     expected=3 if id in ('detail','legend') else 2 if id=='similar' else 2.54
     assert abs(float(r['padding'][:-2])-expected)<.03,(id,r)
     if id not in ('similar','detail','legend'):assert r['width']=='2px' and r['offset']=='0px' and r['radius']=='18px',(id,r)
   # Mixed fallback, pause beats mixed, pending independent of ordinary status.
   for id,pseudo in cards[:-1]:
    page.locator('#'+id).evaluate('''e=>{const n=e.closest('.card')||(e.id==='detail'?e.closest('#itemDetailPage'):e);delete n.dataset.mfRoundState;delete n.dataset.mfRoundPending;}''')
    r=frame(page,'#'+id,pseudo);assert 'linear-gradient' in r['fill'] and r['outline']=='none',(id,r)
    page.locator('#'+id).evaluate('''e=>{const n=e.closest('.card')||(e.id==='detail'?e.closest('#itemDetailPage'):e);n.dataset.mfMalPause='on_hold'}''')
    r=frame(page,'#'+id,pseudo);assert colors['on_hold'] in r['fill'],(id,r)
   page.locator('#unknown').evaluate('e=>{e.closest(".card").dataset.mfWatch="unknown"}')
   r=frame(page,'#unknown','::after');assert r['content']=='none' and r['outline']=='none',r
   r=frame(page,'#episode','::after');assert r['padding']=='0px' and 'linear-gradient' in r['fill'] and '4px' in r['fill'],r
   assert page.locator('#native .cardImageContainer').evaluate('e=>getComputedStyle(e).boxShadow')=='none'
   page.close();print(f'PASS {v} MAL CSS {mal}: all 5 categories + preview, similar/detail/legend, status precedence, pending, episode edges',flush=True)
 b.close()
