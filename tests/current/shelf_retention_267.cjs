'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm'),crypto=require('node:crypto');
const text=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const code=text.slice(text.indexOf('  const sharedMetadata=new Map()'),text.indexOf('  async function requestUnshared('));
const id=n=>n.toString(16).padStart(32,'0'),hash=x=>crypto.createHash('sha256').update(JSON.stringify(x)).digest('hex');
const libraries=[1,2,3,4].map(id), pages=new Map(),calls=[];let identity='A',now=0,denied=false;
const tile=n=>({id:id(n),type:'Movie',anime:false,title:'Film '+n,genres:['Drama'],userRating:1});
for(let i=0;i<libraries.length;i++)pages.set(libraries[i]+':latest:0',Array.from({length:10},(_,j)=>tile(100+i*10+j)));
pages.set(libraries[0]+':latest:10',Array.from({length:10},(_,j)=>tile(200+j)));
pages.set(libraries[0]+':random:0',Array.from({length:10},(_,j)=>tile(300+j)));
pages.set('collections:latest:0',Array.from({length:10},(_,j)=>({...tile(400+j),type:'BoxSet'})));
const ctx={URLSearchParams,owner:'token',currentToken:()=> 'token',registryIdentity:()=>identity,validId:x=>/^[a-f0-9]{32}$/.test(x||''),compactId:x=>String(x||'').replace(/-/g,'').toLowerCase(),Date:{now:()=>now},requestUnshared:async(path,method,payload)=>{
 if(denied)throw Error('HTTP 403');
 const u=new URL(path,'http://mock.invalid'),q=u.searchParams,batch=u.pathname.includes('/shelves'),collection=u.pathname.includes('/collections');
 const known=new Map(payload?Object.entries(payload.known): (q.get('known')||'').split(',').filter(Boolean).map(s=>s.split(':')));
 const ids=batch?(payload?.ids||q.get('ids').split(',')):[collection?'collections':q.get('libraryId')];
 const mode=q.get('mode')||'latest',start=Number(q.get('startIndex')||0);let changedCount=0;
 const rows=ids.map(libraryId=>{const items=pages.get(libraryId+':'+mode+':'+start)||[];const changed=[],unchanged=[];for(const item of items){const h=hash(item);if(known.get(item.id)===h)unchanged.push(item.id);else changed.push({hash:h,item});}changedCount+=changed.length;return {libraryId,mode,startIndex:start,hasMore:false,nextStartIndex:start+items.length,order:items.map(x=>x.id),cardPayload:{cardSync:1,changed,unchanged}};});
 calls.push({path,method,known:known.size,changed:changedCount});return JSON.parse(JSON.stringify(batch?{cardSync:1,shelves:rows}:rows[0]));
}};
vm.createContext(ctx);vm.runInContext(code+'\nthis.api={request,sharedCardStats};',ctx);
(async()=>{const {request,sharedCardStats}=ctx.api;const batch='/home/shelves?ids='+libraries.join(',');let rows=await request(batch);assert.equal(rows.length,4);assert.equal(calls.at(-1).changed,40);
 now=600000;rows=await request(batch);assert.equal(calls.at(-1).method,'POST');assert.equal(calls.at(-1).known,40);assert.equal(calls.at(-1).changed,0);assert.equal(rows.flatMap(r=>r.items).length,40);
 const list=pages.get(libraries[0]+':latest:0');list[0].userRating=8;const removed=list.pop();list.unshift(tile(999));rows=await request(batch);assert.equal(calls.at(-1).changed,2);assert.equal(rows[0].items[0].id,id(999));assert.equal(rows[0].items[1].userRating,8);assert.ok(!rows.flatMap(r=>r.items).some(x=>x.id===removed.id));
 const paths=['/home/shelf?libraryId='+libraries[0]+'&mode=latest&startIndex=10','/home/shelf?libraryId='+libraries[0]+'&mode=random&startIndex=0','/home/collections?mode=latest&startIndex=0'];for(const path of paths)await request(path);
 now+=3600000;for(const path of paths){const shelf=await request(path);assert.equal(shelf.items.length,10);assert.equal(calls.at(-1).changed,0);}
 denied=true;await assert.rejects(request(batch),/403/);denied=false;identity='B';assert.equal(sharedCardStats().size,0);await request(batch);assert.equal(calls.at(-1).known,0);assert.equal(calls.at(-1).changed,40);
 console.log('PASS 267 retention: 40 cards after 10 min, delta add/remove/rating, next/random/collection after 1 h, fresh auth and profile isolation');
})().catch(error=>{console.error(error);process.exitCode=1;});
