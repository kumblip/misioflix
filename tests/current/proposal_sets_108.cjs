'use strict';
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm'),assert=require('node:assert/strict');
const src=fs.readFileSync(path.join(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
class El {
  constructor(tag='div',cls='',title=''){this.tag=tag;this.className=cls;this.textContent=title;this.dataset={};this.children=[];this.attrs={};this.listeners={};this.isConnected=true;}
  setAttribute(k,v){this.attrs[k]=String(v)}
  appendChild(x){this.children.push(x);return x}
  addEventListener(evt,fn){this.listeners[evt]=fn}
  replaceChildren(...kids){this.children=[...kids]}
}
const id=n=>n.toString(16).padStart(32,'0');
const items=[
 {id:id(1),anime:true,type:'Series',genres:['Akcja','Komedia']},
 {id:id(2),anime:false,type:'Movie',genres:['Akcja']},
 {id:id(3),anime:false,type:'Series',genres:['Komedia']},
 {id:id(4),anime:false,type:'Movie',genres:['Akcja','Komedia']},
 {id:id(5),anime:true,type:'Movie',genres:['Horror']}
];
const {treeMethods,mockRow}=require('./dom_fixture_147.js');treeMethods(El);
const area=new El();
const created=[];const hydrated=[];
const ctx={
  homeRoot:{querySelector:q=>q==='#mf-home-recommendations'?area:null},
  recommendationAudioMode:'all',recommendationHasRequestedAudio:()=>true,
  recommendationSubtitlesMode:'all',recommendationWatchMode:'all',recommendationHasRequestedWatchStatus:()=>true,recommendationHasRequestedSubtitles:()=>true,
  recommendationInitialized:true,recommendationIncludeAnime:true,
  recommendationPresets:[
    {genres:['Akcja','Komedia'],matchAll:true},
    {genres:['Akcja','Horror'],matchAll:false},
    {genres:['Akcja','Fantasy'],matchAll:true},
    {genres:[],matchAll:false}
  ],
  recommendationCandidates:items,
  recommendationSeasonGenres:new Map([[id(1),['Fantasy']]]),
  recommendationRows:new Map(),recommendationObserver:null,
  normalized:x=>String(x).toLocaleLowerCase('pl'),compactId:x=>x,
  own:(t,c='',v='')=>new El(t,c,v),
  append:(p,...children)=>{for(const kid of children)p.appendChild(kid)},
  recommendationShelf:(genre,matching,full)=>{
    const row=mockRow(El,genre,matching,full);created.push(row);return row;
  },
  loadRecommendationPage:async(row,reset)=>{row.needsLoad=false;hydrated.push([row.genre,reset])},
  recommendationCardCache:new Map(),RECOMMENDATION_CARD_TTL_MS:45000,SHELF_LIMIT:10,
  IntersectionObserver:undefined
};
ctx.recommendationAnimeIds=new Set();
ctx.recommendationGenresById=new Map(items.map(item=>[item.id,
  new Set([...item.genres,...(ctx.recommendationSeasonGenres.get(item.id)||[])].map(ctx.normalized))]));
ctx.recommendationPresets.forEach(p=>{
  p.normalizedGenres=p.genres.map(ctx.normalized);
  p.allLibraries=true;
  p.excludedLibraryIds=[];
});
Object.assign(ctx, {homePreferences:{pins:[],genres:null},homePreferencesPromise:null,homePreferencesReady:true,defaultRecommendationPresets:[],recommendationGenreOptions:new Map(),recommendationCatalogReady:false,
    syncPinButtons:()=>{},preferenceOrder:entries=>entries,genrePinKey:p=>'genre:'+p.genres.join('|'),setShelfKey:()=>{},closeGenrePicker:()=>{},
    applyPersonalGenres:()=>{ctx.recommendationPresets=ctx.defaultRecommendationPresets;}});
  vm.createContext(Object.assign(ctx,{MisioFlixCatalogRules:require("../../src/Jellyfin.Plugin.MisioFlix/Web/catalog-rules.js")}));vm.runInContext(src.slice(src.indexOf('  const shelfSortModes='),src.indexOf('  // Pointer-driven mouse / stylus drag')),ctx);
const a=src.indexOf('  function indexedCarouselMembers(');
const b=src.indexOf('  async function initializeRecommendations(serial){',a);
assert(a>=0&&b>a);
vm.runInContext(src.slice(src.indexOf('  function proposalTrackMatches('),src.indexOf('  function genreLanguageMap(')),ctx);
vm.runInContext(src.slice(a,b),ctx);
ctx.paintRecommendationSets();
assert.equal(ctx.recommendationRows.size,3);
assert.equal(ctx.recommendationRows.size,3);
assert.deepEqual(Array.from(ctx.recommendationRows.values(),x=>x.matching.map(y=>y.id)),[[id(1),id(4)],[id(1),id(2),id(4),id(5)],[id(1)]]);
const t1=src.indexOf('  function recommendationAnimeToggle(){');
const t2=src.indexOf('  function randomizeRecommendations(',t1);
vm.runInContext(src.slice(src.indexOf('  function proposalTrackMatches('),src.indexOf('  function genreLanguageMap(')),ctx);
vm.runInContext(src.slice(t1,t2),ctx);
const switcher=ctx.recommendationAnimeToggle().children[0];
assert.equal(switcher.attrs['aria-checked'],'true');
switcher.listeners.click();
assert.equal(switcher.attrs['aria-checked'],'false');
assert.equal(ctx.recommendationRows.size,2);
assert.deepEqual(Array.from(ctx.recommendationRows.values(),x=>x.matching.map(y=>y.id)),[[id(4)],[id(2),id(4)]]);
switcher.listeners.click();
assert.equal(switcher.attrs['aria-checked'],'true');
assert.equal(ctx.recommendationRows.size,3);
assert.deepEqual(Array.from(ctx.recommendationRows.values(),x=>x.matching.map(y=>y.id)),[[id(1),id(4)],[id(1),id(2),id(4),id(5)],[id(1)]]);
assert.equal(hydrated.length,8);
assert.equal(created.length,4,"only the row that disappeared is created again");
assert.deepEqual(created.slice(0,3).map(x=>x.genre),['Akcja + Komedia','Akcja / Horror','Akcja + Fantasy']);
assert(!created.some(x=>x.genre.includes('Propozycja')));
// Actual recommendationShelf begins in shuffled (not latest) mode, with the
// full untruncated candidate list; latest is optional.
const s1=src.indexOf('  function randomizeRecommendations(');
const s2=src.indexOf('  async function loadRecommendationPage(',s1);
const more={...ctx,Math,nativeItemsContainer:cls=>new El('div',cls),enableShelfDrag:()=>{},loadRecommendationPage:async()=>{}};
vm.createContext(Object.assign(more,{MisioFlixCatalogRules:require("../../src/Jellyfin.Plugin.MisioFlix/Web/catalog-rules.js")}));vm.runInContext(src.slice(src.indexOf('  const shelfSortModes='),src.indexOf('  // Pointer-driven mouse / stylus drag')),more);
vm.runInContext(src.slice(s1,s2),more);
const shelf=more.recommendationShelf('Akcja',Array.from({length:83},(_,i)=>({id:id(i+1),date_added:String(i)})));
assert.equal(shelf.mode,'random');
assert.equal(shelf.randomOrderPrepared,false);
assert.equal(shelf.ordered.length,83);
assert.equal(shelf.randomOrderPrepared,true);
assert.equal(shelf.ordered,shelf.ordered);
let dateReads=0,shuffles=0;
const longPool=Array.from({length:12000},(_,i)=>({id:id(i+1),get date_added(){dateReads++;return String(i).padStart(6,'0');}}));
const originalShuffle=more.randomizeRecommendations;
more.randomizeRecommendations=xs=>{shuffles++;return originalShuffle(xs);};
const rails=Array.from({length:40},(_,i)=>more.recommendationShelf('Rail '+i,longPool,longPool));
assert.equal(dateReads,0);assert.equal(shuffles,0);
assert.equal(rails[0].ordered.length,12000);assert.equal(shuffles,1);assert.equal(dateReads,0);
assert.equal(new Set(rails[0].ordered.map(x=>x.id)).size,12000);
rails[1].mode='latest';assert.equal(rails[1].ordered[0].id,id(12000));assert.equal(shuffles,1);assert.ok(dateReads>0);
const sortedReads=dateReads;assert.equal(rails[1].ordered,rails[1].ordered);assert.equal(dateReads,sortedReads);
assert.equal(rails.filter(x=>x.randomOrderPrepared).length,1);
// Unused own carousels must not sort or shuffle even after a filter change.
const customStart=src.indexOf('  const customSortOptions='),customEnd=src.indexOf('  function customEditor(',customStart);
vm.runInContext(src.slice(customStart,customEnd),more);
let customSortCalls=0;const actualCustomOrdered=more.customOrdered;more.customOrdered=(...args)=>{customSortCalls++;return actualCustomOrdered(...args);};
const custom=more.recommendationShelf('Own',longPool,longPool);custom.customFacts={byId:new Map(longPool.map((x,i)=>[x.id,{...x,rating:i%10+1}]))};custom.mode='rating-high';
const beforeCustomReads=dateReads;
const updateStart=src.indexOf('  function updateRecommendationRow('),updateEnd=src.indexOf('  // Retain view state and order;',updateStart);
vm.runInContext(src.slice(updateStart,updateEnd),more);
const replacement=longPool.slice(0,100);more.updateRecommendationRow(custom,replacement,replacement);
assert.equal(customSortCalls,0);assert.equal(shuffles,1);assert.equal(dateReads,beforeCustomReads);
assert.equal(custom.ordered.length,100);assert.equal(customSortCalls,1);assert.equal(custom.randomOrderPrepared,false);
assert.equal(custom.ordered,custom.ordered);assert.equal(customSortCalls,1);
const unseen=rails[2];more.updateRecommendationRow(unseen,longPool.slice(0,40),longPool.slice(0,60));
assert.equal(unseen.randomOrderPrepared,false);assert.equal(shuffles,1);assert.equal(unseen.ordered.length,40);assert.equal(shuffles,2);assert.equal(unseen.randomPool.length,60);
console.log('PASS lazy custom sort and refreshed unseen source; no premature computation');
console.log('MF_CLEAN_LAZY_ORDER '+JSON.stringify({rows:12000,rails:40,initialShuffles:0,initialDateReads:0,firstRandomShuffles:1,latestDateReads:sortedReads}));
assert.equal(shelf.offset,0);
assert(shelf.shuffle.className.includes('mf-home-view-active'));
console.log('PASS v0.4.108: AND/OR across independent proposal sets; toggle anime ON/OFF; inherited season genres; default unlimited random, latest optional');
