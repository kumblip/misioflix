'use strict';
// Detail cards retain existing actions; missing actions only use a real native container.
const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict');
const src=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/client.js','utf8');
const code=src.slice(src.indexOf('  function detailPlayContainerReady(card){'),src.indexOf('  function markCards(){'));
const A='a'.repeat(32),B='b'.repeat(32),S='c'.repeat(32);
class Node {
  constructor(tag='div',cls=''){this.tag=tag;this.className=cls;this.attrs={};this.children=[];this.classList={add:x=>{if(!this.hasClass(x))this.className+=' '+x},remove:x=>{this.className=this.className.split(/\s+/).filter(c=>c!==x).join(' ')}};}
  hasClass(x){return this.className.split(/\s+/).includes(x)}
  setAttribute(k,v){this.attrs[k]=String(v)}
  getAttribute(k){return this.attrs[k]??null}
  hasAttribute(k){return k in this.attrs}
  appendChild(n){this.children.push(n);n.parent=this;return n}
  remove(){if(this.parent)this.parent.children=this.parent.children.filter(n=>n!==this);this.parent=null}
  closest(sel){for(let n=this;n;n=n.parent){if(sel==='#itemDetailPage'&&n.id==='itemDetailPage')return n;if(sel==='[is="emby-itemscontainer"]'&&n.attrs.is==='emby-itemscontainer')return n;if(sel==='.mf-native-play-card'&&n.hasClass('mf-native-play-card'))return n;}return null;}
  querySelector(sel){for(const n of this.children){const found=sel.startsWith('button.itemAction')? n.tag==='button'&&n.hasClass('itemAction')&&['resume','play'].includes(n.attrs['data-action'])&&!n.hasClass('mf-detail-added-play'):n.hasClass(sel.slice(1));if(found)return n;const nested=n.querySelector(sel);if(nested)return nested;}return null;}
  addEventListener(name,fn){this.listener=fn;}
  click(){this.clicks=(this.clicks||0)+1;}
  set innerHTML(value){if(value.includes('<button'))this.appendChild(new Node('button'))}
  get firstElementChild(){return this.children[0]}
}
class Legacy extends Node {attachedCallback(){} detachedCallback(){}}
class Native extends Node {}
let active=S,library=false;
const context={window:{customElements:{get:()=>Native},location:{hash:'#/home'}},mfLibraryRoute:()=>library,document:{createElement:t=>new Node(t)},makeEl:(t,c)=>new Node(t,c),mfValid:x=>/^[a-f0-9]{32}$/i.test(x||''),mfCompact:x=>x.toLowerCase(),mfServerId:()=>active};
context.MisioFlixMarks=require("../../src/Jellyfin.Plugin.MisioFlix/Web/marks.js");vm.createContext(context);vm.runInContext(code,context);
function fixture(type='Season',Container=Legacy){const page=new Node();page.id='itemDetailPage';const rail=page.appendChild(new Container());rail.setAttribute('is','emby-itemscontainer');const card=rail.appendChild(new Node('div','card'));card.setAttribute('data-type',type);card.setAttribute('data-id',A);card.setAttribute('data-serverid',S);const surface=card.appendChild(new Node('div','cardScalable'));return {page,rail,card,surface};}
{
 const {card,surface}=fixture('Series');const original=surface.appendChild(new Node('button','itemAction'));original.setAttribute('data-action','resume');const callback=()=>42;original.onclick=callback;
 context.decorateDetailPlay(card);const play=surface.querySelector('.mf-detail-added-play');assert(play);assert(surface.hasClass('mf-detail-play-surface'));assert(!original.hasClass('mf-native-detail-play'));assert.equal(original.onclick,callback);assert.equal(surface.children.length,2);assert.equal(original.attrs['data-action'],'resume');const event={preventDefault(){this.stopped=true},stopImmediatePropagation(){this.stopped=true}};play.listener(event);assert(!event.stopped);assert(!original.clicks);play.listener(event);assert(event.stopped);
}
for(const Container of [Legacy,Native]){
 const {card,surface}=fixture('Season',Container);context.decorateDetailPlay(card);const play=surface.querySelector('.mf-detail-added-play');assert(play);assert.equal(play.attrs['data-action'],'resume');assert.equal(card.attrs['data-id'],A);assert.equal(card.attrs['data-isfolder'],'true');assert.equal(card.attrs['data-mediatype'],'Unknown');context.decorateDetailPlay(card);assert.equal(surface.children.length,1);
 // When Jellyfin asynchronously mounts its own action, keep independent Play.
 const original=surface.appendChild(new Node('button','itemAction'));original.setAttribute('data-action','resume');context.decorateDetailPlay(card);assert.equal(surface.children.length,2);assert.equal(surface.querySelector('.mf-detail-added-play'),play);assert(!original.hasClass('mf-native-detail-play'));
}
{
 const {card,surface}=fixture('Episode');card.setAttribute('data-positionticks','9278574560');context.decorateDetailPlay(card);assert.equal(card.attrs['data-positionticks'],'9278574560');assert.equal(card.attrs['data-mediatype'],'Video');assert.equal(card.attrs['data-isfolder'],'false');card.setAttribute('data-id',B);context.decorateDetailPlay(card);assert.equal(card.attrs['data-id'],B);assert.equal(surface.children.length,1);card.setAttribute('data-type','BoxSet');context.decorateDetailPlay(card);assert.equal(surface.children.length,0);
}
{
 const {card,surface}=fixture('Season',Node);context.decorateDetailPlay(card);assert.equal(surface.children.length,0);
 const second=fixture('Movie');active=B;context.decorateDetailPlay(second.card);assert.equal(second.surface.children.length,0);active=S;
 const collection=fixture('BoxSet');context.decorateDetailPlay(collection.card);assert.equal(collection.surface.children.length,0);
}
{
 const {card,surface}=fixture('Season',Node);const overlay=surface.appendChild(new Node('div','cardOverlayContainer'));const original=overlay.appendChild(new Node('button','itemAction cardOverlayButton'));original.setAttribute('data-action','resume');context.decorateDetailPlay(card);const play=surface.querySelector('.mf-detail-added-play');assert(play);assert.equal(play.parent,surface);assert.equal(original.parent,overlay);const event={preventDefault(){this.stopped=true},stopImmediatePropagation(){this.stopped=true}};play.listener(event);assert(event.stopped);assert.equal(original.clicks,1);play.listener(event);assert.equal(original.clicks,1);
}
console.log('PASS 164: independent detail button, native bubbling, original-action fallback, no duplicates or collection actions');

// 166: ordinary native library/search cards and appended non-React cards.
{
 library=true;
 const {page,card,surface}=fixture('Movie');page.id='moviesPage';
 context.decorateDetailPlay(card);assert(surface.querySelector('.mf-detail-added-play'));
 assert(surface.hasClass('mf-detail-play-surface'));
 library=false;
}
{
 const {page,card,surface}=fixture('Episode',Node);page.id='searchPage';
 context.window.location.hash='#/search';const actions=[];
 context.window.MisioFlixNativeCardResume=id=>{actions.push(id);return true};
 card.setAttribute('data-positionticks','512');
 context.decorateDetailPlay(card);const play=surface.querySelector('.mf-detail-added-play');assert(play);
 const event={preventDefault(){this.stopped=true},stopImmediatePropagation(){this.stopped=true}};
 play.listener(event);assert(event.stopped);assert.equal(actions.length,1);assert.equal(actions[0].id,A);assert.equal(actions[0].type,'Episode');assert.equal(actions[0].ticks,512);
 play.listener(event);assert.equal(actions.length,1);
 delete context.window.MisioFlixNativeCardResume;context.window.location.hash='#/home';
}
console.log('PASS 166: library and search, missing native overlay, exact resume and no double invocation');
