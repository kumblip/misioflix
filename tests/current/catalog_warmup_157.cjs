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
    currentToken:()=>token.value,catalogFullKey:()=>'',catalogScope:()=>scope.value,isCurrent:s=>s===now.serial,
    validId:x=>/^[a-f0-9]{32}$/i.test(x),compactId:x=>x,
    librariesCache:[{id:A,category:'anime'},{id:B,category:'movies'},{id:A,category:'anime'},{id:C,category:'collections'},{id:D,category:'series'}],
    nativePlayUntil:0,activeSearch:null,recommendationCardInFlight:new Map(),recommendationWatchPending:null,
    rows:new Map(),recommendationRows:new Map(),recommendationInitialized:false,recommendationCatalogReady:false,homePreferencesBusy:false,
    getCatalogForSearch:key=>{calls.push(key);if(key==='proposals')return Promise.resolve({items:[]});return new Promise((resolve,reject)=>jobs.push({resolve,reject}));}};
  vm.createContext(context);vm.runInContext(extract('  const adaptiveMetrics=','  let homeRoot = null;')+extract('  function getRecommendationCatalog(){','  // Library/type choices'),context);
  return {context,timers,calls,jobs,token,scope,now,run:()=>{assert.ok(timers.length);return timers.shift().fn();}};
}
test('light request first, then one authorized search scope at a time; visible work wins',async()=>{
  const h=setup(),c=h.context;
  await c.getRecommendationCatalog();assert.deepEqual(h.calls,['proposals']);
  c.scheduleCatalogWarmup(1);c.scheduleCatalogWarmup(1);assert.equal(h.timers.length,1);
  c.recommendationCardInFlight.set(A,{});await h.run();assert.deepEqual(h.calls,['proposals']);
  c.recommendationCardInFlight.clear();c.rows.set(A,{busy:true});await h.run();assert.equal(h.calls.length,1);c.rows.clear();
  c.recommendationInitialized=true;await h.run();assert.equal(h.calls.length,1);c.recommendationCatalogReady=true;
  c.recommendationRows.set(B,{busy:true});await h.run();assert.equal(h.calls.length,1);c.recommendationRows.clear();
  c.activeSearch={};await h.run();assert.equal(h.calls.length,1);
  c.activeSearch=null;c.document.hidden=true;await h.run();assert.equal(h.calls.length,1);
  c.document.hidden=false;const first=h.run();assert.deepEqual(h.calls,['proposals',A]);assert.equal(h.timers.length,0);
  h.jobs[0].resolve();await first;const second=h.run();assert.deepEqual(h.calls,['proposals',A,B]);
  h.jobs[1].reject(Error('network'));await second;const third=h.run();assert.deepEqual(h.calls,['proposals',A,B,D]);
  h.jobs[2].resolve();await third;assert.equal(h.timers.length,0);
});
test('navigation, token or revision changes stop speculative requests',async()=>{
  for(const change of [h=>h.now.serial++,h=>h.token.value='other',h=>h.scope.value='new-revision']){
    const h=setup();h.context.scheduleCatalogWarmup(1);const first=h.run();assert.deepEqual(h.calls,[A]);
    change(h);h.jobs[0].resolve();await first;assert.equal(h.timers.length,0);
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
  h.now.ms+=1700;const first=h.run();assert.deepEqual(h.calls,[A]);h.jobs[0].resolve();await first;
  c.navigator.connection.saveData=true;await h.run();assert.deepEqual(h.calls,[A]);assert.equal(h.timers.length,0);
  const h2=setup();h2.context.navigator.connection.saveData=true;h2.context.scheduleCatalogWarmup(1);assert.equal(h2.timers.length,0);
});
