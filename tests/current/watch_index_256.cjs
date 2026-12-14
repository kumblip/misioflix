'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const src=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const start=src.indexOf('  function watchIndexFresh()'),end=src.indexOf('  async function requestUnshared(',start);
assert(start>0&&end>start);
let ready=true,reset=0,own=0;
const ctx={Date,UNITED_REFRESH_MS:10800000,unitedRuntime:()=>({store:{ready:()=>ready},last:Date.now()}),unitedRead:async()=>({}),resetRecommendationWatchStatuses:()=>reset++,libraryFilterIndex:{},ownPage:{refreshWatch:d=>{assert.equal(d.complete,true);own++;}}};
vm.createContext(ctx);vm.runInContext(src.slice(start,end),ctx);
(async()=>{
 assert.equal(ctx.watchIndexFresh(),true);ready=false;assert.equal(ctx.watchIndexFresh(),false);
 ctx.clearWatchForChange({complete:true});assert.equal(reset,1);assert.equal(own,1);assert.equal(ctx.libraryFilterIndex,null);
 ctx.unitedRead=async()=>{throw Error('HTTP 403');};await assert.rejects(ctx.readWatchIndex('/home/recommendation-watch-status'),/403/);
 ctx.unitedRead=async()=>[];await assert.rejects(ctx.readWatchIndex('/home/recommendation-watch-status'),/statusy/);
 ctx.unitedRead=async()=>undefined;await assert.rejects(ctx.readWatchIndex('/home/recommendation-watch-status'),/statusy/);
 console.log('PASS watch status: no fallback on denial, invalid derived filters cleared, own-library status refresh preserved');
})().catch(e=>{console.error(e);process.exitCode=1;});
