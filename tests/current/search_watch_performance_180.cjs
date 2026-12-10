'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const source=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const begin=source.indexOf('  function watchClassification(item,state){'),end=source.indexOf('  function fitsSearch(',begin);
const id=n=>n.toString(16).padStart(32,'0');
const pool=Array.from({length:603},(_,i)=>({id:id(i+1),type:i%2?'Series':'Movie'}));
const requests=[],pending=[],painted=[];let token='u1';
const ctx={owner:token,currentToken:()=>token,catalogScope:()=> 's:'+token,compactId:x=>String(x||''),validId:x=>/^[a-f0-9]{32}$/.test(x),activeSearch:null,
 paintSearchResults:s=>{painted.push(s.pool.filter(i=>ctx.watchModeMatches(i,s)).length);},
 request:async url=>{assert.match(url,/summaryOnly=true/);const ids=decodeURIComponent(url.split('&ids=')[1]).split(',');requests.push(ids);return new Promise(resolve=>pending.push(()=>resolve(ids.map(x=>({id:x,watchStatus:'watched',count:3})))));}};
vm.createContext(ctx);vm.runInContext(source.slice(begin,end),ctx);
(async()=>{
 const s={pool,kind:'media',overlay:{isConnected:true},watchMode:0,watchMin:2,watchRequestId:0};ctx.activeSearch=s;ctx.resetWatchStatusSnapshot(s);
 const job=ctx.loadWatchStatusSnapshot(s);assert.equal(requests.length,1,'background read starts once even without watch filter');
 s.watchMode=3;s.watchMin=3;await ctx.loadWatchStatusSnapshot(s);assert.equal(requests.length,1,'filter change during read does not restart');
 pending.shift()();await new Promise(setImmediate);assert.equal(requests.length,2);assert.equal(painted[0],80,'first batch visible before entire pool finishes');
 s.watchMin=4;assert.equal(pool.filter(i=>ctx.watchModeMatches(i,s)).length,0);
 s.watchMode=0;await ctx.loadWatchStatusSnapshot(s);assert.equal(requests.length,2,'switch to all does not cancel and restart');
 while(pending.length){pending.shift()();await new Promise(setImmediate);}
 await job;assert.equal(requests.length,8);assert.equal(s.watchLoaded.size,603);assert.equal(new Set(requests.flat()).size,603);
 for(let i=0;i<100;i++){s.watchMode=i%4;s.watchMin=2+i%8;await ctx.loadWatchStatusSnapshot(s);}
 assert.equal(requests.length,8,'100 filter changes produce zero additional history requests');
 s.watchMode=3;s.watchMin=3;assert.equal(pool.filter(i=>ctx.watchModeMatches(i,s)).length,603);
 assert.equal(source.match(/resetWatchStatusSnapshot\(state\);/g).length,2,'only explicit refresh and a committed United generation reset snapshot');
 console.log('PASS 180: 603 root titles, 8 initial requests, progressive results, zero requests across 100 filter changes');
})().catch(e=>{console.error(e);process.exitCode=1;});
