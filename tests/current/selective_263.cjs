'use strict';
const {test}=require('node:test'),assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const path=require('node:path');
const read=name=>fs.readFileSync(path.join(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web',name),'utf8');
const home=read('home.js'),local=read('local-watch.js'),diagnostics=read('diagnostics.js');
function section(s,a,b){const x=s.indexOf(a),y=s.indexOf(b,x+a.length);assert.ok(x>=0&&y>x);return s.slice(x,y);}

test('all Home requests reject a delayed response across Jellyfin profile/server/token changes',async()=>{
 let token='a',identity='server-a/profile-a/token-a',errors=0,resolve,requests=0;
 const ctx={owner:token,currentToken:()=>token,registryIdentity:()=>identity,performance:{now:()=>1},API:'/api',authHeader:()=>({Authorization:'test'}),AbortController,
  window:{setTimeout,clearTimeout,MisioFlixDiagnosticSession:{apiError(){errors++}}},adaptiveNoteRead(){},invalidateWatchIndex(){},clearSharedPosters(){},clearSharedMetadata(){},
  fetch:()=>{requests++;return new Promise(r=>resolve=r);}};
 vm.createContext(ctx);vm.runInContext(section(home,'  async function requestUnshared(','  function paw('),ctx);
 const start=()=>ctx.requestUnshared('/home/watchlist');
 const first=start();resolve({ok:true,json:async()=>({rating:9})});assert.equal((await first).rating,9);
 const pending=start();identity='server-a/profile-b/token-a';resolve({ok:true,json:async()=>({rating:9})});await assert.rejects(pending,/Zmieniono sesję/);
 const pending2=start();token='b';ctx.owner='b';identity='server-b/profile-b/token-b';resolve({ok:true,json:async()=>({rating:9})});await assert.rejects(pending2,/Zmieniono sesję/);
 const fresh=start();resolve({ok:true,json:async()=>({rating:2})});assert.equal((await fresh).rating,2);assert.equal(errors,0);
 ctx.owner='old-token';await assert.rejects(start(),/Zmieniono sesję/);assert.equal(requests,4);
});

test('local-watch coalesces dirty notifications during active request and catches up after it',()=>{
 const timers=[],calls=[];let identity='a',clears=0;
 const ctx={owner:'a',identity:()=>identity,same:(a,b)=>a===b,checkOwner:()=>{ctx.owner=identity;clears++;},busy:true,timer:0,fullPending:false,dirtyScope:{id:1},dirtyPosters:new Set([{}]),window:{setTimeout(fn,delay){timers.push({fn,delay});return timers.length;}},refresh:x=>calls.push(x)};
 ctx.document={hidden:false};ctx.location={hash:'#/home'};
 vm.createContext(ctx);vm.runInContext(section(local,'  const inactive=()=>','  // Our library, rail'),ctx);
 for(let i=0;i<100;i++)ctx.schedule(200);assert.equal(timers.length,0);assert.equal(ctx.fullPending,true);
 identity='b';ctx.schedule(0);assert.equal(clears,1);assert.equal(ctx.owner,'b');assert.equal(timers.length,0);
 ctx.busy=false;ctx.schedule(400);assert.equal(timers.length,1);
 for(let i=0;i<100;i++)ctx.schedule(200);assert.equal(timers.length,1);timers.shift().fn();assert.equal(calls.length,1);assert.equal(calls[0],null);
 ctx.document.hidden=true;ctx.schedule(200);assert.equal(timers.length,0);
 ctx.document.hidden=false;ctx.location.hash='#/video?id=example';ctx.schedule(200);assert.equal(timers.length,0);
 ctx.location.hash='#/home';ctx.schedule(200);assert.equal(timers.length,1);
});

test('startup keeps foreground first; 267 prepares the shared watch index after initial foreground work',()=>{
 const startup=section(home,'// Full search catalogs and the global watch index are fetched on demand.','    }finally{mounting=false;}');
 for(const name of ['loadResume(serial)','paintWatchlistShelf()','prepareRecommendations(serial)','librariesReadyPromise'])assert.ok(startup.includes(name));
 assert.ok(startup.indexOf('Promise.allSettled')<startup.indexOf('scheduleCatalogWarmup(serial)'));
 assert.ok(startup.indexOf('Promise.allSettled')<startup.indexOf('scheduleWatchWarmup(serial)'));
 assert.ok(startup.indexOf('scheduleWatchWarmup(serial)')<startup.indexOf('scheduleStartupSync(serial)'));
 const warmup=section(home,'  async function warmCatalogSnapshot(','  // Library/type choices');
 assert.ok(warmup.includes('readCatalogSnapshot(key)'));assert.ok(!warmup.includes('getCatalogForSearch('));assert.ok(!warmup.includes('fetchCurrentCatalog('));
});

test('diagnostic summary aggregates session intervals without summing document-cumulative work counters',()=>{
 const mk=(hits,misses,longTasks,peakDom)=>({cache:{hits,misses},performance:{elapsedMs:100,timeline:[{}],incidents:[],pages:[{route:'own-library',visits:1,longTasks,longTaskMs:longTasks*50,peakDom,peakCards:10}]},windowWork:{started:100}});
 const ctx={segments:[mk(2,3,2,100)],segment:()=>mk(7,1,1,200),state:'recording',storageStatus:'ok',lifecycle:[],startedUtc:'x',deadline:0,droppedSegments:0,storageTruncated:false,capturedServer:null,toolbar:null};
 vm.createContext(ctx);vm.runInContext(section(diagnostics,'    function report(){','    // Raw document counters'),ctx);
 const r=ctx.report();assert.equal(r.session.summary.segmentCount,2);assert.equal(r.session.summary.cache.hits,9);assert.equal(r.session.summary.cache.misses,4);assert.equal(r.session.summary.longTasks,3);assert.equal(r.session.summary.longTaskMs,150);assert.equal(r.session.summary.pages[0].peakDom,200);assert.equal(r.windowWork.started,100);
});

// Older badge and frame tests load makePoster without the optional adaptive runtime.
// Exercise the real renderer, including fresh/reused images and existing decorations.
test('standalone poster renderer works without metrics and counts only fresh src with metrics',()=>{
 function element(tag){return {tag,dataset:{},attrs:{},children:[],classList:{add(){}},setAttribute(k,v){this.attrs[k]=v;},appendChild(n){this.children.push(n);},addEventListener(){},removeAttribute(k){delete this.attrs[k];}};}
 const makeContext=withMetrics=>{
  const ctx={document:{},own:(tag)=>element(tag),set:(el,k,v)=>{el.setAttribute(k,v);return el;},nativeDetails:()=>'/details',compactId:x=>x,validId:()=>true,imageFor:()=>'/poster',takeSharedPoster:()=>null,trackPoster(){},short:v=>v?String(v):'',paw:()=>element('span'),MisioFlixMarks:{colors:{rating:'red',season:'gold',episodes:'blue',ordinal:'red'},posterContent:(own,link,config)=>{link.content=config;}}};
  if(withMetrics)ctx.adaptiveMetrics={posterSrcAssignments:0};
  vm.createContext(ctx);vm.runInContext(section(home,'  function makePoster(','  // 160: support'),ctx);return ctx;
 };
 const item={id:'a',type:'Movie',title:'Film',userRating:7,memberCollectionCount:4,watchStatus:'watched'};
 const legacy=makeContext(false),link=legacy.makePoster(item);
 assert.equal(link.children[0].src,'/poster');assert.equal(link.content.collection.value,4);assert.equal(link.content.stats[0].value,'7');assert.equal(link.attrs['data-mf-watch'],'watched');
 const active=makeContext(true),fresh=active.makePoster(item),prepared=element('img');prepared.src='/poster';
 assert.equal(active.adaptiveMetrics.posterSrcAssignments,1);const reused=active.makePoster(item,false,prepared);
 assert.equal(reused.children[0],prepared);assert.equal(active.adaptiveMetrics.posterSrcAssignments,1);assert.equal(fresh.children[0].src,'/poster');
});
