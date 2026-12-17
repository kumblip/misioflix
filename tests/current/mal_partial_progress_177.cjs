'use strict';
globalThis.MisioFlixCatalogRules=require("../../src/Jellyfin.Plugin.MisioFlix/Web/catalog-rules.js");
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const dir='src/Jellyfin.Plugin.MisioFlix/Web/';
const src=fs.readFileSync(dir+'local-watch.js','utf8');
const id='a'.repeat(32);
class Node{
 constructor(){this.attrs=new Map();this.children=[];this.dataset={mfLocalId:id,mfAnime:'1'};this.classList={contains:()=>false};}
 getAttribute(k){return this.attrs.get(k)??null;}setAttribute(k,v){this.attrs.set(k,String(v));}hasAttribute(k){return this.attrs.has(k);}removeAttribute(k){this.attrs.delete(k);}
 querySelector(q){return this.children.find(x=>'.'+x.className===q)||null;}appendChild(x){this.children.push(x);x.parent=this;}remove(){this.parent.children=this.parent.children.filter(x=>x!==this);}
}
const window={},document={readyState:'loading',addEventListener(){},createElement:()=>new Node()};
vm.runInContext(src.replace(/\}\)\(\);\s*$/,'window.test={cache,paint};})();'),vm.createContext({MisioFlixCatalogRules:require("../../src/Jellyfin.Plugin.MisioFlix/Web/catalog-rules.js"),window,document}));
const t=window.test,node=new Node();
const paint=(pendingStatus,state='started',count=0,pending=false)=>{t.cache.set(id,{state,count,round:1,type:'Series',pendingStatus,pending});t.paint([{node,id,kind:'poster'}]);};
paint('on_hold');assert.equal(node.getAttribute('data-mf-round-state'),'on_hold');
paint('dropped','started',2,true);assert.equal(node.getAttribute('data-mf-round-state'),'dropped');assert.equal(node.getAttribute('data-mf-round-count'),'2');assert.equal(node.getAttribute('data-mf-round-pending'),'1');
paint(null,'started',2,true);assert.equal(node.getAttribute('data-mf-round-state'),'rewatching');
paint(null,'watched',3);assert.equal(node.getAttribute('data-mf-round-state'),'watched');assert.equal(node.getAttribute('data-mf-round-pending'),null);
const home=fs.readFileSync(dir+'home.js','utf8');const i=home.indexOf('  function recommendationFrameStatus('),j=home.indexOf('  function recommendationWatchToggle(',i);
const classify=new Function(home.slice(i,j)+'\nreturn recommendationFrameStatus;')();
assert.equal(classify(id,{anime:true,localState:'started'},()=> 'unwatched'),'started');
assert.equal(classify(id,{anime:true,localState:'watched'},()=> 'started'),'watched');
assert.equal(classify(id,{anime:true},()=> 'started'),'started');
const css=fs.readFileSync(dir+'theme.css','utf8');
assert.match(css,/data-mf-round-state="on_hold"[^\n]*--mf-episode-left:var\(--mf-frame-hold-first\)[^\n]*--mf-episode-bottom:var\(--mf-frame-hold-second\)/);
assert.match(css,/--mf-frame-hold-first:var\(--mf-frame-gray\)/);
assert.match(css,/--mf-frame-hold-second:var\(--mf-frame-gold\)/);
assert.match(css,/data-mf-round-state="dropped"[^\n]*--mf-episode-left:var\(--mf-frame-dropped-first\)[^\n]*--mf-episode-bottom:var\(--mf-frame-dropped-second\)/);
assert.match(css,/--mf-frame-dropped-first:var\(--mf-frame-red\)/);
assert.match(css,/--mf-frame-dropped-second:var\(--mf-frame-gold\)/);
console.log('PASS 177: pause/drop frames, independent counts and pending, resume, recommendation classification');
