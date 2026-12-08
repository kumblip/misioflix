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
  # Unrelated DOM content cannot trigger a new full flag scan.
  page.wait_for_timeout(500)
  before=page.evaluate('MisioFlixFlagScanStats()')
  detailBefore=page.evaluate('MisioFlixDetailScheduleStats()')
  page.evaluate('''()=>{const p=document.querySelector('#probe');for(let i=0;i<30;i++)p.append(document.createElement('span'));}''')
  page.wait_for_timeout(450)
  after=page.evaluate('MisioFlixFlagScanStats()');assert before==after,(before,after)
  detailAfter=page.evaluate('MisioFlixDetailScheduleStats()');assert detailAfter['scheduled']==detailBefore['scheduled'] and detailAfter['skipped']>detailBefore['skipped'],(detailBefore,detailAfter)
  # Insert a real poster within the own library grid; the existing renderer's
  # markup remains unchanged. Only the new poster needs flags and MAL paint.
  page.evaluate('''()=>{const wrapper=document.createElement('div');wrapper.className='mf-home-card';wrapper.id='mf259-new-card';const poster=document.createElement('a');poster.className='mf-home-poster';poster.setAttribute('data-mf-item-id','00000000000000000000000000000001');wrapper.append(poster);document.querySelector('.mf-own-library-grid').append(wrapper);}''')
  page.locator('#mf259-new-card .mf-language-flags').wait_for(timeout=5000)
  page.wait_for_timeout(350)
  stats=page.evaluate('({flags:MisioFlixFlagScanStats(),mal:MisioFlixMalPaintStats()})');assert stats['flags']['partial']>before['partial'] and stats['mal']['partial']>0,stats
  print('PASS targeted flag and MAL paint',stats,flush=True)
  page.add_script_tag(path=str(WEB/'diagnostics.js'))
  assert page.evaluate('MisioFlixDiagnosticSession.setEnabled(true)')
  # Native player can appear without updating the hash. No media network
  # playback is needed to exercise real DOM visibility and recorder routing.
  page.evaluate('''()=>{const shell=document.createElement('div');shell.className='videoPlayerContainer';shell.id='mf259-test-player';shell.style.cssText='position:fixed;inset:0;z-index:999999;background:black';const v=document.createElement('video');v.style.cssText='width:640px;height:360px';shell.append(v);document.body.append(shell);v.dispatchEvent(new Event('playing',{bubbles:true}));}''')
  page.wait_for_function('MisioFlixPlayerActive()&&!document.documentElement.classList.contains("misioflix-skin")')
  page.evaluate('MisioFlixDiagnosticSession.mark("playback")')
  report=page.evaluate('MisioFlixDiagnosticSession.snapshot()');assert report['performance']['timeline'][-1]['route']=='player',report['performance']['timeline'][-1]['route']
  page.evaluate('''()=>{const img=document.createElement('img');document.querySelector('#mf259-test-player').append(img);img.dispatchEvent(new Event('error'));}''')
  report=page.evaluate('MisioFlixDiagnosticSession.snapshot()');assert any('player|error|element:img|resource'==x['key'] for x in report['performance']['errors']),report['performance']['errors']
  page.evaluate('document.querySelector("#mf259-test-player").remove()')
  page.wait_for_function('!MisioFlixPlayerActive()&&document.documentElement.classList.contains("misioflix-skin")')
  page.evaluate('MisioFlixDiagnosticSession.mark("library")')
  report=page.evaluate('MisioFlixDiagnosticSession.snapshot()');assert report['performance']['timeline'][-1]['route']=='own-library'
  print('PASS native player visible with unchanged hash, route classification, resource error, recovery',flush=True)
  # A real details hash must still schedule the detail module, even if its native DOM arrives later.
  beforeDetail=page.evaluate('MisioFlixDetailScheduleStats().scheduled')
  page.evaluate('location.hash="#/details?id="+"1".repeat(32)')
  page.wait_for_function('(n)=>MisioFlixDetailScheduleStats().scheduled>n',arg=beforeDetail)
  print('PASS detail-route scheduling and skip outside details',flush=True)
  assert not errors,errors
  browser.close()
