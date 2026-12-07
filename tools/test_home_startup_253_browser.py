"""Full, unmodified home.js entry point: cold start and SPA navigation.
Mock Jellyfin API only; no manual mount or exported internal functions.
"""
from pathlib import Path
import ast, os
from playwright.sync_api import sync_playwright
ROOT=Path(__file__).resolve().parents[1]
WEB=ROOT/'src/Jellyfin.Plugin.MisioFlix/Web'
# Reuse the authenticated own-library fixture without executing its test runner.
fixture=ast.parse((ROOT/'tools/test_own_library_250_browser.py').read_text())
setup=next(ast.literal_eval(n.value) for n in fixture.body if isinstance(n,ast.Assign) and any(isinstance(t,ast.Name) and t.id=='setup' for t in n.targets))
ID='a'*32;SERVER='c'*32
with sync_playwright() as p:
    browser=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
    for mode in ('home','late-auth','native-library'):
        page=browser.new_page(viewport={'width':1528,'height':682});errors=[]
        page.on('pageerror',lambda e:errors.append(str(e)))
        page.set_content(f'<html class="misioflix-skin"><body><header id="native-menu"><a id="native-anime" href="#/mixed?topParentId={ID}&collectionType=mixed">Anime PL</a></header><main id="indexPage"><section>Natywny Home</section></main></body></html>')
        page.add_style_tag(path=str(WEB/'theme.css'))
        page.evaluate(setup,{'id':ID,'other':'b'*32,'added':'d'*32,'server':SERVER,'route':'#/home' if mode!='native-library' else '#/mixed?topParentId='+ID,'size':120})
        if mode=='late-auth':page.evaluate('window.savedApi=window.ApiClient;delete window.ApiClient')
        for js in ['catalog-rules.js','marks.js','home.js']:page.add_script_tag(path=str(WEB/js))
        if mode=='late-auth':page.evaluate('window.ApiClient=window.savedApi;document.body.appendChild(document.createElement("div"))')
        if mode=='native-library':page.evaluate('location.hash="#/home"')
        page.locator('.mf-home-resume-shelf').wait_for(timeout=5000)
        page.wait_for_function('test.calls.some(x=>x.path==="/home/resume")&&test.calls.some(x=>x.path==="/home/watchlist")',timeout=5000)
        assert page.locator('.mf-home-resume-shelf').count()==1
        assert page.locator('.mf-home-watchlist-shelf').count()==1
        page.wait_for_function('document.querySelector("#native-anime").getAttribute("href").includes("mfLibrary=")')
        page.locator('#native-anime').click()
        page.locator('.mf-own-library-grid > .mf-home-card').first.wait_for(timeout=5000)
        assert page.locator('.mf-home-resume-shelf').count()==0
        page.evaluate('location.hash="#/home"')
        page.locator('.mf-home-resume-shelf').wait_for(timeout=5000)
        page.wait_for_function('test.calls.filter(x=>x.path==="/home/resume").length>=2')
        assert page.locator('.mf-own-library-root').count()==0
        assert not errors,errors
        print('PASS full home startup and round trip:',mode,flush=True)
        page.close()
    browser.close()
