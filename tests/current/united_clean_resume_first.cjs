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
 // The ready-list only controls the collapsed heading, never hydrates cards.
 const from=s.indexOf('  async function paintWatchlistShelf('),to=s.indexOf('  function openWatchlist()',from);
 assert(from>0&&to>from);
 let early=[],full=[],hydrations=0,hidden=0;
 const plan='a'.repeat(32),date='2026-01-01T10:00:00Z';
 const wrow={section:{isConnected:true,hidden:true},refresh:{disabled:false},scroll:{replaceChildren(){}},job:0,expanded:false};
 const wctx={AbortController,epoch:serial,registryIdentity:()=>identity,startupSyncMutation:0,isCurrent:x=>x===serial,unitedFirstPageState:()=>ready?null:state,watchlistShelf:wrow,
  requestUnshared:(path,method,payload,timeout,signal)=>{assert.equal(path,'/home/watchlist/ready');return new Promise(resolve=>early.push({resolve,signal}));},
  normalizeWatchlistIds:data=>Object.keys(data),loadWatchlist:()=>new Promise((resolve,reject)=>full.push({resolve,reject})),
  hideEmptyWatchlist:r=>{hidden++;r.section.hidden=true;},historyCardPage:async()=>{hydrations++;return {items:[]};},own:()=>({})};
 vm.createContext(wctx);vm.runInContext(s.slice(from,to),wctx);
 ready=false;let task=wctx.paintWatchlistShelf();early[0].resolve({ready:true,items:{[plan]:date}});await tick();assert.equal(wrow.section.hidden,false);assert.equal(hydrations,0);
 ready=true;full[0].resolve([]);await task;assert.equal(wrow.section.hidden,true);assert.equal(hidden,1);assert(early[0].signal.aborted);
 ready=false;task=wctx.paintWatchlistShelf();early[1].resolve({ready:false,items:{[plan]:date}});await tick();assert.equal(wrow.section.hidden,true);
 ready=true;full[1].resolve([plan]);await task;assert.equal(wrow.section.hidden,false);
 wrow.section.hidden=true;ready=false;task=wctx.paintWatchlistShelf();ready=true;full[2].resolve([]);await task;early[2].resolve({ready:true,items:{[plan]:date}});await tick();assert.equal(wrow.section.hidden,true);
 ready=false;task=wctx.paintWatchlistShelf();wctx.startupSyncMutation++;early[3].resolve({ready:true,items:{[plan]:date}});await tick();assert.equal(wrow.section.hidden,true);
 ready=true;full[3].resolve([]);await task;
 ready=false;task=wctx.paintWatchlistShelf();early[4].resolve({ready:true,items:{[plan]:date}});await tick();assert.equal(wrow.section.hidden,false);full[4].reject(Error('503'));await task;assert.equal(wrow.section.hidden,true);
 task=wctx.paintWatchlistShelf(true);assert.equal(early.length,5);full[5].resolve([plan]);await task;assert.equal(wrow.section.hidden,false);assert.equal(hydrations,0);
 console.log('PASS United Clean watchlist ready: early collapsed heading, canonical correction, no card hydration, late response/mutation/failure guards');
})().catch(e=>{console.error(e);process.exitCode=1;});
