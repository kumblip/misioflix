"""Mocked held first read: no offscreen placeholder rows; original geometry and data buffer."""
from pathlib import Path
from playwright.sync_api import sync_playwright
import ast,os,subprocess
root=Path(__file__).resolve().parents[1];web=Path(os.environ.get('MF_TEST_WEB',root/'src/Jellyfin.Plugin.MisioFlix/Web'));base=Path(os.environ.get('MF_BASE_WEB',str(web)))
fixture=ast.parse((root/'tools/test_own_library_250_browser.py').read_text());constants={n.targets[0].id:ast.literal_eval(n.value) for n in fixture.body if isinstance(n,ast.Assign) and isinstance(n.targets[0],ast.Name) and n.targets[0].id in ('setup','style_script')}
ID='a'*32;OTHER='b'*32;NEW='d'*32;SERVER='c'*32
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox']);results={}
 for name,src in [('base',base),('new',web)]:
  page=b.new_page(viewport={'width':1528,'height':682});errors=[];page.on('pageerror',lambda e:errors.append(str(e)));page.set_content('<html class="misioflix-skin"><body><main id="indexPage" style="height:100vh;overflow-y:auto"></main></body></html>');page.add_style_tag(path=str(src/'theme.css'));page.add_style_tag(content=subprocess.check_output(['node','-e',constants['style_script'],str(src/'appearance.js'),'1528','682'],text=True))
  page.evaluate(constants['setup'],{'id':ID,'other':OTHER,'added':NEW,'server':SERVER,'route':f'#/home?mfLibrary={ID}&serverId={SERVER}','size':603});page.evaluate('test.hold=true');
  for script in ('catalog-rules.js','marks.js','client.js','home.js'):page.add_script_tag(path=str(src/script))
  page.wait_for_function('typeof test.release==="function"');page.wait_for_timeout(150)
  cold=page.evaluate('''()=>({placeholder:document.querySelectorAll('.mf-own-library-grid .mf-own-library-placeholder').length,cards:document.querySelectorAll('.mf-own-library-grid .mf-home-card').length,height:document.querySelector('.mf-own-library-grid').getBoundingClientRect().height,stats:MisioFlixWindowWorkStats()})''');assert cold['placeholder']>0 and cold['cards']==0,cold
  page.evaluate('test.release()');page.locator('[data-mf-own-library-index="0"][data-mf-own-library-item]').wait_for(timeout=15000);page.wait_for_timeout(800)
  ready=page.evaluate('''()=>({placeholder:document.querySelectorAll('.mf-own-library-grid .mf-own-library-placeholder').length,cards:document.querySelectorAll('.mf-own-library-grid .mf-home-card').length,stats:MisioFlixWindowWorkStats()})''');assert ready['placeholder']==0 and ready['cards']>0,ready
  if name=='new':assert cold['stats']['placeholderSlotsDeferred']>0 and ready['stats']['readCount']>0 and ready['stats']['commitCount']>0,(cold,ready)
  results[name]={'cold':cold['placeholder'],'ready':ready['cards'],'height':cold['height'],'deferred':cold['stats'].get('placeholderSlotsDeferred')};assert not errors,errors;page.close()
 if base!=web:assert results['new']['cold']<results['base']['cold'] and abs(results['new']['height']-results['base']['height'])<2,results
 print('PASS cold viewport only, no empty extra rows, actual cards after release, full scroll geometry',results,flush=True);b.close()
