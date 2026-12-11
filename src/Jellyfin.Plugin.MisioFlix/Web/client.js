/* MisioFlix 0.4.19 - progressive enhancements to ORIGINAL Jellyfin Web.
 * No separate page, no catalog request, no router changes, no player replacement.
 * Native Jellyfin cards are ONLY decorated with small noninteractive ornaments.
 * Netflin is a design/selector reference; this is original MisioFlix code.
 */
(() => {
  'use strict';
  if (window.__MISIOFLIX_NATIVE_SKIN_0411__) return;
  window.__MISIOFLIX_NATIVE_SKIN_0411__ = true;

  // Frame-local read/write batching for cooperating presentation modules.
  if(!window.MisioFlixFrameBatch&&typeof window.requestAnimationFrame==='function'){
    const jobs=new Set();let frame=0;const stats={frames:0,reads:0,writes:0,canceled:0};
    const report=error=>setTimeout(()=>{throw error;},0);
    function flush(){frame=0;stats.frames++;const current=[...jobs];jobs.clear();const writes=[];
      for(const job of current){if(job.canceled)continue;try{stats.reads++;const commit=job.read();if(typeof commit==='function')writes.push([job,commit]);}catch(error){report(error);}}
      for(const [job,commit] of writes){if(job.canceled)continue;try{stats.writes++;commit();}catch(error){report(error);}}
    }
    window.MisioFlixFrameBatch={request(read){const job={read,canceled:false};jobs.add(job);if(!frame)frame=window.requestAnimationFrame(flush);return job;},cancel(job){if(!job||job.canceled)return;job.canceled=true;jobs.delete(job);stats.canceled++;},stats:()=>({...stats,pending:jobs.size})};
  }
  // One observer for body-wide MisioFlix subscribers. Local observers (menus,
  // native editor, rail, etc.) remain independent. Filter records per module;
  // never monkey-patch the global browser API or swallow another module's error.
  if(!window.MisioFlixBodyObserver && typeof MutationObserver==='function'){
    const subscriptions=new Map();let shared=null,root=null;
    const metrics={batches:0,records:0,callbacks:0};
    window.MisioFlixBodyObserverStats=()=>({...metrics,subscribers:subscriptions.size,nativeObservers:shared?1:0});
    function deliver(records){
      metrics.batches++;metrics.records+=records.length;
      for(const [subscriber,options] of [...subscriptions]){
        if(!subscriptions.has(subscriber))continue;
        const relevant=records.filter(record=>record.type==='childList'?options.childList:
          record.type==='attributes'&&options.attributes&&options.attributeFilter.includes(record.attributeName));
        if(relevant.length)try{metrics.callbacks++;subscriber.callback(relevant,subscriber);}catch(error){
          // Report asynchronously as an uncaught error without blocking other subscribers.
          setTimeout(()=>{throw error;},0);
        }
      }
    }
    function configure(){
      if(!subscriptions.size){shared?.disconnect();shared=null;root=null;return;}
      if(!shared)shared=new MutationObserver(deliver);
      const filters=[...new Set([...subscriptions.values()].flatMap(x=>x.attributeFilter))];
      shared.observe(root,{subtree:true,childList:true,...(filters.length?{attributes:true,attributeFilter:filters}:{})});
    }
    window.MisioFlixBodyObserver=class {
      constructor(callback){this.callback=callback;this.native=null;}
      observe(target,options){
        this.disconnect();
        if(target!==document.body||!options.subtree||!options.childList||options.characterData||options.attributeOldValue||
          (options.attributes&&!Array.isArray(options.attributeFilter))||(root&&target!==root)){
          this.native=new MutationObserver(this.callback);this.native.observe(target,options);return;
        }
        // Flush pending records before registering a new subscriber, so it
        // cannot receive mutations that predate its registration.
        if(shared){const pending=shared.takeRecords();if(pending.length)deliver(pending);}
        root=target;subscriptions.set(this,{childList:true,attributes:!!options.attributes,attributeFilter:options.attributeFilter||[]});configure();
      }
      disconnect(){if(this.native){this.native.disconnect();this.native=null;}if(subscriptions.delete(this))configure();}
    };
  }


  // Jellyfin 12.4's #/mixed (AnimePL) keeps its original card/router/scroller.
  // Reuse the same noninteractive visual ornaments as v0.4.29, not a separate
  // plain-text CSS lookalike. Cards may be recycled: always check data-id.
  const modernMixedRoute=()=>/^#\/mixed(?:[?&#]|$)/i.test(window.location?.hash||'');
  // v0.4.65: on Modern /mixed, decorate only the currently mounted, visible
  // virtual-list subtree AFTER Jellyfin has committed its initial card tree.
  // We do not insert a child into a React-owned card during its first render.
  // This is a PREVENTATIVE mount guard, not an error-triggered reload.
  let mixedActiveList=null;
  let mixedReady=false;
  let mixedProbePending=false;
  function mixedCardRoot() {
    const mixedPage=document.getElementById?.('mixed');
    const lists=mixedPage&&mixedPage.getClientRects?.().length?mixedPage.querySelectorAll('.itemsContainer'):document.querySelectorAll('.itemsContainer');
    for(const list of lists) {
      if(!list.isConnected || list.closest?.('#mf-home-0412,.mf-home-search-overlay,.mf-native-play-container,.mf-library-extra-deck,.hide,[hidden]') || !list.querySelector('.card[data-id]'))continue;
      if(typeof list.getClientRects==='function' && !list.getClientRects().length)continue;
      return list;
    }
    return null;
  }
  function mixedDecorationsAllowed() {
    if(!modernMixedRoute()){
      mixedReady=false;mixedActiveList=null;
      return true;
    }
    const root=mixedCardRoot();
    if(!root){mixedActiveList=null;mixedReady=false;return false;}
    if(mixedActiveList!==root){mixedActiveList=root;mixedReady=false;}
    if(mixedReady)return true;
    if(mixedProbePending)return false;
    const first=root.querySelector('.card[data-id]');
    const initialId=first?.getAttribute('data-id');
    if(!first || !initialId)return false;
    const raf=window.requestAnimationFrame?.bind(window);
    if(!raf){ // Non-browser test harnesses; real Jellyfin provides rAF.
      mixedReady=true;return true;
    }
    mixedProbePending=true;
    raf(()=>raf(()=>{
      mixedProbePending=false;
      if(!modernMixedRoute())return;
      if(mixedActiveList===root && root.isConnected && first.isConnected &&
         first.getAttribute('data-id')===initialId){
        mixedReady=true;
      }
      schedule();
    }));
    return false;
  }

  const CARD = '.card, .MuiCard-root, [data-testid="item-card"], [data-testid="media-card"]';
  const IMAGE = '.cardImageContainer, .MuiCardMedia-root, [data-testid="media-image"]';
  const TITLE = 'h1,h2,h3,h4,.sectionTitle,.sectionTitleTextButton,.MuiTypography-h4,.MuiTypography-h5';
  const WATCH_BTN = 'button[is="emby-playstatebutton"][data-played]';
  const PROGRESS = '.itemProgressBarForeground,.resumeProgress,.resumeProgressBar,.playbackProgress,[data-testid="progress-indicator"]';
  const STATE_ICON = '.playedIndicator,.playedIndicatorIcon,[data-testid="played-indicator"],[aria-label="Played"],[aria-label="Obejrzane"]';
  const sectionLabels = [
    ['resume', /^(kontynuuj odtwarzanie|oglądaj dalej|continue watching|resume)$/i],
    ['libraries', /^(moje multimedia|my media|moje biblioteki|my libraries)$/i],
    ['latest', /(ostatnio dodane|niedawno dodane|recently added|latest media)/i]
  ];


  const text = el => String(el?.textContent || '').trim();
  function makeEl(tag, name, content) {
    const e = document.createElement(tag);
    e.className = name;
    if (content !== undefined) e.textContent = content;
    return e;
  }
  function paw(color) {return globalThis.MisioFlixMarks.paw(document,color,'mf-paw');}
  function closestSection(node) {
    let p = node.parentElement;
    let backup=null;
    for(let i=0;p&&i<6;i++,p=p.parentElement){
      if (p===document.body || p===document.documentElement) break;
      if (!backup) backup=p;
      if (p.matches?.('section,.verticalSection,.homeSection,[data-testid="home-section"]')) return p;
      const cards=p.querySelectorAll?.(CARD).length || 0;
      const heads=p.querySelectorAll?.(TITLE).length || 0;
      if (cards>0 && cards<=110 && heads<=2) return p;
      const buttons=p.querySelectorAll?.('button,a,[role="button"]').length || 0;
      if (buttons>=2 && buttons<=25 && i>=1 && heads<=2) return p;
    }
    return backup;
  }
  function markSections(){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('client.markSections');try{
    if(modernMixedRoute())return; // Preserve the native Jellyfin virtual list unchanged.
    const headings=[...document.body.querySelectorAll(TITLE)].slice(0,110);
    for(const h of headings){
      // v0.4.19 home shelves live in their own scoped subtree, not native sections.
      if(h.closest?.('#mf-home-0412'))continue;
      const t=text(h);
      if(!t || t.length>130)continue;
      let kind='';
      for(const [id,re] of sectionLabels){if(re.test(t)){kind=id;break;}}
      if(!kind)continue;
      const section=closestSection(h);
      if(!section || section===document.body)continue;
      if(section.dataset.mfSection!==kind)section.dataset.mfSection=kind;
      section.classList.add('mf-section');
      if(kind==='latest'){
        // Each shelf is identified by its ORIGINAL heading; no mixing of libraries.
        const lib=t.replace(/\s*[—-]\s*(ostatnio dodane|niedawno dodane|recently added|latest media).*/i,'').trim();
        if(lib && section.dataset.mfShelf!==lib)section.dataset.mfShelf=lib;
        if(/anime/i.test(lib))section.dataset.mfAnimeShelf='1';
      }
    }
    // Hide redundant desktop library buttons only if original header already gives access.
    const libraryLinks=[...(document.querySelectorAll?.('header a[href*="topParentId"], .skinHeader a[href*="topParentId"], .MuiAppBar-root a[href*="topParentId"], .headerTabs a[href*="topParentId"]') || document.body.querySelectorAll('a[href*="topParentId"]'))];
    document.documentElement.classList.toggle('mf-has-native-lib-links',libraryLinks.length>=2);
  }finally{mfPerfEnd243?.();}}
  function watchState(card){
    // The original play-state button is authoritative for single media items.
    const progress=card.querySelector(PROGRESS);
    if(progress){
      const width=progress.style?.width || '';
      const now=progress.getAttribute?.('aria-valuenow');
      if(!/^(0|0%)$/.test(width.trim()) && now!=='0')return 'started';
    }
    const played=card.querySelector(WATCH_BTN);
    if(played?.getAttribute('data-played')==='true' || card.querySelector(STATE_ICON))return 'watched';
    if(played?.getAttribute('data-played')==='false'){
      // For series, unplayed count alone cannot distinguish untouched vs partially watched.
      const type=(card.getAttribute('data-type') || '').toLowerCase();
      if(type==='series' || type==='season') return '';
      return 'unwatched';
    }
    return '';
  }
  function cardKind(card){
    if(card.getAttribute('data-mf-anime')==='1')return 'anime';
    const library=card.closest('[data-mf-anime-shelf="1"]');
    if(library)return 'anime';
    const type=(card.getAttribute('data-type') || card.getAttribute('data-itemtype') || '').toLowerCase();
    if(type==='movie')return 'film';
    if(type==='series' || type==='season')return 'serial';
    if(type==='episode')return 'odcinek';
    return '';
  }
  function cardYear(card){
    const raw=card.getAttribute('data-mf-year') || text(card.querySelector('.cardText-secondary bdi,.cardText-secondary'));
    const match=raw.match(/\b(?:19|20)\d{2}\b/);
    return match?match[0]:'';
  }
  function shortNumber(v,decimal=false){return globalThis.MisioFlixMarks.countText(v,{decimal,native:true});}
  function stats(card,kind){
    const result=[];
    if(kind==='anime'||kind==='serial'){
      // Values MUST be total seasons/episodes, never Jellyfin's pink UNPLAYED badge.
      const seasons=shortNumber(card.getAttribute('data-mf-seasons'));
      const eps=shortNumber(card.getAttribute('data-mf-episodes'));
      if(seasons)result.push({value:seasons,label:'Sezony',cls:'season',color:globalThis.MisioFlixMarks.colors.season});
      if(eps)result.push({value:eps,label:'Odcinki',cls:'episodes',color:globalThis.MisioFlixMarks.colors.episodes});
    }
    // Ratings are PERSONAL: do not use CommunityRating or the like button.
    const rawRating=card.getAttribute('data-mf-user-rating');
    const rating=shortNumber(rawRating,!Number.isInteger(Number(rawRating)));
    if(kind==='anime'&&rating)result.push({value:rating,label:'Moja ocena MAL',cls:'rating',color:globalThis.MisioFlixMarks.colors.rating});
    else if(['film','serial','odcinek'].includes(kind)&&rating&&Number(rawRating)>=1&&Number(rawRating)<=10)
      result.push({value:rating,label:'Moja ocena Jellyfin',cls:'rating',color:globalThis.MisioFlixMarks.colors.rating});
    return result;
  }
  function genres(card){
    // An external metadata enrichment may set data-mf-genres from NFO for anime.
    // Never copy anime genres from Jellyfin's generic catalog as a fallback.
    const raw=card.getAttribute('data-mf-genres')||'';
    return globalThis.MisioFlixMarks.genreNames(raw.split(/[|,;]/),{normalize:true,unique:true,limit:64});
  }
  function attachOverlay(card){
    // v0.4.29 ornament: same markup and paw icons in home/native library views.
    // No href, router, card owner or scrolling element is replaced.
    const surface=card.querySelector('.cardScalable,.MuiCardMedia-root');
    if(!surface)return;
    const kind=cardKind(card), year=cardYear(card);
    const info=card.getAttribute('data-mf-format')||'';
    // Only the AnimePL /mixed library drops the format label: "2019 · Seria TV" -> "2019".
    // Other lists and native detail pages retain their original metadata.
    const format=(info&&kind!=='film'&&!(modernMixedRoute()&&kind==='anime'))?` · ${info}`:'';
    const pawStats=stats(card,kind), chips=genres(card);
    const memberCount=(kind==='film'||kind==='serial') ? Number(card.getAttribute('data-mf-member-collection-count')) : 0;
    const collectionSize=Number.isInteger(memberCount)&&memberCount>0?memberCount:0;
    // The effective displayed label, not the raw format, owns the signature:
    // a reused card updates correctly after navigating in/out of /mixed.
    const stamp=JSON.stringify([kind,year,format,pawStats.map(s=>[s.cls,s.value,s.label]),chips,collectionSize]);
    let overlay=surface.querySelector(':scope > .mf-native-overlay');
    if(overlay?.getAttribute('data-mf-signature')===stamp)return;
    if(overlay)overlay.remove();
    if(!kind&&!year&&!pawStats.length&&!chips.length)return;
    overlay=makeEl('div','mf-native-overlay');
    overlay.setAttribute('aria-hidden','true');
    overlay.setAttribute('data-mf-signature',stamp);
    globalThis.MisioFlixMarks.nativePosterContent(makeEl,paw,overlay,{kind,year:year?year+format:'',stats:pawStats,collectionSize,collectionName:card.getAttribute('data-mf-member-collection-name'),genres:chips});
    surface.appendChild(overlay);
  }
  // Enrich the ORIGINAL Jellyfin card, never its link or layout controller.
  // For anime this text is supplied ONLY from NFO on the server.
  function attachDescription(card, raw) {
    const box=card.querySelector('.cardBox');
    if(!box)return;
    let d=box.querySelector('.mf-native-description');
    const value=globalThis.MisioFlixMarks.descriptionText(raw,'native');
    if(!value){d?.remove();card.removeAttribute('data-mf-has-summary');return;}
    if(!d){d=globalThis.MisioFlixMarks.cardDescription(makeEl,{tag:'div',cls:'mf-native-description',value,mode:'native'});box.appendChild(d);}
    // textContent ensures file metadata can never inject HTML.
    if(d.textContent!==value)d.textContent=value;
    card.setAttribute('data-mf-has-summary','1');
  }
  function cardIsAnimePoster(card){
    const kind=cardKind(card);
    // Episode stills are intrinsically 16:9: preserve them, do not crop faces.
    return kind==='anime' && !['Episode','Video'].includes(card.getAttribute('data-type')||'');
  }
  // v0.4.115: true native Jellyfin library tiles use .card, not .mf-home-card.
  // Append a sibling to cardBox; never reparent React-owned title/poster nodes.
  function nativeLibraryInfoPosition(card,button){
    const title=card.querySelector('.cardText-first'),box=card.querySelector('.cardBox');
    if(!title||!box||!button)return;
    if(typeof title.getBoundingClientRect!=='function'||typeof box.getBoundingClientRect!=='function')return;
    const a=title.getBoundingClientRect(),b=box.getBoundingClientRect();
    if(!a.height||!b.height)return;
    const top=Math.max(0,a.top-b.top+2);
    return top+'px';
  }
  function makeNativeLibraryInfo(card){
    if(!mfLibraryRoute()||mfFolderType(card)||!mfValid(card.getAttribute('data-id')))return;
    if(card.closest('#mf-home-0412,.mf-home-card-info-overlay,.dialog,[role="dialog"]'))return;
    const box=card.querySelector('.cardBox'),title=card.querySelector('.cardText-first');
    if(!box||!title)return;
    let button=box.querySelector(':scope > .mf-native-info-button');
    if(!button){
      button=globalThis.MisioFlixMarks.infoControl(makeEl,{cls:'mf-native-info-button',label:'Informacje: '+text(title),hint:'Pełna nazwa, plakat, gatunki i opis'});
      button.addEventListener('click',event=>{
        event.preventDefault();event.stopPropagation();event.stopImmediatePropagation();
        const id=mfCompact(card.getAttribute('data-id'));
        if(!mfValid(id))return;
        const meta=metadataCache.get(id),title=text(card.querySelector('.cardText-first'));
        const genres=Array.isArray(meta?.genres)?meta.genres:
          [...card.querySelectorAll('.mf-native-genre')].map(text).filter(Boolean);
        const item={id,serverId:mfServerId(),title,genres,
          type:card.getAttribute('data-type')||card.getAttribute('data-itemtype')||meta?.type,
          positionTicks:Number(card.getAttribute('data-positionticks'))||0,
          description:meta?.description||text(card.querySelector('.mf-native-description')),
          hasPrimary:meta?.hasPrimary!==false};
        if(typeof window.MisioFlixOpenCardInfo==='function')
          window.MisioFlixOpenCardInfo(item,button);
      });
      box.appendChild(button);
    }
    const label='Informacje: '+text(title);
    if(button.getAttribute('aria-label')!==label)button.setAttribute('aria-label',label);
    return button;
  }
  // v0.4.29 library presentation, including in #/mixed. Only previously
  // existing Jellyfin cards are decorated, never copied or recreated.
  function clearMixedCard(card){
    card.querySelector('.cardScalable')?.removeAttribute('data-mf-mixed-heading');
    card.querySelector('.cardScalable')?.removeAttribute('data-mf-mixed-format');
    card.querySelector('.cardScalable')?.removeAttribute('data-mf-mixed-stats');
    card.querySelector('.cardImageContainer')?.removeAttribute('data-mf-mixed-genres');
    card.querySelector('.cardBox')?.removeAttribute('data-mf-mixed-description');
  }
  function paintMixedCard(card){
    // Same v0.4.29 overlay is used for every Jellyfin anime card.
    if(card.getAttribute('data-mf-anime')==='1')attachOverlay(card);
  }
  // 164: the visible detail Play is independent of Jellyfin's hover overlay.
  // Like Home, use a standalone itemAction inside the real native container.
  function detailPlayContainerReady(card){
    const container=card.closest('[is="emby-itemscontainer"]');
    const ctor=window.customElements?.get('emby-itemscontainer');
    return Boolean(container&&((ctor&&container instanceof ctor)||
      (typeof container.attachedCallback==='function'&&typeof container.detachedCallback==='function')));
  }
  function detailPlayIdentity(card){
    const type=card.getAttribute('data-type'),id=card.getAttribute('data-id');
    const active=mfServerId(),server=card.getAttribute('data-serverid')||active;
    return ['Movie','Series','Season','Episode'].includes(type)&&mfValid(id)&&mfValid(server)&&
      (!active||mfCompact(server)===active)?{type,id,server}:null;
  }
  function detailOriginalPlay(surface){
    return surface.querySelector('button.itemAction[data-action="resume"]:not(.mf-detail-added-play),button.itemAction[data-action="play"]:not(.mf-detail-added-play)');
  }
  function decorateDetailPlay(card){
    if(card.closest('.mf-native-play-card'))return;
    if(!card.closest('#itemDetailPage')&&!mfLibraryRoute()&&!/^#\/search(?:[?&#]|$)/i.test(window.location?.hash||''))return;
    const surface=card.querySelector('.cardScalable');
    if(!surface)return;
    const added=surface.querySelector('.mf-detail-added-play');
    const identity=detailPlayIdentity(card);
    if(!identity||(!detailPlayContainerReady(card)&&!detailOriginalPlay(surface)&&typeof window.MisioFlixNativeCardResume!=='function')){
      added?.remove();surface.classList.remove('mf-detail-play-surface');return;
    }
    const folder=identity.type==='Series'||identity.type==='Season';
    if(!card.hasAttribute('data-serverid'))card.setAttribute('data-serverid',identity.server);
    if(!card.hasAttribute('data-isfolder'))card.setAttribute('data-isfolder',String(folder));
    if(!card.hasAttribute('data-mediatype'))card.setAttribute('data-mediatype',folder?'Unknown':'Video');
    if(!card.hasAttribute('data-context'))card.setAttribute('data-context','home');
    // Keep the native controls in the DOM (watch-state detection and handlers),
    // but never make their overlay visible. The new button is a sibling of it.
    surface.classList.add('mf-detail-play-surface');
    if(added)return;
    const holder=document.createElement('div');
    holder.innerHTML='<button is="paper-icon-button-light"></button>';
    const button=holder.firstElementChild||document.createElement('button');
    globalThis.MisioFlixMarks.playControl(makeEl,button,{cls:'mf-native-detail-play mf-detail-added-play cardOverlayButton cardOverlayFab-primary itemAction paper-icon-button-light'});
    let until=0;
    button.addEventListener('click',event=>{
      const stop=()=>{event.preventDefault();event.stopImmediatePropagation();};
      const now=Date.now();
      if(now<until||!detailPlayIdentity(card)){stop();return;}
      until=now+1800;
      // Same native event delegation as Home: no navigation or player API.
      if(detailPlayContainerReady(card))return;
      // A client with a real original action but no recognizable registry can
      // use that existing handler synchronously, never a details redirect.
      stop();
      const original=detailOriginalPlay(surface);
      if(original&&!card.hasAttribute('data-mf-library-infinite-card')){original.click();return;}
      const current=detailPlayIdentity(card);
      if(!current)return;
      const ticks=Number(card.getAttribute('data-positionticks')||0);
      if(!window.MisioFlixNativeCardResume?.({...current,ticks})) {
        const warning=makeEl('div','mf-home-play-warning','Natywne odtwarzanie z kafelka jest niedostępne. Otwórz szczegóły i kliknij Odtwórz.');
        warning.setAttribute('role','status');document.body.append(warning);window.setTimeout(()=>warning.remove(),6000);
      }
    });
    surface.appendChild(button);
  }
  let infoPositionJob=null;const pendingInfoPositions=new Map();
  function positionNativeInfo(pairs){
    for(const [card,button] of pairs)pendingInfoPositions.set(button,card);
    if(infoPositionJob||!pendingInfoPositions.size)return;
    const read=()=>{infoPositionJob=null;const pairs=[...pendingInfoPositions];pendingInfoPositions.clear();
      if(!mfLibraryRoute())return;
      const measured=pairs.filter(([button,card])=>button.isConnected!==false&&card.contains(button)).map(([button,card])=>[button,card,nativeLibraryInfoPosition(card,button)]);
      return ()=>{for(const [button,card,top] of measured)if(button.isConnected!==false&&card.contains(button)&&top!==undefined&&button.style.top!==top)button.style.top=top;};
    };
    if(window.MisioFlixFrameBatch)infoPositionJob=window.MisioFlixFrameBatch.request(read);
    else read()?.();
  }
  function markCards(){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('client.markCards');try{
    document.documentElement.classList.toggle('mf-modern-mixed-route',modernMixedRoute());
    document.documentElement.classList.toggle('mf-native-library-route',mfLibraryRoute());
    if(!mixedDecorationsAllowed())return;
    if(document.querySelector('.mf-home-search-overlay'))return;
    // Never change hidden, React-cached cards of another view while /mixed
    // mounts or virtualizes its own list.
    const scope=modernMixedRoute()?mixedActiveList:document.body;
    if(!scope)return;
    const candidates=[...scope.querySelectorAll(CARD)];
    // v0.4.82: the extra-library deck is separate from Jellyfin's React tree.
    // Decorate it with the SAME overlays/status logic as native cards, without
    // changing any existing card or search-rendering path.
    if(modernMixedRoute()){
      const extra=document.querySelector('.mf-library-extra-deck');
      if(extra)candidates.push(...extra.querySelectorAll(CARD));
    }
    let n=0;
    const infoPositions=[];
    const library=mfLibraryRoute();
    for(const card of candidates){
      if(card.closest('.dialog,#dashboardPage,[role="dialog"],.mf-native-play-container'))continue;
      // Virtualized #/mixed slots can be reused for a DIFFERENT anime.
      resetCardIfReused(card);
      if(!card.querySelector(IMAGE))continue;
      if(modernMixedRoute() && (!card.closest('.itemsContainer') || !card.getAttribute('data-id')))continue;
      clearMixedCard(card); // Remove v0.4.37 pseudo data attributes, if any.
      if(card.dataset.mfCard!=='1')card.dataset.mfCard='1';
      const kind=cardKind(card);
      if(kind){if(card.dataset.mfKind!==kind)card.dataset.mfKind=kind;}
      else card.removeAttribute('data-mf-kind');
      if(cardIsAnimePoster(card)){if(card.getAttribute('data-mf-anime-poster')!=='1')card.setAttribute('data-mf-anime-poster','1');}
      else card.removeAttribute('data-mf-anime-poster');
      const secondary=card.querySelector('.cardText-secondary');
      const year=cardYear(card);
      if(year && /^\s*(?:19|20)\d{2}\s*$/.test(text(secondary))){if(card.getAttribute('data-mf-redundant-year')!=='1')card.setAttribute('data-mf-redundant-year','1');}
      else card.removeAttribute('data-mf-redundant-year');
      if(card.getAttribute('data-mf-overlay-ready')!=='1'){
        const state=watchState(card);
        if(cardKind(card)==='anime') {if(card.dataset.mfWatch!=='unknown')card.dataset.mfWatch='unknown';}
        else if(state){if(card.dataset.mfWatch!==state)card.dataset.mfWatch=state;}
        else card.removeAttribute('data-mf-watch');
      }
      // v0.4.29's exact paw/genre/year badge DOM, pointer-events:none.
      if(n++<220 || card.hasAttribute('data-mf-library-infinite-card'))attachOverlay(card);
      decorateDetailPlay(card);
      if(library){const button=makeNativeLibraryInfo(card);if(button)infoPositions.push([card,button]);}
    }
    // All layout reads precede all position writes. Interleaving these for
    // hundreds of cards forced synchronous layout of the entire grid per card.
    positionNativeInfo(infoPositions);
  }finally{mfPerfEnd243?.();}}
  // Nonblocking, permission-filtered metadata for VISIBLE original cards only.
  // Never downloads /api/catalog or enumerates the user's whole library.
  // If the overlay endpoint is missing, the native card continues working.
  let seenCards=new WeakSet();
  let io=null;
  let overlayQueue=new Map();
  let hydrationBusy=false;
  let hydrationInFlight=new Map();
  let hydrationGeneration=0;
  let hydrationTimer=null;
  let overlayDisabled=false;
  let ownerToken='';
  const metadataCache=new Map();
  // Keep cache hits out of the synchronous infinite-scroll append operation.
  // One bounded task per turn; read the mixed-list geometry once, BEFORE writes.
  const metadataPaintQueue=new Map();
  let metadataPaintTimer=null;
  let metadataMountRetries=0;
  // Track pending jobs only. IntersectionObserver reports viewport changes
  // without reading every card's geometry in the paint/fetch hot path.
  let priorityObserver=null, priorityVisible=new WeakSet();
  const priorityTracked=new Set();
  let paintTurns=0;
  function trackMetadataPriority(card){
    if(priorityTracked.has(card)||typeof IntersectionObserver!=='function')return;
    if(!priorityObserver){
      priorityObserver=new IntersectionObserver(entries=>{
        for(const entry of entries){
          if(!priorityTracked.has(entry.target))continue;
          if(entry.isIntersecting&&entry.intersectionRatio>=0.01)priorityVisible.add(entry.target);
          else priorityVisible.delete(entry.target);
        }
      },{root:null,threshold:0.01});
    }
    priorityTracked.add(card);priorityObserver.observe(card);
  }
  function untrackMetadataPriority(card){
    if(priorityTracked.delete(card))priorityObserver?.unobserve(card);
    priorityVisible.delete(card);
  }
  function resetMetadataPriority(){
    priorityObserver?.disconnect();priorityObserver=null;
    priorityTracked.clear();priorityVisible=new WeakSet();paintTurns=0;
  }
  // Stable order within each priority. Reserve an old job periodically so
  // rapid scrolling cannot starve the rest of the library forever.
  function prioritizeMetadata(entries,isVisible,limit,includeOld=false){
    const high=[],low=[];
    for(const entry of entries){
      if(isVisible(entry))high.push(entry);else low.push(entry);
      if(high.length>=limit && (!includeOld||low.length))break;
    }
    const result=high.slice(0,includeOld&&low.length?limit-1:limit);
    if(includeOld&&low.length)result.unshift(low.shift());
    return result.concat(low.slice(0,limit-result.length));
  }
  function metadataCardMatches(card,id){
    return card.isConnected && String(card.getAttribute('data-id')||'').toLowerCase().replace(/-/g,'')===id;
  }
  function markMetadataUnavailable(card,id){
    if(metadataCardMatches(card,id)){card.setAttribute('data-mf-overlay-unavailable','1');untrackMetadataPriority(card);}
    else if(!card.isConnected)untrackMetadataPriority(card);
  }
  function scheduleMetadataPaint(delay=0){
    if(metadataPaintTimer!==null || !metadataPaintQueue.size)return;
    metadataPaintTimer=window.setTimeout(drainMetadataPaint,delay);
  }
  function drainMetadataPaint(){const end=globalThis.window?.MisioFlixDiagnosticSession?.start?.('client.drainMetadataPaint');try{
    metadataPaintTimer=null;
    accountGuard();
    if(!metadataPaintQueue.size)return;
    // Never mutate React-owned cards before its original mount guard allows it.
    // Keep jobs while the list settles, rather than silently dropping metadata.
    if(!mixedDecorationsAllowed()){
      const expired=++metadataMountRetries>=40;
      for(const [card] of metadataPaintQueue)if(!card.isConnected || expired){
        metadataPaintQueue.delete(card);seenCards.delete(card);untrackMetadataPriority(card);
      }
      if(expired){metadataMountRetries=0;schedule();}
      else scheduleMetadataPaint(50);
      return;
    }
    metadataMountRetries=0;
    const token=apiToken(), start=performance.now();
    const mixed=modernMixedRoute(), root=mixedActiveList;
    let count=0;
    for(const [card,job] of prioritizeMetadata(metadataPaintQueue,([card])=>priorityVisible.has(card),8,++paintTurns%4===0)){
      metadataPaintQueue.delete(card);
      if(job.token===token && card.isConnected &&
        String(card.getAttribute('data-id')||'').toLowerCase().replace(/-/g,'')===job.id){
        // A stale native tree may remain mounted during SPA navigation.
        if(!mixed || root?.contains(card) || card.matches?.('.mf-library-extra-deck .card[data-mf-library-infinite-card="1"]')){
          const data=metadataCache.get(job.id);
          if(data){useMetadata(card,data,true);untrackMetadataPriority(card);}
          else queueMetadata(card);
        }else{seenCards.delete(card);untrackMetadataPriority(card);}
      }else untrackMetadataPriority(card);
      if(++count>=8 || performance.now()-start>=6)break;
    }
    scheduleMetadataPaint();
  }finally{end?.();}}
  function enqueueMetadataPaint(card,id){
    trackMetadataPriority(card);
    metadataPaintQueue.set(card,{id,token:apiToken()});
    scheduleMetadataPaint();
  }
  // Confirmed scores bridge already-loaded cards and cached catalog DTOs.
  const personalRatingOverrides=new Map();
  let personalRatingToken="";
  function personalRatingFor(id){
    const t=apiToken();
    if(t!==personalRatingToken){personalRatingOverrides.clear();personalRatingToken=t;}
    return t?personalRatingOverrides.get(String(id||'').replace(/-/g,'').toLowerCase()):undefined;
  }
  window.MisioFlixPersonalRatingFor=personalRatingFor;
  function apiToken(){
    const c=window.ApiClient||window.ConnectionManager?.getApiClient?.();
    const t=c?(typeof c.accessToken==='function'?c.accessToken():c.accessToken):'';
    return typeof t==='string'?t:'';
  }
  // Jellyfin's SPA can build a card before the lazy image URL is available.
  // On a full reload Jellyfin may already have selected Primary; on client-side
  // navigation (#/home or #/) it can later replace that image with Thumb.
  // Correct ONLY a real landscape Thumb/Backdrop and only if Jellyfin confirms
  // that the item has a Primary poster. We do not create another card or URL
  // router, and never alter Episode images or film images.
  function syncPrimaryPoster(card,data){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('client.syncPrimaryPoster');try{
    if(!data?.hasPrimary || !cardIsAnimePoster(card))return;
    const image=card.querySelector('.cardImageContainer');
    if(!image)return;
    const raw=String(image.style?.backgroundImage || '');
    if(/\/Images\/Primary(?:[?\"'\s)]|$)/i.test(raw)){
      card.setAttribute('data-mf-primary-image','1');
      return;
    }
    if(!/\/Images\/(?:Thumb|Backdrop)(?:[?\"'\s)]|$)/i.test(raw))return;
    const id=String(card.getAttribute('data-id')||'').toLowerCase().replace(/-/g,'');
    if(!/^[0-9a-f]{32}$/.test(id))return;
    const scope=mfPosterScope();
    const current=()=>card.isConnected&&card.querySelector('.cardImageContainer')===image&&mfCompact(card.getAttribute('data-id'))===id&&cardIsAnimePoster(card)&&String(image.style?.backgroundImage||'')===raw&&scope&&scope===mfPosterScope();
    const assign=bounds=>{
      if(!current())return;
      const height=window.MisioFlixDiagnostics?.nativePosterSize?.(bounds,window.devicePixelRatio,'height',460)??460;
      const url=`/Items/${id}/Images/Primary?maxHeight=${height}&quality=86`;
      image.style.backgroundImage=`url(\"${url}\")`;
      card.setAttribute('data-mf-primary-image','1');
    };
    if(scope&&!window.MisioFlixDiagnostics?.deferNativePoster?.(window,image,assign,current))assign();
  }finally{mfPerfEnd243?.();}}
  function resetCardIfReused(card){
    const id=String(card.getAttribute('data-id')||'').toLowerCase().replace(/-/g,'');
    if(!id)return;
    const prev=card.getAttribute('data-mf-item-id');
    if(prev && prev!==id){
      io?.unobserve(card);
      seenCards.delete(card);
      for(const cards of overlayQueue.values())cards.delete(card);
      for(const cards of hydrationInFlight.values())cards.delete(card);
      metadataPaintQueue.delete(card);untrackMetadataPriority(card);
      for(const attr of ['data-mf-year','data-mf-format','data-mf-genres',
        'data-mf-seasons','data-mf-episodes','data-mf-member-collection-count',
        'data-mf-member-collection-name','data-mf-user-rating','data-mf-anime',
        'data-mf-local-media','data-mf-local-painted','data-mf-overlay-ready','data-mf-overlay-unavailable','data-mf-watch','data-mf-mal-id','data-mf-primary-image',
        'data-mf-mal-series','data-mf-mal-season','data-mf-mal-frame',
        'data-mf-has-summary','data-mf-anime-poster','data-mf-redundant-year']){
        card.removeAttribute(attr);
      }
      card.querySelector('.mf-native-overlay')?.remove();
      card.querySelector('.mf-native-description')?.remove();
      card.querySelectorAll('.mf-collection-preview,.mf-collection-label').forEach(node=>node.remove());
      card.classList.remove('mf-collection-card','mf-collection-has-preview','mf-physical-folder','mf-empty-folder');
      card.removeAttribute('data-mf-collection-type');
      card.removeAttribute('data-mf-folder-observed');
    }
    if(prev!==id)card.setAttribute('data-mf-item-id',id);
  }
  function useMetadata(card,data,mountChecked=false){
    if(!data||typeof data!=='object')return;
    if(!mountChecked && modernMixedRoute()){
      // React's native cards must belong to the stable mounted list, but the
      // infinite-scroll cards deliberately live in a sibling deck. Both are
      // valid on AnimePL; allowing ONLY mixedActiveList dropped all NFO/MAL
      // metadata on page 2+ and left the cards with generic SERIAL badges.
      const added=card.matches?.('.mf-library-extra-deck .card[data-mf-library-infinite-card="1"]');
      if(!mixedDecorationsAllowed() || (!mixedActiveList?.contains(card) && !added))return;
    }
    // One visual component for Home's native cards, AnimePL and other libraries:
    // restore the proven v0.4.29 overlay instead of the pseudo-content imitation.
    const before=card.getAttribute('data-mf-mal-id')||'';
    const set=(name,v)=>{
      if(v===undefined||v===null||v===''){if(card.hasAttribute(name))card.removeAttribute(name);}
      else if(card.getAttribute(name)!==String(v))card.setAttribute(name,String(v));
    };
    set('data-mf-anime',data.anime?'1':null);
    set('data-mf-local-media',!data.anime&&['Movie','Series','Season','Episode'].includes(data.type)?'1':null);
    if(data.anime)card.removeAttribute('data-mf-local-painted');
    set('data-mf-overlay-ready','1');
    set('data-mf-overlay-unavailable',null);
    set('data-mf-year',data.year);
    set('data-mf-format',data.format);
    set('data-mf-seasons',data.seasons);
    set('data-mf-episodes',data.episodes);
    set('data-mf-member-collection-count',data.memberCollectionCount);
    set('data-mf-member-collection-name',data.memberCollectionName);
    set('data-mf-mal-series',data.anime?data.malSeriesId:null);
    set('data-mf-mal-season',data.anime?data.malSeasonNumber:null);
    set('data-mf-user-rating',data.anime?null:(personalRatingFor(data.id)??data.userRating));
    set('data-mf-mal-id',data.anime?data.malId:null);
    set('data-mf-genres',Array.isArray(data.genres)?data.genres.slice(0,3).join('|'):'');
    attachDescription(card,data.description);
    if(cardIsAnimePoster(card))card.setAttribute('data-mf-anime-poster','1');
    else card.removeAttribute('data-mf-anime-poster');
    syncPrimaryPoster(card,data);
    const status=data.anime?data.watchStatus:(globalThis.window?.MisioFlixLocalWatchState?.(data.id,data.watchStatus)??data.watchStatus);
    if(data.anime){
      // Only the logged-in MAL user's own list controls anime frames. Preserve
      // already-hydrated MAL status on re-renders of the SAME anime.
      if(before!==String(data.malId||'')){
        card.removeAttribute('data-mf-mal-frame');
        card.setAttribute('data-mf-watch','unknown');
        card.removeAttribute('data-mf-user-rating');
      }
    }else if(['unwatched','started','watched'].includes(status)){
      card.setAttribute('data-mf-watch',status);
    }else card.removeAttribute('data-mf-watch');
    attachOverlay(card);
    if(data.anime && before!==String(data.malId||''))
      window.dispatchEvent(new Event('misioflix-mal-binding-ready'));
  }

  async function flushMetadata(){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('client.flushMetadata');try{
    hydrationTimer=null;
    if(hydrationBusy||overlayDisabled||!overlayQueue.size)return;
    const token=apiToken();
    if(!token)return;
    // Drop stale SPA/recycled nodes before picking a bounded request.
    for(const [id,cards] of overlayQueue){
      for(const card of cards)if(!metadataCardMatches(card,id)){cards.delete(card);untrackMetadataPriority(card);seenCards.delete(card);}
      if(!cards.size)overlayQueue.delete(id);
    }
    const picked=prioritizeMetadata(overlayQueue,([,cards])=>{
      for(const card of cards)if(priorityVisible.has(card))return true;
      return false;
    },18,true);
    if(!picked.length)return;
    for(const [id] of picked)overlayQueue.delete(id);
    const requested=token, generation=hydrationGeneration;
    hydrationBusy=true;
    const inFlight=new Map(picked);
    hydrationInFlight=inFlight;
    try{
      const headers={Authorization:'MediaBrowser Client="MisioFlix", Device="Jellyfin Web", DeviceId="misioflix-theme", Version="0.4.19", Token="'+token.replace(/["\r\n]/g,'')+'"'};
      const entries=[],missing=[];
      for(const [id] of picked){
        const known=window.MisioFlixUnitedDetailOverlay?.(id,requested);
        if(known)entries.push(known);else missing.push(id);
      }
      if(missing.length){
        const q=missing.join(',');
        const controller=new AbortController();
        const timeout=window.setTimeout(()=>controller.abort(),9000);
        let response;
        try{
          response=await fetch('/MisioFlix/api/overlays?ids='+encodeURIComponent(q),{
            headers,cache:'no-store',signal:controller.signal
          });
        }finally{clearTimeout(timeout);}
        if(apiToken()!==requested || hydrationGeneration!==generation)return;
        if(!response.ok){
          if(response.status===404||response.status===401||response.status===403){
            overlayDisabled=true;document.documentElement.classList.add('mf-overlay-unavailable');
            for(const [id,cards] of overlayQueue)for(const card of cards)markMetadataUnavailable(card,id);
            overlayQueue.clear();
            if(response.status===401||response.status===403){for(const [id,cards] of inFlight)for(const card of cards)markMetadataUnavailable(card,id);return;}
          }
          // Existing authorized United records are still available; do not fail them with the missing subset.
          for(const id of missing)for(const card of inFlight.get(id)||[])markMetadataUnavailable(card,id);
        }else{
          const rows=await response.json();if(Array.isArray(rows))entries.push(...rows);
        }
      }
      if(apiToken()!==requested || hydrationGeneration!==generation)return; // user switched account during request
      for(const entry of Array.isArray(entries)?entries:[]){
        const key=String(entry.id||'').toLowerCase().replace(/-/g,'');
        if(key)metadataCache.set(key,entry);
      }
      for(const [id,cards] of inFlight){
        const data=metadataCache.get(id);
        for(const card of cards){
          if(data&&metadataCardMatches(card,id))enqueueMetadataPaint(card,id);
          else markMetadataUnavailable(card,id);
        }
      }
    }catch(e){
      // Connection errors must never interfere with native Jellyfin cards.
      if(apiToken()===requested&&hydrationGeneration===generation)
        for(const [id,cards] of inFlight)for(const card of cards)markMetadataUnavailable(card,id);
      if(!window.__MISIOFLIX_OVERLAY_WARNED__){
        window.__MISIOFLIX_OVERLAY_WARNED__=true;
        console.warn('MisioFlix: dodatkowe metadane niedostępne; oryginalne karty działają dalej.');
      }
    }finally{
      hydrationBusy=false;
      if(hydrationInFlight===inFlight)hydrationInFlight=new Map();
      if(overlayQueue.size&&!overlayDisabled)hydrationTimer=window.setTimeout(flushMetadata,50);
    }
  }finally{mfPerfEnd243?.();}}
  function queueMetadata(card){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('client.queueMetadata');try{
    const id=String(card.getAttribute('data-id')||'').toLowerCase().replace(/-/g,'');
    if(!/^[0-9a-f]{32}$/.test(id))return;
    accountGuard();
    if(overlayDisabled||!apiToken())return;
    if(card.hasAttribute('data-mf-overlay-unavailable'))card.removeAttribute('data-mf-overlay-unavailable');
    trackMetadataPriority(card);
    if(metadataCache.has(id)){enqueueMetadataPaint(card,id);return;}
    if(hydrationInFlight.has(id)){hydrationInFlight.get(id).add(card);return;}
    if(!overlayQueue.has(id))overlayQueue.set(id,new Set());
    overlayQueue.get(id).add(card);
    if(!hydrationTimer&&!hydrationBusy) hydrationTimer=window.setTimeout(flushMetadata,50);
  }finally{mfPerfEnd243?.();}}
  function observeVisible(){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('client.observeVisible');try{
    if(overlayDisabled||!apiToken()||typeof IntersectionObserver!=='function')return;
    if(!mixedDecorationsAllowed())return;
    if(document.querySelector('.mf-home-search-overlay'))return;
    if(!io){
      io=new IntersectionObserver(entries=>{const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.observerStart?.('client.IntersectionObserver.1',entries);try{
        for(const entry of entries){
          if(!entry.isIntersecting)continue;
          io.unobserve(entry.target);
          queueMetadata(entry.target);
        }
      }finally{mfPerfEnd243?.();}},{rootMargin:'160px 0px',threshold:0.01});
    }
    const scope=modernMixedRoute()?mixedActiveList:document.body;
    if(!scope)return;
    const candidates=[...scope.querySelectorAll(CARD)];
    if(modernMixedRoute()){
      const extra=document.querySelector('.mf-library-extra-deck');
      if(extra)candidates.push(...extra.querySelectorAll(CARD));
    }
    for(const card of candidates){
      if(seenCards.has(card))continue;
      if(!card.getAttribute('data-id'))continue;
      if(!card.querySelector(IMAGE))continue;
      seenCards.add(card);
      io.observe(card);
    }
  }finally{mfPerfEnd243?.();}}
  function accountGuard(){
    const t=apiToken();
    if(t===ownerToken)return;
    ownerToken=t;
    personalRatingFor(''); // discard scores from the previous authenticated account
    hydrationGeneration++;metadataMountRetries=0;
    overlayQueue.clear();hydrationInFlight=new Map();metadataCache.clear();metadataPaintQueue.clear();resetMetadataPriority();
    document.documentElement.classList.remove('mf-overlay-unavailable');
    if(hydrationTimer!==null){clearTimeout(hydrationTimer);hydrationTimer=null;}
    if(metadataPaintTimer!==null){clearTimeout(metadataPaintTimer);metadataPaintTimer=null;}
    if(io){io.disconnect();io=null;}
    seenCards=new WeakSet();overlayDisabled=false;
    for(const card of document.body.querySelectorAll('[data-mf-card="1"]:not([data-mf-preview-card])')){
      for(const key of ['data-mf-mal-id','data-mf-item-id','data-mf-year','data-mf-format','data-mf-genres',
        'data-mf-seasons','data-mf-episodes','data-mf-user-rating',
        'data-mf-anime','data-mf-local-media','data-mf-local-painted','data-mf-overlay-ready','data-mf-overlay-unavailable','data-mf-watch',
        'data-mf-mal-series','data-mf-mal-season','data-mf-mal-frame'])card.removeAttribute(key);
      clearMixedCard(card);
      card.removeAttribute('data-mf-description');
      card.querySelector('.mf-native-overlay')?.remove();
      card.querySelector('.mf-native-description')?.remove();
      card.removeAttribute('data-mf-has-summary');
      card.removeAttribute('data-mf-anime-poster');
      card.removeAttribute('data-mf-redundant-year');
      card.removeAttribute('data-mf-primary-image');
    }
  }


  // v0.4.25: Folder/BoxSet items in Jellyfin 12's legacy /list are NOT movies.
  // Preserve real Jellyfin cards and route actual folder identifiers, never
  // replace their type with Movie or guess a destination from their names.
  const MF_GUID = /^[0-9a-f]{32}$/i;
  const mfCompact = value => String(value||'').replace(/-/g,'').toLowerCase();
  const mfValid = value => MF_GUID.test(mfCompact(value));
  const folderPreviewCache = new Map();
  const folderLoading = new Set();
  let folderIO = null;
  let folderPreviewUser = '';
  function mfApi(){return window.ApiClient||window.ConnectionManager?.getApiClient?.();}
  function mfServerId(){
    const api=mfApi();
    const fromApi=typeof api?.serverId==='function'?api.serverId():api?.serverId;
    if(mfValid(fromApi))return mfCompact(fromApi);
    const current=window.ConnectionManager?.getCurrentServer?.();
    if(mfValid(current?.Id))return mfCompact(current.Id);
    try{
      const fromHash=new URLSearchParams((window.location?.hash||'').split('?')[1]||'').get('serverId');
      if(mfValid(fromHash))return mfCompact(fromHash);
    }catch{}
    return '';
  }
  function mfPosterScope(){
    const api=mfApi(),uid=mfCompact(api?.getCurrentUserId?.()),server=mfServerId(),auth=typeof api?.accessToken==='function'?api.accessToken():api?.accessToken;
    return mfValid(uid)&&typeof auth==='string'&&auth?JSON.stringify([server,uid,auth]):'';
  }
  function mfLibraryRoute(){
    const hash=window.location?.hash||'';
    return /^#\/(?:list|mixed|movies|tv)\?/i.test(hash) && /[?&](?:parentId|topParentId)=[0-9a-f-]{32,36}/i.test(hash);
  }
  function mfFolderType(card){
    const type=String(card.getAttribute('data-type')||card.getAttribute('data-itemtype')||
      card.querySelector('.cardText-first [data-type]')?.getAttribute('data-type')||'').toLowerCase();
    if(type==='boxset')return 'boxset';
    if(type==='folder'||type==='collectionfolder')return 'folder';
    if(type)return '';
    // Legacy Jellyfin sometimes puts folder information only on its title action.
    const isfolder=card.getAttribute('data-isfolder')||card.querySelector('.cardText-first [data-isfolder]')?.getAttribute('data-isfolder');
    return isfolder==='true'?'folder':'';
  }
  function mfFolderId(card){
    const id=card.getAttribute('data-id')||card.querySelector('.cardText-first [data-id]')?.getAttribute('data-id');
    return mfValid(id)?mfCompact(id):'';
  }
  function mfFolderUrl(card){
    const type=mfFolderType(card),id=mfFolderId(card),server=mfServerId();
    if(!type||!id||!server)return '';
    return type==='boxset'
      ? '#/details?id='+encodeURIComponent(id)+'&serverId='+encodeURIComponent(server)
      : '#/list?parentId='+encodeURIComponent(id)+'&serverId='+encodeURIComponent(server);
  }
  function onMfFolderClick(event){
    if(!/^#\/list\?/i.test(window.location?.hash||'')||event.button!==0||event.ctrlKey||event.metaKey||event.shiftKey||event.altKey)return;
    const target=event.target;
    if(!(target instanceof Element))return;
    const card=target.closest('.card');
    if(!card||!mfFolderType(card)||card.closest('#mf-home-0412,.dialog,[role="dialog"]'))return;
    // Preserve native watched/menu/actions; the body, thumbnail and title open folder.
    if(target.closest('button,input,select,textarea,[role="button"],.cardOverlayButton,.cardOverlayButton-br,.cardOverlayButton-tl,[data-action="menu"],[data-action="played"]'))return;
    const url=mfFolderUrl(card);
    if(!url)return;
    event.preventDefault();event.stopPropagation();event.stopImmediatePropagation();
    if(window.location.hash!==url)window.location.hash=url;
  }
  // 170: library posters must navigate independently of Jellyfin's hover
  // overlay and its React/legacy click handlers. Resolve the CURRENT card ID
  // (virtualized slots are recycled), never a captured template or title.
  function onMfLibraryPosterClick(event){
    if(!mfLibraryRoute()||!document.documentElement.classList.contains('misioflix-skin')||
       event.defaultPrevented||event.button!==0||event.ctrlKey||event.metaKey||event.shiftKey||event.altKey)return;
    const target=event.target;
    if(!(target instanceof Element))return;
    const surface=target.closest('.cardScalable');
    const card=surface?.closest('.card[data-id]');
    if(!card||!card.closest('.itemsContainer')||
       card.closest('#mf-home-0412,#itemDetailPage,#dashboardPage,.mf-native-play-container,.mf-home-search-overlay,.dialog,[role="dialog"],.hide,[hidden]'))return;
    // Leave MisioFlix Play and Info (and any real form controls) alone.
    const control=target.closest('button,input,select,textarea,.mf-native-detail-play,.mf-native-info-button,[data-action="play"],[data-action="resume"],[data-action="menu"],[data-action="played"]');
    if(control&&surface.contains(control))return;
    const id=mfCompact(card.getAttribute('data-id'));
    const active=mfServerId(),explicit=mfCompact(card.getAttribute('data-serverid'));
    if(!mfValid(id)||(explicit&&(!mfValid(explicit)||(active&&explicit!==active))))return;
    const server=explicit||active;
    if(!mfValid(server))return;
    const type=String(card.getAttribute('data-type')||card.getAttribute('data-itemtype')||'').toLowerCase();
    let folder=mfFolderType(card);
    if(!type){
      // Some React cards have no data-type. Trust only a native link with
      // the exact current GUID and server, not a recycled card's old href.
      const link=card.querySelector('.cardImageContainer[href],.cardScalable a[href],.cardText-first a[href]');
      const href=link?.getAttribute('href')||'';
      const match=/^#\/(details|list)\?([^#]+)$/i.exec(href);
      if(!match)return;
      const q=new URLSearchParams(match[2]);
      const list=match[1].toLowerCase()==='list';
      if(mfCompact(q.get(list?'parentId':'id'))!==id||
         (q.has('serverId')&&mfCompact(q.get('serverId'))!==server))return;
      folder=list?'folder':'boxset'; // Both media and collections use details.
    }else if(!folder&&!['movie','series','season','episode','video','musicvideo'].includes(type))return;
    const url=folder==='folder'
      ? '#/list?parentId='+encodeURIComponent(id)+'&serverId='+encodeURIComponent(server)
      : '#/details?id='+encodeURIComponent(id)+'&serverId='+encodeURIComponent(server);
    event.preventDefault();event.stopPropagation();event.stopImmediatePropagation();
    if(window.location.hash!==url)window.location.hash=url;
  }
  function mfBackButton(){
    let button=document.querySelector('#mf-library-back-home');
    if(!mfLibraryRoute()){
      button?.remove();
      return;
    }
    if(button)return;
    button=makeEl('button','mf-library-back-home','← Strona główna');
    button.id='mf-library-back-home';button.type='button';
    button.setAttribute('aria-label','Wróć do strony głównej MisioFlix');
    button.addEventListener('click',()=>{window.location.hash='#/home';});
    // Float at the lower edge (theme.css), outside native React-owned toolbar and card grid.
    document.body.insertAdjacentElement('beforeend',button); // Outside Jellyfin's React-managed subtree.
  }
  function mfDecorateFolders(){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('client.mfDecorateFolders');try{
    // Modern /mixed (AnimePL) is already working: do not alter its React cards.
    if(!/^#\/list\?/i.test(window.location?.hash||''))return;
    const api=mfApi();
    const uid=typeof api?.getCurrentUserId==='function'?mfCompact(api.getCurrentUserId()):'';
    const scope=mfPosterScope();
    if(folderPreviewUser!==scope){
      folderPreviewUser=scope;folderPreviewCache.clear();folderLoading.clear();
      document.querySelectorAll('.card[data-mf-folder-observed]').forEach(card=>{folderIO?.unobserve(card);card.removeAttribute('data-mf-folder-observed');card.querySelector('.mf-collection-preview')?.remove();card.classList.remove('mf-collection-has-preview','mf-empty-folder');});
    }
    for(const card of document.querySelectorAll('.card[data-id]')){
      const type=mfFolderType(card);
      if(!type||!mfFolderId(card)||card.closest('#mf-home-0412'))continue;
      card.classList.add('mf-collection-card');
      card.dataset.mfCollectionType=type;
      card.classList.toggle('mf-physical-folder',type==='folder');
      card.removeAttribute('data-mf-watch');
      const surface=card.querySelector('.cardScalable');
      if(surface && !surface.querySelector(':scope > .mf-collection-label')){
        const label=makeEl('span','mf-collection-label',type==='boxset'?'KOLEKCJA':'FOLDER');
        label.setAttribute('aria-hidden','true');surface.appendChild(label);
      }
      // Keep all native Jellyfin buttons, links, progress and item data intact.
      if(!scope||!uid||!mfValid(uid)||!surface||folderPreviewCache.get(scope+':'+mfFolderId(card))==='no-image')continue;
      if(!folderIO && typeof IntersectionObserver==='function'){
        folderIO=new IntersectionObserver(entries=>{const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.observerStart?.('client.IntersectionObserver.2',entries);try{
          for(const entry of entries){
            if(entry.isIntersecting){folderIO.unobserve(entry.target);void mfLoadFolderPreview(entry.target);}
          }
        }finally{mfPerfEnd243?.();}},{rootMargin:'130px 0px',threshold:0.01});
      }
      if(folderIO && card.dataset.mfFolderObserved!==mfFolderId(card)){
        card.dataset.mfFolderObserved=mfFolderId(card);folderIO.observe(card);
      }
    }
  }finally{mfPerfEnd243?.();}}
  async function mfLoadFolderPreview(card){
    const api=mfApi(),uid=typeof api?.getCurrentUserId==='function'?mfCompact(api.getCurrentUserId()):'';
    const id=mfFolderId(card),type=mfFolderType(card),scope=mfPosterScope(),key=scope+':'+id;
    if(!scope||!mfValid(uid)||!id||!type||!card.isConnected||!/^#\/list\?/i.test(window.location?.hash||''))return;
    const cached=folderPreviewCache.get(key);
    if(cached){mfPaintFolderPreview(card,cached,scope,id);return;}
    if(folderLoading.has(key))return;
    folderLoading.add(key);
    try{
      const token=typeof api?.accessToken==='function'?api.accessToken():api?.accessToken;
      if(typeof token!=='string'||!token)return;
      const params=new URLSearchParams({ParentId:id,Recursive:'false',Limit:'12',Fields:'PrimaryImageAspectRatio',ImageTypeLimit:'1'});
      const response=await fetch('/Users/'+encodeURIComponent(uid)+'/Items?'+params.toString(),{
        headers:{Authorization:'MediaBrowser Client="MisioFlix", Device="Jellyfin Web", DeviceId="misioflix-folders", Version="0.4.26", Token="'+token.replace(/["\r\n]/g,'')+'"'},
        cache:'no-store'
      });
      if(!response.ok)return;
      const data=await response.json();
      if(scope!==mfPosterScope()||!card.isConnected||mfFolderId(card)!==id||!/^#\/list\?/i.test(window.location?.hash||''))return;
      const children=Array.isArray(data.Items)?data.Items:[];
      if(type==='folder' && children.length===0 && data.TotalRecordCount===0){
        card.classList.add('mf-empty-folder');
        const label=card.querySelector('.mf-collection-label');
        if(label)label.textContent='PUSTY FOLDER';
      }
      const ids=children
        .filter(item=>mfValid(item?.Id)&&item?.ImageTags?.Primary)
        .slice(0,4).map(item=>mfCompact(item.Id));
      // If no children have posters, retain native folder icon unchanged.
      folderPreviewCache.set(key,ids.length?ids:'no-image');
      if(ids.length && card.isConnected && mfFolderId(card)===id)mfPaintFolderPreview(card,ids,scope,id);
    }catch{
      // Visual enhancement must never break opening the original folder.
    }finally{folderLoading.delete(key);}
  }
  function mfPaintFolderPreview(card,ids,scope=mfPosterScope(),folderId=mfFolderId(card)){
    const current=()=>!!scope&&scope===mfPosterScope()&&card.isConnected&&mfFolderId(card)===folderId&&/^#\/list\?/i.test(window.location?.hash||'');
    if(!Array.isArray(ids)||!ids.length||!current())return;
    const image=card.querySelector('.cardImageContainer');
    if(!image||image.querySelector(':scope > .mf-collection-preview'))return;
    // Do not replace existing collection posters with a collage.
    const background=String(image.style?.backgroundImage||'').trim();
    if(background && !/^(none|initial|unset|inherit)$/i.test(background))return;
    const grid=makeEl('div','mf-collection-preview'+(ids.length===1?' mf-collection-preview-single':''));
    grid.setAttribute('aria-hidden','true');
    ids.forEach(id=>{
      const poster=document.createElement('img');poster.loading='lazy';poster.alt='';
      poster.decoding='async';grid.appendChild(poster);
      const assign=bounds=>{if(!current())return;const height=window.MisioFlixDiagnostics?.nativePosterSize?.(bounds,window.devicePixelRatio,'height',340)??340;poster.src='/Items/'+encodeURIComponent(id)+'/Images/Primary?maxHeight='+height+'&quality=82';};
      if(!window.MisioFlixDiagnostics?.deferNativePoster?.(window,poster,assign,current))assign();
    });
    image.appendChild(grid);card.classList.add('mf-collection-has-preview');
  }

  const clientScanStats={full:0,ownedBatchesSkipped:0};
  window.MisioFlixClientScanStats=()=>({...clientScanStats});
  const ownedChanges260='.mf-own-library-root,#mf-home-0412 .mf-home-shelf-scroll,.mf-home-recommendation-dialog:not(.mf-home-history-dialog):not(.mf-viewing-dialog) .mf-home-recommendation-grid';
  let pending=false;
  let observer;
  function playerIsVisible(){
    // Let the ORIGINAL Jellyfin video surface and its controls use native
    // Jellyfin CSS while playing. This avoids theme/player style conflicts;
    // it does not change codecs, streams or Jellyfin playback code.
    for(const video of (document.querySelectorAll?.('video') || [])){
      const shell=video.closest('.videoPlayerContainer,.htmlvideoplayer,.videoPlayer,[data-testid="video-player"]');
      if(!shell)continue;
      const rect=video.getBoundingClientRect();
      if(rect.width>100 && rect.height>80)return true;
    }
    return false;
  }
  window.MisioFlixPlayerActive=()=>/^#\/?(?:video|playback|player)(?:[?/#&]|$)/i.test(window.location?.hash||'')||playerIsVisible();
  let previouslyPlaying=false;
  function syncPlayerSkin(){
    const visible=playerIsVisible();
    const playing=/^#\/?(?:video|playback|player)(?:[?/#&]|$)/i.test(window.location?.hash||'')||visible;
    document.documentElement.classList.toggle('misioflix-skin',!visible);
    if(previouslyPlaying&&!playing)window.dispatchEvent(new Event('misioflix-player-returned'));
    previouslyPlaying=playing;return playing;
  }
  function decorate(){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('client.decorate');try{
    pending=false;
    if(!document.body)return;
    const playing=syncPlayerSkin();
    accountGuard();
    if(playing)return;
    clientScanStats.full++;
    installFloatingLegend();
    markSections();
    markCards();
    mfBackButton();
    mfDecorateFolders();
    observeVisible();
  }finally{mfPerfEnd243?.();}}
  function schedule(){
    if(pending)return;
    pending=true;
    window.setTimeout(()=>{if(!globalThis.MisioFlixMarks){pending=false;return;}try{decorate();}catch{window.MisioFlixStartup?.record?.('client.js','mount-error');}},190);
  }
  // v0.4.80: ONE floating "Do góry" button for the native Jellyfin SPA,
  // collection/library pages and BOTH search dialogs. Only the real vertical
  // scroller is reset: the horizontal card sliders are left untouched.
  function installScrollTopControl(){
    // Non-browser fixtures may expose only the card DOM, not a full document.
    if (typeof document.getElementById !== 'function') return;
    if (document.getElementById('mf-scroll-to-top')) return;
    const control=document.createElement('button');
    control.type='button';
    control.id='mf-scroll-to-top';
    control.className='mf-scroll-to-top';
    control.textContent='↑';
    control.title='Do góry';
    control.setAttribute('aria-label','Przewiń do góry');
    control.hidden=true;
    document.body.append(control);
    const candidatesSelector='#itemDetailPage, .mainAnimatedPages, .mainScrollFrame, .page.scrollY, .page.scrollable, .mainDrawerScrollContainer, .MuiDialogContent-root, .MuiDialog-container, .scrollY, [data-simplebar-scrollbar]';
    let lastScrollable=null;
    let pending=false;
    const visible=node=>{
      if(!node || !node.isConnected || node.hidden || node.classList?.contains('hide'))return false;
      if(node!==document.scrollingElement && node!==document.body && node!==document.documentElement){
        if(node.getClientRects && !node.getClientRects().length)return false;
        for(let p=node.parentElement;p && p!==document.body;p=p.parentElement){
          if(p.hidden || p.classList?.contains('hide'))return false;
        }
      }
      return true;
    };
    const vertical=node=>visible(node) &&
      Number(node.scrollHeight)>Number(node.clientHeight)+8;
    const modalScroll=()=>document.querySelector('.mf-home-search-overlay .mf-home-search-modal-main');
    function targets(){
      const modal=modalScroll();
      if(modal && visible(modal))return [modal];
      const roots=[document.scrollingElement,document.documentElement,document.body];
      if(vertical(lastScrollable))roots.unshift(lastScrollable);
      roots.push(...document.querySelectorAll(candidatesSelector));
      return [...new Set(roots)].filter(vertical);
    }
    function currentTop(){
      const current=targets();
      // A nested Jellyfin view may scroll independently of the document.
      return current.length?Math.max(...current.map(el=>Number(el.scrollTop)||0)):0;
    }
    let candidatePane=null;
    function readRefresh(){
      pending=false;
      const pane=candidatePane;candidatePane=null;
      if(pane&&vertical(pane))lastScrollable=pane;
      const hidden=currentTop()<180 || !document.documentElement.classList.contains('misioflix-skin');
      return ()=>{if(control.hidden!==hidden)control.hidden=hidden;};
    }
    function refresh(){readRefresh()();}
    function scheduleRefresh(){
      if(pending)return;
      pending=true;
      if(window.MisioFlixFrameBatch)window.MisioFlixFrameBatch.request(readRefresh);
      else if(typeof window.requestAnimationFrame==='function') window.requestAnimationFrame(refresh);
      else window.setTimeout(refresh,16);
    }
    document.addEventListener('scroll',event=>{
      const pane=event.target;
      if(pane?.nodeType===1 && !pane.closest?.('.mf-home-suggestions,.mf-home-shelf-scroll,.mf-home-resume-items'))
        candidatePane=pane;
      scheduleRefresh();
    },{capture:true,passive:true});
    window.addEventListener('scroll',scheduleRefresh,{passive:true});
    window.addEventListener('hashchange',()=>{
      lastScrollable=null;
      for(const delay of [0,120,350])window.setTimeout(scheduleRefresh,delay);
    });
    window.addEventListener('pageshow',scheduleRefresh);
    window.addEventListener('misioflix-search-toggle',scheduleRefresh);
    document.addEventListener('viewshow',scheduleRefresh);
    // The modal is attached to body; this tracks only its open/close and avoids
    // a subtree observer that would scan a huge virtualized Jellyfin library.
    new MutationObserver(records=>{const end=globalThis.window?.MisioFlixDiagnosticSession?.observerStart?.('client.MutationObserver.4',records);try{scheduleRefresh();}finally{end?.();}}).observe(document.body,{attributes:true,attributeFilter:['class'],childList:true});
    control.addEventListener('click',()=>{
      const modal=modalScroll();
      const active=modal && visible(modal)?[modal]:targets();
      // When Jellyfin has multiple nested scroll panes, reset each visible
      // vertical pane, not merely window.scrollY.
      for(const el of active){
        try{el.scrollTo({top:0,behavior:'smooth'});}catch{el.scrollTop=0;}
      }
      if(!modal){
        try{window.scrollTo({top:0,behavior:'smooth'});}catch{window.scrollTo(0,0);}
      }
      window.setTimeout(scheduleRefresh,220);
    });
    scheduleRefresh();
  }

  function installFloatingLegend(){
    if(typeof document.getElementById!=='function'||typeof document.body?.append!=='function')return;
    const api=window.ApiClient||window.ConnectionManager?.getApiClient?.();
    const server=typeof api?.serverId==='function'?api.serverId():api?.serverId;
    const raw=typeof api?.getCurrentUserId==='function'?api.getCurrentUserId():'';
    const uid=String(raw||'').replace(/-/g,'').toLowerCase();
    let enabled=true;
    try{if(server&&uid){const saved=JSON.parse(localStorage.getItem('mf-shortcuts-v1:'+server+':'+uid));enabled=!Array.isArray(saved?.hidden)||!saved.hidden.includes('floating-legend');}}catch{}
    const existing=document.getElementById('mf-floating-legend');
    document.documentElement.classList.toggle('mf-has-floating-legend',enabled);
    if(!enabled){existing?.remove();return;}
    if(existing)return;
    const b=document.createElement('button');b.type='button';b.id='mf-floating-legend';b.textContent='📜';b.title='Legenda oznaczeń';b.setAttribute('aria-label','Legenda oznaczeń');b.addEventListener('click',()=>window.MisioFlixOpenLegend?.());document.body.append(b);
  }
  window.MisioFlixSyncFloatingLegend=installFloatingLegend;
  function init(){
    document.documentElement.classList.add('misioflix-skin');
    installScrollTopControl();
    installFloatingLegend();
    // Optional cleanup of older pre-0.4.7 portal artifacts only.
    document.querySelector('#mf-portal')?.remove();
    document.querySelector('#mf-launch')?.remove();
    // Jellyfin re-renders and lazy-loads images after SPA navigation without
    // firing DOMContentLoaded. Observe those inline image changes, but do not
    // re-scan the entire catalogue for each thumbnail or our own inline fix.
    observer=new (window.MisioFlixBodyObserver||MutationObserver)(changes=>{const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.observerStart?.('client.MutationObserver.3',changes);try{
      let needsScan=false,skippedOwned=false;const ownedSafe=apiToken()===ownerToken&&!previouslyPlaying;
      for(const change of changes){
        if(ownedSafe&&change.target?.closest?.(ownedChanges260)&&![...change.addedNodes||[]].some(n=>n.matches?.('video,.videoPlayerContainer')||n.querySelector?.('video,.videoPlayerContainer'))){skippedOwned=true;continue;}
        if(change.type==='attributes' && change.attributeName==='style'){
          const image=change.target;
          if(!image.classList?.contains('cardImageContainer'))continue;
          const card=image.closest('.card[data-mf-anime-poster="1"]');
          if(!card)continue;
          const id=String(card.getAttribute('data-id')||'').toLowerCase().replace(/-/g,'');
          const data=metadataCache.get(id);
          if(data)syncPrimaryPoster(card,data);
        }else{
          needsScan=true;
        }
      }
      if(needsScan)schedule();else if(skippedOwned)clientScanStats.ownedBatchesSkipped++;
    }finally{mfPerfEnd243?.();}});
    observer.observe(document.body,{childList:true,subtree:true,attributes:true,
      attributeFilter:['data-played','aria-valuenow','data-id','style']});
    document.addEventListener('click',onMfLibraryPosterClick,true);
    document.addEventListener('click',onMfFolderClick,true);
    document.addEventListener('click',event=>{
      const button=event.target?.closest?.(WATCH_BTN);
      if(button){
        const card=button.closest(CARD);
        if(card){
          const id=String(card.getAttribute('data-id')||'').toLowerCase().replace(/-/g,'');
          metadataCache.delete(id);
          card.removeAttribute('data-mf-overlay-ready');
          window.setTimeout(()=>queueMetadata(card),850);
        }
      }
      schedule();
    },{passive:true});
    window.addEventListener('misioflix-personal-rating-changed',event=>{
      const id=String(event.detail?.id||'').replace(/-/g,'').toLowerCase();
      const score=Number(event.detail?.rating);
      if(!apiToken()||!/^[0-9a-f]{32}$/.test(id)||!Number.isInteger(score)||score<1||score>10)return;
      personalRatingFor(id);personalRatingOverrides.set(id,score);
      const cached=metadataCache.get(id);
      if(cached&&!cached.anime)metadataCache.set(id,{...cached,userRating:score});
      for(const card of document.querySelectorAll('.card[data-mf-local-media="1"]:not([data-mf-anime="1"])')){
        if(String(card.getAttribute('data-id')||'').replace(/-/g,'').toLowerCase()!==id)continue;
        card.setAttribute('data-mf-user-rating',String(score));attachOverlay(card);
      }
    });
    // MAL JS updates only the personal anime attributes; rebuild their decorative
    // overlay after those attributes change. Other libraries remain untouched.
    window.addEventListener('misioflix-mal-cards-updated',()=>{
      for(const card of document.querySelectorAll('.card[data-mf-card="1"][data-mf-anime="1"]')){
        if(modernMixedRoute())paintMixedCard(card);
        else attachOverlay(card);
      }
    });
    // v0.4.84: the native library infinite-scroll module creates stand-alone
    // cards below the React list. Reuse THIS module's authenticated, batched
    // metadata path so their NFO/MAL labels match the original cards,
    // even if the next page starts outside IntersectionObserver's viewport.
    window.addEventListener('misioflix-library-cards-added',event=>{
      schedule();
      if(!apiToken() || overlayDisabled)return;
      const added=Array.isArray(event.detail?.cards)?event.detail.cards:[];
      for(const card of added){
        if(!card?.isConnected || !card.matches?.('.mf-library-extra-deck .card[data-mf-library-infinite-card="1"]'))continue;
        seenCards.add(card);
        io?.unobserve(card);
        queueMetadata(card);
      }
    });
    window.addEventListener('misioflix-search-toggle',schedule);
    window.addEventListener('pageshow',schedule);
    window.addEventListener('hashchange',()=>{document.documentElement.classList.toggle('mf-modern-mixed-route',modernMixedRoute());schedule();});
    document.addEventListener('viewshow',schedule);
    for(const evt of ['play','pause','ended','loadedmetadata','emptied'])
      document.addEventListener(evt,schedule,true);
    let tries=0;
    const first=()=>{try{if(!globalThis.MisioFlixMarks)throw Error('dependency');decorate();window.MisioFlixStartup?.record?.('client.js','ready');}
      catch{window.MisioFlixStartup?.record?.('client.js','retry');if(++tries<5)window.setTimeout(first,500*tries);}};
    first();
  }
  if(document.readyState==='loading') document.addEventListener('DOMContentLoaded',init,{once:true});
  else init();
})();
