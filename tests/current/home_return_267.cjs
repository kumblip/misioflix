'use strict';
const {test}=require('node:test'),assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const home=fs.readFileSync(require('node:path').join(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
function fixture(){
 let now=1000000,identity='A',scope='S',accepted=0,allow=true,requests=0;const user='f'.repeat(32);
 const ctx={Date:{now:()=>now},registryIdentity:()=>identity,catalogFullKey:()=>scope,validId:x=>/^[a-f0-9]{32}$/.test(x||''),compactId:x=>String(x||'').replaceAll('-','').toLowerCase(),isCurrent:()=>true,SHELF_LIMIT:10,RECOMMENDATION_CARD_TTL_MS:45000,recommendationCardCache:new Map(),recommendationCardInFlight:new Map(),recommendationCardQueue:[],clearRecommendationCardCache(){ctx.recommendationCardCache.clear();},dropSharedCard(){},acceptShelfResponse(){accepted++;},randomizeRecommendations:xs=>xs.slice(),startupCatalogJob:null,epoch:1,startupSyncMutation:0,languageIndexRevision:'1',currentUserId:()=>user,ownRegistryCurrent:()=>({rows:[]}),accessMatchesRegistry:()=>true,request:async(path,method,payload)=>{requests++;return {profile:user,libraries:[],allowed:Object.fromEntries(Object.keys(payload.groups).map(k=>[k,allow])),languageRevision:'1'};},syncShelfSort(){},setTimeout(){}};
 vm.createContext(ctx);vm.runInContext(home.slice(home.indexOf('  let retainedStartup='),home.indexOf('  function startupSupported()')),ctx);
 const id='a'.repeat(32),lib='b'.repeat(32),other='c'.repeat(32),row={id,type:'Movie',library_ids:[lib]},value={row,technical:row,hash:'old'};
 const job={identity,scope,rows:new Map([[id,value]]),data:{items:[row]},profileBound:true,validated:true,validatedAt:now-600000,serial:1};ctx.startupCatalogJob=job;
 return {ctx,job,id,lib,other,row,value,setNow:x=>now=x,setIdentity:x=>identity=x,setScope:x=>scope=x,accepted:()=>accepted,setAllow:x=>allow=x,requests:()=>requests};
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
test('all loaded shelf pages survive time; grouped access is fresh, scoped and fails closed',async()=>{
 const {ctx,id,lib,other,setIdentity,setNow,setAllow,requests}=fixture();
 const makeRow=(mode='latest',library=lib)=>({lib:{id:library,category:library==='collections'?'collections':'movies'},mode,loaded:false,filtered:null,section:{isConnected:true,style:{}},rail:{hydrate(items){this.items=items;}}});
 const row=makeRow(),next=makeRow(),second='d'.repeat(32);
 ctx.rememberInitialShelf(row,{items:[{id,type:'Movie'}],nextStartIndex:1,hasMore:true},'latest',0);
 ctx.rememberInitialShelf(row,{items:[{id:second,type:'Series'}],nextStartIndex:2,hasMore:true},'latest',1);
 setNow(9120000);assert.equal(await ctx.restoreRetainedShelf(next),true);assert.equal(next.offset,2);assert.equal(next.rail.items.length,2);assert.equal(requests(),1);
 setIdentity('B');assert.equal(await ctx.restoreRetainedShelf(makeRow()),false);setIdentity('A');
 ctx.epoch=2;setAllow(false);assert.equal(await ctx.restoreRetainedShelf(makeRow()),false);assert.equal(requests(),2);
 const collection=makeRow('random','collections');ctx.rememberInitialShelf(collection,{items:[{id:other,type:'BoxSet'}],hasMore:false},'random',0);
 ctx.epoch=3;setAllow(true);const restored=makeRow('random','collections');assert.equal(await ctx.restoreRetainedShelf(restored),true);assert.equal(restored.rail.items[0].id,other);
});

test('personal-only changes reuse the already compared technical object without serializing again',()=>{
 const {ctx,id,row}=fixture();
 let serialized=0;const technical={...row,toJSON(){serialized++;return row;}};
 const old={row:{...row,personal:{rating:3}},technical,hash:'old'},next={row:{...row,personal:{rating:7}},technical,hash:'new'};
 const changes=ctx.changedStartupRecords(new Map([[id,old]]),new Map([[id,next]]));
 assert.equal(serialized,0);assert.deepEqual([...changes.ids],[id]);assert.equal(changes.watch.length,0);
 const distinct={...next,technical:{...row},hash:'different'};
 assert.equal(ctx.changedStartupRecords(new Map([[id,old]]),new Map([[id,distinct]])).watch.length,0);
 const moved={...distinct,technical:{...row,library_ids:['d'.repeat(32)]}};
 assert.equal(ctx.changedStartupRecords(new Map([[id,old]]),new Map([[id,moved]])).watch.length,1);
});
test('remember position reads geometry once per visible rail and preserves anchor and heights',()=>{
 const {ctx}=fixture(),counts=new Map();
 const make=(key,top,height,visible=true)=>({dataset:{mfPin:key},getClientRects:()=>visible?[{}]:[],getBoundingClientRect(){counts.set(key,(counts.get(key)||0)+1);return {top,height,bottom:top+height};}});
 const sections=[make('above',-180,100),make('hidden',0,100,false),make('zero',0,0),make('anchor',10,100),make('later',110,80)];
 ctx.homeRoot={isConnected:true,querySelectorAll:()=>sections};ctx.window={scrollY:240};ctx.homeViewport=()=>({node:ctx.window,top:20});
 const saved=ctx.rememberHomePosition();assert.equal(saved.key,'anchor');assert.equal(saved.offset,-10);assert.equal(saved.y,240);
 assert.deepEqual(Array.from(saved.heights,([key,height])=>[key,height]),[['above',100],['anchor',100],['later',80]]);
 assert.deepEqual([...counts],[['above',1],['zero',1],['anchor',1],['later',1]]);
});
