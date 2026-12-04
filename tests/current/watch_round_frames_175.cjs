'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const src=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/local-watch.js','utf8');
const a='a'.repeat(32),b='b'.repeat(32),uid='c'.repeat(32);
class Node{
 constructor(id,anime=false){this.attrs=new Map([['data-id',id]]);this.dataset={mfLocalId:id,mfDetailId:id,mfAnime:anime?'1':'0'};this.children=[];this.classList={contains:()=>false};}
 getAttribute(k){return this.attrs.get(k)??null;}setAttribute(k,v){this.attrs.set(k,String(v));}removeAttribute(k){this.attrs.delete(k);}hasAttribute(k){return this.attrs.has(k);}
 querySelector(q){return q==='.mf-round-count'?this.children.find(x=>x.className==='mf-round-count')||null:null;}querySelectorAll(){return [];}
 appendChild(n){this.children.push(n);n.remove=()=>{this.children=this.children.filter(x=>x!==n);};}
}
const poster=new Node(a),anime=new Node(b,true);let user=uid,token='first',answer=[],time=10000;
const window={ApiClient:{getCurrentUserId:()=>user,accessToken:()=>token,serverId:()=> 'server'},setTimeout:()=>1,dispatchEvent(){}};
const document={hidden:false,readyState:'loading',addEventListener(){},createElement(){return {textContent:'',className:''};},querySelectorAll(){return [poster,anime];}};
const context=vm.createContext({MisioFlixCatalogRules:require("../../src/Jellyfin.Plugin.MisioFlix/Web/catalog-rules.js"),window,document,location:{hash:'#/home'},AbortController,Event,Date:{now:()=>time},clearTimeout(){},fetch:async()=>({ok:true,json:async()=>answer})});
vm.runInContext(src.replace(/\}\)\(\);\s*$/,'window.test={cache,paint,refresh,checkOwner,roundState,setCollect:(fn)=>collect=fn};})();'),context);
const t=window.test;
t.setCollect(()=>[{node:poster,id:a,kind:'poster'},{node:anime,id:b,kind:'poster'}]);
(async()=>{
 assert.equal(t.roundState('unwatched',0),'unwatched');assert.equal(t.roundState('started',0),'started');
 assert.equal(t.roundState('unwatched',1),'rewatch-waiting');assert.equal(t.roundState('started',3),'rewatching');assert.equal(t.roundState('watched',4),'watched');
 anime.setAttribute('data-mf-watch','watched');
 answer=[{id:a,type:'Series',watchStatus:'started',count:1,round:2,malPending:false},{id:b,type:'Season',watchStatus:'unwatched',count:5,round:3,malPending:true}];
 await t.refresh();assert.equal(poster.getAttribute('data-mf-round-state'),'rewatching');assert.equal(poster.children.length,0);assert.equal(poster.getAttribute('data-mf-round-count'),'1');
 assert.equal(anime.getAttribute('data-mf-round-state'),'rewatch-waiting');assert.equal(anime.getAttribute('data-mf-round-pending'),'1');assert.equal(anime.getAttribute('data-mf-watch'),'watched');
 time+=31000;answer=[{id:a,type:'Series',watchStatus:'watched',count:2,round:2},{id:b,type:'Season',watchStatus:'started',count:6,round:3,malPending:true}];await t.refresh();
 assert.equal(poster.getAttribute('data-mf-round-state'),'watched');assert.equal(poster.children[0].textContent,'2×');assert.equal(poster.children.length,2);assert.equal(poster.children[1].className,'mf-ap-rewatch-count');assert.equal(poster.children[1].textContent,'1↻');
 assert.equal(anime.getAttribute('data-mf-round-state'),'rewatching');assert.equal(anime.children[0].textContent,'6×');assert.equal(anime.getAttribute('data-mf-round-pending'),'1');
 time+=31000;answer=[];await t.refresh();assert.equal(poster.getAttribute('data-mf-round-state'),null);assert.equal(poster.children.length,0);assert.equal(anime.getAttribute('data-mf-round-pending'),null);
 time+=31000;answer=[{id:a,type:'Series',watchStatus:'started',count:2,round:3}];await t.refresh();user='d'.repeat(32);token='other';t.checkOwner();assert.equal(poster.getAttribute('data-mf-round-count'),null);assert.equal(poster.children.length,0);
 console.log('PASS 175: first/rewatch colours, counts, MAL pending, omission, user switch');
})().catch(e=>{console.error(e);process.exitCode=1;});
