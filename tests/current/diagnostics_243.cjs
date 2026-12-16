const assert=require('node:assert/strict');
const {createBrowserSampler,resourceKind,routeKind}=require('../../src/Jellyfin.Plugin.MisioFlix/Web/diagnostics.js');
const base='https://private-host.invalid/web/';
assert.equal(routeKind('#/list?parentId=SECRET'),'library');
assert.equal(resourceKind('https://private-host.invalid/MisioFlix/api/overlays?ids=SECRET&token=TOKEN',base,'fetch'),'mf:overlays');
for(const endpoint of ['catalog/startup','catalog/startup/validate','catalog/startup/refresh','catalog/access','home/watchlist/ready','home/startup-mal','home/startup-mal/refresh']){
 assert.equal(resourceKind('https://private-host.invalid/MisioFlix/api/'+endpoint+'?token=TOKEN&ids=SECRET',base,'fetch'),'mf:'+endpoint);
}
assert.equal(resourceKind('https://private-host.invalid/MisioFlix/api/resume/active?token=TOKEN',base,'fetch'),'mf:resume/active');
assert.equal(resourceKind('https://private-host.invalid/MisioFlix/api/resume?includeRemoved=true',base,'fetch'),'mf:resume');
assert.equal(resourceKind('https://private-host.invalid/Users/SECRET/Items?api_key=TOKEN',base,'fetch'),'jf:items');
assert.equal(resourceKind('https://private-host.invalid/Items/SECRET/Images/Primary?tag=TOKEN',base,'img'),'jf:image');
assert.equal(resourceKind('https://other.invalid/private/TOKEN',base,'fetch'),'external');
assert.equal(resourceKind('https://private-host.invalid/MisioFlix/api/SECRET?token=TOKEN',base,'fetch'),'mf:other');
let t=0, events={}, scheduled, disconnected=0, timer, observers={};
class PO{static supportedEntryTypes=['resource','longtask','layout-shift'];constructor(cb){this.cb=cb;}observe({type}){observers[type]=this;}disconnect(){disconnected++;}}
const doc={hidden:false,querySelectorAll:s=>({length:s.includes('infinite-card')?42:7}),getElementsByTagName:()=>({length:500}),addEventListener:(n,cb)=>events[n]=cb,removeEventListener:n=>delete events[n]};
const win={document:doc,performance:{now:()=>t,getEntriesByType:()=>[{duration:123,name:'SECRET'}]},location:{href:base,hash:'#/list?parentId=SECRET'},navigator:{hardwareConcurrency:8},PerformanceObserver:PO,addEventListener:(n,cb)=>events[n]=cb,removeEventListener:n=>delete events[n],requestAnimationFrame:cb=>{scheduled=cb;return 1},cancelAnimationFrame:()=>{scheduled=null},setInterval:cb=>{timer=cb;return 2},clearInterval:()=>{timer=null}};
const d=createBrowserSampler(win,{capacity:3});assert.equal(d.isActive(),false);d.start();assert.equal(d.isActive(),true);
t=20;scheduled(t);t=120;scheduled(t);events.scroll();d.library('request',100);d.library('request',100);d.library('append',200,100,98);d.observeWork('client.MutationObserver.3',80,9,15,2);d.observeWork('SECRET',100,1,1,1);
observers.resource.cb({getEntries:()=>[{name:'https://private-host.invalid/MisioFlix/api/overlays?ids=SECRET&token=TOKEN',initiatorType:'fetch',startTime:5,duration:20,transferSize:120,decodedBodySize:200,responseStatus:200}]});
observers.longtask.cb({getEntries:()=>[{startTime:5,duration:80}]});t=5000;timer();let r=d.snapshot();assert.equal(r.timeline.length,2);assert.equal(r.timeline[1].frames.over50,1);assert.equal(r.timeline[1].activity.longTasks,1);assert.equal(r.timeline[1].hotWork[0].records,9);assert.equal(r.network[0].count,1);assert.equal(r.work.find(x=>x.key.endsWith('library.event.request')).repeatedOffsets,1);assert.equal(r.work.find(x=>x.key.endsWith('library.event.append')).appended,98);assert.equal(r.pages[0].peakDom,500);
d.mark('SECRET');assert.equal(d.snapshot().markers.at(-1).event,'checkpoint');win.location.hash='#/home';events.hashchange();t=10000;timer();r=d.snapshot();assert.equal(r.timeline.length,3);assert.equal(r.pages.length,2);assert.ok(!/SECRET|TOKEN|private-host/.test(JSON.stringify(r)));d.stop();assert.equal(d.isActive(),false);assert.equal(timer,null);assert.equal(scheduled,null);assert.equal(disconnected,3);assert.deepEqual(events,{});assert.equal(d.snapshot().elapsedMs,10000);t=20000;assert.equal(d.snapshot().elapsedMs,10000);d.clear();assert.equal(d.snapshot().timeline.length,0);
console.log('PASS 243: opt-in, bounded samples, route grouping, frames, mutation counts, network, duplicate pages, markers, privacy, cleanup');
