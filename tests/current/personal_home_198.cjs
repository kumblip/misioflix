'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
const {treeMethods}=require('./dom_fixture_147.js');
class El{
  constructor(tag='div',cls='',text=''){this.tag=tag;this.className=cls;this.textContent=text;this.children=[];this.dataset={};this.attrs={};this.listeners={};this.isConnected=true;this.classList={add:n=>this.className+=' '+n};}
  setAttribute(n,v){this.attrs[n]=String(v);}
  addEventListener(n,f){this.listeners[n]=f;}
  querySelectorAll(q){return this.children.flatMap(n=>[...(q[0]==='.'?n.className.split(' ').includes(q.slice(1))?[n]:[]:q[0]==='#'?n.id===q.slice(1)?[n]:[]:n.tag===q?[n]:[]),...n.querySelectorAll(q)]);}
  before(node){this.parentNode.insertBefore(node,this);}
}
treeMethods(El);
const root=new El(),libArea=new El(),genreArea=new El();libArea.id='mf-home-rows';genreArea.id='mf-home-recommendations';root.appendChild(libArea);root.appendChild(genreArea);
const id='1'.repeat(32),id2='2'.repeat(32);
const preset=(genres,scope={})=>({genres,normalizedGenres:genres.map(x=>x.toLowerCase()),matchAll:genres.length>1,allLibraries:true,libraryIds:[],excludedLibraryIds:[],...scope});
const defaultRecommendationPresets=['Fantasy','Komedia','Horror','Akcja'].map(x=>preset([x]));
let user='a',serial=1,paints=0,fail=false,delay=null;
const remote=new Map();const messages=[];const calls=[];const created=[],loads=[];
const defaultState=()=>({pins:[],genres:[],libraries:null,genreOrder:[]});
const ctx={homeRoot:root,epoch:1,isCurrent:n=>n===serial,homePreferences:defaultState(),homePreferencesReady:false,homePreferencesBusy:false,
  recommendationCatalogReady:true,libraryChoicesReady:true,libraryChoices:[],genrePicker:null,rows:new Map(),recommendationRows:new Map(),defaultRecommendationPresets,recommendationPresets:[],
  recommendationGenreOptions:new Map([['fantasy','Fantasy'],['akcja','Akcja'],['komedia','Komedia'],['horror','Horror']]),
  registryIdentity:()=>user+'-scope',normalized:x=>x.toLowerCase(),compactId:x=>x.replace(/-/g,'').toLowerCase(),own:(...args)=>new El(...args),append:(p,...kids)=>kids.forEach(k=>p.appendChild(k)),
  paintRecommendationSets:()=>paints++,recommendationWatchMode:'all',recommendationWatchSnapshot:null,libraryObserver:null,IntersectionObserver:undefined,loadShelf:(row)=>{row.loaded=true;loads.push(row.lib.id);},shelfShell:lib=>{const section=new El('section','',lib.name);section.isConnected=false;section.dataset.mfPin=ctx.libraryPinKey(lib);created.push(lib.id);return {section,lib,mode:'latest'};},libraryShelfTitle:lib=>lib.name,window:{alert:x=>messages.push(x)},
  request:async(path,method,payload)=>{const who=user;calls.push({path,method,payload,who});if(fail)throw Error('offline');const current=remote.get(who)||defaultState();
    if(method==='POST'){
      if(payload.action==='pin'){current.pins=current.pins.filter(x=>x!==payload.key);if(payload.pinned)current.pins.push(payload.key);}
      if(payload.action==='genre-layout'){current.genres=payload.genres;current.genreOrder=payload.order;}if(payload.action==='library-layout'){current.libraries=payload.order;current.pins=current.pins.filter(x=>!x.startsWith('library:'));}remote.set(who,current);
    }
    if(delay)await delay;return JSON.parse(JSON.stringify({Pins:current.pins,Genres:current.genres,Libraries:current.libraries,GenreOrder:current.genreOrder}));}
};
vm.createContext(ctx);vm.runInContext(source.slice(source.indexOf('  // Preferences contain no item data'),source.indexOf('  let historyIndexCache=null;'))+source.slice(source.indexOf('  function renderLibraryRows(reuse=false){'),source.indexOf('  async function loadLibraries(serial,background=false){')),ctx);
(async()=>{
  let initialRelease;delay=new Promise(r=>initialRelease=r);
  const initial=ctx.loadHomePreferences(1),shared=ctx.pendingHomePreferences();
  assert(shared,'the in-flight Home GET is shareable');
  assert.equal(calls.length,1);
  user='b';assert.equal(ctx.pendingHomePreferences(),null,'different authenticated identity cannot join');
  user='a';assert.equal(ctx.pendingHomePreferences(),shared);
  delay=null;initialRelease();await initial;await shared;
  assert.equal(ctx.pendingHomePreferences(),null,'completed profile is not a cache');
  assert.equal(ctx.homePreferencesReady,true);
  assert.equal(ctx.personalGenrePresets(null).length,0);
  ctx.libraryChoices=[{id,name:'A'},{id:id2,name:'B'},{id:'3'.repeat(32),name:'C'}];
  const a=ctx.libraryPinKey(ctx.libraryChoices[0]),b=ctx.libraryPinKey(ctx.libraryChoices[1]);
  const g=ctx.genrePinKey(defaultRecommendationPresets[0]),h=ctx.genrePinKey(defaultRecommendationPresets[1]);
  // No shell or network load for excluded libraries. Reorder reuses live rows.
  await ctx.editHomePreferences({action:'library-layout',order:[b,a]});
  assert.deepEqual(created,[id2,id]);assert.deepEqual(loads,[id2,id]);assert.deepEqual(libArea.children.map(x=>x.textContent),['B','A']);
  await ctx.editHomePreferences({action:'library-layout',order:[a]});assert.deepEqual(libArea.children.map(x=>x.textContent),['A']);assert.deepEqual([...ctx.rows.keys()],[id]);assert.deepEqual(created,[id2,id]);
  await ctx.editHomePreferences({action:'library-layout',order:[]});assert.equal(ctx.rows.size,0);assert.equal(libArea.children.length,1);
  await ctx.editHomePreferences({action:'library-layout',order:[b]});assert.deepEqual(created,[id2,id,id2]);assert.equal(ctx.rows.size,1);
  await ctx.editHomePreferences({action:'library-layout',order:null});assert.equal(ctx.rows.size,3);
  assert.equal(g,ctx.genrePinKey(preset(['Fantasy'])));
  const combo=ctx.genrePinKey(preset(['Akcja','Fantasy']));
  assert.equal(g,'genre:[["fantasy"],false,true,[],[]]','preserve existing saved single-genre key');
  assert.equal(combo,'genre:[["akcja","fantasy"],true,true,[],[]]','preserve existing saved combination key');
  const byGenre=new Map(defaultRecommendationPresets.map(p=>[p.normalizedGenres[0],p]));
  assert.equal(ctx.genrePresetFromKey('genre:[["fantasy"],false,false,["'+id+'"],[]]',byGenre),null,'reject retired global allowlist key');
  assert.equal(ctx.genrePresetFromKey('genre:[["fantasy"],false,true,[],["'+id+'"]]',byGenre),null,'reject retired global exclusion key');
  assert.equal(ctx.genrePresetFromKey(g,byGenre),defaultRecommendationPresets[0]);
  const restored=ctx.genrePresetFromKey(combo,byGenre);
  assert.equal(ctx.genrePinKey(restored),combo);
  assert.equal(restored.allLibraries,undefined,'no obsolete runtime fields needed');
  await ctx.editHomePreferences({action:'genre-layout',genres:['Fantasy','Komedia','Akcja'],order:[h,combo,g]});
  assert.equal(ctx.recommendationPresets.length,3);assert.equal(ctx.recommendationPresets[1].matchAll,true);assert.deepEqual(Array.from(ctx.recommendationPresets[1].normalizedGenres),['akcja','fantasy']);
  await ctx.editHomePreferences({action:'genre-layout',genres:[],order:[]});assert.equal(ctx.recommendationPresets.length,0);
  defaultRecommendationPresets.push(preset(['Nowy gatunek']));assert.equal(ctx.personalGenrePresets(null,[]).length,0);assert.equal(ctx.personalGenrePresets(['Nowy gatunek'],[]).length,1);assert.equal(ctx.personalGenrePresets(['Usunięty gatunek'],[]).length,0);
  fail=true;const original=ctx.homePreferences;assert.equal(await ctx.editHomePreferences({action:'library-layout',order:[]}),false);assert.equal(ctx.homePreferences,original);assert.equal(messages.length,1);fail=false;
  const changes=[];const list=ctx.layoutOrderList([{key:'a',name:'A'},{key:'b',name:'B'}],order=>changes.push([...order]));
  list.children[1].children[3].listeners.click();assert.equal(list.children[0].dataset.mfLayoutKey,'b');assert.deepEqual(changes[0],['b','a']);
  let release;delay=new Promise(r=>release=r);const old=ctx.editHomePreferences({action:'library-layout',order:[a]});assert.equal(await ctx.editHomePreferences({action:'library-layout',order:[]}),false);
  serial=2;ctx.epoch=2;user='b';ctx.homePreferences=defaultState();ctx.homePreferencesBusy=false;delay=null;await ctx.loadHomePreferences(2);release();assert.equal(await old,false);assert.equal(ctx.homePreferences.libraries,null);assert.equal(ctx.homePreferences.genres.length,0);
  user='a';serial=3;ctx.epoch=3;await ctx.loadHomePreferences(3);assert.equal(ctx.homePreferences.libraries[0],a);
  assert(calls.every(x=>x.path==='/home/preferences'));
  // Simulate wrong POST acknowledgement and a POST response which looks right
  // but never persists. Neither may be reported as a successful save.
  const saved=ctx.homePreferences;ctx.request=async()=>({pins:[],genres:[],libraries:null,genreOrder:[]});
  assert.equal(await ctx.editHomePreferences({action:'library-layout',order:[b]}),false);assert.equal(ctx.homePreferences,saved);
  ctx.request=async(path,method,payload)=>({pins:[],genres:[],libraries:method==='POST'?payload.order:[a],genreOrder:[]});
  assert.equal(await ctx.editHomePreferences({action:'library-layout',order:[b]}),false);assert.equal(ctx.homePreferences,saved);
  console.log('PASS 200: selected-only construction, actual order, PascalCase response, confirmed persisted reads and stale-user protection');
})().catch(e=>{console.error(e);process.exitCode=1;});
