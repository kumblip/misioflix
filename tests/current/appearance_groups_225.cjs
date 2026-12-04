'use strict';
const assert=require('node:assert/strict');
const {defaults,normalize,settings,cssFor,nextRoundMode}=require('../../src/Jellyfin.Plugin.MisioFlix/Web/appearance.js');
const id='a'.repeat(32),v='desktop',c='libraryRail';
const make=config=>normalize({templates:[{id,name:'Mój',views:{[v]:{[c]:config}}}],active:{[v]:id}});
assert.equal(nextRoundMode('full'),'rewatch');assert.equal(nextRoundMode('rewatch'),'off');assert.equal(nextRoundMode('off'),'full');
const old=make({sizeseasons:83,sizeepisodes:117,sizearrows:97,showsort:false,showpersonal:false,showrounds:false,showrewatches:true,tile:123});
const s=settings(old,v,c);assert.equal(s.sizecounts,83);assert.equal(s.sizenavigation,97);assert.equal(s.roundMode,'rewatch');assert.equal(s.showpersonal,false);assert.equal(s.showsort,false);assert.equal(s.tile,123);assert.deepEqual(normalize(old),old);assert.equal(settings(make({showrounds:false}),v,c).roundMode,'off');assert.equal(settings(make({roundMode:'bad'}),v,c).roundMode,'full');
for(const view of ['phonePortrait','phoneLandscape','tablet','desktop'])for(const cat of ['libraryRail','libraryPopup','proposalRail','proposalPopup','library'])for(const preview of [true,false]){
 const s={...defaults(view,cat),sizecounts:123,sizenavigation:97,showpersonal:false,sizeplay:135};
 const full=cssFor(view,cat,s,preview);assert(full.includes('data-mf-play-full'));assert(!full.includes('data-mf-play-rewatch'));assert(full.includes('content:attr(data-mf-play-full)'));assert(full.includes('.mf-home-stat[title="Sezony"]'));assert(full.includes('zoom:1.23!important'));assert(full.includes('zoom:0.97!important'));assert(full.includes('.mf-native-stat[title="Moja ocena Jellyfin"]{display:none!important}'));assert(full.includes('calc(var(--mf-home-play-size,var(--mf-detail-play-size,34px)) * 0.28)'));
 assert(cssFor(view,cat,{...s,roundMode:'rewatch'},preview).includes('content:attr(data-mf-play-rewatch)'));assert(!cssFor(view,cat,{...s,roundMode:'off'},preview).includes('content:attr(data-mf-play-'));assert(!cssFor(view,cat,{...s,showplay:false},preview).includes('content:attr(data-mf-play-'));
}
const cs=require('node:fs').readFileSync(require('node:path').join(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Services/MisioFlixAppearance.cs'),'utf8');assert(cs.includes('"sizecounts", "sizenavigation"'));assert(cs.includes('"full" or "rewatch" or "off"'));
// Collection is the fifth member of the shared scale, not a separate slider.
const coll=settings(make({sizecollection:117,showcollection:false}),v,c);
assert.equal(coll.sizecounts,117);assert.equal(coll.showcollection,false);assert(!('sizecollection' in coll));
assert.equal(settings(make({sizecounts:94,sizecollection:135}),v,c).sizecounts,94);
assert.equal(settings(make({sizeseasons:83,sizecollection:135}),v,c).sizecounts,83);
for(const view of ['phonePortrait','phoneLandscape','tablet','desktop'])for(const cat of ['libraryRail','libraryPopup','proposalRail','proposalPopup','library'])for(const preview of [true,false]){
 const s={...defaults(view,cat),sizecounts:137};
 const css=cssFor(view,cat,s,preview);
 for(const selector of ['.mf-home-member-collection','.mf-native-collection-member','.mf-home-collection-count']){
  assert(css.includes(selector),selector);
  assert(cssFor(view,cat,{...s,showcollection:false},preview).split('\n').some(rule=>rule.split('{')[0].includes(selector)&&rule.includes('{display:none!important}')),selector);
 }
 assert(css.includes('.mf-home-collection-count{zoom:1.37!important}'));
}
// Exercise hydration and clearing against the actual local-watch helper.
const vm=require('node:vm');const src=require('node:fs').readFileSync(require('node:path').join(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web/local-watch.js'),'utf8');
const context=vm.createContext({window:{},document:{readyState:'loading',addEventListener(){}},location:{hash:''}});vm.runInContext(src.replace(/\}\)\(\);\s*$/,'window.test={playCount};})();'),context);
const attrs=new Map(),button={getAttribute:k=>attrs.get(k),setAttribute:(k,v)=>attrs.set(k,v),hasAttribute:k=>attrs.has(k),removeAttribute:k=>attrs.delete(k)};
for(const node of [{matches:()=>true,parentElement:{querySelector:()=>button}},{matches:()=>false,querySelector:()=>button}]){context.window.test.playCount(node,3);assert.equal(attrs.get('data-mf-play-full'),'3×');assert.equal(attrs.get('data-mf-play-rewatch'),'2↻');context.window.test.playCount(node,1);assert.equal(attrs.get('data-mf-play-full'),'1×');assert(!attrs.has('data-mf-play-rewatch'));context.window.test.playCount(node,0);assert.equal(attrs.size,0);}
console.log('PASS 225: shared scales, visibility, three modes, migration, scope and real Play count hydration/cleanup');
