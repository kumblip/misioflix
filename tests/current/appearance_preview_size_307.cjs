'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs');
const base='../../src/Jellyfin.Plugin.MisioFlix/Web/';
const a=require(base+'appearance.js'),source=fs.readFileSync(require.resolve(base+'appearance.js'),'utf8'),css=fs.readFileSync(require.resolve(base+'theme.css'),'utf8');
const metric=(view,cat,w,h,ref,extra={})=>a.previewGeometry(view,cat,{...a.defaults(view,cat),...extra},w,h,ref);
const oldPhone=(view,cat,w,h,ref,s)=>{
  const d=a.dimensions(view,cat,a.defaults(view,cat)),cardW=d.phone?Math.max(1,(ref-4-2*d.gap)/3):d.px;
  const z=Math.min(1,(w-8)/ref,Math.max(.10,(h-12)/(cardW*2.15+64))),logical=Math.max(80,ref);
  return {z,logical,popupLogical:cat.endsWith('Popup')?Math.max(1,Math.min(logical,Math.min(1540,logical)*s.popupWidth/100)):logical};
};
// Reproduce the reported desktop pane: a wide rail and a 450px preview.
const desktop=metric('desktop','libraryRail',450,440,1400);
assert.equal(desktop.z,1);
assert.equal(desktop.logical,442);
assert.equal(desktop.popupLogical,442);
assert.equal(metric('desktop','libraryRail',650,440,1400).logical,642);
assert.deepEqual(metric('desktop','libraryRail',450,440,1400,{tile:160,orientation:'horizontal'}),desktop,'editing card size cannot cancel its impact by rescaling the preview');
const tablet=metric('tablet','libraryRail',340,360,736);
assert.equal(tablet.z,1);assert.equal(tablet.logical,332);
const tabletPortrait=metric('tablet','libraryRail',700,320,736);
assert(tabletPortrait.z>.9);assert(tabletPortrait.logical*tabletPortrait.z<=692.001);
const short=metric('desktop','libraryRail',400,120,1400);
assert.equal(short.z,.82,'short preview scrolls instead of shrinking text to unreadable sizes');
assert(metric('desktop','libraryRail',850,500,700).logical===700,'narrow reference is never stretched');
for(const v of ['phonePortrait','phoneLandscape'])for(const c of ['libraryRail','proposalRail','libraryPopup','proposalPopup','library']){
 const s=a.defaults(v,c),ref=v==='phonePortrait'?364:812,w=320,h=160;
 assert.deepEqual(metric(v,c,w,h,ref),oldPhone(v,c,w,h,ref,s),'preserve full cropped-to-fit phone simulation');
}
for(const v of ['desktop','tablet'])for(const c of ['libraryPopup','proposalPopup']){
 const full=metric(v,c,600,400,600,{popupWidth:100}),partial=metric(v,c,600,400,600,{popupWidth:75});
 assert.equal(partial.z,full.z);assert.equal(partial.logical,full.logical);assert.equal(partial.popupLogical,partial.logical*.75);
}
const large={...a.defaults('desktop','libraryRail'),tile:160,orientation:'horizontal'},largePx=a.dimensions('desktop','libraryRail',large).px;
assert(a.cssFor('desktop','libraryRail',large,true).includes('flex:0 0 '+largePx+'px!important;width:'+largePx+'px!important;max-width:'+largePx+'px!important'));
assert(!a.cssFor('desktop','libraryRail',large,false).includes('flex:0 0 '+largePx+'px!important;width:'+largePx+'px!important;max-width:'+largePx+'px!important'));
assert(source.includes('previewGeometry(view,cat,s,w,h,referenceWidth,fullRow)'), 'production refresh uses tested geometry');
assert(css.includes('width:min(1180px,100%)'));
assert(css.includes('grid-template-columns:minmax(0,1.35fr) minmax(0,1fr)'));
assert(css.includes('grid-template-rows:minmax(180px,44%) minmax(0,1fr)'));
assert(css.includes('.mf-ap-frame-poster{width:132px;height:180px}'));
console.log('PASS 307: 1:1 desktop/tablet fragments, stable scale, popup width, unchanged phones, responsive portrait tablet and enlarged frame samples');
