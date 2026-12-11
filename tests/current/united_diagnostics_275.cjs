const assert=require('node:assert/strict');
const {createBrowserSampler}=require('../../src/Jellyfin.Plugin.MisioFlix/Web/diagnostics.js');
let t=0; const listeners=new Map();
const doc={hidden:false,querySelectorAll:()=>[],getElementsByTagName:()=>[],addEventListener(){},removeEventListener(){}};
const win={document:doc,performance:{now:()=>t,getEntriesByType:()=>[]},location:{href:'http://local.invalid/web/',hash:'#/video?item=SECRET'},addEventListener:(n,cb)=>listeners.set(n,cb),removeEventListener:n=>listeners.delete(n)};
const d=createBrowserSampler(win);d.united('request-empty');assert.equal(d.snapshot().markers.length,0);d.start();
t=10;win.location.hash='#/details?id=SECRET';listeners.get('misioflix-player-returned')();
t=20;win.location.hash='#/home';listeners.get('hashchange')();
d.united('request-ram',{rows:2157,force:1,profile:'SECRET',fresh:0});t=40;
d.united('response-delta',{rows:2157,changed:3,removed:0,headerEdits:2,carouselViews:1,revision:'SECRET'});d.united('published',{rows:2157,changed:3});d.united('SECRET',{rows:1});
const markers=d.snapshot().markers;assert.ok(markers.some(x=>x.event==='united-player-returned'&&x.route==='details'));assert.ok(markers.some(x=>x.event==='united-request-ram'&&x.route==='home'&&x.rows===2157));assert.ok(markers.some(x=>x.event==='united-response-delta'&&x.changed===3));assert.ok(!JSON.stringify(markers).includes('SECRET'));
for(let i=0;i<200;i++)d.united('published',{rows:1});assert.equal(d.snapshot().markers.length,128);d.stop();const stopped=d.snapshot().markers;d.united('response-full');assert.deepEqual(d.snapshot().markers,stopped);console.log('PASS 275: route, playback-return, bounded United packet markers and privacy');

const {createHomeStartupProbe}=require('../../src/Jellyfin.Plugin.MisioFlix/Web/diagnostics.js');
{
 const events=[],frames=new Map();let now=0,next=0,valid=true;
 const win={performance:{now:()=>now},innerWidth:1000,innerHeight:600,document:{hidden:false},requestAnimationFrame:cb=>{frames.set(++next,cb);return next;},cancelAnimationFrame:id=>frames.delete(id)};
 const run=()=>{const work=[...frames.values()];frames.clear();work.forEach(cb=>cb());};
 const box=(left,top,right,bottom)=>({left,top,right,bottom,width:right-left,height:bottom-top});
 const area=(rect,cardRect)=>({isConnected:true,getBoundingClientRect:()=>rect,querySelectorAll:()=>[{isConnected:true,getBoundingClientRect:()=>cardRect}]});
 const probe=createHomeStartupProbe(win,7,(event,counts)=>events.push({event,...counts}),()=>valid);
 probe.mark('home-shell');now=10;
 probe.note(area(box(0,900,900,1100),box(0,900,120,1100)),2);run();
 assert.equal(events.length,2,'offscreen rail must not count');
 const preview=area(box(0,100,900,300),box(0,100,120,300));
 probe.note(preview,1);now=25;run();
 assert.equal(events[2].event,'home-first-card');assert.equal(events[2].elapsedMs,25);assert.equal(events[3].event,'home-first-preview-rail');
 const complete=area(box(0,100,900,300),box(0,100,120,300));probe.note(complete,2);now=75;run();
 assert.equal(events[4].event,'home-first-complete-rail');assert.equal(events[4].elapsedMs,75);
 probe.note(complete,2);run();assert.equal(events.length,5);
 valid=false;probe.mark('home-startup-tasks-settled');assert.equal(events.length,5);probe.stop();
}
d.start();d.united('home-first-card',{mount:9,elapsedMs:15,railKind:1,id:'SECRET'});
assert.ok(d.snapshot().markers.some(m=>m.event==='united-home-first-card'&&m.mount===9&&m.elapsedMs===15));
assert.ok(!JSON.stringify(d.snapshot().markers).includes('SECRET'));d.stop();
console.log('PASS F.1: startup layout milestones, visibility, preview vs complete, privacy');

d.start();d.united('home-poster-rail-settled',{mount:9,elapsedMs:45,railKind:2,posters:4,loaded:2,missing:1,errors:1,url:'SECRET'});
assert.ok(d.snapshot().markers.some(m=>m.event==='united-home-poster-rail-settled'&&m.posters===4&&m.loaded===2&&m.missing===1&&m.errors===1));
assert.ok(!JSON.stringify(d.snapshot().markers).includes('SECRET'));d.stop();
console.log('PASS F.2b.2: poster marker counts and privacy');

d.start();d.united('home-screen-settled',{mount:9,elapsedMs:100,rails:2,posters:8,loaded:7,missing:1,errors:0,pendingPosters:0,profile:'SECRET'});assert.ok(d.snapshot().markers.some(m=>m.event==='united-home-screen-settled'&&m.rails===2&&m.loaded===7));assert.ok(!JSON.stringify(d.snapshot().markers).includes('SECRET'));d.stop();console.log('PASS F.3a: screen milestone privacy and counts');
