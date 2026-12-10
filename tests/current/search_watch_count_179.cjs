'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const source=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const begin=source.indexOf('  function watchClassification(item,state){'),end=source.indexOf('  function fitsSearch(',begin);assert(begin>=0&&end>begin);
function own(tag,cls='',text=''){return {tag,cls,text,children:[],handlers:{},attrs:{},appendChild(x){this.children.push(x);},replaceChildren(...x){this.children=x;},setAttribute(k,v){this.attrs[k]=v;},addEventListener(k,f){this.handlers[k]=f;}};}
let token='user1',scope='server:user1',fail=false,changeOwner=false,paints=0,requests=[];
const id=n=>n.toString(16).padStart(32,'0');
const pool=Array.from({length:173},(_,i)=>({id:id(i+1),candidate:i!==171}));
const ctx={owner:token,currentToken:()=>token,catalogScope:()=>scope,activeSearch:null,compactId:x=>String(x||'').replace(/-/g,'').toLowerCase(),validId:x=>/^[a-f0-9]{32}$/.test(x),fitsSearch:(item,state,withText,withWatch)=>{assert.equal(withWatch,false);return item.candidate;},own,optionNode:(value,label)=>Object.assign(own('option','',label),{value}),append:(node,...children)=>children.forEach(child=>node.appendChild(child)),paintSearchResults:()=>paints++,request:async url=>{
 requests.push(url);if(fail)throw Error('offline');const ids=decodeURIComponent(url.split('&ids=')[1]).split(',');assert.ok(ids.length<=80);if(changeOwner){token='user2';scope='server:user2';}
 return ids.filter(x=>x!==id(173)).map(x=>{const n=parseInt(x,16);return {id:x,watchStatus:n===1?'watched':n===2?'started':'unwatched',count:n===1?1:n===2?3:n===3?2:n===4?5:0};}).concat({id:id(999),watchStatus:'watched',count:10});
}};
vm.createContext(Object.assign(ctx,{MisioFlixCatalogRules:require("../../src/Jellyfin.Plugin.MisioFlix/Web/catalog-rules.js")}));vm.runInContext(source.slice(begin,end),ctx);
(async()=>{
 const s={kind:'media',pool,overlay:{isConnected:true},status:{},watchChoices:own('div'),watchMode:0,watchMin:2,watchRequestId:0};ctx.activeSearch=s;ctx.resetWatchStatusSnapshot(s);ctx.drawWatchFilter(s);
 assert.equal(s.watchSelect.children.length,4);assert.equal(s.watchMinLabel.hidden,true);
 s.watchSelect.value='3';s.watchSelect.handlers.change();assert.equal(s.watchMode,3);assert.equal(s.watchMinLabel.hidden,false);
 await ctx.loadWatchStatusSnapshot(s);assert.equal(requests.length,3);assert.equal(s.watchLoaded.size,173);assert.equal(s.watchSnapshot.has(id(999)),false);assert.equal(s.watchSnapshot.has(id(173)),false);
 assert.equal(ctx.watchModeMatches(pool[0],s),false);assert.equal(ctx.watchModeMatches(pool[1],s),true);assert.equal(ctx.watchModeMatches(pool[2],s),true);assert.equal(ctx.watchModeMatches(pool[3],s),true);
 s.watchMinInput.value='4';s.watchMinInput.handlers.change();assert.equal(s.watchMin,4);assert.equal(ctx.watchModeMatches(pool[1],s),false);assert.equal(ctx.watchModeMatches(pool[3],s),true);
 s.watchMinInput.value='1';s.watchMinInput.handlers.change();assert.equal(s.watchMin,2);
 s.watchMode=1;assert.equal(ctx.watchModeMatches(pool[0],s),true);assert.equal(ctx.watchModeMatches(pool[1],s),false);
 s.watchMode=2;assert.equal(ctx.watchModeMatches(pool[1],s),true);assert.equal(ctx.watchModeMatches(pool[172],s),false);
 await ctx.loadWatchStatusSnapshot(s);assert.equal(requests.length,3,'no re-fetch on threshold change');
 pool[171].candidate=true;await ctx.loadWatchStatusSnapshot(s);assert.equal(requests.length,3,'changing another filter does not reload the title pool');
 pool.push({id:id(174),type:'Season'});await ctx.loadWatchStatusSnapshot(s);assert.equal(requests.length,3,'no season lookup until explicitly selected');
 s.includeSeasons={checked:true};await ctx.loadWatchStatusSnapshot(s);assert.equal(requests.length,4,'new season scope loaded once');
 s.includeSeasons.checked=false;await ctx.loadWatchStatusSnapshot(s);s.includeSeasons.checked=true;await ctx.loadWatchStatusSnapshot(s);assert.equal(requests.length,4,'season toggle reuses previous snapshot');
 ctx.resetWatchStatusSnapshot(s);fail=true;await ctx.loadWatchStatusSnapshot(s);assert.equal(s.watchError,true);assert.match(ctx.watchSearchSource(s),/niepełne/);const count=requests.length;await ctx.loadWatchStatusSnapshot(s);assert.equal(requests.length,count,'no infinite retry');
 fail=false;ctx.resetWatchStatusSnapshot(s);changeOwner=true;await ctx.loadWatchStatusSnapshot(s);assert.equal(s.watchSnapshot.size,0,'late response from previous identity discarded');
 console.log('PASS 179: shared filter, minimum >=2, historical counts during rewatches, >30 items, bounded batches, unknown/unauthorized, retry, user isolation');
})().catch(e=>{console.error(e);process.exitCode=1;});
