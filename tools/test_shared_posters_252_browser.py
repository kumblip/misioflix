"""Chromium: actual card renderer, own-library, popout and carousel paths.
Authenticated APIs and image transport are simulated. No claim of live Jellyfin traffic.
"""
from pathlib import Path
import json, os, subprocess
from playwright.sync_api import sync_playwright
ROOT=Path(__file__).resolve().parents[1]; WEB=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'
source=(WEB/'home.js').read_text()
start=source.index("  if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',start,{once:true});")
source=source[:start]+'''  owner=currentToken();
const host=document.querySelector('main'),lib='a'.repeat(32),server='c'.repeat(32),id=n=>n.toString(16).padStart(32,'0');
function shell(){homeRoot=own('section','mf-home-0412');homeHost=host;host.append(homeRoot);homeRoot.append(own('button','','Otwórz'));}
window.openLib=()=>{location.hash=ownLibraryHref(lib);mountOwnLibraryPage(host,ownLibraryRoute());};
window.closeLib=()=>{closeOwnLibraryPage();location.hash='#/home';};
window.openRail=async proposal=>{shell();const area=own('div','mf-home-rows'+(proposal?' mf-home-recommendations':''));homeRoot.appendChild(area);const pool=Array.from({length:10},(_,i)=>({id:id(i+1)}));const r=proposal?recommendationShelf('Test',pool):shelfShell({id:lib,name:'Test',category:'anime',href:''});if(proposal){r.mode='latest';r.ordered=pool;r.base=pool;r.needsLoad=true;}area.append(r.section);window.testRow=r;return proposal?loadRecommendationPage(r,true):loadShelf(r,'latest',true);};
window.closeRail=unmountHome;
window.openPopup=lib=>{shell();openRecommendationListing({genre:'Test',isLibrary:lib,mode:'latest',ordered:Array.from({length:10},(_,i)=>({id:id(i+1)}))});};
window.closePopup=()=>{closeSearch();unmountHome();};
window.sharedTest={stats:sharedPosterStats,clear:clearSharedPosters,offer:offerSharedPoster,take:takeSharedPoster,track:trackPoster,make:makeCard,scope:sharedPosterIdentity};
// Exercise the actual production invalidation callback with the same event.
window.addEventListener('misioflix-language-index-revision',clearSharedPosters);document.addEventListener('visibilitychange',clearSharedPosters);
})();'''
setup='''()=>{window.test={uid:'e'.repeat(32),token:'token',calls:[],deny:false,assignments:new WeakMap()};window.ApiClient={accessToken:()=>test.token,getCurrentUserId:()=>test.uid,serverId:()=> 'c'.repeat(32)};
const id=n=>n.toString(16).padStart(32,'0'),lib='a'.repeat(32),items=Array.from({length:10},(_,i)=>({id:id(i+1),title:'Tytuł '+(i+1),description:'Opis testowy',type:'Series',anime:true,year:2024,seasons:2,episodes:24,hasPrimary:true,genres:['Akcja'],watchStatus:'unwatched',date_added:String(10-i).padStart(6,'0'),has_image:true}));
window.fetch=async (url,options)=>{const u=new URL(String(url),'http://mock.invalid'),path=u.pathname.replace('/MisioFlix/api','');test.calls.push(path);let data=[];let code=200;
if(path==='/home/libraries')data=test.deny?[]:[{id:lib,name:'Anime',category:'anime',href:'#/mixed?topParentId='+lib,catalogRevision:'1:audio:1'}];
else if(path==='/catalog')data={items};
else if(path==='/home/shelf')data={items,hasMore:false,nextStartIndex:10};
else if(path==='/home/recommendation-cards'||path==='/home/library-cards'){data=items.filter(x=>u.searchParams.get('ids').split(',').includes(x.id));if(test.deny){code=403;data=[];}}
return {ok:code===200,status:code,json:async()=>structuredClone(data)};};
const d=Object.getOwnPropertyDescriptor(HTMLImageElement.prototype,'src');Object.defineProperty(HTMLImageElement.prototype,'src',{...d,set(v){test.assignments.set(this,(test.assignments.get(this)||0)+1);return d.set.call(this,v);}});location.hash='#/home';}'''
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 page=b.new_page(viewport={'width':1528,'height':682});errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
 page.route('http://mock.invalid/**',lambda r:r.fulfill(status=200,content_type='image/svg+xml',body='<svg xmlns="http://www.w3.org/2000/svg" width="320" height="480"><rect width="320" height="480" fill="blue"/></svg>'))
 page.set_content('<html class="misioflix-skin"><head><base href="http://mock.invalid/"></head><body><main id="indexPage"></main></body></html>');page.add_style_tag(path=str(WEB/'theme.css'))
 for scope in ['library','libraryRail','proposalRail','libraryPopup','proposalPopup']:
  css=subprocess.check_output(['node','-e',"const a=require(process.argv[1]);let [v,c]=JSON.parse(process.argv[2]);process.stdout.write(a.cssFor(v,c,a.defaults(v,c)))",str(WEB/'appearance.js'),json.dumps(['desktop',scope])],text=True);page.add_style_tag(content=css)
 page.evaluate(setup)
 for js in ['marks.js','catalog-rules.js']:page.add_script_tag(path=str(WEB/js))
 page.add_script_tag(content=source)
 selector='.mf-home-cover[src*="00000000000000000000000000000001/"]'
 page.evaluate('openLib()');page.locator(selector).first.wait_for(timeout=10000)
 page.wait_for_function('(s)=>{const x=document.querySelector(s);return x?.complete&&x.naturalWidth===320}',arg=selector)
 page.evaluate('(s)=>{test.original=document.querySelector(s);test.originalSrc=test.original.getAttribute("src")}',selector)
 page.evaluate('closeLib()');assert page.evaluate('sharedTest.stats().size')>0
 for label,op,close in [('proposal rail','openRail(true)','closeRail()'),('library rail','openRail(false)','closeRail()'),('library popup','openPopup(true)','closePopup()'),('proposal popup','openPopup(false)','closePopup()')]:
  page.evaluate(op);page.locator(selector).first.wait_for(timeout=10000)
  assert page.evaluate('(s)=>document.querySelector(s)===test.original',selector),label
  assert page.evaluate('test.assignments.get(test.original)===1&&test.original.getAttribute("src")===test.originalSrc'),label
  page.evaluate(close);assert page.evaluate('!test.original.isConnected')
  print('PASS same loaded poster across',label,flush=True)
 page.evaluate('openLib()');page.locator(selector).first.wait_for(timeout=10000);assert page.evaluate('(s)=>document.querySelector(s)===test.original',selector)
 assert page.evaluate('test.calls.filter(x=>x==="/home/library-cards").length')>=2
 print('PASS five surfaces, authenticated library-card fetch remains mandatory',page.evaluate('sharedTest.stats()'),flush=True)
 page.evaluate('closeLib();test.uid="f".repeat(32);sharedTest.scope()');assert page.evaluate('sharedTest.stats().size')==0
 page.evaluate('openLib()');page.locator(selector).first.wait_for(timeout=10000);assert page.evaluate('(s)=>document.querySelector(s)!==test.original',selector)
 page.wait_for_function('(s)=>document.querySelector(s)?.naturalWidth===320',arg=selector)
 page.evaluate('closeLib();dispatchEvent(new Event("misioflix-language-index-revision"))');assert page.evaluate('sharedTest.stats().size')==0
 page.evaluate('openLib()');page.wait_for_function('(s)=>document.querySelector(s)?.naturalWidth===320',arg=selector)
 page.evaluate('closeLib();test.deny=true;openLib()');page.get_by_role('heading',name='Biblioteka niedostępna').wait_for(timeout=10000);assert page.locator(selector).count()==0
 assert page.evaluate('sharedTest.stats().size')==0
 print('PASS account isolation, index revision and denied library',flush=True)
 page.evaluate('closeLib();test.deny=false;sharedTest.clear()')
 # Exercise exact limits with actual loaded images; do not simulate browser memory.
 page.evaluate('''async()=>{for(let i=100;i<140;i++){const img=new Image(),url='/Items/'+i.toString(16).padStart(32,'0')+'/Images/Primary?maxHeight=480&quality=84';sharedTest.track(img,url);img.src=url;await img.decode();sharedTest.offer(img);}}''')
 stats=page.evaluate('sharedTest.stats()');assert stats['size']<=24 and stats['estimatedBytes']<=24*1024*1024 and stats['size']>0,stats
 page.evaluate('''()=>{const img=new Image();sharedTest.track(img,'/bad');sharedTest.offer(img)}''');assert page.evaluate('sharedTest.stats().size')==stats['size']
 assert not errors,errors
 print('PASS bounded shared pool, incomplete image rejected',stats,flush=True)
 b.close()
