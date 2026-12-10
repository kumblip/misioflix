'use strict';
const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict');
const js=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const a=js.indexOf('  let watchlistCache=null'),b=js.indexOf('  async function changeWatchlist',a);
const id='a'.repeat(32);let token='u1',scope='server1-user1-token1',now=100000,calls=0;
const ctx={owner:token,epoch:1,currentToken:()=>token,registryIdentity:()=>scope,validId:s=>/^[a-f0-9]{32}$/.test(s),compactId:s=>s,Date:class extends Date{static now(){return now;}},request:async()=>{calls++;return {[id]:'2026-12-01T10:00:00Z'};}};
vm.createContext(ctx);vm.runInContext(js.slice(a,b)+'\nthis.read=loadWatchlist;this.invalidate=()=>{watchlistCache=null};this.metrics=()=>({...watchlistReadMetrics});',ctx);
(async()=>{
 const results=await Promise.all([ctx.read(),ctx.read()]);assert.equal(calls,1);assert.equal(results[0][0],id);assert.equal(results[1][0],id);
 now+=5000;ctx.epoch++;await ctx.read();assert.equal(calls,1);
 now+=20000;await ctx.read();assert.equal(calls,1); // same view keeps prior semantics
 ctx.epoch++;await ctx.read();assert.equal(calls,1); // retained across ordinary navigation
 now+=300001;ctx.epoch++;await ctx.read();assert.equal(calls,2); // freshness expired across views
 await ctx.read(true);assert.equal(calls,3); // explicit refresh
 scope='server2-user1-token1';await ctx.read();assert.equal(calls,4); // same token but different server
 ctx.invalidate();await ctx.read();assert.equal(calls,5);
 assert.equal(ctx.metrics().joined,1);assert.equal(ctx.metrics().hits,3);
 console.log('PASS 259: joined read, 5 min cross-view reuse, expiry, explicit refresh, server scope, invalidation');
})().catch(e=>{console.error(e);process.exitCode=1;});
