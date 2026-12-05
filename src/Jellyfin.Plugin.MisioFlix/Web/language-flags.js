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
  const observing = new WeakMap();
  const pending = new Map();
  let io = null;
  let scheduled = false;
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
    cache.clear();
    pending.clear();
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

  function adoptRevision(revision){
    if(typeof revision!=='string'||!/^\d+$/.test(revision)||revision===indexRevision)return false;
    indexRevision=revision;serial++;cache.clear();pending.clear();io?.disconnect();io=null;observedReset();
    for(const node of document.querySelectorAll('.mf-language-flags:not([data-mf-preview-flags])'))node.remove();
    schedule();return true;
  }
  window.MisioFlixLegendLanguageFlag=(language,mode)=>globalThis.MisioFlixMarks.flagSvg(document,language,mode);
  function paint(element, info, itemId) {const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('language-flags.paint');try{
    if (!element.isConnected || element.getAttribute('data-mf-flag-id') !== itemId) return;
    element.querySelector(':scope > .mf-language-flags')?.remove();
    const row=globalThis.MisioFlixMarks.flagRow(document,info);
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
    if (!owner) return;
    if (cache.has(id)) {paint(target,cache.get(id),id);return;}
    if (!pending.has(id)) pending.set(id,new Set());
    pending.get(id).add(target);
    void flush();
  }
  async function flush() {const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('language-flags.flush');try{
    if (busy || !owner || !pending.size) return;
    busy = true;
    const picked=[...pending.entries()].slice(0,6);
    for (const [key] of picked) pending.delete(key);
    const requestOwner = owner, requestSerial = serial;
    const control = new AbortController();
    const timeout = setTimeout(()=>control.abort(),30000);
    try {
      const q = picked.map(([id])=>id).join(',');
      const response = await fetch('/MisioFlix/api/language-flags?ids='+encodeURIComponent(q), {
        headers:{Authorization:`MediaBrowser Client="MisioFlix", Device="Jellyfin Web", DeviceId="misioflix-language-flags", Version="1", Token="${requestOwner.replace(/["\r\n]/g,'')}"`},
        cache:'no-store', signal:control.signal
      });
      if (!response.ok) return; // Native cards and player must still work if unavailable.
      const values=await response.json();
      if (serial!==requestSerial || token()!==requestOwner) return;
      const revision=response.headers?.get?.('X-MisioFlix-Language-Revision');
      if(adoptRevision(revision))window.dispatchEvent(new CustomEvent('misioflix-language-index-observed',{detail:{revision}}));
      for (const result of Array.isArray(values)?values:[]) {
        const id=normalizeId(result.id);
        if (hexId.test(id)) cache.set(id,result);
      }
      for (const [id,targets] of picked) {
        const info=cache.get(id);
        // Absence is valid (permissions or media metadata missing); don't invent flags.
        if (!info) continue;
        for (const target of targets) paint(target,info,id);
      }
    } catch (_) {
      // Read-only decoration: network failure does not affect playback or navigation.
    } finally {
      clearTimeout(timeout);
      busy = false;
      if (pending.size) setTimeout(()=>void flush(),300);
    }
  }finally{mfPerfEnd243?.();}}
  function scan() {const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('language-flags.scan');try{
    scheduled = false;
    tokenGuard();
    if (!owner) return;
    if (!io && 'IntersectionObserver' in window) {
      io = new IntersectionObserver(entries => {const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.observerStart?.('language-flags.IntersectionObserver.1',entries);try{
        for (const entry of entries) {
          if (!entry.isIntersecting) continue;
          io.unobserve(entry.target);
          const id=entry.target.getAttribute('data-mf-flag-id');
          if (hexId.test(id||'')) enqueue(id,entry.target);
        }
      }finally{mfPerfEnd243?.();}},{rootMargin:'200px 0px',threshold:0.01});
    }
    // A listing already owns its own scroll surface. Leave covered native
    // cards alone until it closes; flags are still hydrated in the listing.
    const scope=document.querySelector?.('.mf-home-recommendation-dialog')||document;
    for (const card of scope.querySelectorAll(selector)) {
      const result=cardIdentity(card);
      if (!result) continue;
      const {id,target}=result;
      const previous=observing.get(target);
      if (previous && previous.id === id && previous.epoch === observeEpoch) continue;
      target.querySelector(':scope > .mf-language-flags')?.remove();
      target.setAttribute('data-mf-flag-id',id);
      observing.set(target,{id,epoch:observeEpoch});
      if (cache.has(id)) paint(target,cache.get(id),id);
      else if (io) io.observe(target);
      else enqueue(id,target);
    }
  }finally{mfPerfEnd243?.();}}
  function schedule() {
    if (scheduled) return;
    scheduled=true;
    (window.requestAnimationFrame || (fn=>setTimeout(fn,40)))(scan);
  }
  const observer = new MutationObserver(records => {const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.observerStart?.('language-flags.MutationObserver.2',records);try{
    if (records.some(record => record.type === 'attributes' || record.addedNodes.length || record.removedNodes.length)) schedule();
  }finally{mfPerfEnd243?.();}});
  function start() {
    observer.observe(document.body,{subtree:true,childList:true,attributes:true,attributeFilter:['data-id','data-mf-language-id','href']});
    window.addEventListener('hashchange',schedule,{passive:true});
    window.addEventListener('misioflix-search-toggle',schedule);
    window.addEventListener('misioflix-language-index-revision',event=>{tokenGuard();adoptRevision(event.detail?.revision);});
    document.addEventListener('visibilitychange',()=>{if(!document.hidden)schedule();});
    // Account changes sometimes do not replace existing Jellyfin DOM.
    setInterval(()=>{if (token()!==owner) schedule();},3000);
    schedule();
  }
  if (document.body) start();
  else document.addEventListener('DOMContentLoaded',start,{once:true});
})();
