'use strict';
const {test}=require('node:test'),assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
function fn(name){const start=source.search(new RegExp('^  (?:async )?function '+name+'\\(', 'm'));assert.ok(start>=0,name);const end=source.indexOf('\n  }',start)+4;assert.ok(end>start);return source.slice(start,end);}
test('recommendations and watchlist use the same verified United generation',async()=>{
 const items=[{id:'a'.repeat(32)}],list={['b'.repeat(32)]:'2026-01-01'},job={},calls=[];
 const data={items};const ctx={getCatalogForSearch:async scope=>{calls.push(scope);return data;},startupWatchlistForCatalog:()=>job,finishStartupWatchlist:(j,x)=>{assert.equal(j,job);assert.equal(x,list);calls.push('watchlist');},unitedState:{views:{watchlist:()=>list}},request(){assert.fail('old startup request');}};
 vm.createContext(ctx);vm.runInContext(fn('getRecommendationCatalog'),ctx);
 assert.equal(await ctx.getRecommendationCatalog(),data);assert.deepEqual(calls,['proposals','watchlist']);
 assert.equal(await ctx.getRecommendationCatalog(),data);assert.deepEqual(calls,['proposals','watchlist','proposals','watchlist']);
 ctx.getCatalogForSearch=async()=>{throw Error('offline');};await assert.rejects(ctx.getRecommendationCatalog(),/offline/);assert.equal(calls.length,4);
});
