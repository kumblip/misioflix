'use strict';
const assert=require('node:assert/strict');
const U=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-catalog.js'),V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js');
const id=n=>n.toString(16).padStart(32,'0'),server=id(901),profile=id(902),libraries=[1,2,3,4].map(id);
const tile=(n,lib,type='Movie')=>({id:id(n),type,nativeType:type,title:'Film '+n,anime:false,date_added:String(n).padStart(8,'0'),library_ids:lib?[lib]:[],shelf_ids:lib?[lib]:[],card:{id:id(n),type,anime:false,title:'Film '+n,genres:['Drama'],userRating:1}});
const rows=libraries.flatMap((lib,i)=>Array.from({length:20},(_,j)=>tile(100+i*30+j,lib))).concat(Array.from({length:10},(_,i)=>tile(400+i,null,'BoxSet')));
const headerJson=JSON.stringify({schemaVersion:1,server,profile,languageRevision:'1',malAccount:0,coverage:['media'],libraries:libraries.map((id,i)=>({id,name:'Library '+i,category:'movies'}))});
function packet(rs){const entries=new Map(rs.map(row=>{const json=JSON.stringify(row);return [row.id,{id:row.id,json,hash:U.sha256(json)}];}));return {schemaVersion:1,mode:'full',baseRevision:null,revision:U.sha256(U.manifest(U.sha256(headerJson),entries)),headerJson,count:rs.length,changed:[...entries.values()],removed:[]};}
let current=packet(rows),network=0;
const store=U.create({getSession:()=>({server,profile,session:'A'}),transport:async()=>{network++;return current;},requireCoverage:['media']});
const view=V.create(store),batch='/home/shelves?ids='+libraries.join(',');
const paths=['/home/shelf?libraryId='+libraries[0]+'&mode=latest&startIndex=10','/home/shelf?libraryId='+libraries[0]+'&mode=random&startIndex=0','/home/collections?mode=latest&startIndex=0'];
(async()=>{
 await store.open();const before=view.read(batch,'GET');assert.equal(before.length,4);assert.equal(before.flatMap(r=>r.items).length,40);
 for(const shelf of before)for(const card of shelf.items)assert.strictEqual(card,store.get(card.id).card);
 for(let i=0;i<5;i++){const again=view.read(batch,'GET');assert.strictEqual(again[0].items[0],before[0].items[0]);}assert.equal(network,1);
 const first=before[0].items[0],removed=before[0].items[1],added=tile(999,libraries[0]);
 current=packet(rows.filter(r=>r.id!==removed.id).map(r=>r.id===first.id?{...r,card:{...r.card,userRating:8}}:r).concat(added));await store.sync();
 const after=view.read(batch,'GET');assert.equal(after[0].items[0].id,added.id);assert.equal(after[0].items[1].userRating,8);assert.ok(!after.flatMap(r=>r.items).some(x=>x.id===removed.id));assert.strictEqual(after[1].items[0],before[1].items[0]);
 const sizes=[10,5,10];for(let i=0;i<paths.length;i++){const shelf=view.read(paths[i],'GET');assert.equal(shelf.items.length,sizes[i]);for(const card of shelf.items)assert.strictEqual(card,store.get(card.id).card);}
 assert.equal(network,2);store.invalidateAccess();assert.throws(()=>view.read(batch,'GET'),/not authorized/);
 console.log('PASS 267 canonical shelves: 40 cards, add/remove/rating, unchanged objects, next/random/collection, no second transport or stale authorization');
})().catch(error=>{console.error(error);process.exitCode=1;});
