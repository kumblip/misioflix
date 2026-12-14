'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const source=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const code=source.slice(source.indexOf('  function unitedFirstPageState(){'),source.indexOf('  // Shared authentication and /Views scope for visible first-page carousels.'));
const id=n=>n.toString(16).padStart(32,'0');
let ready=false,identity='A',active=0,maxActive=0,mode='ok',calls=[],fallback=0,release=[];
const state={store:{ready:()=>ready},views:{read:()=>({items:[{id:id(999)}],hasMore:false,nextStartIndex:1})}};
const row=n=>({lib:{id:id(n),category:'movies'},section:{isConnected:true},scroll:{scrollLeft:9}});
const path=r=>(r.lib.id==='collections'?'/home/collections?':'/home/shelf?libraryId='+r.lib.id+'&')+'mode=latest&startIndex=0&limit=10';
const ctx={unitedRuntime:()=>state,validId:x=>/^[a-f0-9]{32}$/.test(x||''),compactId:x=>String(x||'').replace(/-/g,'').toLowerCase(),registryIdentity:()=>identity,isCurrent:()=>identity==='A',startupSyncMutation:0,SHELF_LIMIT:10,request:async()=>{fallback++;return 'canonical';},requestUnshared:async p=>{
 calls.push(p);active++;maxActive=Math.max(maxActive,active);
 try{
  if(mode==='wait')await new Promise(r=>release.push(r));
  if(mode==='conflict')throw Error('HTTP 409');
  if(mode==='denied')throw Error('HTTP 403');
  const collection=p.startsWith('/home/collections?');
  return {libraryId:collection?'collections':p.match(/libraryId=([^&]+)/)[1],mode:'latest',startIndex:0,nextStartIndex:1,hasMore:false,items:[{id:id(101),type:collection?'BoxSet':'Movie'}]};
 }finally{active--;}
},acceptShelfResponse:(r,data)=>{r.reconciled=data;r.unitedPagePending=false;}};
vm.createContext(ctx);vm.runInContext(code+'\nthis.api={readUnitedFirstPage,reconcileUnitedFirstPage,unitedLatestEligible};',ctx);
const tick=()=>new Promise(r=>setImmediate(r));
(async()=>{
 const a=ctx.api,r=row(1);
 assert.equal(a.unitedLatestEligible(r),true);assert.equal(a.unitedLatestEligible({...r,filtered:{}}),false);assert.equal(a.unitedLatestEligible({...r,lib:{id:'collections',category:'collections'}}),true);
 mode='wait';const pending=Array.from({length:7},(_,i)=>{const r=row(i+1);return a.readUnitedFirstPage(r,path(r),1);});
 await tick();assert.equal(active,3);release.shift()();await tick();assert.equal(active,3);assert.equal(calls.length,4);
 while(release.length){release.splice(0).forEach(f=>f());await tick();}
 assert.equal(maxActive,3);assert.ok((await Promise.all(pending)).every(x=>x.unitedPage===true));assert.equal(fallback,0);
 mode='ok';const collection={...row(1),lib:{id:'collections',category:'collections'}};
 assert.equal((await a.readUnitedFirstPage(collection,path(collection),1)).items[0].type,'BoxSet');
 mode='conflict';assert.equal(await a.readUnitedFirstPage(r,path(r),1),'canonical');assert.equal(fallback,1);
 mode='denied';await assert.rejects(a.readUnitedFirstPage(r,path(r),1),/403/);assert.equal(fallback,1);
 mode='wait';const stale=a.readUnitedFirstPage(r,path(r),1);await tick();identity='B';release.shift()();assert.equal(await stale,undefined);identity='A';
 const during=a.readUnitedFirstPage(r,path(r),1);await tick();ready=true;release.shift()();assert.equal(await during,'canonical');
 const count=calls.length;assert.equal(await a.readUnitedFirstPage(r,path(r),1),'canonical');assert.equal(calls.length,count);
 r.loaded=true;r.mode='latest';r.unitedPagePending=true;a.reconcileUnitedFirstPage(r,state);assert.equal(r.reconciled.items[0].id,id(999));assert.equal(r.unitedPagePending,false);assert.equal(r.syncScroll,9);
 console.log('PASS United Clean first page: 3 parallel reads, independent completion, conflict fallback, denial, session switch, warm path and reconciliation');
})().catch(e=>{console.error(e);process.exitCode=1;});
