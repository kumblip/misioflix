"""Compare rendered DOM of the 231 and 232 host adapters. No live Jellyfin.
Run: python tools/test_cards_232_browser.py /path/to/0.4.231/repo
"""
from pathlib import Path
import os, sys
from playwright.sync_api import sync_playwright
W=Path(__file__).resolve().parents[1]/'src/Jellyfin.Plugin.MisioFlix/Web'
BASE=Path(sys.argv[1])/'src/Jellyfin.Plugin.MisioFlix/Web'
HTML='''<html class="misioflix-skin mf-native-library-route"><body><div class="mf-home-0412"><section class="mf-home-shelf" data-mf-library="lib"><div id="rail" class="mf-home-shelf-scroll mf-native-play-container"></div></section><section class="mf-home-resume-shelf"><div id="resume" class="mf-home-resume-items mf-native-play-container"></div></section><div id="watchlist"></div></div><div class="itemsContainer"><div id="native" class="card" data-id="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb" data-mf-card="1" data-type="Series" data-mf-seasons="2" data-mf-episodes="24" data-mf-user-rating="8" data-mf-member-collection-count="3" data-mf-member-collection-name="Test" data-mf-genres="Akcja|Dokumentalny" data-mf-year="2024"><div class="cardBox"><div class="cardScalable" style="width:140px;height:210px"><a class="cardImageContainer"></a><button class="itemAction" data-action="resume"></button></div><div class="cardText-first">Serial</div></div></div></div></body></html>'''
def render(b,web,w,h):
 home=(web/'home.js').read_text();home=home[:home.rindex("  if(document.readyState==='loading')")]+"  window.MisioFlixAppearanceCard=makeCard;window.testWatchlist=makeWatchlistCard;window.testResume=resumeTile;\n})();"
 client=(web/'client.js').read_text();client=client[:client.rindex("  if(document.readyState==='loading')")]+"  window.testNative=card=>{attachOverlay(card);attachDescription(card,'Przykładowy opis');makeNativeLibraryInfo(card);decorateDetailPlay(card);};\n})();"
 page=b.new_page(viewport={'width':w,'height':h});errors=[];page.on('pageerror',lambda e: errors.append(str(e)))
 page.set_content(HTML)
 for f in ['theme.css','language-flags.css']:page.add_style_tag(path=str(web/f))
 page.evaluate('''() => {location.hash='/mixed?parentId='+ 'd'.repeat(32);window.ApiClient={getCurrentUserId:()=> 'a'.repeat(32),accessToken:()=> 'token',serverId:()=> 'e'.repeat(32)};window.fetch=async()=>({ok:true,json:async()=>({appearance:null})});}''')
 page.add_script_tag(path=str(web/'marks.js'));page.add_script_tag(content=home);page.add_script_tag(content=client)
 page.evaluate('''() => {const item={id:'c'.repeat(32),serverId:'e'.repeat(32),type:'Series',title:'Test',year:2024,seasons:2,episodes:24,userRating:8,memberCollectionCount:3,memberCollectionName:'Test',genres:['Akcja','Dokumentalny'],description:'Przykładowy opis',matchedAlias:'Alias'};let native=document.querySelector('#native'),box=native.querySelector('.cardBox'),link=native.querySelector('.cardImageContainer'),title=native.querySelector('.cardText-first');window.oldNative=[box,link,title];for (const x of [item,{...item,anime:true},{...item,type:'Movie'},{...item,type:'BoxSet',collectionCount:3},{...item,year:null,seasons:null,episodes:null,memberCollectionCount:0,userRating:null,genres:[]}])document.querySelector('#rail').append(MisioFlixAppearanceCard(x));document.querySelector('#watchlist').append(testWatchlist(item));document.querySelector('#resume').append(testResume({item,resumeId:'f'.repeat(32),resumeType:'Episode',season:1,episode:2,positionTicks:123}));testNative(native);window.firstOverlay=native.querySelector('.mf-native-overlay');testNative(native);}''')
 assert page.evaluate('''() => {const n=document.querySelector('#native');return ['.cardBox','.cardImageContainer','.cardText-first'].every((s,i)=>n.querySelector(s)===window.oldNative[i])&&n.querySelector('.mf-native-overlay')===window.firstOverlay}''')
 assert not errors,errors
 # Canonicalize attributes (order of assignments is not a semantic difference).
 snapshot=page.evaluate('''() => {function node(n){return n.nodeType===3?n.nodeValue:n.nodeType===1?[n.tagName,[...n.attributes].map(a=>[a.name,a.value]).sort((a,b)=>a[0].localeCompare(b[0])),[...n.childNodes].map(node)]:null}return ['#rail','#watchlist','#resume','#native'].map(s=>node(document.querySelector(s)))}''')
 # Compare visible geometry as well, keeping the same CSS and window size.
 geometry=page.evaluate('''() => [...document.querySelectorAll('#rail .mf-home-card,#rail .mf-home-poster,#rail .mf-home-stats,#rail .mf-home-card-body,#watchlist .mf-home-card,#resume .mf-home-resume-card,#native .mf-native-overlay')].map(e=>{const r=e.getBoundingClientRect();return [e.className,r.x,r.y,r.width,r.height,getComputedStyle(e).display]})''')
 page.close();return snapshot,geometry
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 for w,h in [(390,844),(844,390),(768,1024),(1900,900)]:
  old=render(b,BASE,w,h);new=render(b,W,w,h)
  assert old[0]==new[0],f'DOM mismatch at {w}x{h}'
  assert old[1]==new[1],f'geometry mismatch at {w}x{h}'
  print(f'PASS {w}x{h}: equivalent DOM and geometry; native node identity retained',flush=True)
 b.close()
