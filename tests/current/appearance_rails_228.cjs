'use strict';
const assert=require('node:assert/strict');
const fs=require('node:fs');
const {defaults,normalize,settings,copyCategory,cssFor}=require('../../src/Jellyfin.Plugin.MisioFlix/Web/appearance.js');
const id='a'.repeat(32);
for(const v of ['phonePortrait','phoneLandscape','tablet','desktop']){
 const raw={showdescription:true,descriptionLines:3,frame:127,radius:150,sizedescription:113};
 const state=normalize({templates:[{id,name:'A',views:{[v]:{libraryRail:raw}}}],active:{[v]:id}});
 assert(copyCategory(state,v,'libraryRail',id,v,'proposalRail',id));
 const a=settings(state,v,'libraryRail'),b=settings(state,v,'proposalRail');
 for(const k of Object.keys(defaults(v,'libraryRail')))assert.equal(a[k],b[k],k);
 for(const c of ['libraryRail','proposalRail']){
  const s=settings(state,v,c),css=cssFor(v,c,s);
  assert(css.includes('-webkit-line-clamp:3!important'));
  assert(css.includes('.mf-home-card-desc:empty{display:none!important}'));
  assert(css.includes('padding:2.54px!important;background:var(--mf-watch-border'));
  assert(css.includes('[data-mf-round-state]::before')&&css.includes('padding:2.54px!important'));
  assert(css.includes('zoom:1.13!important'));
  assert(cssFor(v,c,{...s,showdescription:false}).split('\n').some(rule=>rule.includes('.mf-home-card-desc,')&&rule.endsWith('{display:none!important}')));
 }
 assert(cssFor(v,'proposalRail',defaults(v,'proposalRail')).split('\n').some(rule=>rule.includes('.mf-home-card-desc,')&&rule.endsWith('{display:none!important}')));
}
const home=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
// Watchlist/history retain their old compact rendering. The proposal page and
// shelf must not remove descriptions from the reusable card DOM.
assert.equal((home.match(/Keep the description in the DOM; profile appearance controls visibility\./g)||[]).length,2);
assert.equal((home.match(/card\.querySelector\('\.mf-home-card-desc'\)\?\.remove\(\)/g)||[]).length,2);
console.log('PASS 228: equal effective copied settings, shared rail text and frames, descriptions retained in proposals');
