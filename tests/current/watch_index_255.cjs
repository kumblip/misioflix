'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const text=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const policy=text.slice(text.indexOf('  const adaptiveMetrics='),text.indexOf('  let homeRoot = null;'));
const code=policy+text.slice(text.indexOf('  const WATCH_INDEX_TTL='),text.indexOf('  async function requestUnshared('));
let now=0,identity='server/user/session',token='token',calls=[],timers=[];const id='a'.repeat(32),path='/home/recommendation-watch-status';
const ctx={Date:{now:()=>now},owner:token,currentToken:()=>token,registryIdentity:()=>identity,requestUnshared:(p)=>new Promise((resolve,reject)=>calls.push({p,resolve,reject})),request:()=>{throw Error('unexpected fallback')},navigator:{connection:{}},document:{hidden:false},homeRoot:{isConnected:true},isCurrent:s=>s===1,catalogInteractionUntil:0,nativePlayUntil:0,recommendationCardInFlight:new Map(),recommendationCardQueue:[],activeSearch:null,homePreferencesBusy:false,recommendationWatchPending:null,startupCatalogJob:null,recommendationInitialized:false,recommendationCatalogReady:false,rows:new Map(),recommendationRows:new Map(),setTimeout:(fn,ms)=>timers.push({fn,ms})};
vm.createContext(ctx);vm.runInContext(code+'\nthis.api={readWatchIndex,invalidateWatchIndex,watchIndexFresh,scheduleWatchWarmup,watchIndexMetrics};',ctx);const a=ctx.api;
const data={ [id]:{anime:true,malId:1,localState:'started',resuming:true}};
(async()=>{
 a.scheduleWatchWarmup(1);a.scheduleWatchWarmup(1);assert.equal(timers.length,1);assert.equal(calls.length,0);timers.shift().fn();assert.equal(calls.length,1);const p=a.readWatchIndex(path),q=a.readWatchIndex(path);assert.equal(p,q);calls[0].resolve(data);assert.equal(await p,data);assert.equal(await a.readWatchIndex(path),data);assert.equal(calls.length,1);assert.equal(a.watchIndexMetrics.joined,2);assert.equal(a.watchIndexMetrics.hits,1);
 now=20000;assert.equal(a.watchIndexFresh(),true);now=300000;assert.equal(a.watchIndexFresh(),false);const old=a.readWatchIndex(path);assert.equal(calls.length,2);a.invalidateWatchIndex();const fresh=a.readWatchIndex(path);assert.equal(calls.length,3);calls[1].resolve(data);await assert.rejects(old,/Zmieniono status/);const next={ [id]:{...data[id],localState:'watched',resuming:false}};calls[2].resolve(next);assert.equal(await fresh,next);assert.equal(await a.readWatchIndex(path),next);
 identity='other-session';const other=a.readWatchIndex(path);assert.equal(calls.length,4);calls[3].resolve({});await other;
 a.invalidateWatchIndex();ctx.adaptiveNoteCpu(100);a.scheduleWatchWarmup(1);timers.shift().fn();assert.equal(calls.length,4);now+=1600;timers.shift().fn();assert.equal(calls.length,5);calls[4].resolve({});await new Promise(r=>setImmediate(r));
 a.invalidateWatchIndex();ctx.navigator.connection.saveData=true;a.scheduleWatchWarmup(1);assert.equal(timers.length,0);ctx.navigator.connection.saveData=false;a.scheduleWatchWarmup(1);ctx.document.hidden=true;timers.shift().fn();assert.equal(calls.length,5);
 console.log('PASS 255: prewarm, shared raw index, 20 s expiry, invalidation of pending reads, new account, saveData, hidden tab');
})().catch(e=>{console.error(e);process.exitCode=1;});
