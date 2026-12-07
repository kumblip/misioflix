'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const src=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
const extract=(a,b)=>{const i=src.indexOf(a),j=src.indexOf(b,i);assert(i>=0&&j>i);return src.slice(i,j);};
const id=n=>n.toString(16).padStart(32,'0');
let calls=[],now=1000,token='a',identity='server-a-user-a',active=true,clock=1;
const DateMock=class extends Date{static now(){return now;}};
const ctx={Date:DateMock,AbortController,epoch:1,currentToken:()=>token,registryIdentity:()=>identity,isCurrent:serial=>active&&serial===clock,validId:x=>/^[a-f0-9]{32}$/i.test(String(x||'').replace(/-/g,'')),compactId:x=>String(x||'').replace(/-/g,'').toLowerCase(),MisioFlixCatalogRules:require('../../src/Jellyfin.Plugin.MisioFlix/Web/catalog-rules.js'),request:(path,method,payload,timeout,signal)=>new Promise((resolve,reject)=>calls.push({path,signal,resolve,reject}))};
vm.createContext(ctx);vm.runInContext(extract('  const customSortOptions=','  let carouselFactsCache=null;'),ctx);
const item=(n,remaining,watch_status='started',date='2026-10-12T10:00:00Z',type='Series')=>({id:id(n),remaining,watch_status,last_played:date,type});
const rows=[item(1,2),item(2,1),item(3,1,'started','2026-11-12T10:00:00Z'),item(4,0,'watched'),item(5,12,'unwatched'),item(6,null),item(7,2,'started',undefined,'Movie'),item(8,3)];
(async()=>{
 const p=ctx.finishFacts(),p2=ctx.finishFacts();assert.equal(p,p2);assert.equal(calls.length,1);assert.equal(calls[0].path,'/home/finish-facts');
 calls[0].resolve({items:rows});const f=await p;assert.equal(f.byId.size,4);
 const pool=[...rows.slice(0,7),item(99,1)]; // 8 is not in this rail; 99 is stale catalog data.
 assert.deepEqual(Array.from(ctx.finishOrdered(pool,f),x=>x.id),[id(3),id(2),id(1)]);
 assert.equal(await ctx.finishFacts(),f);assert.equal(calls.length,1);
 now+=61000;const expiry=ctx.finishFacts();assert.equal(calls.length,2);calls[1].resolve({items:[]});assert.equal((await expiry).byId.size,0);
 ctx.clearFinishFacts();const stale=ctx.finishFacts();const rejection=assert.rejects(stale,/odświeżone/);ctx.clearFinishFacts();assert(calls[2].signal.aborted);calls[2].resolve({items:rows});await rejection;
 const failure=ctx.finishFacts();const failcheck=assert.rejects(failure,/503/);calls[3].reject(Error('HTTP 503'));await failcheck;
 const pending=ctx.finishFacts();const scopecheck=assert.rejects(pending,/odświeżone/);identity='server-b-user-b';token='b';const fresh=ctx.finishFacts();assert(calls[4].signal.aborted);calls[4].resolve({items:rows});calls[5].resolve({items:[item(10,1)]});await scopecheck;assert.equal((await fresh).byId.has(id(10)),true);
 active=false;await assert.rejects(ctx.finishFacts(),/użytkownika/);assert.equal(calls.length,6);
 console.log('PASS 252: Finish order parity, strict eligibility, shared requests, expiry, failure retry, cancellation, account/server change');
})().catch(e=>{console.error(e);process.exitCode=1;});
