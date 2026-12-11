/* MisioFlix 0.4.68 — non-reparenting details + independently anchored poster panel.
 * The native image, ribbon, metadata and secondary sections stay in place;
 * a CSS grid and a few owned nodes create the approved presentation.
 * The native player, item ID, user status, URL and media files stay untouched.
 */
(() => {
  'use strict';
  if (window.__MISIOFLIX_DETAILS_0423__) return;
  window.__MISIOFLIX_DETAILS_0423__ = true;

  const API = '/MisioFlix/api';
  const ID = /^[0-9a-f]{32}$/i;
  let timer = 0;
  let generation = 0;
  let playbackGeneration = 0;
  let lastItem = '';
  let lastPage = null;
  let lastDetailsOwner = "";
  let ratingContext = null;
  let observer;
  const kindRequests = new Map();
  let detailOverlayScope="";
  const nfoOverlayCache = new Map();
  // Native metadata editor runs on original Jellyfin node hierarchy.
  // CSS-only arrangement leaves the hierarchy unchanged even on editor clicks.
  let nativeEditSuspended = false;
  let nativeEditItem = '';
  let nativeEditDialogSeen = false;
  let nativeEditObserver = null;
  // Geometry is applied to MisioFlix-owned UI only. Never detach/reparent
  // Jellyfin's poster, sliders, cards, sections or player to arrange the rail.
  let railResizeObserver = null;
  let trackedRailPage = null;
  let trackedRailImage = null;
  let trackedRailElement = null;
  let railFrame = 0;

  const create = (tag, cls, value) => {
    const el = document.createElement(tag);
    if (cls) el.className = cls;
    if (value !== undefined) el.textContent = String(value);
    return el;
  };
  const compact = id => String(id || '').replace(/-/g,'').toLowerCase();
  const valid = id => ID.test(compact(id));
  const client = () => window.ApiClient || window.ConnectionManager?.getApiClient?.();
  const userId = () => {
    const api = client();
    return typeof api?.getCurrentUserId === 'function' ? api.getCurrentUserId() : '';
  };
  const token = () => {
    const api = client();
    const value = typeof api?.accessToken === 'function' ? api.accessToken() : api?.accessToken;
    return typeof value === 'string' ? value : '';
  };
  function headers() {
    return {Authorization: `MediaBrowser Client="MisioFlix", Device="Jellyfin Web", DeviceId="misioflix-details", Version="0.4.23", Token="${token().replace(/["\r\n]/g,'')}"`};
  }
  function itemRoute() {
    const hash = window.location.hash || '';
    if (!/^#\/details(?:\?|$)/i.test(hash)) return '';
    try {
      const id = new URLSearchParams(hash.slice(hash.indexOf('?')+1)).get('id');
      return valid(id) ? compact(id) : '';
    } catch { return ''; }
  }
  function serverId() {
    const api = client();
    const id = typeof api?.serverId === 'function' ? api.serverId() : api?.serverId;
    if (valid(id)) return compact(id);
    const current=window.ConnectionManager?.getCurrentServer?.();
    if(valid(current?.Id))return compact(current.Id);
    try { return compact(new URLSearchParams(window.location.hash.split('?')[1] || '').get('serverId')); }
    catch { return ''; }
  }
  function detailsRoute(id) {
    const s = serverId();
    return '#/details?id=' + encodeURIComponent(compact(id)) + (valid(s)?'&serverId='+encodeURIComponent(s):'');
  }
  // Jellyfin 12.4 may keep an old details DOM during SPA navigation. Prefer the
  // visible page whose *native* item button identifies the requested media.
  // The pasted console snapshot can also contain multiple serialized page trees.
  function activeDetailsPage(id = itemRoute()) {
    const pages = [...document.querySelectorAll('#itemDetailPage')];
    const visible = pages.filter(page => {
      if (!page.isConnected || page.hidden || page.classList.contains('hide')) return false;
      let ancestor = page;
      while (ancestor && ancestor.nodeType === 1) {
        if (ancestor.hidden || ancestor.classList.contains('hide')) return false;
        const style = window.getComputedStyle(ancestor);
        if (style.display === 'none' || style.visibility === 'hidden') return false;
        ancestor = ancestor.parentElement;
      }
      return page.getClientRects().length > 0 && !!page.querySelector('.detailPagePrimaryContainer');
    });
    const knownId = page => compact(page.querySelector('.mainDetailButtons .btnPlaystate[data-id]')?.dataset.id ||
      page.querySelector('.mainDetailButtons .btnUserRating[data-id]')?.dataset.id);
    const matching = visible.filter(page => knownId(page) === id);
    if (matching.length) return matching[matching.length - 1];
    // During transitions, do not attach our layout to stale details for another item.
    const waiting = visible.filter(page => !valid(knownId(page)));
    return waiting.length ? waiting[waiting.length - 1] : null;
  }
  // Small, authenticated batch endpoint: classify the actual Jellyfin item
  // by the configured NFO anime root, NOT by overlapping genre names.
  function detailOverlay(id) {
    id=compact(id);
    const capturedToken=token(),uid=compact(userId()),server=serverId();
    if(!valid(id)||!valid(uid)||!capturedToken)return Promise.resolve(null);
    const current=()=>capturedToken===token()&&uid===compact(userId())&&server===serverId();
    const shared=window.MisioFlixUnitedDetailOverlay?.(id,capturedToken);
    if(shared)return Promise.resolve(shared);
    const scope=JSON.stringify([server,uid,capturedToken,itemRoute()]);
    if(scope!==detailOverlayScope){kindRequests.clear();detailOverlayScope=scope;}
    const key=id;
    if(kindRequests.has(key))return kindRequests.get(key);
    const promise=fetch(API+'/overlays?ids='+encodeURIComponent(id),{headers:headers(),cache:'no-store'})
      .then(response=>{if(!response.ok)throw Error('Classification HTTP '+response.status);return response.json();})
      .then(rows=>{if(!current())throw Error('Zmieniono sesję Jellyfin');return Array.isArray(rows)?rows.find(row=>compact(row.id)===id)||null:null;})
      .catch(error=>{if(kindRequests.get(key)===promise)kindRequests.delete(key);throw error;});
    kindRequests.set(key,promise);return promise;
  }
  window.MisioFlixDetailOverlay=detailOverlay;
  function itemKind(id) {
    const uid=compact(userId()),capturedToken=token(),server=serverId();id=compact(id);
    return detailOverlay(id).then(item=>{
      if(uid!==compact(userId())||capturedToken!==token()||server!==serverId())return null;
      if(item)nfoOverlayCache.set(id,item);else nfoOverlayCache.delete(id);
      return item ? (item.anime === true ? 'anime' : 'media') : null;
    }).catch(error=>{console.warn('[MisioFlix] Cannot determine source library for genre:',error);return null;});
  }
  // The real Jellyfin 12.4 DOM uses /list?genreId= links underneath
  // .itemDetailsGroup. Redirect ONLY genre clicks, not tags/person links.
  async function onGenreClick(event) {
    const link = event.target.closest?.('.itemDetailsGroup a[href*="genreId="]');
    if (!link) return;
    const page = link.closest('#itemDetailPage');
    const id = itemRoute();
    if (!id || !page || activeDetailsPage(id) !== page) return;
    const genre = link.textContent.trim();
    if (!genre) return;
    event.preventDefault();
    event.stopPropagation();
    event.stopImmediatePropagation();
    const kind = await itemKind(id);
    if (!kind || itemRoute() !== id) {
      console.warn('[MisioFlix] Genre navigation deferred: cannot verify anime/media library.');
      return;
    }
    window.location.hash = '#/home?mfSearch=' + encodeURIComponent(kind) +
      '&mfGenre=' + encodeURIComponent(genre);
  }
  // Jellyfin's detail page scrolls inside its own SPA container, not always
  // document.scrollingElement. Reset the actual scroll panes on navigation.
  function resetDetailScroll() {
    try { window.scrollTo(0, 0); } catch { /* embedded webviews */ }
    const nodes = [document.scrollingElement, ...document.querySelectorAll(
      '#itemDetailPage, .mainAnimatedPages, .mainScrollFrame, .page.scrollY, .page.scrollable, .mainDrawerScrollContainer')];
    for (const node of nodes) {
      if (!node) continue;
      try { node.scrollTop = 0; } catch { /* detached view */ }
    }
  }
  function navigateTop(route) {
    window.location.hash = route;
    resetDetailScroll();
    // Jellyfin can restore an old scroll offset after the hash transition.
    for (const delay of [0, 120, 320]) {
      window.setTimeout(() => {
        if (window.location.hash === route) resetDetailScroll();
      }, delay);
    }
  }
  function openDetails(id) {
    if (valid(id)) navigateTop(detailsRoute(id));
  }
  // Deterministic, one-level navigation for ALL supported detail types.
  // No browser history: Episode -> Season -> Series -> MisioFlix home;
  // Movie / Series -> MisioFlix home.
  function ensureBackButton(page) {
    const container=page.querySelector('.detailPageWrapperContainer');
    if(!container || container.querySelector(':scope > .mf-detail-back'))return;
    const back=create('button','mf-detail-back','← Wstecz');
    back.type='button';
    back.setAttribute('aria-label','Wróć poziom wyżej');
    back.addEventListener('click',()=>{
      // Resolve from the current item's own DTO, not the previous hash.
      const type=page.dataset.mfDetailType;
      const parentSeries=page.dataset.mfDetailSeriesId;
      const parentSeason=page.dataset.mfDetailSeasonId;
      if(type==='Episode' && valid(parentSeason)){
        openDetails(parentSeason);return;
      }
      if((type==='Season'||type==='Episode') && valid(parentSeries)){
        openDetails(parentSeries);return;
      }
      navigateTop('#/home');
    });
    container.prepend(back);
  }
  function clearAnimeSeasonControls(page) {
    page.classList.remove('mf-detail-anime-season');
    page.querySelector('.mf-detail-anime-breadcrumb')?.remove();
    page.querySelector('.mf-detail-season-nav')?.remove();
  }
  // Only Jellyfin's actual child seasons are listed: never join productions
  // based on titles. This uses the same authenticated Shows endpoint as the
  // native episode reader and does not replace/reparent a Jellyfin element.
  async function getSeriesSeasons(seriesId) {
    const uid=userId();
    if (!valid(uid) || !valid(seriesId) || !token()) return [];
    const api=client();
    const q=new URLSearchParams({UserId:compact(uid),IsMissing:'false'});
    const relative='Shows/'+compact(seriesId)+'/Seasons?'+q.toString();
    const url=typeof api?.getUrl==='function' ? api.getUrl(relative) : '/'+relative;
    const response=await fetch(url,{headers:headers(),cache:'no-store'});
    if(!response.ok) throw new Error('Seasons HTTP '+response.status);
    const data=await response.json();
    const rows=(Array.isArray(data.Items)?data.Items:[])
      .filter(x => valid(x?.Id) && (!x?.Type || x.Type==='Season'));
    // An unnumbered season is listed by its real name, not a fabricated Sxx.
    rows.sort((a,b)=>{
      const na=Number(a.IndexNumber),nb=Number(b.IndexNumber);
      const aa=a.IndexNumber!=null&&Number.isInteger(na)&&na>=0;
      const bb=b.IndexNumber!=null&&Number.isInteger(nb)&&nb>=0;
      return (aa?na:99999)-(bb?nb:99999) || String(a.Name||'').localeCompare(String(b.Name||''),'pl');
    });
    return rows;
  }
  function seasonButtonLabel(season) {
    const raw=season?.IndexNumber;
    const number=Number(raw);
    return raw!=null && Number.isInteger(number) && number>=0
      ? 'S'+String(number).padStart(2,'0') : String(season?.Name||'Sezon');
  }
  // Season navigation works for anime AND ordinary TV series. The breadcrumb
  // ANIME > Season remains anime-only. No native DOM reparenting.
  async function syncAnimeDetailsControls(page,item,id,serial) {const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('details.syncAnimeDetailsControls');try{
    const type=String(item?.Type||'');
    const rawSeriesId=valid(item?.SeriesId)?item.SeriesId
      :type==='Season' && valid(item?.ParentId)?item.ParentId:'';
    page.dataset.mfDetailSeriesId=valid(rawSeriesId)?compact(rawSeriesId):'';
    page.dataset.mfDetailSeasonId=valid(item?.SeasonId)?compact(item.SeasonId)
      :type==='Episode' && valid(item?.ParentId)?compact(item.ParentId):'';
    clearAnimeSeasonControls(page);
    // Season switcher must not wait for potentially slow NFO classification.
    if(type==='Season' && valid(rawSeriesId) && compact(rawSeriesId)!==id){
      const seriesId=compact(rawSeriesId);
      const primary=page.querySelector('.detailPagePrimaryContainer > .detailPagePrimaryContent');
      if(primary){
        const nav=create('nav','mf-detail-season-nav');
        nav.setAttribute('aria-label','Wybierz sezon serialu');
        const row=create('div','mf-detail-season-buttons');
        row.append(create('span','mf-detail-season-loading','Ładowanie sezonów…'));
        nav.append(row);
        // Jellyfin 12.4: #listChildrenCollapsible contains #childrenContent.
        // It is nested inside .detailSection, NOT a sibling of primaryContent.
        // Insert directly BEFORE this native episode section; never append to
        // primaryContent (that placed our buttons AFTER all episodes).
        const episodes=page.querySelector('#listChildrenCollapsible');
        const episodeAnchor=episodes || page.querySelector('#childrenContent');
        if(!episodeAnchor?.parentNode){
          // Delay retry while native Jellyfin fills the episode container.
          // Never append after the episodes, or prevent the anime breadcrumb.
          window.setTimeout(() => {
            if (serial !== generation || itemRoute() !== id || !page.isConnected) return;
            const ready = page.querySelector('#listChildrenCollapsible') || page.querySelector('#childrenContent');
            if (ready?.parentNode && !nav.isConnected) ready.parentNode.insertBefore(nav, ready);
          }, 400);
        } else episodeAnchor.parentNode.insertBefore(nav,episodeAnchor);
        try{
          const seasons=await getSeriesSeasons(seriesId);
          if(serial!==generation || itemRoute()!==id || !page.isConnected)return;
          row.replaceChildren();
          for(const season of seasons){
            const sid=compact(season.Id);
            const button=create('button','mf-detail-season-switch',seasonButtonLabel(season));
            button.type='button';
            const active=sid===id;
            button.classList.toggle('mf-detail-season-active',active);
            if(active){button.setAttribute('aria-current','page');button.disabled=true;}
            const label=String(season.Name||'Sezon');
            button.title=label;
            button.setAttribute('aria-label',seasonButtonLabel(season)+' — '+label+(active?' (obecny)':''));
            if(!active)button.addEventListener('click',()=>openDetails(sid));
            row.append(button);
          }
          if(!seasons.length)nav.remove();
        }catch(error){
          console.warn('[MisioFlix] Nie można pobrać sezonów serialu:',error);
          if(nav.isConnected)nav.remove();
        }
      }
    }
    const kind=await itemKind(id);
    if(serial!==generation || itemRoute()!==id || !page.isConnected)return;
    const anime=kind==='anime';
    page.dataset.mfAnimeDetails=anime?'1':'0';
    if(!anime || type!=='Season' || !valid(rawSeriesId))return;
    const seriesId=compact(rawSeriesId);
    if(seriesId===id)return;
    page.classList.add('mf-detail-anime-season');
    const ribbon=page.querySelector('.detailPagePrimaryContainer > .detailRibbon');
    const info=ribbon?.querySelector('.infoWrapper');
    if(info){
      const crumb=create('div','mf-detail-anime-breadcrumb');
      crumb.setAttribute('aria-label','Położenie w anime');
      const parent=create('button','mf-detail-anime-parent','ANIME');
      parent.type='button';
      parent.setAttribute('aria-label','Otwórz szczegóły całego anime');
      parent.addEventListener('click',()=>openDetails(seriesId));
      const separator=create('span','mf-detail-anime-separator','›');
      separator.setAttribute('aria-hidden','true');
      // The authoritative type is <tag>Typ: ...</tag> in this season.nfo.
      // The authenticated, bounded overlay API already reads that NFO.
      const seasonType = String(nfoOverlayCache.get(id)?.format || '').trim();
      let seasonName = String(item.Name || 'Sezon');
      if (seasonType && !seasonName.toLocaleLowerCase('pl').endsWith(('('+seasonType+')').toLocaleLowerCase('pl')))
        seasonName += ' (' + seasonType + ')';
      const name=create('span','mf-detail-anime-season-title',seasonName);
      crumb.append(parent,separator,name);
      info.prepend(crumb);
    }
  }finally{mfPerfEnd243?.();}}
  function nativePlayButton(page, resume = true) {
    const candidates = resume ? ['.btnResume:not(.hide)', '.btnPlay:not(.hide)', '.btnReplay:not(.hide)'] : ['.btnPlay:not(.hide)', '.btnResume:not(.hide)', '.btnReplay:not(.hide)'];
    for (const selector of candidates) {
      const button = page.querySelector('.mainDetailButtons ' + selector);
      if (button && !button.disabled && !button.closest('.hide') && button.getClientRects().length) return button;
    }
    return null;
  }
  // v0.4.140: single, default playback path for Home resume and episode
  // clicks. No hidden shortcut proxies and no unconditional delay.
  // The exact playable ID and current hash must match before a native click.
  async function playEpisode(id) {
    if (!valid(id)) return false;
    const target = compact(id);
    const playSerial = ++playbackGeneration;
    const oldPage = activeDetailsPage();
    if (itemRoute() !== target) window.location.hash = detailsRoute(target);
    const start = Date.now();
    while (Date.now() - start < 10000 && playSerial === playbackGeneration) {
      if (itemRoute() !== target) return false;
      const page = activeDetailsPage(target);
      const button = page && nativePlayButton(page, true);
      // Jellyfin reuses SPA details DOM. Never click the previous title's
      // native play control even when it is still visible during navigation.
      const nativeId = compact(page?.querySelector('.mainDetailButtons .btnPlaystate[data-id]')?.dataset.id ||
        page?.querySelector('.mainDetailButtons .btnUserRating[data-id]')?.dataset.id || '');
      // When Jellyfin has not stamped the native item ID yet, require a
      // newly mounted page. Reused/old SPA DOM must never start the wrong item.
      if (button && (nativeId === target || (!valid(nativeId) && page !== oldPage))) {
        button.click();
        return true;
      }
      await new Promise(resolve => window.setTimeout(resolve, 60));
    }
    console.warn('[MisioFlix] Nie znaleziono gotowego przycisku odtwarzania dla właściwego tytułu.');
    return false;
  }
  // Expose the already verified native-button path to the homepage carousel.
  window.MisioFlixPlayItem = playEpisode;
  // Home still uses the native Play/Resume handoff when the details layout is off.
  if (document.currentScript?.getAttribute('data-mf-playback-only') === 'true') return;
  async function getItem(id) {
    const api = client();
    const uid = userId();
    if (!valid(id) || !api || !valid(uid)) return null;
    if (typeof api.getItem === 'function') {
      try { return await api.getItem(uid, id); }
      catch (err) { console.warn('[MisioFlix] Item details read failed', err); }
    }
    // For hosts where the legacy API client is exposed without getItem.
    const url = typeof api.getUrl === 'function' ? api.getUrl('Users/'+uid+'/Items/'+id) : '/Users/'+uid+'/Items/'+id;
    const response = await fetch(url, {headers:headers(),cache:'no-store'});
    return response.ok ? response.json() : null;
  }
  // A personal rating belongs to the authenticated user and the exact media item.
  // The backend verifies the configured library classification, regardless of MAL ID.
  const ratingOwner = () => `${serverId()}:${compact(userId())}:${token()}`;
  function ratingIsCurrent(ctx) {
    if(typeof ctx.isCurrent==='function')return ctx.isCurrent()&&ratingOwner()===ctx.owner;
    return ctx.serial===generation && ctx.page.isConnected && itemRoute()===ctx.id &&
      ratingOwner()===ctx.owner && activeDetailsPage(ctx.id)===ctx.page;
  }
  function clearPersonalRating(page) {
    page?.querySelector('.mf-detail-personal-rating')?.remove();
    if(ratingContext?.page===page)ratingContext=null;
  }
  function mountPersonalRating(page) {
    const ctx=ratingContext;
    if(!ctx||ctx.page!==page||!ratingIsCurrent(ctx))return;
    const row=page.querySelector('.detailRibbon .itemMiscInfo-primary') ||
      page.querySelector('.itemMiscInfo-primary');
    if(row&&ctx.node.parentElement!==row)row.prepend(ctx.node);
  }
  function createPersonalRating(ctx, initial) {
    const node=create('span','mediaInfoItem mf-detail-personal-rating');
    const select=create('select','mf-detail-personal-rating-select');
    select.setAttribute('aria-label','Moja ocena od 1 do 10');
    const current=Number(initial);
    let saved=Number.isFinite(current)&&current>=1&&current<=10?current:null;
    const placeholder=create('option','','★ Oceń');placeholder.value='';placeholder.disabled=true;
    select.append(placeholder);
    // Preserve a previously stored fractional score until the user explicitly chooses an integer.
    if(saved!==null&&!Number.isInteger(saved)){
      const previous=create('option','',`★ ${saved}/10`);previous.value=String(saved);previous.disabled=true;select.append(previous);
    }
    for(let i=1;i<=10;i++){
      const option=create('option','',`★ ${i}/10`);option.value=String(i);select.append(option);
    }
    select.value=saved===null?'':String(saved);
    const save=create('button','mf-detail-personal-rating-save','✓');save.type='button';
    save.title='Zapisz ocenę';save.setAttribute('aria-label','Zapisz ocenę');
    const notice=create('span','mf-detail-personal-rating-message');notice.setAttribute('role','status');notice.setAttribute('aria-live','polite');
    let pending=false;
    const feedback=(message,state='')=>{
      notice.textContent=message;
      node.setAttribute('data-rating-state',state);
      save.title=message||'Zapisz ocenę';
    };
    const canSave=()=>Number.isInteger(Number(select.value))&&Number(select.value)>=1&&Number(select.value)<=10&&Number(select.value)!==saved;
    const sync=()=>{select.disabled=pending;save.disabled=pending||!canSave();};
    ctx.applyConfirmedRating=rating=>{saved=rating;select.value=String(rating);feedback('Zapisano','saved');sync();};
    select.addEventListener('change',()=>{feedback('');sync();});
    save.addEventListener('click',async()=>{
      if(pending||!canSave()||!ratingIsCurrent(ctx))return;
      const rating=Number(select.value);
      pending=true;feedback('Zapisywanie…','pending');sync();
      try{
        const response=await fetch(API+'/item/'+encodeURIComponent(ctx.id)+'/rating',{
          method:'POST',headers:{...headers(),'Content-Type':'application/json'},
          body:JSON.stringify({rating}),cache:'no-store'
        });
        if(!response.ok)throw new Error('Rating HTTP '+response.status);
        const result=await response.json();
        if(result.rating!==rating)throw new Error('Rating not confirmed');
        if(!ratingIsCurrent(ctx))return;
        ctx.applyConfirmedRating(rating);
        if(ratingContext&&ratingContext!==ctx&&ratingContext.id===ctx.id&&ratingContext.owner===ctx.owner&&ratingIsCurrent(ratingContext)){
          ratingContext.applyConfirmedRating?.(rating);
        }
        globalThis.window?.dispatchEvent?.(new CustomEvent('misioflix-personal-rating-changed',{detail:{id:ctx.id,rating}}));
      }catch(error){
        if(ratingIsCurrent(ctx))feedback('Nie zapisano. Spróbuj ponownie.','error');
      }finally{pending=false;if(ratingIsCurrent(ctx))sync();}
    });
    node.append(select,save,notice);sync();return node;
  }
  async function preparePersonalRating(page,item,id,serial) {
    if(!['Movie','Series','Season','Episode'].includes(item?.Type))return;
    const ctx={page,id,serial,owner:ratingOwner(),node:null};
    if(ratingContext?.page===page&&ratingContext.id===id&&ratingIsCurrent(ratingContext)){
      mountPersonalRating(page);return;
    }
    let target;
    try {
      const response=await fetch(API+'/item/'+encodeURIComponent(id)+'/rating',{headers:headers(),cache:'no-store'});
      if(!response.ok)return;
      target=await response.json();
    } catch {return;}
    // Fail closed on unknown eligibility or a stale account/SPA page.
    if(target?.eligible!==true||!ratingIsCurrent(ctx))return;
    if(ratingContext?.page===page&&ratingContext.id===id&&ratingIsCurrent(ratingContext))return;
    clearPersonalRating(page);
    ctx.node=createPersonalRating(ctx,target.rating);
    ratingContext=ctx;mountPersonalRating(page);
  }
  // Share the exact same rating control, save endpoint and cache event.
  window.MisioFlixMountPopupRating=async(host,id,alive)=>{
    const ctx={id:compact(id),owner:ratingOwner(),isCurrent:()=>host.isConnected&&alive()};
    if(!ratingIsCurrent(ctx))return;
    try{
      const response=await fetch(API+'/item/'+encodeURIComponent(ctx.id)+'/rating',{headers:headers(),cache:'no-store'});
      if(!response.ok)return;
      const target=await response.json();
      if(target?.eligible!==true||!ratingIsCurrent(ctx))return;
      host.append(create('span','mf-home-card-info-quick-label','Moja ocena'),createPersonalRating(ctx,target.rating));
    }catch{/* Unavailable or unauthorized rating is not editable. */}
  };
  // v0.4.98: BoxSet poster preview is display-only. It does not upload an
  // image, modify a BoxSet or move any Jellyfin-owned DOM node.
  async function showCollectionDetailPreview(page,item,id,serial){
    if(String(item?.Type)!=='BoxSet' || item?.ImageTags?.Primary || item?.PrimaryImageTag)return;
    const uid=userId(),activeToken=token(),ownerServer=serverId();
    if(!valid(uid)||!activeToken || !valid(id))return;
    const current=()=>serial===generation&&itemRoute()===id&&page.isConnected&&compact(userId())===compact(uid)&&token()===activeToken&&serverId()===ownerServer;
    const container=page.querySelector('.detailPagePrimaryContainer > .detailImageContainer');
    const host=container?.querySelector('.cardImageContainer')||container;
    if(!host || host.querySelector(':scope > .mf-detail-collection-preview'))return;
    const query=new URLSearchParams({ParentId:id,Recursive:'false',StartIndex:'0',Limit:'32',
      EnableImages:'true',ImageTypeLimit:'1',EnableUserData:'false'});
    const api=client();
    const relative='Users/'+compact(uid)+'/Items?'+query;
    const url=typeof api?.getUrl==='function'?api.getUrl(relative):'/'+relative;
    const controller=new AbortController();
    const timeout=window.setTimeout(()=>controller.abort(),15000);
    try{
      const response=await fetch(url,{headers:headers(),signal:controller.signal});
      if(!response.ok)return;
      const data=await response.json();
      if(!current())return;
      const ids=(Array.isArray(data.Items)?data.Items:[])
        .filter(row=>valid(row?.Id)&&row?.ImageTags?.Primary)
        .slice(0,4).map(row=>compact(row.Id));
      if(!ids.length)return;
      const poster=create('div','mf-detail-collection-preview');
      poster.setAttribute('aria-hidden','true');
      ids.forEach(childId=>{
        const img=create('img');
        img.loading='lazy';img.decoding='async';img.alt='';
        const assign=bounds=>{if(!current())return;const height=window.MisioFlixDiagnostics?.nativePosterSize?.(bounds,window.devicePixelRatio,'height',480)??480;img.src='/Items/'+encodeURIComponent(childId)+'/Images/Primary?maxHeight='+height+'&quality=82';};
        img.addEventListener('error',()=>{
          img.remove();
          if(!poster.childElementCount){
            poster.remove();host.classList.remove('mf-detail-collection-preview-host');
          }else poster.dataset.count=String(poster.childElementCount);
        },{once:true});
        poster.append(img);
        if(!window.MisioFlixDiagnostics?.deferNativePoster?.(window,img,assign,current))assign();
      });
      poster.dataset.count=String(poster.childElementCount);
      host.classList.add('mf-detail-collection-preview-host');
      host.append(poster);
    }catch{
      // Native placeholder remains on network or authorization failures.
    }finally{window.clearTimeout(timeout);}
  }
  async function firstEpisode(seriesId, seasonId = '') {
    const uid = userId();
    if (!valid(uid) || !valid(seriesId) || !token()) return null;
    const query = new URLSearchParams({UserId:compact(uid),IsMissing:'false',EnableUserData:'true',StartIndex:'0',Limit:'120'});
    if (valid(seasonId)) query.set('SeasonId', compact(seasonId));
    const relative = 'Shows/'+compact(seriesId)+'/Episodes?'+query.toString();
    const api = client();
    const url = typeof api?.getUrl === 'function' ? api.getUrl(relative) : '/'+relative;
    const response = await fetch(url,{headers:headers(),cache:'no-store'});
    if (!response.ok) return null;
    const data = await response.json();
    const options = (Array.isArray(data.Items)?data.Items:[]).filter(e => valid(e.Id) && Number(e.IndexNumber)>0);
    options.sort((a,b) => (Number(a.ParentIndexNumber || 0) || 999)-(Number(b.ParentIndexNumber || 0) || 999) || Number(a.IndexNumber)-Number(b.IndexNumber));
    return options[0] || null;
  }
  async function recentEpisode(seriesId, seasonNumber = null) {
    if (!valid(seriesId) || !token()) return null;
    const response = await fetch(API+'/resume?includeRemoved=true',{headers:headers(),cache:'no-store'});
    if (!response.ok) return null;
    const data = await response.json();
    const entries = [...(Array.isArray(data.items)?data.items:[]), ...(Array.isArray(data.hidden)?data.hidden:[])];
    const matching = entries.filter(e => compact(e.catalog_id)===compact(seriesId) && e.resume_type==='Episode' && valid(e.id) &&
      (seasonNumber===null || Number(e.season)===Number(seasonNumber)));
    matching.sort((a,b) => (a.next_up?1:0)-(b.next_up?1:0));
    return matching[0] || null;
  }
  // 172: keep the actual, visible native action inside its own itemscontainer.
  // No hidden bridge or synthetic click after the user gesture. The event
  // bubbles to Jellyfin just as it does from a Home resume tile.
  function quickNativeReady(node) {
    const ctor=window.customElements?.get('emby-itemscontainer');
    return Boolean(node && ((ctor && node instanceof ctor) ||
      (typeof node.attachedCallback==='function' && typeof node.detachedCallback==='function')));
  }
  function quickNativeElement(tag,name) {
    let node;
    try {
      const wrapper=create('div');wrapper.innerHTML=`<${tag} is="${name}"></${tag}>`;
      node=wrapper.firstElementChild;
    } catch {}
    if(name==='emby-itemscontainer'&&quickNativeReady(node))return node;
    for(const options of [name,{is:name}]) {
      try {
        const candidate=document.createElement(tag,options);
        if(name==='emby-itemscontainer'&&quickNativeReady(candidate))return candidate;
        if(!node)node=candidate;
      } catch {}
    }
    return node||create(tag);
  }
  function quickWarning(text) {
    const warning=create('div','mf-home-play-warning',text);
    warning.setAttribute('role','status');document.body.append(warning);
    window.setTimeout(()=>warning.remove(),6000);
  }
  let quickPlayUntil=0;
  function setQuickCard(rail, {id, label, subtitle, image, active, progress, positionTicks}, serial, mode) {
    if (serial !== generation || !rail.isConnected) return;
    const slot = rail.querySelector('.mf-detail-quick-slot');
    if (!slot) return;
    const episode=mode==='episode';
    const card=episode?quickNativeElement('button','paper-icon-button-light'):create('button');
    card.className='mf-detail-quick-card';
    card.type='button';
    let container=null, nativeCard=null;
    if(episode){
      container=quickNativeElement('div','emby-itemscontainer');
      container.setAttribute('is','emby-itemscontainer');
      container.className='mf-detail-quick-native-container mf-native-play-container';
      nativeCard=create('div','card mf-native-play-card mf-detail-quick-native-card');
      card.setAttribute('is','paper-icon-button-light');
      card.classList.add('itemAction','cardOverlayButton','cardOverlayFab-primary','paper-icon-button-light');
      card.setAttribute('data-action','resume');
      nativeCard.append(card);container.append(nativeCard);
    }
    card.setAttribute('aria-label', label+(subtitle?' — '+subtitle:''));
    const route=itemRoute(),renderUser=compact(userId()),renderServer=serverId(),renderToken=token();
    if (image && valid(id)) {
      const picture=create('img','mf-detail-quick-thumb');
      picture.alt='';picture.loading='lazy';picture.decoding='async';
      const current=()=>serial===generation&&itemRoute()===route&&compact(userId())===renderUser&&serverId()===renderServer&&token()===renderToken&&!!renderToken&&card.isConnected;
      const assign=bounds=>{const width=window.MisioFlixDiagnostics?.nativePosterSize?.(bounds,window.devicePixelRatio,'width',360)??360;picture.src=`/Items/${compact(id)}/Images/Primary?maxWidth=${width}&quality=78`;};
      picture.addEventListener('error',()=>{picture.remove();card.classList.add('mf-detail-quick-no-thumb');},{once:true});
      card.appendChild(picture);
      if(!window.MisioFlixDiagnostics?.deferNativePoster?.(window,picture,assign,current))assign();
    }
    const body=create('span','mf-detail-quick-text');
    body.append(create('span','mf-detail-quick-label',label),create('span','mf-detail-quick-subtitle',subtitle||''));
    if (progress>0) {
      const bar=create('span','mf-detail-quick-progress');
      const fill=create('span','mf-detail-quick-progress-fill');
      fill.style.width=Math.max(0,Math.min(100,Number(progress)))+'%';
      bar.append(fill);body.append(bar);
    }
    const play=globalThis.MisioFlixMarks.playGlyph(create,{cls:'mf-detail-quick-icon',text:'▶'});
    card.append(body,play);
    card.addEventListener('click',event=>{
      const stop=()=>{event.preventDefault();event.stopImmediatePropagation();};
      const page=activeDetailsPage(itemRoute());
      // A token can refresh or a page can survive a temporary route change.
      // Validate the actual active page and account, not an old generation.
      if(!card.isConnected||itemRoute()!==route||!page||rail.closest('#itemDetailPage')!==page||
        !token()||!valid(renderUser)||compact(userId())!==renderUser){
        stop();quickWarning('Widok lub konto uległo zmianie. Otwórz ponownie szczegóły.');return;
      }
      const server=serverId();
      if(valid(renderServer)&&valid(server)&&server!==renderServer){
        stop();quickWarning('Zmieniono serwer Jellyfin. Otwórz ponownie szczegóły.');return;
      }
      if(!episode){
        stop();const button=nativePlayButton(activeDetailsPage(itemRoute()),active);
        if(button)button.click();else quickWarning('Nie znaleziono natywnego przycisku Odtwórz.');
        return;
      }
      if(!valid(id)){stop();quickWarning('Nie znaleziono identyfikatora odcinka.');return;}
      if(Date.now()<quickPlayUntil){stop();return;}
      const ticks=active&&Number.isSafeInteger(Number(positionTicks))&&Number(positionTicks)>0?Number(positionTicks):0;
      const targetServer=valid(server)?server:renderServer;
      quickPlayUntil=Date.now()+1800;
      if(valid(targetServer)&&quickNativeReady(container)){
        for(const [name,value] of Object.entries({'data-id':compact(id),'data-serverid':compact(targetServer),
          'data-type':'Episode','data-mediatype':'Video','data-isfolder':'false','data-context':'home'}))
          nativeCard.setAttribute(name,value);
        if(ticks>0)nativeCard.setAttribute('data-positionticks',String(ticks));
        else nativeCard.removeAttribute('data-positionticks');
        // DO NOT cancel the event: the genuine native container owns playback.
        return;
      }
      // Only when no direct native handler can be addressed, use the known
      // 170 path. Never send a second playback action after native dispatch.
      stop();
      void playEpisode(id).then(ok=>{if(!ok)quickWarning('Nie udało się uruchomić odcinka.');})
        .catch(()=>quickWarning('Nie udało się uruchomić odcinka.'));
    });
    // Stamp the identity before mounting as well, for native components which
    // inspect their cards in connectedCallback.
    if(episode){
      if(valid(id)&&valid(renderServer)){
        for(const [name,value] of Object.entries({'data-id':compact(id),'data-serverid':compact(renderServer),
          'data-type':'Episode','data-mediatype':'Video','data-isfolder':'false','data-context':'home'}))
          nativeCard.setAttribute(name,value);
        if(active&&Number.isSafeInteger(Number(positionTicks))&&Number(positionTicks)>0)
          nativeCard.setAttribute('data-positionticks',String(positionTicks));
      }
      slot.replaceChildren(container);
    }else slot.replaceChildren(card);
  }
  let quickRequest=0;
  async function loadQuick(page, itemId, rail, serial) {const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('details.loadQuick');try{
    const requestId=++quickRequest;
    const slot=rail.querySelector('.mf-detail-quick-slot');
    if (!slot || serial!==generation) return;
    const owner=compact(userId()),ownerToken=token(),ownerServer=serverId();
    const current=()=>requestId===quickRequest&&serial===generation&&rail.isConnected&&itemRoute()===compact(itemId)&&
      compact(userId())===owner&&token()===ownerToken&&serverId()===ownerServer;
    slot.replaceChildren(create('span','mf-detail-loading','Wczytywanie odcinka…'));
    let item;
    try { item=await getItem(itemId); }
    catch (error) { console.warn('[MisioFlix] Detail metadata unavailable',error); }
    if (!current()) return;
    const type=String(item?.Type||'');
    page.dataset.mfDetailType = type;
    void syncAnimeDetailsControls(page,item,itemId,serial);
    void preparePersonalRating(page,item,itemId,serial);
    if (type && !['Movie','Episode','Series','Season'].includes(type)) {
      restoreLayout(page);
      // A collection is otherwise untouched except for its title and a
      // read-only visual preview if Jellyfin has no native Primary image.
      if (type==='BoxSet'){
        page.classList.add('mf-detail-collection-title-small');
        void showCollectionDetailPreview(page,item,itemId,serial);
      }
      return;
    }
    if (type==='Movie' || type==='Episode') {
      const ticks=Number(item?.UserData?.PlaybackPositionTicks)||0;
      setQuickCard(rail,{id:itemId,label:ticks>0?'Wznów oglądanie':'Odtwórz',subtitle: type==='Episode' ? `S${item.ParentIndexNumber||'?'}:E${item.IndexNumber||'?'}` : 'Film',active:ticks>0},serial,'native');
      return;
    }
    if (type!=='Series' && type!=='Season') {slot.replaceChildren();return;}
    const seriesId=type==='Series'?itemId:compact(item?.SeriesId);
    if (!valid(seriesId)) {slot.replaceChildren();return;}
    const seasonNo=type==='Season'?item?.IndexNumber:null;
    try {
      // Imported MAL progress is not a native Jellyfin resume point. Ask the
      // authenticated history API before using native NextUp or first episode.
      const response=await fetch(API+'/local-watch?ids='+encodeURIComponent(compact(itemId)),{headers:headers(),cache:'no-store'});
      if(response.ok){
        const rows=await response.json();
        const status=Array.isArray(rows)?rows.find(x=>compact(x.id)===compact(itemId)):null;
        if(!current())return;
        if(valid(status?.nextItem)){
          const next=await getItem(status.nextItem);
          if(!current())return;
          if(next?.Type==='Episode'&&compact(next.SeriesId)===compact(seriesId)&&(type!=='Season'||compact(next.SeasonId)===compact(itemId))){
            const ticks=Math.max(0,Number(status.nextPosition)||0);
            setQuickCard(rail,{id:next.Id,label:'Kontynuuj oglądanie',subtitle:`S${next.ParentIndexNumber??'?'}:E${next.IndexNumber??'?'}`,active:ticks>0,progress:ticks>0&&Number(next.RunTimeTicks)>0?Math.min(99.9,100*ticks/Number(next.RunTimeTicks)):0,positionTicks:ticks,image:true},serial,'episode');
            page.classList.add('mf-detail-has-quick-episode');return;
          }
        }
      }
    } catch(error) {console.warn('[MisioFlix] History next episode unavailable',error);}
    if(!current())return;
    try {
      const recent=await recentEpisode(seriesId,seasonNo);
      if (!current())return;
      if (recent) {
        const text=recent.season!=null&&recent.episode!=null ? `S${recent.season}:E${recent.episode}` : 'Odcinek';
        const continuing=!recent.next_up && Number(recent.position_ticks)>0;
        setQuickCard(rail,{id:recent.id,label:continuing?'Kontynuuj oglądanie':'Oglądaj następny odcinek',subtitle:text,active:continuing,progress:continuing?recent.progress_percent:0,positionTicks:continuing?recent.position_ticks:0,image:true},serial,'episode');
        page.classList.add('mf-detail-has-quick-episode');
        return;
      }
    } catch(error) {console.warn('[MisioFlix] Could not load current episode',error);}
    try {
      const first=await firstEpisode(seriesId,type==='Season'?itemId:'');
      if (!current())return;
      if (first) {
        const subtitle=`S${first.ParentIndexNumber??'?'}:E${first.IndexNumber??'?'}`;
        setQuickCard(rail,{id:first.Id,label:'Oglądaj pierwszy odcinek',subtitle,image:true,active:false},serial,'episode');
        page.classList.add('mf-detail-has-quick-episode');
        return;
      }
    } catch(error) {console.warn('[MisioFlix] Could not load first episode',error);}
    slot.replaceChildren();
  }finally{mfPerfEnd243?.();}}

  // The primary details and the native sections have independent heights.
  // A single CSS grid row cannot keep the left rail immediately below the
  // poster while the right column contains arbitrarily tall seasons/episodes.
  // Anchor ONLY our own rail to the image's actual measured bottom; leave
  // Jellyfin-owned nodes in their original DOM positions for the native editor.
  function positionPosterRail(page) {
    if (!page?.isConnected || !page.classList.contains('mf-detail-compact')) return;
    const wrapper=page.querySelector('.detailPageWrapperContainer.mf-detail-grid');
    const image=page.querySelector('.detailPagePrimaryContainer > .detailImageContainer');
    const rail=page.querySelector('.detailPagePrimaryContainer > .mf-detail-poster-rail');
    if (!wrapper || !image || !rail) return;
    if (window.matchMedia?.('(max-width:850px)').matches) {
      wrapper.classList.remove('mf-detail-rail-anchored');
      for (const name of ['--mf-rail-x','--mf-rail-y','--mf-rail-width','--mf-rail-min-height'])
        wrapper.style.removeProperty(name);
      return;
    }
    const frame=wrapper.getBoundingClientRect();
    const poster=image.getBoundingClientRect();
    if (poster.width < 40 || poster.height < 40) return;
    const x=poster.left-frame.left;
    const y=poster.bottom-frame.top+14;
    // Anchor under the real poster, including asymmetric art and window zoom.
    wrapper.style.setProperty('--mf-rail-x',x.toFixed(2)+'px');
    wrapper.style.setProperty('--mf-rail-y',y.toFixed(2)+'px');
    wrapper.style.setProperty('--mf-rail-width',poster.width.toFixed(2)+'px');
    wrapper.classList.add('mf-detail-rail-anchored');
    // The rail is out of flow on desktop. Reserve enough vertical space if
    // a film has no collections/similar, or if the MAL/Simkl editor expands.
    const railHeight=rail.getBoundingClientRect().height;
    wrapper.style.setProperty('--mf-rail-min-height',Math.ceil(y+railHeight+24)+'px');
  }
  function queueRailPosition(page) {
    if (railFrame || !page) return;
    railFrame=window.requestAnimationFrame(()=>{
      railFrame=0;
      if (page.isConnected) positionPosterRail(page);
    });
  }
  function watchPosterRail(page) {
    const image=page.querySelector('.detailPagePrimaryContainer > .detailImageContainer');
    const rail=page.querySelector('.detailPagePrimaryContainer > .mf-detail-poster-rail');
    if (!image || !rail) return;
    if (trackedRailPage===page && trackedRailImage===image && trackedRailElement===rail) return;
    railResizeObserver?.disconnect();railResizeObserver=null;
    trackedRailPage=page;trackedRailImage=image;trackedRailElement=rail;
    if (typeof ResizeObserver==='function') {
      railResizeObserver=new ResizeObserver(entries=>{const end=globalThis.window?.MisioFlixDiagnosticSession?.observerStart?.('details.ResizeObserver.3',entries);try{queueRailPosition(page);}finally{end?.();}});
      railResizeObserver.observe(image);
      railResizeObserver.observe(rail);
    }
  }
  function stopPosterRail(page) {
    if (trackedRailPage===page) {
      railResizeObserver?.disconnect();railResizeObserver=null;
      trackedRailPage=null;trackedRailImage=null;trackedRailElement=null;
      if (railFrame) {window.cancelAnimationFrame(railFrame);railFrame=0;}
    }
    const wrapper=page?.querySelector('.detailPageWrapperContainer.mf-detail-grid');
    if (wrapper) {
      wrapper.classList.remove('mf-detail-rail-anchored');
      for (const name of ['--mf-rail-x','--mf-rail-y','--mf-rail-width','--mf-rail-min-height'])
        wrapper.style.removeProperty(name);
    }
  }

  // v0.4.67: NEVER reparent a Jellyfin-owned node. Its older webcomponents
  // run attachedCallback/detachedCallback when an existing subtree is moved,
  // including a broken addScrollEventListener callback in Jellyfin 12.4.
  // Keep image, ribbon, content, seasons and cast in their ORIGINAL parents;
  // CSS grid lays them out without triggering any legacy component lifecycle.
  function restoreLayout(page){
    if(!page) return;
    stopPosterRail(page);
    clearPersonalRating(page);
    page.querySelector('.mf-detail-back')?.remove();
    page.querySelector('.mf-detail-poster-rail')?.remove();
    page.querySelector('.mf-detail-cast-button')?.remove();
    page.querySelector('.mf-detail-cast-panel')?.remove();
    for(const collage of page.querySelectorAll('.mf-detail-collection-preview')){
      collage.parentElement?.classList.remove('mf-detail-collection-preview-host');
      collage.remove();
    }
    clearAnimeSeasonControls(page);
    const wrapper=page.querySelector('.detailPageWrapperContainer');
    wrapper?.classList.remove('mf-detail-grid');
    page.querySelector('.detailPageSecondaryContainer')?.classList.remove('mf-detail-series-sections');
    page.classList.remove('mf-detail-compact','mf-detail-has-quick-episode','mf-detail-cast-expanded','mf-detail-collection-title-small');
    page.removeAttribute('data-mf-detail-type');
    page.removeAttribute('data-mf-anime-details');
    page.removeAttribute('data-mf-detail-series-id');
    page.removeAttribute('data-mf-detail-season-id');
    page.removeAttribute('data-mf-detail-id');
  }
  function ensureLayout(page) {
    const wrapper=page.querySelector('.detailPageWrapperContainer');
    const container=page.querySelector('.detailPagePrimaryContainer');
    const secondary=page.querySelector('.detailPageSecondaryContainer');
    if (!wrapper || !container || !secondary || !wrapper.contains(secondary)) return null;
    // Same native nodes as the approved compact layout. We only add our own
    // small rail/controls and CSS classes; no appendChild of Jellyfin nodes.
    const image=container.querySelector(':scope > .detailImageContainer');
    const ribbon=container.querySelector(':scope > .detailRibbon');
    const main=container.querySelector(':scope > .detailPagePrimaryContent');
    if (!image || !ribbon || !main) return null;
    let rail=container.querySelector(':scope > .mf-detail-poster-rail');
    if (!rail) {
      rail=create('aside','mf-detail-poster-rail');
      const quick=create('div','mf-detail-quick-slot');
      quick.setAttribute('aria-label','Oglądaj lub kontynuuj');
      rail.append(quick);
      container.append(rail);
    }
    // The secondary container holds the original seasons/episodes/cast. MAL
    // and Simkl already use .mf-detail-series-sections to discover them.
    secondary.classList.add('mf-detail-series-sections');
    wrapper.classList.add('mf-detail-grid');
    const meta=main.querySelector('.itemDetailsGroup');
    if (meta && !main.querySelector('.mf-detail-cast-button')) {
      const castButton=create('button','mf-detail-cast-button','Obsada');
      castButton.type='button';
      castButton.setAttribute('aria-expanded','false');
      const castPanel=create('section','mf-detail-cast-panel');
      castPanel.hidden=true;
      castButton.addEventListener('click',()=>{
        const expand=!page.classList.contains('mf-detail-cast-expanded');
        page.classList.toggle('mf-detail-cast-expanded',expand);
        castPanel.hidden=!expand;
        castButton.setAttribute('aria-expanded',String(expand));
      });
      meta.after(castButton,castPanel);
    }
    page.classList.add('mf-detail-compact');
    return wrapper;
  }
  // Jellyfin leaves #castCollapsible/.hide in the DOM even when no people exist.
  // Keep the button hidden until the existing native cast cards become available.
  function syncCastButton(page) {
    const button=page.querySelector('.mf-detail-cast-button');
    const panel=page.querySelector('.mf-detail-cast-panel');
    if(!button || !panel) return;
    const sections=['#castCollapsible','#guestCastCollapsible']
      .map(selector=>page.querySelector(selector)).filter(Boolean);
    const available=sections.some(section =>
      !section.classList.contains('hide') &&
      !!section.querySelector('.itemsContainer .card, .itemsContainer .cardBox, .itemsContainer [data-id]'));
    button.hidden=!available;
    if(!available){
      page.classList.remove('mf-detail-cast-expanded');
      panel.hidden=true;
      button.setAttribute('aria-expanded','false');
    }
  }
  function clampSimilar(page){
    const list=page.querySelector('#similarCollapsible .similarContent');
    if (!list) return;
    for (const [index,card] of [...list.children].entries()) {
      card.classList.toggle('mf-detail-similar-extra',index>=5);
      if(index>=5)card.setAttribute('aria-hidden','true');
      else card.removeAttribute('aria-hidden');
    }
  }
  let viewingHistoryRequest=0,viewingHistoryTimer=0;
  function viewingDate(value){if(!value)return 'Brak zapisanej daty';const date=new Date(value);return Number.isFinite(date.getTime())?date.toLocaleString('pl-PL'):'Brak zapisanej daty';}
  function viewingStatus(summary){return summary.state==='watched'?'Ukończono':summary.state==='started'?(summary.count>0?'Ponowne oglądanie':'Oglądane'):'Nierozpoczęte';}
  async function loadViewingHistory(page,id,serial){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('details.loadViewingHistory');try{
    const requestId=++viewingHistoryRequest,who=ratingOwner(),rail=page?.querySelector('.mf-detail-poster-rail');
    if(!rail||!valid(id)||!token())return;
    const alive=()=>requestId===viewingHistoryRequest&&serial===generation&&page.isConnected&&rail.isConnected&&itemRoute()===id&&ratingOwner()===who;
    const expandedAtRequest=rail.querySelector('.mf-viewing-history')?.open===true;
    const abort=new AbortController(),timeout=window.setTimeout(()=>abort.abort(),20000);
    try{
      const answer=await fetch(API+'/viewing-history/'+encodeURIComponent(id)+'?summaryOnly='+String(!expandedAtRequest),{headers:headers(),cache:'no-store',signal:abort.signal});
      if(!answer.ok||!alive())return;const payload=await answer.json();if(!alive())return;
      const history=payload?.history;const previous=rail.querySelector('.mf-viewing-history');
      if(!history?.summary?.localActivity||!Array.isArray(history.rounds)){previous?.remove();return;}
      // Preserve the expanded round when the local progress changes.
      const expanded=previous?.open===true,openRounds=new Set([...previous?.querySelectorAll('details[open][data-round]')||[]].map(n=>n.dataset.round));
      const panel=create('details','mf-viewing-history');panel.open=expanded;
      const s=history.summary;
      const head=create('summary','mf-viewing-history-head','Moja historia oglądania');
      const compactSummary=create('span','mf-viewing-history-mini',`Pełne obejrzenia: ${s.count} · Runda ${s.round}`);
      head.append(compactSummary,create('span','mf-viewing-history-mini',`${viewingStatus(s)} · ${s.watched}/${s.total}`));
      const bar=create('progress','mf-viewing-history-bar');bar.max=Math.max(1,Number(s.total)||1);bar.value=Math.max(0,Number(s.watched)||0);bar.setAttribute('aria-label','Postęp aktualnej rundy');head.append(bar);panel.append(head);
      if(!expandedAtRequest){
        panel.addEventListener('toggle',()=>{if(panel.open&&panel.isConnected)void loadViewingHistory(page,id,serial);});
        panel.append(create('p','mf-viewing-history-note','Wczytywanie szczegółów po rozwinięciu…'));
        if(previous)previous.replaceWith(panel);else rail.append(panel);
        if(expanded)void loadViewingHistory(page,id,serial);
        return;
      }
      const dates=history.rounds.map(r=>r.completed).filter(Boolean).sort();
      if(dates.length)panel.append(create('p','mf-viewing-history-note','Pierwsze zapisane ukończenie: '+viewingDate(dates[0])),create('p','mf-viewing-history-note','Ostatnie zapisane ukończenie: '+viewingDate(dates.at(-1))));
      const info=create('p','mf-viewing-history-note','Historia zapisanych rund. Daty bez dowodu rzeczywistego oglądania pozostają nieznane.');
      panel.append(info);
      if(history.incompleteHistory)panel.append(create('p','mf-viewing-history-note','Starsze lub zaimportowane ukończenia mogą nie mieć szczegółowej historii.'));
      for(const row of history.rounds){
        const detail=create('details','mf-viewing-round');detail.dataset.round=String(row.number);detail.open=openRounds.has(detail.dataset.round);
        const label=create('summary','',`Runda ${row.number} · ${row.watched}/${row.total}`);detail.append(label);
        detail.append(create('div','mf-viewing-history-note','Rozpoczęcie: '+viewingDate(row.started)),create('div','mf-viewing-history-note','Ukończenie: '+viewingDate(row.completed)));
        const episodes=create('div','mf-viewing-episodes');
        for(const ep of row.episodes||[]){
          const title=page.dataset.mfDetailType==='Movie'?'Film':`${ep.seasonNumber==null?'':`S${ep.seasonNumber}:`}E${ep.number||'?'}`;
          const line=create('div','mf-viewing-episode');line.dataset.state=ep.state;
          const state=ep.state==='watched'?(ep.inferred?'Zaliczone regułą finału':'Obejrzany'):ep.state==='started'?'W trakcie':'Nieobejrzany';
          line.append(create('strong','',title+' · '+state));
          if(ep.started)line.append(create('span','',`Start: ${viewingDate(ep.started)}`));
          if(ep.completed)line.append(create('span','',`Ukończono: ${viewingDate(ep.completed)}`));
          episodes.append(line);
        }
        detail.append(episodes);panel.append(detail);
      }
      if(previous)previous.replaceWith(panel);else rail.append(panel);
    }catch{/* Historical report unavailable: never change playback or the native page. */}
    finally{window.clearTimeout(timeout);}
  }finally{mfPerfEnd243?.();}}
  function refreshViewingHistory(){
    window.clearTimeout(viewingHistoryTimer);
    viewingHistoryTimer=window.setTimeout(()=>{if(window.MisioFlixPlayerActive?.())return;if(lastPage?.isConnected&&itemRoute()===lastItem)void loadViewingHistory(lastPage,lastItem,generation);},350);
  }
  function update() {const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('details.update');try{
    // Do not move React/Jellyfin-owned detail nodes while its native editor
    // asynchronously creates and owns a modal dialog.
    if(nativeEditSuspended) return;
    if(window.MisioFlixPlayerActive?.())return;
    const id=itemRoute();
    const page=id?activeDetailsPage(id):null;
    if(lastPage && (!id || (page && lastPage!==page))){
      restoreLayout(lastPage);
      lastPage=null;lastItem='';generation++;
    }
    if (!id || !page) return;
    const grid=ensureLayout(page);
    if (!grid) return;
    watchPosterRail(page);
    positionPosterRail(page);
    ensureBackButton(page);
    clampSimilar(page);
    syncCastButton(page);
    const owner=ratingOwner();
    if (id===lastItem && page===lastPage && owner===lastDetailsOwner) {mountPersonalRating(page);return;}
    clearPersonalRating(page);
    if(owner!==lastDetailsOwner)nfoOverlayCache.clear();
    lastItem=id;lastPage=page;lastDetailsOwner=owner;
    const serial=++generation;
    void itemKind(id);
    page.dataset.mfDetailId=id;
    page.classList.remove('mf-detail-has-quick-episode');
    page.removeAttribute('data-mf-anime-details');
    page.removeAttribute('data-mf-detail-series-id');
    page.removeAttribute('data-mf-detail-season-id');
    clearAnimeSeasonControls(page);
    page.querySelector('.mf-detail-quick-slot')?.replaceChildren();
    page.querySelector('.mf-viewing-history')?.remove();
    void loadViewingHistory(page,id,serial);
    const panel=page.querySelector('.mf-detail-cast-panel');
    if(panel)panel.hidden=true;
    page.classList.remove('mf-detail-cast-expanded');
    page.querySelector('.mf-detail-cast-button')?.setAttribute('aria-expanded','false');
    void loadQuick(page,id,grid.querySelector('.mf-detail-poster-rail'),serial);
  }finally{mfPerfEnd243?.();}}
  // v0.4.67: the native editor must open WITHOUT a second disconnection
  // of Jellyfin's own DOM. Nothing to restore: the layout is now CSS-only.
  // Only temporarily suspend our observers while the dialog is in use.
  function nativeMetadataDialogVisible() {
    return [...document.querySelectorAll('.editItemMetadataForm')]
      .some(form => form.isConnected && form.getClientRects().length > 0);
  }
  function nativeMetadataDialogExists() {
    return !!document.querySelector('.editItemMetadataForm');
  }
  function finishNativeMetadataEdit() {
    if(!nativeEditSuspended)return;
    nativeEditSuspended=false;
    nativeEditObserver?.disconnect?.();nativeEditObserver=null;
    nativeEditDialogSeen=false;nativeEditItem='';
    schedule();
  }
  function isNativeEditMetadataMenuItem(target) {
    if (!target || typeof target.closest !== 'function') return false;
    const item=target.closest('.actionSheetMenuItem, [role="menuitem"], .MuiMenuItem-root');
    if (!item || !item.getClientRects().length) return false;
    const command=item.getAttribute?.('data-id') || item.dataset?.id || '';
    if (command) return command === 'edit';
    const label=String(item.textContent || '').replace(/\s+/g,' ').trim();
    return /^(?:edytuj metadane|edit metadata)$/i.test(label);
  }
  function recoverNativeMetadataEdit(event) {
    const id=itemRoute();
    if(!id || nativeEditSuspended || !isNativeEditMetadataMenuItem(event.target))return;
    nativeEditSuspended=true;
    nativeEditItem=id;
    nativeEditDialogSeen=nativeMetadataDialogVisible();
    const initialHash=window.location.hash;
    nativeEditObserver=new MutationObserver(records=>{const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.observerStart?.('details.MutationObserver.1',records);try{
      if(!nativeEditSuspended)return;
      if(itemRoute()!==nativeEditItem){finishNativeMetadataEdit();return;}
      if(nativeMetadataDialogVisible())nativeEditDialogSeen=true;
      if(nativeEditDialogSeen && !nativeMetadataDialogExists())finishNativeMetadataEdit();
    }finally{mfPerfEnd243?.();}});
    nativeEditObserver.observe(document.body,{childList:true,subtree:true});
    window.setTimeout(()=>{
      if(!nativeEditSuspended)return;
      if(window.location.hash!==initialHash || itemRoute()!==id){finishNativeMetadataEdit();return;}
      if(nativeMetadataDialogVisible()){nativeEditDialogSeen=true;return;}
      console.warn('[MisioFlix] Native per-title metadata editor has not opened. Check the first Jellyfin error in DevTools Console.');
      finishNativeMetadataEdit();
    },8000);
  }
  const detailScheduleStats={skipped:0,scheduled:0};
  window.MisioFlixDetailScheduleStats=()=>({...detailScheduleStats});
  function schedule() {
    if(timer) return;
    // Outside a details route only a previously mounted layout needs cleanup.
    if(!lastPage&&!itemRoute()){detailScheduleStats.skipped++;return;}
    detailScheduleStats.scheduled++;
    timer=window.setTimeout(()=>{timer=0;update();},160);
  }
  // Rating offers are produced by actual server playback completion, never
  // inferred from a details route or Jellyfin's Played flag on the client.
  let offerDialog=null,offerTimer=0,offerSerial=0,offerBusy=false,offerCheckAt=0,offerLastOwner='',offerRetryBudget=0;
  const offerRoute=()=>String(window.location.hash||'');
  const offerPlayerRoute=()=>/^#\/(?:video|playback|player)(?:[?/]|$)/i.test(offerRoute());
  function offerPlayerVisible(){
    if(offerPlayerRoute())return true;
    return [...document.querySelectorAll('video')].some(v=>!v.ended&&v.getClientRects().length>0&&!v.closest('.hide,[hidden]'));
  }
  function offerSafePage(){
    return /^#\/(?:home|details|list|mixed|movies|tv|search|favorites|itemdetails|library)(?:[?/]|$)/i.test(offerRoute())&&
      !document.hidden&&!offerPlayerVisible()&&valid(userId())&&Boolean(token());
  }
  function offerOtherDialog(){
    return [...document.querySelectorAll('dialog[open],.mf-home-search-overlay,.mf-home-card-info-overlay,.dialog,[role="dialog"]')]
      .some(d=>d!==offerDialog&&d.getClientRects().length>0&&!d.closest('.hide,[hidden]'));
  }
  function closeRatingOffer(){
    if(!offerDialog)return;
    const dialog=offerDialog;offerDialog=null;
    dialog.cleanup?.();if(dialog.open)dialog.close();dialog.remove();
  }
  function showRatingOffer(row,who){
    if(!offerSafePage()||offerOtherDialog()||ratingOwner()!==who||offerDialog)return false;
    const dialog=create('dialog','mf-rating-offer-dialog');
    if(typeof dialog.showModal!=='function')return false;
    dialog.setAttribute('aria-label','Oceń ukończoną produkcję');
    const heading=create('h2','','Ukończono oglądanie');
    const title=create('p','mf-rating-offer-title',row.title||'Produkcja');
    const description=create('p','mf-rating-offer-description',row.anime?'Możesz zaktualizować swój wpis w MyAnimeList. Zmiany wymagają zapisania.':'Jak oceniasz tę produkcję? Możesz też pozostawić poprzednią ocenę.');
    const content=create('div','mf-rating-offer-content mf-home-card-info-rating-host');
    const notice=create('p','mf-rating-offer-notice');notice.setAttribute('role','status');
    const actions=create('div','mf-rating-offer-actions');
    const skip=create('button','mf-home-button','Pomiń / Zamknij');skip.type='button';
    actions.append(skip);dialog.append(heading,title,description,content,notice,actions);
    const current=()=>offerDialog===dialog&&dialog.isConnected&&ratingOwner()===who&&offerSafePage();
    let dismissing=false;
    async function dismiss(){
      if(!current()||dismissing)return;dismissing=true;skip.disabled=true;notice.textContent='';
      const abort=new AbortController(),timeout=window.setTimeout(()=>abort.abort(),8000);
      try{
        const response=await fetch(API+'/rating-offers/'+compact(row.rootId)+'/'+compact(row.offerId)+'/dismiss',{
          method:'POST',headers:headers(),cache:'no-store',signal:abort.signal});
        if(!response.ok||(await response.json()).success!==true)throw Error('Nie potwierdzono zamknięcia');
        if(current()){closeRatingOffer();offerCheckAt=0;queueRatingCheck(400);}
      }catch{if(current())notice.textContent='Nie potwierdzono zamknięcia. Spróbuj ponownie.';}
      finally{window.clearTimeout(timeout);dismissing=false;if(current())skip.disabled=false;}
    }
    const onRating=event=>{if(!row.anime&&compact(event.detail?.id)===compact(row.id)&&current())void dismiss();};
    dialog.cleanup=()=>window.removeEventListener('misioflix-personal-rating-changed',onRating);
    skip.addEventListener('click',()=>void dismiss());
    dialog.addEventListener('cancel',event=>{event.preventDefault();void dismiss();});
    dialog.addEventListener('close',()=>{if(offerDialog===dialog)closeRatingOffer();});
    document.body.append(dialog);offerDialog=dialog;
    try{dialog.showModal();}catch{closeRatingOffer();return false;}
    window.addEventListener('misioflix-personal-rating-changed',onRating);
    if(row.anime){
      if(typeof window.MisioFlixMountPopupMal==='function')void window.MisioFlixMountPopupMal(content,row,current,{completionOffer:true,onSaved:()=>void dismiss()}).catch(()=>{if(current())content.textContent='Edytor MAL jest niedostępny.';});
      else content.textContent='Edytor MAL jest niedostępny.';
    }else{
      void window.MisioFlixMountPopupRating(content,compact(row.id),current).then(()=>{
        if(current()&&!content.children.length)content.textContent='Ocena jest niedostępna.';
      }).catch(()=>{if(current())content.textContent='Ocena jest niedostępna.';});
    }
    return true;
  }
  async function checkRatingOffers(serial){
    if(serial!==offerSerial||!offerSafePage()||offerDialog||offerBusy||offerOtherDialog())return false;
    const who=ratingOwner(),route=offerRoute();offerBusy=true;offerCheckAt=Date.now();offerLastOwner=who;
    const abort=new AbortController(),timeout=window.setTimeout(()=>abort.abort(),8000);
    try{
      const response=await fetch(API+'/rating-offers',{headers:headers(),cache:'no-store',signal:abort.signal});
      if(!response.ok)return false;
      const rows=await response.json();
      if(serial!==offerSerial||ratingOwner()!==who||offerRoute()!==route||!offerSafePage()||!Array.isArray(rows))return false;
      const row=rows.find(x=>valid(x?.offerId)&&valid(x.rootId)&&valid(x.id)&&['Movie','Series','Season'].includes(x.type)&&typeof x.anime==='boolean');
      return row?showRatingOffer(row,who):false;
    }catch{return false;}
    finally{window.clearTimeout(timeout);offerBusy=false;}
  }
  function queueRatingCheck(delay=850){
    window.clearTimeout(offerTimer);const serial=offerSerial;
    offerTimer=window.setTimeout(async()=>{
      if(serial!==offerSerial)return;
      if(await checkRatingOffers(serial)){offerRetryBudget=0;return;}
      // A late PlaybackStopped or a modal closing can race the first read.
      // Bounded retry only after playback/initial route; never poll indefinitely.
      if(serial===offerSerial&&offerRetryBudget>0&&!offerDialog){offerRetryBudget--;queueRatingCheck(offerRetryBudget>1?1600:3000);}
    },delay);
  }
  function initRatingOffers(){
    let previousRoute=offerRoute(),wasPlayer=offerPlayerVisible();
    function changePage(force=false){
      const route=offerRoute(),player=offerPlayerVisible(),who=ratingOwner();
      const changed=route!==previousRoute,exited=wasPlayer&&!player;
      if(changed||player||(offerLastOwner&&who!==offerLastOwner)){offerSerial++;closeRatingOffer();window.clearTimeout(offerTimer);}
      previousRoute=route;wasPlayer=player;
      if(!valid(userId())||!token()||offerPlayerRoute())return;
      // A video can remain in the DOM briefly after the router leaves the player.
      if(player){if(changed||force){offerRetryBudget=3;queueRatingCheck(1000);}return;}
      if(force||exited||who!==offerLastOwner||Date.now()-offerCheckAt>20000){offerRetryBudget=exited?3:force?1:0;queueRatingCheck();}
    }
    for(const name of ['hashchange','popstate','pageshow'])window.addEventListener(name,()=>changePage());
    document.addEventListener('viewshow',()=>changePage());
    document.addEventListener('visibilitychange',()=>{if(!document.hidden)changePage();});
    document.addEventListener('play',event=>{if(event.target?.tagName==='VIDEO'){wasPlayer=true;offerSerial++;closeRatingOffer();window.clearTimeout(offerTimer);}},true);
    for(const name of ['ended','emptied'])document.addEventListener(name,event=>{if(event.target?.tagName==='VIDEO'){offerRetryBudget=3;queueRatingCheck(1000);}},true);
    window.addEventListener('misioflix-search-toggle',()=>{if(offerSafePage()&&!offerOtherDialog()&&!offerDialog){offerRetryBudget=0;queueRatingCheck();}});
    changePage(true);
  }
  function init() {
    schedule();
    window.addEventListener('misioflix-player-returned',()=>{schedule();refreshViewingHistory();});
    initRatingOffers();
    observer=new (window.MisioFlixBodyObserver||MutationObserver)(changes=>{const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.observerStart?.('details.MutationObserver.2',changes);try{
      // Ignore image/style/class changes to avoid observer-triggered re-layout.
      if(changes.some(change=>change.type==='childList'))schedule();
    }finally{mfPerfEnd243?.();}});
    observer.observe(document.body,{childList:true,subtree:true});
    // Remove only our own layout elements before another route appears.
    // All native nodes are already in their original parent containers.
    document.addEventListener('click',event=>{
      if(!lastPage || !lastPage.isConnected)return;
      const link=event.target.closest?.('a[href]');
      const href=link?.getAttribute('href')||'';
      if(href.startsWith('#/') && !/^#\/details(?:\?|$)/i.test(href)){
        restoreLayout(lastPage);lastPage=null;lastItem='';generation++;
      }
    },true);
    // Capture before the native delegated Jellyfin router handles genre links.
    document.addEventListener('click',onGenreClick,true);
    document.addEventListener('click',recoverNativeMetadataEdit,true);
    for(const name of ['hashchange','pageshow','popstate']) window.addEventListener(name,()=>{
      if(itemRoute()!==lastItem)generation++;
      schedule();
    });
    document.addEventListener('viewshow',schedule);
    window.addEventListener('misioflix-local-watch-changed',refreshViewingHistory);
    window.addEventListener('misioflix-united-invalidated',()=>{kindRequests.clear();nfoOverlayCache.clear();});
    window.addEventListener('misioflix-united-generation',event=>{
      const ids=new Set([...(event.detail?.changed||[]),...(event.detail?.removed||[])].map(compact));
      for(const id of ids){nfoOverlayCache.delete(id);kindRequests.delete(id);}
      const page=lastPage,id=itemRoute();if(!page?.isConnected||id!==lastItem)return;
      const family=[id,page.dataset.mfDetailSeriesId,page.dataset.mfDetailSeasonId].filter(Boolean).map(compact);
      if(!family.some(key=>ids.has(key)))return;
      refreshViewingHistory();
      if(nativeEditSuspended||window.MisioFlixPlayerActive?.())return;
      const rail=page.querySelector('.mf-detail-poster-rail');if(rail)void loadQuick(page,id,rail,generation);
    });
    window.addEventListener('pageshow',refreshViewingHistory);
    document.addEventListener('visibilitychange',()=>{if(!document.hidden)refreshViewingHistory();});
    let malQuickTimer=0;
    window.addEventListener('misioflix-mal-cache-changed',()=>{
      clearTimeout(malQuickTimer);
      malQuickTimer=window.setTimeout(()=>{
        const page=lastPage,id=itemRoute();
        const rail=page?.querySelector('.mf-detail-poster-rail');
        if(rail&&page.isConnected&&id===lastItem&&['Series','Season'].includes(page.dataset.mfDetailType))void loadQuick(page,id,rail,generation);
      },300);
    });
    window.addEventListener('resize',()=>{
      if(lastPage?.isConnected) queueRailPosition(lastPage);
    },{passive:true});
  }
  if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',init,{once:true});
  else init();
})();
