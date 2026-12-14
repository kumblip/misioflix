'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const s=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const a=s.indexOf('  let resumeReadGeneration=0;'),b=s.indexOf('  // Search stays outside the homepage flow.',a);
assert(a>0&&b>a);
let ready=false,identity='A',serial=1,native=[],canonical=[],painted=[],errors=0;
const state={store:{ready:()=>ready}};
const result=n=>({items:[{item:{id:String(n)},resumeId:String(n),positionTicks:n}],hidden:[]});
const ctx={AbortController,registryIdentity:()=>identity,startupSyncMutation:0,isCurrent:x=>x===serial,unitedFirstPageState:()=>ready?null:state,
 resumeData:{items:[],hidden:[]},paintResume:()=>painted.push(JSON.stringify(ctx.resumeData)),
 requestUnshared:(path,method,payload,timeout,signal)=>new Promise(resolve=>native.push({resolve,signal})),
 request:()=>new Promise((resolve,reject)=>canonical.push({resolve,reject})),
 homeRoot:{querySelector:()=>({replaceChildren:()=>errors++})},own:()=>({})};
vm.createContext(ctx);vm.runInContext(s.slice(a,b),ctx);
const tick=()=>new Promise(r=>setImmediate(r));
(async()=>{
 const first=ctx.loadResume(serial);native[0].resolve(result(1));await tick();assert.equal(painted.length,1);
 ready=true;canonical[0].resolve(result(1));await first;assert.equal(painted.length,1);assert(native[0].signal.aborted);
 ready=false;const second=ctx.loadResume(serial);native[1].resolve(result(2));await tick();assert.equal(painted.length,2);
 ready=true;canonical[1].resolve(result(3));await second;assert.equal(painted.length,3);assert.equal(ctx.resumeData.items[0].positionTicks,3);
 ready=false;const third=ctx.loadResume(serial);ready=true;canonical[2].resolve(result(4));await third;native[2].resolve(result(5));await tick();assert.equal(painted.length,4);assert.equal(ctx.resumeData.items[0].positionTicks,4);
 ready=false;const fourth=ctx.loadResume(serial);ctx.startupSyncMutation++;native[3].resolve(result(6));await tick();assert.equal(painted.length,4);
 ready=true;canonical[3].resolve(result(7));await fourth;assert.equal(painted.length,5);
 ready=false;const fifth=ctx.loadResume(serial);identity='B';serial++;native[4].resolve(result(8));canonical[4].resolve(result(8));await fifth;assert.equal(painted.length,5);
 ready=true;const warm=ctx.loadResume(serial);assert.equal(native.length,5);canonical[5].resolve(result(9));await warm;assert.equal(painted.length,6);assert.equal(errors,0);
 console.log('PASS United Clean native resume: before full catalog, identical response no repaint, canonical precedence, mutation/session cancellation and warm path');
})().catch(e=>{console.error(e);process.exitCode=1;});
