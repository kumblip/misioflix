'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const src=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const between=(a,b)=>{const x=src.indexOf(a),y=src.indexOf(b,x+1);assert(x>=0&&y>x);return src.slice(x,y);};
class El{
 constructor(tag,cls='',label=''){this.tag=tag;this.className=cls;this.textContent=label;this.children=[];this.dataset={};this.attrs={};this.listeners={};this.isConnected=true;this.hidden=false;this.scrollLeft=0;this.classList={add:c=>{this.className+=' '+c;},toggle:(c,on)=>{this.className=this.className.split(' ').filter(x=>x!==c).join(' ')+(on?' '+c:'');}};}
 setAttribute(k,v){this.attrs[k]=v;}
 addEventListener(k,f){this.listeners[k]=f;}
}
require('./dom_fixture_147.js').treeMethods(El);
const id=n=>n.toString(16).padStart(32,'0');
const pool=Array.from({length:45},(_,i)=>({id:id(i+1),date_added:String(i+1).padStart(2,'0')}));
const entries=Array.from({length:40},(_,i)=>({id:id(40-i),type:'Series',lastPlayed:new Date(1760000000000-i*86400000).toISOString()}));
const invalid={id:id(44),type:'Series',lastPlayed:null};
let calls=0,resolve,painted=0;const batches=[],cache=new Map();
const ctx={epoch:1,owner:'user',currentToken:()=>ctx.owner,isCurrent:n=>n===ctx.epoch,homeRoot:{isConnected:true},SHELF_LIMIT:10,SHELF_MORE_LIMIT:25,
 validId:s=>/^[a-f0-9]{32}$/.test(s),compactId:s=>String(s||'').replace(/-/g,''),own:(...args)=>new El(...args),append:(p,...nodes)=>nodes.forEach(n=>p.appendChild(n)),nativeItemsContainer:cls=>new El('div',cls),enableShelfDrag:()=>{},randomizeRecommendations:xs=>[...xs].reverse(),
 makeCard:item=>{const el=new El('div','mf-home-card');el.item=item;el.appendChild(new El('div','mf-home-poster'));return el;},
 recommendationCards:async ids=>{batches.push([...ids]);return ids.map(id=>{if(!cache.has(id))cache.set(id,{item:{id},at:Date.now()});return cache.get(id).item;});},recommendationCardCache:cache,RECOMMENDATION_CARD_TTL_MS:45000,
 request:async url=>{assert.equal(url,'/home/history-index');calls++;return new Promise(r=>resolve=r);},window:{MisioFlixPaintSearchHistory:()=>painted++}};
Object.assign(ctx, {homePreferences:{pins:[],genres:null},homePreferencesPromise:null,homePreferencesReady:true,defaultRecommendationPresets:[],recommendationGenreOptions:new Map(),recommendationCatalogReady:false,
    syncPinButtons:()=>{},preferenceOrder:entries=>entries,genrePinKey:p=>'genre:'+p.genres.join('|'),setShelfKey:()=>{},closeGenrePicker:()=>{},
    applyPersonalGenres:()=>{ctx.recommendationPresets=ctx.defaultRecommendationPresets;}});
  vm.createContext(ctx);vm.runInContext(src.slice(src.indexOf('  const shelfSortModes='),src.indexOf('  // Pointer-driven mouse / stylus drag')),ctx);
vm.runInContext(between('  let historyIndexCache=null;','  function shelfShell(lib){')+between('  function recommendationShelf(','  async function initializeRecommendations('),ctx);
const settle=async row=>{for(let i=0;i<100&&row.busy;i++)await new Promise(r=>setImmediate(r));assert.equal(row.busy,false);};
const cards=row=>row.scroll.children.filter(x=>x.className.split(' ').includes('mf-home-card'));
const ids=row=>cards(row).map(x=>x.item.id);
(async()=>{
 const a=ctx.recommendationShelf('Akcja',pool.slice(0,39)), b=ctx.recommendationShelf('Horror',pool.slice(30)), empty=ctx.recommendationShelf('Komedia',pool.slice(40));
 a.recent.listeners.click();b.recent.listeners.click();empty.recent.listeners.click();assert.equal(calls,1);
 resolve([...entries].reverse().concat(invalid));await Promise.all([settle(a),settle(b),settle(empty)]);
 assert.deepEqual(ids(a),entries.slice(1,11).map(x=>x.id));assert.deepEqual(ids(b),entries.slice(0,10).map(x=>x.id));
 assert.equal(empty.section.hidden,false);assert.equal(empty.scroll.children[0].textContent,'Brak historii oglądania dla tego gatunku.');
 assert.equal(a.recent.attrs['aria-pressed'],'true');assert(cards(a).every(x=>x.querySelector('.mf-home-poster').dataset.mfHistorySummary==='1'));
 await ctx.loadRecommendationPage(a,false);assert.equal(ids(a).length,35);assert.equal(ids(b).length,10);
 ctx.updateRecommendationRow(a,pool.slice(0,5));await ctx.loadRecommendationPage(a,true);assert.deepEqual(ids(a),entries.slice(-5).map(x=>x.id));
 a.reset.listeners.click();await settle(a);assert.equal(a.mode,'latest');assert.equal(b.mode,'recent');assert(cards(a).every(x=>!x.querySelector('.mf-home-poster').dataset.mfHistorySummary));
 a.recent.listeners.click();await settle(a);assert.equal(calls,1);assert.deepEqual(ids(a),entries.slice(-5).map(x=>x.id));
 empty.reset.listeners.click();await settle(empty);assert.equal(empty.section.hidden,false);assert.equal(cards(empty).length,5);
 assert.equal((await ctx.loadHistoryIndex()).length,40);assert.equal(calls,1);assert(painted>0);assert(batches.every(x=>x.length<=25));
 console.log('PASS 183: independent genre history, shared index, order, paging, filters, empty rail, return to latest');
})().catch(e=>{console.error(e);process.exitCode=1;});
