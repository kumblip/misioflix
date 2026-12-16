"""Exercise the real panel, watchlist actions and navigation metrics against mock API."""
from pathlib import Path
import os, json
from playwright.sync_api import sync_playwright
W=Path(__file__).resolve().parents[1]/'src/Jellyfin.Plugin.MisioFlix/Web'
source=(W/'home.js').read_text();home=source[:source.rindex("  if(document.readyState==='loading')")]+r'''
  window.MisioFlixAppearanceCard=renderCard;
  window.MisioFlixAppearanceToolbar=()=>shelfToolbar({label:"Podgląd",mode:"latest"}).tools;
  window.fixture=()=>{
    homeRoot=document.querySelector('#mf-home-0412');owner=currentToken();epoch=1;recommendationCatalogReady=homePreferencesReady=true;
    const preset=g=>({genres:[g],normalizedGenres:[g.toLowerCase()],matchAll:false,allLibraries:true,libraryIds:[],excludedLibraryIds:[]});
    defaultRecommendationPresets=['Akcja','Fantasy','Komedia','Horror'].map(preset);
    const key='custom:'+'c'.repeat(32);
    const remote={pins:[],genres:['Akcja'],libraries:null,genreOrder:[genrePinKey(defaultRecommendationPresets[0]),key],genreLanguages:{},customCarousels:[{key,name:'Własna testowa',sort:'random'}]};
    homePreferences=readHomePreferences(remote);
    const ids=['a','b','d'].map(x=>x.repeat(32));const list=Object.fromEntries(ids.map((id,i)=>[id,`2026-12-0${i+1}T00:00:00Z`]));
    const data=ids.map((id,i)=>({id,title:'Tytuł '+(i+1),type:'Series',anime:true,genres:['Akcja'],description:'Opis',serverId:'e'.repeat(32)}));
    window.posts=[];window.paints=0;window.failWrite=false;
    request=async(path,method='GET',payload)=>{
      if(method==='POST'){window.posts.push([path,structuredClone(payload)]);if(window.failWrite)throw Error('offline');}
      if(path==='/home/preferences'){
        if(method==='POST')Object.assign(remote,{genres:payload.genres,genreOrder:payload.order,genreLanguages:payload.genreLanguages,customCarousels:payload.customCarousels??remote.customCarousels});return structuredClone(remote);
      }
      if(path==='/home/watchlist')return {...list};
      if(path.startsWith('/home/watchlist/')){delete list[path.split('/').pop()];return {planned:false};}
      throw Error('Unexpected request '+path);
    };
    paintRecommendationSets=()=>{window.paints++;};recommendationCards=async wanted=>wanted.map(id=>data.find(x=>x.id===id)).filter(Boolean);
    // Real watchlist layout/controls, with a deterministic standard card body in place of Jellyfin playback identity.
    makeCard=item=>{const card=own('article','mf-home-card');card.dataset.id=item.id;const body=own('div','mf-home-card-body'),row=own('div','mf-home-card-title-row');append(row,own('span','mf-home-card-title',item.title),own('button','mf-home-card-info-button','i'));body.appendChild(row);card.appendChild(body);return card;};
    homeRoot.querySelector('.mf-home-genre-picker-toggle').addEventListener('click',()=>openGenrePicker());
    const shelf=makeWatchlistShelf();homeRoot.appendChild(shelf);setWatchlistExpanded(watchlistShelf,true);void paintWatchlistShelf();
    for(const kind of ['library','proposal']){const s=own('section','mf-home-shelf'+(kind==='proposal'?' mf-home-genre-shelf':''));if(kind==='library')s.dataset.mfLibrary='test';s.id='live-'+kind;const heading=own('h2','',kind==='library'?'Anime ENG':'Fantasy'),top=own('div','mf-home-shelf-heading mf-home-shelf-history-heading');standardShelfControls(s,top,heading,{label:kind,mode:'latest',message:'test'});homeRoot.appendChild(s);}
    window.openWatchlistTest=openWatchlist;
  };
})();'''
for_browser='<html class="misioflix-skin"><head><meta name="viewport" content="width=device-width, initial-scale=1"></head><body><div class="mf-home-0412" id="mf-home-0412"><button class="mf-home-genre-picker-toggle">Karuzele</button><div id="mf-home-recommendations"></div></div></body></html>'
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 for w,h in [(390,844),(844,390),(768,1024),(1900,900)]:
  page=b.new_page(viewport={'width':w,'height':h},is_mobile=w<600,has_touch=w<600,device_scale_factor=2.75 if w<600 else 1);errors=[];page.on('pageerror',lambda e: errors.append(str(e)));page.on('dialog',lambda d:d.accept())
  page.set_content(for_browser)
  for name in ['theme.css','language-flags.css']:page.add_style_tag(path=str(W/name))
  page.evaluate('''() => {window.ApiClient={getCurrentUserId:()=> 'f'.repeat(32),accessToken:()=> 'token'};window.saved=null;window.fetch=async (url,opts)=>{if(opts.method==='POST')window.saved=JSON.parse(opts.body).appearance;return {ok:true,json:async()=>({appearance:window.saved})}};}''')
  page.add_script_tag(path=str(W/'marks.js'));page.add_script_tag(content=home);page.evaluate('fixture()');page.add_script_tag(path=str(W/'appearance.js'))
  page.locator('.mf-home-genre-picker-toggle').click();panel=page.locator('.mf-home-genre-manager');assert panel.is_visible()
  foot=panel.locator('.mf-home-genre-manager-footer');chip=lambda label:panel.get_by_role('button',name=label,exact=True)
  assert panel.locator('details[open]').count()==0;panel.locator('summary').filter(has_text='Wybór karuzel gatunkowych').click();status=panel.locator('.mf-home-genre-save-status');chip('Fantasy').click();assert status.inner_text()=='Niezapisane zmiany'
  panel.locator('summary').filter(has_text='Własne karuzele').click();assert panel.locator('.mf-home-custom-manager-row').count()==1
  panel.locator('summary').filter(has_text='Kolejność karuzel').click();assert panel.locator('.mf-home-layout-row').count()==3
  foot.get_by_role('button',name='Zapisz',exact=True).click();page.wait_for_function("document.querySelector('.mf-home-genre-save-status')?.textContent==='Zapisano'");assert panel.is_visible();assert page.evaluate('paints')==1
  panel.locator('summary').filter(has_text='Wybór karuzel gatunkowych').click();chip('Komedia').click();foot.get_by_role('button',name='Przywróć',exact=True).click();assert foot.get_by_role('button',name='Na pewno?').count()==1
  chip('Horror').click();assert foot.get_by_role('button',name='Przywróć',exact=True).count()==1
  foot.get_by_role('button',name='Przywróć',exact=True).click();foot.get_by_role('button',name='Na pewno?').click();assert chip('Fantasy').get_attribute('aria-pressed')=='true';assert chip('Komedia').get_attribute('aria-pressed')=='false';assert chip('Horror').get_attribute('aria-pressed')=='false'
  foot.get_by_role('button',name='Domyślne',exact=True).click();foot.get_by_role('button',name='Na pewno?').click();assert chip('Akcja').get_attribute('aria-pressed')=='false';assert status.inner_text()=='Niezapisane zmiany'
  foot.get_by_role('button',name='Przywróć',exact=True).click();foot.get_by_role('button',name='Na pewno?').click();assert status.inner_text()=='Zapisano'
  chip('Komedia').click();page.evaluate('failWrite=true');foot.get_by_role('button',name='Zapisz',exact=True).click();page.wait_for_function("document.querySelector('.mf-home-genre-save-status')?.textContent.includes('Nie zapisano')");assert chip('Komedia').get_attribute('aria-pressed')=='true'
  page.evaluate('failWrite=false');foot.get_by_role('button',name='Zapisz',exact=True).click();page.wait_for_function("document.querySelector('.mf-home-genre-save-status')?.textContent==='Zapisano'");assert panel.is_visible()
  foot.get_by_role('button',name='Wyjdź',exact=True).click();assert panel.is_visible();foot.get_by_role('button',name='Na pewno?').click();assert panel.count()==0
  page.locator('.mf-home-genre-picker-toggle').click();assert panel.is_visible();page.locator('.mf-home-genre-picker-toggle').click();assert panel.count()==0;assert 'Na pewno?' not in page.locator('.mf-home-genre-picker-toggle').inner_text()
  shelf=page.locator('.mf-home-watchlist-shelf');shelf.locator('.mf-watchlist-remove').first.wait_for();assert shelf.locator('.mf-watchlist-remove').count()==3
  page.evaluate('openWatchlistTest()');popup=page.locator('.mf-home-watchlist-dialog');popup.locator('.mf-watchlist-remove').first.wait_for();assert popup.locator('.mf-watchlist-remove').count()==3
  remove=popup.locator('.mf-watchlist-remove').first;assert remove.locator('svg').count()==1;assert remove.evaluate('e=>{const a=e.getBoundingClientRect(),b=e.previousElementSibling.getBoundingClientRect();return Math.abs(a.width-b.width)<1&&Math.abs(a.height-b.height)<1&&a.width===a.height}');remove.click();assert remove.get_attribute('title')=='Na pewno?';assert remove.evaluate('e=>getComputedStyle(e).backgroundColor')=='rgb(164, 39, 57)';assert page.evaluate("posts.filter(x=>x[0].includes('/watchlist/')).length")==0
  popup.locator('.mf-watchlist-remove').nth(1).click();assert remove.get_attribute('title')=='Usuń';assert popup.locator('.mf-watchlist-remove').nth(1).get_attribute('title')=='Na pewno?'
  page.evaluate('failWrite=true');popup.locator('.mf-watchlist-remove').nth(1).click();page.wait_for_function("document.querySelector('.mf-home-watchlist-dialog .mf-watchlist-remove-note:not(:empty)')!==null");assert popup.locator('.mf-watchlist-remove').count()==3;assert shelf.locator('.mf-watchlist-remove').count()==3;page.evaluate('failWrite=false');popup.locator('.mf-watchlist-remove').nth(1).click();popup.locator('.mf-watchlist-remove').nth(1).click();page.wait_for_function("document.querySelectorAll('.mf-home-watchlist-dialog .mf-watchlist-remove').length===2 && document.querySelectorAll('.mf-home-watchlist-shelf .mf-watchlist-remove').length===2")
  popup.locator('.mf-home-search-close').click();shelf.locator('.mf-watchlist-remove').first.click();shelf.locator('.mf-watchlist-remove').first.click();page.wait_for_function("document.querySelectorAll('.mf-home-watchlist-shelf .mf-watchlist-remove').length===1")
  page.evaluate('openWatchlistTest()');page.wait_for_function("document.querySelectorAll('.mf-home-watchlist-dialog .mf-watchlist-remove').length===1");popup.locator('.mf-home-search-close').click()
  # Actual appearance editor + same real toolbar in both scopes. Normalize only the fitting zoom of the preview frame.
  page.evaluate('MisioFlixAppearance.open()');page.wait_for_selector('.mf-ap-dialog');cat=page.locator('.mf-ap-top select').nth(1)
  for kind,category in [('library','libraryRail'),('proposal','proposalRail')]:
   cat.select_option(category);page.locator('.mf-ap-panel>summary').get_by_text('Przyciski na kafelkach i nawigacja karuzel',exact=True).click() if not page.get_by_role('slider',name='Wielkość sortowania i strzałek').is_visible() else None
   slider=page.get_by_role('slider',name='Wielkość sortowania i strzałek',exact=True)
   for scale in [100,73,95,137]:
    slider.evaluate('(e,v)=>{e.value=v;e.dispatchEvent(new Event("input",{bubbles:true}));e.dispatchEvent(new Event("change",{bubbles:true}))}',scale)
    page.locator('.mf-ap-footer').get_by_role('button',name='Zapisz',exact=True).click();page.wait_for_function("document.querySelector('.mf-ap-status').textContent.includes('Zapisano')")
    for sel in ['.mf-home-latest','.mf-home-nav']:
     live=page.locator('#live-'+kind+' '+sel).first;prev=page.locator('.mf-ap-preview-tools '+sel).first
     a=live.evaluate('e=>{let r=e.getBoundingClientRect();return [r.width,r.height]}');q=prev.evaluate('e=>{let r=e.getBoundingClientRect(),z=Number(e.closest(".mf-ap-preview-stack").dataset.scale);return [r.width/z,r.height/z]}');assert max(abs(x-y) for x,y in zip(a,q))<2.5,(w,h,kind,scale,sel,a,q)
    # Same logical width, wrap and spacing in all four real viewports.
    metric='''e=>{const z=Number(e.closest('.mf-ap-preview-stack')?.dataset.scale||1),r=e.getBoundingClientRect(),children=[...e.children].filter(c=>getComputedStyle(c).display!=='none');return {width:r.width/z,gap:getComputedStyle(e).gap,rows:children.map(c=>Math.round((c.getBoundingClientRect().top-r.top)/z)),xs:children.map(c=>Math.round((c.getBoundingClientRect().left-r.left)/z))}}'''
    a=page.locator('#live-'+kind+' .mf-home-actions').evaluate(metric);q=page.locator('.mf-ap-preview-tools').first.evaluate(metric);assert abs(a['width']-q['width'])<3 and a['gap']==q['gap'] and max(abs(x-y) for x,y in zip(a['rows'],q['rows']))<=2 and max(abs(x-y) for x,y in zip(a['xs'],q['xs']))<=2,(w,kind,scale,a,q)
   # Screenshot regression: 95%, arrows hidden, sorting retained.
   slider.evaluate('(e)=>{e.value=95;e.dispatchEvent(new Event("input",{bubbles:true}));e.dispatchEvent(new Event("change",{bubbles:true}))}')
   page.get_by_role('button',name='Strzałki',exact=True).click();page.locator('.mf-ap-footer').get_by_role('button',name='Zapisz',exact=True).click();page.wait_for_function("document.querySelector('.mf-ap-status').textContent.includes('Zapisano')")
   a=page.locator('#live-'+kind+' .mf-home-actions').evaluate(metric);q=page.locator('.mf-ap-preview-tools').first.evaluate(metric);assert len(a['xs'])==len(q['xs'])==4 and abs(a['width']-q['width'])<3 and a['gap']==q['gap'] and max(abs(x-y) for x,y in zip(a['rows'],q['rows']))<=2 and max(abs(x-y) for x,y in zip(a['xs'],q['xs']))<=2,(w,kind,a,q)
  assert not errors,errors
  print('PASS',w,h,'manager save/restore/default/exit, error recovery, watchlist both views, live/preview sort & arrows 73/95/100/137%',flush=True);page.close()
 b.close()
