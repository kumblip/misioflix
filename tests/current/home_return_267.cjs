'use strict';
const {test}=require('node:test'),assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const home=fs.readFileSync(require('node:path').join(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
function fixture(){
 let now=1000000,identity='A',scope='S',accepted=0;
 const ctx={Date:{now:()=>now},registryIdentity:()=>identity,catalogFullKey:()=>scope,validId:x=>/^[a-f0-9]{32}$/.test(x||''),compactId:x=>String(x||'').replaceAll('-','').toLowerCase(),isCurrent:()=>true,SHELF_LIMIT:10,RECOMMENDATION_CARD_TTL_MS:45000,recommendationCardCache:new Map(),recommendationCardInFlight:new Map(),recommendationCardQueue:[],clearRecommendationCardCache(){ctx.recommendationCardCache.clear();},dropSharedCard(){},acceptShelfResponse(){accepted++;},randomizeRecommendations:xs=>xs.slice(),startupCatalogJob:null};
 vm.createContext(ctx);vm.runInContext(home.slice(home.indexOf('  let retainedStartup='),home.indexOf('  function startupSupported()')),ctx);
 const id='a'.repeat(32),lib='b'.repeat(32),other='c'.repeat(32),row={id,type:'Movie',library_ids:[lib]},value={row,technical:row,hash:'old'};
 const job={identity,scope,rows:new Map([[id,value]]),data:{items:[row]},profileBound:true,validated:true,validatedAt:now-600000,serial:1};ctx.startupCatalogJob=job;
 return {ctx,job,id,lib,other,row,value,setNow:x=>now=x,setIdentity:x=>identity=x,setScope:x=>scope=x,accepted:()=>accepted};
}
test('retention is session-bound, not time-bound, current profile and scope are mandatory',()=>{
 const {ctx,job,setIdentity}=fixture();assert.equal(ctx.retainableStartup(job,'A','S'),true);
 assert.equal(ctx.retainableStartup({...job,retainedAt:1000000},'A','S',1119999),true);
 assert.equal(ctx.retainableStartup({...job,retainedAt:1000000},'A','S',9120000),true);
 assert.equal(ctx.retainableStartup(job,'B','S'),false);assert.equal(ctx.retainableStartup(job,'A','T'),false);
 assert.equal(ctx.retainableStartup({...job,profileBound:false},'A','S'),false);
});
test('rating-only change does not discard watch index; watch and structural changes identify roots',()=>{
 const {ctx,id,lib,row,value}=fixture();const old=new Map([[id,value]]);
 const changed={...value,hash:'new',row:{...row,personal:{rating:3}}};let r=ctx.changedStartupRecords(old,new Map([[id,changed]]));assert.deepEqual([...r.ids],[id]);assert.equal(r.watch.length,0);
 const watched={...changed,hash:'watched',row:{...changed.row,personal:{rating:3,localState:'watched'}}};r=ctx.changedStartupRecords(new Map([[id,changed]]),new Map([[id,watched]]));assert.equal(r.watch[0].id,id);
 const add='d'.repeat(32);r=ctx.changedStartupRecords(old,new Map([[add,{row:{id:add,type:'Movie',library_ids:[lib]},technical:{},hash:'added'}]]));assert.deepEqual(new Set(r.ids),new Set([id,add]));assert.equal(r.watch.length,2);
});
test('first-page shelf reuse requires an authorized current member, matching profile, unexpired data',()=>{
 const {ctx,job,id,lib,other,setIdentity,setNow,accepted}=fixture();const row={lib:{id:lib,category:'movies'},mode:'latest',loaded:false,filtered:null};
 ctx.rememberInitialShelf(row,{items:[{id}],hasMore:false},'latest',0);assert.equal(ctx.restoreInitialShelf(row),true);assert.equal(accepted(),1);
 setIdentity('B');assert.equal(ctx.restoreInitialShelf(row),false);setIdentity('A');
 job.rows.get(id).row.library_ids=[other];assert.equal(ctx.restoreInitialShelf(row),false);job.rows.get(id).row.library_ids=[lib];
 ctx.rememberInitialShelf(row,{items:[{id}],hasMore:false},'latest',0);setNow(1045000);assert.equal(ctx.restoreInitialShelf(row),false);
});
