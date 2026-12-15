"use strict";
const {test}=require('node:test');const assert=require('node:assert/strict');const {createHash}=require('node:crypto');
const U=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-catalog.js');
const id=n=>n.toString(16).padStart(32,'0');
const S=id(901),A=id(902),B=id(903),L=id(904),M=id(905),C=id(906);
const H=s=>createHash('sha256').update(s).digest('hex');
const header=(profile=A,coverage=['media','cards','watch','collections','search'])=>({schemaVersion:1,server:S,profile,malAccount:profile===A?42:77,languageRevision:'4',libraries:[{id:L,name:'Anime',category:'anime'},{id:M,name:'Filmy',category:'movies'}],coverage});
function rows(n=40,profile=A){return Array.from({length:n},(_,i)=>({id:id(i+1000),type:i%2?'Series':'Movie',title:'Tytuł '+i,library_ids:[i%2?L:M],anime:i%2===1,genres:['Fantasy'],pl_audio:false,en_subtitles:i%3===0,watch_status:profile===A?'unwatched':'watched',rating:profile===A?7:9,mal_id:i+1,mal_status:profile===A?'plan_to_watch':'completed',planned:i%5===0}));}
function snapshot(h,r){const headerJson=JSON.stringify(h),entries=new Map(r.map(x=>{const json=JSON.stringify(x);return[x.id,{id:x.id,hash:H(json),json}];}));const revision=H(H(headerJson)+'\n'+[...entries].sort((a,b)=>a[0].localeCompare(b[0])).map(([k,e])=>k+':'+e.hash+'\n').join(''));return{headerJson,entries,revision};}
function packet(s,prior=null){const mode=prior?.revision===s.revision?'unchanged':prior?'delta':'full';return{schemaVersion:1,mode,baseRevision:prior?.revision||null,revision:s.revision,headerJson:s.headerJson,count:s.entries.size,changed:[...s.entries.values()].filter(e=>prior?.entries.get(e.id)?.hash!==e.hash),removed:prior?[...prior.entries.keys()].filter(k=>!s.entries.has(k)):[]};}
function fixture(n=40){let session={server:S,profile:A,session:'token-A'},data=rows(n),current=snapshot(header(),data),prior=null,calls=0;const disk=new Map();const storage={read:async k=>disk.get(k),write:async(k,p)=>{disk.set(k,p)},remove:async k=>disk.delete(k)};const transport=async req=>{calls++;return packet(current,req.revision===current.revision?current:req.revision===prior?.revision?prior:null);};const create=()=>U.create({getSession:()=>session,transport,storage,requireCoverage:['media','cards','watch','collections','search']});return{create,storage,disk,get calls(){return calls},get data(){return data},change:r=>{prior=current;data=r;current=snapshot(header(session.profile),data);},setSession:s=>{session=s;prior=null;data=rows(n,s?.profile);if(s)current=snapshot(header(s.profile),data);},get session(){return session}};}
test('SHA-256 fallback matches independent Node implementation, including Polish text and long payload',()=>{for(const t of ['','abc','Żółć 日本語 😀','x'.repeat(100000)])assert.equal(U.sha256(t),H(t));});
test('HTTP synchronous batches and WebCrypto validate identical records, deltas and corruption',async()=>{
 const fs=require('node:fs'),vm=require('node:vm'),{webcrypto}=require('node:crypto');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/united-catalog.js'),'utf8');
 const scope={server:S,profile:A,session:'A'},data=rows(130);
 const original=snapshot(header(),data),changed=snapshot(header(),data.map((r,i)=>i===65?{...r,rating:2}:r));
 for(const crypto of [undefined,webcrypto]){
  const context={module:{exports:{}},TextEncoder,crypto};vm.runInNewContext(source,context);const api=context.module.exports;
  const full=await api.decode(packet(original),null,scope);
  assert.equal(full.entries.size,130);assert.equal(full.revision,original.revision);
  for(const [key,e] of full.entries){assert.equal(e.hash,original.entries.get(key).hash);assert.equal(e.json,original.entries.get(key).json);assert.ok(Object.isFrozen(e.row)&&Object.isFrozen(e.row.genres));}
  const delta=await api.decode(packet(changed,original),full,scope);
  assert.strictEqual(delta.entries.get(data[0].id),full.entries.get(data[0].id));assert.equal(delta.entries.get(data[65].id).row.rating,2);
  assert.deepEqual(Array.from(delta.changed),[data[65].id]);
  const damaged=packet(original);damaged.changed=damaged.changed.map((e,i)=>i===65?{...e,json:e.json.replace('Tytuł','FAŁSZ')}:e);
  await assert.rejects(api.decode(damaged,null,scope),/record checksum mismatch/);
  const duplicate=packet(original);duplicate.changed=[...duplicate.changed,duplicate.changed[0]];
  await assert.rejects(api.decode(duplicate,null,scope),/Duplicate United update/);
  await assert.rejects(api.decode(packet(original),null,{...scope,profile:B}),/scope or schema mismatch/);
 }
});
test('Eight consumers share one request, same canonical objects and no scroll/filter network',async()=>{const f=fixture(2500),u=f.create();await Promise.all(Array.from({length:8},()=>u.open()));assert.equal(f.calls,1);const names=['propozycje','karuzele','biblioteki','popout-propozycji','popout-bibliotek','wyszukiwarka','watchlista','historia'];for(const name of names){const ids=u.view(name,{filter:r=>r.library_ids.includes(L),version:'L'});assert.equal(ids.length,1250);assert.strictEqual(u.page(ids)[0],u.get(ids[0]));assert.strictEqual(u.view(name,{version:'L'}),ids);for(let offset=0;offset<ids.length;offset+=24)u.page(ids,offset,24);}assert.equal(f.calls,1);assert.equal(u.stats().rows,2500);assert.ok(u.stats().estimatedBytes<U.MAX_BYTES);assert.throws(()=>{u.get(id(1000)).rating=3;},TypeError);});
test('Only changed and removed rows are published; stable object identity and random order retained',async()=>{const f=fixture(),u=f.create();await u.open();const old=u.get(id(1001));const order=u.view('random',{random:true,version:'all'});u.remember('random',{scroll:900,offset:24});let event;u.subscribe(e=>event=e);f.change(f.data.filter(r=>r.id!==id(1000)).map(r=>r.id===id(1002)?{...r,rating:10}:r).concat({...f.data[0],id:id(3000)}));await u.sync();assert.equal(f.calls,2);assert.equal(u.get(id(1000)),null);assert.strictEqual(u.get(id(1001)),old);assert.equal(u.get(id(1002)).rating,10);assert.deepEqual(new Set(event.changed),new Set([id(1002),id(3000)]));assert.deepEqual(event.removed,[id(1000)]);assert.deepEqual(u.view('random',{random:true,version:'all'}),order.filter(x=>x!==id(1000)).concat(id(3000)));assert.equal(u.position('random').scroll,900);await u.sync();assert.equal(u.stats().unchanged,1);});
test('Persisted data is never displayed before fresh server authorization',async()=>{const f=fixture(),a=f.create();await a.open();await a.flush();const b=f.create();assert.equal(b.ready(),false);assert.throws(()=>b.get(id(1000)),/not authorized/);await b.open();assert.equal(b.stats().unchanged,1);assert.equal(b.get(id(1000)).rating,7);assert.equal(f.calls,2);});
test('Corrupted persisted baseline forces full reply',async()=>{const f=fixture(),a=f.create();await a.open();await a.flush();const disk=f.disk.get(S+':'+A);disk.changed[0].json=disk.changed[0].json.replace('Tytuł','FAŁSZ');const b=f.create();await b.open();assert.equal(b.stats().full,1);assert.equal(b.get(id(1000)).title,'Tytuł 0');});
test('Profile switch never publishes old user response, even if server ignores abort',async()=>{let session={server:S,profile:A,session:'A'},release;const a=snapshot(header(A),rows(3,A)),b=snapshot(header(B),rows(3,B));const u=U.create({getSession:()=>session,transport:async(req,{scope})=>scope.profile===A?new Promise(r=>release=r):packet(b)});const first=u.open();const rejection=assert.rejects(first,/superseded/);while(!release)await new Promise(r=>setImmediate(r));session={server:S,profile:B,session:'B'};assert.equal(u.ready(),false);await u.open();release(packet(a));await rejection;assert.equal(u.get(id(1000)).rating,9);assert.equal(u.get(id(1000)).mal_status,'completed');session=null;assert.equal(u.ready(),false);assert.throws(()=>u.get(id(1000)),/not authorized/);});
test('Revoked access, explicit 403 and malformed authorization response fail closed',async()=>{let error=null;const s=snapshot(header(),rows(2));const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),transport:async()=>{if(error)throw error;return packet(s);}});await u.open();error=Error('HTTP 403');await assert.rejects(u.sync(),/403/);assert.equal(u.ready(),false);error=null;await u.open();u.invalidateAccess();assert.equal(u.ready(),false);assert.throws(()=>u.get(id(1000)),/not authorized/);});
test('Wrong profile, incomplete coverage, orphan season, inaccessible library and collection references rejected',async()=>{const session={server:S,profile:A,session:'A'};const r=rows(2);for(const s of [snapshot(header(B),r),snapshot(header(A,['media']),r),snapshot(header(),[...r,{...r[0],id:id(4000),type:'Season',parent_series_id:id(777)}]),snapshot(header(),[{...r[0],library_ids:[id(999)]}]),snapshot(header(),[{...r[0],collection_ids:[C]}])]){const u=U.create({getSession:()=>session,transport:async()=>packet(s),requireCoverage:['media','watch']});await assert.rejects(u.open());assert.equal(u.ready(),false);}});
test('Valid seasons and collections are the same records used by every view',async()=>{const r=rows(4),season={id:id(800),type:'Season',title:'Sezon',library_ids:[L],parent_series_id:r[1].id};const collection={id:C,type:'BoxSet',title:'Kolekcja',library_ids:[],member_ids:[r[0].id,r[1].id]};r[0].collection_ids=[C];r[1].collection_ids=[C];const s=snapshot(header(),[...r,season,collection]);const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),transport:async()=>packet(s)});await u.open();assert.strictEqual(u.page(u.get(C).member_ids)[0],u.get(r[0].id));assert.strictEqual(u.page(u.view('search-seasons',{filter:r=>r.type==='Season'}))[0],u.get(season.id));});
test('A confirmed mutation supersedes an older pending refresh',async()=>{let answer=snapshot(header(),rows(3)),hold=false,release;const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),transport:async()=>hold?new Promise(r=>release=r):packet(answer)});await u.open();hold=true;const old=u.sync();const rejection=assert.rejects(old,/superseded/);while(!release)await new Promise(r=>setImmediate(r));hold=false;answer=snapshot(header(),rows(3).map(r=>({...r,rating:10})));await u.afterMutation();release(packet(snapshot(header(),rows(3))));await rejection;assert.equal(u.get(id(1000)).rating,10);});
test('Malformed delta does not expose a half-updated or previously authorized catalogue',async()=>{const s=snapshot(header(),rows(2));let reply=packet(s);const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),transport:async()=>reply});await u.open();reply={...packet(s,s),mode:'delta',removed:[id(1000)],count:1};await assert.rejects(u.sync(),/checksum/);assert.equal(u.ready(),false);});
test('Confirmed local rating is visible to every consumer without another request or false disk revision',async()=>{const f=fixture(),u=f.create();await u.open();await u.flush();const key=id(1000),old=u.get(key),rev=u.revision(),view=u.viewRevision();let event;u.subscribe(e=>event=e);assert.equal(u.patchConfirmed({rows:[{...old,rating:3}]}),true);assert.equal(f.calls,1);assert.equal(u.get(key).rating,3);assert.equal(u.page([key])[0].rating,3);assert.equal(u.revision(),rev);assert.notEqual(u.viewRevision(),view);assert.equal(event.kind,'local');assert.equal(JSON.parse(f.disk.get(S+':'+A).changed.find(x=>x.id===key).json).rating,7);assert.throws(()=>u.patchConfirmed({rows:[{...old,library_ids:[L]}]}),/Invalid confirmed patch/);f.change(f.data.map(r=>r.id===key?{...r,rating:3}:r));await u.sync();assert.equal(u.get(key).rating,3);assert.equal(f.calls,2);f.setSession({server:S,profile:B,session:'B'});assert.equal(u.ready(),false);await u.open();assert.equal(u.get(key).rating,9);});
test('Confirmed patch aborts in-flight refresh without waiting for another response',async()=>{let hold=false,release;const s=snapshot(header(),rows(2));const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),transport:async()=>hold?new Promise(r=>release=r):packet(s)});await u.open();hold=true;const old=u.sync();const rejected=assert.rejects(old,/superseded/);while(!release)await new Promise(r=>setImmediate(r));u.patchConfirmed({rows:[{...u.get(id(1000)),rating:1}]});release(packet(s));await rejected;assert.equal(u.get(id(1000)).rating,1);});
test('United adapters keep shuffle local, read pending MAL, flags and resume from one generation',async()=>{const V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js');const h={...header(),pendingMal:{items:[{id:id(1000)}],count:1,unknown:0,connected:true},resume:{items:[{catalog_id:id(1000),id:id(1000),position_ticks:42,next_up:false}],hidden:[]}};const r=rows(40).map(x=>({...x,nativeType:x.type,shelf_ids:x.library_ids,card:{id:x.id,type:x.type,anime:x.anime,title:x.title},flags:{id:x.id,pl:'both'},localWatch:{id:x.id,type:x.type,watchStatus:'unwatched'}}));let count=0;const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),transport:async()=>{count++;return packet(snapshot(h,r));}});await u.open();const v=V.create(u),a=v.read('/home/shelf?libraryId='+L+'&mode=random').items.map(x=>x.id),b=v.read('/home/shelf?libraryId='+L+'&mode=random').items.map(x=>x.id);assert.deepEqual(a,b);const orig=Math.random;try{Math.random=()=>0;const c=v.read('/home/shelf?libraryId='+L+'&mode=random&shuffle=1').items.map(x=>x.id);Math.random=()=>0.99999;const d=v.read('/home/shelf?libraryId='+L+'&mode=random&shuffle=1').items.map(x=>x.id);assert.notDeepEqual(c,d);}finally{Math.random=orig;}assert.equal(v.read('/home/pending-mal?countOnly=true').count,1);assert.equal(v.read('/home/pending-mal?countOnly=true').items.length,0);assert.equal(v.read('/resume/active').items.length,1);assert.equal(v.read('/language-flags?ids='+id(1000)).items.length,1);assert.equal(v.decorations([id(1000)])[0].watchStatus,'unwatched');assert.equal(count,1);});
test('Foreground verification keeps RAM baseline, suspends all reads, preserves random order, and joins consumers',async()=>{
 const s=snapshot(header(),rows(40));let calls=0,reads=0,release,hold=false,lastRequest;
 const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),storage:{read:async()=>{reads++;return null},write:async()=>{}},transport:async req=>{calls++;lastRequest=req;if(hold)await new Promise(r=>release=r);return packet(s,req.revision===s.revision?s:null);}});
 await u.open();const order=u.view('random',{random:true});hold=true;const check=u.revalidate();assert.equal(u.ready(),false);assert.throws(()=>u.get(id(1000)),/not authorized/);const other=u.open();while(!release)await new Promise(r=>setImmediate(r));assert.equal(calls,2);assert.equal(reads,1);assert.equal(lastRequest.revision,s.revision);assert.equal(lastRequest.fresh,true);release();await Promise.all([check,other]);assert.deepEqual(u.view('random',{random:true}),order);
});
test('Delta identifies changed library memberships and local patches without redundant watch invalidation',async()=>{
 const f=fixture(4),u=f.create();await u.open();let event;u.subscribe(e=>event=e);const key=id(1000);u.patchConfirmed({rows:[{...u.get(key),rating:1}],domains:['rating']});assert.deepEqual(event.domains,['rating']);assert.deepEqual(event.libraries,[M]);
 f.change(f.data.filter(x=>x.id!==key).map(x=>x.id===id(1001)?{...x,library_ids:[M]}:x));await u.sync();assert.ok(event.domains.includes('membership'));assert.ok(event.libraries.includes(M)&&event.libraries.includes(L));assert.deepEqual(event.removed,[key]);
});
test('Removed library is an empty/denied United scope, not a legacy catalog request',async()=>{
 const V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js'),f=fixture(4),u=f.create();await u.open();const v=V.create(u);
 assert.deepEqual(v.catalog('own',C).items,[]);assert.deepEqual(v.catalog('search','invalid').items,[]);
 assert.deepEqual(v.read('/home/library-cards?libraryId='+C+'&ids='+id(1000)),[]);assert.deepEqual(v.read('/home/shelf?libraryId='+C).items,[]);
 assert.equal(V.supports('/catalog/access','POST'),false);assert.equal(v.read('/catalog/access','POST',{libraryId:C,ids:[id(1000)],types:{[id(1000)]:'Movie'}}),undefined);assert.equal(f.calls,1);
});
test('Ordinary sync and foreground revalidation can use server proof, explicit refresh forces full verification, mutation permits a selective proof',async()=>{
 const s=snapshot(header(),rows(2)),requests=[];
 const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),transport:async req=>{requests.push(req);return packet(s,req.revision===s.revision?s:null);}});
 await u.open();await u.sync();await u.revalidate();await u.sync(false,true);await u.afterMutation();
 assert.equal(requests.length,5);assert.equal(requests[0].fullCheck,undefined);assert.equal(requests[1].fullCheck,undefined);
 assert.equal(requests[2].fresh,true);assert.equal(requests[2].fullCheck,undefined);assert.equal(requests[3].fullCheck,true);
 assert.equal(requests[4].fresh,true);assert.equal(requests[4].fullCheck,undefined);
});
test('Transport failure retains a private validated disk baseline, retries without re-reading and never publishes unverified rows',async()=>{
 const s=snapshot(header(),rows(3));let reads=0,calls=0;const requests=[];
 const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),storage:{read:async()=>{reads++;return packet(s)},write:async()=>{}},transport:async req=>{requests.push(req);if(++calls===1)throw Error('HTTP 503');return packet(s,s);}});
 await assert.rejects(u.open(),/503/);assert.equal(u.ready(),false);assert.throws(()=>u.get(id(1000)),/not authorized/);await u.open();assert.equal(reads,1);assert.equal(calls,2);assert.ok(requests.every(x=>x.revision===s.revision));assert.equal(u.get(id(1000)).rating,7);
});
test('Global proposals alias never becomes an empty unknown-library search',async()=>{
 const V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js'),f=fixture(4),u=f.create();await u.open();const v=V.create(u);
 assert.equal(v.catalog('proposals','proposals').items.length,4);assert.strictEqual(v.catalog('proposals','proposals'),v.catalog('proposals'));assert.equal(v.catalog('proposals',C).items.length,0);assert.equal(f.calls,1);
});
test('Shelf paging counts only valid scoped cards, never repeats or skips a row',async()=>{
 const V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js');const r=rows(4).map((x,i)=>({...x,type:'Movie',nativeType:'Movie',library_ids:[M],shelf_ids:[M],anime:false,date_added:String(4-i),card:{id:x.id,type:'Movie',anime:i===0,title:x.title}}));const s=snapshot(header(),r);
 const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),transport:async()=>packet(s)});await u.open();const v=V.create(u);
 const a=v.read('/home/shelf?libraryId='+M+'&limit=2'),b=v.read('/home/shelf?libraryId='+M+'&limit=2&startIndex='+a.nextStartIndex);
 assert.deepEqual(a.items.map(x=>x.id),[r[1].id,r[2].id]);assert.equal(a.nextStartIndex,2);assert.equal(a.hasMore,true);assert.deepEqual(b.items.map(x=>x.id),[r[3].id]);assert.equal(b.hasMore,false);
});
test('MAL account-only header change notifies watch-dependent views',async()=>{
 const a=snapshot(header(),rows(2)),b=snapshot({...header(),malAccount:43,malConnection:{connected:true}},rows(2));let next=a,event;
 const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),transport:async req=>packet(next,req.revision===a.revision?a:null)});await u.open();u.subscribe(e=>event=e);next=b;await u.sync();assert.equal(event.headerChanged,true);assert.deepEqual(event.changed,[]);assert.ok(event.domains.includes('watch'));
});
test('Compact unchanged and delta keep verified header identity; full packets cannot omit it',async()=>{
 const s=snapshot(header(),rows(3)),next=snapshot(header(),rows(3).map((r,i)=>i===0?{...r,rating:8}:r));let answer=packet(s),calls=0;
 const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),transport:async req=>{calls++;assert.equal(req.compactHeader,true);return answer;}});
 await u.open();const h=u.header();answer={...packet(s,s),headerJson:''};await u.sync();assert.strictEqual(u.header(),h);answer={...packet(next,s),headerJson:''};await u.sync();assert.strictEqual(u.header(),h);assert.equal(u.get(id(1000)).rating,8);assert.equal(calls,3);
 const other=U.create({getSession:()=>({server:S,profile:A,session:'A'}),transport:async()=>({...packet(s),headerJson:''})});await assert.rejects(other.open());assert.equal(other.ready(),false);
 const altered=snapshot({...header(),languageRevision:'5'},rows(3));answer={...packet(altered,next),headerJson:''};await assert.rejects(u.sync(),/checksum/);assert.equal(u.ready(),false);
});
test('Foreground verification suspends presentation and joins a live exchange',async()=>{
 const s=snapshot(header(),rows(2));let calls=0,release;const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),transport:async()=>++calls===1?packet(s):new Promise(r=>release=r)});
 await u.open();const a=u.sync();while(!release)await new Promise(r=>setImmediate(r));const b=u.revalidate();assert.equal(u.ready(),false);assert.throws(()=>u.get(id(1000)),/not authorized/);release({...packet(s,s),headerJson:''});await Promise.all([a,b]);assert.equal(calls,2);assert.equal(u.ready(),true);
});
test('Repeated identical confirmed patch does not cancel a useful refresh',async()=>{
 const s=snapshot(header(),rows(2));let calls=0,release;const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),transport:async()=>++calls===1?packet(s):new Promise(r=>release=r)});
 await u.open();const patch={...u.get(id(1000)),rating:4};assert.equal(u.patchConfirmed({rows:[patch]}),true);const rev=u.viewRevision(),a=u.sync();while(!release)await new Promise(r=>setImmediate(r));assert.equal(u.patchConfirmed({rows:[{...patch}]}),true);assert.equal(u.viewRevision(),rev);release(packet(s,s));await a;assert.equal(calls,2);
});
test('Only an explicitly declared legacy scope permits legacy data reads',async()=>{
 const V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js');const h={...header(),legacyLibraries:[L,id(999)]};const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),transport:async()=>packet(snapshot(h,rows(2)))});await u.open();const v=V.create(u);
 assert.equal(v.legacy(L),true);assert.equal(v.legacy(id(999)),false);assert.equal(v.legacyRead('/home/shelf?libraryId='+L,'GET'),true);assert.equal(v.legacyRead('/home/shelf?libraryId='+M,'GET'),false);assert.equal(v.legacyRead('/home/pending-mal','GET'),false);assert.equal(v.legacyRead('/catalog/access','POST',{libraryId:L}),false);
});
test('Playback delta changes only the affected series and season; unrelated cards keep their identity',async()=>{
 const r=rows(4),series=r[1],season={...series,id:id(800),type:'Season',parent_series_id:series.id,title:'Sezon'};
 const base=snapshot(header(),[...r,season]);const next=snapshot(header(),[...r.map(x=>x===series?{...x,watch_status:'started'}:x),{...season,watch_status:'watched'}]);
 const requests=[];const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),transport:async req=>{requests.push(req);return requests.length===1?packet(base):packet(next,base);}});
 await u.open();const unrelated=u.get(r[0].id);let event;u.subscribe(e=>event=e);
 await u.afterMutation();assert.equal(requests.length,2);assert.equal(requests[1].fresh,true);assert.notEqual(requests[1].fullCheck,true);
 assert.deepEqual(new Set(event.changed),new Set([series.id,season.id]));assert.strictEqual(u.get(r[0].id),unrelated);assert.equal(u.get(season.id).watch_status,'watched');assert.equal(u.get(series.id).watch_status,'started');await u.open();assert.equal(requests.length,2);
});
test('Explicit full check stays explicit after a mutation',async()=>{const base=snapshot(header(),rows(2)),requests=[];const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),transport:async req=>{requests.push(req);return packet(base,requests.length>1?base:null);}});await u.open();await u.afterMutation(true);assert.equal(requests[1].fullCheck,true);});
test('Verified record delta persists only changed and removed IDs; unchanged or local overlay writes nothing',async()=>{
 const raw=rows(160),base=snapshot(header(),raw),next=snapshot(header(),raw.filter((_,i)=>i!==1).map((r,i)=>i===0?{...r,rating:3}:r));let answer=packet(base),calls=0,writes=[],deltas=[];
 const storage={read:async()=>null,write:async(...a)=>writes.push(a),writeDelta:async(...a)=>deltas.push(a)};
 const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),storage,transport:async()=>{calls++;return answer;}});
 await u.open();await u.flush();assert.equal(writes.length,1);assert.equal(writes[0][1].changed.length,160);
 const key=raw[0].id,untouched=u.get(raw[2].id);u.patchConfirmed({rows:[{...u.get(key),rating:3}]});await u.flush();assert.equal(deltas.length,0);
 answer=packet(next,base);await u.sync();await u.flush();assert.equal(writes.length,1);assert.equal(deltas.length,1);
 const [disk,previous,patch,bytes,full]=deltas[0];assert.equal(disk,S+':'+A);assert.equal(previous,base.revision);assert.equal(patch.revision,next.revision);assert.deepEqual(patch.changed.map(x=>x.id),[key]);assert.deepEqual(patch.removed,[raw[1].id]);assert.equal(full().changed.length,159);assert.ok(bytes>0);assert.strictEqual(u.get(raw[2].id),untouched);
 answer=packet(next,next);await u.sync();await u.flush();assert.equal(deltas.length,1);assert.equal(calls,3);
});

test('Failed IndexedDB write is retried on unchanged response and verified by reading storage',async()=>{
 const s=snapshot(header(),rows(3));let saved=null,attempts=0,reads=0,errors=0;
 const storage={read:async()=>{reads++;return saved},write:async(k,p)=>{if(++attempts===1)throw Error('quota');saved=p;},writeDelta:async()=>{throw Error('delta without durable base')}};
 const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),storage,onError:()=>errors++,transport:async req=>packet(s,req.revision===s.revision?s:null)});
 await u.open();await u.flush();assert.equal(attempts,1);assert.equal(errors,1);assert.equal(saved,null);
 await u.sync();await u.flush();assert.equal(attempts,2);assert.equal(saved.revision,s.revision);assert.equal(await u.flushDurable(),true);assert.ok(reads>=2);
 saved=null;assert.equal(await u.flushDurable(),true);assert.equal(attempts,3);assert.equal(saved.revision,s.revision);
});
test('Persistent IndexedDB write failure cannot report durable preparation',async()=>{
 const s=snapshot(header(),rows(2));const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),storage:{read:async()=>null,write:async()=>false},transport:async()=>packet(s)});await u.open();await u.flush();await assert.rejects(u.flushDurable(),/IndexedDB/);assert.equal(u.ready(),true);
});

test('New device displays authorized startup packet before deferred reconciliation and patches only changed rows',async()=>{
 const s=snapshot(header(),rows(2)),n=snapshot(header(),rows(2).map((r,i)=>i===0?{...r,rating:3}:r));let release,event;const requests=[];
 const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),transport:async req=>{requests.push(req);return requests.length===1?{...packet(s),reconciliationPending:true}:new Promise(r=>release=r);}});
 u.subscribe(e=>event=e);await u.open();assert.equal(requests[0].startup,true);assert.equal(u.ready(),true);assert.equal(event.reconciliationPending,true);const stable=u.get(id(1001));
 const refresh=u.sync();while(!release)await new Promise(r=>setImmediate(r));assert.equal(requests[1].startup,undefined);assert.equal(requests[1].revision,s.revision);assert.equal(u.ready(),true);assert.equal(u.get(id(1000)).rating,7);
 release(packet(n,s));await refresh;assert.equal(event.reconciliationPending,false);assert.deepEqual(event.changed,[id(1000)]);assert.strictEqual(u.get(id(1001)),stable);assert.equal(u.get(id(1000)).rating,3);
});
test('Existing IndexedDB device does not opt into first-device startup',async()=>{
 const s=snapshot(header(),rows(2));let request;const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),storage:{read:async()=>packet(s),write:async()=>{}},transport:async req=>{request=req;return packet(s,s);}});
 await u.open();assert.equal(request.startup,undefined);assert.equal(request.revision,s.revision);
});


test('Cold IndexedDB with no revision skips redundant disk reconstruction only for a complete authorized reply',async()=>{
 const s=snapshot(header(),rows(3));let reads=0,release,requests=[];
 const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),storage:{readRevision:async()=>null,read:async()=>{reads++;throw Error('unnecessary disk read')},write:async()=>{}},transport:req=>{requests.push(req);return new Promise(r=>release=r);}});
 const job=u.open();while(!release)await new Promise(r=>setImmediate(r));
 assert.equal(u.ready(),false);assert.equal(reads,0);assert.equal(requests[0].revision,null);assert.equal(requests[0].startup,true);
 release(packet(s));await job;assert.equal(u.get(id(1000)).rating,7);assert.equal(reads,0);assert.equal(requests.length,1);
});
test('Missing revision with unexpected delta or failed hint retains verified recovery',async()=>{
 const s=snapshot(header(),rows(3));
 for(const failed of [false,true]){
  let reads=0,calls=[];
  const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),storage:{readRevision:async()=>{if(failed)throw Error('hint unavailable');return null;},read:async()=>{reads++;return packet(s)},write:async()=>{}},transport:async req=>{calls.push(req);return packet(s,s);}});
  await u.open();assert.equal(reads,1);assert.equal(calls.length,2);assert.equal(calls[1].revision,s.revision);assert.equal(u.get(id(1000)).rating,7);
 }
});
test('IndexedDB revision hint overlaps authenticated sync and verified local read without early publication',async()=>{
 const s=snapshot(header(),rows(3));let releaseDisk,releaseReply;const calls=[];
 const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),storage:{
  readRevision:async()=>s.revision,read:()=>new Promise(r=>releaseDisk=r),write:async()=>{}
 },transport:req=>{calls.push(req);return new Promise(r=>releaseReply=r);}});
 const job=u.open();while(!releaseReply||!releaseDisk)await new Promise(r=>setImmediate(r));
 assert.equal(calls.length,1);assert.equal(calls[0].revision,s.revision);assert.equal(u.ready(),false);
 releaseReply(packet(s,s));await new Promise(r=>setImmediate(r));assert.equal(u.ready(),false);
 releaseDisk(packet(s));await job;assert.equal(u.ready(),true);assert.equal(u.get(id(1000)).rating,7);assert.equal(calls.length,1);
});
test('Stale revision hint and corrupted disk recover using only the verified baseline',async()=>{
 const s=snapshot(header(),rows(3)),n=snapshot(header(),rows(3).map(r=>({...r,rating:3})));
 for(const broken of [false,true]){
  const calls=[];let stored=structuredClone(packet(n));
  if(broken)stored.changed[0].json=stored.changed[0].json.replace('Tytuł','FAŁSZ');
  const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),storage:{readRevision:async()=>s.revision,read:async()=>stored,write:async()=>{}},transport:async req=>{
    calls.push(req);return packet(n,req.revision===s.revision?s:req.revision===n.revision?n:null);
  }});
  await u.open();assert.equal(calls.length,2);assert.equal(calls[0].revision,s.revision);
  assert.equal(calls[1].revision,broken?null:n.revision);assert.equal(u.get(id(1000)).rating,3);
 }
});
test('Denial during parallel local restore never opens catalogue or retries access',async()=>{
 const s=snapshot(header(),rows(2));let calls=0;
 const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),storage:{readRevision:async()=>s.revision,read:async()=>packet(s),write:async()=>{}},transport:async()=>{calls++;throw Error('HTTP 403');}});
 await assert.rejects(u.open(),/403/);assert.equal(u.ready(),false);assert.equal(calls,1);
});
test('Parallel restore cannot publish after switching profile',async()=>{
 const s=snapshot(header(),rows(2));let releaseDisk,releaseReply,session={server:S,profile:A,session:'A'};
 const u=U.create({getSession:()=>session,storage:{readRevision:async()=>s.revision,read:()=>new Promise(r=>releaseDisk=r),write:async()=>{}},transport:()=>new Promise(r=>releaseReply=r)});
 const job=u.open(),rejection=assert.rejects(job,/superseded/);
 while(!releaseReply||!releaseDisk)await new Promise(r=>setImmediate(r));
 session=null;assert.equal(u.ready(),false);releaseReply(packet(s,s));releaseDisk(packet(s));await rejection;assert.equal(u.ready(),false);
});

test('Row-local materialized shelves re-evaluate only changed IDs and keep exact membership and ordering',async()=>{
 const f=fixture(2400),u=f.create();await u.open();
 let checks=0;const options=()=>({filter:r=>{checks++;return r.library_ids.includes(L)&&r.rating>=5;},compare:(a,b)=>a.title.localeCompare(b.title),version:'L',rowLocal:true,candidateIds:f.data.filter(r=>r.library_ids.includes(L)).map(r=>r.id)});
 const first=u.view('bounded-shelf',options());assert.equal(checks,1200);assert.equal(first.length,1200);
 const changedId=id(1001),addedId=id(1000),removedId=id(1003);
 f.change(f.data.filter(r=>r.id!==removedId).map(r=>r.id===changedId?{...r,rating:2}:r.id===addedId?{...r,library_ids:[L]}:r));
 await u.sync();checks=0;const next=u.view('bounded-shelf',options());
 const expected=f.data.filter(r=>r.library_ids.includes(L)&&r.rating>=5).sort((a,b)=>a.title.localeCompare(b.title)).map(r=>r.id);
 assert.deepEqual(next,expected);assert.equal(checks,2);
 // Header changes and shuffle still use the ordinary recomputation path.
 checks=0;u.view('bounded-shelf',{...options(),shuffle:true});assert.equal(checks,1200);
 console.log('MF_CLEAN_ROW_LOCAL '+JSON.stringify({rows:2400,previousChecks:1200,changedChecks:2}));
});

test('Warm restore uses view indexes from the same snapshot read, without an extra transaction',async()=>{
 const s=snapshot(header(),rows(3));let reads=0,extra=0,release;
 const ids=[id(1000),id(1001)],version='fixture';
 const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),storage:{readRevision:async()=>s.revision,read:async(key,includeViews)=>{reads++;assert.equal(includeViews,true);return {...packet(s),localViewIndexes:[{key:'retained',version,ids,random:true}]};},readViews:async()=>{extra++;throw Error('redundant view read');},write:async()=>{}},transport:()=>new Promise(r=>release=r)});
 const job=u.open();while(!release)await new Promise(r=>setImmediate(r));assert.equal(u.ready(),false);
 release(packet(s,s));await job;assert.equal(reads,1);assert.equal(extra,0);
 const got=u.view('retained',{version,random:true,filter:()=>{throw Error('saved order was recomputed');}});assert.deepEqual(got,ids);
});

test('Combined startup read dispatches before disk reconstruction and never publishes early',async()=>{
 const s=snapshot(header(),rows(3));let releaseDisk,releaseReply;const calls=[];
 const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),storage:{readStartup:async(key,hint)=>{hint(s.revision);return new Promise(r=>releaseDisk=r);},read:async()=>{throw Error('duplicate read');},readRevision:async()=>{throw Error('duplicate revision read');},write:async()=>{}},transport:req=>{calls.push(req);return new Promise(r=>releaseReply=r);}});
 const job=u.open();while(!releaseReply||!releaseDisk)await new Promise(r=>setImmediate(r));assert.equal(calls.length,1);assert.equal(calls[0].revision,s.revision);assert.equal(u.ready(),false);
 releaseReply(packet(s,s));await new Promise(r=>setImmediate(r));assert.equal(u.ready(),false);
 releaseDisk(packet(s));await job;assert.equal(u.ready(),true);assert.equal(calls.length,1);
});
test('Combined startup read recovers from corrupt or missing snapshot and rejects denied access',async()=>{
 const s=snapshot(header(),rows(3));
 for(const mode of ['corrupt','missing','denied','failed']){
  const calls=[],u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),storage:{readStartup:async(key,hint)=>{if(mode==='failed')throw Error('IDB failed');hint(mode==='missing'?null:s.revision);if(mode==='corrupt')throw Error('corrupt local records');return mode==='missing'?null:packet(s);},write:async()=>{}},transport:async req=>{calls.push(req);if(mode==='denied')throw Error('HTTP 403');return packet(s,req.revision?s:null);}});
  if(mode==='denied'){await assert.rejects(u.open(),/403/);assert.equal(u.ready(),false);assert.equal(calls.length,1);continue;}
  await u.open();assert.equal(u.ready(),true);assert.equal(calls.length,mode==='corrupt'?2:1);assert.equal(calls.at(-1).revision,null);
 }
});
