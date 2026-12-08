"""Real carousel loaders and browser long-task observer, mocked API."""
from pathlib import Path
# Reuse the production carousel fixture with its test-only private entry point.
fixture=Path(__file__).with_name('test_virtual_rails_252_browser.py')
exec(compile(fixture.read_text().split('with sync_playwright() as p:',1)[0],str(fixture),'exec'))
source=source.rsplit('})();',1)[0]+'''window.MisioFlixAdaptiveStats=adaptiveStats;startAdaptiveObserver();})();'''
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 for proposal in (False,True):
  page=b.new_page(viewport={'width':1528,'height':682},reduced_motion='reduce');errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
  page.set_content('<html class="misioflix-skin"><body><main class="mf-home-0412"></main></body></html>');page.add_style_tag(path=str(WEB/'theme.css'))
  cat='proposalRail' if proposal else 'libraryRail'
  css=subprocess.check_output(['node','-e',"const a=require(process.argv[1]);let c=process.argv[2];process.stdout.write(a.cssFor('desktop',c,a.defaults('desktop',c)))",str(WEB/'appearance.js'),cat],text=True);page.add_style_tag(content=css)
  page.evaluate(setup)
  for js in ['marks.js','catalog-rules.js']:page.add_script_tag(path=str(WEB/js))
  page.add_script_tag(content=source)
  page.evaluate('proposal=>makeTest(proposal,1000)',proposal)
  page.evaluate('async()=>{while(row.hasMore)await nextTest()}')
  page.wait_for_function('row.scroll.dataset.mfVirtualRailTotal==="1000"')
  page.wait_for_function('MisioFlixAdaptiveStats().cpuHoldMs===0&&MisioFlixAdaptiveStats().readHoldMs===0',timeout=15000)
  # Real browser CPU pressure. Do not trigger a new mount until we jump.
  page.evaluate('''()=>{setTimeout(()=>{const t=performance.now();while(performance.now()-t<180){}},50);}''')
  page.wait_for_function('MisioFlixAdaptiveStats().cpuHoldMs>1000',timeout=8000)
  before=page.evaluate('({width:row.scroll.scrollWidth,requests:test.calls.length})')
  page.evaluate('row.scroll.scrollLeft=row.scroll.scrollWidth/2')
  page.wait_for_function('row.scroll.dataset.mfVirtualRailBuffer==="1"&&[...row.scroll.querySelectorAll(".mf-home-card-title")].some(n=>+n.textContent.split(" ").pop()>490)')
  def window_info():
   return page.evaluate('''()=>{let s=row.scroll,r=s.getBoundingClientRect();return {count:+s.dataset.mfVirtualRailMounted,width:s.scrollWidth,requests:test.calls.length,visible:[...s.querySelectorAll('.mf-home-card')].filter(n=>{const v=n.getBoundingClientRect();return v.left<r.right&&v.right>r.left}).length};}''')
  narrow=window_info();assert narrow['visible']>0 and narrow['width']==before['width'] and narrow['requests']==before['requests'],(before,narrow)
  page.wait_for_function('row.scroll.dataset.mfVirtualRailBuffer==="2"',timeout=15000)
  page.wait_for_timeout(100);wide=window_info()
  assert wide['count']>narrow['count'] and wide['visible']==narrow['visible'] and wide['width']==narrow['width'] and wide['requests']==narrow['requests'],(narrow,wide)
  assert not errors,errors
  print('PASS',cat,'actual long task, constrained and recovered',narrow,wide,flush=True)
  page.close()
 b.close()
