'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const js=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const pick=(a,b)=>{const start=js.indexOf(a),end=js.indexOf(b,start+1);assert(start>=0&&end>start);return js.slice(start,end);};
const id=n=>n.toString(16).padStart(32,'0'),libA=id(900),libB=id(901);
const pool=Array.from({length:603},(_,i)=>({id:id(603-i),type:i%2?'Series':'Movie',watchStatus:'watched',count:2,libraryIds:[i%2?libB:libA],lastPlayed:new Date(1760000000000-i*86400000).toISOString()}));
let token='u1',indexCalls=0,latestCalls=0,resolveIndex=null;const cardCalls=[];
class Box{constructor(){this.isConnected=true;this.children=[];this.childElementCount=0;this.scrollLeft=0;}replaceChildren(...kids){this.children=kids;this.childElementCount=kids.length;}appendChild(k){this.children.push(k);this.childElementCount=this.children.length;}}
const btn=()=>({disabled:false,classList:{toggle(){}},setAttribute(){}});
const row=lib=>({lib:{id:lib},section:{isConnected:true},scroll:new Box(),shuffle:btn(),reset:btn(),recent:btn(),mode:'latest',offset:0,hasMore:false,busy:false});
const makeCard=item=>{const poster={dataset:{}};return {item,poster,querySelector:selector=>selector==='.mf-home-poster'?poster:null};};
const ctx={epoch:1,owner:token,currentToken:()=>token,isCurrent:n=>n===ctx.epoch&&ctx.owner===token,homeRoot:{isConnected:true},SHELF_LIMIT:10,SHELF_MORE_LIMIT:25,RANDOM_LIMIT:5,
 validId:x=>/^[a-f0-9]{32}$/.test(x),compactId:x=>String(x||'').replace(/-/g,''),makeCard,own:(tag,cls,label)=>({tag,cls,label,appendChild(){},addEventListener(){}}),
 request:async url=>{if(url==='/home/history-index'){indexCalls++;return new Promise(resolve=>resolveIndex=resolve);}latestCalls++;return {items:[{id:id(1)}],hasMore:false};},
 recommendationCards:async ids=>{cardCalls.push([...ids]);return ids.filter(x=>x!==id(603)).map(x=>({id:x}));}};
vm.createContext(ctx);vm.runInContext(js.slice(js.indexOf('  const shelfSortModes='),js.indexOf('  // Pointer-driven mouse / stylus drag')),ctx);vm.runInContext(pick('  let historyIndexCache=null;','  function shelfShell(lib){')+pick('  function acceptShelfResponse(row,data,mode,start){','  function showNativePlaybackWarning()'),ctx);
(async()=>{
 const a=row(libA),b=row(libB);
 const first=ctx.loadShelf(a,'recent',true),second=ctx.loadShelf(b,'recent',true);
 assert.equal(indexCalls,1,'parallel carousels share a single pending index');
 // Invalid or absent playback dates must never become history cards, regardless of watch state.
 const invalid=[{...pool[0],id:id(700),lastPlayed:null},{...pool[1],id:id(701),lastPlayed:'invalid'}, {id:id(702),type:'Series',watchStatus:'watched',count:10,libraryIds:[libA]}];
 resolveIndex([...pool].reverse().concat(invalid));await Promise.all([first,second]);
 const pa=pool.filter(x=>x.libraryIds[0]===libA),pb=pool.filter(x=>x.libraryIds[0]===libB);
 assert.equal(a.offset,10);assert.equal(b.offset,10);assert.equal(a.scroll.children.length,9,'deleted title does not prevent paging');
 assert.deepEqual(a.scroll.children.map(x=>x.item.id),pa.slice(1,10).map(x=>x.id));
 assert.deepEqual(b.scroll.children.map(x=>x.item.id),pb.slice(0,10).map(x=>x.id));
 assert.equal(a.scroll.children[0].poster.dataset.mfHistorySummary,'1');
 await ctx.loadShelf(a,'recent',false);assert.equal(a.offset,35);assert.equal(b.offset,10);assert.equal(a.scroll.children.length,34);
 assert.deepEqual(a.scroll.children.map(x=>x.item.id),pa.slice(1,35).map(x=>x.id));
 await ctx.loadShelf(a,'latest',true);assert.equal(a.mode,'latest');assert.equal(b.mode,'recent');assert.equal(latestCalls,1);
 await ctx.loadShelf(a,'recent',true);assert.equal(indexCalls,1,'return to recent uses the same index');
 const history=await ctx.loadHistoryIndex();assert.equal(history.length,603);assert.equal(indexCalls,1,'global history shares carousel index');
 const page=await ctx.historyCardPage(history,0,24);assert.equal(page.nextStartIndex,24);assert.equal(page.items.length,23);assert.equal(page.hasMore,true);
 const refresh=ctx.loadHistoryIndex(true);assert.equal(indexCalls,2);resolveIndex(pool.slice(0,11));assert.equal((await refresh).length,11);
 const old=ctx.loadHistoryIndex(true);assert.equal(indexCalls,3);const oldResolve=resolveIndex;token='u2';ctx.owner=token;ctx.epoch++;
 const fresh=ctx.loadHistoryIndex();assert.equal(indexCalls,4);resolveIndex([pool[1]]);await fresh;oldResolve(pool);
 await assert.rejects(old,/odświeżona/);assert.equal((await ctx.loadHistoryIndex()).length,1,'old user result cannot replace new index');
 assert(cardCalls.every(ids=>ids.length<=25));
 console.log('PASS 182: 603 roots, two independent carousels, global history, shared index, pagination, refresh and user isolation');
})().catch(err=>{console.error(err);process.exitCode=1;});
