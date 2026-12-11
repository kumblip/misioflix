'use strict';
const assert=require('node:assert/strict');
const {createVisiblePosterLoader}=require('../../src/Jellyfin.Plugin.MisioFlix/Web/diagnostics.js');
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
 now+=100;left=10;listeners.get('scroll')({target:area});flush();assert.equal(order.length,0,'no input');
 listeners.get('wheel')({isTrusted:true});now+=100;left=20;win3.navigator.connection.saveData=true;listeners.get('scroll')({target:area});flush();assert.equal(order.length,0);
 win3.navigator.connection.saveData=false;now+=100;left=30;allowed=false;listeners.get('scroll')({target:area});flush();assert.equal(order.length,0);
 allowed=true;now+=100;left=40;loaded.complete=false;listeners.get('scroll')({target:area});flush();assert.equal(order.length,0);
 loaded.complete=true;docListeners.get('load')({target:loaded});flush();assert.deepEqual(order,[next,next2]);assert.equal(next.fetchPriority,'low');assert.equal(l.stats().active,2);
 callback([entry(next)]);assert.equal(next.fetchPriority,'auto');assert.equal(l.stats().promoted,1);
 next.finish();next2.finish();assert.equal(l.stats().active,0);
 now+=100;left=35;listeners.get('scroll')({target:area});flush();assert.deepEqual(order,[next,next2,behind]);
 l.stop();assert.equal(listeners.size,0);
}
console.log('PASS F.2c.2b: user motion, network/CPU holds, visible-first, two ahead, direction, promotion and cleanup');
