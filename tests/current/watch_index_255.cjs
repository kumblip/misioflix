'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const U=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-catalog.js'),V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js');
const src=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const start=src.indexOf('  function watchIndexFresh()'),end=src.indexOf('  function clearWatchForChange(',start);
assert(start>0&&end>start);
const id=n=>n.toString(16).padStart(32,'0'),server=id(901),profile=id(902),lib=id(903),x=id(1),y=id(2);
const headerJson=JSON.stringify({schemaVersion:1,server,profile,languageRevision:'1',malAccount:0,coverage:['media'],libraries:[{id:lib,name:'Movies',category:'movies'}]});
const initial=[{id:x,type:'Movie',title:'A',library_ids:[lib],watch:{watchStatus:'unwatched'}},{id:y,type:'Movie',title:'B',library_ids:[lib],watch:{watchStatus:'started'}}];
function packet(rows){const entries=new Map(rows.map(row=>{const json=JSON.stringify(row);return [row.id,{id:row.id,json,hash:U.sha256(json)}];}));return {schemaVersion:1,mode:'full',baseRevision:null,revision:U.sha256(U.manifest(U.sha256(headerJson),entries)),headerJson,count:rows.length,changed:[...entries.values()],removed:[]};}
let current=packet(initial),network=0,now=1,session='A';
const store=U.create({getSession:()=>({server,profile,session}),transport:async()=>{network++;return current;},requireCoverage:['media']});
const view=V.create(store),state={store,last:1,dirty:false};
const ctx={UNITED_REFRESH_MS:10800000,Date:{now:()=>now},unitedRuntime:()=>state,unitedRead:async(path,method)=>{await store.open();return view.read(path,method);}};
vm.createContext(ctx);vm.runInContext(src.slice(start,end),ctx);
const path='/home/recommendation-watch-status';
(async()=>{
 assert.equal(ctx.watchIndexFresh(),false);
 const results=await Promise.all(Array.from({length:6},()=>ctx.readWatchIndex(path)));
 assert.equal(network,1);assert.equal(results[0][x].watchStatus,'unwatched');assert.equal(results[0][y].watchStatus,'started');assert.strictEqual(results[0][x],store.get(x).watch);
 assert.equal(ctx.watchIndexFresh(),true);
 current=packet([{...initial[0],watch:{watchStatus:'watched'}}]);await store.sync();
 const after=await ctx.readWatchIndex(path);assert.equal(after[x].watchStatus,'watched');assert.equal(after[y],undefined);assert.equal(network,2);
 assert.strictEqual(after[x],store.get(x).watch);
 state.dirty=true;assert.equal(ctx.watchIndexFresh(),false);state.dirty=false;state.verifyNext=true;assert.equal(ctx.watchIndexFresh(),false);state.verifyNext=false;
 now=10800001;assert.equal(ctx.watchIndexFresh(),false);
 assert(!src.includes('const WATCH_INDEX_TTL')&&!src.includes('function scheduleWatchWarmup(')&&!src.includes('let watchIndex=null'));
 console.log('PASS watch index: canonical shared generation, private change/removal, no five-minute cache or prewarm scheduler');
})().catch(e=>{console.error(e);process.exitCode=1;});
