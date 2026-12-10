'use strict';
const {test}=require('node:test'),assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const home=fs.readFileSync(require('node:path').join(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
function fixture(){
 let now=1000000,identity='A',scope='S',accepted=0,allow=true,requests=0;const user='f'.repeat(32);
 const ctx={Date:{now:()=>now},registryIdentity:()=>identity,catalogFullKey:()=>scope,validId:x=>/^[a-f0-9]{32}$/.test(x||''),compactId:x=>String(x||'').replaceAll('-','').toLowerCase(),isCurrent:()=>true,SHELF_LIMIT:10,RECOMMENDATION_CARD_TTL_MS:45000,recommendationCardCache:new Map(),recommendationCardInFlight:new Map(),recommendationCardQueue:[],clearRecommendationCardCache(){ctx.recommendationCardCache.clear();},dropSharedCard(){},acceptShelfResponse(){accepted++;},randomizeRecommendations:xs=>xs.slice(),epoch:1,startupSyncMutation:0,languageIndexRevision:'1',currentUserId:()=>user,ownRegistryCurrent:()=>({rows:[]}),accessMatchesRegistry:()=>true,request:async(path,method,payload)=>{requests++;return {profile:user,libraries:[],allowed:Object.fromEntries(Object.keys(payload.groups).map(k=>[k,allow])),languageRevision:'1'};},syncShelfSort(){},setTimeout(){}};
 vm.createContext(ctx);vm.runInContext(home.slice(home.indexOf('  let retainedOrder='),home.indexOf('  function retainUnitedHomeOrder(')),ctx);
 const id='a'.repeat(32),lib='b'.repeat(32),other='c'.repeat(32);
 return {ctx,id,lib,other,setNow:x=>now=x,setIdentity:x=>identity=x,setScope:x=>scope=x,accepted:()=>accepted,setAllow:x=>allow=x,requests:()=>requests};
}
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
test('United retained shelf contains only IDs, restores canonical card references without old access API',async()=>{
 const {ctx,id,lib,setIdentity,requests}=fixture();const card={id,type:'Movie',title:'Karta',description:'Dane wspólne'},record={id,type:'Movie',library_ids:[lib],card};let revision='R1';
 ctx.unitedRuntime=()=>({dirty:false,store:{ready:()=>true,viewRevision:()=>revision,get:key=>key===id?record:null},views:{compatible:key=>key===lib,card:(key,scope)=>key===id&&scope===lib?card:null}});
 const makeRow=()=>({lib:{id:lib,category:'movies'},mode:'latest',loaded:false,filtered:null,section:{isConnected:true,style:{}},rail:{hydrate(items){this.items=items;}}});
 const row=makeRow();ctx.rememberInitialShelf(row,{items:[card],nextStartIndex:1,hasMore:false},'latest',0);
 assert.equal(row.retainedShelf.unitedRevision,'R1');assert.equal(JSON.stringify(row.retainedShelf.data.items),JSON.stringify([{id,type:'Movie'}]));
 const restored=makeRow();assert.equal(await ctx.restoreRetainedShelf(restored),true);assert.strictEqual(restored.rail.items[0],card);assert.equal(requests(),0);
 setIdentity('B');assert.equal(await ctx.restoreRetainedShelf(makeRow()),false);assert.equal(requests(),0);setIdentity('A');
 revision='R2';const previous=row.retainedShelf;ctx.rememberInitialShelf(row,{items:[card],nextStartIndex:2,hasMore:false},'latest',1);assert.strictEqual(row.retainedShelf,previous);
});
