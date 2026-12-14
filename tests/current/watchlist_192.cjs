'use strict';
const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict');
const js=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const a=js.indexOf('  let watchlistShelf=null;'),b=js.indexOf('  function makeWatchlistShelf',a);
const x='a'.repeat(32),y='b'.repeat(32);let token='u1',calls=[],paint=0;
const lists={u1:{[x]:'2026-11-01T10:00:00Z',[y]:'2026-12-01T10:00:00Z'},u2:{}};
const ctx={owner:token,currentToken:()=>token,validId:s=>/^[a-f0-9]{32}$/.test(s),compactId:s=>s,activeSearch:null,unitedRead:async()=>({...lists[token]}),paintWatchlistShelf:()=>{paint++},window:{dispatchEvent(){}},Event,request:async(path,method,payload)=>{calls.push([token,path,method,payload]);if(method==='POST'){let id=path.split('/').pop();if(payload.planned)lists[token][id]='2026-12-02T10:00:00Z';else delete lists[token][id];return{planned:payload.planned,mal:'local'}}return {...lists[token]}}};
vm.createContext(ctx);vm.runInContext(js.slice(a,b)+'\nthis.read=loadWatchlist;this.change=changeWatchlist;',ctx);
(async()=>{const [first,second]=await Promise.all([ctx.read(),ctx.read()]);assert.deepEqual(Array.from(first),[y,x]);assert.deepEqual(Array.from(second),[y,x]);assert.equal(calls.length,0);await ctx.read();assert.equal(calls.length,0);await ctx.change(y,false);assert.equal(paint,1);assert.deepEqual(Array.from(await ctx.read()),[x]);token='u2';await assert.rejects(ctx.read());ctx.owner=token;assert.deepEqual(Array.from(await ctx.read()),[]);await ctx.change(y,true);assert.deepEqual(Array.from(await ctx.read()),[y]);assert.equal(Object.keys(lists.u1).length,1);console.log('PASS 192: watchlist coalescing, ordering, local edits, token isolation and invalidation');})().catch(e=>{console.error(e);process.exitCode=1});
