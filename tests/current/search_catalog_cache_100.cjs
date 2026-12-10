'use strict';
const {test}=require('node:test'),assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
function fn(name){const start=source.search(new RegExp('^  (?:async )?function '+name+'\\(', 'm'));assert.ok(start>=0,name);const end=source.indexOf('\n  }',start)+4;assert.ok(end>start);return source.slice(start,end);}
test('search, proposals and manual refresh share United adapter; no old network or disk fallback',async()=>{
 const calls=[],data={items:[{id:'a'.repeat(32)}]};let available=true;
 const ctx={unitedCatalog:async(...a)=>{calls.push(a);return available?data:undefined;},request(){assert.fail('legacy network');},readCatalogSnapshot(){assert.fail('legacy disk');}};
 vm.createContext(ctx);vm.runInContext(fn('getCatalogForSearch')+'\n'+fn('fetchCurrentCatalog'),ctx);
 assert.equal(await ctx.getCatalogForSearch('proposals'),data);assert.deepEqual(calls[0],['proposals','',false]);
 assert.equal(await ctx.getCatalogForSearch('abc'),data);assert.deepEqual(calls[1],['search','abc',false]);
 assert.equal(await ctx.fetchCurrentCatalog('abc'),data);assert.deepEqual(calls[2],['search','abc',true]);
 available=false;await assert.rejects(ctx.getCatalogForSearch('abc'),/United/);
});
