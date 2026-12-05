/* MisioFlix: opt-in, bounded diagnostics; no request payloads or credentials. */
(function (root, factory) {
  if (typeof module === 'object' && module.exports) module.exports = factory();
  else root.MisioFlixDiagnostics = factory();
})(typeof globalThis !== 'undefined' ? globalThis : this, function () {
  'use strict';
  const operations = Object.freeze(['catalog', 'recommendations', 'carouselRender', 'filterChange', 'playHandoff', 'recommendationCards', 'client.markSections', 'client.markCards', 'client.syncPrimaryPoster', 'client.flushMetadata', 'client.queueMetadata', 'client.observeVisible', 'client.IntersectionObserver.1', 'client.mfDecorateFolders', 'client.IntersectionObserver.2', 'client.decorate', 'client.MutationObserver.3', 'library-scroll.verifyNativeQuery', 'library-scroll.reset', 'library-scroll.configure', 'library-scroll.loadMore', 'library-scroll.reconcile', 'library-scroll.MutationObserver.1', 'local-watch.paint', 'local-watch.paintSearchRows', 'local-watch.refresh', 'language-flags.paint', 'language-flags.flush', 'language-flags.scan', 'language-flags.IntersectionObserver.1', 'language-flags.MutationObserver.2', 'mal.decorateMalEpisodeFrames', 'mal.decorateMalCards', 'mal.request', 'mal.renderArchive', 'mal.renderEntry', 'mal.syncDetails', 'mal.tick', 'mal.MutationObserver.1', 'details.syncAnimeDetailsControls', 'details.loadQuick', 'details.loadViewingHistory', 'details.update', 'details.MutationObserver.1', 'details.MutationObserver.2', 'home.IntersectionObserver.1', 'home.renderCard', 'home.paintWatchlistShelf', 'home.loadShelf', 'home.paintSearchResults', 'home.appendMoreResults', 'home.refreshGenreCounts', 'home.loadSearch', 'home.fetchRecommendationCardBatch', 'home.loadRecommendationPage', 'home.paintRecommendationSets', 'home.IntersectionObserver.2', 'home.renderLibraryRows', 'home.IntersectionObserver.3', 'home.mount', 'home.reconcile', 'home.MutationObserver.4', 'appearance.apply', 'appearance.refreshPreview', 'appearance.ResizeObserver.1', 'marks.posterContent', 'marks.nativePosterContent', 'marks.IntersectionObserver.1', 'local-watch.MutationObserver.1', 'client.MutationObserver.4', 'home.MutationObserver.5', 'details.ResizeObserver.3']);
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
    if (/^#\/?home(?:\/|$)/.test(path))return 'home';
    if (/^#\/?(?:list|movies|tv|music|boxsets|mixed|library)(?:\/|$)/.test(path))return 'library';
    if (/^#\/?details(?:\/|$)/.test(path))return 'details';
    if (/^#\/?search(?:\/|$)/.test(path))return 'search';
    if (/^#\/?(?:video|playback|player)(?:\/|$)/.test(path))return 'player';
    if (/^#\/?(?:dashboard|configurationpage|settings|plugins)(?:\/|$)/.test(path))return 'admin';
    return 'other';
  }
  const mfEndpoints=['catalog','overlays','local-watch','language-flags','rating-offers','viewing-history','item','resume','home/libraries','home/shelf','home/shelves','home/carousel-facts','home/recommendation-cards','home/recommendation-genres','home/recommendation-options','home/recommendation-watch-status','home/resume','home/history-index','home/watchlist','home/preferences','home/carousel-layout','home/collections','home/viewing-statistics','home/pending-mal','mal/item','mal/status','mal/resolve','mal/connection','mal/update','mal/archive/status','mal/archive/watch-status','diagnostics'];
  function resourceKind(name,base,initiator) {
    let url;try{url=new URL(name,base);}catch{return 'other';}
    try{if(url.origin!==new URL(base).origin)return 'external';}catch{return 'other';}
    const p=url.pathname.toLowerCase();
    const m=p.match(/\/misioflix\/api\/([^?#]+)/);
    if(m){const endpoint=mfEndpoints.find(x=>m[1]===x||m[1].startsWith(x+'/'));return endpoint?'mf:'+endpoint:'mf:other';}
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
  function createBrowserSampler(win,{valid=()=>true,onLimit=()=>{},capacity=720,interval=5000}={}) {
    const perf=win.performance, doc=win.document;
    const version=String(doc?.currentScript?.src||'').match(/[?&]v=(\d+\.\d+\.\d+\.\d+)(?:&|$)/)?.[1]||'0.4.243.0';
    let active=false, started=0, stopped=0, timer=0, raf=0, lastFrame=0, observers=[], listeners=[], current='other', generation=0, routeSerial=0;
    let timeline=[], markers=[], network=new Map(), work=new Map(), intervalWork=new Map(), intervalNetwork=new Map(), errorKinds=new Map(), support=[], pages=new Map(), lastOffsets=new Set(), frame=null, windowStats=null;
    const clock=()=>perf?.now?.()||0, round=n=>Math.round(n*10)/10, finite=n=>Number.isFinite(n)&&n>=0;
    const freshFrame=()=>({count:0,sumMs:0,maxMs:0,over25:0,over50:0,over100:0});
    const freshWindow=()=>({scrollEvents:0,clicks:0,keys:0,longTasks:0,longTaskMs:0,maxLongTaskMs:0,layoutShifts:0,layoutShiftScore:0,errors:0,rejections:0,mediaWaiting:0,mediaStalled:0,mediaPlaying:0,mediaSeeking:0,mediaErrors:0});
    const keep=(list,item,limit=capacity)=>{if(list.length>=limit)list.shift();list.push(item);};
    function page(){let p=pages.get(current);if(!p){p={visits:0,samples:0,peakDom:0,peakCards:0,peakExtra:0,scrollEvents:0,longTasks:0,longTaskMs:0,frameCount:0,slowFrames:0};pages.set(current,p);}return p;}
    function stat(map,key){let s=map.get(key);if(!s){s={count:0,totalMs:0,maxMs:0};map.set(key,s);}return s;}
    function observeWork(op,duration,records,added,removed){if(!active||!operations.includes(op)||!finite(duration))return;for(const map of [work,intervalWork]){const s=stat(map,current+'|'+op);s.count++;s.totalMs+=duration;s.maxMs=Math.max(s.maxMs,duration);if(finite(records)){s.records=(s.records||0)+records;s.added=(s.added||0)+added;s.removed=(s.removed||0)+removed;}}}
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
    function sample(reason='interval'){
      if(!active||!valid())return;
      const t=clock(), count=selector=>doc?.querySelectorAll?.(selector)?.length||0;
      const dom={elements:doc?.getElementsByTagName?.('*')?.length||0,nativeCards:count('.card[data-id]:not([data-mf-library-infinite-card])'),extraCards:count('[data-mf-library-infinite-card]'),homeCards:count('.mf-home-card'),decorated:count('[data-mf-overlay-ready]'),playedIndicators:count('.card .playedIndicator'),nativeButtons:count('.card .cardOverlayButton:not(.mf-native-detail-play)'),mfOverlays:count('.mf-native-overlay'),flags:count('.mf-language-flags'),images:count('img'),canvas:count('canvas'),svg:count('svg'),lazyHidden:count('.lazy-hidden'),popouts:count('.mf-home-search-overlay,.mf-ap-overlay')};
      const video=doc?.querySelector?.('video');let playback=null;
      if(video){try{const q=video.getVideoPlaybackQuality?.();let bufferedAhead=0;for(let i=0;i<video.buffered.length;i++){if(video.buffered.start(i)<=video.currentTime&&video.buffered.end(i)>=video.currentTime){bufferedAhead=video.buffered.end(i)-video.currentTime;break;}}playback={paused:video.paused,seeking:video.seeking,readyState:video.readyState,networkState:video.networkState,width:video.videoWidth,height:video.videoHeight,bufferedAheadSeconds:round(bufferedAhead),totalFrames:q?.totalVideoFrames??null,droppedFrames:q?.droppedVideoFrames??null};}catch{}}
      const heap=perf?.memory, mem=heap&&finite(heap.usedJSHeapSize)?{usedBytes:heap.usedJSHeapSize,totalBytes:heap.totalJSHeapSize,limitBytes:heap.jsHeapSizeLimit}:null;
      const surface=doc?.querySelector?.('.mf-ap-overlay')?'appearance':doc?.querySelector?.('.mf-home-search-overlay')?'popout-or-search':current;
      const p=page();p.samples++;p.peakDom=Math.max(p.peakDom,dom.elements);p.peakCards=Math.max(p.peakCards,dom.nativeCards+dom.extraCards+dom.homeCards);p.peakExtra=Math.max(p.peakExtra,dom.extraCards);p.scrollEvents+=windowStats.scrollEvents;p.longTasks+=windowStats.longTasks;p.longTaskMs+=windowStats.longTaskMs;p.frameCount+=frame.count;p.slowFrames+=frame.over50;
      keep(timeline,{atMs:round(t-started),route:current,visit:routeSerial,reason,surface,visible:!doc?.hidden,viewport:{width:win.innerWidth??null,height:win.innerHeight??null},dom,heap:mem,playback,hotWork:summary(intervalWork,12),network:summary(intervalNetwork,12),frames:{...frame,meanMs:frame.count?round(frame.sumMs/frame.count):null},activity:{...windowStats},samplerMs:round(clock()-t)});
      frame=freshFrame();windowStats=freshWindow();intervalWork.clear();intervalNetwork.clear();return timeline[timeline.length-1];
    }
    function mark(label='checkpoint'){if(!active||!valid())return;const event=['checkpoint','scroll-start','lag','scroll-end','home','library','search','details','playback'].includes(label)?label:'checkpoint';keep(markers,{atMs:round(clock()-started),route:current,visit:routeSerial,event},128);sample(event);}
    function transition(){if(!active||!valid())return;sample('route-end');current=routeKind(win.location?.hash);routeSerial++;page().visits++;lastOffsets.clear();lastFrame=0;keep(markers,{atMs:round(clock()-started),route:current,visit:routeSerial,event:'route'},128);}
    function recordError(event,rejection){
      const allowed=['Error','TypeError','RangeError','ReferenceError','SyntaxError','AbortError','NetworkError','NotAllowedError','QuotaExceededError','SecurityError','InvalidStateError'];
      let type='other',source='other';try{const name=(rejection?event.reason:event.error)?.name;if(allowed.includes(name))type=name;const file=String(event.filename||'').split('?')[0];const match=file.match(/\/MisioFlix\/assets\/(client|home|marks|library-scroll|details|local-watch|language-flags|mal|appearance|diagnostics|catalog-rules|next-episode-watch|player-back)\.js$/i);if(match)source='mf:'+match[1].toLowerCase();else if(/jellyfin[^/]*\.bundle\.js$/i.test(file))source='jf:bundle';else if(/JellyfinEnhanced/i.test(file))source='je';}catch{}
      const key=current+'|'+(rejection?'rejection':'error')+'|'+source+'|'+type;errorKinds.set(key,(errorKinds.get(key)||0)+1);
    }
    function on(target,name,fn,options){if(!target?.addEventListener)return;target.addEventListener(name,fn,options);listeners.push(()=>target.removeEventListener?.(name,fn,options));}
    function frameTick(t){if(!active)return;if(!doc?.hidden&&lastFrame){const dt=t-lastFrame;if(dt>0){frame.count++;frame.sumMs+=dt;frame.maxMs=Math.max(frame.maxMs,dt);if(dt>25)frame.over25++;if(dt>50)frame.over50++;if(dt>100)frame.over100++;}}lastFrame=doc?.hidden?0:t;raf=win.requestAnimationFrame?.(frameTick)||0;}
    function start(){
      if(active)return;active=true;generation++;started=clock();stopped=0;current=routeKind(win.location?.hash);routeSerial=1;frame=freshFrame();windowStats=freshWindow();page().visits++;
      for(const type of ['resource','longtask','layout-shift','event','long-animation-frame','paint','largest-contentful-paint']){
        if(!win.PerformanceObserver?.supportedEntryTypes?.includes(type))continue;
        try{const observer=new win.PerformanceObserver(list=>{if(!active||!valid())return;for(const e of list.getEntries()){
          if(e.startTime<started)continue;
          if(type==='resource')resource(e);
          else if(type==='longtask'){windowStats.longTasks++;windowStats.longTaskMs+=e.duration;windowStats.maxLongTaskMs=Math.max(windowStats.maxLongTaskMs,e.duration);}
          else if(type==='layout-shift'){if(!e.hadRecentInput){windowStats.layoutShifts++;windowStats.layoutShiftScore+=e.value;}}
          else {const s=stat(work,current+'|browser.'+type);s.count++;s.totalMs+=e.duration||0;s.maxMs=Math.max(s.maxMs,e.duration||0);if(type==='event'&&finite(e.processingStart-e.startTime))s.inputDelayMs=(s.inputDelayMs||0)+e.processingStart-e.startTime;if(type==='long-animation-frame'&&finite(e.blockingDuration))s.blockingMs=(s.blockingMs||0)+e.blockingDuration;}
        }});observer.observe({type,...(type==='event'?{durationThreshold:16}:{})});observers.push(observer);support.push(type);}catch{}
      }
      on(win,'hashchange',transition);on(doc,'scroll',()=>{windowStats.scrollEvents++;},{capture:true,passive:true});on(doc,'click',()=>{windowStats.clicks++;},{capture:true,passive:true});on(doc,'keydown',()=>{windowStats.keys++;},{capture:true,passive:true});on(win,'error',e=>{windowStats.errors++;recordError(e,false);},true);on(win,'unhandledrejection',e=>{windowStats.rejections++;recordError(e,true);});for(const [event,key] of [['waiting','mediaWaiting'],['stalled','mediaStalled'],['playing','mediaPlaying'],['seeking','mediaSeeking'],['error','mediaErrors']])on(doc,event,e=>{if(e.target?.tagName==='VIDEO')windowStats[key]++;},true);on(doc,'visibilitychange',()=>{lastFrame=0;sample('visibility');});
      if(win.requestAnimationFrame)raf=win.requestAnimationFrame(frameTick);
      if(win.setInterval)timer=win.setInterval(()=>{if(!valid())return;if(clock()-started>=3600000){sample('limit');stop();onLimit();return;}sample();},interval);
      sample('start');
    }
    function stop(){if(active)stopped=clock();active=false;generation++;if(timer)win.clearInterval?.(timer);if(raf)win.cancelAnimationFrame?.(raf);timer=raf=0;lastFrame=0;for(const o of observers)o.disconnect();for(const remove of listeners)remove();observers=[];listeners=[];}
    function clear(){stop();started=stopped=0;timeline=[];markers=[];network=new Map();work=new Map();intervalWork=new Map();intervalNetwork=new Map();errorKinds=new Map();pages=new Map();lastOffsets=new Set();support=[];}
    function snapshot(){
      const nav=perf?.getEntriesByType?.('navigation')?.[0];
      const navigation=nav?Object.fromEntries(['duration','domInteractive','domContentLoadedEventEnd','loadEventEnd','responseStart','responseEnd','transferSize'].filter(k=>finite(nav[k])).map(k=>[k,nav[k]])):null;
      return {schemaVersion:2,pluginVersion:version,active,elapsedMs:routeSerial&&timeline.length?round(Math.max(0,(active?clock():stopped)-started)):0,sampleIntervalMs:interval,timelineCapacity:capacity,supportedEntryTypes:[...support],device:{width:win.innerWidth??null,height:win.innerHeight??null,dpr:win.devicePixelRatio??null,logicalCores:win.navigator?.hardwareConcurrency??null,deviceMemoryGiB:win.navigator?.deviceMemory??null},navigation,pages:[...pages].map(([route,v])=>({route,...v})),network:[...network].map(([key,v])=>({key,...v})),errors:[...errorKinds].map(([key,count])=>({key,count})),work:[...work].map(([key,v])=>({key,...v})),timeline:timeline.map(v=>JSON.parse(JSON.stringify(v))),markers:markers.map(v=>({...v}))};
    }
    return Object.freeze({start,stop,clear,sample,mark,snapshot,observeWork,library,isActive:()=>active,generation:()=>generation});
  }
  return Object.freeze({ createDiagnostics, createBrowserSampler, routeKind, resourceKind });
});

// Browser-only session: opt-in on the admin page, never persisted or sent.
if (typeof window !== 'undefined' && window.MisioFlixDiagnostics && !window.MisioFlixDiagnosticSession) {
  (() => {
    const d = window.MisioFlixDiagnostics.createDiagnostics(), noop=()=>{};
    let owner = '';
    const sampler=window.MisioFlixDiagnostics.createBrowserSampler(window,{valid:()=>{guard();return Boolean(owner);},onLimit:()=>removeToolbar()});
    function scope() {
      try {
        const api = typeof ApiClient !== 'undefined' && ApiClient ? ApiClient : window.ApiClient || window.ConnectionManager?.getApiClient?.();
        const uid = api?.getCurrentUserId?.();
        const sid = (typeof api?.serverId === 'function' ? api.serverId() : api?.serverId) || window.ConnectionManager?.getCurrentServer?.()?.Id || (typeof api?.serverAddress === 'function' ? api.serverAddress() : api?.serverAddress);
        const token = typeof api?.accessToken === 'function' ? api.accessToken() : api?.accessToken;
        return uid && sid && token ? JSON.stringify([sid, uid]) : '';
      } catch { return ''; }
    }
    let toolbar=null;
    function removeToolbar(){toolbar?.remove();toolbar=null;}
    function showToolbar(){
      if(!window.document?.body||toolbar?.isConnected)return;
      const bar=window.document.createElement('div');bar.id='mf-diagnostics-recorder';
      bar.setAttribute('role','group');bar.setAttribute('aria-label','Diagnostyka wydajności');
      bar.style.cssText='position:fixed;left:8px;bottom:8px;z-index:2147482000;display:flex;gap:4px;flex-wrap:wrap;max-width:calc(100vw - 16px);padding:4px;background:#231323;border:1px solid #795069;border-radius:8px;color:#fff;font:12px sans-serif';
      function button(label,action){const b=window.document.createElement('button');b.type='button';b.textContent=label;b.style.cssText='padding:5px 8px;border:1px solid #795069;border-radius:5px;background:#352133;color:#fff;font:inherit';b.addEventListener('click',action);bar.append(b);}
      button('Zacięcie',()=>window.MisioFlixDiagnosticSession.mark('lag'));
      button('Znacznik',()=>window.MisioFlixDiagnosticSession.mark('checkpoint'));
      button('JSON',()=>window.MisioFlixDiagnosticSession.export());
      button('Stop',()=>window.MisioFlixDiagnosticSession.pause());
      toolbar=bar;window.document.body.append(bar);
    }
    function guard() { if (owner && owner !== scope()) { d.setEnabled(false); sampler.clear(); removeToolbar(); owner = ''; } }
    window.MisioFlixDiagnosticSession = Object.freeze({
      setEnabled(value) { guard(); const next=value?scope():''; if(next===owner){if(next&&!sampler.isActive()){d.reset();sampler.clear();sampler.start();showToolbar();}return;} owner=next; d.setEnabled(Boolean(owner)); if(owner){sampler.clear();sampler.start();showToolbar();}else{sampler.clear();removeToolbar();} },
      reset() { guard(); d.reset(); sampler.clear(); if(owner){sampler.start();showToolbar();} },
      snapshot() { guard(); if(owner&&sampler.isActive())sampler.sample('export'); return {...d.snapshot(),performance:sampler.snapshot()}; },
      isEnabled() { guard(); return Boolean(owner); },
      start(operation, cache) { if(!owner)return noop; guard(); if(!owner||!sampler.isActive())return noop; const end=d.start(operation,cache), at=window.performance.now(), gen=sampler.generation(); let done=false;return ()=>{if(done)return;done=true;guard(); if(gen!==sampler.generation())return; end(); sampler.observeWork(operation,window.performance.now()-at);}; },
      observerStart(operation, entries) { if(!owner)return;guard();if(!owner||!sampler.isActive())return;const end=d.start(operation),at=window.performance.now(),gen=sampler.generation();let count=0,added=0,removed=0,done=false;for(const entry of entries||[]){count++;added+=entry.addedNodes?.length||0;removed+=entry.removedNodes?.length||0;}return ()=>{if(done)return;done=true;guard();if(gen!==sampler.generation())return;end();sampler.observeWork(operation,window.performance.now()-at,count,added,removed);}; },
      library(event,offset,returned,appended){if(owner){guard();sampler.library(event,offset,returned,appended);}},
      mark(label){guard();sampler.mark(label);},
      pause(){guard();if(owner){sampler.sample('pause');sampler.stop();removeToolbar();}},
      resume(){guard();if(owner&&!sampler.isActive()){d.reset();sampler.clear();sampler.start();showToolbar();}},
      export(){const report=this.snapshot();if(!owner||!window.document)return;const url=URL.createObjectURL(new Blob([JSON.stringify(report,null,2)],{type:'application/json'}));const a=window.document.createElement('a');a.href=url;a.download='MisioFlix-browser-diagnostics.json';a.click();window.setTimeout(()=>URL.revokeObjectURL(url),1000);},
      cacheResult(hit) { guard(); if(sampler.isActive())d.cacheResult(hit); },
      apiError() { guard(); if(sampler.isActive())d.apiError(); }
    });
    window.addEventListener('hashchange', guard);
  })();
}
