'use strict';
// Regression: native library poster navigation does not depend on native hover/Play.
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const src=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/client.js','utf8');
const css=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/theme.css','utf8');
const code=src.slice(src.indexOf('  const MF_GUID ='),src.indexOf('  function mfBackButton(){'));
const A='a'.repeat(32),B='b'.repeat(32),S='c'.repeat(32),P='d'.repeat(32);
class Element {
 constructor(classes=[],attrs={},parent=null){this.classes=new Set(classes);this.attrs=attrs;this.parent=parent;this.link=null;}
 getAttribute(k){return this.attrs[k]??null;}
 closest(sel){for(let n=this;n;n=n.parent){if(sel.split(',').some(s=>{
  if(s==='.card[data-id]')return n.classes.has('card')&&n.attrs['data-id'];
  if(s.startsWith('.'))return n.classes.has(s.slice(1));
  if(s.startsWith('#'))return n.attrs.id===s.slice(1);
  if(s==='[hidden]')return n.attrs.hidden!==undefined;
  if(s.startsWith('[data-action='))return n.attrs['data-action']===s.split('"')[1];
  if(s==='[role="dialog"]')return n.attrs.role==='dialog';
  return n.attrs.tag===s;
 }))return n;}return null;}
 contains(node){for(let n=node;n;n=n.parent)if(n===this)return true;return false;}
 querySelector(sel){return sel.includes('href')?this.link:null;}
}
const window={location:{hash:''},ApiClient:{serverId:()=>S}};
let skin=true;
const document={documentElement:{classList:{contains:()=>skin}}};
const ctx={Element,window,document,URLSearchParams,encodeURIComponent};vm.createContext(ctx);vm.runInContext(code,ctx);
const route=(name='mixed')=>`#/${name}?topParentId=${P}&serverId=${S}`;
function fixture(type='Series',extra=false){const grid=new Element(['itemsContainer',...(extra?['mf-library-extra-deck']:[])]),card=new Element(['card'],{'data-id':A,'data-type':type,'data-serverid':S},grid),surface=new Element(['cardScalable'],{},card),poster=new Element(['cardImageContainer'],{},surface);return {grid,card,surface,poster};}
function click(target,props={}){const e={target,button:0,preventDefault(){this.defaultPrevented=true},stopPropagation(){this.stopped=true},stopImmediatePropagation(){this.immediate=true},...props};ctx.onMfLibraryPosterClick(e);return e;}
const details=(id=A)=>`#/details?id=${id}&serverId=${S}`;
for(const r of ['mixed','list','movies','tv'])for(const extra of [false,true]){window.location.hash=route(r);const f=fixture(r==='movies'?'Movie':'Series',extra);const e=click(f.poster);assert.equal(window.location.hash,details());assert(e.defaultPrevented&&e.immediate);}
// Even a recycled slot whose poster still has an old href uses its live ID.
{window.location.hash=route();const f=fixture();f.card.attrs['data-id']=B;f.card.link=new Element([],{'href':details()});click(f.poster);assert.equal(window.location.hash,details(B));}
for(const [type,expected] of [['Season',details()],['Episode',details()],['BoxSet',details()],['Folder',`#/list?parentId=${A}&serverId=${S}`]]){window.location.hash=route();click(fixture(type).poster);assert.equal(window.location.hash,expected);}
// Missing data-type is only supported with a verified native link.
{const f=fixture('');f.card.link=new Element([],{href:details()});window.location.hash=route();click(f.poster);assert.equal(window.location.hash,details());f.card.attrs['data-id']=B;window.location.hash=route();assert(!click(f.poster).defaultPrevented);assert.equal(window.location.hash,route());}
// Play, info, modifier clicks, unrelated routes, dialogs and hidden cards are not intercepted.
{const f=fixture();for(const props of [{button:1},{ctrlKey:true},{metaKey:true},{shiftKey:true},{altKey:true},{defaultPrevented:true}]){window.location.hash=route();click(f.poster,props);assert.equal(window.location.hash,route());}window.location.hash=route();click(new Element(['mf-native-detail-play'],{tag:'button'},f.surface));assert.equal(window.location.hash,route());click(new Element(['mf-native-info-button'],{tag:'button'},f.card));assert.equal(window.location.hash,route());for(const r of ['home','details','search','video']){window.location.hash=route(r);click(f.poster);assert.equal(window.location.hash,route(r));}window.location.hash=route();f.grid.classes.add('hide');click(f.poster);assert.equal(window.location.hash,route());f.grid.classes.delete('hide');f.grid.attrs.role='dialog';click(f.poster);assert.equal(window.location.hash,route());}
{const f=fixture();window.location.hash=route();f.card.attrs['data-serverid']=B;click(f.poster);assert.equal(window.location.hash,route());f.card.attrs['data-serverid']=S;skin=false;click(f.poster);assert.equal(window.location.hash,route());skin=true;}
const rule=css.slice(css.indexOf('/* 0.4.170: one library overlay policy'));
assert.match(rule,/mf-native-library-route \.itemsContainer \.card\[data-id\] \.cardOverlayContainer/);
assert.match(rule,/\.cardOverlayButton:not\(\.mf-native-detail-play\)/);
assert.match(rule,/display:none!important/);assert.match(rule,/pointer-events:none!important/);
assert(src.includes("document.addEventListener('click',onMfLibraryPosterClick,true)"));
console.log('PASS 170: overlay suppression independent of Play; library poster, recycled ID, folders, extra pages and action isolation');
