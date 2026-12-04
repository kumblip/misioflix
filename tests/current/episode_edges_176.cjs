'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const src=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/local-watch.js','utf8');
const id='a'.repeat(32),other='b'.repeat(32);
class Node{
 constructor(tag='DIV',cls='',id=''){this.tagName=tag;this.className=cls;this.attrs=new Map();if(id)this.attrs.set('data-id',id);this.dataset={mfDetailId:id,mfLocalId:id};this.children=[];this.parentElement=null;}
 getAttribute(k){return this.attrs.get(k)??null;}setAttribute(k,v){this.attrs.set(k,String(v));}removeAttribute(k){this.attrs.delete(k);}hasAttribute(k){return this.attrs.has(k);}
 matches(s){return s.split(',').some(x=>x.trim()==='.'+this.className);}
 querySelector(s){for(const node of this.children){if(node.matches(s))return node;const sub=node.querySelector(s);if(sub)return sub;}return null;}
 querySelectorAll(){return [];}
 appendChild(node){node.parentElement=this;this.children.push(node);return node;}
 remove(){if(this.parentElement)this.parentElement.children=this.parentElement.children.filter(x=>x!==this);this.parentElement=null;}
}
const row=new Node('DIV','listItem',id),thumb=row.appendChild(new Node('DIV','listItemImage'));
const detail=new Node('DIV','detail',id),poster=detail.appendChild(new Node('DIV','detailImageContainer'));
const related=new Node('DIV','card',id),scalable=related.appendChild(new Node('DIV','cardScalable'));
const window={};const document={readyState:'loading',addEventListener(){},createElement:t=>new Node(t.toUpperCase())};
const context=vm.createContext({MisioFlixCatalogRules:require("../../src/Jellyfin.Plugin.MisioFlix/Web/catalog-rules.js"),window,document});
vm.runInContext(src.replace(/\}\)\(\);\s*$/,'window.test={cache,paint,clearRound};})();'),context);
const t=window.test;
const paint=()=>t.paint([{node:detail,id,kind:'detail'},{node:row,id,kind:'episode'},{node:related,id,kind:'native'}]);
t.cache.set(id,{state:'started',count:1,round:2,pending:true,type:'Episode'});paint();
const edge=thumb.querySelector('.mf-round-episode-edges');assert.ok(edge);assert.equal(edge.getAttribute('aria-hidden'),'true');
assert.equal(row.getAttribute('data-mf-round-state'),'rewatching');assert.equal(detail.getAttribute('data-mf-round-episode'),'1');assert.equal(related.getAttribute('data-mf-round-episode'),'1');
assert.equal(poster.querySelector('.mf-round-count'),null);assert.equal(scalable.querySelector('.mf-round-count'),null);assert.equal(detail.getAttribute('data-mf-round-count'),'1');assert.equal(detail.getAttribute('data-mf-round-pending'),'1');
paint();assert.equal(thumb.children.length,1,'no duplicate edge marker');
t.cache.set(id,{state:'watched',count:2,round:2,pending:true,type:'Episode'});paint();assert.equal(row.getAttribute('data-mf-round-state'),'watched');assert.equal(poster.querySelector('.mf-round-count').textContent,'2×');assert.equal(scalable.querySelector('.mf-round-count').textContent,'2×');assert.equal(row.getAttribute('data-mf-round-pending'),'1');assert.equal(thumb.querySelector('.mf-round-episode-edges'),edge);
// Recycled row must not retain an episode marker when it represents a season.
row.setAttribute('data-id',other);t.cache.set(other,{state:'started',count:1,round:2,pending:false,type:'Season'});t.paint([{node:row,id:other,kind:'episode'}]);assert.equal(row.getAttribute('data-mf-round-episode'),null);assert.equal(thumb.querySelector('.mf-round-episode-edges'),null);
// Clearing the current detail page must not remove its nested episode row marker.
row.setAttribute('data-id',id);t.paint([{node:row,id,kind:'episode'}]);detail.appendChild(row);t.clearRound(detail);assert.ok(thumb.querySelector('.mf-round-episode-edges'));assert.equal(row.querySelector('.mf-round-count').textContent,'2×');
t.clearRound(row);assert.equal(thumb.querySelector('.mf-round-episode-edges'),null);assert.equal(row.getAttribute('data-mf-round-episode'),null);
console.log('PASS 176: episode edges on artwork, all detail surfaces, pending MAL, no duplicates, recycled rows and cleanup');
