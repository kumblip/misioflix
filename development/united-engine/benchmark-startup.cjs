"use strict";
// Synthetic CPU/transport benchmark. No live Jellyfin, browser, physical
// IndexedDB or network is represented by the timings below.
const assert=require('node:assert/strict'),{performance}=require('node:perf_hooks'),{createHash}=require('node:crypto'),os=require('node:os');
const U=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-catalog.js'),V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js');
const id=n=>n.toString(16).padStart(32,'0'),S=id(1),A=id(2),L=id(3),M=id(4),H=s=>createHash('sha256').update(s).digest('hex');
const session={server:S,profile:A,session:'synthetic'},header={schemaVersion:1,server:S,profile:A,malAccount:42,languageRevision:'1',coverage:V.required,libraries:[{id:L,name:'Anime',category:'anime'},{id:M,name:'Movies',category:'movies'}]};
const ms=n=>Math.round(n*100)/100,bytes=s=>Buffer.byteLength(s),heap=()=>Math.round(process.memoryUsage().heapUsed/1024/1024*10)/10;
function fixture(n){
 const rows=Array.from({length:n},(_,i)=>{const key=id(1000+i),anime=i%2===1,type=anime?'Series':'Movie',lib=anime?L:M,title='Syntetyczny tytuł '+i;
 return {id:key,nativeType:type,type,title,anime,library_ids:[lib],shelf_ids:[lib],genres:['Fantasy','Genre '+(i%31)],date_added:new Date(Date.UTC(2020,0,1)+i*86400000).toISOString(),pl_audio:i%3===0,en_subtitles:i%2===0,card:{id:key,type,anime,title,description:'Synthetic metadata '.repeat(24),hasPrimary:true,userRating:i%11},watch:{watchStatus:'unwatched',count:0,anime},facts:{id:key,type,watch_status:'unwatched',remaining:12,rating:i%11}};});
 return rows;
}
function snapshot(rows,h=header){const headerJson=JSON.stringify(h),entries=new Map(rows.map(r=>{const json=JSON.stringify(r);return [r.id,{id:r.id,json,hash:H(json)}];}));return {headerJson,entries,revision:H(U.manifest(H(headerJson),entries))};}
function packet(s,prior){return {schemaVersion:1,mode:prior?.revision===s.revision?'unchanged':prior?'delta':'full',baseRevision:prior?.revision||null,revision:s.revision,headerJson:s.headerJson,count:s.entries.size,changed:[...s.entries.values()].filter(e=>prior?.entries.get(e.id)?.hash!==e.hash),removed:prior?[...prior.entries.keys()].filter(k=>!s.entries.has(k)):[]};}
async function run(n){
 let data=fixture(n),current=snapshot(data),previous=null,stored=null,requests=0,wire=0,fullDiskReads=0,phases={},phaseCounts={};
 globalThis.MisioFlixDiagnosticSession={start(name){const at=performance.now();return ()=>{phases[name]=(phases[name]||0)+performance.now()-at;phaseCounts[name]=(phaseCounts[name]||0)+1;};}};
 // Serialize the same production full packet format; deliberately not an IDB simulation.
 const storage={readRevision:async()=>stored?.revision||null,read:async()=>{fullDiskReads++;return stored?JSON.parse(stored.json):null;},write:async(_k,p)=>{stored={revision:p.revision,json:JSON.stringify(p)};return true;},remove:async()=>{stored=null;}};
 const transport=async req=>{requests++;const prior=req.revision===current.revision?current:req.revision===previous?.revision?previous:null,raw=JSON.stringify(packet(current,prior));wire+=bytes(raw);return JSON.parse(raw);};
 const create=()=>U.create({getSession:()=>session,transport,storage,requireCoverage:V.required});
 const result={rows:n,scenarios:{},hashMode:globalThis.crypto?.subtle?'WebCrypto':'JS fallback'};
 async function measure(label,action){phases={};phaseCounts={};const before=requests,wireBefore=wire,reads=fullDiskReads,t=performance.now();const value=await action();
 result.scenarios[label]={ms:ms(performance.now()-t),requests:requests-before,wireBytes:wire-wireBefore,fullDiskReads:fullDiskReads-reads,phasesMs:Object.fromEntries(Object.entries(phases).map(([k,v])=>[k,ms(v)])),phaseCounts:{...phaseCounts},heapUsedMiB:heap()};return value;}
 let store=create();
 await measure('coldFull',()=>Promise.all(Array.from({length:8},()=>store.open())));
 assert.equal(requests,1);assert.equal(store.stats().rows,n);
 const views=V.create(store);
 const shelf=await measure('firstLocalShelf',()=>views.read('/home/shelf?libraryId='+L+'&limit=10'));
 assert.equal(shelf.items.length,10);
 await measure('persistMemoryEnvelope',()=>store.flush());assert.ok(stored);
 await measure('warmRam',()=>Promise.all(Array.from({length:8},()=>store.open())));
 assert.equal(result.scenarios.warmRam.requests,0);
 await measure('warmEightLocalViews',()=>{for(let i=0;i<8;i++){const ids=store.view('bench:'+i,{filter:r=>r.genres.includes('Genre '+i),version:'1',rowLocal:true});assert.ok(ids.length);store.page(ids,0,24);}});
 assert.equal(result.scenarios.warmEightLocalViews.requests,0);
 const restored=create();await measure('persistedUnchanged',()=>restored.open());
 assert.equal(restored.stats().unchanged,1);assert.equal(result.scenarios.persistedUnchanged.fullDiskReads,1);
 const unchanged=restored.get(data[20].id),old=restored.get(data[0].id);
 previous=current;data=data.map((r,i)=>i<10?{...r,card:{...r.card,userRating:10}}:r);current=snapshot(data);
 await measure('delta10',()=>restored.sync());assert.equal(restored.stats().delta,1);assert.equal(restored.get(data[20].id),unchanged);assert.notEqual(restored.get(data[0].id),old);assert.equal(restored.get(data[0].id).card.userRating,10);
 assert.equal(result.scenarios.delta10.requests,1);
 const prefix=data.filter(r=>r.anime).slice(-10).reverse(),common={server:S,profile:A,revision:current.revision,malAccount:42,reconciliationPending:false},key='library:'+L;
 const partial=U.createPartialReader({getSession:()=>session,transport:async req=>{requests++;assert.equal(req.kind,'latest');const raw=JSON.stringify({kind:'latest',...common,key,offset:0,nextOffset:null,rows:prefix.map(r=>current.entries.get(r.id))});wire+=bytes(raw);return JSON.parse(raw);}});
 await measure('verifiedRankedPrefix',async()=>{const p=await partial.latest(key,current.revision);const result=V.partialShelf({kind:'startup',...common,metadata:header},p,L,10);assert.ok(result);assert.equal(result.items.length,10);assert.equal(result.hasMore,false);});
 assert.equal(result.scenarios.verifiedRankedPrefix.fullDiskReads,0);assert.equal(result.scenarios.verifiedRankedPrefix.requests,1);
 assert.ok(result.scenarios.verifiedRankedPrefix.wireBytes<result.scenarios.coldFull.wireBytes);
 await restored.flush();delete globalThis.MisioFlixDiagnosticSession;
 return result;
}
module.exports={fixture,snapshot,packet,header,session};
if(require.main===module)(async()=>{const sizes=process.argv.slice(2).map(Number);const list=sizes.length?sizes:[2500,15000];assert.ok(list.every(n=>Number.isSafeInteger(n)&&n>=100&&n<=U.MAX_ROWS));console.log(JSON.stringify({kind:'synthetic-node-memory-envelope',node:process.version,platform:process.platform,cpu:os.cpus()[0]?.model,network:'none',storage:'JSON in RAM; not IndexedDB',runs:1,sizes:list}));
 for(const n of list){const r=await run(n);console.log('MF_STARTUP_BENCH '+JSON.stringify(r));}
})().catch(e=>{console.error(e);process.exitCode=1;});
