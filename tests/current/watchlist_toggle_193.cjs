'use strict';
const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict');
const js=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const a=js.indexOf('  function watchlistMatches'),b=js.indexOf('  function openWatchlist',a);
function own(tag,cls='',text=''){return {tag,cls,textContent:text,hidden:false,children:[],attrs:{},classList:{toggle(){}},events:{},isConnected:true,addEventListener(k,f){this.events[k]=f},setAttribute(k,v){this.attrs[k]=v},replaceChildren(...c){this.children=c},appendChild(c){this.children.push(c)},scrollBy(){}}}
function append(parent,...children){parent.children.push(...children)}
let calls=0,pages=0,resolveLoad,results=['film'];
const ctx={own,append,nativeItemsContainer:cls=>own('div',cls),enableShelfDrag(){},openWatchlist(){},watchlistShelf:null,epoch:1,isCurrent:n=>n===1,SHELF_LIMIT:24,loadWatchlist:()=>{calls++;return new Promise(r=>resolveLoad=r)},historyCardPage:async()=>{pages++;return{items:results}},makeWatchlistCard:x=>own('div','card',x)};
vm.createContext(ctx);vm.runInContext(js.slice(js.indexOf('  const shelfSortModes='),js.indexOf('  // Pointer-driven mouse / stylus drag')),ctx);vm.runInContext(js.slice(a,b)+'\nthis.make=makeWatchlistShelf;this.paint=paintWatchlistShelf;',ctx);
const settle=()=>new Promise(setImmediate);
(async()=>{
 const shelf=ctx.make(),titleGroup=shelf.children[0].children[0],tools=shelf.children[0].children[1],toggle=titleGroup.children[1],controls=tools.children[0],scroll=shelf.children[1];
 assert.equal(shelf.hidden,true);assert.equal(scroll.hidden,true);assert.equal(controls.hidden,true);assert.equal(toggle.attrs['aria-expanded'],'false');
 let pending=ctx.paint(true);resolveLoad([]);await pending;assert.equal(shelf.hidden,true);assert.equal(pages,0);
 pending=ctx.paint();resolveLoad(['id']);await pending;assert.equal(shelf.hidden,false);assert.equal(scroll.hidden,true);assert.equal(pages,0);
 toggle.events.click();assert.equal(scroll.hidden,false);toggle.events.click();assert.equal(scroll.hidden,true);resolveLoad(['id']);await settle();assert.equal(pages,0);assert.equal(scroll.children.length,0);
 toggle.events.click();resolveLoad(['id']);await settle();assert.equal(pages,1);assert.equal(scroll.children[0].textContent,'film');assert.equal(toggle.textContent,'Ukryj');
 pending=ctx.paint(true);resolveLoad([]);await pending;assert.equal(shelf.hidden,true);assert.equal(scroll.hidden,true);assert.equal(scroll.children.length,0);assert.equal(toggle.textContent,'Pokaż');
 pending=ctx.paint();resolveLoad(['id']);await pending;assert.equal(shelf.hidden,false);assert.equal(scroll.hidden,true);assert.equal(pages,1);
 results=[];toggle.events.click();resolveLoad(['id']);await settle();assert.equal(shelf.hidden,true);assert.equal(scroll.hidden,true);
 console.log('PASS 194: index-only discovery, no empty shelf, lazy cards, cancel/reopen, deletion and recovery');
})().catch(e=>{console.error(e);process.exitCode=1});
