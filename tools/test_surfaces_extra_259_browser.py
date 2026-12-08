"""Chromium, real decorators, representative production markup and mocked authorized reads."""
from pathlib import Path
import os
from playwright.sync_api import sync_playwright
ROOT=Path(__file__).resolve().parents[1]; WEB=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 for name in ('library','library-rail','proposal-rail','library-popout','proposal-popout'):
  page=b.new_page(viewport={'width':1400,'height':900});errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
  if name=='library':markup='<main id="mf-home-0412" class="mf-own-library-root"><div id="grid" class="mf-own-library-grid"></div></main>'
  elif name.endswith('rail'):markup='<main id="mf-home-0412"><section class="mf-home-shelf'+(' mf-home-genre-shelf' if name=='proposal-rail' else '')+'"><div id="grid" class="mf-home-shelf-scroll"></div></section></main>'
  else:markup='<main id="mf-home-0412"></main><section role="dialog" class="mf-home-search-dialog mf-home-recommendation-dialog"><div id="grid" class="mf-home-search-grid mf-home-recommendation-grid"></div></section>'
  page.set_content('<html><body>'+markup+'<div id="probe"></div><style>#grid{display:grid;grid-template-columns:repeat(8,100px)}.mf-home-poster{display:block;width:90px;height:80px}</style></body></html>')
  page.evaluate('''()=>{location.hash='#/home';window.requests=[];window.testUid='a'.repeat(32);window.ApiClient={getCurrentUserId:()=>testUid,accessToken:()=>testUid,serverId:()=> 'server'};window.fetch=async url=>{const u=new URL(url,'http://mock.invalid');if(u.pathname.endsWith('/local-watch')){const ids=u.searchParams.get('ids').split(',');requests.push(ids);return {ok:true,json:async()=>ids.map(id=>({id,type:'Series',watchStatus:'unwatched',count:2,round:3}))};}return {ok:true,json:async()=>({items:[],hidden:[]})};};window.addCard=i=>{const c=document.createElement('article');c.className='mf-home-card';const a=document.createElement('a');a.className='mf-home-poster';a.dataset.mfItemId=i.toString(16).padStart(32,'0');a.dataset.mfMalId=String(i);c.append(a);document.querySelector('#grid').append(c);return a;};for(let i=1;i<=40;i++)addCard(i);}''')
  for js in ('catalog-rules.js','marks.js','local-watch.js','mal.js'):page.add_script_tag(path=str(WEB/js))
  page.wait_for_function('document.querySelectorAll("[data-mf-round-count=\\"2\\"]").length===40');page.wait_for_timeout(1200)
  before=page.evaluate('({local:MisioFlixLocalWatchScanStats(),mal:MisioFlixMalPaintStats(),requests:requests.length})')
  page.evaluate('addCard(1).id="new-poster"')
  page.wait_for_function('document.querySelector("#new-poster").dataset.mfRoundCount==="2"');page.wait_for_timeout(300)
  after=page.evaluate('({local:MisioFlixLocalWatchScanStats(),mal:MisioFlixMalPaintStats(),requests:requests.length})')
  assert after['local']['full']==before['local']['full'] and after['local']['candidates']==before['local']['candidates']+1,(name,before,after)
  assert after['mal']['full']==before['mal']['full'] and after['mal']['candidates']==before['mal']['candidates']+1,(name,before,after)
  assert after['requests']==before['requests'],(name,before,after)
  assert not errors,errors
  print('PASS',name,'one new poster, one candidate in each decorator, no additional API request',flush=True)
  page.close()
 b.close()
