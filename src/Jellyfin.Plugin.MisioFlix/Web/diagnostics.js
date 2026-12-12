/* MisioFlix: opt-in, bounded diagnostics; no request payloads or credentials. */
(function (root, factory) {
  if (typeof module === 'object' && module.exports) module.exports = factory();
  else if(!root.MisioFlixDiagnostics) root.MisioFlixDiagnostics = factory();
})(typeof globalThis !== 'undefined' ? globalThis : this, function () {
  'use strict';
  const operations = Object.freeze(['united.persistPrepare','united.persistTransaction','united.responseHeaders','united.responseJson','united.decodeHeader','united.decodeRecords','united.decodeRelations','united.decodeCarousels','united.decodeManifest','united.persist','united.diskRead','united.diskDecode','united.diskWorker','united.diskWorkerFreeze','united.diskWorkerUnpack','united.wireWorker','united.wireWorkerUnpack','united.persistWorker','united.transport','united.wireDecode','united.publish','united.publishImpact','united.publishListeners','united.viewFilter','united.viewSort','catalog', 'recommendations', 'carouselRender', 'filterChange', 'playHandoff', 'recommendationCards', 'client.markSections', 'client.markCards', 'client.syncPrimaryPoster', 'client.flushMetadata', 'client.queueMetadata', 'client.drainMetadataPaint', 'client.observeVisible', 'client.IntersectionObserver.1', 'client.mfDecorateFolders', 'client.IntersectionObserver.2', 'client.decorate', 'client.MutationObserver.3', 'library-scroll.verifyNativeQuery', 'library-scroll.reset', 'library-scroll.configure', 'library-scroll.loadMore', 'library-scroll.buildCards', 'library-scroll.appendCards', 'library-scroll.queueAdded', 'library-scroll.reconcile', 'library-scroll.MutationObserver.1', 'local-watch.paint', 'local-watch.paintSearchRows', 'local-watch.refresh', 'language-flags.paint', 'language-flags.flush', 'language-flags.scan', 'language-flags.IntersectionObserver.1', 'language-flags.MutationObserver.2', 'mal.decorateMalEpisodeFrames', 'mal.decorateMalCards', 'mal.request', 'mal.renderArchive', 'mal.renderEntry', 'mal.syncDetails', 'mal.tick', 'mal.MutationObserver.1', 'details.syncAnimeDetailsControls', 'details.loadQuick', 'details.loadViewingHistory', 'details.update', 'details.MutationObserver.1', 'details.MutationObserver.2', 'home.IntersectionObserver.1', 'own-library.fetchBatch', 'own-library.renderWindow', 'own-library.readWindow', 'own-library.commitWindow', 'listing.fetchBatch', 'listing.renderWindow', 'listing.readWindow', 'listing.commitWindow', 'home.renderCard', 'home.paintWatchlistShelf', 'home.loadShelf', 'home.paintSearchResults', 'home.appendMoreResults', 'home.refreshGenreCounts', 'home.loadSearch', 'home.fetchRecommendationCardBatch', 'home.loadRecommendationPage', 'home.paintRecommendationSets', 'home.IntersectionObserver.2', 'home.renderLibraryRows', 'home.IntersectionObserver.3', 'home.mount', 'home.reconcile', 'home.MutationObserver.4', 'appearance.apply', 'appearance.refreshPreview', 'appearance.ResizeObserver.1', 'marks.posterContent', 'marks.nativePosterContent', 'marks.IntersectionObserver.1', 'local-watch.MutationObserver.1', 'client.MutationObserver.4', 'home.MutationObserver.5', 'details.ResizeObserver.3']);
  function createDiagnostics({ enabled = false, capacity = 256, clock = () => performance.now() } = {}) {
    if (!Number.isInteger(capacity) || capacity < 1 || capacity > 4096) throw new RangeError('capacity');
    const bins = new Map();
    let active = Boolean(enabled), generation = 0, hits = 0, misses = 0, apiErrors = 0;
    function reset() { generation++; bins.clear(); hits = misses = apiErrors = 0; }
    function setEnabled(value) { const next = Boolean(value); if (next !== active) { reset(); active = next; } }
    function record(operation, duration, cache = 'unknown') {
      if (!active || !operations.includes(operation) || !['cold','warm','unknown'].includes(cache) || !Number.isFinite(duration) || duration < 0) return;
      const key = operation + ':' + cache;
      let bin = bins.get(key);
      if (!bin) { bin = { values: [], cursor: 0, count: 0 }; bins.set(key, bin); }
      if (bin.values.length < capacity) bin.values.push(duration);
      else { bin.values[bin.cursor] = duration; bin.cursor = (bin.cursor + 1) % capacity; }
      bin.count++;
    }
    function start(operation, cache = 'unknown') {
      if (!active || !operations.includes(operation)) return () => {};
      const started = clock(), current = generation;
      let ended = false;
      return () => { if (ended) return; ended = true; if (current === generation && active) record(operation, clock() - started, cache); };
    }
    function cacheResult(hit) { if (!active) return; if (hit === true) hits++; else if (hit === false) misses++; }
    function apiError() { if (active) apiErrors++; }
    function snapshot() {
      const metrics = [];
      for (const operation of operations) for (const cache of ['cold','warm','unknown']) {
        const bin = bins.get(operation + ':' + cache); if (!bin) continue;
        const sorted = [...bin.values].sort((a,b) => a-b), n = sorted.length;
        metrics.push({ operation, cache, totalCount: bin.count, sampleCount: n,
          meanMs: sorted.reduce((a,b) => a+b, 0)/n, maxMs: sorted[n-1], p95Ms: sorted[Math.ceil(n*0.95)-1] });
      }
      return { schemaVersion: 1, enabled: active, sampleCapacityPerMetric: capacity, metrics,
        cache: { hits, misses, hitRate: hits+misses ? hits/(hits+misses) : null }, apiErrors };
    }
    return Object.freeze({ setEnabled, reset, start, record, cacheResult, apiError, snapshot, exportJson: () => JSON.stringify(snapshot(), null, 2) });
  }
  // Session-only browser sampler. No global interception, identifiers or raw URLs.
  function routeKind(hash) {
    const path=String(hash||'').split('?')[0].toLowerCase();
    if(path==='#/home'&&new URLSearchParams(String(hash||'').split('?')[1]||'').has('mfLibrary'))return 'own-library';
    if (/^#\/?home(?:\/|$)/.test(path))return 'home';
    if (/^#\/?(?:list|movies|tv|music|boxsets|mixed|library)(?:\/|$)/.test(path))return 'library';
    if (/^#\/?details(?:\/|$)/.test(path))return 'details';
    if (/^#\/?search(?:\/|$)/.test(path))return 'search';
    if (/^#\/?(?:video|playback|player)(?:\/|$)/.test(path))return 'player';
    if (/^#\/?(?:dashboard|configurationpage|settings|plugins)(?:\/|$)/.test(path))return 'admin';
    return 'other';
  }
  const mfEndpoints=['catalog/sync','catalog','overlays','local-watch','language-flags','rating-offers','viewing-history','item','resume','resume/active','home/libraries','home/shelf','home/shelves','home/carousel-facts','home/finish-facts','home/recommendation-cards','home/library-cards','home/recommendation-genres','home/recommendation-options','home/recommendation-watch-status','home/resume','home/history-index','home/watchlist','home/preferences','home/carousel-layout','home/collections','home/viewing-statistics','home/pending-mal','mal/item','mal/status','mal/resolve','mal/connection','mal/update','mal/archive/status','mal/archive/watch-status','diagnostics'];
  function resourceKind(name,base,initiator) {
    let url;try{url=new URL(name,base);}catch{return 'other';}
    try{if(url.origin!==new URL(base).origin)return 'external';}catch{return 'other';}
    const p=url.pathname.toLowerCase();
    const m=p.match(/\/misioflix\/api\/([^?#]+)/);
    if(m){const endpoint=mfEndpoints.filter(x=>m[1]===x||m[1].startsWith(x+'/')).sort((a,b)=>b.length-a.length)[0];return endpoint?'mf:'+endpoint:'mf:other';}
    if(/\/items\/[^/]+\/images\//.test(p))return 'jf:image';
    if(/\/(?:videos|audio)\//.test(p)||/\.(?:m3u8|ts|m4s)$/.test(p))return 'jf:media';
    if(/\/(?:users\/[^/]+\/)?items(?:\/|$)/.test(p))return 'jf:items';
    if(/\/sessions(?:\/|$)/.test(p))return 'jf:sessions';
    if(/\/misioflix\/assets\//.test(p))return 'mf:asset';
    if(/\/jellyfinenhanced\//.test(p))return 'je:asset-api';
    if(/\/javascriptinjector\//.test(p))return 'injector:asset-api';
    if(initiator==='img')return 'image:other';
    if(['script','link','css','font'].includes(initiator))return 'web:asset';
    return 'other';
  }
  // Opt-in per-home-mount milestones, sampled at the next layout frame.
  // "Visible" means an intersecting rendered box, not image download or paint.
  function createHomeStartupProbe(win,mount,emit,valid=()=>true){
    const start=win.performance.now(),pending=new Map(),seen=new Set();let frame=0,stopped=false;
    const mark=(event,counts={})=>{if(stopped||!valid()||seen.has(event))return;seen.add(event);emit(event,{mount,elapsedMs:Math.max(0,Math.round(win.performance.now()-start)),...counts});};
    function intersects(rect,clip){return rect.width>0&&rect.height>0&&rect.right>clip.left&&rect.left<clip.right&&rect.bottom>clip.top&&rect.top<clip.bottom;}
    function check(){
      frame=0;if(stopped||!valid()||win.document?.hidden)return;
      const viewport={left:0,top:0,right:win.innerWidth,bottom:win.innerHeight};
      for(const [area,kind] of pending){
        if(!area.isConnected){pending.delete(area);continue;}
        const r=area.getBoundingClientRect();
        if(!intersects(r,viewport))continue;
        const clip={left:Math.max(r.left,0),top:Math.max(r.top,0),right:Math.min(r.right,viewport.right),bottom:Math.min(r.bottom,viewport.bottom)};
        const card=Array.from(area.querySelectorAll('.mf-home-card,.mf-home-resume-card')).find(node=>node.isConnected&&intersects(node.getBoundingClientRect(),clip)&&(!node.checkVisibility||node.checkVisibility({checkOpacity:true,checkVisibilityCSS:true})));
        if(!card)continue;
        mark('home-first-card',{railKind:kind});
        if(kind===1)mark('home-first-preview-rail',{railKind:kind});
        if(kind===2)mark('home-first-complete-rail',{railKind:kind});
        pending.delete(area);
      }
    }
    function note(area,kind){if(stopped||!valid()||!area||seen.has('home-first-card')&&seen.has('home-first-complete-rail')&&(kind!==1||seen.has('home-first-preview-rail')))return;
      pending.set(area,kind);if(!frame)frame=win.requestAnimationFrame(check);}
    mark('home-mount');
    return {mark,note,stop(){stopped=true;if(frame)win.cancelAnimationFrame(frame);frame=0;pending.clear();}};
  }
  // Geometry includes clipping scroll containers; never promotes an image
  // merely because the browser's lazy-loading distance includes it.
  // Use the full image box, not its visible fraction. Quantization keeps
  // URLs stable across small layout/zoom differences; keep portrait width
  // sufficient even when appearance switches to a landscape container.
  function primaryPosterHeight(bounds,dpr){
    const w=Number(bounds?.width),h=Number(bounds?.height),density=Number(dpr);
    if(!(w>0&&h>0&&Number.isFinite(w)&&Number.isFinite(h)&&density>0&&Number.isFinite(density)))return 480;
    const required=Math.ceil(Math.max(h,w*1.5)*density);
    return [120,160,240,320,480,640,720,800,960,1200,1440,1920].find(size=>size>=required)||1920;
  }
  // Only MisioFlix-owned images/decorations, not Jellyfin's native artwork.
  function nativePosterSize(bounds,dpr,mode='height',fallback=480){
    const w=Number(bounds?.width),h=Number(bounds?.height),density=Number(dpr);
    if(!(w>0&&h>0&&density>0&&Number.isFinite(w)&&Number.isFinite(h)&&Number.isFinite(density)))return fallback;
    if(mode==='height')return primaryPosterHeight(bounds,density);
    const required=Math.ceil((mode==='width'?Math.max(w,h*16/9):Math.max(h,w*9/16))*density);
    return [120,160,240,320,480,640,720,800,960,1200,1440,1920].find(size=>size>=required)||1920;
  }
  const nativePosterLoaders=new WeakMap();
  function createNativePosterLoader(win){
    if(typeof win.IntersectionObserver!=='function'||typeof win.MutationObserver!=='function'||!win.document?.documentElement)return null;
    const doc=win.document,root=doc.documentElement,selector='[data-mf-native-poster-pending]';
    const tasks=new WeakMap(),observed=new Set();let stopped=false;
    const stats={assigned:0,rejected:0,detached:0};
    function unwatch(node){if(observed.delete(node))io.unobserve(node);}
    function watch(node){if(tasks.has(node)&&root.contains(node)&&!observed.has(node)){observed.add(node);io.observe(node);}}
    function visit(node,fn){if(node.nodeType!==1)return;if(tasks.has(node))fn(node);for(const n of node.querySelectorAll(selector))if(tasks.has(n))fn(n);}
    const io=new win.IntersectionObserver(entries=>{
      for(const entry of entries){
        const node=entry.target,task=tasks.get(node);
        if(!task||!root.contains(node)){unwatch(node);continue;}
        if(!task.valid()){tasks.delete(node);delete node.dataset.mfNativePosterPending;unwatch(node);stats.rejected++;continue;}
        if(doc.hidden||!entry.isIntersecting||entry.intersectionRect.width<=0||entry.intersectionRect.height<=0)continue;
        if(node.checkVisibility&&!node.checkVisibility({checkOpacity:true,checkVisibilityCSS:true}))continue;
        tasks.delete(node);delete node.dataset.mfNativePosterPending;unwatch(node);
        task.assign(entry.boundingClientRect);stats.assigned++;
      }
    },{root:null,rootMargin:'0px',threshold:[0,0.00001]});
    const mo=new win.MutationObserver(records=>{
      for(const record of records)for(const node of record.removedNodes)visit(node,n=>{if(!root.contains(n)){unwatch(n);stats.detached++;}});
      for(const record of records)for(const node of record.addedNodes)visit(node,watch);
    });
    mo.observe(root,{childList:true,subtree:true});
    function resume(){if(!doc.hidden)for(const node of observed){io.unobserve(node);io.observe(node);}}
    doc.addEventListener('visibilitychange',resume);
    return {defer(node,assign,valid){if(stopped)return false;tasks.set(node,{assign,valid});node.dataset.mfNativePosterPending='1';watch(node);return true;},stats:()=>({...stats,observed:observed.size}),stop(){stopped=true;mo.disconnect();io.disconnect();observed.clear();doc.removeEventListener('visibilitychange',resume);}};
  }
  function deferNativePoster(win,node,assign,valid=()=>true){
    let loader=nativePosterLoaders.get(win);
    if(!loader){loader=createNativePosterLoader(win);if(loader)nativePosterLoaders.set(win,loader);}
    return loader?loader.defer(node,assign,valid):false;
  }
  function posterAreaClip(win,area,viewport=null,verticalScroller=null,bounds=null){
    if(!area?.isConnected||win.document?.hidden)return null;
    const r=bounds||area.getBoundingClientRect();
    const v=viewport||{left:0,top:0,right:win.innerWidth,bottom:win.innerHeight};
    let clip={left:Math.max(r.left,v.left),top:Math.max(r.top,v.top),right:Math.min(r.right,v.right),bottom:Math.min(r.bottom,v.bottom)};
    if(area.clientWidth>0){clip.left=Math.max(clip.left,r.left+(area.clientLeft||0));clip.right=Math.min(clip.right,r.left+(area.clientLeft||0)+area.clientWidth);}
    if(area.clientHeight>0){clip.top=Math.max(clip.top,r.top+(area.clientTop||0));clip.bottom=Math.min(clip.bottom,r.top+(area.clientTop||0)+area.clientHeight);}
    for(let n=area.parentElement;n&&n!==win.document?.documentElement;n=n.parentElement){
      const style=win.getComputedStyle?.(n);if(!style)continue;
      const r=n.getBoundingClientRect();
      if(/^(auto|scroll|hidden|clip|overlay)$/.test(style.overflowX)){clip.left=Math.max(clip.left,r.left+n.clientLeft);clip.right=Math.min(clip.right,r.left+n.clientLeft+n.clientWidth);}
      if(n!==verticalScroller&&/^(auto|scroll|hidden|clip|overlay)$/.test(style.overflowY)){clip.top=Math.max(clip.top,r.top+n.clientTop);clip.bottom=Math.min(clip.bottom,r.top+n.clientTop+n.clientHeight);}
    }
    return clip.right<=clip.left||clip.bottom<=clip.top?null:clip;
  }
  function visiblePosterCards(win,area,knownClip=undefined){
    const clip=knownClip===undefined?posterAreaClip(win,area):knownClip;if(!clip)return [];
    const visible=(r,c)=>r.width>0&&r.height>0&&Math.min(r.right,c.right)>Math.max(r.left,c.left)&&Math.min(r.bottom,c.bottom)>Math.max(r.top,c.top);
    const cards=[];
    for(const node of area.querySelectorAll('.mf-home-card,.mf-home-resume-card')){
      if(!node.isConnected||!visible(node.getBoundingClientRect(),clip)||node.checkVisibility&&!node.checkVisibility({checkOpacity:true,checkVisibilityCSS:true}))continue;
      const img=node.querySelector('img.mf-home-cover,.mf-home-resume-poster img');
      // Cards without a poster are counted as missing; collection mosaics
      // and decorative images do not masquerade as a primary poster.
      const bounds=img?img.getBoundingClientRect():null;
      if(img&&!visible(bounds,clip))continue;
      cards.push({node,img,bounds});
    }
    return cards;
  }
  // Delay source assignment, not card creation. IntersectionObserver accounts
  // for both horizontal shelf clipping and vertical scrolling. Weak metadata
  // survives temporary detachment without retaining discarded card DOM.
  // Resolution upgrades are dormant until an actual layout change. Keep the
  // original image mounted, only admit visible upgrades, and bound new work.
  function createPosterBudget(){
    let active=0,peak=0;const subscribers=new Set();
    return {available:()=>2-active,stats:()=>({active,peak,limit:2}),subscribe(fn){subscribers.add(fn);return ()=>subscribers.delete(fn);},acquire(){
      if(active>=2)return null;active++;peak=Math.max(peak,active);let released=false;
      return ()=>{if(released)return;released=true;active--;for(const fn of subscribers)fn();};
    }};
  }
  function createPosterUpgradeLoader(win,{allowUpgrade=()=>true,budget=createPosterBudget()}={}){
    if(typeof win.IntersectionObserver!=='function'||typeof win.MutationObserver!=='function'||!win.document?.documentElement)return null;
    const doc=win.document,root=doc.documentElement,selector='[data-mf-poster-upgrade]';
    const tasks=new WeakMap(),observed=new Set(),shown=new Set(),active=new Map(),controllers=new Map(),attempted=new WeakMap();
    let io=null,mo=null,timer=0,frame=0,revision=0,stopped=false,changing=false,waitingBudget=false;
    const events=['resize','orientationchange','misioflix-appearance-changed'];
    const stats={scans:0,started:0,completed:0,failedOrSkipped:0,peak:0};
    function unwatch(link){if(observed.delete(link))io?.unobserve(link);shown.delete(link);if(controllers.has(link)){attempted.delete(link);controllers.get(link).abort();}}
    function watch(link){if(io&&root.contains(link)&&tasks.has(link)&&!observed.has(link)){observed.add(link);io.observe(link);}}
    function visit(node,fn){if(node.nodeType!==1)return;if(tasks.has(node))fn(node);for(const link of node.querySelectorAll(selector))if(tasks.has(link))fn(link);}
    function schedule(){if(!stopped&&!changing&&!doc.hidden&&!frame)frame=win.requestAnimationFrame(drain);}
    function permitted(){const c=win.navigator?.connection;return !doc.hidden&&!c?.saveData&&!['slow-2g','2g'].includes(c?.effectiveType)&&allowUpgrade();}
    function requirement(link,task){
      if(!root.contains(link)||!task.valid()||link.checkVisibility&&!link.checkVisibility({checkOpacity:true,checkVisibilityCSS:true}))return 0;
      const bounds=link.getBoundingClientRect();
      if(!posterAreaClip(win,link,null,null,bounds))return 0;
      return task.needed(bounds);
    }
    function drain(){
      frame=0;if(stopped||changing||active.size>=2||!permitted())return;
      if(!budget.available()){waitingBudget=true;return;}waitingBudget=false;
      const selected=[];
      for(const link of shown){
        if(!root.contains(link)){unwatch(link);continue;}
        if(active.has(link))continue;
        const task=tasks.get(link);if(!task)continue;
        const height=requirement(link,task),last=attempted.get(link);
        if(!height||last?.revision===revision&&last.height>=height)continue;
        selected.push({link,task,height});if(selected.length>=Math.min(2-active.size,budget.available()))break;
      }
      for(const {link,task,height} of selected){
        if(active.size>=2)break;
        const lease=budget.acquire();if(!lease){waitingBudget=true;break;}
        attempted.set(link,{revision,height});active.set(link,task);const controller=new AbortController();controllers.set(link,controller);
        stats.started++;stats.peak=Math.max(stats.peak,active.size);
        const valid=()=>{if(stopped||controller.signal.aborted||doc.hidden||active.get(link)!==task||tasks.get(link)!==task||changing)return false;const required=requirement(link,task);return required>0&&required<=height;};
        Promise.resolve().then(()=>task.run(height,valid,controller.signal)).then(ok=>{if(ok)stats.completed++;else stats.failedOrSkipped++;},()=>{stats.failedOrSkipped++;}).finally(()=>{controllers.delete(link);active.delete(link);lease();schedule();});
      }
    }
    function refresh(){
      timer=0;if(stopped||doc.hidden){changing=false;return;}
      changing=false;stats.scans++;
      if(!io){
        io=new win.IntersectionObserver(entries=>{
          for(const entry of entries){const link=entry.target;if(!root.contains(link)){unwatch(link);continue;}if(entry.isIntersecting&&entry.intersectionRect.width>0&&entry.intersectionRect.height>0)shown.add(link);else shown.delete(link);}
          schedule();
        },{root:null,rootMargin:'0px',threshold:[0,0.00001]});
        mo=new win.MutationObserver(records=>{
          for(const record of records)for(const node of record.removedNodes)visit(node,link=>{if(!root.contains(link))unwatch(link);});
          for(const record of records)for(const node of record.addedNodes)visit(node,watch);
        });
        mo.observe(root,{childList:true,subtree:true});
        doc.addEventListener('load',settled,true);
      }
      for(const link of observed)io.unobserve(link);
      observed.clear();shown.clear();
      for(const link of root.querySelectorAll(selector))watch(link);
    }
    function changed(){if(stopped)return;revision++;changing=true;if(timer)win.clearTimeout(timer);if(frame)win.cancelAnimationFrame(frame);frame=0;timer=win.setTimeout(refresh,220);}
    function settled(e){const link=e.target?.closest?.(selector);if(link&&shown.has(link))schedule();}
    function visibility(){if(doc.hidden){for(const c of controllers.values())c.abort();if(frame)win.cancelAnimationFrame(frame);frame=0;}else if(io||changing)changed();}
    const unsubscribe=budget.subscribe(()=>{if(waitingBudget){waitingBudget=false;schedule();}});
    for(const name of events)win.addEventListener(name,changed,{passive:true});
    win.navigator?.connection?.addEventListener?.('change',schedule);
    doc.addEventListener('visibilitychange',visibility);
    return {register(link,task){if(stopped)return;tasks.set(link,task);link.dataset.mfPosterUpgrade='1';watch(link);},stats:()=>({...stats,active:active.size,armed:!!io,observed:observed.size}),stop(){
      stopped=true;unsubscribe();for(const c of controllers.values())c.abort();if(timer)win.clearTimeout(timer);if(frame)win.cancelAnimationFrame(frame);io?.disconnect();mo?.disconnect();observed.clear();shown.clear();
      for(const name of events)win.removeEventListener(name,changed);doc.removeEventListener('load',settled,true);doc.removeEventListener('visibilitychange',visibility);win.navigator?.connection?.removeEventListener?.('change',schedule);
    }};
  }
  function createVisiblePosterLoader(win,{allowSpeculation=()=>true,onReuse=()=>{},budget=createPosterBudget()}={}){
    if(typeof win.IntersectionObserver!=='function'||typeof win.MutationObserver!=='function'||!win.document?.documentElement)return null;
    const doc=win.document,root=doc.documentElement,selector='[data-mf-poster-pending]';
    const pending=new WeakMap(),observed=new Set(),areas=new Set(),rails=new Set(),railState=new WeakMap(),verticalState=new WeakMap(),speculative=new Map(),startupAreas=new Map();let frame=0,stopped=false,motion=null,lastInput=-Infinity,armed=false,startupScheduled=false;
    const clock=()=>win.performance?.now?.()??Date.now();
    const inputEvents=['wheel','touchmove','pointerdown','keydown'];
    const stats={visible:0,speculative:0,reused:0,promoted:0,horizontal:0,vertical:0,railScans:0,geometryReads:0,settledWakeups:0,ignoredSettled:0,visibleWaits:0,capacityWakeups:0,cancelled:0,startupAdmissions:0};
    const scrollPosition=node=>node===doc?(win.scrollY??doc.scrollingElement?.scrollTop??0):(node?.scrollTop||0);
    function rememberVertical(node,reset=false){if(node&&(reset||!verticalState.has(node)))verticalState.set(node,{top:scrollPosition(node),at:null});}
    rememberVertical(doc);
    function unwatch(img){if(observed.delete(img))io.unobserve(img);}
    function watch(img){if(pending.has(img)&&root.contains(img)&&!observed.has(img)){observed.add(img);io.observe(img);}}
    function visit(node,fn){if(node.nodeType!==1)return;if(pending.has(node))fn(node);for(const img of node.querySelectorAll(selector))if(pending.has(img))fn(img);}
    function release(img){
      const done=speculative.get(img);if(!done)return;
      speculative.delete(img);if(done.timer)win.clearTimeout?.(done.timer);img.removeEventListener('load',done);img.removeEventListener('error',done);unwatch(img);done.lease();
    }
    function cancelSpeculation(img,rearm=true){
      const done=speculative.get(img);if(!done)return;
      if(!img.complete){
        img.removeAttribute?.('src');stats.cancelled++;
        if(rearm&&done.task.valid()){img.fetchPriority='auto';pending.set(img,done.task);img.dataset.mfPosterPending='1';}
      }
      release(img);
      if(rearm&&pending.has(img))watch(img);
    }
    function admit(img,ahead=false,bounds=null){
      const task=pending.get(img);
      if(stopped||!task||!root.contains(img)||doc.hidden)return false;
      if(!task.valid()){pending.delete(img);delete img.dataset.mfPosterPending;unwatch(img);return false;}
      const lease=ahead?budget.acquire():null;if(ahead&&!lease)return false;
      pending.delete(img);delete img.dataset.mfPosterPending;
      if(ahead){
        img.fetchPriority='low';
        const done=()=>{release(img);};done.lease=lease;done.task=task;speculative.set(img,done);
        done.timer=win.setTimeout?.(()=>{if(done.promoted&&root.contains(img)&&task.valid()&&posterAreaClip(win,img))release(img);else cancelSpeculation(img);},15000);
        img.addEventListener('load',done,{once:true});img.addEventListener('error',done,{once:true});stats.speculative++;stats[motion?.axis==='y'?'vertical':'horizontal']++;
        // Keep the existing observation until the image enters view or settles.
      }else{unwatch(img);stats.visible++;}
      img.loading='eager';let actual;
      try{actual=task.assign(bounds);}catch(error){release(img);throw error;}
      // A detached, already complete cached node can replace the placeholder.
      // It must not occupy a network slot or leave a stale startup cohort.
      if(actual&&actual!==img&&actual.nodeType===1&&actual.complete&&actual.naturalWidth&&root.contains(actual)){
        release(img);unwatch(img);stats.reused++;onReuse(img,actual);onSettled({target:img});
      }
      return true;
    }
    const io=new win.IntersectionObserver(entries=>{
      for(const entry of entries){
        const img=entry.target;
        if(!root.contains(img)){unwatch(img);continue;}
        if(!entry.isIntersecting||entry.intersectionRect.width<=0||entry.intersectionRect.height<=0)continue;
        if(speculative.has(img)){img.fetchPriority='auto';speculative.get(img).promoted=true;stats.promoted++;unwatch(img);continue;}
        if(!pending.has(img)){unwatch(img);continue;}
        admit(img,false,entry.boundingClientRect);
      }
    },{root:null,rootMargin:'0px',threshold:[0,0.00001]});
    const mo=new win.MutationObserver(records=>{
      let removed=false;
      for(const record of records)for(const node of record.removedNodes){if(node.nodeType!==1)continue;removed=true;visit(node,img=>{if(!root.contains(img))unwatch(img);});}
      for(const record of records)for(const node of record.addedNodes)visit(node,watch);
      if(removed){
        for(const rail of rails)if(!root.contains(rail))rails.delete(rail);
        if(motion&&motion.area!==doc&&!motion.area.isConnected)motion=null;
        for(const img of speculative.keys())if(!root.contains(img))cancelSpeculation(img);
      }
    });
    mo.observe(root,{childList:true,subtree:true});
    // The existing home rail lifecycle knows when its cards have been
    // mounted. Batch all geometry reads before source writes; IO remains the
    // authority for every unnoted rail and for subsequent visibility changes.
    function schedule(){if(!frame&&typeof win.requestAnimationFrame==='function')frame=win.requestAnimationFrame(flush);}
    function networkAllows(){
      const c=win.navigator?.connection;
      return !c?.saveData&&!['slow-2g','2g','3g'].includes(c?.effectiveType)&&!(c?.rtt>300)&&!(c?.downlink>0&&c.downlink<2)&&allowSpeculation();
    }
    function onInput(e){
      if(e.isTrusted===false||stopped||doc.hidden)return;
      lastInput=clock();
      const first=!armed;
      if(first){
        armed=true;
        // The compositor may already have moved the rail before wheel
        // dispatch. Preserve baselines captured at note/passive scroll.
        doc.addEventListener('load',onSettled,true);doc.addEventListener('error',onSettled,true);
      }
      // Only register vertical ancestors of the actual interaction, not of
      // every rail during first paint. Existing baselines preserve velocity.
      rememberVertical(doc);
      for(let n=e.target;n&&n!==doc;n=n.parentElement)rememberVertical(n);
    }
    function onScroll(e){
      const area=e.target,hs=railState.get(area),now=clock();
      if(!armed||doc.hidden){
        if(hs){hs.left=area.scrollLeft;hs.at=now;}
        if(area===doc||area?.scrollHeight>area?.clientHeight)verticalState.set(area,{top:scrollPosition(area),at:now});
        return;
      }
      if(hs){
        const left=area.scrollLeft,dx=left-hs.left,dt=hs.at===null?100:now-hs.at;hs.left=left;hs.at=now;
        if(dx){
          const speed=Math.abs(dx)/Math.max(16,dt>0&&dt<250?dt:100);motion=null;
          if(doc.hidden||now-lastInput>1200||!networkAllows()||area.scrollWidth<=area.clientWidth||Math.abs(dx)>area.clientWidth*.6||speed>1.6)return;
          motion={area,axis:'x',dir:Math.sign(dx),speed,at:now,remaining:2};areas.add(area);schedule();return;
        }
      }
      const vs=verticalState.get(area);if(!vs)return;
      const top=scrollPosition(area),dy=top-vs.top,dt=vs.at===null?100:now-vs.at;vs.top=top;vs.at=now;
      if(!dy)return;
      motion=null;const height=area===doc?win.innerHeight:area.clientHeight;
      const speed=Math.abs(dy)/Math.max(16,dt>0&&dt<250?dt:100);
      if(doc.hidden||now-lastInput>1200||!networkAllows()||!height||Math.abs(dy)>height*.6||speed>1.6)return;
      if(!rails.size)return;
      motion={area,axis:'y',dir:Math.sign(dy),speed,at:now,remaining:2};schedule();
    }
    function onSettled(e){
      if(!motion||clock()-motion.at>600||motion.remaining<=0)return;
      // Only a poster actually blocking this motion may wake the selector.
      // An unrelated image load must not scan every rail again.
      if(!motion.waiting?.has(e.target)){stats.ignoredSettled++;return;}
      motion.waiting.delete(e.target);stats.settledWakeups++;
      if(motion.axis==='x')areas.add(motion.area);
      schedule();
    }
    function waitForVisible(m,cards){
      const blockers=cards.map(x=>x.img).filter(img=>img&&(pending.has(img)||!img.complete));
      if(!blockers.length)return false;
      m.waiting=new WeakSet(blockers);stats.visibleWaits++;return true;
    }
    function verticalCandidates(m,distance){
      const area=m.area,viewport=area===doc?{left:0,top:0,right:win.innerWidth,bottom:win.innerHeight}:posterAreaClip(win,area);
      if(!viewport)return [];
      const near=[],visible=[];stats.railScans++;
      for(const rail of rails){
        if(!root.contains(rail)||area!==doc&&!area.contains?.(rail))continue;
        stats.geometryReads++;const r=rail.getBoundingClientRect();
        if(r.width<=0||r.height<=0||r.right<=viewport.left||r.left>=viewport.right)continue;
        if(r.bottom>viewport.top&&r.top<viewport.bottom){visible.push({rail,bounds:r});continue;}
        const gap=m.dir>0?r.top-viewport.bottom:viewport.top-r.bottom;
        if(gap>=0&&gap<=distance)near.push({rail,gap,bounds:r});
      }
      // Never compete with a visible, already mounted poster in this scroll
      // surface. Only the nearest upcoming rail is inspected for candidates.
      if(waitForVisible(m,visible.flatMap(({rail,bounds})=>visiblePosterCards(win,rail,posterAreaClip(win,rail,null,null,bounds)))))return [];
      near.sort((a,b)=>a.gap-b.gap);
      const expanded={...viewport};if(m.dir>0)expanded.bottom+=distance;else expanded.top-=distance;
      for(const {rail,bounds} of near){
        const clip=posterAreaClip(win,rail,expanded,area===doc?doc.scrollingElement:area,bounds);if(!clip)continue;
        const candidates=[];
        for(const img of rail.querySelectorAll(selector)){
          if(!pending.has(img)||!pending.get(img).speculate||!root.contains(img)||img.checkVisibility&&!img.checkVisibility({checkOpacity:true,checkVisibilityCSS:true}))continue;
          const r=img.getBoundingClientRect();
          if(r.width<=0||r.height<=0||r.right<=clip.left||r.left>=clip.right||r.bottom<=clip.top||r.top>=clip.bottom)continue;
          candidates.push({img,bounds:r});
          if(candidates.length>=Math.min(m.remaining,Math.min(2-speculative.size,budget.available())))break;
        }
        if(candidates.length)return candidates;
      }
      return [];
    }
    function aheadCandidates(m){
      if(!m||m.remaining<=0||clock()-m.at>600||!networkAllows())return [];
      m.waiting=null;m.waitingCapacity=false;
      if(!budget.available()||speculative.size>=2){m.waitingCapacity=true;return [];}
      const distance=Math.min(320,Math.max(80,100+m.speed*120));
      if(m.axis==='y')return verticalCandidates(m,distance);
      const area=m.area,clip=posterAreaClip(win,area);if(!clip)return [];
      const visible=visiblePosterCards(win,area,clip);
      if(!visible.length||waitForVisible(m,visible))return [];
      const candidates=[];
      for(const img of area.querySelectorAll(selector)){
        if(!pending.has(img)||!pending.get(img).speculate||!root.contains(img)||img.checkVisibility&&!img.checkVisibility({checkOpacity:true,checkVisibilityCSS:true}))continue;
        const r=img.getBoundingClientRect();if(r.width<=0||r.height<=0||r.bottom<=clip.top||r.top>=clip.bottom)continue;
        const gap=m.dir>0?r.left-clip.right:clip.left-r.right;
        if(gap>=-.01&&gap<=distance)candidates.push({img,gap,bounds:r});
      }
      return candidates.sort((a,b)=>a.gap-b.gap).slice(0,Math.min(m.remaining,Math.min(2-speculative.size,budget.available())));
    }
    const unsubscribe=budget.subscribe(()=>{if(!stopped&&!doc.hidden&&motion?.waitingCapacity&&motion.remaining>0&&clock()-motion.at<=600){motion.waitingCapacity=false;stats.capacityWakeups++;schedule();}});
    for(const name of inputEvents)win.addEventListener?.(name,onInput,{capture:true,passive:true});
    win.addEventListener?.('scroll',onScroll,{capture:true,passive:true});
    function flush(){
      frame=0;
      const batch=[...areas];areas.clear();
      if(stopped||doc.hidden)return;
      const ready=new Map();
      for(const area of batch){
        if(!area.isConnected)continue;
        for(const {img,bounds} of visiblePosterCards(win,area)){
          if(!img||!pending.has(img)||!root.contains(img))continue;
          if(img.checkVisibility&&!img.checkVisibility({checkOpacity:true,checkVisibilityCSS:true}))continue;
          ready.set(img,bounds);
        }
      }
      // Finish all reads before writes. Do not start speculation in a frame
      // that still needs to assign visible sources; load/error wakes it later.
      const ahead=ready.size?[]:aheadCandidates(motion);
      if(ready.size&&motion&&motion.remaining>0&&clock()-motion.at<=600)motion.waiting=new WeakSet(ready.keys());
      for(const [img,bounds] of ready)admit(img,false,bounds);
      for(const {img,bounds} of ahead)if(admit(img,true,bounds))motion.remaining--;
    }
    // A bounded first-screen pass starts network requests before the next
    // animation frame. Coalesce notes and read all geometry before writing src.
    // The usual IO/frame path remains authoritative for later scrolling.
    function flushStartup(){
      startupScheduled=false;const batch=[...startupAreas];startupAreas.clear();
      if(stopped||doc.hidden)return;
      const ready=new Map();
      for(const [area,priority] of batch){
        if(!area.isConnected||!priority.active())continue;
        for(const {img,bounds} of visiblePosterCards(win,area)){
          if(!img||!pending.has(img)||!root.contains(img)||!pending.get(img).valid())continue;
          if(img.checkVisibility&&!img.checkVisibility({checkOpacity:true,checkVisibilityCSS:true}))continue;
          if(!ready.has(img))ready.set(img,{bounds,priority});
        }
      }
      for(const [img,{bounds,priority}] of ready){
        if(!priority.active())break;
        if(!pending.has(img)||!root.contains(img)||!pending.get(img).valid())continue;
        if(priority.promote(img)&&admit(img,false,bounds))stats.startupAdmissions++;
      }
    }
    function note(area,priority=null){
      if(stopped||doc.hidden||!area?.isConnected||typeof win.requestAnimationFrame!=='function')return;
      if(!railState.has(area))railState.set(area,{left:area.scrollLeft||0,at:clock()});
      rails.add(area);areas.add(area);
      if(priority?.active?.()){
        startupAreas.set(area,priority);
        if(!startupScheduled){startupScheduled=true;queueMicrotask(flushStartup);}
      }
      schedule();
    }
    function resume(){motion=null;lastInput=-Infinity;if(doc.hidden)for(const [img,job] of speculative)if(!job.promoted||!root.contains(img))cancelSpeculation(img);if(armed){armed=false;doc.removeEventListener('load',onSettled,true);doc.removeEventListener('error',onSettled,true);}if(!doc.hidden)for(const img of observed){io.unobserve(img);io.observe(img);}}
    doc.addEventListener('visibilitychange',resume);
    return {note,stats:()=>({...stats,active:speculative.size,armed,rails:rails.size}),defer(img,assign,valid=()=>true,speculate=true){if(stopped)return;pending.set(img,{assign,valid,speculate});img.dataset.mfPosterPending='1';watch(img);},stop(){
      stopped=true;unsubscribe();motion=null;if(frame)win.cancelAnimationFrame(frame);frame=0;areas.clear();startupAreas.clear();rails.clear();mo.disconnect();
      for(const img of speculative.keys())cancelSpeculation(img,false);io.disconnect();observed.clear();doc.removeEventListener('visibilitychange',resume);
      for(const name of inputEvents)win.removeEventListener?.(name,onInput,true);
      win.removeEventListener?.('scroll',onScroll,true);doc.removeEventListener('load',onSettled,true);doc.removeEventListener('error',onSettled,true);
    }};
  }
  function createHomePosterPriority(win,valid=()=>true,max=4){
    let frame=0,stopped=false,used=0;const pending=new Set(),promoted=new WeakSet();
    const events=['wheel','touchstart','pointerdown','keydown'];
    const stop=()=>{if(stopped)return;stopped=true;if(frame)win.cancelAnimationFrame(frame);pending.clear();for(const name of events)win.removeEventListener(name,stop,true);win.clearTimeout(timer);};
    const timer=win.setTimeout(stop,5000);
    for(const name of events)win.addEventListener(name,stop,true);
    const active=()=>!stopped&&valid()&&!win.document?.hidden&&used<max;
    function promote(img){
      if(!active()||!img||img.complete&&img.naturalWidth>0||promoted.has(img))return false;
      promoted.add(img);img.fetchPriority='high';img.loading='eager';if(++used>=max)stop();return true;
    }
    function check(){frame=0;if(stopped||!valid()){stop();return;}
      for(const area of pending){for(const {img} of visiblePosterCards(win,area)){
        promote(img);if(stopped)return;
      }}pending.clear();
    }
    return {active,promote,note(area){if(!active()||!area)return;pending.add(area);if(!frame)frame=win.requestAnimationFrame(check);},stop};
  }
  function createPosterStartupProbe(win,mark,valid=()=>true){
    const areas=new Map(),failed=new WeakSet(),failedCards=new WeakSet();let frame=0,stopped=false,cohort=null,first=false,settled=false;
    const interactions=['wheel','touchstart','pointerdown','keydown'];
    function stop(){if(stopped)return;stopped=true;if(frame)win.cancelAnimationFrame(frame);areas.clear();cohort=null;
      win.document.removeEventListener('load',event,true);win.document.removeEventListener('error',event,true);
      for(const name of interactions)win.removeEventListener(name,stop,true);win.clearTimeout(timer);}
    const timer=win.setTimeout(stop,15000);
    function queue(){if(!stopped&&!frame)frame=win.requestAnimationFrame(check);}
    function event(e){if(stopped||e.target?.tagName!=='IMG')return;if(e.type==='error'){failed.add(e.target);const card=e.target.closest?.('.mf-home-card,.mf-home-resume-card');if(card)failedCards.add(card);}
      if(cohort?.cards.some(c=>c.img===e.target)||[...areas.keys()].some(a=>a.contains(e.target)))queue();}
    function check(){
      frame=0;if(stopped||!valid()){stop();return;}if(win.document.hidden)return;
      if(cohort&&!cohort.area.isConnected){cohort=null;}
      for(const [area,kind] of areas){
        if(!area.isConnected){areas.delete(area);continue;}
        const cards=visiblePosterCards(win,area);
        if(!cards.length)continue;
        if(!first&&cards.some(c=>c.img?.complete&&c.img.naturalWidth>0)){
          first=true;mark('home-first-poster',{railKind:kind});
        }
        if(!settled&&!cohort&&kind===2)cohort={area,cards};
      }
      if(cohort&&!settled){
        const {cards,area}=cohort;
        // A replaced cohort is not a completed first page. Image errors
        // may remove the img, but the original card must still belong here.
        if(cards.some(c=>!c.node.isConnected||!area.contains(c.node))){cohort=null;queue();return;}
        let loaded=0,missing=0,errors=0;
        for(const {node,img} of cards){if(!img){if(failedCards.has(node))errors++;else missing++;}else if(failed.has(img)||img.dataset?.mfPosterPending!=='1'&&img.complete&&!img.naturalWidth)errors++;else if(img.complete&&img.naturalWidth>0)loaded++;}
        if(loaded+missing+errors===cards.length){
          settled=true;const counts={railKind:2,posters:cards.length,loaded,missing,errors};
          mark('home-poster-rail-settled',counts);
          if(loaded===cards.length)mark('home-first-complete-poster-rail',counts);
        }
      }
      if(first&&settled)stop();
    }
    win.document.addEventListener('load',event,true);win.document.addEventListener('error',event,true);
    for(const name of interactions)win.addEventListener(name,stop,true);
    return {note(area,kind){if(stopped||!valid()||!area)return;areas.set(area,kind);queue();},
      replaced(previous,actual){if(stopped||!valid())return;for(const card of cohort?.cards||[])if(card.img===previous)card.img=actual;queue();},stop};
  }
  // Opt-in diagnostics only. A preview is not a committed screen.
  function createHomeScreenProbe(win,mark,valid=()=>true){
    const doc=win.document,selector='.mf-home-shelf-scroll,.mf-home-resume-items',kinds=new WeakMap(),failed=new WeakSet();
    let root=null,observer=null,frame=0,stopped=false,tasks=false,ready=false,visibleReady=false;
    const interactions=['wheel','touchstart','pointerdown','keydown'];
    const timeout=win.setTimeout(()=>{if(!stopped&&valid())mark('home-screen-timeout');stop();},30000);
    function stop(){if(stopped)return;stopped=true;if(frame)win.cancelAnimationFrame(frame);win.clearTimeout(timeout);observer?.disconnect();root=null;doc.removeEventListener('load',event,true);doc.removeEventListener('error',event,true);for(const n of interactions)win.removeEventListener(n,stop,true);}
    function queue(){if(!stopped&&(tasks||!visibleReady)&&root&&!frame)frame=win.requestAnimationFrame(check);}
    function event(e){if(!root?.contains(e.target)||e.target?.tagName!=='IMG')return;if(e.type==='error'){const card=e.target.closest?.('.mf-home-card,.mf-home-resume-card');if(card)failed.add(card);}queue();}
    function check(){
      frame=0;if(stopped||!valid()||!root?.isConnected){stop();return;}if(doc.hidden)return;
      const counts={rails:0,previewRails:0,unresolvedRails:0,posters:0,loaded:0,missing:0,errors:0,pendingPosters:0};
      for(const area of root.querySelectorAll(selector)){
        if(area.checkVisibility&&!area.checkVisibility({checkOpacity:true,checkVisibilityCSS:true}))continue;
        const clip=posterAreaClip(win,area);if(!clip)continue;
        counts.rails++;const kind=kinds.get(area);
        if(kind===1)counts.previewRails++;
        else if(kind!==0&&kind!==2){counts.unresolvedRails++;continue;}
        const cards=visiblePosterCards(win,area,clip);
        if(!cards.length&&area.querySelector('.mf-home-card,.mf-home-resume-card')){counts.unresolvedRails++;continue;}
        for(const {node,img} of cards){counts.posters++;
          if(img?.complete&&img.naturalWidth>0)counts.loaded++;
          else if(failed.has(node)||img&&img.dataset?.mfPosterPending!=='1'&&img.complete&&!img.naturalWidth)counts.errors++;
          else if(!img)counts.missing++;
          else counts.pendingPosters++;
        }
      }
      // Separate visual milestone; it is NOT a complete catalog or a
      // committed screen. Preserve the existing strict completion metric.
      if(!counts.rails||!counts.posters||counts.unresolvedRails)return;
      if(!visibleReady&&counts.loaded===counts.posters){visibleReady=true;mark('home-screen-visible-all-posters',counts);}
      if(!tasks||counts.previewRails)return;
      if(!ready){ready=true;mark('home-screen-data-ready',counts);}
      if(counts.pendingPosters)return;
      mark('home-screen-settled',counts);
      if(counts.posters&&counts.loaded===counts.posters)mark('home-screen-all-posters',counts);
      stop();
    }
    doc.addEventListener('load',event,true);doc.addEventListener('error',event,true);
    for(const n of interactions)win.addEventListener(n,stop,true);
    return {setRoot(node){if(stopped)return;root=node;if(typeof win.MutationObserver==='function'){observer?.disconnect();observer=new win.MutationObserver(queue);observer.observe(root,{childList:true,subtree:true,attributes:true,attributeFilter:['hidden','class','src']});}queue();},note(area,kind){if(!stopped){kinds.set(area,kind);queue();}},tasksSettled(){tasks=true;queue();},replaced:queue,stop};
  }
  function createBrowserSampler(win,{valid=()=>true,onLimit=()=>{},capacity=720,interval=5000,onSample=()=>{}}={}) {
    const perf=win.performance, doc=win.document;
    const version=String(doc?.currentScript?.src||'').match(/[?&]v=(\d+\.\d+\.\d+\.\d+)(?:&|$)/)?.[1]||'0.4.269.0';
    const liveRoute=()=>win.MisioFlixPlayerActive?.()?'player':routeKind(win.location?.hash);
    let active=false, started=0, stopped=0, timer=0, raf=0, lastFrame=0, observers=[], listeners=[], current='other', generation=0, routeSerial=0;
    let observerFailures=[], incidents=[], timeline=[], markers=[], network=new Map(), work=new Map(), intervalWork=new Map(), intervalNetwork=new Map(), errorKinds=new Map(), support=[], pages=new Map(), lastOffsets=new Set(), frame=null, windowStats=null;
    const clock=()=>perf?.now?.()||0, round=n=>Math.round(n*10)/10, finite=n=>Number.isFinite(n)&&n>=0;
    const freshFrame=()=>({count:0,sumMs:0,maxMs:0,over25:0,over50:0,over100:0});
    const freshWindow=()=>({scrollEvents:0,clicks:0,keys:0,longTasks:0,longTaskMs:0,maxLongTaskMs:0,layoutShifts:0,layoutShiftScore:0,errors:0,rejections:0,mediaWaiting:0,mediaStalled:0,mediaPlaying:0,mediaSeeking:0,mediaErrors:0});
    const keep=(list,item,limit=capacity)=>{if(list.length>=limit)list.shift();list.push(item);};
    function incident(kind,ms,operation,at=clock()){keep(incidents,{atMs:round(Math.max(0,at-started)),route:current,visit:routeSerial,kind,durationMs:round(ms),...(operation?{operation}:{})},256);}
    function scriptModule(script){
      try{const p=new URL(script.sourceURL,win.location?.href).pathname.toLowerCase();
        const match=p.match(/\/misioflix\/(?:web\/|assets\/)?(client|home|mal|local-watch|language-flags|details|library-scroll|appearance|marks|diagnostics|startup|player-back|next-episode-watch)\.js$/);
        if(match)return 'mf:'+match[1];
        if(p.includes('/jellyfinenhanced/'))return 'jellyfin-enhanced';
        if(p.includes('/javascriptinjector/'))return 'injector';
        if(/\.bundle\.js$/.test(p))return 'web-bundle';
      }catch{}return 'other-or-unknown';
    }
    function attributeFrame(e){
      for(const script of (e.scripts||[]).slice(0,32)){
        if(!finite(script.duration))continue;
        const s=stat(work,current+'|frame-script:'+scriptModule(script));s.count++;s.totalMs+=script.duration;s.maxMs=Math.max(s.maxMs,script.duration);
        if(finite(script.forcedStyleAndLayoutDuration))s.forcedLayoutMs=(s.forcedLayoutMs||0)+script.forcedStyleAndLayoutDuration;
      }
    }
    function page(){let p=pages.get(current);if(!p){p={visits:0,samples:0,peakDom:0,peakCards:0,peakExtra:0,scrollEvents:0,longTasks:0,longTaskMs:0,frameCount:0,slowFrames:0};pages.set(current,p);}return p;}
    function stat(map,key){let s=map.get(key);if(!s){s={count:0,totalMs:0,maxMs:0};map.set(key,s);}return s;}
    function observeWork(op,duration,records,added,removed){if(!active||!operations.includes(op)||!finite(duration))return;if(duration>=100)incident('operation',duration,op);for(const map of [work,intervalWork]){const s=stat(map,current+'|'+op);s.count++;s.totalMs+=duration;s.maxMs=Math.max(s.maxMs,duration);if(finite(records)){s.records=(s.records||0)+records;s.added=(s.added||0)+added;s.removed=(s.removed||0)+removed;}}}
    const summary=(map,n)=>[...map].sort((a,b)=>b[1].totalMs-a[1].totalMs).slice(0,n).map(([key,v])=>({key,...v}));
    function library(event,offset,returned,appended){
      if(!active||!['reset','configure','request','append','failure','verify'].includes(event))return;
      const s=stat(work,current+'|library.event.'+event);s.count++;
      if(event==='request'&&finite(offset)){s.lastOffset=offset;if(lastOffsets.has(offset))s.repeatedOffsets=(s.repeatedOffsets||0)+1;lastOffsets.add(offset);if(lastOffsets.size>4096)lastOffsets.clear();}
      if(event==='append'){s.returned=(s.returned||0)+(finite(returned)?returned:0);s.appended=(s.appended||0)+(finite(appended)?appended:0);s.lastOffset=finite(offset)?offset:null;}
      if(event==='reset'||event==='failure')keep(markers,{atMs:round(clock()-started),route:current,visit:routeSerial,event:'library-'+event},128);
    }
    function resource(entry){
      if(!active||entry.startTime<started)return;
      const key=current+'|'+resourceKind(entry.name,win.location?.href,entry.initiatorType), s=stat(network,key);
      s.count++;const d=finite(entry.duration)?entry.duration:0;s.totalMs+=d;s.maxMs=Math.max(s.maxMs,d);const bin=stat(intervalNetwork,key);bin.count++;bin.totalMs+=d;bin.maxMs=Math.max(bin.maxMs,d);
      for(const field of ['transferSize','encodedBodySize','decodedBodySize'])if(finite(entry[field]))s[field]=(s[field]||0)+entry[field];
      if(finite(entry.transferSize)&&entry.transferSize===0&&entry.decodedBodySize>0)s.zeroTransferWithBody=(s.zeroTransferWithBody||0)+1;
      if(Number.isInteger(entry.responseStatus)&&entry.responseStatus>0){s.statusKnown=(s.statusKnown||0)+1;if(entry.responseStatus>=400)s.httpErrors=(s.httpErrors||0)+1;}
      for(const [key,a,b] of [['dnsMs','domainLookupStart','domainLookupEnd'],['connectMs','connectStart','connectEnd'],['ttfbMs','requestStart','responseStart'],['downloadMs','responseStart','responseEnd']])if(entry[a]>0&&entry[b]>=entry[a])s[key]=(s[key]||0)+entry[b]-entry[a];
    }
    function sample(reason='interval',checkRoute=true){
      if(!active||!valid())return;
      if(checkRoute&&liveRoute()!==current)transition();
      const t=clock(), count=selector=>doc?.querySelectorAll?.(selector)?.length||0;
      const dom={elements:doc?.getElementsByTagName?.('*')?.length||0,nativeCards:count('.card[data-id]:not([data-mf-library-infinite-card],.mf-home-card,.mf-home-resume-card,.mf-home-card-info-play-card,.mf-native-play-bridge *)'),extraCards:count('[data-mf-library-infinite-card]'),homeCards:count('.mf-home-card'),ownLibraryCards:count('.mf-own-library-grid > [data-mf-own-library-item]'),ownLibraryPlaceholders:count('.mf-own-library-grid > .mf-own-library-placeholder'),ownLibraryTotal:Number(doc?.querySelector?.('.mf-own-library-grid')?.dataset?.mfOwnLibraryTotal)||0,ownLibraryCached:Number(doc?.querySelector?.('.mf-own-library-grid')?.dataset?.mfOwnLibraryCached)||0,ownLibraryRecycled:Number(doc?.querySelector?.('.mf-own-library-grid')?.dataset?.mfOwnLibraryRecycled)||0,ownLibraryReuse:Number(doc?.querySelector?.('.mf-own-library-grid')?.dataset?.mfOwnLibraryReuse)||0,ownPosterWarm:Number(doc?.querySelector?.('.mf-own-library-grid')?.dataset?.mfOwnPosterWarm)||0,ownPosterStarted:Number(doc?.querySelector?.('.mf-own-library-grid')?.dataset?.mfOwnPosterStarted)||0,ownPosterReuse:Number(doc?.querySelector?.('.mf-own-library-grid')?.dataset?.mfOwnPosterReuse)||0,listingCards:count('.mf-virtual-listing-grid > [data-mf-own-library-item]'),listingPlaceholders:count('.mf-virtual-listing-grid > .mf-own-library-placeholder'),listingTotal:Number(doc?.querySelector?.('.mf-virtual-listing-grid')?.dataset?.mfOwnLibraryTotal)||0,listingCached:Number(doc?.querySelector?.('.mf-virtual-listing-grid')?.dataset?.mfOwnLibraryCached)||0,listingReuse:Number(doc?.querySelector?.('.mf-virtual-listing-grid')?.dataset?.mfOwnLibraryReuse)||0,decorated:count('[data-mf-overlay-ready]'),playedIndicators:count('.card .playedIndicator'),nativeButtons:count('.card .cardOverlayButton:not(.mf-native-detail-play)'),mfOverlays:count('.mf-native-overlay'),flags:count('.mf-language-flags'),images:count('img'),canvas:count('canvas'),svg:count('svg'),lazyHidden:count('.lazy-hidden'),popouts:count('.mf-home-search-overlay,.mf-ap-overlay')};
      try{const shared=win.MisioFlixSharedPosterStats?.();if(shared)dom.sharedPosters=shared;}catch{}
      // Count only virtualized shelves; ordinary short shelves remain in homeCards.
      const rails=Array.from(doc?.querySelectorAll?.('[data-mf-virtual-rail-total]')||[]).filter(rail=>rail?.dataset);
      dom.virtualRails=rails.length;dom.virtualRailTotal=0;dom.virtualRailMounted=0;
      dom.libraryRailTotal=0;dom.libraryRailMounted=0;dom.proposalRailTotal=0;dom.proposalRailMounted=0;
      for(const rail of rails){const total=Number(rail.dataset?.mfVirtualRailTotal)||0,mounted=Number(rail.dataset?.mfVirtualRailMounted)||0;dom.virtualRailTotal+=total;dom.virtualRailMounted+=mounted;const kind=rail.closest?.('.mf-home-genre-shelf')?'proposalRail':'libraryRail';dom[kind+'Total']+=total;dom[kind+'Mounted']+=mounted;}
      const video=doc?.querySelector?.('video');let playback=null;
      if(video){try{const q=video.getVideoPlaybackQuality?.();let bufferedAhead=0;for(let i=0;i<video.buffered.length;i++){if(video.buffered.start(i)<=video.currentTime&&video.buffered.end(i)>=video.currentTime){bufferedAhead=video.buffered.end(i)-video.currentTime;break;}}playback={paused:video.paused,seeking:video.seeking,readyState:video.readyState,networkState:video.networkState,width:video.videoWidth,height:video.videoHeight,bufferedAheadSeconds:round(bufferedAhead),totalFrames:q?.totalVideoFrames??null,droppedFrames:q?.droppedVideoFrames??null};}catch{}}
      const heap=perf?.memory, mem=heap&&finite(heap.usedJSHeapSize)?{usedBytes:heap.usedJSHeapSize,totalBytes:heap.totalJSHeapSize,limitBytes:heap.jsHeapSizeLimit}:null;
      const surface=doc?.querySelector?.('.mf-ap-overlay')?'appearance':doc?.querySelector?.('.mf-home-search-overlay')?'popout-or-search':current;
      const p=page();p.samples++;p.peakDom=Math.max(p.peakDom,dom.elements);p.peakCards=Math.max(p.peakCards,dom.nativeCards+dom.extraCards+dom.homeCards);p.peakExtra=Math.max(p.peakExtra,dom.extraCards);p.scrollEvents+=windowStats.scrollEvents;p.longTasks+=windowStats.longTasks;p.longTaskMs+=windowStats.longTaskMs;p.frameCount+=frame.count;p.slowFrames+=frame.over50;
      keep(timeline,{atMs:round(t-started),route:current,visit:routeSerial,reason,surface,visible:!doc?.hidden,viewport:{width:win.innerWidth??null,height:win.innerHeight??null},dom,heap:mem,playback,hotWork:summary(intervalWork,12),network:summary(intervalNetwork,12),frames:{...frame,meanMs:frame.count?round(frame.sumMs/frame.count):null},activity:{...windowStats},samplerMs:round(clock()-t)});
      frame=freshFrame();windowStats=freshWindow();intervalWork.clear();intervalNetwork.clear();try{onSample(reason);}catch{}return timeline[timeline.length-1];
    }
    function mark(label='checkpoint'){if(!active||!valid())return;const event=['checkpoint','scroll-start','lag','scroll-end','home','library','search','details','playback'].includes(label)?label:'checkpoint';keep(markers,{atMs:round(clock()-started),route:current,visit:routeSerial,event},128);sample(event);}
    // Fixed vocabulary + numeric counts only: no URL, item IDs, profile or revision hashes.
    function united(event,counts={}){
      if(!active||!valid()||!['disk-worker-first-batch','disk-worker-read','disk-worker-decode','disk-worker-pack','disk-worker-transfer','disk-worker-credit-wait','disk-worker-unpack-cpu','disk-worker-bytes','wire-worker-decoded','wire-worker-fallback','persist-worker-saved','disk-worker-restored','disk-worker-fallback','request-empty','request-disk','request-ram','request-candidate','response-full','response-delta','response-unchanged','published','request-failed','cleared','suspended','superseded','mutation','player-returned','media-playing','media-ended','media-pause','home-mount','home-shell','home-first-card','home-first-preview-rail','home-first-complete-rail','home-startup-tasks-settled','home-first-poster','home-poster-rail-settled','home-first-complete-poster-rail','preview-shelf-adopted','preview-shelf-expanded','preview-proposal-expanded','preview-proposal-adopted','home-screen-visible-all-posters','home-screen-data-ready','home-screen-settled','home-screen-all-posters','home-screen-timeout'].includes(event))return;
      if(liveRoute()!==current)transition();
      const safe={};for(const k of ['rows','changed','removed','headerEdits','carouselViews','force','fresh','fullCheck','startup','reasonCode','mount','elapsedMs','bytes','railKind','posters','loaded','missing','errors','rails','previewRails','unresolvedRails','pendingPosters'])if(Number.isSafeInteger(counts?.[k])&&counts[k]>=0)safe[k]=counts[k];
      keep(markers,{atMs:round(clock()-started),route:current,visit:routeSerial,event:'united-'+event,...safe},128);
    }
    function transition(){if(!active||!valid())return;sample('route-end',false);current=liveRoute();routeSerial++;page().visits++;lastOffsets.clear();lastFrame=0;keep(markers,{atMs:round(clock()-started),route:current,visit:routeSerial,event:'route'},128);}
    function recordError(event,rejection){
      const allowed=['Error','TypeError','RangeError','ReferenceError','SyntaxError','AbortError','NetworkError','NotAllowedError','QuotaExceededError','SecurityError','InvalidStateError'];
      let type='other',source='other';try{if(!rejection&&['IMG','VIDEO','AUDIO','SCRIPT','LINK','SOURCE'].includes(event.target?.tagName)){type='resource';source='element:'+event.target.tagName.toLowerCase();const code=event.target?.error?.code;if(['VIDEO','AUDIO'].includes(event.target.tagName)&&Number.isInteger(code)&&code>=1&&code<=4)type='media-'+code;}const name=(rejection?event.reason:event.error)?.name;if(allowed.includes(name))type=name;const file=String(event.filename||'').split('?')[0];const match=file.match(/\/MisioFlix\/assets\/(client|home|marks|library-scroll|details|local-watch|language-flags|mal|appearance|diagnostics|catalog-rules|next-episode-watch|player-back)\.js$/i);if(match)source='mf:'+match[1].toLowerCase();else if(/jellyfin[^/]*\.bundle\.js$/i.test(file))source='jf:bundle';else if(/JellyfinEnhanced/i.test(file))source='je';}catch{}
      const key=current+'|'+(rejection?'rejection':'error')+'|'+source+'|'+type;errorKinds.set(key,(errorKinds.get(key)||0)+1);
    }
    function on(target,name,fn,options){if(!target?.addEventListener)return;target.addEventListener(name,fn,options);listeners.push(()=>target.removeEventListener?.(name,fn,options));}
    function frameTick(t){if(!active)return;if(!doc?.hidden&&lastFrame){const dt=t-lastFrame;if(dt>0){frame.count++;frame.sumMs+=dt;frame.maxMs=Math.max(frame.maxMs,dt);if(dt>25)frame.over25++;if(dt>50)frame.over50++;if(dt>100){frame.over100++;incident('frame-gap',dt);}}}lastFrame=doc?.hidden?0:t;raf=win.requestAnimationFrame?.(frameTick)||0;}
    function start(){
      if(active)return;active=true;generation++;started=clock();stopped=0;current=liveRoute();routeSerial=1;frame=freshFrame();windowStats=freshWindow();page().visits++;
      for(const type of ['resource','longtask','layout-shift','event','long-animation-frame','paint','largest-contentful-paint']){
        if(!win.PerformanceObserver?.supportedEntryTypes?.includes(type))continue;
        try{const observer=new win.PerformanceObserver(list=>{if(!active||!valid())return;for(const e of list.getEntries()){
          if(e.startTime<started)continue;
          if(type==='resource')resource(e);
          else if(type==='longtask'){windowStats.longTasks++;windowStats.longTaskMs+=e.duration;windowStats.maxLongTaskMs=Math.max(windowStats.maxLongTaskMs,e.duration);incident('long-task',e.duration,undefined,e.startTime);}
          else if(type==='layout-shift'){if(!e.hadRecentInput){windowStats.layoutShifts++;windowStats.layoutShiftScore+=e.value;}}
          else {const s=stat(work,current+'|browser.'+type);s.count++;s.totalMs+=e.duration||0;s.maxMs=Math.max(s.maxMs,e.duration||0);if(type==='event'&&finite(e.processingStart-e.startTime))s.inputDelayMs=(s.inputDelayMs||0)+e.processingStart-e.startTime;if(type==='long-animation-frame'){if(finite(e.blockingDuration))s.blockingMs=(s.blockingMs||0)+e.blockingDuration;attributeFrame(e);}}
        }});observer.observe({type,...(type==='event'?{durationThreshold:16}:{})});observers.push(observer);support.push(type);}catch{observerFailures.push(type);}
      }
      on(win,'hashchange',transition);on(win,'misioflix-player-returned',()=>{united('player-returned');});for(const event of ['playing','ended','pause'])on(doc,event,e=>{if(e.target?.tagName==='VIDEO')united('media-'+event);},true);on(doc,'playing',e=>{if(e.target?.tagName==='VIDEO'&&liveRoute()!==current)transition();},true);on(doc,'scroll',()=>{windowStats.scrollEvents++;},{capture:true,passive:true});on(doc,'click',()=>{windowStats.clicks++;},{capture:true,passive:true});on(doc,'keydown',()=>{windowStats.keys++;},{capture:true,passive:true});on(win,'error',e=>{windowStats.errors++;recordError(e,false);},true);on(win,'unhandledrejection',e=>{windowStats.rejections++;recordError(e,true);});for(const [event,key] of [['waiting','mediaWaiting'],['stalled','mediaStalled'],['playing','mediaPlaying'],['seeking','mediaSeeking'],['error','mediaErrors']])on(doc,event,e=>{if(e.target?.tagName==='VIDEO')windowStats[key]++;},true);on(doc,'visibilitychange',()=>{lastFrame=0;sample('visibility');});
      if(win.requestAnimationFrame)raf=win.requestAnimationFrame(frameTick);
      if(win.setInterval)timer=win.setInterval(()=>{if(!valid())return;if(clock()-started>=3600000){sample('limit');stop();onLimit();return;}sample();},interval);
      sample('start');
    }
    function stop(){if(active)stopped=clock();active=false;generation++;if(timer)win.clearInterval?.(timer);if(raf)win.cancelAnimationFrame?.(raf);timer=raf=0;lastFrame=0;for(const o of observers)o.disconnect();for(const remove of listeners)remove();observers=[];listeners=[];}
    function clear(){stop();started=stopped=0;timeline=[];markers=[];network=new Map();work=new Map();intervalWork=new Map();intervalNetwork=new Map();errorKinds=new Map();pages=new Map();lastOffsets=new Set();support=[];observerFailures=[];incidents=[];}
    function snapshot(){
      const nav=perf?.getEntriesByType?.('navigation')?.[0];
      const navigation=nav?Object.fromEntries(['duration','domInteractive','domContentLoadedEventEnd','loadEventEnd','responseStart','responseEnd','transferSize'].filter(k=>finite(nav[k])).map(k=>[k,nav[k]])):null;
      return {schemaVersion:2,pluginVersion:version,active,elapsedMs:routeSerial&&timeline.length?round(Math.max(0,(active?clock():stopped)-started)):0,sampleIntervalMs:interval,timelineCapacity:capacity,supportedEntryTypes:[...support],observerFailures:[...observerFailures],incidents:[...incidents],device:{width:win.innerWidth??null,height:win.innerHeight??null,dpr:win.devicePixelRatio??null,logicalCores:win.navigator?.hardwareConcurrency??null,deviceMemoryGiB:win.navigator?.deviceMemory??null},navigation,pages:[...pages].map(([route,v])=>({route,...v})),network:[...network].map(([key,v])=>({key,...v})),errors:[...errorKinds].map(([key,count])=>({key,count})),work:[...work].map(([key,v])=>({key,...v})),timeline:timeline.map(v=>JSON.parse(JSON.stringify(v))),markers:markers.map(v=>({...v}))};
    }
    return Object.freeze({start,stop,clear,sample,mark,snapshot,observeWork,library,united,isActive:()=>active,generation:()=>generation});
  }
  return Object.freeze({ createDiagnostics, createBrowserSampler, createHomeStartupProbe, createPosterStartupProbe, createHomeScreenProbe, createHomePosterPriority, createVisiblePosterLoader, createPosterUpgradeLoader, createPosterBudget, visiblePosterCards, primaryPosterHeight, nativePosterSize, createNativePosterLoader, deferNativePoster, routeKind, resourceKind });
});

// Browser session: explicit opt-in, bounded same-tab checkpoints, no automatic upload.
if (typeof window !== 'undefined' && window.MisioFlixDiagnostics && !window.MisioFlixDiagnosticSession) {
  (() => {
    const d = window.MisioFlixDiagnostics.createDiagnostics(), noop=()=>{};
    const STORAGE='mf-diagnostics-v3', LIMIT=3600000, MAX_SEGMENTS=8;
    let owner='', provider=null, deadline=0, segments=[], lifecycle=[], state='idle', storageStatus='unknown', toolbar=null, expiry=0, missingSince=0, finishing=false, monitor=0, capturedServer=null, droppedSegments=0, storageTruncated=false, startedUtc=null;
    // Same-origin, same-account opt-in session coordination; no reports sent to server.
    const tabId=window.crypto?.randomUUID?.()||Math.random().toString(36).slice(2);
    let channel=null, group=null, peers=new Map(), expected=new Set(), lastPublish=0;
    try{if(typeof window.BroadcastChannel==='function')channel=new window.BroadcastChannel('mf-diagnostics-tabs-v1');}catch{}
    function send(kind,extra={}){if(!channel||!group)return;try{channel.postMessage({kind,group,tabId,scope:scopeFingerprint(owner),...extra});}catch{}}
    function publish(force=false){if(!channel||!group||!owner||scope()!==owner)return;if(!force&&Date.now()-lastPublish<4500)return;lastPublish=Date.now();send('checkpoint',{report:report(),visible:!window.document?.hidden});}
    function announce(){send('start',{deadline,startedUtc});}
    function hello(){const key=scope();if(!channel||!key)return;try{channel.postMessage({kind:'hello',tabId,scope:scopeFingerprint(key)});}catch{}}
    if(channel)channel.onmessage=({data:m})=>{
      const key=scope();if(!key||!m||m.tabId===tabId||m.scope!==scopeFingerprint(key))return;
      if(m.kind==='hello'){if(state==='recording'&&group&&Date.now()<deadline)announce();return;}
      if(m.kind==='start'&&typeof m.group==='string'&&Number.isFinite(m.deadline)&&m.deadline>Date.now()&&m.deadline<=Date.now()+LIMIT+1000){
        if(group===m.group&&owner===key)return;
        clear();lifecycle=[];owner=key;group=m.group;deadline=m.deadline;startedUtc=m.startedUtc;note('joined-tab-session');launch();publish(true);return;
      }
      if(!group||group!==m.group||owner!==key)return;
      if(m.kind==='checkpoint'&&m.report?.performance&&(peers.size<32||peers.has(m.tabId))){
        expected.add(m.tabId);peers.set(m.tabId,{tabId:m.tabId,receivedUtc:new Date().toISOString(),visible:!!m.visible,browser:m.report,final:!!m.final});
      }else if(m.kind==='finish'){pause();state='finished';persist();send('checkpoint',{report:report(),final:true,visible:!window.document?.hidden});}
      else if(m.kind==='off'){clear();}
      else if(m.kind==='reset'&&Number.isFinite(m.deadline)&&m.deadline>Date.now()&&m.deadline<=Date.now()+LIMIT+1000){segments=[];lifecycle=[];peers.clear();expected.clear();capturedServer=null;droppedSegments=0;storageTruncated=false;deadline=m.deadline;startedUtc=m.startedUtc;launch();publish(true);}
    };
    const note=(code)=>{lifecycle.push({code,atUtc:new Date().toISOString()});if(lifecycle.length>64)lifecycle.shift();};
    const sampler=window.MisioFlixDiagnostics.createBrowserSampler(window,{valid:()=>Boolean(owner&&state==='recording'),onLimit:()=>pause('limit'),onSample:reason=>{if(reason==='interval'){persist();publish();}}});
    function apiClient(){for(const getter of [()=>window.ApiClient,()=>window.ConnectionManager?.getApiClient?.(),()=>typeof ApiClient!=='undefined'?ApiClient:null,()=>provider?.()]){try{const api=getter();if(api)return api;}catch{}}return null;}
    function identity(){
      try{const api=apiClient(),uid=api?.getCurrentUserId?.(),sid=(typeof api?.serverId==='function'?api.serverId():api?.serverId)||window.ConnectionManager?.getCurrentServer?.()?.Id||(typeof api?.serverAddress==='function'?api.serverAddress():api?.serverAddress)||api?.getUrl?.('');
        const token=typeof api?.accessToken==='function'?api.accessToken():api?.accessToken;
        if(/(?:^|[\/#])(?:login|selectserver|startup)(?:[\/?#]|$)/i.test(window.location?.hash||''))return {reason:'authentication-unavailable',loggedOut:true};if(!api)return {reason:'api-client-unavailable'};if(!token)return {reason:'authentication-unavailable'};if(!uid)return {reason:'user-id-unavailable'};if(!sid)return {reason:'server-id-unavailable'};
        return {key:JSON.stringify([String(sid).split(/[?#]/)[0],String(uid)])};
      }catch{return {reason:'identity-check-failed'};}
    }
    function scope(){return identity().key||'';}
    // Local, non-cryptographic scope fingerprint only prevents accidental mixing
    // of accounts across reloads. Authorization always uses the live Jellyfin API.
    function scopeFingerprint(value){return [2166136261,2246822507,3266489909,668265263].map((seed,i)=>{let h=seed;for(let n=0;n<value.length;n++){h=Math.imul(h^value.charCodeAt(n),[16777619,1597334677,3812015801,2654435761][i]);h^=h>>>13;}return (h>>>0).toString(16).padStart(8,'0');}).join('');}

    function removeToolbar(){toolbar?.remove();toolbar=null;}
    function showToolbar(){
      if(!owner||!window.document?.body||toolbar?.isConnected)return;
      const bar=window.document.createElement('div');bar.id='mf-diagnostics-recorder';
      bar.setAttribute('role','group');bar.setAttribute('aria-label','Diagnostyka wydajności');
      bar.style.cssText='position:fixed;left:8px;bottom:8px;z-index:2147482000;display:flex;align-items:center;gap:4px;flex-wrap:wrap;max-width:calc(100vw - 16px);padding:4px;background:#231323;border:1px solid #795069;border-radius:8px;color:#fff;font:12px sans-serif';
      const label=window.document.createElement('span');label.textContent='● '+(state==='recording'?'Nagrywanie':'Zatrzymano');bar.append(label);
      function button(label,action){const b=window.document.createElement('button');b.type='button';b.textContent=label;b.style.cssText='padding:5px 8px;border:1px solid #795069;border-radius:5px;background:#352133;color:#fff;font:inherit';b.addEventListener('click',action);bar.append(b);}
      if(state==='recording'){button('Zacięcie',()=>window.MisioFlixDiagnosticSession.mark('lag'));button('Znacznik',()=>window.MisioFlixDiagnosticSession.mark('checkpoint'));}
      button('JSON',()=>window.MisioFlixDiagnosticSession.export());
      if(state==='recording')button('Stop',()=>window.MisioFlixDiagnosticSession.pause());
      button('Zakończ i pobierz raport',()=>void finish());
      toolbar=bar;window.document.body.append(bar);
    }
    function tabStatus(){return {transport:channel?'broadcast-channel':'unavailable',localTabId:tabId,peers:[...peers.values()].map(p=>({tabId:p.tabId,receivedUtc:p.receivedUtc,visible:p.visible,final:p.final,pages:(p.browser?.performance?.pages||[]).map(x=>x.route)}))};}
    function report(){
      const current=segment(), all=[...segments,current], incidents=all.flatMap((x,index)=>(x.performance.incidents||[]).map(e=>({...e,segment:index+1})));
      const summary={samples:all.reduce((n,x)=>n+x.performance.timeline.length,0),elapsedMs:all.reduce((n,x)=>n+x.performance.elapsedMs,0),incidentCounts:{longTasks:incidents.filter(x=>x.kind==='long-task').length,frameGaps:incidents.filter(x=>x.kind==='frame-gap').length,slowOperations:incidents.filter(x=>x.kind==='operation').length},worstIncidents:incidents.sort((a,b)=>b.durationMs-a.durationMs).slice(0,10)};
      const pages=new Map();let hits=0,misses=0;
      for(const x of all){hits+=x.cache?.hits||0;misses+=x.cache?.misses||0;for(const p of x.performance.pages||[]){const row=pages.get(p.route)||{route:p.route,visits:0,longTasks:0,longTaskMs:0,frameCount:0,slowFrames:0,peakDom:0,peakCards:0};for(const k of ['visits','longTasks','longTaskMs','frameCount','slowFrames'])row[k]+=p[k]||0;for(const k of ['peakDom','peakCards'])row[k]=Math.max(row[k],p[k]||0);pages.set(p.route,row);}}
      summary.pages=[...pages.values()];summary.cache={hits,misses,hitRate:hits+misses?hits/(hits+misses):null};summary.segmentCount=all.length;summary.longTasks=summary.pages.reduce((n,p)=>n+p.longTasks,0);summary.longTaskMs=summary.pages.reduce((n,p)=>n+p.longTaskMs,0);
      return {...current,session:{state,storageStatus,lifecycle:[...lifecycle],startedUtc,remainingMs:Math.max(0,deadline-Date.now()),droppedSegments,storageTruncated,previousSegments:[...segments],serverCaptureAvailable:!!capturedServer,toolbarPresent:!!toolbar?.isConnected,summary}};
    }
    // Raw document counters retained across reloads. Same-document pauses
    // must not be summed; snapshots are cumulative from document creation.
    const counterDocumentId=window.crypto?.randomUUID?.()||tabId+'-'+Date.now();
    function counters(){return {startup:window.MisioFlixStartup?.snapshot?.()||null,metadata:window.MisioFlixSharedMetadataStats?.()||null,cardSync:window.MisioFlixSharedCardStats?.()||null,adaptive:window.MisioFlixAdaptiveStats?.()||null,bodyObserver:window.MisioFlixBodyObserverStats?.()||null,flagScan:window.MisioFlixFlagScanStats?.()||null,malPaint:window.MisioFlixMalPaintStats?.()||null,localWatchScan:window.MisioFlixLocalWatchScanStats?.()||null,detailSchedule:window.MisioFlixDetailScheduleStats?.()||null,retainedCards:window.MisioFlixRetainedFilterStats?.()||null,resumeReads:window.MisioFlixResumeReadStats?.()||null,watchlistReads:window.MisioFlixWatchlistReadStats?.()||null,catalogSync:window.MisioFlixUnitedStats?.()||null,watchIndex:window.MisioFlixWatchIndexStats?.()||null,frameBatch:window.MisioFlixFrameBatch?.stats?.()||null,windowWork:window.MisioFlixWindowWorkStats?.()||null,clientScan:window.MisioFlixClientScanStats?.()||null};}
    function segment(){return {...d.snapshot(),performance:sampler.snapshot(),counterDocumentId,counterSemantics:'document-cumulative',...counters()};}
    function addSegment(){const value=segment();if(!value.performance.timeline.length&&!value.metrics.length)return;segments.push(value);while(segments.length>=MAX_SEGMENTS){segments.shift();droppedSegments++;}}
    function persist(){
      if(!owner)return;
      try{
        const saved=[...segments];const current=segment();if(current.performance.timeline.length||current.metrics.length)saved.push(current);
        const data={scopeKey:scopeFingerprint(owner),group,deadline,state,lifecycle,segments:saved,startedUtc,capturedServer,droppedSegments,storageTruncated};
        let encoded=JSON.stringify(data);
        // Bound synchronous storage work and preserve recent samples if quota is small.
        while(encoded.length>1500000&&data.segments.length>1){data.segments.shift();data.droppedSegments++;data.storageTruncated=true;encoded=JSON.stringify(data);}
        if(encoded.length>1500000){const last=data.segments.at(-1);if(last){last.performance.timeline=last.performance.timeline.slice(-120);data.storageTruncated=true;encoded=JSON.stringify(data);}}
        window.sessionStorage.setItem(STORAGE,encoded);storageStatus='available';storageTruncated=data.storageTruncated;
      }catch{storageStatus='unavailable-or-full';}
    }
    function erase(){try{window.sessionStorage.removeItem(STORAGE);}catch{}}
    function stopMonitor(){if(monitor)window.clearInterval?.(monitor);monitor=0;}
    function watch(){if(monitor||!window.setInterval)return;monitor=window.setInterval(()=>{guard();if(!owner)restore();if(state==='recording')showToolbar();if(!owner&&!hasSaved())stopMonitor();},2000);}
    function hasSaved(){try{return !!window.sessionStorage.getItem(STORAGE);}catch{return false;}}
    function clear(){window.clearTimeout?.(expiry);stopMonitor();d.setEnabled(false);sampler.clear();removeToolbar();owner='';group=null;peers.clear();expected.clear();deadline=0;segments=[];missingSince=0;state='idle';capturedServer=null;droppedSegments=0;storageTruncated=false;startedUtc=null;erase();}
    function guard(){
      if(!owner)return;const info=identity(),next=info.key;
      if(info.loggedOut||(next&&next!==owner)){clear();lifecycle=[];note(info.loggedOut?'logged-out':'account-changed');return;}
      if(!next){if(!missingSince){missingSince=Date.now();note('identity-temporarily-unavailable');}if(state==='recording'){sampler.stop();state='waiting-identity';removeToolbar();persist();}if(Date.now()-missingSince>30000){clear();lifecycle=[];note('identity-lost');}}
      else{missingSince=0;if(state==='waiting-identity'){addSegment();launch();}}
    }
    function launch(){
      if(!owner)return false;if(Date.now()>=deadline){pause('limit');return false;}
      try{d.setEnabled(true);d.reset();sampler.clear();state='recording';sampler.start();if(!sampler.isActive()||!sampler.snapshot().timeline.length)throw Error('start');note('browser-started');showToolbar();window.clearTimeout?.(expiry);expiry=window.setTimeout?.(()=>pause('limit'),Math.max(0,deadline-Date.now()))||0;watch();persist();return true;}
      catch{sampler.stop();state='failed';note('browser-start-failed');watch();persist();return false;}
    }
    function pause(reason='user'){if(!owner)return;if(sampler.isActive())sampler.sample('pause');sampler.stop();window.clearTimeout?.(expiry);state='paused';note(reason==='limit'?'time-limit':'browser-paused');removeToolbar();persist();}
    function restore(){
      if(owner)return;let saved;try{saved=JSON.parse(window.sessionStorage.getItem(STORAGE)||'null');}catch{storageStatus='unavailable-or-full';return;}if(!saved)return;
      const info=identity();if(info.loggedOut){erase();return;}const key=info.key;if(!key){if(!Number.isFinite(saved.deadline)||Date.now()>=saved.deadline){erase();return;}watch();return;}if(scopeFingerprint(key)!==saved.scopeKey||!Number.isFinite(saved.deadline)){erase();return;}
      owner=key;group=saved.group||null;deadline=saved.deadline;segments=(saved.segments||[]).slice(-MAX_SEGMENTS);lifecycle=(saved.lifecycle||[]).slice(-60);startedUtc=saved.startedUtc;capturedServer=saved.capturedServer||null;droppedSegments=saved.droppedSegments||0;storageTruncated=!!saved.storageTruncated;note('page-restored');watch();
      if((saved.state==='recording'||saved.state==='waiting-identity')&&Date.now()<deadline){while(segments.length>=MAX_SEGMENTS){segments.shift();droppedSegments++;}launch();}else{state=saved.state==='finished'?'finished':'paused';d.setEnabled(true);persist();}
    }
    function download(data,name){const url=URL.createObjectURL(new Blob([JSON.stringify(data,null,2)],{type:'application/json'}));const a=window.document.createElement('a');a.href=url;a.download=name;a.click();window.setTimeout(()=>URL.revokeObjectURL(url),1000);}
    async function serverQuery(path='',method='GET'){const api=apiClient(),token=typeof api?.accessToken==='function'?api.accessToken():api?.accessToken;if(!token||!api?.getUrl)throw Error('api-unavailable');const controller=new AbortController(),timeout=window.setTimeout(()=>controller.abort(),12000);try{const r=await fetch(api.getUrl('MisioFlix/api/diagnostics'+path),{method,signal:controller.signal,cache:'no-store',headers:{Authorization:'MediaBrowser Client="MisioFlix", Device="Jellyfin Web", DeviceId="misioflix-diagnostics", Version="0.4.252", Token="'+String(token).replace(/["\r\n]/g,'')+'"'}});if(!r.ok)throw Error('http-'+r.status);const data=await r.json();if(typeof data?.enabled!=='boolean'||!Array.isArray(data.metrics))throw Error('invalid-response');return data;}finally{window.clearTimeout(timeout);}}
    async function finish(){
      if(finishing||!owner)return;finishing=true;const original=owner;
      if(state!=='finished')pause();if(group){send('finish');await new Promise(resolve=>window.setTimeout(resolve,1100));}if(scope()!==original){finishing=false;return;}let serverError=null,serverStopConfirmed=!!capturedServer;
      try{if(!capturedServer){const server=await serverQuery('/enable?enabled=false&capture=true','POST');if(scope()!==original)return;capturedServer=server;serverStopConfirmed=!server.enabled;if(!serverStopConfirmed)serverError='server-stop-not-confirmed';}}catch{serverError='server-report-unavailable';}
      finally{finishing=false;}
      if(scope()!==original)return;if(serverStopConfirmed)state='finished';note(serverError||'report-complete');persist();
      download({schemaVersion:3,server:capturedServer,serverError,serverStopConfirmed,browser:report(),tabs:{transport:channel?'broadcast-channel':'unavailable',localTabId:tabId,otherTabs:[...peers.values()],missingFinal:[...expected].filter(id=>!peers.get(id)?.final),coverage:peers.size?'multiple-tabs':'local-tab-only'}},'MisioFlix-diagnostics.json');return {server:capturedServer,serverError,serverStopConfirmed};
    }
    window.MisioFlixDiagnosticSession = Object.freeze({
      tabStatus(){guard();return tabStatus();},
      bindApi(getter){if(typeof getter==='function')provider=getter;restore();hello();},
      setEnabled(value,getter){if(typeof getter==='function')provider=getter;guard();if(!value){send('off');clear();lifecycle=[];return false;}const info=identity();if(!info.key){state='failed';note(info.reason);return false;}if(owner===info.key&&sampler.isActive()){showToolbar();return true;}if(owner!==info.key||Date.now()>=deadline||state==='finished'){clear();lifecycle=[];owner=info.key;deadline=Date.now()+LIMIT;startedUtc=new Date().toISOString();group=window.crypto?.randomUUID?.()||tabId+'-'+Date.now();note('session-start');}else if(owner&&['paused','failed','waiting-identity'].includes(state)){addSegment();}const ok=launch();if(ok){announce();publish(true);}return ok;},
      reset(){guard();if(owner){segments=[];lifecycle=[];capturedServer=null;droppedSegments=0;storageTruncated=false;deadline=Date.now()+LIMIT;startedUtc=new Date().toISOString();peers.clear();expected.clear();send('reset',{deadline,startedUtc});launch();}},
      snapshot(){guard();restore();if(owner&&!scope())return {schemaVersion:3,enabled:false,metrics:[],performance:{active:false,timeline:[]},session:{state:'waiting-identity',lifecycle:[...lifecycle]}};if(owner&&sampler.isActive())sampler.sample('export');return report();},
      isEnabled(){guard();return Boolean(owner&&state!=='waiting-identity');},
      start(operation, cache) { if(!owner)return noop; guard(); if(!owner||!sampler.isActive())return noop; const end=d.start(operation,cache), at=window.performance.now(), gen=sampler.generation(); let done=false;return ()=>{if(done)return;done=true;guard(); if(gen!==sampler.generation())return; end(); sampler.observeWork(operation,window.performance.now()-at);}; },
      measure(operation) { if(!owner)return noop;guard();if(!owner||!sampler.isActive())return noop;const gen=sampler.generation();let done=false;return duration=>{if(done)return;done=true;guard();if(gen!==sampler.generation()||!sampler.isActive()||!Number.isFinite(duration)||duration<0)return;d.record(operation,duration);sampler.observeWork(operation,duration);}; },
      observerStart(operation, entries) { if(!owner)return;guard();if(!owner||!sampler.isActive())return;const end=d.start(operation),at=window.performance.now(),gen=sampler.generation();let count=0,added=0,removed=0,done=false;for(const entry of entries||[]){count++;added+=entry.addedNodes?.length||0;removed+=entry.removedNodes?.length||0;}return ()=>{if(done)return;done=true;guard();if(gen!==sampler.generation())return;end();sampler.observeWork(operation,window.performance.now()-at,count,added,removed);}; },
      library(event,offset,returned,appended){if(owner){guard();sampler.library(event,offset,returned,appended);}},
      mark(label){guard();sampler.mark(label);},
      united(event,counts){if(owner){guard();sampler.united(event,counts);}},
      homeStartup(mount){if(!owner)return null;guard();if(!sampler.isActive())return null;const gen=sampler.generation(),valid=()=>sampler.isActive()&&sampler.generation()===gen&&scope()===owner;const layout=window.MisioFlixDiagnostics.createHomeStartupProbe(window,mount,(event,counts)=>this.united(event,counts),valid);const posters=window.MisioFlixDiagnostics.createPosterStartupProbe(window,layout.mark,valid);const screen=window.MisioFlixDiagnostics.createHomeScreenProbe(window,layout.mark,valid);return {mark(event,counts){layout.mark(event,counts);if(event==='home-startup-tasks-settled')screen.tasksSettled();},setRoot:screen.setRoot,note(area,kind){layout.note(area,kind);posters.note(area,kind);screen.note(area,kind);},posterReplaced(previous,actual){posters.replaced(previous,actual);screen.replaced();},stop(){layout.stop();posters.stop();screen.stop();}};},
      pause(){guard();if(scope()===owner)pause();},
      resume(){guard();if(owner&&!sampler.isActive())this.setEnabled(true);},
      export(){guard();if(owner&&scope()===owner)download(this.snapshot(),'MisioFlix-browser-diagnostics.json');},
      finish(){guard();if(owner&&scope()===owner)return finish();},
      cacheResult(hit) { guard(); if(sampler.isActive())d.cacheResult(hit); },
      apiError() { guard(); if(sampler.isActive())d.apiError(); }
    });
    window.addEventListener('hashchange',()=>{guard();restore();if(state==='recording')showToolbar();});
    window.addEventListener('pagehide',()=>{if(owner){if(sampler.isActive())sampler.sample('pagehide');persist();publish(true);}});
    function recoverRecorder(){guard();restore();if(owner&&state==='recording'){showToolbar();persist();}hello();}
    window.addEventListener('pageshow',recoverRecorder);
    window.addEventListener('focus',recoverRecorder);
    window.document?.addEventListener?.('visibilitychange',()=>{if(window.document.hidden){if(owner)persist();}else recoverRecorder();});
    restore();hello();if(channel){let discoveryAttempts=0;const discovery=window.setInterval?.(()=>{hello();if(scope()||++discoveryAttempts>=30)window.clearInterval?.(discovery);},1000);window.addEventListener('focus',hello);window.document?.addEventListener?.('visibilitychange',()=>{if(!window.document?.hidden)hello();});}
  })();
}
