"""Exercise the actual search modal, events and facet labels in Chromium; no live server."""
from pathlib import Path
import os
from playwright.sync_api import sync_playwright
W=Path(__file__).resolve().parents[1]/'src/Jellyfin.Plugin.MisioFlix/Web'
source=(W/'home.js').read_text()
script=source[:source.rindex("  if(document.readyState==='loading')")]+'''
window.openGenreFixture=(kind,items,libs)=>{
 closeSearch();librariesCache=libs;owner=currentToken();
 const state=createSearchModal(kind);window.fixture=state;
 state.watchLoaded=new Set(items.map(x=>compactId(x.id)));
 state.watchSnapshot=new Map(items.filter(x=>x.testStatus).map(x=>[compactId(x.id),{id:x.id,type:x.type,watchStatus:x.testStatus,count:x.testCount||0}]));
 state.watchSnapshotToken=currentToken();state.watchSnapshotScope=catalogScope();
 mountListing(state,state.input);displaySearchCatalog(state,{items});
 return snapshot();
};
window.snapshot=()=>({counts:Object.fromEntries(fixture.genreCounts),labels:Object.fromEntries([...fixture.genreButtons].map(([key,b])=>[key,b.textContent])),matches:fixture.matches.map(x=>x.title),shown:fixture.shown});
window.genreClick=key=>{fixture.genreButtons.get(key).click();return snapshot();};
window.selectFilter=(field,value)=>{fixture[field].value=String(value);fixture[field].dispatchEvent(new Event('change',{bubbles:true}));return snapshot();};
window.libraryClick=id=>{fixture.libraryChoices.choices.querySelector(`[data-filter-id="${id}"]`).click();return snapshot();};
window.typeClick=id=>{fixture.typeChoices.choices.querySelector(`[data-filter-id="${id}"]`).click();return snapshot();};
window.refreshFixture=items=>{fixture.watchLoaded=new Set(items.map(x=>compactId(x.id)));displaySearchCatalog(fixture,{items},true);return snapshot();};
})();'''
def ident(n):return f'{n:032x}'
pl,eng,both,media1,media2=map(ident,[900,901,902,903,904])
libs=[dict(id=id,name=name,category=category) for id,name,category in [(pl,'Anime PL','anime'),(eng,'Anime ENG','anime'),(both,'Anime MIX','anime'),(media1,'Filmy','movies'),(media2,'Seriale','series')]]
def item(n,title,genres,*,anime=True,type='Series',source='lektor',lib=None,year=2024,**kw):
 return dict(id=ident(n),title=title,genres=genres,anime=anime,type=type,search_anime_source=source,library_id=lib or pl,year=year,**kw)
items=[item(1,'Alfa',['Akcja','Fantasy','Fantasy'],testStatus='watched',testCount=2),
 item(2,'Alfa sezon',['Magia'],type='Season',parent_series_id=ident(1)),
 item(3,'Beta',['Akcja','Horror'],year=2023,testStatus='started'),
 item(4,'Gamma',['Akcja','Fantasy'],source='original',lib=eng,year=2025,testStatus='unwatched'),
 item(5,'Delta',['Fantasy','Komedia'],type='Movie',source='both',lib=both,testStatus='watched',testCount=1),
 item(6,'Epsilon',['Akcja','Fantasy','Mecha'],type='Movie',year=2023,testStatus='unwatched'),
 item(7,'Osobny sezon',['Sci-Fi'],type='Season',parent_series_id=ident(99)),
 *[item(100+i,f'Z {i:02}',['Horror'],year=2022) for i in range(35)],
 item(51,'Film A',['Akcja','Dokumentalny'],anime=False,type='Movie',lib=media1,testStatus='watched'),
 item(52,'Film B',['Komedia','Akcja'],anime=False,type='Movie',lib=media1,year=2023),
 item(53,'Serial C',['Akcja','Kryminalne'],anime=False,lib=media2,testStatus='unwatched'),
 item(54,'Serial D',['Kryminalne'],anime=False,lib=media2)]
def count(result,key,n):
 assert result['counts'][key]==n,(key,n,result)
 assert result['labels'][key].endswith(f' ({n})'),result
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 for w,h in [(390,844),(844,390),(768,1024),(1900,900)]:
  page=b.new_page(viewport={'width':w,'height':h});errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
  page.set_content('<html class="misioflix-skin"><body></body></html>');page.add_style_tag(path=str(W/'theme.css'))
  page.evaluate('''() => {window.ApiClient={accessToken:()=> 'fixture-token',serverId:()=> 'a'.repeat(32),getCurrentUserId:()=> 'b'.repeat(32)};window.fetch=()=>{throw Error('Unexpected network request')};}''')
  for name in ['catalog-rules.js','marks.js']:page.add_script_tag(path=str(W/name))
  page.add_script_tag(content=script)
  r=page.evaluate('([items,libs])=>openGenreFixture("anime",items,libs)',[items,libs]);assert len(r['matches'])==39 and r['shown']==30,r
  for key,n in [('akcja',3),('fantasy',3),('horror',36),('magia',1),('mecha',1),('sci-fi',0)]:count(r,key,n)
  assert 'dokumentalny' not in r['counts']
  # The same DOM button is retained across updates, including focus.
  page.evaluate('window.actionNode=fixture.genreButtons.get("akcja");actionNode.focus()')
  r=page.evaluate('genreClick("akcja")');assert len(r['matches'])==3;count(r,'fantasy',2);count(r,'horror',1)
  assert page.evaluate('actionNode===fixture.genreButtons.get("akcja")&&document.activeElement===actionNode')
  r=page.evaluate('genreClick("fantasy")');assert len(r['matches'])==2;count(r,'horror',0);count(r,'mecha',1)
  r=page.evaluate('genreClick("mecha")');assert r['matches']==['Epsilon'];count(r,'mecha',1)
  r=page.evaluate('genreClick("mecha")');assert r['matches']==['Alfa'];count(r,'mecha',1);assert r['labels']['mecha'].startswith('✕')
  r=page.evaluate('selectFilter("lektor","all")');assert r['matches']==['Alfa','Gamma'];count(r,'mecha',2);count(r,'magia',1)
  r=page.evaluate('selectFilter("yearTo",2024)');assert r['matches']==['Alfa'];count(r,'akcja',1)
  r=page.evaluate('selectFilter("watchSelect",3)');assert r['matches']==['Alfa'];count(r,'fantasy',1)
  r=page.evaluate('selectFilter("watchMinInput",3)');assert not r['matches'];assert set(r['counts'].values())=={0}
  r=page.evaluate('selectFilter("watchMinInput",2)');assert r['matches']==['Alfa']
  r=page.evaluate('''()=>{window.dispatchEvent(new CustomEvent('misioflix-local-watch-changed',{detail:{rows:[{id:fixture.matches[0].id,type:'Series',watchStatus:'unwatched',count:0}]}}));return snapshot()}''');assert not r['matches'];count(r,'akcja',0)
  r=page.evaluate('()=>{fixture.reset.click();return snapshot()}');assert len(r['matches'])==39;count(r,'horror',36)
  page.locator('.mf-home-search-input').fill('Alfa');page.wait_for_function("fixture.matches.length===1");r=page.evaluate('snapshot()');assert r['matches']==['Alfa'];count(r,'magia',1);count(r,'horror',0)
  r=page.evaluate('()=>{fixture.reset.click();fixture.includeSeasons.click();return snapshot()}');assert set(r['matches'])=={'Alfa sezon','Osobny sezon'};count(r,'sci-fi',1);count(r,'magia',1);count(r,'fantasy',0)
  r=page.evaluate('genreClick("sci-fi")');assert r['matches']==['Osobny sezon']
  r=page.evaluate('items=>refreshFixture(items)',[x for x in items if x['title']!='Osobny sezon']);assert not r['matches'] and 'sci-fi' not in r['counts'];assert 'brak w katalogu' in page.locator('.mf-home-search-summary').inner_text()
  r=page.evaluate('([items,libs])=>openGenreFixture("media",items,libs)',[items,libs]);assert len(r['matches'])==4;count(r,'akcja',3);count(r,'kryminalne',2);assert 'mecha' not in r['counts']
  r=page.evaluate('genreClick("akcja")');assert len(r['matches'])==3;count(r,'kryminalne',1);count(r,'dokumentalny',1)
  r=page.evaluate('libraryClick',media2);assert r['matches']==['Serial C'];count(r,'dokumentalny',0);count(r,'kryminalne',1)
  r=page.evaluate('typeClick("movies")');assert not r['matches'];assert set(r['counts'].values())=={0}
  r=page.evaluate('()=>{fixture.reset.click();return snapshot()}');assert len(r['matches'])==4;count(r,'akcja',3)
  assert not errors,errors
  print('PASS',w,h,'real search modal, full-pool counts, AND/NOT, language, date, watch history, text, seasons, library/type, refresh, reset',flush=True)
  page.close()
 b.close()
