const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict');
const listeners={},window={addEventListener:(name,cb)=>listeners[name]=cb};
const ctx={window,URL,location:{href:'https://test.invalid/web/index.html',origin:'https://test.invalid'},performance:{now:()=>123}};
vm.runInNewContext(fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/startup.js','utf8'),ctx);
listeners.error({target:{tagName:'SCRIPT',src:'https://test.invalid/MisioFlix/assets/home.js?v=0.4.254.0&token=secret'}});
listeners.error({target:window,filename:'https://test.invalid/MisioFlix/assets/marks.js',message:'secret'});
listeners.error({target:{tagName:'SCRIPT',src:'https://foreign.invalid/MisioFlix/assets/home.js'}});
listeners.load({target:{tagName:'LINK',href:'https://test.invalid/MisioFlix/assets/theme.css?v=0.4.254.0'}});
listeners.unhandledrejection({reason:{stack:'Error secret\n at a (https://test.invalid/MisioFlix/assets/home.js?v=0.4.254.0:1:5)'}});
let data=window.MisioFlixStartup.snapshot();assert.equal(data.events.length,5);assert.equal(data.events[1].phase,'asset-error');assert.equal(data.events[2].phase,'script-error');assert.equal(data.events[4].phase,'rejection');assert.ok(!JSON.stringify(data).includes('secret'));assert.ok(!JSON.stringify(data).includes('https:'));
for(let i=0;i<100;i++)window.MisioFlixStartup.record('home.js','retry');assert.equal(window.MisioFlixStartup.snapshot().events.length,64);assert.ok(window.MisioFlixStartup.snapshot().dropped>0);
console.log('PASS 254: early load/error/rejection recorder, privacy filtering and capacity');
let now=10;ctx.performance.now=()=>now;
ctx.performance.getEntriesByType=type=>type==='resource'?[{name:'https://test.invalid/MisioFlix/api/catalog/united/sync?token=secret',startTime:1,duration:12,requestStart:2,responseStart:9,responseEnd:13,serverTiming:[{name:'mf-action',duration:5,description:'secret'},{name:'mf-auth',duration:2},{name:'private-name',duration:1}]}]:[];
const recorder=window.MisioFlixStartup;recorder.mark('api-session-ready');const endSpan=recorder.span('idb.open');now=25;endSpan();endSpan();recorder.mark('api-session-ready');recorder.mark('secret');recorder.work('longtask',{startTime:1,duration:52,name:'secret'});recorder.work('longtask',{startTime:1,duration:52});
const img={complete:true,naturalWidth:10};recorder.cards({querySelector:()=>({isConnected:true,querySelector:()=>img})});
const pending=recorder.span('united.transport');now=30;
const timing=recorder.snapshot().timing;assert.equal(timing.unclosedSpans.length,1);assert.equal(timing.unclosedSpans[0].observedDurationMs,5);assert.equal(timing.posterObservation,'card-commit');pending();assert.equal(recorder.snapshot().timing.unclosedSpans.length,0);assert.equal(timing.marks['api-session-ready'],10);assert.equal(timing.marks['proposal-first-poster-ready'],25);assert.equal(timing.spans.length,1);assert.equal(timing.spans[0].durationMs,15);assert.equal(timing.work.length,1);assert.equal(timing.resources[0].serverActionMs,5);assert.equal(timing.resources[0].serverTiming['mf-auth'],2);assert.equal(timing.resources[0].kind,'mf:catalog/united/sync');assert.ok(!JSON.stringify(timing).includes('secret'));assert.ok(!JSON.stringify(timing).includes('https:'));assert.ok(!JSON.stringify(timing).includes('private-name'));
console.log('PASS startup timeline: absolute spans, first image readiness, bounded privacy-safe resource timing and early work');

const home=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const begin=home.indexOf('  let queued=false;\n  function schedule(){'),end=home.indexOf('  // Jellyfin 12.4',begin);
assert.ok(begin>=0&&end>begin);
const storageStart=home.indexOf('  let unitedDisk=null;'),storageEnd=home.indexOf('  function blockUnitedPresentation(',storageStart);
assert.ok(storageStart>=0&&storageEnd>storageStart);
const scheduler=home.slice(storageStart,storageEnd)+home.slice(begin,end);
function checkSchedule(overrides={},windowOverrides={},documentOverrides={},expected=0){
 const timers=[];let mounts=0,opens=0;
 const host={};
 const c={homeRoot:null,ownPage:null,unitedState:null,startFailures:0,startRetryAt:0,
  homeRoute:()=>true,registryIdentity:()=> 'verified-session',safeReconcile:()=>mounts++,
  window:{MisioFlixMarks:{},MisioFlixCatalogRules:{},MisioFlixUnited:{indexedDBStorage:()=>({prepare:()=>{opens++;return Promise.resolve();}})},MisioFlixUnitedViews:{},
   setTimeout:(fn,delay)=>timers.push({fn,delay}),...windowOverrides},
  document:{hidden:false,querySelector:()=>host,...documentOverrides},...overrides};
 vm.createContext(c);vm.runInContext(scheduler,c);
 c.schedule();c.schedule();assert.equal(timers.length,1);assert.equal(timers[0].delay,expected);
 timers.shift().fn();assert.equal(mounts,1);
 c.schedule();assert.equal(timers.length,1);
 const canOpen=!!c.window.MisioFlixUnited&&!c.document.hidden&&c.homeRoute()&&!!c.registryIdentity()&&!c.window.MisioFlixColdResetInProgress&&!c.window.MisioFlixPlayerActive?.()&&!c.unitedState?.expired;
 assert.equal(opens,canOpen?1:0,'open only once in eligible authenticated Home');
}
checkSchedule();
checkSchedule({homeRoot:{isConnected:true}},{},{},180);
checkSchedule({ownPage:{root:{isConnected:true}}},{},{},180);
checkSchedule({registryIdentity:()=>''},{},{},180);
checkSchedule({startFailures:1},{},{},180);
checkSchedule({startRetryAt:Date.now()+10000},{},{},180);
checkSchedule({unitedState:{expired:true}},{},{},180);
checkSchedule({homeRoute:()=>false},{},{},180);
checkSchedule({}, {MisioFlixUnited:null},{},180);
checkSchedule({}, {MisioFlixPlayerActive:()=>true},{},180);
checkSchedule({}, {MisioFlixColdResetInProgress:true});
checkSchedule({}, {},{hidden:true},180);
checkSchedule({}, {},{querySelector:()=>null},180);
console.log('PASS cold mount scheduling: ready home without maintenance debounce, coalescing and existing retry guards');

const reconcileStart=home.indexOf('  function reconcile(){'),reconcileEnd=home.indexOf('  // Bound retries',reconcileStart);
assert.ok(reconcileStart>=0&&reconcileEnd>reconcileStart);
const reconcileSource=home.slice(reconcileStart,reconcileEnd);
for(const scenario of ['same','promote','detached','changed-session']){
 const root={isConnected:scenario!=='detached',contains:()=>false,remove(){this.isConnected=false;}};
 const oldHost={};let moved=0,mounted=0,collections=0,linked=0,cleared=0;
 const host=scenario==='same'?oldHost:{prepend(node){assert.equal(node,root);moved++;}};
 const identity=scenario==='changed-session'?'B':'A';
 const c={window:{},document:{querySelector:()=>host},homeRoot:root,homeHost:oldHost,
  owner:'token',homeCacheIdentity:'A',homeViewIdentity:'A',unitedState:null,epoch:1,
  currentToken:()=> 'token',registryIdentity:()=>identity,homeRoute:()=>true,ownLibraryRoute:()=>null,
  closeOwnLibraryPage(){},closeLegend(){},closeGenrePicker(){},closeSearch(){},clearEarlyProposalPages(){},retainUnitedHomeOrder(){},clearRetainedHome(){cleared++;},clearSharedPosters(){},resetRecommendationWatchStatuses(){},clearFinishFacts(){},
  recommendationObserver:null,recommendationRows:new Map(),recommendationInitialized:true,recommendationCandidates:[],indexedCandidatePool:null,indexedCandidateMap:null,recommendationPresets:[],recommendationSeasonGenres:new Map(),recommendationGenresById:new Map(),recommendationAnimeIds:new Set(),
  rows:new Map(),collectionsLoad:{requestId:0},historyIndexCache:null,carouselFactsCache:null,watchlistShelf:null,discoveryRefs:null,collectionsPage:null,resumeData:{},librariesCache:[],
  syncCollectionsPage(){collections++;},maybeOpenLinkedGenre(){linked++;},mount(h){assert.equal(h,host);mounted++;}};
 vm.createContext(c);vm.runInContext(reconcileSource,c);c.reconcile();
 if(scenario==='same'||scenario==='promote'){
  assert.equal(mounted,0);assert.equal(moved,scenario==='promote'?1:0);assert.equal(c.homeHost,host);
  assert.equal(c.homeRoot,root);assert.equal(collections,1);assert.equal(linked,1);assert.equal(c.epoch,1);
 }else{assert.equal(mounted,1);assert.equal(moved,0);}
 if(scenario==='changed-session')assert.equal(cleared,1);
}
console.log('PASS home host promotion: preserve connected same-session view; rebuild detached or changed-session view');
