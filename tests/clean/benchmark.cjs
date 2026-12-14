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
const server=http.createServer((req,res)=>{res.setHeader('content-type','text/html');res.end('<!doctype html><title>United clean test</title>');});
(async()=>{
 await new Promise(resolve=>server.listen(0,'0.0.0.0',resolve));
 // Non-loopback hostname avoids the secure context and tests the actual HTTP SHA path.
 const browser=await chromium.launch({headless:true,args:['--host-resolver-rules=MAP mf-clean.test 127.0.0.1','--no-proxy-server']});
 try{
  const page=await browser.newPage({viewport:{width:390,height:844}});
  await page.goto('http://mf-clean.test:'+server.address().port);
  await page.addScriptTag({content:old+'\nwindow.BeforeUnited=window.MisioFlixUnited;'});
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
   const serialStorage={...next};delete serialStorage.readRevision;
   const sequential=await reopen(U,serialStorage),parallel=await reopen(U,next);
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
   const privatePacket=await next.read(otherKey),privateData=await U.decode(privatePacket,null,other);
   check(privateData.entries.size===8000&&[...privateData.entries.values()].every(r=>r.row.rating===9),'profile mix');
   let failed=false;try{await U.decode(privatePacket,null,scope)}catch{failed=true}check(failed,'wrong profile accepted');
   // A damaged record must not become a successful partial read.
   const db=await new Promise((resolve,reject)=>{const r=indexedDB.open(name,1);r.onsuccess=()=>resolve(r.result);r.onerror=()=>reject(r.error);});
   await new Promise((resolve,reject)=>{const t=db.transaction(['rows','shared'],'readwrite'),rows=t.objectStore('rows'),shared=t.objectStore('shared'),r=rows.get([key,a.changed[0].id]);r.onsuccess=()=>shared.delete(r.result.sharedKey);t.oncomplete=resolve;t.onerror=()=>reject(t.error);});
   db.close();failed=false;try{await next.read(key)}catch{failed=true}check(failed,'missing shared data accepted');
   return {rows:n,otherRows:8000,secureContext:isSecureContext,webCrypto:!!crypto.subtle,before:[first,fourth],after:[second,third],reopen:{latency:latency/1000,sequential,parallel},scoped};
  });
  assert.equal(result.secureContext,false);
  assert.equal(result.webCrypto,false);
  console.log('MF_CLEAN_IDB '+JSON.stringify(result));
 }finally{await browser.close();server.close();}
})().catch(error=>{console.error(error);server.close();process.exitCode=1;});
