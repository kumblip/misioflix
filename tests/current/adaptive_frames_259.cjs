'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const src=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const policy=src.slice(src.indexOf('  const adaptiveMetrics='),src.indexOf('  let homeRoot = null;'));
let now=100;const handlers={};
class Observer{static supportedEntryTypes=['longtask','long-animation-frame'];constructor(cb){this.cb=cb;}observe(o){handlers[o.entryTypes[0]]=this.cb;}}
const ctx={Date:{now:()=>now},document:{hidden:false},navigator:{},PerformanceObserver:Observer};
vm.createContext(ctx);vm.runInContext(policy+'\nthis.api={adaptiveDelay,adaptiveStats,startAdaptiveObserver};',ctx);
const a=ctx.api;a.startAdaptiveObserver();assert.equal(a.adaptiveStats().frameObserver,true);
const frame=(duration,blockingDuration=0)=>handlers['long-animation-frame']({getEntries:()=>[{duration,blockingDuration}]});
const task=duration=>handlers.longtask({getEntries:()=>[{duration}]});
task(55);frame(60);assert.equal(a.adaptiveDelay(),0,'same mild task and frame are not a two-event streak');
now+=200;frame(70);assert.equal(a.adaptiveDelay(),1500,'repeated slow frames');
now+=1501;assert.equal(a.adaptiveDelay(),0);frame(110);assert.equal(a.adaptiveDelay(),1500);
now+=1501;frame(180);assert.equal(a.adaptiveDelay(),3000);now+=3001;assert.equal(a.adaptiveDelay(),0);
ctx.document.hidden=true;frame(250);assert.equal(a.adaptiveDelay(),0);assert.equal(a.adaptiveStats().longFrames,4);
console.log('PASS long animation frames: independent streak, severe frame, recovery, hidden tab');
