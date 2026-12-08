'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm'),crypto=require('node:crypto');
const text=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const code=text.slice(text.indexOf('  // 255: verified compact library index'),text.indexOf('  const rows = new Map();'));
const id=n=>n.toString(16).padStart(32,'0'),lib={id:id(99999),catalogRevision:'1',catalogSync:true},server=id(90000),user=id(90001);
const make=n=>({id:id(n),type:n%2?'Series':'Movie',anime:true,title:'Tytuł '+n,genres:['Fantasy','Akcja'],search_titles:['Alternatywny '+n],year:'2024',date_added:'2026-01-01',last_played:'',pl_audio:true,en_subtitles:false,pl_subtitles:null,other_audio:false,other_subtitles:null});
const hash=row=>crypto.createHash('sha256').update(JSON.stringify(row)).digest('hex');
// Async IndexedDB test double: actual browser storage is exercised separately where origin is available.
const disk=new Map();let blocked=false,requests=[],rows=Array.from({length:603},(_,i)=>make(i+1)),identity=JSON.stringify([server,user,'session-a']),denied=false,corrupt=false,hold=null;
const operation=(get)=>{const op={};queueMicrotask(()=>{try{op.result=structuredClone(get());op.onsuccess?.();}catch(e){op.error=e;op.onerror?.();}});return op;};
const db={transaction:()=>({abort(){},objectStore:()=>({get:key=>operation(()=>disk.get(key)),getAll:()=>operation(()=>[...disk.values()]),put:value=>disk.set(value.key,structuredClone(value)),delete:key=>disk.delete(key),clear:()=>disk.clear()})})};
const window={indexedDB:{open:()=>{const op={result:db};queueMicrotask(()=>blocked?op.onblocked?.():op.onsuccess?.());return op;}}};
const response=known=>{const versions=[],changed=[];for(const row of rows){const h=hash(row),same=known[row.id]===h;versions.push({id:row.id,hash:same?null:h});if(!same)changed.push(row);}const count=versions.length,unchanged=count>0&&changed.length===0&&Object.keys(known).length===count;return {count,unchanged,versions:unchanged?[]:versions,changed,languageRevision:'1'};};
function context(){const ctx={window,Date,JSON,setTimeout,clearTimeout,owner:'token',currentToken:()=> 'token',registryIdentity:()=>identity,ownRegistryCurrent:()=>({byId:new Map([[lib.id,lib]])}),validId:x=>/^[a-f0-9]{32}$/.test(x),compactId:x=>x,
request:async(path,method,payload)=>{requests.push({path,method,payload});if(hold)await hold;if(denied)throw Error('HTTP 403');if(path!=='/catalog/sync')return {items:rows};if(corrupt){corrupt=false;return {count:1,unchanged:false,versions:[{id:id(66666),hash:null}],changed:[]};}const raw=response(payload.known);requests.at(-1).raw=raw;return structuredClone(raw);}};
vm.createContext(ctx);vm.runInContext(code+'\nthis.api={readOwnCatalog,mergeOwnCatalogDelta,validateOwnCatalogSnapshot,ownCatalogMetrics,writeOwnCatalogSnapshot,ownCatalogKey};',ctx);return ctx.api;}
const tick=()=>new Promise(r=>setImmediate(r));
(async()=>{
 let api=context();const a=api.readOwnCatalog(lib),b=api.readOwnCatalog(lib);assert.equal(a,b);const first=await a;await tick();assert.equal(requests.length,1);assert.equal(requests[0].raw.changed.length,603);assert.equal(first.items.length,603);assert.equal(disk.size,1);
 // New JS instance, same persisted browser storage. Nothing is published until server responds.
 api=context();let release;hold=new Promise(r=>release=r);let finished=false;const cold=api.readOwnCatalog(lib).then(x=>{finished=true;return x;});await tick();assert.equal(finished,false);assert.equal(Object.keys(requests.at(-1).payload.known).length,603);release();await cold;hold=null;await tick();assert.equal(requests.at(-1).raw.unchanged,true);assert.equal(requests.at(-1).raw.changed.length,0);assert.equal(requests.at(-1).raw.versions.length,0);
 const fullBytes=Buffer.byteLength(JSON.stringify(requests[0].raw)),warmBytes=Buffer.byteLength(JSON.stringify(requests[1].raw));
 // Change a title, remove one item, add another, update viewing sort field.
 rows=rows.filter(x=>x.id!==id(1));rows[0]={...rows[0],title:'Zmieniony',last_played:'2026-12-01'};rows.push(make(604));const updated=await api.readOwnCatalog(lib);await tick();assert.equal(updated.items.length,603);assert.ok(!updated.items.some(x=>x.id===id(1)));assert.equal(updated.items.find(x=>x.id===id(2)).title,'Zmieniony');assert.equal(requests.at(-1).raw.changed.length,2);assert.equal(api.ownCatalogMetrics.removedRows,1);
 // Corrupt delta, retry from empty known. No stale disk display on error.
 corrupt=true;const before=requests.length;await api.readOwnCatalog(lib);await tick();assert.equal(requests.length,before+2);assert.equal(Object.keys(requests.at(-1).payload.known).length,0);
 denied=true;await assert.rejects(api.readOwnCatalog(lib),/403/);await tick();assert.equal(disk.size,0);denied=false;
 await api.readOwnCatalog(lib);await tick();identity=JSON.stringify([server,id(90002),'session-b']);await api.readOwnCatalog(lib);await tick();assert.equal(Object.keys(requests.at(-1).payload.known).length,0);assert.equal(disk.size,2);
 hold=new Promise(r=>release=r);const old=api.readOwnCatalog(lib);await tick();identity=JSON.stringify([server,user,'session-c']);release();await assert.rejects(old,/Zmieniono sesję/);hold=null;
 // Storage denied: still loads fresh catalog. Retention and scope keys.
 blocked=true;api=context();await api.readOwnCatalog(lib);assert.equal(Object.keys(requests.at(-1).payload.known).length,0);blocked=false;
 api=context();for(let i=0;i<8;i++){const key=api.ownCatalogKey(identity,id(2000+i));await api.writeOwnCatalogSnapshot(key,[{id:id(5),hash:hash(make(5)),row:make(5)}],identity);await tick();}assert.ok(disk.size<=6);assert.ok([...disk.values()].reduce((sum,x)=>sum+x.bytes,0)<=12*1024*1024);assert.ok([...disk.keys()].every(k=>!k.includes('session')));
 console.log('PASS 255: verified catalog sync, 603 rows, unchanged response, 2 changed/1 removed, corrupt fallback, auth isolation, blocked storage, retention; mock raw responses',fullBytes,'->',warmBytes,'bytes');
})().catch(e=>{console.error(e);process.exitCode=1;});
