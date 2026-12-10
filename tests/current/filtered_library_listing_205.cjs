'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm'),path=require('node:path');
const src=fs.readFileSync(path.resolve(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
const slice=(a,b)=>{const i=src.indexOf(a),j=src.indexOf(b,i);assert(i>=0&&j>i,a);return src.slice(i,j);};
class El{
  constructor(tag,cls='',text=''){this.tag=tag;this.className=cls;this.textContent=text;this.children=[];this.attrs={};this.events={};this.isConnected=true;this.classList={add:()=>{},remove:()=>{},toggle:()=>{}};this.dataset={};}
  setAttribute(k,v){this.attrs[k]=String(v);}getAttribute(k){return this.attrs[k];}
  addEventListener(k,v){this.events[k]=v;}removeEventListener(k,v){if(this.events[k]===v)delete this.events[k];}focus(){}scrollBy(){}
  querySelectorAll(cls){return this.children.flatMap(x=>[...(x.className.split(' ').includes(cls.slice(1))?[x]:[]),...x.querySelectorAll(cls)]);}
  querySelector(cls){return this.querySelectorAll(cls)[0]||null;}
}
require('./dom_fixture_147.js').treeMethods(El);
const id=n=>n.toString(16).padStart(32,'0'),lib={id:id(1000),name:'Seriale Animowane PL',category:'series'},other=id(1001);
const pool=Array.from({length:42},(_,i)=>({id:id(i+1),type:'Series',library_ids:[lib.id],date_added:String(i+1).padStart(3,'0'),pl_audio:i%3!==0,en_subtitles:i<35,pl_subtitles:i>=35}));
pool.push({id:id(100),type:'Movie',library_ids:[other],pl_audio:true,en_subtitles:true});
const body=new El('body'),homeRoot=new El('main'),calls=[];let catalogReads=0;
const ctx={ownLibrariesEnabled:()=>false,homeRoot,document:{body,activeElement:null},window:{dispatchEvent(){},MisioFlixMarks:require("../../src/Jellyfin.Plugin.MisioFlix/Web/marks.js")},Event:class{},epoch:1,isCurrent:x=>x===ctx.epoch,searchModal:null,activeSearch:null,
  closeCardInfo(){},shareDiscardedPosters(){},libraryFilters:{audio:'default',subtitles:'other',watch:'all'},libraryFilterIndex:null,validId:x=>/^[0-9a-f]{32}$/.test(x),compactId:x=>x,
  own:(...args)=>new El(...args),append:(p,...v)=>{v.forEach(x=>p.appendChild(x));return p;},set:(e,k,v)=>{e.setAttribute(k,v);return e;},nativeItemsContainer:c=>new El('div',c),
  setShelfKey(){},libraryPinKey:l=>l.id,enableShelfDrag(){},safeLibraryHref:(_,id)=>'#/list?parentId='+id,COLLECTIONS_URL:'#/collections',
  loadShelf(){},getRecommendationCatalog:async()=>{catalogReads++;return {items:pool};},loadHistoryIndex:async()=>[{id:id(41)},{id:id(3)},{id:id(2)},{id:id(100)}],
  randomizeRecommendations:p=>[...p].reverse(),RANDOM_LIMIT:5,SHELF_LIMIT:10,SHELF_MORE_LIMIT:12,
  recommendationCards:async(ids,alive)=>{assert(alive());calls.push([...ids]);return ids.map(id=>({id}));},makeCard:item=>{const e=new El('div','mf-home-card');e.dataset.id=item.id;return e;},historyCard:item=>ctx.makeCard(item),
  IntersectionObserver:undefined};
vm.createContext(Object.assign(ctx,{MisioFlixCatalogRules:require("../../src/Jellyfin.Plugin.MisioFlix/Web/catalog-rules.js")}));vm.runInContext(src.slice(src.indexOf('  const shelfSortModes='),src.indexOf('  // Pointer-driven mouse / stylus drag')),ctx);
for(const [a,b] of [['  function proposalTrackMatches(','  function genreLanguageMap('],['  async function historyCardPage(','  function acceptShelfResponse('],['  function createListingShell(','  function catalogGenres('],['  function libraryFiltersActive(){','  function libraryFilterToggle('],['  function openRecommendationListing(row){','  function recommendationShelf(']])vm.runInContext(slice(a,b),ctx);
const flush=()=>new Promise(r=>setImmediate(r));
const heading=row=>row.section.children[0].children[0].children[0];
const cards=()=>body.querySelectorAll('.mf-home-card').map(x=>x.dataset.id);
(async()=>{
  const row=ctx.shelfShell(lib);assert.equal(heading(row).tag,'button');assert(!heading(row).getAttribute('href'));
  const latest=await ctx.filteredLibraryPage(row,'latest',0,true);assert.equal(latest.items.length,10);assert.equal(catalogReads,1);calls.length=0;
  heading(row).events.click();await flush();assert.equal(ctx.activeSearch.kind,'library');assert.equal(cards().length,24);assert.equal(catalogReads,1);
  const more=body.querySelectorAll('.mf-home-button').find(x=>x.textContent==='Wczytaj kolejne');more.events.click();await flush();assert.equal(cards().length,35);assert.deepEqual(cards(),Array.from({length:35},(_,i)=>id(35-i)));assert.deepEqual(calls.map(x=>x.length),[24,11]);assert(more.hidden);ctx.closeSearch();
  row.mode='random';const random=await ctx.filteredLibraryPage(row,'random',0,true);assert.equal(random.items.length,5);assert(!random.hasMore);heading(row).events.click();await flush();assert.deepEqual(cards().slice(0,5),Array.from(random.items,x=>x.id));ctx.closeSearch();
  row.mode='recent';await ctx.filteredLibraryPage(row,'recent',0,true);heading(row).events.click();await flush();assert.deepEqual(cards(),[id(3),id(2)]);ctx.closeSearch();
  ctx.libraryFilters.audio='pl';const fresh=ctx.shelfShell(lib);heading(fresh).events.click();await flush();assert.equal(cards().length,23);assert(cards().every(n=>pool.find(x=>x.id===n).pl_audio));ctx.closeSearch();
  const empty=ctx.shelfShell({...lib,id:id(999)});heading(empty).events.click();await flush();assert.equal(cards().length,0);assert.equal(body.querySelector('.mf-home-search-status').textContent,'Brak dostępnych pozycji.');ctx.closeSearch();
  ctx.libraryFilters={audio:'default',subtitles:'default',watch:'all'};assert.equal(heading(ctx.shelfShell(lib)).tag,'a');
  ctx.libraryFilters.subtitles='other';assert.equal(heading(ctx.shelfShell({id:'collections',name:'Kolekcje',category:'collections'})).tag,'a');
  ctx.openRecommendationListing({genre:'Akcja',mode:'latest',ordered:[{id:id(7)}]});await flush();assert.equal(ctx.activeSearch.kind,'proposal');assert.deepEqual(cards(),[id(7)]);ctx.closeSearch();
  console.log('PASS filtered library headings, combined filters, 24-card pagination, all sort modes, empty results and native links');
})().catch(e=>{console.error(e);process.exitCode=1;});
