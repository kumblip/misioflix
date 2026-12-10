/* MisioFlix — read-only, progressively hydrated PL/EN audio & subtitle badges.
 * Completely independent of MAL, Simkl, playback, subtitles selection and cards' click handlers.
 * ○ = audio, ◇ = subtitles, pentagon = both. Verified media streams only.
 */
(() => {
  'use strict';
  if (window.__MISIOFLIX_LANGUAGE_FLAGS__) return;
  window.__MISIOFLIX_LANGUAGE_FLAGS__ = true;

  const hexId = /^[0-9a-f]{32}$/;
  const selector = '.mf-home-card .mf-home-poster, .mf-home-resume-card, .card[data-id], .MuiCard-root[data-id]';
  const cache = new Map();
  const absent = new Map(); // Short, revision-bound absence, never an invented language flag.
  const observing = new WeakMap();
  const pending = new Map();
  const inflight = new Map();
  let flushTimer=0;
  const MAX_FLAGS_CACHE=4096;
  let io = null;
  let scheduled = false;
  let fullScan=true,lastScope=null,lastEpoch=-1;
  const dirtyCards=new Set();
  const scanStats={full:0,partial:0,candidates:0,playerDeferred:0};
  window.MisioFlixFlagScanStats=()=>({...scanStats});
  let busy = false;
  let serial = 0;
  let owner = '';
  let indexRevision=null;
  const normalizeId = x => String(x || '').replace(/-/g,'').toLowerCase();
  function token() {
    const c = window.ApiClient || window.ConnectionManager?.getApiClient?.();
    const v = c ? (typeof c.accessToken === 'function' ? c.accessToken() : c.accessToken) : '';
    return typeof v === 'string' ? v : '';
  }
  function tokenGuard() {
    const current = token();
    if (current === owner) return;
    owner = current;
    indexRevision=null;
    serial++;
    cache.clear();absent.clear();
    pending.clear();inflight.clear();clearTimeout(flushTimer);flushTimer=0;
    io?.disconnect();
    io = null;
    // No user/account metadata survives a Jellyfin account switch.
    for (const node of document.querySelectorAll('.mf-language-flags:not([data-mf-preview-flags])')) node.remove();
    // Existing cards should be reobserved with the new account.
    observedReset();
  }
  // WeakMap cannot be cleared; an epoch invalidates its entries.
  let observeEpoch = 0;
  function observedReset() { observeEpoch++; }

  function adoptRevision(revision,fromResponse=false){
    if(typeof revision!=='string'||!/^\d+$/.test(revision)||revision===indexRevision)return false;
    if(fromResponse&&indexRevision===null&&cache.size===0){indexRevision=revision;return true;}
    indexRevision=revision;serial++;cache.clear();absent.clear();pending.clear();inflight.clear();clearTimeout(flushTimer);flushTimer=0;io?.disconnect();io=null;observedReset();
    for(const node of document.querySelectorAll('.mf-language-flags:not([data-mf-preview-flags])'))node.remove();
    schedule();return true;
  }
  window.MisioFlixLegendLanguageFlag=(language,mode)=>globalThis.MisioFlixMarks.flagSvg(document,language,mode);
  const queuedPaints=new Map();let paintJob=null;
  function queuePaint(element,info,itemId){
    const frame=window.MisioFlixFrameBatch;
    if(!frame){paint(element,info,itemId);return;}
    queuedPaints.set(element,{info,itemId,serial,owner});
    if(paintJob)return;
    paintJob=frame.request(()=>{const player=window.MisioFlixPlayerActive?.();return ()=>{
      paintJob=null;const jobs=[...queuedPaints];queuedPaints.clear();
      if(owner!==token())return;
      if(player||document.hidden){for(const [target,job] of jobs)if(job.serial===serial&&job.owner===owner)observing.delete(target);return;}
      for(const [target,job] of jobs)if(job.serial===serial&&job.owner===owner)paint(target,job.info,job.itemId);
    };});
  }
  function paint(element, info, itemId) {const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('language-flags.paint');try{
    if (!element.isConnected || element.getAttribute('data-mf-flag-id') !== itemId) return;
    const old=element.querySelector(':scope > .mf-language-flags');
    const key=JSON.stringify([itemId,info?.pl,info?.en,Boolean(info?.partial)]);
    if(old&&old._mfFlagKey===key)return;
    old?.remove();
    const row=globalThis.MisioFlixMarks.flagRow(document,info);
    if(row)row._mfFlagKey=key;
    if(row)element.appendChild(row);
  }finally{mfPerfEnd243?.();}}
  function cardIdentity(card) {
    if(card.closest('#mf-appearance-preview'))return null;
    if (card.closest('.mf-home-collection-card') ||
        /^(BoxSet|Collection|Folder)$/i.test(card.getAttribute('data-type') || '')) return null;
    const home = card.matches('.mf-home-poster');
    const resume = card.matches('.mf-home-resume-card');
    if (!home && !resume && card.closest('.detailImageContainer,.dialog,#dashboardPage,[role="dialog"]')) return null;
    const target=home || resume ? card : card.querySelector('.cardScalable,.MuiCardMedia-root');
    if (!target) return null;
    let id = card.getAttribute('data-mf-language-id') || card.getAttribute('data-id') || card.getAttribute('data-mf-item-id');
    if (!id) {
      const href = home ? card.getAttribute('href') : card.querySelector('a[href*="details?id="]')?.getAttribute('href');
      id = /(?:[?#&]id=)([a-f\d-]{32,36})(?:[&#]|$)/i.exec(href||'')?.[1] || '';
    }
    id = normalizeId(id);
    return hexId.test(id) ? {id,target} : null;
  }
  function enqueue(id,target) {
    if (!owner||!target.isConnected) return;
    if (cache.has(id)) {queuePaint(target,cache.get(id),id);return;}
    if(absent.has(id)){if(absent.get(id)>Date.now())return;absent.delete(id);}
    if(inflight.has(id)){inflight.get(id).add(target);return;}
    if (!pending.has(id)) pending.set(id,new Set());
    pending.get(id).add(target);
    scheduleFlush(20);
  }
  function scheduleFlush(delay=0){if(flushTimer||busy||!pending.size)return;flushTimer=setTimeout(()=>{flushTimer=0;void flush();},delay);}
  async function flush() {const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('language-flags.flush');try{
    if (busy || !owner || !pending.size || window.MisioFlixPlayerActive?.()) return;
    // A virtual row may have left the viewport before its flag job starts.
    for(const [id,targets] of pending){for(const node of targets)if(!node.isConnected)targets.delete(node);if(!targets.size)pending.delete(id);}
    if(!pending.size)return;
    busy = true;
    const picked=[...pending.entries()].slice(0,24);
    for (const [key,targets] of picked){pending.delete(key);inflight.set(key,targets);}
    const requestOwner = owner, requestSerial = serial;
    const control = new AbortController();
    const timeout = setTimeout(()=>control.abort(),30000);
    try {
      let local=window.MisioFlixUnitedFlags?.(picked.map(([id])=>id),requestOwner);
      const isOwned=targets=>[...targets].every(node=>!!node.closest?.('#mf-home-0412,.mf-own-library-root,.mf-home-search-dialog,.mf-home-history-dialog,.mf-home-recommendation-dialog'));
      if(!local&&(picked.some(([,targets])=>isOwned(targets))||/^#\/(?:home)?(?:\?|$)/i.test(location.hash||'#/'))&&window.MisioFlixUnitedOwnedRead)local=await window.MisioFlixUnitedOwnedRead('/language-flags?ids='+encodeURIComponent(picked.map(([id])=>id).join(',')),requestOwner);
      const found=new Set((local?.items||[]).map(r=>normalizeId(r.id)));
      const missing=local?picked.filter(([id,targets])=>!found.has(id)&&!isOwned(targets)):picked;
      const q=missing.map(([id])=>id).join(',');
      const response = !missing.length&&local?{ok:true,json:async()=>local.items,headers:{get:()=>local.revision}}:await fetch('/MisioFlix/api/language-flags?ids='+encodeURIComponent(q), {
        headers:{Authorization:`MediaBrowser Client="MisioFlix", Device="Jellyfin Web", DeviceId="misioflix-language-flags", Version="1", Token="${requestOwner.replace(/["\r\n]/g,'')}"`},
        cache:'no-store', signal:control.signal
      });
      if (!response.ok) return; // Native cards and player must still work if unavailable.
      const fresh=await response.json();const values=local&&missing.length&&Array.isArray(fresh)?[...local.items,...fresh]:fresh;
      if (serial!==requestSerial || token()!==requestOwner) return;
      const revision=response.headers?.get?.('X-MisioFlix-Language-Revision');
      if(adoptRevision(revision,true))window.dispatchEvent(new CustomEvent('misioflix-language-index-observed',{detail:{revision}}));
      const requested=new Set(picked.map(([id])=>id)),returned=new Set();
      if(!Array.isArray(values)||values.some(result=>!result||!hexId.test(normalizeId(result.id))))return;
      for (const result of values) {
        const id=normalizeId(result.id);
        if (requested.has(id)){returned.add(id);absent.delete(id);cache.delete(id);cache.set(id,result);}
      }
      // A server-confirmed absence during the same revision can be reused for
      // fast recycling for five seconds. Never retain failed or unknown-revision reads.
      if(typeof revision==='string'&&revision===indexRevision&&/^\d+$/.test(revision)){
        for(const id of requested)if(!returned.has(id)&&!cache.has(id)){absent.delete(id);absent.set(id,Date.now()+5000);}
        while(absent.size>512)absent.delete(absent.keys().next().value);
      }
      while(cache.size>MAX_FLAGS_CACHE)cache.delete(cache.keys().next().value);
      for (const [id,targets] of picked) {
        const info=cache.get(id);
        // Absence is valid (permissions or media metadata missing); don't invent flags.
        if (!info) continue;
        if(!window.MisioFlixPlayerActive?.())for (const target of targets) queuePaint(target,info,id);
      }
    } catch (_) {
      // Read-only decoration: network failure does not affect playback or navigation.
    } finally {
      clearTimeout(timeout);
      for(const [key,targets] of picked)if(inflight.get(key)===targets)inflight.delete(key);
      busy = false;
      scheduleFlush(300);
    }
  }finally{mfPerfEnd243?.();}}
  function scan() {const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('language-flags.scan');try{
    scheduled = false;
    tokenGuard();
    if (!owner) return;
    if(window.MisioFlixPlayerActive?.()){fullScan=true;dirtyCards.clear();scanStats.playerDeferred++;return;}
    if (!io && 'IntersectionObserver' in window) {
      io = new IntersectionObserver((entries,observer) => {const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.observerStart?.('language-flags.IntersectionObserver.1',entries);try{
        if(observer!==io)return;
        for (const entry of entries) {
          if(!entry.target.isConnected){observer.unobserve(entry.target);observing.delete(entry.target);continue;}
          if (!entry.isIntersecting) continue;
          observer.unobserve(entry.target);
          const id=entry.target.getAttribute('data-mf-flag-id');
          if (hexId.test(id||'')) enqueue(id,entry.target);
        }
      }finally{mfPerfEnd243?.();}},{rootMargin:'200px 0px',threshold:0.01});
    }
    // A listing already owns its own scroll surface. Leave covered native
    // cards alone until it closes; flags are still hydrated in the listing.
    const scope=document.querySelector?.('.mf-home-recommendation-dialog')||document.querySelector?.('.mf-home-search-dialog')||document.querySelector?.('.mf-own-library-root')||document;
    const all=fullScan||scope!==lastScope||lastEpoch!==observeEpoch;
    const candidates=all?scope.querySelectorAll(selector):[...dirtyCards].filter(card=>card.isConnected&&(scope===document||scope.contains(card)));
    lastScope=scope;lastEpoch=observeEpoch;fullScan=false;dirtyCards.clear();
    scanStats[all?'full':'partial']++;scanStats.candidates+=candidates.length;
    scheduleFlush();
    for (const card of candidates) {
      const result=cardIdentity(card);
      if (!result) continue;
      const {id,target}=result;
      const previous=observing.get(target);
      if (previous && previous.id === id && previous.epoch === observeEpoch) continue;
      if(!cache.has(id))target.querySelector(':scope > .mf-language-flags')?.remove();
      target.setAttribute('data-mf-flag-id',id);
      observing.set(target,{id,epoch:observeEpoch});
      if (cache.has(id)) queuePaint(target,cache.get(id),id);
      else if (io) io.observe(target);
      else enqueue(id,target);
    }
  }finally{mfPerfEnd243?.();}}
  function schedule(partial=false) {
    if(partial!==true)fullScan=true;
    if (scheduled) return;
    scheduled=true;
    (window.requestAnimationFrame || (fn=>setTimeout(fn,40)))(scan);
  }
  const observer = new (window.MisioFlixBodyObserver||MutationObserver)(records => {const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.observerStart?.('language-flags.MutationObserver.2',records);try{
    // IntersectionObserver owns strong references until unobserve/disconnect.
    // Explicitly release removed virtual cards instead of retaining thousands
    // of detached posters which never intersect again.
    for(const record of records)for(const removed of record.removedNodes||[]){
      if(removed.nodeType!==1||removed.isConnected)continue;
      const targets=[...(removed.hasAttribute('data-mf-flag-id')?[removed]:[]),...removed.querySelectorAll('[data-mf-flag-id]')];
      for(const target of targets){io?.unobserve(target);observing.delete(target);const id=target.getAttribute('data-mf-flag-id');for(const map of [pending,inflight]){const set=map.get(id);if(set){set.delete(target);if(!set.size&&map===pending)map.delete(id);}}}
    }
    const listingSelector='.mf-home-search-dialog,.mf-home-recommendation-dialog,.mf-own-library-root';
    const note=node=>{
      if(node?.nodeType!==1)return;
      if(node.matches?.(listingSelector)||node.querySelector?.(listingSelector))fullScan=true;
      if(node.matches?.(selector))dirtyCards.add(node);
      for(const card of node.querySelectorAll?.(selector)||[])dirtyCards.add(card);
      if(dirtyCards.size>256){fullScan=true;dirtyCards.clear();}
    };
    for(const record of records){
      if(record.type==='attributes'){const card=record.target.closest?.(selector);if(card)dirtyCards.add(card);continue;}
      // A late native card media/link insertion needs its enclosing card.
      // Our own flag SVG insertions do not change card identity.
      for(const node of record.addedNodes||[]){
        if(node.nodeType!==1||node.closest?.('.mf-language-flags'))continue;
        note(node);
        const card=record.target.closest?.(selector);
        if(card&&(node.matches?.('.cardScalable,.MuiCardMedia-root,a[href]')||node.querySelector?.('.cardScalable,.MuiCardMedia-root,a[href]')))dirtyCards.add(card);
      }
      for(const node of record.removedNodes||[])if(node.nodeType===1&&(node.matches?.(listingSelector)||node.querySelector?.(listingSelector)))fullScan=true;
    }
    if(fullScan||dirtyCards.size)schedule(true);
  }finally{mfPerfEnd243?.();}});
  function start() {
    observer.observe(document.body,{subtree:true,childList:true,attributes:true,attributeFilter:['data-id','data-mf-language-id','href']});
    window.addEventListener('hashchange',schedule,{passive:true});
    window.addEventListener('misioflix-player-returned',()=>{observedReset();schedule();});
    window.addEventListener('misioflix-search-toggle',schedule);
    window.addEventListener('misioflix-language-index-revision',event=>{tokenGuard();adoptRevision(event.detail?.revision);});
    window.addEventListener('misioflix-united-generation',event=>{const local=window.MisioFlixUnitedFlags?.([],token());if(local)adoptRevision(local.revision);for(const id of [...(event.detail?.changed||[]),...(event.detail?.removed||[])]){cache.delete(id);absent.delete(id);}observedReset();schedule();});
    document.addEventListener('visibilitychange',()=>{if(!document.hidden)schedule();});
    // Account changes sometimes do not replace existing Jellyfin DOM.
    setInterval(()=>{if (token()!==owner) schedule();},3000);
    schedule();
  }
  if (document.body) start();
  else document.addEventListener('DOMContentLoaded',start,{once:true});
})();
