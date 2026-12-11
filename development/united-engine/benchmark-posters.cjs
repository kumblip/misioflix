"use strict";
// Real Chromium image loading and layout, synthetic posters, not Jellyfin UI.
const assert=require('node:assert/strict'),http=require('node:http'),fs=require('node:fs'),path=require('node:path');
const {chromium}=require('playwright');
const source=fs.readFileSync(path.resolve(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web/diagnostics.js'),'utf8');
const poster='<svg xmlns="http://www.w3.org/2000/svg" width="320" height="480"><rect width="320" height="480" fill="#234"/><circle cx="160" cy="210" r="130" fill="#89a"/><text x="20" y="440" font-size="24" fill="white">Synthetic poster</text></svg>';
let requests=[];
const server=http.createServer((req,res)=>{
 if(req.url==='/'){res.writeHead(200,{'Content-Type':'text/html'});return res.end('<!doctype html><meta charset="utf-8"><style>body{margin:0}.rail{display:flex;width:640px;overflow:hidden;height:240px}.mf-home-card{flex:0 0 160px;height:240px}.mf-home-cover{width:160px;height:240px}.lower{margin-top:1100px}</style><script src="/diagnostics.js"></script><div id="rail" class="rail"></div><div id="lower" class="rail lower"></div>');}
 if(req.url==='/diagnostics.js'){res.writeHead(200,{'Content-Type':'text/javascript'});return res.end(source);}
 if(req.url.startsWith('/poster/')){requests.push(req.url);setTimeout(()=>{if(req.url.includes('broken')){res.writeHead(404);res.end();}else{res.writeHead(200,{'Content-Type':'image/svg+xml','Cache-Control':'public,max-age=3600'});res.end(poster);}},80);return;}
 res.writeHead(404);res.end();
});
(async()=>{
 await new Promise(r=>server.listen(0,'127.0.0.1',r));const browser=await chromium.launch({headless:true});
 try{
  for(const mode of ['lazy','priority','cached','failure']){
   const context=mode==='cached'?null:await browser.newContext({viewport:{width:800,height:600}});
   // Cached scenario is a repeat inside the priority context, below.
   if(!context)continue;
   const page=await context.newPage(),origin='http://127.0.0.1:'+server.address().port;
   await page.goto(origin);
   async function run(label){
    const before=requests.length;
    const result=await page.evaluate(async({mode,label})=>{
     const D=window.MisioFlixDiagnostics,events=[],start=performance.now(),rail=document.querySelector('#rail'),lower=document.querySelector('#lower');
     rail.replaceChildren();lower.replaceChildren();
     const mark=(event,counts)=>events.push({event,seconds:(performance.now()-start)/1000,...counts});
     const probe=D.createPosterStartupProbe(window,mark),priority=mode==='lazy'?null:D.createHomePosterPriority(window);
     const make=(host,n,prefix)=>{for(let i=0;i<n;i++){const card=document.createElement('article');card.className='mf-home-card';
      if(!(mode==='failure'&&i===2&&host===rail)){const img=document.createElement('img');img.className='mf-home-cover';img.loading='lazy';img.decoding='async';img.src='/poster/'+prefix+(mode==='failure'&&i===1&&host===rail?'broken':i);card.append(img);}
      host.append(card);}};
     make(rail,10,mode+'/');make(lower,10,mode+'/off/');
     probe.note(lower,2);priority?.note(lower);probe.note(rail,2);priority?.note(rail);
     await new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r)));
     const high=[...document.querySelectorAll('img')].filter(i=>i.fetchPriority==='high');
     if(high.some(i=>!rail.contains(i))||high.length>4)throw Error('offscreen or excess priority');
     const deadline=performance.now()+8000;
     while(!events.some(e=>e.event==='home-poster-rail-settled')&&performance.now()<deadline)await new Promise(r=>setTimeout(r,20));
     probe.stop();priority?.stop();
     return {label,events,high:high.length,visible:D.visiblePosterCards(window,rail).length};
    },{mode,label});
    assert.equal(result.visible,4);const settled=result.events.find(e=>e.event==='home-poster-rail-settled');assert.ok(settled,'visible cohort did not settle');
    assert.equal(settled.posters,4);if(mode==='failure'){assert.equal(settled.errors,1);assert.equal(settled.missing,1);assert.equal(settled.loaded,2);assert.ok(!result.events.some(e=>e.event==='home-first-complete-poster-rail'));}else{assert.equal(settled.loaded,4);assert.ok(result.events.some(e=>e.event==='home-first-complete-poster-rail'));assert.ok(result.events.some(e=>e.event==='home-first-poster'));}
    assert.ok(result.high<=4);if(mode==='priority'&&label==='priority')assert.equal(result.high,4);
    console.log('MF_POSTER_BENCH '+JSON.stringify({...result,requests:requests.slice(before).length,visibleRequests:requests.slice(before).filter(x=>!x.includes('/off/')&&/\/[0-3]$/.test(x)).length,fixture:'SVG 320x480, synthetic 0.080 s server delay; loopback, not actual Jellyfin posters'}));
   }
   await run(mode);if(mode==='priority')await run('cached');await context.close();
  }
 }finally{await browser.close();await new Promise(r=>server.close(r));}
})().catch(e=>{console.error(e);process.exitCode=1;});
