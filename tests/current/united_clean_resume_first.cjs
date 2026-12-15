'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const s=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const a=s.indexOf('  let resumeReadGeneration=0;'),b=s.indexOf('  // Search stays outside the homepage flow.',a);
assert(a>0&&b>a);
let ready=false,identity='A',serial=1,native=[],canonical=[],painted=[],errors=0;
const state={store:{ready:()=>ready}};
const result=n=>({items:[{item:{id:String(n)},resumeId:String(n),positionTicks:n}],hidden:[]});
const ctx={AbortController,registryIdentity:()=>identity,startupSyncMutation:0,isCurrent:x=>x===serial,unitedFirstPageState:()=>ready?null:state,
 resumeData:{items:[],hidden:[]},paintResume:()=>painted.push(JSON.stringify(ctx.resumeData)),
 requestUnshared:(path,method,payload,timeout,signal)=>new Promise(resolve=>native.push({resolve,signal})),
 request:()=>new Promise((resolve,reject)=>canonical.push({resolve,reject})),
 homeRoot:{querySelector:()=>({replaceChildren:()=>errors++})},own:()=>({})};
vm.createContext(ctx);vm.runInContext(s.slice(a,b),ctx);
const tick=()=>new Promise(r=>setImmediate(r));
(async()=>{
 const first=ctx.loadResume(serial);native[0].resolve(result(1));await tick();assert.equal(painted.length,1);
 ready=true;canonical[0].resolve(result(1));await first;assert.equal(painted.length,1);assert(native[0].signal.aborted);
 ready=false;const second=ctx.loadResume(serial);native[1].resolve(result(2));await tick();assert.equal(painted.length,2);
 ready=true;canonical[1].resolve(result(3));await second;assert.equal(painted.length,3);assert.equal(ctx.resumeData.items[0].positionTicks,3);
 ready=false;const third=ctx.loadResume(serial);ready=true;canonical[2].resolve(result(4));await third;native[2].resolve(result(5));await tick();assert.equal(painted.length,4);assert.equal(ctx.resumeData.items[0].positionTicks,4);
 ready=false;const fourth=ctx.loadResume(serial);ctx.startupSyncMutation++;native[3].resolve(result(6));await tick();assert.equal(painted.length,4);
 ready=true;canonical[3].resolve(result(7));await fourth;assert.equal(painted.length,5);
 ready=false;const fifth=ctx.loadResume(serial);identity='B';serial++;native[4].resolve(result(8));canonical[4].resolve(result(8));await fifth;assert.equal(painted.length,5);
 ready=true;const warm=ctx.loadResume(serial);assert.equal(native.length,5);canonical[5].resolve(result(9));await warm;assert.equal(painted.length,6);assert.equal(errors,0);
 console.log('PASS United Clean native resume: before full catalog, identical response no repaint, canonical precedence, mutation/session cancellation and warm path');
 // The collapsed heading uses only the canonical private list, with no speculative request.
 const from=s.indexOf('  async function paintWatchlistShelf('),to=s.indexOf('  function openWatchlist()',from);
 assert(from>0&&to>from);
 let full=[],hydrations=0,hidden=0;
 const plan='a'.repeat(32);
 const wrow={section:{isConnected:true,hidden:true},refresh:{disabled:false},scroll:{replaceChildren(){}},job:0,expanded:false};
 const wctx={epoch:serial,isCurrent:x=>x===serial,watchlistShelf:wrow,SHELF_LIMIT:10,
  requestUnshared:()=>{throw Error('unexpected speculative read');},
  loadWatchlist:()=>new Promise((resolve,reject)=>full.push({resolve,reject})),
  hideEmptyWatchlist:r=>{hidden++;r.section.hidden=true;},historyCardPage:async()=>{hydrations++;return {items:[]};},own:()=>({})};
 vm.createContext(wctx);vm.runInContext(s.slice(from,to),wctx);
 let task=wctx.paintWatchlistShelf();assert.equal(wrow.section.hidden,true);
 full[0].resolve([plan]);await task;assert.equal(wrow.section.hidden,false);assert.equal(hydrations,0);
 task=wctx.paintWatchlistShelf();full[1].resolve([]);await task;assert.equal(wrow.section.hidden,true);assert.equal(hidden,1);
 const stale=wctx.paintWatchlistShelf(),current=wctx.paintWatchlistShelf();full[3].resolve([]);await current;full[2].resolve([plan]);await stale;assert.equal(wrow.section.hidden,true);
 task=wctx.paintWatchlistShelf(true);full[4].resolve([plan]);await task;assert.equal(wrow.section.hidden,false);assert.equal(hydrations,0);
 wrow.expanded=true;task=wctx.paintWatchlistShelf();full[5].resolve([plan]);await task;assert.equal(hydrations,1);
 console.log('PASS United Clean watchlist: canonical heading, no speculative read, stale response guard and on-demand hydration');
})().catch(e=>{console.error(e);process.exitCode=1;});
