'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const s=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const a=s.indexOf('  function queueUnitedViewUpdate(state,event){'),b=s.indexOf("  if(typeof window!=='undefined'){",a);
assert(a>0&&b>a);
let timers=[],plans=0,resume=0,warm=0,proposals=0;
const noop=()=>{},state={identity:'A',store:{ready:()=>true},views:{catalog:()=>({items:[]})}};
const ctx={setTimeout:fn=>{timers.push(fn);return timers.length;},unitedState:state,registryIdentity:()=> 'A',homeRoot:{isConnected:true},isCurrent:()=>true,epoch:1,
 libraryFilterIndex:null,recommendationWatchSnapshot:null,recommendationWatchPending:null,historyIndexCache:null,carouselFactsCache:null,watchlistCache:null,
 recommendationWatchMode:'all',resetRecommendationWatchStatuses:noop,clearFinishFacts:noop,startupSyncApplying:false,recommendationInitialized:true,applyRecommendationCatalog:()=>proposals++,rows:new Map(),refreshRetainedShelfLater:noop,scheduleWatchWarmup:()=>warm++,
 watchlistShelf:{expanded:false},resumeData:{items:[{item:{id:'resume'}}],hidden:[{item:{id:'hidden'}}]},compactId:x=>x||'',paintWatchlistShelf:()=>plans++,loadResume:()=>resume++,ownPage:null,activeSearch:null};
vm.createContext(ctx);vm.runInContext(s.slice(a,b),ctx);
const queue=(changed=[],domains=[],headerChanged=false,removed=[])=>ctx.queueUnitedViewUpdate(state,{kind:'delta',changed,removed,domains,headerChanged,libraries:[]});
const flush=()=>{assert.equal(timers.length,1);timers.shift()();};
queue(['unrelated'],['watch']);flush();assert.equal(plans,0);assert.equal(resume,0);assert.equal(proposals,1);assert.equal(warm,0);
queue(['resume'],['watch']);flush();assert.equal(plans,0);assert.equal(resume,1);
queue(['hidden'],[]);flush();assert.equal(resume,2);
queue(['plan'],['watchlist']);queue(['another'],[]);flush();assert.equal(plans,1);
queue([],['membership'],false,['deleted']);flush();assert.equal(plans,2);
queue([],[],true);flush();assert.equal(plans,3);assert.equal(resume,3);
ctx.watchlistShelf.expanded=true;queue(['unrelated'],[]);flush();assert.equal(plans,4);
ctx.watchlistShelf.expanded=false;ctx.queueUnitedViewUpdate(state,{kind:'delta',changed:['unknown'],removed:[],headerChanged:false});flush();assert.equal(plans,5);
state.dirty=true;queue(['plan'],['watchlist']);flush();assert.equal(plans,5);
state.dirty=false;queue([],[]);flush();assert.equal(plans,6,'queued plan change must not be lost while syncing');
console.log('PASS United Clean scoped refresh: collapsed plan index skipped on unrelated changes, merged plan events retained, expanded cards and resume metadata refreshed');
