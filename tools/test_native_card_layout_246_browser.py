"""Synthetic large native library: real client decoration, geometry and info actions."""
from pathlib import Path
import os, json
from playwright.sync_api import sync_playwright
WEB=Path(__file__).resolve().parents[1]/'src/Jellyfin.Plugin.MisioFlix/Web'
source=(WEB/'client.js').read_text(); source=source[:source.rindex("  if(document.readyState==='loading')")]+"  window.testMarkCards=markCards;\n})();"
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 page=b.new_page(viewport={'width':1528,'height':682});page.set_content('<html class="misioflix-skin"><body><div class="itemsContainer" id="cards"></div></body></html>');page.add_style_tag(path=str(WEB/'theme.css'))
 page.add_style_tag(content='#cards{display:grid;grid-template-columns:repeat(7,190px);gap:10px}.card{width:190px}.cardBox{position:relative}.cardScalable{height:250px;position:relative}.cardImageContainer{height:100%}.cardText-first{height:22px}')
 page.evaluate('''() => {location.hash='/list?parentId='+ 'a'.repeat(32);document.querySelector('#cards').innerHTML=Array.from({length:711},(_,i)=>`<article class="card" data-id="${i.toString(16).padStart(32,'0')}" data-type="Series"><div class="cardBox"><div class="cardScalable"><div class="cardImageContainer"></div></div><div class="cardText-first">Tytuł ${i}</div><div class="cardText-secondary">2025</div></div></article>`).join('');window.MisioFlixOpenCardInfo=(item)=>window.openedItem=item;}''')
 page.add_script_tag(path=str(WEB/'marks.js'));page.add_script_tag(content=source)
 result=page.evaluate('''async () => {const t=performance.now();testMarkCards();const first=performance.now()-t;const t2=performance.now();testMarkCards();const repeat=performance.now()-t2;await new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r)));const buttons=[...document.querySelectorAll('.mf-native-info-button')];const misplaced=buttons.filter(b=>{const box=b.parentElement,title=box.querySelector('.cardText-first');return Math.abs(b.getBoundingClientRect().top-title.getBoundingClientRect().top-2)>2;}).length;buttons[710].click();return {first,repeat,count:buttons.length,misplaced,clicked:window.openedItem?.id}}''')
 assert result['count']==711 and result['misplaced']==0 and result['clicked']==format(710,'032x'),result
 print('PASS 711 native cards:',json.dumps(result),flush=True)
 b.close()
