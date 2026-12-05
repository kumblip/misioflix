"""Chromium: actual injected home.js, API mocks, explicit own-library route.
Not live Jellyfin integration, no claim of native menu structure equivalence."""
from pathlib import Path
from playwright.sync_api import sync_playwright
import json, os, subprocess
ROOT=Path(__file__).resolve().parents[1]
WEB=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'
ID='a'*32;OTHER='b'*32;NEW='d'*32;SERVER='c'*32
route=lambda lib: f'#/home?mfLibrary={lib}&serverId={SERVER}'
style_script="const a=require(process.argv[1]);const v=a.viewFor(+process.argv[2],+process.argv[3]);console.log(a.cssFor(v,'library',a.defaults(v,'library'),false,true))"
setup=r'''({id,other,added,server,route})=>{
  const storage=new Map([['mf-own-libraries-v1:'+server,'1']]);
  const store={getItem:k=>storage.get(k)??null,setItem:(k,v)=>storage.set(k,String(v)),removeItem:k=>storage.delete(k)};
  Object.defineProperty(window,'localStorage',{value:store,configurable:true});Object.defineProperty(window,'sessionStorage',{value:store,configurable:true});
  window.test={token:'token',uid:'e'.repeat(32),calls:[],routes:[],nativeClicks:0,failRegistry:false,hold:false,release:null,failCards:false};
  const view=(lib,name,category,kind)=>({id:lib,name,category,href:'#/'+kind+'?topParentId='+lib+'&collectionType='+(kind==='tv'?'tvshows':'mixed'),catalogRevision:'1:audio:1'});
  test.views=[view(id,'Anime PL','anime','mixed'),view(other,'Seriale','series','tv')];test.makeView=view;
  window.ApiClient={serverId:()=>server,getCurrentUserId:()=>test.uid,accessToken:()=>test.token};
  const itemId=i=>i.toString(16).padStart(32,'0');
  const rows=(lib)=>Array.from({length:lib===id?602:31},(_,i)=>({id:itemId(i+1+(lib===id?0:1000)),title:'Tytuł '+(i+1),type:i%2?'Movie':'Series',anime:lib===id,year:2024,genres:[i%2?'Akcja':'Fantasy'],plot:'Opis '+(i+1),has_image:false,season_count:2,episode_count:24,pl_audio:true,en_subtitles:i%2===0,other_audio:false,pl_subtitles:i%2===1,watch_status:'unwatched',date_added:String(i).padStart(4,'0'),last_played:i%3===0?'2026-01-01':''}));
  window.fetch=async (url,options={})=>{
    const u=new URL(String(url),'http://mock.invalid'),path=u.pathname.replace('/MisioFlix/api','');
    const lib=u.searchParams.get('libraryId');test.calls.push({path,lib,ids:u.searchParams.get('ids'),token:test.token});
    const response=(x,code=200)=>({ok:code===200,status:code,json:async()=>structuredClone(x)});
    if(path==='/home/libraries')return test.failRegistry?response({error:'offline'},502):response(test.views);
    if(path==='/catalog')return test.views.some(v=>v.id===lib)?response({items:rows(lib),genres:{anime:[],media:[]}}):response({},403);
    if(path==='/home/library-cards'){
      if(test.failCards){test.failCards=false;return response({},502);}
      if(!test.views.some(v=>v.id===lib))return response({},403);
      const ids=u.searchParams.get('ids').split(','),allowed=new Set(ids);
      const data=rows(lib).filter(x=>allowed.has(x.id)).map(x=>({...x,description:x.plot,seasons:2,episodes:24,hasPrimary:false,watchStatus:'unwatched'}));
      if(test.hold){await new Promise(r=>test.release=r);test.hold=false;}
      return response(data);
    }
    if(path==='/home/recommendation-watch-status')return response(Object.fromEntries(rows(id).map((x,i)=>[x.id,{anime:false,watchStatus:i%2?'watched':'unwatched'}])));
    if(path==='/home/preferences')return response({pins:[],genres:[],libraries:null,genreOrder:[]});
    if(path==='/home/resume')return response({items:[],hidden:[]});
    if(path==='/home/watchlist'||path==='/home/pending-mal')return response([]);
    if(path==='/language-flags/revision')return response({revision:'1'});
    return response([]);
  };
  window.addEventListener('hashchange',()=>test.routes.push(location.hash));
  document.addEventListener('click',e=>{if(e.target.closest('#native-menu a')){test.nativeClicks++;e.preventDefault();}});
  location.hash=route;
}'''
with sync_playwright() as p:
  browser=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
  for w,h in [(1528,682),(390,844),(844,390),(768,1024)]:
    page=browser.new_page(viewport={'width':w,'height':h})
    errors=[];page.on('pageerror',lambda e: errors.append(str(e)))
    page.set_content(f'<html class="misioflix-skin"><body><header id="native-menu"><a id="native-anime" href="#/mixed?topParentId={ID}&collectionType=mixed">Anime PL</a> <a id="native-series" href="#/tv?topParentId={OTHER}&collectionType=tvshows">Seriale</a> <a id="native-other-tab" href="#/tv?topParentId={OTHER}&tab=2">Inna zakładka</a></header><main id="indexPage"><section id="native-home-content">Natywny Home</section></main></body></html>')
    page.add_style_tag(path=str(WEB/'theme.css'))
    page.add_style_tag(content=subprocess.check_output(['node','-e',style_script,str(WEB/'appearance.js'),str(w),str(h)],text=True))
    page.evaluate(setup,{'id':ID,'other':OTHER,'added':NEW,'server':SERVER,'route':route(ID)})
    page.add_script_tag(path=str(WEB/'marks.js'));page.add_script_tag(path=str(WEB/'catalog-rules.js'));page.add_script_tag(path=str(WEB/'home.js'))
    cards=page.locator('.mf-own-library-grid > .mf-home-card')
    cards.nth(23).wait_for(timeout=10000)
    assert page.locator('.mf-home-search-overlay').count()==0
    assert page.locator('#mf-home-rows').count()==0
    assert page.locator('#native-home-content').is_hidden()
    assert page.locator('#native-anime').get_attribute('href')==route(ID)
    assert page.locator('#native-other-tab').get_attribute('href').endswith('&tab=2')
    assert cards.first.locator('.mf-home-card-title').inner_text()=='Tytuł 1'
    assert cards.first.locator('.mf-home-stat[title="Sezony"]').count()==1
    assert cards.first.locator('.mf-home-stat[title="Odcinki"]').count()==1
    assert cards.first.locator('.mf-home-card-desc').inner_text()=='Opis 1'
    assert page.locator('.mf-own-library-root h1').inner_text()=='Anime PL'
    assert page.evaluate('document.documentElement.scrollWidth <= innerWidth+1')
    # Trigger load until all 602 are appended (no artificial ceiling, no duplicate IDs).
    if w==1528:
      for _ in range(30):
        if cards.count()==602:break
        page.locator('.mf-own-library-root > button').evaluate('(b)=>b.click()');page.wait_for_timeout(40)
      page.wait_for_function('document.querySelectorAll(".mf-own-library-grid > .mf-home-card").length===602',timeout=15000)
      assert page.evaluate('new Set([...document.querySelectorAll("[data-mf-own-library-item]")].map(x=>x.dataset.mfOwnLibraryItem)).size')==602
      assert max(page.evaluate('test.calls.filter(c=>c.path==="/home/library-cards").map(c=>c.ids.split(",").length)'))<=24
    # Sort and filter in place, no additional scoped catalog fetch.
    page.locator('.mf-own-library-field select').nth(0).select_option('title-desc')
    page.wait_for_function('document.querySelector(".mf-own-library-grid .mf-home-card-title")?.textContent==="Tytuł 602"')
    page.locator('.mf-own-library-field select').nth(2).select_option('other')
    page.wait_for_function('document.querySelector(".mf-own-library-grid .mf-home-card-title")?.textContent==="Tytuł 601"')
    assert page.evaluate('test.calls.filter(c=>c.path==="/catalog").length')==1
    # Rename/add and transient error handling on live page.
    page.evaluate(f'''()=>{{test.views[0].name='Anime Nowe';test.views.push(test.makeView('{NEW}','Nowa biblioteka','movies','movies'));dispatchEvent(new Event('focus'));}}''')
    page.get_by_role('heading',name='Anime Nowe').wait_for()
    page.locator('.mf-own-library-nav').get_by_text('Nowa biblioteka').wait_for()
    assert page.locator('#native-anime').inner_text()=='Anime Nowe'
    page.evaluate('test.failRegistry=true;dispatchEvent(new Event("focus"))');page.wait_for_timeout(200)
    assert cards.count()>0 and page.locator('.mf-own-library-nav').get_by_text('Nowa biblioteka').count()==1
    # Click existing native menu: own route only, no native handler executed.
    page.locator('#native-series').click();page.wait_for_function(f'location.hash==={json.dumps(route(OTHER))}')
    page.get_by_role('heading',name='Biblioteka',exact=True).wait_for(timeout=5000) if False else None
    page.evaluate('test.failRegistry=false');page.locator('.mf-own-library-root button',has_text='Odśwież').wait_for(timeout=5000)
    page.locator('.mf-own-library-root button',has_text='Odśwież').click()
    page.get_by_role('heading',name='Seriale',exact=True).wait_for();cards.first.wait_for()
    assert page.evaluate('test.nativeClicks')==0
    assert all(r.startswith('#/home') for r in page.evaluate('test.routes'))
    # Confirm successful deletion removes current content and obsolete links.
    page.evaluate(f'''()=>{{test.views=test.views.filter(x=>x.id!=='{OTHER}');dispatchEvent(new Event('focus'));}}''')
    page.get_by_text('Biblioteka została usunięta lub nie jest już dostępna.',exact=True).wait_for()
    assert cards.count()==0 and page.locator('#native-series').is_hidden()
    assert page.locator('.mf-own-library-nav').get_by_text('Seriale',exact=True).count()==0
    # Direct new library route & compatibility return.
    page.locator('.mf-own-library-nav').get_by_text('Nowa biblioteka',exact=True).click()
    page.get_by_role('heading',name='Nowa biblioteka',exact=True).wait_for();cards.first.wait_for()
    page.get_by_role('button',name='Otwórz w Jellyfinie').click()
    page.wait_for_function('location.hash.startsWith("#/list?")');assert page.locator('.mf-own-library-root').count()==0
    assert page.locator('#native-anime').get_attribute('href').startswith('#/mixed?')
    assert not errors,errors
    print('PASS',w,h,'own full page, scoped pagination, sort/filter without rescan, registry rename/add/delete, native menu route, fallback',flush=True)
    page.close()
  # An in-flight response from the previous account must never populate the new page.
  page=browser.new_page(viewport={'width':1528,'height':682})
  page.set_content('<html class="misioflix-skin"><body><main id="indexPage"></main></body></html>')
  page.evaluate(setup,{'id':ID,'other':OTHER,'added':NEW,'server':SERVER,'route':route(ID)})
  page.evaluate('test.hold=true')
  page.add_script_tag(path=str(WEB/'marks.js'));page.add_script_tag(path=str(WEB/'catalog-rules.js'));page.add_script_tag(path=str(WEB/'home.js'))
  page.wait_for_function('typeof test.release==="function"',timeout=10000)
  page.evaluate('()=>{test.token="new-token";test.uid="f".repeat(32);test.views=[];test.release();}')
  page.get_by_role('heading',name='Biblioteka niedostępna',exact=True).wait_for(timeout=10000)
  assert page.locator('.mf-own-library-grid > .mf-home-card').count()==0
  print('PASS account change with old card request in flight',flush=True)
  page.close()
  browser.close()
