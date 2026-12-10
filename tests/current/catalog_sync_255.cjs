'use strict';
const {test}=require('node:test'),assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
function fn(name){const start=source.search(new RegExp('^  (?:async )?function '+name+'\\(', 'm'));assert.ok(start>=0,name);const end=source.indexOf('\n  }',start)+4;assert.ok(end>start);return source.slice(start,end);}
test('own library reads only United, even without the old browser modules',async()=>{
 const calls=[],items=[{id:'a'.repeat(32)}];let fail=false;
 const ctx={unitedCatalog:async(kind,scope)=>{calls.push([kind,scope]);return fail?undefined:{items};},request(){assert.fail('legacy request');},window:{indexedDB:{open(){assert.fail('legacy IndexedDB');}}}};
 vm.createContext(ctx);vm.runInContext(fn('readOwnCatalog'),ctx);
 const lib={id:'b'.repeat(32)};assert.equal((await ctx.readOwnCatalog(lib)).items,items);assert.equal(calls[0][0],'own');assert.equal(calls[0][1],lib.id);
 assert.ok(!source.includes("function ownCatalogDb("));fail=true;await assert.rejects(ctx.readOwnCatalog(lib),/United/);assert.equal(calls.length,2);
});
