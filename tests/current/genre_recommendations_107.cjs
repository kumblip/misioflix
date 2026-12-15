const fs=require('node:fs');
const path=require('node:path');
const vm=require('node:vm');
const assert=require('node:assert/strict');
const root=path.join(__dirname,'../..');
const src=fs.readFileSync(path.join(root,'src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
const html=fs.readFileSync(path.join(root,'src/Jellyfin.Plugin.MisioFlix/Web/configPage.html'),'utf8');
const css=fs.readFileSync(path.join(root,'src/Jellyfin.Plugin.MisioFlix/Web/theme.css'),'utf8');
const begin=src.indexOf('  function homeContentModeToggle(){');
const end=src.indexOf('  function recommendationShelf(',begin);
assert(begin>0&&end>begin);
class Node{
 constructor(tag,classes='',value=''){this.tag=tag;this.className=classes;this.textContent=String(value);this.attrs={};this.dataset={};this.children=[];this.listeners={};this.hidden=false;}
 setAttribute(k,v){this.attrs[k]=String(v);}
 appendChild(v){this.children.push(v);return v;}
 addEventListener(k,fn){this.listeners[k]=fn;}
}
let initialized=0;
const area=new Node('div');area.hidden=false; // proposals shown by default
const libraries=new Node('div');libraries.hidden=true;
const context={
 own:(tag,cls,val='')=>new Node(tag,cls,val),
 append:(p,...children)=>children.forEach(child=>p.appendChild(child)),
 homeRoot:{isConnected:true,querySelector:q=>q==='#mf-home-recommendations'?area:q==='#mf-home-rows'?libraries:null},
 recommendationInitialized:false,
 prepareRecommendations:()=>initialized++,
 epoch:4,Math
};
Object.assign(context, {homePreferences:{pins:[],genres:null},homePreferencesPromise:null,homePreferencesReady:true,defaultRecommendationPresets:[],recommendationGenreOptions:new Map(),recommendationCatalogReady:false,
    syncPinButtons:()=>{},preferenceOrder:entries=>entries,genrePinKey:p=>'genre:'+p.genres.join('|'),setShelfKey:()=>{},closeGenrePicker:()=>{},genrePicker:null,
    applyPersonalGenres:()=>{context.recommendationPresets=context.defaultRecommendationPresets;}});
  vm.createContext(context);
vm.runInContext(src.slice(begin,end),context);
const button=context.homeContentModeToggle().children[0];
assert.equal(button.attrs.role,'switch');
assert.equal(button.attrs['aria-checked'],'true');
assert.equal(button.attrs['aria-controls'],'mf-home-recommendations mf-home-rows');
assert.equal(button.children[2].textContent,'Propozycje');
button.listeners.click();
assert.equal(area.hidden,true);
assert.equal(libraries.hidden,false);
assert.equal(button.attrs['aria-checked'],'false');
assert.equal(initialized,0);
button.listeners.click();
assert.equal(area.hidden,false);
assert.equal(libraries.hidden,true);
assert.equal(button.attrs['aria-checked'],'true');
assert.equal(initialized,1);
assert.equal(button.children[2].textContent,'Propozycje');
// Random must be a permutation of the entire genre pool, not five samples.
const input=Array.from({length:91},(_,i)=>i);
const randomized=context.randomizeRecommendations(input);
assert.equal(randomized.length,91);
assert.deepEqual([...randomized].sort((a,b)=>a-b),input);
assert(!src.includes('RANDOM_LIMIT===5'));
assert(css.includes('.mf-home-recommendations .mf-home-card-desc{display:none!important}'));
assert(html.includes('Gatunki propozycji'));
assert(html.includes('Zapisz propozycje'));
assert(src.includes('getRecommendationCatalog()'));
assert(src.includes("const pageStart=row.offset"));
console.log('PASS v0.4.107: admin genre config, default-ON switch, full-pool random, paged cards, no descriptions');

/* Large canonical catalogue: compare the actual projection with the old
 * normalization semantics, including inherited anime season genres. */
{
 const id=n=>n.toString(16).padStart(32,'0');
 const anime=id(90001),media=id(90002);
 const items=Array.from({length:12000},(_,i)=>({id:id(i+1),type:i%3===0?'Series':'Movie',anime:i%5===0,library_ids:[i%5===0?anime:media],genres:i%2===0?[' Dráma ','Akcja','Sci-Fi']:['Drama','Akcja',' Fantasy ']}));
 items.push({id:id(20001),type:'Season',anime:true,parent_series_id:id(1),genres:['Isekai','Sci-Fi']},{id:id(20002),type:'Season',anime:false,parent_series_id:id(4),genres:['Nie dziedzicz']});
 const normalizeSource=src.slice(src.indexOf('  function normalized(value){'),src.indexOf('  function optionNode('));
 const normalize=vm.runInNewContext(normalizeSource+'\nnormalized');
 const projectionSource=src.slice(src.indexOf('  function applyRecommendationCatalog(data){'),src.indexOf('  let languageRevisionCheck'));
 let normalizations=0,painted=0;
 const c={librariesCache:[{id:anime,category:'anime'},{id:media,category:'movies'}],
  compactId:x=>x,validId:x=>typeof x==='string'&&/^[a-f0-9]{32}$/.test(x),normalized:x=>{normalizations++;return normalize(x);},
  recommendationIsAnime:x=>x.anime===true, recommendationAnimeIds:new Set(),recommendationSeasonGenres:new Map(),recommendationCandidates:[],recommendationGenresById:new Map(),recommendationGenreOptions:new Map(),defaultRecommendationPresets:[],recommendationCatalogReady:false,
  genrePinKey:p=>'genre:'+p.normalizedGenres.join('|'),applyPersonalGenres(){},syncPinButtons(){},paintRecommendationSets(){painted++;}};
 vm.createContext(c);vm.runInContext(projectionSource,c);
 const seasons=new Map([[id(1),['Isekai','Sci-Fi']]]);
 const expectedGenres=new Map(),expectedNames=new Map(),expectedPools=new Map();
 let originalCalls=0;
 const candidates=items.filter(x=>x.type==='Movie'||x.type==='Series');
 for(const item of candidates){
  const inherited=item.anime&&item.type==='Series'?(seasons.get(item.id)||[]):[];
  const names=[...item.genres,...inherited];originalCalls+=names.length;
  expectedGenres.set(item.id,new Set(names.map(normalize)));
 }
 for(const item of candidates){
  for(const name of [...item.genres,...(seasons.get(item.id)||[])]){
   if(typeof name!=='string'||!name.trim())continue;
   originalCalls++;const key=normalize(name);if(key&&!expectedNames.has(key))expectedNames.set(key,name.trim());
  }
  for(const key of expectedGenres.get(item.id))if(key&&expectedNames.has(key)){
   if(!expectedPools.has(key))expectedPools.set(key,[]);expectedPools.get(key).push(item.id);
  }
 }
 c.applyRecommendationCatalog({items});
 assert.equal(painted,1);assert.equal(c.recommendationCatalogReady,true);
 assert.equal(JSON.stringify([...c.recommendationGenresById].map(([k,v])=>[k,[...v]])),JSON.stringify([...expectedGenres].map(([k,v])=>[k,[...v]])));
 assert.equal(JSON.stringify([...c.recommendationGenreOptions]),JSON.stringify([...expectedNames]));
 const actualPools=new Map(Array.from(c.defaultRecommendationPresets,p=>[p.normalizedGenres[0],Array.from(p.candidatePool,x=>x.id)]));
 for(const [key,pool] of expectedPools)assert.deepEqual(actualPools.get(key),pool);
 assert.equal(actualPools.size,expectedPools.size);assert.equal(c.recommendationCandidates.length,12000);
 assert.equal(normalizations,new Set(candidates.flatMap(item=>[...item.genres,...(seasons.get(item.id)||[])])).size);assert.equal(normalizations,6);assert.ok(originalCalls>70000);
 console.log('MF_CLEAN_GENRE_NORMALIZATION '+JSON.stringify({rows:12000,before:originalCalls,after:normalizations}));
 const firstCalls=normalizations;c.applyRecommendationCatalog({items:[{...items[0],genres:['Nowy gatunek']}]});
 assert.equal(normalizations,firstCalls+1);assert.equal(c.recommendationGenreOptions.size,1);assert.equal(c.recommendationGenreOptions.get('nowy gatunek'),'Nowy gatunek');
}
