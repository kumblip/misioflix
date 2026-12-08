'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const src=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const policy=src.slice(src.indexOf('  const adaptiveMetrics='),src.indexOf('  let homeRoot = null;'));
let now=100;let handler, observed;
class Observer{static supportedEntryTypes=['longtask'];constructor(cb){handler=cb;}observe(o){observed=o;}}
const ctx={Date:{now:()=>now},document:{hidden:false},navigator:{connection:{saveData:false}},PerformanceObserver:Observer};
vm.createContext(ctx);vm.runInContext(policy+'\nthis.api={adaptiveNoteCpu,adaptiveNoteRead,adaptiveDelay,adaptiveStats,startAdaptiveObserver};',ctx);
const a=ctx.api;a.startAdaptiveObserver();assert.deepEqual([...observed.entryTypes],['longtask']);
const report=(...durations)=>handler({getEntries:()=>durations.map(duration=>({duration}))});
report(49);assert.equal(a.adaptiveDelay(),0);report(55);assert.equal(a.adaptiveDelay(),0);
now+=300;report(60);assert.equal(a.adaptiveDelay(),1500);
now+=1501;assert.equal(a.adaptiveDelay(),0);report(130);assert.equal(a.adaptiveDelay(),3000);
now+=3001;assert.equal(a.adaptiveDelay(),0);a.adaptiveNoteRead(599);assert.equal(a.adaptiveDelay(),0);
a.adaptiveNoteRead(800);assert.equal(a.adaptiveDelay(),1600);now+=1601;assert.equal(a.adaptiveDelay(),0);
a.adaptiveNoteRead(10000);assert.equal(a.adaptiveDelay(),5000);now+=5001;
ctx.document.hidden=true;report(200);a.adaptiveNoteRead(900);assert.equal(a.adaptiveDelay(),0);
ctx.document.hidden=false;ctx.navigator.connection.saveData=true;assert.equal(a.adaptiveStats().saveData,true);
assert.equal(a.adaptiveStats().longTasks,3);assert.equal(a.adaptiveStats().slowReads,2);assert.equal(a.adaptiveStats().observer,true);
// Unsupported observer is not fatal and measured synchronous render time remains usable.
const other={Date:{now:()=>now},document:{hidden:false},navigator:{}};vm.createContext(other);
vm.runInContext(policy+'\nthis.api={adaptiveNoteCpu,adaptiveStats,adaptiveDelay,startAdaptiveObserver};',other);
other.api.startAdaptiveObserver();other.api.adaptiveNoteCpu(100,'paint');assert.equal(other.api.adaptiveDelay(),1500);assert.equal(other.api.adaptiveStats().slowPaints,1);assert.equal(other.api.adaptiveStats().observer,false);
console.log('PASS adaptive pressure thresholds, recovery, hidden tab, saveData, unsupported Long Tasks');
