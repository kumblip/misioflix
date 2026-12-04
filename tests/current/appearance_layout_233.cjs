'use strict';
const assert=require('node:assert/strict');
const {defaults,dimensions,layoutRules,cssFor}=require('../../src/Jellyfin.Plugin.MisioFlix/Web/appearance.js');
const views=['phonePortrait','phoneLandscape','tablet','desktop'];
const cats=['libraryRail','proposalRail','libraryPopup','proposalPopup','library'];
for(const v of views)for(const c of cats){
 const s=defaults(v,c),d=dimensions(v,c,s),rail=c.endsWith('Rail'),native=c==='library';
 assert.equal(d.ratio,'2/3');assert.equal(d.gap,v.startsWith('phone')?8:12);
 for(const preview of [true,false]){
  const rules=layoutRules(d,rail,native&&!preview,preview),css=cssFor(v,c,s,preview);
  assert(css.includes(rules.container));assert(css.includes(rules.tile));assert(rules.tile.startsWith('zoom:1!important;'));assert(!css.includes('zoom:0.85!important'));
  if(native&&!preview)assert(!rules.container.includes('display:'));
 }
 const bigger=dimensions(v,c,{...s,tile:125,gap:125});assert(bigger.px>d.px);assert(bigger.gap>d.gap);
 const horizontal=dimensions(v,c,{...s,orientation:'horizontal'});assert.equal(horizontal.horizontal,v!=='phonePortrait');
 assert.equal(horizontal.ratio,v==='phonePortrait'?'2/3':'16/9');
 assert.equal(d.width.includes('/ 3'),v==='phonePortrait');
 assert.equal(dimensions(v,c,{...s,sizeplay:137,sizecounts:76}).width,d.width);
}
assert.equal(dimensions('desktop','library',defaults('desktop','library')).px,195);
assert.equal(dimensions('tablet','library',defaults('tablet','library')).px,132);
console.log('PASS 233: one layout calculator, no whole-card zoom, independent marker scales, all views and categories');
