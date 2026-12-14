'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const U=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-catalog.js'),V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js');
const src=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const start=src.indexOf('  async function recommendationCards('),end=src.indexOf('  // v0.4.110:',start);
assert(start>0&&end>start);
const id=n=>n.toString(16).padStart(32,'0'),server=id(901),profile=id(902),lib=id(903);
const rows=Array.from({length:35},(_,i)=>{const k=id(i+1);return {id:k,type:'Movie',nativeType:'Movie',title:'Title '+i,anime:false,library_ids:[lib],card:{id:k,type:'Movie',title:'Title '+i,anime:false}};});
const headerJson=JSON.stringify({schemaVersion:1,server,profile,languageRevision:'1',malAccount:0,coverage:['media'],libraries:[{id:lib,name:'Movies',category:'movies'}]});
function packet(rs){const entries=new Map(rs.map(row=>{const json=JSON.stringify(row);return [row.id,{id:row.id,json,hash:U.sha256(json)}];}));return {schemaVersion:1,mode:'full',baseRevision:null,revision:U.sha256(U.manifest(U.sha256(headerJson),entries)),headerJson,count:rs.length,changed:[...entries.values()],removed:[]};}
let current=packet(rows),network=0,session='A',release,hold=false;
const store=U.create({getSession:()=>({server,profile,session}),transport:async()=>{network++;return current;},requireCoverage:['media']});
const view=V.create(store);
const ctx={validId:x=>/^[0-9a-f]{32}$/i.test(x),compactId:x=>x.toLowerCase(),unitedRead:async(path,method)=>{await store.open();if(hold)await new Promise(r=>release=r);return view.read(path,method);}};
vm.createContext(ctx);vm.runInContext(src.slice(start,end),ctx);
(async()=>{
 const lists=await Promise.all(Array.from({length:6},(_,i)=>ctx.recommendationCards(rows.slice(i*5,i*5+10).map(r=>r.id))));
 assert.equal(network,1);lists.forEach((list,i)=>{assert.deepEqual(Array.from(list,c=>c.id),rows.slice(i*5,i*5+10).map(r=>r.id));for(const c of list)assert.strictEqual(c,store.get(c.id).card);});
 assert.strictEqual(lists[0][5],lists[1][0]);
 const denied=id(999);assert.deepEqual(Array.from(await ctx.recommendationCards([denied,rows[0].id,rows[0].id]),c=>c.id),[rows[0].id]);
 assert.equal((await ctx.recommendationCards(rows.map(r=>r.id))).length,25);
 const before=lists[0][0];current=packet(rows.map((r,i)=>i===0?{...r,card:{...r.card,title:'Changed'}}:r));await store.sync();
 const after=(await ctx.recommendationCards([rows[0].id]))[0];assert.notStrictEqual(after,before);assert.equal(after.title,'Changed');assert.strictEqual(after,store.get(after.id).card);
 let alive=true;hold=true;const stale=ctx.recommendationCards([rows[0].id],()=>alive);await new Promise(r=>setImmediate(r));alive=false;release();await assert.rejects(stale,/Zmieniono widok/);
 assert.equal(network,2);assert(!src.includes('const recommendationCardCache')&&!src.includes('let recommendationCardQueue'));
 console.log('PASS proposal cards: one authenticated transport, overlapping consumers reuse canonical objects, denied IDs omitted, changed object and stale view guarded');
})().catch(e=>{console.error(e);process.exitCode=1;});
