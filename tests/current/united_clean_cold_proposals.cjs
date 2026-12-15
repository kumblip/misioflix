'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const s=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const slice=(a,b)=>{const x=s.indexOf(a),y=s.indexOf(b,x+1);assert(x>=0&&y>x);return s.slice(x,y);};
const id=n=>n.toString(16).padStart(32,'0'),key=n=>'genre:'+JSON.stringify([['g'+n],false,true,[],[]]);
let active=0,peak=0,reads=[],resolve=[],ready=false,offered=0,offerOrder=[];
const state={serial:1,store:{ready:()=>ready}};
class El{constructor(){this.isConnected=true;this.children=[];this.hidden=false;this.classList={add(){}};}replaceChildren(...v){this.children=v;}remove(){this.isConnected=false;}}
const prefs={genreOrder:Array.from({length:7},(_,i)=>key(i)),genres:['G0'],customCarousels:[{key:'custom:'+id(1),name:'Custom',sort:'latest'},{key:'custom:'+id(2),name:'Timed',sort:'latest',ranges:{days:[1,2]}}]};
const area=new El();
const ctx={AbortController,shareDiscardedPosters:(root,preferFirst)=>{assert.equal(root.isConnected,false);assert.equal(preferFirst,true);offered++;offerOrder.push(root);},homePreferences:prefs,normalized:x=>x.toLowerCase(),orderedBy:(p,k,order)=>[...p].sort((a,b)=>(order.indexOf(k(a))<0?999:order.indexOf(k(a)))-(order.indexOf(k(b))<0?999:order.indexOf(k(b)))),
 recommendationIncludeAnime:true,recommendationAudioMode:'default',recommendationSubtitlesMode:'default',recommendationWatchMode:'all',startupSyncMutation:0,registryIdentity:()=> 'A',homeViewSaved:()=>null,unitedRuntime:()=>state,validId:x=>/^[a-f0-9]{32}$/.test(x||''),compactId:x=>x,SHELF_LIMIT:10,own:()=>new El(),standardShelfControls:(section,top,heading)=>({section,scroll:new El()}),setShelfSortBusy(){},connectShelfNavigation(){},makeCard:item=>Object.assign(new El(),{item}),
 requestUnshared:async(path,method,payload,timeout,signal)=>{active++;peak=Math.max(peak,active);reads.push(path);try{return await new Promise(r=>resolve.push(()=>r({libraryId:new URLSearchParams(path.split('?')[1]).get('carouselKey'),mode:new URLSearchParams(path.split('?')[1]).get('mode'),startIndex:0,nextStartIndex:1,hasMore:false,items:[{id:id(reads.length),type:'Movie'}]})));}finally{active--;}}
};
vm.createContext(ctx);
vm.runInContext(slice('  function unitedFirstPageState(){','  function unitedLatestEligible(')+slice('  let earlyProposalJob=null,earlyProposalOrders=new Map();','  async function initializeRecommendations(')+'\nthis.api={startEarlyProposalPages,stopEarlyProposalReads,clearEarlyProposalPages,earlyProposalSpecs,validEarlyProposalPage,orders:()=>earlyProposalOrders};',ctx);
const api=ctx.api,tick=()=>new Promise(r=>setImmediate(r));
(async()=>{
 assert.equal(api.earlyProposalSpecs(prefs).length,8);
 api.startEarlyProposalPages(area,()=>true);await tick();assert.equal(active,3);
 resolve.shift()();await tick();assert.equal(reads.length,4);assert.equal(area.children[0].isConnected,true);
 while(resolve.length){resolve.splice(0).forEach(f=>f());await tick();}
 assert.equal(peak,3);assert.equal(reads.length,8);
 ready=true;api.clearEarlyProposalPages(true);assert.equal(api.orders().size,7);assert.equal(offered,8);assert.deepEqual(offerOrder,[...area.children].reverse());
 assert.ok(area.children.every(x=>!x.isConnected));
 ready=false;api.startEarlyProposalPages(area,()=>true);await tick();assert.equal(active,3);
 const before=reads.length;ctx.recommendationAudioMode='pl';api.clearEarlyProposalPages();
 while(resolve.length){resolve.splice(0).forEach(f=>f());await tick();}
 assert.equal(reads.length,before);assert.equal(api.orders().size,0);assert.equal(offered,8);
 assert.ok(area.children.every(x=>!x.isConnected));
 assert.equal(api.validEarlyProposalPage({libraryId:key(0),mode:'random',startIndex:0,nextStartIndex:2,hasMore:false,items:[{id:id(1),type:'Movie'},{id:id(1),type:'Movie'}]},{key:key(0),mode:'random'}),false);
 // A received full packet suppresses new optional reads, but never changes
 // the verified store's ready state. A newer serial permits a fresh attempt.
 ctx.recommendationAudioMode='default';state.coldReplySerial=state.serial;
 const receivedCount=reads.length;
 api.startEarlyProposalPages(area,()=>true);await tick();
 assert.equal(reads.length,receivedCount);assert.equal(state.store.ready(),false);
 state.serial++;api.startEarlyProposalPages(area,()=>true);await tick();assert.equal(active,3);
 const started=reads.length;state.coldReplySerial=state.serial;
 resolve.shift()();await tick();assert.equal(reads.length,started,'queued reads must not start after full receipt');
 // The first completed tile is retained, but pending transport is stopped
 // as soon as the authorized generation commits.
 ready=true;api.stopEarlyProposalReads();
 while(resolve.length){resolve.splice(0).forEach(f=>f());await tick();}
 assert.equal(reads.length,started);api.clearEarlyProposalPages(true);
 assert.equal(api.orders().size,1);assert.equal(active,0);
 // Dispatch alone prevents new speculation, without making the store ready.
 ready=false;state.serial++;state.coldTransportSerial=state.serial;
 const dispatched=reads.length;api.startEarlyProposalPages(area,()=>true);await tick();
 assert.equal(reads.length,dispatched);assert.equal(state.store.ready(),false);
 state.serial++;api.startEarlyProposalPages(area,()=>true);await tick();assert.equal(active,3);
 const running=reads.length;state.coldTransportSerial=state.serial;
 resolve.shift()();await tick();assert.equal(reads.length,running);
 api.clearEarlyProposalPages();while(resolve.length){resolve.splice(0).forEach(f=>f());await tick();}assert.equal(active,0);
 // A slow library directory must not serialize the authorized first pages
 // or the canonical request. The final paint must still await both reads.
 const deferred=()=>{let resolve;const promise=new Promise(r=>resolve=r);return {promise,resolve};};
 for(const cancel of [false,true]){
  const libraries=deferred(),catalog=deferred(),events=[],root=new El(),data={items:[]};
  const startup={homeRoot:{querySelector:()=>root},recommendationInitialized:false,recommendationCatalogGeneration:0,
   isCurrent:()=>true,window:{},syncPinButtons(){},own:()=>new El(),homePreferencesReady:true,
   homePreferencesPromise:Promise.resolve(),librariesReadyPromise:libraries.promise,
   startEarlyProposalPages:()=>events.push('preview'),getRecommendationCatalog:()=>{events.push('catalog');return catalog.promise;},
   recommendationWatchMode:'all',clearEarlyProposalPages:()=>events.push('handoff'),
   applyRecommendationCatalog:value=>{assert.equal(value,data);events.push('paint');}};
  vm.createContext(startup);
  vm.runInContext(slice('  async function initializeRecommendations(','  function applyRecommendationCatalog('),startup);
  const job=startup.initializeRecommendations(1);await tick();
  assert.deepEqual(events,['catalog','preview'],'canonical exchange starts before early scaffolding; both precede directory completion');
  catalog.resolve(data);await tick();
  assert.deepEqual(events,['catalog','preview'],'canonical paint must await the directory');
  if(cancel)startup.recommendationCatalogGeneration++;
  libraries.resolve();await job;
  assert.deepEqual(events,cancel?['catalog','preview']:['catalog','preview','handoff','paint']);
 }
 console.log('PASS United Clean cold proposals: independent completion, three reads, no total cap, filter cancellation and random prefix reconciliation');
})().catch(e=>{console.error(e);process.exitCode=1;});
