"use strict";
// This integration test uses a running Jellyfin, not a mock API. The only
// media and users belong to the temporary CI container. No real credentials.
const assert=require('node:assert/strict'),{execFileSync}=require('node:child_process'),crypto=require('node:crypto'),path=require('node:path');
const {chromium}=require('playwright');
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
 return {status:response.status,data,seconds:(performance.now()-at)/1000,bytes:Buffer.byteLength(text),encoding:response.headers.get('content-encoding'),cache:response.headers.get('cache-control')};
}
async function wait(label,fn,ms=120000){const end=Date.now()+ms;let last;while(Date.now()<end){try{const v=await fn();if(v)return v;}catch(e){last=e.message;}await sleep(1000);}throw Error(label+' timeout '+(last||''));}
const post=(route,body,token,accept)=>req(route,{method:'POST',body,token,accept});
async function login(name){const {data}=await post('/Users/AuthenticateByName',{Username:name,Pw:password});assert.ok(data.AccessToken&&data.User.Id);return {token:data.AccessToken,id:compact(data.User.Id)};}
const syncPath='/MisioFlix/api/catalog/united/sync',partialPath='/MisioFlix/api/catalog/united/partial';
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
async function liveWeb(user,label,context,first=false,early=false){
 const page=await context.newPage();const errors=[],syncs=[],network=[],syncRequests=[],partialRequests=[];
 let releaseSync=()=>{},heldSync=false,earlyMarks=null,gateTimer=null;
 if(early){
  // Hold real full-catalog requests, not the independent small reads.
  // A bounded emergency release keeps failures from hanging browser cleanup.
  const gate=new Promise(resolve=>{releaseSync=()=>{clearTimeout(gateTimer);resolve();};});
  gateTimer=setTimeout(releaseSync,20000);
  await page.route('**'+syncPath,async route=>{
   if(route.request().method()==='POST'){heldSync=true;await gate;}
   await route.continue();
  });
 }
 page.on('pageerror',e=>{const stack=String(e.stack||e).split('\n').slice(0,9).join('\n').replace(/https?:\/\/[^/\s]+/g,'[origin]').replace(/\?[^)\s]+/g,'');errors.push(stack.slice(0,1800));console.log('MF_LIVE_WEB_ERROR '+JSON.stringify({label,stack:stack.slice(0,1800)}));});
 page.on('response',r=>{const p=new URL(r.url()).pathname;if(p.endsWith(syncPath))syncs.push(r.status());if(p.includes('/MisioFlix/')||p.endsWith('/Users/Me')||p.endsWith('/System/Info/Public'))network.push({path:p,status:r.status()});});
 page.on('request',r=>{const p=new URL(r.url()).pathname;
  if(p===syncPath&&r.method()==='POST'){try{const b=r.postDataJSON();syncRequests.push({revision:typeof b.revision==='string'&&b.revision.length===64,startup:b.startup===true,fresh:b.fresh===true});}catch{syncRequests.push({invalid:true});}}
  if(p===partialPath&&r.method()==='POST'){try{const b=r.postDataJSON();partialRequests.push({kind:b.kind,revision:typeof b.revision==='string',ids:b.ids===null,key:b.key===null});}catch{partialRequests.push({invalid:true});}}
 });
 // Seed only Jellyfin's ordinary saved session using a real token issued
 // by AuthenticateByName. Do not stub the ApiClient, DOM or HTTP responses.
 await page.addInitScript(({first,origin,server,user})=>{
  if(location.origin!==origin)return;
  sessionStorage.setItem('mf-united-partial-preview-v1','1');
  if(first&&!localStorage.getItem('jellyfin_credentials'))localStorage.setItem('jellyfin_credentials',JSON.stringify({Servers:[{Id:server,Name:'MF CI',ManualAddress:origin,LocalAddress:origin,LastConnectionMode:2,manualAddressOnly:true,UserId:user.id,AccessToken:user.token,DateLastAccessed:Date.now()}]}));
 },{first,origin,server:user.server,user:{id:user.id,token:user.token}});
 await page.goto(origin+'/web/index.html#/home',{waitUntil:'domcontentloaded'});
 const diagnose=async()=>{const result=await page.evaluate(expected=>{const api=window.ApiClient||window.ConnectionManager?.getApiClient?.();return {route:location.hash.split('?')[0],scripts:[...document.querySelectorAll('script[data-misioflix]')].map(e=>e.getAttribute('data-misioflix')),stats:window.MisioFlixUnitedStats?.()??null,api:!!api,authenticated:String(api?.getCurrentUserId?.()||'').replace(/-/g,'').toLowerCase()===expected,root:!!document.querySelector('#mf-home-0412'),cards:document.querySelectorAll('.mf-home-card').length,loginFields:document.querySelectorAll('input[type=password]').length,locale:navigator.language,lang:document.documentElement.lang,sections:[...document.querySelectorAll('#mf-home-0412 section')].slice(0,15).map(e=>({class:e.className,title:e.querySelector('h2,h3')?.textContent?.slice(0,80),cards:e.querySelectorAll('.mf-home-card').length,text:e.textContent?.trim().slice(0,160)}))};},user.id);console.log('MF_LIVE_WEB_DIAGNOSTIC '+JSON.stringify({label,...result,network,errors:errors.map(e=>e.replace(/[A-Za-z0-9_-]{24,}/g,'[redacted]'))}));return result;};
 try{
  if(early){
   const proposal=page.locator('#mf-home-recommendations [data-mf-partial-proposal] .mf-home-card').first();
   await proposal.waitFor({state:'visible',timeout:10000});
   const card=await page.evaluate(()=>({seconds:performance.now()/1000,ready:window.MisioFlixUnitedStats?.().ready===true}));
   assert.equal(card.ready,false,'preview card waited for full catalog');
   await proposal.scrollIntoViewIfNeeded();
   await page.waitForFunction(()=>[...document.querySelectorAll('#mf-home-recommendations [data-mf-partial-proposal] img.mf-home-cover')].some(i=>i.complete&&i.naturalWidth>0),null,{timeout:10000});
   const poster=await page.evaluate(()=>({seconds:performance.now()/1000,ready:window.MisioFlixUnitedStats?.().ready===true}));
   assert.equal(poster.ready,false,'preview poster waited for full catalog');
   assert.equal(syncs.length,0,'full catalog returned before preview');
   assert.ok(network.some(n=>n.path===partialPath&&n.status===200));
   earlyMarks={card:card.seconds,poster:poster.seconds,heldSync,ready:poster.ready};
   console.log('MF_LIVE_EARLY_RAIL '+JSON.stringify(earlyMarks));
   releaseSync();
  }
  await page.waitForFunction(()=>window.MisioFlixUnitedStats?.().ready&&document.querySelector('#mf-home-0412'),null,{timeout:45000});
  const readyAt=await page.evaluate(()=>performance.now()/1000);
  const state=await diagnose();
  assert.ok(state.scripts.includes('home')&&state.authenticated&&state.stats.rows===24);
  assert.equal(state.locale,'pl-PL');
  // Explicitly configured real Drama rail, not a fictional DOM or mock API.
  const proposal=page.locator('#mf-home-recommendations .mf-home-card').first();
  await proposal.waitFor({state:'visible',timeout:45000});
  const firstCard=await page.evaluate(()=>performance.now()/1000);
  await proposal.scrollIntoViewIfNeeded();
  await page.waitForFunction(()=>[...document.querySelectorAll('#mf-home-recommendations img.mf-home-cover')].some(i=>i.complete&&i.naturalWidth>0),null,{timeout:30000});
  const firstPoster=await page.evaluate(()=>performance.now()/1000);
  const proposalCards=await page.locator('#mf-home-recommendations .mf-home-card').count();
  assert.ok(proposalCards>=1);
  // Exercise native UI switch and both libraries separately.
  await page.locator('.mf-home-content-mode-toggle').click();
  const libraryMarks=[];
  for(const lib of user.libraries){
   const section=page.locator('#mf-home-rows [data-mf-library="'+lib+'"]');
   await section.waitFor({state:'visible',timeout:20000});await section.scrollIntoViewIfNeeded();
   const card=section.locator('.mf-home-card').first();await card.waitFor({state:'visible',timeout:30000});await card.scrollIntoViewIfNeeded();
   await page.waitForFunction(id=>[...document.querySelectorAll('#mf-home-rows [data-mf-library="'+id+'"] img.mf-home-cover')].some(i=>i.complete&&i.naturalWidth>0),lib,{timeout:30000});
   libraryMarks.push(await section.locator('.mf-home-card').count());
  }
  assert.ok(libraryMarks.every(n=>n>0));assert.ok(syncs.length&&syncs.every(s=>s===200));
  assert.ok(syncRequests.length&&!syncRequests.some(x=>x.invalid));
  if(first)assert.equal(syncRequests[0].revision,false);
  else assert.equal(syncRequests[0].revision,true,'reload must validate a persisted revision, not silently download a new full catalog');
  assert.equal(errors.length,0,'unexpected browser exception');
  console.log('MF_LIVE_WEB '+JSON.stringify({label,readyAt,firstCard,firstPoster,proposalCards,libraryCards:libraryMarks,stats:await page.evaluate(()=>window.MisioFlixUnitedStats()),syncs,syncRequests}));
 }catch(e){
  if(early){
   // Compare the actual browser client header format against the direct
   // CI client after a refused browser start. Never log the token.
   try{
    const browserAuth='MediaBrowser Client="MisioFlix", Device="Jellyfin Web", DeviceId="misioflix-home", Version="0.4.29", Token="'+user.token+'"';
    const body={kind:'startup',revision:null,ids:null,key:null};
    const direct=await req(partialPath,{method:'POST',token:user.token,body,accept:[200,409],headers:{Authorization:browserAuth}});
    const observed=await req('/MisioFlix/api/home/preferences',{token:user.token});
    const metadata=direct.data?.metadataJson?JSON.parse(direct.data.metadataJson):null;
    const V=require('../../src/Jellyfin.Plugin.MisioFlix/Web/united-views.js');
    const plans=metadata?V.partialProposalPlans({kind:'startup',previewOnly:true,reconciliationPending:true,metadata},observed.data):[];
    console.log('MF_LIVE_EARLY_REFUSAL '+JSON.stringify({partialRequests,browserHeaderReplay:direct.status,plans:plans.length,
      prefs:{genres:observed.data?.genres?.length??null,order:observed.data?.genreOrder?.length??null},
      stored:{genres:metadata?.carouselRules?.genres?.length??null,order:metadata?.carouselRules?.genreOrder?.length??null}}));
   }catch(error){console.log('MF_LIVE_EARLY_REFUSAL '+JSON.stringify({partialRequests,replayFailed:true}));}
  }
  releaseSync();await diagnose();throw e;
 }finally{releaseSync();}
 // Flush real IndexedDB writes before reloading the document.
 // A native UI transition or source notice may abort the current flight.
 // Retry ONLY a superseded AbortError, never a storage failure, and still
 // require flushDurable=true. Reload must use the persisted revision below.
 for(let attempt=0;;attempt++){
  try{
   await page.evaluate(async()=>{if(typeof window.MisioFlixSyncUnitedNow!=='function'||!await window.MisioFlixSyncUnitedNow())throw Error('durable sync failed');});
   break;
  }catch(e){if(attempt>=3||!String(e).includes('AbortError'))throw e;await sleep(250*(attempt+1));}
 }
 await page.close();
}
// An unresolved Promise alone cannot keep Node alive. Require a completed
// scenario and keep a referenced deadline while native fetches are pending.
let scenarioComplete=false;
const scenarioDeadline=setTimeout(()=>{console.error('MF_LIVE scenario deadline exceeded');process.exit(1);},600000);
process.on('beforeExit',()=>{if(!scenarioComplete){console.error('MF_LIVE scenario exited before completion');process.exitCode=1;}});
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
 // Read only the disposable database, never synthesize an owned event.
 function ownedAudit(profile){
  return JSON.parse(execFileSync('sudo',['python3','-c',[
   'import glob, json, sqlite3, sys',
   'files=glob.glob(sys.argv[1]+"/config/**/united-database-v1/misioflix-united.db",recursive=True)',
   'assert len(files)==1',
   'with sqlite3.connect("file:"+files[0]+"?mode=ro",uri=True) as db:',
   ' state=db.execute("SELECT serial,head,cursor,gap,gap_reason,prepared FROM united_engine_state WHERE server=? AND scope=?",(sys.argv[2],sys.argv[3])).fetchone()',
   ' events=list(db.execute("SELECT sequence,domain,root,source_id FROM united_change_log WHERE server=? AND scope=? AND domain IN (3,4,8) ORDER BY sequence",(sys.argv[2],sys.argv[3])))',
   ' sources=list(db.execute("SELECT domain,record_key,json FROM source_records WHERE owner=? AND domain IN (\'watch-history\',\'watchlist\',\'home-preferences\') ORDER BY domain,record_key",(sys.argv[3],)))',
   ' print(json.dumps({"state":state,"events":events,"sources":sources}))'
  ].join('\n'),process.env.MF_LIVE_WORK,server,profile],{encoding:'utf8'}));
 }
 const source=(audit,domain,key='state')=>{const r=audit.sources.find(r=>r[0]===domain&&r[1]===key);return r?JSON.parse(r[2]):null;};
 const pref=await post('/MisioFlix/api/home/preferences',{action:'genres',genres:['Drama']},admin.token);
 assert.deepEqual(pref.data.genres,['Drama']);
 const prefFirst=ownedAudit(admin.id);
 assert.deepEqual(source(prefFirst,'home-preferences').Genres,['Drama']);
 assert.ok(prefFirst.state&&prefFirst.state[3]===1&&prefFirst.state[4]===4&&prefFirst.state[5]===0,'preferences did not atomically invalidate own scope');
 await post('/MisioFlix/api/home/preferences',{action:'genres',genres:['Drama']},admin.token);
 const prefRepeat=ownedAudit(admin.id);
 assert.deepEqual(prefRepeat,prefFirst,'unchanged preferences wrote a new event or gap');
 const other=(await post('/Users/New',{Name:limitedName,Password:password},admin.token)).data;
 const otherId=compact(other.Id);
 const current=(await req('/Users/'+otherId,{token:admin.token})).data;
 await post('/Users/'+otherId+'/Policy',{...current.Policy,EnableAllFolders:false,EnabledFolders:[a.Id],IsAdministrator:false},admin.token);
 const limited=await login(limitedName);
 assert.equal(limited.id,otherId);
 const denied=await req(syncPath,{method:'POST',body:{schemaVersion:1},accept:[401,403]});assert.ok(!denied.data?.changed);
 // Initial full read, proof-only read and user-specific access.
 const initial=await sync(admin,server,null,{startup:true,acceptGzip:true,label:'initial'});
 assert.equal(initial.reply.data.mode,'full');verifyTitles(initial.state,['A','B']);
 const unchanged=await sync(admin,server,initial.state,{label:'unchanged'});
 assert.equal(unchanged.reply.data.mode,'unchanged');
 const limitedState=await sync(limited,server,null,{label:'limited'});verifyTitles(limitedState.state,['A'],['B']);
 const hidden=list.find(i=>i.Name.startsWith('MF Fixture B '));assert.ok(hidden);
 const slice=await post(partialPath,{kind:'slice',revision:limitedState.state.revision,ids:[compact(hidden.Id)]},limited.token,[403,409]);
 assert.ok(!slice.data?.rows?.length,'restricted slice leaked');
 // Prepare durable snapshots before checking the experimental ranked route.
 // The watcher configuration tick may install roots after the native scan.
 // A stale receipt must be refused; retry a NEW complete preparation, never
 // accept a partially staged batch. Keep structural failures fatal.
 async function prepareStable(label,requireWatchers=false){
  const deadline=Date.now()+90000;
  for(;;){
   const r=await post('/MisioFlix/api/catalog/united/prepare?refresh=false',undefined,admin.token);
   const v=r.data, w=v?.checkpointReadiness?.nfoWatchers;
   if(v?.complete&&(!requireWatchers||w?.allCovered===true))return r;
   const sharedTransient=typeof v?.sharedFamilyError==='string'&&/:(shared-family-stale-receipt|shared-family-superseded|private-consumption-superseded|private-dependency-superseded|shared-external-superseded|shared-observation-unavailable|shared-observation-changed|shared-external-changed|final-external-changed|final-external-configuration-changed|final-external-language-changed|nfo-recheck-changed|profile-set-changed|native-resume-recheck-superseded|private-source-superseded|final-native-family-changed|final-native-listing-changed|final-access-policy-changed|final-preparation-superseded|native-metadata-superseded)$/.test(v.sharedFamilyError);
   const profileErrors=(v?.results||[]).filter(x=>x.error).map(x=>x.error);
   const profileTransient=profileErrors.length>0&&profileErrors.every(x=>/:(private-generation|access-generation|source-generation|native-policy|external-observation-changed|preparation-receipt-superseded|preparation-observation-superseded|preparation-observation-unavailable|preparation-owned-source-changed|preparation-mal-archive-changed|preparation-mal-link-changed)$/.test(x));
   const coveragePending=v?.complete&&requireWatchers&&w?.allCovered!==true;
   assert.ok((sharedTransient&&!profileErrors.length)||profileTransient||coveragePending,JSON.stringify(v));
   assert.ok(Date.now()<deadline,label+' did not stabilize: '+JSON.stringify(v));
   console.log('MF_LIVE_PREP_RETRY '+JSON.stringify({label,sharedFamilyError:v?.sharedFamilyError,profileErrors,coveragePending}));
   await sleep(1000);
  }
 }
 const prepared=await prepareStable('initial',true);
 assert.ok(prepared.data?.complete,JSON.stringify(prepared.data));
 // Inspect the real derived index transaction; no source checkpoint or
 // authorization anchor may be created by this staging step.
 function stagedAudit(){
  return JSON.parse(execFileSync('sudo',['python3','-c',[
   'import glob,json,sqlite3,sys,hashlib',
   'files=glob.glob(sys.argv[1]+"/config/**/united-database-v1/misioflix-united.db",recursive=True)',
   'assert len(files)==1',
   'out=[]',
   'with sqlite3.connect("file:"+files[0]+"?mode=ro",uri=True) as db:',
   ' for p,rev,n in db.execute("SELECT profile,revision,row_count FROM profiles WHERE server=? ORDER BY profile",(sys.argv[2],)):',
   '  args=(sys.argv[2],p)',
   '  ids={r[0] for r in db.execute("SELECT item FROM profile_items WHERE server=? AND profile=?",args)}',
   '  blocks=list(db.execute("SELECT ids FROM united_view_id_block WHERE server=? AND profile=? ORDER BY block_no",args))',
   '  packed="".join(r[0] for r in blocks)',
   '  assert len(packed)==32*n and {packed[i:i+32] for i in range(0,len(packed),32)}==ids',
   '  views=db.execute("SELECT count(*) FROM profile_carousel_views WHERE server=? AND profile=?",args).fetchone()[0]',
   '  receipts=db.execute("SELECT count(*) FROM united_view_read_hash WHERE server=? AND profile=?",args).fetchone()[0]',
   '  assert views==receipts and views>0',
   '  stamp=db.execute("SELECT revision FROM united_view_read_state WHERE server=? AND profile=?",args).fetchone()',
   '  start=db.execute("SELECT revision,payload FROM united_startup_read WHERE server=? AND profile=?",args).fetchone()',
   '  assert stamp==(rev,) and start[0]==rev and json.loads(start[1])["profile"]==p',
   '  ranks=list(db.execute("SELECT revision,ids FROM united_view_latest WHERE server=? AND profile=?",args))',
   '  assert all(r[0]==rev and len(r[1])%32==0 and set(r[1][i:i+32] for i in range(0,len(r[1]),32))<=ids for r in ranks)',
   '  state=db.execute("SELECT prepared,gap FROM united_engine_state WHERE server=? AND scope=?",args).fetchone()',
   '  assert state==(0,1)',
   '  checkpoints=db.execute("SELECT count(*) FROM united_source_checkpoint WHERE server=? AND scope=?",args).fetchone()[0]',
   '  assert checkpoints==0',
   '  receipt=db.execute("SELECT revision,payload,payload_hash FROM united_preparation_receipt WHERE server=? AND profile=?",args).fetchone()',
   '  assert receipt and receipt[0]==rev and hashlib.sha256(receipt[1].encode()).hexdigest()==receipt[2]',
   '  evidence=json.loads(receipt[1])',
   '  assert evidence["Version"]==1 and evidence["Rows"]==n and evidence["Revision"]==rev',
   '  assert evidence["Scope"]["Profile"].replace("-","")==p and evidence["Scope"]["Server"].replace("-","")==sys.argv[2]',
   '  assert [x["Kind"] for x in evidence["Sources"]]==list(range(1,12)) and all(len(x["Fingerprint"])==64 for x in evidence["Sources"])',
   '  proof=evidence["Consumption"]',
   '  assert proof["ProjectedPlans"]<=proof["WatchlistEntries"] and proof["LinkedMalRecords"]==0 and not proof["HistoricalMalUsed"]',
   '  assert proof["MalInputFingerprint"] is None',
   '  hp=proof["HistoryPreferences"]',
   '  assert hp["HistoryRecords"]==0 and hp["PlaybackRoots"]==0 and hp["ProjectedHistory"]==0',
   '  stored=db.execute("SELECT json FROM source_records WHERE domain=\'home-preferences\' AND owner=? AND record_key=\'state\'",(p,)).fetchone()',
   '  assert hp["PreferenceRecords"]==int(stored is not None)',
   '  for key,scope in [("Private",p),("Shared","0"*32)]:',
   '   journal=db.execute("SELECT generation,serial,head,cursor,gap,gap_reason,prepared,shared_generation FROM united_engine_state WHERE server=? AND scope=?",(sys.argv[2],scope)).fetchone()',
   '   saved=evidence["Journal"][key]',
   '   assert tuple(saved[k] for k in ["Generation","Serial","Head","Cursor","Gap","GapReason","Prepared","SharedGeneration"])==journal',
   '  out.append({"profile":p,"rows":n,"views":views,"ranked":len(ranks),"blocks":len(blocks),"checkpoints":checkpoints,"sourceReceipts":len(evidence["Sources"])})',
   'print(json.dumps(out))'
  ].join('\n'),process.env.MF_LIVE_WORK,server],{encoding:'utf8'}));
 }
 const staged=stagedAudit();
 assert.equal(staged.length,2);
 assert.equal(staged.find(x=>x.profile===admin.id).rows,24);
 assert.equal(staged.find(x=>x.profile===limited.id).rows,12);
 console.log('MF_LIVE_STAGED '+JSON.stringify(staged.map(({profile,...rest})=>rest)));
 assert.equal(prepared.data.sharedFamily.movies,24);
 assert.equal(prepared.data.sharedFamily.profiles,2);
 assert.equal(prepared.data.sharedFamily.projectedNativeRows,36);
 assert.equal(prepared.data.sharedFamily.unsupportedProjectedRows,0);
 assert.equal(prepared.data.sharedFamily.unprojectedRoots,0);
 assert.deepEqual(prepared.data.checkpointReadiness.nativeProjection,{profiles:2,rows:36,nativeMedia:36,folders:0,collections:0,cards:36,nativeCards:36,animeCards:0});
 assert.deepEqual(prepared.data.checkpointReadiness.collectionProjection,{profiles:2,roots:36,collections:0,edges:0,unprojectedEdges:0,countReads:0,badges:0,zeroCounts:0});
 assert.deepEqual(prepared.data.checkpointReadiness.recommendationProjection,{profiles:2,roots:36,durableSummaries:0,noHistory:36,legacyFallbacks:0,resuming:0});
 assert.deepEqual(prepared.data.checkpointReadiness.viewingProjection,{profiles:2,rows:36,withViewingHistory:0,withSearchHistory:0,malMappings:0,malComparisons:0,unknownComparisons:0,unprojectedMappings:0,resumeOverrides:0,historicalArchiveProfiles:0});
 assert.deepEqual(prepared.data.checkpointReadiness.privateProjection,{profiles:2,watchlistEntries:0,projectedPlans:0,linkedMalRecords:0,historicalMalProfiles:0});
 assert.deepEqual(prepared.data.checkpointReadiness.historyPreferencesProjection,{profiles:2,historyRecords:0,playbackRoots:0,projectedHistory:0,preferenceRecords:1,supportedCarousels:0,unsupportedCarousels:0});
 const start=await post(partialPath,{kind:'startup'},admin.token,[200,409]);
 let partialReady=false,stagedPreviewReady=false;
 if(start.status===200){
  assert.equal(start.data.profile,admin.id);
  if(start.data.previewOnly){
   assert.equal(start.data.reconciliationPending,true);assert.equal(start.data.resumeDeferred,true);
   assert.deepEqual(start.data.rows,[]);assert.ok(!Object.hasOwn(JSON.parse(start.data.metadataJson),'resumeItems'));
  }else assert.equal(start.data.reconciliationPending,false);
  const latest=await post(partialPath,{kind:'latest',revision:start.data.revision,key:'library:'+compact(a.Id),limit:10},admin.token);
  assert.equal(latest.data.rows.length,10);
  assert.ok(latest.data.rows.every(r=>JSON.parse(r.json).title.startsWith('MF Fixture A ')));
  assert.equal(!!latest.data.previewOnly,!!start.data.previewOnly);
  assert.equal(latest.data.reconciliationPending,start.data.reconciliationPending);
  partialReady=!start.data.previewOnly;stagedPreviewReady=!!start.data.previewOnly;
  if(stagedPreviewReady){
   const afterPreview=stagedAudit();assert.ok(afterPreview.every(x=>x.checkpoints===0));
   await post(partialPath,{kind:'slice',revision:start.data.revision,ids:[latest.data.rows[0].id]},admin.token,[409]);
   await post(partialPath,{kind:'latest',revision:start.data.revision,key:'library:'+compact(a.Id),limit:10},limited.token,[409]);
   const genre='genre:'+JSON.stringify([['drama'],false,true,[],[]]),seed='1234567890abcdef1234567890abcdef';
   const query={kind:'random',revision:start.data.revision,key:genre,seed,limit:10};
   const proposal=await post(partialPath,query,admin.token);
   assert.equal(proposal.data.previewOnly,true);assert.equal(proposal.data.rows.length,10);
   const expanded=await post(partialPath,{...query,limit:25},admin.token);
   assert.equal(expanded.data.rows.length,24);
   assert.deepEqual(expanded.data.rows.slice(0,10),proposal.data.rows);
   const expected=list.map(x=>compact(x.Id)).sort((a,b)=>crypto.createHash('sha256').update(seed+':'+a).digest('hex').localeCompare(crypto.createHash('sha256').update(seed+':'+b).digest('hex')));
   assert.deepEqual(expanded.data.rows.map(r=>r.id),expected);
   await post(partialPath,{...query,includeMalFrames:true},admin.token,[409]);
   await post(partialPath,query,limited.token,[409]);
   await post(partialPath,{...query,key:'genre:'+JSON.stringify([['not configured'],false,true,[],[]])},admin.token,[409]);
   console.log('MF_LIVE_PROPOSAL_PREVIEW '+JSON.stringify({random:proposal.seconds,expanded:expanded.seconds,rows:expanded.data.rows.length}));
  }
  console.log('MF_LIVE_PARTIAL '+JSON.stringify({startup:start.seconds,latest:latest.seconds,count:latest.data.rows.length,stagedPreviewReady,authoritative:partialReady}));
 }else{
  assert.ok(!start.data?.rows&&!start.data?.metadataJson,'409 exposed a private fragment');
  // Do not synthesize checkpoints or write a v2 seal from a v1 snapshot.
  // Read only the disposable CI database to prove that the experimental
  // producer is not wired; an unexplained refusal still fails this test.
  const audit=JSON.parse(execFileSync('sudo',['python3','-c',[
    'import glob, json, sqlite3, sys',
    'files=glob.glob(sys.argv[1]+"/config/**/united-database-v1/*.db",recursive=True)+glob.glob(sys.argv[1]+"/config/**/united-database-v1/*.sqlite*",recursive=True)',
    'out=[]',
    'for p in files:',
    ' if p.endswith(("-wal","-shm")): continue',
    ' with sqlite3.connect("file:"+p+"?mode=ro",uri=True) as db:',
    '  tables={r[0] for r in db.execute("SELECT name FROM sqlite_master WHERE type=\'table\'")}',
    '  if "profiles" not in tables: continue',
    '  anchors=db.execute("SELECT count(*) FROM united_read_anchor").fetchone()[0] if "united_read_anchor" in tables else 0',
    '  profiles=db.execute("SELECT count(*) FROM profiles").fetchone()[0]',
    '  states=list(db.execute("SELECT scope,head,cursor,gap,prepared,generation,gap_reason FROM united_engine_state")) if "united_engine_state" in tables else []',
    '  out.append({"profiles":profiles,"anchors":anchors,"engineStateTable":"united_engine_state" in tables,"states":len(states),"allUnprepared":bool(states) and all(r[3]==1 and r[4]==0 for r in states),"generations":[r[5] for r in states],"gapReasons":[r[6] for r in states]})',
    'print(json.dumps(out))'
  ].join('\n'),process.env.MF_LIVE_WORK],{encoding:'utf8'}));
  assert.ok(audit.some(x=>x.profiles>=2&&x.anchors===0&&x.engineStateTable&&x.allUnprepared),'expected native ingress with unprepared scopes, not a fabricated seal');
  console.log('MF_LIVE_PARTIAL_UNAVAILABLE '+JSON.stringify({status:start.status,reason:'derived indices staged; authoritative checkpoints and v2 read anchor not established',audit}));
  const fallback=await sync(admin,server,null,{startup:true,acceptGzip:true,label:'safe-full-fallback'});
  verifyTitles(fallback.state,['A','B']);
 }
 assert.ok(stagedPreviewReady||partialReady,'real prepared catalogue must support bounded live-authorized startup and first library page');
 // Observe the actual durable native ingress, never insert a synthetic event.
 function journal(id){
  return JSON.parse(execFileSync('sudo',['python3','-c',[
   'import glob, json, sqlite3, sys',
   'files=glob.glob(sys.argv[1]+"/config/**/united-database-v1/misioflix-united.db",recursive=True)',
   'assert len(files)==1',
   'with sqlite3.connect("file:"+files[0]+"?mode=ro",uri=True) as db:',
   ' events=list(db.execute("SELECT scope,sequence,kind,source_id FROM united_change_log WHERE server=? AND domain=2 AND root=? ORDER BY scope,sequence",(sys.argv[2],sys.argv[3])))',
   ' states=list(db.execute("SELECT scope,gap,prepared FROM united_engine_state WHERE server=?",(sys.argv[2],)))',
   ' shared=db.execute("SELECT count(*) FROM united_change_log WHERE server=? AND scope=? AND domain=1",(sys.argv[2],"0"*32)).fetchone()[0]',
   ' print(json.dumps({"events":events,"states":states,"shared":shared}))'
  ].join('\n'),process.env.MF_LIVE_WORK,server,id],{encoding:'utf8'}));
 }
 // Native user-data mutation; verify the exact changed row and the other user's unchanged history.
 const item=list.find(i=>i.Name.startsWith('MF Fixture A '));const id=compact(item.Id);
 await post('/Users/'+admin.id+'/PlayedItems/'+id,undefined,admin.token);
 const changed=await wait('played update',async()=>{const next=await sync(admin,server,unchanged.state,{fresh:true,label:'played'});return next.state.entries.get(id)?.row.watch_status==='watched'?next:null;},60000);
 const beforeRestart=await wait('durable native journal',async()=>{
  const j=journal(id);return j.events.some(e=>e[0]===admin.id&&e[2]===3&&e[3]===id)?j:null;
 },10000);
 assert.ok(beforeRestart.shared>0,'library scan must record real shared metadata events');
 assert.ok(beforeRestart.events.every(e=>e[0]===admin.id),'private event crossed profile boundary');
 assert.ok(beforeRestart.states.every(e=>e[1]===1&&e[2]===0),'unreconciled ingress must not mark scope prepared');
 console.log('MF_LIVE_JOURNAL '+JSON.stringify({nativeEvents:beforeRestart.events.length,sharedEvents:beforeRestart.shared,privateScopeOnly:true,unprepared:true}));
 assert.notEqual(changed.state.revision,unchanged.state.revision);
 assert.equal(changed.reply.data.mode,'delta');assert.deepEqual(changed.reply.data.changed.map(r=>r.id),[id]);
 const otherAfter=await sync(limited,server,limitedState.state,{label:'limited-after-play'});
 assert.equal(otherAfter.state.entries.get(id)?.row.watch_status,limitedState.state.entries.get(id)?.row.watch_status);assert.equal(otherAfter.reply.data.mode,'unchanged');
 // Restart the actual server without deleting its config or SQLite storage.
 execFileSync('docker',['restart','mf-united-live'],{stdio:'ignore'});
 await wait('Jellyfin restart',async()=>{const r=await req('/MisioFlix/api/health',{token:admin.token});return r.data?.enabled;});
 const restart=await sync(admin,server,changed.state,{label:'after-server-restart'});
 verifyTitles(restart.state,['A','B']);assert.equal(restart.state.entries.get(id)?.row.watch_status,'watched');
 // Verify the ordinary save and restart without administrative preparation.
 if(stagedPreviewReady){
  const recovered=await post(partialPath,{kind:'startup'},admin.token);
  assert.equal(recovered.data.previewOnly,true);assert.equal(recovered.data.revision,restart.state.revision);
  const page=await post(partialPath,{kind:'latest',revision:recovered.data.revision,key:'library:'+compact(a.Id),limit:10},admin.token);
  assert.equal(page.data.previewOnly,true);assert.equal(page.data.rows.length,10);
  assert.ok(page.data.rows.every(r=>JSON.parse(r.json).title.startsWith('MF Fixture A ')));
  const expanded=await post(partialPath,{kind:'latest',revision:recovered.data.revision,key:'library:'+compact(a.Id),limit:25},admin.token);
  assert.equal(expanded.data.rows.length,12);
  assert.deepEqual(expanded.data.rows.slice(0,10),page.data.rows);
  const otherPage=await post(partialPath,{kind:'latest',revision:recovered.data.revision,key:'library:'+compact(b.Id),limit:10},admin.token);
  assert.ok(otherPage.data.rows.every(r=>JSON.parse(r.json).title.startsWith('MF Fixture B ')));
  assert.equal(otherPage.data.rows.length,10);
  await post(partialPath,{kind:'latest',revision:recovered.data.revision,key:'library:'+('1'.repeat(32)),limit:10},admin.token,[409]);
  console.log('MF_LIVE_NORMAL_CACHE_PREVIEW '+JSON.stringify({startup:recovered.seconds,latest:page.seconds,count:page.data.rows.length}));
 }
 const historySaved=ownedAudit(admin.id),limitedOwned=ownedAudit(limited.id);
 // Verify private history survives the same server restart as native data.
 assert.ok(historySaved.events.some(e=>e[1]===3&&e[2]===id&&e[3]===id),'no durable history event');
 const title=source(historySaved,'watch-history',id);
 assert.ok(title?.Changes?.some(c=>c.Action==='manual-watched'),'manual history not persisted');
 assert.ok(!source(limitedOwned,'watch-history',id)&&!limitedOwned.events.some(e=>e[1]===3&&e[2]===id),'history crossed profile boundary');
 const watchPath='/MisioFlix/api/home/watchlist/'+id;
 const added=await post(watchPath,{planned:true},admin.token);
 assert.equal(added.data.planned,true);
 const watchAdded=ownedAudit(admin.id);
 assert.ok(source(watchAdded,'watchlist')?.Entries&&Object.keys(source(watchAdded,'watchlist').Entries).some(k=>compact(k)===id));
 const watchEvents=a=>a.events.filter(e=>e[1]===4&&e[2]===id&&e[3]===id);
 assert.equal(watchEvents(watchAdded).length,watchEvents(historySaved).length+1,'watchlist add event');
 await post(watchPath,{planned:true},admin.token);
 assert.deepEqual(ownedAudit(admin.id),watchAdded,'unchanged watchlist added event');
 const removed=await post(watchPath,{planned:false},admin.token);
 assert.equal(removed.data.planned,false);
 const watchRemoved=ownedAudit(admin.id),savedWatch=source(watchRemoved,'watchlist');
 assert.ok(!Object.keys(savedWatch.Entries).some(k=>compact(k)===id)&&savedWatch.Dismissed.some(k=>compact(k)===id));
 assert.equal(watchEvents(watchRemoved).length,watchEvents(watchAdded).length+1,'watchlist removal event');
 assert.deepEqual(ownedAudit(limited.id),limitedOwned,'private source mutation touched other profile');
 console.log('MF_LIVE_OWNED '+JSON.stringify({history:historySaved.events.filter(e=>e[1]===3).length,watchlist:watchEvents(watchRemoved).length,preferencesGap:true,unchangedNoWrite:true,privateScopeOnly:true,historyAfterRestart:true}));
 const afterRestart=journal(id);
 assert.ok(beforeRestart.events.every(e=>afterRestart.events.some(x=>JSON.stringify(x)===JSON.stringify(e))),'restart lost native journal events');
 assert.ok(afterRestart.states.every(e=>e[1]===1&&e[2]===0),'restart must preserve continuity gap');
 console.log('MF_LIVE_JOURNAL_RESTART '+JSON.stringify({retainedNativeEvents:afterRestart.events.length,gap:true}));
 // Actual file notification from a configured isolated watcher root.
 const sharedProfile='0'.repeat(32);
 function nfoDelivery(kind,classification=null){
  return Number(execFileSync('sudo',['python3','-c',[
   'import glob,sqlite3,sys',
   'files=glob.glob(sys.argv[1]+"/config/**/united-database-v1/misioflix-united.db",recursive=True)',
   'with sqlite3.connect("file:"+files[0]+"?mode=ro",uri=True) as db:',
   ' row=db.execute("SELECT deliveries FROM united_nfo_delivery WHERE server=? AND kind=?",(sys.argv[2],int(sys.argv[3]))).fetchone() if db.execute("SELECT count(*) FROM sqlite_master WHERE name=\'united_nfo_delivery\'").fetchone()[0] else None',
   ' if sys.argv[4]: row=db.execute("SELECT deliveries FROM united_nfo_delivery_evidence WHERE server=? AND kind=? AND class=?",(sys.argv[2],int(sys.argv[3]),int(sys.argv[4]))).fetchone() if db.execute("SELECT count(*) FROM sqlite_master WHERE name=?",("united_nfo_delivery_evidence",)).fetchone()[0] else None',
   ' print(row[0] if row else 0)'
  ].join('\n'),process.env.MF_LIVE_WORK,server,String(kind),classification===null?'':String(classification)],{encoding:'utf8'}));
 }
 const beforeNfo=ownedAudit(sharedProfile).state;
 const createdBefore=nfoDelivery(2),unmappedBefore=nfoDelivery(2,1);
 const nfoDir=path.join(process.env.MF_LIVE_WORK,'media','nfo-watch');
 const nfoPath=path.join(nfoDir,'coverage.nfo');
 require('node:fs').writeFileSync(nfoPath,'<movie><title>Coverage fixture</title></movie>');
 const nfoAfter=await wait('NFO durable shared gap',async()=>{const x=ownedAudit(sharedProfile).state;return x&&x[0]>beforeNfo[0]&&x[3]===1&&x[4]===4&&nfoDelivery(2)>createdBefore&&nfoDelivery(2,1)>unmappedBefore?x:null;},15000);
 const renamedBefore=nfoDelivery(4),boundaryBefore=nfoDelivery(4,3);
 require('node:fs').renameSync(nfoPath,path.join(nfoDir,'coverage.txt'));
 await wait('NFO rename out of extension',async()=>{const x=ownedAudit(sharedProfile).state;return x&&x[0]>nfoAfter[0]&&x[3]===1&&nfoDelivery(4)>renamedBefore&&nfoDelivery(4,3)>boundaryBefore?x:null;},15000);
 const beforeLang=ownedAudit(sharedProfile).state;
 await post('/MisioFlix/api/language-flags/refresh',undefined,admin.token);
 const afterLang=ownedAudit(sharedProfile).state;
 assert.ok(afterLang[0]>beforeLang[0]&&afterLang[3]===1,'language index must invalidate shared scope');
 console.log('MF_LIVE_EXTERNAL '+JSON.stringify({nfo:true,rename:true,durableDelivery:true,language:true,sharedGap:true}));
 // This is a prepared-server / cold-device test, not a cold server build.
 // The preceding language refresh invalidates the previously saved metadata.
 // Restore it through the ordinary cache write, never the administrative
 // preparation endpoint and never a fabricated SQLite row.
 const invalidatedPreview=await post(partialPath,{kind:'startup'},admin.token,[200,409]);
 const browserCache=await sync(admin,server,null,{fresh:true,startup:true,acceptGzip:true,label:'prepare-browser-cache'});
 verifyTitles(browserCache.state,['A','B']);
 const preparedStartup=await post(partialPath,{kind:'startup'},admin.token);
 assert.equal(preparedStartup.data.previewOnly,true);
 assert.equal(preparedStartup.data.revision,browserCache.state.revision);
 const genre='genre:'+JSON.stringify([['drama'],false,true,[],[]]);
 const preparedPage=await post(partialPath,{kind:'random',revision:preparedStartup.data.revision,key:genre,seed:'1234567890abcdef1234567890abcdef',limit:10},admin.token);
 assert.equal(preparedPage.data.rows.length,10);
 console.log('MF_LIVE_MOBILE_PRECONDITION '+JSON.stringify({before:invalidatedPreview.status,after:preparedStartup.status,rows:preparedPage.data.rows.length}));
 const browser=await chromium.launch({headless:true});
 try{
  const mobile=await browser.newContext({viewport:{width:390,height:844},locale:'pl-PL',deviceScaleFactor:1,isMobile:true,hasTouch:true});
  try{await liveWeb(admin,'native-mobile-early',mobile,true,true);}finally{await mobile.close();}
  const context=await browser.newContext({viewport:{width:800,height:900},locale:'pl-PL'});
  try{
   await liveWeb(admin,'native-first',context,true);
   // Same context preserves Jellyfin credentials, browser cache and IndexedDB.
   await liveWeb(admin,'native-reload',context,false);
  }finally{await context.close();}
 }finally{await browser.close();}
 // Inject a disposable SQLite journal failure, not a fake HTTP response.
 // The owned source transaction must roll back and the experimental
 // reader must stay unavailable. Test after the ordinary web scenarios.
 function faultTrigger(create){
  execFileSync('sudo',['python3','-c',[
   'import glob,sqlite3,sys',
   'files=glob.glob(sys.argv[1]+"/config/**/united-database-v1/misioflix-united.db",recursive=True)',
   'assert len(files)==1',
   'with sqlite3.connect(files[0],timeout=10) as db:',
   ' db.execute("CREATE TRIGGER mf_ci_owned_fault BEFORE INSERT ON united_change_log WHEN NEW.domain=4 BEGIN SELECT RAISE(ABORT,\'CI atomic source failure\'); END" if sys.argv[2]=="1" else "DROP TRIGGER IF EXISTS mf_ci_owned_fault")'
  ].join('\n'),process.env.MF_LIVE_WORK,create?'1':'0'],{stdio:'ignore'});
 }
 const preFault=ownedAudit(admin.id);
 try{
  faultTrigger(true);
  await post(watchPath,{planned:true},admin.token,[503]);
  const failed=ownedAudit(admin.id);
  assert.deepEqual(failed.sources,preFault.sources,'journal failure committed owned source');
  assert.deepEqual(failed.events,preFault.events,'journal failure committed an event');
  assert.equal(failed.state[3],1);
  const refused=await post(partialPath,{kind:'startup'},admin.token,[409]);
  assert.ok(!refused.data?.rows&&!refused.data?.metadataJson);
  console.log('MF_LIVE_OWNED_ROLLBACK '+JSON.stringify({http:503,sourceUnchanged:true,journalUnchanged:true,partialBlocked:true}));
 }finally{faultTrigger(false);}
 execFileSync('docker',['restart','mf-united-live'],{stdio:'ignore'});
 await wait('Jellyfin restart after journal fault',async()=>{const r=await req('/MisioFlix/api/health',{token:admin.token});return r.data?.enabled;});
 const restored=await post(watchPath,{planned:true},admin.token);
 assert.equal(restored.data.planned,true);
 const recovered=ownedAudit(admin.id);
 assert.equal(watchEvents(recovered).length,watchEvents(preFault).length+1);
 assert.ok(Object.keys(source(recovered,'watchlist').Entries).some(k=>compact(k)===id));
 console.log('MF_LIVE_OWNED_RECOVERY '+JSON.stringify({retry:true,oneEvent:true}));
 // Add an actual series only now, so the existing 24-movie scenarios remain
 // unchanged. The limited profile must not observe episodes in this library.
 const tvQuery=new URLSearchParams({name:'MF Fixture C',collectionType:'tvshows',paths:'/media/C',refreshLibrary:'false'});
 await post('/Library/VirtualFolders?'+tvQuery,{LibraryOptions:{EnableRealtimeMonitor:false,EnableInternetProviders:false,MetadataFetchers:[],ImageFetchers:[],SaveLocalMetadata:false}},admin.token);
 await post('/Library/Refresh',undefined,admin.token);
 const episodes=await wait('two scanned episodes',async()=>{const r=await req('/Items?Recursive=true&IncludeItemTypes=Episode&UserId='+admin.id,{token:admin.token});return r.data?.Items?.length===2?r.data.Items:null;},180000);
 const limitedEpisodes=await req('/Items?Recursive=true&IncludeItemTypes=Episode&UserId='+limited.id,{token:limited.token});assert.equal(limitedEpisodes.data.Items.length,0);
 await post('/Users/'+admin.id+'/PlayedItems/'+compact(episodes[0].Id),undefined,admin.token);
 // Metadata scan and playback notifications can still be draining; retry
 // incomplete preparation in this isolated integration fixture, never
 // treat a partial report as success.
 const familyPrepared=await wait('verified native family preparation',async()=>{
   const r=await post('/MisioFlix/api/catalog/united/prepare?refresh=false',undefined,admin.token);
   return r.data?.complete&&r.data.checkpointReadiness?.nfoWatchers?.outside===0?r.data:null;
 },60000);
 const familyAdmin=familyPrepared.nativeFamilies.find(x=>compact(x.profile)===admin.id),familyLimited=familyPrepared.nativeFamilies.find(x=>compact(x.profile)===limited.id);
 assert.equal(familyAdmin.episodes,2);assert.equal(familyLimited.episodes,0);
 assert.equal(familyAdmin.collectionRoots,25);assert.equal(familyLimited.collectionRoots,12);
 console.log('MF_LIVE_NATIVE_FAMILIES '+JSON.stringify({adminEpisodes:familyAdmin.episodes,limitedEpisodes:familyLimited.episodes,adminRoots:familyAdmin.collectionRoots,limitedRoots:familyLimited.collectionRoots}));
 const globalFamily=familyPrepared.sharedFamily;
 assert.equal(globalFamily.movies,24);assert.equal(globalFamily.series,1);assert.equal(globalFamily.seasons,1);assert.equal(globalFamily.episodes,2);
 assert.equal(globalFamily.profiles,2);assert.equal(globalFamily.unsupportedProjectedRows,0);
 const map=JSON.parse(execFileSync('sudo',['python3','-c',[
   'import glob,json,sqlite3,sys',
   'files=glob.glob(sys.argv[1]+"/config/**/united-database-v1/misioflix-united.db",recursive=True)',
   'assert len(files)==1',
   'with sqlite3.connect("file:"+files[0]+"?mode=ro",uri=True) as db:',
   ' rows=list(db.execute("SELECT source_id,kind,root_id,season_id FROM united_preparation_family_map WHERE server=?",(sys.argv[2],)))',
   ' assert len(rows)==28',
   ' byid={r[0]:r for r in rows}',
   ' assert all(byid[r[2]][1]==2 and byid[r[3]][1]==3 and byid[r[3]][2]==r[2] for r in rows if r[1]==4)',
   ' assert db.execute("SELECT count(*) FROM united_dependency WHERE server=?",(sys.argv[2],)).fetchone()[0]==0',
   ' assert db.execute("SELECT count(*) FROM united_source_checkpoint WHERE server=?",(sys.argv[2],)).fetchone()[0]==0',
   ' print(json.dumps({"nodes":len(rows),"episodeIds":[r[0] for r in rows if r[1]==4]}))'
 ].join('\n'),process.env.MF_LIVE_WORK,server],{encoding:'utf8'}));
 assert.deepEqual(map.episodeIds.sort(),episodes.map(x=>compact(x.Id)).sort());
 console.log('MF_LIVE_SHARED_FAMILY '+JSON.stringify({...globalFamily,nodes:map.nodes}));
 const deps=familyPrepared.privateDependencies;
 const adminDeps=deps.find(x=>compact(x.profile)===admin.id),limitedDeps=deps.find(x=>compact(x.profile)===limited.id);
 assert.ok(adminDeps.history>=1&&adminDeps.watchlist>=1);
 assert.equal(limitedDeps.history,0);assert.equal(limitedDeps.watchlist,0);
 assert.equal(adminDeps.mal,0);assert.equal(limitedDeps.mal,0);
 const privateAudit=JSON.parse(execFileSync('sudo',['python3','-c',[
   'import glob,json,sqlite3,sys',
   'files=glob.glob(sys.argv[1]+"/config/**/united-database-v1/misioflix-united.db",recursive=True)',
   'assert len(files)==1',
   'with sqlite3.connect("file:"+files[0]+"?mode=ro",uri=True) as db:',
   ' out=[]',
   ' for profile,revision,n in db.execute("SELECT profile,revision,edge_count FROM united_preparation_dependency_state WHERE server=?",(sys.argv[2],)):',
   '  args=(sys.argv[2],profile)',
   '  edges=list(db.execute("SELECT kind,source_id,root_id FROM united_preparation_dependency_map WHERE server=? AND profile=?",args))',
   '  assert len(edges)==n and db.execute("SELECT revision FROM united_preparation_receipt WHERE server=? AND profile=?",args).fetchone()==(revision,)',
   '  receipt=json.loads(db.execute("SELECT payload FROM united_preparation_receipt WHERE server=? AND profile=?",args).fetchone()[0])["Consumption"]',
   '  stored=db.execute("SELECT json FROM source_records WHERE domain=\'watchlist\' AND owner=? AND record_key=\'state\'",(profile,)).fetchone()',
   '  planned={k.replace("-",""):v for k,v in json.loads(stored[0])["Entries"].items()} if stored else {}',
   '  rows=list(db.execute("SELECT item,personal_json FROM profile_items WHERE server=? AND profile=?",args))',
   '  projected={item:json.loads(raw)["plannedAt"] for item,raw in rows if "plannedAt" in json.loads(raw)}',
   '  assert projected=={item:planned[item] for item,_ in rows if item in planned}',
   '  assert receipt["WatchlistEntries"]==len(planned) and receipt["ProjectedPlans"]==len(projected)',
   '  out.append({"profile":profile,"edges":edges,"consumption":receipt})',
   ' assert db.execute("SELECT count(*) FROM united_dependency WHERE server=?",(sys.argv[2],)).fetchone()[0]==0',
   ' print(json.dumps(out))'
 ].join('\n'),process.env.MF_LIVE_WORK,server],{encoding:'utf8'}));
 assert.equal(privateAudit.length,2);
 const adminEdges=privateAudit.find(x=>x.profile===admin.id).edges,limitedEdges=privateAudit.find(x=>x.profile===limited.id).edges;
 assert.ok(adminEdges.some(e=>e[0]===1&&e[1]===id&&e[2]===id));
 assert.ok(adminEdges.some(e=>e[0]===2&&e[1]===id&&e[2]===id));
 assert.ok(!limitedEdges.some(e=>e[1]===id));
 const adminConsumption=privateAudit.find(x=>x.profile===admin.id).consumption;
 const limitedConsumption=privateAudit.find(x=>x.profile===limited.id).consumption;
 assert.equal(adminConsumption.WatchlistEntries,1);assert.equal(adminConsumption.ProjectedPlans,1);
 assert.equal(limitedConsumption.WatchlistEntries,0);assert.equal(limitedConsumption.ProjectedPlans,0);
 assert.equal(adminConsumption.LinkedMalRecords,0);assert.equal(limitedConsumption.LinkedMalRecords,0);
 const adminHP=adminConsumption.HistoryPreferences,limitedHP=limitedConsumption.HistoryPreferences;
 assert.ok(adminHP.HistoryRecords>=1);assert.equal(adminHP.PlaybackRoots,0);assert.equal(adminHP.ProjectedHistory,0);
 assert.equal(adminHP.PreferenceRecords,1);
 assert.deepEqual(limitedHP,{HistoryRecords:0,PlaybackRoots:0,ProjectedHistory:0,PreferenceRecords:0,SupportedCarousels:0,UnsupportedCarousels:0});
 console.log('MF_LIVE_HISTORY_PREFERENCES '+JSON.stringify({admin:adminHP,limited:limitedHP,manualNotPlayback:true}));
 assert.deepEqual(familyPrepared.checkpointReadiness.privateProjection,{profiles:2,watchlistEntries:1,projectedPlans:1,linkedMalRecords:0,historicalMalProfiles:0});
 console.log('MF_LIVE_PRIVATE_CONSUMPTION '+JSON.stringify({admin:adminConsumption,limited:limitedConsumption,authoritative:false}));
 console.log('MF_LIVE_PRIVATE_DEPENDENCIES '+JSON.stringify({admin:{...adminDeps,profile:undefined},limited:{...limitedDeps,profile:undefined}}));
 const externalMap=familyPrepared.sharedExternal;
 assert.ok(externalMap.nfoPresent>=27&&externalMap.nfoCandidates>externalMap.nfoPresent);
 assert.equal(externalMap.languageRecords,24);assert.equal(externalMap.languageEdges,28);
 const externalAudit=JSON.parse(execFileSync('sudo',['python3','-c',[
   'import glob,json,sqlite3,sys',
   'files=glob.glob(sys.argv[1]+"/config/**/united-database-v1/misioflix-united.db",recursive=True)',
   'assert len(files)==1',
   'with sqlite3.connect("file:"+files[0]+"?mode=ro",uri=True) as db:',
   ' args=(sys.argv[2],)',
   ' state=db.execute("SELECT family_hash,edge_count FROM united_preparation_external_state WHERE server=?",args).fetchone()',
   ' assert state[0]==db.execute("SELECT fingerprint FROM united_preparation_family_state WHERE server=?",args).fetchone()[0]',
   ' edges=list(db.execute("SELECT kind,source_key,root_id,content_hash FROM united_preparation_external_map WHERE server=?",args))',
   ' assert len(edges)==state[1] and all(len(e[1])==(64 if e[0]==1 else 32) for e in edges)',
   ' assert all(e[3] is None or len(e[3])==64 for e in edges)',
   ' assert any(e[0]==1 and e[3] is None for e in edges)',
   ' assert all(e[2]=="0"*32 or db.execute("SELECT 1 FROM united_preparation_family_map WHERE server=? AND source_id=? AND kind IN (1,2)",(sys.argv[2],e[2])).fetchone() for e in edges)',
   ' print(json.dumps({"nfoEdges":sum(e[0]==1 for e in edges),"languageEdges":sum(e[0]==2 for e in edges),"missingLanguage":sum(e[0]==2 and e[3] is None for e in edges)}))'
 ].join('\n'),process.env.MF_LIVE_WORK,server],{encoding:'utf8'}));
 assert.equal(externalAudit.nfoEdges,externalMap.nfoEdges);assert.equal(externalAudit.languageEdges,28);assert.equal(externalAudit.missingLanguage,4);
 console.log('MF_LIVE_SHARED_EXTERNAL '+JSON.stringify({...externalMap,missingLanguage:externalAudit.missingLanguage}));
 const folderAudit=JSON.parse(execFileSync('sudo',['python3','-c',[
   'import glob,json,sqlite3,sys',
   'files=glob.glob(sys.argv[1]+"/config/**/united-database-v1/misioflix-united.db",recursive=True)',
   'assert len(files)==1',
   'with sqlite3.connect("file:"+files[0]+"?mode=ro",uri=True) as db:',
   ' args=(sys.argv[2],)',
   ' rows=list(db.execute("SELECT profile,folder_id,tv_key,movie_key,media_type FROM united_preparation_folder_nfo WHERE server=?",args))',
   ' keys=set()',
   ' for profile,folder,tv,movie,kind in rows:',
   '  assert len(profile)==32 and len(folder)==32 and len(tv)==64 and len(movie)==64 and tv!=movie',
   '  assert db.execute("SELECT 1 FROM united_preparation_receipt WHERE server=? AND profile=?",(sys.argv[2],profile)).fetchone()',
   '  tvRows=list(db.execute("SELECT content_hash FROM united_preparation_external_map WHERE server=? AND kind=1 AND source_key=?",(sys.argv[2],tv)))',
   '  movieRows=list(db.execute("SELECT content_hash FROM united_preparation_external_map WHERE server=? AND kind=1 AND source_key=?",(sys.argv[2],movie)))',
   '  assert tvRows and movieRows',
   '  assert kind==("Series" if any(r[0] is not None for r in tvRows) else "Movie" if any(r[0] is not None for r in movieRows) else "")',
   '  keys.update((tv,movie))',
   ' unresolved={r[0] for r in db.execute("SELECT source_key FROM united_preparation_external_map WHERE server=? AND kind=1 AND root_id=?", (sys.argv[2],"0"*32))}',
   ' print(json.dumps({"checks":len(rows),"sources":len(keys),"unmapped":len(unresolved),"unexplainedAtLeast":len(unresolved-keys),"negative":sum(r[4]=="" for r in rows),"profiles":len({r[0] for r in rows})}))'
 ].join('\n'),process.env.MF_LIVE_WORK,server],{encoding:'utf8'}));
 assert.equal(folderAudit.checks,externalMap.folderChecks);assert.equal(folderAudit.sources,externalMap.folderSources);
 assert.equal(folderAudit.unmapped,externalMap.unmappedNfo);assert.ok(externalMap.unattributedNfo>=folderAudit.unexplainedAtLeast);
 assert.ok(folderAudit.checks>0&&folderAudit.negative>0,'Expected actual negative folder classifier observations');
 console.log('MF_LIVE_FOLDER_NFO '+JSON.stringify({...folderAudit,unattributed:externalMap.unattributedNfo}));
 const readiness=familyPrepared.checkpointReadiness,watches=readiness.nfoWatchers;
 const sharedConsumption=readiness.sharedMetadataConsumption;
 assert.equal(sharedConsumption.profiles,globalFamily.profiles);
 assert.equal(sharedConsumption.nativeRecords,readiness.nativeProjection.nativeMedia);
 assert.equal(sharedConsumption.commonRows,readiness.nativeProjection.rows);
 assert.equal(sharedConsumption.rechecked,true);
 assert.deepEqual(sharedConsumption.fields,['Name','Overview','Genres','ProductionYear','DateCreated','RunTimeTicks','CommunityRating']);
 assert.equal(sharedConsumption.listingProfiles,globalFamily.profiles);
 assert.ok(sharedConsumption.listingFields.includes('ImageTags.Primary (presence)')&&sharedConsumption.listingFields.includes('ServerId'));
 assert.ok(!readiness.blockers.includes('shared-metadata-consumption-coverage'));
 console.log('MF_LIVE_SHARED_METADATA_CONSUMPTION '+JSON.stringify(sharedConsumption));
 assert.equal(readiness.authoritative,false);assert.equal(readiness.nfoContentRechecked,true);
 assert.equal(readiness.finalExternalRecheck.rechecked,true);
 assert.equal(readiness.finalExternalRecheck.nfoCandidates,readiness.nfoWatchers.candidates);
 assert.ok(Number.isInteger(readiness.finalExternalRecheck.languageRecords));
 console.log('MF_LIVE_FINAL_EXTERNAL_RECHECK '+JSON.stringify(readiness.finalExternalRecheck));
 assert.equal(watches.registrationCurrent,true);assert.equal(watches.candidates,externalMap.nfoCandidates);
 assert.equal(watches.outside,0);assert.equal(watches.covered+watches.uncertainPaths,watches.candidates);
 assert.ok(watches.roots>=4,'native A/B/C libraries plus configured watcher root');
 assert.ok(readiness.blockers.includes('source-consumption-proof')&&!readiness.blockers.includes('shared-metadata-coverage'));
 assert.ok(!readiness.blockers.includes('resume-output-consumption')&&!readiness.blockers.includes('pending-mal-output-consumption'));
 assert.ok(readiness.blockers.includes('nfo-event-delivery')&&readiness.blockers.includes('authoritative-publication-not-integrated'));
 console.log('MF_LIVE_OUTPUT_SOURCE_COVERAGE '+JSON.stringify({profiles:globalFamily.profiles,resume:true,pending:true,remaining:readiness.blockers}));
  assert.ok(!readiness.blockers.includes('resume-header-consumption')&&!readiness.blockers.includes('pending-mal-header-consumption'));
  assert.equal(readiness.pendingMalOutput.profiles,globalFamily.profiles);assert.equal(readiness.pendingMalOutput.connectedProfiles,0);assert.equal(readiness.pendingMalOutput.candidateCoverageProfiles,globalFamily.profiles);
  assert.equal(readiness.pendingMalOutput.recheckedProfiles,globalFamily.profiles);assert.equal(readiness.pendingMalOutput.rechecked,true);
  console.log('MF_LIVE_PENDING_MAL_RECHECK '+JSON.stringify(readiness.pendingMalOutput));
 assert.equal(readiness.resumeHistory.profiles,globalFamily.profiles);
 assert.equal(readiness.resumeHistory.historyRecords,readiness.historyPreferencesProjection.historyRecords);
 assert.ok(!readiness.blockers.includes('resume-history-coverage'));
 assert.deepEqual(readiness.resumeVisibility,{profiles:2,hiddenRoots:0,removedRoots:0,rechecked:true});
 assert.ok(!readiness.blockers.includes('resume-visibility-coverage'));
 const privateRecheck=readiness.privateSourceRecheck;
 assert.equal(privateRecheck.profiles,globalFamily.profiles);assert.equal(privateRecheck.domains,4*globalFamily.profiles);
 assert.equal(privateRecheck.historyRecords,readiness.historyPreferencesProjection.historyRecords);
 assert.equal(privateRecheck.preferenceRecords,readiness.historyPreferencesProjection.preferenceRecords);
 assert.equal(privateRecheck.linkedMalRecords,0);assert.equal(privateRecheck.connectedProfiles,0);
 assert.equal(privateRecheck.rechecked,true);
 console.log('MF_LIVE_PRIVATE_SOURCE_RECHECK '+JSON.stringify(privateRecheck));
 const nativeRecheck=readiness.nativeResumeRecheck;
 assert.equal(nativeRecheck.profiles,globalFamily.profiles);assert.equal(nativeRecheck.rechecked,true);
 for(const key of ['resumeRows','fallbackRows','nextUpRows','historyCandidates','historyAuthorized'])
    assert.equal(nativeRecheck[key],familyPrepared.nativeResume.reduce((n,x)=>n+x[key],0));
 assert.ok(!readiness.blockers.includes('native-resume-recheck-coverage'));
 assert.equal(readiness.resumeOutput.rechecked,true);
 assert.equal(readiness.resumeOutput.profiles,globalFamily.profiles);
 console.log('MF_LIVE_RESUME_OUTPUT_REPLAY '+JSON.stringify(readiness.resumeOutput));
 console.log('MF_LIVE_NATIVE_RESUME_RECHECK '+JSON.stringify(nativeRecheck));
  assert.ok(familyPrepared.nativeResume.every(x=>x.replayVerified===true));
 const coverage=readiness.coverage;
 assert.ok(coverage);
 assert.deepEqual({profiles:coverage.profiles,receiptProfiles:coverage.receiptProfiles,projectionProfiles:coverage.projectionProfiles,privateProfiles:coverage.privateProfiles,rows:coverage.rows,sourceDigests:coverage.sourceDigests,crossChecked:coverage.crossChecked},
   {profiles:2,receiptProfiles:2,projectionProfiles:2,privateProfiles:2,rows:38,sourceDigests:22,crossChecked:true});
 assert.deepEqual(coverage.blockers,readiness.blockers);
 const finalAudit=readiness.finalAudit;
 assert.ok(finalAudit&&finalAudit.authoritative===false);
 assert.equal(finalAudit.profiles,globalFamily.profiles);assert.equal(finalAudit.familyNodes,map.nodes);
 assert.equal(finalAudit.metadataRecords,map.nodes);
 assert.equal(finalAudit.externalEdges,externalMap.nfoEdges+externalMap.languageEdges);
 assert.equal(finalAudit.folderChecks,externalMap.folderChecks);
 assert.equal(finalAudit.privateEdges,deps.reduce((n,d)=>n+d.history+d.watchlist+d.mal+d.collections,0));
 assert.equal(finalAudit.blockers,readiness.blockers.length);assert.match(finalAudit.fingerprint,/^[0-9a-f]{64}$/);
 assert.equal(finalAudit.projectionSeals,globalFamily.profiles);assert.equal(finalAudit.candidateSeals,globalFamily.profiles+1);
 const finalStored=JSON.parse(execFileSync('sudo',['python3','-c',[
   'import glob,json,sqlite3,sys,hashlib',
   'files=glob.glob(sys.argv[1]+"/config/**/united-database-v1/misioflix-united.db",recursive=True)',
   'with sqlite3.connect("file:"+files[0]+"?mode=ro",uri=True) as db:',
   ' row=db.execute("SELECT payload,payload_hash FROM united_preparation_final_audit WHERE server=?",(sys.argv[2],)).fetchone()',
   ' assert row and hashlib.sha256(row[0].encode()).hexdigest()==row[1]',
   ' payload=json.loads(row[0])',
   ' assert payload["Version"]==3 and not payload["Authoritative"] and len(payload["StagedContentHash"])==64',
   ' assert len(payload["Candidates"])==len(payload["Profiles"])+1',
   ' assert all(len(c["Fingerprint"])==64 for c in payload["Candidates"])',
   ' for p in payload["Profiles"]:',
   '  assert len(p["ProjectionHash"])==64',
   '  args=(sys.argv[2],p["Profile"].replace("-",""))',
   '  receipt=db.execute("SELECT revision,payload_hash FROM united_preparation_receipt WHERE server=? AND profile=?",args).fetchone()',
   '  assert receipt==(p["Revision"],p["ReceiptHash"])',
   '  dep=db.execute("SELECT fingerprint FROM united_preparation_dependency_state WHERE server=? AND profile=?",args).fetchone()',
   '  assert dep==(p["DependencyHash"],)',
   ' assert db.execute("SELECT count(*) FROM united_source_checkpoint WHERE server=?",(sys.argv[2],)).fetchone()[0]==0',
   ' print(json.dumps({"fingerprint":row[1],"profiles":len(payload["Profiles"]),"blockers":payload["Coverage"]["Blockers"]}))'
 ].join('\n'),process.env.MF_LIVE_WORK,server],{encoding:'utf8'}));
 assert.deepEqual(finalStored,{fingerprint:finalAudit.fingerprint,profiles:globalFamily.profiles,blockers:readiness.blockers});
 console.log('MF_LIVE_FINAL_PREPARATION '+JSON.stringify(finalAudit));
 assert.equal(readiness.nativeListingRecheck.profiles,2);
 assert.equal(readiness.nativeListingRecheck.rechecked,true);
 assert.ok(readiness.nativeListingRecheck.fullPages>0&&readiness.nativeListingRecheck.lightPages>0,
   'fresh independent replay must exercise both native transport shapes');
 console.log('MF_LIVE_NATIVE_LISTING_RECHECK '+JSON.stringify(readiness.nativeListingRecheck));
 assert.deepEqual(readiness.nativeFamilyRecheck,{profiles:2,rechecked:true});
 console.log('MF_LIVE_NATIVE_FAMILY_RECHECK '+JSON.stringify(readiness.nativeFamilyRecheck));
 assert.deepEqual(readiness.accessPolicyRecheck,{profiles:2,rechecked:true});
 console.log('MF_LIVE_ACCESS_POLICY_RECHECK '+JSON.stringify(readiness.accessPolicyRecheck));
 assert.deepEqual(readiness.publicationBaseline,{captured:true,profiles:2,authoritative:false});
 assert.deepEqual(readiness.publicationSourceRecheck,{profiles:2,candidateScopes:3,localDomainObservations:8,
   manifestCurrent:true,candidatesMatched:true,publicationAllowed:false,fingerprint:finalAudit.fingerprint});
 console.log('MF_LIVE_PUBLICATION_SOURCE_RECHECK '+JSON.stringify(readiness.publicationSourceRecheck));
 const ownedProducer=readiness.ownedPublication;
 assert.equal(ownedProducer.profiles,2);assert.equal(ownedProducer.domains,6);
 assert.equal(ownedProducer.historyKeys,readiness.historyPreferencesProjection.historyRecords);
 assert.equal(ownedProducer.preferenceRecords,readiness.historyPreferencesProjection.preferenceRecords);
 assert.equal(ownedProducer.authoritative,false);
 console.log('MF_LIVE_OWNED_PUBLICATION_INPUT '+JSON.stringify(ownedProducer));
 const nativeMalProducer=readiness.nativeMalPublication;
 assert.equal(nativeMalProducer.nativeRecords,nativeMalProducer.nativeFingerprints);
 assert.equal(nativeMalProducer.nativeRecords,nativeMalProducer.nativeDependencies);
 assert.ok(nativeMalProducer.nativeRecords>0);
 assert.equal(nativeMalProducer.profiles,2);
 assert.equal(nativeMalProducer.connectedProfiles,0);
 assert.equal(nativeMalProducer.malRecords,0);
 assert.equal(nativeMalProducer.malKeys,0);
 assert.equal(nativeMalProducer.withinWriterBudget,true);
 assert.equal(nativeMalProducer.authoritative,false);
 console.log('MF_LIVE_NATIVE_MAL_PUBLICATION_INPUT '+JSON.stringify(nativeMalProducer));
 const combinedProducer=readiness.combinedPublication;
 assert.equal(combinedProducer.profiles,2);
 assert.equal(combinedProducer.writerIndexLimit,100000);
 assert.equal(combinedProducer.sharedWriterIndexLimit,250000);
 const externalProducer=readiness.externalPublication;
 assert.equal(externalProducer.nfoKeys,readiness.finalExternalRecheck.nfoCandidates);
 assert.equal(externalProducer.languagePresent,readiness.finalExternalRecheck.languageRecords);
 assert.equal(externalProducer.languageKeys,externalProducer.languagePresent+externalProducer.languageMissing);
 assert.ok(externalProducer.languageFingerprints>0);
 assert.equal(externalProducer.languageDependencies,externalProducer.languageFingerprints);
 assert.equal(externalProducer.authoritative,false);
 console.log('MF_LIVE_EXTERNAL_PUBLICATION_INPUT '+JSON.stringify(externalProducer));
 assert.equal(combinedProducer.sharedFingerprints,nativeMalProducer.nativeFingerprints+externalProducer.languageFingerprints);
 assert.equal(combinedProducer.sharedDependencies,nativeMalProducer.nativeDependencies);
 assert.equal(combinedProducer.privateFingerprints,ownedProducer.fingerprints+nativeMalProducer.malFingerprints);
 assert.equal(combinedProducer.privateDependencies,ownedProducer.dependencies+nativeMalProducer.malDependencies);
 assert.equal(combinedProducer.overBudgetScopes,0);
 assert.equal(combinedProducer.withinWriterBudget,true);
 assert.equal(combinedProducer.authoritative,false);
 console.log('MF_LIVE_COMBINED_PUBLICATION_INPUT '+JSON.stringify(combinedProducer));
 console.log('MF_LIVE_PUBLICATION_BASELINE '+JSON.stringify(readiness.publicationBaseline));
 const publicationGate=readiness.publicationGate;
 assert.deepEqual(publicationGate,{status:'blocked',manifestCurrent:true,publicationAllowed:false,profiles:globalFamily.profiles,
     fingerprint:finalAudit.fingerprint,blockers:readiness.blockers});
 console.log('MF_LIVE_PUBLICATION_GATE '+JSON.stringify(publicationGate));
 const coverageReceipts=JSON.parse(execFileSync('sudo',['python3','-c',[
   'import glob,json,sqlite3,sys',
   'files=glob.glob(sys.argv[1]+"/config/**/united-database-v1/misioflix-united.db",recursive=True)',
   'assert len(files)==1',
   'with sqlite3.connect("file:"+files[0]+"?mode=ro",uri=True) as db:',
   ' out=[]',
   ' for payload,revision,row_count in db.execute("SELECT r.payload,p.revision,p.row_count FROM united_preparation_receipt r JOIN profiles p ON p.server=r.server AND p.profile=r.profile WHERE r.server=?",(sys.argv[2],)):',
   '  r=json.loads(payload); assert r["Revision"]==revision and r["Rows"]==row_count',
   '  assert r["Projection"]["Native"]["Rows"]==row_count',
   '  assert r["Projection"]["Language"]["Rows"]==r["Projection"]["Native"]["NativeMedia"]',
   '  assert r["Projection"]["Nfo"]["Cards"]==r["Projection"]["Native"]["AnimeCards"]',
   '  assert r["Consumption"]["Viewing"]["Rows"]==r["Projection"]["Native"]["NativeMedia"]',
   '  out.append(row_count)',
   ' assert db.execute("SELECT count(*) FROM united_source_checkpoint WHERE server=?",(sys.argv[2],)).fetchone()[0]==0',
   ' print(json.dumps(out))'
 ].join('\n'),process.env.MF_LIVE_WORK,server],{encoding:'utf8'}));
 assert.equal(coverageReceipts.length,2);assert.equal(coverageReceipts.reduce((a,b)=>a+b,0),coverage.rows);
 console.log('MF_LIVE_SOURCE_COVERAGE '+JSON.stringify({...coverage,authoritative:false}));
 assert.equal(readiness.nativeCommonMetadata.records,globalFamily.movies+globalFamily.series+globalFamily.seasons+globalFamily.episodes);
 assert.deepEqual(readiness.nativeCommonMetadata.fields,['Name','Overview','Genres','DateCreated','ProductionYear','CommunityRating','RunTimeTicks','IndexNumber','ParentIndexNumber','OriginalTitle']);
 assert.match(readiness.nativeCommonMetadata.fingerprint,/^[0-9a-f]{64}$/);
 assert.equal(readiness.nativeCommonMetadata.durable,true);
 const metadataStored=JSON.parse(execFileSync('sudo',['python3','-c',[
   'import glob,json,sqlite3,sys',
   'files=glob.glob(sys.argv[1]+"/config/**/united-database-v1/misioflix-united.db",recursive=True)',
   'with sqlite3.connect("file:"+files[0]+"?mode=ro",uri=True) as db:',
   ' state=db.execute("SELECT fingerprint,record_count FROM united_preparation_native_metadata_state WHERE server=?",(sys.argv[2],)).fetchone()',
   ' rows=db.execute("SELECT count(*) FROM united_preparation_native_metadata_map m JOIN united_preparation_family_map f ON f.server=m.server AND f.source_id=m.source_id WHERE m.server=? AND length(m.content_hash)=64",(sys.argv[2],)).fetchone()[0]',
   ' print(json.dumps({"fingerprint":state[0],"records":state[1],"rows":rows}))'
 ].join('\n'),process.env.MF_LIVE_WORK,server],{encoding:'utf8'}));
 assert.deepEqual(metadataStored,{fingerprint:readiness.nativeCommonMetadata.fingerprint,records:readiness.nativeCommonMetadata.records,rows:readiness.nativeCommonMetadata.records});
 assert.equal(readiness.languageProjection.profiles,globalFamily.profiles);
 assert.equal(readiness.languageProjection.rows,globalFamily.projectedNativeRows);
 assert.equal(readiness.languageProjection.rows,readiness.languageProjection.indexed+readiness.languageProjection.unknown);
 assert.ok(readiness.languageProjection.indexed>0);
 assert.equal(readiness.nfoProjection.profiles,globalFamily.profiles);
 assert.equal(readiness.nfoProjection.catalogRows+readiness.nfoProjection.cards,readiness.nfoProjection.present+readiness.nfoProjection.missing);
 console.log('MF_LIVE_CHECKPOINT_READINESS '+JSON.stringify(readiness));
 const resumeAdmin=familyPrepared.nativeResume.find(x=>compact(x.profile)===admin.id),resumeLimited=familyPrepared.nativeResume.find(x=>compact(x.profile)===limited.id);
 assert.ok(resumeAdmin&&resumeLimited);
 assert.equal(resumeLimited.nextUpRows,0);
 assert.equal(resumeLimited.resumeRows,0);
 assert.equal(resumeLimited.fallbackRows,0);
 assert.equal(resumeLimited.historyAuthorized,0);
 // Compare the prepared receipts to a fresh native, authorized NextUp query.
 // No assumed hard-coded count: server policy may exclude an episode.
 const nativeNext=(await req('/Shows/NextUp?UserId='+admin.id+'&EnableUserData=true&EnableTotalRecordCount=true&StartIndex=0&Limit=200',{token:admin.token})).data;
 assert.equal(resumeAdmin.nextUpRows,nativeNext.TotalRecordCount);
 console.log('MF_LIVE_NATIVE_RESUME '+JSON.stringify({admin:{...resumeAdmin,profile:undefined},limited:{...resumeLimited,profile:undefined}}));
 const externalAdmin=familyPrepared.externalSources.find(x=>compact(x.profile)===admin.id),externalLimited=familyPrepared.externalSources.find(x=>compact(x.profile)===limited.id);
 assert.ok(externalAdmin.nfoPresent>=24&&externalLimited.nfoPresent>=12,'expected real NFO candidate contents');
 assert.ok(externalAdmin.nfoCandidates>=externalAdmin.nfoPresent&&externalLimited.nfoCandidates>=externalLimited.nfoPresent);
 assert.equal(externalAdmin.languageFilePresent,true);assert.ok(externalAdmin.languageRecords>=24);
 assert.equal(externalAdmin.languageRecords,externalLimited.languageRecords,'shared language index observation');
 console.log('MF_LIVE_EXTERNAL_CONTENT '+JSON.stringify({admin:{...externalAdmin,profile:undefined},limited:{...externalLimited,profile:undefined}}));
 // The legacy index loader is allowed to keep RAM when disk is corrupt.
 // Administrative preparation must never attest that situation as complete.
 function languageFault(restore){
  execFileSync('sudo',['python3','-c',[
   'import glob, pathlib, sys',
   'files=glob.glob(sys.argv[1]+"/config/**/language-flags-index.json",recursive=True)',
   'assert len(files)==1',
   'p=pathlib.Path(files[0]); backup=p.with_suffix(".ci-backup")',
   'if sys.argv[2]=="1": p.write_bytes(backup.read_bytes()); backup.unlink()',
   'else: backup.write_bytes(p.read_bytes()); p.write_text("{",encoding="utf-8")'
  ].join('\n'),process.env.MF_LIVE_WORK,restore?'1':'0'],{stdio:'ignore'});
 }
 try{
  languageFault(false);
  const bad=await post('/MisioFlix/api/catalog/united/prepare?refresh=false',undefined,admin.token);
  assert.equal(bad.data.complete,false);assert.equal(bad.data.externalSources.length,0);
 }finally{languageFault(true);}
 const repaired=await post('/MisioFlix/api/catalog/united/prepare?refresh=false',undefined,admin.token);
 assert.ok(repaired.data.complete,JSON.stringify(repaired.data));
 console.log('MF_LIVE_EXTERNAL_CONTENT_RECOVERY '+JSON.stringify({corruptLanguageRefused:true,restored:true}));
 // Exercise strict NFO consumption with actual authorized anime, not just
 // ordinary movies whose candidate files are only tracked. Add them late
 // to leave the existing cold/reload and ACL fixtures unchanged.
 const fs=require('node:fs'),animeRoot=path.join(process.env.MF_LIVE_WORK,'media','nfo-watch','AnimeFixtures');
 for(const name of ['MF NFO Present','MF NFO Absent']){
  const dir=path.join(animeRoot,name);fs.mkdirSync(dir,{recursive:true});
  fs.copyFileSync(path.join(process.env.MF_LIVE_WORK,'clip.mp4'),path.join(dir,name+'.mp4'));
  fs.copyFileSync(path.join(process.env.MF_LIVE_WORK,'poster.jpg'),path.join(dir,'poster.jpg'));
  if(name.endsWith('Present'))fs.writeFileSync(path.join(dir,name+'.nfo'),'<movie><title>MF NFO Present</title><originaltitle>MF NFO Original</originaltitle><year>2025</year><plot>Strict NFO fixture</plot><genre>Drama</genre><tag>Typ: Film</tag><tag>Lato 2025</tag><lockdata>true</lockdata></movie>');
 }
 const animeQuery=new URLSearchParams({name:'MF Fixture Anime',collectionType:'movies',paths:'/media/nfo-watch/AnimeFixtures',refreshLibrary:'false'});
 await post('/Library/VirtualFolders?'+animeQuery,{LibraryOptions:{EnableRealtimeMonitor:false,EnableInternetProviders:false,MetadataFetchers:[],ImageFetchers:[],SaveLocalMetadata:false}},admin.token);
 await post('/Library/Refresh',undefined,admin.token);
 const animeMovies=await wait('two scanned anime movies',async()=>{
  const r=await req('/Items?Recursive=true&IncludeItemTypes=Movie&UserId='+admin.id+'&Fields=Path',{token:admin.token});
  const found=r.data?.Items?.filter(x=>x.Path?.startsWith('/media/nfo-watch/AnimeFixtures/'));
  return found?.length===2?found:null;
 },180000);
 const presentId=compact(animeMovies.find(x=>x.Path.includes('MF NFO Present')).Id);
 const absentId=compact(animeMovies.find(x=>x.Path.includes('MF NFO Absent')).Id);
 assert.ok(!fs.existsSync(path.join(animeRoot,'MF NFO Absent','MF NFO Absent.nfo')));
 const animePrepared=(await prepareStable('strict NFO projection',true)).data;
 const nfoAudit=animePrepared.checkpointReadiness.nfoProjection;
 const deliveryAudit=animePrepared.checkpointReadiness.nfoDelivery;
 assert.equal(deliveryAudit.total,deliveryAudit.classified+deliveryAudit.legacy);
 assert.equal(deliveryAudit.classified,deliveryAudit.stagedMatches+deliveryAudit.unmapped+deliveryAudit.boundaries+deliveryAudit.coverageLost);
 assert.equal(deliveryAudit.authoritative,false);assert.equal(deliveryAudit.legacy,0);
 assert.ok(deliveryAudit.unmapped>0&&deliveryAudit.boundaries>0);
 console.log('MF_LIVE_NFO_DELIVERY_AUDIT '+JSON.stringify(deliveryAudit));
 assert.equal(nfoAudit.catalogRows,2);assert.equal(nfoAudit.cards,2);
 assert.equal(nfoAudit.present,2);assert.equal(nfoAudit.missing,2);
 assert.equal(nfoAudit.malAirCandidates,0);assert.equal(nfoAudit.malAirEnriched,0);
 assert.equal(animePrepared.checkpointReadiness.nativeProjection.animeCards,2);
 assert.equal(animePrepared.checkpointReadiness.nativeProjection.rows,40);
 console.log('MF_LIVE_NATIVE_PROJECTION '+JSON.stringify(animePrepared.checkpointReadiness.nativeProjection));
 assert.equal(animePrepared.checkpointReadiness.authoritative,false);
 const animeState=(await sync(admin,server,null,{fresh:true,label:'anime-nfo'})).state;
 const nfoRow=rows(animeState).find(r=>r.id===presentId),emptyRow=rows(animeState).find(r=>r.id===absentId);
 assert.ok(nfoRow?.anime&&emptyRow?.anime);
 assert.equal(nfoRow.title,'MF NFO Original');assert.deepEqual(nfoRow.search_titles,['MF NFO Original','MF NFO Present']);
 assert.equal(nfoRow.plot,'Strict NFO fixture');assert.equal(nfoRow.kind,'Film');assert.equal(nfoRow.air_year,2025);assert.equal(nfoRow.air_season,'summer');
 assert.equal(nfoRow.card.title,nfoRow.title);assert.deepEqual(nfoRow.card.genres,['Drama']);
 assert.equal(emptyRow.title,'Brak tytułu w NFO');assert.deepEqual(emptyRow.genres,[]);assert.equal(emptyRow.card.title,emptyRow.title);
 const animeRestricted=(await sync(limited,server,null,{fresh:true,label:'anime-nfo-restricted'})).state;
 assert.ok(!rows(animeRestricted).some(r=>r.id===presentId||r.id===absentId),'restricted anime leaked');
 console.log('MF_LIVE_NFO_PROJECTION '+JSON.stringify({...nfoAudit,restricted:true,authoritative:false}));
 // The already observed actual NFO path should be recognized by the
 // staged map. A whitespace-only change preserves semantic fixture values.
 const matchedBefore=nfoDelivery(1,2),matchedState=ownedAudit(sharedProfile).state;
 fs.appendFileSync(path.join(animeRoot,'MF NFO Present','MF NFO Present.nfo'),'\n');
 await wait('known NFO callback accounting',async()=>{
   const state=ownedAudit(sharedProfile).state;
   return state&&state[0]>matchedState[0]&&state[3]===1&&nfoDelivery(1,2)>matchedBefore;
 },15000);
 console.log('MF_LIVE_NFO_KNOWN_DELIVERY '+JSON.stringify({matched:true,sharedGap:true,authoritative:false}));
 // Real authenticated Jellyfin playback reporting, on a separate CI
 // session. Never insert a history row or manufacture a playback date.
 const playbackAuth=token=>auth(token).replace('DeviceId="mf-live-test"','DeviceId="mf-live-playback"');
 const playbackLogin=await req('/Users/AuthenticateByName',{method:'POST',body:{Username:username,Pw:password},headers:{Authorization:playbackAuth()}});
 assert.equal(compact(playbackLogin.data.User.Id),admin.id);
 const playbackToken=playbackLogin.data.AccessToken,playbackId=compact(hidden.Id);
 const playbackSession=crypto.randomUUID().replace(/-/g,'');
 const playbackBody={ItemId:playbackId,MediaSourceId:playbackId,PlaySessionId:playbackSession,PositionTicks:0,CanSeek:true,IsPaused:false,IsMuted:false,PlayMethod:'DirectPlay'};
 const playbackPost=(route,body)=>req(route,{method:'POST',body,token:playbackToken,headers:{Authorization:playbackAuth(playbackToken)}});
 await playbackPost('/Sessions/Playing',playbackBody);
 await wait('real playback history',async()=>{
   const saved=source(ownedAudit(admin.id),'watch-history',playbackId);
   return saved?.Changes?.some(c=>c.Action==='start')&&saved.Rounds?.some(r=>r.LastPlayback)?saved:null;
 },20000);
 await playbackPost('/Sessions/Playing/Stopped',{ItemId:playbackId,MediaSourceId:playbackId,PlaySessionId:playbackSession,PositionTicks:0});
 await wait('playback stop persisted',async()=>{
   const saved=source(ownedAudit(admin.id),'watch-history',playbackId);
   return saved?.Rounds?.some(r=>r.LastPlayback)?saved:null;
 },20000);
 const supportedKey='custom:'+crypto.randomUUID().replace(/-/g,''),unsupportedKey='custom:'+crypto.randomUUID().replace(/-/g,'');
 const supported={key:supportedKey,name:'Verified custom',kind:'movie',sort:'latest'};
 const unsupported={key:unsupportedKey,name:'Client-only custom',kind:'movie',sort:'latest',futureRule:true};
 const savedPreferences=await post('/MisioFlix/api/home/preferences',{action:'genre-layout',genres:['Drama'],order:[supportedKey,unsupportedKey],
     customCarousels:[supported,unsupported]},admin.token);
 assert.equal(savedPreferences.data.customCarousels.length,2);
 const playbackPrepared=(await prepareStable('history and preferences',true)).data;
 const hp=playbackPrepared.checkpointReadiness.historyPreferencesProjection;
 assert.ok(hp.historyRecords>=2);
 assert.equal(hp.playbackRoots,1);assert.equal(hp.projectedHistory,1);
 const playbackPrivateRecheck=playbackPrepared.checkpointReadiness.privateSourceRecheck;
 assert.equal(playbackPrivateRecheck.rechecked,true);assert.equal(playbackPrivateRecheck.historyRecords,hp.historyRecords);
 assert.equal(playbackPrivateRecheck.preferenceRecords,hp.preferenceRecords);
 const playbackProducer=playbackPrepared.checkpointReadiness.ownedPublication;
 assert.equal(playbackProducer.historyKeys,hp.historyRecords);
 assert.equal(playbackProducer.preferenceRecords,hp.preferenceRecords);
 assert.equal(playbackProducer.fingerprints+playbackProducer.unresolved,playbackProducer.historyKeys+playbackProducer.watchlistKeys);
 assert.ok(playbackProducer.fingerprints>=1&&playbackProducer.dependencies>=1);
 assert.equal(playbackProducer.authoritative,false);
 console.log('MF_LIVE_OWNED_PUBLICATION_PLAYBACK '+JSON.stringify(playbackProducer));
 assert.equal(playbackPrepared.checkpointReadiness.combinedPublication.privateFingerprints,playbackProducer.fingerprints);
 assert.equal(playbackPrepared.checkpointReadiness.combinedPublication.privateDependencies,playbackProducer.dependencies);
 console.log('MF_LIVE_PRIVATE_SOURCE_RECHECK_PLAYBACK '+JSON.stringify(playbackPrivateRecheck));
 const playbackResumeRecheck=playbackPrepared.checkpointReadiness.nativeResumeRecheck;
 assert.equal(playbackResumeRecheck.rechecked,true);
 assert.ok(playbackResumeRecheck.historyCandidates>=1&&playbackResumeRecheck.historyAuthorized>=1);
 console.log('MF_LIVE_NATIVE_RESUME_RECHECK_PLAYBACK '+JSON.stringify(playbackResumeRecheck));
 assert.equal(hp.supportedCarousels,1);assert.equal(hp.unsupportedCarousels,1);
 if(stagedPreviewReady){
  const startup=await post(partialPath,{kind:'startup'},admin.token);
  const query={kind:'random',revision:startup.data.revision,key:supportedKey,seed:'1234567890abcdef1234567890abcdef',limit:10};
  const page=await post(partialPath,query,admin.token);
  assert.equal(page.data.previewOnly,true);assert.equal(page.data.rows.length,10);
  assert.ok(page.data.rows.every(r=>JSON.parse(r.json).type==='Movie'));
  await post(partialPath,{...query,key:unsupportedKey},admin.token,[409]);
  console.log('MF_LIVE_CUSTOM_PREVIEW '+JSON.stringify({random:page.seconds,rows:page.data.rows.length}));
 }
 assert.ok(playbackPrepared.checkpointReadiness.blockers.includes('unsupported-carousel-definitions'));
 assert.equal(playbackPrepared.checkpointReadiness.authoritative,false);
 const durableHistory=source(ownedAudit(admin.id),'watch-history',playbackId);
 const actualDate=Math.max(...durableHistory.Rounds.filter(r=>r.LastPlayback).map(r=>Date.parse(r.LastPlayback)),
   ...durableHistory.Changes.filter(c=>c.Action==='start'||c.Action==='complete').map(c=>Date.parse(c.At)));
 assert.ok(Number.isFinite(actualDate));
 const historyPreferenceAudit=JSON.parse(execFileSync('sudo',['python3','-c',[
   'import glob,json,sqlite3,sys',
   'files=glob.glob(sys.argv[1]+"/config/**/united-database-v1/misioflix-united.db",recursive=True)',
   'assert len(files)==1',
   'with sqlite3.connect("file:"+files[0]+"?mode=ro",uri=True) as db:',
   ' out=[]',
   ' for profile,header in db.execute("SELECT profile,header_json FROM profiles WHERE server=?",(sys.argv[2],)):',
   '  args=(sys.argv[2],profile)',
   '  rules=json.loads(header)["carouselRules"]',
   '  history=[json.loads(raw)["history"] for (raw,) in db.execute("SELECT personal_json FROM profile_items WHERE server=? AND profile=?",args) if "history" in json.loads(raw)]',
   '  receipt=json.loads(db.execute("SELECT payload FROM united_preparation_receipt WHERE server=? AND profile=?",args).fetchone()[0])["Consumption"]["HistoryPreferences"]',
   '  out.append({"profile":profile,"custom":rules["customCarousels"],"history":history,"receipt":receipt})',
   ' assert db.execute("SELECT count(*) FROM united_source_checkpoint WHERE server=?",(sys.argv[2],)).fetchone()[0]==0',
   ' print(json.dumps(out))'
 ].join('\n'),process.env.MF_LIVE_WORK,server],{encoding:'utf8'}));
 const adminHistory=historyPreferenceAudit.find(x=>x.profile===admin.id),limitedHistory=historyPreferenceAudit.find(x=>x.profile===limited.id);
 assert.deepEqual(adminHistory.custom,[supported]);assert.deepEqual(limitedHistory.custom,[]);
 assert.equal(adminHistory.history.length,1);assert.equal(adminHistory.history[0].id,playbackId);
 assert.equal(Date.parse(adminHistory.history[0].lastPlayed),actualDate);
 assert.equal(limitedHistory.history.length,0);
 assert.equal(adminHistory.receipt.PlaybackRoots,1);assert.equal(adminHistory.receipt.ProjectedHistory,1);
 assert.equal(limitedHistory.receipt.PlaybackRoots,0);assert.equal(limitedHistory.receipt.ProjectedHistory,0);
 console.log('MF_LIVE_HISTORY_PREFERENCES_POSITIVE '+JSON.stringify({...hp,restricted:true,manualNotPlayback:true,actualPlayback:true,authoritative:false}));
 const rec=playbackPrepared.checkpointReadiness.recommendationProjection;
 assert.equal(rec.profiles,2);assert.equal(rec.roots,39);assert.ok(rec.durableSummaries>=1);
 assert.equal(rec.roots,rec.durableSummaries+rec.noHistory+rec.legacyFallbacks);
 console.log('MF_LIVE_RECOMMENDATION_PROJECTION '+JSON.stringify({...rec,authoritative:false}));
 const viewing=playbackPrepared.checkpointReadiness.viewingProjection;
 assert.equal(viewing.profiles,2);assert.equal(viewing.rows,40);
 assert.ok(viewing.withViewingHistory>=3);assert.ok(viewing.withSearchHistory>=3);
 assert.equal(viewing.malMappings,2);assert.equal(viewing.malComparisons,0);
 assert.equal(viewing.historicalArchiveProfiles,0);
 const viewingAudit=JSON.parse(execFileSync('sudo',['python3','-c',[
   'import glob,json,sqlite3,sys',
   'files=glob.glob(sys.argv[1]+"/config/**/united-database-v1/misioflix-united.db",recursive=True)',
   'assert len(files)==1',
   'with sqlite3.connect("file:"+files[0]+"?mode=ro",uri=True) as db:',
   ' out=[]',
   ' for (profile,) in db.execute("SELECT profile FROM profiles WHERE server=?",(sys.argv[2],)):',
   '  args=(sys.argv[2],profile)',
   '  tv=[]',
   '  for item,shared,personal in db.execute("SELECT p.item,s.json,p.personal_json FROM profile_items p JOIN shared_items s ON s.server=p.server AND s.item=p.item AND s.content_hash=p.shared_hash WHERE p.server=? AND p.profile=?",args):',
   '   common,state=json.loads(shared),json.loads(personal)',
   '   if common.get("nativeType") not in ("Series","Season"): continue',
   '   facts={**common.get("facts",{}),**state.get("facts",{})}',
   '   tv.append({"id":item,"type":common["nativeType"],"facts":facts,"local":state["localWatch"]})',
   '  receipt=json.loads(db.execute("SELECT payload FROM united_preparation_receipt WHERE server=? AND profile=?",args).fetchone()[0])["Consumption"]["Viewing"]',
   '  out.append({"profile":profile,"tv":tv,"receipt":receipt})',
   ' print(json.dumps(out))'
 ].join('\n'),process.env.MF_LIVE_WORK,server],{encoding:'utf8'}));
 const viewingAdmin=viewingAudit.find(x=>x.profile===admin.id),viewingLimited=viewingAudit.find(x=>x.profile===limited.id);
 assert.equal(viewingAdmin.tv.length,2);assert.equal(viewingLimited.tv.length,0);
 const tvRoot=viewingAdmin.tv.find(x=>x.type==='Series'),tvSeason=viewingAdmin.tv.find(x=>x.type==='Season');
 const tvSource=source(ownedAudit(admin.id),'watch-history',tvRoot.id);
 const tvRound=tvSource.Rounds.at(-1),entries=Object.entries(tvRound.Items);
 for(const tv of [tvRoot,tvSeason]){
  const scoped=tv.type==='Season'?entries.filter(([key,e])=>compact(e.Season)===tv.id):entries;
  const watched=scoped.filter(([key,e])=>e.State==='watched').length;
  assert.ok(watched>0&&watched<scoped.length);
  assert.equal(tv.facts.remaining,scoped.length-watched);assert.equal(tv.facts.watch_status,'started');
  assert.equal(tv.local.watchStatus,'started');assert.equal(tv.local.round,tvRound.Number);
 }
 assert.equal(viewingAdmin.receipt.Rows+viewingLimited.receipt.Rows,viewing.rows);
 console.log('MF_LIVE_VIEWING_PROJECTION '+JSON.stringify({...viewing,seriesRemaining:tvRoot.facts.remaining,seasonRemaining:tvSeason.facts.remaining,restricted:true,authoritative:false}));
 // Real collection with one item from an authorized library and one from a
 // library that the limited user cannot access. Do not seed derived indices.
 const collectionName='MF Verified Collection';
 const createQuery=new URLSearchParams({name:collectionName,ids:[id,playbackId].join(',')});
 const createdCollection=await post('/Collections?'+createQuery,undefined,admin.token);
 const boxId=compact(createdCollection.data?.Id??createdCollection.data?.id);
 assert.match(boxId,/^[a-f0-9]{32}$/);
 const nativeCollectionCount=async user=>{
   const r=await req('/Items?'+new URLSearchParams({UserId:user.id,ParentId:boxId,Recursive:'false',CollapseBoxSetItems:'false',EnableTotalRecordCount:'true',EnableUserData:'false',EnableImages:'false',Limit:'1'}),{token:user.token});
   return r.data.TotalRecordCount;
 };
 await wait('real collection members',async()=>await nativeCollectionCount(admin)===2,30000);
 // Collection creation may expose server-internal folders outside the
 // registered media roots. Keep strict watcher coverage for the preceding
 // media/NFO scenarios. Here explicitly verify the fail-closed boundary,
 // rather than adding arbitrary internal directories to the watcher set.
 function assertCollectionWatcherBoundary(prepared){
  const readiness=prepared.checkpointReadiness,w=readiness.nfoWatchers,g=readiness.publicationGate;
  assert.ok(prepared.complete&&w&&g?.manifestCurrent);
  assert.equal(w.covered+w.outside+w.uncertainPaths,w.candidates);
  assert.equal(w.allCovered,w.registrationCurrent&&w.missingRoots===0&&w.failedRoots===0&&w.outside===0&&w.uncertainPaths===0&&w.covered===w.candidates);
  assert.equal(readiness.blockers.includes('nfo-watcher-coverage'),!w.allCovered);
  assert.equal(g.blockers.includes('nfo-watcher-coverage'),!w.allCovered);
  assert.equal(g.publicationAllowed,false);assert.equal(readiness.authoritative,false);
  console.log('MF_LIVE_COLLECTION_WATCHER_BOUNDARY '+JSON.stringify(w));
 }
 const collectionPrepared=(await prepareStable('collection graph')).data;
 assertCollectionWatcherBoundary(collectionPrepared);
 assert.deepEqual(collectionPrepared.checkpointReadiness.nativeFamilyRecheck,{profiles:2,rechecked:true});
 assert.equal(collectionPrepared.checkpointReadiness.finalExternalRecheck.rechecked,true);
 assert.equal(collectionPrepared.checkpointReadiness.finalExternalRecheck.nfoCandidates,collectionPrepared.checkpointReadiness.nfoWatchers.candidates);
 const cp=collectionPrepared.checkpointReadiness.collectionProjection;
 assert.equal(cp.profiles,2);assert.ok(cp.collections>=1);assert.ok(cp.edges>=2);assert.ok(cp.countReads>=1);assert.ok(cp.badges>=2);
 assert.equal(cp.zeroCounts,0);assert.equal(collectionPrepared.checkpointReadiness.authoritative,false);
 const collectionAudit=JSON.parse(execFileSync('sudo',['python3','-c',[
   'import glob,json,sqlite3,sys',
   'files=glob.glob(sys.argv[1]+"/config/**/united-database-v1/misioflix-united.db",recursive=True)',
   'assert len(files)==1',
   'with sqlite3.connect("file:"+files[0]+"?mode=ro",uri=True) as db:',
   ' out=[]',
   ' for (profile,) in db.execute("SELECT profile FROM profiles WHERE server=?",(sys.argv[2],)):',
   '  args=(sys.argv[2],profile)',
   '  rows={}',
   '  for item,shared,personal in db.execute("SELECT p.item,s.json,p.personal_json FROM profile_items p JOIN shared_items s ON s.server=p.server AND s.item=p.item AND s.content_hash=p.shared_hash WHERE p.server=? AND p.profile=?",args):',
   '   common,state=json.loads(shared),json.loads(personal)',
   '   row={**common,**state}',
   '   if "card" in common or "card" in state: row["card"]={**common.get("card",{}),**state.get("card",{})}',
   '   rows[item]=row',
   '  for item,kind,target in db.execute("SELECT item,kind,target FROM profile_relations WHERE server=? AND profile=? AND kind IN (\'member_ids\',\'collection_ids\') ORDER BY item,kind,ordinal",args):',
   '   assert item in rows and target in rows',
   '   rows[item].setdefault(kind,[]).append(target)',
   '  box=rows.get(sys.argv[3])',
   '  members=box.get("member_ids",[]) if box else []',
   '  assert all(k in rows and sys.argv[3] in rows[k].get("collection_ids",[]) for k in members)',
   '  assert set(members)=={k for k,v in rows.items() if sys.argv[3] in v.get("collection_ids",[])}',
   '  receipt=json.loads(db.execute("SELECT payload FROM united_preparation_receipt WHERE server=? AND profile=?",args).fetchone()[0])["Consumption"]["Collections"]',
   '  out.append({"profile":profile,"members":members,"visible":list(rows),"cards":{k:rows[k].get("card") for k in sys.argv[4:] if k in rows},"receipt":receipt})',
   ' assert db.execute("SELECT count(*) FROM united_source_checkpoint WHERE server=?",(sys.argv[2],)).fetchone()[0]==0',
   ' print(json.dumps(out))'
 ].join('\n'),process.env.MF_LIVE_WORK,server,boxId,id,playbackId],{encoding:'utf8'}));
 const adminCollection=collectionAudit.find(x=>x.profile===admin.id),limitedCollection=collectionAudit.find(x=>x.profile===limited.id);
 assert.deepEqual(adminCollection.members.sort(),[id,playbackId].sort());
 for(const key of [id,playbackId]){
  assert.equal(adminCollection.cards[key].memberCollectionName,collectionName);
  assert.equal(adminCollection.cards[key].memberCollectionCount,2);
 }
 assert.ok(!limitedCollection.visible.includes(playbackId)&&!limitedCollection.members.includes(playbackId));
 assert.equal(adminCollection.receipt.Edges,2);assert.equal(adminCollection.receipt.CountReads,1);
 console.log('MF_LIVE_COLLECTION_PROJECTION '+JSON.stringify({...cp,adminMembers:adminCollection.members.length,limitedMembers:limitedCollection.members.length,restricted:true,authoritative:false}));
 console.log('MF_LIVE_COLLECTION_COUNT_RECHECK '+JSON.stringify({profiles:collectionPrepared.checkpointReadiness.nativeFamilyRecheck.profiles,rechecked:true,countReads:cp.countReads}));
 // Exercise the real private visibility endpoints, not manufactured files.
 const resumeTarget=tvRoot.id,resumeItem=compact(episodes[1].Id);
 await post('/MisioFlix/api/resume/hide',{catalogId:resumeTarget},admin.token);
 const hiddenPrepared=(await prepareStable('hidden resume visibility')).data;
 assertCollectionWatcherBoundary(hiddenPrepared);
 assert.deepEqual(hiddenPrepared.checkpointReadiness.resumeVisibility,{profiles:2,hiddenRoots:1,removedRoots:0,rechecked:true});
 assert.equal(hiddenPrepared.nativeResume.find(x=>compact(x.profile)===admin.id).hiddenRoots,1);
 assert.equal(hiddenPrepared.nativeResume.find(x=>compact(x.profile)===limited.id).hiddenRoots,0);
 assert.ok(hiddenPrepared.checkpointReadiness.resumeOutput.hiddenRows>=1);
 await post('/MisioFlix/api/resume/remove',{catalogId:resumeTarget,resumeId:resumeItem},admin.token);
 const removedPrepared=(await prepareStable('removed resume visibility')).data;
 assertCollectionWatcherBoundary(removedPrepared);
 assert.deepEqual(removedPrepared.checkpointReadiness.resumeVisibility,{profiles:2,hiddenRoots:0,removedRoots:1,rechecked:true});
 assert.equal(removedPrepared.nativeResume.find(x=>compact(x.profile)===admin.id).removedRoots,1);
 assert.equal(removedPrepared.nativeResume.find(x=>compact(x.profile)===limited.id).removedRoots,0);
 assert.equal(removedPrepared.checkpointReadiness.resumeOutput.hiddenRows,0);
 assert.equal(removedPrepared.checkpointReadiness.publicationGate.publicationAllowed,false);
 assert.equal(hiddenPrepared.checkpointReadiness.nativeResumeRecheck.rechecked,true);
 assert.equal(removedPrepared.checkpointReadiness.nativeResumeRecheck.rechecked,true);
 assert.equal(hiddenPrepared.checkpointReadiness.resumeOutput.rechecked,true);
 assert.equal(removedPrepared.checkpointReadiness.resumeOutput.rechecked,true);
 console.log('MF_LIVE_RESUME_OUTPUT_REPLAY_VISIBILITY '+JSON.stringify({
     hidden:hiddenPrepared.checkpointReadiness.resumeOutput,removed:removedPrepared.checkpointReadiness.resumeOutput}));
 console.log('MF_LIVE_RESUME_VISIBILITY_POSITIVE '+JSON.stringify({hidden:hiddenPrepared.checkpointReadiness.resumeVisibility,
     removed:removedPrepared.checkpointReadiness.resumeVisibility,hiddenOutput:hiddenPrepared.checkpointReadiness.resumeOutput.hiddenRows,restricted:true,authoritative:false}));
 // Last scenario: delete only the disposable limited Jellyfin user.
 // The native registry, not a fabricated SQL deletion, drives retirement.
 await req('/Users/'+limited.id,{method:'DELETE',token:admin.token});
 await wait('native user removed',async()=>{
   const r=await req('/Users',{token:admin.token});
   return Array.isArray(r.data)&&r.data.every(u=>compact(u.Id)!==limited.id);
 },30000);
 const retiredPrepared=(await prepareStable('retired native profile')).data;
 assert.equal(retiredPrepared.profiles,1);
 assert.deepEqual(retiredPrepared.checkpointReadiness.publicationBaseline,{captured:true,profiles:1,authoritative:false});
 assert.equal(retiredPrepared.checkpointReadiness.publicationGate.profiles,1);
 assert.equal(retiredPrepared.checkpointReadiness.nativeListingRecheck.profiles,1);
 assert.equal(retiredPrepared.checkpointReadiness.nativeListingRecheck.rechecked,true);
 assert.ok(retiredPrepared.checkpointReadiness.nativeListingRecheck.fullPages>0);
 assert.equal(retiredPrepared.checkpointReadiness.nativeListingRecheck.lightPages,0);
 assert.deepEqual(retiredPrepared.checkpointReadiness.nativeFamilyRecheck,{profiles:1,rechecked:true});
 assert.deepEqual(retiredPrepared.checkpointReadiness.accessPolicyRecheck,{profiles:1,rechecked:true});
 assert.equal(retiredPrepared.checkpointReadiness.publicationGate.publicationAllowed,false);
 assert.equal(retiredPrepared.checkpointReadiness.publicationGate.manifestCurrent,true);
 const retiredAudit=JSON.parse(execFileSync('sudo',['python3','-c',[
   'import glob,json,sqlite3,sys',
   'files=glob.glob(sys.argv[1]+"/config/**/united-database-v1/misioflix-united.db",recursive=True)',
   'assert len(files)==1',
   'with sqlite3.connect("file:"+files[0]+"?mode=ro",uri=True) as db:',
   ' args=(sys.argv[2],sys.argv[3])',
   ' retired=db.execute("SELECT count(*) FROM united_retired_scope WHERE server=? AND scope=?",args).fetchone()[0]',
   ' state=db.execute("SELECT prepared,gap FROM united_engine_state WHERE server=? AND scope=?",args).fetchone()',
   ' active=db.execute("SELECT count(*) FROM united_engine_state e WHERE server=? AND scope<>? AND NOT EXISTS (SELECT 1 FROM united_retired_scope r WHERE r.server=e.server AND r.scope=e.scope)",(sys.argv[2],"0"*32)).fetchone()[0]',
   ' checkpoints=db.execute("SELECT count(*) FROM united_source_checkpoint WHERE server=?",(sys.argv[2],)).fetchone()[0]',
   ' print(json.dumps({"retired":retired,"state":state,"active":active,"checkpoints":checkpoints}))'
 ].join('\n'),process.env.MF_LIVE_WORK,server,limited.id],{encoding:'utf8'}));
 assert.deepEqual(retiredAudit,{retired:1,state:[0,1],active:1,checkpoints:0});
 console.log('MF_LIVE_NATIVE_REGISTRY '+JSON.stringify({...retiredAudit,manifestCurrent:true,authoritative:false}));
 console.log('MF_LIVE_COMPLETE '+JSON.stringify({partialReady,stagedPreviewReady,strictPartial:process.env.MF_REQUIRE_LIVE_PARTIAL==='1'}));
 if(!partialReady&&process.env.MF_REQUIRE_LIVE_PARTIAL==='1')throw Error('F.4c release gate: live bounded partial producer not integrated');
})().then(()=>{scenarioComplete=true;clearTimeout(scenarioDeadline);},error=>{console.error(error.stack||error.message);process.exit(1);});
