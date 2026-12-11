"use strict";
// Real Chromium image loading and layout, synthetic posters, not Jellyfin UI.
const assert=require('node:assert/strict'),http=require('node:http'),fs=require('node:fs'),path=require('node:path');
const {chromium}=require('playwright');
const source=fs.readFileSync(path.resolve(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web/diagnostics.js'),'utf8');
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
let requests=[];
const server=http.createServer((req,res)=>{
 if(req.url==='/'){res.writeHead(200,{'Content-Type':'text/html'});return res.end('<!doctype html><meta charset="utf-8"><style>body{margin:0}.rail{display:flex;width:640px;overflow:hidden;height:240px}.mf-home-card{flex:0 0 160px;height:240px}.mf-home-cover{width:160px;height:240px}.lower{margin-top:1100px}</style><script src="/diagnostics.js"></script><div id="rail" class="rail"></div><div id="lower" class="rail lower"></div>');}
 if(req.url==='/diagnostics.js'){res.writeHead(200,{'Content-Type':'text/javascript'});return res.end(source);}
 if(req.url.startsWith('/poster/')){requests.push(req.url);setTimeout(()=>{if(req.url.includes('broken')){res.writeHead(404);res.end();}else{res.writeHead(200,{'Content-Type':'image/png','Content-Length':poster.length,'Cache-Control':'public,max-age=3600'});res.end(poster);}},80);return;}
 res.writeHead(404);res.end();
});
(async()=>{
 await new Promise(r=>server.listen(0,'127.0.0.1',r));const browser=await chromium.launch({headless:true});
 try{
  for(const mode of ['lazy','priority','gated','failure']){
   const context=await browser.newContext({viewport:{width:800,height:600}});
   const page=await context.newPage(),origin='http://127.0.0.1:'+server.address().port;
   await page.goto(origin);
   async function run(label){
    const before=requests.length;
    const result=await page.evaluate(async({mode,label})=>{
     const D=window.MisioFlixDiagnostics,events=[],start=performance.now(),rail=document.querySelector('#rail'),lower=document.querySelector('#lower');
     rail.replaceChildren();lower.replaceChildren();performance.clearResourceTimings();
     const mark=(event,counts)=>events.push({event,seconds:(performance.now()-start)/1000,...counts});
     const probe=D.createPosterStartupProbe(window,mark),priority=mode==='lazy'?null:D.createHomePosterPriority(window),gate=mode==='gated'?D.createVisiblePosterLoader(window):null;
     const make=(host,n,prefix)=>{for(let i=0;i<n;i++){const card=document.createElement('article');card.className='mf-home-card';
      if(!(mode==='failure'&&i===2&&host===rail)){const img=document.createElement('img');img.className='mf-home-cover';img.loading='lazy';img.decoding='async';const url='/poster/'+prefix+(mode==='failure'&&i===1&&host===rail?'broken':i);if(gate)gate.defer(img,()=>{img.src=url;});else img.src=url;card.append(img);}
      host.append(card);}};
     make(rail,10,mode+'/');make(lower,10,mode+'/off/');
     probe.note(lower,2);priority?.note(lower);probe.note(rail,2);priority?.note(rail);
     await new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r)));
     const high=[...document.querySelectorAll('img')].filter(i=>i.fetchPriority==='high');
     if(high.some(i=>!rail.contains(i))||high.length>4)throw Error('offscreen or excess priority');
     const deadline=performance.now()+8000;
     while(!events.some(e=>e.event==='home-poster-rail-settled')&&performance.now()<deadline)await new Promise(r=>setTimeout(r,20));
     probe.stop();priority?.stop();
     const resources=performance.getEntriesByType('resource').filter(e=>new URL(e.name).pathname.startsWith('/poster/'));
     const initialAssigned=[...document.querySelectorAll('img[src]')].length;
     let scrollLoaded=null;
     if(gate){
      rail.scrollLeft=640;
      const next=rail.children[4].querySelector('img');
      const until=performance.now()+5000;
      while(!(next.complete&&next.naturalWidth>0)&&performance.now()<until)await new Promise(r=>setTimeout(r,20));
      scrollLoaded=!!next.naturalWidth;
      gate.stop();
     }
     return {label,events,high:high.length,visible:4,initialAssigned,scrollLoaded,completedResources:resources.length,transferBytes:resources.reduce((n,e)=>n+e.transferSize,0),encodedBytes:resources.reduce((n,e)=>n+e.encodedBodySize,0),maxResourceSeconds:Math.max(0,...resources.map(e=>e.duration/1000))};
    },{mode,label});
    assert.equal(result.visible,4);const settled=result.events.find(e=>e.event==='home-poster-rail-settled');assert.ok(settled,'visible cohort did not settle');
    assert.equal(settled.posters,4);if(mode==='failure'){assert.equal(settled.errors,1);assert.equal(settled.missing,1);assert.equal(settled.loaded,2);assert.ok(!result.events.some(e=>e.event==='home-first-complete-poster-rail'));}else{assert.equal(settled.loaded,4);assert.ok(result.events.some(e=>e.event==='home-first-complete-poster-rail'));assert.ok(result.events.some(e=>e.event==='home-first-poster'));}
    if(mode==='gated'){assert.equal(result.initialAssigned,4,'only initially visible images receive a source');assert.equal(result.scrollLoaded,true,'newly visible image loads after horizontal scroll');}
    assert.ok(result.high<=4);if(mode==='priority'&&label==='priority')assert.equal(result.high,4);
    console.log('MF_POSTER_BENCH '+JSON.stringify({...result,requests:requests.slice(before).length,visibleRequests:requests.slice(before).filter(x=>!x.includes('/off/')&&/\/[0-3]$/.test(x)).length,posterBytes:poster.length,fixture:'PNG 320x480, synthetic 0.080 s server delay; loopback, not actual Jellyfin posters'}));
   }
   await run(mode);if(mode==='priority')await run('cached');await context.close();
  }
 }finally{await browser.close();await new Promise(r=>server.close(r));}
})().catch(e=>{console.error(e);process.exitCode=1;});
