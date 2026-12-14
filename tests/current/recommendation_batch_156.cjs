'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const src=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const start=src.indexOf('  async function recommendationCards('),end=src.indexOf('  // v0.4.110:',start);
assert(start>0&&end>start);
const id=n=>n.toString(16).padStart(32,'0');
let calls=0;const card={id:id(1)};
const ctx={validId:x=>/^[0-9a-f]{32}$/.test(x),compactId:x=>x,unitedRead:async(path,method)=>{calls++;assert.equal(method,'GET');assert.equal(path,'/home/recommendation-cards?ids='+card.id);return [card];}};
vm.createContext(ctx);vm.runInContext(src.slice(start,end),ctx);
(async()=>{
 assert.equal((await ctx.recommendationCards([])).length,0);assert.equal(calls,0);
 await assert.rejects(ctx.recommendationCards([card.id],()=>false),/Zmieniono widok/);assert.equal(calls,0);
 assert.strictEqual((await ctx.recommendationCards([card.id,card.id,'invalid']))[0],card);
 ctx.unitedRead=async()=>{throw Error('HTTP 403');};await assert.rejects(ctx.recommendationCards([card.id]),/HTTP 403/);
 ctx.unitedRead=async()=>undefined;await assert.rejects(ctx.recommendationCards([card.id]),/United/);
 ctx.unitedRead=async()=>[card];assert.strictEqual((await ctx.recommendationCards([card.id]))[0],card);
 console.log('PASS proposal cards: cancellation before read, canonical identity, denial fails closed, no native retry queue');
})().catch(e=>{console.error(e);process.exitCode=1;});
