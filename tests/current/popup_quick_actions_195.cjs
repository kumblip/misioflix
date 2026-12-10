'use strict';
const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict');
const read=name=>fs.readFileSync(`src/Jellyfin.Plugin.MisioFlix/Web/${name}.js`,'utf8');
const part=(source,a,b)=>{const i=source.indexOf(a),j=source.indexOf(b,i+1);assert(i>=0&&j>i);return source.slice(i,j);};
const compact=id=>String(id||'').replace(/-/g,'').toLowerCase(),valid=id=>/^[a-f0-9]{32}$/.test(compact(id));
const id='a'.repeat(32),uid='b'.repeat(32),series='c'.repeat(32);
class El{
 constructor(tag,cls='',text=''){this.tag=tag;this.className=cls;this.textContent=text;this.children=[];this.handlers={};this.attrs={};this.isConnected=true;this.hidden=false;this.disabled=false;this.value='';}
 append(...nodes){this.children.push(...nodes)} appendChild(node){this.append(node);return node}
 insertBefore(node,ref){this.children.splice(this.children.indexOf(ref),0,node)}
 setAttribute(k,v){this.attrs[k]=String(v)} removeAttribute(k){delete this.attrs[k]}
 addEventListener(k,f){this.handlers[k]=f} closest(){return this.overlay||null}
}
const el=(...args)=>new El(...args),settle=()=>new Promise(setImmediate);
async function roleTest(anime,changeAccount=false,type='Movie'){
 let token='token',calls=[],mounted=[];const overlay=el('div'),details=el('div'),before=el('h3'),posterRail=el('div');details.append(before);
 const window={location:{hash:'#/home'},MisioFlixMountPopupWatch:async()=>{mounted.push('watch')},MisioFlixMountPopupMal:h=>{mounted.push('mal');h.append(el('section'))},MisioFlixMountPopupRating:async h=>{mounted.push('rating');h.append(el('span'));}};
 const ctx={window,currentToken:()=>token,currentUserId:()=>uid,compactId:compact,validId:valid,own:el,append:(p,...c)=>p.append(...c),API:'/MisioFlix/api',cardInfoModal:overlay,fetch:async(url,opt)=>{calls.push(url);assert.match(opt.headers.Authorization,/Token="token"/);return{ok:true,json:async()=>[{id,anime}]};}};
 vm.createContext(ctx);vm.runInContext(part(read('home'),'  function addCardInfoQuickActions','  function openCardInfo'),ctx);
 ctx.addCardInfoQuickActions({id,type},overlay,details,()=>{},before,posterRail);if(changeAccount)token='other';await settle();return{mounted,calls,details,posterRail};
}
async function manualTest(){
 let who={uid,token:'token',server:'server'},played=false,type='Movie',calls=[],events=[],changed=0,confirm=true,fail=false;
 const host=el('div'),overlay=el('div');host.overlay=overlay;
 const ctx={window:{confirm:()=>confirm,dispatchEvent:event=>events.push(event)},identity:()=>who,same:(a,b)=>a?.uid===b?.uid&&a?.token===b?.token&&a?.server===b?.server,compact,valid,document:{createElement:el},api:()=>({getUrl:p=>'/'+p}),fetch:async(url,opt)=>{
  const method=opt.method||'GET';calls.push({url,method,auth:opt.headers.Authorization});
  if(method==='POST'||method==='DELETE'){if(fail)return{ok:false,status:500};played=method==='POST';return{ok:true,json:()=>{throw Error('Do not depend on a mutation response body')}};}
  if(url.includes('/local-watch?'))return{ok:true,json:async()=>[{id,type,watchStatus:played?'watched':'unwatched',count:3,round:2}]};
  return{ok:true,json:async()=>({Id:id,Type:type,UserData:{Played:played}})};
 },revision:0,cache:new Map(),invalidate(){},invalidateFamily(ids){assert(ids.includes(id));},checkOwner(){},normalizedRow:r=>r,schedule(){},Event:class{constructor(type){this.type=type}}};
 vm.createContext(ctx);vm.runInContext(part(read('local-watch'),'  window.MisioFlixMountPopupWatch=','  function init()'),ctx);
 await ctx.window.MisioFlixMountPopupWatch(host,{id,type},()=>true,async()=>{changed++});const [button,note]=host.children;
 assert.equal(button.textContent,'Oznacz jako obejrzane');assert.equal(button.disabled,false);
 await button.handlers.click();assert.equal(button.textContent,'Oznacz jako nieobejrzane');assert.match(note.textContent,/Zapisano/);assert.equal(changed,1);assert.equal(overlay.attrs['data-mf-manual-watch-busy'],undefined);
 assert.equal(calls[1].method,'POST');assert.equal(calls[1].url,`/Users/${uid}/PlayedItems/${id}`);assert.equal(events[0].detail.rows[0].count,3);
 await button.handlers.click();assert.equal(button.textContent,'Oznacz jako obejrzane');assert(calls.some(c=>c.method==='DELETE'));assert.equal(changed,2);
 fail=true;await button.handlers.click();assert.match(note.textContent,/Nie potwierdzono/);assert.equal(changed,2);fail=false;
 const count=calls.length;who={...who,token:'other'};await button.handlers.click();assert.equal(calls.length,count,'stale user cannot write');
 assert(calls.every(c=>!c.url.includes('/mal/')&&!c.url.includes('/PlayingItems')));assert(calls.every(c=>c.auth.includes('Token="token"')));
 who={uid,token:'token',server:'server'};type='Series';confirm=false;const folder=el('div');await ctx.window.MisioFlixMountPopupWatch(folder,{id,type},()=>true,()=>{});const n=calls.length;await folder.children[0].handlers.click();assert.equal(calls.length,n,'whole series confirmation');
}
async function malTest(){
 let token='token',calls=[],renders=[],stored=[],alive=true,fail=false;
 const host=el('div');const window={};const ctx={window,userId:()=>uid,token:()=>token,homeArchiveScope:()=>token,homeArchiveGeneration:0,acceptDetailMalConnection:()=>true,compact,valid,el,readJson:async url=>{calls.push(url);return {Id:id,Type:'Season',SeriesId:series};},request:async url=>{calls.push(url);if(fail)throw Error('offline');return{connected:true,malId:123,malAccount:42,entry:{status:'on_hold',score:8}}},rememberBinding(){},storeVisible:(...x)=>stored.push(x),renderEntry:(...x)=>renders.push(x)};
 vm.createContext(ctx);vm.runInContext(part(read('mal'),'  const malItemFlights=new Map();','  function value(o,...keys)'),ctx);vm.runInContext(part(read('mal'),'  window.MisioFlixMountPopupMal=','  // Stable lookup state'),ctx);
 await ctx.window.MisioFlixMountPopupMal(host,{id,type:'Season'},()=>alive);
 const [panel]=host.children;assert.equal(panel.hidden,false);assert.equal(panel.children[0].textContent,'Moje MyAnimeList');
 assert.equal(renders.length,1);assert.equal(renders[0][2].catalogId,series);assert.equal(renders[0][2].seasonId,id);assert.equal(renders[0][4],false,'editor remains closed');assert.equal(stored.length,1);assert.match(calls[1],/refresh=false$/);assert.equal(calls.length,2,'selected item only, no duplicate resolve');
 token='different';assert.equal(renders[0][2].popupCurrent(),false);
 token='token';fail=true;const failed=el('div');await ctx.window.MisioFlixMountPopupMal(failed,{id,type:'Movie'},()=>alive);const retry=failed.children[0].children[1].children[0];assert.equal(retry.textContent,'Spróbuj ponownie');fail=false;retry.handlers.click();await settle();assert.equal(renders.length,2);
 const stale=el('div');const promise=ctx.window.MisioFlixMountPopupMal(stale,{id,type:'Season'},()=>alive);token='other';await promise;assert.equal(renders.length,2,'stale response cannot render');
 token='token';const completion=el('div');const onSaved=()=>{};await ctx.window.MisioFlixMountPopupMal(completion,{id,type:'Season'},()=>true,{completionOffer:true,onSaved});assert.equal(renders.length,3);assert.equal(renders[2][4],true,'completion opens existing editor');assert.equal(renders[2][2].completionOffer,true);assert.equal(renders[2][2].popupOnSaved,onSaved);
}
async function ratingTest(){
 let token='token',eligible=true,reads=0,created=0;const window={};
 const ctx={window,compact,ratingOwner:()=>token,ratingIsCurrent:c=>c.isCurrent()&&c.owner===token,fetch:async()=>{reads++;return{ok:true,json:async()=>({eligible,rating:7})}},headers:()=>({}),API:'/MisioFlix/api',create:el,createPersonalRating:(ctx,score)=>{created++;assert.equal(score,7);return el('span','shared-rating')}};
 vm.createContext(ctx);vm.runInContext(part(read('details'),'  window.MisioFlixMountPopupRating=','  // v0.4.98:'),ctx);
 const host=el('div');await window.MisioFlixMountPopupRating(host,id,()=>true);assert.equal(host.children[1].className,'shared-rating');eligible=false;await window.MisioFlixMountPopupRating(el('div'),id,()=>true);assert.equal(created,1);assert.equal(reads,2);
}
(async()=>{
 let x=await roleTest(true);assert.deepEqual(x.mounted,['watch','mal']);assert.equal(x.calls.length,1);assert.equal(x.posterRail.children[0].hidden,false);assert.equal(x.posterRail.children[0].children[0].children[0].tag,'section');assert.equal(x.details.children[0].children.length,1);
 x=await roleTest(false);assert.deepEqual(x.mounted,['watch','rating']);assert.equal(x.posterRail.children[0].hidden,false);
 x=await roleTest(undefined);assert.deepEqual(x.mounted,['watch'],'unknown classification cannot rate');assert.equal(x.posterRail.children[0].hidden,true);
 x=await roleTest(true,true);assert.deepEqual(x.mounted,['watch'],'stale account cannot mount MAL');
 x=await roleTest(true,false,'BoxSet');assert.deepEqual(x.mounted,[]);assert.equal(x.calls.length,0);
 await manualTest();await malTest();await ratingTest();
 console.log('PASS 195: exact role routing, default MAL read-only panel, shared local rating, native manual played/unplayed, confirmation, stale account and selected summary refresh');
})().catch(err=>{console.error(err);process.exitCode=1;});
