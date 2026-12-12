"use strict";
const {test}=require('node:test');const assert=require('node:assert/strict');
const U=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-catalog.js');
const {splitDiskObject,joinDiskObject,splitDiskHeader,joinDiskHeader}=U.diskCodec;
const id=n=>n.toString(16).padStart(32,'0');
const S=id(901),A=id(902),B=id(903),L=id(904),I=id(1000),J=id(1001);
const row=(rating=1,item=I)=>({id:item,type:'Movie',title:'Zażółć, "gęślą" 🐈',library_ids:[L],rating,watch_status:rating>5?'watched':'unwatched',flags:{id:item,pl:'both'},card:{id:item,type:'Movie',title:'Zażółć',description:'Wspólne {dane}',userRating:rating},facts:{id:item,type:'Movie',title:'Zażółć',community_rating:8.1,rating},cardVariants:{anime:{id:item,type:'Movie',title:'Anime',userRating:rating}}});
function header(profile,score=7){return {schemaVersion:1,server:S,profile,malAccount:42,languageRevision:'1',coverage:['media'],libraries:[{id:L,name:'Anime',category:'anime'}],mal:{account:42,complete:true,full:true,entries:{20:{score,status:'completed',episodes:12},21:{score:8,status:'watching'}},versions:{20:String(score),21:'8'}}};}
function snapshot(h,rows){const headerJson=JSON.stringify(h),entries=new Map(rows.map(r=>{const json=JSON.stringify(r);return [r.id,{id:r.id,hash:U.sha256(json),json}];}));return {headerJson,entries,revision:U.sha256(U.manifest(U.sha256(headerJson),entries))};}
function packet(s,base=null){return {schemaVersion:1,mode:base?'delta':'full',baseRevision:base?.revision||null,revision:s.revision,headerJson:s.headerJson,count:s.entries.size,changed:[...s.entries.values()].filter(e=>base?.entries.get(e.id)?.hash!==e.hash),removed:base?[...base.entries.keys()].filter(k=>!s.entries.has(k)):[]};}

test('Lossless row and nested metadata split; no private fields in the common data',()=>{
 const raw=JSON.stringify(row()).replace('Zażółć','Za\\u017cółć').replace('8.1','8.10');
 const a=splitDiskObject(raw,'row');assert.equal(joinDiskObject(JSON.parse(JSON.stringify(a.shared)),a.layout),raw);
 const common=JSON.stringify(splitDiskObject(JSON.stringify(row(1)),'row').shared),other=JSON.stringify(splitDiskObject(JSON.stringify(row(9)),'row').shared);
 assert.equal(common,other);for(const field of ['userRating','watch_status','library_ids','"rating"'])assert.ok(!common.includes(field),field);
 for(const source of ['{}','{ }','{ "id" : "1", "title": "a,\\\"[{}]", "card": {"title":"x", "userRating":2} }',JSON.stringify(row(9))]){
  const split=splitDiskObject(source,'row');assert.equal(joinDiskObject(split.shared,split.layout),source);
 }
});
test('MAL header roundtrip including removals and changed account',()=>{
 const before=JSON.stringify(header(A,7)),after=JSON.stringify(header(A,9));const a=splitDiskHeader(before),b=splitDiskHeader(after);
 assert.equal(joinDiskHeader(a.layout,a.parts),before);assert.equal(joinDiskHeader(b.layout,b.parts),after);
 assert.deepEqual([...b.parts.keys()].filter(k=>a.parts.get(k)!==b.parts.get(k)),['entries:20','versions:20']);
 const h=header(B);delete h.mal.entries[21];delete h.mal.versions[21];h.mal.account=77;h.malAccount=77;const text=JSON.stringify(h),c=splitDiskHeader(text);assert.equal(joinDiskHeader(c.layout,c.parts),text);assert.equal(c.parts.size,2);
});

// A deterministic request-queue/transaction simulation, not a browser engine.
// Exercises the actual production IndexedDB adapter: asynchronous requests,
// rollback, indexes, key ranges and transaction completion. This is a simulated
// IndexedDB environment, not a real browser.
function simulatedIDB(){
 const reads={count:0,sharedGet:0,point:[],all:[],keyRanges:[],bulkShared:[]};const dbs=new Map(),writes=[],clone=x=>x===undefined?undefined:structuredClone(x),keyOf=x=>JSON.stringify(x);
 const matches=(key,q)=>q?.range?(Array.isArray(key)?key[0]===q.lower[0]&&String(key[1])>=q.lower[1]&&String(key[1])<=q.upper[1]:typeof key==='string'&&key>=q.lower&&key<=q.upper):keyOf(key)===keyOf(q);
 function objectStore(t,name){
  const schema=t.db.schemas.get(name),data=t.data.get(name);
  function key(value){return Array.isArray(schema.keyPath)?schema.keyPath.map(k=>value[k]):value[schema.keyPath];}
  return {name,
   count:q=>t.queue(()=>q===undefined?data.size:[...data.values()].filter(x=>matches(x.key,q)).length),
   get:k=>{reads.point.push([name,clone(k)]);if(name==='shared')reads.sharedGet++;return t.queue(()=>clone(data.get(keyOf(k))?.value));},
   getAll:(q,count)=>{reads.all.push(name);return t.queue(()=>{const list=[...data.values()].filter(x=>q===undefined||matches(x.key,q)).sort((a,b)=>keyOf(a.key)<keyOf(b.key)?-1:keyOf(a.key)>keyOf(b.key)?1:0).slice(0,count);if(name==='shared')reads.bulkShared.push(list.map(x=>x.key));return list.map(x=>clone(x.value));});},
   getAllKeys:api.noBulk?undefined:(q,count)=>{reads.keyRanges.push([name,q,count]);return t.queue(()=>[...data.values()].filter(x=>q===undefined||matches(x.key,q)).sort((a,b)=>keyOf(a.key)<keyOf(b.key)?-1:keyOf(a.key)>keyOf(b.key)?1:0).slice(0,count).map(x=>clone(x.key)));},
   put:v=>{if(t.fail===name)throw Error('fixture write failed: '+name);return t.queue(()=>{if(api.failAfter?.name===name&&(api.failAfter.count--<=0))throw Error('fixture delayed write failed: '+name);const k=key(v);data.set(keyOf(k),{key:k,value:clone(v)});t.operations.push(['put',name,clone(k)]);return k;});},
   delete:q=>t.queue(()=>{for(const [k,v] of [...data])if(matches(v.key,q))data.delete(k);t.operations.push(['delete',name,clone(q)]);}),
   clear:()=>t.queue(()=>data.clear()),
   index:n=>{const path=schema.indexes.get(n);assert.ok(path);return {count:k=>{reads.count++;return t.queue(()=>[...data.values()].filter(x=>keyOf(x.value[path])===keyOf(k)).length);}};}
  };
 }
 const api={open(name,version){const req={};queueMicrotask(()=>{
  let db=dbs.get(name);if(!db){db={name,version,schemas:new Map(),data:new Map(),close(){},get objectStoreNames(){return {contains:k=>this.schemas.has(k)};},createObjectStore(k,opts){const schema={keyPath:opts.keyPath,indexes:new Map()};this.schemas.set(k,schema);this.data.set(k,new Map());return {createIndex:(n,path)=>schema.indexes.set(n,path)};}};
   db.transaction=(names,mode)=>{
    const t={db,mode,data:new Map([...db.data].map(([n,m])=>[n,new Map([...m].map(([k,v])=>[k,clone(v)]))])),operations:[],pending:[],aborted:false,finished:false,fail:api.fail,
     queue(fn){assert.ok(!this.aborted&&!this.finished,'transaction inactive');const r={};this.pending.push({fn,r});return r;},objectStore(n){assert.ok(names.includes(n));return objectStore(this,n);},abort(){if(this.finished||this.aborted)return;this.aborted=true;queueMicrotask(()=>this.onabort?.());}};
    function pump(){if(t.aborted)return;const next=t.pending.shift();if(next){try{next.r.result=next.fn();next.r.onsuccess?.();}catch(e){t.error=e;t.abort();}queueMicrotask(pump);return;}t.finished=true;if(mode==='readwrite'){db.data=t.data;writes.push(...t.operations);}t.oncomplete?.();}queueMicrotask(pump);return t;
   };dbs.set(name,db);req.result=db;req.onupgradeneeded?.();}
   else if(version<db.version){req.error=Error('VersionError');req.onerror?.();return;}req.result=db;req.onsuccess?.();
  });return req;}};
 return {api,dbs,writes,reads,range:{bound:(lower,upper)=>({range:true,lower,upper})},records:(name,store)=>[...(dbs.get(name)?.data.get(store)?.values()||[])].map(v=>v.value)};
}

test('Normalized IndexedDB adapter: shared references, delta, MAL, rollback, profile isolation, old store preservation',async()=>{
 const f=simulatedIDB();global.indexedDB=f.api;global.IDBKeyRange=f.range;
 const oldName='mf-united-v1';await new Promise(resolve=>{const r=indexedDB.open(oldName,2);r.onupgradeneeded=()=>r.result.createObjectStore('legacy',{keyPath:'key'});r.onsuccess=()=>{const t=r.result.transaction(['legacy'],'readwrite');t.objectStore('legacy').put({key:'old',data:'rollback'});t.oncomplete=resolve;};});
 const name='mf-united-database-v1',storage=U.indexedDBStorage({maxProfiles:2});const key=S+':'+A,other=S+':'+B;
 const a=snapshot(header(A),[row(),row(1,J)]),b=snapshot(header(B),[row(9),row(9,J)]),c=snapshot(header(A,9),[row(8),row(1,J)]);
 await storage.write(key,packet(a),2000);assert.equal(f.reads.count,0);assert.equal(f.reads.sharedGet,0);await storage.write(other,packet(b),2000);assert.equal(f.reads.count,2);assert.equal(f.reads.sharedGet,2);
 assert.equal(f.records(name,'shared').length,2);assert.ok(f.records(name,'shared').every(x=>x.refs===2));
 assert.equal(f.records(name,'rows').length,4);assert.equal(f.records(name,'malEntries').length,8);
 await U.decode(await storage.read(key),null,{server:S,profile:A});await U.decode(await storage.read(other),null,{server:S,profile:B});
 f.writes.length=0;await storage.writeDelta(key,a.revision,packet(c,a),2000,()=>packet(c));
 assert.equal(f.writes.filter(x=>x[0]==='put'&&x[1]==='rows').length,1);assert.equal(f.writes.filter(x=>x[0]==='put'&&x[1]==='shared').length,0);
 assert.equal(f.writes.filter(x=>x[0]==='put'&&x[1]==='malEntries').length,2);assert.equal((await storage.read(key)).revision,c.revision);
 const d=snapshot(header(A,4),[row(4)]);f.api.fail='rows';await assert.rejects(storage.writeDelta(key,c.revision,packet(d,c),1000,()=>packet(d)));f.api.fail=null;
 assert.equal((await storage.read(key)).revision,c.revision);assert.equal(f.records(name,'shared').length,2);
 await storage.writeDelta(key,a.revision,packet(d,a),1000,()=>packet(d));assert.equal((await storage.read(key)).revision,d.revision);
 assert.deepEqual(f.records(name,'shared').map(x=>x.refs).sort(),[1,2]);
 await storage.remove(key);assert.equal(await storage.read(key),null);assert.equal((await storage.read(other)).revision,b.revision);assert.ok(f.records(name,'shared').every(x=>x.refs===1));
 await storage.clear();assert.equal(f.records(name,'shared').length,0);assert.equal(f.records(oldName,'legacy')[0].data,'rollback');
 delete global.indexedDB;delete global.IDBKeyRange;
});

test('Header edit changes just one MAL entry and preserves the verified header',async()=>{
 const raw='{"coverage":["media"],"languageRevision":"1","libraries":[],"mal":{"entries":{"20":{"score":7},"21":{"score":8}},"versions":{"20":"old","21":"same"}},"malAccount":42,"profile":"'+A+'","schemaVersion":1,"server":"'+S+'"}';
 const edits=[{path:['mal','entries','20'],json:'{"score":9}'},{path:['mal','versions','20'],json:'"new"'}];
 const after=U.diskCodec.patchHeader(raw,edits);assert.equal(JSON.parse(after).mal.entries[20].score,9);assert.equal(JSON.parse(after).mal.entries[21].score,8);assert.equal(JSON.parse(after).mal.versions[21],'same');
});
test('Saved carousel membership survives reopening its exact authorized revision',async()=>{
 const f=simulatedIDB();global.indexedDB=f.api;global.IDBKeyRange=f.range;
 try{const storage=U.indexedDBStorage({maxProfiles:2}),key=S+':'+A,a=snapshot(header(A),[row(),row(1,J)]),b=snapshot(header(A),[row(8),row(1,J)]);await storage.write(key,packet(a),2000);
 const idx=[{key:'carousel:x',version:'config1',ids:[I],random:false}];assert.equal(await storage.writeViews(key,a.revision,idx),true);assert.deepEqual(await storage.readViews(key,a.revision),idx);assert.deepEqual(await storage.readViews(key,b.revision),[]);await storage.writeDelta(key,a.revision,packet(b,a),2000,()=>packet(b));assert.deepEqual(await storage.readViews(key,b.revision),[]);
 }finally{delete global.indexedDB;delete global.IDBKeyRange;}
});

test('Blocked IndexedDB open cannot leak a late connection or invalidate a new connection',async()=>{
 const requests=[];let closed=0,liveTransactions=0;
 function db(){return {objectStoreNames:{contains:()=>true},close(){closed++;},transaction(){liveTransactions++;const t={objectStore(){return {clear(){}};}};queueMicrotask(()=>t.oncomplete?.());return t;}};}
 global.indexedDB={open(){const req={};requests.push(req);return req;}};
 try{
  const storage=U.indexedDBStorage({dbName:'blocked-test'});
  const first=storage.clear();requests[0].onblocked();await assert.rejects(first,/IndexedDB blocked/);
  const second=storage.clear();requests[1].result=db();requests[1].onsuccess();await second;
  requests[0].result=db();requests[0].onsuccess();assert.equal(closed,1);
  await storage.clear();assert.equal(requests.length,2);assert.equal(liveTransactions,2);
  requests[1].result.onversionchange();assert.equal(closed,2);
  const third=storage.clear();requests[2].result=db();requests[2].onsuccess();await third;assert.equal(liveTransactions,3);
 }finally{delete global.indexedDB;}
});

// Wire indices are bound to the exact authorized rows and their stable ID order.
test('Server carousel bitmap, definition mismatch, expiry and scope guard',async()=>{
 const custom='custom:'+I,def={key:custom,ranges:{days:[1,3]}};
 const h={...header(A),carouselRules:{customCarousels:[def]},carouselIndex:{[custom]:'b1:AQ',['library:'+L]:[I,J]},carouselNextCheck:Date.now()+60000};
 const originalNow=Date.now;
 let current=snapshot(h,[row(1,J),row(1,I)]),session={server:S,profile:A,session:'fixture'};
 const store=U.create({getSession:()=>session,transport:async()=>packet(current)});
 await store.open();assert.deepEqual(store.materialized(custom,def),[I]);
 assert.deepEqual(store.materialized('library:'+L),[I,J]);
 assert.deepEqual(store.materialized(custom,{...def,name:'Nowa nazwa',sort:'latest',hidden:true}),[I]);
 assert.equal(store.materialized(custom,{...def,ranges:{days:[2,3]}}),null);
 try{Date.now=()=>h.carouselNextCheck;assert.equal(store.materialized(custom,def),null);assert.deepEqual(store.materialized('library:'+L),[I,J]);}finally{Date.now=originalNow;}
 const baseline=await U.decode(packet(current),null,session);
 const next=snapshot({...h,carouselIndex:{[custom]:'b1:AQ',['library:'+L]:[J]}},[row(1,J)]);
 const decoded=await U.decode(packet(next,current),baseline,session);assert.equal(decoded.entries.size,1);
 current=next;await store.sync();assert.deepEqual(store.materialized(custom,def),[J]);
 for(const invalid of ['b1:gA','b1:AAE','b1:AQ==',[id(9999)],[J,J]]){
  const bad=snapshot({...h,carouselIndex:{[custom]:invalid}},[row(1,J)]);
  await assert.rejects(U.decode(packet(bad),null,session),/Invalid United carousel member/);
 }
 session={...session,profile:B};assert.equal(store.ready(),false);assert.throws(()=>store.materialized(custom,def),/not authorized/);
});

// External view records have their own bounded, authenticated transport;
// a profile's full metadata header no longer carries membership lists.
function externalSnapshot(profile,rows,views,extra={}){
 const pairs=[...views].sort((a,b)=>a[0]<b[0]?-1:a[0]>b[0]?1:0);
 const carouselIndexHash=U.sha256(pairs.map(([k,v])=>U.sha256(k)+':'+U.sha256(v)+'\n').join(''));
 return {...snapshot({...header(profile),...extra,carouselIndexHash},rows),views:new Map(pairs)};
}
function externalPacket(s,base=null){
 if(base?.revision===s.revision)return {...packet(s,base),mode:'unchanged',headerJson:'',changed:[],removed:[]};
 return {...packet(s,base),carouselViews:[...s.views].filter(([k,v])=>base?.views.get(k)!==v).map(([key,membersJson])=>({key,membersJson})),removedCarouselViews:base?[...base.views.keys()].filter(k=>!s.views.has(k)):[]};
}
test('External carousel transport authenticates membership, updates only changed views and persists per profile',async()=>{
 const f=simulatedIDB();global.indexedDB=f.api;global.IDBKeyRange=f.range;
 try{
  const name='mf-united-database-v1',storage=U.indexedDBStorage({maxProfiles:2});
  const ca='custom:'+I,cb='custom:'+J,g='genre:[["żółć"],false,true,[],[]]',def={key:ca,ranges:{rating:[8,10]}},extra={carouselRules:{customCarousels:[def]}};
  const a=externalSnapshot(A,[row(8),row(1,J)],[[ca,JSON.stringify([I])],[cb,'[]'],[g,'"b1:Aw"']],extra);
  const b=externalSnapshot(A,[row(1),row(1,J)],[[ca,'[]'],[g,'"b1:Aw"']],extra);
  const foreign=externalSnapshot(B,[row(1),row(9,J)],[[ca,JSON.stringify([J])]],extra);
  const session={server:S,profile:A,session:'a'},other={server:S,profile:B,session:'b'};
  let current=a,previous=null,active=session;
  const store=U.create({getSession:()=>active,storage,transport:async req=>externalPacket(current,req.revision===previous?.revision?previous:req.revision===current.revision?current:null)});
  await store.open();await store.flushDurable();assert.deepEqual(store.materialized(ca,def),[I]);assert.deepEqual(store.materialized(g),[I,J]);
  const old=await U.decode(externalPacket(a),null,session),delta=externalPacket(b,a);
  assert.deepEqual(delta.carouselViews,[{key:ca,membersJson:'[]'}]);assert.deepEqual(delta.removedCarouselViews,[cb]);
  const bad={...delta,carouselViews:[{key:ca,membersJson:JSON.stringify([J])}]};await assert.rejects(U.decode(bad,old,session),/carousel manifest checksum/);
  await assert.rejects(U.decode({...delta,baseRevision:'0'.repeat(64)},old,session),/base mismatch/);
  const injected=externalSnapshot(A,[row()],[[ca,JSON.stringify([J])]],extra);await assert.rejects(U.decode(externalPacket(injected),null,session),/carousel member/);
  previous=a;current=b;f.writes.length=0;await store.sync();await store.flushDurable();assert.deepEqual(store.materialized(ca,def),[]);assert.equal(store.materialized(cb),null);assert.deepEqual(store.materialized(g),[I,J]);
  assert.equal(f.writes.filter(x=>x[0]==='put'&&x[1]==='malEntries').length,1);
  const disk=await storage.read(S+':'+A);assert.equal(disk.carouselViews.length,2);await U.decode(disk,null,session);
  active=other;current=foreign;previous=null;assert.equal(store.ready(),false);await store.open();await store.flushDurable();assert.deepEqual(store.materialized(ca,def),[J]);
  assert.equal((await storage.read(S+':'+A)).revision,b.revision);
  active=session;current=b;previous=b;await store.open();assert.deepEqual(store.materialized(ca,def),[]);
 }finally{delete global.indexedDB;delete global.IDBKeyRange;}
});
test('Large external index does not consume the 4 MiB catalogue header allowance',async()=>{
 const views=Array.from({length:270},(_,i)=>['genre:'+i+':'+('x'.repeat(16000)),'[]']);
 const s=externalSnapshot(A,[row()],views);assert.ok(s.headerJson.length<2048);assert.ok(JSON.stringify(externalPacket(s).carouselViews).length>4*1024*1024);
 const decoded=await U.decode(externalPacket(s),null,{server:S,profile:A});assert.equal(decoded.carouselViews.size,270);
});


test('Lightweight revision hint shares the normalized transaction and survives old format',async()=>{
 const f=simulatedIDB();global.indexedDB=f.api;global.IDBKeyRange=f.range;
 try{
  const name='mf-united-database-v1',storage=U.indexedDBStorage(),key=S+':'+A,other=S+':'+B;
  const a=snapshot(header(A),[row()]),b=snapshot(header(A),[row(8)]),c=snapshot(header(B),[row(3)]);
  assert.equal(await storage.readRevision(key),null);
  await storage.write(key,packet(a),2000);await storage.write(other,packet(c),2000);
  const before=f.reads.sharedGet;assert.equal(await storage.readRevision(key),a.revision);assert.equal(f.reads.sharedGet,before);
  assert.equal(await storage.readRevision(other),c.revision);
  await storage.writeDelta(key,a.revision,packet(b,a),2000,()=>packet(b));assert.equal(await storage.readRevision(key),b.revision);
  // Simulate older meta record written before E.1, no migration or row read.
  const meta=f.dbs.get(name).data.get('meta').get(JSON.stringify(key)).value;delete meta.revision;
  assert.equal(await storage.readRevision(key),b.revision);
  f.api.fail='rows';await assert.rejects(storage.writeDelta(key,b.revision,packet(a,b),2000,()=>packet(a)));f.api.fail=null;
  assert.equal(await storage.readRevision(key),b.revision);
  await storage.remove(key);assert.equal(await storage.readRevision(key),null);assert.equal(await storage.readRevision(other),c.revision);
 }finally{delete global.indexedDB;delete global.IDBKeyRange;}
});


test('E.2 partial IndexedDB reads only meta and selected row/shared keys, not archive or unrelated rows',async()=>{
 const f=simulatedIDB();global.indexedDB=f.api;global.IDBKeyRange=f.range;
 try{
  const storage=U.indexedDBStorage(),key=S+':'+A,other=S+':'+B;
  const h={...header(A),resume:{items:[{catalog_id:I,id:I}],hidden:[{catalog_id:J,id:J}]}};
  const a=snapshot(h,[row(),row(1,J),...Array.from({length:100},(_,i)=>row(1,id(2000+i)))]);
  const b=snapshot(header(B),[row(9)]);
  await storage.write(key,packet(a),200000);await storage.write(other,packet(b),2000);
  f.reads.point.length=0;f.reads.all.length=0;
  const startup=await storage.readPartial(key,a.revision);
  assert.deepEqual(startup.rows,[a.entries.get(I)]);
  const metadata=JSON.parse(startup.metadataJson);
  assert.deepEqual(metadata.resumeItems,[{catalog_id:I,id:I}]);assert.equal(metadata.resumeHasMore,false);
  assert.ok(!Object.hasOwn(metadata,'mal')&&!Object.hasOwn(metadata,'resume'));
  assert.deepEqual(f.reads.all,[]);
  assert.deepEqual(f.reads.point.map(x=>x[0]),['meta','rows','shared']);
  f.reads.point.length=0;
  const slice=await storage.readPartial(key,a.revision,[J,I]);assert.deepEqual(slice.rows,[a.entries.get(J),a.entries.get(I)]);
  assert.equal(slice.metadataJson,null);assert.deepEqual(f.reads.point.filter(x=>x[0]==='rows').map(x=>x[1]),[[key,J],[key,I]]);
  assert.deepEqual(f.reads.all,[]);
  assert.equal(await storage.readPartial(other,a.revision,[I]),null);
  assert.equal(await storage.readPartial(key,a.revision,[I,I]),null);
  assert.equal(await storage.readPartial(key,a.revision,Array.from({length:129},(_,i)=>id(4000+i))),null);
  await assert.rejects(storage.readPartial(key,a.revision,[id(9999)]),/partial row/);
  const c=snapshot({...h,resume:{items:[],hidden:[]}},[row(8),row(1,J)]);
  await storage.writeDelta(key,a.revision,packet(c,a),2000,()=>packet(c));
  assert.equal(await storage.readPartial(key,a.revision,[I]),null);
  assert.deepEqual((await storage.readPartial(key,c.revision)).rows,[]);
  assert.equal((await storage.readPartial(key,c.revision,[I])).rows[0].json,c.entries.get(I).json);
  // Old meta can still supply explicit rows; missing startup fragment is a miss.
  delete f.dbs.get('mf-united-database-v1').data.get('meta').get(JSON.stringify(key)).value.startup;
  assert.equal(await storage.readPartial(key,c.revision),null);
  assert.equal((await storage.readPartial(key,c.revision,[I])).rows.length,1);
 }finally{delete global.indexedDB;delete global.IDBKeyRange;}
});

test('F.2a bulk shared reads preserve exact profile scope, bytes and sparse fallback',async()=>{
 const f=simulatedIDB();global.indexedDB=f.api;global.IDBKeyRange=f.range;
 try{
  const name='mf-united-database-v1',storage=U.indexedDBStorage(),key=S+':'+A,other=S+':'+B;
  const rows=Array.from({length:530},(_,i)=>row(1,id(20000+i)));
  const a=snapshot(header(A),rows),b=snapshot(header(B),[...rows.slice(0,20).map(r=>row(9,r.id)),...Array.from({length:37},(_,i)=>row(2,id(30000+i)))]);
  await storage.write(key,packet(a),2000000);await storage.write(other,packet(b),200000);
  f.reads.sharedGet=0;f.reads.point.length=0;f.reads.bulkShared.length=0;f.reads.keyRanges.length=0;
  const disk=await storage.read(key);
  assert.equal(disk.revision,a.revision);assert.deepEqual(disk.changed,[...a.entries.values()]);
  assert.equal(f.reads.keyRanges.length,1);assert.equal(f.reads.keyRanges[0][0],'shared');
  const required=new Set(f.records(name,'rows').filter(r=>r.key===key).map(r=>r.sharedKey));
  const read=[...f.reads.bulkShared.flat(),...f.reads.point.filter(x=>x[0]==='shared').map(x=>x[1])];
  assert.equal(read.length,required.size);assert.deepEqual(new Set(read),required);
  assert.ok(f.reads.bulkShared.length>0&&f.reads.bulkShared.every(a=>a.length<=256));
  assert.ok(f.reads.sharedGet+f.reads.bulkShared.length<required.size);
  await U.decode(disk,null,{server:S,profile:A});
  f.api.noBulk=true;f.reads.sharedGet=0;f.reads.bulkShared.length=0;
  assert.deepEqual((await storage.read(key)).changed,disk.changed);assert.equal(f.reads.sharedGet,required.size);assert.equal(f.reads.bulkShared.length,0);
  f.api.noBulk=false;
  const shared=f.dbs.get(name).data.get('shared'),missing=[...required][0];
  const saved=shared.get(JSON.stringify(missing));shared.delete(JSON.stringify(missing));
  await assert.rejects(storage.read(key),/Missing United shared record/);
  shared.set(JSON.stringify(missing),saved);
  saved.value.json='{}';await assert.rejects(storage.read(key),/Missing United shared field/);
 }finally{delete global.indexedDB;delete global.IDBKeyRange;}
});

test('F.2b.2 chunked empty full write rolls back all earlier chunks and revision on late failure',async()=>{
 const f=simulatedIDB();global.indexedDB=f.api;global.IDBKeyRange=f.range;
 try{
  const name='mf-united-database-v1',storage=U.indexedDBStorage(),key=S+':'+A;
  const all=Array.from({length:620},(_,i)=>row(1,id(40000+i))),s=snapshot(header(A),all);
  f.api.failAfter={name:'shared',count:300};
  await assert.rejects(storage.write(key,packet(s),2000000),/fixture delayed write failed|aborted/);
  assert.equal(f.records(name,'rows').length,0);assert.equal(f.records(name,'shared').length,0);
  assert.equal(await storage.readRevision(key),null);assert.equal(await storage.read(key),null);
  delete f.api.failAfter;
  await storage.write(key,packet(s),2000000);
  assert.equal(await storage.readRevision(key),s.revision);assert.equal(f.records(name,'rows').length,620);assert.equal(f.records(name,'shared').length,620);
  assert.deepEqual((await storage.read(key)).changed,[...s.entries.values()]);
 }finally{delete global.indexedDB;delete global.IDBKeyRange;}
});

test('F.3b.3 shared restore preserves several rows with the same exact shared key and rejects tampering',async()=>{
 const f=simulatedIDB();global.indexedDB=f.api;global.IDBKeyRange=f.range;
 const name='mf-f3b3-group',storage=U.indexedDBStorage({dbName:name}),key=S+':'+A;
 // IDs are normally shared fields; use raw rows whose only differing
 // field is the private identity to exercise a repeated shared hash.
 const rows=[{id:I,type:'Movie',title:'A',library_ids:[L]},{id:J,type:'Movie',title:'A',library_ids:[L]}];
 const s=snapshot(header(A),rows);await storage.write(key,packet(s),10000);
 const records=f.dbs.get(name).data.get('rows'),shared=f.dbs.get(name).data.get('shared');
 const first=records.get(JSON.stringify([key,I])).value,second=records.get(JSON.stringify([key,J])).value;
 // Preserve exact raw bytes while placing each row's ID in its private layout.
 const a=shared.get(JSON.stringify(first.sharedKey)).value,b=shared.get(JSON.stringify(second.sharedKey)).value;
 const fields=JSON.parse(a.json),other=JSON.parse(b.json),idA=fields.id,idB=other.id;
 delete fields.id;delete other.id;assert.deepEqual(fields,other);
 const commonKey=S+':'+U.sha256(JSON.stringify(fields));
 first.sharedKey=second.sharedKey=commonKey;
 first.layout=first.layout.map(x=>Array.isArray(x)&&x[1]==='id'?idA:x);
 second.layout=second.layout.map(x=>Array.isArray(x)&&x[1]==='id'?idB:x);
 shared.set(JSON.stringify(commonKey),{key:commonKey,value:{key:commonKey,refs:2,json:JSON.stringify(fields)}});
 const restored=await storage.read(key);assert.deepEqual(restored.changed,[...s.entries.values()]);
 await U.decode(restored,null,{server:S,profile:A});
 shared.get(JSON.stringify(commonKey)).value.json=JSON.stringify({...fields,title:'"title":"tampered"'});
 await assert.rejects(U.decode(await storage.read(key),null,{server:S,profile:A}),/checksum/);
});

test('F.3b.4 unavailable or blocked worker returns fallback, abort never starts a read',async()=>{
 const originalWorker=Object.getOwnPropertyDescriptor(globalThis,'Worker'),originalLocation=Object.getOwnPropertyDescriptor(globalThis,'location');
 try{
  Object.defineProperty(globalThis,'location',{configurable:true,value:{href:'http://local.test/web',origin:'http://local.test'}});
  Object.defineProperty(globalThis,'Worker',{configurable:true,value:class{constructor(){throw Error('CSP blocked');}}});
  const disk=U.indexedDBStorage({worker:true,workerUrl:'http://local.test/united-catalog.js'});
  assert.equal(await disk.readVerified(S+':'+A,new AbortController().signal),undefined);
  const c=new AbortController();c.abort();await assert.rejects(disk.readVerified(S+':'+A,c.signal),/superseded/);
  let terminated=0,message;
  Object.defineProperty(globalThis,'Worker',{configurable:true,value:class{postMessage(m){message=m;}terminate(){terminated++;}}});
  const pending=new AbortController(),job=disk.readVerified(S+':'+A,pending.signal);
  pending.abort();await assert.rejects(job,/superseded/);
  assert.equal(terminated,1);assert.deepEqual(Object.keys(message).sort(),['dbName','kind','profile','protocol','server']);
 }finally{
  if(originalWorker)Object.defineProperty(globalThis,'Worker',originalWorker);else delete globalThis.Worker;
  if(originalLocation)Object.defineProperty(globalThis,'location',originalLocation);else delete globalThis.location;
 }
});

test('F.3b.4a transferable canonical batches preserve every raw byte and restore immutable state',async()=>{
 const rows=Array.from({length:270},(_,i)=>row(1,id(1200+i)));
 rows[0].title='Zażółć 日本語 😀 \\ " \n \ud800';
 const s=snapshot(header(A),rows),scope={server:S,profile:A};
 const decoded=await U.decode(packet(s),null,scope);
 const {packWorkerState,unpackWorkerState}=U.workerCodec,packed=packWorkerState(decoded);
 assert.ok(packed.chunks.length>=3);
 const buffers=[packed.metadata,...packed.chunks],moved=structuredClone(packed,{transfer:buffers});
 assert.ok(buffers.every(b=>b.byteLength===0));
 const restored=await unpackWorkerState(moved,scope);
 assert.equal(restored.revision,decoded.revision);assert.equal(restored.headerJson,decoded.headerJson);
 assert.deepEqual(restored,decoded);assert.ok(Object.isFrozen(restored.header));
 assert.ok([...restored.entries.values()].every(e=>Object.isFrozen(e.row)&&Object.isFrozen(e.row.card)));
 assert.ok(moved.chunks.every(b=>b===null));
 assert.equal(await unpackWorkerState(null,scope),null);
 await assert.rejects(unpackWorkerState(packWorkerState(decoded),{server:S,profile:B}),/scope/);
 const broken=packWorkerState(decoded);broken.chunks[0]=new Uint8Array([255]).buffer;
 await assert.rejects(unpackWorkerState(broken,scope));
 const abort=new AbortController();abort.abort();
 await assert.rejects(unpackWorkerState(packWorkerState(decoded),scope,abort.signal),/superseded/);
});

test('F.3b.4b Blob fallback verifies full response and writes exact original revision',async()=>{
 const f=simulatedIDB();global.indexedDB=f.api;global.IDBKeyRange=f.range;
 const disk=U.indexedDBStorage({dbName:'mf-f3b4b-blob',wireWorker:true});
 const s=snapshot(header(A),[row(),row(1,J)]),key=S+':'+A;
 const session={server:S,profile:A,session:'authenticated'};
 const blob=new Blob([JSON.stringify(packet(s))]);let events=[];
 const store=U.create({getSession:()=>session,storage:disk,transport:async()=>blob});
 store.subscribe(e=>events.push(e));await store.open();await store.flush();
 assert.equal(store.revision(),s.revision);assert.equal(await disk.readRevision(key),s.revision);
 assert.equal(events[0].kind,'ready');assert.deepEqual((await disk.read(key)).changed,[...s.entries.values()]);
 const bad=packet(s);bad.changed[0]={...bad.changed[0],hash:'a'.repeat(64)};
 const invalid=U.create({getSession:()=>session,transport:async()=>new Blob([JSON.stringify(bad)])});
 await assert.rejects(invalid.open(),/checksum/);assert.equal(invalid.ready(),false);
 const delta=U.create({getSession:()=>session,transport:async()=>new Blob([JSON.stringify(packet(s,s))])});
 await assert.rejects(delta.open(),/Invalid United cold response/);assert.equal(delta.ready(),false);
});

test('F.3b.4c framed verified batches preserve canonical strings, reject gaps, duplicates and truncated frames',async()=>{
 const rows=Array.from({length:130},(_,i)=>row(1,id(2000+i)));
 rows[0].title='Zażółć 日本語 😀 \\ " \n \ud800';
 const s=snapshot(header(A),rows),scope={server:S,profile:A},state=await U.decode(packet(s),null,scope);
 const {frameWorkerBatch,createWorkerReceiver,workerMetadata}=U.workerCodec,entries=[...state.entries.values()];
 const batches=[entries.slice(0,64),entries.slice(64,128),entries.slice(128)];
 const receiver=createWorkerReceiver(scope);
 for(let i=0;i<batches.length;i++)receiver.consume(i,frameWorkerBatch(batches[i]));
 assert.deepEqual(receiver.finish(workerMetadata(state),3),state);
 assert.throws(()=>receiver.consume(3,frameWorkerBatch(batches[2])),/sequence/);
 assert.throws(()=>createWorkerReceiver(scope).consume(1,frameWorkerBatch(batches[0])),/sequence/);
 const incomplete=createWorkerReceiver(scope);incomplete.consume(0,frameWorkerBatch(batches[0]));
 assert.throws(()=>incomplete.finish(workerMetadata(state),3),/Incomplete/);
 const duplicate=createWorkerReceiver(scope);duplicate.consume(0,frameWorkerBatch(batches[0]));
 assert.throws(()=>duplicate.consume(1,frameWorkerBatch(batches[0])),/Duplicate/);
 const buf=frameWorkerBatch(batches[0]);assert.throws(()=>createWorkerReceiver(scope).consume(0,buf.slice(0,-1)),/frame length/);
 // Literal unpaired surrogate in the original JSON string (not escaped).
 const raw={...entries[0],json:entries[0].json.replace('Zażółć','\ud800')};
 const special=createWorkerReceiver(scope);special.consume(0,frameWorkerBatch([raw]));
 const meta=new TextEncoder().encode(JSON.stringify({revision:state.revision,headerHash:state.headerHash,headerJson:state.headerJson,count:1,bytes:state.bytes})).buffer;
 assert.equal(special.finish(meta,1).entries.get(raw.id).json,raw.json);
});

test('F.3b.7c full replacement proves exclusive row ownership, rebuilds references and rolls back atomically',async()=>{
 const f=simulatedIDB();global.indexedDB=f.api;global.IDBKeyRange=f.range;
 const name='mf-f3b7c-exclusive-test',storage=U.indexedDBStorage({dbName:name}),key=S+':'+A,other=S+':'+B;
 const a=snapshot(header(A),[row(),row(1,J)]),b=snapshot(header(A,9),[row(8,J)]),c=snapshot(header(B),[row(9),row(9,J)]);
 try{
  await storage.write(key,packet(a),2000);
  f.reads.count=f.reads.sharedGet=0;f.reads.all.length=0;
  await storage.write(key,packet(b),1000);
  assert.equal(f.reads.count,0);assert.equal(f.reads.sharedGet,0);assert.ok(!f.reads.all.includes('rows'));
  assert.equal(f.records(name,'shared').length,1);assert.equal(f.records(name,'shared')[0].refs,1);
  assert.equal((await storage.read(key)).revision,b.revision);
  f.api.failAfter={name:'shared',count:0};
  await assert.rejects(storage.write(key,packet(a),2000),/fixture delayed write failed/);
  f.api.failAfter=null;
  assert.equal((await storage.read(key)).revision,b.revision);
  assert.equal(f.records(name,'shared').length,1);assert.equal(f.records(name,'rows').length,1);
  await storage.write(other,packet(c),2000);f.reads.count=0;
  await storage.write(key,packet(a),2000);assert.ok(f.reads.count>0);
  assert.equal(f.records(name,'rows').length,4);assert.ok(f.records(name,'shared').every(x=>x.refs===2));
  await U.decode(await storage.read(key),null,{server:S,profile:A});
  const restored=await U.decode(await storage.read(other),null,{server:S,profile:B});assert.equal(restored.revision,c.revision);
 }finally{delete global.indexedDB;delete global.IDBKeyRange;}
});

// Exercise the actual one-shot worker with a private Blob and bounded ACKs.
// This is a message-loop fixture; real Chromium covers the native Worker.
test('F.4b compact worker verifies local and cross-row relations before final publication',async()=>{
 const savedMessage=Object.getOwnPropertyDescriptor(globalThis,'onmessage'),savedPost=Object.getOwnPropertyDescriptor(globalThis,'postMessage');
 async function execute(list){
  const snap=snapshot(header(A),list),scope={server:S,profile:A},receiver=U.workerCodec.createWorkerReceiver(scope);
  const original=packet(snap),blob=new Blob([JSON.stringify(original)]);let batches=0,terminal;
  const done=new Promise((resolve,reject)=>{
   globalThis.postMessage=message=>{
    try{
     if(message.kind==='batch'){receiver.consume(message.index,message.buffer);batches++;queueMicrotask(()=>globalThis.onmessage?.({data:{protocol:message.protocol,kind:'ack',index:message.index}}));}
     else{terminal=message;resolve();}
    }catch(error){reject(error);}
   };
  });
  U.installDiskWorker();
  const work=globalThis.onmessage({data:{protocol:4,kind:'wire',dbName:'mf-f4b-private',...scope,blob}});
  await Promise.all([done,work]);
  if(terminal.kind==='restore-error')return {error:terminal.message,batches};
  const restored=receiver.finish(terminal.metadata,terminal.batches);
  assert.deepEqual(restored,await U.decode(original,null,scope));return {batches,restored};
 }
 try{
  const movie=row(),series={...row(1,J),type:'Series',card:undefined,facts:undefined,cardVariants:undefined};
  const season={...row(1,id(1002)),type:'Season',parent_series_id:J,card:undefined,facts:undefined,cardVariants:undefined};
  const collection={id:id(1003),type:'BoxSet',title:'Box',library_ids:[L],member_ids:[I,J]};
  const list=[{...movie,collection_ids:[collection.id]},series,season,collection,...Array.from({length:130},(_,i)=>row(1,id(2000+i)))];
  const valid=await execute(list);assert.ok(valid.batches>=3);
  assert.equal(valid.restored.entries.size,list.length);
  for(const [index,patch,expected] of [
   [0,{library_ids:[id(999)]},/inaccessible library/],
   [0,{shelf_ids:[id(999)]},/shelf membership/],
   [0,{card:{id:J,type:'Movie'}},/Invalid United card/],
   [0,{cardVariants:{anime:{id:I,type:'Series'}}},/card variant/],
   [2,{parent_series_id:I},/Orphaned season/],
   [0,{collection_ids:[J]},/collection reference/],
   [3,{member_ids:[id(999)]},/collection member/]
  ]){
   const bad=list.map((r,i)=>i===index?{...r,...patch}:r),result=await execute(bad);
   assert.match(result.error,expected);
  }
 }finally{
  if(savedMessage)Object.defineProperty(globalThis,'onmessage',savedMessage);else delete globalThis.onmessage;
  if(savedPost)Object.defineProperty(globalThis,'postMessage',savedPost);else delete globalThis.postMessage;
 }
});
