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
const remote=new Map();const messages=[];const calls=[];
const defaultState=()=>({pins:[],genres:null,libraries:null,genreOrder:null});
const ctx={homeRoot:root,epoch:1,isCurrent:n=>n===serial,homePreferences:defaultState(),homePreferencesReady:false,homePreferencesBusy:false,
  recommendationCatalogReady:true,libraryChoicesReady:true,libraryChoices:[],genrePicker:null,rows:new Map(),recommendationRows:new Map(),defaultRecommendationPresets,recommendationPresets:[],
  recommendationGenreOptions:new Map([['fantasy','Fantasy'],['akcja','Akcja'],['komedia','Komedia'],['horror','Horror']]),
  normalized:x=>x.toLowerCase(),compactId:x=>x.replace(/-/g,'').toLowerCase(),own:(...args)=>new El(...args),append:(p,...kids)=>kids.forEach(k=>p.appendChild(k)),
  paintRecommendationSets:()=>paints++,IntersectionObserver:function(){},window:{alert:x=>messages.push(x)},
  request:async(path,method,payload)=>{const who=user;calls.push({path,method,payload,who});if(fail)throw Error('offline');const current=remote.get(who)||defaultState();
    if(method==='POST'){
      if(payload.action==='pin'){current.pins=current.pins.filter(x=>x!==payload.key);if(payload.pinned)current.pins.push(payload.key);}
      if(payload.action==='genre-layout'){current.genres=payload.genres;current.genreOrder=payload.order;}if(payload.action==='library-layout'){current.libraries=payload.order;current.pins=current.pins.filter(x=>!x.startsWith('library:'));}remote.set(who,current);
    }
    if(delay)await delay;return JSON.parse(JSON.stringify(current));}
};
vm.createContext(ctx);vm.runInContext(source.slice(source.indexOf('  // Preferences contain no item data'),source.indexOf('  let historyIndexCache=null;')),ctx);
function add(area,rows,name,key){const section=new El('section'),heading=new El('h2','',name);section.appendChild(heading);area.appendChild(section);ctx.setShelfKey(section,key);rows.set(name,{section});return section;}
(async()=>{
  await ctx.loadHomePreferences(1);assert.equal(ctx.homePreferencesReady,true);
  const a=add(libArea,ctx.rows,'A',ctx.libraryPinKey({id})),b=add(libArea,ctx.rows,'B',ctx.libraryPinKey({id:id2}));
  const g=ctx.genrePinKey(defaultRecommendationPresets[0]),h=ctx.genrePinKey(defaultRecommendationPresets[1]);
  await ctx.editHomePreferences({action:'library-layout',order:[b.dataset.mfPin,a.dataset.mfPin]});assert.equal(libArea.children[0],b);assert.equal(a.hidden,false);
  await ctx.editHomePreferences({action:'library-layout',order:[a.dataset.mfPin]});assert.equal(a.hidden,false);assert.equal(b.hidden,true);
  await ctx.editHomePreferences({action:'library-layout',order:[]});assert.equal(a.hidden,true);assert.equal(b.hidden,true);
  await ctx.editHomePreferences({action:'library-layout',order:null});assert.equal(a.hidden,false);assert.equal(b.hidden,false);
  b.dataset.mfDefaultVisible='false';ctx.applyLibraryLayout();assert.equal(b.hidden,false);
  await ctx.editHomePreferences({action:'library-layout',order:[b.dataset.mfPin]});assert.equal(b.hidden,false);assert.equal(a.hidden,true);
  await ctx.editHomePreferences({action:'library-layout',order:null});assert.equal(b.hidden,false);assert.equal(a.hidden,false);delete b.dataset.mfDefaultVisible;
  assert.equal(g,ctx.genrePinKey(preset(['Fantasy'])));
  assert.notEqual(g,ctx.genrePinKey(preset(['Akcja','Fantasy'],{allLibraries:true})));
  await ctx.editHomePreferences({action:'genre-layout',genres:null,order:[h,g]});assert.equal(ctx.recommendationPresets,defaultRecommendationPresets);
  const sorted=ctx.preferenceOrder(defaultRecommendationPresets,ctx.genrePinKey);assert.equal(sorted[0],defaultRecommendationPresets[1]);
  await ctx.editHomePreferences({action:'genre-layout',genres:['Fantasy','Horror'],order:[]});assert.equal(ctx.recommendationPresets.length,2);
  const f=ctx.recommendationPresets.find(p=>p.genres[0]==='Fantasy');assert.equal(f.allLibraries,true);assert.equal(f.libraryIds.length,0);assert.equal(ctx.recommendationPresets.find(p=>p.genres[0]==='Horror').allLibraries,true);
  await ctx.editHomePreferences({action:'genre-layout',genres:[],order:[]});assert.equal(ctx.recommendationPresets.length,0);
  const c=add(libArea,ctx.rows,'C',ctx.libraryPinKey({id:'3'.repeat(32)}));ctx.applyLibraryLayout();assert.equal(c.hidden,false);
  await ctx.editHomePreferences({action:'library-layout',order:[a.dataset.mfPin]});assert.equal(c.hidden,true);
  defaultRecommendationPresets.push(preset(['Nowy gatunek']));assert.equal(ctx.personalGenrePresets(null).length,5);assert.equal(ctx.personalGenrePresets(['Nowy gatunek']).length,1);assert.equal(ctx.personalGenrePresets(['Usunięty gatunek']).length,0);
  fail=true;const original=ctx.homePreferences;assert.equal(await ctx.editHomePreferences({action:'library-layout',order:[]}),false);assert.equal(ctx.homePreferences,original);assert.equal(messages.length,1);fail=false;
  const changes=[];const list=ctx.layoutOrderList([{key:'a',name:'A'},{key:'b',name:'B'}],order=>changes.push([...order]));
  list.children[1].children[3].listeners.click();assert.equal(list.children[0].dataset.mfLayoutKey,'b');assert.deepEqual(changes[0],['b','a']);
  let release;delay=new Promise(r=>release=r);const old=ctx.editHomePreferences({action:'library-layout',order:[a.dataset.mfPin]});assert.equal(await ctx.editHomePreferences({action:'library-layout',order:[]}),false);
  serial=2;ctx.epoch=2;user='b';ctx.homePreferences=defaultState();ctx.homePreferencesBusy=false;delay=null;await ctx.loadHomePreferences(2);release();assert.equal(await old,false);assert.equal(ctx.homePreferences.libraries,null);assert.equal(ctx.homePreferences.genres,null);
  user='a';serial=3;ctx.epoch=3;await ctx.loadHomePreferences(3);assert.equal(ctx.homePreferences.libraries[0],a.dataset.mfPin);
  assert(calls.every(x=>x.path==='/home/preferences'));
  console.log('PASS 199: independent layout, selection, ordering, dynamic defaults, failure and stale user isolation');
})().catch(e=>{console.error(e);process.exitCode=1;});
