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
 assert.equal(v.read('/catalog/access','POST',{libraryId:C,ids:[id(1000)],types:{[id(1000)]:'Movie'}}).allowed,false);assert.equal(f.calls,1);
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
 assert.equal(v.legacy(L),true);assert.equal(v.legacy(id(999)),false);assert.equal(v.legacyRead('/home/shelf?libraryId='+L,'GET'),true);assert.equal(v.legacyRead('/home/shelf?libraryId='+M,'GET'),false);assert.equal(v.legacyRead('/home/pending-mal','GET'),false);assert.equal(v.legacyRead('/catalog/access','POST',{libraryId:L}),true);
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


test('E.1 disk revision starts server authorization before full IndexedDB read; neither alone publishes',async()=>{
 const s=snapshot(header(),rows(2)),requests=[];let releaseDisk,releaseServer;
 const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),
  storage:{readRevision:async()=>s.revision,read:()=>new Promise(r=>releaseDisk=r),write:async()=>{}},
  transport:req=>{requests.push(req);return new Promise(r=>releaseServer=r);}});
 const opened=u.open();
 while(!releaseDisk||!releaseServer)await new Promise(r=>setImmediate(r));
 assert.equal(requests[0].revision,s.revision);assert.equal(u.ready(),false);
 releaseServer(packet(s,s));await new Promise(r=>setImmediate(r));assert.equal(u.ready(),false);
 assert.throws(()=>u.get(id(1000)),/not authorized/);
 releaseDisk(packet(s));await opened;assert.equal(u.get(id(1000)).rating,7);assert.equal(requests.length,1);
});
test('E.1 valid disk alone cannot publish while server is pending or denies',async()=>{
 const s=snapshot(header(),rows(2));let deny;
 const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),
  storage:{readRevision:async()=>s.revision,read:async()=>packet(s),write:async()=>{}},
  transport:()=>new Promise((r,j)=>deny=j)});
 const opened=u.open(),rejection=assert.rejects(opened,/403/);
 while(!deny)await new Promise(r=>setImmediate(r));await new Promise(r=>setImmediate(r));
 assert.equal(u.ready(),false);deny(Error('HTTP 403'));await rejection;assert.equal(u.ready(),false);
});
test('E.1 corrupted/missing or concurrently replaced disk base requests one full recovery',async()=>{
 const a=snapshot(header(),rows(2)),b=snapshot(header(),rows(2).map(r=>({...r,rating:9})));
 const corrupt=packet(a);corrupt.changed[0]={...corrupt.changed[0],json:'{}'};
 for(const disk of [null,corrupt,packet(b)]){
  const requests=[];const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),
   storage:{readRevision:async()=>a.revision,read:async()=>disk,write:async()=>{}},
   transport:async req=>{requests.push(req);return req.revision?packet(a,a):packet(b);}});
  await u.open();assert.equal(u.get(id(1000)).rating,9);assert.deepEqual(requests.map(r=>r.revision),[a.revision,null]);assert.notEqual(requests[1].startup,true);
 }
});
test('E.1 full response does not need a matching disk hint; invalid recovery never publishes',async()=>{
 const a=snapshot(header(),rows(2)),b=snapshot(header(),rows(2).map(r=>({...r,rating:9})));let calls=0;
 const options={getSession:()=>({server:S,profile:A,session:'A'}),storage:{readRevision:async()=>a.revision,read:async()=>null,write:async()=>{}}};
 const u=U.create({...options,transport:async()=>{calls++;return packet(b);}});
 await u.open();assert.equal(calls,1);assert.equal(u.get(id(1000)).rating,9);
 calls=0;const bad=U.create({...options,transport:async()=>{calls++;return packet(a,a);}});
 await assert.rejects(bad.open(),/recovery response/);assert.equal(calls,2);assert.equal(bad.ready(),false);
});
test('E.1 profile change during parallel restore discards old response and old disk',async()=>{
 const a=snapshot(header(),rows(2)),b=snapshot(header(B),rows(2,B));let session={server:S,profile:A,session:'A'},releaseDisk,releaseServer;
 const u=U.create({getSession:()=>session,
  storage:{readRevision:async key=>key.endsWith(A)?a.revision:null,read:key=>key.endsWith(A)?new Promise(r=>releaseDisk=r):Promise.resolve(null),write:async()=>{}},
  transport:async(req,{scope})=>scope.profile===A?new Promise(r=>releaseServer=r):packet(b)});
 const old=u.open(),rejected=assert.rejects(old,/superseded/);
 while(!releaseDisk||!releaseServer)await new Promise(r=>setImmediate(r));
 session={server:S,profile:B,session:'B'};assert.equal(u.ready(),false);await u.open();
 releaseDisk(packet(a));releaseServer(packet(a,a));await rejected;assert.equal(u.get(id(1000)).rating,9);
});
test('E.1 failed revision hint uses sequential verified baseline; transient parallel failure retains candidate',async()=>{
 const a=snapshot(header(),rows(2));let reads=0,calls=0;
 const legacy=U.create({getSession:()=>({server:S,profile:A,session:'A'}),storage:{readRevision:async()=>{throw Error('hint failed')},read:async()=>packet(a),write:async()=>{}},transport:async req=>{assert.equal(req.revision,a.revision);return packet(a,a);}});
 await legacy.open();assert.equal(legacy.ready(),true);
 const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),storage:{readRevision:async()=>a.revision,read:async()=>{reads++;return packet(a)},write:async()=>{}},transport:async req=>{assert.equal(req.revision,a.revision);if(++calls===1)throw Error('HTTP 503');return packet(a,a);}});
 await assert.rejects(u.open(),/503/);assert.equal(u.ready(),false);await u.open();assert.equal(reads,1);assert.equal(calls,2);
});


test('E.2 bounded partial reader waits for live proof and never loads full catalog',async()=>{
 const a=snapshot(header(),rows(2)),I=id(1000),entry=a.entries.get(I);let release,fullReads=0;
 const reader=U.createPartialReader({getSession:()=>({server:S,profile:A,session:'A'}),
  storage:{readRevision:async()=>a.revision,read:async()=>{fullReads++;throw Error('full read forbidden')},readPartial:async()=>({revision:a.revision,rows:[entry]})},
  transport:()=>new Promise(r=>release=r)});
 let completed=false;const task=reader.slice([I]).then(x=>{completed=true;return x});
 while(!release)await new Promise(r=>setImmediate(r));assert.equal(completed,false);
 release({kind:'slice',server:S,profile:A,revision:a.revision,malAccount:42,reconciliationPending:false,rows:[{id:I,hash:entry.hash}]});
 const result=await task;assert.equal(result.rows[0].rating,7);assert.equal(result.kind,'slice');assert.equal(fullReads,0);
 assert.ok(Object.isFrozen(result.rows[0]));assert.ok(!Object.hasOwn(result,'coverage'));
});
test('E.2 local row cannot satisfy mismatched or corrupt live receipt',async()=>{
 const a=snapshot(header(),rows(2)),I=id(1000),entry=a.entries.get(I);
 const proof={kind:'slice',server:S,profile:A,revision:a.revision,malAccount:42,reconciliationPending:false,rows:[{id:I,hash:entry.hash}]};
 for(const candidate of [null,{revision:'f'.repeat(64),rows:[entry]},{revision:a.revision,rows:[{...entry,json:entry.json.replace('Tytuł','FAŁSZ')}]}]){
  const reader=U.createPartialReader({getSession:()=>({server:S,profile:A,session:'A'}),
   storage:{readRevision:async()=>a.revision,readPartial:async()=>candidate},transport:async()=>proof});
  await assert.rejects(reader.slice([I]),/verified United partial row|checksum mismatch/);
 }
 const reader=U.createPartialReader({getSession:()=>({server:S,profile:A,session:'A'}),
  storage:{readRevision:async()=>a.revision,readPartial:async()=>null},transport:async()=>({...proof,rows:[{id:I,json:entry.json}]})});
 assert.equal((await reader.slice([I])).rows[0].rating,7);
});
test('E.2 startup uses live metadata and explicitly deferred resume without touching full storage',async()=>{
 const a=snapshot(header(),rows(2)),I=id(1000),entry=a.entries.get(I);
 const {coverage,...base}=header(),meta={...base,resumeItems:[{catalog_id:I,id:I}],resumeHasMore:false};
 let response={kind:'startup',server:S,profile:A,revision:a.revision,malAccount:42,reconciliationPending:false,
  metadataJson:JSON.stringify(meta),resumeDeferred:false,rows:[{id:I,json:entry.json}]};
 const reader=U.createPartialReader({getSession:()=>({server:S,profile:A,session:'A'}),transport:async()=>response});
 const result=await reader.startup();assert.equal(result.rows.length,1);assert.deepEqual(result.metadata.resumeItems,meta.resumeItems);
 response={...response,resumeDeferred:true,rows:[],metadataJson:JSON.stringify(base)};
 const deferred=await reader.startup();assert.equal(deferred.resumeDeferred,true);assert.equal(deferred.rows.length,0);
 response={...response,metadataJson:JSON.stringify(meta)};await assert.rejects(reader.startup(),/Deferred United resume leaked/);
 response={...response,metadataJson:JSON.stringify({...base,mal:{private:true}})};await assert.rejects(reader.startup(),/scope or fields/);
});
test('E.2 partial reader refuses incorrect scope, revision, IDs, denied access and invalidation',async()=>{
 const a=snapshot(header(),rows(2)),I=id(1000),entry=a.entries.get(I);
 const proof={kind:'slice',server:S,profile:A,revision:a.revision,malAccount:42,reconciliationPending:false,rows:[{id:I,json:entry.json}]};
 let response=proof,session={server:S,profile:A,session:'A'},release;
 const reader=U.createPartialReader({getSession:()=>session,transport:async()=>response});
 for(const p of [{...proof,profile:B},{...proof,revision:'a'.repeat(64)},{...proof,rows:[]},{...proof,rows:[{id:id(1001),json:entry.json}]}]){
  response=p;await assert.rejects(reader.slice([I],a.revision),/Invalid/);
 }
 const denied=U.createPartialReader({getSession:()=>session,transport:async()=>{throw Error('HTTP 403')}});
 await assert.rejects(denied.slice([I]),/403/);
 const slow=U.createPartialReader({getSession:()=>session,transport:()=>new Promise(r=>release=r)});
 let task=slow.slice([I]),reject=assert.rejects(task,/superseded/);while(!release)await new Promise(r=>setImmediate(r));slow.invalidate();release(proof);await reject;
 release=null;task=slow.slice([I]);reject=assert.rejects(task,/superseded/);while(!release)await new Promise(r=>setImmediate(r));session={...session,profile:B};release(proof);await reject;
});


test('E.3 complete partial view is pinned to startup and uses existing latest ordering',async()=>{
 const V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js'),I=id(1000),J=id(1001);
 const r=[{...rows(2)[0],id:I,library_ids:[M],shelf_ids:[M],date_added:'2025-01-01',card:{id:I,type:'Movie',anime:false,title:'Old'}},
  {...rows(2)[0],id:J,library_ids:[M],shelf_ids:[M],date_added:'2026-01-01',card:{id:J,type:'Movie',anime:false,title:'New'}}];
 const a=snapshot(header(),r),{coverage,...meta}=header(),key='library:'+M;
 const scope={server:S,profile:A,revision:a.revision,malAccount:42,reconciliationPending:false};
 let response={kind:'view',...scope,key,offset:0,nextOffset:null,rows:[...a.entries.values()]},calls=[];
 const reader=U.createPartialReader({getSession:()=>({server:S,profile:A,session:'A'}),transport:async req=>{calls.push(req);return response;}});
 const startup={kind:'startup',...scope,metadata:meta};
 const p=await reader.view(key,a.revision),shelf=V.partialShelf(startup,p,M,1);
 assert.equal(shelf.items[0].id,J);assert.equal(shelf.hasMore,true);assert.equal(calls[0].key,key);
 assert.equal(V.partialShelf({...startup,malAccount:9},p,M),undefined);
 assert.equal(V.partialShelf({...startup,revision:'f'.repeat(64)},p,M),undefined);
 assert.equal(V.partialShelf(startup,p,L),undefined);
 response={...response,nextOffset:2};await assert.rejects(reader.view(key,a.revision),/Incomplete/);
 response={...response,nextOffset:null,reconciliationPending:true};await assert.rejects(reader.view(key,a.revision),/Incomplete/);
 response={...response,reconciliationPending:false,rows:[]};assert.deepEqual(V.partialShelf(startup,await reader.view(key,a.revision),M).items,[]);
});
test('E.3 independent view requests neither wait for nor publish a full projection',async()=>{
 const a=snapshot(header(),rows(2)),scope={server:S,profile:A,revision:a.revision,malAccount:42,reconciliationPending:false};
 const pending=new Map(),reader=U.createPartialReader({getSession:()=>({server:S,profile:A,session:'A'}),
  transport:req=>new Promise(resolve=>pending.set(req.key,resolve))});
 const first=reader.view('library:'+L,a.revision),second=reader.view('library:'+M,a.revision);
 while(pending.size!==2)await new Promise(r=>setImmediate(r));
 pending.get('library:'+M)({kind:'view',...scope,key:'library:'+M,offset:0,nextOffset:null,rows:[]});
 assert.equal((await second).key,'library:'+M);
 const rejected=assert.rejects(first,/superseded/);reader.invalidate();
 pending.get('library:'+L)({kind:'view',...scope,key:'library:'+L,offset:0,nextOffset:null,rows:[]});
 await rejected;
});


test('E.3 partial shelf uses exact full-store ID tie break and rejects mismatched card scope',()=>{
 const V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js'),I=id(1000),J=id(1001),rev='a'.repeat(64);
 const make=id=>({id,type:'Movie',nativeType:'Movie',library_ids:[M],shelf_ids:[M],date_added:'2026-01-01',card:{id,type:'Movie',anime:false,title:id}});
 const common={server:S,profile:A,revision:rev,malAccount:42,reconciliationPending:false},startup={kind:'startup',...common,metadata:header()};
 const page={kind:'view',...common,key:'library:'+M,offset:0,nextOffset:null,rows:[make(J),make(I)]};
 assert.deepEqual(V.partialShelf(startup,page,M).items.map(x=>x.id),[I,J]);
 assert.equal(V.partialShelf(startup,{...page,rows:[{...make(I),shelf_ids:[L]}]},M),undefined);
});
test('E.3 home preview is cleared on suspension and normal render resumes after full authorization',async()=>{
 const fs=require('node:fs'),vm=require('node:vm');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=source.indexOf('  function clearPartialProposalNodes('),end=source.indexOf('  function partialCurrent(',start);
 assert.ok(start>=0&&end>start);
 let invalidated=0,cleared=0,blocked=0,painted=0,registryRead=0;
 const row={partialPreview:true,loaded:true,offset:10,hasMore:true,mode:'latest',section:{isConnected:true},busy:false,
  rail:{clear(){cleared++}},scroll:{replaceChildren(){}}};
 const state={partial:{invalidate(){invalidated++}},partialStart:Promise.resolve(),partialTimer:0,partialRegistry:true,dirty:false,
  store:{ready:()=>true}};
 const ctx={rows:new Map([[IForTest(),row]]),clearTimeout,queueMicrotask,own:()=>({}),blockUnitedPresentation:b=>blocked+=+b,
  unitedSessionAlive:()=>true,loadShelf:()=>{painted++},homeRoot:{isConnected:true},epoch:1,isCurrent:()=>true,loadLibraries:()=>{registryRead++;return Promise.resolve()}};
 function IForTest(){return 'row'}
 vm.runInNewContext(source.slice(start,end),ctx);
 ctx.stopUnitedPartial(state,false,true);
 assert.equal(invalidated,1);assert.equal(cleared,1);assert.equal(blocked,1);
 assert.equal(row.loaded,false);assert.equal(row.partialReload,true);assert.equal(row.hasMore,false);assert.equal(state.partial,null);
 ctx.stopUnitedPartial(state,true);await new Promise(r=>setImmediate(r));
 assert.equal(painted,1);assert.equal(registryRead,1);assert.equal(row.partialReload,false);assert.equal(state.partialRegistry,false);
});


test('E.3b ranked library prefix is not a complete view and never advertises continuation',async()=>{
 const V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js'),I=id(1000),J=id(1001);
 const r=[{...rows(2)[0],id:I,library_ids:[M],shelf_ids:[M],date_added:'2026-01-01T00:00:00Z',card:{id:I,type:'Movie',anime:false,title:'New'}},
  {...rows(2)[0],id:J,library_ids:[M],shelf_ids:[M],date_added:'2025-01-01T00:00:00Z',card:{id:J,type:'Movie',anime:false,title:'Old'}}];
 const a=snapshot(header(),r),{coverage,...meta}=header(),key='library:'+M,common={server:S,profile:A,revision:a.revision,malAccount:42,reconciliationPending:false};
 let response={kind:'latest',...common,key,offset:0,nextOffset:null,rows:[...a.entries.values()]},request;
 const reader=U.createPartialReader({getSession:()=>({server:S,profile:A,session:'A'}),transport:async req=>{request=req;return response;}});
 const startup={kind:'startup',...common,metadata:meta};
 const p=await reader.latest(key,a.revision),shelf=V.partialShelf(startup,p,M,10);
 assert.equal(request.kind,'latest');assert.deepEqual(shelf.items.map(x=>x.id),[I,J]);assert.equal(shelf.hasMore,false);
 assert.equal(V.partialShelf(startup,{...p,rows:[...p.rows].reverse()},M,10),undefined);
 assert.equal(V.partialShelf(startup,p,M,5),undefined);
 response={...response,nextOffset:10};await assert.rejects(reader.latest(key,a.revision),/Incomplete/);
 response={...response,nextOffset:null,rows:Array(11).fill(response.rows[0])};await assert.rejects(reader.latest(key,a.revision),/Incomplete/);
});


const proposalV=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js');
const proposalRules=require('../../src/Jellyfin.Plugin.MisioFlix/Web/catalog-rules.js');
function proposalFixture(){
 const key='genre:'+JSON.stringify([['fantasy'],false,true,[],[]]),custom='custom:'+id(999);
 const definition={key:custom,name:'Moja',sort:'random',status:'started',audio:'pl',libraries:[]};
 const prefs={genres:['Fantasy'],genreOrder:[key,custom],genreLanguages:{[key]:['pl_audio','other_subtitles']},customCarousels:[definition]};
 const r=rows(4).map((x,i)=>({...x,nativeType:x.type,date_added:'2026-01-0'+(i+1),card:{id:x.id,type:x.type,anime:x.anime,title:x.title},
   pl_audio:i===1,en_subtitles:i===0,other_audio:i===2,watch:{anime:x.anime,watchStatus:i===0?'started':'watched',localState:x.anime?'watched':null}}));
 const a=snapshot(header(),r),common={server:S,profile:A,revision:a.revision,malAccount:42,reconciliationPending:false};
 const startup={kind:'startup',...common,metadata:{...header(),carouselRules:structuredClone(prefs)}};
 const page={kind:'view',...common,key,offset:0,nextOffset:null,rows:r};
 const plans=proposalV.partialProposalPlans(startup,prefs);
 const filters={anime:true,audio:'default',subtitles:'default',watch:'all'};
 return {key,custom,definition,prefs,r,a,startup,page,plans,filters};
}
test('E.3c proposal plans use exact saved genre and custom predicate, layout order and supported mode',()=>{
 const f=proposalFixture();assert.deepEqual(f.plans.map(p=>p.key),[f.key,f.custom]);
 assert.equal(f.plans[0].label,'Fantasy');assert.equal(f.plans[1].label,'Moja');
 const edited={...f.prefs,customCarousels:[{...f.definition,status:'completed'}]};
 assert.deepEqual(proposalV.partialProposalPlans(f.startup,edited).map(x=>x.key),[f.key]);
 assert.deepEqual(proposalV.partialProposalPlans(f.startup,{...f.prefs,genreOrder:[]}),[]);
 assert.deepEqual(proposalV.partialProposalPlans(f.startup,f.prefs,new Map([[f.key,{mode:'alpha'}],[f.custom,{scroll:20}]])),[]);
 const hidden={...f.prefs,customCarousels:[{...f.definition,hidden:true}]};
 assert.deepEqual(proposalV.partialProposalPlans(f.startup,hidden).map(x=>x.key),[f.key]);
});
test('E.3c default saved OR tracks and explicit global language override match full rules',()=>{
 const f=proposalFixture(),order=(k,p)=>p.reverse(),read=filters=>proposalV.partialProposal(f.startup,f.page,f.plans[0],filters,proposalRules,order);
 assert.deepEqual(read(f.filters).items.map(x=>x.id),[f.r[1].id,f.r[0].id]);
 assert.deepEqual(read({...f.filters,audio:'all'}).items.map(x=>x.id),f.r.slice().reverse().map(x=>x.id));
 assert.deepEqual(read({...f.filters,audio:'original',subtitles:'all'}).items.map(x=>x.id),[f.r[2].id]);
 assert.deepEqual(read({...f.filters,anime:false}).items.map(x=>x.id),[f.r[0].id]);
 assert.equal(read(f.filters).order.length,4);assert.equal(read(f.filters).hasMore,false);
});
test('E.3c native/local watch status uses shared frame rules; dependent MAL or unknown state falls back',()=>{
 const f=proposalFixture(),filters={...f.filters,audio:'all',watch:'completed'},order=(k,p)=>p;
 const read=(page=f.page)=>proposalV.partialProposal(f.startup,page,f.plans[0],filters,proposalRules,order);
 assert.deepEqual(read().items.map(x=>x.id),f.r.slice(1).map(x=>x.id));
 assert.equal(read({...f.page,rows:f.r.map((r,i)=>i===1?{...r,watch:{anime:true,watchStatus:'watched'}}:r)}),undefined);
 assert.equal(read({...f.page,rows:f.r.map((r,i)=>i===2?{...r,watch:null}:r)}),undefined);
});
test('E.3c custom membership uses complete view and filtered random pool; reject partial or foreign page',()=>{
 const f=proposalFixture(),page={...f.page,key:f.custom,rows:f.r.slice(0,2)},filters={...f.filters,audio:'pl'},order=(k,p)=>p;
 const read=(p=page)=>proposalV.partialProposal(f.startup,p,f.plans[1],filters,proposalRules,order);
 assert.deepEqual(read().items.map(x=>x.id),[f.r[1].id]);assert.deepEqual(read().order,[f.r[1].id]);
 for(const p of [{...page,nextOffset:2},{...page,kind:'latest'},{...page,profile:B},{...page,revision:'f'.repeat(64)},
  {...page,reconciliationPending:true},{...page,rows:[{...f.r[1],library_ids:[C]}]}])assert.equal(read(p),undefined);
});
test('E.3c latest preview defers ambiguous stable ties; exact random pool handoff preserves full order only',()=>{
 const f=proposalFixture(),plan={...f.plans[0],mode:'latest'},order=(k,p)=>p,filters={...f.filters,audio:'all'};
 const r=proposalV.partialProposal(f.startup,f.page,plan,filters,proposalRules,order);
 assert.deepEqual(r.items.map(x=>x.id),f.r.slice().reverse().map(x=>x.id));
 assert.equal(proposalV.partialProposal(f.startup,{...f.page,rows:f.r.map(x=>({...x,date_added:'same'}))},plan,filters,proposalRules,order),undefined);
 const ids=f.r.slice().reverse().map(x=>x.id);
 assert.deepEqual(proposalV.adoptProposalOrder(f.r,ids),f.r.slice().reverse());
 assert.equal(proposalV.adoptProposalOrder(f.r.slice(1),ids),null);
 assert.equal(proposalV.adoptProposalOrder(f.r,[...ids.slice(1),id(9999)]),null);
});
test('E.3c preview DOM and random order are removed on denial, only exact full handoff survives',()=>{
 const fs=require('node:fs'),vm=require('node:vm');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=source.indexOf('  function clearPartialProposalNodes('),end=source.indexOf('  function stopUnitedPartial(',start);
 assert.ok(start>=0&&end>start);
 let removed=0;const ctx={};vm.runInNewContext(source.slice(start,end),ctx);
 const state={partialProposalNodes:new Map([['a',{remove(){removed++}}]]),partialProposalOrders:{revision:'r',orders:new Map()}};
 assert.equal(ctx.clearPartialProposalNodes(state,true),true);assert.equal(removed,1);assert.equal(state.partialProposalNodes,null);assert.ok(state.partialProposalOrders);
 ctx.clearPartialProposalNodes(state);assert.equal(state.partialProposalOrders,null);
});


test('E.3c production sorted rule seal does not override personal rail layout order',()=>{
 const f=proposalFixture(),ruleSeal={...f.startup.metadata.carouselRules,genreOrder:[...f.prefs.genreOrder].sort(),genres:[...f.prefs.genres].sort()};
 const start={...f.startup,metadata:{...f.startup.metadata,carouselRules:ruleSeal}};
 assert.deepEqual(proposalV.partialProposalPlans(start,f.prefs).map(p=>p.key),[f.key,f.custom]);
 assert.deepEqual(proposalV.partialProposalPlans(start,{...f.prefs,genreOrder:[f.custom,f.key]}).map(p=>p.key),[f.custom,f.key]);
 assert.deepEqual(proposalV.partialProposalPlans(start,{...f.prefs,genres:['Comedy']}),[]);
 const allTracks=['pl_audio','pl_subtitles','other_audio','en_subtitles'];
 const s={...start,metadata:{...start.metadata,carouselRules:{...ruleSeal,genreLanguages:{[f.key]:allTracks}}}};
 assert.deepEqual(proposalV.partialProposalPlans(s,{...f.prefs,genreLanguages:{}})[0].savedTracks,[]);
});


test('E.3c.2 queue handles all twelve rails, refills immediately and reprioritizes at dispatch',async()=>{
 const q=U.createPreviewQueue(3),started=[],finish=new Map(),priorities=Array.from({length:12},(_,i)=>i);
 let active=0,peak=0;
 const jobs=priorities.map((_,i)=>q.enqueue(()=>new Promise(resolve=>{started.push(i);peak=Math.max(peak,++active);finish.set(i,()=>{active--;resolve(i)});}),()=>priorities[i]));
 const tick=()=>new Promise(r=>setImmediate(r));await tick();
 assert.deepEqual(started,[0,1,2]);assert.equal(q.stats().waiting,9);
 priorities[11]=-1;finish.get(1)();finish.delete(1);await tick();
 assert.deepEqual(started,[0,1,2,11]);assert.equal(peak,3);
 while(q.stats().active||q.stats().waiting){
  for(const [i,done] of [...finish]){finish.delete(i);done();}
  await tick();
  if(q.stats().active===0&&q.stats().waiting===0)break;
 }
 assert.deepEqual(await Promise.all(jobs),Array.from({length:12},(_,i)=>i));
 assert.equal(new Set(started).size,12);assert.equal(peak,3);
});
test('E.3c.2 failed or cancelled preview does not stall other rails; close settles waiting',async()=>{
 const q=U.createPreviewQueue(1);let release,ran=0;
 const first=q.enqueue(()=>new Promise((_,reject)=>release=reject));
 const rejected=assert.rejects(first,/fail/);
 const second=q.enqueue(()=>++ran,()=>1,()=>false);
 const third=q.enqueue(()=>++ran,()=>2);
 await new Promise(r=>setImmediate(r));release(Error('fail'));await rejected;
 assert.equal(await second,null);assert.equal(await third,1);
 let done;const running=q.enqueue(()=>new Promise(r=>done=r)),waiting=q.enqueue(()=>++ran);
 await new Promise(r=>setImmediate(r));q.close();
 assert.equal(await waiting,null);assert.equal(await q.enqueue(()=>++ran),null);
 done('stale');assert.equal(await running,null);assert.equal(ran,1);
});
test('E.3c.2 large proposal latest requires no residual and never publishes a full random pool',()=>{
 const f=proposalFixture(),plan={...f.plans[0],mode:'latest'},filters={...f.filters,audio:'all'};
 const key=proposalV.partialProposalRankKey(plan,filters);
 assert.equal(key,f.key);assert.equal(proposalV.partialProposalRankKey(plan,f.filters),'genre-lang:'+f.key);
 assert.equal(proposalV.partialProposalRankKey({...plan,mode:'random'},filters),null);
 for(const filter of [{...filters,anime:false},{...filters,audio:'pl'},{...filters,watch:'started'}])
  assert.equal(proposalV.partialProposalRankKey(plan,filter),null);
 const page={...f.page,kind:'latest',rows:f.r.slice().reverse()};
 const r=proposalV.partialRankedProposal(f.startup,page,plan,filters,proposalRules);
 assert.deepEqual(r.items.map(x=>x.id),f.r.slice().reverse().map(x=>x.id));
 assert.equal(r.hasMore,false);assert.equal(r.order,undefined);
 assert.equal(proposalV.partialRankedProposal(f.startup,{...page,rows:f.r},plan,filters,proposalRules),undefined);
 assert.equal(proposalV.partialRankedProposal(f.startup,{...page,key:'genre-lang:'+f.key},plan,filters,proposalRules),undefined);
 const saved={...page,key:'genre-lang:'+f.key,rows:[f.r[1],f.r[0]]};
 assert.equal(proposalV.partialRankedProposal(f.startup,saved,plan,f.filters,proposalRules).items.length,2);
 assert.equal(proposalV.partialRankedProposal(f.startup,{...saved,rows:[f.r[2],f.r[1]]},plan,f.filters,proposalRules),undefined);
});


test('E.3c.2 authorization denial survives queue closure; no normal fallback on denial',async()=>{
 const q=U.createPreviewQueue(1);let deny;
 const active=q.enqueue(()=>new Promise((_,reject)=>deny=()=>{q.close();reject(Error('HTTP 403'));}));
 const rejection=assert.rejects(active,/403/);
 const waiting=q.enqueue(()=>{throw Error('must not run')});
 await new Promise(r=>setImmediate(r));deny();
 await rejection;assert.equal(await waiting,null);
});


test('E.3c.2b seeded prefix equals full eligible permutation and cannot masquerade as full pool',()=>{
 const f=proposalFixture(),seed='0123456789abcdef0123456789abcdef',plan={...f.plans[0],mode:'random'};
 const pool=Array.from({length:60},(_,i)=>({...f.r[0],id:id(4000+i),card:{...f.r[0].card,id:id(4000+i)},pl_audio:i%3!==0}));
 const filter={...f.filters,audio:'pl'},req=proposalV.partialPrefixRequest(plan,filter);
 assert.deepEqual(req,{key:f.key,kind:'random',limit:25});
 const ranked=proposalV.seededProposalOrder(pool,seed,U.sha256);
 const prefix={...f.page,kind:'random',seed,limit:25,rows:ranked.slice(0,25)};
 const result=proposalV.partialFilteredPrefix(f.startup,prefix,plan,filter,proposalRules,U.sha256);
 const eligible=pool.filter(x=>x.pl_audio);
 assert.deepEqual(result.items.map(x=>x.id),ranked.filter(x=>x.pl_audio).slice(0,10).map(x=>x.id));
 assert.equal(result.order,undefined);assert.equal(result.hasMore,false);
 assert.deepEqual(proposalV.adoptSeededProposalOrder(pool.slice().reverse(),eligible,result,U.sha256),ranked);
 assert.equal(proposalV.adoptSeededProposalOrder(pool,eligible.filter(r=>r.id!==result.prefix[0]),result,U.sha256),null);
 assert.equal(proposalV.partialFilteredPrefix(f.startup,{...prefix,rows:prefix.rows.slice().reverse()},plan,filter,proposalRules,U.sha256),undefined);
 assert.equal(proposalV.partialFilteredPrefix(f.startup,{...prefix,rows:prefix.rows.map(r=>({...r,pl_audio:false}))},plan,filter,proposalRules,U.sha256),undefined);
 const complete={...prefix,rows:ranked.slice(0,3)};
 assert.ok(proposalV.partialFilteredPrefix(f.startup,complete,plan,filter,proposalRules,U.sha256));
});
test('E.3c.2b latest residual filter requires a filled prefix or complete small view',()=>{
 const f=proposalFixture(),plan={...f.plans[0],mode:'latest'},filters={...f.filters,audio:'pl'};
 const pool=Array.from({length:25},(_,i)=>({...f.r[0],id:id(5000+i),card:{...f.r[0].card,id:id(5000+i)},date_added:'2026-01-'+String(25-i).padStart(2,'0'),pl_audio:i%2===0}));
 const page={...f.page,kind:'latest',limit:25,rows:pool};
 assert.deepEqual(proposalV.partialFilteredPrefix(f.startup,page,plan,filters,proposalRules,U.sha256).items.map(x=>x.id),pool.filter(x=>x.pl_audio).slice(0,10).map(x=>x.id));
 assert.equal(proposalV.partialFilteredPrefix(f.startup,{...page,rows:pool.map(r=>({...r,pl_audio:false}))},plan,filters,proposalRules,U.sha256),undefined);
 assert.equal(proposalV.partialFilteredPrefix(f.startup,{...page,rows:pool.slice().reverse()},plan,filters,proposalRules,U.sha256),undefined);
});
test('E.3c.2b random transport binds seed, revision, request limit and rejects wrong receipt',async()=>{
 const f=proposalFixture(),a=f.a,seed='0123456789abcdef0123456789abcdef';
 let request,response={...f.page,kind:'random',seed,limit:25,rows:[...a.entries.values()]};
 const reader=U.createPartialReader({getSession:()=>({server:S,profile:A,session:'A'}),transport:async req=>{request=req;return response}});
 const p=await reader.random(f.key,a.revision,seed,25);
 assert.equal(request.seed,seed);assert.equal(request.limit,25);assert.equal(p.seed,seed);assert.equal(p.limit,25);
 response={...response,seed:'11111111111111111111111111111111'};await assert.rejects(reader.random(f.key,a.revision,seed,25),/Incomplete/);
 response={...response,seed,limit:10};await assert.rejects(reader.random(f.key,a.revision,seed,25),/Incomplete/);
 await assert.rejects(reader.random(f.key,a.revision,'bad',25),/rank request/);
});


test('E.3c.3a history uses actual playback index for genre, facts for custom, and exact finish/rewatch counts',()=>{
 const f=proposalFixture(),filters={...f.filters,audio:'all'};
 const pool=f.r.map((r,i)=>({...r,type:'Series',nativeType:'Series',card:{...r.card,type:'Series'},
   history:{id:r.id,type:'Series',lastPlayed:'2026-02-0'+(i+1)+'T00:00:00Z'},
   facts:{id:r.id,type:'Series',last_played:'2026-01-0'+(4-i)+'T00:00:00+00:00',watch_status:i===3?'watched':'started',remaining:[5,1,1,0][i],completed_count:[1,3,2,0][i]}}));
 const read=(kind,mode,rows=pool)=>{const plan={...f.plans[kind==='genre'?0:1],mode};return proposalV.partialProposal(f.startup,{...f.page,key:plan.key,rows},plan,filters,proposalRules,()=>{throw Error('history must not shuffle')});};
 assert.deepEqual(read('genre','recent').items.map(x=>x.id),pool.slice().reverse().map(x=>x.id));
 assert.deepEqual(read('custom','recent').items.map(x=>x.id),pool.map(x=>x.id));
 assert.deepEqual(read('custom','oldest-played').items.map(x=>x.id),pool.slice().reverse().map(x=>x.id));
 assert.deepEqual(read('genre','finish').items.map(x=>x.id),[pool[1].id,pool[2].id,pool[0].id]);
 assert.deepEqual(read('custom','rewatches').items.map(x=>x.id),[pool[1].id,pool[2].id,pool[0].id,pool[3].id]);
 assert.equal(read('genre','recent',pool.map(r=>({...r,history:{...r.history,lastPlayed:pool[0].history.lastPlayed}}))),undefined);
 assert.equal(read('custom','finish',pool.map((r,i)=>i===1?{...r,facts:null}:r)),undefined);
 const plan={...f.plans[0],mode:'recent'},req=proposalV.partialPrefixRequest(plan,filters);
 assert.deepEqual(req,{key:f.key,kind:'history',limit:10,mode:'recent'});
 const page={...f.page,kind:'history',mode:'recent',limit:10,rows:pool.slice().reverse()};
 assert.deepEqual(proposalV.partialFilteredPrefix(f.startup,page,plan,filters,proposalRules,U.sha256).items.map(x=>x.id),pool.slice().reverse().map(x=>x.id));
 assert.equal(proposalV.partialFilteredPrefix(f.startup,{...page,mode:'finish'},plan,filters,proposalRules,U.sha256),undefined);
 assert.equal(proposalV.partialFilteredPrefix(f.startup,{...page,rows:pool},plan,filters,proposalRules,U.sha256),undefined);
});
test('E.3c.3a history rank transport binds mode and limit, never accepts another mode',async()=>{
 const f=proposalFixture();let request,response={...f.page,kind:'history',mode:'finish',limit:10,rows:[...f.a.entries.values()]};
 const reader=U.createPartialReader({getSession:()=>({server:S,profile:A,session:'A'}),transport:async req=>{request=req;return response}});
 const p=await reader.history(f.key,f.a.revision,'finish');
 assert.equal(request.mode,'finish');assert.equal(p.mode,'finish');
 response={...response,mode:'recent'};await assert.rejects(reader.history(f.key,f.a.revision,'finish'),/Incomplete/);
 await assert.rejects(reader.history(f.key,f.a.revision,'invalid'),/history mode/);
});


test('E.3c.3b authorized scoped MAL receipts preserve local precedence and mixed resume state',()=>{
 const f=proposalFixture(),plan={...f.plans[0],mode:'random'},filters={...f.filters,audio:'all',watch:'completed'};
 const r=f.r.map((row,i)=>({...row,watch:{anime:true,malId:101+i,resuming:i===0,localState:i===2?'watched':i===3?'started':null}}));
 const page={...f.page,rows:r,malFrames:{101:'completed',102:'absent'}};
 const read=(watch,p=page)=>proposalV.partialProposal(f.startup,p,plan,{...filters,watch},proposalRules,(_k,pool)=>pool);
 assert.deepEqual(read('completed').items.map(x=>x.id),[r[0].id,r[2].id]);
 assert.deepEqual(read('started').items.map(x=>x.id),[r[0].id,r[3].id]);
 assert.deepEqual(read('unwatched').items.map(x=>x.id),[r[1].id]);
 assert.equal(read('completed',{...page,malFrames:{101:'completed'}}),undefined);
 assert.equal(read('completed',{...page,malFrames:{101:'unknown',102:'absent'}}),undefined);
 assert.equal(read('completed',{...page,malAccount:0}),undefined);
 assert.equal(read('completed',{...page,malFrames:null}),undefined);
});
test('E.3c.3b transport binds exact MAL receipt set to selected authorized rows and account',async()=>{
 const f=proposalFixture(),r=f.r.map((row,i)=>({...row,watch:{anime:true,malId:101+i,localState:i===1?'watched':null,resuming:i===0}}));
 const a=snapshot(header(),r);let request;
 const base={...f.page,revision:a.revision,rows:[...a.entries.values()],malFrames:{101:'completed',103:'absent',104:'on_hold'}};
 let response=base;
 const reader=U.createPartialReader({getSession:()=>({server:S,profile:A,session:'A'}),transport:async req=>{request=req;return response}});
 const p=await reader.view(f.key,a.revision,true);
 assert.equal(request.includeMalFrames,true);assert.deepEqual(p.malFrames,base.malFrames);assert.ok(Object.isFrozen(p.malFrames));
 for(const bad of [{...base,malFrames:{...base.malFrames,102:'watching'}},{...base,malFrames:{101:'completed'}},
   {...base,malFrames:{...base.malFrames,104:'unknown'}},{...base,malAccount:0},{...base,profile:B}]){
  response=bad;await assert.rejects(reader.view(f.key,a.revision,true),/Invalid/);
 }
 response=base;await assert.rejects(reader.view(f.key,a.revision),/Unexpected/);
 response={...base,malFrames:null};assert.equal((await reader.view(f.key,a.revision)).malFrames,undefined);
 await assert.rejects(reader.slice([r[0].id],null,true),/MAL frame request/);
});


test('E.4c.1 keyed rail reconciliation preserves identical card entries, rejects stale content and removes absent IDs',()=>{
 const V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js');
 const a={id:id(5001),type:'Movie',title:'A',watchStatus:'unwatched'},b={id:id(5002),type:'Movie',title:'B'},c={id:id(5003),type:'Movie',title:'C'},d={id:id(5004),type:'Movie',title:'D'};
 const previous=[a,b,c].map(item=>({item,mode:'latest',node:{id:item.id}}));
 const updated={...a,watchStatus:'watched'};
 const plan=V.reconcileRailEntries(previous,[{...b},updated,d],'latest');
 assert.equal(plan.next[0].entry,previous[1]);assert.equal(plan.next[0].reused,true);
 assert.equal(plan.next[1].reused,false);assert.equal(plan.next[1].entry.node,null);
 assert.equal(plan.next[2].reused,false);assert.deepEqual(plan.removed,[previous[0],previous[2]]);
 assert.equal(V.reconcileRailEntries(previous,[b,b],'latest'),null);
 assert.equal(V.reconcileRailEntries(previous,[b],'random').next[0].reused,false);
 assert.equal(V.reconcileRailEntries(previous,[],'latest').removed.length,3);
});
test('E.4c.1 short rail patches actual DOM identities without replacing unaffected nodes or resetting scroll',()=>{
 const fs=require('node:fs'),vm=require('node:vm');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=source.indexOf('  function shelfWindow(row){'),end=source.indexOf('  function connectShelfNavigation(',start);
 assert.ok(start>=0&&end>start);
 let created=0,removed=0;
 const scroll={children:[],dataset:{},isConnected:true,clientWidth:500,scrollLeft:123,addEventListener(){},
  appendChild(n){this.insertBefore(n,null)},insertBefore(n,before){if(n.parentNode)n.remove(false);const at=before?this.children.indexOf(before):this.children.length;this.children.splice(at,0,n);n.parentNode=this;},
  replaceChildren(){throw Error('must not replace whole rail')}};
 function node(item){created++;return {item,parentNode:null,classList:{contains:k=>k==='mf-home-card',add(){}},remove(count=true){if(this.parentNode){this.parentNode.children.splice(this.parentNode.children.indexOf(this),1);this.parentNode=null;if(count)removed++;}}};}
 const ctx={window:{MisioFlixUnitedViews:require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js')},compactId:x=>x,makeCard:node,historyCard:node,clearTimeout,cancelAnimationFrame(){},navigator:{}};
 vm.runInNewContext(source.slice(start,end),ctx);
 const row={scroll,mode:'latest'},rail=ctx.shelfWindow(row);
 const a={id:id(6001),title:'A'},b={id:id(6002),title:'B'},c={id:id(6003),title:'C'};
 const na=node(a),nb=node(b);scroll.appendChild(na);scroll.appendChild(nb);rail.record(na,a,'latest');rail.record(nb,b,'latest');
 const result=rail.reconcile([b,{...a,title:'Changed'},c],'latest');
 assert.equal(scroll.children[0],nb);assert.notEqual(scroll.children[1],na);assert.equal(created,4);assert.equal(removed,1);
 assert.equal(result.get(b.id).node,nb);assert.equal(scroll.scrollLeft,123);
 rail.reconcile([b,c],'latest');assert.equal(scroll.children[0],nb);assert.equal(created,4);
});


test('E.4c.1 committed impact targets resume and watchlist independently; account change invalidates both',async()=>{
 const r=rows(4),h={...header(),resume:{items:[{catalog_id:r[0].id,id:r[0].id}],hidden:[{catalog_id:r[2].id,id:r[2].id}]}};
 r[1].plannedAt='2026-01-01T00:00:00Z';
 let prior=null,current=snapshot(h,r),event;
 const u=U.create({getSession:()=>({server:S,profile:A,session:'A'}),transport:async req=>packet(current,req.revision===prior?.revision?prior:null)});
 await u.open();u.subscribe(e=>event=e);
 const change=async(header,rows,expected)=>{prior=current;current=snapshot(header,rows);await u.sync();assert.deepEqual(new Set(event.panels),new Set(expected));};
 let changed=r.map((x,i)=>i===3?{...x,title:'Unrelated'}:x);
 await change(h,changed,[]);
 changed=changed.map((x,i)=>i===0?{...x,rating:1}:x);await change(h,changed,['resume']);
 changed=changed.map((x,i)=>i===1?{...x,rating:1}:x);await change(h,changed,['watchlist']);
 changed=changed.map((x,i)=>i===2?{...x,rating:1}:x);await change(h,changed,['resume']);
 changed=changed.map((x,i)=>i===1?{...x,plannedAt:null}:x);await change(h,changed,['watchlist']);
 const updated={...h,resume:{...h.resume,items:[]}};await change(updated,changed,['resume']);
 await change({...updated,malAccount:43},changed,['resume','watchlist']);
});
test('E.4c.1 virtual rail keeps mounted nodes and moves the scroll anchor after insertion',()=>{
 const fs=require('node:fs'),vm=require('node:vm');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=source.indexOf('  function shelfWindow(row){'),end=source.indexOf('  function connectShelfNavigation(',start);
 let created=0,clears=0;
 function node(item=null){
  if(item)created++;
  return {item,style:{},parentNode:null,offsetHeight:150,classList:{contains:k=>!!item&&k==='mf-home-card',add(){}},
   setAttribute(){},contains(){return false},getBoundingClientRect:()=>({width:90}),
   get nextSibling(){return this.parentNode?.children[this.parentNode.children.indexOf(this)+1]||null},
   remove(){if(this.parentNode){this.parentNode.children.splice(this.parentNode.children.indexOf(this),1);this.parentNode=null;}}};
 }
 const scroll={children:[],dataset:{},isConnected:true,clientWidth:500,scrollLeft:0,addEventListener(){},
  appendChild(n){this.insertBefore(n,null)},insertBefore(n,before){if(n===before)return;if(n.parentNode)n.remove();const at=before?this.children.indexOf(before):this.children.length;assert.ok(at>=0);this.children.splice(at,0,n);n.parentNode=this;},
  replaceChildren(){clears++;for(const n of [...this.children])n.remove();}};
 const ctx={window:{MisioFlixUnitedViews:require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js'),addEventListener(){},removeEventListener(){}},
  compactId:x=>x,makeCard:node,historyCard:node,own:()=>node(),clearTimeout,cancelAnimationFrame(){},requestAnimationFrame:()=>1,
  ResizeObserver:class{observe(){}unobserve(){}disconnect(){}},navigator:{},document:{activeElement:null,hidden:false},
  getComputedStyle:()=>({columnGap:'10px',marginLeft:'0',marginRight:'0',marginTop:'0',marginBottom:'0',flexDirection:'row',flexWrap:'nowrap',direction:'ltr'}),
  adaptiveDelay:()=>0,adaptiveMetrics:{},shareDiscardedPosters(){}};
 vm.runInNewContext(source.slice(start,end),ctx);
 const row={scroll,mode:'latest'},rail=ctx.shelfWindow(row);
 const pool=Array.from({length:110},(_,i)=>({id:id(7000+i),title:'Title '+i}));
 rail.hydrate(pool,'latest');scroll.scrollLeft=900;rail.sync();
 const anchor=scroll.children.find(n=>n.item===pool[9]),changedNode=scroll.children.find(n=>n.item===pool[12]);
 assert.ok(anchor&&changedNode);const before=created;
 const inserted={id:id(9000),title:'New'};
 const next=[inserted,...pool.map((x,i)=>i===12?{...x,title:'Changed'}:x)].filter(x=>x!==pool[109]);
 const result=rail.reconcile(next,'latest');
 assert.equal(result.size,110);assert.equal(result.get(pool[9].id).node,anchor);
 assert.equal(changedNode.parentNode,null);assert.notEqual(result.get(pool[12].id).node,changedNode);
 assert.equal(result.has(pool[109].id),false);assert.equal(scroll.scrollLeft,1000);assert.equal(clears,1);
 assert.ok(created-before<8);assert.equal(scroll.dataset.mfVirtualRailTotal,'110');
});
test('E.4c.1 stale resume response cannot replace a newer result',async()=>{
 const fs=require('node:fs'),vm=require('node:vm');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=source.indexOf('  let resumeReadJob=0;'),end=source.indexOf('  // Search stays outside',start);
 const requests=[],painted=[];
 const ctx={request:()=>new Promise(resolve=>requests.push(resolve)),isCurrent:()=>true,resumeData:null,paintResume:()=>painted.push(ctx.resumeData)};
 vm.runInNewContext(source.slice(start,end),ctx);
 const old=ctx.loadResume(1),next=ctx.loadResume(1);
 requests[1]({items:['new'],hidden:[]});await next;
 requests[0]({items:['old'],hidden:[]});await old;
 assert.equal(painted.length,1);assert.deepEqual(painted[0].items,['new']);
});

test('E.4c.2a listing DOM retains unchanged scoped entries and removes stale cards',()=>{
 const fs=require('node:fs'),vm=require('node:vm');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=source.indexOf('  function reconcileListingCards('),end=source.indexOf('  function paintSearchResults(',start);
 assert.ok(start>=0&&end>start);
 let created=0;
 const grid={children:[],replaceChildren(...nodes){for(const n of [...this.children])n.remove();for(const n of nodes)this.insertBefore(n,null);},insertBefore(n,b){if(n===b)return;if(n.parentNode)n.remove();const i=b?this.children.indexOf(b):this.children.length;assert.ok(i>=0);this.children.splice(i,0,n);n.parentNode=this;}};
 const render=item=>{created++;return {item,parentNode:null,remove(){if(this.parentNode){this.parentNode.children.splice(this.parentNode.children.indexOf(this),1);this.parentNode=null;}}};};
 const ctx={compactId:x=>x,searchTile:item=>({id:item.id,title:item.title})};vm.runInNewContext(source.slice(start,end),ctx);
 const a={id:id(8100),title:'A'},b={id:id(8101),title:'B'},c={id:id(8102),title:'C'},d={id:id(8103),title:'D'};
 const entries=[{...a,library_id:L},{...a,library_id:M},{...b,library_id:L},{...c,library_id:L}].map(x=>ctx.searchListingEntry(x,{}));
 const first=ctx.reconcileListingCards(grid,[],entries,render);
 assert.equal(created,4);assert.notEqual(first[0].node,first[1].node);
 const next=ctx.reconcileListingCards(grid,first,[entries[1],entries[0],{...entries[2],item:{...b,title:'New B'}},ctx.searchListingEntry({...d,library_id:L},{})],render,{ids:new Set([b.id]),headerChanged:false});
 assert.equal(next[0].node,first[1].node);assert.equal(next[1].node,first[0].node);
 assert.notEqual(next[2].node,first[2].node);assert.equal(first[3].node.parentNode,null);assert.equal(created,6);
 const all=ctx.reconcileListingCards(grid,next,next.map(({key,item})=>({key,item})),render,{ids:new Set(),headerChanged:true});
 assert.equal(created,10);assert.notEqual(all[0].node,next[0].node);
 const changed=ctx.reconcileListingCards(grid,all,all.map(({key,item})=>({key,item})),render,{ids:new Set([a.id]),headerChanged:false});
 assert.equal(created,12);assert.equal(changed[2].node,all[2].node);
 const duplicate=ctx.reconcileListingCards(grid,changed,[entries[0],entries[0]],render,{ids:new Set(),headerChanged:false});
 assert.notEqual(duplicate[0].node,duplicate[1].node);assert.equal(created,14);
});
test('E.4c.2a newer search generation supersedes in-flight catalog and preserves busy ownership',async()=>{
 const fs=require('node:fs'),vm=require('node:vm');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=source.indexOf('  async function loadSearch('),end=source.indexOf('  function openSearch(',start);
 assert.ok(start>=0&&end>start);
 const requests=[],painted=[],state={requestId:0,overlay:{isConnected:true},refresh:{disabled:false},status:{},pool:[{}]};
 const ctx={activeSearch:state,loadScopedCatalog:()=>new Promise(resolve=>requests.push(resolve)),resetWatchStatusSnapshot(){},displaySearchCatalog:(_s,data,preserve,change)=>painted.push({data,preserve,change})};
 vm.runInNewContext(source.slice(start,end),ctx);
 const old=ctx.loadSearch(state);const newer=state.applyUnitedGeneration(new Set([id(8100)]),false);
 assert.equal(requests.length,2);
 requests[0]({items:['stale']});await old;
 assert.equal(painted.length,0);assert.equal(state.refresh.disabled,true);
 requests[1]({items:['fresh']});await newer;
 assert.equal(painted.length,1);assert.deepEqual(painted[0].data.items,['fresh']);assert.equal(painted[0].preserve,true);assert.equal(state.refresh.disabled,false);
});

test('E.4c.2a overlapping search changes retain all invalidations until successful paint',async()=>{
 const fs=require('node:fs'),vm=require('node:vm');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=source.indexOf('  async function loadSearch('),end=source.indexOf('  function openSearch(',start);
 const requests=[],painted=[],state={requestId:0,overlay:{isConnected:true},refresh:{disabled:false},status:{},pool:[{}]};
 const ctx={activeSearch:state,loadScopedCatalog:()=>new Promise((resolve,reject)=>requests.push({resolve,reject})),resetWatchStatusSnapshot(){},displaySearchCatalog:(_s,data,preserve,change)=>painted.push(change)};
 vm.runInNewContext(source.slice(start,end),ctx);
 const first=ctx.loadSearch(state,false,true,{ids:new Set([id(8200)]),headerChanged:true});
 const second=state.applyUnitedGeneration(new Set([id(8201)]),false);
 requests[1].reject(Error('transient'));await second;
 requests[0].resolve({items:[]});await first;
 assert.equal(painted.length,0);
 const third=state.applyUnitedGeneration(new Set([id(8202)]),false);
 requests[2].resolve({items:['fresh']});await third;
 assert.equal(painted.length,1);assert.deepEqual([...painted[0].ids],[id(8200),id(8201),id(8202)]);
 assert.equal(painted[0].headerChanged,true);assert.equal(state.pendingSearchChange,null);
});

test('E.4c.2b genre index keeps unaffected normalized sets and pools on private row changes',()=>{
 const V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js');
 const a={id:id(9000),type:'Series',anime:true,genres:['Action']},b={id:id(9001),type:'Movie',anime:false,genres:['Drama']};
 const season={id:id(9002),type:'Season',anime:true,parent_series_id:a.id,genres:['Fantasy']};
 const norm=s=>String(s).toLowerCase(),anime=r=>r.anime;
 const first=V.proposalGenreIndex([a,b,season],anime,norm);
 const changed={...a,rating:9};
 const second=V.proposalGenreIndex([changed,b,season],anime,norm,first);
 assert.equal(second.stable,true);assert.equal(second.updatedPools,2);
 assert.equal(second.genresById.get(a.id),first.genresById.get(a.id));
 assert.equal(second.genresById.get(b.id),first.genresById.get(b.id));
 assert.equal(second.pools.get('drama'),first.pools.get('drama'));
 assert.deepEqual(second.pools.get('action'),[changed]);assert.deepEqual(second.pools.get('fantasy'),[changed]);
 assert.equal(second.options,first.options);
});
test('E.4c.2b season addition, deletion, move, language role and root ordering match full rebuild',()=>{
 const V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js');
 const a={id:id(9100),type:'Series',anime:true,genres:['Action']},b={id:id(9101),type:'Series',anime:true,genres:['Drama']},c={id:id(9102),type:'Movie',anime:false,genres:['Comedy']};
 const season={id:id(9103),type:'Season',anime:true,parent_series_id:a.id,genres:['Fantasy']};
 const norm=s=>String(s).toLowerCase();let anime=r=>r.anime;
 const check=(items,prior)=>{const actual=V.proposalGenreIndex(items,anime,norm,prior),full=V.proposalGenreIndex(items,anime,norm);
   for(const k of ['candidates','seasonGenres','genresById','options','pools'])assert.deepEqual(actual[k],full[k]);return actual;};
 let prev=check([a,b,c,season],null);
 const moved=check([a,b,c,{...season,parent_series_id:b.id,genres:['Fantasy','Horror']}],prev);
 assert.notEqual(moved.genresById.get(a.id),prev.genresById.get(a.id));assert.notEqual(moved.genresById.get(b.id),prev.genresById.get(b.id));
 assert.equal(moved.genresById.get(c.id),prev.genresById.get(c.id));assert.equal(moved.pools.get('comedy'),prev.pools.get('comedy'));
 assert.deepEqual(moved.pools.get('fantasy'),[b]);assert.deepEqual(moved.pools.get('horror'),[b]);
 prev=check([c,b,a],moved);assert.equal(prev.pools.has('fantasy'),false);
 prev=check([c,b,a,season],prev);
 anime=r=>r.anime&&r.id!==a.id;prev=check([c,b,a,season],prev);assert.equal(prev.pools.has('fantasy'),false);
 check([a,b,season],prev);
});
test('E.4c.2b memo reevaluates only changed roots or dependencies and is bounded across scopes',()=>{
 const V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js'),memo=V.createProposalPredicateMemo(2,10);
 const a=Object.freeze({id:id(9200),audio:true}),b=Object.freeze({id:id(9201),audio:false}),c=Object.freeze({id:id(9202),audio:true});
 const scope={},dep=new Map([[a.id,true],[b.id,true],[c.id,true]]);let calls=0;
 const read=r=>{calls++;return r.audio&&dep.get(r.id);},dependency=r=>dep.get(r.id);
 const select=(pool,signature='v1',serial=1,access=1,owner=scope,key='eligible')=>pool.filter(memo.predicate(key,signature,pool.length,read,dependency,owner,serial,access));
 assert.deepEqual(select([a,b,c]),[a,c]);assert.equal(calls,3);
 assert.deepEqual(select([a,b,c]),[a,c]);assert.equal(calls,3);
 const updated=Object.freeze({...b,audio:true});dep.set(c.id,false);
 assert.deepEqual(select([a,updated,c]),[a,updated]);assert.equal(calls,5);
 assert.deepEqual(select([a,updated,c],'v2'),[a,updated]);assert.equal(calls,8);
 select([a,updated,c],'v2',1,2);assert.equal(calls,11);
 select([a,updated,c],'v2',1,2,scope,'other');select([a,updated,c],'v2',1,2,scope,'third');
 assert.equal(memo.stats().views,2);assert.equal(memo.stats().weight,6);
 select([a,updated,c],'v2',1,2,{});assert.equal(memo.stats().views,1);
 const mutable={id:id(9203),audio:true};dep.set(mutable.id,true);
 assert.deepEqual(select([mutable]),[mutable]);mutable.audio=false;assert.deepEqual(select([mutable]),[]);
});
test('E.4c.2b production local fallback reuses predicate results but server membership has priority',()=>{
 const fs=require('node:fs'),vm=require('node:vm'),V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=source.indexOf('  let indexedCandidatePool='),end=source.indexOf('  function paintRecommendationSets(',start);
 const a=Object.freeze({id:id(9300),audio:true}),b=Object.freeze({id:id(9301),audio:false});
 let calls=0,server=null,pool=[a,b],dep=true;
 const store={ready:()=>true,stats:()=>({authorizationEpoch:1}),materialized:()=>server,view:(_k,o)=>pool.filter(o.filter).map(r=>r.id)};
 const ctx={window:{MisioFlixUnitedViews:V,MisioFlixUnited:{sha256:s=>s}},epoch:1,compactId:x=>x,recommendationCandidates:pool,unitedRuntime:()=>({store,dirty:false})};
 vm.runInNewContext(source.slice(start,end),ctx);
 const read=r=>{calls++;return r.audio&&dep;},opts={memoDependency:()=>dep,volatile:true,serverKey:'genre',residual:()=>true};
 const select=()=>Array.from(ctx.indexedCarouselMembers('x',pool,read,'v',opts));
 assert.deepEqual(select(),[a]);assert.equal(calls,2);assert.deepEqual(select(),[a]);assert.equal(calls,2);
 dep=false;assert.deepEqual(select(),[]);assert.equal(calls,4);
 server=[b.id];assert.deepEqual(select(),[b]);assert.equal(calls,4);
});

test('E.4c.2c custom predicates reuse only when all tuple dependencies are unchanged',()=>{
 const V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js'),memo=V.createProposalPredicateMemo(),scope={};
 const root=Object.freeze({id:id(9400)}),fact=Object.freeze({completed_count:2}),genres=new Set(['fantasy']);let calls=0,child=8,planned=false;
 const run=()=>memo.predicate('custom','v1',1,()=>{calls++;return child>=10&&planned},()=>[fact,genres,planned,child],scope,1,1)(root);
 assert.equal(run(),false);assert.equal(run(),false);assert.equal(calls,1);
 child=12;assert.equal(run(),false);assert.equal(calls,2);
 planned=true;assert.equal(run(),true);assert.equal(run(),true);assert.equal(calls,3);
});
test('E.4c.2c authorized facts read current revision synchronously, including season and pending membership',()=>{
 const fs=require('node:fs'),vm=require('node:vm');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=source.indexOf('  const customSortOptions='),end=source.indexOf('  function customEditor(',start);
 const a={id:id(9500),type:'Series',watch_status:'started',remaining:3,completed_count:1},b={id:id(9501),type:'Season',parent_series_id:a.id,episode_count:12};
 let revision='1',root=a,connected=true,dirty=false,reads=0;
 const u={store:{ready:()=>true,viewRevision:()=>revision},get dirty(){return dirty},views:{read(path){reads++;return path==='/home/carousel-facts'?{items:[root,b],planned:[a.id]}:path==='/home/finish-facts'?{items:[root]}:path==='/home/pending-mal'?{connected,items:[{id:b.id}]}:undefined;}}};
 const ctx={epoch:1,currentToken:()=> 'A',registryIdentity:()=> 'scope',isCurrent:()=>true,validId:x=>/^[a-f0-9]{32}$/.test(x),compactId:x=>x,unitedRuntime:()=>u,MisioFlixCatalogRules:require('../../src/Jellyfin.Plugin.MisioFlix/Web/catalog-rules.js'),request(){throw Error('Unexpected request')}};
 vm.runInNewContext(source.slice(start,end),ctx);
 const first=ctx.readUnitedCarouselFacts(true);assert.equal(first.byId.get(a.id),a);assert.equal(first.seasons.get(a.id)[0],b);assert.equal(first.pending.has(a.id),true);assert.equal(first.planned.has(a.id),true);
 assert.equal(ctx.readUnitedCarouselFacts(true),first);assert.equal(reads,2);
 assert.equal(ctx.readUnitedFinishFacts().byId.get(a.id),a);assert.equal(reads,3);
 root={...a,remaining:0,watch_status:'completed'};revision='2';connected=false;
 assert.equal(ctx.readUnitedCarouselFacts(true).pending,null);assert.equal(ctx.readUnitedFinishFacts().byId.size,0);
 dirty=true;assert.equal(ctx.readUnitedCarouselFacts(true),null);assert.equal(ctx.readUnitedFinishFacts(),null);
});
test('E.4c.2c ranked proposal reconciliation preserves depth, updates membership and supersedes append',()=>{
 const fs=require('node:fs'),vm=require('node:vm');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=source.indexOf('  function authorizedProposalOrder('),end=source.indexOf('  // Retain view state',start);
 const pool=Array.from({length:14},(_,i)=>({id:id(9600+i),date_added:String(i)}));
 const cards=new Map(pool.map(x=>[x.id,{id:x.id,title:x.id}]));
 let facts={byId:new Map(pool.map((x,i)=>[x.id,{remaining:14-i}]))},history=pool.slice().reverse().map(x=>({id:x.id})),calls=0;
 const u={store:{ready:()=>true},dirty:false,views:{card:id=>cards.get(id)}};
 const ctx={unitedRuntime:()=>u,compactId:x=>x,readUnitedFinishFacts:()=>facts,readUnitedHistoryIndex:()=>history,
   finishOrdered:(p,f)=>p.filter(x=>f.byId.has(x.id)).sort((a,b)=>f.byId.get(a.id).remaining-f.byId.get(b.id).remaining),
   startupSyncApplying:true,recommendationCandidates:pool,randomizeRecommendations:p=>p,setShelfSortBusy(){},SHELF_LIMIT:10};
 vm.runInNewContext(source.slice(start,end),ctx);
 const row={mode:'finish',matching:pool,ordered:pool.slice(),randomPool:pool.slice(),offset:14,busy:true,needsLoad:false,generation:4,section:{hidden:false},scroll:{scrollLeft:123},renderedCards:new Map(pool.slice(0,12).map(x=>[x.id,{item:cards.get(x.id)}])),
   rail:{reconcile(items,mode){calls++;assert.equal(mode,row.mode);return new Map(items.map(item=>[item.id,{item}]))}}};
 facts.byId.delete(pool[13].id);ctx.updateRecommendationRow(row,pool);
 assert.equal(calls,1);assert.equal(row.generation,5);assert.equal(row.busy,false);assert.equal(row.offset,12);
 assert.equal(row.hasMore,true);assert.equal(row.ordered[0].id,pool[12].id);assert.equal(row.ordered.some(x=>x.id===pool[13].id),false);assert.equal(row.syncScroll,123);
 ctx.updateRecommendationRow(row,pool);assert.equal(calls,1); // same membership and rank, no rebuild
 row.mode='recent';ctx.updateRecommendationRow(row,pool);assert.equal(calls,2);assert.equal(row.ordered[0].id,pool[13].id);
 history=[{id:pool[0].id},...history.filter(x=>x.id!==pool[0].id)];ctx.updateRecommendationRow(row,pool);assert.equal(calls,3);assert.equal(row.ordered[0].id,pool[0].id);
});
test('E.4c.2c unfiltered library Finish popout uses library scope without undefined filters',async()=>{
 const fs=require('node:fs'),vm=require('node:vm');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=source.indexOf('  async function currentLibraryListingOrder('),end=source.indexOf('  function openRecommendationListing(',start);
 const a={id:id(9700),library_ids:[L]},b={id:id(9701),library_ids:[M]};
 const ctx={compactId:x=>x,finishFacts:async()=>({byId:new Map([[a.id,{}]])}),getRecommendationCatalog:async()=>({items:[a,b]}),getLibraryFilterIndex:async filters=>{assert.ok(filters);return new Map([[L,[a]]]);},finishOrdered:(pool,f)=>pool.filter(x=>f.byId.has(x.id))};
 vm.runInNewContext(source.slice(start,end),ctx);
 assert.deepEqual(await ctx.currentLibraryListingOrder({lib:{id:L}},'finish'),[a]);
 assert.deepEqual(await ctx.currentLibraryListingOrder({lib:{id:L},filtered:{watch:'all'}},'finish'),[a]);
});

test('E.4c.2c.2 grouped history keeps nodes and groups, moves unchanged calendar entries, replaces changed dates',()=>{
 const fs=require('node:fs'),vm=require('node:vm');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=source.indexOf('  function reconcileHistoryGroups('),end=source.indexOf('  function openHistory(',start);
 let created=0;
 function node(){return {children:[],parentNode:null,insertBefore(n,b){if(n===b)return;if(n.parentNode)n.remove();const i=b?this.children.indexOf(b):this.children.length;assert.ok(i>=0);this.children.splice(i,0,n);n.parentNode=this;},remove(){if(this.parentNode){this.parentNode.children.splice(this.parentNode.children.indexOf(this),1);this.parentNode=null;}}};}
 const host=node(),groups=new Map(),ctx={compactId:x=>x};vm.runInNewContext(source.slice(start,end),ctx);
 const create=()=>{const section=node(),grid=node();section.insertBefore(grid,null);host.insertBefore(section,null);return grid;};
 const render=()=>{created++;return node();};
 const target=(n,date,last='2026-12-10')=>({item:{id:id(n)},history:{id:id(n),lastPlayed:last},date:{key:date}});
 const a=target(9800,'today'),b=target(9801,'today'),c=target(9802,'week'),d=target(9803,'month');
 const first=ctx.reconcileHistoryGroups(host,groups,new Map(),[a,b,c,d],create,render,{ids:new Set(),headerChanged:false});
 const today=groups.get('today'),week=groups.get('week'),month=groups.get('month');
 const next=ctx.reconcileHistoryGroups(host,groups,first,[{...c,date:{key:'today'},history:{...c.history,lastPlayed:'2026-12-11'}},a,{...b,date:{key:'week'}}],create,render,{ids:new Set([c.item.id]),headerChanged:false});
 assert.equal(created,5);assert.equal(groups.get('today'),today);assert.equal(groups.get('week'),week);
 assert.equal(next.get(a.item.id).node,first.get(a.item.id).node);
 assert.equal(next.get(b.item.id).node,first.get(b.item.id).node);assert.equal(next.get(b.item.id).node.parentNode,week);
 assert.notEqual(next.get(c.item.id).node,first.get(c.item.id).node);assert.equal(month.parentNode.parentNode,null);assert.equal(first.get(d.item.id).node.parentNode,null);
 assert.equal(today.children[0],next.get(c.item.id).node);assert.equal(today.children[1],next.get(a.item.id).node);
 const last=ctx.reconcileHistoryGroups(host,groups,next,[a],create,render,{ids:new Set(),headerChanged:true});assert.equal(created,6);assert.notEqual(last.get(a.item.id).node,next.get(a.item.id).node);
});
test('E.4c.2c.2 busy library keeps pending invalidation; old read cannot publish and refresh drains once',async()=>{
 const fs=require('node:fs'),vm=require('node:vm');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=source.indexOf('  function shelfReadStamp('),end=source.indexOf('  async function refreshCommittedShelf(',start);
 let rev='1',dirty=false,reads=0;const store={ready:()=>true,viewRevision:()=>rev},u={store,get dirty(){return dirty},views:{compatible:()=>true}};
 const ctx={unitedRuntime:()=>u,isCurrent:()=>true,refreshCommittedShelf:()=>{reads++}};
 vm.runInNewContext(source.slice(start,end),ctx);
 const row={loaded:true,busy:true,lib:{id:L},section:{isConnected:true}};
 const stamp=ctx.shelfReadStamp(row);rev='2';ctx.queueCommittedShelfRefresh(row,1);ctx.queueCommittedShelfRefresh(row,1);
 assert.equal(ctx.shelfReadCurrent(row,stamp),false);assert.equal(row.unitedShelfPending,true);assert.equal(reads,0);
 row.busy=false;dirty=true;ctx.flushCommittedShelfRefresh(row,1);await Promise.resolve();assert.equal(reads,0);assert.equal(row.unitedShelfPending,true);
 dirty=false;ctx.flushCommittedShelfRefresh(row,1);ctx.flushCommittedShelfRefresh(row,1);await Promise.resolve();assert.equal(reads,1);assert.equal(row.unitedShelfPending,false);
 const latest=ctx.shelfReadStamp(row);assert.equal(ctx.shelfReadCurrent(row,latest),true);rev='3';assert.equal(ctx.shelfReadCurrent(row,latest),false);
});
test('E.4c.2c.2 committed shelf refresh retains depth and discards a superseded page',async()=>{
 const fs=require('node:fs'),vm=require('node:vm');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=source.indexOf('  async function refreshCommittedShelf('),end=source.indexOf('  async function loadShelf(',start);
 let revision=1,requests=[],published=[],flushed=0;
 const ctx={unitedRuntime:()=>({}),shelfReadStamp:()=>revision,shelfReadCurrent:(_r,s)=>s===revision,isCurrent:()=>true,RANDOM_LIMIT:5,SHELF_LIMIT:10,setShelfSortBusy(){},syncShelfSort(){},
 fetchShelfData:(_r,_m,offset)=>new Promise(resolve=>requests.push({offset,resolve})),rememberInitialShelf:(_r,d)=>published.push(d),flushCommittedShelfRefresh:()=>flushed++};
 vm.runInNewContext(source.slice(start,end),ctx);
 const items=Array.from({length:40},(_,i)=>({id:id(9900+i)}));
 const row={mode:'latest',offset:12,section:{isConnected:true},rail:{reconcile:()=>new Map()},scroll:{}};
 const first=ctx.refreshCommittedShelf(row,1);requests[0].resolve({items:items.slice(0,10),nextStartIndex:10,hasMore:true});await new Promise(setImmediate);
 assert.equal(requests[1].offset,10);requests[1].resolve({items:items.slice(10,35),nextStartIndex:35,hasMore:true});await first;
 assert.equal(row.offset,12);assert.equal(published[0].items.length,12);assert.equal(row.hasMore,true);
 const stale=ctx.refreshCommittedShelf(row,1);revision++;requests[2].resolve({items:items.slice(0,10),nextStartIndex:10,hasMore:true});await stale;
 assert.equal(published.length,1);assert.equal(row.unitedShelfPending,true);assert.equal(row.busy,false);assert.equal(flushed,2);
});

test('E.4c.2c.2 same revision reauthorization invalidates an outstanding shelf read',()=>{
 const fs=require('node:fs'),vm=require('node:vm');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=source.indexOf('  function shelfReadStamp('),end=source.indexOf('  function queueCommittedShelfRefresh(',start);
 let access=1,ready=true;const store={ready:()=>ready,viewRevision:()=>'same',stats:()=>({authorizationEpoch:access})},u={store,dirty:false};
 const ctx={unitedRuntime:()=>u};vm.runInNewContext(source.slice(start,end),ctx);
 const row={},stamp=ctx.shelfReadStamp(row);assert.equal(ctx.shelfReadCurrent(row,stamp),true);
 ready=false;assert.equal(ctx.shelfReadCurrent(row,stamp),false);
 ready=true;access++;assert.equal(ctx.shelfReadCurrent(row,stamp),false);
 assert.equal(ctx.shelfReadCurrent(row,ctx.shelfReadStamp(row)),true);
});

test('E.5a identity anchor survives insertion, removal and resize with bounded neighbors',()=>{
 const V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js'),keys=Array.from({length:40},(_,i)=>id(10000+i));
 const a=V.captureViewAnchor(keys,20,.4);
 assert.equal(a.neighbors.length,17);
 const inserted=[id(11000),...keys];assert.deepEqual(V.resolveViewAnchor(a,inserted),{index:21,fraction:.4,key:keys[20]});
 const removed=inserted.filter(k=>k!==keys[20]);assert.deepEqual(V.resolveViewAnchor(a,removed),{index:21,fraction:0,key:keys[21]});
 const absent=[id(12000),id(12001)];assert.deepEqual(V.resolveViewAnchor(a,absent),{index:1,fraction:0,key:absent[1]});
 assert.equal(V.resolveViewAnchor(a,[]),null);
});
test('E.5a restore proposal depth from current authorized rank, not retained membership',()=>{
 const fs=require('node:fs'),vm=require('node:vm'),V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=source.indexOf('  function restoreProposalPages('),end=source.indexOf('  function retainedRecommendationPool(',start);
 const pool=Array.from({length:20},(_,i)=>({id:id(10100+i)})),old=pool.map(x=>x.id);
 const current=[pool[19],...pool.slice(0,19).filter(x=>x!==pool[4])],byId=new Map(current.map(x=>[x.id,x]));
 let hydrated=null,dirty=false;
 const u={store:{ready:()=>true},get dirty(){return dirty},views:{card:id=>byId.get(id)}};
 const ctx={window:{MisioFlixUnitedViews:V},unitedRuntime:()=>u,homeViewSaved:()=>({mutation:999}),compactId:x=>x,authorizedProposalOrder:()=>current,SHELF_LIMIT:10,restoreHomePositionSoon(){}};
 vm.runInNewContext(source.slice(start,end),ctx);
 const row={retainedRail:{depth:12,mode:'recent',ids:old.slice(0,12),order:old,anchor:V.captureViewAnchor(old,9,.2)},mode:'recent',base:current,matching:current,section:{style:{}},rail:{hydrate(items){hydrated=Array.from(items)}}};
 assert.equal(ctx.restoreProposalPages(row),true);assert.equal(row.offset,current.length);assert.equal(row.hasMore,false);assert.equal(hydrated[0],pool[19]);assert.equal(hydrated.includes(pool[4]),false);assert.equal(row.ordered,current);
 row.retainedRail={depth:12,mode:'recent'};dirty=true;assert.equal(ctx.restoreProposalPages(row),false);
});
test('E.5a short shelf captures card offset and restores same card after reorder',()=>{
 const fs=require('node:fs'),vm=require('node:vm'),V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=source.indexOf('  function shelfWindow(row){'),end=source.indexOf('  function connectShelfNavigation(',start);
 const scroll={children:[],dataset:{},isConnected:true,clientWidth:500,scrollLeft:150,clientLeft:0,getBoundingClientRect:()=>({left:0}),addEventListener(){},appendChild(n){this.insertBefore(n,null)},insertBefore(n,b){if(n===b)return;if(n.parentNode)n.remove();const i=b?this.children.indexOf(b):this.children.length;this.children.splice(i,0,n);n.parentNode=this;}};
 function node(item){return {item,parentNode:null,classList:{contains:k=>k==='mf-home-card',add(){}},getBoundingClientRect(){const left=scroll.children.indexOf(this)*100-scroll.scrollLeft;return {left,right:left+100,width:100}},remove(){if(this.parentNode){this.parentNode.children.splice(this.parentNode.children.indexOf(this),1);this.parentNode=null;}}};}
 const ctx={window:{MisioFlixUnitedViews:V},compactId:x=>x,makeCard:node,historyCard:node,clearTimeout,cancelAnimationFrame(){},navigator:{}};
 vm.runInNewContext(source.slice(start,end),ctx);
 const row={scroll,mode:'latest'},rail=ctx.shelfWindow(row),pool=Array.from({length:6},(_,i)=>({id:id(10200+i)}));
 for(const item of pool){const n=node(item);scroll.appendChild(n);rail.record(n,item,'latest');}
 const saved=rail.remember();assert.equal(saved.neighbors[0].key,pool[1].id);assert.equal(saved.fraction,.5);
 rail.reconcile([pool[0],pool[2],pool[1],...pool.slice(3)],'latest');assert.equal(scroll.scrollLeft,250);
 assert.equal(row.syncAnchor,undefined);
});

test('E.5a home view retains bounded anchor and committed depth without a second order array',()=>{
 const fs=require('node:fs'),vm=require('node:vm');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=source.indexOf('  function rememberHomeView('),end=source.indexOf('  const HOME_SHELF_BYTES=',start);
 const anchor={index:5,fraction:.4,neighbors:[{key:id(10300),delta:0}]};
 const row={section:{dataset:{mfPin:'rail'}},mode:'latest',scroll:{scrollLeft:400},rail:{remember:()=>anchor},isGenre:true,busy:true,offset:35,renderedCards:new Map([[id(10300),{}]]),ordered:Array.from({length:500},(_,i)=>({id:id(10400+i)}))};
 const ctx={homeRoot:{isConnected:true,querySelector:()=>null},registryIdentity:()=> 'A',homeViewIdentity:'A',owner:'token',currentToken:()=> 'token',catalogFullKey:()=> 'scope',recommendationRows:new Map([['rail',row]]),rows:new Map(),recommendationIncludeAnime:true,recommendationAudioMode:'default',recommendationSubtitlesMode:'default',recommendationWatchMode:'all',libraryFilters:{},rememberHomePosition:()=>null,startupSyncMutation:0,retainedView:null};
 vm.runInNewContext(source.slice(start,end),ctx);ctx.rememberHomeView();
 const saved=ctx.homeViewSaved().rails.get('rail');assert.equal(saved.depth,1);assert.equal(saved.anchor,anchor);assert.equal(saved.order,undefined);assert.equal(saved.ids,undefined);
 const restored={section:{dataset:{mfPin:'rail'}}};assert.equal(ctx.restoreRailView(restored),true);assert.equal(restored.syncAnchor,anchor);
});

test('E.5b return ticket requires exact detail round trip and current identity',()=>{
 const V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js'),target=id(12001);
 const home='#/home',detail='#/details?id='+target,ticket={identity:'A',origin:home,target,phase:'leave',view:{kind:'media'}};
 assert.equal(V.listingReturnPhase(ticket,home,'#/details?id='+id(12002),'A'),null);
 assert.equal(V.listingReturnPhase(ticket,home,detail,'B'),null);
 const visited=V.listingReturnPhase(ticket,home,detail,'A');assert.equal(visited.phase,'detail');
 assert.equal(V.listingReturnPhase(visited,detail,'#/home?tab=1','A'),null);
 assert.equal(V.listingReturnPhase(visited,detail,home,'A').phase,'return');
 assert.equal(V.listingReturnPhase(visited,'#/details?id='+id(12002),home,'A'),null);
});
test('E.5b modal anchor retains scoped duplicate IDs and bounded prefix depth',()=>{
 const fs=require('node:fs'),vm=require('node:vm'),V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=source.indexOf('  function listingPosition('),end=source.indexOf('  function closeListingForDetails(',start);
 const ctx={window:{MisioFlixUnitedViews:V},compactId:x=>x};vm.runInNewContext(source.slice(start,end),ctx);
 const scroller={scrollTop:150,clientTop:0,getBoundingClientRect:()=>({top:0})};
 const rows=Array.from({length:5},(_,i)=>({key:(i%2?'A:':'B:')+id(12100+Math.floor(i/2)),item:{id:id(12100+Math.floor(i/2))},node:{isConnected:true,getBoundingClientRect:()=>({top:i*100-scroller.scrollTop,bottom:(i+1)*100-scroller.scrollTop})}}));
 const saved=ctx.listingPosition(scroller,rows);assert.equal(saved.anchor.neighbors[0].key,rows[1].key);assert.equal(saved.offset,50);
 const newRows=[rows[4],rows[0],rows[1],rows[2],rows[3]].map((e,i)=>({...e,node:{isConnected:true,getBoundingClientRect:()=>({top:i*100-scroller.scrollTop,bottom:(i+1)*100-scroller.scrollTop})}}));
 ctx.restoreListingPosition(scroller,newRows,saved);assert.equal(scroller.scrollTop,250);
 const keys=Array.from({length:2000},(_,i)=>String(i));const position={anchor:V.captureViewAnchor(keys,1000,0)};
 assert.equal(ctx.listingRestoreDepth({depth:90,position},keys,30),390);
 assert.equal(ctx.listingRestoreDepth({depth:90,position:{anchor:V.captureViewAnchor(keys,95,0)}},keys,30),125);
});
test('E.5b search snapshot retains filter values and no catalog or card payload',()=>{
 const fs=require('node:fs'),vm=require('node:vm');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=source.indexOf('  function captureSearchReturn('),end=source.indexOf('  function applySearchReturn(',start);
 const ctx={listingPosition:()=>({y:456})};vm.runInNewContext(source.slice(start,end),ctx);
 const state={kind:'anime',input:{value:'test'},includeSeasons:{checked:true},lektor:{value:'original'},yearFrom:{value:'2005'},airSeason:{value:'winter'},libraryStates:new Map([[L,1]]),typeStates:new Map([['seasons',1]]),genreStates:new Map([['action',2]]),genreNames:new Map([['action','Action']]),watchMode:3,watchMin:4,advancedExpanded:true,genresExpanded:false,shown:90,scroller:{},pool:[{title:'private data'}],resultEntries:[]};
 const saved=ctx.captureSearchReturn(state);
 assert.equal(saved.query,'test');assert.equal(saved.includeSeasons,true);assert.equal(saved.watchMin,4);assert.equal(saved.dates.yearFrom,'2005');assert.equal(saved.depth,90);assert.equal(saved.pool,undefined);assert.equal(saved.resultEntries,undefined);assert.equal(saved.genres[0][1],2);
});

test('E.5b random popout order keeps surviving authorized IDs only',()=>{
 const V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js');
 const a={id:id(12200)},b={id:id(12201)},c={id:id(12202)},d={id:id(12203)};
 const prior=[c.id,id(12204),a.id,b.id,c.id];
 assert.deepEqual(V.mergeListingOrder([d,b,c,a],prior),[c,a,b,d]);
 assert.deepEqual(V.mergeListingOrder([d,b],prior),[b,d]);
});
test('E.5b switching between short and virtual popout preserves the same anchor',()=>{
 const fs=require('node:fs'),vm=require('node:vm'),V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=source.indexOf('  function listingPosition('),end=source.indexOf('  function closeListingForDetails(',start);
 const ctx={window:{MisioFlixUnitedViews:V},compactId:x=>x};vm.runInNewContext(source.slice(start,end),ctx);
 const keys=Array.from({length:100},(_,i)=>id(12300+i)),anchor=V.captureViewAnchor(keys,60,0),saved={position:{anchor,offset:25,y:1000},depth:80};
 const virtual=ctx.listingVirtualPosition(saved);assert.equal(virtual.id,keys[60]);assert.equal(virtual.anchor,anchor);assert.equal(virtual.offset,25);
 const short={position:{y:1000},virtualPosition:virtual,depth:0};assert.equal(ctx.listingReturnPosition(short).anchor,anchor);
 assert.equal(ctx.listingRestoreDepth(short,keys.slice(0,90),24),84);
});

test('E.5b.2 player round trip preserves origin, requires proven related detail or season',()=>{
 const V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js'),target=id(12400),season=id(12401),other=id(12402),home='#/home',detail='#/details?id='+target,seasonRoute='#/details?id='+season,player='#/video';
 const ticket={identity:'A',origin:home,target,phase:'leave',view:{kind:'watchlist'}},step=(t,f,to,p)=>V.listingReturnPhase(t,f,to,'A',p);
 const d=step(ticket,home,detail),p=step(d,detail,player);
 assert.equal(p.phase,'player');assert.equal(step(p,player,home).phase,'return');assert.equal(step(p,player,seasonRoute),null);
 const s=step(p,player,seasonRoute,{playerSeason:season});assert.equal(s.lastDetail,season);assert.equal(step(s,seasonRoute,home).phase,'return');
 assert.equal(step(d,detail,'#/details?id='+other),null);
 assert.equal(step(d,detail,seasonRoute,{related:true}).lastDetail,season);
 assert.equal(step(ticket,home,player),null);assert.equal(step({...ticket,play:true},home,player).phase,'player');
 assert.equal(step(p,player,'#/home?tab=1'),null);
 assert.equal(V.listingReturnPhase(p,player,home,'B'),null);
});
test('E.5b.2 watchlist restoration counts matching authorized entries and correct source offset',()=>{
 const fs=require('node:fs'),vm=require('node:vm'),V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=source.indexOf('  function watchlistRestorePlan('),end=source.indexOf('  function openWatchlist(',start);
 const a=source.indexOf('  function listingRestoreDepth('),b=source.indexOf('  function restoreListingPosition(',a);
 const ctx={window:{MisioFlixUnitedViews:V},compactId:x=>x};vm.runInNewContext(source.slice(a,b)+source.slice(start,end),ctx);
 const ids=Array.from({length:100},(_,i)=>id(12500+i)),cards=new Map(ids.map((id,i)=>[id,{id,type:i%2?'Series':'Movie'}]));cards.delete(ids[4]);
 const read=id=>cards.get(id),match=(r,f)=>r.type===f;
 const first=ctx.watchlistRestorePlan(ids,'Movie',null,read,match);assert.equal(first.items.length,24);assert.equal(first.offset,49);assert.equal(first.items.some(x=>x.id===ids[4]),false);
 const restored=ctx.watchlistRestorePlan(ids,'Movie',{depth:30,position:{anchor:V.captureViewAnchor(ids,60,0)}},read,match);
 assert.ok(restored.items.some(x=>x.id===ids[60]));assert.equal(restored.offset,100);
 const empty=ctx.watchlistRestorePlan(ids,'Season',null,read,match);assert.equal(empty.items.length,0);assert.equal(empty.offset,100);
});

test('E.5b.2 collection prefix restores current scope and loaded depth without old DTOs',()=>{
 const fs=require('node:fs'),vm=require('node:vm'),V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=source.indexOf('  function applyCollectionPrefix('),end=source.indexOf('  function refreshCollectionView(',start);
 const a=source.indexOf('  function listingRestoreDepth('),b=source.indexOf('  function restoreListingPosition(',a);
 const keys=Array.from({length:80},(_,i)=>id(12600+i)),current=[keys[79],...keys.slice(0,79).filter(x=>x!==keys[20])];
 let painted=null,restored=null,reads=0;
 const ctx={window:{MisioFlixUnitedViews:V},compactId:x=>x,reconcileListingCards:(_grid,_before,entries)=>{painted=Array.from(entries);return entries;},makeCard(){},restoreListingPosition:(_s,_e,p)=>restored=p,collectionScrollOwner:()=>({}),own:()=>({})};
 vm.runInNewContext(source.slice(a,b)+source.slice(start,end),ctx);
 const u={store:{ready:()=>true},dirty:false,views:{collectionIds:()=>current,card(id,scope){assert.equal(scope,'collections');reads++;return {id,type:'BoxSet'};}}};
 const page={grid:{},entries:[],feed:{},retry:{},summary:{}},state={},hint={depth:48,position:{anchor:V.captureViewAnchor(keys,35,0)}};
 assert.equal(ctx.applyCollectionPrefix(page,state,u,hint),true);assert.equal(state.offset,59);assert.equal(state.hasMore,true);assert.equal(reads,59);assert.equal(painted[0].key,keys[79]);assert.ok(!painted.some(e=>e.key===keys[20]));assert.equal(restored,hint.position);
 u.dirty=true;assert.equal(ctx.applyCollectionPrefix(page,state,u,hint),false);assert.equal(reads,59);
});

test('F.2b SHA-256 exact padding boundaries, UTF-8 and independent deterministic corpus',()=>{
 const samples=['\ud800','\udc00','a\u0000b','日本語😀'.repeat(10000)];
 for(const n of [0,1,7,31,55,56,57,63,64,65,119,120,121,127,128,129,255,256,257,1023,1024,1025,65535,65536,65537])samples.push('a'.repeat(n),'ą'.repeat(n),'😀'.repeat(n));
 let seed=123456;for(let i=0;i<128;i++){let s='';for(let j=0;j<i*13;j++){seed=(Math.imul(seed,1664525)+1013904223)>>>0;s+=String.fromCharCode(seed>>>16);}samples.push(s);}
 for(const raw of samples)assert.equal(U.sha256(raw),H(raw),'SHA length '+Buffer.byteLength(raw));
});
test('F.2b insecure HTTP cooperative verification still rejects corrupted data and never publishes early',async()=>{
 const vm=require('node:vm'),fs=require('node:fs');
 let ticks=0,yields=0;const ctx={module:{exports:{}},TextEncoder,Uint8Array,DataView,AbortController,performance:{now:()=>++ticks*13},setTimeout:cb=>{yields++;queueMicrotask(cb);}};
 vm.runInNewContext(fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/united-catalog.js'),'utf8'),ctx);
 const V=ctx.module.exports,s=snapshot(header(),rows(260)),session={server:S,profile:A,session:'http'};
 const good=packet(s),u=V.create({getSession:()=>session,transport:async()=>good});
 const job=u.open();assert.equal(u.ready(),false);await job;assert.equal(u.stats().rows,260);assert.ok(yields>=4);
 const corrupted={...good,changed:good.changed.map((e,i)=>i===259?{...e,json:e.json.replace('Tytuł','Inny')}:e)};
 const bad=V.create({getSession:()=>session,transport:async()=>corrupted});
 await assert.rejects(bad.open(),/checksum mismatch/);assert.equal(bad.ready(),false);assert.throws(()=>bad.get(id(1000)),/not authorized/);
});

test('F.2b session change during a cooperative HTTP yield cannot publish the old catalogue',async()=>{
 const vm=require('node:vm'),fs=require('node:fs');
 let ticks=0,release,arrived;const yielded=new Promise(r=>arrived=r);
 const ctx={module:{exports:{}},TextEncoder,Uint8Array,DataView,AbortController,performance:{now:()=>++ticks*13},setTimeout:cb=>{if(!release){release=cb;arrived();}else queueMicrotask(cb);}};
 vm.runInNewContext(fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/united-catalog.js'),'utf8'),ctx);
 const V=ctx.module.exports,s=snapshot(header(),rows(260));let session={server:S,profile:A,session:'http-A'};
 const store=V.create({getSession:()=>session,transport:async()=>packet(s)});
 const job=store.open();await yielded;session={server:S,profile:B,session:'http-B'};
 assert.equal(store.ready(),false);release();await job.catch(()=>{});
 assert.equal(store.ready(),false);assert.throws(()=>store.get(id(1000)),/not authorized/);
});

test('Startup gate releases on first visible loaded preview, ignores offscreen or broken images',async()=>{
 const gate=U.createStartupGate(1000),listeners=new Set();
 const image={isConnected:true,complete:true,naturalWidth:100,matches:()=>true,ownerDocument:{defaultView:{innerWidth:320,innerHeight:600}},getBoundingClientRect:()=>({width:100,height:150,left:0,right:100,top:700,bottom:850})};
 const area={isConnected:true,querySelectorAll:()=>[image],addEventListener:(_e,fn)=>listeners.add(fn),removeEventListener:(_e,fn)=>listeners.delete(fn)};
 gate.watch(area);const ready=gate.wait();assert.equal(gate.reason(),null);
 image.getBoundingClientRect=()=>({width:100,height:150,left:0,right:100,top:50,bottom:200});image.naturalWidth=0;
 for(const fn of listeners)fn({target:image});assert.equal(gate.reason(),null);
 image.naturalWidth=100;for(const fn of listeners)fn({target:image});
 assert.equal(await ready,'poster');assert.equal(listeners.size,0);assert.equal(await gate.wait(),'poster');
});
test('Startup gate timeout and cancellation are bounded and remove listeners',async()=>{
 const gate=U.createStartupGate(5);assert.equal(await gate.wait(),'timeout');
 const c=new AbortController(),cancel=U.createStartupGate(1000),p=cancel.wait(c.signal);
 c.abort();await assert.rejects(p,/superseded/);assert.equal(cancel.reason(),'cancelled');
 const stopped=U.createStartupGate();stopped.release('preview-stopped');assert.equal(await stopped.wait(),'preview-stopped');
});

test('SHA reusable scratch is byte-exact over padding, UTF-8, size transitions and repeated calls',()=>{
 const samples=['','a','ą','日本語','😀','\ud800','\udc00','\ud800x','x\udc00'];
 for(const n of [1,55,56,57,63,64,65,119,120,127,128,129,5460,5461,5462,16384,100000]){
  samples.push('x'.repeat(n),'界'.repeat(n),'😀'.repeat(n));
 }
 for(let pass=0;pass<2;pass++)for(const value of (pass?samples.slice().reverse():samples)){
  assert.equal(U.sha256(value),H(value));assert.equal(U.sha256('short'),H('short'));
 }
});
test('HTTP synchronous decode verifies every row and rejects a corrupted row or manifest',async()=>{
 const original=Object.getOwnPropertyDescriptor(globalThis,'crypto');
 Object.defineProperty(globalThis,'crypto',{configurable:true,value:undefined});
 try{
  const s=snapshot(header(),rows(130)),scope={server:S,profile:A};
  const valid=await U.decode(packet(s),null,scope);assert.equal(valid.entries.size,130);assert.ok(Object.isFrozen(valid.entries.values().next().value.row));
  const corrupt=packet(s);corrupt.changed[100]={...corrupt.changed[100],json:corrupt.changed[100].json.replace('Tytuł','FAŁSZ')};
  await assert.rejects(U.decode(corrupt,null,scope),/record checksum mismatch/);
  await assert.rejects(U.decode({...packet(s),revision:'a'.repeat(64)},null,scope),/manifest checksum mismatch/);
 }finally{if(original)Object.defineProperty(globalThis,'crypto',original);else delete globalThis.crypto;}
});

test('F.3b.5 shelf scan avoids repeated authenticated store lookups while preserving variants and paging',async()=>{
 const V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js');
 const r=rows(2000).map((x,i)=>({...x,nativeType:x.type,shelf_ids:x.library_ids,date_added:new Date(Date.UTC(2020,0,1)+i*86400000).toISOString(),card:{id:x.id,type:x.type,anime:x.anime,title:x.title}}));
 const target=r[1];target.card={...target.card,anime:false};target.cardVariants={anime:{...target.card,anime:true,title:'Variant'}};
 const s=snapshot(header(),r);let binds=0;
 const u=U.create({getSession:()=>{binds++;return {server:S,profile:A,session:'A'};},transport:async()=>packet(s)});
 await u.open();const v=V.create(u);binds=0;
 const first=v.read('/home/shelf?libraryId='+L+'&limit=10');
 assert.deepEqual(first.items.map(x=>x.id),r.filter(x=>x.anime).slice(-10).reverse().map(x=>x.id));
 assert.ok(binds<50,'repeated scope check during shelf scan: '+binds);
 const last=v.read('/home/shelf?libraryId='+L+'&startIndex=999&limit=1');
 assert.equal(last.items[0].title,'Variant');assert.equal(last.hasMore,false);
 assert.equal(v.card(target.id,M),null);assert.equal(v.card(target.id,L).title,'Variant');
});

test('F.3b.6 same-revision preview handoff adopts exact cards and queues only verified continuation',async()=>{
 const fs=require('node:fs'),vm=require('node:vm'),V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js');
 const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=source.indexOf('  function clearPartialProposalNodes('),end=source.indexOf('  function partialCurrent(',start);
 let removed=0,saved=0,noted=0,paged=0,painted=0;
 const prior={id:id(12101),title:'same'},changed={id:id(12102),title:'old'},fresh=[{...prior},{...changed,title:'new'}];
 const entries=[{item:prior,mode:'latest',node:{}},{item:changed,mode:'latest',node:{}}];
 let plan;
 const row={partialPreview:true,partialRevision:'r',partialPageRequested:true,loaded:true,offset:2,hasMore:false,mode:'latest',lib:{id:M},section:{isConnected:true},busy:false,
  rail:{reconcile(items,mode){plan=V.reconcileRailEntries(entries,items,mode);return new Map(plan.next.map(x=>[x.item.id,x.entry]));},clear(){removed++;}},scroll:{childElementCount:2,replaceChildren(){removed++;}}};
 const state={partial:{invalidate(){}},dirty:false,store:{ready:()=>true,revision:()=> 'r'},views:{read:()=>({items:fresh,nextStartIndex:2,hasMore:true})}};
 const ctx={rows:new Map([[M,row]]),clearTimeout,queueMicrotask,own:()=>({}),blockUnitedPresentation(){},unitedSessionAlive:()=>true,
  SHELF_LIMIT:10,rememberInitialShelf(){saved++;},syncShelfSort(){},noteStartupRail(_a,k){noted=k;},shelfCanPage:r=>r.hasMore,shelfNextPage(){paged++;},loadShelf(){painted++;}};
 vm.runInNewContext(source.slice(start,end),ctx);
 ctx.stopUnitedPartial(state,true);await new Promise(r=>setImmediate(r));
 assert.equal(removed,0);assert.equal(saved,1);assert.equal(noted,2);assert.equal(paged,1);assert.equal(row.partialPreview,false);assert.equal(row.partialRevision,undefined);assert.equal(row.hasMore,true);
 assert.equal(plan.next[0].entry,entries[0]);assert.equal(plan.next[1].reused,false);assert.deepEqual(plan.removed,[entries[1]]);
 row.partialPreview=true;row.partialRevision='old';row.partialPageRequested=true;state.partial={invalidate(){}};
 ctx.stopUnitedPartial(state,true);await new Promise(r=>setImmediate(r));
 assert.equal(removed,2);assert.equal(saved,1);assert.equal(paged,1);assert.equal(painted,1);assert.equal(row.partialPageRequested,undefined);
 row.partialPreview=true;row.partialRevision='r';state.partial={invalidate(){}};
 ctx.stopUnitedPartial(state,false,true);assert.equal(removed,4);assert.equal(saved,1);
});

test('F.3b.6b ranked extension verifies 25-card proof and exact existing prefix',async()=>{
 const V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js');
 const r=Array.from({length:30},(_,i)=>({...rows(2)[0],id:id(16000+i),library_ids:[M],shelf_ids:[M],date_added:new Date(Date.UTC(2020,0,i+1)).toISOString(),card:{id:id(16000+i),type:'Movie',anime:false,title:'Title '+i}}));
 const a=snapshot(header(),r),{coverage,...meta}=header(),common={server:S,profile:A,revision:a.revision,malAccount:42,reconciliationPending:false},startup={kind:'startup',...common,metadata:meta};
 const p={kind:'latest',...common,key:'library:'+M,offset:0,nextOffset:null,limit:25,rows:r.slice().reverse().slice(0,25)};
 const first=V.partialShelf(startup,{...p,limit:10,rows:p.rows.slice(0,10)},M,10);
 const extended=V.extendPartialShelf(startup,p,M,first.items);
 assert.equal(extended.items.length,25);assert.equal(extended.hasMore,false);assert.equal(extended.nextStartIndex,25);
 assert.equal(V.extendPartialShelf(startup,{...p,limit:10},M,first.items),undefined);
 assert.equal(V.extendPartialShelf(startup,{...p,revision:'a'.repeat(64)},M,first.items),undefined);
 assert.equal(V.extendPartialShelf(startup,{...p,rows:[p.rows[1],p.rows[0],...p.rows.slice(2)]},M,first.items),undefined);
 assert.equal(V.extendPartialShelf(startup,p,M,[{...first.items[0],title:'wrong'},...first.items.slice(1)]),undefined);
 assert.equal(V.extendPartialShelf(startup,{...p,rows:p.rows.slice(0,5)},M,first.items),undefined);
});
test('F.3b.6b extension deduplicates reads, never persists previews, preserves depth and discards late results',async()=>{
 const fs=require('node:fs'),vm=require('node:vm');
 const src=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=src.indexOf('  function clearPartialProposalNodes('),end=src.indexOf('  // Temporary preview sections',start);
 const first=Array.from({length:10},(_,i)=>({id:id(16500+i)})),all=Array.from({length:25},(_,i)=>({id:id(16500+i)}));
 let finish,reads=0,painted=0,saved=0,limit,denied=0;
 const row={partialPreview:true,partialRanked:false,partialRevision:'r',partialItems:first,partialPageRequested:true,offset:10,mode:'latest',lib:{id:M},section:{isConnected:true},busy:false,rail:{reconcile(items){painted++;assert.equal(items.length,25);return new Map();},clear(){}},scroll:{childElementCount:25,replaceChildren(){}}};
 let ready=false;
 const state={partial:{latest(key,rev,n){reads++;assert.equal(n,25);return new Promise(r=>finish=r);},invalidate(){}},partialStart:Promise.resolve({revision:'r'}),partialQueue:U.createPreviewQueue(3),store:{ready:()=>ready,revision:()=> 'r'},views:{read(p){limit=p;return {items:all,nextStartIndex:25,hasMore:true};}}};
 const ctx={rows:new Map([[M,row]]),clearTimeout,queueMicrotask,own:()=>({}),blockUnitedPresentation(){denied++;},unitedSessionAlive:()=>true,document:{hidden:false},window:{MisioFlixUnitedViews:{extendPartialShelf:()=>({items:all})}},SHELF_LIMIT:10,rememberInitialShelf(){saved++;},syncShelfSort(){},noteStartupRail(){},shelfCanPage:()=>false,shelfNextPage(){},loadShelf(){}};
 vm.runInNewContext(src.slice(start,end),ctx);
 await ctx.expandPartialShelf(state,row);assert.equal(reads,0,'whole-view proof must not issue unsupported ranking request');
 row.partialRanked=true;const p=ctx.expandPartialShelf(state,row);await new Promise(r=>setImmediate(r));assert.equal(reads,1);
 await ctx.expandPartialShelf(state,row);assert.equal(reads,1);finish({});await p;
 assert.equal(row.offset,25);assert.equal(row.hasMore,false);assert.equal(row.partialPageRequested,false);assert.equal(saved,0);assert.equal(painted,1);
 ready=true;ctx.stopUnitedPartial(state,true);assert.match(limit,/limit=25$/);assert.equal(saved,1);assert.equal(row.offset,25);assert.equal(row.hasMore,true);assert.equal(row.partialItems,undefined);
 ready=false;row.partialPreview=true;row.partialRanked=true;row.partialRevision='r';row.partialItems=first;row.offset=10;row.partialPageRequested=true;
 state.partialStart=Promise.resolve({revision:'r'});state.partial={latest(){return new Promise(r=>finish=r);},invalidate(){}};state.partialQueue=U.createPreviewQueue(3);
 const late=ctx.expandPartialShelf(state,row);await new Promise(r=>setImmediate(r));ctx.stopUnitedPartial(state,false,true);finish({});await late;
 assert.equal(painted,2);assert.equal(row.partialItems,undefined);assert.equal(denied,1);
});

test('F.3b.6c proposal rank extension preserves random seed and entire filtered prefix',()=>{
 const f=proposalFixture(),filters={...f.filters,audio:'all',subtitles:'all'},seed=id(991);
 const pool=Array.from({length:35},(_,i)=>({...f.r[0],id:id(17000+i),date_added:new Date(Date.UTC(2020,0,i+1)).toISOString(),card:{...f.r[0].card,id:id(17000+i),title:'Title '+i}}));
 for(const mode of ['latest','random']){
  const plan={...f.plans[0],mode},rank=proposalV.partialPrefixRequest(plan,filters),ranked=mode==='random'?proposalV.seededProposalOrder(pool,seed,U.sha256):pool.slice().reverse();
  const p={...f.page,key:rank.key,kind:mode,limit:10,rows:ranked.slice(0,10),...(mode==='random'?{seed}:{})};
  const first=proposalV.partialFilteredPrefix(f.startup,p,plan,filters,proposalRules,U.sha256);
  const expanded={...p,limit:25,rows:ranked.slice(0,25)};
  const next=proposalV.extendPartialProposal(f.startup,expanded,plan,filters,proposalRules,U.sha256,first);
  assert.equal(next.items.length,25);assert.equal(next.hasMore,false);assert.deepEqual(next.items.slice(0,10),first.items);
  if(mode==='random'){
   assert.deepEqual(proposalV.adoptSeededProposalOrder(pool,pool,next,U.sha256),ranked);
   assert.equal(proposalV.extendPartialProposal(f.startup,{...expanded,seed:id(992)},plan,filters,proposalRules,U.sha256,first),undefined);
  }
  assert.equal(proposalV.extendPartialProposal(f.startup,{...expanded,revision:'a'.repeat(64)},plan,filters,proposalRules,U.sha256,first),undefined);
  assert.equal(proposalV.extendPartialProposal(f.startup,{...expanded,rows:expanded.rows.slice().reverse()},plan,filters,proposalRules,U.sha256,first),undefined);
  assert.equal(proposalV.extendPartialProposal(f.startup,expanded,plan,filters,proposalRules,U.sha256,{...first,items:[{...first.items[0],title:'wrong'},...first.items.slice(1)]}),undefined);
 }
});
test('F.3b.6c proposal DOM handoff checks scope, mode, exact prefix and continuation',()=>{
 const fs=require('node:fs'),vm=require('node:vm');
 const src=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const start=src.indexOf('  function canKeepPartialProposals('),end=src.indexOf('  // Adopt only the authenticated',start);
 const cards=Array.from({length:30},(_,i)=>({id:id(17100+i),title:'Title '+i})),entries=cards.slice(0,25).map(item=>({item:{...item},node:{},mode:'latest'}));
 let removed=0,moved=[],recorded=0;
 const preview={plan:{mode:'latest'},section:{isConnected:true,remove(){removed++;}},scroll:{scrollLeft:123},entries,matches:()=>true,demand:true};
 const state={store:{ready:()=>true,revision:()=> 'r'},views:{card:id=>cards.find(x=>x.id===id)},partialProposalCards:new Map([['p',preview]]),partialProposalOrders:{revision:'r'}};
 const row={needsLoad:true,busy:false,offset:0,renderedCards:new Map(),mode:'latest',ordered:cards,matching:cards,scroll:{replaceChildren(...nodes){moved=nodes;}},rail:{record(){recorded++;}},section:{style:{}}};
 const ctx={unitedSessionAlive:()=>true,authorizedProposalOrder:()=>null,compactId:x=>x,window:{MisioFlixUnitedViews:proposalV}};
 vm.runInNewContext(src.slice(start,end),ctx);
 assert.equal(ctx.commitPartialProposal({...state,dirty:true},row,'p'),false);
 assert.equal(ctx.commitPartialProposal({...state,partialProposalOrders:{revision:'old'}},row,'p'),false);
 assert.equal(ctx.commitPartialProposal(state,{...row,mode:'random'},'p'),false);
 assert.equal(ctx.commitPartialProposal(state,{...row,ordered:cards.slice().reverse()},'p'),false);
 assert.equal(ctx.commitPartialProposal(state,row,'p'),true);
 assert.equal(removed,1);assert.equal(recorded,25);assert.equal(row.offset,25);assert.equal(row.hasMore,true);assert.equal(row.syncScroll,123);assert.equal(row.needsLoad,false);
 assert.equal(row.partialProposalDemand,true);assert.equal(moved.length,25);assert.ok(moved.every((n,i)=>n===entries[i].node));assert.equal(state.partialProposalCards.size,0);
});

test('F.3b.6c residual rank extension reuses existing 25-row receipt without claiming exhaustion',()=>{
 const f=proposalFixture(),plan={...f.plans[0],mode:'latest'},filters={...f.filters,audio:'pl',subtitles:'all'};
 const pool=Array.from({length:25},(_,i)=>({...f.r[0],id:id(17200+i),date_added:new Date(Date.UTC(2020,0,i+1)).toISOString(),pl_audio:i%3!==0,card:{...f.r[0].card,id:id(17200+i)}})).reverse();
 const p={...f.page,kind:'latest',key:proposalV.partialPrefixRequest(plan,filters).key,limit:25,rows:pool};
 const first=proposalV.partialFilteredPrefix(f.startup,p,plan,filters,proposalRules,U.sha256);
 const more=proposalV.extendPartialProposal(f.startup,p,plan,filters,proposalRules,U.sha256,first);
 assert.equal(first.items.length,10);assert.equal(more.items.length,16);assert.equal(more.hasMore,false);assert.deepEqual(more.items.slice(0,10),first.items);
});

test('F.3b.6d every eligible library starts independently of retained authorization during partial startup',async()=>{
 const src=require('node:fs').readFileSync(require('node:path').join(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const a=src.indexOf('  async function loadInitialShelfRowsBatch('),b=src.indexOf('  async function fetchShelfData(',a);
 const rows=Array.from({length:12},(_,i)=>({id:i,section:{isConnected:true},busy:false}));
 const started=[],state={};
 const fn=new Function('partialCurrent','unitedState','loadShelf','restoreRetainedShelf',src.slice(a,b)+';return loadInitialShelfRowsBatch;')(s=>s===state,state,row=>{started.push(row.id);return new Promise(()=>{});},()=>{throw Error('group restore must not run');});
 await fn(rows);assert.deepEqual(started,rows.map(r=>r.id));
});
test('F.3b.6d view switches cancel only proposal attempts, including late startup results',async()=>{
 const src=require('node:fs').readFileSync(require('node:path').join(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const a=src.indexOf('  function clearPartialProposalNodes('),b=src.indexOf('  function canKeepPartialProposals(',a);
 const c=src.indexOf('  async function previewRecommendations('),d=src.indexOf('  function unitedRuntime(',c);
 let release,reads=0,plans=0;const startup=new Promise(r=>release=r),state={partial:{},partialQueue:{},store:{ready:()=>false}},area={hidden:false};
 const deps={partialCurrent:s=>s===state,partialStartup:()=>{reads++;return startup;},recommendationCatalogGeneration:1,homePreferencesReady:true,recommendationIncludeAnime:true,recommendationAudioMode:'all',recommendationSubtitlesMode:'all',recommendationWatchMode:'all',homePreferences:{},homeViewSaved:()=>null,window:{MisioFlixUnitedViews:{partialProposalPlans(){plans++;return [];}}}};
 const api=new Function(...Object.keys(deps),src.slice(a,b)+src.slice(c,d)+';return {clearPartialProposalNodes,previewRecommendations,nextGeneration:()=>++recommendationCatalogGeneration};')(...Object.values(deps));
 const first=api.previewRecommendations(state,area,()=>true);await api.previewRecommendations(state,area,()=>true);assert.equal(reads,1);
 const reader=state.partial,queue=state.partialQueue;area.hidden=true;api.clearPartialProposalNodes(state);
 assert.equal(state.partial,reader);assert.equal(state.partialQueue,queue);
 area.hidden=false;const second=api.previewRecommendations(state,area,()=>true);assert.equal(reads,2);
 // A new recommendation generation supersedes a pending attempt without
 // replacing the shared reader or queue. Late results must not plan twice.
 api.nextGeneration();const third=api.previewRecommendations(state,area,()=>true);assert.equal(reads,3);
 assert.equal(state.partial,reader);assert.equal(state.partialQueue,queue);
 release({revision:'r'});await Promise.all([first,second,third]);assert.equal(plans,1);
});
test('F.3b.6d proposals dispatch before unrelated library registry completion',async()=>{
 const src=require('node:fs').readFileSync(require('node:path').join(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
 const a=src.indexOf('  async function initializeRecommendations('),b=src.indexOf('  function applyRecommendationCatalog(',a);
 let release,alive=true,preview=0,full=0;const area={isConnected:true,replaceChildren(){}},state={};
 const deps={homeRoot:{querySelector:()=>area},recommendationInitialized:false,recommendationCatalogGeneration:0,isCurrent:()=>alive,syncPinButtons(){},own(){},homePreferencesPromise:Promise.resolve(),homePreferencesReady:true,librariesReadyPromise:new Promise(r=>release=r),unitedRuntime:()=>state,partialCurrent:s=>s===state,previewRecommendations:async()=>{preview++;},getRecommendationCatalog:async()=>{full++;}};
 const fn=new Function(...Object.keys(deps),src.slice(a,b)+';return initializeRecommendations;')(...Object.values(deps));
 const work=fn(1);await new Promise(r=>setImmediate(r));assert.equal(preview,1);assert.equal(full,0);alive=false;release();await work;assert.equal(full,0);
});

test('F.3b.7b parsed graph and transferred frames remain deeply immutable and byte-exact',async()=>{
 const source=rows(130).map(r=>({...r,card:{id:r.id,type:r.type,title:r.title,nested:{a:[{b:['a','b']},null,1],empty:{}}}}));
 const snap=snapshot({...header(),extra:{nested:[{a:1}]}},source),scope={server:S,profile:A};
 const state=await U.decode(packet(snap),null,scope,async()=>{},true);
 function deep(value){if(value&&typeof value==='object'){assert.ok(Object.isFrozen(value));for(const child of Object.values(value))deep(child);}}
 deep(state.header);for(const e of state.entries.values())deep(e.row);
 const codec=U.workerCodec,receiver=codec.createWorkerReceiver(scope),list=[...state.entries.values()];
 for(let i=0;i<list.length;i+=64)receiver.consume(i/64,codec.frameWorkerBatch(list.slice(i,i+64)));
 const restored=receiver.finish(codec.workerMetadata(state),Math.ceil(list.length/64));
 assert.equal(restored.revision,state.revision);deep(restored.header);
 for(const [id,e] of restored.entries){deep(e.row);assert.equal(e.json,state.entries.get(id).json);assert.deepEqual(e.row,state.entries.get(id).row);}
 assert.throws(()=>{restored.entries.get(source[0].id).row.card.nested.a[0].b.push('bad');},TypeError);
});

test('F.3b.7d cold impact yields without exposing partial data and preserves the exact initial event',async()=>{
 const source=rows(2050).map((r,i)=>i===1?{...r,plannedAt:'2026-01-01'}:r);
 const collection={id:C,type:'BoxSet',title:'Collection',library_ids:[],member_ids:[source[0].id]};
 source.push(collection);const snap=snapshot(header(),source),scope={server:S,profile:A},state=await U.decode(packet(snap),null,scope);
 const oldDoc=Object.getOwnPropertyDescriptor(globalThis,'document'),oldScheduler=Object.getOwnPropertyDescriptor(globalThis,'scheduler');
 let yields=0,events=[],u;
 try{
  Object.defineProperty(globalThis,'document',{configurable:true,value:{documentElement:{}}});
  Object.defineProperty(globalThis,'scheduler',{configurable:true,value:{yield:async()=>{yields++;assert.equal(u.ready(),false);assert.equal(events.length,0);assert.throws(()=>u.get(source[0].id),/not authorized/);}}});
  u=U.create({getSession:()=>({...scope,session:'A'}),transport:async()=>new Blob(['fixture']),storage:{read:async()=>null,decodeFull:async()=>({state,response:{mode:'full',count:source.length}}),writeVerifiedFull:async()=>true}});
  u.subscribe(e=>events.push(e));await u.open();await u.flush();
  assert.ok(yields>=2);assert.equal(events.length,1);assert.equal(events[0].kind,'ready');
  assert.deepEqual(events[0].changed,source.map(r=>r.id));assert.deepEqual(events[0].libraries,[M,L,'collections']);
  assert.deepEqual(events[0].domains,['membership','watch','watchlist']);assert.deepEqual(events[0].panels,['resume','watchlist']);assert.ok(u.ready());
 }finally{if(oldDoc)Object.defineProperty(globalThis,'document',oldDoc);else delete globalThis.document;if(oldScheduler)Object.defineProperty(globalThis,'scheduler',oldScheduler);else delete globalThis.scheduler;}
});
test('F.3b.7d profile switch during cold impact yield rejects the old publication',async()=>{
 const snap=snapshot(header(),rows(2050)),scope={server:S,profile:A},state=await U.decode(packet(snap),null,scope);
 const oldDoc=Object.getOwnPropertyDescriptor(globalThis,'document'),oldScheduler=Object.getOwnPropertyDescriptor(globalThis,'scheduler');
 let session={...scope,session:'A'},resume,arrived;const paused=new Promise(r=>arrived=r);const events=[];
 try{
  Object.defineProperty(globalThis,'document',{configurable:true,value:{documentElement:{}}});
  Object.defineProperty(globalThis,'scheduler',{configurable:true,value:{yield:()=>new Promise(r=>{resume=r;arrived();})}});
  const u=U.create({getSession:()=>session,transport:async()=>new Blob(['fixture']),storage:{read:async()=>null,decodeFull:async()=>({state,response:{mode:'full',count:2050}}),writeVerifiedFull:async()=>true}});
  u.subscribe(e=>events.push(e));const opening=u.open(),rejection=assert.rejects(opening,/superseded/);await paused;
  session={server:S,profile:B,session:'B'};assert.equal(u.ready(),false);resume();await rejection;assert.equal(events.length,0);assert.equal(u.ready(),false);
 }finally{if(oldDoc)Object.defineProperty(globalThis,'document',oldDoc);else delete globalThis.document;if(oldScheduler)Object.defineProperty(globalThis,'scheduler',oldScheduler);else delete globalThis.scheduler;}
});
