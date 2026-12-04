'use strict';
const assert=require('node:assert/strict');
const {history,activate,normalize,settings,cssFor,defaults}=require('../../src/Jellyfin.Plugin.MisioFlix/Web/appearance.js');
const id='a'.repeat(32),other='b'.repeat(32);
const state=normalize({templates:[{id,name:'A',views:{phonePortrait:{libraryRail:{tile:125}}}},{id:other,name:'B',views:{phonePortrait:{libraryRail:{tile:80}}}}],active:{phonePortrait:id,desktop:other}});
assert.equal(settings(state,'phonePortrait','libraryRail').tile,125);
assert(activate(state,'phonePortrait','default'));assert.equal(settings(state,'phonePortrait','libraryRail').tile,100);assert.equal(state.active.desktop,other);
assert(activate(state,'phonePortrait',other));assert.equal(settings(state,'phonePortrait','libraryRail').tile,80);
state.templates[1].views.phonePortrait.libraryRail.tile=90;assert.equal(settings(normalize(state),'phonePortrait','libraryRail').tile,90);
assert(activate(state,'phonePortrait',id));assert.equal(settings(state,'phonePortrait','libraryRail').tile,125);
assert(!activate(state,'phonePortrait','missing'));assert.equal(state.active.phonePortrait,id);
const h=history();let current={value:0};for(let i=1;i<=12;i++){h.record(current);current={value:i};}for(let i=11;i>=2;i--){current=h.undo(current);assert.equal(current.value,i);}assert.equal(h.undo(current),null);assert(!h.canUndo);for(let i=3;i<=12;i++){current=h.redo(current);assert.equal(current.value,i);}assert(!h.canRedo);current=h.undo(current);h.record(current);assert(!h.canRedo);
const snapshots=history();snapshots.record(state);state.active.phonePortrait='default';assert.equal(snapshots.undo(state).active.phonePortrait,id);assert.equal(snapshots.redo(state).active.phonePortrait,'default');
for(const v of ['phonePortrait','phoneLandscape']){const css=cssFor(v,'libraryRail',defaults(v,'libraryRail'));assert(css.includes('flex-direction:column!important'));assert(css.includes('var(--mf-home-play-size,34px)'));}
assert(cssFor('desktop','library',defaults('desktop','library')).includes('var(--mf-detail-play-size,34px)'));
console.log('PASS 223: selected template activation, default fallback, view isolation, edit history 10/redo, phone flags and Play exclusion');
// The preview and live shelves must share an actual inter-shelf gap, not
// an unrelated margin; the editor label is never a customizable heading.
for(const c of ['libraryRail','proposalRail']){
 const s={...defaults('phonePortrait',c),shelfGap:101,heading:151};
 const preview=cssFor('phonePortrait',c,s,true),live=cssFor('phonePortrait',c,s);
 assert(preview.includes('.mf-ap-preview-stack{row-gap:32.32px!important}'));
 assert(live.includes((c==='libraryRail'?'#mf-home-rows':'#mf-home-recommendations')+'{row-gap:32.32px!important}'));
 assert(preview.includes('.mf-ap-sample-heading{font-size:25.67px!important}'));
 assert(!preview.includes('.mf-ap-preview-title'));
 assert(!cssFor('phonePortrait',c,defaults('phonePortrait',c)).includes('row-gap:32px!important'));
}
const src=require('node:fs').readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/appearance.js'),'utf8');
assert(src.includes("n.step='1'"));
assert(!src.includes("n.step='5'"));
console.log('PASS 223: one-percent controls, shared shelf spacing, independent sample heading');
