'use strict';
const {test}=require('node:test'),assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
test('proposals use only the authorized catalog without a second watchlist startup queue',async()=>{
 const start=source.indexOf('  async function getRecommendationCatalog()'),end=source.indexOf('  let catalogInteractionUntil=',start);
 assert.ok(start>0&&end>start);
 const data={items:[{id:'a'.repeat(32)}]},calls=[];
 const ctx={getCatalogForSearch:async scope=>{calls.push(scope);return data;}};
 vm.createContext(ctx);vm.runInContext(source.slice(start,end),ctx);
 assert.equal(await ctx.getRecommendationCatalog(),data);
 assert.deepEqual(calls,['proposals']);
 ctx.getCatalogForSearch=async()=>{throw Error('offline');};
 await assert.rejects(ctx.getRecommendationCatalog(),/offline/);
 assert(!source.includes('beginStartupWatchlist')&&!source.includes('startupWatchlistForCatalog')&&!source.includes('refreshEarlyWatchlist'));
});
