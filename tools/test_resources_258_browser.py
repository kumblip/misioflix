"""Real Chromium DOM and full injected modules, mock API (not live Jellyfin)."""
from pathlib import Path
import ast,os,subprocess
from playwright.sync_api import sync_playwright
ROOT=Path(__file__).resolve().parents[1]; WEB=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'
fixture=ast.parse((ROOT/'tools/test_own_library_250_browser.py').read_text())
constants={node.targets[0].id:ast.literal_eval(node.value) for node in fixture.body if isinstance(node,ast.Assign) and isinstance(node.targets[0],ast.Name) and node.targets[0].id in ('setup','style_script')}
ID='a'*32;OTHER='b'*32;NEW='d'*32;SERVER='c'*32
with sync_playwright() as p:
  browser=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
  page=browser.new_page(viewport={'width':1528,'height':682});errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
  page.set_content('<html class="misioflix-skin"><body><main id="indexPage" style="height:100vh;overflow-y:auto"></main><div id="probe"></div></body></html>')
  page.add_style_tag(path=str(WEB/'theme.css'));page.add_style_tag(content=subprocess.check_output(['node','-e',constants['style_script'],str(WEB/'appearance.js'),'1528','682'],text=True))
  page.evaluate(constants['setup'],{'id':ID,'other':OTHER,'added':NEW,'server':SERVER,'route':f'#/home?mfLibrary={ID}&serverId={SERVER}','size':603})
  for js in ('catalog-rules.js','marks.js','client.js','home.js','details.js','library-scroll.js','mal.js','local-watch.js','language-flags.js'):
    page.add_script_tag(path=str(WEB/js))
  card=page.locator('[data-mf-own-library-index="0"][data-mf-own-library-item]')
  card.wait_for(timeout=10000);card.locator('.mf-language-flags').wait_for(timeout=10000)
  page.wait_for_function('document.querySelector(`[data-mf-own-library-index="0"] .mf-home-poster`)?.getAttribute("data-mf-round-count")==="2"')
  page.wait_for_timeout(300)
  stats=page.evaluate('MisioFlixBodyObserverStats()');assert stats['subscribers']==7 and stats['nativeObservers']==1,stats
  print('PASS seven actual modules share one body observer',stats,flush=True)
  # Native observer record semantics: each subscription receives only its requested attribute names.
  result=page.evaluate('''async()=>{
    const probe=document.getElementById('probe'),a=[],b=[],c=[];
    const x=new MisioFlixBodyObserver(rs=>a.push(...rs.filter(r=>r.target===probe).map(r=>r.attributeName||r.type)));
    const y=new MisioFlixBodyObserver(rs=>b.push(...rs.filter(r=>r.target===probe).map(r=>r.attributeName||r.type)));
    const z=new MisioFlixBodyObserver(rs=>c.push(...rs.filter(r=>r.target===probe).map(r=>r.attributeName||r.type)));
    x.observe(document.body,{childList:true,subtree:true,attributes:true,attributeFilter:['data-probe-a']});
    y.observe(document.body,{childList:true,subtree:true,attributes:true,attributeFilter:['data-probe-b']});
    z.observe(probe,{attributes:true,attributeFilter:['data-probe-b']});
    probe.setAttribute('data-probe-a','1');probe.setAttribute('data-probe-b','1');probe.append(document.createElement('span'));
    await new Promise(r=>setTimeout(r,20));x.disconnect();y.disconnect();z.disconnect();return {a,b,c,stats:MisioFlixBodyObserverStats()};
  }''')
  assert result['a']==['data-probe-a','childList'] and result['b']==['data-probe-b','childList'] and result['c']==['data-probe-b'],result
  assert result['stats']['subscribers']==7
  print('PASS attribute isolation, scoped native fallback and unsubscribe',flush=True)
  # The first even/odd subtitle selection still includes item 1; keep exact card and flag nodes.
  page.evaluate('''()=>{test.first=document.querySelector('[data-mf-own-library-index="0"]');test.flag=test.first.querySelector('.mf-language-flags');}''')
  page.locator('.mf-own-library-field select').nth(2).select_option('other')
  page.wait_for_function('document.querySelector(".mf-own-library-grid").dataset.mfOwnLibraryTotal==="302"')
  card.wait_for();page.wait_for_timeout(350)
  result=page.evaluate('''()=>{const first=document.querySelector('[data-mf-own-library-index="0"]');return {same:first===test.first,flag:first.querySelector('.mf-language-flags')===test.flag,title:first.querySelector('.mf-home-card-title').textContent,round:first.querySelector('.mf-home-poster').dataset.mfRoundCount,reused:MisioFlixRetainedFilterStats().retained};}''')
  assert result['same'] and result['flag'] and result['title']=='Tytuł 1' and result['round']=='2' and result['reused']>0,result
  card.locator('.mf-home-card-info-button').click();page.wait_for_function('!!document.querySelector(".mf-home-card-info-active")')
  print('PASS exact mounted card, flag, round and info control retained across filter',result,flush=True)
  assert not errors,errors
  browser.close()
