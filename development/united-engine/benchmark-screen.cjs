"use strict";
// Integrated synthetic first-screen benchmark: real production United
// store/views/IDB and poster renderer, not the full home.js/Jellyfin runtime.
const assert=require('node:assert/strict'),http=require('node:http'),fs=require('node:fs'),path=require('node:path'),os=require('node:os'),vm=require('node:vm');
const {chromium}=require('playwright');
const {gzipSync,gunzipSync}=require('node:zlib');
const {fixture,snapshot,packet,header:baseHeader,session}=require('./benchmark-startup.cjs');
const web=path.resolve(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web');
const home=fs.readFileSync(path.join(web,'home.js'),'utf8'),posters=fs.readFileSync(path.join(__dirname,'benchmark-posters.cjs'),'utf8');
const start=posters.indexOf('const rendererFixture='),end=posters.indexOf('const reference=',start);
const poolStart=home.indexOf('  function imageFor('),poolEnd=home.indexOf('  function ensureHomeCollectionPreviewObserver(){',poolStart),rendererStart=home.indexOf('  let visiblePosterLoader;'),rendererEnd=home.indexOf('    const stats=[];',rendererStart);
assert.ok(start>=0&&end>start&&poolStart>=0&&poolEnd>poolStart&&rendererEnd>rendererStart);
const rendererFixture=vm.runInNewContext(posters.slice(start,end)+'\nrendererFixture',{homeSource:home,poolStart,poolEnd,rendererStart,rendererEnd});
const pngStart=posters.indexOf("const zlib=require('node:zlib');"),pngEnd=posters.indexOf('for(const size of [120,160',pngStart);
const sizedPoster=vm.runInNewContext(posters.slice(pngStart,pngEnd)+'\nsizedPoster',{require,Buffer});
const images=new Map([120,160,240,320,480,640,720,800,960,1200,1440,1920].map(n=>[n,sizedPoster(n)]));
const stress=process.argv.includes('--stress'),scale=process.argv.includes('--scale')||stress;
const n=scale?Number(process.argv[process.argv.indexOf(stress?'--stress':'--scale')+1]):15000;
assert.ok(!scale||[30000,60000].includes(n),'invalid scale size');
const header=stress?{...baseHeader,libraries:Array.from({length:12},(_,i)=>({id:(100+i).toString(16).padStart(32,'0'),name:'Library '+i,category:i%2?'anime':'movies'}))}:baseHeader;
const data=fixture(n).map((r,i)=>stress?{...r,library_ids:[header.libraries[i%12].id],shelf_ids:[header.libraries[i%12].id]}:r),full=snapshot(data,header),fullBody=JSON.stringify(packet(full)),unchangedBody=JSON.stringify(packet(full,full));
const assets=['united-catalog.js','united-views.js','diagnostics.js'];
const common={server:session.server,profile:session.profile,revision:full.revision,malAccount:42,reconciliationPending:false};
const proposalKey='genre:'+JSON.stringify([['genre 0'],false,true,[],[]]);
const proposalPrefs={genres:['Genre 0'],genreOrder:[proposalKey],genreLanguages:{},customCarousels:[]};
const proposalPool=data.filter(x=>x.genres.includes('Genre 0'));
const fixtureV=require(path.join(web,'united-views.js')),fixtureU=require(path.join(web,'united-catalog.js'));
const meta={schemaVersion:1,server:session.server,profile:session.profile,malAccount:42,languageRevision:'1',libraries:header.libraries};
const fullGzip=gzipSync(fullBody,{level:4});
assert.equal(gunzipSync(fullGzip).toString('utf8'),fullBody);
console.log('MF_SCREEN_COMPRESSION '+JSON.stringify({rawBytes:Buffer.byteLength(fullBody),gzipBytes:fullGzip.length,level:4,synthetic:true}));
let traffic=[],serverDelay=0,deny=false,compressed=false,referenceCatalog=null;
const referenceViews=process.env.MF_SCREEN_REFERENCE_VIEWS;
const send=(res,body,type='application/json',cache='no-store',status=200)=>{res.writeHead(status,{'Content-Type':type,'Cache-Control':cache,'Content-Length':Buffer.byteLength(body)});res.end(body);};
const html='<!doctype html><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><style>body{margin:0}.hero{height:40px}.mf-home-shelf-scroll{display:flex;width:100%;height:240px;overflow-x:auto;overflow-y:hidden;scrollbar-width:none;margin-bottom:44px}.mf-home-card{flex:0 0 160px;height:240px}.mf-home-poster{display:block;width:160px;height:240px;position:relative}.mf-home-cover{width:100%;height:100%;object-fit:cover}</style>'+assets.map(x=>'<script src="/'+x+'"></script>').join('')+'<script src="/renderer.js"></script><main id="root"></main>';
const server=http.createServer(async(req,res)=>{
 try{
  const url=new URL(req.url,'http://fixture');
  if(url.pathname==='/')return send(res,html,'text/html');
  if(assets.includes(url.pathname.slice(1))||url.pathname==='/catalog-rules.js')return send(res,fs.readFileSync(referenceCatalog&&url.pathname==='/united-catalog.js'?referenceCatalog:referenceCatalog&&referenceViews&&url.pathname==='/united-views.js'?referenceViews:path.join(web,url.pathname.slice(1))),'text/javascript');
  if(url.pathname==='/renderer.js')return send(res,rendererFixture,'text/javascript');
  if(url.pathname==='/config'){traffic.push({kind:'config',bytes:0});return send(res,JSON.stringify({session,libraries:header.libraries}));}
  if(url.pathname.startsWith('/Items/')){const size=Number(url.searchParams.get('maxHeight')),img=images.get(size);assert.ok(img);traffic.push({kind:'poster',bytes:img.length,id:url.pathname.split('/')[2]});setTimeout(()=>send(res,img,'image/png','public,max-age=3600'),80);return;}
  if(req.method!=='POST'||!['/sync','/partial'].includes(url.pathname))return send(res,'{}','application/json','no-store',404);
  let body='';for await(const chunk of req)body+=chunk;
  const r=JSON.parse(body);
  if(deny){traffic.push({kind:'denied',bytes:0});return send(res,'{}','application/json','no-store',403);}
  let raw,kind;
  if(url.pathname==='/sync'){kind=r.revision===full.revision?'unchanged':'full';raw=kind==='full'?fullBody:unchangedBody;}
  else if(r.kind==='startup'){kind='startup';raw=JSON.stringify({kind,...common,rows:[],metadataJson:JSON.stringify(meta),resumeDeferred:true});}
  else if(r.key===proposalKey){
   kind=r.kind;const limit=r.limit??10;assert.ok([10,25].includes(limit));assert.ok(['latest','random'].includes(kind));assert.equal(r.revision,full.revision);
   const ordered=kind==='random'?fixtureV.seededProposalOrder(proposalPool,r.seed,fixtureU.sha256):proposalPool.slice().reverse();
   raw=JSON.stringify({kind,...common,key:r.key,offset:0,nextOffset:null,limit,...(kind==='random'?{seed:r.seed}:{}),rows:ordered.slice(0,limit).map(x=>full.entries.get(x.id))});
   kind='proposal-'+kind+'-'+limit;
  }
  else {kind='latest';const lib=r.key.slice('library:'.length),limit=r.limit??10;assert.ok([10,25].includes(limit));assert.ok(header.libraries.some(x=>x.id===lib));assert.equal(r.revision,full.revision);raw=JSON.stringify({kind,...common,key:r.key,offset:0,nextOffset:null,limit,rows:data.filter(x=>x.library_ids.includes(lib)).slice(-limit).reverse().map(x=>full.entries.get(x.id))});if(limit===25)kind='latest-expanded';}
  if(kind==='full'&&compressed){
   assert.match(req.headers['accept-encoding']||'',/\bgzip\b/);
   traffic.push({kind,bytes:fullGzip.length});
   setTimeout(()=>{res.writeHead(200,{'Content-Type':'application/json','Cache-Control':'private, no-store','Content-Encoding':'gzip','Vary':'Accept-Encoding','Content-Length':fullGzip.length});res.end(fullGzip);},serverDelay);return;
  }
  traffic.push({kind,bytes:Buffer.byteLength(raw)});setTimeout(()=>send(res,raw),kind==='full'?serverDelay:30);
 }catch(e){console.error(e);send(res,'{}','application/json','no-store',500);}
});
async function launch(dir,device){const ctx=await chromium.launchPersistentContext(dir,{headless:true,viewport:device.viewport,deviceScaleFactor:device.dpr,args:['--no-proxy-server','--host-resolver-rules=MAP mf-screen.test 127.0.0.1']});const page=ctx.pages()[0]||await ctx.newPage();if(device.cpu){const cdp=await ctx.newCDPSession(page);await cdp.send('Emulation.setCPUThrottlingRate',{rate:device.cpu});await cdp.send('Network.enable');await cdp.send('Network.emulateNetworkConditions',{offline:false,latency:40,downloadThroughput:5000000,uploadThroughput:1000000});}return {ctx,page};}
// Linux PSS includes the browser, renderer, GPU and all descendants,
// avoiding the double counting of shared pages in summed RSS. Separate
// memory-only samples keep this instrumentation out of timing comparisons.
function processPss(dir){
 if(process.platform!=='linux')return null;
 const processes=new Map();let root;
 for(const name of fs.readdirSync('/proc')){
  if(!/^\d+$/.test(name))continue;
  try{
   const stat=fs.readFileSync('/proc/'+name+'/stat','utf8'),tail=stat.slice(stat.lastIndexOf(')')+2).split(' ');
   processes.set(Number(name),Number(tail[1]));
   if(root===undefined&&fs.readFileSync('/proc/'+name+'/cmdline','utf8').split('\0').includes('--user-data-dir='+dir))root=Number(name);
  }catch{}
 }
 if(root===undefined)return null;
 const pids=new Set([root]);let added=true;
 while(added){added=false;for(const [pid,parent] of processes)if(!pids.has(pid)&&pids.has(parent)){pids.add(pid);added=true;}}
 let bytes=0,read=0;
 for(const pid of pids)try{const m=fs.readFileSync('/proc/'+pid+'/smaps_rollup','utf8').match(/^Pss:\s+(\d+) kB$/m);if(m){bytes+=Number(m[1])*1024;read++;}}catch{}
 return read?{bytes,processes:read}:null;
}
async function memoryRun(page,dir,operation){
 const cdp=await page.context().newCDPSession(page);let peakPss=0,peakHeap=0,peakBacking=0,peakPageTotal=0,samples=0,pending=null;
 const baseline=processPss(dir)?.bytes??null;
 async function sample(){
  const p=processPss(dir);if(p){peakPss=Math.max(peakPss,p.bytes);samples++;}
  try{const h=await cdp.send('Runtime.getHeapUsage');peakHeap=Math.max(peakHeap,h.usedSize);peakBacking=Math.max(peakBacking,h.backingStorageSize||0);peakPageTotal=Math.max(peakPageTotal,h.usedSize+(h.backingStorageSize||0));}catch{}
 }
 function tick(){if(!pending)pending=sample().finally(()=>{pending=null;});}
 tick();const timer=setInterval(tick,200);
 try{const result=await operation();return result;}
 finally{
  clearInterval(timer);if(pending)await pending;await sample();
  const after=processPss(dir)?.bytes??null;
  console.log('MF_COLD_PEAK '+JSON.stringify({baselinePss:baseline,peakPss,afterPss:after,peakPageHeap:peakHeap,peakPageBacking:peakBacking,peakPageTotal,samples}));
  if(process.platform==='linux')assert.ok(samples>1&&peakPss>0,'missing browser PSS samples');
  await cdp.detach();
 }
}
async function run(page,origin,label,{warm=false,preview=true,gated=false,worker=true,expectWorker=false,wireWorker=false,expectWire=false,reusePreview=true,expandPreview=false}={}){
 const at=traffic.length;const errors=[];const listener=e=>errors.push(String(e));page.on('pageerror',listener);
 if(!warm)await page.goto(origin,{waitUntil:'domcontentloaded'});
 const result=await page.evaluate(async({warm,preview,gated,worker,wireWorker,reusePreview,expandPreview,stress})=>{
  const D=window.MisioFlixDiagnostics,U=window.MisioFlixUnited,V=window.MisioFlixUnitedViews,R=window.__mfRenderer,root=document.querySelector('#root');
  const begin=warm?performance.now():0,marks={},events=[],longTasks=[];
  const now=()=>Math.round((performance.now()-begin)*100)/100/1000;
  const stamp=name=>{if(!(name in marks))marks[name]=now();};
  const po=new PerformanceObserver(list=>longTasks.push(...list.getEntries().map(e=>({at:e.startTime,duration:e.duration}))));po.observe({type:'longtask',buffered:!warm});
  const phases={},workerMetrics={};window.MisioFlixDiagnosticSession={start(name){const at=performance.now();return ()=>{phases[name]=(phases[name]||0)+(performance.now()-at)/1000;};},united(event,counts){stamp('united-'+event);if((event.startsWith('disk-worker-')||event.startsWith('persist-worker-'))&&Number.isFinite(counts?.elapsedMs))workerMetrics[event]=counts.elapsedMs/1000;if(event==='disk-worker-bytes')workerMetrics.transferBytes=counts.bytes;}};
  stamp('scriptsReady');const cfg=await fetch('/config').then(r=>r.json());stamp('configReady');
  const gate=gated?U.createStartupGate(900):null;
  const disk=U.indexedDBStorage({dbName:'mf-f3a-screen',worker,wireWorker}),transport=path=>async(req,{signal})=>{
    if(path==='/sync'&&req.startup&&gate){stamp('gate-start');await gate.wait(signal);stamp('gate-'+gate.reason());}
    const key=path==='/sync'?'sync':req.kind;
    stamp(key+'-request');
    const r=await fetch(path,{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(req),signal,...(gated?{priority:path==='/sync'?'low':'high'}:{})});
    stamp(key+'-headers');if(!r.ok)throw Error('HTTP '+r.status);
    if(wireWorker&&path==='/sync'&&req.startup&&!req.revision){const blob=await r.blob();stamp(key+'-body');return blob;}
    const raw=await r.text();stamp(key+'-body');
    const value=JSON.parse(raw);stamp(key+'-parsed');return value;
  };
  const store=warm?window.__screenStore:U.create({getSession:()=>cfg.session,storage:disk,transport:transport('/sync'),requireCoverage:V.required});
  window.__screenStore=store;const views=V.create(store);
  const mark=(event,counts={})=>{events.push({event,seconds:now(),...counts});stamp(event);};
  const layout=D.createHomeStartupProbe(window,1,mark),posters=D.createPosterStartupProbe(window,layout.mark),screen=D.createHomeScreenProbe(window,layout.mark);
  const priority=D.createHomePosterPriority(window);
  R.probe({replaced:(a,b)=>{posters.replaced(a,b);screen.replaced();}});
  if(warm){const discarded=[...root.children];root.replaceChildren();for(const node of discarded)R.shareDiscardedPosters(node);}else root.replaceChildren();
  const hero=document.createElement('div');hero.className='hero';hero.textContent='Synthetic home';root.append(hero);
  const rails=Array.from({length:12},(_,i)=>{const a=document.createElement('div');a.className='mf-home-shelf-scroll';root.append(a);return {area:a,lib:cfg.libraries[i%cfg.libraries.length]};});
  screen.setRoot(root);stamp('shell');
  let previewCards=0,reusedCards=0,reusedPosters=0,expandedCards=0,expansionPreserved=0;
  const make=(item)=>{const card=document.createElement('article');card.className='mf-home-card';card.append(R.makePoster(item));return card;};
  const paint=(row,items,kind)=>{
    if(reusePreview&&row.entries&&(kind===2&&row.previewRevision===store.revision()||kind===1&&row.expanding)){
      const plan=V.reconcileRailEntries(row.entries,items,'latest');if(!plan)throw Error('preview reconciliation failed');
      for(const entry of plan.removed){entry.node.remove();R.shareDiscardedPosters(entry.node);}
      row.entries=plan.next.map(({entry,item,reused})=>{
        if(reused){if(kind===2){reusedCards++;if(entry.node.querySelector('img')?.complete&&entry.node.querySelector('img')?.naturalWidth>0)reusedPosters++;}else expansionPreserved++;}
        else entry.node=make(item);
        entry.item=item;return entry;
      });
      row.entries.forEach((e,i)=>{if(row.area.children[i]!==e.node)row.area.insertBefore(e.node,row.area.children[i]||null);});
    }else{
      const old=[...row.area.children];row.area.replaceChildren();for(const node of old)R.shareDiscardedPosters(node);
      row.entries=items.map(item=>{const node=make(item);row.area.append(node);return {item,node,mode:'latest'};});
    }
    if(kind===1)previewCards+=row.expanding?items.length-row.originalDepth:items.length;
    layout.note(row.area,kind);posters.note(row.area,kind);screen.note(row.area,kind);priority.note(row.area);R.note(row.area,priority);if(kind===1)gate?.watch(row.area);
  };
  let committed=false,partialError=null,peak=0,active=0,startupProof=null;
  const reader=U.createPartialReader({getSession:()=>cfg.session,storage:disk,transport:transport('/partial')});
  const queue=U.createPreviewQueue(3);
  const opening=store.open().then(()=>{stamp('catalogReady');committed=true;});
  const early=preview&&!warm?(async()=>{try{const startup=await reader.startup();startupProof=startup;stamp('partialAuthorized');await Promise.all(rails.slice(0,stress?rails.length:2).map((row,i)=>queue.enqueue(async()=>{active++;peak=Math.max(peak,active);try{const p=await reader.latest('library:'+row.lib.id,startup.revision);if(!committed){const shelf=V.partialShelf(startup,p,row.lib.id,10);if(shelf){row.previewRevision=startup.revision;paint(row,shelf.items,1);}}}finally{active--; }},()=>i,()=>!committed)));}catch(e){partialError=String(e);}})():Promise.resolve();
  const extension=expandPreview?(async()=>{
    await early;assertBrowser(!committed,'catalog completed before requested extension');
    const row=rails[0],startup=startupProof,previous=row.entries.map(e=>e.item);
    stamp('preview-extension-request');
    const p=await queue.enqueue(()=>reader.latest('library:'+row.lib.id,startup.revision,25),()=>-1,()=>!committed);
    const data=V.extendPartialShelf(startup,p,row.lib.id,previous);
    assertBrowser(!committed&&data?.items.length===25,'expanded prefix did not complete before catalog');
    const nodes=row.entries.map(e=>e.node);row.expanding=true;row.originalDepth=nodes.length;
    paint(row,data.items,1);row.expanding=false;row.expandedDepth=data.items.length;expandedCards=data.items.length;
    assertBrowser(nodes.every((node,i)=>row.entries[i].node===node),'extension replaced original nodes');
    stamp('preview-extension-ready');
  })():Promise.resolve();
  function assertBrowser(ok,message){if(!ok)throw Error(message);}
  await Promise.all([opening,extension]);
  const railPhases=[];
  for(const [i,row] of rails.entries()){
    const at=performance.now(),shelf=views.read('/home/shelf?libraryId='+row.lib.id+'&limit='+(row.expandedDepth||10)),readEnd=performance.now();
    paint(row,shelf.items,2);railPhases.push({i,at:(at-begin)/1000,read:(readEnd-at)/1000,paint:(performance.now()-readEnd)/1000});
    if(stress&&i+1<rails.length)await (globalThis.scheduler?.yield?globalThis.scheduler.yield():new Promise(r=>setTimeout(r,0)));
  }
  stamp('committedRails');screen.tasksSettled();
  await early;queue.close();reader.invalidate();gate?.release('finished');
  const deadline=performance.now()+40000;
  while(!marks['home-screen-all-posters']&&!marks['home-screen-timeout']&&performance.now()<deadline)await new Promise(r=>setTimeout(r,20));
  const settled=events.find(e=>e.event==='home-screen-settled');
  const resource=performance.getEntriesByType('resource').filter(e=>e.startTime>=begin&&new URL(e.name).pathname.startsWith('/Items/'));
  const result={marks,phases,workerMetrics,railPhases,posterLoader:R.stats(),previewCards,reusedCards,reusedPosters,expandedCards,expansionPreserved,longTaskTimeline:longTasks.filter(x=>x.at>=begin).map(x=>({at:(x.at-begin)/1000,duration:x.duration/1000})),gateReason:gate?.reason(),settled,peakPartial:peak,partialError,stats:store.stats(),longTasks:longTasks.filter(x=>x.at>=begin).map(x=>x.duration/1000),posterResources:resource.length,posterTransferBytes:resource.reduce((s,e)=>s+e.transferSize,0),secure:isSecureContext,viewport:{w:innerWidth,h:innerHeight,dpr:devicePixelRatio}};
  screen.stop();layout.stop();posters.stop();priority.stop();po.disconnect();await store.flush();result.durableSeconds=now();result.publishedRevision=store.revision();result.durableRevision=await disk.readRevision(cfg.session.server+':'+cfg.session.profile);return result;
 },{warm,preview,gated,worker,wireWorker,reusePreview,expandPreview,stress});
 page.off('pageerror',listener);assert.deepEqual(errors,[]);assert.equal(result.stats.rows,n,'all catalog records must be committed');assert.ok(result.settled&&result.settled.loaded===result.settled.posters&&result.settled.rails===2,JSON.stringify(result));assert.ok(result.marks['home-screen-all-posters']>=result.marks.catalogReady);assert.ok(result.peakPartial<=3);assert.equal(result.partialError,null);
 assert.ok(result.marks['home-screen-visible-all-posters']<=result.marks['home-screen-all-posters'],'visual marker missing or later than committed screen');
 if(reusePreview&&result.previewCards)assert.equal(result.reusedCards,result.previewCards,'identical preview cards were rebuilt');
 if(!reusePreview)assert.equal(result.reusedCards,0);
 const reqs=traffic.slice(at);const summary={label,rows:n,...result,requests:reqs.reduce((a,x)=>(a[x.kind]=(a[x.kind]||0)+1,a),{}),wireBytes:reqs.reduce((s,x)=>s+x.bytes,0)};
 if(warm)assert.equal((summary.requests.full||0)+(summary.requests.unchanged||0),0);
 else assert.equal((summary.requests.full||0)+(summary.requests.unchanged||0),1);
 // Offscreen rails repeat the two fixture libraries; no unique images beyond
 // the visible first two shelves may be fetched. Allow a preview then commit.
 const allowed=new Set(header.libraries.slice(0,stress?2:header.libraries.length).flatMap(lib=>data.filter(r=>r.library_ids.includes(lib.id)).slice(-Math.ceil(result.viewport.w/160)).map(r=>r.id)));
 assert.ok(reqs.filter(x=>x.kind==='poster').every(x=>allowed.has(x.id)),'unexpected offscreen poster request');
 if(expandPreview){assert.equal(result.expandedCards,25);assert.equal(result.expansionPreserved,10);assert.equal(summary.requests['latest-expanded'],1);assert.ok(result.marks['preview-extension-ready']<result.marks.catalogReady);assert.equal(result.reusedCards,35);}
 if(stress&&!warm){assert.equal(summary.requests.latest,12,'all independent previews must be requested');assert.equal(result.previewCards,120,'all 12 previews must complete');assert.equal(result.reusedCards,120,'all preview nodes must survive');assert.equal(result.peakPartial,3,'rolling concurrency must reach three');assert.equal(result.railPhases.length,12);}
 if(expectWire){assert.ok(result.marks['united-wire-worker-decoded']>0,'wire worker not used');assert.ok(result.marks['united-persist-worker-saved']>0,'worker write not used');assert.equal(result.durableRevision,result.publishedRevision);assert.ok(result.durableRevision);assert.equal(summary.requests.full,1);}
 if(expectWorker){assert.ok(result.marks['united-disk-worker-restored']>0,'dedicated worker did not restore');assert.equal(summary.requests.unchanged,1);assert.equal(summary.requests.full||0,0);}

 console.log('MF_SCREEN_BENCH '+JSON.stringify(summary));return summary;
}
// Exercise the real previewRecommendations and commitPartialProposal
// functions on actual Chromium DOM, with controlled Home dependencies.
// The full Jellyfin application itself is not part of this fixture.
async function proposalHandoff(page,mode){
 const begin=traffic.length;
 const a=home.indexOf('  function clearPartialProposalNodes('),b=home.indexOf('  // Adopt only the authenticated',a);
 const c=home.indexOf('  async function previewRecommendations('),d=home.indexOf('  function unitedRuntime(',c);
 assert.ok(a>=0&&b>a&&c>=0&&d>c);
 const outcome=await page.evaluate(async({source,mode,prefs,key,ids})=>{
  const U=window.MisioFlixUnited,V=window.MisioFlixUnitedViews,R=window.__mfRenderer,fullStore=window.__screenStore;
  const cfg=await fetch('/config').then(r=>r.json());
  const reader=U.createPartialReader({getSession:()=>cfg.session,transport:async(body,{signal})=>{
   const r=await fetch('/partial',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body),signal});
   if(!r.ok)throw Error('HTTP '+r.status);return r.json();
  }});
  let committed=false,denied=false,clicks=0;
  const state={partial:reader,partialQueue:U.createPreviewQueue(3),store:{ready:()=>committed,revision:()=>fullStore.revision()},views:V.create(fullStore)};
  const area=document.createElement('div');document.body.appendChild(area);
  const own=(tag,cls='',text='')=>{const el=document.createElement(tag);el.className=cls;el.textContent=text;return el;};
  const dependencies={
   homePreferences:prefs,homePreferencesReady:true,recommendationCatalogGeneration:1,recommendationIncludeAnime:true,recommendationAudioMode:'all',recommendationSubtitlesMode:'all',recommendationWatchMode:'all',
   retainedOrder:null,registryIdentity:()=> 'synthetic',catalogFullKey:()=> 'proposals',homeViewSaved:()=>({rails:new Map([[key,{mode}]])}),
   partialCurrent:s=>s===state&&!committed&&!denied,partialStartup:async()=>{const p=await reader.startup();return {...p,metadata:{...p.metadata,carouselRules:prefs}};},
   unitedSessionAlive:()=>!denied,authorizedProposalOrder:()=>null,compactId:x=>x,SHELF_LIMIT:10,own,
   append:(el,...children)=>el.append(...children),nativeItemsContainer:cls=>own('div',cls),partialPriority:()=>0,
   retainedRecommendationPool:(_key,pool)=>pool,
   makeCard:item=>{const card=own('article','mf-home-card');card.append(R.makePoster(item));card.addEventListener('click',()=>clicks++);return card;},
   historyCard:item=>own('article','mf-home-card',item.title),
   shelfArrows:()=>({prev:own('button','','‹'),next:own('button','','›')}),
   shelfNearEnd:(el,n)=>el.scrollLeft+el.clientWidth>=el.scrollWidth-n,noteStartupRail:()=>{},
   stopUnitedPartial:()=>{denied=true;area.replaceChildren();}
  };
  const api=new Function(...Object.keys(dependencies),source+';return {previewRecommendations,commitPartialProposal,clearPartialProposalNodes};')(...Object.values(dependencies));
  try{
   await api.previewRecommendations(state,area,()=>true);
   const preview=state.partialProposalCards?.get(key);if(!preview||preview.entries.length!==10)throw Error('missing real proposal preview');
   const original=preview.entries.map(e=>e.node),left=preview.scroll.scrollWidth-preview.scroll.clientWidth;
   preview.scroll.scrollLeft=left;
   const at=performance.now();preview.scroll.dispatchEvent(new Event('scroll'));preview.scroll.dispatchEvent(new Event('scroll'));
   const until=performance.now()+5000;while(preview.entries.length<25&&performance.now()<until)await new Promise(r=>setTimeout(r,10));
   if(preview.entries.length!==25||!original.every((n,i)=>preview.entries[i].node===n))throw Error('proposal expansion replaced existing nodes');
   const seconds=(performance.now()-at)/1000,allNodes=preview.entries.map(e=>e.node),scrollBefore=preview.scroll.scrollLeft;
   const pool=ids.map(id=>fullStore.get(id)),proof=state.partialProposalOrders.orders.get(key);
   const ordered=mode==='random'?V.adoptSeededProposalOrder(pool,pool,proof,U.sha256):pool.slice().reverse();
   if(!ordered)throw Error('failed exact random seed handoff');
   committed=true;state.partialQueue.close();reader.invalidate();
   const section=own('section'),scroll=own('div','mf-home-shelf-scroll');section.append(scroll);document.body.append(section);
   const row={section,scroll,mode,matching:pool,ordered,offset:0,needsLoad:true,busy:false,renderedCards:new Map(),rail:{record(){}}};
   const adopted=api.commitPartialProposal(state,row,key),sameNodes=allNodes.every((n,i)=>scroll.children[i]===n);
   original[0].dispatchEvent(new Event('click'));
   const outcome={mode,seconds,adopted,sameNodes,depth:row.offset,hasMore:row.hasMore,scrollPreserved:row.syncScroll===scrollBefore,clicks};
   section.remove();return outcome;
  }finally{state.partialQueue.close();reader.invalidate();api.clearPartialProposalNodes(state);area.remove();}
 },{source:home.slice(a,b)+'\n'+home.slice(c,d),mode,prefs:proposalPrefs,key:proposalKey,ids:proposalPool.map(r=>r.id)});
 assert.ok(outcome.adopted&&outcome.sameNodes&&outcome.scrollPreserved&&outcome.hasMore);
 assert.equal(outcome.depth,25);assert.equal(outcome.clicks,1);
 const reqs=traffic.slice(begin);assert.equal(reqs.filter(x=>x.kind==='proposal-'+mode+'-10').length,1);assert.equal(reqs.filter(x=>x.kind==='proposal-'+mode+'-25').length,1);
 console.log('MF_PROPOSAL_HANDOFF '+JSON.stringify({...outcome,viewport:page.viewportSize(),rankRequests:2}));
}
(async()=>{await new Promise(r=>server.listen(0,'127.0.0.1',r));const origin='http://mf-screen.test:'+server.address().port;
 const desktop={viewport:{width:800,height:600},dpr:1},mobile={viewport:{width:320,height:600},dpr:2,cpu:4};
 const reference=process.env.MF_SCREEN_REFERENCE_CATALOG;
 try{
  if(scale){
   compressed=true;
   for(const device of (stress?[{...mobile,cpu:6}]:[desktop,mobile])){
    const dir=fs.mkdtempSync(path.join(os.tmpdir(),'mf-f4a-scale-'));let browser;
    try{
     browser=await launch(dir,device);
     await memoryRun(browser.page,dir,()=>run(browser.page,origin,stress?'stress-cold':'scale-cold',{gated:!!device.cpu,wireWorker:true,expectWire:true}));
     await run(browser.page,origin,stress?'stress-ram':'scale-ram',{warm:true});await browser.ctx.close();browser=null;
     browser=await launch(dir,device);await run(browser.page,origin,stress?'stress-restore':'scale-restore',{expectWorker:true});
    }finally{if(browser)await browser.ctx.close();fs.rmSync(dir,{recursive:true,force:true});}
   }
   return;
  }
  for(const device of [desktop,mobile]){
   const samples=3;
   for(let i=0;i<samples;i++){
    const dir=fs.mkdtempSync(path.join(os.tmpdir(),'mf-f3a-'));let browser;
    try{
     serverDelay=0;browser=await launch(dir,device);await run(browser.page,origin,'cold');await run(browser.page,origin,'warm-ram',{warm:true});await browser.ctx.close();
     browser=await launch(dir,device);await run(browser.page,origin,'indexeddb-restart');await browser.ctx.close();browser=null;
    }finally{if(browser)await browser.ctx.close();fs.rmSync(dir,{recursive:true,force:true});}
   }
  }
  // Paired cold starts on the same runner. gzip is a fixture-only HTTP
  // encoding, not a claim about Jellyfin middleware or production security.
  compressed=true;
  for(const device of [desktop,mobile]){
   const samples=3;
   for(let i=0;i<samples;i++){
    const dir=fs.mkdtempSync(path.join(os.tmpdir(),'mf-f3b-gzip-'));let browser;
    try{serverDelay=0;browser=await launch(dir,device);await run(browser.page,origin,'cold-gzip');}
    finally{if(browser)await browser.ctx.close();fs.rmSync(dir,{recursive:true,force:true});}
   }
  }
  for(let i=0;i<3;i++){
   const dir=fs.mkdtempSync(path.join(os.tmpdir(),'mf-f3b-gate-'));let browser;
   try{serverDelay=0;browser=await launch(dir,mobile);await run(browser.page,origin,'cold-gzip-gated',{gated:true});}
   finally{if(browser)await browser.ctx.close();fs.rmSync(dir,{recursive:true,force:true});}
  }
  // Paired cold gzip starts with the same preview priority. Separate fresh
  // profiles; alternate order to limit runner drift.
  if(reference)for(const device of [desktop,mobile])for(let i=0;i<3;i++){
   for(const old of (i%2?[false,true]:[true,false])){
    const dir=fs.mkdtempSync(path.join(os.tmpdir(),'mf-f3b4b-cold-'));let browser;
    try{
     referenceCatalog=old?reference:null;browser=await launch(dir,device);
     const result=await run(browser.page,origin,old?'cold-wire-reference':'cold-wire-current',{gated:!!device.cpu,wireWorker:true,expectWire:true});
     if(!old){assert.ok(result.marks['united-disk-worker-first-batch']>0);assert.ok(result.marks['united-disk-worker-first-batch']<result.marks['united-wire-worker-decoded']);await browser.ctx.close();browser=await launch(dir,device);await run(browser.page,origin,'cold-wire-durable-restore',{expectWorker:true});}
    }finally{referenceCatalog=null;if(browser)await browser.ctx.close();fs.rmSync(dir,{recursive:true,force:true});}
   }
  }
  // Separate memory-only runs: full browser process tree PSS and page
  // heap/backing storage. Sampled peaks are lower bounds, not exact maxima.
  if(reference)for(const device of [desktop,mobile])for(const old of [true,false]){
   const dir=fs.mkdtempSync(path.join(os.tmpdir(),'mf-f3b4c-memory-'));let browser;
   try{
    referenceCatalog=old?reference:null;browser=await launch(dir,device);
    console.log('MF_COLD_PEAK_VARIANT '+JSON.stringify({label:old?'peak-reference':'peak-current',viewport:device.viewport}));
    await memoryRun(browser.page,dir,()=>run(browser.page,origin,old?'peak-reference':'peak-current',{gated:!!device.cpu,wireWorker:true,expectWire:true}));
   }finally{referenceCatalog=null;if(browser)await browser.ctx.close();fs.rmSync(dir,{recursive:true,force:true});}
  }
  // Separate tests with a deliberate 2s full-response delay.
  for(const device of [desktop,mobile]){
   const dir=fs.mkdtempSync(path.join(os.tmpdir(),'mf-f3b6b-expand-'));let browser;
   try{serverDelay=2000;browser=await launch(dir,device);await run(browser.page,origin,'preview-extension',{gated:!!device.cpu,wireWorker:true,expectWire:true,expandPreview:true});
    await browser.page.addScriptTag({url:origin+'/catalog-rules.js'});
    for(const mode of ['latest','random'])await proposalHandoff(browser.page,mode);
   }
   finally{serverDelay=0;if(browser)await browser.ctx.close();fs.rmSync(dir,{recursive:true,force:true});}
  }
  compressed=false;
  // Same saved format-3 database, same runner, alternating restore order.
  // Reference always seeds the data to verify backwards compatibility.
  if(reference)for(const device of [desktop,mobile])for(let i=0;i<3;i++){
   const dir=fs.mkdtempSync(path.join(os.tmpdir(),'mf-f3b3-restore-'));let browser;
   try{
    referenceCatalog=reference;browser=await launch(dir,device);
    await run(browser.page,origin,'restore-seed-reference');await browser.ctx.close();browser=null;
    const variants=['restore-reference','restore-current','restore-local'];
    for(const label of [...variants.slice(i),...variants.slice(0,i)]){
     referenceCatalog=label==='restore-reference'?reference:null;browser=await launch(dir,device);
     const result=await run(browser.page,origin,label,{worker:label!=='restore-local',expectWorker:label!=='restore-local'});
     if(label==='restore-current'){assert.ok(result.workerMetrics.transferBytes>0,'missing transferable payload measurement');assert.ok(result.marks['united-disk-worker-first-batch']<result.marks['united-disk-worker-restored']);}
     assert.equal(result.requests.unchanged,1);assert.equal(result.requests.full||0,0);
     const cdp=await browser.ctx.newCDPSession(browser.page);
     const before=await cdp.send('Runtime.getHeapUsage');await cdp.send('HeapProfiler.collectGarbage');const after=await cdp.send('Runtime.getHeapUsage');await cdp.detach();
     console.log('MF_RESTORE_HEAP '+JSON.stringify({label:result.label,viewport:result.viewport,usedBytes:before.usedSize,afterGcBytes:after.usedSize,backingStorageBytes:before.backingStorageSize??null,afterGcBackingStorageBytes:after.backingStorageSize??null}));
     await browser.ctx.close();browser=null;
    }
   }finally{referenceCatalog=null;if(browser)await browser.ctx.close();fs.rmSync(dir,{recursive:true,force:true});}
  }
  // Actual worker cancellation and fallback on the same origin. A denied
  // exchange cannot publish the locally verified generation.
  {
   const dir=fs.mkdtempSync(path.join(os.tmpdir(),'mf-f3b4-worker-'));let browser;
   try{
    browser=await launch(dir,desktop);await run(browser.page,origin,'worker-test-seed');
    const outcome=await browser.page.evaluate(async()=>{
     const U=window.MisioFlixUnited,cfg=await fetch('/config').then(r=>r.json()),key=cfg.session.server+':'+cfg.session.profile;
     const disk=U.indexedDBStorage({dbName:'mf-f3a-screen',worker:true}),c=new AbortController();
     const job=disk.readVerified(key,c.signal);c.abort();let aborted=false;try{await job;}catch(e){aborted=/superseded/.test(e.message);}
     const candidate=await disk.readVerified(key,new AbortController().signal);
     const immutable=!!candidate&&Object.isFrozen(candidate.header)&&Object.isFrozen(candidate.entries.values().next().value.row);
     const deniedStore=U.create({getSession:()=>cfg.session,storage:disk,transport:async()=>{throw Error('HTTP 403');}});
     let workerDenied=false;try{await deniedStore.open();}catch(e){workerDenied=/403/.test(e.message)&&!deniedStore.ready();}
     const Original=window.Worker;let fallback=false,blockedReady=false;
     try{
      window.Worker=class{constructor(){throw Error('blocked worker');}};
      fallback=(await disk.readVerified(key,new AbortController().signal))===undefined;
      const store=U.create({getSession:()=>cfg.session,storage:disk,transport:async()=>{throw Error('HTTP 403');}});
      try{await store.open();}catch(e){blockedReady=/403/.test(e.message)&&!store.ready();}
     }finally{window.Worker=Original;}
     const wireDisk=U.indexedDBStorage({dbName:'mf-f3a-screen',wireWorker:true});
     // Use the already restored exact canonical records for a real worker
     // decode test. Corrupt only one checksum, never the active snapshot.
     const full={schemaVersion:U.SCHEMA,mode:'full',baseRevision:null,revision:candidate.revision,headerJson:candidate.headerJson,count:candidate.entries.size,changed:[...candidate.entries.values()].map(({id,hash,json})=>({id,hash,json})),removed:[],...(candidate.carouselViews?{carouselViews:[...candidate.carouselViews].map(([key,membersJson])=>({key,membersJson})),removedCarouselViews:[]}:{}),sourceRevision:123,accessRevision:456,reconciliationPending:true};
     const validBlob=new Blob([JSON.stringify(full)]),wire=await wireDisk.decodeFull(key,validBlob,new AbortController().signal);
     const wireValid=wire.state.revision===candidate.revision&&wire.response.sourceRevision===123&&wire.response.accessRevision===456&&wire.response.reconciliationPending;
     full.changed[full.changed.length-1].hash='a'.repeat(64);let wireCorrupt=false;
     // Use an empty in-memory adapter to avoid reading the existing seed.
     const isolated=U.create({getSession:()=>cfg.session,storage:{read:async()=>null,decodeFull:wireDisk.decodeFull},transport:async()=>new Blob([JSON.stringify(full)])});
     try{await isolated.open();}catch(e){wireCorrupt=/checksum/.test(e.message)&&!isolated.ready();}
     full.changed[full.changed.length-1].hash=candidate.entries.get(full.changed[full.changed.length-1].id).hash;
     full.revision='a'.repeat(64);let wireManifest=false;
     const manifestStore=U.create({getSession:()=>cfg.session,storage:{read:async()=>null,decodeFull:wireDisk.decodeFull},transport:async()=>new Blob([JSON.stringify(full)])});
     try{await manifestStore.open();}catch(e){wireManifest=/manifest checksum/.test(e.message)&&!manifestStore.ready();}
     const wc=new AbortController(),pending=wireDisk.decodeFull(key,validBlob,wc.signal);wc.abort();let wireAbort=false;try{await pending;}catch(e){wireAbort=/superseded/.test(e.message);}
     let wireFallback=false;
     try{window.Worker=class{constructor(){throw Error('blocked worker');}};wireFallback=(await wireDisk.decodeFull(key,validBlob,new AbortController().signal))===undefined;}finally{window.Worker=Original;}
     return {aborted,immutable,workerDenied,fallback,blockedReady,wireValid,wireCorrupt,wireManifest,wireAbort,wireFallback};
    });
    assert.deepEqual(outcome,{aborted:true,immutable:true,workerDenied:true,fallback:true,blockedReady:true,wireValid:true,wireCorrupt:true,wireManifest:true,wireAbort:true,wireFallback:true});
    console.log('MF_WORKER_SAFETY '+JSON.stringify(outcome));
   }finally{if(browser)await browser.ctx.close();fs.rmSync(dir,{recursive:true,force:true});}
  }
  const dir=fs.mkdtempSync(path.join(os.tmpdir(),'mf-f3a-slow-'));let browser;try{serverDelay=1000;browser=await launch(dir,desktop);await run(browser.page,origin,'synthetic-server-delay');}finally{if(browser)await browser.ctx.close();fs.rmSync(dir,{recursive:true,force:true});}
 }finally{await new Promise(r=>server.close(r));}
})().catch(e=>{console.error(e);process.exitCode=1;});
