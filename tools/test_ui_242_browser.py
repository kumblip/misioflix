"""MAL total metadata and native watched badge regression; no real API writes."""
from pathlib import Path
import os, sys
from playwright.sync_api import sync_playwright
W=Path(__file__).resolve().parents[1]/'src/Jellyfin.Plugin.MisioFlix/Web'
source=(W/'mal.js').read_text();mal=source[:source.rindex("  if(document.readyState==='loading')")]+"})();"
with sync_playwright() as p:
    browser=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
    page=browser.new_page();page.route('**/*',lambda route:route.abort());errors=[];page.on('pageerror',lambda error:errors.append(str(error)))
    page.set_content('''<html class="misioflix-skin"><body><div id="host"></div><div id="managed" class="card" data-mf-card="1" data-mf-overlay-ready="1" data-mf-local-media="1" data-mf-watch="started"><div class="cardIndicators"><div class="playedIndicator indicator">✓</div><div class="countIndicator">4</div></div><button data-played="true">Obejrzany</button></div><div id="anime" class="card" data-mf-card="1" data-mf-overlay-ready="1" data-mf-anime="1"><div class="playedIndicator">✓</div></div><div id="unmanaged" class="card"><div class="playedIndicator">✓</div></div></body></html>''')
    page.add_style_tag(path=str(W/'theme.css'))
    for id in ['managed','anime']:assert page.locator('#'+id+' .playedIndicator').evaluate('e=>getComputedStyle(e).display')=='none'
    assert page.locator('#unmanaged .playedIndicator').evaluate('e=>getComputedStyle(e).display')!='none'
    assert page.locator('#managed .countIndicator').evaluate('e=>getComputedStyle(e).display')!='none'
    assert page.locator('#managed button').get_attribute('data-played')=='true'
    assert page.locator('#managed').get_attribute('data-mf-watch')=='started'
    page.evaluate('''() => {window.ApiClient={getCurrentUserId:()=> 'f'.repeat(32),accessToken:()=> 'test'};window.calls=[];window.total=12;window.entry=null;window.fetch=async (url,opts={})=>{calls.push([url,opts.method||'GET',opts.body?JSON.parse(opts.body):null]);let result=url.includes('/api/viewing-history/')?{}:url.includes('/api/mal/item?')?{connected:true,malId:123,totalEpisodes:total,entry}:url.includes('/api/mal/update')?{status:'completed',score:6,episodes_watched:2}:{};return {ok:true,json:async()=>result};};}''')
    page.add_script_tag(path=str(W/'catalog-rules.js'));page.add_script_tag(content=mal)
    page.evaluate("async()=>{await MisioFlixMountPopupMal(document.querySelector('#host'),{id:'a'.repeat(32),type:'Series'},()=>true,{editorOpen:true})}")
    panel=page.locator('.mf-mal-popup-panel');field=panel.locator('.mf-mal-field').filter(has_text='Obejrzane odcinki')
    assert field.inner_text().startswith('Obejrzane odcinki (Łącznie w MAL: 12)');assert field.locator('input').input_value()==''
    assert page.evaluate("calls.every(c=>c[1]==='GET')")
    page.evaluate("total=24;entry={status:'completed',score:6,episodes_watched:2}")
    panel.get_by_role('button',name='Odśwież z MAL').click();page.wait_for_function("document.querySelector('.mf-mal-form').textContent.includes('Łącznie w MAL: 24')")
    assert field.locator('input').input_value()=='2'
    panel.get_by_role('button',name='Zapisz w MAL').click();page.wait_for_function("calls.some(c=>c[1]==='POST')")
    payload=page.evaluate("calls.find(c=>c[1]==='POST')[2]");assert payload['episodesWatched'] is None and payload['timesRewatched'] is None and 'totalEpisodes' not in payload
    page.wait_for_function("document.querySelector('.mf-mal-save-message').textContent.includes('Zapisano')")
    page.evaluate('total=0');panel.get_by_role('button',name='Odśwież z MAL').click();page.wait_for_function("document.querySelector('.mf-mal-form').textContent.includes('Łączna liczba w MAL: brak danych')")
    assert not errors,errors
    print('PASS: MAL total 12/24/unknown, unlisted title, unchanged explicit save, native indicator hidden only on managed cards')
    if len(sys.argv)>1:
        # Optional local HTML capture; never include private library content in source or tests.
        html=Path(sys.argv[1]).read_text()
        page.set_content('<html class="misioflix-skin"><body>'+html+'</body></html>');page.add_style_tag(path=str(W/'theme.css'))
        rows=page.locator('.card[data-index]').count();badges=page.locator('.card[data-index] .playedIndicator');assert rows==68 and badges.count()==2
        assert badges.evaluate_all('els=>els.every(e=>getComputedStyle(e).display==="none")')
        print(f'PASS: supplied HTML, {rows} cards, {badges.count()} native indicators hidden')
    browser.close()
