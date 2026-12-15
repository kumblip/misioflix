"use strict";
// This integration test uses a running Jellyfin, not a mock API. The only
// media and users belong to the temporary CI container. No real credentials.
const assert=require('node:assert/strict'),crypto=require('node:crypto');
const U=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-catalog.js');
const origin=process.env.MF_LIVE_ORIGIN;
assert.equal(origin,'http://127.0.0.1:18096','test must use the dedicated loopback container');
const password=crypto.randomBytes(18).toString('hex'),username='mf-live-admin',limitedName='mf-live-limited';
const compact=s=>String(s).replace(/-/g,'').toLowerCase(),sleep=ms=>new Promise(r=>setTimeout(r,ms));
const auth=token=>'MediaBrowser Client="MF CI", Device="CI", DeviceId="mf-live-test", Version="1.0"'+(token?', Token="'+token+'"':'');
async function req(route,{method='GET',body,token,accept=[200,204],headers={}}={}){
 const at=performance.now();
 const response=await fetch(origin+route,{method,headers:{Authorization:auth(token),...(body===undefined?{}:{'Content-Type':'application/json'}),...headers},body:body===undefined?undefined:JSON.stringify(body),signal:AbortSignal.timeout(120000)});
 const text=await response.text();
 if(!accept.includes(response.status))throw Error(method+' '+route.split('?')[0]+' HTTP '+response.status+' '+text.slice(0,200));
 let data=null;if(text&&response.headers.get('content-type')?.includes('json'))data=JSON.parse(text);
 return {status:response.status,data,seconds:(performance.now()-at)/1000,bytes:Buffer.byteLength(text),encoding:response.headers.get('content-encoding'),cache:response.headers.get('cache-control'),serverTiming:response.headers.get('server-timing')};
}
async function wait(label,fn,ms=120000){const end=Date.now()+ms;let last;while(Date.now()<end){try{const v=await fn();if(v)return v;}catch(e){last=e.message;}await sleep(1000);}throw Error(label+' timeout '+(last||''));}
const post=(route,body,token,accept)=>req(route,{method:'POST',body,token,accept});
async function login(name){const {data}=await post('/Users/AuthenticateByName',{Username:name,Pw:password});assert.ok(data.AccessToken&&data.User.Id);return {token:data.AccessToken,id:compact(data.User.Id)};}
const syncPath='/MisioFlix/api/catalog/united/sync';
async function sync(user,server,baseline=null,extra={}){
 const reply=await req(syncPath,{method:'POST',token:user.token,body:{schemaVersion:1,revision:baseline?.revision??null,...extra},headers:{'Accept-Encoding':'gzip'}});
 const state=await U.decode(reply.data,baseline,{server,profile:user.id});
 assert.match(reply.cache,/no-store/);
 console.log('MF_LIVE_SYNC '+JSON.stringify({label:extra.label||'sync',mode:reply.data.mode,count:state.entries.size,changed:reply.data.changed.length,seconds:reply.seconds,bytes:reply.bytes,encoding:reply.encoding}));
 return {state,reply};
}
function rows(state){return [...state.entries.values()].map(e=>e.row);}
function verifyTitles(state,allowed,forbidden=[]){
 const titles=rows(state).filter(r=>r.type==='Movie').map(r=>r.title);
 for(const prefix of allowed)assert.equal(titles.filter(t=>t.startsWith('MF Fixture '+prefix+' ')).length,12);
 for(const prefix of forbidden)assert.ok(!titles.some(t=>t.startsWith('MF Fixture '+prefix+' ')),'restricted title leaked');
}
(async()=>{
 const info=await wait('Jellyfin startup',async()=>{const r=await req('/System/Info/Public');return r.data?.Id?r.data:null;});
 assert.match(info.Version,/^12\.4\.0(?:\.|$)/);const server=compact(info.Id);
 await post('/Startup/Configuration',{UICulture:'en-US',MetadataCountryCode:'US',PreferredMetadataLanguage:'en'});
 await req('/Startup/User');await post('/Startup/User',{Name:username,Password:password});
 await post('/Startup/RemoteAccess',{EnableRemoteAccess:false,EnableAutomaticPortMapping:false});
 await post('/Startup/Complete',undefined);
 const admin={...await login(username),server};
 const health=await wait('MisioFlix loaded',async()=>{const r=await req('/MisioFlix/api/health',{token:admin.token});return r.data?.enabled?r.data:null;});
 console.log('MF_LIVE_SERVER '+JSON.stringify({version:info.Version,plugin:health.version}));
 for(const name of ['A','B']){
  const q=new URLSearchParams({name:'MF Fixture '+name,collectionType:'movies',paths:'/media/'+name,refreshLibrary:'false'});
  await post('/Library/VirtualFolders?'+q,{LibraryOptions:{EnableRealtimeMonitor:false,EnableInternetProviders:false,MetadataFetchers:[],ImageFetchers:[],SaveLocalMetadata:false}},admin.token);
 }
 await post('/Library/Refresh',undefined,admin.token);
 const list=await wait('24 scanned movies',async()=>{const r=await req('/Items?Recursive=true&IncludeItemTypes=Movie&UserId='+admin.id,{token:admin.token});return r.data?.Items?.length===24?r.data.Items:null;},180000);
 const views=(await req('/Users/'+admin.id+'/Views',{token:admin.token})).data.Items;
 const a=views.find(v=>v.Name==='MF Fixture A'),b=views.find(v=>v.Name==='MF Fixture B');assert.ok(a&&b);
 admin.libraries=[compact(a.Id),compact(b.Id)];

 const genre='genre:'+JSON.stringify([['drama'],false,true,[],[]]);
 const custom='custom:'+'c'.repeat(32);
 const definition={key:custom,name:'MF Own',kinds:['movie'],status:'all',genres:{and:['drama'],or:[],not:[]},sort:'latest',ranges:{}};
 if(process.env.MF_LIVE_UPGRADE_ZIP){
  await require('./live-upgrade.cjs')({origin,username,password,server,admin,a,b,list,genre,custom,definition,req,post,wait,login,sync,verifyTitles,compact,limitedName,health});return;
 }
 // Compare both complete plugin builds before mutations and extra collection tests.
 // No community-rating migration or Clean-only endpoints in the reference arm.
 if(process.env.MF_LIVE_BENCHMARK_ONLY==='1'){
  const variant=process.env.MF_LIVE_VARIANT;assert.ok(['reference','clean'].includes(variant));
  await post('/MisioFlix/api/home/preferences',{action:'genre-layout',genres:['Drama'],order:[genre,custom],customCarousels:[definition]},admin.token);
  const prefs=(await req('/MisioFlix/api/home/preferences',{token:admin.token})).data;
  assert.deepEqual(prefs.genreOrder,[genre,custom]);assert.deepEqual(prefs.customCarousels,[definition]);
  let idle=0;await wait('benchmark library scan idle',async()=>{const tasks=(await req('/ScheduledTasks',{token:admin.token})).data;const scan=tasks.find(t=>t.Key==='RefreshLibrary'||t.Name==='Scan Media Library');assert.ok(scan);idle=scan.State==='Idle'?idle+1:0;return idle>=3;},60000);
  const prepared=await sync(admin,server,null,{fresh:true,label:'comparison-'+variant});verifyTitles(prepared.state,['A','B']);assert.equal(prepared.state.entries.size,24);
  // A prepared server is appropriate for browser-cold measurements, but not
  // for measuring the cost of a full projection. Exercise both separately.
  const diagnostic='/MisioFlix/api/diagnostics',samples=[];
  await post(diagnostic+'/enable?enabled=true',undefined,admin.token);
  try{
   for(let i=0;i<3;i++){
    const rebuilt=await sync(admin,server,prepared.state,{fullCheck:true,label:'comparison-full-build-'+variant});
    verifyTitles(rebuilt.state,['A','B']);assert.equal(rebuilt.state.revision,prepared.state.revision);
    samples.push(rebuilt.reply.seconds);
   }
   const diag=(await req(diagnostic,{token:admin.token})).data;
   const projection=diag.metrics.find(x=>x.operation==='unitedProjection');
   assert.ok(projection?.totalCount>=3,'forced full projections missing');
   console.log('MF_CLEAN_FULL_BUILD '+JSON.stringify({variant,samples,median:[...samples].sort((a,b)=>a-b)[1],projectionSeconds:projection.meanMs/1000,workCounts:diag.workCounts,fixtureRows:24}));
  }finally{await post(diagnostic+'/enable?enabled=false',undefined,admin.token);}
  // Full derived-cache reset on this isolated fixture, not merely a fresh browser.
  // Time the first authorized full response and the subsequent durability check separately.
  const coldSamples=[];
  for(let i=0;i<3;i++){
   const reset=await post('/MisioFlix/api/performance-cache/reset',undefined,admin.token);assert.equal(reset.data.cleared,true);
   await post(diagnostic+'/enable?enabled=true',undefined,admin.token);
   try{
    const first=await sync(admin,server,null,{startup:true,label:'comparison-empty-server-'+variant});
    verifyTitles(first.state,['A','B']);assert.equal(first.reply.data.mode,'full');assert.equal(first.state.entries.size,24);
    const confirmed=await sync(admin,server,first.state,{label:'comparison-confirm-durable-'+variant});
    assert.equal(confirmed.reply.data.diskPersisted,true);verifyTitles(confirmed.state,['A','B']);assert.equal(confirmed.state.revision,first.state.revision);
    const diag=(await req(diagnostic,{token:admin.token})).data;
    const metric=name=>diag.metrics.find(x=>x.operation===name);
    assert.ok(metric('unitedStartupNoSnapshot')?.totalCount>=1,'server cache was not empty');
    const deferred=metric('unitedSaveDeferred')?.totalCount??0;
    assert.equal(first.reply.data.diskPersisted,deferred===0,'incorrect first-response durability');
    coldSamples.push({response:first.reply.seconds,confirm:confirmed.reply.seconds,initiallyDurable:first.reply.data.diskPersisted,deferred,completed:metric('unitedSaveDeferredCompleted')?.totalCount??0});
   }finally{await post(diagnostic+'/enable?enabled=false',undefined,admin.token);}
  }
  console.log('MF_CLEAN_EMPTY_SERVER '+JSON.stringify({variant,samples:coldSamples,median:coldSamples.map(x=>x.response).sort((a,b)=>a-b)[1],fixtureRows:24}));
  await require('./live-home.cjs')({origin,username,password,server,admin,variant});return;
 }
 await post('/MisioFlix/api/home/preferences',{action:'genre-layout',genres:['Drama'],order:[genre,custom],customCarousels:[{...definition,sort:'community',ranges:{community_rating:[9,10]}}]},admin.token);
 const preferencesPath='/MisioFlix/api/home/preferences';
 const savedPreferences=await req(preferencesPath,{token:admin.token});
 assert.match(savedPreferences.cache,/no-store/);
 assert.deepEqual(savedPreferences.data.genreOrder,[genre,custom]);
 assert.deepEqual(savedPreferences.data.genres,['Drama']);
 assert.deepEqual(savedPreferences.data.customCarousels,[definition]);
 await req(preferencesPath,{accept:[401,403]});
 const initial=await sync(admin,server,null,{fresh:true,label:'ordinary-cache'});
 verifyTitles(initial.state,['A','B']);
 assert.equal(initial.reply.data.diskPersisted,true);
 const V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js');
 const u=U.create({getSession:()=>({server,profile:admin.id,session:'ci'}),transport:async()=>initial.reply.data});
 await u.open();
 for(const row of initial.state.entries.values()){
  assert.equal(Object.hasOwn(row.row,'community_rating'),false,'unused community rating in record');
  if(row.row.facts)assert.equal(Object.hasOwn(row.row.facts,'community_rating'),false,'unused community rating in facts');
 }
 const adapter=V.create(u);
 const shelf=(lib,limit)=>'/MisioFlix/api/home/shelf?libraryId='+compact(lib.Id)+'&mode=latest&startIndex=0&limit='+limit+'&unitedPage=true';
 const proposalCards=ids=>'/MisioFlix/api/home/recommendation-cards?ids='+ids.join(',');
 const genreIds=u.materialized(genre),customIds=u.materialized(custom,definition);
 assert.ok(genreIds?.length>=10&&customIds?.length>=10,'saved proposal members');
 const selectedGenre=genreIds.slice(0,10),selectedCustom=customIds.map(k=>u.get(k)).sort((a,b)=>String(b.date_added||'').localeCompare(String(a.date_added||''))||(a.id<b.id?-1:a.id>b.id?1:0)).slice(0,10).map(r=>r.id);
 for(const ids of [selectedGenre,selectedCustom]){
  const page=await req(proposalCards(ids),{token:admin.token});
  assert.deepEqual(page.data.map(x=>x.id),ids);
  for(const card of page.data){const expected=adapter.card(card.id);for(const field of Object.keys(expected))assert.deepEqual(card[field]??null,expected[field]??null,'proposal card '+field);}
 }
 await req(proposalCards(Array(26).fill(genreIds[0])),{token:admin.token,accept:[400]});
 await req(proposalCards(selectedGenre),{accept:[401,403]});
 await req('/MisioFlix/api/home/recommendation-cards?carouselKey='+encodeURIComponent(genre),{token:admin.token,accept:[400]});
 console.log('MF_CLEAN_LIVE_PROPOSALS '+JSON.stringify({genre:genreIds.length,custom:customIds.length,canonicalMembers:true,nativeCards:true}));
 const results=[];
 for(const lib of [a,b]){
  const expected=adapter.read('/home/shelf?libraryId='+compact(lib.Id)+'&mode=latest&startIndex=0&limit=10');
  const expanded=adapter.read('/home/shelf?libraryId='+compact(lib.Id)+'&mode=latest&startIndex=0&limit=25');
  assert.equal(expected.items.length,10);assert.equal(expanded.items.length,12);
  const first=await req(shelf(lib,10),{token:admin.token}),more=await req(shelf(lib,25),{token:admin.token});
  assert.deepEqual(first.data.items.map(x=>x.id),expected.items.map(x=>x.id));
  assert.deepEqual(more.data.items.map(x=>x.id),expanded.items.map(x=>x.id));
  for(let i=0;i<expected.items.length;i++){
   for(const k of Object.keys(expected.items[i]))assert.deepEqual(first.data.items[i][k]??null,expected.items[i][k]??null,'card field '+k);
  }
  assert.equal(first.data.hasMore,true);assert.equal(more.data.hasMore,false);
  assert.equal(first.data.nextStartIndex,10);assert.equal(more.data.nextStartIndex,12);
  assert.match(first.cache,/no-store/);
  results.push({first:first.seconds,expanded:more.seconds,bytes:first.bytes,rows:first.data.items.length});
 }
 await req(shelf({Id:'1'.repeat(32)},10),{token:admin.token,accept:[403,409]});
 await req(shelf(a,26),{token:admin.token,accept:[400]});
 await req(shelf(a,10),{accept:[401,403]});
 const other=(await post('/Users/New',{Name:limitedName,Password:password},admin.token)).data;
 const otherId=compact(other.Id);
 const current=(await req('/Users/'+otherId,{token:admin.token})).data;
 await post('/Users/'+otherId+'/Policy',{...current.Policy,EnableAllFolders:false,EnabledFolders:[a.Id],IsAdministrator:false},admin.token);
 const limited=await login(limitedName);
 const limitedState=await sync(limited,server,null,{fresh:true,label:'restricted'});
 verifyTitles(limitedState.state,['A'],['B']);
 // Check the actual preferences endpoint, not just the snapshot projection.
 const limitedPreferences=await req(preferencesPath,{token:limited.token});
 assert.match(limitedPreferences.cache,/no-store/);
 assert.ok(!(limitedPreferences.data.customCarousels||[]).some(x=>x.key===custom),'private custom carousel leaked');
 const pin='library:'+compact(a.Id);
 const pinned=await post(preferencesPath,{action:'pin',key:pin,pinned:true},limited.token);
 assert.ok(pinned.data.pins.includes(pin));
 assert.ok((await req(preferencesPath,{token:limited.token})).data.pins.includes(pin));
 assert.deepEqual((await req(preferencesPath,{token:admin.token})).data,savedPreferences.data,'private preferences changed another profile');
 await post(preferencesPath,{action:'pin',key:pin,pinned:false},limited.token);
 assert.deepEqual((await req(preferencesPath,{token:limited.token})).data.pins,limitedPreferences.data.pins);
 // Real scoped snapshots must be the same source for search, listing and cards.
 const limitedStore=U.create({getSession:()=>({server,profile:limited.id,session:'ci-limited-views'}),transport:async()=>limitedState.reply.data});
 await limitedStore.open();
 const limitedAdapter=V.create(limitedStore),aId=compact(a.Id),bId=compact(b.Id);
 const allSearch=adapter.catalog('search').items.filter(x=>x.type==='Movie');
 const privateSearch=limitedAdapter.catalog('search').items.filter(x=>x.type==='Movie');
 assert.equal(allSearch.length,24);assert.equal(privateSearch.length,12);
 assert.ok(privateSearch.every(x=>x.title.startsWith('MF Fixture A ')));
 assert.equal(limitedAdapter.catalog('search',bId).items.length,0);
 assert.equal(limitedAdapter.catalog('own',aId).items.length,12);
 assert.equal(limitedAdapter.catalog('own',bId).items.length,0);
 const permitted=privateSearch[0].id,forbidden=allSearch.find(x=>x.title.startsWith('MF Fixture B ')).id;
 assert.ok(limitedAdapter.card(permitted,aId));assert.equal(limitedAdapter.card(forbidden,aId),null);
 const cardPath=(scope,ids)=>'/MisioFlix/api/home/library-cards?libraryId='+scope+'&ids='+ids.join(',');
 const cards=await req(cardPath(aId,[permitted,forbidden]),{token:limited.token});
 assert.match(cards.cache,/no-store/);
 assert.deepEqual(cards.data.map(x=>compact(x.id)),[permitted]);
 await req(cardPath(bId,[forbidden]),{token:limited.token,accept:[403]});
 await req(cardPath(aId,[permitted]),{accept:[401,403]});
 console.log('MF_CLEAN_LIVE_FUNCTIONAL '+JSON.stringify({preferencesPersisted:true,preferencesIsolated:true,adminSearch:allSearch.length,restrictedSearch:privateSearch.length,scopedCards:true}));

 const denied=await req(shelf(b,10),{token:limited.token,accept:[403,409]});
 assert.ok(!denied.data?.items);
 await req(shelf(a,10),{token:limited.token,accept:[409]});
 const restrictedProposal=await req(proposalCards([permitted,forbidden]),{token:limited.token});assert.deepEqual(restrictedProposal.data.map(x=>compact(x.id)),[permitted]);
 console.log('MF_CLEAN_PROPOSAL_AUTH '+JSON.stringify({requested:2,returned:restrictedProposal.data.length,forbiddenDenied:true}));
 // Native ID lookups must not expose metadata even outside the United UI.
 const mixedIds=[permitted,forbidden].join(',');
 for(const endpoint of ['overlays','language-flags','local-watch?summaryOnly=true','local-watch?summaryOnly=false']){
  const path='/MisioFlix/api/'+endpoint+(endpoint.includes('?')?'&':'?')+'ids='+mixedIds;
  const reply=await req(path,{token:limited.token});
  assert.deepEqual(reply.data.map(x=>compact(x.id)),[permitted],endpoint+' native visibility');
 }
 const status=(await req('/MisioFlix/api/home/recommendation-watch-status?ids='+mixedIds,{token:limited.token})).data;
 assert.deepEqual(Object.keys(status).map(compact),[permitted]);
 await req('/MisioFlix/api/item/'+permitted+'/rating',{token:limited.token});
 await req('/MisioFlix/api/item/'+forbidden+'/rating',{token:limited.token,accept:[403]});
 await post('/MisioFlix/api/item/'+forbidden+'/rating',{rating:7},limited.token,[403]);
 await post('/MisioFlix/api/home/watchlist/'+forbidden,{planned:true},limited.token,[401,403]);
 await req('/MisioFlix/api/item/'+forbidden,{token:limited.token,accept:[401,403,404]});
 console.log('MF_CLEAN_NATIVE_VISIBILITY '+JSON.stringify({overlays:true,flags:true,localWatch:true,watchStatus:true,ratingRead:true,ratingWrite:true,watchlistWrite:true,details:true}));
 console.log('MF_CLEAN_LIVE_SHELF '+JSON.stringify({results,restrictedDenied:true,fullRows:initial.state.entries.size}));
 // Create collections only after ordinary movie pages were checked: their
 // existing collection badges deliberately require the normal fallback.
 const movieIds=list.slice(0,4).map(x=>x.Id);
 // Native collection creation triggers a scan. Do not write a second
 // collection while the first scan can still reconcile its directory.
 async function waitForCollectionScan(label){
  let idleObservations=0;
  await wait(label,async()=>{
   const tasks=(await req('/ScheduledTasks',{token:admin.token})).data;
   assert.ok(Array.isArray(tasks));
   const scan=tasks.find(t=>t.Key==='RefreshLibrary'||t.Name==='Scan Media Library');
   assert.ok(scan,'native library scan task missing');
   idleObservations=scan.State==='Idle'?idleObservations+1:0;
   return idleObservations>=3;
  },30000);
 }
 async function waitForCollections(count){
  await wait('native collections '+count,async()=>{
   const r=await req('/Items?Recursive=true&IncludeItemTypes=BoxSet&UserId='+admin.id,{token:admin.token});
   const names=r.data?.Items?.map(x=>x.Name).sort()||[];
   const expected=Array.from({length:count},(_,i)=>'MF Collection '+i);
   assert.deepEqual(names,expected,'native fixture collection names');
   return true;
  });
 }
 await waitForCollectionScan('initial library scan idle');
 for(let i=0;i<2;i++){
  const q=new URLSearchParams({Name:'MF Collection '+i,Ids:movieIds.slice(i*2,i*2+2).join(',')});
  await post('/Collections?'+q,undefined,admin.token);
  await waitForCollections(i+1);
  await waitForCollectionScan('collection '+i+' scan idle');
  await waitForCollections(i+1);
 }
 let withBoxes;
 for(let attempt=0;attempt<4;attempt++){
  try{withBoxes=await sync(admin,server,null,{fresh:true,label:'collections'});break;}
  catch(error){
   // A concurrent scan may invalidate a sync; never treat 503 as a pass.
   if(!error.message.includes('HTTP 503')||attempt===3)throw error;
   console.log('MF_LIVE_COLLECTION_SCAN_RETRY '+(attempt+1));await sleep(1500);
  }
 }
 assert.ok(withBoxes);
 const boxStore=U.create({getSession:()=>({server,profile:admin.id,session:'ci-box'}),transport:async()=>withBoxes.reply.data});
 await boxStore.open();
 const boxAdapter=V.create(boxStore),boxPath='/home/collections?mode=latest&startIndex=0&limit=10';
 const expectedBoxes=boxAdapter.read(boxPath);
 assert.equal(expectedBoxes.items.length,2);
 const boxPage=await req('/MisioFlix/api'+boxPath+'&unitedPage=true',{token:admin.token});
 assert.deepEqual(boxPage.data.items.map(x=>x.id),expectedBoxes.items.map(x=>x.id));
 assert.equal(boxPage.data.hasMore,false);assert.equal(boxPage.data.nextStartIndex,2);
 for(let i=0;i<expectedBoxes.items.length;i++)for(const k of Object.keys(expectedBoxes.items[i]))assert.deepEqual(boxPage.data.items[i][k]??null,expectedBoxes.items[i][k]??null,'collection field '+k);
 await req('/MisioFlix/api'+boxPath+'&unitedPage=true',{token:limited.token,accept:[409]});
 await req('/MisioFlix/api'+boxPath+'&unitedPage=true',{accept:[401,403]});
 console.log('MF_CLEAN_LIVE_COLLECTIONS '+JSON.stringify({seconds:boxPage.seconds,rows:boxPage.data.items.length,bytes:boxPage.bytes}));
 // Native resume and the watchlist are existing authenticated
 // endpoints. The 1-second movie fixture has no resumable playback.
 const nativeResume=await req('/MisioFlix/api/home/resume',{token:admin.token});
 assert.deepEqual(nativeResume.data,boxAdapter.read('/home/resume'));
 assert.match(nativeResume.cache,/no-store/);
 await req('/MisioFlix/api/home/resume',{accept:[401,403]});
 const plannedId=compact(list[5].Id);
 const edit=await post('/MisioFlix/api/home/watchlist/'+plannedId,{planned:true},admin.token);
 assert.equal(edit.data.planned,true);
 const watchlistPath='/MisioFlix/api/home/watchlist';
 const nativeList=await req(watchlistPath,{token:admin.token});
 assert.deepEqual(Object.keys(nativeList.data).map(compact),[plannedId]);assert.match(nativeList.cache,/no-store/);
 const otherList=await req(watchlistPath,{token:limited.token});assert.deepEqual(Object.keys(otherList.data),[]);
 await req(watchlistPath,{accept:[401,403]});
 await req(watchlistPath+'/ready',{token:admin.token,accept:[404,405]});
 const withPlan=await sync(admin,server,null,{fresh:true,label:'planned'});
 const planStore=U.create({getSession:()=>({server,profile:admin.id,session:'ci-plan'}),transport:async()=>withPlan.reply.data});await planStore.open();
 const actualPlan=V.create(planStore).read('/home/watchlist');
 assert.deepEqual(Object.keys(actualPlan),[plannedId]);assert.equal(Date.parse(actualPlan[plannedId]),Date.parse(Object.values(nativeList.data)[0]));
 console.log('MF_CLEAN_LIVE_STARTUP_PRIVATE '+JSON.stringify({resumeSeconds:nativeResume.seconds,resumeRows:nativeResume.data.items.length,watchlistSeconds:nativeList.seconds,plannedRows:Object.keys(actualPlan).length,isolated:true}));
 // Verify actual server deltas after a private change, not just a synthetic packet.
 const secondBefore=await sync(limited,server,null,{fresh:true,label:'private-before'});
 const changedId=compact(list[6].Id);
 const rating=await post('/MisioFlix/api/item/'+changedId+'/rating',{rating:8},admin.token);
 assert.equal(rating.data.rating,8);
 const changedPlan=await post('/MisioFlix/api/home/watchlist/'+plannedId,{planned:false},admin.token);
 assert.equal(changedPlan.data.planned,false);
 const delta=await sync(admin,server,withPlan.state,{label:'private-delta'});
 assert.equal(delta.reply.data.mode,'delta');assert.ok(delta.reply.data.changed.length>0&&delta.reply.data.changed.length<delta.state.entries.size);
 assert.equal(delta.state.entries.get(changedId).row.card.userRating,8);
 assert.equal(delta.state.entries.get(plannedId).row.plannedAt,undefined);
 const otherAfter=await sync(limited,server,secondBefore.state,{label:'private-other'});
 assert.equal(otherAfter.state.revision,secondBefore.state.revision,'private mutation affected another profile');
 const fresh=await sync(admin,server,null,{fresh:true,label:'private-full-reference'});
 assert.equal(fresh.state.revision,delta.state.revision,'delta differs from complete projection');
 console.log('MF_CLEAN_LIVE_DELTA '+JSON.stringify({rows:delta.state.entries.size,changed:delta.reply.data.changed.length,seconds:delta.reply.seconds,bytes:delta.reply.bytes,fullSeconds:fresh.reply.seconds,fullBytes:fresh.reply.bytes,otherUnchanged:true}));
 // Verify the actual diagnostic wire contract, then disable before measuring Home.
 const diagnostic='/MisioFlix/api/diagnostics';
 const disabled=await req(syncPath,{method:'POST',token:admin.token,body:{schemaVersion:1,revision:fresh.state.revision}});
 assert.equal(disabled.serverTiming,null,'timings enabled without opt-in');
 await post(diagnostic+'/enable?enabled=true',undefined,admin.token);
 try{
  const measured=await req(syncPath,{method:'POST',token:admin.token,body:{schemaVersion:1,revision:fresh.state.revision}});
  assert.match(measured.serverTiming,/mf-action;dur=\d/);assert.match(measured.serverTiming,/mf-auth;dur=\d/);assert.match(measured.serverTiming,/mf-sync;dur=\d/);
  const rebuilt=await sync(admin,server,fresh.state,{fullCheck:true,label:'projection-decoration-reuse'});
  verifyTitles(rebuilt.state,['A','B']);
  const diag=(await req(diagnostic,{token:admin.token})).data;
  assert.ok(diag.workCounts?.unitedProjectionDecorationHits>=48,'accepted native objects were not reused');
  assert.equal(diag.workCounts?.unitedProjectionDecorationReads,0,'unexpected duplicate native object lookup in fixture');
  for(const name of ['unitedProjectionSetup','unitedProjectionMedia','unitedProjectionShelves','unitedProjectionFacts','unitedProjectionWatch','unitedProjectionLocalWatch','unitedProjectionRows','unitedProjectionEvidence'])assert.ok(diag.metrics.some(x=>x.operation===name&&x.totalCount>0),name+' missing');
  console.log('MF_CLEAN_PROJECTION_REUSE '+JSON.stringify({hits:diag.workCounts.unitedProjectionDecorationHits,reads:diag.workCounts.unitedProjectionDecorationReads,rows:rebuilt.state.entries.size}));
  for(const name of ['unitedHttpAction','unitedHttpResult','unitedAuth','unitedSync'])assert.ok(diag.metrics.some(x=>x.operation===name&&x.totalCount>0),name+' missing');
  await req(diagnostic,{token:limited.token,accept:[401,403]});
  console.log('MF_CLEAN_DIAGNOSTICS_WIRE '+JSON.stringify({optIn:true,action:true,write:true,auth:true,sync:true,adminOnlyReport:true}));
 }finally{await post(diagnostic+'/enable?enabled=false',undefined,admin.token);}
 await require('./live-home.cjs')({origin,username,password,server,admin});
})().catch(error=>{console.error(error.stack||error.message);process.exit(1);});
