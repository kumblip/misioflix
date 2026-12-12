"use strict";
// Real Chromium and production IndexedDB adapter; loopback synthetic HTTP
// server with deterministic packets, NOT Jellyfin or the full home UI.
const assert=require('node:assert/strict'),http=require('node:http'),fs=require('node:fs'),os=require('node:os'),path=require('node:path');
const {chromium}=require('playwright');
const {fixture,snapshot,packet,header,session}=require('./benchmark-startup.cjs');
const web=path.resolve(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web');
const assets=['united-catalog.js','united-views.js','diagnostics.js'];
const compare=process.argv.includes('--compare-points'),httpCompare=process.argv.includes('--http-compare');
const sizes=process.argv.slice(2).filter(x=>!['--compare-points','--http-compare'].includes(x)).map(Number);
const counts=sizes.length?sizes:[2500,15000];
assert.ok(counts.every(n=>Number.isSafeInteger(n)&&n>=100&&n<=require(path.join(web,'united-catalog.js')).MAX_ROWS));

async function run(n,pointMode=false,referencePath=null,insecure=false){
 const data=fixture(n),before=snapshot(data),after=snapshot(data.map((r,i)=>i<10?{...r,card:{...r.card,userRating:10}}:r));
 const responses={full:JSON.stringify(packet(before)),unchanged:JSON.stringify(packet(before,before)),delta:JSON.stringify(packet(after,before)),after:JSON.stringify(packet(after,after))};
 const prefix=data.filter(r=>r.anime).slice(-10).reverse(),key='library:'+header.libraries[0].id;
 const common={server:session.server,profile:session.profile,revision:before.revision,malAccount:42,reconciliationPending:false};
 responses.prefix=JSON.stringify({kind:'latest',...common,key,offset:0,nextOffset:null,rows:prefix.map(r=>before.entries.get(r.id))});
 let revision=before.revision,denied=false,requests=[],badRequest=null;
 const send=(res,body,status=200,type='application/json')=>{res.writeHead(status,{'Content-Type':type,'Cache-Control':'no-store','Content-Length':Buffer.byteLength(body)});res.end(body);};
 const server=http.createServer(async(req,res)=>{
  try{
   if(req.method==='GET'&&req.url==='/')return send(res,'<!doctype html><meta charset="utf-8"><title>United F.1b</title>'+assets.map(name=>'<script src="/'+name+'"></script>').join(''),200,'text/html');
   if(req.method==='GET'&&assets.includes(req.url.slice(1)))return send(res,fs.readFileSync(referencePath&&req.url==='/united-catalog.js'?referencePath:path.join(web,req.url.slice(1)),'utf8'),200,'text/javascript');
   if(req.method!=='POST'||!['/sync','/partial'].includes(req.url))return send(res,'{}',404);
   let body='';for await(const chunk of req){body+=chunk;if(body.length>65536)throw Error('Request too large');}
   const r=JSON.parse(body);
   if(denied){requests.push({kind:'denied',bytes:0});return send(res,'{}',403);}
   let kind;
   if(req.url==='/partial'){assert.equal(r.kind,'latest');assert.equal(r.key,key);assert.equal(r.revision,before.revision);kind='prefix';}
   else if(revision===before.revision)kind=r.revision===before.revision?'unchanged':'full';
   else {assert.ok([before.revision,after.revision].includes(r.revision));kind=r.revision===before.revision?'delta':'after';}
   const raw=responses[kind];requests.push({kind,bytes:Buffer.byteLength(raw)});send(res,raw);
  }catch(error){badRequest=error;send(res,'{}',500);}
 });
 await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));
 const origin='http://'+(insecure?'mf-bench.test':'127.0.0.1')+':'+server.address().port,dir=fs.mkdtempSync(path.join(os.tmpdir(),'mf-f1b-'));
 let context,page;
 const result={rows:n,sharedReadMode:referencePath?'F.2b.1-reference':pointMode?'point-fallback':'bulk',secureContext:!insecure,scenarios:{},memory:{},browser:null,storage:'production IndexedDB in persistent Chromium profile',transport:'loopback HTTP uncompressed synthetic packets'};
 const errors=[];
 async function launch(){
  context=await chromium.launchPersistentContext(dir,{headless:true,viewport:{width:1280,height:800},args:['--enable-precise-memory-info','--no-proxy-server','--host-resolver-rules=MAP mf-bench.test 127.0.0.1']});
  page=context.pages()[0]||await context.newPage();page.on('pageerror',e=>errors.push(String(e)));
  await page.goto(origin);await page.waitForFunction(()=>window.MisioFlixUnited&&window.MisioFlixUnitedViews&&window.MisioFlixDiagnostics);
  result.browser=await page.evaluate(()=>navigator.userAgent);
  const security=await page.evaluate(()=>({secure:isSecureContext,subtle:!!globalThis.crypto?.subtle}));assert.deepEqual(security,{secure:!insecure,subtle:!insecure});
  await page.evaluate(({session,header,pointMode})=>{
   const U=window.MisioFlixUnited,V=window.MisioFlixUnitedViews;
   const longTasks=[];const observer=new PerformanceObserver(list=>longTasks.push(...list.getEntries().map(e=>({start:e.startTime,duration:e.duration}))));observer.observe({type:'longtask',buffered:true});
   let phases={},storageCalls={},active=null,release=null,persistence={},rowPuts=0,cycleStartPuts=0,cycleCalls={},cycleStart=0;
   const put=IDBObjectStore.prototype.put;
   IDBObjectStore.prototype.put=function(...args){if(this.name==='rows'&&this.transaction.db.name==='mf-f1b-real-idb')rowPuts++;return put.apply(this,args);};
   const sharedReads={get:0,getAll:0,getAllKeys:0};
   for(const name of Object.keys(sharedReads)){
    const method=IDBObjectStore.prototype[name];
    if(pointMode&&name==='getAllKeys'){IDBObjectStore.prototype[name]=undefined;continue;}
    IDBObjectStore.prototype[name]=function(...args){if(this.name==='shared'&&this.transaction.db.name==='mf-f1b-real-idb')sharedReads[name]++;return method.apply(this,args);};
   }
   const disk=U.indexedDBStorage({dbName:'mf-f1b-real-idb'}),storage={};
   for(const [name,fn] of Object.entries(disk))storage[name]=(...args)=>{storageCalls[name]=(storageCalls[name]||0)+1;cycleCalls[name]=(cycleCalls[name]||0)+1;return fn(...args);};
   window.MisioFlixDiagnosticSession={start(name){const bucket=phases,persistBucket=persistence,t=performance.now();return ()=>{const ms=performance.now()-t;bucket[name]=(bucket[name]||0)+ms;if(name.startsWith('united.persist'))persistBucket[name]=(persistBucket[name]||0)+ms;};}};
   const transport=async(req,{signal})=>{const response=await fetch('/sync',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(req),signal});if(!response.ok)throw Error('HTTP '+response.status);const json=await response.json(),gate=release;if(gate){gate.arrived();await gate.promise;}return json;};
   const newStore=()=>U.create({getSession:()=>session,transport,storage,requireCoverage:V.required,onError:error=>{window.benchErrors.push(String(error));}});
   const check=(v,label)=>{if(!v)throw Error(label);};
   window.benchErrors=[];
   window.bench={
    async phase(name){
     phases={};storageCalls={};const started=performance.now(),putsBefore=rowPuts,readBefore={...sharedReads};let info={};
     if(name==='coldFull'||name==='delta10'){persistence={};cycleStartPuts=rowPuts;cycleCalls={};cycleStart=started;}
     if(name==='coldFull'){
      active=newStore();await Promise.all(Array.from({length:8},()=>active.open()));info=active.stats();check(info.full===1,'cold full');
     }else if(name==='shaCorpus'){
      const sample='Żółć 日本語 😀 '+ 'Synthetic metadata '.repeat(64);let value='';for(let i=0;i<15000;i++)value=U.sha256(sample+i);check(value.length===64,'SHA corpus');
     }else if(name==='firstShelf'){
      const data=V.create(active).read('/home/shelf?libraryId='+header.libraries[0].id+'&limit=10');check(data.items.length===10,'shelf');
     }else if(name==='flushFull'||name==='flushDelta'){
      await active.flush();check(await storage.readRevision(session.server+':'+session.profile)===active.revision(),'durable revision');
     }else if(name==='warmRam'){
      await Promise.all(Array.from({length:8},()=>active.open()));
     }else if(name==='persistedUnchanged'||name==='persistedDeltaUnchanged'){
      active=newStore();let finish,arrived;const received=new Promise(r=>arrived=r);release={promise:new Promise(r=>finish=r),arrived};
      const job=active.open();
      await Promise.race([received,job.then(()=>{throw Error('authorized before held response');})]);
      // The persisted rows cannot authorize reads before the transport is released.
      check(!active.ready(),'must be closed during authorization');
      let blocked=false;try{active.get('000000000000000000000000000003e8');}catch{blocked=true;}
      check(blocked,'private data before authorization');finish();release=null;
      await job;info=active.stats();check(info.unchanged===1,'unchanged restore');
      if(name==='persistedDeltaUnchanged')check(active.get('000000000000000000000000000003e8').card.userRating===10,'delta survived browser restart');
     }else if(name==='delta10'){
      const old=active.get('000000000000000000000000000003e8'),stable=active.get('000000000000000000000000000003fc');
      await active.sync();info=active.stats();check(info.delta===1,'delta packet');
      check(active.get(old.id)!==old&&active.get(old.id).card.userRating===10&&active.get(stable.id)===stable,'changed/stable identity');
     }else if(name==='prefix'){
      const reader=U.createPartialReader({getSession:()=>session,storage,transport:async(req,{signal})=>{const response=await fetch('/partial',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(req),signal});return response.json();}});
      const revision=active.revision(),p=await reader.latest('library:'+header.libraries[0].id,revision);
      const shelf=V.partialShelf({kind:'startup',server:session.server,profile:session.profile,revision,malAccount:42,reconciliationPending:false,metadata:header},p,header.libraries[0].id,10);
      check(shelf?.items.length===10&&!shelf.hasMore,'bounded proof');reader.invalidate();
     }else if(name==='denied'){
      active=newStore();let denied=false;try{await active.open();}catch(e){denied=/403/.test(e.message);}
      check(denied&&!active.ready(),'persisted access denied');
     }else throw Error('unknown phase');
     const ended=performance.now();await new Promise(r=>setTimeout(r,0));await new Promise(r=>setTimeout(r,0));
     const tasks=longTasks.filter(e=>e.start<ended&&e.start+e.duration>started);
     return {ms:Math.round((ended-started)*100)/100,longTasks:{count:tasks.length,maxMs:Math.round(Math.max(0,...tasks.map(e=>e.duration))*100)/100},phasesMs:Object.fromEntries(Object.entries(phases).map(([k,v])=>[k,Math.round(v*100)/100])),storageCalls:{...storageCalls},sharedReads:Object.fromEntries(Object.keys(sharedReads).map(k=>[k,sharedReads[k]-readBefore[k]])),rowPuts:rowPuts-putsBefore,cycleRowPuts:rowPuts-cycleStartPuts,cycleStorageCalls:{...cycleCalls},cycleElapsedMs:Math.round((performance.now()-cycleStart)*100)/100,persistenceMs:Object.fromEntries(Object.entries(persistence).map(([k,v])=>[k,Math.round(v*100)/100])),heapUsedMiB:performance.memory?Math.round(performance.memory.usedJSHeapSize/1048576*10)/10:null,stats:info};
    },
    memory:()=>({heapUsedMiB:performance.memory?Math.round(performance.memory.usedJSHeapSize/1048576*10)/10:null,storageEstimate:typeof navigator.storage?.estimate==='function'?navigator.storage.estimate():null})
   };
  },{session,header,pointMode});
 }
 async function measure(name){
  const at=requests.length,r=await page.evaluate(name=>window.bench.phase(name),name);
  const traffic=requests.slice(at);result.scenarios[name]={...r,requests:traffic.length,wireBytes:traffic.reduce((s,x)=>s+x.bytes,0),packets:traffic.map(x=>x.kind)};
  assert.deepEqual(await page.evaluate(()=>window.benchErrors),[]);
  assert.equal(errors.length,0);if(badRequest)throw badRequest;
  return result.scenarios[name];
 }
 async function close(){if(context){await context.close();context=null;}}
 async function memory(name){const prior=await page.evaluate(async()=>{const m=window.bench.memory();return {...m,storageEstimate:await m.storageEstimate};});const cdp=await context.newCDPSession(page);try{await cdp.send('HeapProfiler.collectGarbage');const usage=await cdp.send('Runtime.getHeapUsage');result.memory[name]={...prior,afterGcMiB:Math.round(usage.usedSize/1048576*10)/10};}finally{await cdp.detach();}}
 try{
  await launch();await memory('empty');
  // F.3b.7c uses the actual IndexedDB implementation, not a mock. Exercise
  // both the exclusive fast path and shared metadata owned by two profiles.
  if(!referencePath&&!pointMode&&!insecure){
   result.exclusiveFull=await page.evaluate(async({session,header})=>{
    const U=window.MisioFlixUnited,dbName='mf-f3b7c-exclusive',disk=U.indexedDBStorage({dbName});
    const key=session.server+':'+session.profile,other='0000000000000000000000000000abcd',otherKey=session.server+':'+other;
    const id=n=>n.toString(16).padStart(32,'0'),lib=header.libraries[0].id;
    const rows=Array.from({length:256},(_,i)=>({id:id(1000+i),type:'Movie',title:'Title '+i,library_ids:[lib],card:{id:id(1000+i),type:'Movie',title:'Title '+i},watch_status:'unwatched'}));
    async function full(profile,list){
     const headerJson=JSON.stringify({...header,profile}),changed=await Promise.all(list.map(async row=>{const json=JSON.stringify(row);return {id:row.id,json,hash:await U.digest(json)};}));
     const revision=await U.digest(U.manifest(await U.digest(headerJson),new Map(changed.map(e=>[e.id,e]))));
     return {schemaVersion:1,mode:'full',baseRevision:null,headerJson,revision,count:changed.length,changed,removed:[]};
    }
    const a=await full(session.profile,rows),b=await full(session.profile,rows.slice(1).map((r,i)=>i===0?{...r,title:'Changed'}:r)),c=await full(other,rows);
    const calls={sharedGet:0,indexCount:0,oldRows:0},get=IDBObjectStore.prototype.get,getAll=IDBObjectStore.prototype.getAll,count=IDBIndex.prototype.count;
    IDBObjectStore.prototype.get=function(...args){if(this.transaction.db.name===dbName&&this.name==='shared')calls.sharedGet++;return get.apply(this,args);};
    IDBObjectStore.prototype.getAll=function(...args){if(this.transaction.db.name===dbName&&this.name==='rows')calls.oldRows++;return getAll.apply(this,args);};
    IDBIndex.prototype.count=function(...args){if(this.objectStore.transaction.db.name===dbName&&this.name==='byShared')calls.indexCount++;return count.apply(this,args);};
    const reset=()=>{for(const k of Object.keys(calls))calls[k]=0;};
    const check=async(k,p,profile)=>{const actual=await disk.read(k),decoded=await U.decode(actual,null,{server:session.server,profile});if(decoded.revision!==p.revision||decoded.entries.size!==p.count)throw Error('wrong durable revision');for(const e of p.changed)if(decoded.entries.get(e.id)?.json!==e.json)throw Error('canonical bytes changed');};
    try{
     await disk.clear();let at=performance.now();await disk.write(key,a,1000000);const cold=(performance.now()-at)/1000,coldCalls={...calls};
     reset();at=performance.now();await disk.write(key,b,1000000);const replacement=(performance.now()-at)/1000,replacementCalls={...calls};
     await check(key,b,session.profile);if((await disk.read(key)).changed.some(e=>e.id===rows[0].id))throw Error('removed row retained');
     await disk.write(otherKey,c,1000000);reset();at=performance.now();await disk.write(key,a,1000000);const multi=(performance.now()-at)/1000,multiCalls={...calls};
     await check(key,a,session.profile);await check(otherKey,c,other);
     await disk.remove(key);await check(otherKey,c,other);
     return {cold,replacement,multi,coldCalls,replacementCalls,multiCalls};
    }finally{IDBObjectStore.prototype.get=get;IDBObjectStore.prototype.getAll=getAll;IDBIndex.prototype.count=count;await disk.clear();}
   },{session,header});
   assert.deepEqual(result.exclusiveFull.coldCalls,{sharedGet:0,indexCount:0,oldRows:0});
   assert.deepEqual(result.exclusiveFull.replacementCalls,{sharedGet:0,indexCount:0,oldRows:0});
   assert.ok(result.exclusiveFull.multiCalls.indexCount>0&&result.exclusiveFull.multiCalls.oldRows>0);
   console.log('MF_IDB_EXCLUSIVE '+JSON.stringify(result.exclusiveFull));
  }
  const cold=await measure('coldFull');assert.equal(cold.requests,1);assert.equal(cold.stats.rows,n);
  const flushed=await measure('flushFull');assert.equal(flushed.cycleStorageCalls.write,1);assert.equal(flushed.cycleRowPuts,n);
  // Persist completion is measured on its own; phases may start before flush.
  await memory('fullSaved');await measure('firstShelf');
  assert.equal((await measure('warmRam')).requests,0);
  assert.equal((await measure('prefix')).requests,1);assert.equal(result.scenarios.prefix.storageCalls.read||0,0);
  await close();await launch();
  const restored=await measure('persistedUnchanged');assert.equal(restored.requests,1);assert.equal(restored.storageCalls.read,1);assert.deepEqual(restored.packets,['unchanged']);assert.equal(restored.stats.rows,n);
  if(pointMode)assert.equal(restored.sharedReads.get,n);else{assert.equal(restored.sharedReads.getAllKeys,1);assert.equal(restored.sharedReads.get+restored.sharedReads.getAll,Math.ceil(n/256));}
  await memory('restored');
  if(insecure)await measure('shaCorpus');
  revision=after.revision;const delta=await measure('delta10');assert.equal(delta.requests,1);assert.deepEqual(delta.packets,['delta']);
  const deltaFlush=await measure('flushDelta');assert.equal(deltaFlush.cycleStorageCalls.writeDelta,1);assert.equal(deltaFlush.cycleStorageCalls.write||0,0);assert.equal(deltaFlush.cycleRowPuts,10,'physical row puts must be exactly the changed rows');
  await memory('deltaSaved');await close();await launch();
  const reloaded=await measure('persistedDeltaUnchanged');assert.deepEqual(reloaded.packets,['after']);assert.equal(reloaded.stats.rows,n);
  denied=true;await close();await launch();assert.deepEqual((await measure('denied')).packets,['denied']);
  return result;
 }finally{await close();await new Promise(resolve=>server.close(resolve));fs.rmSync(dir,{recursive:true,force:true});}
}
(async()=>{console.log(JSON.stringify({kind:'chromium-real-indexeddb-synthetic-http',sizes:counts,processRestarts:true,runs:1,network:'loopback only',homeUI:false}));for(const n of counts)console.log('MF_BROWSER_BENCH '+JSON.stringify(await run(n)));if(compare)console.log('MF_BROWSER_BENCH '+JSON.stringify(await run(Math.max(...counts),true)));if(process.env.MF_BENCH_REFERENCE_CATALOG)console.log('MF_BROWSER_BENCH '+JSON.stringify(await run(Math.max(...counts),false,process.env.MF_BENCH_REFERENCE_CATALOG)));if(httpCompare){console.log('MF_BROWSER_BENCH '+JSON.stringify(await run(Math.max(...counts),false,null,true)));if(process.env.MF_BENCH_REFERENCE_CATALOG)console.log('MF_BROWSER_BENCH '+JSON.stringify(await run(Math.max(...counts),false,process.env.MF_BENCH_REFERENCE_CATALOG,true)));}})().catch(error=>{console.error(error);process.exitCode=1;});
