'use strict';
const assert=require('node:assert/strict');
const {execFileSync}=require('node:child_process');
const fs=require('node:fs');
const http=require('node:http');
const {chromium}=require('playwright');
const path='src/Jellyfin.Plugin.MisioFlix/Web/united-catalog.js';
const baseline='368a194f74fa792cea4ff9bb551a48d507b85681';
const old=execFileSync('git',['show',baseline+':'+path],{encoding:'utf8'});
const current=fs.readFileSync(path,'utf8');
let posterRequests=0;
const server=http.createServer((req,res)=>{
 if(req.url.startsWith('/Items/')){
  posterRequests++;res.setHeader('content-type','image/svg+xml');res.setHeader('cache-control','no-store');
  setTimeout(()=>res.end('<svg xmlns="http://www.w3.org/2000/svg" width="320" height="480"><rect width="320" height="480" fill="#426e90"/></svg>'),60);return;
 }
 res.setHeader('content-type','text/html');res.end('<!doctype html><title>United clean test</title>');
});
(async()=>{
 await new Promise(resolve=>server.listen(0,'0.0.0.0',resolve));
 // Non-loopback hostname avoids the secure context and tests the actual HTTP SHA path.
 const browser=await chromium.launch({headless:true,args:['--host-resolver-rules=MAP mf-clean.test 127.0.0.1','--no-proxy-server']});
 try{
  const page=await browser.newPage({viewport:{width:390,height:844}});
  await page.goto('http://mf-clean.test:'+server.address().port);
  await page.addScriptTag({content:old+'\nwindow.BeforeUnited=window.MisioFlixUnited;'});
  const preceding=execFileSync('git',['show','fd2b9bb2ea76737a770d6e74b206e4a634b1ff8d:'+path],{encoding:'utf8'});
  await page.addScriptTag({content:preceding+'\nwindow.PrecedingUnited=window.MisioFlixUnited;'});
  const beforeWarm=execFileSync('git',['show','032731fd0aa442707ea3d7ff443698031d6df1d2:'+path],{encoding:'utf8'});
  await page.addScriptTag({content:beforeWarm+'\nwindow.BeforeWarmUnited=window.MisioFlixUnited;'});
  await page.addScriptTag({content:current});
  const viewsPath='src/Jellyfin.Plugin.MisioFlix/Web/united-views.js';
  const beforeViews=execFileSync('git',['show',baseline+':'+viewsPath],{encoding:'utf8'});
  await page.addScriptTag({content:beforeViews+'\nwindow.BeforeUnitedViews=window.MisioFlixUnitedViews;'});
  await page.addScriptTag({content:fs.readFileSync(viewsPath,'utf8')});
  const result=await page.evaluate(async()=>{
   const U=window.MisioFlixUnited,B=window.BeforeUnited;
   const check=(v,m)=>{if(!v)throw Error(m)};
   const id=n=>n.toString(16).padStart(32,'0');
   const scope={server:id(1),profile:id(2)},other={server:id(1),profile:id(3)};
   const lib=id(4),key=scope.server+':'+scope.profile,otherKey=other.server+':'+other.profile;
   const n=12000;
   function packet(s,privateValue,offset=0,count=n){
    const headerJson=JSON.stringify({schemaVersion:1,server:s.server,profile:s.profile,libraries:[{id:lib,name:'Filmy',category:'movies'}],coverage:['media'],malAccount:0,languageRevision:'r'});
    const changed=Array.from({length:count},(_,i)=>{
     const k=id(i+100+offset),row={id:k,type:'Movie',nativeType:'Movie',title:'Tytuł Żółć '+(i+offset),year:2025,library_ids:[lib],shelf_ids:[lib],genres:['Drama','Akcja'],date_added:'2025-01-01',rating:privateValue,card:{id:k,type:'Movie',title:'Film '+(i+offset),anime:false},plot:'Opis '+('x'.repeat(220)),facts:{id:k,type:'Movie',rating:privateValue},watch:{status:i%2?'started':'unwatched'},history:{id:k,type:'Movie',name:'Film '+i,lastPlayed:new Date(1760000000000-i*60000).toISOString()}};
     const json=JSON.stringify(row);return {id:k,json,hash:B.sha256(json)};
    });
    const revision=B.sha256(B.manifest(B.sha256(headerJson),new Map(changed.map(r=>[r.id,r]))));
    return {schemaVersion:1,mode:'full',baseRevision:null,revision,headerJson,count:changed.length,changed,removed:[]};
   }
   for(const t of ['', 'abc','Żółć 日本語 😀',...Array.from({length:140},(_,i)=>'z'.repeat(i)), 'ż'.repeat(5461),'😀'.repeat(3000),'a'.repeat(120000)])check(B.sha256(t)===U.sha256(t),'SHA-256 mismatch');
   const a=packet(scope,7),b=packet(other,9,6000,8000);
   // Direct predecessor comparison, interleaved on the same packet/runner.
   const P=window.PrecedingUnited,decodeTimes={before:[],after:[]};
   for(const api of [P,U])await api.decode(a,null,scope);
   for(let round=0;round<3;round++){
    for(const api of round%2?[U,P]:[P,U]){
     const at=performance.now(),value=await api.decode(a,null,scope),seconds=(performance.now()-at)/1000;
     check(value.revision===a.revision&&value.entries.size===n,'direct decode mismatch');
     decodeTimes[api===P?'before':'after'].push(seconds);
    }
   }
   const median=xs=>[...xs].sort((a,b)=>a-b)[1];
   const decodeComparison={rows:n,...decodeTimes,beforeMedian:median(decodeTimes.before),afterMedian:median(decodeTimes.after)};

   // A truly newly created database needs no snapshot transaction to send
   // the first full request. Once written, the normal revision path remains.
   const cold=U.indexedDBStorage({dbName:'mf-clean-new-db'}),originalTransaction=IDBDatabase.prototype.transaction;
   let coldReads=0;IDBDatabase.prototype.transaction=function(names,mode,...args){if(this.name==='mf-clean-new-db'&&mode==='readonly')coldReads++;return originalTransaction.call(this,names,mode,...args);};
   try{
    await cold.prepare();let hint='unset';check(await cold.readStartup(key,value=>hint=value)===null&&hint===null&&coldReads===0,'new database executed redundant revision read');
    const small=packet(scope,7,0,3);await cold.write(key,small,100000);
    check(await cold.readRevision(key)===small.revision&&coldReads===1,'existing snapshot hint lost');
    const reopened=U.indexedDBStorage({dbName:'mf-clean-new-db'});let warmHint=null;const raw=await reopened.readStartup(key,value=>warmHint=value);check(warmHint===small.revision&&raw.revision===small.revision&&coldReads===2,'reopen must use one transaction');
   }finally{IDBDatabase.prototype.transaction=originalTransaction;}
   const name='mf-clean-comparison',storage=B.indexedDBStorage({dbName:name});
   await storage.write(key,a,20000000);
   await storage.write(otherKey,b,15000000);
   const next=U.indexedDBStorage({dbName:name});
   async function run(store,api){
    const at=performance.now(),raw=await store.read(key),read=(performance.now()-at)/1000;
    const t=performance.now(),decoded=await api.decode(raw,null,scope),decode=(performance.now()-t)/1000;
    check(raw.changed.length===a.changed.length&&raw.headerJson===a.headerJson&&raw.revision===a.revision,'packet mismatch');
    check(raw.changed.every((r,i)=>r.id===a.changed[i].id&&r.hash===a.changed[i].hash&&r.json===a.changed[i].json),'wire bytes changed');
    check(decoded.entries.size===n&&[...decoded.entries.values()].every(r=>r.row.rating===7&&Object.isFrozen(r.row)&&Object.isFrozen(r.row.card)),'private rows/freeze mismatch');
    return {read,decode,total:read+decode};
   }
   const first=await run(storage,B),second=await run(next,U),third=await run(next,U),fourth=await run(storage,B);
   // Controlled transport latency models the existing authenticated
   // endpoint; this is a dependency benchmark, not live Jellyfin timing.
   const delayed=ms=>new Promise(r=>setTimeout(r,ms));
   const latency=400;
   async function reopen(api,store){
    let requests=0,sentAt=0;const at=performance.now();
    const u=api.create({getSession:()=>({...scope,session:'fixture'}),storage:store,transport:async req=>{
     requests++;sentAt=(performance.now()-at)/1000;check(req.revision===a.revision,'wrong revision');
     await delayed(latency);return {schemaVersion:1,mode:'unchanged',baseRevision:a.revision,revision:a.revision,headerJson:'',count:n,changed:[],removed:[]};
    }});
    const pending=u.open();check(!u.ready(),'early publication');await pending;
    check(u.ready()&&u.get(a.changed[0].id).rating===7&&requests===1,'reopen mismatch');
    return {sentAt,total:(performance.now()-at)/1000,requests};
   }
   const serialStorage={...next};delete serialStorage.readRevision;delete serialStorage.readStartup;
   const sequential=await reopen(U,serialStorage),parallel=await reopen(U,next);
   // Snapshot and optional local order indexes come from one consistent transaction.
   const savedIndex=[{key:'fixture',version:'1',ids:a.changed.slice(0,20).map(x=>x.id),random:true}];
   await next.writeViews(key,a.revision,savedIndex);
   const rawWithViews=await next.read(key,true);check(JSON.stringify(rawWithViews.localViewIndexes)===JSON.stringify(savedIndex),'snapshot view indexes missing');
   check(!Object.prototype.hasOwnProperty.call(await next.read(key),'localViewIndexes'),'ordinary read copied optional indexes');
   let extraViewReads=0;const sameTransaction={...next,readViews:async()=>{extraViewReads++;throw Error('redundant view transaction');}};
   await reopen(U,sameTransaction);check(extraViewReads===0,'extra view read on warm startup');
   // Same database, same saved generation and network delay, interleaved arms.
   const W=window.BeforeWarmUnited,warmOld=W.indexedDBStorage({dbName:name});
   const warmComparison={before:[],after:[],viewTransactions:[]};
   const originalTx=IDBDatabase.prototype.transaction;
   let capture=null;
   IDBDatabase.prototype.transaction=function(names,mode,...args){
    const tx=originalTx.call(this,names,mode,...args);
    if(this.name===name&&capture)capture.push({mode,stores:[...tx.objectStoreNames]});
    return tx;
   };
   try{
    capture=[];check(await next.writeViews(key,a.revision,savedIndex)===true,'saved order write failed');
    check(JSON.stringify(await next.readViews(key,a.revision))===JSON.stringify(savedIndex),'saved order read failed');
    check(await next.writeViews(key,'0'.repeat(64),[])===false,'stale view write accepted');
    check(JSON.stringify(await next.readViews(key,a.revision))===JSON.stringify(savedIndex),'stale write changed indexes');
    warmComparison.viewTransactions=capture;
    check(capture.length===4&&capture.every(x=>x.stores.length===1&&x.stores[0]==='snapshots'),'view operation locked unrelated stores');
    for(let i=0;i<3;i++){
     for(const [label,api,store] of (i%2?[['after',U,next],['before',W,warmOld]]:[['before',W,warmOld],['after',U,next]])){
      capture=[];const m=await reopen(api,store);
      warmComparison[label].push({...m,transactions:capture.filter(x=>x.mode==='readonly').length});
      check(capture.filter(x=>x.mode==='readonly').length===(label==='before'?3:1),'unexpected startup read transaction count');
     }
    }
   }finally{IDBDatabase.prototype.transaction=originalTx;}
   warmComparison.beforeMedian=median(warmComparison.before.map(x=>x.total));
   warmComparison.afterMedian=median(warmComparison.after.map(x=>x.total));
   // Compare on one genuinely authorized 12k-record in-memory store.
   const local=U.create({getSession:()=>({...scope,session:'scoped-fixture'}),transport:async()=>a});
   await local.open();
   const oldViews=window.BeforeUnitedViews.create(local),newViews=window.MisioFlixUnitedViews.create(local);
   const ids=a.changed.slice(0,80).map(r=>r.id),requested=new Set(ids);
   let t=performance.now();
   const fullFacts=oldViews.read('/home/carousel-facts'),oldMap=new Map(fullFacts.items.map(x=>[x.id,x]));
   const oldFacts=ids.map(k=>oldMap.get(k)),factsBefore=(performance.now()-t)/1000;
   t=performance.now();const lazy=newViews.carouselFacts(),newFacts=ids.map(k=>lazy.byId.get(k)),factsAfter=(performance.now()-t)/1000;
   check(JSON.stringify(oldFacts)===JSON.stringify(newFacts),'scoped facts mismatch');
   t=performance.now();const oldHistory=oldViews.read('/home/history-index').filter(x=>requested.has(x.id)),historyBefore=(performance.now()-t)/1000;
   t=performance.now();const newHistory=newViews.historyFor(ids),historyAfter=(performance.now()-t)/1000;
   check(JSON.stringify(oldHistory)===JSON.stringify(newHistory),'scoped history mismatch');
   t=performance.now();const oldWatch=oldViews.read('/home/recommendation-watch-status?ids='+ids.join(',')),watchBefore=(performance.now()-t)/1000;
   t=performance.now();const newWatch=newViews.read('/home/recommendation-watch-status?ids='+ids.join(',')),watchAfter=(performance.now()-t)/1000;
   check(JSON.stringify(oldWatch)===JSON.stringify(newWatch),'scoped watch mismatch');
   const scoped={selected:ids.length,facts:{before:factsBefore,after:factsAfter},history:{before:historyBefore,after:historyAfter},watch:{before:watchBefore,after:watchAfter}};
   // Actual IndexedDB transaction: a one-record private update must not
   // write the shared technical record or other user's rows.
   const k=a.changed[0].id,oldRow=JSON.parse(a.changed[0].json),row={...oldRow,rating:6};
   const json=JSON.stringify(row),replacement={id:k,json,hash:U.sha256(json)};
   const entries=new Map(a.changed.map(r=>[r.id,r]));entries.set(k,replacement);
   const rev=U.sha256(U.manifest(U.sha256(a.headerJson),entries));
   const delta={schemaVersion:1,mode:'delta',baseRevision:a.revision,revision:rev,headerJson:a.headerJson,count:n,changed:[replacement],removed:[]};
   const full={...a,revision:rev,changed:[...entries.values()]};
   const operations=[],put=IDBObjectStore.prototype.put,del=IDBObjectStore.prototype.delete;
   IDBObjectStore.prototype.put=function(value,...args){operations.push({op:'put',store:this.name});return put.call(this,value,...args);};
   IDBObjectStore.prototype.delete=function(value){operations.push({op:'delete',store:this.name});return del.call(this,value);};
   let deltaSeconds;
   try{t=performance.now();await next.writeDelta(key,a.revision,delta,20000000,()=>full);deltaSeconds=(performance.now()-t)/1000;}
   finally{IDBObjectStore.prototype.put=put;IDBObjectStore.prototype.delete=del;}
   check(operations.filter(x=>x.op==='put'&&x.store==='rows').length===1,'private delta rewrote rows');
   check(!operations.some(x=>x.store==='shared'),'private delta touched shared metadata');
   const deltaRead=await next.read(key);check(deltaRead.revision===rev&&deltaRead.headerJson===a.headerJson&&deltaRead.changed.find(x=>x.id===k).json===json,'disk delta mismatch');
   const incremental={seconds:deltaSeconds,rows:n,changed:1,operations};
   const privatePacket=await next.read(otherKey),privateData=await U.decode(privatePacket,null,other);
   check(privateData.entries.size===8000&&[...privateData.entries.values()].every(r=>r.row.rating===9),'profile mix');
   let failed=false;try{await U.decode(privatePacket,null,scope)}catch{failed=true}check(failed,'wrong profile accepted');
   // A damaged record must not become a successful partial read.
   const db=await new Promise((resolve,reject)=>{const r=indexedDB.open(name,1);r.onsuccess=()=>resolve(r.result);r.onerror=()=>reject(r.error);});
   await new Promise((resolve,reject)=>{const t=db.transaction(['rows','shared'],'readwrite'),rows=t.objectStore('rows'),shared=t.objectStore('shared'),r=rows.get([key,a.changed[0].id]);r.onsuccess=()=>shared.delete(r.result.sharedKey);t.oncomplete=resolve;t.onerror=()=>reject(t.error);});
   db.close();failed=false;try{await next.read(key)}catch{failed=true}check(failed,'missing shared data accepted');
   return {rows:n,otherRows:8000,decodeComparison,warmComparison,secureContext:isSecureContext,webCrypto:!!crypto.subtle,before:[first,fourth],after:[second,third],reopen:{latency:latency/1000,sequential,parallel},scoped,incremental};
  });
  assert.equal(result.secureContext,false);
  assert.equal(result.webCrypto,false);
  console.log('MF_CLEAN_IDB '+JSON.stringify(result));
  console.log('MF_CLEAN_DECODE '+JSON.stringify(result.decodeComparison));
  console.log('MF_CLEAN_WARM_COMPARISON '+JSON.stringify(result.warmComparison));
  // Test actual application pool and handoff functions in Chromium. A
  // deterministic transport isolates rendering from NAS/network variability.
  const home=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
  const pick=(a,b)=>{const i=home.indexOf(a),j=home.indexOf(b,i+1);assert(i>=0&&j>i);return home.slice(i,j);};
  const pool=pick('  // Shared primary-image pool','  function ensureHomeCollectionPreviewObserver(){');
  await page.addScriptTag({content:`(()=>{let owner='fixture',identity='server:user:fixture';const registryIdentity=()=>identity,currentToken=()=>owner;
    ${pool}
    window.posterFixture={trackPoster,takeSharedPoster,sharedPosterStats,clearSharedPosters,setIdentity:x=>identity=x,
      finish:(rows,preserve=true)=>{for(const row of rows)row.section.remove();if(preserve)for(const row of rows)shareDiscardedPosters(row.section);}};
  })();`});
  const countsBefore=posterRequests;
  const handoffResult=await page.evaluate(async()=>{
    const api=window.posterFixture,check=(v,m)=>{if(!v)throw Error(m)};
    const delay=ms=>new Promise(r=>setTimeout(r,ms));
    const url=i=>'/Items/'+String(i).padStart(32,'0')+'/Images/Primary?maxHeight=480&quality=84';
    const make=(base,reuse)=>{const section=document.createElement('section'),images=[];
      for(let i=0;i<10;i++){const src=url(base+i);const img=(reuse&&api.takeSharedPoster(src))||document.createElement('img');img.className='mf-home-cover';img.width=64;img.height=96;if(!img.src)img.src=src;api.trackPoster(img,src);section.appendChild(img);images.push(img);}
      document.body.appendChild(section);return {section,images};};
    const decoded=async row=>{await Promise.all(row.images.map(img=>img.decode()));await new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r)));};
    // Retained poster reuse on card replacement, with actual delayed HTTP images.
    let at=performance.now();await delay(400);let row=make(100,false);const baseTiles=(performance.now()-at)/1000;await decoded(row);const basePosters=(performance.now()-at)/1000;row.section.remove();api.clearSharedPosters();
    at=performance.now();const canonical=delay(400);await delay(80);row=make(200,false);const earlyTiles=(performance.now()-at)/1000;await decoded(row);const earlyPosters=(performance.now()-at)/1000;await canonical;
    const prior=row.images.slice();const handoffAt=performance.now();api.finish([row]);const next=make(200,true);await decoded(next);
    const reused=next.images.filter((img,i)=>img===prior[i]).length;check(reused===10,'poster nodes were recreated');const transfer=(performance.now()-handoffAt)/1000;
    next.section.remove();api.clearSharedPosters();
    // Discard without offering images; account change flushes the pool.
    const rejected=make(300,false);await decoded(rejected);api.finish([rejected],false);check(api.sharedPosterStats().size===0,'cancelled page offered posters');
    const changed=make(400,false);await decoded(changed);api.finish([changed]);api.setIdentity('server:other:fixture');check(!api.takeSharedPoster(url(400)),'other user reused a poster');
    return {baseTiles,basePosters,earlyTiles,earlyPosters,transfer,reused};
  });
  assert.equal(posterRequests-countsBefore,40,'canonical transfer should not cause extra HTTP requests');
  console.log('MF_CLEAN_POSTER_HANDOFF '+JSON.stringify({...handoffResult,requests:posterRequests-countsBefore,controlledCanonicalSeconds:0.4,controlledPageSeconds:0.08,controlledPosterSeconds:0.06}));
 }finally{await browser.close();server.close();}
})().catch(error=>{console.error(error);server.close();process.exitCode=1;});
