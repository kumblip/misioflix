'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const s=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const a=s.indexOf('  async function initializeRecommendations('),b=s.indexOf('  function applyRecommendationCatalog(',a);
assert(a>=0&&b>a);assert(!/earlyProposal|EarlyProposal|coldReplySerial|coldTransportSerial/.test(s));
const deferred=()=>{let resolve,reject;const promise=new Promise((r,j)=>{resolve=r;reject=j;});return {promise,resolve,reject};};
const tick=()=>new Promise(r=>setImmediate(r));
(async()=>{
 for(const mode of ['catalog-first','directory-first','cancel','error']){
  const libraries=deferred(),catalog=deferred(),events=[],data={items:[]};
  const root={isConnected:true,replaceChildren(...nodes){this.children=nodes;}};
  const ctx={homeRoot:{querySelector:()=>root},recommendationInitialized:false,recommendationCatalogGeneration:0,
   isCurrent:()=>true,window:{},syncPinButtons(){},own:(tag,cls,label)=>({label}),homePreferencesReady:true,
   homePreferencesPromise:Promise.resolve(),librariesReadyPromise:libraries.promise,
   requestUnshared:()=>{throw Error('unexpected speculative read');},
   getRecommendationCatalog:()=>{events.push('catalog');return catalog.promise;},
   recommendationWatchMode:'all',applyRecommendationCatalog:value=>{assert.equal(value,data);events.push('paint');}};
  vm.createContext(ctx);vm.runInContext(s.slice(a,b),ctx);
  const job=ctx.initializeRecommendations(1);await tick();assert.deepEqual(events,['catalog']);
  if(mode==='directory-first'){libraries.resolve();await tick();assert.deepEqual(events,['catalog']);catalog.resolve(data);}
  else if(mode==='error'){catalog.reject(Error('503'));libraries.resolve();}
  else{catalog.resolve(data);await tick();assert.deepEqual(events,['catalog']);if(mode==='cancel')ctx.recommendationCatalogGeneration++;libraries.resolve();}
  await job;assert.deepEqual(events,['cancel','error'].includes(mode)?['catalog']:['catalog','paint']);
  if(mode==='error'){assert.equal(ctx.recommendationInitialized,false);assert.match(root.children[0].label,/Nie udało/);}
 }
 console.log('PASS United Clean proposals: one canonical exchange, concurrent directory, cancellation and error, no speculative requests');
})().catch(e=>{console.error(e);process.exitCode=1;});
