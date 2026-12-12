"use strict";
// Real Chromium image loading and layout, synthetic posters, not Jellyfin UI.
const assert=require('node:assert/strict'),http=require('node:http'),fs=require('node:fs'),path=require('node:path');
const {chromium}=require('playwright');
const source=fs.readFileSync(path.resolve(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web/diagnostics.js'),'utf8');
const homeSource=fs.readFileSync(path.resolve(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
const poolStart=homeSource.indexOf('  function imageFor('),poolEnd=homeSource.indexOf('  function ensureHomeCollectionPreviewObserver(){',poolStart),rendererStart=homeSource.indexOf('  let visiblePosterLoader;'),rendererEnd=homeSource.indexOf('    const stats=[];',rendererStart);
assert.ok(poolStart>=0&&poolEnd>poolStart&&rendererStart>poolEnd&&rendererEnd>rendererStart);
const rendererFixture=`(()=>{const owner='token',currentToken=()=>owner,registryIdentity=()=> 'server:user:'+owner,validId=id=>typeof id==='string'&&/^[a-f0-9]{32}$/.test(id),compactId=id=>id.replace(/-/g,''),own=(tag,cls)=>{const n=document.createElement(tag);n.className=cls;return n;},set=(n,k,v)=>{n.setAttribute(k,v);return n;},nativeDetails=()=> '#',queueHomeCollectionPreview=()=>{},adaptiveDelay=()=>0,recommendationCardInFlight=new Map(),rows=new Map(),recommendationRows=new Map(),adaptiveMetrics={posterSrcAssignments:0};let startupProbe=null;\n${homeSource.slice(poolStart,poolEnd)}\n${homeSource.slice(homeSource.indexOf('  function paintHomeCollectionPreview('),rendererStart)}\n${homeSource.slice(rendererStart,rendererEnd)}\nreturn link;}\nwindow.__mfRenderer={imageFor,makePoster,trackPoster,offerSharedPoster,sharedPosterStats,stats:()=>visiblePosterLoader?.stats(),note:(r,priority)=>visiblePosterLoader?.note(r,priority),stop:()=>{visiblePosterLoader?.stop();posterUpgradeLoader?.stop();},upgrades:()=>posterUpgradeLoader?.stats(),budget:()=>getPosterBudget(),mountPrimaryPoster,paintHomeCollectionPreview,shareDiscardedPosters,metrics:adaptiveMetrics,probe:p=>startupProbe={posterReplaced:p.replaced}};})();`;
const reference=process.env.MF_POSTER_REFERENCE?fs.readFileSync(process.env.MF_POSTER_REFERENCE,'utf8'):null;
const samples=Math.max(1,Number(process.env.MF_POSTER_SAMPLES)||3);
// Deterministic RGB PNG with a gradient and textured bands, no external asset.
const zlib=require('node:zlib');
const w=320,h=480,pixels=Buffer.alloc(h*(1+w*3));
let seed=123456;
for(let y=0;y<h;y++)for(let x=0;x<w;x++){
 seed=(Math.imul(seed,1664525)+1013904223)>>>0;
 const i=y*(1+w*3)+1+x*3,noise=(seed>>>28);
 pixels[i]=(x+y+noise)&255;pixels[i+1]=(y+noise*2)&255;pixels[i+2]=(Math.floor(x/16)*11+Math.floor(y/24)*9+noise)&255;
}
const crc32=buf=>{let c=0xffffffff;for(const byte of buf){c^=byte;for(let i=0;i<8;i++)c=(c>>>1)^((c&1)?0xedb88320:0);}return (c^0xffffffff)>>>0;};
function chunk(name,data){const type=Buffer.from(name),b=Buffer.alloc(12+data.length);b.writeUInt32BE(data.length);type.copy(b,4);data.copy(b,8);b.writeUInt32BE(crc32(Buffer.concat([type,data])),8+data.length);return b;}
const ihdr=Buffer.alloc(13);ihdr.writeUInt32BE(w);ihdr.writeUInt32BE(h,4);ihdr[8]=8;ihdr[9]=2;
const poster=Buffer.concat([Buffer.from([137,80,78,71,13,10,26,10]),chunk('IHDR',ihdr),chunk('IDAT',zlib.deflateSync(pixels)),chunk('IEND',Buffer.alloc(0))]);
// Deterministic resized PNGs approximate the same kind of source texture.
// Not Jellyfin's JPEG encoder: measure actual fixture transfer and decode size.
const variants=new Map([[480,poster]]);
function sizedPoster(height){
 if(variants.has(height))return variants.get(height);
 const width=Math.round(height*2/3),data=Buffer.alloc(height*(1+width*3));let rng=123456;
 for(let y=0;y<height;y++)for(let x=0;x<width;x++){rng=(Math.imul(rng,1664525)+1013904223)>>>0;const k=y*(1+width*3)+1+x*3,n=rng>>>28;data[k]=(x+y+n)&255;data[k+1]=(y+n*2)&255;data[k+2]=(Math.floor(x/16)*11+Math.floor(y/24)*9+n)&255;}
 const header=Buffer.from(ihdr);header.writeUInt32BE(width);header.writeUInt32BE(height,4);
 const png=Buffer.concat([Buffer.from([137,80,78,71,13,10,26,10]),chunk('IHDR',header),chunk('IDAT',zlib.deflateSync(data)),chunk('IEND',Buffer.alloc(0))]);variants.set(height,png);return png;
}
for(const size of [120,160,240,320,640,720,800,960,1200,1440,1920])sizedPoster(size);
let requests=[];
const server=http.createServer((req,res)=>{
 if(req.url==='/'||req.url==='/reference'){res.writeHead(200,{'Content-Type':'text/html'});return res.end('<!doctype html><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><style>body{margin:0}.rail{display:flex;width:min(640px,100vw);overflow-x:auto;overflow-y:hidden;scrollbar-width:none;height:240px}.mf-home-card{flex:0 0 160px;height:240px}.mf-home-cover{width:160px;height:240px}.lower{margin-top:1100px}</style><script src="/diagnostics.js"></script><div id="rail" class="rail"></div><div id="lower" class="rail lower"></div>'.replace('/diagnostics.js',req.url==='/reference'?'/reference.js':'/diagnostics.js'));}
 if(req.url==='/diagnostics.js'||req.url==='/reference.js'){res.writeHead(200,{'Content-Type':'text/javascript'});return res.end(req.url==='/reference.js'?reference:source);}
 if(req.url==='/poster-renderer.js'){res.writeHead(200,{'Content-Type':'text/javascript'});return res.end(rendererFixture);}
 if(req.url.startsWith('/Items/')){const size=Number(new URL(req.url,'http://fixture').searchParams.get('maxHeight')),png=variants.get(size);requests.push(req.url);if(!png){res.writeHead(404);res.end();return;}setTimeout(()=>{res.writeHead(200,{'Content-Type':'image/png','Content-Length':png.length,'Cache-Control':'public,max-age=3600'});res.end(png);},80);return;}
 if(req.url.startsWith('/sized/')){requests.push(req.url);const size=Number(req.url.split('/')[2]),png=variants.get(size);if(!png){res.writeHead(404);res.end();return;}setTimeout(()=>{res.writeHead(200,{'Content-Type':'image/png','Content-Length':png.length,'Cache-Control':'public,max-age=3600'});res.end(png);},80);return;}
 if(req.url.startsWith('/poster/')){requests.push(req.url);setTimeout(()=>{if(req.url.includes('broken')){res.writeHead(404);res.end();}else{res.writeHead(200,{'Content-Type':'image/png','Content-Length':poster.length,'Cache-Control':'public,max-age=3600'});res.end(poster);}},80);return;}
 res.writeHead(404);res.end();
});
(async()=>{
 await new Promise(r=>server.listen(0,'127.0.0.1',r));const browser=await chromium.launch({headless:true});
 try{
  const summaries=[];
  // F.3b.7a: before any animation frame, only actually visible, valid
  // images receive their source and high priority, within the mount budget.
  for(const width of [320,800]){
   const context=await browser.newContext({viewport:{width,height:600}});
   const page=await context.newPage();await page.goto('http://127.0.0.1:'+server.address().port);
   const result=await page.evaluate(async()=>{
    const D=window.MisioFlixDiagnostics,gate=D.createVisiblePosterLoader(window),priority=D.createHomePosterPriority(window,()=>true,4);
    const rail=document.querySelector('#rail'),lower=document.querySelector('#lower'),assigned=[];
    let frame=false;requestAnimationFrame(()=>{frame=true;});
    for(const area of [rail,lower])for(let i=0;i<10;i++){
     const card=document.createElement('article');card.className='mf-home-card';
     const img=document.createElement('img');img.className='mf-home-cover';img.loading='lazy';
     card.append(img);area.append(card);
     gate.defer(img,()=>{assigned.push({area:area.id,i,frame,priority:img.fetchPriority});img.src='/poster/early/'+area.id+'/'+i;},()=>true);
    }
    priority.note(lower);gate.note(lower,priority);priority.note(rail);gate.note(rail,priority);gate.note(rail,priority);
    await Promise.resolve();
    const early=assigned.slice(),stats=gate.stats();
    gate.stop();priority.stop();return {early,stats};
   });
   assert.equal(result.early.length,width===320?2:4,JSON.stringify(result));
   assert.ok(result.early.every(x=>x.area==='rail'&&!x.frame&&x.priority==='high'),JSON.stringify(result));
   assert.equal(result.stats.startupAdmissions,result.early.length);assert.equal(result.stats.speculative,0);
   console.log('MF_POSTER_EARLY '+JSON.stringify({width,...result}));await context.close();
  }
  for(const device of [{name:'desktop',width:800,height:600,visible:4},{name:'mobile-viewport',width:320,height:640,visible:2}])for(let sample=0;sample<samples;sample++)for(const mode of (sample===0?(device.visible===4?['lazy','priority','failure']:['priority']):[]).concat(reference?(sample%2?['gated','reference']:['reference','gated']):['gated'])){
   const context=await browser.newContext({viewport:{width:device.width,height:device.height},deviceScaleFactor:device.visible===2?2:1,isMobile:device.visible===2,hasTouch:device.visible===2});
   const page=await context.newPage(),origin='http://127.0.0.1:'+server.address().port;
   await page.goto(origin+(mode==='reference'?'/reference':'/'));
   if(['gated','reference'].includes(mode))await page.evaluate(()=>{Object.defineProperty(navigator,'connection',{configurable:true,value:{effectiveType:'4g',downlink:10,rtt:50,saveData:false}});});
   async function run(label){
    const before=requests.length;
    const result=await page.evaluate(async({mode,label,sample})=>{
     const D=window.MisioFlixDiagnostics,events=[],start=performance.now(),rail=document.querySelector('#rail'),lower=document.querySelector('#lower');
     rail.replaceChildren();lower.replaceChildren();rail.scrollLeft=0;window.scrollTo(0,0);performance.clearResourceTimings();
     const mark=(event,counts)=>events.push({event,seconds:(performance.now()-start)/1000,...counts});
     const probe=D.createPosterStartupProbe(window,mark),priority=mode==='lazy'?null:D.createHomePosterPriority(window),gate=['gated','reference'].includes(mode)?D.createVisiblePosterLoader(window):null;
     const make=(host,n,prefix)=>{for(let i=0;i<n;i++){const card=document.createElement('article');card.className='mf-home-card';
      if(!(mode==='failure'&&i===2&&host===rail)){const img=document.createElement('img');img.className='mf-home-cover';img.loading='lazy';img.decoding='async';const url='/poster/'+prefix+(mode==='failure'&&i===1&&host===rail?'broken':i);if(gate)gate.defer(img,()=>{img.src=url;});else img.src=url;card.append(img);}
      host.append(card);}};
     make(rail,10,mode+'/'+sample+'/');make(lower,10,mode+'/'+sample+'/off/');
     probe.note(lower,2);priority?.note(lower);gate?.note?.(lower);probe.note(rail,2);priority?.note(rail);gate?.note?.(rail);
     await new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r)));
     const high=[...document.querySelectorAll('img')].filter(i=>i.fetchPriority==='high');
     if(high.some(i=>!rail.contains(i))||high.length>4)throw Error('offscreen or excess priority');
     const deadline=performance.now()+8000;
     while(!events.some(e=>e.event==='home-poster-rail-settled')&&performance.now()<deadline)await new Promise(r=>setTimeout(r,20));
     probe.stop();priority?.stop();
     const resources=performance.getEntriesByType('resource').filter(e=>new URL(e.name).pathname.startsWith('/poster/'));
     const initialAssigned=[...document.querySelectorAll('img[src]')].length;
     window.__mfBenchGate=gate;
     return {label,events,high:high.length,visible:D.visiblePosterCards(window,rail).length,initialAssigned,completedResources:resources.length,transferBytes:resources.reduce((n,e)=>n+e.transferSize,0),encodedBytes:resources.reduce((n,e)=>n+e.encodedBodySize,0),maxResourceSeconds:Math.max(0,...resources.map(e=>e.duration/1000))};
    },{mode,label,sample});
    assert.equal(result.visible,device.visible);const settled=result.events.find(e=>e.event==='home-poster-rail-settled');assert.ok(settled,'visible cohort did not settle');
    assert.equal(settled.posters,device.visible);if(mode==='failure'){assert.equal(settled.errors,1);assert.equal(settled.missing,1);assert.equal(settled.loaded,2);assert.ok(!result.events.some(e=>e.event==='home-first-complete-poster-rail'));}else{assert.equal(settled.loaded,device.visible);assert.ok(result.events.some(e=>e.event==='home-first-complete-poster-rail'));assert.ok(result.events.some(e=>e.event==='home-first-poster'));}
    const initial=requests.slice(before);
    let scrolling=null;
    if(['gated','reference'].includes(mode)){
     assert.equal(result.initialAssigned,device.visible,'only initially visible images receive a source');
     assert.ok(initial.every(x=>!x.includes('/off/')&&Number(x.split('/').at(-1))<device.visible),'no offscreen initial request: '+JSON.stringify({mode,label,sample,initial}));
     if(label===mode)assert.equal(initial.length,device.visible);
     let ahead=null;
     if(label===mode){
      // A trusted horizontal wheel first reveals one partly visible poster,
      // then leaves the next poster just outside the rail. Wait for the
      // visible work and bounded speculation, then measure the next reveal.
      await page.mouse.move(80,100);await page.mouse.wheel(80,0);
      ahead=await page.evaluate(async count=>{
       const rail=document.querySelector('#rail'),gate=window.__mfBenchGate;
       const next=rail.children[count].querySelector('img'),following=rail.children[count+1].querySelector('img');
       const start=performance.now();
       while(!(next.complete&&next.naturalWidth>0)&&performance.now()-start<3000)await new Promise(r=>setTimeout(r,10));
       const visibleLoaded=!!next.naturalWidth;
       await new Promise(r=>setTimeout(r,230));
       const before=!!following.naturalWidth,stats=gate.stats?.()||null,t=performance.now();
       rail.scrollLeft=320;
       while(!(following.complete&&following.naturalWidth>0)&&performance.now()-t<3000)await new Promise(r=>setTimeout(r,5));
       return {visibleLoaded,prepared:before,loaded:!!following.naturalWidth,seconds:(performance.now()-t)/1000,stats};
      },device.visible);
      assert.ok(ahead.visibleLoaded&&ahead.loaded,'directional scroll reveals both posters');
      assert.ok(ahead.stats.speculative<=2,'bounded speculation');assert.ok(ahead.prepared,'next poster prepared after visible work: '+JSON.stringify({mode,sample,ahead}));
     }
     let verticalAhead=null;
     if(label===mode){
      await page.evaluate(()=>{document.querySelector('#lower').style.marginTop='540px';});
      await page.mouse.move(80,300);await page.mouse.wheel(0,80);
      verticalAhead=await page.evaluate(async()=>{
       const lower=document.querySelector('#lower'),gate=window.__mfBenchGate,first=lower.children[0].querySelector('img');
       const start=performance.now();
       while(window.scrollY<60&&performance.now()-start<1500)await new Promise(r=>setTimeout(r,10));
       await new Promise(r=>setTimeout(r,230));
       const prepared=!!first.naturalWidth,stats=gate.stats?.(),before=Array.from(lower.querySelectorAll('img[src]')).length;
       const t=performance.now();lower.scrollIntoView();
       while(!(first.complete&&first.naturalWidth>0)&&performance.now()-t<3000)await new Promise(r=>setTimeout(r,5));
       return {prepared,loaded:!!first.naturalWidth,seconds:(performance.now()-t)/1000,before,stats};
      });
      assert.ok(verticalAhead.loaded,'vertical reveal loads first poster');
      assert.ok(verticalAhead.prepared,'next rail prepared: '+JSON.stringify({mode,sample,verticalAhead}));assert.ok(verticalAhead.before<=2,'bounded vertical budget');
     }
     scrolling=await page.evaluate(async count=>{
      const rail=document.querySelector('#rail'),lower=document.querySelector('#lower');
      const wait=async img=>{const t=performance.now();while(!(img.complete&&img.naturalWidth>0)&&performance.now()-t<5000)await new Promise(r=>setTimeout(r,20));return {loaded:!!img.naturalWidth,seconds:(performance.now()-t)/1000};};
      rail.scrollLeft=rail.clientWidth;const horizontal=await wait(rail.children[count].querySelector('img'));
      lower.scrollIntoView();const vertical=await wait(lower.children[0].querySelector('img'));
      // A new cached run must not inherit requests still queued by the
      // previous scroll. Settle the complete visible cohort and all sources
      // admitted during this run before resetting the same URL fixture.
      const D=window.MisioFlixDiagnostics,deadline=performance.now()+8000;
      let drained=false;
      while(performance.now()<deadline){
        await new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r)));
        const shown=D.visiblePosterCards(window,lower).map(x=>x.img).filter(Boolean);
        if(shown.length&&shown.every(i=>i.complete&&i.naturalWidth)&&[...document.querySelectorAll('img[src]')].every(i=>i.complete)){drained=true;break;}
        await new Promise(r=>setTimeout(r,10));
      }
      if(!drained)throw Error('previous poster cohort did not drain before reset');
      window.__mfBenchGate.stop();window.__mfBenchGate=null;return {horizontal,vertical};
     },device.visible);
     assert.ok(scrolling.horizontal.loaded&&scrolling.vertical.loaded,'horizontal and vertical scrolling must reveal posters');
     scrolling.ahead=ahead;scrolling.verticalAhead=verticalAhead;
    }
    assert.ok(result.high<=4);if(mode==='priority'&&label==='priority')assert.equal(result.high,device.visible);
    summaries.push({device:device.name,mode,label,seconds:settled.seconds,requests:initial.length,ahead:scrolling?.ahead||null,verticalAhead:scrolling?.verticalAhead||null});
    console.log('MF_POSTER_BENCH '+JSON.stringify({...result,device:device.name,mode,sample,requests:initial.length,visibleRequests:initial.filter(x=>!x.includes('/off/')&&Number(x.split('/').at(-1))<device.visible).length,scrolling,posterBytes:poster.length,fixture:'PNG 320x480, synthetic 0.080 s server delay; loopback, not actual Jellyfin posters'}));
   }
   await run(mode);if(['priority','gated','reference'].includes(mode))await run('cached');await context.close();
  }
  for(const device of ['desktop','mobile-viewport'])for(const mode of ['reference','gated'])for(const label of [mode,'cached']){
   const rows=summaries.filter(x=>x.device===device&&x.mode===mode&&x.label===label);if(!rows.length)continue;
   const times=rows.map(x=>x.seconds).sort((a,b)=>a-b);console.log('MF_POSTER_SUMMARY '+JSON.stringify({device,mode,label,n:times.length,median:times[Math.floor(times.length/2)],min:times[0],max:times.at(-1),requests:rows.map(x=>x.requests),ahead:rows.map(x=>x.ahead).filter(Boolean),verticalAhead:rows.map(x=>x.verticalAhead).filter(Boolean)}));
  }
  // Scale test on a real nested scrolling surface. Jump/reverse without
  // input first; then use trusted wheel and verify the shared in-flight cap.
  for(const count of [12,24,48])for(const mode of (reference?['reference','gated']:['gated'])){
   const context=await browser.newContext({viewport:{width:800,height:600}});
   const page=await context.newPage(),origin='http://127.0.0.1:'+server.address().port;
   await page.goto(origin+(mode==='reference'?'/reference':'/'));
   const before=requests.length;
   const start=await page.evaluate(async({count,mode})=>{
    Object.defineProperty(navigator,'connection',{configurable:true,value:{effectiveType:'4g',downlink:10,rtt:50,saveData:false}});
    document.body.replaceChildren();
    const surface=document.createElement('main');surface.id='surface';surface.style.cssText='height:600px;overflow:auto;';document.body.append(surface);
    const D=window.MisioFlixDiagnostics,gate=D.createVisiblePosterLoader(window),t=performance.now();window.__mfBenchGate=gate;
    const rails=[];
    for(let i=0;i<count;i++){
     const rail=document.createElement('div');rail.className='rail';rail.style.marginBottom='160px';rails.push(rail);surface.append(rail);
     for(let j=0;j<10;j++){const card=document.createElement('article');card.className='mf-home-card';const img=document.createElement('img');img.className='mf-home-cover';img.loading='lazy';img.decoding='async';gate.defer(img,()=>{img.src='/poster/stress/'+mode+'/'+count+'/'+i+'/'+j;});card.append(img);rail.append(card);}
     gate.note(rail);
    }
    const mounted=(performance.now()-t)/1000;
    const wait=async()=>{const deadline=performance.now()+8000;while(performance.now()<deadline){const imgs=rails.flatMap(r=>D.visiblePosterCards(window,r).map(x=>x.img)).filter(Boolean);if(imgs.length&&imgs.every(i=>i.complete&&i.naturalWidth))return imgs.length;await new Promise(r=>setTimeout(r,10));}throw Error('visible posters did not settle');};
    window.__mfStress={surface,rails,wait};
    const visible=await wait(),settled=(performance.now()-t)/1000;
    const initialAssigned=document.querySelectorAll('img[src]').length;
    return {mounted,settled,visible,initialAssigned,stats:gate.stats?.(),heap:performance.memory?.usedJSHeapSize??null};
   },{count,mode});
   const cdp=await context.newCDPSession(page);
   const startHeap=await cdp.send('Runtime.getHeapUsage');
   const initialRequests=requests.length-before;
   assert.equal(start.initialAssigned,start.visible,'stress initial sources equal visible posters');
   assert.equal(initialRequests,start.visible,'stress initial requests equal visible posters');
   assert.equal(start.stats.speculative,0);
   if(mode==='gated')assert.equal(start.stats.armed,false);
   const jump=await page.evaluate(async()=>{
    const {surface,rails,wait}=window.__mfStress,gate=window.__mfBenchGate;
    surface.scrollTop=(rails.length-2)*400;await new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r)));await wait();
    surface.scrollTop=0;await new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r)));await wait();
    return gate.stats?.();
   });
   assert.equal(jump.speculative,0,'programmatic jump/reversal cannot speculate');
   await page.mouse.move(80,300);await page.mouse.wheel(0,80);await page.waitForTimeout(150);
   await page.mouse.wheel(0,-80);await page.waitForTimeout(150);
   const end=await page.evaluate(async()=>{
    const {surface,rails,wait}=window.__mfStress,gate=window.__mfBenchGate;
    await wait();
    const beforeNoise=gate.stats?.();
    const noise=document.createElement('img');surface.append(noise);
    for(let i=0;i<8;i++){noise.dispatchEvent(new Event('load'));await new Promise(r=>requestAnimationFrame(r));}
    noise.remove();
    const stats=gate.stats?.(),assigned=document.querySelectorAll('img[src]').length;
    const heap=performance.memory?.usedJSHeapSize??null;
    return {stats,assigned,heap,top:surface.scrollTop,noiseScans:stats.railScans-beforeNoise.railScans,noiseGeometryReads:stats.geometryReads-beforeNoise.geometryReads};
   });
   assert.ok(end.stats.active<=2,'shared speculative cap');
   if(mode==='gated'){assert.equal(end.stats.armed,true);assert.equal(end.noiseScans,0,'unrelated load events must not re-scan rails');}
   const endHeap=await cdp.send('Runtime.getHeapUsage');
   await page.evaluate(()=>window.__mfBenchGate.stop());
   await cdp.detach();
   console.log('MF_POSTER_STRESS '+JSON.stringify({count,mode,start,initialRequests,jump,end,requests:requests.length-before,posterBytes:poster.length,startHeapBytes:startHeap.usedSize,endHeapBytes:endHeap.usedSize}));
   await context.close();
  }
  for(const device of [{name:'thumbnail',w:37,h:54,dpr:1,wanted:120,previous:120},{name:'resume-dpr2',w:50,h:72,dpr:2,wanted:160,previous:160},{name:'mosaic-cell',w:80,h:120,dpr:1,wanted:120,previous:120},{name:'desktop-small',w:160,h:240,dpr:1,wanted:240},{name:'desktop-default',w:172,h:258,dpr:1,wanted:320},{name:'phone-retina',w:160,h:240,dpr:2,wanted:480},{name:'phone-dpr3',w:160,h:240,dpr:3,wanted:720,previous:720},{name:'phone-dpr3-medium',w:172,h:258,dpr:3,wanted:800,previous:800},{name:'phone-dpr4',w:160,h:240,dpr:4,wanted:960,previous:960},{name:'landscape',w:320,h:180,dpr:1,wanted:480}]){
   for(const mode of (reference?['fixed','previous','adaptive']:['fixed','adaptive'])){
    const context=await browser.newContext({viewport:{width:800,height:600},deviceScaleFactor:device.dpr});
    const page=await context.newPage(),origin='http://127.0.0.1:'+server.address().port;await page.goto(origin+(mode==='previous'?'/reference':'/'));
    const before=requests.length;
    const result=await page.evaluate(async({device,mode})=>{
     const D=window.MisioFlixDiagnostics,rail=document.querySelector('#rail');document.querySelector('#lower').remove();
     rail.style.width=(device.w*2)+'px';rail.style.height=device.h+'px';
     const gate=D.createVisiblePosterLoader(window),sizes=[],t=performance.now();
     for(let i=0;i<5;i++){
      const card=document.createElement('article');card.className='mf-home-card';card.style.cssText='flex:0 0 '+device.w+'px;height:'+device.h+'px';
      const img=document.createElement('img');img.className='mf-home-cover';img.style.width=device.w+'px';img.style.height=device.h+'px';
      gate.defer(img,bounds=>{const size=mode==='fixed'?480:D.primaryPosterHeight(bounds,devicePixelRatio);sizes.push(size);img.src='/sized/'+size+'/'+device.name+'/'+mode+'/'+i;});
      card.append(img);rail.append(card);
     }
     gate.note(rail);const deadline=performance.now()+8000;
     const visible=()=>D.visiblePosterCards(window,rail).map(x=>x.img);
     while(performance.now()<deadline&&!visible().every(i=>i.complete&&i.naturalWidth))await new Promise(r=>setTimeout(r,10));
     const seconds=(performance.now()-t)/1000,shown=visible(),resources=performance.getEntriesByType('resource').filter(e=>new URL(e.name).pathname.startsWith('/sized/'));
     const result={sizes,seconds,visible:shown.length,loaded:shown.filter(i=>i.naturalWidth>0).length,decodedBytes:shown.reduce((n,i)=>n+i.naturalWidth*i.naturalHeight*4,0),transferBytes:resources.reduce((n,e)=>n+e.transferSize,0),encodedBytes:resources.reduce((n,e)=>n+e.encodedBodySize,0)};
     gate.stop();return result;
    },{device,mode});
    assert.equal(result.visible,2);assert.equal(result.loaded,2);assert.equal(requests.length-before,2);const expected=mode==='fixed'?480:mode==='previous'?(device.previous??device.wanted):device.wanted;assert.deepEqual(result.sizes,[expected,expected]);
    console.log('MF_POSTER_SIZE '+JSON.stringify({device:device.name,mode,dpr:device.dpr,...result,requests:requests.length-before}));
    await context.close();
   }
  }
  // Execute the actual production cache and makePoster image branch with
  // real DOM nodes, rather than only testing the selector in isolation.
  {
   const context=await browser.newContext({viewport:{width:800,height:600},deviceScaleFactor:3});
   const page=await context.newPage(),origin='http://127.0.0.1:'+server.address().port;await page.goto(origin);
   await page.addScriptTag({url:origin+'/poster-renderer.js'});
   const before=requests.length;
   const result=await page.evaluate(async()=>{
    const api=window.__mfRenderer,D=window.MisioFlixDiagnostics,rail=document.querySelector('#rail');
    document.querySelector('#lower').remove();rail.style.width='320px';
    const a={id:'a'.repeat(32),type:'Movie',hasPrimary:true},b={id:'b'.repeat(32),type:'Movie',hasPrimary:true};
    async function seed(item,size){
      const img=document.createElement('img');img.className='mf-home-cover';
      const url=api.imageFor(item,size);api.trackPoster(img,url);
      await new Promise((resolve,reject)=>{img.addEventListener('load',resolve,{once:true});img.addEventListener('error',reject,{once:true});img.src=url;});
      api.offerSharedPoster(img);return img;
    }
    const small=await seed(a,320),ready=await seed(a,720),tooSmall=await seed(b,320);
    performance.clearResourceTimings();
    const events=[],probe=D.createPosterStartupProbe(window,(event,counts)=>events.push({event,...counts}));
    api.probe(probe);
    const add=item=>{const c=document.createElement('article');c.className='mf-home-card';const link=api.makePoster(item);link.style.cssText='display:block;width:160px;height:240px;position:relative';c.append(link);rail.append(c);return c;};
    const card=add(a),other=add(b),placeholder=card.querySelector('img');
    probe.note(rail,2);api.note(rail);
    const deadline=performance.now()+8000;
    while(performance.now()<deadline&&!events.some(e=>e.event==='home-first-complete-poster-rail'))await new Promise(r=>setTimeout(r,10));
    const actual=card.querySelector('img'),second=other.querySelector('img');
    const resources=performance.getEntriesByType('resource').filter(e=>new URL(e.name).pathname.startsWith('/Items/'));
    const result={reused:actual===ready,placeholderRemoved:!placeholder.isConnected,smallUntouched:!small.isConnected,undersizedRejected:second!==tooSmall,secondUrl:second.getAttribute('src'),secondLoaded:second.naturalWidth>0,assignments:api.metrics.posterSrcAssignments,stats:api.stats(),pool:api.sharedPosterStats(),events,resources:resources.map(e=>new URL(e.name).pathname+new URL(e.name).search)};
    probe.stop();api.stop();return result;
   });
   assert.ok(result.reused&&result.placeholderRemoved&&result.smallUntouched&&result.undersizedRejected&&result.secondLoaded,JSON.stringify(result));
   assert.ok(result.secondUrl.includes('maxHeight=720'));assert.equal(result.assignments,1);assert.equal(result.stats.reused,1);
   assert.equal(result.resources.length,1);assert.equal(requests.length-before,4,'three seeded images plus one missing adequate variant');
   assert.ok(result.events.some(e=>e.event==='home-first-complete-poster-rail'&&e.loaded===2),'startup probe tracks swapped ready image');
   console.log('MF_POSTER_REUSE '+JSON.stringify(result));
   await context.close();
  }
  // Exercise actual renderer: resize, debounce, limited concurrency, no
  // downscale, hidden/offscreen exclusion, failed upgrade preserves old node.
  {
   const context=await browser.newContext({viewport:{width:800,height:600},deviceScaleFactor:1});
   const page=await context.newPage(),origin='http://127.0.0.1:'+server.address().port;await page.goto(origin);
   await page.addStyleTag({content:'.mf-home-poster .mf-home-cover{width:100%;height:100%;object-fit:cover} .mf-home-poster{display:block}'});
   await page.addScriptTag({url:origin+'/poster-renderer.js'});
   const cdp=await context.newCDPSession(page);
   // 8 Mbit/s downlink, 40 ms latency; actual PNG transfer, not a Jellyfin encoder.
   await cdp.send('Network.enable');await cdp.send('Network.emulateNetworkConditions',{offline:false,latency:40,downloadThroughput:1000000,uploadThroughput:500000});
   await page.route('**/Items/cccccccccccccccccccccccccccccccc/Images/Primary?maxHeight=640&quality=84',route=>route.fulfill({status:404,body:''}));
   const result=await page.evaluate(async()=>{
    const api=window.__mfRenderer,rail=document.querySelector('#rail');
    document.querySelector('#lower').remove();rail.style.cssText='display:flex;width:720px;height:400px;overflow-x:auto;overflow-y:hidden';
    const wait=async(fn,label)=>{const end=performance.now()+12000;while(!fn()){if(performance.now()>end)throw Error(label+' '+JSON.stringify(api.upgrades()));await new Promise(r=>setTimeout(r,20));}};
    const cards=[];
    for(const id of ['a','b','c','d']){
     const card=document.createElement('article');card.className='mf-home-card';card.style.cssText='flex:0 0 160px;height:400px';
     const link=api.makePoster({id:id.repeat(32),type:'Movie',hasPrimary:true});link.style.cssText='width:160px;height:240px;position:relative';
     card.append(link);rail.append(card);cards.push({card,link});
    }
    api.note(rail);
    await wait(()=>cards.every(x=>x.link.querySelector('img')?.naturalWidth),'initial');
    const old=cards.map(x=>x.link.querySelector('img'));
    const initial=api.upgrades(),initialAssignments=api.metrics.posterSrcAssignments;
    const size=w=>{for(const {card,link} of cards){card.style.flexBasis=w+'px';link.style.width=w+'px';link.style.height=w*1.5+'px';}window.dispatchEvent(new Event('misioflix-appearance-changed'));};
    // Debounce four changes into one scan; only two cards are initially visible.
    const start=performance.now();size(250);size(260);size(300);size(410);
    await wait(()=>api.upgrades().started===2,'first two upgrades');
    const preserved=cards.slice(0,2).every((x,i)=>x.link.querySelector('img')===old[i]&&old[i].naturalWidth);
    await wait(()=>api.upgrades().completed===2&&api.upgrades().active===0,'first two complete');
    const upgradeSeconds=(performance.now()-start)/1000,firstStats=api.upgrades();
    const upgraded=cards.slice(0,2).every(x=>x.link.querySelector('img').getAttribute('src').includes('maxHeight=640'));
    rail.scrollLeft=820;
    await wait(()=>api.upgrades().failedOrSkipped>=1&&api.upgrades().active===0,'failure');
    const failedPreserved=cards[2].link.querySelector('img')===old[2]&&old[2].naturalWidth>0;
    const beforeShrink=api.metrics.posterSrcAssignments;
    size(160);rail.scrollLeft=0;await new Promise(r=>setTimeout(r,700));
    const shrinkRequests=api.metrics.posterSrcAssignments-beforeShrink;
    const result={initial,initialAssignments,preserved,upgraded,upgradeSeconds,firstStats,failedPreserved,shrinkRequests,stats:api.upgrades(),assignments:api.metrics.posterSrcAssignments};
    api.stop();return result;
   });
   assert.equal(result.initial.armed,false);assert.equal(result.initial.started,0);assert.equal(result.initialAssignments,4);
   assert.ok(result.preserved&&result.upgraded&&result.failedPreserved,JSON.stringify(result));assert.equal(result.firstStats.scans,1);assert.equal(result.firstStats.peak,2);assert.equal(result.shrinkRequests,0);
   console.log('MF_POSTER_UPGRADE '+JSON.stringify(result));
   await context.close();
  }
  // Actual unified renderer across surface styles. Cache transfer must not
  // preserve a prior surface's class or alt, and mosaic sources are visible-only.
  {
   const context=await browser.newContext({viewport:{width:800,height:600},deviceScaleFactor:1});
   const page=await context.newPage(),origin='http://127.0.0.1:'+server.address().port;await page.goto(origin);
   await page.addStyleTag({content:'.asset{display:block;width:160px;height:240px;position:relative}.asset img{display:block;width:100%;height:100%;object-fit:cover}.mosaic{display:grid;grid-template-columns:repeat(2,1fr);grid-template-rows:repeat(2,1fr);width:160px;height:240px}.mosaic img{width:100%;height:100%;min-width:0;min-height:0;object-fit:cover}'});
   await page.addScriptTag({url:origin+'/poster-renderer.js'});
   const before=requests.length;
   const result=await page.evaluate(async()=>{
    const api=window.__mfRenderer,rail=document.querySelector('#rail');document.querySelector('#lower').remove();
    rail.style.cssText='display:flex;width:640px;height:240px;overflow:hidden';
    const wait=async(fn,label)=>{const end=performance.now()+8000;while(!fn()){if(performance.now()>end)throw Error(label);await new Promise(r=>setTimeout(r,10));}};
    const item={id:'a'.repeat(32),type:'Movie',hasPrimary:true};
    const surface=(className,alt)=>{const wrap=document.createElement('div');wrap.className='asset';api.mountPrimaryPoster(wrap,item,{className,alt,speculate:false});rail.append(wrap);return wrap;};
    // naturalWidth can become available before the load is complete.
    // The production pool deliberately refuses unfinished images.
    const first=surface('mf-home-cover','');await wait(()=>{const img=first.querySelector('img');return img?.complete&&img.naturalWidth&&img.naturalHeight;},'first complete');const original=first.querySelector('img');
    first.remove();api.shareDiscardedPosters(first);
    if(api.sharedPosterStats().size!==1)throw Error('completed image not offered '+JSON.stringify(api.sharedPosterStats()));
    const resume=surface('','');await wait(()=>resume.querySelector('img')===original,'resume reuse');
    const resumeClass=original.className;resume.remove();api.shareDiscardedPosters(resume);
    const info=surface('mf-home-card-info-poster','Plakat testowy');await wait(()=>info.querySelector('img')===original,'info reuse');
    const infoClass=original.className,infoAlt=original.alt;
    const mosaic=document.createElement('div');mosaic.className='mosaic';mosaic.style.marginTop='1100px';
    for(const id of ['b','c','d','e'])api.mountPrimaryPoster(mosaic,{id:id.repeat(32),hasPrimary:true},{className:'',upgrade:false,speculate:false});
    document.body.append(mosaic);
    await new Promise(r=>setTimeout(r,150));
    const offscreenAssigned=mosaic.querySelectorAll('img[src]').length,assignBefore=api.metrics.posterSrcAssignments;
    mosaic.scrollIntoView();
    await wait(()=>[...mosaic.querySelectorAll('img')].every(i=>i.naturalWidth),'mosaic');
    const result={resumeClass,infoClass,infoAlt,reused:api.stats().reused,offscreenAssigned,assignBefore,assignments:api.metrics.posterSrcAssignments,mosaicSizes:[...mosaic.querySelectorAll('img')].map(i=>i.getAttribute('src')),budget:api.budget().stats()};
    api.stop();return result;
   });
   assert.equal(result.resumeClass,'');assert.equal(result.infoClass,'mf-home-card-info-poster');assert.equal(result.infoAlt,'Plakat testowy');
   assert.equal(result.reused,2);assert.equal(result.offscreenAssigned,0);assert.equal(result.assignBefore,1);assert.equal(result.assignments,5);assert.equal(requests.length-before,5);
   assert.ok(result.mosaicSizes.every(u=>u.includes('maxHeight=120&quality=84')));
   console.log('MF_POSTER_SURFACES '+JSON.stringify(result));await context.close();
  }
  // The actual upgrade controller waits on slots occupied by any other
  // producer; it wakes on release while ordinary first loads remain ungated.
  {
   const context=await browser.newContext({viewport:{width:800,height:600},deviceScaleFactor:1});
   const page=await context.newPage(),origin='http://127.0.0.1:'+server.address().port;await page.goto(origin);
   await page.addStyleTag({content:'.mf-home-poster .mf-home-cover{width:100%;height:100%;object-fit:cover}.mf-home-poster{display:block}'});
   await page.addScriptTag({url:origin+'/poster-renderer.js'});
   const result=await page.evaluate(async()=>{
    const api=window.__mfRenderer,rail=document.querySelector('#rail');rail.style.cssText='display:flex;width:640px;height:400px;overflow:hidden';document.querySelector('#lower').remove();
    const budget=api.budget(),releaseA=budget.acquire(),releaseB=budget.acquire();
    const wait=async(fn,label)=>{const end=performance.now()+8000;while(!fn()){if(performance.now()>end)throw Error(label+' '+JSON.stringify(api.upgrades()));await new Promise(r=>setTimeout(r,10));}};
    const card=document.createElement('article');card.className='mf-home-card';card.style.cssText='flex:0 0 160px;height:400px';
    const link=api.makePoster({id:'f'.repeat(32),type:'Movie',hasPrimary:true});link.style.cssText='width:160px;height:240px;position:relative';
    card.append(link);rail.append(card);api.note(rail);
    await wait(()=>link.querySelector('img').naturalWidth,'ordinary visible load despite full budget');
    const initial=link.querySelector('img').getAttribute('src');
    card.style.flexBasis='320px';link.style.width='320px';link.style.height='480px';
    window.dispatchEvent(new Event('misioflix-appearance-changed'));await new Promise(r=>setTimeout(r,400));
    const blocked=api.upgrades().started===0;
    releaseA();await wait(()=>api.upgrades().completed===1,'slot release wakes upgrade');
    const after=link.querySelector('img').getAttribute('src'),remaining=budget.stats();
    releaseB();const result={blocked,initial,after,remaining,final:budget.stats(),upgrades:api.upgrades()};
    api.stop();return result;
   });
   assert.ok(result.blocked);assert.ok(result.initial.includes('maxHeight=240'));assert.ok(result.after.includes('maxHeight=480'));assert.equal(result.remaining.active,1);assert.equal(result.final.active,0);assert.equal(result.final.peak,2);
   console.log('MF_POSTER_BUDGET '+JSON.stringify(result));await context.close();
  }
  // Real production mosaic construction, independent per-cell resize, and
  // cancellation of the unfinished larger images on removal.
  {
   const context=await browser.newContext({viewport:{width:800,height:600},deviceScaleFactor:1});
   const page=await context.newPage(),origin='http://127.0.0.1:'+server.address().port;await page.goto(origin);
   await page.addStyleTag({content:'.fixture-mosaic{position:relative;width:160px;height:240px}.mf-home-collection-preview{position:absolute;inset:0;display:grid;grid-template-columns:repeat(2,minmax(0,1fr));grid-template-rows:repeat(2,minmax(0,1fr))}.mf-home-mosaic-cell{display:block;width:100%;height:100%;min-width:0;min-height:0;overflow:hidden}.mf-home-mosaic-cell img{display:block;width:100%;height:100%;object-fit:cover}'});
   await page.addScriptTag({url:origin+'/poster-renderer.js'});
   // Hold every 480px response long enough to inspect cancellation while the
   // original pixels are still mounted. Abort the intercepted requests on close.
   const held=[];
   await page.route('**/Items/**/Images/Primary?maxHeight=480&quality=84',route=>{held.push(route);});
   const result=await page.evaluate(async()=>{
    const api=window.__mfRenderer;document.querySelector('#lower').remove();
    const host=document.createElement('div');host.className='fixture-mosaic';document.body.append(host);
    const wait=async(fn,label)=>{const end=performance.now()+8000;while(!fn()){if(performance.now()>end)throw Error(label+' '+JSON.stringify(api.upgrades()));await new Promise(r=>setTimeout(r,10));}};
    const imgs=()=>[...host.querySelectorAll('img')];
    const heights=()=>imgs().map(i=>Number(new URL(i.src).searchParams.get('maxHeight')));
    api.paintHomeCollectionPreview(host,['1','2','3','4'].map(x=>x.repeat(32)));
    await wait(()=>imgs().length===4&&imgs().every(i=>i.naturalWidth),'initial mosaic');
    const initial=heights(),old=imgs(),before=api.metrics.posterSrcAssignments;
    host.style.width='320px';host.style.height='480px';window.dispatchEvent(new Event('misioflix-appearance-changed'));
    await wait(()=>api.upgrades().completed===4&&api.budget().stats().active===0,'four cell upgrades');
    const enlarged=heights(),oldReplaced=imgs().every((img,i)=>img!==old[i]),upgradeCount=api.metrics.posterSrcAssignments-before;
    host.style.width='640px';host.style.height='960px';window.dispatchEvent(new Event('misioflix-appearance-changed'));
    // Only the two upper cells are needed to prove the shared budget is full.
    await wait(()=>api.budget().stats().active===2,'two held upgrades');
    const preserved=heights().every(x=>x===240);
    const start=performance.now();host.remove();
    await wait(()=>api.budget().stats().active===0,'detached upgrades release slots');
    const cancelSeconds=(performance.now()-start)/1000,stats=api.upgrades(),budget=api.budget().stats();
    api.stop();return {initial,enlarged,oldReplaced,upgradeCount,preserved,cancelSeconds,stats,budget};
   });
   for(const route of held)await route.abort().catch(()=>{});
   assert.deepEqual(result.initial,[120,120,120,120]);assert.deepEqual(result.enlarged,[240,240,240,240]);assert.ok(result.oldReplaced&&result.preserved);assert.equal(result.upgradeCount,4);assert.equal(result.budget.active,0);assert.equal(result.budget.peak,2);assert.equal(result.stats.failedOrSkipped,2);
   console.log('MF_POSTER_MOSAIC_UPGRADE '+JSON.stringify(result));await context.close();
  }
  // Native decoration paths share real visibility admission, preserving
  // fallback dimensions when no layout is available and refusing stale tasks.
  {
   const context=await browser.newContext({viewport:{width:800,height:600},deviceScaleFactor:1});
   const page=await context.newPage(),origin='http://127.0.0.1:'+server.address().port;await page.goto(origin);
   const before=requests.length;
   const result=await page.evaluate(async()=>{
    const D=window.MisioFlixDiagnostics;document.body.replaceChildren();
    const wait=async(fn,label)=>{const end=performance.now()+8000;while(!fn()){if(performance.now()>end)throw Error(label);await new Promise(r=>setTimeout(r,10));}};
    const loader=D.createNativePosterLoader(window),sizes=[],assignments=[];
    let scope='A';
    function add(id,w,h,top,mode,background=false){
      const n=document.createElement(background?'div':'img');n.style.cssText='position:absolute;left:0;top:'+top+'px;width:'+w+'px;height:'+h+'px';
      const captured=scope;
      loader.defer(n,bounds=>{
        const size=D.nativePosterSize(bounds,devicePixelRatio,mode,480);sizes.push(size);assignments.push(id);
        const url='/Items/'+id.repeat(32)+'/Images/Primary?maxHeight='+size+'&quality=82';
        if(background)n.style.backgroundImage='url("'+url+'")';else n.src=url;
      },()=>captured===scope);
      document.body.append(n);return n;
    }
    const a=add('a',80,120,0,'height'),q=add('b',69,59,140,'width'),anime=add('c',160,240,230,'height',true),off=add('d',80,120,1200,'height');
    await wait(()=>a.naturalWidth&&q.naturalWidth&&anime.style.backgroundImage,'visible native images');
    const beforeScroll=assignments.slice(),offscreen=!off.hasAttribute('src');
    off.scrollIntoView();await wait(()=>off.naturalWidth,'native offscreen admission');
    const stale=add('e',80,120,2400,'height');scope='B';stale.scrollIntoView();
    await wait(()=>loader.stats().rejected===1,'stale native identity rejected');
    const removed=add('f',80,120,3600,'height');removed.remove();
    await new Promise(r=>setTimeout(r,100));
    const result={sizes,assignments,beforeScroll,offscreen,stale:!stale.hasAttribute('src'),detached:!removed.hasAttribute('src'),stats:loader.stats()};
    loader.stop();return result;
   });
   assert.deepEqual(result.sizes.sort((a,b)=>a-b),[120,120,120,240]);assert.equal(result.beforeScroll.length,3);assert.ok(result.offscreen&&result.stale&&result.detached);assert.equal(result.stats.assigned,4);assert.equal(result.stats.observed,0);assert.equal(requests.length-before,4);
   console.log('MF_NATIVE_POSTER '+JSON.stringify(result));await context.close();
  }
 }finally{await browser.close();await new Promise(r=>server.close(r));}
})().catch(e=>{console.error(e);process.exitCode=1;});
