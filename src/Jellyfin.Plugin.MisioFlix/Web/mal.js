/* MisioFlix v0.4.40: compact MAL details, mobile drawer, stable counters and save confirmation.
 * Home: OAuth connect/disconnect only, never fetch anime list.
 * Item details: lazy one-item MAL read, local display cache and explicit save/refresh.
 * Does not alter Jellyfin playback, NFO or native React-owned DOM children.
 */
(() => {
  'use strict';
  if (window.__MISIOFLIX_MAL_0430__ || window.__MISIOFLIX_MAL_0431__) return;
  window.__MISIOFLIX_MAL_0430__ = true;
  window.__MISIOFLIX_MAL_0431__ = true;
  const API='/MisioFlix/api/mal';
  const cacheTime=60*60*1000;
  const valid=id=>/^[0-9a-f]{32}$/i.test(String(id||'').replace(/-/g,''));
  const compact=id=>String(id||'').replace(/-/g,'').toLowerCase();
  const apiClient=()=>window.ApiClient||window.ConnectionManager?.getApiClient?.();
  const userId=()=>String(apiClient()?.getCurrentUserId?.()||'');
  const token=()=>{
    const a=apiClient();const t=typeof a?.accessToken==='function'?a.accessToken():a?.accessToken;
    return typeof t==='string'?t:'';
  };
  const headers=()=>({Authorization:`MediaBrowser Client="MisioFlix", Device="Jellyfin Web", DeviceId="misioflix-mal", Version="0.4.40", Token="${token().replace(/["\r\n]/g,'')}"`});
  const el=(tag,cls,text)=>{const x=document.createElement(tag);if(cls)x.className=cls;if(text!==undefined)x.textContent=String(text);return x;};
  const params=()=>new URLSearchParams((window.location.hash||'').split('?')[1]||'');
  const homeRoute=()=>/^#\/(?:home)?(?:\?|$)/i.test(location.hash||'#/home') && (params().get('tab')||'0')==='0' && !params().has('mfCollections');
  const detailId=()=>/^#\/details\?/i.test(location.hash||'')?compact(params().get('id')):'';
  const cacheKey=(uid,malId)=>`misioflix-mal-v3:${compact(uid)}:${malId}`;
  const loadCache=(uid,malId)=>{
    try {const a=JSON.parse(localStorage.getItem(cacheKey(uid,malId))||'null');return a&&typeof a.at==='number'&&a.at>Date.now()-7*24*3600e3?a:null;}
    catch{return null;}
  };
  const saveCache=(uid,malId,entry)=>{try{localStorage.setItem(cacheKey(uid,malId),JSON.stringify({at:Date.now(),entry}));}catch{}};

  // The home page NEVER contacts MAL. It uses the last user-scoped list snapshot
  // from an anime-detail visit; missing information stays unknown, not Jellyfin-owned.
  const indexKey=uid=>`misioflix-mal-index-v2:${compact(uid)}`;
  const mappingKey=uid=>`misioflix-mal-bindings-v1:${compact(uid)}`;
  function storedIndexState(uid){try{const x=JSON.parse(localStorage.getItem(indexKey(uid))||'null');return x&&x.entries&&typeof x.entries==='object'?x:{entries:{},full:false};}catch{return {entries:{},full:false};}}
  // Home uses an account-confirmed, server/user/token-scoped memory projection.
  // Detail editors retain their original caches and API behavior.
  let homeArchive=null,homeArchiveGeneration=0,homeArchiveOverrides=new Map();
  function homeArchiveScope(){const api=apiClient(),server=typeof api?.serverId==='function'?api.serverId():api?.serverId;
    return valid(server)&&valid(userId())&&token()?JSON.stringify([compact(server),compact(userId()),token()]):'';}
  function currentHomeArchive(uid){return homeRoute()&&homeArchive?.scope&&homeArchive.scope===homeArchiveScope()&&compact(uid)===compact(userId())?{...homeArchive,entries:homeArchive.displayEntries||homeArchive.entries}:null;}
  function indexState(uid){return currentHomeArchive(uid)||storedIndexState(uid);}
  function resetHomeArchive(){homeArchive=null;homeArchiveOverrides.clear();homeArchiveGeneration++;}
  window.MisioFlixStartupMalGeneration=()=>{onUserSwitch();return homeArchiveGeneration;};
  window.MisioFlixApplyStartupMal=(packet,generation)=>{
    const scope=homeArchiveScope(),uid=compact(userId());
    if(!scope||!homeRoute()||generation!==homeArchiveGeneration||!packet||!Number.isInteger(packet.account)||packet.account<0)return null;
    const prior=homeArchive?.scope===scope?homeArchive:null;
    if(packet.complete!==true){
      // An unavailable or disconnected account is not an authoritative empty MAL list.
      if(prior?.account===packet.account&&prior.full)return {account:prior.account,versions:prior.versions,changed:false,changedIds:[]};
      homeArchiveOverrides.clear();
      homeArchive={scope,account:packet.account,entries:{},versions:null,full:false,serverSnapshot:true};
      decorateMalCards([...document.querySelectorAll('.mf-home-poster[data-mf-item-id], .card[data-mf-card="1"][data-mf-anime="1"]')]);
      return {account:packet.account,versions:null,changed:!!prior,changedIds:prior?Object.keys(prior.entries).map(Number):[]};
    }
    if(packet.account<=0||!packet.entries||typeof packet.entries!=='object'||Array.isArray(packet.entries)||!packet.versions||typeof packet.versions!=='object'||!Array.isArray(packet.removed)||!Number.isInteger(packet.count)||packet.count<0||packet.count>20000)return null;
    if(packet.full!==true&&(!prior?.full||prior.account!==packet.account||!prior.versions))return null;
    const entries=packet.full===true?{}:{...prior.entries},versions=packet.full===true?{}:{...prior.versions};
    const changedIds=new Set(),removed=new Set();
    for(const id of packet.removed){if(!Number.isSafeInteger(id)||id<=0||removed.has(id)||!(id in entries))return null;removed.add(id);delete entries[id];delete versions[id];changedIds.add(id);}
    for(const [key,value] of Object.entries(packet.entries)){
      const id=Number(key),hash=packet.versions[key];
      if(!Number.isSafeInteger(id)||id<=0||String(id)!==key||removed.has(id)||!value||value.mal_id!==id||typeof value.status!=='string'||!/^[a-f0-9]{64}$/i.test(hash||''))return null;
      if(prior?.account!==packet.account||prior?.versions?.[key]!==hash)changedIds.add(id);
      entries[id]=value;versions[id]=hash;
    }
    if(Object.keys(entries).length!==packet.count||Object.keys(packet.versions).length!==Object.keys(packet.entries).length)return null;
    if(packet.full===true)for(const id of Object.keys(prior?.entries||{}))if(!(id in entries)||prior.account!==packet.account)changedIds.add(Number(id));
    // A detail read/edit during the request increments generation. It may not
    // be overwritten by this older archive. Do not write archive data into the
    // editor's localStorage or into MAL/Jellyfin history.
    const asOf=Date.parse(packet.asOf),displayEntries={...entries};
    for(const [id,override] of homeArchiveOverrides){
      if(override.scope!==scope||override.account!==packet.account||asOf>=override.at){homeArchiveOverrides.delete(id);changedIds.add(id);continue;}
      if(override.entry==null)delete displayEntries[id];else displayEntries[id]=override.entry;
    }
    homeArchive={scope,account:packet.account,entries,displayEntries,versions,full:true,serverSnapshot:true,asOf};
    if(changedIds.size||!prior?.full){
      const bindings=loadBindings(uid);
      const cards=[...document.querySelectorAll('.mf-home-poster[data-mf-item-id], .card[data-mf-card="1"][data-mf-anime="1"]')].filter(card=>{
        const id=Number(card.dataset.mfMalId||bindings[compact(card.dataset.mfItemId||card.getAttribute('data-id'))]||0);
        return !prior?.full||prior.account!==packet.account||changedIds.has(id);
      });
      decorateMalCards(cards);
    }
    return {account:packet.account,versions,changed:changedIds.size>0,changedIds:[...changedIds]};
  };
  function loadIndex(uid){return indexState(uid).entries;}
  function storeIndex(uid,entries,full=false){try{localStorage.setItem(indexKey(uid),JSON.stringify({at:Date.now(),entries,full}));}catch{}}
  function loadBindings(uid){try{return JSON.parse(localStorage.getItem(mappingKey(uid))||'{}')||{};}catch{return {};}}
  function rememberBinding(uid,id,malId){
    if(!valid(id)||!Number.isSafeInteger(Number(malId))||Number(malId)<=0)return;
    const bindings=loadBindings(uid);bindings[compact(id)]=Number(malId);
    try{localStorage.setItem(mappingKey(uid),JSON.stringify(bindings));}catch{}
  }
  const statusState=entry=>globalThis.MisioFlixCatalogRules.malWatchState(entry?entryFields(entry).status:null);
  const statusLabel=status=>Object.fromEntries(statuses)[status]||'Nieznany';

  // v0.4.61: ONLY a visual fourth MAL state. A completed MAL entry keeps its
  // canonical 'watched' status; a separate attribute marks a real Jellyfin
  // Continue Watching position for the CURRENT user. No MAL writes or counters.
  let malResumeCatalogs=new Set(),malResumeSeasons=new Map(),malResumeEpisodes=new Set();
  let malResumeReadAt=0,malResumePromise=null,malResumeRevision=0,malResumeOwnerToken='';
  let malResumeRoute=String(window.location?.hash||'');
  const malResumeMetrics={reads:0,joined:0,cacheHits:0,invalidations:0,discarded:0};
  window.MisioFlixResumeReadStats=()=>({...malResumeMetrics});
  const malResumePlaybackRoute=hash=>/^#\/(video|playback|player)([?\/]|$)/i.test(hash);
  function invalidateMalResume(){malResumeMetrics.invalidations++;malResumeRevision++;malResumeReadAt=0;schedule();}
  function malResumeNavigation(){
    const next=String(window.location?.hash||'');
    if(malResumePlaybackRoute(malResumeRoute)&&!malResumePlaybackRoute(next))invalidateMalResume();
    malResumeRoute=next;schedule();
  }
  function malHasActiveResume(catalogId,seasonNo=null){
    const catalog=compact(catalogId);
    if(!valid(catalog))return false;
    if(seasonNo!==null && seasonNo!==undefined){
      const number=Number(seasonNo);
      return Number.isInteger(number)&&number>=0 && malResumeSeasons.get(catalog)?.has(number)===true;
    }
    return malResumeCatalogs.has(catalog);
  }
  function malCardResume(card,mediaId){
    const series=compact(card.getAttribute('data-mf-mal-series')||'');
    const raw=card.getAttribute('data-mf-mal-season');
    return valid(series)&&raw!==null&&raw!==''
      ?malHasActiveResume(series,raw):malHasActiveResume(mediaId);
  }
  function markMalCardFrame(card,state,mediaId){
    // Never turn an unknown/unwatched/started MAL entry into a completed one.
    const mixed=state==='watched'&&malCardResume(card,mediaId);
    if(mixed)card.setAttribute('data-mf-mal-frame','mixed');
    else card.removeAttribute('data-mf-mal-frame');
  }
  function updateVisibleDetailMalFrame(){
    const session=detailSessions.get(`${currentUser}:${currentDetail}`);
    if(!session||session.phase!=='ready'||session.animeVerified!==true)return;
    const page=detailPage(session.id);
    if(!page||!page.classList.contains('mf-detail-mal-rating'))return;
    const mixed=statusState(session.entry)==='watched' &&
      malHasActiveResume(session.catalogId,session.seasonId?session.seasonNumber:null);
    if(mixed)page.setAttribute('data-mf-mal-frame','mixed');
    else page.removeAttribute('data-mf-mal-frame');
  }
  function malInactive(){return document.hidden||!!window.MisioFlixPlayerActive?.();}
  async function refreshMalResume(){
    if(malInactive())return;
    const uid=currentUser,ownerToken=token();
    if(ownerToken!==malResumeOwnerToken){
      malResumeOwnerToken=ownerToken;malResumeRevision++;malResumeReadAt=0;malResumePromise=null;
      malResumeCatalogs=new Set();malResumeSeasons=new Map();malResumeEpisodes=new Set();
      decorateMalCards();decorateMalEpisodeFrames();updateVisibleDetailMalFrame();
    }
    const revision=malResumeRevision;
    if(!valid(uid)||!ownerToken)return;
    if(malResumePromise){malResumeMetrics.joined++;return;}
    if(Date.now()-malResumeReadAt<60000){malResumeMetrics.cacheHits++;return;}
    // Avoid fetching for non-anime screens. Only visual decorations need it.
    if(!document.querySelector('.mf-home-poster[data-mf-mal-id], .card[data-mf-anime="1"], #itemDetailPage.mf-detail-mal-rating'))return;
    malResumeReadAt=Date.now();malResumeMetrics.reads++;
    const work=(async()=>{
      try{
        const response=await fetch('/MisioFlix/api/resume/active',{headers:headers(),cache:'no-store',credentials:'same-origin'});
        if(!response.ok)throw new Error(`Jellyfin resume: HTTP ${response.status}`);
        const body=await response.json();
        if(uid!==currentUser)return;
        if(token()!==ownerToken||revision!==malResumeRevision){malResumeMetrics.discarded++;return;}
        const catalogs=new Set(),seasons=new Map(),episodes=new Set();
        for(const row of (Array.isArray(body?.items)?body.items:[])){
          // NextUp is NOT an actual resume, nor are hidden entries returned
          // in this visible list. Never infer a resume from percentages alone.
          if(row?.next_up===true||!(Number(row?.position_ticks)>0))continue;
          const id=compact(row?.catalog_id);
          if(!valid(id))continue;
          catalogs.add(id);
          // Visual-only: track the exact episode that Jellyfin reports as
          // genuinely resumable. Never treat a generic NextUp as progress.
          if(valid(row?.id))episodes.add(compact(row.id));
          if(row?.season===null||row?.season===undefined||row?.season==='')continue;
          const season=Number(row.season);
          if(!Number.isInteger(season)||season<0)continue;
          if(!seasons.has(id))seasons.set(id,new Set());
          seasons.get(id).add(season);
        }
        const sameSet=(a,b)=>a.size===b.size&&[...a].every(x=>b.has(x));
        const same=sameSet(malResumeCatalogs,catalogs)&&sameSet(malResumeEpisodes,episodes)&&malResumeSeasons.size===seasons.size&&[...seasons].every(([id,set])=>malResumeSeasons.has(id)&&sameSet(malResumeSeasons.get(id),set));
        malResumeCatalogs=catalogs;malResumeSeasons=seasons;malResumeEpisodes=episodes;
        if(same){malPaintStats.unchangedResume++;return;}
        if(malInactive())return;
        decorateMalCards();
        decorateMalEpisodeFrames();
        updateVisibleDetailMalFrame();
      }catch{
        // Preserve the most recent confirmed resume states while Jellyfin is
        // unavailable. Never alter MAL status, local backup or playback data.
        if(uid===currentUser&&revision===malResumeRevision)malResumeReadAt=Date.now()-30000;
      }
    })();
    malResumePromise=work;
    try{await work;}finally{if(malResumePromise===work){malResumePromise=null;if(revision!==malResumeRevision)schedule();}}
  }
  // v0.4.62: purely VISUAL frames on native ANIME season episode rows.
  // MAL has no per-episode watched history: a MAL entry explicitly marked
  // completed is authoritative for *all episodes of that resolved MAL season*.
  // For partially completed MAL entries only Jellyfin's individual Played
  // flags provide known per-episode completion; never infer watched episode
  // numbers from a mere aggregate MAL counter.
  // No MAL writes, no Jellyfin watched writes and no Simkl classes/state.
  const malEpisodeIndexes=new Map();
  function clearMalEpisodeFrames(){
    document.querySelectorAll('.mf-mal-episode-row').forEach(row=>{
      row.classList.remove('mf-mal-episode-row');
      row.removeAttribute('data-mf-mal-episode-watch');
      row.querySelector(':scope > .mf-mal-episode-frame')?.remove();
    });
  }
  function malSeasonEpisodeIndex(session){
    const key=`${session.userId}:${session.seasonId||session.catalogId}`;
    const old=malEpisodeIndexes.get(key);
    if(old && ((old.items && Date.now()-old.at<30000)||old.promise||Date.now()<old.retryAt))return old;
    const cache={items:null,at:0,retryAt:0,promise:null};
    malEpisodeIndexes.set(key,cache);
    const params=new URLSearchParams({UserId:session.userId,
      EnableUserData:'true',IsMissing:'false',StartIndex:'0',Limit:'500'});
    if(valid(session.seasonId))params.set('SeasonId',session.seasonId);
    const relative=`Shows/${session.catalogId}/Episodes?${params}`;
    const api=apiClient();
    const url=typeof api?.getUrl==='function'?api.getUrl(relative):'/'+relative;
    cache.promise=fetch(url,{headers:headers(),cache:'no-store',credentials:'same-origin'})
      .then(async response=>{
        if(!response.ok)throw new Error(`Jellyfin Episodes HTTP ${response.status}`);
        const body=await response.json();
        if(currentUser!==session.userId)return null;
        const items=new Map();
        for(const item of (Array.isArray(body?.Items)?body.Items:[])){
          const id=compact(item?.Id),number=Number(item?.IndexNumber);
          if(valid(id)&&Number.isInteger(number)&&number>0){
            items.set(id,{number,played:item?.UserData?.Played===true});
          }
        }
        // On a series page never apply one MAL entry's completed status to
        // episodes from several distinct seasons. Per-episode Jellyfin flags
        // remain valid, even when that same screen shows multiple seasons.
        const seasonIds=new Set();
        for(const item of (Array.isArray(body?.Items)?body.Items:[])){
          if(valid(item?.Id)){
            const sid=compact(item?.SeasonId);
            if(valid(sid))seasonIds.add(sid);
            else if(Number.isInteger(Number(item?.ParentIndexNumber)))
              seasonIds.add('number:'+Number(item.ParentIndexNumber));
          }
        }
        cache.multipleSeasons=seasonIds.size!==1;
        cache.items=items;cache.at=Date.now();schedule();return items;
      }).catch(()=>{cache.retryAt=Date.now()+30000;return null;})
        .finally(()=>{cache.promise=null;});
    return cache;
  }
  function malEpisodeRowId(row){
    const possibilities=[row.getAttribute('data-id'),row.getAttribute('data-itemid'),
      row.getAttribute('data-item-id'),row.querySelector('[data-id]')?.getAttribute('data-id'),
      row.querySelector('[data-itemid]')?.getAttribute('data-itemid')];
    for(const value of possibilities)if(valid(value))return compact(value);
    for(const link of row.querySelectorAll('a[href]')){
      const match=String(link.getAttribute('href')||'').match(/(?:[?&#]|%3[fF])id=([0-9a-f-]{32,36})(?:[&#]|$)/i);
      if(match&&valid(match[1]))return compact(match[1]);
    }
    return '';
  }
  function malEpisodeRowNumber(row){
    const title=row.querySelector('.listItemBodyText,.listItemName,.cardText-first,.episodeCardTitle');
    const result=String(title?.textContent||'').match(/^\s*(\d+)\s*[.·:–-]\s*\S/);
    return result?Number(result[1]):null;
  }
  function malEpisodeVisualState({played,malCompleted,resumed}){
    // A fully completed MAL season marks every episode visually completed,
    // even if Jellyfin's own Played flag is still false. No server writes.
    const watched=malCompleted===true||played===true;
    if(resumed)return watched?'mixed':'started';
    return watched?'watched':'unwatched';
  }
  function decorateMalEpisodeFrames(){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('mal.decorateMalEpisodeFrames');try{
    const session=detailSessions.get(`${currentUser}:${currentDetail}`);
    if(!session||session.userId!==currentUser||session.animeVerified!==true||
       session.phase!=='ready'||!valid(session.catalogId))return;
    const page=detailPage(session.id);
    // The Jellyfin 12.4 episode list is a native #childrenContent node.
    // Following v0.4.67's no-reparent layout it remains under primary content,
    // while .mf-detail-series-sections refers to unrelated secondary content.
    // Scope to the real list to avoid labeling Similar/NextUp episodes.
    const area=page?.querySelector('#listChildrenCollapsible #childrenContent');
    if(!area)return;
    const episodeData=malSeasonEpisodeIndex(session);
    if(!episodeData.items)return; // asynchronous read, never invent episode IDs
    const idByNumber=new Map();
    for(const [id,info] of episodeData.items){
      // A series view can contain episode 1 in several seasons. In that case
      // no title-only fallback is safe: require an actual Jellyfin GUID.
      if(idByNumber.has(info.number))idByNumber.set(info.number,'');
      else idByNumber.set(info.number,id);
    }
    const completed=statusState(session.entry)==='watched' &&
      (valid(session.seasonId)||!episodeData.multipleSeasons);
    for(const row of area.querySelectorAll('.listItem,.episodeCard')){
      let episodeId=malEpisodeRowId(row),info=episodeData.items.get(episodeId);
      // Fall back to the number ONLY when the row has no GUID. Never relabel a
      // known item belonging to a different series or a related-items section.
      if(!info&&!valid(episodeId)){
        const number=malEpisodeRowNumber(row);
        episodeId=idByNumber.get(number)||'';
        info=episodeData.items.get(episodeId);
      }
      if(!info)continue;
      const state=malEpisodeVisualState({played:info.played,malCompleted:completed,
        resumed:malResumeEpisodes.has(episodeId)});
      row.classList.add('mf-mal-episode-row');
      row.setAttribute('data-mf-mal-episode-watch',state);
      if(!row.querySelector(':scope > .mf-mal-episode-frame')){
        const frame=el('span','mf-mal-episode-frame');
        frame.setAttribute('aria-hidden','true');
        row.append(frame);
      }
    }
  }finally{mfPerfEnd243?.();}}
  function saveIndexEntry(uid,malId,entry){
    const state=storedIndexState(uid),data=state.entries;if(entry)data[malId]=entry;else delete data[malId];storeIndex(uid,data,state.full);
    window.dispatchEvent(new Event('misioflix-mal-cache-changed'));
  }
  let indexRequest=null,indexRequestedUser='';
  // Called after opening an anime, never during Home initialization.
  function ensureIndexFromSelectedAnime(uid){
    if(!valid(uid)||!connection?.connected||indexState(uid).full||indexRequestedUser===uid)return;
    indexRequestedUser=uid;
    indexRequest=request('/status?refresh=false').then(data=>{
      if(data.connected&&currentUser===uid&&data.entries&&typeof data.entries==='object'){
        storeIndex(uid,{...data.entries,...loadIndex(uid)},true);window.dispatchEvent(new Event('misioflix-mal-cache-changed'));
      }
    }).catch(()=>{ /* one detail lookup still works if whole-list snapshot is unavailable */ })
      .finally(()=>{indexRequest=null;});
  }
  function malRatingPaw(){return globalThis.MisioFlixMarks.paw(document,globalThis.MisioFlixMarks.colors.rating,'mf-home-paw','mf-mal-rating-paw');}
  function malCardStatus(uid, snapshot, bindings, mediaId, suppliedMalId){
    const malId=Number(suppliedMalId||bindings[mediaId]||0);
    const entry=malId>0?snapshot.entries[malId]||(!snapshot.serverSnapshot?loadCache(uid,malId)?.entry:null):null;
    const state=entry?statusState(entry):(malId>0&&snapshot.full?'unwatched':'unknown');
    return {malId,entry,state};
  }
  // Proposal filtering reads exactly the same local, user-scoped MAL index as posters.
  window.MisioFlixMalProposalFrames=()=>{
    const uid=compact(userId());
    if(!valid(uid)||!token())return ()=> 'unknown';
    const snapshot=indexState(uid),bindings=loadBindings(uid);
    return (id,malId,resuming)=>{
      const {state}=malCardStatus(uid,snapshot,bindings,compact(id),malId);
      // Mixed CSS on Home requires an actual data-mf-mal-id on the poster.
      return globalThis.MisioFlixCatalogRules.malFrameState(state,malId,resuming);
    };
  };
  function decorateMalCards(candidates=null){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('mal.decorateMalCards');try{
    const uid=currentUser;if(!valid(uid))return;
    const snapshot=indexState(uid),bindings=loadBindings(uid);
    let overlayChanged=false;
    for(const card of candidates||document.querySelectorAll('.mf-home-poster[data-mf-item-id], .card[data-mf-card="1"][data-mf-anime="1"]')){
      if(card.isConnected===false)continue;
      const isHome=card.classList.contains('mf-home-poster');
      const mediaId=compact(isHome?card.dataset.mfItemId:card.getAttribute('data-id'));
      const {entry,state}=malCardStatus(uid,snapshot,bindings,mediaId,card.dataset.mfMalId);
      if(card.getAttribute('data-mf-watch')!==state){card.setAttribute('data-mf-watch',state);overlayChanged=true;}
      markMalCardFrame(card,state,mediaId);
      const paused=entry?entryFields(entry).status:'';
      if(['on_hold','dropped'].includes(paused))card.setAttribute('data-mf-mal-pause',paused);
      else card.removeAttribute('data-mf-mal-pause');
      if(!isHome){
        const rating=entry?entryFields(entry).score:0;
        const displayed=rating>0?String(rating):'';
        if(card.getAttribute('data-mf-user-rating')!==displayed){card.setAttribute('data-mf-user-rating',displayed);overlayChanged=true;}
      }else{
        const existing=card.querySelector('.mf-home-mal-score');
        const score=entry?entryFields(entry).score:0;
        const text=score>0?String(score):'';
        if(!text){existing?.remove();continue;}
        if(existing?.textContent===text&&existing.querySelector('.mf-mal-rating-paw'))continue;
        const holder=card.querySelector('.mf-home-stats')||el('div','mf-home-stats');
        if(!holder.isConnected)card.append(holder);
        let label=existing;
        if(!label){label=el('span','mf-home-stat mf-home-mal-score');label.title='Moja ocena MyAnimeList';holder.append(label);}
        globalThis.MisioFlixMarks.fillRow(el,label,'mf-mal-score-number',text,malRatingPaw());
      }
    }
    if(overlayChanged)window.dispatchEvent(new Event('misioflix-mal-cards-updated'));
  }finally{mfPerfEnd243?.();}}

  const clearCache=uid=>{
    resetHomeArchive();
    try{for(let i=localStorage.length-1;i>=0;i--){const k=localStorage.key(i);if((k?.startsWith(`misioflix-mal-v3:${compact(uid)}:`)||k?.startsWith(`misioflix-mal-v2:${compact(uid)}:`)||k?.startsWith(`misioflix-mal-v1:${compact(uid)}:`))||k===indexKey(uid)||k===mappingKey(uid))localStorage.removeItem(k);}}catch{}
    window.dispatchEvent(new Event('misioflix-mal-cache-changed'));
  };
  async function request(path,method='GET',body){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('mal.request');try{
    const r=await fetch(API+path,{method,cache:'no-store',credentials:'same-origin',headers:{...headers(),...(body?{'Content-Type':'application/json'}:{})},...(body?{body:JSON.stringify(body)}:{})});
    const data=await r.json().catch(()=>({}));
    if(!r.ok)throw new Error(data.error||`Błąd MAL: HTTP ${r.status}`);
    return data;
  }finally{mfPerfEnd243?.();}}
  function value(o,...keys){for(const key of keys){if(o&&o[key]!==undefined&&o[key]!==null)return o[key];}return undefined;}
  // MAL's read API uses num_episodes_watched, while its write API uses
  // num_watched_episodes. Older service DTOs may use PascalCase. Crucially,
  // an ABSENT counter is not zero: defaulting to 0 could erase MAL history.
  function optionalCount(obj,...keys){
    const raw=value(obj,...keys);
    if(raw===undefined||raw===null||raw==='')return null;
    const number=Number(raw);
    return Number.isSafeInteger(number)&&number>=0?number:null;
  }
  function entryFields(item){
    const holder=value(item,'entry','Entry')||item||{};
    const obj=value(holder,'my_list_status','MyListStatus','list_status','ListStatus')||holder;
    return {
      status:String(value(obj,'status','Status')||'plan_to_watch'),
      score:Number(value(obj,'score','Score')||0),
      episodesWatched:optionalCount(obj,'episodes_watched','num_episodes_watched','num_watched_episodes',
        'NumEpisodesWatched','NumWatchedEpisodes','episodesWatched','EpisodesWatched'),
      timesRewatched:optionalCount(obj,'times_rewatched','num_times_rewatched','NumTimesRewatched',
        'timesRewatched','TimesRewatched','numRewatches','NumRewatches')
    };
  }
  let currentUser='',currentConnectionScope='',connectionEpoch=0,connection=null,connectionPromise=null,dialog=null,homeButton=null;
  function connectionScope(){const api=apiClient(),server=typeof api?.serverId==='function'?api.serverId():api?.serverId;return JSON.stringify([compact(server),compact(userId()),token()]);}
  let currentDetail='',currentDetailKey='',detailGeneration=0,detailPanel=null,observing=false,timer=0;
  // In-flight and resolved detail checks survive React remounts of the same page.
  // One failed lookup never triggers a background retry loop.
  const detailSessions=new Map();
  const sessionValidated=new Set();
  function onUserSwitch(){
    const uid=compact(userId()),scope=connectionScope();
    if(uid===currentUser&&scope===currentConnectionScope)return;
    currentConnectionScope=scope;connectionEpoch++;
    resetHomeArchive();
    document.querySelectorAll('[data-mf-mal-pause]').forEach(n=>n.removeAttribute('data-mf-mal-pause'));
    currentUser=uid;connection=null;connectionPromise=null;homeButton=null;
    malResumeCatalogs=new Set();malResumeSeasons=new Map();malResumeEpisodes=new Set();malResumeReadAt=0;malResumePromise=null;malResumeRevision++;
    malEpisodeIndexes.clear();clearMalEpisodeFrames();
    document.querySelectorAll('[data-mf-mal-frame]').forEach(node=>node.removeAttribute('data-mf-mal-frame'));
    sessionValidated.clear();detailSessions.clear();detailGeneration++;indexRequestedUser='';
    detailPanel?.remove();clearHeaderForPreviousDetail();detailPanel=null;currentDetail='';currentDetailKey='';
    closeDialog();
  }
  async function connectionStatus(force=false){
    onUserSwitch();if(!valid(currentUser)||!token())return {connected:false};
    if(connection&&!force)return connection;
    if(connectionPromise&&!force)return connectionPromise;
    const scope=currentConnectionScope,epoch=connectionEpoch;
    const work=request(homeRoute()&&!force?'/connection/local':'/connection').then(data=>{
      if(connectionPromise!==work||epoch!==connectionEpoch||scope!==connectionScope())throw Error('Zmieniono sesję Jellyfin');
      connection=data;syncHomeButton();return data;
    }).finally(()=>{if(connectionPromise===work)connectionPromise=null;});
    connectionPromise=work;return work;
  }
  function syncHomeButton(){
    if(!homeButton?.isConnected)return;
    const text=connection?.connected?`MAL: ${connection.username||'Połączono'}`:'Połącz MAL';
    const title=connection?.connected?'Konto MyAnimeList połączone z tym użytkownikiem Jellyfin':'Połącz własne konto MyAnimeList';
    if(homeButton.textContent!==text)homeButton.textContent=text;
    if(homeButton.title!==title)homeButton.title=title;
  }
  function mountHomeButton(){
    const container=homeRoute()?document.querySelector('.mf-home-hero .mf-home-folder-buttons'):null;
    if(!container)return;
    let b=container.querySelector('.mf-home-mal-button');
    if(!b){
      b=el('button','mf-home-folder-button mf-home-mal-button','Połącz MAL');b.type='button';
      b.setAttribute('aria-label','Połącz lub zarządzaj własnym kontem MyAnimeList');
      b.addEventListener('click',openDialog);container.appendChild(b);
    }
    homeButton=b;syncHomeButton();
    if(!connection&&!connectionPromise){const scope=connectionScope(),epoch=connectionEpoch;void connectionStatus().catch(()=>{if(b.isConnected&&homeButton===b&&epoch===connectionEpoch&&scope===connectionScope()&&!connection&&!connectionPromise){b.textContent='MAL — ustawienia';b.title='Nie można sprawdzić połączenia MAL';}});}
  }
  // Archive is download-only. Never expose an importer or a writer for backup JSON.
  let lastArchivePulse=0,archivePulseUser='';
  async function archiveDownload(kind,key){
    const path=`/archive/download?kind=${encodeURIComponent(kind)}&key=${encodeURIComponent(key)}`;
    const response=await fetch(API+path,{cache:'no-store',credentials:'same-origin',headers:headers()});
    if(!response.ok)throw new Error(`Nie można pobrać kopii MAL (HTTP ${response.status})`);
    const file=await response.blob();
    const url=URL.createObjectURL(file);
    const a=el('a');a.href=url;a.download=`misioflix-mal-${kind}-${key}.json`;
    document.body.append(a);a.click();a.remove();
    // Do not revoke before the browser starts saving the JSON.
    window.setTimeout(()=>URL.revokeObjectURL(url),30000);
  }
  async function archivePulse(){
    if(malInactive())return;
    if(homeRoute()&&typeof window.MisioFlixHomeUsesStartupMal==='function'&&window.MisioFlixHomeUsesStartupMal()!==false)return; // Home schedules refresh after initial rendering.
    const uid=userId();if(!valid(uid)||!token())return;
    if(archivePulseUser===uid&&Date.now()-lastArchivePulse<90000)return;
    archivePulseUser=uid;lastArchivePulse=Date.now();
    try{await request('/archive/status');}catch{ /* Offline MAL must not block Jellyfin */ }
  }
  async function renderArchive(container){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('mal.renderArchive');try{
    const section=el('section','mf-mal-archive');
    section.append(el('h3','mf-mal-archive-title','Lokalne kopie MyAnimeList'));
    section.append(el('p','mf-mal-archive-description',
      'Pełna lista MAL jest archiwizowana na NAS-ie co 72 godziny. Kopie służą wyłącznie do pobrania na urządzenie — nie zmieniają konta MAL.'));
    const status=el('p','mf-mal-archive-status','Sprawdzanie kopii…');status.setAttribute('role','status');
    const selectLabel=el('label','mf-mal-archive-choice','Wybierz plik JSON');
    const select=el('select','mf-mal-archive-select');selectLabel.append(select);
    const controls=el('div','mf-mal-archive-controls');
    const download=el('button','mf-mal-action','Pobierz wybraną kopię');download.type='button';
    const check=el('button','mf-mal-action-secondary','Sprawdź stan kopii');check.type='button';
    controls.append(download,check);section.append(status,selectLabel,controls);container.append(section);
    async function load(){
      if(!section.isConnected)return;
      check.disabled=true;status.textContent='Sprawdzanie lokalnego archiwum…';
      try{
        const data=await request('/archive/status');
        const files=Array.isArray(data.files||data.Files)?(data.files||data.Files):[];
        select.replaceChildren();
        for(const file of files){
          const kind=file.kind||file.Kind, key=file.key||file.Key;
          if(!['current','daily','monthly'].includes(kind)||!key)continue;
          const opt=el('option','',file.filename||file.Filename||`${kind} ${key}`);
          opt.value=`${kind}:${key}`;select.append(opt);
        }
        download.disabled=!select.options.length;
        const when=data.lastSuccessUtc||data.LastSuccessUtc;
        const count=Number(data.items??data.Items??0);
        const daily=Number(data.dailyCopies??data.DailyCopies??0);
        const monthly=Number(data.monthlyCopies??data.MonthlyCopies??0);
        status.textContent=when
          ? `${count} anime na liście · Ostatnia pełna kopia: ${new Date(when).toLocaleString('pl-PL')} · ${daily} dziennych, ${monthly} miesięcznych.`
          : 'Pełna kopia jeszcze nie powstała. MisioFlix pobierze ją automatycznie po połączeniu z MAL.';
        const error=data.lastError||data.LastError;
        if(error)status.textContent+=` ${error}`;
      }catch(e){status.textContent=e.message||'Lokalne archiwum niedostępne';}
      finally{check.disabled=false;}
    }
    check.addEventListener('click',load);
    download.addEventListener('click',async()=>{
      const [kind,key]=select.value.split(':');if(!kind||!key)return;
      download.disabled=true;
      try{await archiveDownload(kind,key);status.textContent='Plik JSON został przekazany do pobrania.';}
      catch(e){status.textContent=e.message||'Nie można pobrać kopii';}
      finally{download.disabled=false;}
    });
    await load();
  }finally{mfPerfEnd243?.();}}
  function closeDialog(){dialog?.remove();dialog=null;}
  async function openDialog(){
    onUserSwitch();if(dialog||!valid(currentUser)||!token())return;
    const uid=currentUser,scope=currentConnectionScope,epoch=connectionEpoch;
    const sameSession=()=>epoch===connectionEpoch&&scope===connectionScope();
    const overlay=el('div','mf-mal-modal-overlay');
    const panel=el('section','mf-mal-modal');panel.setAttribute('role','dialog');panel.setAttribute('aria-modal','true');panel.setAttribute('aria-label','Konto MyAnimeList');
    const top=el('div','mf-mal-modal-head');const title=el('h2','','MyAnimeList');const close=el('button','','×');close.type='button';close.setAttribute('aria-label','Zamknij');close.onclick=closeDialog;top.append(title,close);
    const body=el('div','mf-mal-modal-body');const msg=el('p','mf-mal-message','Sprawdzanie połączenia…');
    panel.append(top,body);overlay.appendChild(panel);document.body.appendChild(overlay);dialog=overlay;
    overlay.addEventListener('click',e=>{if(e.target===overlay)closeDialog();});
    const alive=()=>dialog===overlay&&sameSession();
    const note=(txt)=>{if(alive())msg.textContent=txt;};
    const action=(txt,fn)=>{const b=el('button','mf-mal-action',txt);b.type='button';b.addEventListener('click',()=>{if(alive()&&!b.disabled)return fn();});return b;};
    function draw(c){
      if(!alive())return;
      body.replaceChildren(msg);
      if(c?.connected){
        note(`Połączono jako ${c.username||'użytkownik MAL'}. Połączenie dotyczy tylko tego użytkownika Jellyfin.`);
        body.append(action('Odśwież status',async()=>{try{connection=null;draw(await connectionStatus(true));}catch(e){note(e.message);}}));
        // Independent, one-way MAL archive. No import/back-sync controls.
        void renderArchive(body);
        body.append(action('Rozłącz MAL',async()=>{
          if(!window.confirm('Odłączyć MAL od tego konta Jellyfin? Dane na MAL pozostaną nienaruszone.'))return;
          try{await request('/disconnect','POST');if(!sameSession())return;clearCache(uid);sessionValidated.clear();connectionPromise=null;connection={connected:false};syncHomeButton();draw(connection);window.dispatchEvent(new Event('misioflix-mal-updated'));}
          catch(e){note(e.message);}
        }));
        return;
      }
      note('Połącz własne konto MAL. Client ID i sekret pozostają w ustawieniach serwera.');
      const start=action('Zaloguj przez MyAnimeList',async()=>{
        start.disabled=true;
        try{
          const result=await request('/connect');
          if(!alive())return;
          if(!result.url)throw new Error('MAL nie zwrócił adresu logowania');
          window.open(result.url,'_blank','noopener,noreferrer');
          note('Zaloguj się w nowej karcie. Jeżeli przekierowanie localhost:8765/callback pokaże błąd połączenia, skopiuj PEŁNY adres z paska przeglądarki (z code i state) i wklej poniżej. Kod jest jednorazowy.');
          manual.hidden=false;
        }catch(e){note(e.message);}finally{start.disabled=false;}
      });
      const manual=el('div','mf-mal-manual');manual.hidden=true;
      const label=el('label','','Adres przekierowania MAL (tylko jednorazowy kod)');
      const input=el('input');input.type='url';input.placeholder='http://localhost:8765/callback?code=...&state=...';input.autocomplete='off';input.spellcheck=false;
      const finish=action('Zakończ łączenie',async()=>{
        let callbackValid=false;
        try{const u=new URL(input.value.trim());callbackValid=u.protocol==='http:' && ['localhost','127.0.0.1'].includes(u.hostname) && u.port==='8765' && u.pathname==='/callback' && !!u.searchParams.get('code') && !!u.searchParams.get('state');}catch{}
        if(!callbackValid){note('Wklej pełny adres przekierowania z MAL, łącznie z parametrami code i state.');return;}
        finish.disabled=true;
        try{
          await request('/complete','POST',{redirectUrl:input.value.trim()});input.value='';if(!sameSession())return;clearCache(uid);sessionValidated.clear();
          connection=null;connectionPromise=null;const next=await connectionStatus(true);if(!sameSession())return;draw(next);window.dispatchEvent(new Event('misioflix-mal-updated'));
        }catch(e){note(e.message);}finally{finish.disabled=false;}
      });
      label.appendChild(input);manual.append(label,finish);body.append(start,manual);
      body.append(action('Sprawdź połączenie',async()=>{
        try{connection=null;const next=await connectionStatus(true);draw(next);}
        catch(e){note(e.message);}
      }));
    }
    try{draw(await connectionStatus());}catch(e){note(e.message);body.append(action('Ponów',()=>{connection=null;void connectionStatus(true).then(draw).catch(err=>note(err.message));}));}
  }
  const statuses=[['plan_to_watch','Planuję obejrzeć'],['watching','Oglądam'],['completed','Obejrzane'],['on_hold','Wstrzymane'],['dropped','Porzucone']];
  function makeSelect(choices,selected){
    const input=el('select');for(const [v,t] of choices){const o=el('option','',t);o.value=String(v);input.append(o);}input.value=String(selected);return input;
  }
  function inputRow(name,control,info=''){
    const label=el('label','mf-mal-field');const title=el('span','',name);label.append(title,control);
    if(info)label.append(el('small','',info));return label;
  }
  function detailPage(id){
    const arr=[...document.querySelectorAll('#itemDetailPage.mf-detail-compact')];
    return arr.reverse().find(p=>p.isConnected&&p.dataset.mfDetailId===id&&p.getClientRects().length>0)||null;
  }
  function storeVisible(uid,malId,entry){
    homeArchiveGeneration++;
    const scope=homeArchiveScope(),account=homeArchive?.scope===scope?homeArchive.account:0;
    if(scope&&compact(uid)===compact(userId())&&Number.isInteger(account)&&account>0){
      homeArchiveOverrides.set(Number(malId),{scope,account,entry,at:Date.now()});
      if(homeArchive?.scope===scope&&homeArchive.account===account){
        const displayEntries={...(homeArchive.displayEntries||homeArchive.entries)};
        if(entry==null)delete displayEntries[malId];else displayEntries[malId]=entry;
        homeArchive.displayEntries=displayEntries;
      }
    }
    saveCache(uid,malId,entry);saveIndexEntry(uid,malId,entry);sessionValidated.add(`${uid}:${malId}`);}
  function showDetailMalRating(panel,entry,ctx){
    const page=panel.closest('#itemDetailPage');if(!page)return;
    // Only MAL-backed anime detail pages. Do not overwrite Jellyfin's stored rating.
    page.classList.add('mf-detail-mal-rating');
    // This runs ONLY in the ready phase, after a successful MAL lookup for
    // verified anime. An absent list entry can be returned as explicit null
    // or as an omitted `entry` property (undefined). Both mean unwatched.
    // Loading, disconnected, failed and unverified states never call here.
    page.setAttribute('data-mf-mal-watch',entry==null?'unwatched':statusState(entry));
    const paused=entry?entryFields(entry).status:'';
    if(['on_hold','dropped'].includes(paused))page.setAttribute('data-mf-mal-pause',paused);
    else page.removeAttribute('data-mf-mal-pause');
    const mixed=entry!=null && statusState(entry)==='watched' &&
      malHasActiveResume(ctx.catalogId,ctx.seasonId?ctx.seasonNumber:null);
    if(mixed)page.setAttribute('data-mf-mal-frame','mixed');
    else page.removeAttribute('data-mf-mal-frame');
    // v0.4.64: own MAL badge stays directly BEFORE the year/date in the
    // native metadata row. Never append it to the ribbon's action-button area.
    let label=page.querySelector('.mf-detail-mal-badge');
    if(!label)label=el('span','mf-detail-mal-badge');
    const row=page.querySelector('.detailRibbon .infoWrapper .itemMiscInfo-primary, .detailRibbon .infoWrapper .itemMiscInfo, .detailRibbon .itemMiscInfo-primary, .detailRibbon .itemMiscInfo');
    if(row){
      if(label.parentElement!==row)row.prepend(label);
    }else{
      // The year row may not be mounted yet. Keep the badge in the info
      // column, after the title; a later render moves it into the year row.
      const info=page.querySelector('.detailRibbon .infoWrapper');
      const name=info?.querySelector('.nameContainer');
      if(name){if(label.previousElementSibling!==name)name.after(label);}
      else if(info&&label.parentElement!==info)info.prepend(label);
    }
    if(!label.isConnected && !label.parentElement)return;
    const fields=entry?entryFields(entry):null;
    label.textContent=fields&&fields.score>0?`★ ${fields.score}/10 · MAL`:'★ Bez oceny · MAL';
    label.title='Osobista ocena zalogowanego użytkownika MyAnimeList';
    // The original community score is only visually suppressed for this anime,
    // never deleted or changed in Jellyfin or its React component state.
  }
  function showMalSaveToast(message){
    document.querySelector('.mf-mal-toast')?.remove();
    const toast=el('div','mf-mal-toast',message);
    toast.setAttribute('role','status');
    toast.setAttribute('aria-live','polite');
    document.body.append(toast);
    window.setTimeout(()=>toast.remove(),4500);
  }
  const localMalViews=new Map();
  function localMalSummaryLabels(summary){
    if(!summary?.localActivity)return null;
    const state=summary.state==='watched'?'Obejrzane':summary.state==='started'?(summary.count>0?'Ponowne oglądanie':'Oglądane'):'Nierozpoczęte';
    const round=Number(summary.cycle||summary.round)||1;
    return {'Status':state,'Ponowne obejrzenia':round>1?`Runda ${round} · Rewatch ${round-1}`:'Pierwsza runda','Obejrzane odcinki':`${summary.watched}/${summary.total}`};
  }
  async function loadLocalMalView(panel,view,ctx){
    const job=localMalViews.get(panel);if(!job||job.view!==view)return;
    const run=++job.run,capturedToken=token();
    const alive=()=>!malInactive()&&panel.isConnected&&view.isConnected&&localMalViews.get(panel)===job&&job.run===run&&compact(userId())===ctx.userId&&token()===capturedToken&&(ctx.popupCurrent?ctx.popupCurrent():ctx.generation===detailGeneration&&detailId()===ctx.pageId);
    if(!alive())return;
    const id=ctx.seasonId||ctx.catalogId;
    try{
      const data=await readJson(`/MisioFlix/api/viewing-history/${encodeURIComponent(id)}?summaryOnly=true&malId=${encodeURIComponent(ctx.malId)}`);
      if(!alive())return;
      const labels=localMalSummaryLabels(data?.history?.summary);
      for(const cell of view.querySelectorAll('.mf-mal-readonly-cell')){
        cell.querySelector('.mf-mal-local-value')?.remove();
        const key=cell.querySelector('.mf-mal-readonly-label')?.textContent;
        if(labels?.[key])cell.querySelector('.mf-mal-readonly-value')?.before(el('span','mf-mal-local-value',labels[key]));
      }
      const note=panel.querySelector('.mf-mal-local-note');if(note)note.hidden=!labels;
    }catch{/* A missing local snapshot must never hide or overwrite the official MAL values. */}
  }
  let localMalTimer=0;
  function refreshLocalMalViews(){
    window.clearTimeout(localMalTimer);localMalTimer=0;
    if(malInactive())return;
    localMalTimer=window.setTimeout(()=>{
      localMalTimer=0;if(malInactive())return;
      for(const [panel,job] of localMalViews){if(!panel.isConnected||!job.view.isConnected)localMalViews.delete(panel);else void loadLocalMalView(panel,job.view,job.ctx);}
    },350);
  }
  function renderEntry(panel,entry,ctx,fromCache=false,editorOpen=false,notice=''){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('mal.renderEntry');try{
    if(!panel.isConnected||(ctx.popupCurrent?!ctx.popupCurrent():ctx.generation!==detailGeneration||detailId()!==ctx.pageId))return;
    const main=panel.querySelector('.mf-mal-content');main.replaceChildren();
    const data=entry?entryFields(entry):null;
    if(!ctx.popupCurrent)showDetailMalRating(panel,entry,ctx);
    const view=el('div','mf-mal-readonly');view.setAttribute('aria-label','Moje dane MAL');
    // MAL's num_times_rewatched is already the count of REWATCHES.
    // Display it verbatim. Do not add the initial viewing to this field.
    const rewatchCount=data?.timesRewatched ?? null;
    const seasonEpisodeHint=Number.isSafeInteger(ctx.totalEpisodes)&&ctx.totalEpisodes>0
      ? `Łącznie w MAL: ${ctx.totalEpisodes}`
      : ctx.completionOffer&&Number.isSafeInteger(ctx.episodeCount)&&ctx.episodeCount>0
        ? `W sezonie: ${ctx.episodeCount}` : 'Łączna liczba w MAL: brak danych';
    const cells=[
      ['Moja ocena',data?.score>0?`${data.score}/10`:'Bez oceny'],
      ['Status',data?statusLabel(data.status):'Nie dodano do MAL'],
      ['Ponowne obejrzenia',rewatchCount===null?'Brak danych':String(rewatchCount)],
      ['Obejrzane odcinki',data?.episodesWatched===null||!data?'Brak danych':String(data.episodesWatched)]
    ];
    for(const [name,value] of cells){
      const cell=el('div','mf-mal-readonly-cell');cell.append(el('span','mf-mal-readonly-label',name),el('strong','mf-mal-readonly-value',value));
      if(name==='Obejrzane odcinki'&&seasonEpisodeHint)cell.append(el('span','mf-mal-readonly-label',seasonEpisodeHint));
      view.append(cell);
    }
    main.append(view);
    const localNote=el('p','mf-mal-local-note','Fioletowe wartości: aktualne dane MisioFlixa.');localNote.hidden=true;main.append(localNote);
    for(const node of localMalViews.keys())if(!node.isConnected)localMalViews.delete(node);
    localMalViews.set(panel,{view,ctx,run:0});void loadLocalMalView(panel,view,ctx);
    // The user's own MAL data are already identified by the panel title.
    // Avoid repeating the data-source sentence in the compact poster rail.
    if(data&&(data.episodesWatched===null||data.timesRewatched===null||
      (data.status==='completed'&&data.episodesWatched===0))){
      const warning=el('p','mf-mal-summary mf-mal-counter-warning',
        'Uwaga: liczniki mogą być niepełne (np. ukończone anime z 0 odcinków). Nie są wysyłane do MAL, dopóki ręcznie ich nie zmienisz.');
      main.append(warning);
    }
    const actionsOutside=el('div','mf-mal-view-actions');
    const refresh=el('button','mf-mal-action-secondary','Odśwież z MAL');refresh.type='button';
    const liveMessage=el('span','mf-mal-save-message',notice);liveMessage.setAttribute('role','status');
    actionsOutside.append(refresh,liveMessage);main.append(actionsOutside);
    // v0.4.40: diagnostic UI removed after confirming the API field mapping.
    const editor=el('details','mf-mal-editor');editor.open=Boolean(editorOpen);
    const toggle=el('summary','mf-mal-editor-toggle','Edytuj MAL');editor.append(toggle);
    const status=makeSelect(statuses,ctx.completionOffer?'completed':data?.status||'plan_to_watch');
    const scores=[['0','Bez oceny'],...Array.from({length:10},(_,i)=>[String(i+1),`${i+1}/10`])];
    const score=makeSelect(scores,data?.score||0);
    const episodes=el('input');episodes.type='number';episodes.min='0';episodes.max='9999';episodes.step='1';episodes.value=data?.episodesWatched===null||!data?'':String(data.episodesWatched);
    const rewatches=el('input');rewatches.type='number';rewatches.min='0';rewatches.max='9999';rewatches.step='1';rewatches.value=data?.timesRewatched===null||!data?'':String(data.timesRewatched);
    // Never echo server-supplied counters back unless the user edited the field.
    // A legacy service could deserialize missing MAL values as 0: this protects
    // real MAL history even when the current UI displays that incorrect 0.
    let episodesEdited=false,rewatchesEdited=false;
    episodes.addEventListener('input',()=>{episodesEdited=true;});
    rewatches.addEventListener('input',()=>{rewatchesEdited=true;});
    const form=el('form','mf-mal-form');form.append(
      inputRow('Status',status),inputRow('Ocena',score),
      inputRow(seasonEpisodeHint?`Obejrzane odcinki (${seasonEpisodeHint})`:'Obejrzane odcinki',episodes,'Puste pole = nie zmieniaj licznika MAL. Wpisz 0 tylko, gdy świadomie chcesz go wyzerować.'),
      inputRow('Ponowne pełne obejrzenia',rewatches,'MAL liczy tylko powtórki, nie pierwsze obejrzenie. Puste pole = bez zmiany.')
    );
    const saveArea=el('div','mf-mal-detail-actions');
    const save=el('button','mf-mal-action','Zapisz w MAL');save.type='submit';
    const message=el('span','mf-mal-save-message');message.setAttribute('role','status');
    saveArea.append(save,message);form.append(saveArea);editor.append(form);main.append(editor);
    const isSame=()=>panel.isConnected&&(ctx.popupCurrent?ctx.popupCurrent():ctx.generation===detailGeneration&&currentUser===ctx.userId);
    form.addEventListener('submit',async event=>{
      event.preventDefault();if(!form.isConnected||!isSame()||save.disabled)return;
      const optionalInput=(element,edited)=>!edited||element.value.trim()===''?null:Number(element.value);
      const fields=[Number(score.value),optionalInput(episodes,episodesEdited),optionalInput(rewatches,rewatchesEdited)];
      if(!Number.isSafeInteger(fields[0])||fields[0]<0||fields[0]>10||
        fields.slice(1).some(v=>v!==null&&(!Number.isSafeInteger(v)||v<0||v>9999))){
        message.textContent='Nieprawidłowe wartości.';return;
      }
      save.disabled=true;refresh.disabled=true;message.textContent='Zapisywanie…';
      try{
        const answer=await request('/update','POST',{catalogId:ctx.catalogId,seasonId:ctx.seasonId||null,status:status.value,score:fields[0],episodesWatched:fields[1],timesRewatched:fields[2]});
        const result=answer&&typeof answer==='object'?answer:{status:status.value,score:fields[0],episodesWatched:fields[1],timesRewatched:fields[2]};
        if(isSame()){
          storeVisible(ctx.userId,ctx.malId,result);
          window.dispatchEvent(new Event('misioflix-watchlist-mal-changed'));
          applySavedDetailEntry(ctx,result);
          ctx.completionOffer=false;
          renderEntry(panel,result,ctx,false,false,'Zapisano w MyAnimeList.');
          showMalSaveToast('✓ Zapisano zmiany w MyAnimeList');
          ctx.popupOnSaved?.();
        }
      }catch(e){message.textContent=e.message||'Błąd zapisu w MAL';}
      finally{save.disabled=false;refresh.disabled=false;}
    });
    refresh.addEventListener('click',async()=>{
      if(!isSame()||refresh.disabled)return;
      refresh.disabled=true;save.disabled=true;liveMessage.textContent='Sprawdzanie MAL…';
      try{
        const result=await request(`/item?catalogId=${ctx.catalogId}${ctx.seasonId?'&seasonId='+ctx.seasonId:''}&refresh=true`);
        if(result.connected&&isSame()){
          ctx.totalEpisodes=result.totalEpisodes;
          storeVisible(ctx.userId,ctx.malId,result.entry);
          window.dispatchEvent(new Event('misioflix-watchlist-mal-changed'));
          applySavedDetailEntry(ctx,result.entry);
          renderEntry(panel,result.entry,ctx,false,editor.open,'Odświeżono z MyAnimeList.');
        }else liveMessage.textContent='MAL nie jest połączony.';
      }catch(e){liveMessage.textContent=e.message;}
      finally{refresh.disabled=false;save.disabled=false;}
    });
  }finally{mfPerfEnd243?.();}}
  // Read only the selected anime when its preview opens. The existing item
  // endpoint shares its server-side cache with Details; no per-card MAL reads.
  window.MisioFlixMountPopupMal=async(host,item,alive,options={})=>{
    const uid=compact(userId()),capturedToken=token(),id=compact(item.id);
    const current=()=>host.isConnected&&alive()&&compact(userId())===uid&&token()===capturedToken;
    if(!valid(uid)||!valid(id)||!capturedToken||!current())return;
    const panel=el('section','mf-mal-detail-panel mf-mal-popup-panel');
    const title=el('h3','mf-mal-popup-title','Moje MyAnimeList');
    const content=el('div','mf-mal-content');panel.append(title,content);host.append(panel);
    let pending=false;
    async function load(){
      if(!current()||pending)return;
      pending=true;content.textContent='Wczytywanie danych MAL…';
      try{
        let catalogId=id,seasonId='';
        if(item.type==='Season'){
          const metadata=await readJson(`/Users/${uid}/Items/${id}`);
          if(!current())return;
          if(compact(metadata.Id)!==id||metadata.Type!=='Season'||!valid(metadata.SeriesId))throw Error('Nie można ustalić sezonu.');
          catalogId=compact(metadata.SeriesId);seasonId=id;
        }
        const query=`catalogId=${catalogId}${seasonId?'&seasonId='+seasonId:''}`;
        // /item itself verifies the user's library and MAL ID from NFO.
        const data=await request(`/item?${query}&refresh=false`);
        if(!current())return;
        const malId=Number(data?.malId);
        if(!data.connected){content.textContent='MAL nie jest połączony z tym użytkownikiem.';return;}
        if(!Number.isSafeInteger(malId)||malId<=0)throw Error('Brak MAL ID w NFO.');
        rememberBinding(uid,seasonId||catalogId,malId);storeVisible(uid,malId,data.entry);
        const ctx={catalogId,seasonId,malId,userId:uid,sessionKey:`${uid}:${id}`,popupCurrent:current,
          completionOffer:options.completionOffer===true,episodeCount:item.episodeCount,totalEpisodes:data.totalEpisodes,popupOnSaved:options.onSaved};
        if(options.completionOffer===true)renderEntry(panel,data.entry,ctx,false,true);
        else if(options.editorOpen===true)renderEntry(panel,data.entry,ctx,false,true);
        else renderEntry(panel,data.entry,ctx,false,false);
      }catch(error){if(current()){
        content.textContent=error.message||'Nie można odczytać MAL.';
        const retry=el('button','mf-mal-action-secondary','Spróbuj ponownie');retry.type='button';
        retry.addEventListener('click',()=>void load());content.append(retry);
      }}finally{pending=false;}
    }
    await load();
  };
  // Stable lookup state, keyed by the authenticated Jellyfin user AND media item.
  // A panel disappearing during React reconciliation must not launch the same
  // catalogue/MAL queries again. Only a deliberate Retry/Refresh can retry errors.
  function applySavedDetailEntry(ctx,entry){
    for(const session of detailSessions.values()){
      if(session.userId!==ctx.userId||session.animeVerified!==true||session.malId!==ctx.malId)continue;
      session.savedRevision=(session.savedRevision||0)+1;
      session.entry=entry;session.fromCache=false;session.phase='ready';session.at=Date.now();
      if(ctx.popupCurrent)paintSession(session);
    }
  }
  function newDetailSession(uid,id){
    const key=`${uid}:${id}`;
    let session=detailSessions.get(key);
    if(!session){
      session={key,userId:uid,id,phase:'idle',message:'Sprawdzanie MAL ID z NFO…',at:0,
        malId:null,entry:null,fromCache:false,catalogId:'',seasonId:'',animeVerified:false,promise:null};
      detailSessions.set(key,session);
    }
    return session;
  }
  async function readJson(url){
    const controller=new AbortController();
    const timeout=window.setTimeout(()=>controller.abort(),30000);
    try{
      const response=await fetch(url,{headers:headers(),cache:'no-store',signal:controller.signal});
      if(!response.ok){
        const where=url.includes('/MisioFlix/api/mal/resolve')?'identyfikatora MAL z NFO':'szczegółów Jellyfin';
        let message='';
        try{const failure=await response.json();message=String(failure?.error||'').slice(0,160);}catch{}
        throw new Error(message||`HTTP ${response.status} przy odczycie ${where}`);
      }
      return await response.json();
    }catch(error){
      if(error?.name==='AbortError')throw new Error('Przekroczono 30 s oczekiwania na odpowiedź Jellyfin');
      throw error;
    }finally{window.clearTimeout(timeout);}
  }
  function paintSession(session){
    if(session.key!==currentDetailKey || session.id!==detailId() || currentUser!==session.userId ||
       !detailPanel?.isConnected)return;
    const panel=detailPanel;
    const content=panel.querySelector('.mf-mal-content');
    if(!content)return;
    // The panel is never visible until the authenticated NFO anime-root
    // classification has positively identified the item as anime. Keep the
    // hidden shell mounted to avoid a MutationObserver remount/request loop.
    if(session.phase==='irrelevant'||session.animeVerified!==true){panel.hidden=true;return;}
    panel.hidden=false;
    if(session.phase==='ready'){
      const ctx={catalogId:session.catalogId,seasonId:session.seasonId,
        seasonNumber:session.seasonNumber,malId:session.malId,totalEpisodes:session.totalEpisodes,
        generation:detailGeneration,pageId:session.id,userId:session.userId,sessionKey:session.key};
      renderEntry(panel,session.entry,ctx,session.fromCache);
      return;
    }
    content.replaceChildren(el('p','mf-mal-message',session.message));
    if(session.phase==='disconnected'){
      const a=el('a','mf-mal-link','Połącz konto MAL na stronie głównej');a.href='#/home';content.append(a);
    }
    if(session.phase==='error'||session.phase==='missing'){
      const retry=el('button','mf-mal-action-secondary','Ponów sprawdzanie');retry.type='button';
      retry.addEventListener('click',()=>startDetailRead(session,true));content.append(retry);
    }
  }
  function updateSession(session,phase,message,more){
    if(detailSessions.get(session.key)!==session)return;
    session.phase=phase;session.message=message;
    if(more)Object.assign(session,more);
    if(phase!=='loading')session.at=Date.now();
    paintSession(session);
  }
  function startDetailRead(session,retry=false){
    if(session.phase==='loading')return session.promise;
    if(!retry && session.phase!=='idle' &&
       (session.phase!=='ready' || Date.now()-session.at<cacheTime))return session.promise;
    const uid=session.userId,id=session.id;
    updateSession(session,'loading','Sprawdzanie MAL ID z NFO…');
    // Set the state synchronously, before any asynchronous work or DOM mutation.
    // The promise is shared even when the view is removed/recreated several times.
    const run=(async()=>{
      try{
        const metadata=await readJson(`/Users/${uid}/Items/${id}`);
        if(!['Series','Season','Movie'].includes(metadata.Type)){
          updateSession(session,'irrelevant','');return;
        }
        const catalogId=metadata.Type==='Season'?compact(metadata.SeriesId):id;
        const seasonId=metadata.Type==='Season'?id:'';
        if(!valid(catalogId))throw new Error('Brak identyfikatora nadrzędnej serii w Jellyfin');
        // Classification is based on the SAME authenticated AnimeRoot/NFO check
        // used for native Jellyfin card overlays, not a title or genre guess.
        // A normal film/series must never display a MAL panel or MAL error.
        const overlays=await readJson(`/MisioFlix/api/overlays?ids=${id}`);
        const overlay=Array.isArray(overlays)?overlays.find(item=>compact(item.id)===id):null;
        if(!overlay||overlay.anime!==true){
          updateSession(session,'irrelevant','');return;
        }
        updateSession(session,'loading','Sprawdzanie MAL ID z NFO…',{animeVerified:true});
        const target=await readJson(`/MisioFlix/api/mal/resolve?catalogId=${catalogId}${seasonId?'&seasonId='+seasonId:''}`);
        if(!target?.anime){
          updateSession(session,'irrelevant','');return;
        }
        const malId=Number(target.malId);
        if(!Number.isSafeInteger(malId)||malId<=0){
          updateSession(session,'missing',seasonId?
            'Ten sezon nie ma MAL ID w season.nfo.':'Ten tytuł nie ma MAL ID w NFO.');return;
        }
        const numberRaw=metadata.Type==='Season'?
          (metadata.IndexNumber??overlay.malSeasonNumber):null;
        const seasonNumber=numberRaw!==null&&numberRaw!==undefined&&numberRaw!==''&&
          Number.isInteger(Number(numberRaw))&&Number(numberRaw)>=0?Number(numberRaw):null;
        Object.assign(session,{catalogId,seasonId,seasonNumber,malId});
        rememberBinding(uid,seasonId||catalogId,malId);
        updateSession(session,'loading','Sprawdzanie połączenia MyAnimeList…');
        const c=await connectionStatus();
        if(!c.connected){
          updateSession(session,'disconnected','MAL nie jest połączony z tym użytkownikiem Jellyfin.');return;
        }
        const cached=loadCache(uid,malId);
        if(cached&&Date.now()-cached.at<cacheTime){
          updateSession(session,'ready','',{entry:cached.entry,fromCache:true});
          ensureIndexFromSelectedAnime(uid);
          // The browser cache may outlive a NAS restart. Populate the server's
          // own user-scoped MAL cache via the normal cached item endpoint once.
          try{
            const revision=session.savedRevision||0;
            const fresh=await request(`/item?catalogId=${catalogId}${seasonId?'&seasonId='+seasonId:''}&refresh=false`);
            if(fresh.connected&&compact(userId())===uid&&(session.savedRevision||0)===revision){storeVisible(uid,malId,fresh.entry);updateSession(session,'ready','',{entry:fresh.entry,fromCache:false,totalEpisodes:fresh.totalEpisodes});}
          }catch{/* Keep the visible cached entry when MAL is unavailable. */}
          return;
        }
        updateSession(session,'loading','Wczytywanie danych tego anime z MyAnimeList…');
        const revision=session.savedRevision||0;
        const data=await request(`/item?catalogId=${catalogId}${seasonId?'&seasonId='+seasonId:''}&refresh=false`);
        if((session.savedRevision||0)!==revision)return;
        if(!data.connected){
          updateSession(session,'disconnected','MAL został odłączony. Połącz konto ponownie.');return;
        }
        storeVisible(uid,malId,data.entry);
        updateSession(session,'ready','',{entry:data.entry,fromCache:false,totalEpisodes:data.totalEpisodes});
        ensureIndexFromSelectedAnime(uid);
      }catch(error){
        if(session.phase==='ready'&&session.savedRevision)return;
        updateSession(session,'error','Nie udało się sprawdzić tego anime: '+
          (error?.message||'nieznany błąd')+'. Ponowienie następuje tylko po naciśnięciu przycisku.');
      }
    })();
    session.promise=run;
    return run;
  }
  function mountDetails(page,id){
    const uid=currentUser;
    if(!valid(uid))return;
    const session=newDetailSession(uid,id);
    const panel=el('section','mf-mal-detail-panel');
    panel.hidden=true; // No loading flash on ordinary movies/series before verification.
    panel.setAttribute('aria-label','Moja lista anime na MyAnimeList');
    const mobileToggle=el('button','mf-mal-mobile-toggle','MAL');
    mobileToggle.type='button';mobileToggle.setAttribute('aria-expanded','false');
    const detailsContent=el('div','mf-mal-content');
    detailsContent.id='mf-mal-detail-'+id;
    mobileToggle.setAttribute('aria-controls',detailsContent.id);
    panel.dataset.mfExpanded='false';
    mobileToggle.addEventListener('click',()=>{
      const expanded=panel.dataset.mfExpanded!=='true';
      panel.dataset.mfExpanded=String(expanded);
      mobileToggle.setAttribute('aria-expanded',String(expanded));
    });
    panel.append(mobileToggle,el('h3','','Moje MyAnimeList'),detailsContent);
    const rail=page.querySelector('.mf-detail-poster-rail');
    const host=rail||page.querySelector('.mf-detail-main')||page.querySelector('.detailPagePrimaryContent');
    if(!host)return;
    // Rail order is poster → Continue Watching → MAL. Do not move the player.
    if(rail?.querySelector('.mf-viewing-history'))rail.insertBefore(panel,rail.querySelector('.mf-viewing-history'));
    else if(rail)rail.append(panel);
    else{
      const seriesSections=host.querySelector('.mf-detail-series-sections');
      host.insertBefore(panel,seriesSections||null);
    }
    detailGeneration++;detailPanel=panel;currentDetail=id;currentDetailKey=session.key;
    paintSession(session);
    void startDetailRead(session);
  }
  function clearHeaderForPreviousDetail(){
    document.querySelectorAll('#itemDetailPage.mf-detail-mal-rating').forEach(p=>{
      p.classList.remove('mf-detail-mal-rating');p.removeAttribute('data-mf-mal-watch');
      p.removeAttribute('data-mf-mal-frame');p.removeAttribute('data-mf-mal-pause');
      p.querySelector('.mf-detail-mal-badge')?.remove();
    });
  }
  function syncDetails(){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('mal.syncDetails');try{
    const id=detailId();const page=id?detailPage(id):null;
    if(!id||!page){
      if(currentDetail){clearMalEpisodeFrames();detailGeneration++;currentDetail='';currentDetailKey='';detailPanel=null;clearHeaderForPreviousDetail();}
      return;
    }
    if(currentDetail===id&&detailPanel?.isConnected&&detailPanel.closest('#itemDetailPage')===page)return;
    clearMalEpisodeFrames();
    if(detailPanel?.isConnected)detailPanel.remove();
    clearHeaderForPreviousDetail();
    mountDetails(page,id);
  }finally{mfPerfEnd243?.();}}
  let fullMalTick=true;
  const dirtyMalCards=new Set();
  const malCardSelector='.mf-home-poster[data-mf-item-id], .card[data-mf-card="1"][data-mf-anime="1"]';
  const malPaintStats={partial:0,full:0,candidates:0,ignoredOwnedUi:0,unchangedResume:0,ignoredDecoration:0,ignoredUnrelated:0};
  window.MisioFlixMalPaintStats=()=>({...malPaintStats});
  function tick(){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('mal.tick');try{
    timer=0;const previousUser=currentUser,previousScope=currentConnectionScope;onUserSwitch();
    if(malInactive()){fullMalTick=true;dirtyMalCards.clear();return;}
    const partial=!fullMalTick&&previousUser===currentUser&&previousScope===currentConnectionScope;
    const candidates=[...dirtyMalCards];dirtyMalCards.clear();fullMalTick=false;
    if(partial){malPaintStats.partial++;malPaintStats.candidates+=candidates.length;decorateMalCards(candidates);void refreshMalResume();void archivePulse();return;}
    malPaintStats.full++;
    mountHomeButton();
    syncDetails();
    decorateMalCards();
    decorateMalEpisodeFrames();
    void refreshMalResume(); // Display-only Jellyfin read; does not touch MAL.
    void archivePulse();
  }finally{mfPerfEnd243?.();}}
  function schedule(partial=false){
    if(malInactive()){onUserSwitch();fullMalTick=true;dirtyMalCards.clear();if(timer){window.clearTimeout(timer);timer=0;}return;}
    if(partial!==true)fullMalTick=true;if(timer)return;timer=window.setTimeout(tick,180);
  }
  function init(){
    if(observing)return;observing=true;
    const mo=new (window.MisioFlixBodyObserver||MutationObserver)(changes=>{const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.observerStart?.('mal.MutationObserver.1',changes);try{
      if(malInactive()){schedule();return;}
      // Own modal/form updates are not Jellyfin navigation.
      const relevant=changes.filter(c=>c.type==='childList' &&
        !(c.target?.nodeType===1 && c.target.closest('.mf-mal-detail-panel, .mf-mal-modal-overlay')));
      if(!relevant.length)return;
      // Both carousel types and both listing popouts use the same owned
      // poster renderer. Native/details/search/history keep the full path.
      const ownedSurface='.mf-own-library-grid,#mf-home-0412 .mf-home-shelf-scroll,.mf-home-recommendation-dialog:not(.mf-home-history-dialog):not(.mf-viewing-dialog) .mf-home-recommendation-grid';
      const leafUI='.mf-own-library-root .mf-home-search-status,#mf-diagnostics-recorder,.mf-home-card-info-button,.mf-home-genre,.mf-language-flags';
      const decoration='.mf-home-mal-score,.mf-home-stat-number,.mf-mal-score-number,.mf-mal-rating-paw,.mf-local-watch-badge,.mf-language-flags';
      const effective=relevant.filter(c=>{const target=c.target;
        if(target?.closest?.(decoration)){malPaintStats.ignoredDecoration++;return false;}
        const nodes=[...c.addedNodes||[],...c.removedNodes||[]];
        if(nodes.length&&nodes.every(n=>n.nodeType===1&&n.matches?.(decoration))){malPaintStats.ignoredDecoration++;return false;}
        if(target?.closest?.(ownedSurface))return true;if(target?.closest?.(leafUI)){malPaintStats.ignoredOwnedUi++;return false;}return true;});
      if(!effective.length)return;
      const outside=effective.filter(c=>!c.target?.closest?.(ownedSurface));
      if(outside.length){
        const relevantSelector=malCardSelector+',#itemDetailPage,.detailPagePrimaryContainer,.mf-home-hero,.mf-home-folder-buttons,.mf-home-mal-button,.card,.listItem,.episodeCard,.mf-home-resume-card';
        const touches=node=>node?.nodeType===1&&(node.matches?.(relevantSelector)||node.querySelector?.(relevantSelector));
        // On owned pages only, skip unrelated text/admin/toolbar changes.
        // Any route change, native card/detail change or removal of the MAL
        // button retains the full path; ambiguous native routes are untouched.
        const owned=document.querySelector('.mf-own-library-root,#mf-home-0412,.mf-home-recommendation-dialog');
        if(!owned||!/^#\/home(?:\?|$)/i.test(location.hash||'')||outside.some(c=>c.target?.closest?.(relevantSelector)||[...c.addedNodes||[],...c.removedNodes||[]].some(touches))){schedule();return;}
        malPaintStats.ignoredUnrelated+=outside.length;
      }
      for(const change of effective)for(const node of change.addedNodes||[]){
        if(node.nodeType!==1)continue;
        if(node.matches?.(malCardSelector))dirtyMalCards.add(node);
        for(const card of node.querySelectorAll?.(malCardSelector)||[])dirtyMalCards.add(card);
      }
      if(dirtyMalCards.size>256){dirtyMalCards.clear();schedule();}
      else if(dirtyMalCards.size)schedule(true);
    }finally{mfPerfEnd243?.();}});
    mo.observe(document.body,{childList:true,subtree:true});
    ['hashchange','popstate'].forEach(e=>window.addEventListener(e,malResumeNavigation));
    window.addEventListener('pageshow',invalidateMalResume);
    window.addEventListener('misioflix-player-returned',()=>{invalidateMalResume();refreshLocalMalViews();});
    document.addEventListener('visibilitychange',()=>{if(!document.hidden)invalidateMalResume();else schedule();});
    window.addEventListener('misioflix-local-watch-changed',invalidateMalResume);
    window.addEventListener('misioflix-resume-changed',invalidateMalResume);
    document.addEventListener('ended',event=>{if(event.target?.tagName==='VIDEO')invalidateMalResume();},true);
    document.addEventListener('click',event=>{
      if(event.target?.closest?.('.btnPlaystate,[data-action="markplayed"],[data-action="markunplayed"]'))
        setTimeout(invalidateMalResume,900);
    },true);
    document.addEventListener('click',event=>{
      const target=event.target?.nodeType===1?event.target:null;
      const row=target?.closest?.('#itemDetailPage #listChildrenCollapsible .mf-mal-episode-row');
      if(!row||!target.closest('button,[role="button"]'))return;
      const session=detailSessions.get(`${currentUser}:${currentDetail}`);
      if(!session?.catalogId)return;
      // Re-read Jellyfin metadata after the native button acts. This only
      // refreshes the visual state; it does not invoke a watched/MAL mutation.
      window.setTimeout(()=>{
        const index=malEpisodeIndexes.get(`${session.userId}:${session.seasonId||session.catalogId}`);
        if(index)index.at=0;
        invalidateMalResume();
      },800);
    },true);
    window.addEventListener('misioflix-local-watch-changed',refreshLocalMalViews);
    window.addEventListener('pageshow',refreshLocalMalViews);
    document.addEventListener('visibilitychange',refreshLocalMalViews);
    window.addEventListener('misioflix-mal-cache-changed',schedule);
    window.addEventListener('misioflix-mal-binding-ready',schedule);
    window.addEventListener('misioflix-mal-updated',()=>{
      connection=null;connectionPromise=null;detailSessions.clear();detailGeneration++;indexRequestedUser='';detailPanel?.remove();
      detailPanel=null;currentDetail='';currentDetailKey='';schedule();
    });
    schedule();
  }
  if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',init,{once:true});else init();
})();
