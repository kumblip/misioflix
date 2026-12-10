'use strict';
const assert=require('node:assert/strict');
const fs=require('node:fs');
const path=require('node:path');
const W=path.resolve(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web');
const m=require(path.join(W,'marks.js')),a=require(path.join(W,'appearance.js'));
class Node{constructor(tag,cls='',value=''){this.tag=tag;this.className=cls;this.textContent=String(value);this.children=[];this.attrs={};}appendChild(n){this.children.push(n);return n;}setAttribute(k,v){this.attrs[k]=String(v);}}
const make=(...args)=>new Node(...args),icon=color=>make('svg','paw',color);
const overlay=make('div');m.nativePosterContent(make,icon,overlay,{kind:'anime',year:'2024',stats:[{cls:'season',label:'Sezony',value:2,color:m.colors.season},{cls:'rating',label:'Moja ocena MAL',value:9,color:m.colors.rating}],collectionSize:3,collectionName:'Przykład',genres:['Akcja','Fantasy']});
const top=overlay.children[0],stats=top.children[1];assert.equal(top.className,'mf-native-top');assert.deepEqual(stats.children.map(n=>n.children[0].textContent),['2','9','3']);assert.equal(stats.children[1].attrs.title,'Moja ocena MAL');assert.equal(stats.children[2].children[1].textContent,'📦');
const home=fs.readFileSync(path.join(W,'home.js'),'utf8'),client=fs.readFileSync(path.join(W,'client.js'),'utf8'),appearance=fs.readFileSync(path.join(W,'appearance.js'),'utf8');
assert(home.includes('function makeCard(item){return renderCard(item,false);}'));assert(home.includes('window.MisioFlixAppearanceCard=renderCard;'));assert(appearance.includes('window.MisioFlixAppearanceCard(sample,true)'));assert(client.includes('MisioFlixMarks.nativePosterContent(makeEl,paw,overlay'));assert(appearance.includes('m.nativePosterContent(el,color=>m.paw'));assert(home.includes('window.MisioFlixAppearanceToolbar=()=>shelfToolbar'));assert(appearance.includes('window.MisioFlixAppearanceToolbar()'));
for(const v of ['phonePortrait','phoneLandscape','tablet','desktop']){
 const s={...a.defaults(v,'library'),showdescription:true,descriptionLines:3,sizecounts:137,sizeplay:125};
 for(const preview of [true,false]){const css=a.cssFor(v,'library',s,preview);assert(css.includes(' > .card{'));assert(css.split('\n').some(r=>r.includes('.mf-native-stat-season')&&r.endsWith('{zoom:1.37!important}')));assert(css.includes('-webkit-line-clamp:3!important'));assert(css.includes('--mf-detail-play-size:'));}
}
console.log('PASS 236: same native overlay adapter, distinct read-only sample mode, shared toolbar, native preview CSS and settings');
