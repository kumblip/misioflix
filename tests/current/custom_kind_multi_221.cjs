'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const src=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
const start=src.indexOf('  const customKindOptions='),end=src.indexOf('  function customFiltered(',start);
assert(start>=0&&end>start);
const ctx={compactId:x=>x,customNumber:x=>x??null,customStatus:x=>x.watch_status};vm.createContext(Object.assign(ctx,{MisioFlixCatalogRules:require("../../src/Jellyfin.Plugin.MisioFlix/Web/catalog-rules.js")}));vm.runInContext(src.slice(start,end),ctx);
const items=[{id:'m',type:'Movie',anime:false},{id:'s',type:'Series',anime:false},{id:'a',type:'Series',anime:true},{id:'am',type:'Movie',anime:true}];const facts={byId:new Map(items.map(x=>[x.id,x]))};
const ids=def=>items.filter(x=>ctx.customDefinitionMatches(def,x,facts,new Set(),x.anime)).map(x=>x.id);
assert.deepEqual(ids({}),['m','s','a','am']);assert.deepEqual(ids({kind:'all'}),['m','s','a','am']);assert.deepEqual(ids({kind:'anime'}),['a','am']);assert.deepEqual(ids({kind:'movie'}),['m']);assert.deepEqual(ids({kind:'series'}),['s']);
const keys=['movie','series','anime'];for(let mask=0;mask<8;mask++){const kinds=keys.filter((k,i)=>mask&(1<<i));const expected=items.filter(x=>kinds.includes(x.anime?'anime':x.type==='Movie'?'movie':'series')).map(x=>x.id);assert.deepEqual(ids({kinds}),expected);}
assert.deepEqual(ids({kind:'movie',kinds:['series','anime']}),['s','a','am']);
assert.deepEqual(Array.from(ctx.customKinds({kinds:['anime','anime','invalid','series']})),['series','anime']);
console.log('PASS 221: all media-type combinations, anime films, empty selection, old definitions');
