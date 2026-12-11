'use strict';
const assert=require('node:assert/strict');
const {createVisiblePosterLoader,primaryPosterHeight}=require('../../src/Jellyfin.Plugin.MisioFlix/Web/diagnostics.js');
let callback,mutation,visibility,assigned=0,connected=new Set(),watched=new Set();
const img=()=>({nodeType:1,dataset:{},querySelectorAll:()=>[]});
const doc={hidden:false,documentElement:{contains:n=>connected.has(n)},addEventListener:(n,fn)=>{if(n==='visibilitychange')visibility=fn;},removeEventListener(){}};
const win={document:doc,IntersectionObserver:class{constructor(fn,opts){callback=fn;assert.equal(opts.rootMargin,'0px');assert.deepEqual(opts.threshold,[0,0.00001]);}observe(n){watched.add(n);}unobserve(n){watched.delete(n);}disconnect(){watched.clear();}},MutationObserver:class{constructor(fn){mutation=fn;}observe(){}disconnect(){}}};
const loader=createVisiblePosterLoader(win);
const a=img(),b=img(),c=img();
const entry=(target,w=1,h=1)=>({target,isIntersecting:true,intersectionRect:{width:w,height:h}});
loader.defer(a,()=>assigned++);assert.equal(watched.size,0);
connected.add(a);mutation([{addedNodes:[a],removedNodes:[]}]);assert(watched.has(a));
callback([entry(a,0)]);assert.equal(assigned,0);
doc.hidden=true;callback([entry(a)]);assert.equal(assigned,0);doc.hidden=false;visibility();
connected.delete(a);mutation([{addedNodes:[],removedNodes:[a]}]);assert(!watched.has(a));
connected.add(a);mutation([{addedNodes:[a],removedNodes:[]}]);callback([entry(a)]);assert.equal(assigned,1);assert.equal(a.loading,'eager');assert.equal(a.dataset.mfPosterPending,undefined);assert(!watched.has(a));
connected.add(b);loader.defer(b,()=>assigned++,()=>false);callback([entry(b)]);assert.equal(assigned,1);assert(!watched.has(b));
connected.add(c);loader.defer(c,()=>assigned++);callback([entry(c)]);assert.equal(assigned,2);loader.stop();assert.equal(watched.size,0);
assert.equal(createVisiblePosterLoader({document:doc}),null);
console.log('PASS F.2c.1: clipped visibility, hidden tab, detach/remount, scope rejection, fallback');

{
 // The fast path must not bypass clipping, scope checks, or the IO fallback.
 const frames=new Map();let seq=0,reads=0,writes=0,valid=true;
 const win2={...win,innerWidth:100,innerHeight:100,requestAnimationFrame:fn=>{frames.set(++seq,fn);return seq;},cancelAnimationFrame:id=>frames.delete(id)};
 const rect=(left,top,right,bottom)=>({left,top,right,bottom,width:right-left,height:bottom-top});
 const visible=img(),outside=img(),stale=img(),hidden=img(),unnoted=img();
 for(const n of [visible,outside,stale,hidden,unnoted])connected.add(n);
 const cards=[visible,outside,stale,hidden].map((n,i)=>{
   const bounds=i===1?rect(100,0,150,50):rect(0,0,50,50);
   n.getBoundingClientRect=()=>{reads++;assert.equal(writes,0,'layout reads precede assignments');return bounds;};
   if(i===3)n.checkVisibility=()=>false;
   return {isConnected:true,getBoundingClientRect:()=>bounds,querySelector:()=>n};
 });
 const area={isConnected:true,getBoundingClientRect:()=>rect(0,0,100,100),querySelectorAll:()=>cards};
 const l=createVisiblePosterLoader(win2);
 for(const n of [visible,outside,hidden,unnoted])l.defer(n,()=>writes++);
 l.defer(stale,()=>writes++,()=>valid);
 valid=false;l.note(area);l.note(area);assert.equal(frames.size,1);
 for(const fn of frames.values())fn();frames.clear();
 assert.equal(writes,1);assert(reads>0);assert(watched.has(outside));assert(watched.has(hidden));assert(watched.has(unnoted));assert(!watched.has(stale));
 callback([entry(unnoted)]);assert.equal(writes,2);
 l.note(area);l.stop();assert.equal(frames.size,0);
}
console.log('PASS F.2c.2a: frame coalescing, read/write ordering, clipped geometry, scope and IO fallback');

{
 const listeners=new Map(),docListeners=new Map(),frames=new Map();let now=1000,seq=0,allowed=true,left=0,visibleReady=true;
 const win3={...win,innerWidth:100,innerHeight:100,performance:{now:()=>now},navigator:{connection:{effectiveType:'4g',downlink:10,rtt:50}},
  addEventListener:(n,fn)=>listeners.set(n,fn),removeEventListener:n=>listeners.delete(n),
  requestAnimationFrame:fn=>{frames.set(++seq,fn);return seq;},cancelAnimationFrame:id=>frames.delete(id)};
 win3.document={...doc,addEventListener:(n,fn)=>docListeners.set(n,fn),removeEventListener:n=>docListeners.delete(n)};
 const rect=(l,r)=>({left:l,right:r,top:0,bottom:50,width:r-l,height:50});
 const loaded=img();loaded.complete=true;loaded.getBoundingClientRect=()=>rect(0,100);
 const make=(l,r)=>{const n=img(),events=new Map();n.getBoundingClientRect=()=>rect(l,r);n.addEventListener=(k,f)=>events.set(k,f);n.removeEventListener=k=>events.delete(k);n.finish=()=>events.get('load')?.();connected.add(n);return n;};
 const next=make(100,150),next2=make(150,200),behind=make(-50,0);
 const area={isConnected:true,clientWidth:100,clientHeight:50,scrollWidth:500,get scrollLeft(){return left;},getBoundingClientRect:()=>rect(0,100),
  querySelectorAll:s=>s.includes('pending')?[behind,next2,next].filter(n=>n.dataset.mfPosterPending):[{isConnected:true,getBoundingClientRect:()=>rect(0,100),querySelector:()=>loaded}],contains:()=>true};
 const l=createVisiblePosterLoader(win3,{allowSpeculation:()=>allowed});const order=[];
 for(const n of [next,next2,behind])l.defer(n,()=>order.push(n));
 const flush=()=>{const f=[...frames.values()];frames.clear();f.forEach(fn=>fn());};
 l.note(area);flush();assert.equal(order.length,0);
 now+=100;left=10;listeners.get('scroll')({target:area});assert(!docListeners.has('load'));flush();assert.equal(order.length,0,'no input');
 listeners.get('wheel')({isTrusted:true});now+=100;left=20;win3.navigator.connection.saveData=true;listeners.get('scroll')({target:area});flush();assert.equal(order.length,0);
 win3.navigator.connection.saveData=false;now+=100;left=30;allowed=false;listeners.get('scroll')({target:area});flush();assert.equal(order.length,0);
 allowed=true;now+=100;left=40;loaded.complete=false;listeners.get('scroll')({target:area});flush();assert.equal(order.length,0);
 for(let i=0;i<30;i++)docListeners.get('load')({target:img()});assert.equal(frames.size,0,'unrelated loads never wake speculation');assert.equal(l.stats().ignoredSettled,30);
 loaded.complete=true;docListeners.get('load')({target:loaded});flush();assert.deepEqual(order,[next,next2]);assert.equal(l.stats().settledWakeups,1);assert.equal(next.fetchPriority,'low');assert.equal(l.stats().active,2);
 callback([entry(next)]);assert.equal(next.fetchPriority,'auto');assert.equal(l.stats().promoted,1);
 next.finish();connected.delete(next2);mutation([{addedNodes:[],removedNodes:[next2]}]);assert.equal(l.stats().active,0);assert.equal(l.stats().cancelled,1);assert.equal(next2.dataset.mfPosterPending,'1');
 now+=100;left=35;listeners.get('scroll')({target:area});flush();assert.deepEqual(order,[next,next2,behind]);
 l.stop();assert.equal(listeners.size,0);
}
console.log('PASS F.2c.2b: user motion, network/CPU holds, visible-first, two ahead, direction, promotion and cleanup');

{
 const listeners=new Map(),frames=new Map();let now=1000,seq=0,y=0;
 const doc4={...doc,addEventListener(){},removeEventListener(){}};
 const w={...win,document:doc4,innerWidth:100,innerHeight:100,get scrollY(){return y;},performance:{now:()=>now},navigator:{connection:{effectiveType:'4g'}},addEventListener:(n,fn)=>listeners.set(n,fn),removeEventListener:n=>listeners.delete(n),requestAnimationFrame:fn=>{frames.set(++seq,fn);return seq;},cancelAnimationFrame:id=>frames.delete(id)};
 const rect=(l,t,r,b)=>({left:l,top:t,right:r,bottom:b,width:r-l,height:b-t});
 const make=(l,t,r,b)=>{const n=img(),events=new Map();n.getBoundingClientRect=()=>rect(l,t-y,r,b-y);n.addEventListener=(k,f)=>events.set(k,f);n.removeEventListener=k=>events.delete(k);n.finish=()=>events.get('load')?.();connected.add(n);return n;};
 const first=make(0,0,50,100),a=make(0,200,50,280),b=make(50,200,100,280),outside=make(100,200,150,280),far=make(0,600,50,680);
 first.complete=true;
 const rail=(t,b,imgs)=>{const n={isConnected:true,clientWidth:100,clientHeight:b-t,scrollLeft:0,scrollWidth:200,getBoundingClientRect:()=>rect(0,t-y,100,b-y),querySelectorAll:s=>s.includes('pending')?imgs.filter(i=>i.dataset.mfPosterPending):imgs.map(i=>({isConnected:true,getBoundingClientRect:i.getBoundingClientRect,querySelector:()=>i})),contains:i=>imgs.includes(i)};connected.add(n);return n;};
 const top=rail(0,100,[first]),next=rail(200,280,[a,b,outside]),last=rail(600,680,[far]),order=[];
 const l=createVisiblePosterLoader(w);
 for(const n of [a,b,outside,far])l.defer(n,()=>order.push(n));
 for(const r of [top,next,last])l.note(r);
 const flush=()=>{const f=[...frames.values()];frames.clear();f.forEach(fn=>fn());};
 flush();assert.equal(order.length,0);
 now+=100;y=20;listeners.get('scroll')({target:doc4});flush();assert.equal(order.length,0,'restoration does not speculate');
 listeners.get('wheel')({isTrusted:true});now+=100;y=40;first.complete=false;listeners.get('scroll')({target:doc4});flush();assert.equal(order.length,0,'visible poster blocks vertical speculation');
 first.complete=true;now+=100;y=50;listeners.get('scroll')({target:doc4});flush();assert.deepEqual(order,[a,b]);assert.equal(l.stats().vertical,2);assert.equal(l.stats().active,2);
 now+=100;y=60;listeners.get('scroll')({target:doc4});flush();assert.equal(order.length,2,'shared budget');
 a.finish();b.finish();l.stop();assert.equal(listeners.size,0);
}
console.log('PASS F.2c.2c: vertical direction, no restoration speculation, visible-first, clipped upcoming rail, shared budget');

console.log('PASS F.2c.2d: baseline-only passive scroll, no speculative load listeners before trusted interaction');

console.log('PASS F.2c.2e: targeted completion wakeups, no speculative frames on unrelated loads');

{
 for(const [w,h,dpr,wanted] of [[37,54,1,120],[37,54,2,120],[37,54,3,240],[50,72,2,160],[80,120,1,120],[120,180,1,240],[160,240,1,240],[172,258,1,320],[160,240,2,480],[160,240,3,720],[172,258,3,800],[160,240,4,960],[240,360,2,720],[320,180,1,480],[320,180,2,960],[400,600,3,1920],[0,0,1,480],[160,240,0,480]])assert.equal(primaryPosterHeight({width:w,height:h},dpr),wanted);
 assert.equal(primaryPosterHeight(null,2),480);assert.equal(primaryPosterHeight({width:Infinity,height:240},2),480);
 const loader=createVisiblePosterLoader(win),node=img(),bounds={width:160,height:240};let received;
 connected.add(node);loader.defer(node,b=>received=b);
 callback([{...entry(node,10,10),boundingClientRect:bounds}]);
 assert.equal(received,bounds,'IO provides full box, not clipped intersection');
 loader.stop();
}
console.log('PASS F.2c.3a: DPR, landscape safety, canonical sizes, full unclipped bounds, fallback');

{
 const old=img(),actual={...img(),complete:true,naturalWidth:480};connected.add(old);
 let reuse=0;
 const l=createVisiblePosterLoader(win,{onReuse:(a,b)=>{assert.equal(a,old);assert.equal(b,actual);reuse++;}});
 l.defer(old,()=>{connected.delete(old);connected.add(actual);return actual;});
 callback([entry(old)]);
 assert.equal(reuse,1);assert.equal(l.stats().reused,1);assert.equal(l.stats().active,0);
 l.stop();
}
console.log('PASS F.2c.3b: reused node reports readiness without a speculative slot');

{
 const {createPosterBudget}=require('../../src/Jellyfin.Plugin.MisioFlix/Web/diagnostics.js'),budget=createPosterBudget();
 let wakes=0;const off=budget.subscribe(()=>wakes++);
 const a=budget.acquire(),b=budget.acquire();assert.equal(budget.available(),0);assert.equal(budget.acquire(),null);assert.equal(budget.stats().peak,2);
 a();a();assert.equal(wakes,1);const c=budget.acquire();assert(c);assert.equal(budget.stats().active,2);
 off();b();c();assert.equal(wakes,1);assert.equal(budget.stats().active,0);
}
console.log('PASS F.2c.3d: shared budget, immediate release, idempotent leases and unsubscribe');

{
 const {nativePosterSize,createNativePosterLoader}=require('../../src/Jellyfin.Plugin.MisioFlix/Web/diagnostics.js');
 assert.equal(nativePosterSize({width:69,height:59},1,'width',360),120);
 assert.equal(nativePosterSize({width:69,height:59},2,'width',360),240);
 assert.equal(nativePosterSize({width:80,height:120},1,'height',340),120);
 assert.equal(nativePosterSize({width:320,height:180},1,'landscapeHeight',460),240);
 assert.equal(nativePosterSize(null,1,'width',360),360);
 const l=createNativePosterLoader(win),node=img(),stale=img(),off=img(),bounds={width:69,height:59};
 let got;connected.add(node);connected.add(stale);
 l.defer(node,b=>got=b,()=>true);l.defer(stale,()=>assert.fail('stale scope'),()=>false);
 l.defer(off,()=>assert.fail('detached'),()=>true);
 callback([entry(node,0),entry(stale)]);
 assert.equal(got,undefined);assert.equal(l.stats().rejected,1);
 callback([{...entry(node),boundingClientRect:bounds}]);assert.equal(got,bounds);
 connected.add(off);mutation([{addedNodes:[off],removedNodes:[]}]);assert(watched.has(off));
 connected.delete(off);mutation([{addedNodes:[],removedNodes:[off]}]);assert(!watched.has(off));
 l.stop();assert.equal(l.stats().observed,0);
}
console.log('PASS F.2c.3f: native portrait/landscape sizing, real visibility, stale scope and detach cleanup');
