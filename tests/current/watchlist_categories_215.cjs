'use strict';
const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict');
const src=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const start=src.indexOf('  function watchlistMatches'),end=src.indexOf('  function historyCard(',start);
const ids=Array.from({length:75},(_,i)=>String(i));
const cards=ids.map((id,i)=>({id,type:i%2?'Series':'Movie',anime:i%5===0}));
// Missing cards (e.g. deleted or no longer permitted) do not break pagination.
const available=cards.filter(x=>x.id!=='10'&&x.id!=='21');
let calls=[];
function own(tag,cls='',textContent=''){return {tag,cls,textContent,children:[],attrs:{},events:{},hidden:false,isConnected:true,classList:{toggle(){}},addEventListener(k,f){this.events[k]=f},setAttribute(k,v){this.attrs[k]=v},appendChild(n){this.children.push(n)},replaceChildren(...nodes){this.children=nodes}}}
const ctx={own,append:(p,...c)=>p.children.push(...c),compactId:x=>x,recommendationCards:async ids=>{calls.push(ids);return available.filter(x=>ids.includes(x.id))},nativeItemsContainer:()=>own('div'),enableShelfDrag(){},epoch:1,isCurrent:n=>n===1,SHELF_LIMIT:10,loadWatchlist:async()=>ids,makeWatchlistCard:x=>own('card','',x.id),watchlistShelf:null};
vm.createContext(Object.assign(ctx,{MisioFlixCatalogRules:require("../../src/Jellyfin.Plugin.MisioFlix/Web/catalog-rules.js")}));vm.runInContext(src.slice(src.indexOf('  const shelfSortModes='),src.indexOf('  // Pointer-driven mouse / stylus drag')),ctx);vm.runInContext(src.slice(start,end)+'\nthis.matches=watchlistMatches;this.page=watchlistFilteredPage;this.filters=watchlistFilters;this.make=makeWatchlistShelf;this.paint=paintWatchlistShelf;',ctx);
(async()=>{
 for(const c of cards){const matches=['movie','series','anime'].filter(k=>ctx.matches(c,k));assert.equal(matches.length,1);if(c.anime)assert.equal(matches[0],'anime')}
 for(const type of ['all','movie','series','anime']){
  let offset=0,actual=[];do{const page=await ctx.page(ids,offset,10,type,()=>true);assert.ok(page.nextStartIndex>offset);offset=page.nextStartIndex;actual.push(...Array.from(page.items,x=>x.id));if(!page.hasMore)break;}while(offset<ids.length);
  assert.deepEqual(actual,available.filter(x=>ctx.matches(x,type)).map(x=>x.id));
 }
 assert.ok(calls.every(x=>x.length<=24));
 let active=true;ctx.recommendationCards=async()=>{active=false;return cards};const stale=await ctx.page(ids,0,10,'all',()=>active);assert.equal(stale.items.length,0);assert.equal(stale.nextStartIndex,0);
 ctx.recommendationCards=async ids=>available.filter(x=>ids.includes(x.id));
 const host=own('div');let selected=[];ctx.filters(host,k=>selected.push(k));assert.equal(host.children.length,4);host.children[0].events.click();assert.equal(selected.length,0);host.children[3].events.click();assert.equal(selected[0],'anime');assert.equal(host.children[3].attrs['aria-pressed'],'true');assert.equal(host.children[0].attrs['aria-pressed'],'false');
 const shelf=ctx.make();const controls=shelf.children[0].children[1].children[0];assert.equal(controls.children.length,4);assert.equal(controls.children[0].textContent,'Wszystkie');
 ctx.loadWatchlist=async()=>[];await ctx.paint();assert.equal(shelf.hidden,true);
 assert.ok(src.includes("function openWatchlist(){"));assert.ok(src.includes("filter='all',rendered=0"));assert.ok(src.includes('append(main,filters,refresh,grid,status,more)'));
 console.log('PASS 215: mutually exclusive categories including anime movies, page boundaries, missing cards, stale results, accessible filters and popout-only filters and empty shelf');
})().catch(e=>{console.error(e);process.exitCode=1});
