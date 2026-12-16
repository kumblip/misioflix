"""Chromium layout checks with generated live/preview CSS and native flex/grid fixtures."""
from pathlib import Path
import json, os, subprocess
from playwright.sync_api import sync_playwright
ROOT=Path(__file__).resolve().parents[1]
WEB=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'
VIEWS=[('phonePortrait',390,844),('phoneLandscape',844,390),('tablet',768,1024),('desktop',1900,900)]
CATS=['libraryRail','proposalRail','libraryPopup','proposalPopup','library']
CARD='<article class="mf-home-card"><div class="mf-home-play-poster-wrap"><a class="mf-home-poster"><div class="mf-home-stats"><span class="mf-home-stat" title="Sezony">2</span></div></a><button class="mf-home-native-play"><span class="play_arrow"></span></button></div><div class="mf-home-card-body"><div class="mf-home-card-title-row"><a class="mf-home-card-title">Tytuł</a><button class="mf-home-card-info-button">i</button></div><p class="mf-home-card-desc">Przykładowy opis</p></div></article>'
NATIVE='<article class="card" data-mf-card="1"><div class="cardBox"><div class="cardScalable"><div class="cardPadder" style="padding-bottom:150%"></div></div></div></article>'
def css(v,c,settings,preview):
 return subprocess.check_output(['node','-e',"const a=require(process.argv[1]);const [v,c,s,p]=JSON.parse(process.argv[2]);process.stdout.write(a.cssFor(v,c,{...a.defaults(v,c),...s},p))",str(WEB/'appearance.js'),json.dumps([v,c,settings,preview])],text=True)
def fixture(c,preview,mode):
 cards=(NATIVE if c=='library' else CARD)*12
 if preview:return f'<div id="mf-appearance-preview"><div class="mf-ap-preview-grid" id="target">{cards}</div></div>'
 if c=='library':return f'<div class="itemsContainer" id="target" style="display:{mode}">{cards}</div>'
 if c.endswith('Rail'):
  cls='mf-home-shelf mf-home-genre-shelf' if c=='proposalRail' else 'mf-home-shelf'
  attr='data-mf-library="test"' if c=='libraryRail' else ''
  return f'<div class="mf-home-0412"><section class="{cls}" {attr}><div id="target" class="mf-home-shelf-scroll mf-native-play-container">{cards}</div></section></div>'
 label='Przefiltrowana biblioteka: Test' if c=='libraryPopup' else 'Wszystkie propozycje: Test'
 return f'<section class="mf-home-recommendation-dialog" aria-label="{label}"><div id="target" class="mf-home-recommendation-grid">{cards}</div></section>'
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 for v,w,h in VIEWS:
  page=b.new_page(viewport={'width':w,'height':h});page.set_content('<html class="misioflix-skin mf-native-library-route"><body><div id="fixture"></div></body></html>');page.add_style_tag(path=str(WEB/'theme.css'));page.add_style_tag(path=str(WEB/'language-flags.css'))
  page.add_style_tag(content='#fixture{position:fixed;inset:0 auto auto 0;width:100%;} #target{width:100%!important;max-width:100%!important;box-sizing:border-box!important;} .mf-home-recommendation-dialog{width:100%!important;max-width:100%!important;}')
  for c in CATS:
   for preview,mode in [(False,'grid'),(True,'grid')]+([(False,'flex')] if c=='library' else []):
    page.locator('#fixture').evaluate('(e,h)=>e.innerHTML=h',fixture(c,preview,mode))
    page.evaluate('''() => {document.querySelector('#mf-test-style')?.remove();const s=document.createElement('style');s.id='mf-test-style';document.head.append(s)}''')
    for scale in [100,125]:
     opts={'tile':scale,'orientation':'vertical'}
     page.locator('#mf-test-style').evaluate('(e,s)=>e.textContent=s',css(v,c,opts,preview))
     for width in [min(w-20,1100),min(w-40,550)]:
      page.locator('#fixture').evaluate('(e,w)=>e.style.width=w+"px"',width)
      data=page.locator('#target').evaluate('''g=>{const s=getComputedStyle(g),r=g.getBoundingClientRect(),a=[...g.children].map(c=>{const t=c.getBoundingClientRect();return {w:t.width,x:t.left,y:t.top,z:getComputedStyle(c).zoom}});return {a,w:g.clientWidth-parseFloat(s.paddingLeft)-parseFloat(s.paddingRight),gap:parseFloat(s.columnGap),display:s.display}}''')
      a=data['a']; gap=data['gap']; content=data['w']; base=112 if v.startswith('phone') else (132 if c=='library' else 146) if v=='tablet' else 195 if c=='library' else 145 if c.endswith('Popup') else 184
      expect=min(content,(content-2*gap)/3*scale/100) if v=='phonePortrait' else min(content,round(base*scale/100))
      assert abs(a[0]['w']-expect)<1.1,(v,c,preview,mode,scale,width,data,expect)
      assert all(x['z']=='1' for x in a),(v,c,preview,mode)
      if not c.endswith('Rail'):
       rows=sum(abs(x['y']-a[0]['y'])<1 for x in a)
       expected=max(1,int((content+gap+0.1)/(expect+gap)))
       assert rows==expected,(v,c,preview,mode,scale,width,rows,expected)
      elif v=='phonePortrait' and scale==100:
       assert abs(sum(x['w'] for x in a[:3])+2*gap-content)<2,(v,c,preview,data)
  print('PASS',v,'all categories, native flex/grid, preview, 100/125%, container resize',flush=True)
  page.close()
 b.close()
# Exercise the real editor, with real Home renderer and an isolated mock API.
home=(WEB/'home.js').read_text();home=home[:home.rindex("  if(document.readyState==='loading')")]+"  window.MisioFlixAppearanceCard=renderCard;window.MisioFlixAppearanceToolbar=()=>shelfToolbar({label:\"Podgląd\",mode:\"latest\"}).tools;\n})();"
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 for v,w,h in VIEWS:
  page=b.new_page(viewport={'width':w,'height':h});errors=[];page.on('pageerror',lambda e: errors.append(str(e)))
  page.set_content('<html class="misioflix-skin"><body></body></html>')
  for name in ['theme.css','language-flags.css']:page.add_style_tag(path=str(WEB/name))
  page.evaluate('''() => {window.ApiClient={getCurrentUserId:()=> 'a'.repeat(32),accessToken:()=> 'token'};window.saved=null;window.fetch=async (url,opts)=>{if(opts.method==='POST')window.saved=JSON.parse(opts.body).appearance;return {ok:true,json:async()=>({appearance:window.saved})}};}''')
  page.add_script_tag(path=str(WEB/'marks.js'));page.add_script_tag(content=home);page.add_script_tag(path=str(WEB/'appearance.js'));page.evaluate('window.MisioFlixAppearance.open()');page.wait_for_selector('.mf-ap-dialog')
  page.locator('summary').get_by_text('Kafelki — rozmiar i orientacja',exact=True).click()
  slider=page.get_by_role('slider',name='Wielkość kafelka',exact=True)
  # Full-width sliders, with the value and reset in the header, not beside the range.
  def check_range_layout(slider):
   rect=slider.evaluate("""e=>{const r=e.getBoundingClientRect(),p=e.closest('.mf-ap-slider'),b=p.getBoundingClientRect(),h=p.querySelector('.mf-ap-slider-head').getBoundingClientRect();return {width:r.width,container:b.width,top:r.top,headBottom:h.bottom}}""")
   assert abs(rect['width']-rect['container'])<2 and rect['top']>=rect['headBottom'],(v,rect)
  check_range_layout(slider)
  assert abs(slider.bounding_box()['height']-18)<1
  # The editor's real range must not write a provisional touch input during a vertical scroll,
  # including a native pointercancel. The actual device scrolling is also a manual check.
  slider.evaluate("""e=>{const before=e.value,emit=(name,x,y)=>e.dispatchEvent(new PointerEvent(name,{pointerType:'touch',pointerId:17,clientX:x,clientY:y,bubbles:true}));emit('pointerdown',10,10);e.value=145;e.dispatchEvent(new Event('input',{bubbles:true}));emit('pointermove',12,35);emit('pointercancel',12,35);if(e.value!==before)throw Error('vertical swipe changed slider');}""")
  assert slider.input_value()=='100'
  assert page.locator('.mf-ap-status').inner_text().startswith('Aktywny:')
  page.locator('summary').get_by_text('Tytuł, opis i nagłówki',exact=True).click()
  for name,label in [('Tytuł','tytułu'),('Opis','opisu')]:
   marker=page.locator('.mf-ap-marker').filter(has=page.get_by_role('button',name=name,exact=True))
   assert marker.locator('.mf-ap-slider-head').get_by_role('combobox',name='Liczba linii '+label).count()==1
   check_range_layout(marker.get_by_role('slider'))
  assert page.locator('details[open] .mf-ap-setting').nth(1).evaluate("e=>getComputedStyle(e).borderTopWidth")=='1px'
  page.locator('summary').get_by_text('Kafelki — rozmiar i orientacja',exact=True).click()
  slider=page.get_by_role('slider',name='Wielkość kafelka',exact=True)
  def width():return page.locator('.mf-ap-preview-grid .mf-home-card').first.evaluate('e=>e.getBoundingClientRect().width')
  def resize(value):slider.evaluate('(e,v)=>{e.value=v;e.dispatchEvent(new Event("input",{bubbles:true}));e.dispatchEvent(new Event("change",{bubbles:true}))}',value)
  before=width();resize(125);after=width();assert 1.20<after/before<1.30,(v,before,after)
  page.locator('.mf-ap-footer').get_by_role('button',name='Zapisz',exact=True).click();page.wait_for_function("document.querySelector('.mf-ap-status').textContent.includes('Zapisano')")
  assert page.evaluate('(v)=>window.saved.templates[0].views[v].libraryRail.tile',v)==125
  page.locator('.mf-ap-top select').nth(1).select_option('proposalPopup');assert page.locator('.mf-ap-preview-grid').first.evaluate('e=>getComputedStyle(e).display')=='grid'
  if v!='phonePortrait':
   page.locator('details[open] select').first.select_option('horizontal');assert page.locator('.mf-ap-preview-grid .mf-home-poster').first.evaluate('e=>getComputedStyle(e).aspectRatio')=='16 / 9'
  assert page.locator('.mf-ap-preview-frame').is_visible() and not errors,(v,errors)
  print('PASS editor',v,'real card renderer, live 125%, save, popup grid',flush=True);page.close()
 b.close()
