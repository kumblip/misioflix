'use strict';
const assert=require('node:assert/strict');
const marks=require('../../src/Jellyfin.Plugin.MisioFlix/Web/marks.js');
class Node {
  constructor(tag,cls='',value=''){this.tag=tag;this.className=cls;this.textContent=String(value);this.children=[];this.attrs={};}
  appendChild(n){this.children.push(n);return n;}
  setAttribute(k,v){this.attrs[k]=String(v);}
}
const make=(...args)=>new Node(...args),icon=()=>make('svg','paw');
function options(prefix){return {header:{cls:prefix+'-left',kind:'serial',year:'2024',kindClass:prefix+'-kind',yearClass:prefix+'-year'},statsClass:prefix+'-stats',stats:[{cls:prefix+'-stat',label:'Sezony',value:2,icon:icon()},{cls:prefix+'-stat',label:'Odcinki',value:24,icon:icon()},{cls:prefix+'-stat',label:'Moja ocena Jellyfin',value:8,icon:icon()}],collection:{cls:prefix+'-member',numberClass:prefix+'-number',iconClass:prefix+'-box',value:3,name:'Kolekcja'},genres:{cls:prefix+'-genres',chipClass:prefix+'-genre',values:['Akcja','Fantasy']}};}
for(const variant of ['home','native']){
 const host=make('a','host'),cover=make('img','cover');host.appendChild(cover);
 const opts=options(variant);if(variant==='native')opts.topClass='native-top';
 assert.equal(marks.posterContent(make,host,opts),host);
 assert.equal(host.children[0],cover,'existing artwork is not replaced');
 const top=variant==='native'?host.children[1]:host;
 const left=top.children.find(n=>n.className===variant+'-left');
 assert.deepEqual(left.children.map(n=>n.textContent),['SERIAL','2024']);
 const stats=top.children.find(n=>n.className===variant+'-stats');
 assert.deepEqual(stats.children.map(n=>n.children[0].textContent),['2','24','8','3']);
 assert.equal(stats.children[3].children[1].textContent,'📦');
 assert.deepEqual(host.children.at(-1).children.map(n=>n.textContent),['Akcja','Fantasy']);
 const empty=make('div');marks.posterContent(make,empty,{...opts,stats:[],collection:null,genres:{...opts.genres,values:[]}});
 assert.equal(empty.children.length,1);assert.equal((opts.topClass?empty.children[0]:empty).children.length,1);
}
const box=make('a');marks.posterContent(make,box,{...options('home'),stats:[],collection:null,collectionTotal:{cls:'total',value:'3'}});
assert.equal(box.children[1].textContent,'3 🎬');assert.equal(box.children[1].attrs.title,'3 filmów w kolekcji');
const card=make('article'),poster=make('div','poster'),title=make('a','title','<b>tytuł</b>'),info=make('button','info','i');
marks.cardContent(make,card,{poster,bodyClass:'body',titleRowClass:'row',title,info,alias:{cls:'alias',text:'Dopasowano: Test'},description:{cls:'desc',value:'<b>opis</b>'}});
assert.equal(card.children[0],poster);const body=card.children[1];assert.deepEqual(body.children.map(n=>n.className),['alias','row','desc']);assert.equal(body.children[1].children[0],title);assert.equal(body.children[1].children[1],info);assert.equal(body.children[2].textContent,'<b>opis</b>');
assert.equal(marks.cardDescription(make,{tag:'div',cls:'native-desc',mode:'native',value:'  a\n  b  '}).textContent,'a b');
console.log('PASS 232: common poster composition, variant slots, collection count and membership, empty stacks, safe text and retained title/info nodes');
