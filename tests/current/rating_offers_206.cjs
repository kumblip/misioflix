'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const src=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/details.js','utf8');
const code=src.slice(src.indexOf('  // Rating offers are produced'),src.indexOf('  function init() {'));
const id=n=>n.toString(16).padStart(32,'0');
const row={offerId:id(1),rootId:id(2),id:id(2),title:'Film',type:'Movie',anime:false};
class El {
 constructor(tag,cls='',text=''){this.tagName=tag.toUpperCase();this.className=cls;this.textContent=text;this.children=[];this.handlers={};this.isConnected=false;this.open=false;}
 setAttribute(){} append(...nodes){for(const node of nodes){node.isConnected=true;this.children.push(node);}}
 addEventListener(name,fn){this.handlers[name]=fn;}
 showModal(){this.open=true;} close(){this.open=false;this.handlers.close?.();} remove(){this.isConnected=false;}
 getClientRects(){return this.isConnected?[{}]:[];} closest(){return null;}
}
(async()=>{
 let who='u1',rows=[row],posts=[],opened=[],video=false,otherModal=false,delay=[];
 const body=new El('body'),listeners=new Map();body.isConnected=true;
 const win={location:{hash:'#/home'},setTimeout(fn,ms){delay.push({fn,ms});return delay.length;},clearTimeout(){},
   addEventListener(n,f){listeners.set(n,f);},removeEventListener(n,f){if(listeners.get(n)===f)listeners.delete(n);},
   MisioFlixMountPopupRating:async(host,id,alive)=>{assert(alive());opened.push(['rating',id]);host.append(new El('span'));},
   MisioFlixMountPopupMal:async(host,item,alive,options)=>{assert(alive());opened.push(['mal',item.id]);assert.equal(options.completionOffer,true);host.append(new El('form'));win.malSaved=options.onSaved;}};
 const document={body,hidden:false,querySelectorAll(q){if(q==='video')return video?[{ended:false,getClientRects:()=>[{}],closest:()=>null}]:[];return otherModal?[{getClientRects:()=>[{}],closest:()=>null}]:[];},addEventListener(){}};
 const ctx={window:win,document,API:'/MisioFlix/api',create:(...a)=>new El(...a),ratingOwner:()=>who,userId:()=>id(99),token:()=>who,headers:()=>({Authorization:who}),compact:x=>String(x||'').replace(/-/g,''),valid:x=>/^[a-f0-9]{32}$/.test(String(x||'').replace(/-/g,'')),AbortController,fetch:async(url,opt)=>{
   if(opt.method==='POST'){posts.push(url);rows=rows.filter(x=>!url.includes(x.offerId));return {ok:true,json:async()=>({success:true})};}
   return {ok:true,json:async()=>rows};
 }};vm.createContext(ctx);vm.runInContext(code,ctx);
 const check=()=>vm.runInContext('checkRatingOffers(offerSerial)',ctx);
 const dialog=()=>vm.runInContext('offerDialog',ctx);
 const settle=()=>new Promise(r=>setImmediate(r));
 win.location.hash='#/video';assert.equal(await check(),false);assert.equal(opened.length,0);
 win.location.hash='#/home';video=true;assert.equal(await check(),false);video=false;
 otherModal=true;assert.equal(await check(),false);otherModal=false;
 assert.equal(await check(),true);assert.equal(dialog().open,true);assert.deepEqual(opened,[['rating',row.id]]);assert.equal(posts.length,0,'opening does not write');
 assert.equal(await check(),false,'one prompt at a time');
 listeners.get('misioflix-personal-rating-changed')({detail:{id:id(77)}});await settle();assert.equal(posts.length,0);
 listeners.get('misioflix-personal-rating-changed')({detail:{id:row.id}});await settle();assert.equal(posts.length,1);assert.equal(dialog(),null);
 rows=[{...row,offerId:id(3),id:id(4),type:'Season',anime:true}];assert.equal(await check(),true);assert.equal(opened.at(-1)[0],'mal');assert.equal(posts.length,1);
 win.malSaved();await settle();assert.equal(posts.length,2);assert.equal(dialog(),null);
 rows=[{...row,offerId:id(5)}];assert.equal(await check(),true);who='u2';listeners.get('misioflix-personal-rating-changed')({detail:{id:row.id}});await settle();assert.equal(posts.length,2,'stale user cannot acknowledge another user offer');
 vm.runInContext('closeRatingOffer()',ctx);assert.equal(dialog(),null);assert.equal(rows.length,1,'navigation leaves an unhandled offer pending');
 who='u1';assert.equal(await check(),true);dialog().children[5].children[0].handlers.click();await settle();assert.equal(posts.length,3);assert.equal(rows.length,0);assert.equal(dialog(),null,'explicit skip acknowledges only the pending offer');
 const mal=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/mal.js','utf8');
 const hint= new Function('ctx',mal.slice(mal.indexOf('    const seasonEpisodeHint='),mal.indexOf("    const cells=[",mal.indexOf('    const seasonEpisodeHint=')))+'return seasonEpisodeHint;');
 assert.equal(hint({completionOffer:true,episodeCount:12}),'W sezonie: 12');
 for(const c of [{completionOffer:false,episodeCount:12},{completionOffer:true,episodeCount:null},{completionOffer:true,episodeCount:0},{totalEpisodes:0}])assert.equal(hint(c),'Łączna liczba w MAL: brak danych');
 assert.equal(hint({completionOffer:false,totalEpisodes:24}),'Łącznie w MAL: 24');
 assert.equal(hint({completionOffer:true,episodeCount:12,totalEpisodes:13}),'Łącznie w MAL: 13');
 const cellsCode=mal.slice(mal.indexOf('    const seasonEpisodeHint='),mal.indexOf('    main.append(view);',mal.indexOf('    const seasonEpisodeHint=')));
 const renderCells=new Function('ctx','data','el','view','statusLabel','rewatchCount',cellsCode);
 for(const c of [{completionOffer:true,episodeCount:12},{completionOffer:false,episodeCount:12},{completionOffer:true,episodeCount:0},{totalEpisodes:24}]){
   const view=new El('div');renderCells(c,null,(...args)=>new El(...args),view,x=>x,null);
   assert.equal(view.children.length,4);
   assert.equal(view.children[3].children[1].textContent,'Brak danych');
   assert.deepEqual(view.children[3].children.slice(2).map(x=>x.textContent),[hint(c)]);
 }
 console.log('PASS 206: rating offer gating, local/MAL save, skip-safe owner and modal isolation');
})().catch(e=>{console.error(e);process.exitCode=1;});
