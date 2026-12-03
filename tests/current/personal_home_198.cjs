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
const defaultRecommendationPresets=[preset(['Fantasy','Akcja'],{allLibraries:false,libraryIds:[id],personalRowId:'proposal-1'}),preset(['Komedia'],{personalRowId:'proposal-2'})];
let user='a',serial=1,paints=0,fail=false,delay=null;
const remote=new Map();const messages=[];const calls=[];
const defaultState=()=>({pins:[],genres:null});
const ctx={homeRoot:root,epoch:1,isCurrent:n=>n===serial,homePreferences:defaultState(),homePreferencesReady:false,homePreferencesBusy:false,
  recommendationCatalogReady:true,genrePicker:null,rows:new Map(),recommendationRows:new Map(),defaultRecommendationPresets,recommendationPresets:[],
  recommendationGenreOptions:new Map([['fantasy','Fantasy'],['akcja','Akcja'],['komedia','Komedia'],['horror','Horror']]),
  normalized:x=>x.toLowerCase(),compactId:x=>x.replace(/-/g,'').toLowerCase(),own:(...args)=>new El(...args),append:(p,...kids)=>kids.forEach(k=>p.appendChild(k)),
  paintRecommendationSets:()=>paints++,window:{alert:x=>messages.push(x)},
  request:async(path,method,payload)=>{const who=user;calls.push({path,method,payload,who});if(fail)throw Error('offline');const current=remote.get(who)||defaultState();
    if(method==='POST'){
      if(payload.action==='pin'){current.pins=current.pins.filter(x=>x!==payload.key);if(payload.pinned)current.pins.push(payload.key);}
      if(payload.action==='genres')current.genres=payload.genres.slice();if(payload.action==='defaults')current.genres=null;remote.set(who,current);
    }
    if(delay)await delay;return JSON.parse(JSON.stringify(current));}
};
vm.createContext(ctx);vm.runInContext(source.slice(source.indexOf('  // Preferences contain no item data'),source.indexOf('  let historyIndexCache=null;')),ctx);
function add(area,rows,name,key){const section=new El('section'),heading=new El('h2','',name);section.appendChild(heading);area.appendChild(section);ctx.addShelfPin(section,heading,key,name);rows.set(name,{section});return section;}
(async()=>{
  await ctx.loadHomePreferences(1);assert.equal(ctx.homePreferencesReady,true);
  const a=add(libArea,ctx.rows,'A',ctx.libraryPinKey({id})),b=add(libArea,ctx.rows,'B',ctx.libraryPinKey({id:id2}));
  const g=add(genreArea,ctx.recommendationRows,'Fantasy',ctx.genrePinKey(defaultRecommendationPresets[0])),h=add(genreArea,ctx.recommendationRows,'Komedia',ctx.genrePinKey(defaultRecommendationPresets[1]));
  const pin=s=>s.querySelector('.mf-home-pin');assert.equal(pin(b).attrs['aria-pressed'],'false');
  await ctx.editHomePreferences({action:'pin',key:b.dataset.mfPin,pinned:true});assert.equal(libArea.children[0],b);assert.equal(pin(b).attrs['aria-pressed'],'true');assert.equal(genreArea.children[0],g);
  await ctx.editHomePreferences({action:'pin',key:h.dataset.mfPin,pinned:true});assert.equal(genreArea.children[0],h);assert.equal(libArea.children[0],b);
  await ctx.editHomePreferences({action:'pin',key:b.dataset.mfPin,pinned:false});assert.equal(libArea.children[0],a);assert.equal(pin(b).attrs['aria-pressed'],'false');
  assert.equal(ctx.genrePinKey(defaultRecommendationPresets[0]),ctx.genrePinKey(preset(['Akcja','Fantasy'],{allLibraries:false,libraryIds:[id]})),'stable identity independent of label order');
  assert.notEqual(ctx.genrePinKey(defaultRecommendationPresets[0]),ctx.genrePinKey(preset(['Akcja','Fantasy'],{allLibraries:true})),'different admin scopes stay separate');
  ctx.applyPersonalGenres();assert.equal(ctx.recommendationPresets,defaultRecommendationPresets);
  await ctx.editHomePreferences({action:'genres',genres:['Fantasy','Horror']});assert.equal(paints,1);
  assert.equal(ctx.recommendationPresets.length,2);const f=ctx.recommendationPresets.find(p=>p.genres[0]==='Fantasy');assert.equal(f.allLibraries,false);assert.equal(f.libraryIds[0],id);assert.equal(ctx.recommendationPresets.find(p=>p.genres[0]==='Horror').allLibraries,true);
  await ctx.editHomePreferences({action:'genres',genres:[]});assert.equal(ctx.recommendationPresets.length,0);assert.equal(ctx.homePreferences.genres.length,0);
  await ctx.editHomePreferences({action:'defaults'});assert.equal(ctx.recommendationPresets,defaultRecommendationPresets);assert.equal(ctx.homePreferences.genres,null);
  fail=true;const original=ctx.homePreferences;assert.equal(await ctx.editHomePreferences({action:'pin',key:a.dataset.mfPin,pinned:true}),false);assert.equal(ctx.homePreferences,original);assert.equal(messages.length,1);fail=false;
  const picker=ctx.genrePickerToggle();root.appendChild(picker);ctx.syncPinButtons();assert.equal(picker.disabled,false);ctx.openGenrePicker();assert.equal(picker.attrs['aria-expanded'],'true');assert(ctx.genrePicker.querySelectorAll('.mf-home-personal-genre').length>=4);ctx.closeGenrePicker();assert.equal(picker.attrs['aria-expanded'],'false');
  let release;delay=new Promise(r=>release=r);const old=ctx.editHomePreferences({action:'pin',key:a.dataset.mfPin,pinned:true});assert.equal(pin(a).disabled,true);assert.equal(await ctx.editHomePreferences({action:'pin',key:b.dataset.mfPin,pinned:true}),false,'concurrent writes are blocked');
  serial=2;ctx.epoch=2;user='b';ctx.homePreferences=defaultState();ctx.homePreferencesBusy=false;delay=null;await ctx.loadHomePreferences(2);release();assert.equal(await old,false,'late response from previous user is ignored');assert.equal(ctx.homePreferences.pins.length,0);assert.equal(ctx.homePreferences.genres,null);
  user='a';serial=3;ctx.epoch=3;await ctx.loadHomePreferences(3);assert(ctx.homePreferences.pins.includes(h.dataset.mfPin));assert(ctx.homePreferences.pins.includes(a.dataset.mfPin));
  assert(calls.every(x=>x.path==='/home/preferences'),'personalization uses only preferences endpoint');
  console.log('PASS 198: pin order/unpin, independent library and genre rails, stable identity, scoped presets, empty/reset, failures, picker, stale user isolation');
})().catch(e=>{console.error(e);process.exitCode=1;});
