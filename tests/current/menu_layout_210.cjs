'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const js=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const css=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/theme.css','utf8');
const client=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/client.js','utf8');
function extract(source,a,b){const start=source.indexOf(a),end=source.indexOf(b,start+1);assert(start>=0&&end>start);return source.slice(start,end);}
class Node{
 constructor(tag,cls,txt,href){this.tagName=tag.toUpperCase();this.textContent=txt;this.href=href;this.attrs={};this.style={};this.children=[];this.handlers={};const set=new Set(cls.split(' '));this.classList={contains:k=>set.has(k),toggle:(k,on)=>on?set.add(k):set.delete(k)};}
 appendChild(node){if(node.parentNode)node.remove();this.children.push(node);node.parentNode=this;return node;}
 remove(){if(this.parentNode){this.parentNode.children=this.parentNode.children.filter(n=>n!==this);this.parentNode=null;}}
 setAttribute(k,v){this.attrs[k]=v;}
 getAttribute(k){return k==='href'?this.href:this.attrs[k];}
 addEventListener(k,fn){this.handlers[k]=fn;}
 querySelectorAll(){return this.children.flatMap(n=>[...(n.classList.contains('mf-home-folder-button')?[n]:[]),...n.querySelectorAll()]);}
 contains(node){return this===node||this.children.some(n=>n.contains(node));}
 closest(){return this.classList.contains('mf-home-folder-button')?this:null;}
 setPointerCapture(){}
}
let uid='userA', hit=null, observer;
const values=new Map();
const ctx={window:{ApiClient:{serverId:()=> 'serverA'}},currentUserId:()=>uid,localStorage:{getItem:k=>values.get(k),setItem:(k,v)=>values.set(k,v)},own:(...args)=>new Node(...args),MutationObserver:class{constructor(cb){observer=cb;}observe(){}},document:{elementFromPoint:()=>hit}};
vm.createContext(ctx);vm.runInContext(extract(js,'  function installShortcutEditor(','  function discoverySection('),ctx);
function mount(){const section=new Node('nav','nav',''),box=new Node('div','box','');const a=box.appendChild(new Node('a','mf-home-folder-button','Anime ENG','#a')),b=box.appendChild(new Node('a','mf-home-folder-button','Anime PL','#b')),m=box.appendChild(new Node('button','mf-home-folder-button mf-home-mal-button','Połącz MAL'));ctx.installShortcutEditor(section,box);return {a,b,m,box,edit:section.children[0]};}
function event(node,extra={}){return {target:node,button:0,pointerId:1,clientX:0,clientY:0,preventDefault(){this.prevented=true;},stopImmediatePropagation(){this.stopped=true;},...extra};}
let {a,b,m,box,edit}=mount();assert.equal(a.style.order,'1');assert.equal(b.style.order,'2');assert.equal(m.style.order,'3');
edit.handlers.click();let click=event(a);box.handlers.click(click);assert(click.prevented&&click.stopped);assert(a.classList.contains('mf-menu-hidden-choice'));box.handlers.click(event(a));assert(!a.classList.contains('mf-menu-hidden-choice'));
box.handlers.pointerdown(event(a));hit=b;box.handlers.pointermove(event(a,{clientX:30}));box.handlers.pointerup(event(a));box.handlers.click(event(a));assert.equal(a.style.order,'2');assert.equal(b.style.order,'1');assert(!a.classList.contains('mf-menu-hidden-choice'),'drag click is suppressed');
box.handlers.click(event(a));edit.handlers.click();assert(a.classList.contains('mf-menu-hidden'));assert(!a.classList.contains('mf-menu-hidden-choice'));assert(values.has('mf-shortcuts-v1:serverA:userA'));
({a,b,m,box,edit}=mount());assert(a.classList.contains('mf-menu-hidden'));assert.equal(a.style.order,'2');edit.handlers.click();assert(!a.classList.contains('mf-menu-hidden'));assert(a.classList.contains('mf-menu-hidden-choice'));box.handlers.click(event(a));edit.handlers.click();assert(!a.classList.contains('mf-menu-hidden'));
edit.handlers.click();box.handlers.click(event(m));edit.handlers.click();m.textContent='MAL: user';observer();assert(m.classList.contains('mf-menu-hidden'),'MAL key survives text change');uid='userB';({a,b,m,box,edit}=mount());assert.equal(a.style.order,'1');assert(!m.classList.contains('mf-menu-hidden'));
for(const mode of ['unwatched','started','completed'])assert(css.includes(`data-mf-watch-mode="${mode}"`));
assert(css.lastIndexOf('data-mf-watch-mode="completed"] .mf-home-libraries-track::after{transform:translateX(0)}')>0);
assert(js.includes("all:'🚦 Status'"));assert(js.includes("'🎞️ Karuzele'"));assert(client.includes("b.id='mf-floating-legend'"));assert(js.includes('window.MisioFlixOpenLegend=openLegend'));assert(!js.includes("const legend=own('button','mf-home-folder-button mf-home-legend-launch'"));
console.log('PASS 210: menu click/drag, hidden-state restoration, MAL stable key, account isolation, status and floating legend');

// Legend is an edit-only option, stored per account, not a regular shortcut.
uid='userA';
const section=new Node('nav','nav',''), shortcuts=new Node('div','box','');
ctx.installShortcutEditor(section,shortcuts);
const [toggle,legend]=section.children;
assert(legend.hidden);toggle.handlers.click();assert(!legend.hidden);legend.handlers.click();assert(legend.classList.contains('mf-menu-hidden-choice'));toggle.handlers.click();assert(legend.hidden);
assert(JSON.parse(values.get('mf-shortcuts-v1:serverA:userA')).hidden.includes('floating-legend'));
let floating=null,created=0;const classes=new Set();
const c={window:{ApiClient:{serverId:()=> 'serverA',getCurrentUserId:()=> 'usera'}},localStorage:{getItem:k=>values.get(k)},document:{getElementById:()=>floating,documentElement:{classList:{toggle:(k,on)=>on?classes.add(k):classes.delete(k)}},body:{append:n=>{floating=n;created++;}},createElement:()=>({setAttribute(){},addEventListener(){},remove(){floating=null;}})}};
values.set('mf-shortcuts-v1:serverA:usera',JSON.stringify({order:[],hidden:['floating-legend']}));
vm.createContext(c);vm.runInContext(extract(client,'  function installFloatingLegend(){','  window.MisioFlixSyncFloatingLegend='),c);
c.installFloatingLegend();assert.equal(created,0);assert(!classes.has('mf-has-floating-legend'));
values.set('mf-shortcuts-v1:serverA:usera',JSON.stringify({order:[],hidden:[]}));c.installFloatingLegend();c.installFloatingLegend();assert.equal(created,1);assert(classes.has('mf-has-floating-legend'));
values.set('mf-shortcuts-v1:serverA:usera',JSON.stringify({order:[],hidden:['floating-legend']}));c.installFloatingLegend();assert.equal(floating,null);assert(!classes.has('mf-has-floating-legend'));
toggle.handlers.click();legend.handlers.click();toggle.handlers.click();assert(!JSON.parse(values.get('mf-shortcuts-v1:serverA:userA')).hidden.includes('floating-legend'));
console.log('PASS 210 legend: edit-only toggle, persisted visibility, no DOM creation when disabled, removal and no duplicates');

// Two levels: migrate old settings; move into an empty level, persist, hide, restore.
uid='userC';
({a,b,m,box,edit}=mount());
const secondLevel=()=>box.children.find(n=>n.classList.contains('mf-menu-second-level'));
assert(!secondLevel());edit.handlers.click();assert(secondLevel());
box.handlers.pointerdown(event(a));hit=secondLevel();box.handlers.pointermove(event(a,{clientX:40}));box.handlers.pointerup(event(a));box.handlers.click(event(a));
assert.equal(a.parentNode,secondLevel());assert(!a.classList.contains('mf-menu-hidden-choice'));
edit.handlers.click();assert(secondLevel());assert(secondLevel().classList.contains('mf-menu-level-divider'));
assert.deepEqual(JSON.parse(values.get('mf-shortcuts-v1:serverA:userC')).second,['link:#a']);
({a,b,m,box,edit}=mount());assert.equal(a.parentNode,secondLevel());
edit.handlers.click();box.handlers.click(event(a));edit.handlers.click();assert(!secondLevel());assert(a.classList.contains('mf-menu-hidden'));
edit.handlers.click();assert.equal(a.parentNode,secondLevel());box.handlers.click(event(a));
box.handlers.pointerdown(event(a));hit=b;box.handlers.pointermove(event(a,{clientX:40}));box.handlers.pointerup(event(a));box.handlers.click(event(a));
assert.equal(a.parentNode,box);edit.handlers.click();assert(!secondLevel());
assert.deepEqual(JSON.parse(values.get('mf-shortcuts-v1:serverA:userC')).second,[]);
console.log('PASS 210 two levels: empty drop zone, cross-level moves, persistence, hide/restore and no empty second DOM');
