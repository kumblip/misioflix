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
  get firstElementChild(){return this.children[0]||null;}
}
treeMethods(El);
const root=new El(),libArea=new El(),genreArea=new El();libArea.id='mf-home-rows';genreArea.id='mf-home-recommendations';root.appendChild(libArea);root.appendChild(genreArea);
const id='1'.repeat(32),id2='2'.repeat(32);
const preset=(genres,scope={})=>({genres,normalizedGenres:genres.map(x=>x.toLowerCase()),matchAll:genres.length>1,allLibraries:true,libraryIds:[],excludedLibraryIds:[],...scope});
const defaultRecommendationPresets=['Fantasy','Komedia','Horror','Akcja',...Array.from({length:60},(_,i)=>'Gatunek '+i)].map(x=>preset([x]));
let user='a',serial=1,paints=0,fail=false,delay=null;
const remote=new Map();const messages=[];const calls=[];
const defaultState=()=>({pins:[],genres:[],libraries:null,genreOrder:[]});
const ctx={homeRoot:root,epoch:1,isCurrent:n=>n===serial,homePreferences:defaultState(),homePreferencesReady:false,homePreferencesBusy:false,
  recommendationCatalogReady:true,libraryChoicesReady:true,libraryChoices:[],genrePicker:null,rows:new Map(),recommendationRows:new Map(),defaultRecommendationPresets,recommendationPresets:[],
  recommendationGenreOptions:new Map([['fantasy','Fantasy'],['akcja','Akcja'],['komedia','Komedia'],['horror','Horror']]),
  normalized:x=>x.toLowerCase(),compactId:x=>x.replace(/-/g,'').toLowerCase(),own:(...args)=>new El(...args),append:(p,...kids)=>kids.forEach(k=>p.appendChild(k)),
  paintRecommendationSets:()=>paints++,recommendationWatchMode:'all',recommendationWatchSnapshot:null,IntersectionObserver:function(){},window:{alert:x=>messages.push(x)},
  request:async(path,method,payload)=>{const who=user;calls.push({path,method,payload,who});if(fail)throw Error('offline');const current=remote.get(who)||defaultState();
    if(method==='POST'){
      if(payload.action==='pin'){current.pins=current.pins.filter(x=>x!==payload.key);if(payload.pinned)current.pins.push(payload.key);}
      if(payload.action==='genre-layout'){current.genres=payload.genres;current.genreOrder=payload.order;if(payload.genreLanguages!==undefined)current.genreLanguages=payload.genreLanguages;}if(payload.action==='library-layout'){current.libraries=payload.order;current.pins=current.pins.filter(x=>!x.startsWith('library:'));}remote.set(who,current);
    }
    if(delay)await delay;return JSON.parse(JSON.stringify(current));}
};
vm.createContext(ctx);vm.runInContext(source.slice(source.indexOf('  // Preferences contain no item data'),source.indexOf('  let historyIndexCache=null;')),ctx);

const flush=()=>new Promise(resolve=>setImmediate(resolve));
(async()=>{
  await ctx.loadHomePreferences(1);
  await ctx.editHomePreferences({action:'genre-layout',genres:['Fantasy','Komedia'],order:[ctx.genrePinKey(defaultRecommendationPresets[1]),ctx.genrePinKey(defaultRecommendationPresets[0])]});
  ctx.openGenrePicker();
  const panel=ctx.genrePicker, chips=panel.querySelectorAll('.mf-home-personal-genre');
  const button=text=>panel.querySelectorAll('button').find(b=>b.textContent===text);
  const names=()=>panel.querySelectorAll('.mf-home-layout-row').map(row=>row.querySelectorAll('.mf-home-layout-label')[0].children[0].textContent);
  assert.equal(chips.length,64);assert.deepEqual(names(),['Komedia','Fantasy']);assert.equal(panel.querySelectorAll('.mf-home-layout-horizontal').length,0);
  const chip=name=>chips.find(b=>b.textContent===name);
  assert.equal(chip('Horror').attrs['aria-pressed'],'false');
  const search=panel.querySelectorAll('.mf-home-genre-picker-search')[0];search.value='horror';search.listeners.input();assert.equal(chips.filter(b=>!b.hidden).length,1);
  chip('Horror').listeners.click();assert.deepEqual(names(),['Komedia','Fantasy','Horror']);assert.equal(chip('Horror').attrs['aria-pressed'],'true');
  panel.querySelectorAll('.mf-home-layout-row')[2].children[3].listeners.click();assert.deepEqual(names(),['Komedia','Horror','Fantasy']);
  chip('Komedia').listeners.click();assert.deepEqual(names(),['Horror','Fantasy']);assert.equal(chip('Komedia').attrs['aria-pressed'],'false');
  assert.equal(chips.length,64);assert.equal(calls.filter(c=>c.method==='POST').length,1);
  button('Zapisz').listeners.click();await flush();assert.equal(ctx.genrePicker,panel);assert.equal(panel.querySelectorAll('.mf-home-genre-save-status')[0].textContent,'Zapisano');ctx.closeGenrePicker();assert.deepEqual(Array.from(ctx.homePreferences.genres),['Horror','Fantasy']);assert.equal(ctx.homePreferences.genreOrder.length,2);
  ctx.openGenrePicker();let next=ctx.genrePicker;const find=t=>next.querySelectorAll('button').find(b=>b.textContent===t);
  find('Wyczyść').listeners.click();assert.equal(next.querySelectorAll('.mf-home-layout-row').length,0);
  find('Zaznacz wszystkie').listeners.click();assert.equal(next.querySelectorAll('.mf-home-layout-row').length,64);
  find('Wyjdź').listeners.click();find('Na pewno?').listeners.click();assert.deepEqual(Array.from(ctx.homePreferences.genres),['Horror','Fantasy']);
  assert.equal(calls.filter(c=>c.method==='POST').length,2);
  ctx.openGenrePicker();next=ctx.genrePicker;find('Zaznacz wszystkie').listeners.click();find('Zapisz').listeners.click();await flush();assert.equal(ctx.homePreferences.genres.length,64);assert.equal(ctx.homePreferences.genreOrder.length,64);ctx.closeGenrePicker();
  ctx.openGenrePicker();next=ctx.genrePicker;find('Wyczyść').listeners.click();find('Dodaj karuzelę z kilku gatunków').listeners.click();
  const choice=t=>next.querySelectorAll('.mf-home-personal-genre').find(b=>b.textContent===t);
  choice('Akcja').listeners.click();choice('Fantasy').listeners.click();find('Dodaj połączoną karuzelę').listeners.click();
  assert.equal(next.querySelectorAll('.mf-home-layout-row').length,1);assert.equal(next.querySelectorAll('.mf-home-layout-label')[0].children[0].textContent,'Akcja + Fantasy');
  find('Dodaj karuzelę z kilku gatunków').listeners.click();next.querySelectorAll('select')[0].value='or';choice('Akcja').listeners.click();choice('Fantasy').listeners.click();find('Dodaj połączoną karuzelę').listeners.click();
  assert.equal(next.querySelectorAll('.mf-home-layout-row').length,2);choice('Horror').listeners.click();assert.equal(next.querySelectorAll('.mf-home-layout-row').length,3);
  const langRows=next.querySelectorAll('.mf-home-layout-row');
  const checksFor=row=>row.querySelectorAll('.mf-home-genre-languages')[0].querySelectorAll('input');
  const checks=checksFor(langRows[0]);assert.equal(checks.length,5);assert(checks.every(c=>c.checked));
  for(const i of [1,2,4]){checks[i].checked=false;checks[i].listeners.change();}
  assert(checks[3].checked&&checks[3].disabled);assert(!checks[0].checked);
  const second=checksFor(langRows[1]);second[3].checked=false;second[3].listeners.change();assert(!second[0].checked);
  second[0].checked=true;second[0].listeners.change();assert(second.every(c=>c.checked));
  const third=checksFor(langRows[2]);third[1].checked=false;third[1].listeners.change();third[2].checked=false;third[2].listeners.change();
  find('Zapisz').listeners.click();await flush();assert.equal(ctx.recommendationPresets.length,3);
  assert.deepEqual(Array.from(ctx.recommendationPresets[0].languageSelection),['other_audio']);assert.equal(ctx.recommendationPresets[1].languageSelection,null);assert.deepEqual(Array.from(ctx.recommendationPresets[2].languageSelection),['other_audio','other_subtitles']);assert.equal(ctx.recommendationPresets[0].matchAll,true);assert.equal(ctx.recommendationPresets[1].matchAll,false);
  ctx.closeGenrePicker();await ctx.loadHomePreferences(1);ctx.openGenrePicker();next=ctx.genrePicker;assert.equal(next.querySelectorAll('.mf-home-layout-row').length,3);
  assert.deepEqual(checksFor(next.querySelectorAll('.mf-home-layout-row')[0]).map(c=>c.checked),[false,false,false,true,false]);
  find('Domyślne').listeners.click();find('Na pewno?').listeners.click();assert.equal(next.querySelectorAll('.mf-home-layout-row').length,0);find('Zapisz').listeners.click();await flush();assert.equal(ctx.recommendationPresets.length,0);ctx.closeGenrePicker();
  ctx.openGenrePicker();assert.equal(ctx.genrePicker.querySelectorAll('.mf-home-layout-row').length,0);
  console.log('PASS 200: searchable choices, vertical selected order, AND/OR groups, confirmed save and empty defaults');
})().catch(e=>{console.error(e);process.exitCode=1;});
