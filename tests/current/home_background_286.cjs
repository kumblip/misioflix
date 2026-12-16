'use strict';
const {test}=require('node:test'),assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const source=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const section=(a,b)=>{const i=source.indexOf(a),j=source.indexOf(b,i+a.length);assert.ok(i>=0&&j>i);return source.slice(i,j);};
const policy=section('  function homeBackgroundBusy(){','  function clearWatchForChange(');
const sync=section('  function scheduleStartupSync(serial){','  async function refreshStartupPersonalCards(');
function setup(){
 let now=0,timers=[],requests=[],watchReads=0;
 const job={serial:1,identity:'profile',rows:null,malVersions:{},controller:{signal:{}}};
 const c={Date:{now:()=>now},startupCatalogJob:job,startupSupported:()=>true,isCurrent:s=>s===1,startupAlive:j=>j===job,registryIdentity:()=> 'profile',navigator:{connection:{}},document:{hidden:false},homeRoot:{isConnected:true},adaptiveDelay:()=>0,catalogInteractionUntil:0,nativePlayUntil:0,activeSearch:null,homePreferencesBusy:false,recommendationCardInFlight:new Map(),recommendationCardQueue:[],watchIndexPending:null,recommendationWatchPending:null,recommendationInitialized:true,recommendationCatalogReady:true,rows:new Map(),recommendationRows:new Map(),watchIndexFresh:()=>false,watchIndexMetrics:{warmed:0},adaptiveMetrics:{startupSyncDeferred:0,startupSyncSkipped:0,warmupDeferred:0},startupSyncMutation:0,STARTUP_RECHECK_MS:60000,setTimeout:(fn,delay)=>{timers.push({fn,delay});return timers.length;},request:(p,method,input)=>new Promise((resolve,reject)=>requests.push({p,method,input,resolve,reject})),readWatchIndex:()=>{watchReads++;c.watchIndexPending=Promise.resolve();return c.watchIndexPending;}};
 vm.createContext(c);vm.runInContext(policy+sync,c);
 return {c,job,timers,requests,watchReads:()=>watchReads,time:x=>{now=x;},run:()=>timers.shift().fn()};
}
test('optional sync never overrides a busy rail after six seconds or at its deadline',async()=>{
 const x=setup();x.c.recommendationRows.set('r',{busy:true});x.c.scheduleStartupSync(1);x.time(7000);await x.run();assert.equal(x.requests.length,0);assert.equal(x.timers.length,1);
 x.time(31000);await x.run();assert.equal(x.requests.length,0);assert.equal(x.timers.length,0);assert.equal(x.job.scheduled,false);assert.equal(x.c.adaptiveMetrics.startupSyncSkipped,1);
});
test('watch warmup and catalog refresh serialize; explicit foreground work is not gated',async()=>{
 const x=setup();x.c.scheduleStartupSync(1);const pending=x.run();assert.equal(x.requests.length,1);assert.equal(x.job.running,true);
 x.c.scheduleWatchWarmup(1);x.c.scheduleWatchWarmup(1);assert.equal(x.timers.length,1);await x.run();assert.equal(x.watchReads(),0);
 x.requests[0].reject(Error('test'));await pending;assert.equal(x.job.running,false);await x.run();assert.equal(x.watchReads(),1);
 const y=setup();y.c.scheduleWatchWarmup(1);await y.run();y.c.scheduleStartupSync(1);await y.run();assert.equal(y.requests.length,0);y.c.watchIndexPending=null;const later=y.run();assert.equal(y.requests.length,1);y.requests[0].reject(Error('test'));await later;
});
test('abandoned navigation and save-data stop scheduled work',async()=>{
 const x=setup();x.c.scheduleStartupSync(1);x.c.navigator.connection.saveData=true;await x.run();assert.equal(x.requests.length,0);assert.equal(x.job.scheduled,false);
 assert.ok(source.includes('homeAccessPending?.controller?.abort()'));
 assert.ok(source.includes('verifyStartupAccess(previous,identity,entry.controller.signal)'));
});

test('MAL-only refresh sends no unused catalog hashes; full recheck sends all hashes',async()=>{
 const x=setup();x.time(1000);x.job.rows=new Map([['a',{hash:'a-hash'}],['b',{hash:'b-hash'}]]);
 x.job.fullAt=900;x.job.checkedMutation=0;x.job.recheck=false;
 x.c.scheduleStartupSync(1);const p=x.run();assert.equal(x.requests[0].p,'/catalog/startup/refresh');assert.equal(x.requests[0].input.recheckCatalog,false);
 assert.equal(Object.keys(x.requests[0].input.known).length,0);
 x.requests[0].reject(Error('test'));await p;
 const y=setup();y.time(1000);y.job.rows=x.job.rows;y.job.recheck=true;
 y.c.scheduleStartupSync(1);const q=y.run();assert.equal(y.requests[0].input.recheckCatalog,true);assert.equal(y.requests[0].input.known.a,'a-hash');assert.equal(y.requests[0].input.known.b,'b-hash');
 y.requests[0].reject(Error('test'));await q;
});
