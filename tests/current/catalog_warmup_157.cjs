'use strict';
const {test}=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs'),vm=require('node:vm');
const src=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
function extract(a,b){const i=src.indexOf(a),j=src.indexOf(b,i+a.length);assert.ok(i>=0&&j>i);return src.slice(i,j);}
const id=n=>n.toString(16).padStart(32,'0');
const A=id(1),B=id(2),C=id(3),D=id(4);
function setup(){
  const timers=[],calls=[],jobs=[],token={value:'token-a'},scope={value:'user-a'},now={serial:1,ms:1000};
  const context={Date:{now:()=>now.ms},navigator:{connection:{}},window:{setTimeout:(fn,ms)=>timers.push({fn,ms})},document:{hidden:false},
    currentToken:()=>token.value,catalogFullKey:key=>scope.value+':'+key,catalogScope:()=>scope.value,isCurrent:s=>s===now.serial,
    catalogCache:new Map(),catalogRequests:new Map(),catalogFetchedAt:new Map(),SEARCH_CATALOG_FRESH_MS:86400000,languageIndexRevision:'1',
    readCatalogSnapshot:key=>{calls.push('disk:'+key);return new Promise((resolve,reject)=>jobs.push({resolve,reject}));},
    validId:x=>/^[a-f0-9]{32}$/i.test(x),compactId:x=>x,
    librariesCache:[{id:A,category:'anime'},{id:B,category:'movies'},{id:A,category:'anime'},{id:C,category:'collections'},{id:D,category:'series'}],
    nativePlayUntil:0,activeSearch:null,recommendationCardInFlight:new Map(),recommendationWatchPending:null,
    rows:new Map(),recommendationRows:new Map(),recommendationInitialized:false,recommendationCatalogReady:false,homePreferencesBusy:false,
    getCatalogForSearch:key=>{calls.push(key);if(key==='proposals')return Promise.resolve({items:[]});return new Promise((resolve,reject)=>jobs.push({resolve,reject}));}};
  vm.createContext(context);vm.runInContext(extract('  const adaptiveMetrics=','  let homeRoot = null;')+extract('  function getRecommendationCatalog(){','  // Library/type choices'),context);
  return {context,timers,calls,jobs,token,scope,now,run:()=>{assert.ok(timers.length);return timers.shift().fn();}};
}
test('light request first, then at most one fresh local snapshot; visible work wins',async()=>{
  const h=setup(),c=h.context;
  await c.getRecommendationCatalog();assert.deepEqual(h.calls,['proposals']);
  c.scheduleCatalogWarmup(1);c.scheduleCatalogWarmup(1);assert.equal(h.timers.length,1);
  c.recommendationCardInFlight.set(A,{});await h.run();assert.deepEqual(h.calls,['proposals']);
  c.recommendationCardInFlight.clear();c.rows.set(A,{busy:true});await h.run();assert.equal(h.calls.length,1);c.rows.clear();
  c.recommendationInitialized=true;await h.run();assert.equal(h.calls.length,1);c.recommendationCatalogReady=true;
  c.recommendationRows.set(B,{busy:true});await h.run();assert.equal(h.calls.length,1);c.recommendationRows.clear();
  c.activeSearch={};await h.run();assert.equal(h.calls.length,1);
  c.activeSearch=null;c.document.hidden=true;await h.run();assert.equal(h.calls.length,1);
  c.document.hidden=false;const first=h.run();assert.deepEqual(h.calls,['proposals','disk:user-a:'+A]);assert.equal(h.timers.length,0);
  h.jobs[0].resolve({savedAt:900,data:{items:[{id:A}],genres:{},languageRevision:'1'}});await first;
  assert.equal(h.timers.length,0);assert.equal((await c.catalogCache.get('user-a:'+A)).items[0].id,A);
  assert.equal(c.catalogFetchedAt.get('user-a:'+A),900);
});
test('navigation, token or revision changes stop speculative requests',async()=>{
  for(const change of [h=>h.now.serial++,h=>h.token.value='other',h=>h.scope.value='new-revision']){
    const h=setup();h.context.scheduleCatalogWarmup(1);const first=h.run();assert.deepEqual(h.calls,['disk:user-a:'+A]);
    change(h);h.jobs[0].resolve({savedAt:900,data:{items:[],genres:{},languageRevision:'1'}});await first;assert.equal(h.timers.length,0);assert.equal(h.context.catalogCache.size,0);
  }
});
test('real cache isolates light/full and coalesces concurrent foreground and background reads',async()=>{
  const calls=[],pending=[];let token='a';
  const ctx={window:{ApiClient:{getCurrentUserId:()=>A,serverId:()=>B},setTimeout},document:{},
    currentToken:()=>token,validId:x=>/^[a-f0-9]{32}$/i.test(x),compactId:x=>x,
    request:path=>{calls.push(path);return new Promise((resolve,reject)=>pending.push({resolve,reject}));}};
  vm.createContext(ctx);vm.runInContext(extract('  const catalogCache = new Map();','  const rows = new Map();')+extract('  function normalizeCatalogResponse(data){','  // Library/type choices'),ctx);
  const light=ctx.getRecommendationCatalog(),full=ctx.getCatalogForSearch(C),same=ctx.getCatalogForSearch(C);
  await new Promise(r=>setImmediate(r));assert.equal(calls.length,2);
  assert.equal(calls[0],'/catalog?light=true');assert.equal(calls[1],'/catalog?libraryId='+C);
  pending[0].resolve({items:[{id:D,genres:['Fantasy']}],genres:{}});pending[1].resolve({items:[{id:D,title:'Full'}],genres:{}});
  assert.equal((await light).items[0].title,undefined);assert.equal((await full).items[0].title,'Full');assert.equal((await same).items[0].title,'Full');
  await ctx.getRecommendationCatalog();await ctx.getCatalogForSearch(C);assert.equal(calls.length,2);
  const stale=ctx.getCatalogForSearch(D,true);token='b';pending[2].resolve({items:[],genres:{}});await assert.rejects(stale,/Zmieniono użytkownika/);
});

test('adaptive hold defers speculative catalogs only; Save-Data stops queued work',async()=>{
  const h=setup(),c=h.context;
  c.scheduleCatalogWarmup(1);c.adaptiveNoteRead(800);await h.run();assert.equal(h.calls.length,0);assert.equal(c.adaptiveDelay(),1600);
  h.now.ms+=1700;const first=h.run();assert.deepEqual(h.calls,['disk:user-a:'+A]);h.jobs[0].resolve(null);await first;
  c.navigator.connection.saveData=true;assert.equal(h.timers.length,0);assert.equal(c.catalogCache.size,0);
  const h2=setup();h2.context.navigator.connection.saveData=true;h2.context.scheduleCatalogWarmup(1);assert.equal(h2.timers.length,0);
});


test('missing, old, revision-mismatched or unknown snapshots never initiate HTTP or populate memory',async()=>{
 for(const row of [null,{savedAt:-90000000,data:{items:[],genres:{},languageRevision:'1'}},{savedAt:900,data:{items:[],genres:{},languageRevision:'2'}}]){
  const h=setup();h.context.scheduleCatalogWarmup(1);const job=h.run();h.jobs[0].resolve(row);await job;
  assert.equal(h.context.catalogCache.size,0);assert.equal(h.timers.length,0);assert.deepEqual(h.calls,['disk:user-a:'+A]);
 }
 const h=setup();h.context.languageIndexRevision=null;h.context.scheduleCatalogWarmup(1);const job=h.run();h.jobs[0].resolve({savedAt:900,data:{items:[],genres:{},languageRevision:null}});await job;assert.equal(h.context.catalogCache.size,0);
});
test('warmup cannot replace an explicit foreground cache or an in-flight force refresh',async()=>{
 for(const mode of ['cached','refresh']){
  const h=setup(),c=h.context,key='user-a:'+A;c.scheduleCatalogWarmup(1);const job=h.run();
  const fresh=Promise.resolve({items:[{id:B}]});if(mode==='cached')c.catalogCache.set(key,fresh);else c.catalogRequests.set(key+'|token-a',fresh);
  h.jobs[0].resolve({savedAt:900,data:{items:[{id:A}],genres:{},languageRevision:'1'}});await job;
  if(mode==='cached')assert.equal(c.catalogCache.get(key),fresh);else assert.equal(c.catalogCache.has(key),false);
 }
});


test('persistent foreground pressure stops warmup retries after five seconds',async()=>{
 const h=setup();h.context.scheduleCatalogWarmup(1);h.context.document.hidden=true;await h.run();assert.equal(h.timers.length,1);
 h.now.ms+=5001;await h.run();assert.equal(h.timers.length,0);assert.equal(h.calls.length,0);
});
