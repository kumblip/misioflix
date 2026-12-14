'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const s=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const a=s.indexOf('  function scheduleUnitedIdle(state){'),b=s.indexOf('  // The server sends only opaque counters.',a);
assert(a>0&&b>a);
const H=3*60*60*1000;
let now=0,timerId=0,timers=new Map(),playing=false,expired=0,wake=0,stopped=0,queued=0;
const state={lastActivity:0,expired:false,identity:'A',store:{invalidateAccess(){expired++;}},views:{old:true},last:0};
const noop=()=>{};
const ctx={UNITED_IDLE_MS:H,UNITED_REFRESH_MS:H,Date:{now:()=>now},setTimeout:(fn,delay)=>{timers.set(++timerId,{fn,at:now+delay});return timerId;},clearTimeout:id=>timers.delete(id),
 unitedState:state,unitedSessionAlive:x=>x===state,unitedPlayerBusy:()=>playing,stopUnitedStream:()=>stopped++,
 activeSearch:null,closeSearch:noop,closeOwnLibraryPage:noop,unmountHome:noop,clearRetainedHome:noop,clearSharedMetadata:noop,clearSharedPosters:noop,clearRecommendationCardCache:noop,resetRecommendationWatchStatuses:noop,clearFinishFacts:noop,
 historyIndexCache:{},carouselFactsCache:{},watchlistCache:{},resumeData:{items:[1],hidden:[2]},librariesCache:[1],
 window:{MisioFlixUnitedViews:{create:store=>({store})}},document:{hidden:false},blockUnitedPresentation:noop,homeRoute:()=>true,schedule:()=>wake++,queueUnitedSignal:()=>queued++,signalAhead:()=>false};
vm.createContext(ctx);vm.runInContext(s.slice(a,b),ctx);
function advance(ms){const end=now+ms;while(true){const next=[...timers].filter(([,t])=>t.at<=end).sort((a,b)=>a[1].at-b[1].at)[0];if(!next)break;now=next[1].at;timers.delete(next[0]);next[1].fn();}now=end;}
ctx.scheduleUnitedIdle(state);advance(H-1);assert.equal(expired,0);
ctx.touchUnitedActivity();advance(1);assert.equal(expired,0);advance(H-1);assert.equal(expired,1);assert.equal(state.expired,true);assert.equal(ctx.resumeData.items.length,0);assert.equal(ctx.librariesCache.length,0);assert.equal(stopped,1);
ctx.touchUnitedActivity();assert.equal(state.expired,false);assert.equal(wake,1);assert.equal(state.lastActivity,now);
playing=true;advance(H);assert.equal(expired,1);assert.equal(state.lastActivity,now);
playing=false;state.pending=Promise.resolve();const last=state.lastActivity;advance(H);assert.equal(expired,1);assert.equal(state.lastActivity,last,'transport extended retention');
advance(2500);assert.equal(expired,1);assert.equal(state.lastActivity,last);
state.pending=null;advance(1000);assert.equal(expired,2);assert.equal(state.expired,true);assert.equal(state.views.store,state.store);assert.equal(timers.size,0);
ctx.touchUnitedActivity();assert.equal(wake,2);advance(H-1);assert.equal(expired,2);
console.log('PASS United Clean retention: 3 hours since activity, active playback, in-flight transport does not renew, RAM release, reactivation');
