'use strict';
const assert=require('node:assert/strict');
const fs=require('node:fs');const vm=require('node:vm');
const src=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/local-watch.js','utf8');
const a='a'.repeat(32),b='b'.repeat(32),u='c'.repeat(32),v='d'.repeat(32);
class Node{
  constructor(id){this.attrs=new Map([['data-id',id]]);this.dataset={mfLocalId:id,mfDetailId:id};}
  getAttribute(k){return this.attrs.get(k)??null;}
  setAttribute(k,v){this.attrs.set(k,String(v));}
  removeAttribute(k){this.attrs.delete(k);}
  hasAttribute(k){return this.attrs.has(k);}
  querySelector(){return null;}
  querySelectorAll(){return [];}
}
let uid=u,token='first',requests=[],answer=[],now=100000,scheduled=0,player=false;
const poster=new Node(a),detail=new Node(a),episode=new Node(b),native=new Node(a);
const window={ApiClient:{getCurrentUserId:()=>uid,accessToken:()=>token,serverId:()=> 'server'},setTimeout:()=>{scheduled++;return 1;},MisioFlixPlayerActive:()=>player,dispatchEvent(){}};
const document={hidden:false,readyState:'loading',addEventListener(){},querySelectorAll:s=>s.includes('local-painted')?[poster,native]:s.includes('local-episode-watch')?[detail,episode]:[]};
const context=vm.createContext({MisioFlixCatalogRules:require("../../src/Jellyfin.Plugin.MisioFlix/Web/catalog-rules.js"),window,document,location:{hash:'#/home'},AbortController,Event,Date:{now:()=>now},clearTimeout(){},fetch:async(url,options)=>{requests.push({url,options});return {ok:true,json:async()=>answer};}});
vm.runInContext(src.replace(/\}\)\(\);\s*$/,'window.test={cache,paint,refresh,checkOwner,schedule,noteMutations,setCollect:(fn)=>collect=fn};})();'),context);
const t=window.test;
const rows=()=>[{node:poster,id:a,kind:'poster'},{node:native,id:a,kind:'native'},{node:detail,id:a,kind:'detail'},{node:episode,id:b,kind:'episode'}];
t.setCollect(rows);
(async()=>{
 answer=[{id:a,type:'Series',watchStatus:'started'},{id:b,type:'Episode',watchStatus:'watched'}];
 await t.refresh();
 assert.equal(requests.length,1);assert.match(requests[0].url,/^\/MisioFlix\/api\/local-watch\?ids=/);assert.equal(requests[0].options.method,undefined);assert.equal(requests[0].options.credentials,'same-origin');
 assert.equal(poster.getAttribute('data-mf-watch'),'started');assert.equal(native.getAttribute('data-mf-watch'),'started');assert.equal(detail.getAttribute('data-mf-local-watch'),'started');assert.equal(episode.getAttribute('data-mf-local-episode-watch'),'watched');
 assert.equal(window.MisioFlixLocalWatchState(a,'unwatched'),'started');
 await t.refresh();assert.equal(requests.length,1,'fresh cache prevents repeat request');
 // Reused detail and episode cannot retain an earlier title’s frame.
 detail.dataset.mfDetailId=b;episode.setAttribute('data-id',a);t.paint([{node:detail,id:b,kind:'detail'},{node:episode,id:a,kind:'episode'}]);
 assert.equal(detail.getAttribute('data-mf-local-watch'),'watched');assert.equal(episode.getAttribute('data-mf-local-episode-watch'),null,'non-episode cannot paint episode row');
 // Authoritative omission (including anime) removes old local state.
 detail.dataset.mfDetailId=a;episode.setAttribute('data-id',b);now+=31000;answer=[];await t.refresh();
 assert.equal(poster.getAttribute('data-mf-watch'),null);assert.equal(detail.getAttribute('data-mf-local-watch'),null);
 // Switching user clears previous user state and does not erase a MAL card.
 now+=31000;answer=[{id:a,type:'Movie',watchStatus:'watched'}];await t.refresh();native.dataset.mfAnime='1';native.setAttribute('data-mf-watch','started');uid=v;token='second';t.checkOwner();
 assert.equal(poster.getAttribute('data-mf-watch'),null);assert.equal(native.getAttribute('data-mf-watch'),'started');assert.equal(window.MisioFlixLocalWatchState(a,'unwatched'),'unwatched');
 // Search cards use their own title snapshot, never the episode/detail endpoint.
 const before=requests.length;window.MisioFlixSearchWatchRow=id=>({id,type:'Series',watchStatus:'watched',count:3,round:3});
 t.setCollect(()=>[{node:poster,id:a,kind:'poster',search:true}]);
 await t.refresh();assert.equal(requests.length,before,'search poster uses snapshot');
 assert.equal(poster.getAttribute('data-mf-round-state'),'watched');assert.equal(poster.getAttribute('data-mf-round-count'),'3');
 window.MisioFlixSearchWatchRow=id=>({id,type:'Series',watchStatus:'started',count:3,round:4});
 await t.refresh();assert.equal(requests.length,before);assert.equal(poster.getAttribute('data-mf-round-state'),'rewatching');
 // Hidden/player events must not enqueue timers or start visible scans.
 let scans=0;t.setCollect(()=>{scans++;return rows();});
 let count=scheduled;
 document.hidden=true;for(let i=0;i<100;i++){t.schedule();t.noteMutations([]);}await t.refresh();
 assert.equal(scheduled,count);assert.equal(scans,0);assert.equal(requests.length,before);
 document.hidden=false;player=true;for(let i=0;i<100;i++){t.schedule();t.noteMutations([]);}await t.refresh();
 assert.equal(scheduled,count);assert.equal(scans,0);
 player=false;context.location.hash='#/video?id=example';t.schedule();await t.refresh();
 assert.equal(scheduled,count);assert.equal(scans,0);
 context.location.hash='#/home';t.schedule();assert.equal(scheduled,count+1);
 console.log('PASS local frames: batched authenticated reads, state updates, cache, omissions, reused rows, isolated users and MAL, no inactive scan timers');
})().catch(e=>{console.error(e);process.exitCode=1;});
