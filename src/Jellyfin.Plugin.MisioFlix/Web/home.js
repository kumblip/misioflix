/* MisioFlix 0.4.29: user-scoped home and independent BoxSet collection shelf.
 * Native Home shell plus opt-in independent library subpages (0.4.249).
 * Requires the user to set native home slots to "Brak" in Jellyfin preferences.
 */
(() => {
  'use strict';
  if (window.__MISIOFLIX_HOME_0424__) return;
  window.__MISIOFLIX_HOME_0424__ = true;
  window.__MISIOFLIX_DIAGNOSTICS_HOME_VERSION__ = '0.4.143.0';

  const API = '/MisioFlix/api';
  const SHELF_LIMIT = 10; // Initial tiles per library and recommendation rail.
  const SHELF_MORE_LIMIT = 25; // Subsequent infinity-scroll pages; never changes the first ten.
  const RANDOM_LIMIT = 5;
  // Adaptive speculation only: never change the visible render window, card
  // styling, priority reads or the bilateral minimum data buffer.
  const adaptiveMetrics={longTasks:0,slowPaints:0,slowReads:0,dataConstrained:0,posterDeferred:0,warmupDeferred:0,longFrames:0,railConstrained:0,railResumed:0,cpuHoldActivations:0,cpuHoldExtendedMs:0,posterSrcAssignments:0,posterPoolInvalidated:0};
  let adaptiveCpuUntil=0,adaptiveNetUntil=0,adaptiveLastLong=-Infinity,adaptiveObserver=null,adaptiveFrameObserver=null;
  function extendCpuHold(now,ms){const before=Math.max(now,adaptiveCpuUntil),until=Math.max(before,now+ms);if(until>before){if(adaptiveCpuUntil<=now)adaptiveMetrics.cpuHoldActivations++;adaptiveMetrics.cpuHoldExtendedMs+=until-before;adaptiveCpuUntil=until;}}
  function adaptiveNoteCpu(duration,kind='longtask'){
    if(document.hidden||!Number.isFinite(duration)||duration<50)return;
    const now=Date.now();
    adaptiveMetrics[kind==='paint'?'slowPaints':'longTasks']++;
    if(duration>=80||now-adaptiveLastLong<1000)extendCpuHold(now,duration>=120?3000:1500);
    adaptiveLastLong=now;
  }
  // LoAF reports style/layout/paint stalls as well as script execution.
  // Keep its streak separate from Long Tasks so the same stall is not counted
  // as two consecutive events. A single severe frame can defer speculation.
  let adaptiveLastFrame=-Infinity;
  function adaptiveNoteFrame(duration,blocking){
    if(document.hidden||!Number.isFinite(duration)||duration<50)return;
    adaptiveMetrics.longFrames++;
    const now=Date.now();
    if(duration>=100||blocking>=50||(duration>=65&&now-adaptiveLastFrame<1000)){
      extendCpuHold(now,duration>=150?3000:1500);
    }
    adaptiveLastFrame=now;
  }
  function adaptiveNoteRead(duration){
    if(document.hidden||!Number.isFinite(duration)||duration<600)return;
    adaptiveMetrics.slowReads++;adaptiveNetUntil=Math.max(adaptiveNetUntil,Date.now()+Math.min(5000,Math.max(1500,duration*2)));
  }
  function adaptiveDelay(){return Math.max(0,adaptiveCpuUntil-Date.now(),adaptiveNetUntil-Date.now());}
  function adaptiveStats(){return {...adaptiveMetrics,posterVisibility:visiblePosterLoader?.stats?.()||null,posterUpgrades:posterUpgradeLoader?.stats?.()||null,posterBudget:posterBudget?.stats?.()||null,observer:!!adaptiveObserver,frameObserver:!!adaptiveFrameObserver,cpuHoldMs:Math.max(0,adaptiveCpuUntil-Date.now()),readHoldMs:Math.max(0,adaptiveNetUntil-Date.now()),saveData:navigator.connection?.saveData===true};}
  function startAdaptiveObserver(){
    if(typeof PerformanceObserver!=='function')return;
    if(PerformanceObserver.supportedEntryTypes?.includes('longtask'))try{
      const observer=new PerformanceObserver(list=>{for(const entry of list.getEntries())adaptiveNoteCpu(entry.duration);});
      observer.observe({entryTypes:['longtask']});adaptiveObserver=observer;
    }catch{/* No continuous animation loop on browsers without Long Tasks. */}
    if(PerformanceObserver.supportedEntryTypes?.includes('long-animation-frame'))try{
      const observer=new PerformanceObserver(list=>{for(const entry of list.getEntries())adaptiveNoteFrame(entry.duration,entry.blockingDuration);});
      observer.observe({entryTypes:['long-animation-frame']});adaptiveFrameObserver=observer;
    }catch{/* Existing Long Task / measured render-window fallback remains. */}
  }

  let homeRoot = null;
  let homeHost = null;
  let owner = '';
  let homeViewIdentity='',homeCacheIdentity='';
  let epoch = 0;
  let mounting = false;
  let resumeData = {items: [], hidden: []};
  let showHiddenResume = false;
  let librariesCache = [];
  let discoveryRefs = null;
  let recommendationRows = new Map();
  let recommendationInitialized = false;
  let recommendationCatalogGeneration=0;
  let recommendationIncludeAnime = true;
  let recommendationAudioMode = 'default'; // Inherit each carousel's saved audio selection.
  let recommendationSubtitlesMode = 'default'; // Inherit each carousel's saved subtitle selection.
  let recommendationWatchMode = 'all';
  let recommendationWatchSnapshot = null;
  let recommendationWatchPending = null;
  let recommendationWatchError = false;
  let librariesReadyPromise = null;
  let recommendationPresets = [];
  let defaultRecommendationPresets=[];
  let recommendationGenreOptions=new Map();
  let recommendationCatalogReady=false;
  let homePreferences={pins:[],genres:[],libraries:null,genreOrder:[]};
  let libraryChoices=[],libraryChoicesReady=false,libraryObserver=null;
  let libraryFilters={audio:"default",subtitles:"default",watch:"all"},libraryFilterIndex=null;
  let homePreferencesReady=false,homePreferencesBusy=false,homePreferencesPromise=null;
  let genrePicker=null;
  let recommendationCandidates = [];
  let recommendationSeasonGenres = new Map();
  let recommendationObserver = null;
  // v0.4.140: bounded per-Home cache. Never share tiles across user sessions,
  // and revalidate with the authenticated Jellyfin endpoint after the TTL.
  // This bounded cache is for individually hydrated cards, not the United catalogue.
  // Its byte estimate is not a total browser JS heap limit.
  const recommendationCardCache = new Map();
  const RECOMMENDATION_CARD_BYTES=24*1024*1024;
  const recommendationCardInFlight = new Map();
  const RECOMMENDATION_CARD_TTL_MS = 45_000;
  const RECOMMENDATION_CARD_CACHE_LIMIT = 4096;
  let recommendationCardGeneration = 0;
  let recommendationGenresById = new Map();
  let recommendationAnimeIds = new Set();
  function clearRecommendationCardCache(){
    recommendationCardGeneration++;
    recommendationCardCache.clear();recommendationCardInFlight.clear();
    for(const job of recommendationCardQueue.splice(0))job.resolve();
  }
  let processedGenreLink = '';
  const catalogSchemaVersion = 'v14-atomic-language-revision'; // Bust stale classifications and audio flags.
  let libraryPathsRevision = ''; // Reported by the authenticated server on /home/libraries.
  let languageIndexRevision=null;
  function setLanguageIndexRevision(revision){
    if(typeof revision!=='string'||!/^\d+$/.test(revision)||languageIndexRevision===revision)return false;
    const committedUnited=typeof unitedState!=='undefined'&&unitedApplying&&unitedState?.store.ready();
    const oldScope=committedUnited?catalogFullKey('proposals'):null;
    if(!committedUnited&&typeof clearRetainedHome==='function'&&typeof retainedShelves!=='undefined')clearRetainedHome(true);
    languageIndexRevision=revision;
    if(committedUnited&&oldScope&&typeof retainedShelves!=='undefined'){
      const nextScope=catalogFullKey('proposals'),identity=registryIdentity();
      // Retain order/scroll (not old metadata). United generations still
      // re-evaluate membership on restore. Legacy entries keep their old scope.
      if(retainedView?.identity===identity&&retainedView.scope===oldScope)retainedView.scope=nextScope;
      for(const entry of retainedShelves.values())if(entry.unitedRevision&&entry.identity===identity&&entry.scope===oldScope){entry.scope=nextScope;entry.languageRevision=revision;}
    }
    if(typeof unitedState!=='undefined'&&!unitedApplying&&unitedState?.store.ready()&&unitedState.store.header().languageRevision!==revision)invalidateUnitedAccess();
    // Native cards and Home use the same index generation, even after an admin refresh.
    if(typeof window.dispatchEvent==='function'&&typeof CustomEvent==='function')window.dispatchEvent(new CustomEvent('misioflix-language-index-revision',{detail:{revision,unitedCommitted:!!committedUnited}}));
    return true;
  }
  function catalogScope(){
    const client = window.ApiClient || window.ConnectionManager?.getApiClient?.();
    const userId = client?.getCurrentUserId?.();
    const serverId = typeof client?.serverId === 'function' ? client.serverId() : client?.serverId;
    return currentToken() && validId(userId) && validId(serverId)
      ? compactId(serverId) + ':' + compactId(userId) + ':' + catalogSchemaVersion + ':' + libraryPathsRevision + ':flags:' + (languageIndexRevision??'unknown') : '';
  }
  function catalogFullKey(libraryId){
    const scope = catalogScope();
    const lib = libraryId==='proposals' ? 'proposals' : validId(libraryId) ? compactId(libraryId) : 'all';
    return scope ? scope + ':' + lib : '';
  }
  function accessMatchesRegistry(answer,registryRows){
    if(!answer||!Array.isArray(registryRows))return false;
    const signature=xs=>JSON.stringify(xs.map(x=>[compactId(x.id),x.category,String(x.catalogRevision||''),String(x.animeRole||''),String(x.name||''),String(x.href||''),x.catalogSync===true,x.startupCatalog===true]).sort((a,b)=>a[0].localeCompare(b[0])));
    return signature(answer.libraries)===signature(registryRows);
  }
  function readOwnCatalog(lib){
    return unitedCatalog('own',lib.id).then(data=>{if(!data)throw Error('Biblioteka nie jest jeszcze kompletna w United');return data;});
  }
  const rows = new Map();
  // User-isolated preview data, scoped to this browser session. No Jellyfin writes.
  const homeCollectionPreviewCache = new Map();
  const homeCollectionPreviewLoading = new Set();
  const homeCollectionPreviewQueue = [];
  let homeCollectionPreviewActive = 0;
  let homeCollectionPreviewObserver = null;
  const own = (t, cls, value) => {
    const e = document.createElement(t);
    if (cls) e.className = cls;
    if (value !== undefined) e.textContent = String(value);
    return e;
  };
  const set = (node, attr, val) => { node.setAttribute(attr, String(val)); return node; };
  const append = (node, ...children) => { for (const child of children) node.appendChild(child); return node; };
  const validId = value => /^[0-9a-f]{32}$/i.test(String(value || '').replace(/-/g, ''));
  const compactId = value => String(value || '').replace(/-/g, '').toLowerCase();
  const currentToken = () => {
    const api = window.ApiClient || window.ConnectionManager?.getApiClient?.();
    const token = api ? (typeof api.accessToken === 'function' ? api.accessToken() : api.accessToken) : '';
    return typeof token === 'string' ? token : '';
  };
  const currentUserId = () => {
    const api = window.ApiClient || window.ConnectionManager?.getApiClient?.();
    const id = api && typeof api.getCurrentUserId === 'function' ? api.getCurrentUserId() : '';
    return validId(id) ? compactId(id) : '';
  };
  // The actual Jellyfin 12.4 Favorites header is href="#/home?tab=1".
  // Only tab=0 (or the default home route) may receive our custom shelves.
  function homeRouteFor(hash){
    if(!/^#\/(?:home)?(?:\?|$)/i.test(hash || '#/'))return false;
    try{
      const query=String(hash||'').split('?')[1]||'';
      const tab=new URLSearchParams(query).get('tab');
      return tab===null || tab==='0';
    }catch{return false;}
  }
  const homeRoute = () => homeRouteFor(window.location.hash || '#/');
  // A dedicated, paged collection directory. It is a distinct home subroute,
  // not an anchor to the carousel and not Jellyfin's global grouping option.
  const COLLECTIONS_URL = '#/home?mfCollections=1';
  function collectionsRoute(){
    if(!homeRoute())return false;
    try { return new URLSearchParams((window.location.hash||'').split('?')[1]||'').get('mfCollections')==='1'; }
    catch { return false; }
  }
  let collectionsPage = null;
  let collectionsLoad = {busy:false,loaded:false,offset:0,hasMore:true,requestId:0};
  const isCurrent = serial => homeRoot?.isConnected && epoch === serial && homeRoute() && !ownLibraryRoute() && currentToken() === owner && (!homeViewIdentity || homeViewIdentity===registryIdentity());
  const authHeader = () => ({Authorization: `MediaBrowser Client="MisioFlix", Device="Jellyfin Web", DeviceId="misioflix-home", Version="0.4.29", Token="${owner.replace(/["\r\n]/g, '')}"`});
  const sharedMetadata=new Map(), sharedReads=new Map();
  let metadataIdentity='',metadataHits=0,metadataMisses=0,readJoins=0,metadataGeneration=0,metadataBytes=0;
  const METADATA_BYTES=8*1024*1024;
  function dropMetadata(key){const old=sharedMetadata.get(key);if(old){metadataBytes-=old.bytes;sharedMetadata.delete(key);}}
  const staticCardFields=['title','year','format','description','type','anime'];
  // Full tile payloads are reusable only after the current authorized endpoint
  // confirms an identical fingerprint. A missing ID is never filled from RAM.
  const sharedCardPayloads=new Map();let sharedCardBytes=0,sharedCardGeneration=0;
  const cardSyncMetrics={confirmed:0,received:0,omitted:0,reads:0,legacy:0,retries:0};
  const SHARED_CARD_LIMIT=16000,SHARED_CARD_BYTES=96*1024*1024;
  const sharedShelfPages=new Map(),SHARED_SHELF_PAGE_LIMIT=256;
  const validCardHash=hash=>typeof hash==='string'&&/^[0-9a-f]{64}$/.test(hash);
  const sharedCardVariants=new Map();let sharedVariantBytes=0;
  function dropVariant(key){const e=sharedCardVariants.get(key);if(e){sharedVariantBytes-=e.bytes;sharedCardVariants.delete(key);}}
  function dropSharedCard(id){const old=sharedCardPayloads.get(id);if(old){sharedCardBytes-=old.bytes;sharedCardPayloads.delete(id);}for(const key of sharedCardVariants.keys())if(key.endsWith('/'+id))dropVariant(key);}
  function clearSharedCards(){sharedCardPayloads.clear();sharedCardVariants.clear();sharedShelfPages.clear();sharedCardBytes=0;sharedVariantBytes=0;sharedCardGeneration++;}
  function trimSharedCards(){while(sharedCardPayloads.size+sharedCardVariants.size>SHARED_CARD_LIMIT||sharedCardBytes+sharedVariantBytes>SHARED_CARD_BYTES){if(sharedCardVariants.size)dropVariant(sharedCardVariants.keys().next().value);else dropSharedCard(sharedCardPayloads.keys().next().value);}}
  function saveSharedCard(id,hash,json,library=null){
    const bytes=2*(json.length+id.length+String(hash||'').length)+96,old=sharedCardPayloads.get(id);
    if(bytes>SHARED_CARD_BYTES)return;
    if(old){sharedCardBytes-=old.bytes;sharedCardPayloads.delete(id);
      if(old.library&&old.library!==library&&(old.json!==json||library)){const key=old.library+'/'+id;dropVariant(key);sharedCardVariants.set(key,old);sharedVariantBytes+=old.bytes;}
      // A byte-identical result preserves the previous explicitly checked scope.
      if(!library&&old.library&&old.json===json)library=old.library;
    }
    if(library)dropVariant(library+'/'+id);
    sharedCardPayloads.set(id,{hash,json,bytes,at:Date.now(),library});sharedCardBytes+=bytes;trimSharedCards();
  }
  function scopedSharedCard(id,library){const e=sharedCardPayloads.get(id);return e?.library===library?e:sharedCardVariants.get(library+'/'+id);}
  function sharedCardStats(){metadataScope();trimSharedCards();return {...cardSyncMetrics,size:sharedCardPayloads.size+sharedCardVariants.size,estimatedBytes:sharedCardBytes+sharedVariantBytes};}
  function shelfPageKey(path){
    const query=new URLSearchParams(path.split('?')[1]||'');
    const lib=path.startsWith('/home/collections?')?'collections':compactId(query.get('libraryId'));
    return 'shelf:'+lib+':'+(query.get('mode')||'latest')+':'+(query.get('startIndex')||'0');
  }
  function rememberSharedShelfPage(row){
    if(!row||!Array.isArray(row.items))return;
    const key='shelf:'+compactId(row.libraryId)+':'+(row.mode||'latest')+':'+(row.startIndex||0);
    const ids=row.items.map(item=>compactId(item.id)).filter(validId).slice(0,25);
    sharedShelfPages.delete(key);sharedShelfPages.set(key,ids);
    while(sharedShelfPages.size>SHARED_SHELF_PAGE_LIMIT)sharedShelfPages.delete(sharedShelfPages.keys().next().value);
  }
  async function requestCardPayloads(path,method,payload,timeoutMs,signal,identity){
    const endpoint=path.split('?')[0],collection=endpoint==='/home/collections',shelf=endpoint==='/home/shelf'||collection,shelves=endpoint==='/home/shelves',rail=shelf||shelves;
    if(!identity)return requestUnshared(path,method,payload,timeoutMs,signal);
    const match=path.match(/[?&]ids=([^&]+)/),lib=path.match(/[?&]libraryId=([^&]+)/);
    const ids=match?[...new Set(decodeURIComponent(match[1]).split(',').filter(validId).map(compactId))]:[];
    if(shelf?(!collection&&(!lib||!validId(decodeURIComponent(lib[1])))):!ids.length||ids.length>(shelves?12:25))return requestUnshared(path,method,payload,timeoutMs,signal);
    const generation=sharedCardGeneration,allowed=new Set(ids),known=new Map();trimSharedCards();
    // For a shelf the exact result IDs are only known to the server. Offer a
    // bounded set of recently seen cards; never predict or replace its order.
    const pageKeys=shelves?ids.map(id=>'shelf:'+id+':latest:0'):shelf?[shelfPageKey(path)]:[];
    const preferred=pageKeys.flatMap(key=>sharedShelfPages.get(key)||[]);
    const preferredIds=[...new Set(preferred)].filter(id=>sharedCardPayloads.has(id));
    const batchSync=shelves&&preferredIds.length>25;
    const candidates=rail?[...new Set([...preferredIds,...[...sharedCardPayloads.keys()].reverse()])].filter(id=>sharedCardPayloads.has(id)).slice(0,batchSync?300:25):ids;
    const scoped=endpoint==='/home/library-cards'&&lib?compactId(decodeURIComponent(lib[1])):null;
    for(const id of candidates){const e=scoped?scopedSharedCard(id,scoped)||sharedCardPayloads.get(id):sharedCardPayloads.get(id);if(e&&validCardHash(e.hash))known.set(id,e);}
    const rememberLegacyCards=data=>{
      if(scoped&&Array.isArray(data))for(const item of data){const id=compactId(item?.id);if(allowed.has(id))saveSharedCard(id,null,JSON.stringify(item),scoped);}
      if(rail)for(const row of shelf?[data]:data){const scope=compactId(row?.libraryId);if(!validId(scope)||!(shelf?scope===compactId(decodeURIComponent(lib?.[1]||'')):allowed.has(scope))||!Array.isArray(row.items))continue;for(const item of row.items)if(validId(item?.id)&&['Movie','Series'].includes(item.type))saveSharedCard(compactId(item.id),null,JSON.stringify(item),scope);}
      return data;
    };
    const query=path+'&cardSync=true'+(known.size?'&known='+[...known].map(([id,e])=>id+':'+e.hash).join(','):'');
    const check=()=>{if(identity!==metadataScope()||owner!==currentToken())throw Error('Zmieniono sesję Jellyfin');if(signal?.aborted)throw Error('Anulowano odczyt kart');};
    const isLegacy=data=>shelf?Array.isArray(data?.items):Array.isArray(data);
    // Any invalid/mixed-version protocol response triggers a fresh authorized
    // legacy read, never an optimistic display of cached private data.
    const fallback=async()=>{cardSyncMetrics.retries++;const fallbackGeneration=sharedCardGeneration;const fresh=await requestUnshared(path,method,payload,timeoutMs,signal);check();if(fallbackGeneration!==sharedCardGeneration)throw Error('Dane kart zostały odświeżone');if(!isLegacy(fresh))throw Error('Nieprawidłowe karty');return rememberLegacyCards(fresh);};
    let data;try{
      data=batchSync?await requestUnshared('/home/shelves/sync','POST',{ids,known:Object.fromEntries([...known].map(([id,e])=>[id,e.hash]))},timeoutMs,signal):await requestUnshared(query,method,payload,timeoutMs,signal);
    }catch(error){check();if(/^HTTP (400|404|405|413|414|431)$/.test(error.message))return fallback();throw error;}
    check();if(generation!==sharedCardGeneration)return fallback();
    if(isLegacy(data)){cardSyncMetrics.legacy++;return rememberLegacyCards(data);}
    const prepared=[],omitted=[],counts={confirmed:0,received:0};
    function decode(response,requested,order=null,sourceLibrary=scoped){
      if(response?.cardSync!==1||!Array.isArray(response.unchanged)||!Array.isArray(response.changed)||response.unchanged.length+response.changed.length>25)return null;
      const rows=new Map();
      for(const id of response.unchanged){const e=known.get(id);if(!requested.has(id)||!e||rows.has(id))return null;try{rows.set(id,JSON.parse(e.json));prepared.push([id,e.hash,e.json,sourceLibrary]);}catch{return null;}}
      for(const entry of response.changed){const id=compactId(entry?.item?.id);if(!requested.has(id)||rows.has(id)||!validCardHash(entry?.hash))return null;const json=JSON.stringify(entry.item);rows.set(id,entry.item);prepared.push([id,entry.hash,json,sourceLibrary]);}
      if(order&&(rows.size!==order.length||order.some(id=>!rows.has(id))))return null;
      if(!order)for(const id of requested)if(!rows.has(id))omitted.push(id);
      counts.confirmed+=response.unchanged.length;counts.received+=response.changed.length;
      return (order||[...requested]).filter(id=>rows.has(id)).map(id=>rows.get(id));
    }
    function decodeShelf(row){
      if(!row||(collection?row.libraryId!=='collections':!validId(row.libraryId)||(shelf?compactId(row.libraryId)!==compactId(decodeURIComponent(lib[1])):!allowed.has(compactId(row.libraryId)))))return null;
      if(!Array.isArray(row.order)||row.order.length>25||row.order.some(id=>!validId(id)||compactId(id)!==id)||new Set(row.order).size!==row.order.length)return null;
      const items=decode(row.cardPayload,new Set(row.order),row.order,validId(row.libraryId)?compactId(row.libraryId):null);if(!items)return null;
      const {order,cardPayload,...rest}=row;return {...rest,items};
    }
    let result;
    if(shelf){result=decodeShelf(data);if(!result)return fallback();}
    else if(shelves){if(data?.cardSync!==1||!Array.isArray(data.shelves)||data.shelves.length>ids.length)return fallback();result=data.shelves.map(decodeShelf);if(result.some(row=>!row)||new Set(result.map(row=>compactId(row.libraryId))).size!==result.length)return fallback();}
    else{result=decode(data,allowed);if(!result)return fallback();}
    check();if(generation!==sharedCardGeneration)return fallback();
    for(const id of omitted)dropSharedCard(id);
    for(const [id,hash,json,sourceLibrary] of prepared)saveSharedCard(id,hash,json,sourceLibrary);
    if(shelf)rememberSharedShelfPage(result);else if(shelves)for(const row of result)rememberSharedShelfPage(row);
    trimSharedCards();cardSyncMetrics.reads++;cardSyncMetrics.confirmed+=counts.confirmed;cardSyncMetrics.received+=counts.received;cardSyncMetrics.omitted+=omitted.length;
    return result;
  }
  function clearSharedMetadata(){sharedMetadata.clear();metadataBytes=0;sharedReads.clear();metadataGeneration++;clearSharedCards();}
  function metadataScope(){const identity=registryIdentity();if(identity!==metadataIdentity){clearSharedMetadata();metadataIdentity=identity;metadataHits=metadataMisses=readJoins=0;}return identity;}
  function shareCardMetadata(item){
    if(!item||!validId(item.id)||!metadataScope()||!Array.isArray(item.genres)||!item.genres.every(x=>typeof x==='string'))return item;
    const key=compactId(item.id)+'|'+String(item.type)+'|'+String(item.anime),now=Date.now();
    const prev=sharedMetadata.get(key);let common;
    if(item.genres.length>128||staticCardFields.some(k=>typeof item[k]==='string'&&item[k].length>16384))return item;
    if(prev&&staticCardFields.every(k=>prev.fields[k]===item[k])&&prev.fields.genres.length===item.genres.length&&prev.fields.genres.every((g,i)=>g===item.genres[i])){
      common=prev.fields;metadataHits++;
    }else{common=Object.fromEntries(staticCardFields.map(k=>[k,item[k]]));common.genres=Object.freeze([...item.genres]);metadataMisses++;}
    const bytes=128+2*(staticCardFields.reduce((n,k)=>n+String(common[k]??'').length,0)+common.genres.reduce((n,g)=>n+g.length+16,0));
    dropMetadata(key);sharedMetadata.set(key,{at:now,fields:common,bytes});metadataBytes+=bytes;
    while(sharedMetadata.size>4096||metadataBytes>METADATA_BYTES)dropMetadata(sharedMetadata.keys().next().value);
    return {...item,...common}; // Never reuse user-specific or authorization fields.
  }
  function sharedMetadataStats(){metadataScope();return {size:sharedMetadata.size,estimatedBytes:metadataBytes,hits:metadataHits,misses:metadataMisses,joinedReads:readJoins};}
  let unitedState=null,unitedApplying=false,unitedWasHidden=false;
  function blockUnitedPresentation(blocked){
    // The old DOM is retained solely for its scroll anchors while access is
    // being checked. No stale card is visible or interactive during that check.
    if(typeof document==='undefined')return;
    document.documentElement?.classList.toggle('mf-united-access-pending',!!blocked);
  }
  // Retention and access freshness are separate. A catalogue is not stale
  // just because the user has spent a long time in the same view.
  const UNITED_REFRESH_MS=3*60*60*1000, UNITED_IDLE_MS=3*60*60*1000;
  function unitedSessionAlive(state){return state===unitedState&&state.identity===registryIdentity()&&!window.MisioFlixColdResetInProgress;}
  function unitedPlayerBusy(){return !!window.MisioFlixPlayerActive?.()||Array.from(document.querySelectorAll('video')).some(v=>!v.paused&&!v.ended);}
  function stopUnitedStream(state){clearTimeout(state.streamRetry);clearTimeout(state.signalTimer);state.streamRetry=0;state.signalTimer=0;state.stream?.abort();state.stream=null;state.streamConnected=false;}
  function scheduleUnitedIdle(state){
    clearTimeout(state.idleTimer);if(!unitedSessionAlive(state)||state.expired)return;
    state.idleTimer=setTimeout(()=>{
      if(!unitedSessionAlive(state)||state.expired)return;
      if(unitedPlayerBusy()||state.pending||state.mutationPromise){state.lastActivity=Date.now();scheduleUnitedIdle(state);return;}
      if(Date.now()-state.lastActivity<UNITED_IDLE_MS){scheduleUnitedIdle(state);return;}
      // Do not delete the durable IndexedDB base. Discard its RAM references
      // and the old view adapters; a real user action reopens it with auth.
      state.expired=true;stopUnitedPartial(state);stopUnitedStream(state);clearTimeout(state.timer);clearTimeout(state.mutationTimer);
      if(activeSearch)closeSearch();closeOwnLibraryPage();unmountHome();clearRetainedHome();
      clearSharedMetadata();clearSharedPosters();clearRecommendationCardCache();invalidateWatchIndex(true);
      historyIndexCache=null;carouselFactsCache=null;watchlistCache=null;clearFinishFacts();state.store.invalidateAccess();state.views=window.MisioFlixUnitedViews.create(state.store);
      state.last=0;state.reconciliationPending=false;state.wasReady=false;state.sourceRevision=null;state.accessRevision=null;state.latestSignal=null;state.malApplied=null;state.dirty=false;state.pendingIds=null;state.pendingHeader=false;state.pendingLibraries=null;state.pendingWatch=false;
      blockUnitedPresentation(false);
    },Math.max(1000,UNITED_IDLE_MS-(Date.now()-state.lastActivity)));
  }
  function touchUnitedActivity(){
    const state=unitedState;if(!state||!unitedSessionAlive(state)||state.unsupported)return;
    state.lastActivity=Date.now();
    if(state.expired){state.expired=false;scheduleUnitedIdle(state);if(homeRoute())schedule();return;}
    if(!state.idleTimer)scheduleUnitedIdle(state);
    if(!document.hidden&&!unitedPlayerBusy()&&(state.reconciliationPending||state.dirty||state.latestSignal&&signalAhead(state.latestSignal.revision,state.sourceRevision)||state.last&&Date.now()-state.last>=UNITED_REFRESH_MS))queueUnitedSignal(state);
  }
  // The server sends only opaque counters. Older packets on the same stream
  // cannot cause a second sync after a newer response has been committed.
  function signalAhead(next,known){
    if(!next||next===known)return false;if(!known)return true;
    const a=next.split(':'),b=known.split(':');if(a.length!==3||b.length!==3||a[0]!==b[0])return true;
    try{return BigInt(a[1])>BigInt(b[1])||BigInt(a[2])>BigInt(b[2]);}catch{return true;}
  }
  function queueUnitedSignal(state){
    if(!unitedSessionAlive(state)||state.expired||state.signalTimer||state.pending||state.mutationPromise||document.hidden||unitedPlayerBusy())return;
    // Let synchronous editor/LocalWatch confirmations enter their existing
    // mutation queue first. Do not start a parallel catalogue exchange.
    state.signalTimer=setTimeout(()=>{
      state.signalTimer=0;if(!unitedSessionAlive(state)||state.expired||document.hidden||unitedPlayerBusy()||state.pending||state.mutationPromise)return;
      const changed=state.latestSignal&&signalAhead(state.latestSignal.revision,state.sourceRevision);
      if(!changed&&!state.dirty&&!state.reconciliationPending&&!(state.last&&Date.now()-state.last>=UNITED_REFRESH_MS)&&!state.verifyNext)return;
      if(changed)state.dirty=true;
      if(state.reconciliationPending&&!state.dirty&&state.retryAt>Date.now())return;
      void ensureUnited(state,true,!!state.verifyNext,false).catch(()=>scheduleUnitedRefresh(state,Math.max(1000,state.retryAt-Date.now())));
    },750);
  }
  function observeUnitedSignal(state,notice){
    if(!unitedSessionAlive(state)||state.expired||typeof notice?.revision!=='string'||typeof notice.accessRevision!=='string'||notice.revision.length>128||notice.accessRevision.length>96)return;
    state.streamConnected=true;
    if(!signalAhead(notice.revision,state.sourceRevision))return;
    stopUnitedPartial(state);state.latestSignal=notice;state.dirty=true;window.dispatchEvent(new CustomEvent('misioflix-united-invalidated'));
    // Structural/ACL notifications suspend the existing UI even while hidden.
    // A cached revision is never an authorization lease.
    if(state.accessRevision&&notice.accessRevision!==state.accessRevision){state.verifyNext=true;state.dirty=true;blockUnitedPresentation(true);if(state.pending)void state.store.revalidate().catch(()=>{});}
    queueUnitedSignal(state);
  }
  async function startUnitedStream(state){
    if(!unitedSessionAlive(state)||state.expired||!state.sourceRevision||state.stream||state.unsupported)return;
    const control=new AbortController();state.stream=control;state.streamConnected=false;
    try{
      const response=await fetch(API+'/catalog/united/changes',{headers:authHeader(),cache:'no-store',signal:control.signal});
      if(!unitedSessionAlive(state)||control.signal.aborted)return;
      if(response.status===401||response.status===403){invalidateUnitedAccess(true);return;}
      if(!response.ok||!response.body?.getReader)throw Error('United change stream unavailable');
      const reader=response.body.getReader(),decoder=new TextDecoder();let buffer='';
      try{while(!control.signal.aborted&&unitedSessionAlive(state)){
        const {done,value}=await reader.read();if(done)break;buffer+=decoder.decode(value,{stream:true});
        if(buffer.length>65536)throw Error('Invalid United change stream');
        let end;while((end=buffer.indexOf('\n\n'))>=0){const message=buffer.slice(0,end);buffer=buffer.slice(end+2);for(const line of message.split('\n'))if(line.startsWith('data: '))observeUnitedSignal(state,JSON.parse(line.slice(6)));}
      }}finally{try{await reader.cancel();}catch{}reader.releaseLock();}
    }catch{/* No legacy catalogue fallback from a disconnected notification stream. */}
    finally{if(state.stream===control){state.stream=null;state.streamConnected=false;if(unitedSessionAlive(state)&&!state.expired&&!control.signal.aborted)state.streamRetry=setTimeout(()=>{state.streamRetry=0;void startUnitedStream(state);},30000);}}
  }
  // Experimental, per-tab opt-in. No production activation or migration.
  function unitedPartialEnabled(){try{return sessionStorage.getItem('mf-united-partial-preview-v1')==='1';}catch{return false;}}
  function clearPartialProposalNodes(state,keepOrder=false){
    if(!state)return false;
    const had=!!state.partialProposalNodes?.size;
    for(const node of state.partialProposalNodes?.values()||[])node.remove();
    state.partialProposalNodes=null;state.partialProposalCards=null;state.partialProposalAttempt=null;
    if(!keepOrder)state.partialProposalOrders=null;
    return had;
  }
  function canKeepPartialProposals(state){
    return !!state?.partialProposalCards?.size&&state.store.ready()&&!state.dirty&&!state.reconciliationPending&&
      unitedSessionAlive(state)&&state.partialProposalOrders?.revision===state.store.revision();
  }
  // Keep the visible nodes only across the synchronous authorized handoff.
  // Never turn a preview into a complete cached view.
  function commitPartialProposal(state,row,key){
    if(!canKeepPartialProposals(state)||!row.needsLoad||row.busy||row.offset||row.renderedCards.size||row.retainedRail)return false;
    const preview=state.partialProposalCards.get(key);
    if(!preview||preview.plan.mode!==row.mode||!preview.section.isConnected||!preview.matches())return false;
    const ordered=authorizedProposalOrder(row,row.matching)||(!['recent','finish'].includes(row.mode)?row.ordered:null);
    if(!Array.isArray(ordered))return false;
    const entries=preview.entries,depth=entries.length;
    if(!depth||depth<10&&ordered.length!==depth||depth>ordered.length)return false;
    const cards=ordered.slice(0,depth).map(item=>state.views.card(compactId(item.id)));
    if(cards.some(x=>!x))return false;
    const plan=window.MisioFlixUnitedViews.reconcileRailEntries(entries,cards,row.mode);
    // Exact prefix, including sort order and full payload. Otherwise use the
    // normal full renderer; no preview node may grant new membership.
    if(!plan||plan.removed.length||plan.next.some((p,i)=>!p.reused||p.entry!==entries[i]))return false;
    row.syncScroll=preview.scroll.scrollLeft;
    row.scroll.replaceChildren(...entries.map(e=>e.node));
    row.renderedCards=new Map(plan.next.map(({entry,item})=>{
      entry.item=item;row.rail?.record(entry.node,item,row.mode,entry);return [compactId(item.id),entry];
    }));
    row.ordered=ordered;row.offset=depth;row.hasMore=depth<ordered.length;row.needsLoad=false;row.section.hidden=false;row.section.style.minHeight='';
    row.partialProposalAdopted=true;row.partialProposalDemand=preview.demand;
    state.partialProposalCards.delete(key);preview.section.remove();state.partialProposalNodes?.delete(key);
    return true;
  }
  // Adopt only the authenticated generation that supplied this preview.
  // reconcile compares complete card payloads (including action closures),
  // never just IDs. The full view supplies the real continuation boundary.
  function clearPartialShelfState(row){
    delete row.partialRevision;delete row.partialPageRequested;delete row.partialItems;
    delete row.partialExtension;delete row.partialExpanded;delete row.partialRanked;
  }
  function commitPartialShelf(state,row){
    if(!row.partialPreview||row.busy||!row.section.isConnected||row.filtered||row.mode!=='latest'||
      !row.rail||!state.views||!unitedSessionAlive(state)||state.dirty||state.reconciliationPending||
      !state.store.ready()||row.partialRevision!==state.store.revision())return false;
    const scope=row.lib.id;
    const path=scope==='collections'?'/home/collections?':'/home/shelf?libraryId='+encodeURIComponent(scope)+'&';
    try{
      const depth=Math.min(25,Math.max(SHELF_LIMIT,row.offset||0));
      const data=state.views.read(path+'mode=latest&startIndex=0&limit='+depth);
      if(!data||!Array.isArray(data.items)||!row.rail.reconcile(data.items,'latest'))return false;
      const requested=row.partialPageRequested;
      row.partialPreview=false;row.partialReload=false;clearPartialShelfState(row);
      row.loaded=true;row.offset=Number.isInteger(data.nextStartIndex)&&data.nextStartIndex>0?data.nextStartIndex:data.items.length;
      row.hasMore=!!data.hasMore&&data.items.length>0;
      if(!data.items.length&&!row.scroll.childElementCount)row.scroll.appendChild(own('p','mf-home-empty','Brak pozycji w tej bibliotece.'));
      rememberInitialShelf(row,data,'latest',0);syncShelfSort(row);noteStartupRail(row.scroll,2);
      globalThis.window?.MisioFlixDiagnosticSession?.united?.('preview-shelf-adopted',{rows:data.items.length});
      if(requested&&row.hasMore)queueMicrotask(()=>{
        if(unitedSessionAlive(state)&&state.store.ready()&&!state.dirty&&row.section.isConnected&&row.loaded&&row.mode==='latest'&&shelfCanPage(row))void shelfNextPage(row);
      });
      return true;
    }catch{return false;}
  }
  function stopUnitedPartial(state,repaint=false,suspend=false){
    if(!state)return;
    const wasPartial=!!state.partial;
    state.startupGate?.release('preview-stopped');state.startupGate=null;
    state.partialQueue?.close();state.partialQueue=null;
    if(wasPartial){state.partial.invalidate();state.partial=null;state.partialStart=null;}
    clearTimeout(state.partialTimer);state.partialTimer=0;
    const keepProposals=repaint&&canKeepPartialProposals(state);
    let hadPreview=keepProposals||clearPartialProposalNodes(state,repaint&&!state.dirty&&state.store.ready());
    for(const row of rows.values()){
      if(wasPartial&&row.partialPreview){
        hadPreview=true;
        if(repaint&&commitPartialShelf(state,row))continue;
        row.partialPreview=false;row.partialReload=true;row.loaded=false;row.offset=0;row.hasMore=false;
        clearPartialShelfState(row);
        row.rail?.clear();row.scroll.replaceChildren(own('p','mf-home-empty','Ładowanie…'));
      }
      if(repaint&&row.partialReload&&!state.dirty&&row.section.isConnected&&!row.busy){
        row.partialReload=false;
        queueMicrotask(()=>{if(unitedSessionAlive(state)&&state.store.ready()&&!state.dirty&&!row.loaded&&!row.busy&&row.section.isConnected)void loadShelf(row,row.mode,true);});
      }
    }
    if(suspend&&(hadPreview||state.partialRegistry)){blockUnitedPresentation(true);}
    if(repaint&&state.partialRegistry&&!state.dirty){
      state.partialRegistry=false;
      queueMicrotask(()=>{if(unitedSessionAlive(state)&&state.store.ready()&&!state.dirty)
        void (homeRoot?.isConnected&&isCurrent(epoch)?loadLibraries(epoch,true):readLibraryRegistry(true)).catch(()=>{});});
    }
  }
  function partialCurrent(state){return !!state?.partial&&unitedSessionAlive(state)&&!state.expired&&!state.dirty&&!state.verifyNext&&!state.store.ready()&&!document.hidden;}
  async function partialStartup(state){
    if(!partialCurrent(state))return null;
    if(!state.partialStart){
      const reader=state.partial;
      // A concurrent startup publication can invalidate a read between
      // its SQLite snapshot and native authorization. One shared, bounded
      // retry window avoids permanently discarding the fast path on a
      // transient 409. Never retry access denial or a superseded session.
      state.partialStart=(async()=>{
        for(const delay of [0,100,250]){
          if(delay)await new Promise(resolve=>setTimeout(resolve,delay));
          if(!partialCurrent(state)||state.partial!==reader)return null;
          try{
            const p=await reader.startup();
            return partialCurrent(state)&&state.partial===reader&&(!p.reconciliationPending||p.previewOnly===true)?p:null;
          }catch(error){
            if(/^HTTP (401|403)$/.test(error.message))throw error;
            if(error.message!=='HTTP 409')return null;
          }
        }
        return null;
      })();
    }
    const p=await state.partialStart;if(!p)state.startupGate?.release('no-preview');return partialCurrent(state)?p:null;
  }
  function partialPriority(section){
    if(!section?.isConnected||!section.getClientRects().length)return Number.MAX_SAFE_INTEGER;
    const rect=section.getBoundingClientRect(),height=window.innerHeight||document.documentElement.clientHeight||0;
    // Visible first, then the closest off-screen rail (including prefetch).
    return rect.bottom>0&&rect.top<height?Math.max(0,rect.top)/Math.max(1,height):
      1+Math.max(0,rect.top-height,-rect.bottom);
  }
  async function partialInitialShelf(state,row,mode,reset){
    if(!partialCurrent(state)||!reset||row.loaded||row.filtered||mode!=='latest')return null;
    const startup=await partialStartup(state);if(!startup||!partialCurrent(state))return null;
    const reader=state.partial,scope=row.lib.id,queue=state.partialQueue;
    if(!queue)return null;
    const current=()=>partialCurrent(state)&&state.partial===reader&&row.section.isConnected&&!row.filtered&&row.mode===mode;
    return queue.enqueue(async()=>{
    try{
      let p;
      try{p=await reader.latest('library:'+scope,startup.revision);}
      catch(error){
        if(/^HTTP (401|403)$/.test(error.message))throw error;
        if(!partialCurrent(state)||state.partial!==reader)return null;
        // Restricted profiles or unsupported rank/date/index: retain the
        // E.3a whole-view proof only for bounded small shelves.
        p=await reader.view('library:'+scope,startup.revision);
      }
      if(!partialCurrent(state)||state.partial!==reader)return null;
      const shelf=window.MisioFlixUnitedViews.partialShelf(startup,p,scope,SHELF_LIMIT);
      return shelf?{...shelf,previewRevision:startup.revision,previewRanked:p.kind==='latest'}:null;
    }catch(error){if(/^HTTP (401|403)$/.test(error.message)){stopUnitedPartial(state,false,true);throw error;}return null;}
    },()=>partialPriority(row.section),current);
  }
  // Demand-driven bounded extension, sharing the initial preview scheduler.
  // Full publication can win at any await; stale responses never alter DOM.
  async function expandPartialShelf(state,row){
    if(!partialCurrent(state)||!row.partialPreview||row.partialRanked!==true||row.partialExpanded||row.partialExtension||
      row.busy||!row.section.isConnected||row.filtered||row.mode!=='latest'||!row.rail||
      !row.partialItems?.length||row.partialItems.length>10||!state.partialQueue)return;
    const reader=state.partial,queue=state.partialQueue,revision=row.partialRevision,previous=row.partialItems,token={};
    row.partialExtension=token;row.partialExpanded=true;
    const current=()=>partialCurrent(state)&&state.partial===reader&&row.partialPreview&&row.partialExtension===token&&
      row.partialRevision===revision&&row.partialItems===previous&&row.section.isConnected&&!row.filtered&&row.mode==='latest'&&!row.busy;
    try{
      const startup=await partialStartup(state);
      if(!current()||!startup||startup.revision!==revision)return;
      await queue.enqueue(async()=>{
        if(!current())return;
        const p=await reader.latest('library:'+row.lib.id,revision,25);
        if(!current())return;
        const data=window.MisioFlixUnitedViews.extendPartialShelf(startup,p,row.lib.id,previous);
        if(!data){stopUnitedPartial(state,false,true);return;}
        if(data.items.length<=previous.length)return;
        if(!row.rail.reconcile(data.items,'latest'))return;
        row.partialItems=data.items;row.offset=data.items.length;row.hasMore=false;
        row.partialPageRequested=false;
        noteStartupRail(row.scroll,1);
        globalThis.window?.MisioFlixDiagnosticSession?.united?.('preview-shelf-expanded',{rows:row.offset});
      },()=>-1,current);
    }catch(error){
      if(current()&&/^HTTP (401|403|409)$/.test(error.message))stopUnitedPartial(state,false,true);
    }finally{if(row.partialExtension===token)delete row.partialExtension;}
  }
  // Temporary preview sections never enter recommendationRows, retained
  // cards, search pools or the full catalogue. Normal render owns controls.
  async function previewRecommendations(state,area,alive){
    if(!partialCurrent(state)||!alive()||area.hidden)return;
    const generation=recommendationCatalogGeneration;
    if(state.partialProposalAttempt?.generation===generation)return;
    // A language/registry refresh can start another recommendation generation
    // while the first one is awaiting the common startup response. Retire only
    // the old proposal work, never the shared reader or library queue.
    if(state.partialProposalAttempt)clearPartialProposalNodes(state);
    const attempt={generation};state.partialProposalAttempt=attempt;
    const trace=(stage,extra={})=>{if(state.partialProposalAttempt===attempt)state.partialProposalTrace={stage,...extra};};
    trace('startup');
    const reader=state.partial,startup=await partialStartup(state);
    if(!startup||!partialCurrent(state)||state.partial!==reader||state.partialProposalAttempt!==attempt||!alive()||area.hidden){
      trace('startup-unavailable',{received:!!startup,current:partialCurrent(state),alive:!!alive(),hidden:area.hidden});return;
    }
    const filters={anime:recommendationIncludeAnime,audio:recommendationAudioMode,subtitles:recommendationSubtitlesMode,watch:recommendationWatchMode};
    const prefs=homePreferences;
    const matches=()=>alive()&&!area.hidden&&homePreferences===prefs&&
      filters.anime===recommendationIncludeAnime&&filters.audio===recommendationAudioMode&&
      filters.subtitles===recommendationSubtitlesMode&&filters.watch===recommendationWatchMode;
    const current=()=>partialCurrent(state)&&state.partial===reader&&state.partialProposalAttempt===attempt&&matches();
    const adapter=window.MisioFlixUnitedViews,rules=window.MisioFlixCatalogRules;
    // A provisional snapshot contains no live MAL frame. Do not fetch
    // speculative pages that would immediately be rejected by that filter.
    if(startup.previewOnly&&filters.watch!=='all'){trace('watch-filter');state.startupGate?.release('proposal-filter-needs-catalog');return;}
    const queue=state.partialQueue,plans=adapter.partialProposalPlans(startup,prefs,homeViewSaved()?.rails||new Map());
    trace('plans',{count:plans.length,queue:!!queue,preferencesReady:homePreferencesReady,genres:prefs.genres?.length??null,order:prefs.genreOrder?.length??null,
      storedGenres:startup.metadata?.carouselRules?.genres?.length??null,storedOrder:startup.metadata?.carouselRules?.genreOrder?.length??null});
    if(!queue||!plans.length){state.startupGate?.release('no-proposal-plans');return;}
    state.partialProposalNodes=new Map();state.partialProposalCards=new Map();
    state.partialProposalOrders={revision:startup.revision,orders:new Map()};
    // Reserve all eligible headings in the actual personal order. This also
    // supplies real geometry for dispatch-time viewport priority.
    const placeholders=plans.map(plan=>{
      const section=own('section','mf-home-shelf mf-home-genre-shelf');
      section.dataset.mfPartialProposal=plan.key;
      section.setAttribute('aria-label',plan.label+' — podgląd');
      const top=own('div','mf-home-shelf-heading mf-home-standard-heading');
      top.appendChild(own('h2','',plan.label));
      const scroll=nativeItemsContainer('mf-home-shelf-scroll');scroll.setAttribute('aria-label','Propozycje: '+plan.label);
      scroll.appendChild(own('p','mf-home-empty','Ładowanie…'));
      section.style.minHeight='180px';append(section,top,scroll);
      state.partialProposalNodes.set(plan.key,section);area.appendChild(section);
      return {plan,section,scroll};
    });
    await Promise.allSettled(placeholders.map(({plan,section,scroll})=>queue.enqueue(async()=>{
      let result,rankProof=null;
      try{
        const rank=adapter.partialPrefixRequest(plan,filters);
        trace('rank',{kind:rank?.kind??null,retained:!!retainedOrder});
        // Existing retained orders must not be replaced by a new seed.
        const retained=retainedOrder?.identity===registryIdentity()&&retainedOrder?.scope===catalogFullKey('proposals')&&retainedOrder.orders.has(plan.key);
        if(rank&&!(rank.kind==='random'&&retained)){
          try{
            let prefix;
            if(rank.kind==='random'){
              const random=globalThis.crypto?.getRandomValues?.(new Uint8Array(16));
              if(random){const seed=Array.from(random,b=>b.toString(16).padStart(2,'0')).join('');
                prefix=await reader.random(rank.key,startup.revision,seed,rank.limit,filters.watch!=='all');}
            }else if(rank.kind==='history')prefix=await reader.history(rank.key,startup.revision,rank.mode,rank.limit,filters.watch!=='all');
            else prefix=await reader.latest(rank.key,startup.revision,rank.limit,filters.watch!=='all');
            if(!current())return null;
            if(prefix){result=adapter.partialFilteredPrefix(startup,prefix,plan,filters,rules,window.MisioFlixUnited.sha256);if(result)rankProof=prefix;}
          }catch(error){if(/^HTTP (401|403)$/.test(error.message))throw error;}
        }
        if(!result&&current()&&!startup.previewOnly){
          const page=await reader.view(plan.key,startup.revision,filters.watch!=='all');
          if(!current())return null;
          result=adapter.partialProposal(startup,page,plan,filters,rules,retainedRecommendationPool,SHELF_LIMIT);
        }
        if(!result?.items.length||!current()){trace('prefix-unavailable',{result:!!result,current:current()});return null;}
        const entryFor=item=>{const node=plan.mode==='recent'?historyCard(item):makeCard(item);node.classList.add('mf-home-genre-card');return {item,node,mode:plan.mode};};
        scroll.replaceChildren();
        const preview={plan,section,scroll,matches,entries:result.items.map(entryFor),demand:false};
        for(const entry of preview.entries)scroll.appendChild(entry.node);
        state.partialProposalCards.set(plan.key,preview);
        trace('painted',{count:preview.entries.length});
        section.style.minHeight='';if(typeof noteStartupRail==='function')noteStartupRail(scroll,1);
        const rememberOrder=value=>{
          if(value.seed)state.partialProposalOrders.orders.set(plan.key,{seed:value.seed,prefix:value.prefix,...(value.depth?{depth:value.depth}:{})});
          else if(value.order)state.partialProposalOrders.orders.set(plan.key,value.order);
        };
        rememberOrder(result);
        // Keep the original ranking seed. No duplicate ranking fetch for
        // residual filters whose first response already contained 25 rows.
        let expanded=false;
        const live=()=>current()&&section.isConnected&&state.partialProposalCards?.get(plan.key)===preview;
        async function expand(){
          if(!live())return;
          preview.demand=true;
          if(expanded||!rankProof||!rank||preview.entries.length<10)return;
          expanded=true;
          try{
            await queue.enqueue(async()=>{
              if(!live())return;
              const p=rankProof.limit===25?rankProof:rank.kind==='random'?
                await reader.random(rank.key,startup.revision,rankProof.seed,25,filters.watch!=='all'):
                rank.kind==='history'?await reader.history(rank.key,startup.revision,rank.mode,25,filters.watch!=='all'):
                await reader.latest(rank.key,startup.revision,25,filters.watch!=='all');
              if(!live())return;
              const next=adapter.extendPartialProposal(startup,p,plan,filters,rules,window.MisioFlixUnited.sha256,result);
              if(!next||next.items.length<=preview.entries.length)return;
              const tail=next.items.slice(preview.entries.length).map(entryFor);
              for(const entry of tail)scroll.appendChild(entry.node);
              preview.entries.push(...tail);preview.demand=false;rememberOrder(next);
              noteStartupRail(scroll,1);
              globalThis.window?.MisioFlixDiagnosticSession?.united?.('preview-proposal-expanded',{rows:preview.entries.length});
            },()=>-1,live);
          }catch(error){if(live()&&/^HTTP (401|403|409)$/.test(error.message))stopUnitedPartial(state,false,true);}
        }
        // The temporary rail is not a full recommendationRow. Its controls
        // cannot invoke ordinary paging with an unverified membership set.
        const arrows=shelfArrows(plan.label);section.firstElementChild?.append(arrows.prev,arrows.next);
        arrows.prev.addEventListener('click',()=>scroll.scrollBy({left:-scroll.clientWidth,behavior:'smooth'}));
        arrows.next.addEventListener('click',async()=>{if(shelfNearEnd(scroll,220))await expand();if(live())scroll.scrollBy({left:scroll.clientWidth,behavior:'smooth'});});
        scroll.addEventListener('scroll',()=>{if(scroll.clientWidth&&scroll.scrollWidth>scroll.clientWidth&&shelfNearEnd(scroll,220))void expand();},{passive:true});
        return true;
      }catch(error){
        if(/^HTTP (401|403)$/.test(error.message))stopUnitedPartial(state,false,true);
        return null;
      }
    },()=>partialPriority(section),()=>current()&&section.isConnected).then(shown=>{
      if(!shown){section.remove();if(state.partialProposalNodes?.get(plan.key)===section)state.partialProposalNodes.delete(plan.key);}
    })));
    if(current()&&!state.partialProposalCards?.size)state.startupGate?.release('no-proposal-preview');
  }
  function unitedRuntime(){
    if(typeof window==='undefined'||!window.MisioFlixUnited||!window.MisioFlixUnitedViews||window.MisioFlixColdResetInProgress)return null;
    const identity=registryIdentity();if(!identity||owner!==currentToken())return null;
    if(unitedState?.identity===identity)return unitedState;
    if(unitedState){stopUnitedPartial(unitedState);stopUnitedStream(unitedState);clearTimeout(unitedState.idleTimer);clearTimeout(unitedState.timer);clearTimeout(unitedState.mutationTimer);unitedState.mutationReject?.(Error('Zmieniono sesję Jellyfin'));unitedState.serial++;unitedState.store.invalidateAccess();}
    const state={identity,store:null,views:null,last:0,dirty:false,reconciliationPending:false,pending:null,timer:0,mutationTimer:0,serial:0,malGeneration:null,unsupported:false,retryAt:0,failures:0,mutationReads:new Map(),confirmedActions:new WeakMap(),verifyNext:false,malApplied:null,lastActivity:Date.now(),idleTimer:0,expired:false,sourceRevision:null,accessRevision:null,latestSignal:null,stream:null,streamConnected:false,streamRetry:0,signalTimer:0};
    const getSession=()=>{const current=registryIdentity();if(current!==identity||owner!==currentToken())return null;const [server,profile,session]=JSON.parse(current);return {server,profile,session};};
    // Independent experimental choices: cold wire worker improves early
    // rendering on wide screens too; disk restore remains narrow-only.
    const experimentalWireWorker=unitedPartialEnabled(),experimentalDiskWorker=experimentalWireWorker&&window.innerWidth<=768;
    const storage=window.MisioFlixUnited.indexedDBStorage({worker:experimentalDiskWorker,wireWorker:experimentalWireWorker});
    const store=window.MisioFlixUnited.create({
      getSession,transport:async(body,{signal})=>{
        // Only a no-baseline startup, with an already requested authorized
        // preview on the narrow home screen, may receive the bounded delay.
        if(body.startup&&!body.revision&&state.partialStart&&partialCurrent(state)&&homeRoot?.isConnected&&window.innerWidth<=768&&state.startupGate){
          await state.startupGate.wait(signal);
          if(signal.aborted||!unitedSessionAlive(state))throw Error('Zmieniono sesję Jellyfin');
        }
        const cold=experimentalWireWorker&&body.startup===true&&!body.revision;
        return requestUnshared('/catalog/united/sync','POST',cold?{...body,acceptGzip:true}:body,120000,signal,cold);
      },
      storage,requireCoverage:window.MisioFlixUnitedViews.required
    });
    if(unitedPartialEnabled()&&window.MisioFlixUnited.createPartialReader){
      state.partialQueue=window.MisioFlixUnited.createPreviewQueue(3);
      if(window.innerWidth<=768&&window.MisioFlixUnited.createStartupGate)state.startupGate=window.MisioFlixUnited.createStartupGate(900);
      state.partial=window.MisioFlixUnited.createPartialReader({getSession,storage,
        transport:(body,{signal})=>requestUnshared('/catalog/united/partial','POST',body,15000,signal)});
      // A preview is not an access lease. Do not retain it indefinitely if
      // full sync is stalled and the change stream has not yet started.
      state.partialTimer=setTimeout(()=>{if(unitedSessionAlive(state))stopUnitedPartial(state,false,true);},15000);
    }
    state.store=store;state.views=window.MisioFlixUnitedViews.create(store);unitedState=state;scheduleUnitedIdle(state);
    store.subscribe(event=>{if(unitedState!==state||identity!==registryIdentity())return;
      if(event.kind==='clear'||event.kind==='suspended'){stopUnitedPartial(state);blockUnitedPresentation(true);return;}
      if(event.kind!=='local'){
        state.reconciliationPending=event.reconciliationPending===true;
        state.last=Date.now();if(typeof event.sourceRevision==='string'&&typeof event.accessRevision==='string'){state.sourceRevision=event.sourceRevision;state.accessRevision=event.accessRevision;
          if(state.latestSignal&&!signalAhead(state.latestSignal.revision,state.sourceRevision))state.latestSignal=null;}
        state.dirty=!!(state.latestSignal&&signalAhead(state.latestSignal.revision,state.sourceRevision));
      }
      stopUnitedPartial(state,true);
      blockUnitedPresentation(!!(state.latestSignal&&state.accessRevision&&state.latestSignal.accessRevision!==state.accessRevision));
      // Do not feed stale MAL data from an earlier request into a new account.
      unitedApplying=true;
      try{const h=store.header();if(h.languageRevision!==languageIndexRevision)setLanguageIndexRevision(h.languageRevision);
        if(event.kind!=='local')applyUnitedMal(state);
        if(typeof startupWatchlistForCatalog==='function'){const startup=startupWatchlistForCatalog();if(startup)finishStartupWatchlist(startup,state.views.watchlist());}
      }finally{unitedApplying=false;}
      if((event.kind==='delta'||state.wasReady)&&(event.changed.length||event.removed.length||event.headerChanged||state.pendingIds?.size||state.pendingHeader||state.pendingPanels?.size))queueUnitedViewUpdate(state,event);
      if(!state.wasReady||event.changed.length||event.removed.length||event.headerChanged)window.dispatchEvent(new CustomEvent('misioflix-united-generation',{detail:{changed:event.changed,removed:event.removed,headerChanged:event.headerChanged,kind:event.kind,domains:event.domains}}));state.wasReady=true;
    });
    return state;
  }
  function applyUnitedMal(state){
    if(!state.store.ready()||state.identity!==registryIdentity())return;
    const packet=state.store.header().mal,generation=state.malGeneration;
    if(!packet||state.malApplied?.packet===packet&&state.malApplied.generation===generation)return;
    const wasApplying=unitedApplying;unitedApplying=true;
    try{const applied=window.MisioFlixApplyStartupMal?.(packet,generation);
      if(applied)state.malApplied={packet,generation};
    }finally{unitedApplying=wasApplying;}
  }
  async function ensureUnited(state,force=false,verifyAccess=false,fullCheck=false){
    if(state!==unitedState||state.identity!==registryIdentity())throw Error('Zmieniono sesję Jellyfin');
    if(state.unsupported)return false;
    if(state.expired)throw Error('United oczekuje na aktywność urządzenia');
    if(verifyAccess||state.verifyNext)stopUnitedPartial(state,false,true);
    if(state.pending){
      if(state.reconciliationPending&&state.store.ready()&&!state.dirty&&!force&&!verifyAccess&&!fullCheck)return true;
      if(verifyAccess)void state.store.revalidate().catch(()=>{});
      if(fullCheck&&!state.pendingFullCheck){
        if(!state.strongPending){const pending=state.pending,serial=state.serial;
          const strong=pending.catch(()=>{}).then(()=>{
            if(state!==unitedState||state.identity!==registryIdentity()||serial!==state.serial)throw Error('Zmieniono sesję Jellyfin');
            return ensureUnited(state,true,false,true);
          }).finally(()=>{if(state.strongPending===strong)state.strongPending=null;});
          state.strongPending=strong;
        }
        return state.strongPending;
      }
      return state.pending;
    }
    if(state.mutationPromise){if(verifyAccess){state.verifyNext=true;blockUnitedPresentation(true);}if(fullCheck)state.mutationFullCheck=true;return state.mutationPromise;}
    verifyAccess=verifyAccess||state.verifyNext;state.verifyNext=false;if(verifyAccess)stopUnitedPartial(state);
    if(!force&&state.retryAt>Date.now()){if(state.store.ready()&&!state.dirty)return true;throw Error('United chwilowo niedostępny');}
    if(state.store.ready()&&!state.dirty&&!force&&Date.now()-state.last<UNITED_REFRESH_MS)return true;
    state.malGeneration=window.MisioFlixStartupMalGeneration?.();
    const dirty=state.dirty,serial=++state.serial;state.dirty=dirty;clearTimeout(state.mutationTimer);state.mutationTimer=0;
    force=force||state.store.ready();
    const job=(verifyAccess?state.store.revalidate(fullCheck):dirty?state.store.afterMutation(fullCheck):force?state.store.sync(false,fullCheck):state.store.open()).then(()=>{
      if(state!==unitedState||state.identity!==registryIdentity()||serial!==state.serial)throw Error('Zmieniono sesję Jellyfin');
      state.dirty=!!(state.latestSignal&&signalAhead(state.latestSignal.revision,state.sourceRevision));state.retryAt=0;state.failures=0;scheduleUnitedIdle(state);scheduleUnitedRefresh(state);if(state.pendingIds?.size||state.pendingHeader||state.pendingPanels?.size||[...rows.values()].some(row=>row.unitedShelfPending))queueUnitedViewUpdate(state,{changed:[],removed:[],headerChanged:false,kind:"local",domains:[],panels:[]});
      return true;
    }).catch(error=>{
      if(state!==unitedState||state.identity!==registryIdentity()||serial!==state.serial||/^HTTP (401|403)$/.test(error.message))throw error;
      stopUnitedPartial(state,false,true);
      // United is the only active catalogue. A missing endpoint or transient
      // failure is not permission to reactivate the retired 268 catalogue.
      if(state.store.ready())state.dirty=dirty||!!(state.latestSignal&&signalAhead(state.latestSignal.revision,state.sourceRevision));
      state.failures++;state.retryAt=Date.now()+Math.min(30000,1000*2**Math.min(5,state.failures));
      scheduleUnitedRefresh(state,Math.max(1000,state.retryAt-Date.now()));throw error;
    }).finally(()=>{if(state.pending===job){state.pending=null;if(state.latestSignal&&signalAhead(state.latestSignal.revision,state.sourceRevision))queueUnitedSignal(state);}});
    state.pendingFullCheck=fullCheck;state.pending=job;return job;
  }
  function scheduleUnitedRefresh(state,delay=null){
    clearTimeout(state.timer);if(!unitedSessionAlive(state)||state.unsupported||state.expired)return;
    if(state.sourceRevision&&!state.stream&&!state.streamRetry)void startUnitedStream(state);
    const due=delay??Math.max(1000,state.retryAt-Date.now(),state.dirty||state.reconciliationPending?1000:UNITED_REFRESH_MS-(Date.now()-state.last));
    state.timer=setTimeout(()=>{
      state.timer=0;if(!unitedSessionAlive(state)||state.expired)return;
      // No catalogue timer runs behind the player or an inactive detail page.
      // A user action/foreground transition resumes the pending verification.
      if(Date.now()-state.lastActivity>=UNITED_IDLE_MS){scheduleUnitedIdle(state);return;}
      if(document.hidden||unitedPlayerBusy()||navigator.connection?.saveData)return;
      if(Date.now()<catalogInteractionUntil||adaptiveDelay()>0){scheduleUnitedRefresh(state,1500);return;}
      void ensureUnited(state,true,!!state.verifyNext,false).catch(()=>scheduleUnitedRefresh(state,Math.max(1000,state.retryAt-Date.now())));
    },due);
  }
  function markUnitedDirty(){
    if(unitedApplying)return;
    const state=unitedRuntime();if(state)stopUnitedPartial(state);if(!state||state.expired||!state.store.ready()&&!state.pending)return;
    state.dirty=true;
    // Supersede any response started before a confirmed mutation. Retain the
    // old generation only as a delta baseline, not as the next read result.
    if(state.pending){state.serial++;state.store.supersede();state.pending=null;}
    if(state.mutationPromise)return state.mutationPromise;
    state.mutationPromise=new Promise((resolve,reject)=>{
      state.mutationReject=reject;
      state.mutationTimer=setTimeout(()=>{state.mutationTimer=0;state.mutationPromise=null;state.mutationReject=null;
        const fullCheck=!!state.mutationFullCheck;state.mutationFullCheck=false;
        if(state!==unitedState||state.identity!==registryIdentity()){reject(Error('Zmieniono sesję Jellyfin'));return;}
        if(document.hidden||window.MisioFlixPlayerActive?.()){reject(Error('United oczekuje na aktywny widok'));scheduleUnitedRefresh(state);return;}
        ensureUnited(state,true,false,fullCheck).then(resolve,reject);
      },350);
    });state.mutationPromise.catch(()=>scheduleUnitedRefresh(state));return state.mutationPromise;
  }
  async function refreshUnitedThen(paint){
    const state=unitedRuntime();try{if(state&&!state.unsupported)await ensureUnited(state,true,false,true);await paint();}catch{/* Existing view owns error/retry presentation. */}
  }
  function patchUnitedConfirmed(build){
    const state=unitedRuntime();if(!state?.store.ready()||state.dirty)return false;
    const patch=build(state.store);if(!patch)return false;
    const before=state.store.viewRevision();
    if(!state.store.patchConfirmed(patch))return false;
    if(state.store.viewRevision()===before)return true;
    if(state.pending){state.serial++;state.pending=null;}
    // A confirmed local overlay is not a durable server generation. Coalesce
    // the writes and reconcile now, including IndexedDB and other devices.
    void markUnitedDirty();return true;
  }
  function patchUnitedRating(id,score){return patchUnitedConfirmed(store=>{
    const row=store.get(id);if(!row||!['Movie','Series','Season'].includes(row.type)||row.nativeType!==row.type||typeof row.anime!=='boolean'||(!row.card&&row.type!=='Season'))return null;
    const rating={rating:score,rating_known:true};
    const card=row.card?{...row.card,userRating:score}:null;
    const variants=row.cardVariants?Object.fromEntries(Object.entries(row.cardVariants).map(([k,v])=>[k,{...v,userRating:score}])):undefined;
    return {domains:['rating'],rows:[{...row,...rating,...(card?{card}:{}),...(variants?{cardVariants:variants}:{}),...(!row.anime&&row.facts?{facts:{...row.facts,...rating}}:{})}]};
  });}
  function patchUnitedWatchlist(id,result){return patchUnitedConfirmed(store=>{
    const row=store.get(id);if(!row||result.planned&&!(typeof result.plannedAt==='string'&&Number.isFinite(Date.parse(result.plannedAt))))return null;
    const next={...row};if(result.planned)next.plannedAt=result.plannedAt;else delete next.plannedAt;
    return {domains:['watchlist'],rows:[next]};
  });}
  function patchUnitedResume(id,action){return patchUnitedConfirmed(store=>{
    const h=store.header(),resume=h.resume;if(!resume)return null;
    const items=[...(resume.items||[])],hidden=[...(resume.hidden||[])];const from=action==='hide'?items:hidden,to=action==='hide'?hidden:items;
    const index=from.findIndex(r=>compactId(r.catalog_id)===id);if(index<0)return null;
    const [entry]=from.splice(index,1);if(action!=='remove')to.push(entry);
    // Resume visibility changes only the display classification, not history.
    const row=store.get(id);const rows=row?.watch&&row.anime?[{...row,watch:{...row.watch,resuming:action==='restore'&&!entry.next_up&&entry.position_ticks>0}}]:[];
    return {domains:['resume','watch'],rows,header:{...h,resume:{items,hidden}}};
  });}
  function invalidateUnitedAccess(revoke=false){
    const state=unitedState;if(!state)return;stopUnitedPartial(state);stopUnitedStream(state);clearTimeout(state.idleTimer);clearTimeout(state.timer);clearTimeout(state.mutationTimer);state.mutationReject?.(Error('Zmieniono sesję Jellyfin'));state.mutationReject=null;state.mutationPromise=null;state.mutationTimer=0;state.mutationFullCheck=false;state.mutationReads?.clear();state.confirmedActions=new WeakMap();state.verifyNext=false;state.malApplied=null;state.serial++;state.store.invalidateAccess();state.pending=null;state.dirty=false;state.reconciliationPending=false;state.sourceRevision=null;state.accessRevision=null;state.latestSignal=null;state.idleTimer=0;state.expired=false;
    blockUnitedPresentation(false);
    if(revoke){if(activeSearch)closeSearch();if(ownPage)ownPage.deny('Zmieniono uprawnienia. Otwórz bibliotekę ponownie.');if(homeRoot?.isConnected)unmountHome();}
  }
  async function unitedRead(path,method,payload,signal){
    if(!window.MisioFlixUnitedViews?.supports(path,method))return undefined;
    const state=unitedRuntime();if(!state)throw Error('United oczekuje na zweryfikowaną sesję Jellyfin');
    if(!(state.store.ready()&&!state.dirty)&&!await ensureUnited(state))throw Error('United niedostępny');
    if(signal?.aborted||state.identity!==registryIdentity())throw Error('Zmieniono sesję Jellyfin');
    applyUnitedMal(state);
    if(path.split('?')[0]==='/home/shelves'&&method==='GET'){
      const ids=(new URLSearchParams(path.split('?')[1]||'').get('ids')||'').split(',').map(compactId).filter(validId).slice(0,12);
      const local=[],legacy=[];for(const id of ids){const shelf=state.views.read('/home/shelf?libraryId='+id);if(shelf===undefined){if(!state.views.legacy(id))throw Error('Niekompletna karuzela United');legacy.push(id);}else local.push(shelf);}
      if(legacy.length)throw Error('Niekompletne biblioteki United: '+legacy.join(','));
      return local;
    }
    const value=state.views.read(path,method,payload);
    if(value===undefined)throw Error('Niekompletna odpowiedź United: '+path.split('?')[0]);
    return value;
  }
  async function unitedCatalog(kind,scope='',force=false){
    const state=unitedRuntime();if(!state||(!(state.store.ready()&&!state.dirty&&!force)&&!await ensureUnited(state,force,false,force)))return undefined;
    applyUnitedMal(state);
    const value=state.views.catalog(kind,scope);
    if(value===undefined)throw Error('Niekompletny katalog United');
    return value;
  }
  function queueUnitedViewUpdate(state,event){
    // Merge overlapping refresh notifications; compare only committed rows.
    const ids=new Set([...(state.pendingIds||[]),...event.changed,...event.removed]);state.pendingIds=ids;state.pendingLibraries=new Set([...(state.pendingLibraries||[]),...(event.libraries||[])]);state.pendingHeader=state.pendingHeader||event.headerChanged;state.pendingWatch=state.pendingWatch||event.domains?.includes('watch')||event.domains?.includes('membership')||event.kind!=='local'&&!event.domains;
    state.pendingPanels=new Set([...(state.pendingPanels||[]),...(Array.isArray(event.panels)?event.panels:['watchlist',...(event.headerChanged?['resume']:[])])]);
    if(state.updateQueued)return;state.updateQueued=true;
    setTimeout(()=>{
      state.updateQueued=false;if(state!==unitedState||state.identity!==registryIdentity()||!state.store.ready()||state.dirty)return;
      const affected=state.pendingIds||new Set(),libraries=state.pendingLibraries||new Set(),headerChanged=state.pendingHeader;const watchChanged=state.pendingWatch;state.pendingIds=null;state.pendingLibraries=null;state.pendingHeader=false;state.pendingWatch=false;
      const panels=state.pendingPanels||new Set(['watchlist','resume']);state.pendingPanels=null;
      if(typeof ownRegistryCurrent==='function'&&!accessMatchesRegistry({libraries:state.store.header().libraries},ownRegistryCurrent()?.rows||[])){void (homeRoot?.isConnected&&isCurrent(epoch)?loadLibraries(epoch,true):readLibraryRegistry(true)).catch(()=>{});}
      if(affected.size||watchChanged)libraryFilterIndex=null;
      if(watchChanged){invalidateWatchIndex();recommendationWatchSnapshot=null;recommendationWatchPending=null;libraryFilterIndex=null;historyIndexCache=null;clearFinishFacts();
        if(recommendationWatchMode!=='all'){const snapshot=new Map(),malFrame=window.MisioFlixMalProposalFrames?.();for(const [id,value] of Object.entries(state.views.read('/home/recommendation-watch-status'))){const status=normalizeRecommendationWatchStatus(recommendationFrameStatus(id,value,malFrame));if(['unwatched','started','completed','mixed'].includes(status))snapshot.set(compactId(id),status);}recommendationWatchSnapshot=snapshot;}
      }carouselFactsCache=null;if(panels.has('watchlist'))watchlistCache=null;
      // Existing virtual renderers own their visible windows. Never create a
      // second catalogue or request a card while applying this generation.
      if(homeRoot?.isConnected&&isCurrent(epoch)){
        startupSyncApplying=true;
        try{if(recommendationInitialized){const data=state.views.catalog('proposals');if(data)applyRecommendationCatalog(data);}}finally{startupSyncApplying=false;}
        for(const row of rows.values())if((row.loaded||row.busy||row.unitedShelfPending)&&(row.unitedShelfPending||headerChanged||libraries.has(row.lib.id)||row.retainedShelf?.data.items.some(x=>affected.has(compactId(x.id)))))queueCommittedShelfRefresh(row,epoch);
        if(watchChanged&&recommendationWatchMode==='all')scheduleWatchWarmup(epoch);
        if(panels.has('watchlist'))void paintWatchlistShelf(true);if(panels.has('resume'))void loadResume(epoch);
        if(typeof refreshCollectionView==='function'&&(headerChanged||affected.size))refreshCollectionView(state,affected,headerChanged);
      }
      if(ownPage?.identity===state.identity)ownPage.applyUnitedGeneration?.(affected,watchChanged);
      if(activeSearch?.applyUnitedGeneration)void Promise.resolve(activeSearch.applyUnitedGeneration(affected,headerChanged)).catch(()=>{});else if(activeSearch?.reload)activeSearch.reload?.(false,false);
    },0);
  }
  if(typeof window!=='undefined'){
    window.MisioFlixUnitedStats=()=>unitedState?{...unitedState.store.stats(),...(unitedPartialEnabled()?{preview:{active:!!unitedState.partial,dirty:unitedState.dirty,verifyNext:unitedState.verifyNext,attempt:unitedState.partialProposalTrace??null}}:{})}:{ready:false};
    // Details are consumers of an already authorized generation, not a reason
    // to start a new catalogue download. The dedicated detail fallback is bounded.
    window.MisioFlixUnitedDetailRead=(path,token)=>{
      const u=unitedState;
      if(!u||u.unsupported||u.dirty||!u.store.ready()||u.identity!==registryIdentity()||token!==currentToken()||owner!==token)return undefined;
      return path==='/resume/active'?u.views.read(path):undefined;
    };
    window.MisioFlixUnitedDetailOverlay=(id,token)=>{
      const u=unitedState;
      if(!u||u.unsupported||u.dirty||!u.store.ready()||u.identity!==registryIdentity()||token!==currentToken()||owner!==token)return undefined;
      const r=u.store.get(compactId(id));
      if(!r||!['Movie','Series','Season'].includes(r.type)||r.nativeType!==r.type)return undefined;
      const c=r.card;
      return {id:r.id,type:r.type,anime:r.anime,year:r.year,format:r.kind,description:r.plot,genres:r.genres,
        hasPrimary:r.has_image,seasons:r.season_count,episodes:r.episode_count,malId:r.mal_id??null,
        malSeriesId:r.type==='Season'?r.parent_series_id:null,malSeasonNumber:r.season_number??null,
        userRating:r.anime?null:r.rating,watchStatus:r.watch_status,memberCollectionCount:c?.memberCollectionCount,memberCollectionName:c?.memberCollectionName};
    };
    window.MisioFlixUnitedMalAliases=(ids,token)=>{const u=unitedState;if(!u||u.dirty||!u.store.ready()||u.identity!==registryIdentity()||token!==currentToken()||owner!==token)return null;
      const wanted=new Set(ids.map(Number).filter(n=>Number.isSafeInteger(n)&&n>0));if(!wanted.size)return [];
      return u.store.view('mal-alias:'+ [...wanted].sort((a,b)=>a-b).join(','),{filter:r=>wanted.has(Number(r.mal_id??r.card?.malId))});};
    window.MisioFlixUnitedMalState=token=>{const u=unitedState;if(!u||u.unsupported||!u.store.ready()||u.dirty||u.identity!==registryIdentity()||token!==currentToken()||owner!==token)return null;const h=u.store.header();return {connection:h.malConnection,mal:h.mal};};
    function unitedDecorationScope(token){const u=unitedRuntime();return u&&!u.unsupported&&token===currentToken()&&u.identity===registryIdentity()&&homeRoute()&&(!ownPage?.library||!u.store.ready()||u.views.compatible(ownPage.library.id))?u:null;}
    window.MisioFlixUnitedFlags=(ids,token)=>{const u=unitedDecorationScope(token);return u?.store.ready()&&!u.dirty?u.views.flags(ids):null;};
    window.MisioFlixUnitedOwnedRead=async(path,token)=>{const u=unitedDecorationScope(token);if(!u)return undefined;if(!(u.store.ready()&&!u.dirty)&&!await ensureUnited(u))return undefined;if(u!==unitedDecorationScope(token)){if(u===unitedState&&u.identity===registryIdentity()&&token===currentToken()&&u.store.ready()&&ownPage?.library&&u.views.legacy(ownPage.library.id))return undefined;throw Error('Zmieniono sesję Jellyfin');}const result=u.views.read(path);if(result===undefined&&!u.views.legacyRead(path,'GET'))throw Error('Niekompletne dekoracje United');return result;};
    window.MisioFlixUnitedLocalWatch=(ids,token)=>{const u=unitedDecorationScope(token);return u?.store.ready()&&!u.dirty?u.views.decorations(ids):null;};
    window.MisioFlixUnitedMutationRead=async(ids,token,action=null,allowPartial=false)=>{
      const u=unitedState;if(!u||u.unsupported||u.identity!==registryIdentity()||token!==currentToken()||owner!==token||(!u.store.ready()&&!u.pending))return undefined;
      const missingBefore=u.store.ready()?ids.map(compactId).filter(id=>!u.store.get(id)):[];
      if(missingBefore.length===ids.length||missingBefore.length&&!allowPartial)return undefined;
      const key=action??[...new Set(ids.map(compactId))].sort().join(',');
      // A late second reader of the same confirmed operation must not abort
      // the request started by the first reader. Distinct writes have distinct
      // action tokens; their newer generation still supersedes older work.
      // Explicit write identity survives successful completion. Weak keys
      // cannot grow with history or accidentally merge two separate writes.
      const explicit=action!==null&&(typeof action==='object'||typeof action==='function');
      const reads=explicit?u.confirmedActions:u.mutationReads;
      let pending=reads.get(key);
      if(!pending){pending=Promise.resolve(markUnitedDirty());reads.set(key,pending);
        if(explicit)pending.catch(()=>{if(reads.get(key)===pending)reads.delete(key);});
        else pending.finally(()=>{if(reads.get(key)===pending)reads.delete(key);}).catch(()=>{});
      }
      await pending;
      if(u!==unitedState||u.identity!==registryIdentity()||token!==currentToken()||!u.store.ready()||u.dirty)throw Error('United mutation superseded');
      const items=u.views.decorations(ids);
      // Only a scope that was absent before AND remains absent may use the
      // detailed native reader. A removed formerly-authorized ID never falls
      // back to a second API after an access change.
      return allowPartial?{items,missing:missingBefore.filter(id=>!u.store.get(id))}:items;
    };
    window.MisioFlixSyncUnitedNow=async()=>{const state=unitedRuntime();if(!state)return false;touchUnitedActivity();await ensureUnited(state,true,false,false);if(state.dirty)await ensureUnited(state,true,false,false);return state.store.flushDurable();};
    window.MisioFlixResetUnited=async()=>{if(unitedState){invalidateUnitedAccess();await unitedState.store.flush();}const storage=window.MisioFlixUnited?.indexedDBStorage();if(!storage)throw Error('IndexedDB niedostępna');await storage.clear();return true;};
  }
  async function request(path, method='GET', payload, timeoutMs=18000, signal=null) {
    const endpoint=path.split('?')[0];
    if(typeof window!=='undefined'&&window.MisioFlixUnited&&typeof unitedRead==='function'){const unified=await unitedRead(path,method,payload,signal);if(unified!==undefined)return unified;}
    if(method!=='GET'||!['/home/recommendation-cards','/home/library-cards','/home/shelf','/home/shelves','/home/collections','/home/recommendation-watch-status'].includes(endpoint))return requestUnshared(path,method,payload,timeoutMs,signal);
    const identity=metadataScope(),generation=metadataGeneration;
    if(identity&&owner!==currentToken())throw Error('Zmieniono sesję Jellyfin');
    const join=identity&&method==='GET'&&!payload&&!signal&&path==='/home/recommendation-watch-status';
    if(join&&sharedReads.has(path)){readJoins++;return sharedReads.get(path);}
    const cardEndpoint=['/home/recommendation-cards','/home/library-cards','/home/shelf','/home/shelves','/home/collections'].includes(endpoint);
    const pending=(cardEndpoint?requestCardPayloads(path,method,payload,timeoutMs,signal,identity):requestUnshared(path,method,payload,timeoutMs,signal)).then(data=>{
      if(!identity)return data;
      if(identity!==metadataScope())throw Error('Zmieniono sesję Jellyfin');
      if(generation!==metadataGeneration)return data;
      const endpoint=path.split('?')[0];
      if(method==='GET'&&['/home/recommendation-cards','/home/library-cards'].includes(endpoint)&&Array.isArray(data))return data.map(shareCardMetadata);
      if(method==='GET'&&['/home/shelf','/home/collections'].includes(endpoint)&&Array.isArray(data?.items))return {...data,items:data.items.map(shareCardMetadata)};
      if(method==='GET'&&endpoint==='/home/shelves'&&Array.isArray(data))return data.map(row=>Array.isArray(row?.items)?{...row,items:row.items.map(shareCardMetadata)}:row);
      return data;
    });
    if(!join)return pending;
    sharedReads.set(path,pending);
    try{return await pending;}finally{if(sharedReads.get(path)===pending)sharedReads.delete(path);}
  }
  const WATCH_INDEX_TTL=300000; // revalidate at most after five minutes, not an eviction timer
  let watchIndex=null,watchIndexPending=null,watchIndexGeneration=0,watchIndexIdentity='',watchIndexDirty=new Set();
  const watchIndexMetrics={hits:0,misses:0,joined:0,invalidations:0,warmed:0,partialReads:0,partialRows:0,partialFallbacks:0};
  const watchIndexControls=new Set();
  function invalidateWatchIndex(abortPending=false){
    if(abortPending)for(const controller of watchIndexControls)controller.abort();
    watchIndex=null;watchIndexPending=null;watchIndexDirty.clear();watchIndexGeneration++;watchIndexMetrics.invalidations++;
  }
  function markWatchIndexDirty(detail){
    const changes=detail?.rows;
    if(!watchIndexScope()||!watchIndex||Date.now()-watchIndex.at>=WATCH_INDEX_TTL||detail?.complete!==true||!Array.isArray(changes)||!changes.length){invalidateWatchIndex();return;}
    const roots=changes.map(row=>['Movie','Series'].includes(row?.type)&&validId(row.id)?compactId(row.id):['Season','Episode'].includes(row?.type)&&validId(row.id)&&validId(row.rootId)?compactId(row.rootId):null);
    if(roots.some(id=>!id)){invalidateWatchIndex();return;}
    for(const id of roots)watchIndexDirty.add(id);
    if(watchIndexDirty.size>80){invalidateWatchIndex();return;}
    watchIndexPending=null;watchIndexGeneration++;
  }
  function watchIndexScope(){const identity=registryIdentity();if(identity!==watchIndexIdentity){invalidateWatchIndex(true);watchIndexIdentity=identity;}return identity;}
  function watchIndexFresh(){const u=typeof unitedRuntime==='function'?unitedRuntime():null;if(u?.store.ready()&&!u.dirty&&Date.now()-u.last<UNITED_REFRESH_MS)return true;const identity=watchIndexScope();return !!identity&&!!watchIndex&&Date.now()-watchIndex.at<WATCH_INDEX_TTL&&!watchIndexDirty.size;}
  function readWatchIndex(path){
    if(typeof unitedRuntime==='function'&&unitedRuntime())return unitedRead(path,'GET').then(data=>data===undefined?requestUnshared(path,'GET',undefined,90000):data);
    const identity=watchIndexScope();
    if(!identity)return request(path,'GET',undefined,90000);
    if(owner!==currentToken())return Promise.reject(Error('Zmieniono sesję Jellyfin'));
    if(watchIndexFresh()){watchIndexMetrics.hits++;return Promise.resolve(watchIndex.data);}
    if(watchIndexPending){watchIndexMetrics.joined++;return watchIndexPending;}
    watchIndexMetrics.misses++;
    const generation=watchIndexGeneration;
    const controller=typeof AbortController==='function'?new AbortController():null;
    if(controller)watchIndexControls.add(controller);
    const base=watchIndex,dirty=base?[...watchIndexDirty]:[];
    const verify=()=>{if(identity!==watchIndexScope()||generation!==watchIndexGeneration||owner!==currentToken())throw Error('Zmieniono status lub sesję Jellyfin');};
    const load=async()=>{
      if(dirty.length){
        try{
          watchIndexMetrics.partialReads++;
          const read=typeof unitedRuntime==='function'&&unitedRuntime()?request:requestUnshared;
          const patch=await read(path+'?ids='+encodeURIComponent(dirty.join(',')),'GET',undefined,90000,controller?.signal);
          verify();
          if(!patch||typeof patch!=='object'||Array.isArray(patch)||Object.keys(patch).some(id=>!dirty.includes(id)))throw Error('Nieprawidłowa aktualizacja statusów');
          if(Date.now()-base.at<WATCH_INDEX_TTL){
            const merged={...base.data};for(const id of dirty)delete merged[id];Object.assign(merged,patch);
            if(Object.keys(merged).length<=30000){watchIndexMetrics.partialRows+=Object.keys(patch).length;return {data:merged,partial:true};}
          }
        }catch(error){verify();if(/^HTTP (401|403)$/.test(error.message))throw error;}
        watchIndexMetrics.partialFallbacks++;
      }
      const read=typeof unitedRuntime==='function'&&unitedRuntime()?request:requestUnshared;
      return {data:await read(path,'GET',undefined,90000,controller?.signal),partial:false};
    };
    const pending=load().then(({data,partial})=>{
      if(identity!==watchIndexScope()||generation!==watchIndexGeneration||owner!==currentToken())throw Error('Zmieniono status lub sesję Jellyfin');
      if(!data||typeof data!=='object'||Array.isArray(data))throw Error('Nieprawidłowe statusy');
      watchIndexDirty.clear();watchIndex=null;if(Object.keys(data).length<=30000)watchIndex={data,at:partial?base.at:Date.now()};
      return data;
    }).finally(()=>{if(controller)watchIndexControls.delete(controller);if(watchIndexPending===pending)watchIndexPending=null;});
    watchIndexPending=pending;return pending;
  }
  function scheduleWatchWarmup(serial){
    const identity=registryIdentity();if(!identity||navigator.connection?.saveData)return;
    let attempts=0;
    const run=()=>{
      if(!isCurrent(serial)||identity!==registryIdentity()||document.hidden||navigator.connection?.saveData||!homeRoot?.isConnected||watchIndexFresh()||watchIndexPending)return;
      const hold=adaptiveDelay();if(hold>0){adaptiveMetrics.warmupDeferred++;if(++attempts<10)setTimeout(run,Math.max(500,hold+20));return;}
      if(Date.now()<catalogInteractionUntil||Date.now()<nativePlayUntil||recommendationCardInFlight.size||[...rows.values(),...recommendationRows.values()].some(row=>row.busy)){
        if(++attempts<10)setTimeout(run,500);return;
      }
      watchIndexMetrics.warmed++;if(typeof refreshRecommendationWatchStatuses==='function')void refreshRecommendationWatchStatuses(true);else void readWatchIndex('/home/recommendation-watch-status').catch(()=>{});
    };
    setTimeout(run,600);
  }
  function clearWatchForChange(detail){
    if(detail)markWatchIndexDirty(detail);else invalidateWatchIndex();recommendationWatchSnapshot=null;recommendationWatchPending=null;libraryFilterIndex=null;
    ownPage?.refreshWatch?.(detail);
  }
  async function requestUnshared(path, method='GET', payload, timeoutMs=18000, signal=null,rawBlob=false) {
    if(/^\/catalog(?:$|\?|\/sync(?:$|\?)|\/startup(?:$|[/?]))/.test(path)||/^\/home\/startup-mal\/refresh(?:$|\?)/.test(path))throw Error('Stary katalog wycofany — użyj United');
    const diagOwner = owner;
    const requestIdentity = registryIdentity(), requestToken = currentToken();
    const sameRequestSession=()=>requestToken===currentToken()&&diagOwner===owner&&requestIdentity===registryIdentity();
    if(diagOwner!==requestToken)throw Error('Zmieniono sesję Jellyfin');
    const adaptiveStarted=performance.now();
    const diagEnd = (['/catalog','/catalog/sync'].includes(path.split('?')[0])||path==='/catalog/startup'||path==='/catalog/startup/validate'||path==='/catalog/united/sync') ? globalThis.window?.MisioFlixDiagnosticSession?.start('catalog','unknown') : null;
    const control = new AbortController();
    const timeout = window.setTimeout(() => control.abort(), timeoutMs);
    const cancel=()=>control.abort();
    if(signal?.aborted)cancel();else signal?.addEventListener('abort',cancel,{once:true});
    const headerEnd=path==='/catalog/united/sync'?globalThis.window?.MisioFlixDiagnosticSession?.start('united.responseHeaders'):null;
    try {
      const result = await fetch(API + path, {
        method, cache:'no-store', signal:control.signal,
        ...(path==='/catalog/united/partial'?{priority:'high'}:path==='/catalog/united/sync'&&payload?.startup&&unitedState?.partialStart&&window.innerWidth<=768?{priority:'low'}:{}),
        headers: {...authHeader(), ...(payload ? {'Content-Type':'application/json'} : {})},
        ...(payload ? {body:JSON.stringify(payload)} : {})
      });
      headerEnd?.();
      if(!sameRequestSession())throw Error('Zmieniono sesję Jellyfin');
      if (!result.ok) {
        if([401,403].includes(result.status)&&diagOwner===owner&&diagOwner===currentToken()){if(typeof invalidateUnitedAccess==='function')invalidateUnitedAccess(true);invalidateWatchIndex();clearSharedPosters();clearSharedMetadata();if(typeof clearRetainedHome==='function'){clearRetainedHome();clearRecommendationCardCache();}}
        throw new Error(`HTTP ${result.status}`);
      }
      const jsonEnd=path==='/catalog/united/sync'?globalThis.window?.MisioFlixDiagnosticSession?.start('united.responseJson'):null;
      let data;try{data=rawBlob?await result.blob():await result.json();}finally{jsonEnd?.();}
      if(!sameRequestSession())throw Error('Zmieniono sesję Jellyfin');
      if(diagOwner===owner && diagOwner===currentToken()){
        if(['/home/library-cards','/home/recommendation-cards','/home/shelf','/home/shelves','/home/shelves/sync','/home/collections','/home/recommendation-watch-status','/catalog','/catalog/sync'].includes(path.split('?')[0]))adaptiveNoteRead(performance.now()-adaptiveStarted);
        diagEnd?.();
      }
      return data;
    } catch(error) {
      if(!signal?.aborted&&sameRequestSession())globalThis.window?.MisioFlixDiagnosticSession?.apiError();
      throw error;
    } finally { headerEnd?.();window.clearTimeout(timeout);signal?.removeEventListener('abort',cancel); }
  }
  function paw(color) {return globalThis.MisioFlixMarks.paw(document,color,'mf-home-paw');}
  const short = (v,rating=false) => globalThis.MisioFlixMarks.countText(v,{decimal:rating});
  function nativeDetails(id, serverId){
    // Preserve the same URL shape as Jellyfin's own details links, including serverId.
    if(!validId(id))return '#/home';
    let server=String(serverId||'');
    if(!validId(server)){
      const client=window.ApiClient||window.ConnectionManager?.getApiClient?.();
      const candidate=typeof client?.serverId==='function'?client.serverId():client?.serverId;
      server=String(candidate||'');
    }
    if(!validId(server)){
      const sample=document.querySelector('a[href*="/details?id="][href*="serverId="]');
      const match=sample?.getAttribute('href')?.match(/[?&]serverId=([0-9a-f-]{32,36})/i);
      server=match?.[1]||'';
    }
    return '#/details?id='+encodeURIComponent(compactId(id))+
      (validId(server)?'&serverId='+encodeURIComponent(compactId(server)):'');
  }
  // Jellyfin 12.4: Modern /movies and /tv currently fail with React #130 in
  // this user's installation. Native appRouter.getRouteUrl() uses BOTH parentId
  // and serverId for the fallback /list route. v0.4.23 omitted serverId, leaving
  // the list spinning forever. Keep working /mixed (AnimePL) untouched.
  const LIBRARY_ROUTE = /^#\/(?:movies|tv)\?(?:[^#]*&)?topParentId=[0-9a-f-]{32,36}/i;
  function libraryServerId(href=''){
    const api=window.ApiClient||window.ConnectionManager?.getApiClient?.();
    const apiId=typeof api?.serverId==='function'?api.serverId():api?.serverId;
    if(validId(apiId))return compactId(apiId);
    const current=window.ConnectionManager?.getCurrentServer?.();
    if(validId(current?.Id))return compactId(current.Id);
    try{
      const fromLink=new URLSearchParams(String(href).split('?')[1]||'').get('serverId');
      if(validId(fromLink))return compactId(fromLink);
    }catch{}
    const native=document.querySelector('a[href*="serverId="]');
    if(native){
      try{
        const found=new URLSearchParams((native.getAttribute('href')||'').split('?')[1]||'').get('serverId');
        if(validId(found))return compactId(found);
      }catch{}
    }
    return '';
  }
  function libraryListUrl(id, href=''){
    if(!validId(id))return '';
    const server=libraryServerId(href);
    // Fail closed. A /list URL without serverId was the cause of the endless
    // spinner; never replace a working native URL with an incomplete fallback.
    if(!validId(server))return '';
    return '#/list?parentId='+encodeURIComponent(compactId(id))+'&serverId='+encodeURIComponent(server);
  }
  function safeLibraryHref(href,id){
    if(ownLibrariesEnabled()&&ownLibraryKinds.has(ownRegistryCurrent()?.byId.get(compactId(id))?.category))return ownLibraryHref(id)||href;
    if(!LIBRARY_ROUTE.test(href||''))return href;
    return libraryListUrl(id,href)||href;
  }
  function interceptLibraryNavigation(event){
    const link=event.target.closest?.('a[href]');
    if(!link)return;
    if(link.closest?.('.mf-menu-editing')||event.defaultPrevented||event.button!==0||event.metaKey||event.ctrlKey||event.shiftKey||event.altKey||link.hasAttribute('download')||link.target&&link.target!=='_self')return;
    const href=link.getAttribute('href')||'';
    if(ownLibrariesEnabled()){
      const id=nativeOwnLibraryTarget(href),reg=ownRegistryCurrent();
      const spec=ownLibraryRoute(href);
      const target=spec?href:ownLibraryKinds.has(reg?.byId.get(id)?.category)?ownLibraryHref(id):'';
      if(target){event.preventDefault();event.stopImmediatePropagation();if(window.location.hash!==target)window.location.hash=target;return;}
      if(id&&reg?.removed.has(id)){event.preventDefault();event.stopImmediatePropagation();return;}
    }
    if(!LIBRARY_ROUTE.test(href))return;
    let id='';
    try{id=new URLSearchParams(href.split('?')[1]).get('topParentId')||'';}catch{}
    const target=libraryListUrl(id,href);
    if(!target)return;
    // Native header shortcuts and our shelf buttons must use the same safe
    // destination. Never rewrite details, plugin pages, or arbitrary routes.
    event.preventDefault();event.stopPropagation();event.stopImmediatePropagation();
    if(window.location.hash!==target)window.location.hash=target;
  }
  function normalizeLibraryRoute(){
    const route=window.location.hash||'';
    let id='',target='';
    if(LIBRARY_ROUTE.test(route)){
      try{id=new URLSearchParams(route.split('?')[1]).get('topParentId')||'';}catch{}
      target=libraryListUrl(id,route);
    }else if(/^#\/list\?parentId=[0-9a-f-]{32,36}$/i.test(route)){
      // Repair incomplete v0.4.23 deep links/bookmarks, but no other /list
      // links (genres, folders, people, etc.).
      try{id=new URLSearchParams(route.split('?')[1]).get('parentId')||'';}catch{}
      target=libraryListUrl(id,route);
    }
    if(!target || target===route)return false;
    window.location.replace(window.location.pathname+window.location.search+target);
    return true;
  }
  function imageFor(item,height=480){
    const size=[120,160,240,320,480,640,720,800,960,1200,1440,1920].includes(height)?height:480;
    return validId(item?.id) && item?.hasPrimary
      ? `/Items/${compactId(item.id)}/Images/Primary?maxHeight=${size}&quality=84`
      : '';
  }
  function measuredPosterHeight(bounds){
    return globalThis.window?.MisioFlixDiagnostics?.primaryPosterHeight?.(bounds,globalThis.window?.devicePixelRatio)??480;
  }
  function posterVariantHeight(item,url){
    if(!url)return 0;
    for(const size of [120,160,240,320,480,640,720,800,960,1200,1440,1920])if(imageFor(item,size)===url)return size;
    return 0;
  }
  function adequateSharedPosterUrl(item,height){
    if(!sharedPosters.size||!sharedPosterIdentity())return '';
    pruneSharedPosters();
    for(const size of [120,160,240,320,480,640,720,800,960,1200,1440,1920]){
      if(size<height)continue;
      const url=imageFor(item,size);if(url&&sharedPosters.has(url))return url;
    }
    return '';
  }
  function takeAdequateSharedPoster(item,height){
    const url=adequateSharedPosterUrl(item,height);
    return url?takeSharedPoster(url):null;
  }
  // Shared primary-image pool across all five card surfaces. The current
  // authorised DTO must still be obtained by the destination's normal path.
  // No image URL assignment on a hit; no speculative network fetch here.
  const sharedPosters=new Map(),posterOrigins=new WeakMap();
  const SHARED_POSTER_AGE=20000,SHARED_POSTER_LIMIT=globalThis.navigator?.deviceMemory>0&&globalThis.navigator?.deviceMemory<=4?12:24;
  const SHARED_POSTER_BYTES=(SHARED_POSTER_LIMIT===12?12:24)*1024*1024;
  let sharedPosterScope='',sharedPosterEpoch=0,sharedPosterTimer=0,sharedPosterBytes=0,sharedPosterHits=0,sharedPosterOffers=0;
  function clearSharedPosters(){
    clearTimeout(sharedPosterTimer);sharedPosterTimer=0;sharedPosters.clear();sharedPosterBytes=0;sharedPosterEpoch++;
  }
  function sharedPosterIdentity(){
    const identity=registryIdentity();
    if(identity!==sharedPosterScope){clearSharedPosters();sharedPosterScope=identity;sharedPosterHits=sharedPosterOffers=0;}
    return identity&&owner===currentToken()&&!document.hidden?identity:'';
  }
  function trackPoster(img,url,handler=null){
    const identity=sharedPosterIdentity();if(identity)posterOrigins.set(img,{identity,url,epoch:sharedPosterEpoch,handler});
  }
  function removeSharedPoster(url){const p=sharedPosters.get(url);if(!p)return;sharedPosters.delete(url);sharedPosterBytes-=p.bytes;}
  function pruneSharedPosters(){
    clearTimeout(sharedPosterTimer);sharedPosterTimer=0;const now=Date.now();
    for(const [url,p] of sharedPosters)if(now-p.at>=SHARED_POSTER_AGE||p.img.isConnected)removeSharedPoster(url);
    while(sharedPosters.size>SHARED_POSTER_LIMIT||sharedPosterBytes>SHARED_POSTER_BYTES)removeSharedPoster(sharedPosters.keys().next().value);
    if(sharedPosters.size)sharedPosterTimer=setTimeout(pruneSharedPosters,Math.max(1,SHARED_POSTER_AGE-(now-sharedPosters.values().next().value.at)));
  }
  function offerSharedPoster(img){
    const identity=sharedPosterIdentity(),origin=img&&posterOrigins.get(img);
    if(!identity||!origin||origin.identity!==identity||origin.epoch!==sharedPosterEpoch||img.isConnected||!img.complete||!img.naturalWidth||!img.naturalHeight||img.getAttribute('src')!==origin.url)return;
    const bytes=img.naturalWidth*img.naturalHeight*4;if(bytes>SHARED_POSTER_BYTES)return;
    // Remove the former card's error closure before detaching its image.
    if(origin.handler)img.removeEventListener('error',origin.handler);
    img.onload=img.onerror=null;img.remove();posterOrigins.delete(img);
    removeSharedPoster(origin.url);sharedPosters.set(origin.url,{img,bytes,at:Date.now()});sharedPosterBytes+=bytes;sharedPosterOffers++;pruneSharedPosters();
  }
  function shareDiscardedPosters(root){
    if(!root||root.isConnected)return;
    for(const img of root.querySelectorAll('.mf-home-cover,[data-mf-primary-image]'))offerSharedPoster(img);
  }
  function hasSharedPoster(url){if(!sharedPosterIdentity()||!sharedPosters.size)return false;pruneSharedPosters();return sharedPosters.has(url);}
  function takeSharedPoster(url){
    if(!hasSharedPoster(url))return null;
    const p=sharedPosters.get(url);removeSharedPoster(url);pruneSharedPosters();sharedPosterHits++;return p.img;
  }
  function sharedPosterStats(){sharedPosterIdentity();pruneSharedPosters();return {size:sharedPosters.size,estimatedBytes:sharedPosterBytes,hits:sharedPosterHits,offers:sharedPosterOffers};}
  function ensureHomeCollectionPreviewObserver(){
    if(homeCollectionPreviewObserver || typeof IntersectionObserver!=='function')return;
    homeCollectionPreviewObserver=new IntersectionObserver(entries=>{const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.observerStart?.('home.IntersectionObserver.1',entries);try{
      for(const entry of entries){
        if(!entry.isIntersecting)continue;
        homeCollectionPreviewObserver.unobserve(entry.target);
        const link=entry.target;
        const id=link?.dataset?.mfCollectionPreviewId||'';
        if(validId(id))enqueueHomeCollectionPreview(link,id);
      }
    }finally{mfPerfEnd243?.();}},{rootMargin:'180px 0px',threshold:0.01});
  }
  function collectionPreviewKey(id){
    const identity=registryIdentity();
    return identity&&validId(id)?identity+':'+compactId(id):'';
  }
  function queueHomeCollectionPreview(link,id){
    if(!link || !validId(id))return;
    link.dataset.mfCollectionPreviewId=compactId(id);
    const cached=homeCollectionPreviewCache.get(collectionPreviewKey(id));
    if(cached && Array.isArray(cached.ids) && cached.expires>Date.now()){
      paintHomeCollectionPreview(link,cached.ids);return;
    }
    if(cached && cached.ids===null && cached.expires>Date.now())return;
    ensureHomeCollectionPreviewObserver();
    if(homeCollectionPreviewObserver)homeCollectionPreviewObserver.observe(link);
    else window.setTimeout(()=>enqueueHomeCollectionPreview(link,id),0);
  }
  function enqueueHomeCollectionPreview(link,id){
    const key=collectionPreviewKey(id);
    if(!key || homeCollectionPreviewLoading.has(key))return;
    homeCollectionPreviewLoading.add(key);
    homeCollectionPreviewQueue.push({link,id:compactId(id),key});
    drainHomeCollectionPreviewQueue();
  }
  function drainHomeCollectionPreviewQueue(){
    // Avoid a burst of requests when many BoxSets enter view together.
    while(homeCollectionPreviewActive<3 && homeCollectionPreviewQueue.length){
      const task=homeCollectionPreviewQueue.shift();
      homeCollectionPreviewActive++;
      void loadHomeCollectionPreview(task).finally(()=>{
        homeCollectionPreviewActive--;
        homeCollectionPreviewLoading.delete(task.key);
        drainHomeCollectionPreviewQueue();
      });
    }
  }
  async function loadHomeCollectionPreview({link,id,key}){
    const uid=currentUserId();
    const activeToken=currentToken();
    if(!validId(uid)||!activeToken||!link?.isConnected||
       link.dataset.mfCollectionPreviewId!==id||key!==collectionPreviewKey(id))return;
    const u=typeof unitedRuntime==='function'?unitedRuntime():null;
    if(u&&!u.unsupported){try{if(!(u.store.ready()&&!u.dirty))await ensureUnited(u);}catch{return;}if(uid!==currentUserId()||activeToken!==currentToken()||key!==collectionPreviewKey(id)||u.identity!==registryIdentity())return;if(u.store.ready()){const collection=u.store.get(id);if(collection?.type==='BoxSet'){const ids=(collection.member_ids||[]).filter(key=>u.store.get(key)?.has_image).slice(0,4);if(link.isConnected)paintHomeCollectionPreview(link,ids);}return;}if(!u.unsupported)return;}
    const cached=homeCollectionPreviewCache.get(key);
    if(cached && cached.expires>Date.now()){
      if(Array.isArray(cached.ids))paintHomeCollectionPreview(link,cached.ids);
      return;
    }
    const api=window.ApiClient||window.ConnectionManager?.getApiClient?.();
    const query=new URLSearchParams({ParentId:id,Recursive:'false',StartIndex:'0',Limit:'32',
      EnableImages:'true',ImageTypeLimit:'1',EnableUserData:'false'});
    const relative='Users/'+encodeURIComponent(uid)+'/Items?'+query;
    const url=typeof api?.getUrl==='function'?api.getUrl(relative):'/'+relative;
    const controller=new AbortController();
    const timeout=window.setTimeout(()=>controller.abort(),15000);
    try{
      const response=await fetch(url,{signal:controller.signal,
        headers:{Authorization:`MediaBrowser Client="MisioFlix", Device="Jellyfin Web", DeviceId="misioflix-home-collections", Version="0.4.98", Token="${activeToken.replace(/["\r\n]/g,'')}"`}});
      if(!response.ok)return;
      const data=await response.json();
      const ids=(Array.isArray(data.Items)?data.Items:[])
        .filter(item=>validId(item?.Id)&&item?.ImageTags?.Primary)
        .slice(0,4).map(item=>compactId(item.Id));
      if(key!==collectionPreviewKey(id)||owner!==currentToken())return;
      // Short TTL: a newly added child/poster should eventually be picked up.
      homeCollectionPreviewCache.set(key,{ids:ids.length?ids:null,expires:Date.now()+(ids.length?300000:60000)});
      if(ids.length && currentUserId()===uid && currentToken()===activeToken&&key===collectionPreviewKey(id)){
        // A collection can appear in both the shelf and the directory. Update
        // all mounted instances, not only the card that initiated the request.
        for(const node of homeRoot?.querySelectorAll('[data-mf-collection-preview-id="'+id+'"]')||[])
          paintHomeCollectionPreview(node,ids);
      }
    }catch{
      // Read-only decoration: keep the existing placeholder on any API failure.
    }finally{window.clearTimeout(timeout);}
  }
  function paintHomeCollectionPreview(link,ids){
    if(!Array.isArray(ids)||!ids.length||!link?.isConnected)return;
    if(link.querySelector(':scope > .mf-home-cover')||link.querySelector(':scope > .mf-home-collection-preview'))return;
    const grid=own('div','mf-home-collection-preview');
    grid.setAttribute('aria-hidden','true');
    for(const id of ids){
      const cell=own('span','mf-home-mosaic-cell');grid.appendChild(cell);
      if(!mountPrimaryPoster(cell,{id,hasPrimary:true},{className:'',speculate:false,onFailure:()=>{
        cell.remove();
        if(!grid.childElementCount){
          grid.remove();link.classList.remove('mf-home-has-preview');
          link.classList.add('mf-home-no-cover');
        }else grid.dataset.count=String(grid.childElementCount);
      }}))cell.remove();
    }
    if(!grid.childElementCount)return;
    grid.dataset.count=String(grid.childElementCount);
    link.insertBefore(grid,link.firstChild);
    link.classList.add('mf-home-has-preview');
    link.classList.remove('mf-home-no-cover');
  }
  let visiblePosterLoader;
  let posterUpgradeLoader,posterBudget;
  function getPosterBudget(){return posterBudget??=window.MisioFlixDiagnostics?.createPosterBudget?.();}
  function deferPrimaryPoster(img,assign,speculate=true){
    const identity=registryIdentity();
    if(!identity||owner!==currentToken())return false;
    visiblePosterLoader??=window.MisioFlixDiagnostics?.createVisiblePosterLoader?.(window,{budget:getPosterBudget(),allowSpeculation:()=>adaptiveDelay()<=0&&!recommendationCardInFlight.size&&![...rows.values(),...recommendationRows.values()].some(row=>row.busy),onReuse:(previous,actual)=>startupProbe?.posterReplaced?.(previous,actual)});
    if(!visiblePosterLoader)return false;
    visiblePosterLoader.defer(img,assign,()=>identity===registryIdentity()&&owner===currentToken(),speculate);
    return true;
  }
  // One primary-image path for cards, resume, information and mosaic cells.
  function mountPrimaryPoster(link,item,{preview=false,preparedImage=null,className='mf-home-cover',alt='',onFailure=null,upgrade=true,speculate=true}={}){
    const imgUrl=preview?item.previewImage:imageFor(item);
    if(!imgUrl)return false;
    {
      // A completed warmed image goes through the same measured-variant
      // check as other shared assets. An already in-flight library image was
      // sized against its current grid; transferring it does not restart it.
      if(!preview&&preparedImage?.complete)offerSharedPoster(preparedImage);
      const ready=!preview&&preparedImage&&!preparedImage.complete?preparedImage:null;
      let img=ready||own('img',className);
      img.className=className;img.dataset.mfPrimaryImage='1';
      let assignedUrl=ready?.getAttribute('src')||imgUrl;
      img.setAttribute('alt',alt);
      img.setAttribute('loading','lazy');
      img.setAttribute('decoding','async');
      const onError=()=>{
        img.remove();
        onFailure?.();
      };
      img.addEventListener('error',onError,{once:true});
      if(ready){img.fetchPriority='auto';if(!preview)trackPoster(img,assignedUrl,onError);}
      else{
        const assign=bounds=>{
          const height=!preview?measuredPosterHeight(bounds):480;
          const cached=!preview?takeAdequateSharedPoster(item,height):null;
          if(cached){
            const previous=img;previous.removeEventListener('error',onError);
            cached.className=className;cached.dataset.mfPrimaryImage='1';cached.alt=alt;cached.loading=previous.loading;cached.decoding='async';
            cached.fetchPriority=previous.fetchPriority==='high'?'high':'auto';
            assignedUrl=cached.getAttribute('src');img=cached;
            img.addEventListener('error',onError,{once:true});trackPoster(img,assignedUrl,onError);
            previous.replaceWith(img);return img;
          }
          assignedUrl=!preview?imageFor(item,height):imgUrl;
          if(!preview)trackPoster(img,assignedUrl,onError);
          img.src=assignedUrl;
          // Diagnostics are optional for the standalone poster renderer.
          if(typeof adaptiveMetrics!=='undefined')adaptiveMetrics.posterSrcAssignments++;
        };
        // Preview samples and older engines keep native lazy loading.
        if(preview||typeof deferPrimaryPoster!=='function'||!deferPrimaryPoster(img,assign,speculate))assign();
      }
      link.appendChild(img);
      if(upgrade&&!preview&&typeof window!=='undefined'){
        const identity=registryIdentity(),valid=()=>!!identity&&identity===registryIdentity()&&owner===currentToken()&&!document.hidden;
        if(valid()){
          posterUpgradeLoader??=window.MisioFlixDiagnostics?.createPosterUpgradeLoader?.(window,{budget:getPosterBudget()});
          posterUpgradeLoader?.register(link,{
            valid,
            needed(bounds){
              if(!img.complete||!img.naturalWidth||!img.isConnected||img.dataset?.mfPosterPending==='1')return 0;
              const old=posterVariantHeight(item,img.getAttribute('src')),height=measuredPosterHeight(bounds);
              return old&&height>old?height:0;
            },
            async run(height,stillValid,signal){
              if(!stillValid())return false;
              const previous=img,cached=takeAdequateSharedPoster(item,height),next=cached||own('img',className);
              const url=cached?cached.getAttribute('src'):imageFor(item,height);
              next.className=className;next.dataset.mfPrimaryImage='1';next.alt=alt;next.loading='eager';next.decoding='async';next.fetchPriority='low';
              if(!cached){
                trackPoster(next,url);
                const loaded=await new Promise(resolve=>{
                  let timer=0,settled=false;const done=ok=>{if(settled)return;settled=true;clearTimeout(timer);signal?.removeEventListener('abort',cancel);next.onload=next.onerror=null;resolve(ok);};
                  const cancel=()=>{next.removeAttribute('src');done(false);};
                  next.onload=()=>done(true);next.onerror=()=>done(false);
                  timer=setTimeout(cancel,15000);signal?.addEventListener('abort',cancel,{once:true});
                  if(signal?.aborted){cancel();return;}
                  next.src=url;if(typeof adaptiveMetrics!=='undefined')adaptiveMetrics.posterSrcAssignments++;
                });
                if(!loaded)return false;
              }
              try{if(typeof next.decode==='function')await next.decode();}catch{return false;}
              if(!stillValid()||img!==previous||!next.naturalWidth){if(valid())offerSharedPoster(next);return false;}
              previous.removeEventListener('error',onError);
              next.fetchPriority='auto';img=next;assignedUrl=url;
              next.addEventListener('error',onError,{once:true});trackPoster(next,url,onError);
              previous.replaceWith(next);offerSharedPoster(previous);
              if(typeof startupProbe!=='undefined')startupProbe?.posterReplaced?.(previous,next);
              return true;
            }
          });
        }
      }
    }
    return true;
  }
  function makePoster(item,preview=false,preparedImage=null){
    const nonAnimeMedia=!item.anime&&['Movie','Series','Season'].includes(item.type);
    const link=set(own('a','mf-home-poster'+(nonAnimeMedia?' mf-local-media-poster':'')), 'href', nativeDetails(item.id,item.serverId));
    if(item.anime&&!preview){link.dataset.mfItemId=compactId(item.id);if(Number(item.malId)>0)link.dataset.mfMalId=String(item.malId);}
    if(nonAnimeMedia&&validId(item.id))link.dataset.mfLocalId=compactId(item.id);
    link.setAttribute('aria-label',`Szczegóły: ${item.title || 'Pozycja'}`);
    const noCover=()=>{link.classList.add('mf-home-no-cover');if(item.type==='BoxSet'&&validId(item.id))queueHomeCollectionPreview(link,item.id);};
    if(!mountPrimaryPoster(link,item,{preview,preparedImage,onFailure:noCover}))noCover();
    const stats=[];
    let collection=null,collectionTotal=null;
    const addStat=(v,label,color,rating=false,overrideText=null)=>{
      const val=overrideText??short(v,rating);
      if(!val)return;
      stats.push({cls:'mf-home-stat'+(nonAnimeMedia?' mf-local-media-stat':''),label,value:val,icon:paw(color)});
    };
    if(item.type==='BoxSet'){
      // The same right-top collection counter is used in the home shelf and
      // the full Collections directory. Keep the left kind/year stack intact.
      const collectionSize=short(item.collectionCount);
      if(collectionSize)collectionTotal={cls:'mf-home-collection-count',value:collectionSize};
    }else{
      if(item.type!=='Movie'){
        // On the *separate anime Season search tile*, show the literal NFO
        // season ordinal as a RED paw above the BLUE episode-count paw.
        // Never use the GOLD 'number of seasons' paw for a Season.
        if(item.anime&&item.type==='Season'){
          const number=Number(item.seasonNumber);
          if(Number.isSafeInteger(number)&&number>0){
            const label=`Season ${String(number).padStart(2,'0')}`;
            addStat(number,label,globalThis.MisioFlixMarks.colors.ordinal,false,String(number).padStart(2,'0'));
          }
        }
        addStat(item.seasons,'Sezony',globalThis.MisioFlixMarks.colors.season);
        addStat(item.episodes,'Odcinki',globalThis.MisioFlixMarks.colors.episodes);
      }
      // Personal Jellyfin rating, not a community score or MAL score.
      if(nonAnimeMedia){
        const score=Number((preview?item.userRating:globalThis.window?.MisioFlixPersonalRatingFor?.(item.id)??item.userRating));
        if(Number.isFinite(score)&&score>=1&&score<=10)
          addStat(score,'Moja ocena Jellyfin',globalThis.MisioFlixMarks.colors.rating,true,String(score));
      }
      if(preview&&item.anime&&item.malRating)stats.push({tag:'span',cls:'mf-home-stat mf-home-mal-score',label:'Moja ocena MAL',numberClass:'mf-mal-score-number',value:String(item.malRating),icon:globalThis.MisioFlixMarks.paw(document,globalThis.MisioFlixMarks.colors.rating,'mf-home-paw','mf-mal-rating-paw')});
      // Films and series use local playback state.
      // A real BoxSet membership is independent of watched state and local playback.
      const size=Number(item.memberCollectionCount);
      if((item.type==='Movie'||item.type==='Series')&&Number.isInteger(size)&&size>0){
        collection={tag:'span',cls:'mf-home-stat mf-home-member-collection',numberClass:'mf-home-stat-number',iconClass:'mf-home-box-icon',value:size,name:item.memberCollectionName};
      }
    }
    globalThis.MisioFlixMarks.posterContent(own,link,{
      header:{cls:'mf-home-top-left',kind:item.type==='BoxSet'?'collection':item.anime?'anime':item.type==='Movie'?'film':'serial',year:item.year?String(item.year).slice(0,14):'',kindClass:'mf-home-kind',yearClass:'mf-home-year'+(nonAnimeMedia?' mf-local-media-year':'')},
      statsClass:'mf-home-stats'+(nonAnimeMedia?' mf-local-media-stats':''),stats,collection,collectionTotal,
      genres:{cls:'mf-home-genres'+(nonAnimeMedia?' mf-local-media-genres':''),chipClass:'mf-home-genre',values:item.genres,options:{limit:64}}
    });
    // A collection has no single watched state: don't show a misleading frame.
    if(item.type!=='BoxSet'){
      const state=['unwatched','started','watched'].includes(item.watchStatus)?item.watchStatus:'unknown';
      link.setAttribute('data-mf-watch',item.anime?'unknown':(preview?state:globalThis.window?.MisioFlixLocalWatchState?.(item.id,state)??state));
    }
    if(preview){link.removeAttribute('href');link.dataset.mfRoundState=item.roundState; if(item.pending)link.dataset.mfRoundPending='1';const flags=globalThis.MisioFlixMarks.flagRow(document,item.flags);if(flags){flags.dataset.mfPreviewFlags='1';link.append(flags);}}
    return link;
  }
  // 160: support the legacy Jellyfin webcomponents registration as well as v1.
  function nativeItemsContainer(cls){
    const node=createNativeElement('div','emby-itemscontainer');
    node.setAttribute('is','emby-itemscontainer');
    // Keep our layout out of Jellyfin's generic native grid discovery.
    node.className=cls+' mf-native-play-container';
    return node;
  }
  function nativeContainerReady(node){
    if(!node)return false;
    const ctor=window.customElements?.get('emby-itemscontainer');
    return Boolean((ctor&&node instanceof ctor)||
      (typeof node.attachedCallback==='function'&&typeof node.detachedCallback==='function'));
  }
  function createNativeElement(tag,name){
    let node;
    // The original Home builder constructs its customized elements as HTML.
    try{
      const wrapper=document.createElement('div');
      wrapper.innerHTML=`<${tag} is="${name}"></${tag}>`;
      node=wrapper.firstElementChild;
    }catch{}
    if(name==='emby-itemscontainer'&&nativeContainerReady(node))return node;
    // Legacy v0 accepts a string; v1 accepts an options object.
    try{
      const candidate=document.createElement(tag,name);
      if(name==='emby-itemscontainer'&&nativeContainerReady(candidate))return candidate;
      if(!node)node=candidate;
    }catch{}
    try{
      const candidate=document.createElement(tag,{is:name});
      if(name==='emby-itemscontainer'&&nativeContainerReady(candidate))return candidate;
      if(!node)node=candidate;
    }catch{}
    return node||document.createElement(tag);
  }
  function nativePlayIdentity(item,id,type,ticks){
    if(!validId(id)||!['Movie','Episode','Series','Season'].includes(type))return null;
    const api=window.ApiClient||window.ConnectionManager?.getApiClient?.();
    const active=typeof api?.serverId==='function'?api.serverId():api?.serverId;
    const server=validId(item.serverId)?compactId(item.serverId):validId(active)?compactId(active):typeof libraryServerId==='function'?libraryServerId():'';
    if(!server||(validId(active)&&server!==compactId(active)))return null;
    return {id:compactId(id),server,type,ticks:Number.isSafeInteger(Number(ticks))&&Number(ticks)>0?Number(ticks):0};
  }
  function stampNativePlayCard(card,identity){
    card.classList.add('card','mf-native-play-card');
    const folder=['Series','Season'].includes(identity.type);
    for(const [name,value] of Object.entries({'data-id':identity.id,'data-serverid':identity.server,
      'data-type':identity.type,'data-mediatype':folder?'Unknown':'Video',
      'data-isfolder':String(folder),'data-context':'home'}))card.setAttribute(name,value);
    if(identity.ticks>0&&!folder)card.setAttribute('data-positionticks',String(identity.ticks));
    else card.removeAttribute('data-positionticks');
  }
  let nativePlayUntil=0;
  function nativePlayButton(card,identity,label,details){
    const button=createNativeElement('button','paper-icon-button-light');
    globalThis.MisioFlixMarks.playControl(own,button,{cls:'mf-home-native-play cardOverlayButton cardOverlayFab-primary itemAction paper-icon-button-light',label:'Odtwarzaj: '+label});
    const renderToken=currentToken();
    button.addEventListener('click',event=>{
      const now=Date.now();
      const stop=()=>{event.preventDefault();event.stopImmediatePropagation();};
      if(now<nativePlayUntil||!renderToken||currentToken()!==renderToken||renderToken!==owner){stop();return;}
      const current=nativePlayIdentity({serverId:identity.server},identity.id,identity.type,identity.ticks);
      if(!current){stop();return;}
      // Fresh resume data wins over a rendered card snapshot, when available.
      if(!['Series','Season'].includes(identity.type)){
        const saved=[...resumeData.items,...resumeData.hidden].find(e=>compactId(e.resumeId)===identity.id);
        if(saved){current.ticks=!saved.nextUp&&Number.isSafeInteger(Number(saved.positionTicks))?Math.max(0,Number(saved.positionTicks)):0;}
      }
      stampNativePlayCard(card,current);
      nativePlayUntil=now+1800;
      const container=button.closest('[is="emby-itemscontainer"]');
      // A missing v1 registry does not imply a missing legacy component.
      if(nativeContainerReady(container)){if(typeof rememberListingPlayback==='function')rememberListingPlayback(current.id);return;}
      stop();
      // Explicit Play must never silently navigate to details.
      showNativePlaybackWarning();
    });
    return button;
  }
  // A non-native/virtualized library card has no delegated itemscontainer.
  // Dispatch through the same customized element + card + Resume action as Home,
  // without changing the library's React tree, routes, or scroll controller.
  function nativeCardResume(identity){
    const token=currentToken();
    if(!token||!identity||Date.now()<nativePlayUntil)return false;
    const current=nativePlayIdentity({serverId:identity.server},identity.id,identity.type,identity.ticks);
    if(!current)return false;
    const container=nativeItemsContainer('mf-native-play-bridge');
    container.hidden=true;container.setAttribute('aria-hidden','true');
    const card=own('div','');stampNativePlayCard(card,current);
    const button=createNativeElement('button','paper-icon-button-light');
    button.type='button';button.setAttribute('is','paper-icon-button-light');
    button.className='itemAction cardOverlayButton cardOverlayFab-primary paper-icon-button-light';
    button.setAttribute('data-action','resume');
    const wrap=own('div','mf-home-play-poster-wrap');wrap.appendChild(button);card.appendChild(wrap);container.appendChild(card);
    document.body.appendChild(container);
    if(!nativeContainerReady(container)||currentToken()!==token){container.remove();return false;}
    nativePlayUntil=Date.now()+1800;
    try{button.click();}finally{window.setTimeout(()=>container.remove(),2000);}
    return true;
  }
  function posterWithNativePlay(card,poster,identity,label,details){
    if(!identity)return poster;
    stampNativePlayCard(card,identity);
    const wrap=own('div','mf-home-play-poster-wrap');
    append(wrap,poster,nativePlayButton(card,identity,label,details));
    return wrap;
  }
  function makeCard(item){return renderCard(item,false);}
  function renderCard(item,preview=false){return renderPreparedCard(item,preview);}
  function renderPreparedCard(item,preview=false,preparedImage=null){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('home.renderCard');try{
    const nonAnimeMedia=!item.anime&&['Movie','Series','Season'].includes(item.type);
    const identity=!preview&&['Movie','Series','Season'].includes(item.type)?nativePlayIdentity(item,item.id,item.type,item.positionTicks):null;
    const card=own(identity?'div':'article','mf-home-card'+(item.type==='BoxSet'?' mf-home-collection-card':'')+(nonAnimeMedia?' mf-local-media-card':''));
    const poster=makePoster(item,preview,preparedImage);
    const title=set(own('a','mf-home-card-title'+(nonAnimeMedia?' mf-local-media-title':''),globalThis.MisioFlixMarks.titleText(item.title)), 'href',nativeDetails(item.id,item.serverId));
    const info=globalThis.MisioFlixMarks.infoControl(own,{cls:'mf-home-card-info-button',label:'Informacje: '+globalThis.MisioFlixMarks.titleText(item.title),hint:'Pełna nazwa, opis i gatunki'});
    if(preview){title.removeAttribute('href');card.classList.add('card','mf-native-play-card');card.inert=true;card.dataset.mfPreviewCard='1';}else info.addEventListener('click',()=>openCardInfo(item,info));
    const samplePoster=()=>{const wrap=own('div','mf-home-play-poster-wrap'),play=globalThis.MisioFlixMarks.playControl(own,own('button'),{cls:'mf-home-native-play cardOverlayButton cardOverlayFab-primary itemAction paper-icon-button-light',native:false});if(item.full)play.dataset.mfPlayFull=item.full;if(item.rewatch)play.dataset.mfPlayRewatch=item.rewatch;wrap.append(poster,play);return wrap;};
    return globalThis.MisioFlixMarks.cardContent(own,card,{
      poster:preview?samplePoster():posterWithNativePlay(card,poster,identity,item.title||'Brak tytułu',nativeDetails(item.id,item.serverId)),
      bodyClass:'mf-home-card-body',titleRowClass:'mf-home-card-title-row',title,info,
      alias:item.matchedAlias?{cls:'mf-home-card-search-alias',text:`Dopasowano: ${item.matchedAlias}`}:null,
      description:{cls:'mf-home-card-desc'+(nonAnimeMedia?' mf-local-media-desc':''),value:item.description}
    });
  }finally{mfPerfEnd243?.();}}
  function makeWatchlistCard(item){
    const card=makeCard(item);
    card.querySelector('.mf-home-card-desc')?.remove();
    // Keep language badges clear of genre text in the short landscape image.
    card.querySelector('.mf-home-genres')?.remove();
    const names=globalThis.MisioFlixMarks.genreNames(item.genres,{normalize:true,unique:true,lowercase:true});
    if(names.length){
      const line=own('div','mf-home-watchlist-genres',names.join(' · '));
      line.title=names.join(' · ');
      card.querySelector('.mf-home-card-body')?.prepend(line);
    }
    addWatchlistRemove(card,item);
    return card;
  }
  // Shared carousel UI; adapters retain the data source and sorting semantics.
  const shelfSortModes=[['shuffle','random','mf-home-shuffle','Losuj ↻'],['reset','latest','mf-home-latest','Ostatnio dodane'],['recent','recent','mf-home-recent','Ostatnio oglądane'],['finish','finish','mf-home-finish','Dokończ']];
  function shelfArrows(label){
    const prev=own('button','mf-home-nav','‹'),next=own('button','mf-home-nav','›');
    prev.type=next.type='button';
    prev.setAttribute('aria-label','Przewiń '+label+' w lewo');next.setAttribute('aria-label','Przewiń '+label+' w prawo');
    return {prev,next};
  }
  function syncShelfSort(row){
    if(row.customSort)row.customSort.value=row.mode;
    for(const [key,mode] of shelfSortModes){const button=row[key];if(!button)continue;button.classList.toggle('mf-home-view-active',row.mode===mode);button.setAttribute('aria-pressed',String(row.mode===mode));}
  }
  function setShelfSortBusy(row,busy){
    for(const [key] of shelfSortModes)if(row[key])row[key].disabled=busy;
    if(row.customSort)row.customSort.disabled=busy;
  }
  function shelfToolbar({label,history=true,mode}){
    const tools=own('div','mf-home-actions'),buttons={};
    for(const [key,sort,cls,text] of shelfSortModes){
      if(!history&&(key==='recent'||key==='finish')){buttons[key]=null;continue;}
      const button=own('button','mf-home-button '+cls+(sort===mode?' mf-home-view-active':''),text);button.type='button';
      button.setAttribute('aria-pressed',String(sort===mode));buttons[key]=button;tools.appendChild(button);
    }
    const {prev,next}=shelfArrows(label);append(tools,prev,next);return {tools,buttons,prev,next};
  }
  function standardShelfControls(section,top,heading,{label,scrollLabel=label,history=true,mode,message}){
    const {tools,buttons,prev,next}=shelfToolbar({label,history,mode});top.className+=' mf-home-standard-heading';append(top,heading,tools);
    const scroll=nativeItemsContainer('mf-home-shelf-scroll');scroll.setAttribute('aria-label',scrollLabel);
    scroll.appendChild(own('p','mf-home-empty',message));append(section,top,scroll);
    return {section,scroll,...buttons,prev,next,mode};
  }
  function connectShelfSort(row,changeMode){
    for(const [key,mode] of shelfSortModes)row[key]?.addEventListener('click',()=>changeMode(mode));
  }
  function shelfCanPage(row){return !row.busy&&(row.hasMore||row.partialPreview===true)&&(row.isGenre||['latest','recent','finish'].includes(row.mode));}
  function shelfNearEnd(scroll,threshold){return scroll.scrollLeft+scroll.clientWidth>=scroll.scrollWidth-threshold;}
  function shelfNextPage(row){
    // A ranked prefix has no verified continuation. Remember demand without
    // pretending hasMore is known; the authoritative handoff may satisfy it.
    if(row.partialPreview){
      row.partialPageRequested=true;
      if(row.partialRanked===true&&!row.partialExpanded&&!row.partialExtension)return expandPartialShelf(unitedState,row);
      return;
    }
    return row.isGenre?loadRecommendationPage(row,false):loadShelf(row,row.mode,false);
  }
  // Horizontal adapter: retain the existing paged source and direct-child
  // native play/appearance contract. Only fetched cards enter the logical rail.
  function shelfWindow(row){
    const scroll=row.scroll,THRESHOLD=96,BUFFER=2;
    const byNode=new WeakMap();let entries=[],known=new Set(),mounted=new Map(),spacers=[],raf=0,observer=null,probe=null,active=false,fallback=false,step=0,maxHeight=0,gap=0,layoutDirty=true,lastWindow="",railTimer=0,wasConstrained=false;
    const spacer=()=>{const n=own('div','mf-shelf-virtual-spacer');n.setAttribute('aria-hidden','true');return n;};
    const cards=()=>Array.from(scroll.children).filter(n=>n.classList.contains('mf-home-card'));
    function record(node,item,mode,entry={item,node}){entry.mode=mode;byNode.set(node,entry);return entry;}
    const logical=()=>active?entries:cards().map(node=>byNode.get(node)).filter(Boolean);
    function remember(){
      if(row.syncAnchor)return row.syncAnchor;
      const list=logical(),keys=list.map(e=>compactId(e.item.id)),api=window.MisioFlixUnitedViews;
      if(!keys.length||!api?.captureViewAnchor)return null;
      const left=row.syncScroll??scroll.scrollLeft;
      if(active&&step>0){const index=Math.max(0,Math.min(keys.length-1,Math.floor(left/step)));return api.captureViewAnchor(keys,index,left/step-index);}
      if(!scroll.getBoundingClientRect)return null;
      const edge=scroll.getBoundingClientRect().left+(scroll.clientLeft||0);
      if(!Number.isFinite(edge))return null;
      const index=list.findIndex(e=>e.node?.getBoundingClientRect?.().right>edge);
      if(index<0)return null;
      const rect=list[index].node.getBoundingClientRect();
      return api.captureViewAnchor(keys,index,rect.width>0?(edge-rect.left)/rect.width:0);
    }
    function restoreShortAnchor(){
      if(!row.syncAnchor||!scroll.clientWidth)return false;
      const list=logical(),resolved=window.MisioFlixUnitedViews?.resolveViewAnchor?.(row.syncAnchor,list.map(e=>compactId(e.item.id)));
      const rect=resolved&&list[resolved.index]?.node?.getBoundingClientRect?.(),edge=scroll.getBoundingClientRect?.().left;
      if(!rect||!Number.isFinite(rect.left)||!Number.isFinite(edge)||!rect.width)return false;
      scroll.scrollLeft+=rect.left-edge-(scroll.clientLeft||0)+resolved.fraction*rect.width;
      delete row.syncAnchor;delete row.syncScroll;return true;
    }
    function queue(){if(active&&!raf)raf=requestAnimationFrame(()=>{raf=0;paint();});}
    function measureAgain(){maxHeight=0;layoutDirty=true;queue();}
    function clear(){
      if(raf)cancelAnimationFrame(raf);raf=0;clearTimeout(railTimer);railTimer=0;wasConstrained=false;observer?.disconnect();observer=null;probe=null;
      if(active){window.removeEventListener('misioflix-appearance-changed',measureAgain);window.removeEventListener('resize',measureAgain);navigator.connection?.removeEventListener?.('change',queue);}
      active=false;fallback=false;for(const n of spacers)n.remove();spacers=[];entries=[];known.clear();mounted.clear();step=0;maxHeight=0;layoutDirty=true;lastWindow="";
      delete scroll.dataset.mfVirtualRailTotal;delete scroll.dataset.mfVirtualRailMounted;delete scroll.dataset.mfVirtualRailBuffer;
    }
    function build(entry){const card=entry.mode==='recent'?historyCard(entry.item):makeCard(entry.item);if(row.isGenre)card.classList.add('mf-home-genre-card');entry.node=card;byNode.set(card,entry);return card;}
    function restoreAll(){
      const nodes=entries.map(e=>e.node||build(e)),end=Array.from(scroll.children).find(n=>n.classList.contains('mf-home-empty'));
      clear();fallback=true;for(const n of nodes)scroll.insertBefore(n,end||null);restoreShortAnchor();
    }
    function paint(){
      if(!active)return;if(!scroll.isConnected){clear();return;}
      if(!scroll.clientWidth)return;
      const endMetric=globalThis.window?.MisioFlixDiagnosticSession?.start?.('home.virtualRail');
      try{
        let left=row.syncScroll??scroll.scrollLeft;
        if(layoutDirty||!step){
          layoutDirty=false;
          const live=cards(),sample=live[0];if(!sample)return;
          const style=getComputedStyle(scroll),cardStyle=getComputedStyle(sample);gap=parseFloat(style.columnGap)||0;
          const width=sample.getBoundingClientRect().width+(parseFloat(cardStyle.marginLeft)||0)+(parseFloat(cardStyle.marginRight)||0),nextStep=width+gap;
          if(!Number.isFinite(nextStep)||nextStep<1||style.flexDirection!=='row'||style.flexWrap!=='nowrap'||style.direction==='rtl'){restoreAll();return;}
          for(const n of live){
            const st=getComputedStyle(n),w=n.getBoundingClientRect().width+(parseFloat(st.marginLeft)||0)+(parseFloat(st.marginRight)||0);
            if(Math.abs(w-width)>1){restoreAll();return;}
            maxHeight=Math.max(maxHeight,n.offsetHeight+(parseFloat(st.marginTop)||0)+(parseFloat(st.marginBottom)||0));
          }
          if(step&&Math.abs(step-nextStep)>.05)left=left/step*nextStep;
          step=nextStep;lastWindow='';
        }
        if(row.syncAnchor&&step>0){
          const resolved=window.MisioFlixUnitedViews?.resolveViewAnchor?.(row.syncAnchor,entries.map(e=>compactId(e.item.id)));
          if(resolved){left=Math.max(0,(resolved.index+resolved.fraction)*step);delete row.syncAnchor;lastWindow='';}
        }
        // Preserve the visible viewport and at least one full viewport on
        // each side. Under pressure only new speculative mounts are reduced;
        // already mounted cards within the regular buffer stay alive.
        const hold=adaptiveDelay(),save=navigator.connection?.saveData===true;
        const constrained=hold>0||save,buffer=constrained?1:BUFFER;
        if(constrained!==wasConstrained){adaptiveMetrics[constrained?'railConstrained':'railResumed']++;wasConstrained=constrained;}
        scroll.dataset.mfVirtualRailBuffer=String(buffer);
        clearTimeout(railTimer);railTimer=0;
        if(hold>0&&!save&&!document.hidden)railTimer=setTimeout(()=>{railTimer=0;if(!scroll.isConnected||document.hidden||window.MisioFlixPlayerActive?.())return;const rect=scroll.getBoundingClientRect();if(rect.bottom>0&&rect.top<window.innerHeight)queue();},hold+30);
        const first=Math.min(entries.length-1,Math.max(0,Math.floor((left-scroll.clientWidth*buffer)/step))),last=Math.min(entries.length,Math.max(first+1,Math.ceil((left+scroll.clientWidth*(buffer+1))/step)+1));
        const wanted=new Set();for(let i=first;i<last;i++)wanted.add(i);
        if(constrained){const lower=Math.max(0,Math.floor((left-scroll.clientWidth*BUFFER)/step)),upper=Math.min(entries.length,Math.ceil((left+scroll.clientWidth*(BUFFER+1))/step)+1);for(const i of mounted.keys())if(i>=lower&&i<upper)wanted.add(i);}
        const focused=document.activeElement;for(const [i,e] of mounted)if(e.node?.contains(focused))wanted.add(i);
        const signature=first+":"+last+":"+entries.length+":"+[...wanted].filter(i=>i<first||i>=last).join(",");
        if(signature===lastWindow)return;lastWindow=signature;
        for(const [i,e] of mounted)if(!wanted.has(i)){e.node?.remove();shareDiscardedPosters(e.node);e.node=null;mounted.delete(i);}
        const order=[...wanted].sort((a,b)=>a-b),nodes=[];let cursor=0,used=0;
        function gapNode(count){if(!count)return;const n=spacers[used]||(spacers[used]=spacer());used++;const w=Math.max(0,count*step-gap),h=Math.max(0,maxHeight);n.style.width=w+'px';n.style.flexBasis=w+'px';n.style.height=h+'px';nodes.push(n);}
        let built=false;for(const i of order){gapNode(i-cursor);const entry=entries[i];if(!entry.node){build(entry);built=true;}mounted.set(i,entry);nodes.push(entry.node);cursor=i+1;}
        gapNode(entries.length-cursor);for(let i=used;i<spacers.length;i++)spacers[i].remove();
        let before=Array.from(scroll.children).find(n=>n.classList.contains('mf-home-empty'))||null;for(let i=nodes.length-1;i>=0;i--){const n=nodes[i];if(n.parentNode!==scroll||n.nextSibling!==before){if(!n.contains(focused))scroll.insertBefore(n,before);}before=n;}
        if(built){layoutDirty=true;queue();}
        if(Math.abs(scroll.scrollLeft-left)>1)scroll.scrollLeft=left;delete row.syncScroll;
        scroll.dataset.mfVirtualRailTotal=String(entries.length);scroll.dataset.mfVirtualRailMounted=String(mounted.size);
        const firstNode=nodes.find(n=>byNode.has(n));if(observer&&firstNode!==probe){if(probe)observer.unobserve(probe);probe=firstNode;if(probe)observer.observe(probe);}
      }finally{endMetric?.();}
    }
    function sync(){
      if(!scroll.isConnected)return;
      if(fallback){restoreShortAnchor();return;}
      const children=cards();if(!active&&children.length<THRESHOLD){restoreShortAnchor();return;}
      if(children.some(n=>!byNode.has(n)))return;
      for(const node of children){const e=byNode.get(node);if(known.has(e))continue;known.add(e);mounted.set(entries.length,e);entries.push(e);}
      if(!active){active=true;observer=new ResizeObserver(()=>{layoutDirty=true;queue();});observer.observe(scroll);window.addEventListener('misioflix-appearance-changed',measureAgain);window.addEventListener('resize',measureAgain);navigator.connection?.addEventListener?.('change',queue);}
      layoutDirty=true;paint();
    }
    scroll.addEventListener('scroll',()=>{queue();},{passive:true});scroll.addEventListener('focusin',queue);scroll.addEventListener('focusout',queue);
    function hydrate(items,mode,rendered=null){
      clear();scroll.replaceChildren();
      if(items.length<THRESHOLD||typeof ResizeObserver!=='function'){
        for(const item of items){const entry=rendered?.get(compactId(item.id))||{item,mode,node:null};entry.mode=mode;const node=build(entry);record(node,item,mode,entry);scroll.appendChild(node);}
        sync();if(row.syncScroll!==undefined&&scroll.clientWidth&&!row.syncAnchor){scroll.scrollLeft=row.syncScroll;delete row.syncScroll;}return;
      }
      entries=items.map(item=>{const e=rendered?.get(compactId(item.id))||{item,node:null};e.mode=mode;return e;});known=new Set(entries);
      // A single measuring card is sufficient: the existing rail renderer
      // creates the remaining viewport and spacers, including a distant anchor.
      const first=entries[0],node=build(first);mounted.set(0,first);scroll.appendChild(node);
      active=true;observer=new ResizeObserver(()=>{layoutDirty=true;queue();});observer.observe(scroll);
      window.addEventListener('misioflix-appearance-changed',measureAgain);window.addEventListener('resize',measureAgain);navigator.connection?.addEventListener?.('change',queue);paint();
    }
    // Reconcile a previously loaded logical rail in place. The complete
    // authoritative target is supplied by the existing sorter; no new
    // network request or retained card payload can authorize an entry.
    function reconcile(items,mode){
      const previous=active?entries.slice():cards().map(node=>byNode.get(node));
      if(previous.some(e=>!e))return null;
      const plan=window.MisioFlixUnitedViews.reconcileRailEntries(previous,items,mode);
      if(!plan)return null;
      let left=row.syncScroll??scroll.scrollLeft;
      const preserved=remember();if(preserved)row.syncAnchor=preserved;
      const oldIndex=active&&step>0?Math.min(previous.length-1,Math.floor(left/step)):-1;
      const anchor=oldIndex>=0?compactId(previous[oldIndex]?.item?.id):null;
      const next=plan.next.map(({entry,item})=>{entry.item=item;return entry;});
      if(anchor&&step>0&&!row.syncAnchor){
        const index=next.findIndex(e=>compactId(e.item.id)===anchor);
        if(index>=0)left=Math.max(0,left+(index-oldIndex)*step);
      }
      for(const e of plan.removed){e.node?.remove();e.node=null;}
      for(const node of Array.from(scroll.children))if(node.classList.contains('mf-home-empty'))node.remove();
      if(active&&next.length>=THRESHOLD){
        entries=next;known=new Set(next);mounted=new Map();
        next.forEach((e,i)=>{if(e.node?.parentNode===scroll)mounted.set(i,e);});
        // paint needs a measuring node even when every old mounted card was
        // replaced. Offscreen changed entries remain node-free until needed.
        if(!mounted.size&&next.length){
          const index=Math.min(next.length-1,Math.max(0,step?Math.floor(left/step):0)),e=next[index];
          scroll.appendChild(e.node||build(e));mounted.set(index,e);
        }
        lastWindow='';layoutDirty=true;row.syncScroll=left;paint();
      }else{
        // For short rails (including a virtual rail becoming short), keep
        // existing nodes and event handlers; never replace the whole scroll.
        if(active)clear();
        const nodes=next.map(e=>{const node=e.node||build(e);record(node,e.item,mode,e);return node;});
        const keep=new Set(nodes);
        for(const node of Array.from(scroll.children))if(!keep.has(node))node.remove();
        nodes.forEach((node,i)=>{if(scroll.children[i]!==node)scroll.insertBefore(node,scroll.children[i]||null);});
        row.syncScroll=left;sync();
        if(row.syncScroll!==undefined&&scroll.clientWidth&&!row.syncAnchor){scroll.scrollLeft=row.syncScroll;delete row.syncScroll;}
      }
      return new Map(next.map(e=>[compactId(e.item.id),e]));
    }
    return {record,sync,clear,hydrate,reconcile,remember};
  }
  function connectShelfNavigation(scroll,row,{pageWidth=false}={}){
    // Only the standard library/proposal adapters expose row.scroll. Resume
    // and watchlist pass navigation-only rows and must never enter shelfWindow.
    if(row.scroll===scroll&&(row.lib||row.isGenre)&&scroll.nodeType===1&&typeof ResizeObserver==='function')row.rail=shelfWindow(row);
    enableShelfDrag(scroll,row);
    row.prev?.addEventListener('click',()=>scroll.scrollBy({left:-(pageWidth?scroll.clientWidth:Math.max(460,scroll.clientWidth*1.12)),behavior:'smooth'}));
    row.next?.addEventListener('click',async()=>{
      if(shelfCanPage(row)&&shelfNearEnd(scroll,220))await shelfNextPage(row);
      if(scroll.isConnected===false)return;
      scroll.scrollBy({left:pageWidth?scroll.clientWidth:Math.max(480,scroll.clientWidth*1.15),behavior:'smooth'});
    });
  }
  // Pointer-driven mouse / stylus drag, with native touch swiping preserved.
  // A real click still follows the ORIGINAL Jellyfin detail link.
  function enableShelfDrag(scroll, row) {
    const threshold = 7;
    let gesture = null;
    let suppressClickUntil = 0;
    let momentum=0;
    function stopMomentum(){
      if(momentum)cancelAnimationFrame(momentum);
      momentum=0;scroll.classList.remove('mf-home-coasting');
    }
    function coast(speed){
      if(Math.abs(speed)<.08)return;
      if(window.matchMedia?.('(prefers-reduced-motion: reduce)').matches)return;
      speed=Math.max(-2.8,Math.min(2.8,speed));
      let previous=performance.now(),position=scroll.scrollLeft;
      scroll.classList.add('mf-home-coasting');
      const tick=now=>{
        if(!scroll.isConnected){stopMomentum();return;}
        const dt=Math.min(32,Math.max(1,now-previous));previous=now;
        speed*=Math.exp(-dt/260);
        position+=speed*dt;
        const max=Math.max(0,scroll.scrollWidth-scroll.clientWidth);
        if(position<=0||position>=max||Math.abs(speed)<.035){
          scroll.scrollLeft=Math.max(0,Math.min(max,position));stopMomentum();return;
        }
        scroll.scrollLeft=position;
        momentum=requestAnimationFrame(tick);
      };
      momentum=requestAnimationFrame(tick);
    }
    scroll.addEventListener('wheel',stopMomentum,{passive:true});
    scroll.addEventListener('pointerdown',stopMomentum,{passive:true});
    // Arrow clicks must interrupt a previous coast as well.
    for(const button of [row.prev,row.next])button?.addEventListener('click',stopMomentum,true);
    scroll.addEventListener('dragstart', event => {
      // Prevent browser-native link/image ghost dragging, not navigation.
      if (event.target.closest?.('a, img')) event.preventDefault();
    });
    scroll.addEventListener('pointerdown', event => {
      if (event.button !== 0 || (event.pointerType !== 'mouse' && event.pointerType !== 'pen')) return;
      if (event.target.closest?.('button, input, textarea, select, [contenteditable="true"]')) return;
      gesture = {id:event.pointerId, startX:event.clientX, startY:event.clientY,
        scrollStart:scroll.scrollLeft, moved:false,lastX:event.clientX,lastAt:performance.now(),velocity:0};
    });
    scroll.addEventListener('pointermove', event => {
      const g=gesture;
      if (!g || event.pointerId !== g.id) return;
      const dx=event.clientX-g.startX;
      const dy=event.clientY-g.startY;
      if (!g.moved) {
        if (Math.abs(dx) < threshold) return;
        if (Math.abs(dx) <= Math.abs(dy)) {gesture=null;return;}
        g.moved=true;
        scroll.classList.add('mf-home-dragging');
        try {scroll.setPointerCapture(event.pointerId);} catch (_) {}
      }
      if (event.cancelable) event.preventDefault();
      // Faster mouse/stylus dragging without hijacking native touch scrolling.
      // PointerType touch is deliberately left to browser-native kinetic scrolling.
      const now=performance.now(),dt=Math.max(1,now-g.lastAt);
      const instant=(g.lastX-event.clientX)*1.35/dt;
      g.velocity=dt>120?0:(g.velocity*.25+instant*.75);
      g.lastX=event.clientX;g.lastAt=now;
      scroll.scrollLeft = g.scrollStart - dx * 1.35;
    }, {passive:false});
    function endDrag(event) {
      const g=gesture;
      if (!g || event.pointerId !== g.id) return;
      gesture=null;
      scroll.classList.remove('mf-home-dragging');
      if (scroll.hasPointerCapture?.(event.pointerId)) {
        try {scroll.releasePointerCapture(event.pointerId);} catch (_) {}
      }
      if(g.moved){
        suppressClickUntil=performance.now()+300;
        if(event.type==='pointerup'&&performance.now()-g.lastAt<100)coast(g.velocity);
      }
    }
    scroll.addEventListener('pointerup',endDrag);
    scroll.addEventListener('pointercancel',endDrag);
    scroll.addEventListener('lostpointercapture',event => {
      if (gesture?.id===event.pointerId) endDrag(event);
    });
    scroll.addEventListener('click',event=>{
      // Drag must never open an anime/movie, or trigger its action buttons.
      if (performance.now() < suppressClickUntil) {
        suppressClickUntil=0;
        event.preventDefault();
        event.stopImmediatePropagation();
      }
    },true);
    // A swipe or a mouse drag reaching the end should load the next page.
    let scheduled=false;
    scroll.addEventListener('scroll',()=>{
      if (scheduled) return;
      scheduled=true;
      requestAnimationFrame(()=>{
        scheduled=false;
        if(scroll.isConnected!==false&&shelfCanPage(row)&&shelfNearEnd(scroll,360))void shelfNextPage(row);
      });
    },{passive:true});
  }
  // One authenticated index per Home mount. Switching rails or paging cards
  // never reads the index again; account/route changes invalidate it by epoch.
  // Preferences contain no item data and are keyed by the authenticated server user.
  function readHomePreferences(data){
    if(!data||typeof data!=='object'||Array.isArray(data))throw Error('Nieprawidłowe preferencje');
    const field=(camel,pascal,nullable=true)=>{
      const value=Object.prototype.hasOwnProperty.call(data,camel)?data[camel]:data[pascal];
      if(value===null&&nullable)return null;
      if(!Array.isArray(value)||!value.every(x=>typeof x==='string'))throw Error('Brak lub nieprawidłowe pole preferencji: '+camel);
      return value.slice();
    };
    const order=field('genreOrder','GenreOrder');
    const raw=data.genreLanguages??data.GenreLanguages??{};
    if(typeof raw!=='object'||Array.isArray(raw))throw Error('Nieprawidłowe języki karuzel');
    return {pins:field('pins','Pins',false),genres:field('genres','Genres'),libraries:field('libraries','Libraries'),genreOrder:order,genreLanguages:genreLanguageMap(raw,order||[]),customCarousels:Array.isArray(data.customCarousels??data.CustomCarousels)?(data.customCarousels??data.CustomCarousels).filter(x=>x&&/^custom:[0-9a-f]{32}$/.test(x.key)&&typeof x.name==='string'):[]};
  }
  async function loadHomePreferences(serial){
    try{
      const data=await request('/home/preferences','GET',undefined,5000);
      if(!isCurrent(serial))return;
      homePreferences=readHomePreferences(data);homePreferencesReady=true;
    }catch{if(isCurrent(serial))homePreferencesReady=false;}
  }
  function orderedBy(entries,key,order){
    const ranks=new Map((order||[]).map((id,i)=>[id,i]));
    return [...entries].sort((a,b)=>(ranks.get(key(a))??Number.MAX_SAFE_INTEGER)-(ranks.get(key(b))??Number.MAX_SAFE_INTEGER));
  }
  function preferenceOrder(entries,key){return orderedBy(entries,key,homePreferences.genreOrder??homePreferences.pins);}
  function libraryPinKey(lib){return 'library:'+(lib.id==='collections'?'collections':compactId(lib.id));}
  function genrePinKey(preset){
    if(preset.definition)return preset.definition.key;
    return 'genre:'+JSON.stringify([Array.from(new Set(preset.normalizedGenres)).sort(),preset.matchAll===true,
      preset.allLibraries!==false,Array.from(new Set(preset.libraryIds||[])).sort(),Array.from(new Set(preset.excludedLibraryIds||[])).sort()]);
  }
  function syncPinButtons(){
    const picker=homeRoot?.querySelector('.mf-home-genre-picker-toggle');
    if(picker)picker.disabled=!homePreferencesReady||homePreferencesBusy||(!recommendationCatalogReady&&recommendationInitialized);
    const libraries=homeRoot?.querySelector('.mf-home-library-picker-toggle');
    if(libraries)libraries.disabled=!homePreferencesReady||homePreferencesBusy||!libraryChoicesReady;
  }
  function selectedLibraryChoices(choices,selection){
    if(selection===null)return [...choices];
    const byKey=new Map(choices.map(lib=>[libraryPinKey(lib),lib]));
    return selection.map(key=>byKey.get(key)).filter(Boolean);
  }
  function applyLibraryLayout(){renderLibraryRows(true);}
  function genreLanguageOptions(){return [['pl_audio','Dźwięk PL'],['pl_subtitles','Napisy PL'],['other_audio','Dźwięk inny'],['other_subtitles','Napisy EN']];}
  function proposalTrackMatches(item,key){
    return globalThis.MisioFlixCatalogRules.trackMatches(item,key);
  }
  function proposalTrackKnown(item,key){
    return globalThis.MisioFlixCatalogRules.trackKnown(item,key);
  }
  function genreLanguageMap(raw,order){
    const result={};const keys=genreLanguageOptions().map(x=>x[0]);
    const aliases={pl_audio:'pl_audio',pl_subtitles:'pl_subtitles',other_audio:'other_audio',other_subtitles:'other_subtitles',en_subtitles:'other_subtitles'};
    for(const key of order){
      const value=raw?.[key];
      if(!Array.isArray(value))continue;
      const selected=[...new Set(value.map(entry=>aliases[entry]).filter(Boolean))];
      if(selected.length&&selected.length<keys.length)result[key]=keys.filter(x=>selected.includes(x));
    }
    return result;
  }
  // Match any of the selected, positively known track types. Full selection
  // does not exclude titles whose language index is incomplete.
  function preferencesMatchEdit(state,edit){
    const same=(a,b)=>JSON.stringify(a)===JSON.stringify(b);
    if(edit.action==='library-layout')return same(state.libraries,edit.order);
    if(edit.action==='genre-layout')return (edit.customCarousels===undefined||same(state.customCarousels,edit.customCarousels))&&same(state.genres,edit.genres)&&same(state.genreOrder,edit.order)&&same(genreLanguageMap(state.genreLanguages,edit.order||[]),genreLanguageMap(edit.genreLanguages,edit.order||[]));
    return false;
  }
  async function editHomePreferences(edit){
    if(!homePreferencesReady||homePreferencesBusy||!isCurrent(epoch))return false;
    const serial=epoch;homePreferencesBusy=true;syncPinButtons();
    try{
      const data=await request('/home/preferences','POST',edit);
      if(!isCurrent(serial))return false;
      const acknowledged=readHomePreferences(data);
      if(!preferencesMatchEdit(acknowledged,edit))throw Error('Serwer nie potwierdził zapisu');
      const verified=readHomePreferences(await request('/home/preferences','GET',undefined,10000));
      if(!isCurrent(serial))return false;
      if(!preferencesMatchEdit(verified,edit))throw Error('Odczyt nie potwierdził zapisu');
      stopUnitedPartial(unitedState);
      homePreferences=verified;
      if(edit.action==='library-layout')applyLibraryLayout();
      else{applyPersonalGenres();paintRecommendationSets();if(recommendationPresets.length&&recommendationWatchMode!=='all'&&!recommendationWatchSnapshot)void refreshRecommendationWatchStatuses();}
      return true;
    }catch(error){
      if(isCurrent(serial))window.alert('Nie udało się potwierdzić zapisu preferencji: '+String(error?.message||'Nieznany błąd')+'. Spróbuj ponownie.');
      return false;
    }finally{if(isCurrent(serial)){homePreferencesBusy=false;syncPinButtons();}}
  }
  function setShelfKey(section,key){section.dataset.mfPin=key;}
  function genrePresetFromKey(key,byGenre){
    if(typeof key!=='string'||!key.startsWith('genre:'))return null;
    try{
      const [genres,matchAll,allLibraries,libraryIds,excluded]=JSON.parse(key.slice(6));
      if(!Array.isArray(genres)||!genres.length||genres.length>64||!genres.every(g=>typeof g==='string'&&byGenre.has(g))||typeof matchAll!=='boolean'||allLibraries!==true||!Array.isArray(libraryIds)||libraryIds.length||!Array.isArray(excluded)||excluded.length)return null;
      const normalizedGenres=[...new Set(genres)].sort();
      if(normalizedGenres.length===1)return byGenre.get(normalizedGenres[0]);
      const preset={genres:normalizedGenres.map(g=>byGenre.get(g).genres[0]),normalizedGenres,matchAll,allLibraries:true,libraryIds:[],excludedLibraryIds:[]};
      preset.personalRowId='custom:'+genrePinKey(preset);return preset;
    }catch{return null;}
  }
  function personalGenrePresets(genres,order=homePreferences.genreOrder){
    const byGenre=new Map(defaultRecommendationPresets.map(p=>[p.normalizedGenres[0],p]));
    if(Array.isArray(order)&&order.length){
      const presets=new Map();for(const key of order){const p=genrePresetFromKey(key,byGenre);if(p)presets.set(genrePinKey(p),p);}return [...presets.values()];
    }
    // Legacy null meant all genres. The new default is explicitly empty.
    if(!Array.isArray(genres)||!genres.length)return [];
    const selected=new Set(genres.map(normalized));
    return defaultRecommendationPresets.filter(p=>selected.has(p.normalizedGenres[0]));
  }
  function applyPersonalGenres(){recommendationPresets=personalGenrePresets(homePreferences.genres).map(p=>({...p,languageSelection:homePreferences.genreLanguages?.[genrePinKey(p)]||null}));for(const definition of homePreferences.customCarousels||[])if(!definition.hidden)recommendationPresets.push({definition,personalRowId:definition.key,genres:[definition.name],normalizedGenres:[],languageSelection:null});}
  function closeGenrePicker(){
    genrePicker?.querySelector?.('.mf-custom-host')?.mfDisposeEditor?.();genrePicker?.mfDisposeLayout?.();genrePicker?.remove();genrePicker=null;
    homeRoot?.querySelector('.mf-home-genre-picker-toggle')?.setAttribute('aria-expanded','false');
    homeRoot?.querySelector('.mf-home-library-picker-toggle')?.setAttribute('aria-expanded','false');
  }
  // Pointer events work with mouse, pen and touch. Only the handle captures a
  // pointer, so normal scrolling and clicking the checkbox remain available.
  function layoutOrderList(entries,onChange,selected=null,horizontal=false){
    const list=own('div',horizontal?'mf-home-layout-list mf-home-layout-horizontal':'mf-home-layout-list');list.setAttribute('role','list');
    let order=[...entries];
    function move(from,to){
      if(from<0||to<0||from===to||to>=order.length)return;
      const [entry]=order.splice(from,1);order.splice(to,0,entry);
      const node=list.children[from];node.remove();list.insertBefore(node,list.children[to]||null);
      list.querySelectorAll('.mf-home-layout-number').forEach((el,i)=>el.textContent=String(i+1));
      onChange(order.map(x=>x.key));
    }
    for(const [i,entry] of order.entries()){
      const row=own('div','mf-home-layout-row');row.setAttribute('role','listitem');row.dataset.mfLayoutKey=entry.key;
      const handle=own('button','mf-home-layout-handle','☰');handle.type='button';handle.title='Przeciągnij, aby zmienić kolejność';handle.setAttribute('aria-label','Przenieś '+entry.name+(horizontal?' (strzałki lewo/prawo)':' (strzałki góra/dół)'));
      const number=own('span','mf-home-layout-number',String(i+1));
      const label=own('label','mf-home-layout-label');
      if(selected){const check=own('input','');check.type='checkbox';check.checked=selected.has(entry.key);check.addEventListener('change',()=>{if(check.checked)selected.add(entry.key);else selected.delete(entry.key);onChange(order.map(x=>x.key));});label.appendChild(check);}
      label.appendChild(own('span','',entry.name));
      const up=own('button','mf-home-button mf-home-layout-step',horizontal?'←':'↑'),down=own('button','mf-home-button mf-home-layout-step',horizontal?'→':'↓');up.type=down.type='button';
      up.setAttribute('aria-label',(horizontal?'Przenieś w lewo: ':'Przenieś wyżej: ')+entry.name);down.setAttribute('aria-label',(horizontal?'Przenieś w prawo: ':'Przenieś niżej: ')+entry.name);
      const index=()=>order.findIndex(x=>x.key===entry.key);
      up.addEventListener('click',()=>move(index(),index()-1));down.addEventListener('click',()=>move(index(),index()+1));
      handle.addEventListener('keydown',e=>{const prev=horizontal?'ArrowLeft':'ArrowUp',next=horizontal?'ArrowRight':'ArrowDown';if(e.key===prev||e.key===next){e.preventDefault();move(index(),index()+(e.key===prev?-1:1));handle.focus();}});
      let pointer=null;
      function finish(e){if(pointer!==e.pointerId)return;pointer=null;row.classList.remove('mf-home-layout-dragging');if(list.hasPointerCapture?.(e.pointerId))list.releasePointerCapture(e.pointerId);}
      handle.addEventListener('pointerdown',e=>{if(e.button!==0||pointer!==null)return;e.preventDefault();pointer=e.pointerId;list.setPointerCapture(pointer);row.classList.add('mf-home-layout-dragging');});
      list.addEventListener('pointermove',e=>{
        if(pointer!==e.pointerId)return;
        const rect=list.getBoundingClientRect();
        if(horizontal){if(e.clientX<rect.left+28)list.scrollLeft-=18;else if(e.clientX>rect.right-28)list.scrollLeft+=18;}
        else if(e.clientY<rect.top+28)list.scrollTop-=18;else if(e.clientY>rect.bottom-28)list.scrollTop+=18;
        const hit=document.elementFromPoint(e.clientX,e.clientY)?.closest('.mf-home-layout-row');
        if(!hit||hit.parentNode!==list||hit===row)return;
        const target=order.findIndex(x=>x.key===hit.dataset.mfLayoutKey),from=index();
        const r=hit.getBoundingClientRect(),middle=horizontal?r.left+r.width/2:r.top+r.height/2,pos=horizontal?e.clientX:e.clientY;
        if((target>from&&pos>=middle)||(target<from&&pos<=middle))move(from,target);
      });
      list.addEventListener('pointerup',finish);list.addEventListener('pointercancel',finish);list.addEventListener('lostpointercapture',finish);
      append(row,handle,number,label,up,down);list.appendChild(row);
    }
    return list;
  }
  // Custom definitions are profile data; no localStorage, no per-device copies.
  const customSortOptions=[['random','Losowo'],['latest','Ostatnio dodane'],['recent','Ostatnio oglądane'],['oldest-played','Najdawniej oglądane'],['finish','Dokończ'],['rating-high','Moja ocena ↓'],['rating-low','Moja ocena ↑'],['community','Ocena społeczności ↓'],['shortest','Najkrótsze'],['rewatches','Najwięcej ponownych obejrzeń'],['year-new','Najnowszy rok'],['year-old','Najstarszy rok'],['alpha','Alfabetycznie']];
  function customSortLabel(mode){return customSortOptions.find(x=>x[0]===mode)?.[1]||'Ostatnio dodane';}
  const customRanges=[['year','Rok produkcji'],['episode_count','Liczba odcinków'],['season_count','Liczba sezonów'],['duration_minutes','Długość filmu (min)'],['rating','Moja ocena'],['community_rating','Ocena społeczności'],['completed_count','Pełne obejrzenia'],['rewatches','Ponowne obejrzenia'],['days','Dni od ostatniego oglądania']];
  function customNumber(v){return v===null||v===undefined||v===''||!Number.isFinite(Number(v))?null:Number(v);}
  function customStatus(item){return globalThis.MisioFlixCatalogRules.normalizeWatchStatus(item.watch_status);}
  function customFinish(item){const n=customNumber(item?.remaining);return item?.type==='Series'&&customStatus(item)==='started'&&n!==null&&Number.isInteger(n)&&n>0?n:null;}
  function customRewatches(item){const n=customNumber(item.completed_count);return n===null?null:Math.max(0,n-1);}
  function customDate(item){const t=Date.parse(item?.last_played||'');return Number.isFinite(t)?t:null;}
  const customWarsawFormatter=new Intl.DateTimeFormat('en-CA',{timeZone:'Europe/Warsaw',year:'numeric',month:'2-digit',day:'2-digit'});
  function customWarsawDate(date){const parts=Object.fromEntries(customWarsawFormatter.formatToParts(new Date(date)).map(p=>[p.type,p.value]));return `${parts.year}-${parts.month}-${parts.day}`;}
  function customOrdered(pool,mode,facts){
    const value=item=>facts?.byId.get(compactId(item.id))||item;
    if(mode==='random')return randomizeRecommendations(pool);
    if(mode==='latest')return [...pool].sort((a,b)=>String(b.date_added||'').localeCompare(String(a.date_added||'')));
    if(mode==='alpha')return [...pool].sort((a,b)=>String(value(a).title||'').localeCompare(String(value(b).title||''),'pl'));
    const specs={finish:[customFinish,1],recent:[customDate,-1],'oldest-played':[customDate,1],'rating-high':[x=>customNumber(x.rating),-1],'rating-low':[x=>customNumber(x.rating),1],community:[x=>customNumber(x.community_rating),-1],shortest:[x=>x.type==='Movie'?customNumber(x.duration_minutes):null,1],rewatches:[customRewatches,-1],'year-new':[x=>customNumber(x.year),-1],'year-old':[x=>customNumber(x.year),1]};
    const [get,dir]=specs[mode]||specs.recent;
    const decorated=pool.map(item=>({item,n:get(value(item)),date:customDate(value(item))}));
    return decorated.filter(x=>!['finish','recent','oldest-played'].includes(mode)||x.n!==null).sort((a,b)=>a.n===null?b.n===null?0:1:b.n===null?-1:dir*(a.n-b.n)||((b.date??0)-(a.date??0))||String(a.item.id).localeCompare(String(b.item.id))).map(x=>x.item);
  }
  // Ordinary Finish rails only need the authorized started-series index.
  // Share one request per mount; a missing ID is never replaced with stale
  // catalog metadata (the compact response deliberately omits ineligible IDs).
  let finishFactsCache=null;
  function finishOrdered(pool,facts){
    return customOrdered(pool.filter(item=>facts.byId.has(compactId(item.id))),'finish',facts);
  }
  function buildFinishFacts(report){
    if(!Array.isArray(report?.items))throw Error('Nieprawidłowe dane Dokończ');
    const byId=new Map();
    for(const row of report.items){if(!validId(row?.id)||customFinish(row)===null)continue;byId.set(compactId(row.id),row);}
    return {byId};
  }
  function readUnitedFinishFacts(){
    const u=typeof unitedRuntime==='function'?unitedRuntime():null;
    if(!u?.store.ready()||u.dirty)return null;
    const revision=u.store.viewRevision(),prior=finishFactsCache;
    if(prior?.store===u.store&&prior.revision===revision&&prior.serial===epoch&&prior.token===currentToken()&&prior.identity===registryIdentity()&&prior.data)return prior.data;
    const report=u.views.read('/home/finish-facts');if(!report)return null;
    const data=buildFinishFacts(report);prior?.controller?.abort();
    finishFactsCache={serial:epoch,token:currentToken(),identity:registryIdentity(),store:u.store,revision,data,at:Date.now(),promise:Promise.resolve(data)};
    return data;
  }
  function finishFacts(){
    const serial=epoch,token=currentToken(),identity=registryIdentity();
    const current=()=>isCurrent(serial)&&token===currentToken()&&identity===registryIdentity();
    if(!current())return Promise.reject(Error('Zmieniono użytkownika'));
    if(readUnitedFinishFacts())return finishFactsCache.promise;
    const prior=finishFactsCache;
    if(prior?.serial===serial&&prior.token===token&&prior.identity===identity&&(!prior.data||Date.now()-prior.at<=60000))return prior.promise;
    const cache={serial,token,identity,data:null,at:0,promise:null,controller:new AbortController()};finishFactsCache=cache;prior?.controller?.abort();
    const end=globalThis.window?.MisioFlixDiagnosticSession?.start?.('home.finishFacts');
    cache.promise=(async()=>{
      const report=await request('/home/finish-facts','GET',undefined,90000,cache.controller.signal);
      if(!current()||finishFactsCache!==cache)throw Error('Dane Dokończ zostały odświeżone');
      cache.data=buildFinishFacts(report);cache.at=Date.now();return cache.data;
    })().finally(()=>end?.());
    cache.promise.catch(()=>{if(finishFactsCache===cache)finishFactsCache=null;});
    return cache.promise;
  }
  function clearFinishFacts(){const old=finishFactsCache;finishFactsCache=null;old?.controller?.abort();}
  let carouselFactsCache=null;
  function buildCarouselFacts(report){
    if(!Array.isArray(report?.items)||!Array.isArray(report?.planned))throw Error('Nieprawidłowe dane karuzel');
    const byId=new Map(),seasons=new Map();
    for(const item of report.items){if(!validId(item?.id))continue;byId.set(compactId(item.id),item);if(item.type==='Season'&&validId(item.parent_series_id)){const key=compactId(item.parent_series_id);if(!seasons.has(key))seasons.set(key,[]);seasons.get(key).push(item);}}
    return {byId,seasons,planned:new Set(report.planned.map(compactId)),pending:null};
  }
  function applyPendingCarouselFacts(facts,report){
    if(!Array.isArray(report?.items))throw Error('Nieprawidłowy stan MAL');
    const ids=new Set();for(const row of report.items)for(const id of [row.id,row.scopeId])if(validId(id)){const key=compactId(id);ids.add(key);const parent=facts.byId.get(key)?.parent_series_id;if(validId(parent))ids.add(compactId(parent));}
    facts.pending=report.connected?ids:null;return facts;
  }
  function readUnitedCarouselFacts(pending=false){
    const u=typeof unitedRuntime==='function'?unitedRuntime():null;
    if(!u?.store.ready()||u.dirty)return null;
    const revision=u.store.viewRevision(),prior=carouselFactsCache;
    if(prior?.store===u.store&&prior.revision===revision&&prior.serial===epoch&&prior.token===currentToken()&&prior.data&&(!pending||prior.pendingSettled))return prior.data;
    const report=u.views.read('/home/carousel-facts');if(!report)return null;
    const pendingReport=pending?u.views.read('/home/pending-mal'):null;
    if(pending&&!pendingReport)return null; // incomplete proof uses normal guarded path
    const data=buildCarouselFacts(report);if(pending)applyPendingCarouselFacts(data,pendingReport);
    const promise=Promise.resolve(data);
    carouselFactsCache={serial:epoch,token:currentToken(),store:u.store,revision,at:Date.now(),data,promise,pending:pending?promise:null,pendingSettled:pending};
    return data;
  }
  function carouselFacts(pending=false){
    const serial=epoch,token=currentToken();
    if(readUnitedCarouselFacts(pending))return carouselFactsCache.promise;
    if(carouselFactsCache?.serial!==serial||carouselFactsCache?.token!==token||(carouselFactsCache.data&&Date.now()-carouselFactsCache.at>60000)){
      const cache={serial,token,at:Date.now(),data:null,promise:null,pending:null};carouselFactsCache=cache;
      cache.promise=(async()=>{
        const report=await request('/home/carousel-facts','GET',undefined,120000);
        if(!isCurrent(serial)||token!==currentToken()||cache!==carouselFactsCache)throw Error('Zmieniono użytkownika');
        cache.data=buildCarouselFacts(report);cache.at=Date.now();return cache.data;
      })();cache.promise.catch(()=>{if(carouselFactsCache===cache)carouselFactsCache=null;});
    }
    const cache=carouselFactsCache;
    if(!pending)return cache.promise;
    if(!cache.pending){cache.pending=Promise.all([cache.promise,request('/home/pending-mal','GET',undefined,90000)]).then(([facts,report])=>{
      if(!isCurrent(serial)||cache!==carouselFactsCache)throw Error('Zmieniono użytkownika');
      applyPendingCarouselFacts(facts,report);cache.at=Date.now();return facts;
    });cache.pending.catch(()=>{cache.pending=null;});}
    return cache.pending;
  }
  const customKindOptions=[['movie','Filmy'],['series','Seriale'],['anime','Anime']];
  function customKinds(def){
    const allowed=customKindOptions.map(x=>x[0]);
    if(Array.isArray(def.kinds))return allowed.filter(k=>def.kinds.includes(k));
    return !def.kind||def.kind==='all'?allowed:allowed.filter(k=>k===def.kind);
  }
  function customDefinitionMatches(def,item,facts,genres,isAnime){
    const id=compactId(item.id),x=facts.byId.get(id);if(!x)return false;
    const kind=globalThis.MisioFlixCatalogRules.mediaKind(item.type,isAnime);if(!customKinds(def).includes(kind))return false;
    if(def.libraries?.length&&!item.library_ids?.some(v=>def.libraries.includes(compactId(v))))return false;
    const rules=def.genres||{},g=genres||new Set();
    if(!globalThis.MisioFlixCatalogRules.genresMatch(g,{and:rules.and||[],or:rules.or||[],not:rules.not||[]}))return false;
    const status=def.status||'all',state=customStatus(x),count=customNumber(x.completed_count);
    if(!globalThis.MisioFlixCatalogRules.customWatchMatches(state,count,status))return false;
    if(!globalThis.MisioFlixCatalogRules.languageMatches(item,'audio',def.audio)||!globalThis.MisioFlixCatalogRules.languageMatches(item,'subtitles',def.subtitles))return false;
    if(def.planned==='yes'&&!facts.planned.has(id)||def.planned==='no'&&facts.planned.has(id))return false;
    if(def.favorite==='yes'&&x.favorite!==true||def.favorite==='no'&&x.favorite!==false)return false;
    if(def.pending==='yes'&&!facts.pending?.has(id))return false;
    if(def.unrated===true&&(x.rating_known!==true||x.rating!=null))return false;
    if(def.dateFrom||def.dateTo){const date=customDate(x);if(date===null)return false;const local=customWarsawDate(date);if(def.dateFrom&&local<def.dateFrom||def.dateTo&&local>def.dateTo)return false;}
    for(const [key,range] of Object.entries(def.ranges||{})){
      if(!Array.isArray(range))continue;const min=customNumber(range[0]),max=customNumber(range[1]);if(min===null&&max===null)continue;
      const inRange=n=>n!==null&&(min===null||n>=min)&&(max===null||n<=max);
      if(key==='episode_count'&&def.episodeScope==='season'&&item.type==='Series'){
        if(!(facts.seasons.get(id)||[]).some(season=>inRange(customNumber(season.episode_count))))return false;continue;
      }
      if(key==='duration_minutes'&&item.type!=='Movie')return false;
      if(['episode_count','season_count'].includes(key)&&item.type!=='Series')return false;
      const date=customDate(x),n=key==='rewatches'?customRewatches(x):key==='days'?(date===null?null:Math.max(0,Math.floor((Date.now()-date)/86400000))):customNumber(x[key]);
      if(!inRange(n))return false;
    }
    return true;
  }
  function customMembershipDependency(def,item,facts,genres,eligible){
    const key=compactId(item.id);
    // Canonical facts and genre sets are immutable references in United.
    // Season-scoped episode limits also depend on child facts; include every
    // relevant child count, not the identity of the freshly built array.
    const children=def.episodeScope==='season'&&Array.isArray(def.ranges?.episode_count)?(facts.seasons.get(key)||[]).map(s=>customNumber(s.episode_count)):[];
    return [eligible,genres,facts.byId.get(key),facts.planned.has(key),facts.pending?.has(key),...children];
  }
  function customFiltered(def,facts){return recommendationCandidates.filter(item=>recommendationIncludeAnime||!recommendationIsAnime(item)).filter(item=>recommendationHasRequestedAudio(item)&&recommendationHasRequestedSubtitles(item)&&recommendationHasRequestedWatchStatus(item)&&customDefinitionMatches(def,item,facts,recommendationGenresById.get(compactId(item.id)),recommendationIsAnime(item)));}
  function customKey(){return 'custom:'+Array.from(crypto.getRandomValues(new Uint8Array(16)),b=>b.toString(16).padStart(2,'0')).join('');}
  function customEditor(host,definition,onSave){
    const d=JSON.parse(JSON.stringify(definition||{key:customKey(),name:'',kinds:['movie','series','anime'],status:'all',libraries:[],genres:{and:[],or:[],not:[]},ranges:{},sort:'random',episodeScope:'series'}));
    d.genres??={and:[],or:[],not:[]};d.ranges??={};d.libraries??=[];d.kinds=customKinds(d);delete d.kind;
    const serial=epoch,editor=own('dialog','mf-custom-editor');host.mfDisposeEditor?.();host.replaceChildren(editor);editor.setAttribute('aria-label','Edytor własnej karuzeli');
    const closeEditor=()=>{if(editor.open&&typeof editor.close==='function')editor.close();if(editor.parentNode===host)host.replaceChildren();host.mfDisposeEditor=null;};host.mfDisposeEditor=closeEditor;editor.addEventListener('cancel',e=>{e.preventDefault();closeEditor();});
    const heading=own('h4','',definition?'Edytuj karuzelę':'Nowa karuzela');
    const top=own('div','mf-custom-preview-top'),topLine=own('div','mf-custom-preview-line'),preview=own('button','mf-home-button','Sprawdź wyniki'),result=own('p','mf-custom-preview'),examples=own('p','mf-custom-preview-examples');
    preview.type='button';result.setAttribute('role','status');result.setAttribute('aria-live','polite');
    append(topLine,heading,preview);append(top,topLine,result,examples);
    const field=(title,control)=>append(own('label','mf-custom-field'),own('span','',title),control);
    const choice=(key,values,initial='all')=>{const el=own('select','');for(const [v,t] of values){const opt=own('option','',t);opt.value=v;el.appendChild(opt);}el.value=d[key]??initial;el.addEventListener('change',()=>{d[key]=el.value;});return el;};
    const input=own('input','');input.type='text';input.maxLength=100;input.placeholder='Nazwa karuzeli';input.value=d.name;input.addEventListener('input',()=>{d.name=input.value;});
    const statuses=[['all','Wszystkie'],['unwatched','Nierozpoczęte'],['started','Rozpoczęte'],['completed','Ukończone'],['rewatch','Ponownie oglądane']];
    const kinds=own('div','mf-custom-kinds');kinds.setAttribute('role','group');kinds.setAttribute('aria-label','Rodzaj produkcji');
    const kindButtons=new Map();
    function updateKinds(){for(const [key,b] of kindButtons)b.setAttribute('aria-pressed',String(d.kinds.includes(key)));}
    for(const [key,title] of customKindOptions){const b=own('button','mf-home-button',title);b.type='button';kindButtons.set(key,b);b.addEventListener('click',()=>{d.kinds=customKindOptions.map(x=>x[0]).filter(k=>k===key?!d.kinds.includes(k):d.kinds.includes(k));updateKinds();});kinds.appendChild(b);}updateKinds();
    const kindField=own('div','mf-custom-field mf-custom-kind-field');append(kindField,own('span','','Rodzaj'),kinds);
    const basics=own('div','mf-custom-basics');append(basics,field('Nazwa',input),kindField,field('Status',choice('status',statuses)));
    append(editor,top,basics);
    const sections=[];function section(title){const el=own('details','mf-custom-section'),summary=own('summary','',title),body=own('div','mf-custom-section-body');append(el,summary,body);editor.appendChild(el);sections.push(el);el.addEventListener('toggle',()=>{if(el.open)for(const other of sections)if(other!==el)other.open=false;});return body;}
    const libraries=section('Biblioteki (brak wyboru = wszystkie)'),libList=own('div','mf-custom-chips');libraries.appendChild(libList);
    for(const lib of (typeof librariesCache!=='undefined'?librariesCache:[]).filter(x=>validId(x.id))){const key=compactId(lib.id),b=own('button','mf-home-button',lib.name);b.type='button';b.setAttribute('aria-pressed',String(d.libraries.includes(key)));b.addEventListener('click',()=>{d.libraries=d.libraries.includes(key)?d.libraries.filter(x=>x!==key):[...d.libraries,key];b.setAttribute('aria-pressed',String(d.libraries.includes(key)));});libList.appendChild(b);}
    const expanded=section('Gatunki'),genreSummary=expanded.parentNode.querySelector('summary');
    const mode=own('select','');mode.setAttribute('aria-label','Tryb gatunku');for(const value of ['and','or','not']){const opt=own('option','',value.toUpperCase());opt.value=value;mode.appendChild(opt);}mode.value='and';
    const search=own('input','');search.type='search';search.placeholder='Szukaj gatunku…';const controls=own('div','mf-custom-genre-controls'),all=own('div','mf-custom-genre-all mf-custom-chips'),clear=own('button','mf-home-button','Wyczyść');clear.type='button';append(controls,search,mode,clear);append(expanded,controls,all,own('small','','AND: wszystkie · OR: przynajmniej jeden · NOT: wyklucz'));
    const byName=(a,b)=>a.genres[0].localeCompare(b.genres[0],'pl',{sensitivity:'base',numeric:true});
    const entries=[...defaultRecommendationPresets].sort(byName);
    const chips=[];function updateGenres(){for(const [key,b] of chips){const selected=['and','or','not'].find(m=>d.genres[m]?.includes(key));b.dataset.mfGenreMode=selected||'';b.setAttribute('aria-pressed',String(!!selected));b.title=selected?selected.toUpperCase():'';}const count=['and','or','not'].reduce((n,k)=>n+(d.genres[k]?.length||0),0);genreSummary.textContent=count?`Gatunki (${count})`:'Gatunki';}
    function chip(p,parent){const key=p.normalizedGenres[0],b=own('button','mf-home-button',p.genres[0]);b.type='button';chips.push([key,b]);b.addEventListener('click',()=>{const m=mode.value||'and',had=d.genres[m]?.includes(key);for(const k of ['and','or','not'])d.genres[k]=(d.genres[k]||[]).filter(x=>x!==key);if(!had)d.genres[m].push(key);updateGenres();});parent.appendChild(b);return b;}
    const allChips=entries.map(p=>[p,chip(p,all)]);updateGenres();
    search.addEventListener('input',()=>{const q=normalized(search.value);for(const [p,b] of allChips)b.hidden=!!q&&!p.normalizedGenres[0].includes(q);});clear.addEventListener('click',()=>{d.genres={and:[],or:[],not:[]};updateGenres();});
    const lang=section('Audio i napisy'),audio=[['all','Dowolne'],['pl','PL'],['other','niePL'],['both','PL i niePL']],subs=[['all','Dowolne'],['pl','PL'],['other','EN'],['both','PL i EN']];append(lang,field('Audio',choice('audio',audio)),field('Napisy',choice('subtitles',subs)));
    function ranges(body,keys){for(const [key,title] of customRanges.filter(x=>keys.includes(x[0]))){const line=own('div','mf-custom-range');line.appendChild(own('span','',title));for(let i=0;i<2;i++){const el=own('input','');el.type='number';el.min='0';el.step=['rating','community_rating'].includes(key)?'0.1':'1';if(['rating','community_rating'].includes(key))el.max='10';el.placeholder=i?'Do':'Od';el.setAttribute('aria-label',title+' '+el.placeholder);el.value=d.ranges[key]?.[i]??'';el.addEventListener('input',()=>{d.ranges[key]??=[null,null];d.ranges[key][i]=el.value===''?null:Number(el.value);});line.appendChild(el);}body.appendChild(line);}}
    const lengths=section('Rok, długość i odcinki');ranges(lengths,['year','episode_count','season_count','duration_minutes']);append(lengths,field('Licz odcinki dla',choice('episodeScope',[['series','Całej produkcji'],['season','Sezonu']],'series')));
    const ratings=section('Oceny');ranges(ratings,['rating','community_rating']);const unrated=own('input','');unrated.type='checkbox';unrated.checked=d.unrated===true;unrated.addEventListener('change',()=>{d.unrated=unrated.checked;});append(ratings,field('Bez mojej oceny',unrated));
    const history=section('Historia oglądania');ranges(history,['completed_count','rewatches','days']);for(const [key,title] of [['dateFrom','Ostatnio oglądane od'],['dateTo','Ostatnio oglądane do']]){const el=own('input','');el.type='date';el.value=d[key]||'';el.addEventListener('change',()=>{d[key]=el.value;});history.appendChild(field(title,el));}const extra=section('Pozostałe warunki'),yn=[['all','Dowolne'],['yes','Tak'],['no','Nie']];append(extra,field('Do obejrzenia',choice('planned',yn)),field('Ulubione',choice('favorite',yn)),field('Wymaga aktualizacji MAL',choice('pending',yn.slice(0,2))));
    const footer=own('div','mf-custom-footer'),save=own('button','mf-home-button','Zastosuj'),cancel=own('button','mf-home-button','Anuluj edycję');for(const b of [save,cancel])b.type='button';append(footer,cancel,save);append(editor,field('Sortowanie',choice('sort',customSortOptions,'random')),footer,own('small','','Zapis na serwerze po naciśnięciu „Zapisz” na liście karuzel.'));
    let previewRun=0,checkedSignature=null;
    const signature=()=>JSON.stringify({...d,name:undefined});
    function invalidatePreview(){
      if(checkedSignature===null||checkedSignature===signature())return;
      ++previewRun;checkedSignature=null;examples.textContent='';result.textContent='Zmieniono warunki. Sprawdź ponownie.';preview.textContent='Sprawdź wyniki';
    }
    for(const event of ['input','change','click'])editor.addEventListener(event,invalidatePreview);
    function valid(requireName=true){if(requireName&&!d.name.trim()){result.textContent='Wpisz nazwę karuzeli.';return false;}if(!d.kinds.length){result.textContent='Wybierz przynajmniej jeden rodzaj produkcji.';return false;}if(d.dateFrom&&d.dateTo&&d.dateFrom>d.dateTo){result.textContent='Nieprawidłowy zakres dat.';return false;}for(const [key,range] of Object.entries(d.ranges)){const [a,b]=range.map(customNumber);if(a!==null&&a<0||b!==null&&b<0||a!==null&&b!==null&&a>b||['rating','community_rating'].includes(key)&&(a>10||b>10)){result.textContent='Nieprawidłowy zakres: '+(customRanges.find(x=>x[0]===key)?.[1]||key);return false;}}return true;}
    preview.addEventListener('click',async()=>{
      const run=++previewRun;checkedSignature=signature();examples.textContent='';preview.textContent='Sprawdź wyniki';
      if(!valid(false))return;
      const checked=JSON.parse(JSON.stringify(d)),sig=checkedSignature;
      const current=()=>run===previewRun&&isCurrent(serial)&&editor.isConnected&&sig===signature();
      preview.textContent='Sprawdź ponownie';result.textContent='Pobieranie danych katalogu…';
      try{
        const [facts]=await Promise.all([carouselFacts(checked.pending==='yes'),recommendationWatchMode!=='all'&&!recommendationWatchSnapshot?refreshRecommendationWatchStatuses(true):Promise.resolve()]);
        if(!current())return;
        if(recommendationWatchMode!=='all'&&!recommendationWatchSnapshot){result.textContent='Nie udało się odczytać statusów oglądania. Sprawdź ponownie.';return;}
        if(checked.pending==='yes'&&facts.pending===null){result.textContent='Brak połączonego konta MAL.';return;}
        const items=customOrdered(customFiltered(checked,facts),checked.sort,facts);
        result.textContent=`Pasuje: ${items.length.toLocaleString('pl-PL')} pozycji`;
        if(items.length)examples.textContent=`Podgląd (${Math.min(5,items.length)} z ${items.length.toLocaleString('pl-PL')}): `+items.slice(0,5).map(x=>facts.byId.get(compactId(x.id))?.title||x.id).join(' · ');
      }catch{if(current())result.textContent='Nie udało się odczytać danych. Sprawdź ponownie.';}
      finally{if(current())preview.textContent='Sprawdź wyniki';}
    });
    save.addEventListener('click',()=>{if(!valid()){++previewRun;checkedSignature=signature();examples.textContent='';preview.textContent='Sprawdź wyniki';return;}d.name=d.name.trim();onSave(d);closeEditor();});cancel.addEventListener('click',closeEditor);
    if(typeof editor.showModal==='function')editor.showModal();else editor.setAttribute('open','');
  }
  function openGenrePicker(editKey=null){
    if(!recommendationCatalogReady||!homePreferencesReady||homePreferencesBusy)return;
    if(genrePicker){if(genrePicker.mfRequestExit){if(typeof editKey==='string')genrePicker.mfEditDefinition(editKey);else if(!homePreferencesBusy&&!genrePicker.mfIsSaving?.())closeGenrePicker();return;}closeGenrePicker();if(typeof editKey!=='string')return;}
    const panel=own('div','mf-home-genre-picker mf-home-genre-manager');genrePicker=panel;homeRoot?.querySelector('.mf-home-genre-picker-toggle')?.setAttribute('aria-expanded','true');
    const heading=own('h3','','Moje karuzele');
    const customHost=own('div','mf-custom-host'),create=own('button','mf-home-button','+ Własna karuzela');create.type='button';
    let definitions=JSON.parse(JSON.stringify(homePreferences.customCarousels||[]));
    const status=own('p','mf-home-empty mf-home-genre-picker-status');const listHost=own('div','mf-home-layout-host'),customList=own('div','mf-home-custom-list');const buttons=own('div','mf-home-actions mf-home-genre-manager-footer'),saveStatus=own('span','mf-home-genre-save-status');saveStatus.setAttribute('role','status');
    const save=own('button','mf-home-button mf-home-genre-save','Zapisz'),defaults=own('button','mf-home-button','Domyślne'),restore=own('button','mf-home-button','Przywróć'),cancel=own('button','mf-home-button','Wyjdź'),clear=own('button','mf-home-button','Wyczyść'),all=own('button','mf-home-button','Zaznacz wszystkie'),refresh=own('button','mf-home-button','Odśwież katalog');
    for(const b of [save,defaults,restore,cancel,clear,all,refresh])b.type='button';
    const entries=defaultRecommendationPresets.map(p=>({key:genrePinKey(p),name:p.genres[0],genre:p.normalizedGenres[0],preset:p})).sort((a,b)=>a.name.localeCompare(b.name,'pl'));
    const available=new Map(entries.map(x=>[x.key,x]));
    let order=personalGenrePresets(homePreferences.genres).map(p=>{const key=genrePinKey(p);if(!available.has(key))available.set(key,{key,name:p.genres.join(p.matchAll?' + ':' / '),preset:p});return key;});
    for(const definition of definitions)available.set(definition.key,{key:definition.key,name:definition.name+(definition.hidden?' (ukryta)':''),definition});
    order=orderedBy([...new Set([...order,...definitions.map(d=>d.key)])],key=>key,homePreferences.genreOrder);
    function editDefinition(key){customEditor(customHost,definitions.find(d=>d.key===key)||null,definition=>{const index=definitions.findIndex(d=>d.key===definition.key);if(index<0){definitions.push(definition);order.push(definition.key);}else definitions[index]=definition;available.set(definition.key,{key:definition.key,name:definition.name+(definition.hidden?' (ukryta)':''),definition});draw();});}
    create.addEventListener('click',()=>editDefinition(null));
    let languages=genreLanguageMap(homePreferences.genreLanguages,order);
    const copy=value=>JSON.parse(JSON.stringify(value)),baseKeys=new Set(entries.map(e=>e.key));
    const snapshot=()=>copy({order,definitions,languages:genreLanguageMap(languages,order),groups:order.filter(key=>!baseKeys.has(key)&&available.get(key)?.preset).map(key=>available.get(key))});
    let saved=snapshot(),saving=false,armed=null;
    const dirty=()=>JSON.stringify(snapshot())!==JSON.stringify(saved);
    panel.mfHasDraft=()=>dirty()||combining||!!customHost.children.length||saving;
    panel.mfIsSaving=()=>saving;
    function disarm(){if(!armed)return;for(const [b,label] of armed.buttons){b.textContent=label;delete b.dataset.mfConfirm;}armed=null;}
    function confirmAction(button,action,alias=null){if(saving)return false;const trigger=alias||button;if(armed?.button===trigger){disarm();action();return true;}disarm();const controls=[trigger];armed={button:trigger,buttons:controls.map(b=>[b,b.textContent])};for(const b of controls){b.textContent='Na pewno?';b.dataset.mfConfirm='1';}return false;}
    function cancelConfirmation(e){if(!armed)return;if(!armed.buttons.some(([b])=>b===e.target||b.contains?.(e.target)))disarm();}
    const eventRoot=typeof document==='undefined'?panel:document;
    const confirmEvents=['pointerdown','click','focusin','input','change','scroll'];for(const event of confirmEvents)eventRoot.addEventListener(event,cancelConfirmation,true);
    panel.mfDisposeLayout=()=>{disarm();for(const event of confirmEvents)eventRoot.removeEventListener?.(event,cancelConfirmation,true);};
    panel.mfRequestExit=(alias=null,after=null)=>confirmAction(cancel,()=>{closeGenrePicker();after?.();},alias);
    panel.mfEditDefinition=key=>{if(!saving&&!customHost.children.length){disarm();customSection.details.open=true;editDefinition(key);}};
    function restoreSnapshot(){
      customHost.mfDisposeEditor?.();setCombining(false);const value=copy(saved);order=value.order;definitions=value.definitions;languages=value.languages;
      available.clear();for(const e of entries)available.set(e.key,e);for(const e of value.groups)available.set(e.key,e);for(const d of definitions)available.set(d.key,{key:d.key,name:d.name+(d.hidden?' (ukryta)':''),definition:d});draw();
    }
    function updateSaveStatus(){saveStatus.textContent=saving?'Zapisywanie…':dirty()?'Niezapisane zmiany':'Zapisano';saveStatus.dataset.dirty=String(dirty());}
    function languageControl(key){
      const details=own('details','mf-home-genre-languages');
      const summary=own('summary','mf-home-genre-language-summary');
      const choices=own('div','mf-home-genre-language-options');
      const options=genreLanguageOptions(),keys=options.map(x=>x[0]);
      let selected=new Set(languages[key]||keys);
      const master=own('input','');master.type='checkbox';master.setAttribute('aria-label','Wszystkie języki: '+available.get(key).name);
      const allLabel=own('label','');append(allLabel,master,own('span','','Wszystkie'));choices.appendChild(allLabel);
      const checks=new Map();
      function update(){
        const full=selected.size===keys.length;
        master.checked=full;master.disabled=full;
        for(const [id,check] of checks){check.checked=selected.has(id);check.disabled=selected.size===1&&check.checked;}
        if(full)delete languages[key];else languages[key]=keys.filter(id=>selected.has(id));
        summary.textContent='Języki: '+(full?'Wszystkie':options.filter(([id])=>selected.has(id)).map(x=>x[1]).join(', '));
      }
      master.addEventListener('change',()=>{selected=new Set(keys);update();updateSaveStatus();});
      for(const [id,name] of options){const label=own('label','');const check=own('input','');check.type='checkbox';check.setAttribute('aria-label',name+': '+available.get(key).name);checks.set(id,check);append(label,check,own('span','',name));choices.appendChild(label);check.addEventListener('change',()=>{if(check.checked)selected.add(id);else if(selected.size>1)selected.delete(id);update();updateSaveStatus();});}
      append(details,summary,choices);update();return details;
    }
    const search=own('input','mf-home-genre-picker-search');search.type='search';search.placeholder='Szukaj gatunku…';search.setAttribute('aria-label','Szukaj gatunku');
    const choices=own('div','mf-home-genre-picker-list');const chips=new Map();
    const groupControls=own('div','mf-home-genre-group-controls');
    const groupToggle=own('button','mf-home-button','Dodaj karuzelę z kilku gatunków');groupToggle.type='button';groupToggle.setAttribute('aria-pressed','false');
    const groupBox=own('div','mf-home-genre-group-editor');groupBox.hidden=true;
    const groupHint=own('p','mf-home-empty');const mode=own('select','mf-home-genre-group-mode');mode.setAttribute('aria-label','Warunek połączenia gatunków');
    for(const [value,name] of [['and','Wszystkie gatunki (AND)'],['or','Co najmniej jeden (OR)']]){const opt=own('option','',name);opt.value=value;mode.appendChild(opt);}
    const addGroup=own('button','mf-home-button','Dodaj połączoną karuzelę');addGroup.type='button';const cancelGroup=own('button','mf-home-button','Anuluj łączenie');cancelGroup.type='button';
    mode.value='and';append(groupBox,groupHint,mode,addGroup,cancelGroup);append(groupControls,groupToggle,groupBox);
    let combining=false,draft=new Set();
    function setCombining(value){combining=value;draft=new Set();groupBox.hidden=!value;groupToggle.setAttribute('aria-pressed',String(value));updateStatus();}
    groupToggle.addEventListener('click',()=>setCombining(!combining));cancelGroup.addEventListener('click',()=>setCombining(false));
    addGroup.addEventListener('click',()=>{
      if(draft.size<2||draft.size>64)return;
      const normalizedGenres=[...draft].map(key=>available.get(key).genre).sort();
      const byGenre=new Map(entries.map(e=>[e.genre,e.preset]));
      const preset={genres:normalizedGenres.map(g=>byGenre.get(g).genres[0]),normalizedGenres,matchAll:mode.value==='and',allLibraries:true,libraryIds:[],excludedLibraryIds:[]};
      const key=genrePinKey(preset);preset.personalRowId='custom:'+key;
      available.set(key,{key,name:preset.genres.join(preset.matchAll?' + ':' / '),preset});
      if(!order.includes(key))order.push(key);setCombining(false);draw();
    });
    for(const entry of entries){
      const chip=own('button','mf-home-button mf-home-personal-genre',entry.name);chip.type='button';chips.set(entry.key,chip);choices.appendChild(chip);
      chip.addEventListener('click',()=>{if(combining){if(draft.has(entry.key))draft.delete(entry.key);else draft.add(entry.key);updateStatus();return;}if(order.includes(entry.key)){order=order.filter(key=>key!==entry.key);delete languages[entry.key];}else order=[...order,entry.key];draw();});
    }
    function updateStatus(){status.textContent='Wybrano '+order.length+' karuzel. Dostępne gatunki: '+entries.length+'.';const selected=combining?draft:new Set(order);for(const [key,chip] of chips)chip.setAttribute('aria-pressed',String(selected.has(key)));groupHint.textContent='Zaznacz powyżej od 2 do 64 gatunków. Wybrano: '+draft.size;addGroup.disabled=draft.size<2||draft.size>64;updateSaveStatus();if(typeof sectionCounts==='function')sectionCounts();}
    search.addEventListener('input',()=>{const query=normalized(search.value);for(const [key,chip] of chips)chip.hidden=!!query&&!available.get(key).genre.includes(query);});
    function draw(){
      customList.replaceChildren();
      for(const entry of definitions.map(d=>available.get(d.key))){const key=entry.key,row=own('div','mf-home-custom-manager-row');row.appendChild(own('span','mf-home-custom-manager-name',entry.name));
        for(const [label,action] of [['✎',()=>editDefinition(key)],['Kopiuj',()=>{const d=copy(entry.definition);d.key=customKey();d.name=(d.name+' – kopia').slice(0,100);definitions.push(d);available.set(d.key,{key:d.key,name:d.name+(d.hidden?' (ukryta)':''),definition:d});order.splice(order.indexOf(key)+1,0,d.key);draw();}], [entry.definition.hidden?'Pokaż':'Ukryj',()=>{entry.definition.hidden=!entry.definition.hidden;entry.name=entry.definition.name+(entry.definition.hidden?' (ukryta)':'');draw();}],['×',()=>{if(!window.confirm('Usunąć karuzelę „'+entry.definition.name+'”?'))return;definitions=definitions.filter(d=>d.key!==key);order=order.filter(k=>k!==key);delete languages[key];available.delete(key);draw();}]]){const b=own('button','mf-home-button mf-custom-action',label);b.type='button';b.setAttribute('aria-label',label+' '+entry.definition.name);b.addEventListener('click',action);row.appendChild(b);}customList.appendChild(row);
      }
      if(!definitions.length)customList.appendChild(own('p','mf-home-empty','Brak własnych karuzel.'));
      if(order.length){const list=layoutOrderList(order.map(key=>available.get(key)),value=>{order=value;updateStatus();});listHost.replaceChildren(list);
        for(const row of list.children){const key=row.dataset.mfLayoutKey,entry=available.get(key);if(entry.definition)continue;
          const remove=own('button','mf-home-button mf-home-layout-remove','×');remove.type='button';remove.setAttribute('aria-label','Usuń karuzelę: '+entry.name);remove.addEventListener('click',()=>{order=order.filter(k=>k!==key);delete languages[key];draw();});row.appendChild(remove);row.appendChild(languageControl(key));}}
      else listHost.replaceChildren(own('p','mf-home-empty','Nie wybrano karuzel. Wybierz gatunek lub dodaj własną karuzelę.'));
      updateStatus();
    }
    async function commit(edit){
      if(homePreferencesBusy||saving)return;if(customHost.children.length){window.alert('Najpierw zastosuj lub anuluj edycję własnej karuzeli.');return;}if(combining){window.alert('Najpierw dodaj połączoną karuzelę lub anuluj łączenie.');return;}
      saving=true;disarm();updateSaveStatus();const controls=Array.from(panel.querySelectorAll('button,input,select'),b=>[b,b.disabled]);for(const [b] of controls)b.disabled=true;
      const ok=await editHomePreferences(edit);saving=false;if(genrePicker!==panel)return;for(const [b,was] of controls)b.disabled=was;
      if(ok)saved=snapshot();updateStatus();if(!ok)saveStatus.textContent='Nie zapisano – spróbuj ponownie';
    }
    save.addEventListener('click',()=>void commit({action:'genre-layout',genres:[...new Set(order.flatMap(key=>available.get(key).preset?.genres||[]))],order,genreLanguages:genreLanguageMap(languages,order),...(definitions.length||homePreferences.customCarousels?.length?{customCarousels:definitions}:{})}));
    const resetGenres=()=>{setCombining(false);order=order.filter(key=>key.startsWith('custom:'));languages={};draw();};
    defaults.addEventListener('click',()=>confirmAction(defaults,resetGenres));restore.addEventListener('click',()=>confirmAction(restore,restoreSnapshot));
    clear.addEventListener('click',resetGenres);all.addEventListener('click',()=>{setCombining(false);const selected=new Set(order);order=[...order,...entries.filter(x=>!selected.has(x.key)).map(x=>x.key)];draw();});cancel.addEventListener('click',()=>panel.mfRequestExit());
    refresh.addEventListener('click',async()=>{
      if(homePreferencesBusy||refresh.disabled)return;
      if(panel.mfHasDraft()&&!window.confirm('Odświeżenie katalogu odrzuci niezapisane zmiany. Kontynuować?'))return;const serial=epoch;
      for(const b of panel.querySelectorAll('button,input,select'))b.disabled=true;refresh.textContent='Odświeżanie…';
      try{await getCatalogForSearch('proposals',true);if(!isCurrent(serial)||genrePicker!==panel)return;carouselFactsCache=null;clearFinishFacts();closeGenrePicker();recommendationObserver?.disconnect();recommendationObserver=null;for(const row of recommendationRows.values()){row.generation++;row.hasMore=false;row.rail?.clear();row.section.remove();}recommendationRows.clear();clearRecommendationCardCache();recommendationInitialized=false;recommendationCatalogReady=false;syncPinButtons();await initializeRecommendations(serial);if(isCurrent(serial)&&recommendationCatalogReady&&!genrePicker&&!homeRoot?.querySelector('#mf-home-recommendations')?.hidden)openGenrePicker();}
      catch{if(isCurrent(serial)&&genrePicker===panel){refresh.textContent='Odśwież katalog';for(const b of panel.querySelectorAll('button,input,select'))b.disabled=false;updateStatus();window.alert('Nie udało się odświeżyć katalogu. Spróbuj ponownie.');}}
    });
    const content=own('div','mf-home-genre-manager-content'),left=own('div','mf-home-genre-picker-available'),right=own('div','mf-home-genre-picker-selected'),genreActions=own('div','mf-home-actions');
    function section(label,body,open=false){const details=own('details','mf-home-genre-manager-section'),summary=own('summary','',label),count=own('span','mf-home-genre-section-count');summary.appendChild(count);append(details,summary,body);details.open=open;content.appendChild(details);return {details,count};}
    append(genreActions,all,clear,refresh);append(left,search,genreActions,choices,groupControls,status);
    const customBody=own('div','mf-home-genre-manager-custom');append(customBody,create,customList,customHost);
    append(right,own('p','mf-home-empty','Przeciągaj uchwyty lub użyj strzałek. Usuń karuzelę gatunkową przyciskiem ×.'),own('p','mf-home-genre-language-help','Języki: wystarczy jedna z zaznaczonych opcji. Ustawienia karuzeli obowiązują tylko przy domyślnych globalnych filtrach Audio i Napisy. Dwa ręczne filtry działają łącznie (AND). Napisy niePL oznaczają EN.'),listHost);
    const genreSection=section('Wybór karuzel gatunkowych',left),customSection=section('Własne karuzele',customBody),orderSection=section('Kolejność karuzel',right);
    function sectionCounts(){genreSection.count.textContent=String(order.filter(k=>!k.startsWith('custom:')).length);customSection.count.textContent=String(definitions.length);orderSection.count.textContent=String(order.length);}
    for(const {details} of [genreSection,customSection,orderSection])details.addEventListener('toggle',()=>{if(details.open)for(const other of [genreSection,customSection,orderSection])if(other.details!==details)other.details.open=false;});
    const header=own('div','mf-home-genre-manager-header');append(header,heading,saveStatus);append(buttons,defaults,restore,save,cancel);append(panel,header,content,buttons);
    homeRoot?.querySelector('#mf-home-recommendations')?.before(panel);draw();if(typeof editKey==='string'){customSection.details.open=true;editDefinition(editKey);}
  }
  function openLibraryPicker(){
    if(!libraryChoicesReady||!homePreferencesReady||homePreferencesBusy)return;
    if(genrePicker){closeGenrePicker();return;}
    const panel=own('div','mf-home-genre-picker');genrePicker=panel;homeRoot?.querySelector('.mf-home-library-picker-toggle')?.setAttribute('aria-expanded','true');
    const entries=orderedBy(libraryChoices.map(lib=>({key:libraryPinKey(lib),name:libraryShelfTitle(lib)})),x=>x.key,homePreferences.libraries??homePreferences.pins);
    const selected=new Set(homePreferences.libraries??entries.map(x=>x.key));let order=entries.map(x=>x.key);
    const list=layoutOrderList(entries,value=>{order=value;},selected);
    const buttons=own('div','mf-home-actions');const save=own('button','mf-home-button','Zapisz'),defaults=own('button','mf-home-button','Przywróć domyślne'),cancel=own('button','mf-home-button','Anuluj');
    for(const b of [save,defaults,cancel])b.type='button';
    async function commit(value){if(homePreferencesBusy)return;for(const b of panel.querySelectorAll('button,input'))b.disabled=true;
      if(await editHomePreferences({action:'library-layout',order:value})){if(genrePicker===panel)closeGenrePicker();}
      else if(panel.isConnected)for(const b of panel.querySelectorAll('button,input'))b.disabled=false;
    }
    save.addEventListener('click',()=>void commit(order.filter(key=>selected.has(key))));defaults.addEventListener('click',()=>void commit(null));cancel.addEventListener('click',closeGenrePicker);
    append(buttons,save,defaults,cancel);append(panel,own('h3','','Moje karuzele biblioteczne'),own('p','mf-home-empty','Zaznacz widoczne biblioteki i przeciągnij uchwyty, aby zmienić ich kolejność.'),list,buttons);
    homeRoot?.querySelector('#mf-home-rows')?.before(panel);
  }
  function genrePickerToggle(){
    const button=own('button','mf-home-button mf-home-genre-picker-toggle','🎞️ Karuzele');button.type='button';button.disabled=true;button.setAttribute('aria-expanded','false');
    button.addEventListener('click',async()=>{
      if(!homePreferencesReady||homePreferencesBusy)return;
      if(recommendationCatalogReady){openGenrePicker();return;}
      if(recommendationInitialized)return;
      const serial=epoch;await initializeRecommendations(serial);
      if(isCurrent(serial)&&recommendationCatalogReady&&!homeRoot?.querySelector('#mf-home-recommendations')?.hidden)openGenrePicker();
    });return button;
  }
  function libraryPickerToggle(){
    const button=own('button','mf-home-button mf-home-library-picker-toggle','🎞️ Karuzele');button.type='button';button.disabled=true;button.hidden=true;button.setAttribute('aria-expanded','false');button.addEventListener('click',openLibraryPicker);return button;
  }
  let historyIndexCache=null;
  function historyCacheCurrent(){return historyIndexCache?.epoch===epoch && historyIndexCache?.token===owner && owner===currentToken();}
  function buildHistoryIndex(response){
    if(!Array.isArray(response))throw Error('Nieprawidłowa historia');
    const map=new Map();
    for(const row of response)if(validId(row?.id)&&['Movie','Series'].includes(row.type)&&row.lastPlayed&&Number.isFinite(Date.parse(row.lastPlayed)))map.set(compactId(row.id),row);
    return {map,rows:[...map.values()].sort((a,b)=>Date.parse(b.lastPlayed)-Date.parse(a.lastPlayed))};
  }
  function readUnitedHistoryIndex(){
    const u=typeof unitedRuntime==='function'?unitedRuntime():null;
    if(!u?.store.ready()||u.dirty)return null;
    const revision=u.store.viewRevision();
    if(historyCacheCurrent()&&historyIndexCache.store===u.store&&historyIndexCache.revision===revision&&historyIndexCache.rows)return historyIndexCache.rows;
    const response=u.views.read('/home/history-index');if(!Array.isArray(response))return null;
    const index=buildHistoryIndex(response);
    historyIndexCache={epoch,token:owner,store:u.store,revision,...index,promise:null};return index.rows;
  }
  async function loadHistoryIndex(force=false){
    if(!force){const current=readUnitedHistoryIndex();if(current)return current;}
    if(historyCacheCurrent() && historyIndexCache.promise)return historyIndexCache.promise;
    if(!force && historyCacheCurrent() && historyIndexCache.rows)return historyIndexCache.rows;
    const serial=epoch,token=owner;
    const cache={epoch:serial,token,rows:historyCacheCurrent()?historyIndexCache.rows:null,map:historyCacheCurrent()?historyIndexCache.map:null,promise:null};
    historyIndexCache=cache;
    cache.promise=(async()=>{
      const response=await request('/home/history-index','GET',undefined,60000);
      if(!isCurrent(serial)||owner!==token||historyIndexCache!==cache)throw Error('Historia została odświeżona');
      const index=buildHistoryIndex(response);cache.map=index.map;cache.rows=index.rows;
      return cache.rows;
    })();
    try{return await cache.promise;}finally{cache.promise=null;}
  }
  let watchlistCache=null,watchlistShelf=null;
  let startupWatchlist=null;
  function finishStartupWatchlist(job,data=null){
    if(!job||job.done)return;
    job.done=true;if(job.timer)window.clearTimeout(job.timer);job.timer=0;job.resolve(data);
    if(startupWatchlist===job)startupWatchlist=null;
  }
  function beginStartupWatchlist(serial){
    finishStartupWatchlist(startupWatchlist);
    const scope=watchlistScope();if(!scope)return null;
    const job={scope,token:currentToken(),serial,claimed:false,done:false,promise:null,resolve:null,cache:null,timer:0};
    job.promise=new Promise(resolve=>{job.resolve=resolve;});
    // Bound the startup *decision*, not a running combined network request.
    // Slow preferences/registry/IndexedDB must not starve the independent list.
    job.timer=window.setTimeout(()=>finishStartupWatchlist(job),1500);
    startupWatchlist=job;return job;
  }
  function startupWatchlistForCatalog(){
    const job=startupWatchlist;
    return job&&!job.done&&job.claimed&&job.cache===watchlistCache&&job.scope===watchlistScope()&&job.token===currentToken()&&isCurrent(job.serial)?job:null;
  }
  const watchlistReadMetrics={hits:0,joined:0,reads:0};
  const watchlistScope=()=>typeof registryIdentity==='function'?registryIdentity():currentToken();
  let watchlistRemoveArmed=null,watchlistRemoveEvents=false;
  function clearWatchlistRemove(){
    if(watchlistRemoveArmed){watchlistRemoveArmed.title='Usuń';watchlistRemoveArmed.setAttribute('aria-label',watchlistRemoveArmed.dataset.mfRemoveLabel);delete watchlistRemoveArmed.dataset.mfConfirm;watchlistRemoveArmed=null;}
  }
  function addWatchlistRemove(card,item){
    if(!validId(item.id))return card;
    const body=card.querySelector('.mf-home-card-body');if(!body)return card;
    const row=body.querySelector('.mf-home-card-title-row');if(!row)return card;
    const button=own('button','mf-home-card-info-button mf-watchlist-remove'),note=own('small','mf-watchlist-remove-note','');button.type='button';button.title='Usuń';note.setAttribute('role','status');
    const ns='http://www.w3.org/2000/svg',icon=document.createElementNS(ns,'svg');
    for(const [key,value] of Object.entries({viewBox:'0 0 24 24',fill:'none',stroke:'currentColor','stroke-width':'1.8','stroke-linecap':'round','stroke-linejoin':'round','aria-hidden':'true',focusable:'false'}))icon.setAttribute(key,value);
    const path=document.createElementNS(ns,'path');path.setAttribute('d','M4 7h16M9 7V4h6v3m3 0-1 14H7L6 7m4 4v6m4-6v6');icon.appendChild(path);button.appendChild(icon);
    button.dataset.mfRemoveLabel='Usuń z Do obejrzenia: '+item.title;button.setAttribute('aria-label',button.dataset.mfRemoveLabel);
    row.appendChild(button);body.appendChild(note);
    if(!watchlistRemoveEvents){watchlistRemoveEvents=true;const cancel=e=>{if(watchlistRemoveArmed&&!watchlistRemoveArmed.contains(e.target))clearWatchlistRemove();};for(const event of ['pointerdown','click','focusin','input','change','scroll'])document.addEventListener(event,cancel,true);document.addEventListener('keydown',e=>{if(e.key==='Escape')clearWatchlistRemove();},true);}
    const serial=epoch,token=currentToken();const alive=()=>card.isConnected&&isCurrent(serial)&&token===currentToken();
    button.addEventListener('click',async e=>{e.preventDefault();e.stopPropagation();if(!alive()||button.disabled)return;
      if(watchlistRemoveArmed!==button){clearWatchlistRemove();watchlistRemoveArmed=button;button.title='Na pewno?';button.setAttribute('aria-label','Na pewno? '+button.dataset.mfRemoveLabel);button.dataset.mfConfirm='1';note.textContent='';return;}
      clearWatchlistRemove();button.disabled=true;button.title='Usuwanie…';button.setAttribute('aria-label','Usuwanie…');
      try{await changeWatchlist(item.id,false);if(alive())card.remove();}
      catch{if(alive()){note.textContent='Nie udało się usunąć. Spróbuj ponownie.';button.title='Usuń';button.setAttribute('aria-label',button.dataset.mfRemoveLabel);button.disabled=false;}}
    });return card;
  }
  function normalizeWatchlistIds(data){
    return Object.entries(data).filter(([id,date])=>validId(id)&&Number.isFinite(Date.parse(date)))
      .sort((a,b)=>Date.parse(b[1])-Date.parse(a[1])).map(([id])=>compactId(id));
  }
  function refreshEarlyWatchlist(job,data){
    if(!job?.earlyReady||!data||typeof data!=='object'||Array.isArray(data))return;
    const cache=job.cache;
    const apply=()=>{
      if(cache!==watchlistCache||job.token!==currentToken()||job.scope!==watchlistScope()||!isCurrent(job.serial)||!cache.ids)return;
      const ids=normalizeWatchlistIds(data);
      if(ids.length===cache.ids.length&&ids.every((id,i)=>id===cache.ids[i]))return;
      cache.ids=ids;cache.at=Date.now();
      if(typeof paintWatchlistShelf==='function')void paintWatchlistShelf();
      if(typeof activeSearch!=='undefined'&&activeSearch?.kind==='watchlist')activeSearch.reload?.(false,false);
    };
    if(cache?.promise)void cache.promise.then(apply,()=>{});else apply();
  }
  async function loadWatchlist(force=false){
    const token=currentToken();
    if(!token||token!==owner)throw Error('Zmieniono użytkownika');
    if(typeof unitedRuntime==='function'&&unitedRuntime()){const data=await unitedRead('/home/watchlist','GET');if(data!==undefined)return normalizeWatchlistIds(data);}
    const scope=watchlistScope(),view=typeof epoch==='number'?epoch:0;
    const sameScope=Boolean(scope)&&watchlistCache?.scope===scope&&watchlistCache.token===token;
    if(sameScope&&watchlistCache.promise){watchlistReadMetrics.joined++;return watchlistCache.promise;}
    if(!force&&sameScope&&watchlistCache.ids&&(watchlistCache.view===view||Date.now()-watchlistCache.at<300000)){watchlistCache.view=view;watchlistReadMetrics.hits++;return watchlistCache.ids;}
    const cache={token,scope,view,ids:null,promise:null,at:0};watchlistCache=cache;watchlistReadMetrics.reads++;
    cache.promise=(async()=>{
      const startup=!force&&startupWatchlist&&!startupWatchlist.claimed&&startupWatchlist.scope===scope&&startupWatchlist.token===token&&startupWatchlist.serial===view?startupWatchlist:null;
      if(startup){startup.claimed=true;startup.cache=cache;}
      let data=startup?await startup.promise:null;
      if(token!==currentToken()||scope!==watchlistScope()||cache!==watchlistCache)throw Error('Zmieniono użytkownika');
      if(startup&&!isCurrent(startup.serial))throw Error('Zmieniono widok');
      if(!data||typeof data!=='object'||Array.isArray(data))data=await request('/home/watchlist');
      if(token!==currentToken()||scope!==watchlistScope()||cache!==watchlistCache)throw Error('Zmieniono użytkownika');
      if(!data||typeof data!=='object'||Array.isArray(data))throw Error('Nieprawidłowa lista');
      cache.ids=normalizeWatchlistIds(data);
      cache.at=Date.now();return cache.ids;
    })();
    try{return await cache.promise;}finally{cache.promise=null;}
  }
  async function changeWatchlist(id,planned){
    if(typeof startupSyncMutation!=='undefined')startupSyncMutation++;
    const token=currentToken(),scope=watchlistScope();if(token!==owner||!token)throw Error('Zmieniono użytkownika');
    const result=await request('/home/watchlist/'+compactId(id),'POST',{planned},60000);
    if(token!==currentToken()||scope!==watchlistScope())throw Error('Zmieniono użytkownika');
    if(result?.planned!==planned)throw Error('Serwer nie potwierdził zmiany listy');
    if(!(typeof patchUnitedWatchlist==='function'&&patchUnitedWatchlist(compactId(id),result))&&typeof markUnitedDirty==='function')markUnitedDirty();
    clearWatchlistRemove();watchlistCache=null;if(typeof invalidateCustomCarouselFacts==='function')invalidateCustomCarouselFacts();
    void paintWatchlistShelf();
    if(activeSearch?.kind==='watchlist')activeSearch.reload?.(false,false);
    return result;
  }
  function watchlistMatches(item,filter){
    return globalThis.MisioFlixCatalogRules.matchesMediaKind(item,filter,{includeSeason:true});
  }
  function watchlistFilters(host,select){
    const buttons=new Map();let selected='all';host.setAttribute('role','group');host.setAttribute('aria-label','Rodzaj produkcji');
    for(const [key,label] of [['all','Wszystkie'],['movie','Filmy'],['series','Seriale'],['anime','Anime']]){
      const button=own('button','mf-home-button',label);button.type='button';buttons.set(key,button);host.appendChild(button);
      button.addEventListener('click',()=>{if(key===selected)return;paint(key);select(key);});
    }
    function paint(key){selected=key;for(const [k,b] of buttons){b.setAttribute('aria-pressed',String(k===key));b.classList.toggle('mf-home-view-active',k===key);}}
    paint('all');return paint;
  }
  async function watchlistFilteredPage(ids,start,limit,filter,alive){
    let next=start,items=[];
    while(next<ids.length&&items.length<limit&&alive()){
      const batch=ids.slice(next,next+24);
      const cards=await recommendationCards(batch,alive);if(!alive())break;
      const byId=new Map(cards.map(item=>[compactId(item.id),item]));
      // Stop at the last consumed ID, not at the end of the fetched batch.
      // Remaining authorized cards stay in the shared cache for the next page.
      for(const id of batch){
        next++;const item=byId.get(compactId(id));
        if(item&&watchlistMatches(item,filter))items.push(item);
        if(items.length===limit)break;
      }
    }
    return {items,nextStartIndex:next,hasMore:next<ids.length};
  }
  function makeWatchlistShelf(){
    const section=own('section','mf-home-shelf mf-home-watchlist-shelf');section.hidden=true;
    const head=own('div','mf-home-shelf-heading'),title=own('h2','','Do obejrzenia');
    const tools=own('div','mf-home-actions');
    const toggle=own('button','mf-home-button mf-home-watchlist-toggle','Pokaż');toggle.type='button';toggle.setAttribute('aria-expanded','false');toggle.setAttribute('aria-controls','mf-home-watchlist-content');
    const controls=own('div','mf-home-actions mf-home-watchlist-controls');controls.hidden=true;
    const all=own('button','mf-home-button','Wszystkie');all.type='button';all.addEventListener('click',()=>openWatchlist());
    const refresh=own('button','mf-home-button','Odśwież');refresh.type='button';refresh.addEventListener('click',()=>void refreshUnitedThen(()=>paintWatchlistShelf(true)));
    const {prev,next}=shelfArrows('Do obejrzenia');
    append(controls,all,refresh,prev,next);append(tools,controls);
    const titleGroup=own('div','mf-home-watchlist-title-group');append(titleGroup,title,toggle);append(head,titleGroup,tools);
    const scroll=nativeItemsContainer('mf-home-shelf-scroll');scroll.id='mf-home-watchlist-content';scroll.hidden=true;append(section,head,scroll);
    connectShelfNavigation(scroll,{prev,next,busy:true,hasMore:false,mode:'watchlist'},{pageWidth:true});
    const row={section,scroll,refresh,toggle,controls,job:0,expanded:false};watchlistShelf=row;
    toggle.addEventListener('click',()=>{
      setWatchlistExpanded(row,!row.expanded);
      if(row.expanded)void paintWatchlistShelf(true);
      else{row.job++;row.refresh.disabled=false;scroll.replaceChildren();}
    });return section;
  }
  function setWatchlistExpanded(row,expanded){
    row.expanded=expanded;row.toggle.textContent=expanded?'Ukryj':'Pokaż';
    row.toggle.setAttribute('aria-expanded',String(expanded));row.controls.hidden=row.scroll.hidden=!expanded;
  }
  function hideEmptyWatchlist(row){
    setWatchlistExpanded(row,false);row.scroll.replaceChildren();row.section.hidden=true;
  }
  async function paintWatchlistShelf(force=false){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('home.paintWatchlistShelf');try{
    const row=watchlistShelf;if(!row?.section.isConnected||globalThis.window?.MisioFlixPlayerActive?.())return;
    const serial=epoch,job=++row.job;row.refresh.disabled=true;
    const alive=()=>isCurrent(serial)&&watchlistShelf===row&&row.section.isConnected&&job===row.job&&!globalThis.window?.MisioFlixPlayerActive?.();
    try{
      // Even when collapsed, read only the shared ID index to determine presence.
      // Never hydrate posters until the user expands the shelf.
      const ids=await loadWatchlist(force);
      if(!alive())return;
      if(!ids.length){hideEmptyWatchlist(row);return;}
      row.section.hidden=false;
      if(!row.expanded)return;
      const page=await historyCardPage(ids.map(id=>({id})),0,SHELF_LIMIT);
      if(!alive()||!row.expanded)return;
      if(!page.items.length){hideEmptyWatchlist(row);return;}
      row.scroll.replaceChildren(...page.items.map(makeWatchlistCard));if(typeof noteStartupRail==='function')noteStartupRail(row.scroll,2);
    }catch{if(alive()&&row.expanded)row.scroll.replaceChildren(own('p','mf-home-empty','Lista niedostępna – odśwież.'));}
    finally{if(job===row.job)row.refresh.disabled=false;}
  }finally{mfPerfEnd243?.();}}
  function watchlistRestorePlan(ids,filter,hint,read,match){
    const candidates=[];
    for(let i=0;i<ids.length;i++){const item=read(ids[i]);if(item&&match(item,filter)){candidates.push({item,end:i+1});if(!hint&&candidates.length===24)return {items:candidates.map(x=>x.item),offset:i+1};}}
    const depth=hint?listingRestoreDepth(hint,candidates.map(x=>compactId(x.item.id)),24):Math.min(24,candidates.length);
    return {items:candidates.slice(0,depth).map(x=>x.item),offset:depth>=candidates.length?ids.length:candidates[depth-1].end};
  }
  function openWatchlist(saved=null){
    if(!homeRoot?.isConnected)return;closeSearch();
    const serial=epoch,opener=document.activeElement;
    const {overlay,dialog,header,close,main}=createListingShell('Do obejrzenia',{dialogClass:'mf-home-watchlist-dialog'});
    const refresh=own('button','mf-home-button','Odśwież listę');refresh.type='button';
    const grid=nativeItemsContainer('mf-home-search-grid'),status=own('p','mf-home-search-status'),more=own('button','mf-home-button','Wczytaj kolejne');more.type='button';more.hidden=true;
    const filters=own('div','mf-home-watchlist-filters');append(main,filters,refresh,grid,status,more);
    const state={kind:'watchlist',opener,overlay,reload:null};let ids=[],offset=0,busy=false,job=0,filter=saved?.filter||'all',rendered=0,entries=[];
    state.returnView=()=>({kind:'watchlist',filter,depth:rendered,position:listingPosition(main,entries)});
    const alive=()=>activeSearch===state&&isCurrent(serial)&&overlay.isConnected;
    const paintFilters=watchlistFilters(filters,key=>{saved=null;filter=key;main.scrollTop=0;void reload(false,false,false);});paintFilters(filter);
    async function next(){if(!alive()||busy||offset>=ids.length)return;busy=true;more.disabled=true;delete more.dataset.mfFeedRetry;const j=job;
      try{const current=()=>alive()&&j===job;const page=filter==='all'?await historyCardPage(ids.map(id=>({id})),offset,24,current):await watchlistFilteredPage(ids,offset,24,filter,current);if(!alive()||j!==job)return;offset=page.nextStartIndex;for(const item of page.items){const node=addWatchlistRemove(makeCard(item),item);grid.appendChild(node);entries.push({key:compactId(item.id),item,node});}more.hidden=!page.hasMore;rendered+=page.items.length;status.textContent=filter==='all'?'Na liście: '+ids.length:rendered?'Wyświetlono: '+rendered:'Brak produkcji w tej kategorii.';}
      catch{if(alive()&&j===job){status.textContent='Nie udało się odczytać kart.';more.hidden=false;more.dataset.mfFeedRetry='1';}}finally{if(j===job){busy=false;more.disabled=false;}}}
    async function reload(force=false,refreshShelf=true,preserve=true){
      const hint=saved||(preserve&&entries.length?state.returnView():null),j=++job;busy=true;more.hidden=true;more.disabled=true;delete more.dataset.mfFeedRetry;
      status.textContent='Wczytywanie…';
      try{
        const loaded=await loadWatchlist(force);if(!alive()||j!==job)return;
        const u=typeof unitedRuntime==='function'?unitedRuntime():null;
        if(u?.store.ready()&&!u.dirty){
          ids=normalizeWatchlistIds(u.views.read('/home/watchlist'));
          const plan=watchlistRestorePlan(ids,filter,hint,id=>u.views.card(id),watchlistMatches);
          offset=plan.offset;rendered=plan.items.length;
          entries=reconcileListingCards(grid,entries,plan.items.map(item=>({key:compactId(item.id),item})),item=>addWatchlistRemove(makeCard(item),item),{ids:new Set(),headerChanged:false});
          more.hidden=offset>=ids.length;status.textContent=filter==='all'?'Na liście: '+ids.length:rendered?'Wyświetlono: '+rendered:'Brak produkcji w tej kategorii.';
          if(hint)restoreListingPosition(main,entries,hint.position);saved=null;
          if(refreshShelf)void paintWatchlistShelf();return;
        }
        grid.replaceChildren();entries=[];offset=0;rendered=0;ids=loaded;saved=null;
        status.textContent=ids.length?'Na liście: '+ids.length:'Brak produkcji na liście.';if(refreshShelf)void paintWatchlistShelf();
      }catch{if(alive()&&j===job){grid.replaceChildren();entries=[];ids=[];offset=rendered=0;status.textContent='Lista niedostępna.';}return;}finally{if(j===job){busy=false;more.disabled=false;}}
      if(alive()&&j===job)void next();
    }
    state.reload=reload;refresh.addEventListener('click',()=>void refreshUnitedThen(()=>reload(true)));
    grid.addEventListener('click',e=>closeListingForDetails(state,e));
    mountListing(state,close);
    const feed=bindListingFeed(main,more,next,400,{observe:false});state.cleanup=()=>feed.disconnect();
    void reload(false);
  }
  function historyCard(item,showDate=false,preparedImage=null){
    const card=preparedImage?renderPreparedCard(item,false,preparedImage):makeCard(item);
    const poster=card.querySelector('.mf-home-poster');
    if(poster)poster.dataset.mfHistorySummary='1';
    if(showDate&&typeof readUnitedHistoryIndex==='function')readUnitedHistoryIndex();
    const entry=historyCacheCurrent()?historyIndexCache.map?.get(compactId(item.id)):null;
    if(showDate){
      const date=entry?.lastPlayed?new Date(entry.lastPlayed):null;
      const label=date&&!Number.isNaN(date.getTime())?date.toLocaleDateString('pl-PL'):'';
      card.querySelector('.mf-home-card-body')?.appendChild(own('p','mf-home-history-date',label));
    }
    return card;
  }
  async function historyCardPage(ordered,start,limit,alive=null,libraryId=null){
    let next=start,items=[];
    // Missing/deleted titles must not hide later entries from the carousel.
    while(next<ordered.length && !items.length && (!alive||alive())){
      const batch=ordered.slice(next,next+limit);next+=batch.length;
      const u=typeof unitedRuntime==='function'?unitedRuntime():null;
      items=libraryId&&u?.store.ready()&&!u.dirty&&u.views.compatible(libraryId)?batch.map(row=>u.views.card(compactId(row.id),libraryId)).filter(Boolean):await recommendationCards(batch.map(row=>compactId(row.id)),alive);
    }
    return {items,nextStartIndex:next,hasMore:next<ordered.length};
  }
  function libraryShelfTitle(lib){return lib.id==='collections'?'Kolekcje — globalne':lib.category==='collections'?lib.name+' — biblioteka Jellyfina':lib.name;}
  function shelfShell(lib){
    const section=own('section','mf-home-shelf');
    section.setAttribute('data-mf-library', lib.id);
    const top=own('div','mf-home-shelf-heading');
    // Keep the virtual all-BoxSets carousel and the real Jellyfin BoxSets
    // library independent. Both can be shown, hidden and ordered by their ID.
    const isGlobalCollections=lib.id==='collections';
    const shelfTitle=libraryShelfTitle(lib);
    const filtered=typeof libraryFilters!=='undefined'&&lib.category!=='collections'&&!isGlobalCollections&&libraryFiltersActive();
    const headingLink=filtered?own('button','mf-home-genre-heading-link mf-home-library-heading-link',shelfTitle):set(own('a','',shelfTitle),'href',
      isGlobalCollections?COLLECTIONS_URL:safeLibraryHref(lib.href,lib.id));
    const head=append(own('h2',''),headingLink);
    if(filtered){headingLink.type='button';headingLink.setAttribute('aria-label','Zobacz przefiltrowaną bibliotekę: '+shelfTitle);}
    const history=lib.category!=='collections'&&!isGlobalCollections;
    if(history)top.classList.add('mf-home-shelf-history-heading');
    setShelfKey(section,libraryPinKey(lib));
    const row={...standardShelfControls(section,top,head,{label:lib.name,history,mode:'latest',message:'Ładowanie pozycji…'}),lib,offset:0,hasMore:false,busy:false};
    const {finish,scroll}=row;
    if(filtered){row.filtered={...libraryFilters};headingLink.addEventListener('click',()=>openFilteredLibraryListing(row));}else if(finish){headingLink.addEventListener('click',e=>{if(row.mode==='finish'){e.preventDefault();if(ownLibrariesEnabled()&&ownLibraryKinds.has(ownRegistryCurrent()?.byId.get(compactId(lib.id))?.category)){window.location.hash=ownLibraryHref(lib.id,{sort:'finish'});return;}openRecommendationListing({genre:libraryShelfTitle(lib),mode:'finish',ordered:row.finishOrder||[],isLibrary:true,libId:row.lib.id,sourceRow:row});}});}
    connectShelfNavigation(scroll,row);
    connectShelfSort(row,mode=>loadShelf(row,mode,true));
    return row;
  }
  function acceptShelfResponse(row,data,mode,start){
    if(typeof rememberInitialShelf==='function'&&!row.restoringInitialShelf&&!row.partialPreview)rememberInitialShelf(row,data,mode,start);
    row.loaded=true;if(row.section.style)row.section.style.minHeight="";row.rail?.clear();row.scroll.replaceChildren();
    const list=Array.isArray(data?.items)?data.items:[];
    if(mode==='recent')list.forEach(item=>{const card=historyCard(item);row.rail?.record(card,item,mode);row.scroll.appendChild(card);});
    else list.forEach(item=>{const card=makeCard(item);row.rail?.record(card,item,mode);row.scroll.appendChild(card);});
    row.rail?.sync();
    row.offset=Number.isInteger(data.nextStartIndex)&&data.nextStartIndex>start
      ?data.nextStartIndex:start+list.length;
    row.hasMore=Boolean(data.hasMore)&&list.length>0;
    row.mode=mode;
    if(typeof noteStartupRail==='function')noteStartupRail(row.scroll,row.partialPreview?1:2);
    syncShelfSort(row);if(row.syncScroll!==undefined&&!row.syncAnchor){row.scroll.scrollLeft=row.syncScroll;delete row.syncScroll;}
    if(!row.scroll.childElementCount)
      row.scroll.appendChild(own('p','mf-home-empty',mode==='recent'?'Brak historii oglądania w tej karuzeli.':mode==='finish'?'Brak rozpoczętych seriali z potwierdzoną liczbą pozostałych odcinków.':'Brak pozycji w tej bibliotece.'));
  }

  // Shared authentication and /Views scope for visible first-page carousels.
  // Existing single-shelf API stays the fallback and handles paging/shuffle.
  async function loadInitialShelfRowsBatch(selected,skipRestore=false){
    selected=selected.filter(row=>row.section.isConnected&&!row.busy);
    // A slow retained authorization must not hold any other visible shelf.
    // loadShelf still validates its own retained entry before trying a preview.
    if(partialCurrent(unitedState)){for(const row of selected)void loadShelf(row,'latest',true);return;}
    if(!skipRestore&&typeof restoreRetainedShelf==='function'){
      const warm=selected.filter(row=>retainedShelves.has(shelfRetentionKey(row))),cold=selected.filter(row=>!warm.includes(row));
      if(warm.length){
        if(cold.length)void loadInitialShelfRowsBatch(cold,true);
        startRetainedShelfAccess(epoch,warm);const restored=await Promise.all(warm.map(row=>restoreRetainedShelf(row)));selected=warm.filter((row,i)=>!restored[i]&&row.section.isConnected&&!row.busy);
      }
    }
    if(!selected.length)return;
    // Each experimental first page can complete independently. The normal
    // batching path remains untouched when the preview is not enabled.
    if(partialCurrent(unitedState)){for(const row of selected)void loadShelf(row,'latest',true);return;}
    const filtered=selected.filter(row=>row.filtered);
    for(const row of filtered)void loadShelf(row,'latest',true);
    selected=selected.filter(row=>!row.filtered);
    const batched=selected.filter(row=>!row.busy&&row.lib.id!=='collections');
    if(batched.length<2){
      for(const row of selected)void loadShelf(row,'latest',true);
      return;
    }
    const serial=epoch,stamps=new Map(batched.map(row=>[row,shelfReadStamp(row)]));
    for(const row of batched){
      row.busy=true;setShelfSortBusy(row,true);
      row.scroll.replaceChildren(own('p','mf-home-empty','Ładowanie…'));
    }
    const fallback=[];
    try{
      const ids=batched.map(row=>row.lib.id);
      const responses=await request('/home/shelves?ids='+encodeURIComponent(ids.join(',')));
      if(!isCurrent(serial))return;
      const returned=new Map((Array.isArray(responses)?responses:[])
        .map(data=>[compactId(data?.libraryId),data]));
      for(const row of batched){
        if(!row.section.isConnected)continue;
        if(!shelfReadCurrent(row,stamps.get(row))){row.unitedShelfPending=true;continue;}
        const data=returned.get(compactId(row.lib.id));
        if(data){const diagEnd=globalThis.window?.MisioFlixDiagnosticSession?.start('carouselRender');acceptShelfResponse(row,data,'latest',0);diagEnd?.();}
        else fallback.push(row); // e.g. permissions were changed during load
      }
    }catch(error){
      if(isCurrent(serial))fallback.push(...batched.filter(row=>row.section.isConnected));
    }finally{
      for(const row of batched){
        row.busy=false;setShelfSortBusy(row,false);flushCommittedShelfRefresh(row,serial);
      }
    }
    if(isCurrent(serial))for(const row of fallback)if(!row.unitedShelfPending&&!row.unitedShelfQueued)void loadShelf(row,'latest',true);
    // Synthetic global BoxSets is intentionally separate: no invented GUID.
    for(const row of selected.filter(row=>row.lib.id==='collections'))
      if(row.section.isConnected&&isCurrent(serial))void loadShelf(row,'latest',true);
  }

  async function fetchShelfData(row,mode,start,reset,serial){
      // Only the synthetic "collections" ID uses the global BoxSet endpoint.
      // A real Jellyfin Collections library uses the same ID-scoped shelf
      // API as every other media library; never duplicate the global feed.
      const endpoint=row.lib.id==='collections'
        ? '/home/collections?'
        : `/home/shelf?libraryId=${encodeURIComponent(row.lib.id)}&`;
      let data;
      if(mode==='finish'){
        if(reset||!row.finishOrder){const [facts,pool]=await Promise.all([finishFacts(),row.filtered?getLibraryFilterIndex(row.filtered).then(map=>map.get(compactId(row.lib.id))||[]):getRecommendationCatalog().then(c=>c.items.filter(item=>item.library_ids?.some(id=>compactId(id)===compactId(row.lib.id))))]);if(!isCurrent(serial)||!row.section.isConnected)return;row.finishOrder=finishOrdered(pool,facts);}
        data=await historyCardPage(row.finishOrder,start,reset?SHELF_LIMIT:SHELF_MORE_LIMIT,()=>isCurrent(serial)&&row.section.isConnected,row.lib.id);
      }else if(row.filtered){
        data=await filteredLibraryPage(row,mode,start,reset);
      }else if(mode==='recent'){
        if(reset||!row.historyRows){
          const entries=await loadHistoryIndex();
          if(!isCurrent(serial)||!row.section.isConnected)return;
          const lib=compactId(row.lib.id);
          row.historyRows=entries.filter(entry=>Array.isArray(entry.libraryIds)&&entry.libraryIds.some(id=>compactId(id)===lib));
        }
        data=await historyCardPage(row.historyRows,start,reset?SHELF_LIMIT:SHELF_MORE_LIMIT,()=>isCurrent(serial)&&row.section.isConnected,row.lib.id);
      }else data=await request(endpoint+
        `mode=${mode}&startIndex=${start}&limit=${mode==='random'?RANDOM_LIMIT:(reset?SHELF_LIMIT:SHELF_MORE_LIMIT)}`+(mode==='random'&&row.unitedShuffle?'&shuffle=1':''));
      return data;
  }
  // A committed generation can arrive while a shelf is loading. Keep a
  // per-row invalidation, not a timer that silently skips a busy row.
  function shelfReadStamp(row){
    const u=typeof unitedRuntime==='function'?unitedRuntime():null;
    const store=u?.store.ready()?u.store:null;
    return {serial:row.unitedShelfSerial||0,store,revision:store?.viewRevision(),access:store?.stats?.().authorizationEpoch};
  }
  function shelfReadCurrent(row,stamp){
    if((row.unitedShelfSerial||0)!==stamp.serial)return false;
    if(!stamp.store)return true;
    const u=typeof unitedRuntime==='function'?unitedRuntime():null;
    return u?.store===stamp.store&&u.store.ready()&&!u.dirty&&u.store.viewRevision()===stamp.revision&&u.store.stats?.().authorizationEpoch===stamp.access;
  }
  function queueCommittedShelfRefresh(row,serial){
    row.unitedShelfSerial=(row.unitedShelfSerial||0)+1;
    row.unitedShelfPending=true;flushCommittedShelfRefresh(row,serial);
  }
  function flushCommittedShelfRefresh(row,serial){
    if(!row.unitedShelfPending||row.busy||row.unitedShelfQueued||!isCurrent(serial)||!row.section.isConnected)return;
    const u=typeof unitedRuntime==='function'?unitedRuntime():null;
    if(!u?.store.ready()||u.dirty)return;
    row.unitedShelfQueued=true;
    Promise.resolve().then(()=>{
      row.unitedShelfQueued=false;
      if(!row.unitedShelfPending||row.busy||!isCurrent(serial)||!row.section.isConnected)return;
      const active=unitedRuntime();if(!active?.store.ready()||active.dirty)return;
      row.unitedShelfPending=false;
      if(!row.loaded){void loadShelf(row,row.mode,true);return;}
      if(!active.views.compatible(row.lib.id)){void loadShelf(row,row.mode,true);return;}
      void refreshCommittedShelf(row,serial);
    });
  }
  async function refreshCommittedShelf(row,serial){
    const u=unitedRuntime(),stamp=shelfReadStamp(row),mode=row.mode,depth=Math.max(mode==='random'?RANDOM_LIMIT:SHELF_LIMIT,row.offset||0);
    const copy={...row,historyRows:null,finishOrder:null,filteredOrder:null,unitedShuffle:false};
    row.busy=true;setShelfSortBusy(row,true);
    const current=()=>isCurrent(serial)&&row.section.isConnected&&row.mode===mode&&shelfReadCurrent(row,stamp);
    try{
      if(mode==='random'&&row.filtered){
        const pool=await libraryOrderedPool(copy,'random'),byId=new Map(pool.map(x=>[compactId(x.id),x])),kept=[];
        for(const old of row.filteredOrder||row.retainedShelf?.data.items||[]){const key=compactId(old.id);if(byId.has(key)){kept.push(byId.get(key));byId.delete(key);}}
        copy.filteredOrder=kept.concat([...byId.values()]);copy.filteredOrderMode=mode;
      }
      const items=[];let offset=0,more=false;
      do{
        const data=await fetchShelfData(copy,mode,offset,offset===0&&!copy.filteredOrder,serial);
        if(!current()){row.unitedShelfPending=true;return;}
        if(!data||!Array.isArray(data.items))throw Error('Niekompletna karuzela');
        const next=Number.isInteger(data.nextStartIndex)&&data.nextStartIndex>offset?data.nextStartIndex:offset+data.items.length;
        const take=Math.min(data.items.length,depth-items.length);
        items.push(...data.items.slice(0,take));
        // A truncated page can only be used when each returned card accounts
        // for exactly one source position. Otherwise retain the whole page.
        if(take<data.items.length&&next-offset!==data.items.length){items.push(...data.items.slice(take));more=!!data.hasMore;offset=next;}
        else if(take<data.items.length){offset+=take;more=true;}
        else{more=!!data.hasMore&&next>offset&&data.items.length>0;offset=next;}
      }while(more&&items.length<depth&&offset<40000);
      if(!current()){row.unitedShelfPending=true;return;}
      row.finishOrder=copy.finishOrder;row.historyRows=copy.historyRows;row.filteredOrder=copy.filteredOrder;row.filteredOrderMode=copy.filteredOrderMode;
      row.offset=offset;row.hasMore=more;row.unitedShelfFailed=false;
      const data={items,nextStartIndex:offset,hasMore:more};
      rememberInitialShelf(row,data,mode,0);
      if(!row.rail?.reconcile(items,mode)){
        row.syncScroll=row.scroll.scrollLeft;
        if(row.rail)row.rail.hydrate(items,mode);else{row.restoringInitialShelf=true;try{acceptShelfResponse(row,data,mode,0);}finally{row.restoringInitialShelf=false;}}
      }
      if(!items.length&&!row.scroll.querySelector('.mf-home-empty'))row.scroll.appendChild(own('p','mf-home-empty','Brak pozycji w tej bibliotece.'));
      syncShelfSort(row);
      if(mode==='recent')globalThis.window?.MisioFlixPaintSearchHistory?.();
    }catch(error){
      if(!current()){row.unitedShelfPending=true;return;}
      if(/^HTTP (401|403)$/.test(error.message)){row.rail?.clear();row.scroll.replaceChildren(own('p','mf-home-empty','Biblioteka niedostępna.'));row.hasMore=false;}
      else {row.unitedShelfFailed=true;const msg=own('p','mf-home-empty','Nie udało się odświeżyć biblioteki. '),retry=own('button','mf-home-button','Spróbuj ponownie');retry.type='button';retry.addEventListener('click',()=>{msg.remove();queueCommittedShelfRefresh(row,serial);});msg.appendChild(retry);row.scroll.appendChild(msg);}
    }finally{
      row.busy=false;setShelfSortBusy(row,false);flushCommittedShelfRefresh(row,serial);
    }
  }
  async function loadShelf(row,mode,reset){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('home.loadShelf');try{
    if(row.busy || !homeRoot?.isConnected || !row.section.isConnected)return;
    if(!reset&&(row.unitedShelfPending||row.unitedShelfFailed)){row.unitedShelfFailed=false;queueCommittedShelfRefresh(row,epoch);return;}
    if(reset&&mode===row.mode&&!row.loaded&&typeof restoreRetainedShelf==='function'&&await restoreRetainedShelf(row))return;
    if(row.busy||!homeRoot?.isConnected||!row.section.isConnected)return;
    const serial=epoch;
    row.busy=true;row.unitedShuffle=reset&&row.loaded&&mode==='random';
    if(reset&&row.loaded){delete row.syncAnchor;delete row.syncScroll;row.retainedRail=null;}
    if(reset&&row.partialPreview){row.partialPreview=false;clearPartialShelfState(row);}
    const stamp=shelfReadStamp(row),copy={...row};
    const superseded=()=>{if(shelfReadCurrent(row,stamp))return false;
      if(reset){row.loaded=false;row.mode=mode;row.retainedShelf=null;}
      row.unitedShelfPending=true;return true;};
    const start=reset?0:row.offset;
    if(reset){
      row.rail?.clear();row.scroll.replaceChildren(own('p','mf-home-empty','Ładowanie…'));
      row.scroll.scrollLeft=0;
    }
    setShelfSortBusy(row,true);
    try{
      const u=unitedState;let data=partialCurrent(u)?await partialInitialShelf(u,row,mode,reset):null;
      if(data&&partialCurrent(u)&&isCurrent(serial)&&row.section.isConnected){
        row.partialPreview=true;row.partialRevision=data.previewRevision;row.partialItems=data.items;row.partialRanked=data.previewRanked;acceptShelfResponse(row,{...data,hasMore:false},mode,start);return;
      }
      if(row.partialPreview)row.partialPreview=false;
      clearPartialShelfState(row);
      row.partialReload=false;
      data=await fetchShelfData(copy,mode,start,reset,serial);
      if(!isCurrent(serial)||!row.section.isConnected||superseded()||!data)return;
      row.historyRows=copy.historyRows;row.finishOrder=copy.finishOrder;row.filteredOrder=copy.filteredOrder;row.filteredOrderMode=copy.filteredOrderMode;row.unitedShelfFailed=false;
      const diagEnd=globalThis.window?.MisioFlixDiagnosticSession?.start('carouselRender');
      if(reset)acceptShelfResponse(row,data,mode,start);
      else {
        if(typeof rememberInitialShelf==='function')rememberInitialShelf(row,data,mode,start);
        const list=Array.isArray(data.items)?data.items:[];
        if(mode==='recent')list.forEach(item=>{const card=historyCard(item);row.rail?.record(card,item,mode);row.scroll.appendChild(card);});
        else list.forEach(item=>{const card=makeCard(item);row.rail?.record(card,item,mode);row.scroll.appendChild(card);});
        if(row.rail)for(const child of Array.from(row.scroll.children))if(child.classList.contains('mf-home-empty'))child.remove();
        row.rail?.sync();
        if(list.length)visiblePosterLoader?.note?.(row.scroll);
        row.offset=Number.isInteger(data.nextStartIndex)&&data.nextStartIndex>start
          ?data.nextStartIndex:start+list.length;
        row.hasMore=Boolean(data.hasMore)&&list.length>0;
        row.mode=mode;
      }
      diagEnd?.();
    }catch(e){
      if(!isCurrent(serial)||!row.section.isConnected||superseded())return;
      const msg=own('p','mf-home-empty','Nie udało się pobrać biblioteki. ');
      const again=own('button','mf-home-button','Spróbuj ponownie');
      again.type='button';again.addEventListener('click',()=>loadShelf(row,mode,reset));
      msg.appendChild(again);
      if(reset)row.scroll.replaceChildren(msg);
      else row.scroll.appendChild(msg);
    }finally{
      row.busy=false;row.unitedShuffle=false;setShelfSortBusy(row,false);flushCommittedShelfRefresh(row,serial);
      if(mode==='recent')globalThis.window?.MisioFlixPaintSearchHistory?.();
    }
  }finally{mfPerfEnd243?.();}}
  // Details remain available through the ordinary poster/title links.
  function showNativePlaybackWarning(){
    const warning=own('div','mf-home-play-warning',
      'Natywne odtwarzanie z kafelka jest niedostępne. Otwórz szczegóły i kliknij Odtwórz.');
    warning.setAttribute('role','status');document.body.appendChild(warning);
    window.setTimeout(()=>warning.remove(),6000);
  }
  function resumeTile(entry,hidden=false){
    const item=entry.item;
    const type=entry.resumeType==='Episode'||entry.resumeType==='Movie'?entry.resumeType:null;
    const identity=nativePlayIdentity(item,entry.resumeId,type,entry.nextUp?0:entry.positionTicks);
    const card=own(identity?'div':'article',hidden?'mf-home-resume-card mf-home-resume-card-hidden':'mf-home-resume-card');
    // Read-only language badge must describe the exact resumable movie/episode.
    if(validId(entry.resumeId))card.setAttribute('data-mf-language-id',compactId(entry.resumeId));
    card.setAttribute('tabindex','0');
    card.setAttribute('role','group');
    card.setAttribute('aria-label',`Odtwarzaj / wznów: ${item.title||''}`);
    const details=nativeDetails(item.id,item.serverId); // series root, or movie root
    const link=own('div','mf-home-resume-poster');
    const image=imageFor(item);
    if(image){if(typeof mountPrimaryPoster==='function')mountPrimaryPoster(link,item,{className:'',speculate:false});else{const img=own('img','');img.loading='lazy';img.decoding='async';img.alt='';img.src=image;link.appendChild(img);}}
    const body=own('div','mf-home-resume-content');
    append(body,own('div','mf-home-resume-title',item.title||''));
    const label=entry.season!=null&&entry.episode!=null?`S${entry.season}:E${entry.episode}`:entry.nextUp?'Następny odcinek':'Film';
    body.appendChild(own('div','mf-home-resume-subtitle',label));
    if(Number(entry.progress)>0){
      const p=own('div','mf-home-progress');
      const bar=own('div','mf-home-progress-bar');
      bar.style.width=`${Math.max(0,Math.min(100,Number(entry.progress)))}%`;
      p.appendChild(bar);body.appendChild(p);
    }
    const info=globalThis.MisioFlixMarks.infoControl(own,{tag:'a',cls:'mf-home-resume-info',href:details,label:'Informacje o: '+(item.title||''),hint:'Otwórz stronę główną filmu lub serialu'});
    info.addEventListener('click',event=>event.stopImmediatePropagation());
    const actions=own('div','mf-home-resume-card-actions');
    const toggle=own('button','mf-home-resume-remove',hidden?'Przywróć':'×');
    toggle.type='button';
    toggle.setAttribute('aria-label',hidden?'Przywróć z ukrytych':'Ukryj z Oglądaj dalej (bez usuwania historii Jellyfin)');
    toggle.setAttribute('title',hidden?'Przywróć do Oglądaj dalej':'Ukryj kartę; historia Jellyfin pozostaje bez zmian');
    toggle.addEventListener('click',async()=>{
      toggle.disabled=true;
      const writeIdentity=registryIdentity();
      try{
        await request(`/resume/${hidden?'restore':'hide'}`,'POST',{CatalogId:item.id});
        if(writeIdentity!==registryIdentity())return;
        if(typeof patchUnitedResume==='function'&&!patchUnitedResume(compactId(item.id),hidden?'restore':'hide'))markUnitedDirty();
        window.dispatchEvent(new Event('misioflix-resume-changed'));
        const from=hidden?resumeData.hidden:resumeData.items;
        const to=hidden?resumeData.items:resumeData.hidden;
        const index=from.findIndex(i=>i.item?.id===item.id);
        if(index>=0)to.push(...from.splice(index,1));
        paintResume();
      }catch(error){toggle.disabled=false;toggle.setAttribute('title','Nie udało się zapisać zmiany');}
    });
    actions.appendChild(toggle);
    if(hidden){
      const remove=own('button','mf-home-resume-permanent-remove','Usuń');
      remove.type='button';
      remove.setAttribute('title','Usuń z Oglądaj dalej i wyczyść zapisany punkt wznowienia; nie usuwa pliku wideo');
      remove.setAttribute('aria-label',`Usuń ${item.title||'pozycję'} z Oglądaj dalej`);
      remove.addEventListener('click',async()=>{
        if(!window.confirm('Usunąć tę pozycję z Oglądaj dalej? Zapisany punkt wznowienia zostanie wyczyszczony, ale plik wideo i status obejrzenia pozostaną bez zmian.'))return;
        remove.disabled=true;toggle.disabled=true;
        const writeIdentity=registryIdentity();
        try{
          await request('/resume/remove','POST',{CatalogId:item.id,ResumeId:entry.resumeId});
          if(writeIdentity!==registryIdentity())return;
          if(typeof patchUnitedResume==='function'){patchUnitedResume(compactId(item.id),'remove');markUnitedDirty();}
          window.dispatchEvent(new Event('misioflix-resume-changed'));
          resumeData.hidden=resumeData.hidden.filter(i=>i.item?.id!==item.id);
          resumeData.items=resumeData.items.filter(i=>i.item?.id!==item.id);
          paintResume();
        }catch(error){remove.disabled=false;toggle.disabled=false;remove.setAttribute('title','Nie udało się usunąć pozycji');}
      });
      actions.appendChild(remove);
    }
    // Use the exact same visible, verified 160 native action for all ordinary
    // clicks, never a details route or a second independent playback request.
    const poster=posterWithNativePlay(card,link,identity,item.title||'',details);
    const play=identity?poster.querySelector('.mf-home-native-play'):null;
    if(play){play.setAttribute('tabindex','-1');play.setAttribute('aria-hidden','true');}
    append(card,poster,body,info,actions);
    const activate=()=>{if(play)play.click();else showNativePlaybackWarning();};
    card.addEventListener('click',event=>{
      if(event.target.closest('a,button,input,select,textarea,[role="button"],.mf-home-resume-card-actions'))return;
      if(event.defaultPrevented)return;
      event.preventDefault();event.stopImmediatePropagation();activate();
    });
    card.addEventListener('keydown',event=>{
      if(event.target===card&&(event.key==='Enter'||event.key===' ')){
        event.preventDefault();if(!event.repeat)activate();
      }
    });
    return card;
  }
  function paintResume(){
    const area=homeRoot?.querySelector('.mf-home-resume-items');
    const controls=homeRoot?.querySelector('.mf-home-hidden-toggle');
    if(!area||!controls)return;
    const oldOffset=area.scrollLeft;
    const oldCards=[...area.children];area.replaceChildren();for(const node of oldCards)shareDiscardedPosters(node);
    if(!resumeData.items.length && !(showHiddenResume && resumeData.hidden.length)){
      area.appendChild(own('p','mf-home-empty','Nie masz rozpoczętych pozycji.'));
    }
    resumeData.items.forEach(v=>area.appendChild(resumeTile(v)));
    // Hidden titles belong to THIS same full-width carousel when requested.
    if(showHiddenResume)resumeData.hidden.forEach(v=>area.appendChild(resumeTile(v,true)));
    controls.textContent=`${showHiddenResume?'Ukryj ukryte':'Pokaż ukryte'} (${resumeData.hidden.length})`;
    controls.disabled=resumeData.hidden.length===0;
    controls.setAttribute('aria-expanded',String(showHiddenResume));
    controls.setAttribute('aria-pressed',String(showHiddenResume));
    area.scrollLeft=oldOffset;if(typeof noteStartupRail==='function')noteStartupRail(area,0);
  }
  let resumeReadJob=0;
  async function loadResume(serial){
    const job=++resumeReadJob;
    try{
      const data=await request('/home/resume');
      if(!isCurrent(serial)||job!==resumeReadJob)return;
      resumeData={items:Array.isArray(data.items)?data.items:[],hidden:Array.isArray(data.hidden)?data.hidden:[]};
      paintResume();
    }catch(e){
      if(!isCurrent(serial)||job!==resumeReadJob)return;
      homeRoot.querySelector('.mf-home-resume-items')?.replaceChildren(own('p','mf-home-empty','Nie udało się załadować oglądanych pozycji.'));
    }
  }
  // Search stays outside the homepage flow. Open on demand, in a modal INSIDE
  // the original Jellyfin Web document, without a second router or page shell.
  const ANIME_GENRES = Object.freeze([
    'Akcja','Cyberpunk','Dramat','Ecchi','Eksperymentalne','Fantasy','Harem',
    'Hentai','Historyczne','Horror','Komedia','Kryminalne','Magia',
    'Magiczne dziewczynki','Mecha','Męski','Muzyczne','Nadprzyrodzone',
    'Obłęd','Slice of Life','Parodia','Przygodowe','Psychologiczne','Romans',
    'Sci-Fi','Sportowe','Steampunk','Szkoła','Thriller','Military','Yaoi',
    'Yuri','Gra otome','Isekai','Loli','Supermoce','Świat alternatywny',
    'Wojna','Przemoc','Sztuki Walki','Tsundere','Świat fantasy',
    'Overpowered protagonist','Władca Demonów','Villainess','Świat inny',
    'Protagonistka','RPG','Survival','W grze / VR','Crossdressing','Post Apo'
  ]);
  const ANIME_SET = new Set(ANIME_GENRES);
  let searchModal = null;
  let activeSearch = null;
  let cardInfoModal = null;
  let cardInfoOpener = null;
  let cardInfoPlaybackAbort = null;
  function closeCardInfo(){
    if(!cardInfoModal)return;
    cardInfoPlaybackAbort?.abort();cardInfoPlaybackAbort=null;
    cardInfoModal.remove();if(typeof shareDiscardedPosters==='function')shareDiscardedPosters(cardInfoModal);cardInfoModal=null;
    document.body.classList.remove('mf-home-card-info-active');
    const opener=cardInfoOpener;cardInfoOpener=null;
    if(opener?.isConnected)opener.focus();
  }
  // Prepare the selected item's identity before the user's real Play click.
  // 190: the visible native action bubbles through a mounted itemscontainer,
  // exactly like the working Home resume / detail quick-play controls. Never
  // dispatch a synthetic click on a hidden bridge or close the popup early.
  function addCardInfoPlayback(item,overlay,actions){
    const container=nativeItemsContainer('mf-home-card-info-play-container');
    container.setAttribute('data-multiselect','false');
    container.setAttribute('data-contextmenu','false');
    const card=own('div','mf-home-card-info-play-card');
    const button=createNativeElement('button','paper-icon-button-light');
    button.setAttribute('is','paper-icon-button-light');
    button.className='mf-home-button mf-home-card-info-watch itemAction paper-icon-button-light';
    button.type='button';button.textContent='▶ Oglądaj';
    button.setAttribute('data-action','resume');
    button.disabled=true;button.setAttribute('aria-busy','true');
    button.title='Ustalanie odcinka lub pozycji odtwarzania…';
    card.appendChild(button);container.appendChild(card);actions.appendChild(container);
    const identity=nativePlayIdentity(item,item.id,item.type,item.positionTicks);
    const token=currentToken(),uid=currentUserId(),route=window.location?.hash;
    const current=()=>cardInfoModal===overlay&&overlay.isConnected&&currentToken()===token&&
      currentUserId()===uid&&window.location?.hash===route;
    let target=null;
    button.addEventListener('click',event=>{
      const stop=()=>{event.preventDefault();event.stopImmediatePropagation();};
      if(!target||button.disabled||overlay.getAttribute?.('data-mf-manual-watch-busy')==='true'||!current()||Date.now()<nativePlayUntil){stop();return;}
      const exact=nativePlayIdentity({serverId:target.server},target.id,target.type,target.ticks);
      if(!exact){stop();showNativePlaybackWarning();return;}
      nativePlayUntil=Date.now()+1800;
      if(typeof rememberListingPlayback==='function')rememberListingPlayback(exact.id);
      if(!nativeContainerReady(container)){
        stop();
        // Only when no native container can receive the event. The existing
        // exact-ID details-button fallback must never run after native dispatch.
        if(typeof window.MisioFlixPlayItem!=='function'){showNativePlaybackWarning();return;}
        button.disabled=true;
        void Promise.resolve(window.MisioFlixPlayItem(exact.id)).then(ok=>{
          if(ok){if(cardInfoModal===overlay)closeCardInfo();}
          else showNativePlaybackWarning();
        }).catch(showNativePlaybackWarning).finally(()=>{if(current())button.disabled=false;});
        return;
      }
      stampNativePlayCard(card,exact);
      // Do not stop or cancel this genuine click. Jellyfin owns the playback
      // request, including the exact start ticks. Only the route change closes
      // the popup; a click by itself is not evidence that playback started.
      window.setTimeout(()=>{
        if(!current())return;
        if(!event.defaultPrevented){showNativePlaybackWarning();return;}
        // A consumed action may still fail inside the player. Keep the dialog
        // usable when the route has not changed; never start a second request.
        button.disabled=true;button.setAttribute('aria-busy','true');
        button.textContent='Uruchamianie…';
        window.setTimeout(()=>{
          if(!current())return;
          button.disabled=false;button.removeAttribute('aria-busy');button.textContent='▶ Oglądaj';
          showNativePlaybackWarning();
        },8000);
      },0);
    });
    // Start only once the real dialog is mounted. A fast click cannot race
    // the local history lookup or be replayed as an artificial gesture.
    return async()=>{
      target=null;button.disabled=true;button.setAttribute('aria-busy','true');button.textContent='▶ Oglądaj';
      if(!identity||!token||!validId(uid)||!current()){
        button.removeAttribute('aria-busy');button.title='Odtwarzanie niedostępne';return;
      }
      const control=new AbortController();cardInfoPlaybackAbort=control;
      const timeout=window.setTimeout(()=>control.abort(),12000);
      const headers={Authorization:`MediaBrowser Client="MisioFlix", Device="Jellyfin Web", DeviceId="misioflix-card-info", Version="1", Token="${token.replace(/["\r\n]/g,'')}"`};
      const read=async url=>{
        const response=await fetch(url,{headers,cache:'no-store',signal:control.signal});
        if(!response.ok)throw Error('HTTP '+response.status);
        return response.json();
      };
      const api=window.ApiClient||window.ConnectionManager?.getApiClient?.();
      const nativeUrl=relative=>typeof api?.getUrl==='function'?api.getUrl(relative):'/'+relative;
      try{
        let resolved=identity,status=null;
        try{
          const rows=await read(API+'/local-watch?ids='+encodeURIComponent(identity.id));
          status=Array.isArray(rows)?rows.find(x=>compactId(x.id)===identity.id):null;
        }catch(_){ /* Native Jellyfin remains available if local history fails. */ }
        if(!current())return;
        const folder=['Series','Season'].includes(identity.type);
        if(folder&&validId(status?.nextItem)){
          resolved=nativePlayIdentity(item,status.nextItem,'Episode',status.nextPosition)||identity;
        }else if(folder){
          // If the local round supplies no next episode, ask Jellyfin only
          // about this series. Never scan the library. Prefer an in-progress
          // episode from the existing resume shelf when scoped to the series.
          const saved=identity.type==='Series'&&[...resumeData.items,...resumeData.hidden]
            .find(e=>compactId(e.item?.id)===identity.id&&e.resumeType==='Episode'&&validId(e.resumeId));
          if(saved&&status?.watchStatus!=='watched'){
            resolved=nativePlayIdentity(item,saved.resumeId,'Episode',saved.nextUp?0:saved.positionTicks)||identity;
          }else if(status?.watchStatus!=='watched'){
            try{
              let seriesId=identity.id;
              if(identity.type==='Season'){
                const season=await read(nativeUrl('Users/'+uid+'/Items/'+identity.id));
                seriesId=compactId(season?.SeriesId);
              }
              if(!current())return;
              if(validId(seriesId)){
                const next=await read(nativeUrl('Shows/NextUp?SeriesId='+seriesId+'&UserId='+uid+'&Limit=1&EnableUserData=true'));
                const ep=Array.isArray(next?.Items)?next.Items.find(e=>e.Type==='Episode'&&validId(e.Id)&&
                  compactId(e.SeriesId)===seriesId&&(identity.type!=='Season'||compactId(e.SeasonId)===identity.id)):null;
                if(ep)resolved=nativePlayIdentity(item,ep.Id,'Episode',ep.UserData?.PlaybackPositionTicks)||identity;
              }
            }catch(_){ /* Native folder Play handles the first episode. */ }
          }
        }else if(status&&status.positionTicks!=null){
          resolved=nativePlayIdentity(item,identity.id,identity.type,status.positionTicks)||identity;
        }else{
          try{
            const native=await read(nativeUrl('Users/'+uid+'/Items/'+identity.id));
            if(compactId(native?.Id)===identity.id&&native?.Type===identity.type)
              resolved=nativePlayIdentity(item,identity.id,identity.type,native.UserData?.PlaybackPositionTicks)||identity;
          }catch(_){ /* Use the original native card identity. */ }
        }
        if(!current())return;
        target=resolved;stampNativePlayCard(card,target);
        button.disabled=false;button.title='Odtwarzaj / wznów';button.removeAttribute('aria-busy');
      }finally{
        window.clearTimeout(timeout);
        if(cardInfoPlaybackAbort===control)cardInfoPlaybackAbort=null;
      }
    };
  }
  function addWatchlistAction(item,overlay,actions){
    if(!['Movie','Series'].includes(item.type)||!currentToken()||!validId(item.id))return;
    const button=own('button','mf-home-button mf-home-watchlist-action','Do obejrzenia');button.type='button';button.disabled=true;
    const note=own('span','mf-home-watchlist-note','');note.setAttribute('role','status');
    append(actions,button,note);let planned=false;
    const token=currentToken();const alive=()=>overlay.isConnected&&token===currentToken();
    const draw=()=>{button.textContent=planned?'Usuń z Do obejrzenia':'＋ Do obejrzenia';button.setAttribute('aria-pressed',String(planned));};
    void loadWatchlist().then(ids=>{if(!alive())return;planned=ids.includes(compactId(item.id));draw();button.disabled=false;}).catch(()=>{if(alive())note.textContent='Lista niedostępna.';});
    button.addEventListener('click',async()=>{if(!alive()||button.disabled)return;button.disabled=true;note.textContent='';
      try{const result=await changeWatchlist(item.id,!planned);if(!alive())return;planned=result.planned===true;draw();
        note.textContent='Zapisano lokalnie.';
      }catch{if(alive())note.textContent='Nie udało się zapisać listy.';}finally{if(alive())button.disabled=false;}});
  }
  // One selected title only. Role/eligibility is verified by the server, not
  // by a missing MAL id or the card's display metadata.
  function addCardInfoQuickActions(item,overlay,details,refreshPlayback,before,posterRail){
    if(!globalThis.window?.MisioFlixMountPopupRating&&!globalThis.window?.MisioFlixMountPopupMal&&!globalThis.window?.MisioFlixMountPopupWatch)return;
    const id=compactId(item.id),uid=currentUserId(),token=currentToken(),route=window.location?.hash;
    if(!['Movie','Series','Season','Episode'].includes(item.type)||!validId(id)||!validId(uid)||!token)return;
    const alive=()=>cardInfoModal===overlay&&overlay.isConnected&&currentToken()===token&&currentUserId()===uid&&window.location?.hash===route;
    const host=own('div','mf-home-card-info-quick');host.hidden=true;
    details.insertBefore(host,before);
    const watchHost=own('div','mf-home-card-info-quick-watch'),ratingHost=own('div','mf-home-card-info-quick-rating');
    host.appendChild(watchHost);
    const ratingPanel=own('div','mf-home-card-info-quick mf-home-card-info-rating-panel');
    ratingPanel.hidden=true;ratingPanel.appendChild(ratingHost);posterRail.appendChild(ratingPanel);
    const show=()=>{if(alive())host.hidden=false;};
    const showRating=()=>{if(alive()&&ratingHost.children.length)ratingPanel.hidden=false;};
    if(typeof window.MisioFlixMountPopupWatch==='function'){
      show();void window.MisioFlixMountPopupWatch(watchHost,item,alive,refreshPlayback).catch(()=>{});
    }
    void (async()=>{
      try{
        const response=await fetch(API+'/overlays?ids='+encodeURIComponent(id),{cache:'no-store',headers:{Authorization:`MediaBrowser Client="MisioFlix", Device="Jellyfin Web", DeviceId="misioflix-card-info", Version="1", Token="${token.replace(/["\r\n]/g,'')}"`}});
        if(!response.ok||!alive())return;
        const rows=await response.json();if(!alive()||!Array.isArray(rows))return;
        const row=rows.find(x=>compactId(x.id)===id);if(!row)return;
        if(row.anime===true&&typeof window.MisioFlixMountPopupMal==='function'&&item.type!=='Episode'){
          const work=window.MisioFlixMountPopupMal(ratingHost,item,alive,{onSaved:()=>{if(activeSearch?.kind==='pending-mal')void activeSearch.reload?.();}});showRating();
          await work;showRating();
        }else if(row.anime===false&&typeof window.MisioFlixMountPopupRating==='function'){
          await window.MisioFlixMountPopupRating(ratingHost,id,alive);showRating();
        }
      }catch{/* No fallback to a different rating system on error. */}
    })();
  }
  function openCardInfo(item,opener){
    if(!item)return;
    closeCardInfo();
    cardInfoOpener=opener||document.activeElement;
    const overlay=own('div','mf-home-card-info-overlay');
    const dialog=own('section','mf-home-card-info-dialog');
    overlay.setAttribute('role','presentation');
    dialog.setAttribute('role','dialog');dialog.setAttribute('aria-modal','true');
    const titleId='mf-home-card-info-title';
    dialog.setAttribute('aria-labelledby',titleId);
    const heading=own('h2','mf-home-card-info-title',item.title||'Brak tytułu');
    heading.id=titleId;
    const header=own('header','mf-home-card-info-header');header.appendChild(heading);
    const details=own('div','mf-home-card-info-content');
    const names=globalThis.MisioFlixMarks.genreNames(item.genres,{normalize:true,unique:true});
    const genres=globalThis.MisioFlixMarks.genreChips(own,{cls:'mf-home-card-info-genres',chipClass:'mf-home-card-info-genre',values:names});
    if(!names.length)genres.appendChild(own('span','mf-home-card-info-muted','Brak informacji o gatunkach'));
    const genreLabel=own('h3','mf-home-card-info-subtitle','Gatunki');
    const descriptionLabel=own('h3','mf-home-card-info-subtitle','Opis');
    const description=own('p','mf-home-card-info-description',
      globalThis.MisioFlixMarks.descriptionText(item.description,'full'));
    append(details,genreLabel,genres,descriptionLabel,description);
    // Reuse the SAME authenticated Jellyfin primary-poster URL as the tile;
    // never fetch MAL or a second catalogue for the read-only preview.
    const layout=own('div','mf-home-card-info-layout');
    const posterWrap=own('div','mf-home-card-info-poster-wrap');
    const posterUrl=imageFor(item);
    const posterFallback=own('span','mf-home-card-info-poster-fallback','Brak plakatu');
    if(posterUrl&&typeof mountPrimaryPoster==='function'){
      mountPrimaryPoster(posterWrap,item,{className:'mf-home-card-info-poster',alt:'Plakat: '+(item.title||'Brak tytułu'),speculate:false,onFailure:()=>{posterFallback.hidden=false;}});posterFallback.hidden=true;
    }else if(posterUrl){
      const poster=own('img','mf-home-card-info-poster');
      poster.alt='Plakat: '+(item.title||'Brak tytułu');
      poster.loading='lazy';poster.decoding='async';poster.src=posterUrl;
      poster.addEventListener('error',()=>{poster.remove();posterFallback.hidden=false;},{once:true});
      posterWrap.appendChild(poster);posterFallback.hidden=true;
    }
    posterWrap.appendChild(posterFallback);
    const posterRail=own('div','mf-home-card-info-poster-rail');
    posterRail.appendChild(posterWrap);append(layout,posterRail,details);
    const actions=own('footer','mf-home-card-info-actions');
    const open=set(own('a','mf-home-button mf-home-card-info-open','Otwórz'),'href',nativeDetails(item.id,item.serverId));
    open.addEventListener('click',event=>{if(activeSearch)closeListingForDetails(activeSearch,event);else closeCardInfo();});
    const close=own('button','mf-home-button mf-home-card-info-close','Zamknij');
    close.type='button';close.addEventListener('click',closeCardInfo);
    const preparePlayback=['Movie','Series','Season','Episode'].includes(item.type)
      ?addCardInfoPlayback(item,overlay,actions):null;
    append(actions,open,close);
    addWatchlistAction(item,overlay,actions);
    append(dialog,header,layout,actions);overlay.appendChild(dialog);
    overlay.addEventListener('click',event=>{if(event.target===overlay)closeCardInfo();});
    cardInfoModal=overlay;
    document.body.appendChild(overlay);
    document.body.classList.add('mf-home-card-info-active');
    close.focus();
    let playbackWork=Promise.resolve();
    const refreshPlayback=()=>{
      if(!preparePlayback||cardInfoModal!==overlay)return playbackWork;
      playbackWork=playbackWork.then(async()=>{
        if(cardInfoModal!==overlay)return;
        if(homeRoot?.isConnected&&isCurrent(epoch))await loadResume(epoch);
        if(cardInfoModal===overlay)await preparePlayback();
      }).catch(error=>{console.warn('[MisioFlix] Przygotowanie odtwarzania z podglądu nie powiodło się.',error);});
      return playbackWork;
    };
    if(preparePlayback)playbackWork=preparePlayback().catch(error=>{console.warn('[MisioFlix] Przygotowanie odtwarzania z podglądu nie powiodło się.',error);});
    addCardInfoQuickActions(item,overlay,details,refreshPlayback,descriptionLabel,posterRail);
  }
  // Reuse the existing read-only preview on native Jellyfin library cards.
  if(typeof window!=='undefined') window.MisioFlixOpenCardInfo = (item,opener) => openCardInfo(item,opener);
  function normalized(value){
    return String(value || '').normalize('NFD')
      .replace(/[\u0300-\u036f]/g, '').toLocaleLowerCase('pl-PL').trim();
  }
  function optionNode(value,label){
    const node=own('option','',label);node.value=value;return node;
  }
  function sortCatalog(items){
    return [...items].sort((a,b)=>String(a.title||'').localeCompare(String(b.title||''),'pl',{sensitivity:'base'}));
  }
  function toHomeCardItem(item){
    return {
      id:item.id, serverId:item.serverId||'', type:item.type||'Series',
      anime:Boolean(item.anime), title:item.title||'Brak tytułu',year:item.year||'',
      format:item.kind||item.format||'', description:item.plot||item.description||'',
      genres:Array.isArray(item.genres)?item.genres:[],
      hasPrimary:Boolean(item.hasPrimary??item.has_image),
      seasons:item.seasons??item.season_count??null,
      seasonNumber:item.seasonNumber??item.season_number??null,
      episodes:item.episodes??item.episode_count??null,
      userRating:item.userRating??item.rating??null,
      watchStatus:item.watchStatus||item.watch_status||'unknown',
      malId:item.malId??item.mal_id??null
    };
  }
  // Catalog consumers use one authorized United generation.
  async function fetchCurrentCatalog(libraryId=''){return getCatalogForSearch(libraryId,true);
  }
  async function getCatalogForSearch(libraryId='',force=false){
    const data=await unitedCatalog(libraryId==='proposals'?'proposals':'search',libraryId==='proposals'?'':libraryId,force);
    if(!data)throw Error('United oczekuje na zweryfikowaną sesję Jellyfin');return data;
  }
  async function getRecommendationCatalog(){
    const data=await getCatalogForSearch('proposals');
    if(typeof startupWatchlistForCatalog==='function')finishStartupWatchlist(startupWatchlistForCatalog(),unitedState.views.watchlist());return data;
  }
  let catalogInteractionUntil=0;
  window.addEventListener?.('scroll',()=>{catalogInteractionUntil=Date.now()+400;},{capture:true,passive:true});
  window.addEventListener?.('pointerdown',()=>{catalogInteractionUntil=Date.now()+400;},{capture:true,passive:true});
  // Library/type choices are mutually exclusive per title. Multiple green
  // choices are therefore OR within the group; red choices exclude. Genre
  // requirements remain AND as in the original KumaSearch.
  function filterChoice(map, key){
    return Number(map?.get(key)||0);
  }
  function allowGroup(value, map){
    return globalThis.MisioFlixCatalogRules.groupMatches(value,map);
  }
  function makeFilterGroup(title, caption){
    const wrap=own('div','mf-home-choice-group');
    wrap.appendChild(own('strong','mf-home-choice-label',title));
    const choices=own('div','mf-home-choice-options');
    choices.setAttribute('role','group');
    choices.setAttribute('aria-label',title);
    wrap.appendChild(choices);
    if(caption) wrap.appendChild(own('span','mf-home-choice-hint',caption));
    return {wrap,choices};
  }
  function renderChoiceGroup(container, options, values, onChange){
    container.replaceChildren();
    for(const option of options){
      const mode=filterChoice(values,option.id);
      const button=own('button',`mf-home-choice ${mode===1?'mf-genre-on':mode===2?'mf-genre-no':''}`,
        `${mode===1?'✓ ':mode===2?'✕ ':''}${option.label}`);
      button.type='button';
      button.setAttribute('data-filter-id',option.id);
      button.setAttribute('data-filter-state',String(mode));
      button.setAttribute('aria-pressed',String(mode!==0));
      button.setAttribute('title','Klikaj: neutralny → wymagaj → wyklucz → neutralny');
      button.addEventListener('click',()=>{
        const next=(mode+1)%3;
        if(next)values.set(option.id,next);else values.delete(option.id);
        renderChoiceGroup(container,options,values,onChange);
        onChange(option.id,next);
      });
      container.appendChild(button);
    }
  }
  // Scope catalogs by the authenticated user's REAL available Jellyfin views.
  // This also supplies a trustworthy library GUID to each search result.
  async function loadScopedCatalog(state){
    return loadScopedCatalogForMode(state,false);
  }
  async function refreshScopedCatalog(state){
    return loadScopedCatalogForMode(state,true);
  }
  function scopedAnimeSearchSource(lib,item){
    // A library explicitly assigned by the administrator is authoritative.
    // A PL+ENG library is intentionally available in BOTH modes, even if a
    // particular item's flags contain only Polish audio.
    switch(lib.animeRole){
      case 'anime_pl': return 'lektor';
      case 'anime_eng': return 'original';
      case 'anime_both': return 'both';
    }
    // Legacy installations without saved roles: recognize ONLY the standard
    // library labels, not arbitrary titles, file paths or subtitle flags.
    const name=String(lib.name||'').toLowerCase().replace(/[\s_-]+/gu,'');
    if(/^anime(?:pl[+/]eng|eng[+/]pl)$/.test(name))return 'both';
    if(name==='animepl')return 'lektor';
    if(name==='animeeng')return 'original';
    // Unclassified library: use the existing language-flags index exposed on
    // catalog rows. No extra requests and no inference from subtitle presence.
    if(item.pl_audio===true)return 'lektor';
    if(item.pl_audio===false)return 'original';
    // A real one-sided server classification may still come from a legacy root.
    // Never trust an ambiguous "both" fallback as proof of a dual library.
    if(item.anime_source==='lektor'||item.anime_source==='original')return item.anime_source;
    return 'unknown'; // only the unfiltered view may show unknown items
  }
  async function loadScopedCatalogForMode(state,force){
    const libraries=state.scopedLibraries;
    if(!libraries.length)return {items:[],needsRefresh:false};
    const u=typeof unitedRuntime==='function'?unitedRuntime():null;
    const ready=u&&(u.store.ready()&&!u.dirty&&!force||await ensureUnited(u,force,false,force));
    const all=await Promise.all(libraries.map(async lib=>{
      let data;if(ready){data=u.views.catalog('search',lib.id);if(!data){throw Error('Niekompletny zakres wyszukiwania United');}}else data=await getCatalogForSearch(lib.id,force);
      // A scoped search reference carries only view-specific attributes. The
      // catalogue fields are shared via its immutable prototype, not copied.
      return data.items.map(item=>Object.assign(ready&&u.views.compatible(lib.id)?Object.create(item):{...item},{library_id:compactId(lib.id),library_name:lib.name,
        ...(state.kind==='anime'?{search_anime_source:scopedAnimeSearchSource(lib,item)}:{})}));
    }));
    return {items:all.flat(),needsRefresh:false};
  }
  // Common modal shell; each feature still owns its content and data lifecycle.
  function createListingShell(title,{label=title,dialogClass='',overlayClass=''}={}){
    const overlay=own('div','mf-home-search-overlay'+(overlayClass?' '+overlayClass:''));
    overlay.setAttribute('role','presentation');
    const dialog=own('section','mf-home-search-dialog'+(dialogClass?' '+dialogClass:''));
    dialog.setAttribute('role','dialog');dialog.setAttribute('aria-modal','true');dialog.setAttribute('aria-label',label);
    const header=own('div','mf-home-search-modal-header'),heading=own('h2','',title);
    const close=own('button','mf-home-button mf-home-search-close','✕ Zamknij');
    close.type='button';close.addEventListener('click',closeSearch);
    append(header,heading,close);
    const main=own('div','mf-home-search-modal-main');
    append(dialog,header,main);overlay.appendChild(dialog);
    overlay.addEventListener('click',e=>{if(e.target===overlay)closeSearch();});
    return {overlay,dialog,header,heading,close,main};
  }
  let retainedListing=null,listingReturnJob=0,listingRestoreFlight=null,listingPlayerSeason=null,listingPlaybackTimer=0;
  function listingPosition(scroller,entries){
    const y=scroller.scrollTop,edge=scroller.getBoundingClientRect().top+(scroller.clientTop||0);
    const list=Array.from(entries).filter(e=>e.node?.isConnected);
    const keys=list.map(e=>e.key||compactId(e.item.id));
    const i=list.findIndex(e=>e.node.getBoundingClientRect().bottom>edge);
    if(i<0)return {y,anchor:null,offset:0};
    const rect=list[i].node.getBoundingClientRect();
    return {y,anchor:window.MisioFlixUnitedViews.captureViewAnchor(keys,i,0),offset:edge-rect.top};
  }
  function listingRestoreDepth(saved,keys,minimum){
    const resolved=window.MisioFlixUnitedViews.resolveViewAnchor(saved?.virtualPosition?.anchor||saved?.position?.anchor,keys);
    // Keep existing feed depth; bound additional prefix work on a distant
    // rank move. Virtual listings can jump directly without this budget.
    return Math.min(keys.length,Math.max(minimum,saved?.depth||0,Math.min((saved?.depth||minimum)+300,(resolved?.index??-1)+minimum)));
  }
  function restoreListingPosition(scroller,entries,saved){
    if(!saved)return;
    const list=Array.from(entries),keys=list.map(e=>e.key||compactId(e.item.id));
    const resolved=window.MisioFlixUnitedViews.resolveViewAnchor(saved.anchor,keys);
    const node=resolved&&list[resolved.index]?.node;
    if(node?.isConnected){
      const edge=scroller.getBoundingClientRect().top+(scroller.clientTop||0),rect=node.getBoundingClientRect();
      scroller.scrollTop+=rect.top-edge+(resolved.key===saved.anchor?.neighbors?.[0]?.key?saved.offset:0);
    }else scroller.scrollTop=saved.y||0;
  }
  function listingReturnPosition(saved){
    const virtual=saved?.virtualPosition;
    return virtual?{anchor:virtual.anchor||saved.position?.anchor,offset:virtual.offset,y:saved.position?.y||0}:saved?.position;
  }
  function listingVirtualPosition(saved){
    if(saved?.virtualPosition)return saved.virtualPosition;
    const p=saved?.position,key=p?.anchor?.neighbors?.[0]?.key;
    return key?{id:key,offset:Math.max(0,p.offset||0),anchor:p.anchor}:null;
  }
  function closeListingForDetails(state,event){
    const link=event.target.closest?.('a[href^="#/details?"]');
    if(!link||event.defaultPrevented||event.button>0||event.ctrlKey||event.metaKey||event.shiftKey||event.altKey||link.target&&link.target!=='_self')return;
    const target=compactId(new URLSearchParams((link.getAttribute('href')||'').split('?')[1]||'').get('id'));
    const identity=registryIdentity(),origin=window.location.hash;
    if(state===activeSearch&&state.returnView&&identity&&validId(target)&&homeRouteFor(origin)){
      const view=state.returnView();
      if(view)retainedListing={identity,origin,target,phase:'leave',view};
    }
    closeSearch();
  }
  function rememberListingPlayback(target){
    const state=activeSearch,identity=registryIdentity(),origin=window.location.hash;
    if(!state?.returnView||!identity||!validId(target)||!homeRouteFor(origin))return;
    const view=state.returnView();if(!view)return;
    const ticket={identity,origin,target:compactId(target),phase:'leave',play:true,view};
    retainedListing=ticket;clearTimeout(listingPlaybackTimer);
    listingPlaybackTimer=setTimeout(()=>{if(retainedListing===ticket)retainedListing=null;},12000);
  }
  function relatedListingDetail(ticket,to){
    const target=compactId(new URLSearchParams((to||'').split('?')[1]||'').get('id'));
    if(!/^#\/details\?/i.test(to||'')||!validId(target))return false;
    const u=unitedRuntime();if(!u?.store.ready()||u.dirty)return false;
    const a=u.store.get(ticket.lastDetail||ticket.target),b=u.store.get(target);
    if(!a||!b)return false;
    const root=r=>r.type==='Series'?compactId(r.id):compactId(r.parent_series_id||r.facts?.parent_series_id||'');
    return !!root(a)&&root(a)===root(b);
  }
  function advanceListingReturn(from,to){
    if(!retainedListing)return;
    const proof={related:relatedListingDetail(retainedListing,to),playerSeason:listingPlayerSeason&&listingPlayerSeason.identity===registryIdentity()&&listingPlayerSeason.from===from&&listingPlayerSeason.to===to&&Date.now()-listingPlayerSeason.at<5000?listingPlayerSeason.id:null};
    listingPlayerSeason=null;clearTimeout(listingPlaybackTimer);
    retainedListing=window.MisioFlixUnitedViews?.listingReturnPhase(retainedListing,from,to,registryIdentity(),proof)||null;
    listingReturnJob++;
  }
  async function restoreListingOnHome(serial){
    const ticket=retainedListing;
    if(ticket?.phase!=='return'||ticket.identity!==registryIdentity()||ticket.origin!==window.location.hash||activeSearch||!isCurrent(serial)||!homeRoot?.isConnected)return;
    if(listingRestoreFlight===ticket)return;
    listingRestoreFlight=ticket;
    const job=++listingReturnJob,view=ticket.view;
    const current=()=>retainedListing===ticket&&job===listingReturnJob&&ticket.identity===registryIdentity()&&ticket.origin===window.location.hash&&!activeSearch&&isCurrent(serial)&&homeRoot?.isConnected;
    try{
      const u=unitedRuntime();if(!u||u.unsupported)return;
      if(!u.store.ready()||u.dirty)await ensureUnited(u);
      if(!current()||!u.store.ready()||u.dirty)return;
      if(view.kind==='anime'||view.kind==='media'){retainedListing=null;processedGenreLink=ticket.origin;openSearch(view.kind,'',view);return;}
      if(view.kind==='history'){retainedListing=null;openHistory(view);return;}
      if(view.kind==='watchlist'){retainedListing=null;openWatchlist(view);return;}
      if(view.kind==='pending-mal'){retainedListing=null;openPendingMal(view);return;}
      if(view.kind==='proposal'){
        if(!recommendationInitialized)await prepareRecommendations(serial);
        if(!current()||!u.store.ready()||u.dirty)return;
        const source=recommendationRows.get(view.sourceKey);
        if(!source)return;
        const eligible=new Set(source.matching.map(item=>compactId(item.id)));
        const ranked=authorizedProposalOrder({...source,mode:view.mode},source.matching);
        const ordered=ranked??(view.mode==='random'?source.randomPool.filter(item=>eligible.has(compactId(item.id))):view.mode==='latest'?source.base:source.mode===view.mode&&!source.needsLoad?source.ordered:null);
        if(!Array.isArray(ordered))return;
        retainedListing=null;openRecommendationListing({...source,mode:view.mode,ordered,needsLoad:false},view);return;
      }
      if(view.kind==='library'){
        const lib=librariesCache.find(l=>compactId(l.id)===view.libId);
        if(!lib||!u.views.compatible(view.libId))return;
        const sourceRow={lib,filtered:view.filters||null};
        const ordered=await currentLibraryListingOrder(sourceRow,view.mode);
        if(!current()||!u.store.ready()||u.dirty)return;
        retainedListing=null;openRecommendationListing({genre:libraryShelfTitle(lib),mode:view.mode,ordered,isLibrary:true,libId:lib.id,sourceRow},view);
      }
    }catch{/* Return hint never bypasses the normal authorized view path. */}
    finally{if(listingRestoreFlight===ticket)listingRestoreFlight=null;if(retainedListing===ticket&&job===listingReturnJob)retainedListing=null;}
  }
  function mountListing(state,focus){
    retainedListing=null;listingReturnJob++;
    activeSearch=state;searchModal=state.overlay;
    document.body.appendChild(state.overlay);
    document.body.classList.add('mf-home-search-open');
    window.dispatchEvent(new Event('misioflix-search-toggle'));
    focus?.focus();
  }
  function bindListingFeed(scroller,more,next,threshold=500,{observe=true}={}){
    let stopped=false;
    const available=()=>!stopped&&!more.hidden&&!more.disabled;
    const click=()=>{if(available())void next();};
    const auto=()=>{if(available()&&more.dataset?.mfFeedRetry!=='1')void next();};
    const listener=()=>{if(window.MisioFlixMarks.nearFeedEnd(scroller,threshold))auto();};
    more.addEventListener('click',click);
    scroller.addEventListener('scroll',listener,{passive:true});
    const observer=observe?window.MisioFlixMarks.observeFeed(more,auto,{root:scroller}):null;
    return {disconnect(){if(stopped)return;stopped=true;observer?.disconnect();scroller.removeEventListener('scroll',listener);more.removeEventListener('click',click);}};
  }
  function closeSearch(){
    closeCardInfo();
    if(!searchModal)return;
    if(retainedListing?.play&&retainedListing.phase==='leave'&&window.location.hash===retainedListing.origin){retainedListing=null;clearTimeout(listingPlaybackTimer);listingReturnJob++;}
    const opener=activeSearch?.opener;
    if(activeSearch?.watchCacheHandler){
      window.removeEventListener('misioflix-mal-cache-changed',activeSearch.watchCacheHandler);
      window.removeEventListener('misioflix-local-watch-changed',activeSearch.watchCacheHandler);
    }
    activeSearch?.cleanup?.();
    searchModal.remove();shareDiscardedPosters(searchModal);searchModal=null;activeSearch=null;
    document.body.classList.remove('mf-home-search-open');
    window.dispatchEvent(new Event('misioflix-search-toggle'));
    if(opener?.isConnected)opener.focus();
  }
  function catalogGenres(item,kind){
    const values=Array.isArray(item.genres)?item.genres:[];
    return kind==='anime'?values.filter(g=>ANIME_SET.has(g)):values;
  }
  // Index relationships by real Jellyfin GUIDs. Never merge two anime based
  // on their titles: different shows can share the same or similar names.
  function indexAnimeSeasons(state){
    const parents=new Map(state.pool.filter(item=>item.anime&&item.type==='Series'&&validId(item.id))
      .map(item=>[compactId(item.id),item]));
    const linked=new Map();
    for(const item of state.pool){
      if(!item.anime||item.type!=='Season'||!validId(item.parent_series_id))continue;
      const key=compactId(item.parent_series_id);
      if(!parents.has(key))continue; // only link parents allowed in the catalog
      if(!linked.has(key))linked.set(key,[]);
      linked.get(key).push(item);
    }
    state.seasonsBySeries=linked;
  }
  function titleMatches(item,term){
    return [item.title,...(Array.isArray(item.search_titles)?item.search_titles:[])]
      .some(value=>normalized(value).includes(term));
  }
  function relatedSeasons(item,state){
    return item.type==='Series'&&item.anime
      ? (state.seasonsBySeries?.get(compactId(item.id))||[])
      : [];
  }
  function termsForFilter(item,state){
    const ownGenres=catalogGenres(item,state.kind);
    if(state.kind!=='anime'||item.type!=='Series')return new Set(ownGenres.map(normalized));
    // In the aggregated result, a genre found in a linked NFO season counts
    // as a genre of the overall series. Counts and filtering use the same set.
    const all=[...ownGenres];
    relatedSeasons(item,state).forEach(season=>all.push(...catalogGenres(season,'anime')));
    return new Set(all.map(normalized));
  }
  function searchTile(item,state){
    const result=toHomeCardItem(item);
    const q=normalized(state.input?.value);
    if(q&&!normalized(item.title).includes(q)){
      const alt=(Array.isArray(item.search_titles)?item.search_titles:[])
        .find(title=>normalized(title).includes(q)&&normalized(title)!==normalized(item.title));
      // A parent anime is searchable ONLY by its own tvshow.nfo titles.
      // Season / OVA / Special names are not aliases of the parent series.
      if(alt)result.matchedAlias=alt;
    }
    // A Season/Special is ONE Jellyfin season, not a series with N seasons.
    // ChildCount/RecursiveItemCount on Season describe episode totals. Only
    // series may display the orange seasons paw; seasons retain the blue
    // episode paw (and their independent MAL rating overlay).
    if(state.kind==='anime'&&item.type==='Season'){
      result.seasons=null;
      return result;
    }
    if(state.kind!=='anime'||item.type!=='Series')return result;
    const children=relatedSeasons(item,state);
    // Prefer authoritative totals from the parent Series. Derive counts only
    // when complete enough, and never pass a single season off as the total.
    if(!result.seasons&&children.length)result.seasons=children.length;
    if(!result.episodes&&children.length&&children.every(s=>Number(s.episode_count)>0)){
      result.episodes=children.reduce((total,s)=>total+Number(s.episode_count),0);
    }
    return result;
  }
  function searchByType(item,state){
    const value=item.type;
    const kind=value==='Series'?'series':value==='Movie'?'movies':value==='Season'?'seasons':'';
    if(!kind)return false;
    // Checking "Pokaż osobne sezony / Specials" switches anime search to
    // season-only results instead of adding each season *on top of* the series.
    // Explicit positive type choices still allow intentionally combining types.
    const seasonOnly=state.kind==='anime'&&Boolean(state.includeSeasons?.checked);
    if(state.typeStates){
      const explicitlyIncluded=[...state.typeStates.values()].some(mode=>mode===1);
      if(!explicitlyIncluded&&seasonOnly&&kind!=='seasons')return false;
      if(!allowGroup(kind,state.typeStates))return false;
      return kind!=='seasons'||seasonOnly;
    }
    if(state.type?.value==='series')return value==='Series';
    if(state.type?.value==='movies')return value==='Movie';
    if(state.type?.value==='seasons')return value==='Season'&&seasonOnly;
    return seasonOnly?kind==='seasons':kind!=='seasons';
  }
  // 179: search uses the same authenticated per-user history as the frames.
  // Native Jellyfin is the fallback; MAL and its archive are merged server-side.
  function watchClassification(item,state){
    const row=state.watchSnapshot?.get(compactId(item.id));
    return globalThis.MisioFlixCatalogRules.searchWatchClassification(row?.watchStatus);
  }
  function watchMinimum(value){
    const n=Number(value);
    return Number.isFinite(n)?Math.min(2147483647,Math.max(2,Math.floor(n))):2;
  }
  function watchModeMatches(item,state){
    if(!state.watchMode)return true;
    const row=state.watchSnapshot?.get(compactId(item.id));
    if(state.watchMode===3)return Number.isSafeInteger(row?.count)&&row.count>=watchMinimum(state.watchMin);
    const status=watchClassification(item,state);
    return status!=='unknown' && (state.watchMode===1?status==='watched':status==='unwatched');
  }
  function drawWatchFilter(state){
    if(!state.watchChoices)return;
    if(!state.watchSelect){
      const select=own('select','mf-home-search-select mf-home-watch-select');
      select.setAttribute('aria-label','Stan oglądania');
      for(const [value,label] of [[0,'Wszystkie'],[1,'Obejrzane'],[2,'Nieobejrzane'],[3,'Obejrzane wielokrotnie']])
        select.appendChild(optionNode(String(value),label));
      const minLabel=own('label','mf-home-watch-min');
      const min=own('input','mf-home-search-select mf-home-watch-min-input');
      min.type='number';min.min='2';min.max='2147483647';min.step='1';
      min.setAttribute('aria-label','Minimalna liczba pełnych obejrzeń');
      append(minLabel,own('span','','Minimum'),min,own('span','','razy'));
      select.addEventListener('change',()=>{
        state.watchMode=Number(select.value)||0;drawWatchFilter(state);paintSearchResults(state);
      });
      min.addEventListener('change',()=>{
        state.watchMin=watchMinimum(min.value);min.value=String(state.watchMin);paintSearchResults(state);
      });
      state.watchSelect=select;state.watchMinLabel=minLabel;state.watchMinInput=min;
      state.watchChoices.replaceChildren(select,minLabel);
    }
    state.watchSelect.value=String(state.watchMode||0);
    state.watchMinInput.value=String(watchMinimum(state.watchMin));
    state.watchMinLabel.hidden=state.watchMode!==3;
  }
  function resetWatchStatusSnapshot(state){
    state.watchSnapshot=new Map();state.watchLoaded=new Set();state.watchError=false;
    state.watchLoading=false;state.watchSnapshotScope='';state.watchSnapshotToken='';state.watchProgress='';++state.watchRequestId;
  }
  async function loadWatchStatusSnapshot(state){
    if(state.watchLoading||state.watchError||state!==activeSearch||!state.overlay.isConnected)return;
    // Load the complete authorized title/season pool once. Filter switches,
    // typing and changing the threshold use this snapshot, not another request.
    const ids=[...new Set(state.pool.filter(item=>item.type!=='Season'||state.includeSeasons?.checked).map(item=>compactId(item.id)).filter(validId))]
      .filter(id=>!state.watchLoaded.has(id));
    if(!ids.length)return;
    const job=++state.watchRequestId, token=currentToken(), scope=catalogScope();
    const alive=()=>state===activeSearch&&state.overlay.isConnected&&job===state.watchRequestId&&
      token===owner&&token===currentToken()&&scope===catalogScope();
    if(!alive())return;
    state.watchSnapshotScope=scope;state.watchSnapshotToken=token;
    const united=typeof unitedRuntime==='function'?unitedRuntime():null;
    if(united?.store.ready()&&!united.dirty&&state.scopedLibraries?.every(lib=>united.views.compatible(lib.id))){
      for(const id of ids){const row=united.store.get(id)?.localWatch;if(row)state.watchSnapshot.set(id,row);state.watchLoaded.add(id);}
      state.watchProgress='';return;
    }
    state.watchLoading=true;state.watchProgress=`0/${ids.length}`;
    try{
      // Summary reads are local-only; MAL archive/cache is already merged on the server.
      for(let offset=0;offset<ids.length;offset+=80){
        if(!alive())return;
        const batch=ids.slice(offset,offset+80),allowed=new Set(batch);
        const data=await request('/local-watch?includeNative=true&summaryOnly=true&ids='+encodeURIComponent(batch.join(',')),'GET',undefined,60000);
        if(!alive())return;
        if(!Array.isArray(data))throw Error('Nieprawidłowa historia oglądania');
        for(const row of data){
          const id=compactId(row?.id);
          if(allowed.has(id))state.watchSnapshot.set(id,row);
        }
        // Missing rows are unknown/unauthorized, never silently "unwatched".
        for(const id of batch)state.watchLoaded.add(id);
        state.watchProgress=`${Math.min(offset+batch.length,ids.length)}/${ids.length}`;
        if(state.watchMode)paintSearchResults(state,true);
        else globalThis.window?.MisioFlixPaintSearchHistory?.();
      }
    }catch(_error){if(alive())state.watchError=true;}
    finally{
      if(alive()){state.watchLoading=false;if(state.watchMode)paintSearchResults(state,true);else {globalThis.window?.MisioFlixPaintSearchHistory?.();void loadWatchStatusSnapshot(state);}}
    }
  }
  function watchSearchSource(state){
    if(!state.watchMode)return '';
    if(state.watchLoading)return ' · odczyt historii oglądania '+(state.watchProgress||'');
    if(state.watchError)return ' · niepełne dane historii – użyj „Odśwież dane”';
    return ' · wg historii MisioFlixa (Jellyfin / MAL)';
  }
  function searchYear(value){
    const text=String(value??'').trim();
    return /^\d{1,4}$/.test(text)&&Number(text)>0?Number(text):null;
  }
  function matchesSearchDates(item,state){
    const from=searchYear(state.yearFrom?.value),to=searchYear(state.yearTo?.value);
    const year=searchYear(item.year)??(state.kind==='anime'?searchYear(item.air_year):null);
    if((from!==null||to!==null)&&(year===null||(from!==null&&year<from)||(to!==null&&year>to)))return false;
    if(state.kind!=='anime')return true;
    const airYear=searchYear(state.airYear?.value),season=state.airSeason?.value||'';
    // A series uses its own premiere; individual seasons use their own NFO.
    const actualAirYear=searchYear(item.air_year)??year;
    return (airYear===null||actualAirYear===airYear)&&(!season||item.air_season===season);
  }
  function fitsSearch(item,state,withText=true,withWatch=true){
    if(state.unmatchedGenre)return false;
    // Library role is set once by administrator. PL+ENG is visible in both
    // audio modes; library selection remains an independent filter by GUID.
    if(state.kind==='anime'){
      const mode=state.lektor?.value||'lektor';
      const source=item.search_anime_source??(item.anime_source||'lektor');
      if(mode!=='all' && source!=='both' && source!==mode)return false;
    }
    if(state.libraryStates && !allowGroup(compactId(item.library_id),state.libraryStates))return false;
    if(!searchByType(item,state))return false;
    if(!matchesSearchDates(item,state))return false;
    if(withWatch&&!watchModeMatches(item,state))return false;
    const terms=termsForFilter(item,state);
    if(!globalThis.MisioFlixCatalogRules.genreChoicesMatch(terms,state.genreStates))return false;
    const q=normalized(state.input.value);
    if(withText&&q){
      // For the parent Series: its own title and alternatives from tvshow.nfo.
      // For a selected Season: its own title and alternatives from season.nfo.
      // No implicit search over the titles of related Seasons / Specials.
      return titleMatches(item,q);
    }
    return true;
  }
  function closeWhenNavigate(state){
    state.grid.addEventListener('click',event=>{
      closeListingForDetails(state,event);
    });
  }
  // Key includes the library in scoped search: the same title can legitimately
  // appear in two authorized libraries. Never keep a detached or stale node.
  function reconcileListingCards(grid,previous,items,render,change=null){
    const before=new Map(),duplicates=new Set(),counts=new Map();
    for(const entry of previous||[]){
      if(before.has(entry.key))duplicates.add(entry.key);
      before.set(entry.key,entry);
    }
    for(const entry of items)counts.set(entry.key,(counts.get(entry.key)||0)+1);
    const next=items.map(entry=>{
      const old=before.get(entry.key);
      const reuse=change&&!change.headerChanged&&!change.ids?.has(compactId(entry.item.id))&&
        old&&old.node?.parentNode===grid&&!duplicates.has(entry.key)&&counts.get(entry.key)===1&&
        (old.item===entry.item||JSON.stringify(old.item)===JSON.stringify(entry.item));
      return {...entry,node:reuse?old.node:render(entry.item)};
    });
    if(!change||change.headerChanged){grid.replaceChildren(...next.map(entry=>entry.node));return next;}
    const keep=new Set(next.map(entry=>entry.node));
    for(const child of Array.from(grid.children))if(!keep.has(child))child.remove();
    next.forEach((entry,index)=>{
      const current=grid.children[index];
      if(current!==entry.node)grid.insertBefore(entry.node,current||null);
    });
    return next;
  }
  function searchListingEntry(item,state){
    return {key:compactId(item.library_id||'')+':'+compactId(item.id),item:searchTile(item,state)};
  }
  function paintSearchResults(state,preserveShown=false,change=null){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('home.paintSearchResults');try{
    if(state.advanced)syncAdvancedSearch(state);
    if(state.watchSnapshot)void loadWatchStatusSnapshot(state);
    state.matches=state.pool.filter(item=>fitsSearch(item,state));
    if(state.genreButtons)refreshGenreCounts(state);
    const saved=state.savedReturn;
    const keys=saved?state.matches.map(item=>compactId(item.library_id||'')+':'+compactId(item.id)):null;
    state.shown=saved?listingRestoreDepth(saved,keys,30):Math.min(preserveShown?Math.max(30,state.shown):30,state.matches.length);
    const entries=state.matches.slice(0,state.shown).map(item=>searchListingEntry(item,state));
    state.resultEntries=reconcileListingCards(state.grid,state.resultEntries,entries,makeCard,change);
    if(!state.matches.length)state.grid.appendChild(own('p','mf-home-empty',state.watchMode&&state.watchLoading?'Odczyt historii oglądania…':state.watchMode&&state.watchError?'Nie udało się odczytać pełnej historii. Odśwież dane.':'Brak wyników dla wybranych warunków.'));
    state.feed.hidden=state.shown>=state.matches.length;
    state.feed.textContent='Przewiń niżej, aby wczytać kolejne wyniki…';
    const source=watchSearchSource(state);
    state.status.textContent=`Wyniki: ${state.matches.length} · pokazano ${state.shown} · lista źródłowa: ${state.pool.length}${source}`;
    suggestSearch(state);
    globalThis.window?.MisioFlixPaintSearchHistory?.();
    if(saved&&!state.watchLoading){state.savedReturn=null;restoreListingPosition(state.scroller,state.resultEntries,saved.position);}
    queueSearchAutoLoad(state);
  }finally{mfPerfEnd243?.();}}
  function queueSearchAutoLoad(state){
    if(!state||state.loadQueued||state.feed.hidden||state.shown>=state.matches.length)return;
    if(typeof requestAnimationFrame!=='function')return;
    state.loadQueued=true;
    requestAnimationFrame(()=>{
      state.loadQueued=false;
      if(state!==activeSearch||!state.overlay.isConnected||state.feed.hidden)return;
      const scroller=state.scroller;
      if(window.MisioFlixMarks.nearFeedEnd(scroller,650)){
        appendMoreResults(state);
      }
    });
  }
  function appendMoreResults(state){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('home.appendMoreResults');try{
    const more=state.matches.slice(state.shown,state.shown+30);
    state.resultEntries??=[];
    more.forEach(item=>{const entry=searchListingEntry(item,state);entry.node=makeCard(entry.item);state.grid.appendChild(entry.node);state.resultEntries.push(entry);});
    state.shown+=more.length;
    state.feed.hidden=state.shown>=state.matches.length;
    state.feed.textContent='Przewiń niżej, aby wczytać kolejne wyniki…';
    const source=watchSearchSource(state);
    state.status.textContent=`Wyniki: ${state.matches.length} · pokazano ${state.shown} · lista źródłowa: ${state.pool.length}${source}`;
    queueSearchAutoLoad(state);
  }finally{mfPerfEnd243?.();}}
  // The server reads <tag>Typ: ...</tag> from each season.nfo. A Jellyfin
  // Season is a container, NOT necessarily an anime TV season or a Special.
  function animeSeasonFormat(item){
    const label=String(item.kind||'').trim();
    return label||'Sezon (brak typu w NFO)';
  }
  function episodeCountLabel(count){
    const n=Number(count);
    if(!Number.isFinite(n)||n<0)return '';
    const whole=Math.floor(n);
    const tail=whole%10;
    const teen=whole%100;
    const noun=whole===1?'odcinek':(tail>=2&&tail<=4&&(teen<12||teen>14))?'odcinki':'odcinków';
    return `${short(whole)} ${noun}`;
  }
  function suggestSearch(state){
    const q=normalized(state.input.value);
    const discarded=[...state.suggestions.children];state.suggestions.replaceChildren();for(const node of discarded)shareDiscardedPosters(node);
    if(q.length<2){state.suggestions.hidden=true;return;}
    const titles=state.matches.filter(item=>titleMatches(item,q)).slice(0,18);
    for(const item of titles){
      const tile=searchTile(item,state);
      const link=own('a','mf-home-suggestion');
      link.href=nativeDetails(item.id,item.serverId);
      link.setAttribute('aria-label',`Otwórz w Jellyfin: ${item.title}`);
      const cover=own('span','mf-home-suggestion-cover');
      if(tile.hasPrimary)mountPrimaryPoster(cover,tile,{className:'',speculate:false});
      const content=own('span','mf-home-suggestion-content');
      content.appendChild(own('span','mf-home-suggestion-title',item.title||'Bez tytułu'));
      const facts=own('span','mf-home-suggestion-facts');
      const year=item.year?String(item.year):'';
      const counts=[];
      if(year)counts.push(year);
      if(item.type==='Series'){
        if(tile.seasons!=null && Number(tile.seasons)>0)counts.push(`${short(tile.seasons)} sezonów`);
        if(tile.episodes!=null && Number(tile.episodes)>0)counts.push(`${short(tile.episodes)} odcinków`);
      }
      if(item.type==='Season'){
        // Order is from the individual season.nfo, including OVA/ONA/Specials.
        const number=Number(item.season_number??item.seasonNumber);
        if(Number.isSafeInteger(number)&&number>0)
          counts.push(`Season ${String(number).padStart(2,'0')}`);
        counts.push(animeSeasonFormat(item));
        // The episode count is scoped to this Jellyfin Season, never the parent.
        if(tile.episodes!=null){
          const episodeText=episodeCountLabel(tile.episodes);
          if(episodeText)counts.push(episodeText);
        }
      }
      if(item.type==='Movie')counts.push('Film');
      facts.textContent=counts.join(' · ');
      content.appendChild(facts);
      if(state.kind==='anime'&&item.type==='Series'&&!normalized(item.title).includes(q)){
        const alias=(Array.isArray(item.search_titles)?item.search_titles:[])
          .find(value=>normalized(value).includes(q)&&normalized(value)!==normalized(item.title));
        if(alias)content.appendChild(own('span','mf-home-suggestion-match',`Alternatywny tytuł: ${alias}`));
      }
      append(link,cover,content);
      link.addEventListener('click',event=>closeListingForDetails(state,event));
      state.suggestions.appendChild(link);
    }
    state.suggestions.hidden=!titles.length;
  }
  function updateGenreSummary(state){
    const chosen=[];
    for(const [term,mode] of state.genreStates){
      if(!mode)continue;
      chosen.push(`${mode===1?'✓':'✕'} ${state.genreNames.get(term)||state.unavailableGenres?.get(term)||term}${state.unavailableGenres?.has(term)?' (brak w katalogu)':''}`);
    }
    state.summary.textContent=chosen.length?'Wybrane filtry: '+chosen.join(' · '):'Brak aktywnych filtrów gatunkowych';
    state.toggle.textContent=(state.genresExpanded?'Ukryj':'Pokaż')+` gatunki (${state.genreNames.size})`;
    state.toggle.setAttribute('aria-expanded',String(state.genresExpanded));
    state.genres.hidden=!state.genresExpanded;
    if(state.genresHead)state.genresHead.hidden=!state.genresExpanded;
    state.summary.hidden=!state.genresExpanded&&!chosen.length;
    state.help.hidden=!state.genresExpanded;
  }
  function paintGenreButton(state,term,button){
    const mode=state.genreStates.get(term)||0;
    const count=state.genreCounts.get(term)||0;
    const name=state.genreNames.get(term)||term;
    const label=`${mode===1?'✓ ':mode===2?'✕ ':''}${name} (${count})`;
    if(button.textContent!==label)button.textContent=label;
    button.classList.toggle('mf-genre-on',mode===1);
    button.classList.toggle('mf-genre-no',mode===2);
    button.setAttribute('aria-pressed',String(mode!==0));
    button.title=(mode===2?'Liczba wyników bez tego gatunku, po zastosowaniu wszystkich filtrów.':
      'Liczba wyników z tym gatunkiem, po zastosowaniu wszystkich filtrów.')+
      ' Kliknij: neutralny → wymagaj → wyklucz → neutralny';
  }
  function refreshGenreCounts(state){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('home.refreshGenreCounts');try{
    state.genreCounts=globalThis.MisioFlixCatalogRules.genreCountsForMatches(
      state.matches,item=>termsForFilter(item,state),state.genreStates,state.genreNames.keys());
    for(const [term,button] of state.genreButtons)paintGenreButton(state,term,button);
    updateGenreSummary(state);
  }finally{mfPerfEnd243?.();}}
  function drawGenreButtons(state){
    state.genres.replaceChildren();
    state.genreButtons=new Map();
    for(const [term] of state.genreNames){
      const button=own('button','mf-home-genre-filter');
      button.type='button';
      paintGenreButton(state,term,button);
      button.addEventListener('click',()=>{
        const mode=state.genreStates.get(term)||0;
        state.genreStates.set(term,(mode+1)%3);
        paintSearchResults(state);
      });
      state.genreButtons.set(term,button);
      state.genres.appendChild(button);
    }
    updateGenreSummary(state);
  }
  function initializeGenres(state,data){
    const counts=new Map(), display=new Map();
    // Non-anime vocabulary comes EXCLUSIVELY from actual Jellyfin genres of
    // non-anime Movie/Series entries, never the 52-genre anime allowlist.
    // Keep a stable vocabulary from the scoped catalogue, including separate
    // anime seasons. Dynamic counts use only the currently matching result types.
    const countPool=state.pool.filter(item=>item.type==='Series'||item.type==='Movie'||state.kind==='anime'&&item.type==='Season');
    for(const item of countPool){
      const used=termsForFilter(item,state);
      for(const key of used){
        counts.set(key,(counts.get(key)||0)+1);
        const name=catalogGenres(item,state.kind).find(g=>normalized(g)===key) ||
          relatedSeasons(item,state).flatMap(s=>catalogGenres(s,state.kind)).find(g=>normalized(g)===key);
        if(!display.has(key))display.set(key,name || key);
      }
    }
    // Anime: EXACT fixed allowlist of 52 canonical genre names from KumaSearch.
    // Media: ONLY genres that appear in Jellyfin metadata of non-anime items.
    const names=state.kind==='anime'
      ? ANIME_GENRES.filter(g=>counts.has(normalized(g))).sort((a,b)=>a.localeCompare(b,'pl'))
      : [...display.values()].sort((a,b)=>a.localeCompare(b,'pl'));
    state.genreNames=new Map(names.map(name=>[normalized(name),name]));
    state.genreCounts=new Map();
    state.genreStates=new Map();
    state.unavailableGenres=new Map();
    // Clicking a genre on a Jellyfin detail page opens the correct catalog
    // with its positive (green) AND filter already selected.
    if(state.initialGenre) {
      const key=normalized(state.initialGenre);
      if(state.genreNames.has(key))state.genreStates.set(key,1);
      else state.unmatchedGenre=state.initialGenre;
    }
    drawGenreButtons(state);
  }
  function createDateFilters(kind){
    const wrap=own('div','mf-home-search-date-filters');
    const field=(label,group)=>{
      const container=own('label','mf-home-search-date-field');
      const select=own('select','mf-home-search-select');
      select.setAttribute('aria-label',label);
      select.appendChild(optionNode('','Dowolny'));
      append(container,own('span','',label),select);group.appendChild(container);
      return select;
    };
    const years=own('div','mf-home-search-date-group');
    const yearFrom=field('Od',years),yearTo=field('Do',years);
    yearFrom.setAttribute('aria-label','Rok od');yearTo.setAttribute('aria-label','Rok do');
    append(wrap,own('div','mf-home-search-date-title',kind==='anime'?'Rok emisji':'Rok produkcji'),years);
    let airYear=null,airSeason=null;
    if(kind==='anime'){
      const group=own('div','mf-home-search-date-group');
      airYear=field('Rok',group);airSeason=field('Sezon',group);
      airYear.setAttribute('aria-label','Rok sezonu emisji');airSeason.setAttribute('aria-label','Pora roku emisji');
      for(const [value,name] of [['winter','Zima'],['spring','Wiosna'],['summer','Lato'],['autumn','Jesień']])airSeason.appendChild(optionNode(value,name));
      append(wrap,own('div','mf-home-search-date-title','Sezon emisji'),group);
    }
    return {wrap,yearFrom,yearTo,airYear,airSeason};
  }
  function refreshDateChoices(state){
    const years=new Set(),airYears=new Set();
    for(const item of state.pool){
      const year=searchYear(item.year)??(state.kind==='anime'?searchYear(item.air_year):null);
      if(year!==null)years.add(year);
      const air=searchYear(item.air_year)??year;
      if(air!==null)airYears.add(air);
    }
    for(const [select,values] of [[state.yearFrom,years],[state.yearTo,years],[state.airYear,airYears]]){
      if(!select)continue;
      const previous=searchYear(select.value);
      const options=new Set(values);if(previous!==null)options.add(previous);
      select.replaceChildren(optionNode('','Dowolny'),...[...options].sort((a,b)=>b-a).map(y=>optionNode(String(y),String(y))));
      select.value=previous===null?'':String(previous);
    }
  }
  function syncAdvancedSearch(state){
    state.advanced.hidden=!state.advancedExpanded;
    const count=[state.yearFrom,state.yearTo,state.airYear,state.airSeason].filter(s=>s?.value).length+
      [...state.libraryStates.values(),...state.typeStates.values()].filter(Boolean).length+
      Number(Boolean(state.watchMode))+Number(Boolean(state.includeSeasons.checked))+Number(state.kind==='anime'&&state.lektor.value!=='lektor');
    state.advancedToggle.textContent=(state.advancedExpanded?'Ukryj':'Pokaż')+' zaawansowane'+(count?' ('+count+')':'');
    state.advancedToggle.setAttribute('aria-expanded',String(state.advancedExpanded));
  }
  function createSearchModal(kind){
    const {overlay,dialog,header,close,main}=createListingShell(kind==='anime'?'Wyszukiwarka anime':'Wyszukiwarka filmów i seriali',{dialogClass:kind==='media'?'mf-local-media-search':''});
    const tool=own('div','mf-home-search-toolbar');
    const searchWrap=own('div','mf-home-search-input-wrap');
    const input=own('input','mf-home-search-input');
    input.type='search';input.autocomplete='off';
    input.placeholder=kind==='anime'?'Tytuł anime lub jego alternatywna nazwa (tvshow.nfo)…':'Szukaj filmów i seriali…';
    input.setAttribute('aria-label','Wyszukaj tytuł');
    const suggestions=own('div','mf-home-suggestions');suggestions.hidden=true;
    append(searchWrap,input,suggestions);
    const scopedLibraries=librariesCache.filter(lib=>kind==='anime'?lib.category==='anime':['movies','series','mixed'].includes(lib.category));
    const libraryChoices=makeFilterGroup('Biblioteki', 'Zielony: uwzględnij · czerwony: wyklucz · ponownie: obojętne');
    const libraryOptions=scopedLibraries.map(lib=>({id:compactId(lib.id),label:lib.name}));
    const typeChoices=makeFilterGroup('Typy produkcji', 'Możesz zaznaczyć kilka typów jednocześnie');
    const watchChoice=makeFilterGroup('Stan oglądania','Obejrzenie w bieżącej rundzie lub historyczna liczba ukończeń');
    if(watchChoice)watchChoice.wrap.classList.add('mf-home-choice-watched');
    const typeOptions=[{id:'series',label:'Serie'},{id:'movies',label:'Filmy'}];
    if(kind==='anime')typeOptions.push({id:'seasons',label:'Sezony / OVA / ONA / Specials'});
    const seasonLabel=own('label','mf-home-search-seasons');
    const includeSeasons=own('input','');includeSeasons.type='checkbox';
    const syncSearchPlaceholder=()=>{
      if(kind==='anime')input.placeholder=includeSeasons.checked
        ? 'Tytuł sezonu, OVA, ONA lub Speciala (season.nfo)…'
        : 'Tytuł anime lub jego alternatywna nazwa (tvshow.nfo)…';
    };
    seasonLabel.append(includeSeasons,document.createTextNode(' Pokaż osobno sezony/speciale/itd.'));
    seasonLabel.title='Sezony serii TV, OVA, ONA i Specials — typ z season.nfo';
    if(kind!=='anime')seasonLabel.hidden=true;
    const reset=own('button','mf-home-button','Wyczyść filtry');reset.type='button';
    const refresh=own('button','mf-home-button','Odśwież dane');refresh.type='button';
    // Independently filter PL / ENG / all anime libraries. A mixed PL+ENG
    // library participates in both modes, without duplicating title entries.
    const lektorLabel=own('label','mf-home-search-lektor');
    lektorLabel.appendChild(document.createTextNode('Język anime '));
    const lektor=own('select','mf-home-search-select');
    for(const [value,text] of [['lektor','Polski (lektor)'],['original','Bez lektora (ENG)'],['all','Wszystkie (PL + ENG)']]){
      const option=own('option','',text);option.value=value;lektor.appendChild(option);
    }
    lektor.value='lektor';lektorLabel.appendChild(lektor);
    lektorLabel.title='Anime PL i Anime PL+ENG: polskie · Anime ENG i Anime PL+ENG: bez lektora';
    if(kind!=='anime')lektorLabel.hidden=true;
    const advanced=own('div','mf-home-search-advanced');advanced.hidden=true;
    const advancedToolbar=own('div','mf-home-search-advanced-toolbar');
    append(advancedToolbar,seasonLabel,lektorLabel);
    const advancedToggle=own('button','mf-home-button','Pokaż zaawansowane');advancedToggle.type='button';advancedToggle.setAttribute('aria-expanded','false');
    const dates=createDateFilters(kind);
    const toggles=own('div','mf-home-search-toggles');
    tool.append(searchWrap);
    const choicesWrap=own('div','mf-home-choice-groups');
    append(choicesWrap,libraryChoices.wrap,typeChoices.wrap);
    if(watchChoice)choicesWrap.appendChild(watchChoice.wrap);
    const genresHead=own('div','mf-home-genres-head');
    const genresTitle=own('h3','',kind==='anime'?'Gatunki anime':'Gatunki filmów i seriali');
    const toggle=own('button','mf-home-button','Ukryj gatunki');toggle.type='button';
    toggle.setAttribute('aria-expanded','true');
    append(genresHead,genresTitle);
    append(toggles,advancedToggle,toggle,reset,refresh);
    append(advanced,advancedToolbar,choicesWrap,dates.wrap);
    const summary=own('p','mf-home-search-summary','Brak aktywnych filtrów gatunkowych');
    const help=own('p','mf-home-search-help','1× zielony = wymagaj · 2× czerwony = wyklucz · 3× neutralny = wyłącz. Gatunki łączą się przez AND. Liczby uwzględniają wszystkie filtry: neutralny/zielony – z gatunkiem, czerwony – bez niego.');
    const genres=own('div','mf-home-genre-filters');
    const status=own('p','mf-home-search-status','Ładowanie katalogu…');
    status.setAttribute('role','status');
    const grid=nativeItemsContainer('mf-home-search-grid'+(kind==='media'?' mf-local-media-grid':''));
    const feed=own('div','mf-home-search-feed','Przewiń niżej, aby wczytać kolejne wyniki…');
    feed.hidden=true;feed.setAttribute('role','status');
    main.append(tool,toggles,advanced,genresHead,summary,help,genres,status,grid,feed);
    
    const state={kind, overlay, input, suggestions, includeSeasons, lektor, reset, refresh,
      advanced,advancedToggle,advancedExpanded:false,genresHead,yearFrom:dates.yearFrom,yearTo:dates.yearTo,airYear:dates.airYear,airSeason:dates.airSeason,
      scopedLibraries, libraryOptions, typeOptions, libraryChoices, typeChoices,
      libraryStates:new Map(), typeStates:new Map(),watchChoices:watchChoice?.choices||null,
      watchMode:0,watchMin:2,watchSnapshot:new Map(),watchLoaded:new Set(),watchLoading:false,watchRequestId:0,watchError:false,watchSnapshotScope:'',watchSnapshotToken:'',watchProgress:'',
      genres,genreStates:new Map(),genreNames:new Map(),genreCounts:new Map(),genresExpanded:true,
      toggle,summary,help,status,grid,feed,scroller:main,loadQueued:false,
      pool:[],matches:[],shown:0,requestId:0};
    renderChoiceGroup(libraryChoices.choices,libraryOptions,state.libraryStates,()=>paintSearchResults(state));
    drawWatchFilter(state);
    renderChoiceGroup(typeChoices.choices,typeOptions,state.typeStates,(selected,mode)=>{
      if(selected==='seasons'&&mode===1)includeSeasons.checked=true;
      syncSearchPlaceholder();paintSearchResults(state);
    });
    advancedToggle.addEventListener('click',()=>{state.advancedExpanded=!state.advancedExpanded;syncAdvancedSearch(state);});
    for(const select of [state.yearFrom,state.yearTo,state.airYear,state.airSeason])if(select)select.addEventListener('change',()=>paintSearchResults(state));
    syncAdvancedSearch(state);updateGenreSummary(state);
    toggle.addEventListener('click',()=>{state.genresExpanded=!state.genresExpanded;updateGenreSummary(state);});
    if(kind==='anime')lektor.addEventListener('change',()=>paintSearchResults(state));
    includeSeasons.addEventListener('change',()=>{
      syncSearchPlaceholder();
      // A manually selected seasons-only type is meaningless while unchecked.
      if(!includeSeasons.checked&&state.typeStates.get('seasons')===1){
        state.typeStates.delete('seasons');
        renderChoiceGroup(typeChoices.choices,typeOptions,state.typeStates,
          (selected,mode)=>{
            if(selected==='seasons'&&mode===1)includeSeasons.checked=true;
            syncSearchPlaceholder();paintSearchResults(state);
          });
      }
      paintSearchResults(state);
    });
    let debounce;
    input.addEventListener('input',()=>{
      window.clearTimeout(debounce);
      debounce=window.setTimeout(()=>paintSearchResults(state),220);
    });
    input.addEventListener('keydown',e=>{if(e.key==='Enter')state.suggestions.hidden=true;});
    dialog.addEventListener('click',e=>{if(!searchWrap.contains(e.target))suggestions.hidden=true;});
    reset.addEventListener('click',()=>{
      input.value='';includeSeasons.checked=false;lektor.value='lektor';
      syncSearchPlaceholder();
      state.libraryStates.clear();state.typeStates.clear();state.genreStates.clear();state.unavailableGenres?.clear();
      for(const select of [state.yearFrom,state.yearTo,state.airYear,state.airSeason])if(select)select.value='';
      state.watchMode=0;state.watchMin=2;drawWatchFilter(state);
      state.unmatchedGenre='';state.initialGenre='';
      renderChoiceGroup(libraryChoices.choices,libraryOptions,state.libraryStates,()=>paintSearchResults(state));
      renderChoiceGroup(typeChoices.choices,typeOptions,state.typeStates,()=>paintSearchResults(state));
      drawGenreButtons(state);paintSearchResults(state);
      input.focus();
    });
    // The modal main element is the scroll owner, not window or the underlying Jellyfin page.
    main.addEventListener('scroll',()=>queueSearchAutoLoad(state),{passive:true});
    refresh.addEventListener('click',()=>{
      // Explicit refresh bypasses all snapshots, including IndexedDB.
      resetWatchStatusSnapshot(state);
      loadSearch(state,true);
    });
    state.watchCacheHandler=event=>{
      if(state!==activeSearch)return;
      // Decoration/cache events do not invalidate the entire search snapshot.
      // Only a known changed title updates its own row. Manual refresh remains available.
      const rows=event?.detail?.rows;
      if(!Array.isArray(rows)||state.watchSnapshotToken!==currentToken()||state.watchSnapshotScope!==catalogScope())return;
      let changed=false;
      for(const row of rows){
        const id=compactId(row?.id),old=state.watchSnapshot.get(id);
        if(!state.watchLoaded.has(id)||!old||!['Movie','Series','Season'].includes(row.type))continue;
        if(!['watched','unwatched','started'].includes(row.watchStatus))continue;
        if(old.watchStatus!==row.watchStatus||old.count!==row.count||old.round!==row.round||old.malPending!==row.malPending||old.malStatus!==row.malStatus){state.watchSnapshot.set(id,row);changed=true;}
      }
      if(changed){if(state.watchMode)paintSearchResults(state,true);else globalThis.window?.MisioFlixPaintSearchHistory?.();}
    };
    if(kind==='anime')window.addEventListener('misioflix-mal-cache-changed',state.watchCacheHandler);
    window.addEventListener('misioflix-local-watch-changed',state.watchCacheHandler);
    closeWhenNavigate(state);
    return state;
  }
  function captureSearchReturn(state){
    return {kind:state.kind,query:state.input.value,includeSeasons:state.includeSeasons.checked,lektor:state.lektor.value,
      dates:Object.fromEntries(['yearFrom','yearTo','airYear','airSeason'].map(k=>[k,state[k]?.value||''])),
      libraries:[...state.libraryStates],types:[...state.typeStates],genres:[...state.genreStates],
      genreNames:[...state.genreNames,...(state.unavailableGenres||[])],unmatched:state.unmatchedGenre,
      watchMode:state.watchMode,watchMin:state.watchMin,advanced:state.advancedExpanded,expanded:state.genresExpanded,
      depth:state.shown,position:listingPosition(state.scroller,state.resultEntries||[])};
  }
  function applySearchReturn(state,saved){
    state.input.value=saved.query;state.includeSeasons.checked=!!saved.includeSeasons;state.lektor.value=saved.lektor;
    for(const k of ['yearFrom','yearTo','airYear','airSeason'])if(state[k]){
      const value=saved.dates?.[k]||'',control=state[k];
      if(value&&![...control.options].some(o=>o.value===value))control.appendChild(optionNode(value,value));
      control.value=value;
    }
    state.libraryStates=new Map(saved.libraries);state.typeStates=new Map(saved.types);
    state.watchMode=saved.watchMode;state.watchMin=saved.watchMin;state.advancedExpanded=!!saved.advanced;state.genresExpanded=!!saved.expanded;
    // Keep a selected library even when it disappeared; a positive choice
    // must not silently broaden to other libraries. No access is granted.
    const options=state.libraryOptions.slice();
    for(const [id,mode] of state.libraryStates)if(mode&&!options.some(o=>o.id===id))options.push({id,label:'Biblioteka niedostępna'});
    state.libraryOptions=options;
    renderChoiceGroup(state.libraryChoices.choices,options,state.libraryStates,()=>paintSearchResults(state));
    renderChoiceGroup(state.typeChoices.choices,state.typeOptions,state.typeStates,(selected,mode)=>{if(selected==='seasons'&&mode===1)state.includeSeasons.checked=true;paintSearchResults(state);});
    drawWatchFilter(state);syncAdvancedSearch(state);
  }
  function displaySearchCatalog(state,data,preserveFilters=false,change=null){
    const saved=state.savedReturn;
    const previous=saved?new Map(saved.genres):preserveFilters?new Map(state.genreStates):null;
    const previousNames=saved?new Map(saved.genreNames):preserveFilters?new Map([...(state.unavailableGenres||[]),...state.genreNames]):null;
    const previousCount=preserveFilters?state.shown:0;
    const previousScroll=preserveFilters?state.scroller.scrollTop:0;
    state.pool=sortCatalog(data.items.filter(x=>globalThis.MisioFlixCatalogRules.searchCatalogIncludes(x,state.kind)));
    indexAnimeSeasons(state);
    refreshDateChoices(state);
    state.unmatchedGenre='';
    initializeGenres(state,data);
    if(previous){
      for(const [genre,mode] of previous){
        if(!mode)continue;
        // Preserve the active filter, but never advertise a missing genre
        // as available in this catalogue. Reset still clears these filters.
        if(!state.genreNames.has(genre)){
          (state.unavailableGenres??=new Map()).set(genre,previousNames.get(genre)||genre);
        }
        state.genreStates.set(genre,mode);
      }
      drawGenreButtons(state);
    }
    if(saved)state.unmatchedGenre=saved.unmatched||'';
    paintSearchResults(state,!!change&&preserveFilters,change);
    if(preserveFilters&&!saved){
      while(state.shown<previousCount && state.shown<state.matches.length)appendMoreResults(state);
      state.scroller.scrollTop=previousScroll;
    }
    if(state.unmatchedGenre)state.status.textContent='Nie znaleziono gatunku „'+state.unmatchedGenre+'” w tej wyszukiwarce.';
  }
  async function loadSearch(state,force=false,preserve=false,change=null){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('home.loadSearch');try{
    const job=++state.requestId;
    if(change){
      const pending=state.pendingSearchChange;
      state.pendingSearchChange={ids:new Set([...(pending?.ids||[]),...(change.ids||[])]),headerChanged:!!(pending?.headerChanged||change.headerChanged)};
    }
    const committedChange=force?null:state.pendingSearchChange||null;
    state.applyUnitedGeneration=(ids,headerChanged)=>{
      if(state!==activeSearch||!state.overlay.isConnected)return;
      // Supersede an in-flight catalog read instead of losing the committed
      // generation while the refresh button is disabled. A superseded response
      // must not paint or clear the newer request's busy state.
      resetWatchStatusSnapshot(state);
      return loadSearch(state,false,true,{ids,headerChanged});
    };
    state.status.textContent=force?'Odświeżanie katalogu z Jellyfina…':'Odczytywanie katalogu — bez przeładowania strony Jellyfin…';
    state.refresh.disabled=true;
    try{
      const data=await (force?refreshScopedCatalog(state):loadScopedCatalog(state));
      if(state!==activeSearch || !state.overlay.isConnected || job!==state.requestId)return;
      // Manual refresh is an update of the same results: keep genre choices,
      // already shown cards and the modal scroll position, just like the
      // automatic stale-cache refresh below.
      displaySearchCatalog(state,data,(force||preserve) && state.pool.length>0,committedChange);
      if(job===state.requestId)state.pendingSearchChange=null;
      if(data.needsRefresh){
        // Display cached results first, then silently replace with current data.
        // Do not reset any user's typed query, type, library or genre filters.
        void refreshScopedCatalog(state).then(updated=>{
          if(state!==activeSearch || !state.overlay.isConnected || job!==state.requestId)return;
          displaySearchCatalog(state,updated,true);
        }).catch(()=>{
          if(state===activeSearch && state.overlay.isConnected && job===state.requestId)
            state.status.textContent='Katalog z pamięci. Odświeżanie nie powiodło się; użyj „Odśwież dane”.';
        });
      }
    }catch(error){
      if(state===activeSearch && state.overlay.isConnected && job===state.requestId){
        state.status.textContent='Nie udało się odczytać katalogu. Użyj „Odśwież dane”.';
        if(!state.pool.length)state.grid.replaceChildren();
      }
    }finally{if(job===state.requestId)state.refresh.disabled=false;}
  }finally{mfPerfEnd243?.();}}
  function openSearch(kind,initialGenre='',saved=null){
    if(!homeRoot?.isConnected)return;
    closeSearch();
    const opener=document.activeElement;
    const state=createSearchModal(kind);
    state.opener=opener;state.initialGenre=initialGenre;state.unmatchedGenre='';
    state.returnView=()=>captureSearchReturn(state);
    state.savedReturn=saved;
    if(saved)applySearchReturn(state,saved);
    mountListing(state,saved?null:state.input);
    void loadSearch(state);
  }
  function linkedGenreRequest(){
    if(!homeRoute())return null;
    try {
      const query=new URLSearchParams((window.location.hash||'').split('?')[1]||'');
      const kind=query.get('mfSearch');
      const genre=(query.get('mfGenre')||'').trim();
      if((kind==='anime'||kind==='media')&&genre&&genre.length<=100)return {kind,genre};
    } catch {}
    return null;
  }
  function maybeOpenLinkedGenre(){
    const selected=linkedGenreRequest();
    if(!selected){processedGenreLink='';return;}
    if(retainedListing?.phase==='return'&&retainedListing.origin===window.location.hash)return;
    if(!homeRoot?.isConnected || !librariesCache.length)return;
    const signature=window.location.hash;
    if(processedGenreLink===signature)return;
    processedGenreLink=signature;
    openSearch(selected.kind,selected.genre);
  }
  function installShortcutEditor(section,box){
    const api=window.ApiClient||window.ConnectionManager?.getApiClient?.();
    const server=typeof api?.serverId==='function'?api.serverId():api?.serverId;
    const uid=currentUserId(), storageKey=server&&uid?'mf-shortcuts-v1:'+server+':'+uid:null;
    let saved={order:[],hidden:[],second:[]};
    try{const x=storageKey&&JSON.parse(localStorage.getItem(storageKey));if(Array.isArray(x?.order)&&Array.isArray(x?.hidden))saved=x;}catch{}
    if(!Array.isArray(saved.second))saved.second=[];
    let editing=false,drag=null,suppress=false,second=null;
    const edit=own('button','mf-home-menu-edit','☰');edit.type='button';edit.title='Edytuj menu';edit.setAttribute('aria-label','Edytuj menu');edit.setAttribute('aria-pressed','false');section.appendChild(edit);
    const legendKey='floating-legend';
    const legendChoice=own('button','mf-home-folder-button mf-menu-legend-choice','📜 Legenda');legendChoice.type='button';section.appendChild(legendChoice);
    legendChoice.addEventListener('click',()=>{if(!editing)return;saved.hidden=saved.hidden.includes(legendKey)?saved.hidden.filter(x=>x!==legendKey):[...saved.hidden,legendKey];apply();});
    const key=node=>node.classList.contains('mf-home-mal-button')?'mal':node.tagName==='A'? 'link:'+node.getAttribute('href'): 'button:'+node.textContent;
    const buttons=()=>Array.from(box.querySelectorAll('.mf-home-folder-button'));
    const level=node=>saved.second.includes(key(node))?2:1;
    const defaults=node=>node.classList.contains('mf-home-search-launch')?1:node.classList.contains('mf-home-mal-button')?2:node.classList.contains('mf-home-history-launch')?3:node.classList.contains('mf-home-watchlist-launch')?4:node.classList.contains('mf-home-pending-mal-launch')?5:node.classList.contains('mf-home-viewing-stats-launch')?6:node.classList.contains('mf-home-appearance-launch')?7:0;
    function ordered(){return buttons().sort((a,b)=>{const ia=saved.order.indexOf(key(a)),ib=saved.order.indexOf(key(b));return (ia<0?10000+defaults(a):ia)-(ib<0?10000+defaults(b):ib);});}
    function apply(){
      const legendHidden=saved.hidden.includes(legendKey);legendChoice.hidden=!editing;legendChoice.classList.toggle('mf-menu-hidden',!editing);legendChoice.classList.toggle('mf-menu-hidden-choice',legendHidden&&editing);legendChoice.setAttribute('aria-pressed',String(!legendHidden));legendChoice.title=legendHidden?'Pokaż legendę':'Ukryj legendę';
      const list=ordered();
      const firstVisible=list.some(node=>level(node)===1&&!saved.hidden.includes(key(node)));
      const needSecond=editing||list.some(node=>level(node)===2&&!saved.hidden.includes(key(node)));
      if(second&&!box.contains(second))second=null;
      if(needSecond&&!second){second=own('div','mf-menu-second-level');second.setAttribute('aria-label','Poziom 2 menu');box.appendChild(second);}
      if(second)second.classList.toggle('mf-menu-level-divider',editing||firstVisible);
      for(const [i,node] of list.entries()){
        const parent=second&&needSecond&&level(node)===2?second:box;
        if(node.parentNode!==parent)parent.appendChild(node);
        const order=String(i+1);if(node.style.order!==order)node.style.order=order;
        const hidden=saved.hidden.includes(key(node));node.classList.toggle('mf-menu-hidden-choice',hidden&&editing);node.classList.toggle('mf-menu-hidden',hidden&&!editing);
      }
      if(second&&!needSecond){second.remove();second=null;}
    }
    function persist(){try{if(storageKey)localStorage.setItem(storageKey,JSON.stringify(saved));}catch{}}
    edit.addEventListener('click',()=>{editing=!editing;section.classList.toggle('mf-menu-editing',editing);edit.setAttribute('aria-pressed',String(editing));edit.title=editing?'Zakończ edycję menu':'Edytuj menu';if(!editing){persist();window.MisioFlixSyncFloatingLegend?.();if(saved.hidden.includes(legendKey))window.MisioFlixCloseLegend?.();}apply();});
    const target=e=>e.target.closest?.('.mf-home-folder-button');
    box.addEventListener('click',e=>{if(!editing)return;const node=target(e);if(!node)return;e.preventDefault();e.stopImmediatePropagation();if(suppress){suppress=false;return;}const id=key(node);saved.hidden=saved.hidden.includes(id)?saved.hidden.filter(x=>x!==id):[...saved.hidden,id];apply();},true);
    box.addEventListener('dragstart',e=>{if(editing)e.preventDefault();});
    box.addEventListener('pointerdown',e=>{if(!editing||e.button!==0)return;const node=target(e);if(!node)return;suppress=false;drag={node,id:e.pointerId,x:e.clientX,y:e.clientY,moved:false,lastHit:null};});
    box.addEventListener('pointermove',e=>{
      if(!drag||drag.id!==e.pointerId)return;if(!drag.moved&&Math.hypot(e.clientX-drag.x,e.clientY-drag.y)<7)return;if(!drag.moved){drag.moved=true;box.setPointerCapture?.(e.pointerId);}
      const raw=document.elementFromPoint(e.clientX,e.clientY);if(!raw||!box.contains(raw))return;
      const hit=raw.closest('.mf-home-folder-button');
      const destination=second&&second.contains(raw)?2:1;
      if(hit===drag.node||((hit||raw)===drag.lastHit&&level(drag.node)===destination))return;
      const list=ordered(),from=list.indexOf(drag.node);if(from<0)return;
      const id=key(drag.node),oldLevel=level(drag.node);let to=hit?list.indexOf(hit):-1;
      if(hit&&to<0)return;
      if(!hit&&oldLevel===destination)return;
      drag.lastHit=hit||raw;
      saved.second=saved.second.filter(x=>x!==id);if(destination===2)saved.second.push(id);
      list.splice(from,1);
      if(to<0){const last=list.map(level).lastIndexOf(destination);to=last<0?list.length:last+1;}
      else if(oldLevel!==destination&&from<to)to--;
      list.splice(to,0,drag.node);
      const live=list.map(key);saved.order=[...live,...saved.order.filter(x=>!live.includes(x))];apply();
    });
    function finish(e){if(!drag||drag.id!==e.pointerId)return;suppress=drag.moved;drag=null;}
    box.addEventListener('pointerup',finish);box.addEventListener('pointercancel',finish);box.addEventListener('lostpointercapture',e=>{if(e.target===box)finish(e);});
    new MutationObserver(records=>{const end=globalThis.window?.MisioFlixDiagnosticSession?.observerStart?.('home.MutationObserver.5',records);try{apply();}finally{end?.();}}).observe(box,{childList:true,subtree:true});apply();
  }
  function discoverySection(){
    const section=own('nav','mf-home-discovery');
    section.setAttribute('aria-label','Biblioteki i wyszukiwarki MisioFlix');
    const folderButtons=own('div','mf-home-folder-buttons');
    // The logo is the FIRST item in the SAME wrapping row as library buttons.
    // It occupies only its own flex row, never a permanent left-side column.
    const logo=own('a','mf-home-logo');logo.href='#/home';logo.setAttribute('aria-label','Strona główna MisioFlixa');
    const image=own('img','');image.src='/MisioFlix/assets/logo.png';image.alt='MisioFlix';logo.appendChild(image);
    folderButtons.appendChild(logo);
    folderButtons.appendChild(own('p','mf-home-search-helper','Ładowanie bibliotek…'));
    section.appendChild(folderButtons);
    installShortcutEditor(section,folderButtons);
    return {section,folderButtons,logo};
  }
  // Jellyfin's /Users/{userId}/Views can temporarily return both labels of a
  // renamed view (e.g. AnimeENG and Anime ENG). Home buttons, search library
  // choices and shelves all read librariesCache, so coalesce cosmetic rename
  // aliases *once* at that boundary, without mutating Jellyfin or persisted
  // search data. Never merge exact-name views with different IDs: those may be
  // intentionally separate libraries. Never merge different categories.
  function coalesceRenamedLibraryViews(libraries){
    if(!Array.isArray(libraries))return [];
    const answer=[];
    const seenIds=new Map();
    const renameGroups=new Map();
    const keyFor=lib=>String(lib.name||'').replace(/\s+/gu,'').toLocaleLowerCase('pl-PL');
    const prettyScore=lib=>(String(lib.name||'').match(/\s+/gu)||[]).length;
    for(const lib of libraries){
      if(!lib||!validId(lib.id))continue;
      const id=compactId(lib.id);
      const currentIndex=seenIds.get(id);
      if(currentIndex!==undefined){
        // Same physical Jellyfin view; prefer its newer, more readable label.
        if(prettyScore(lib)>=prettyScore(answer[currentIndex]))answer[currentIndex]=lib;
        continue;
      }
      const category=String(lib.category||'');
      const normalized=keyFor(lib);
      const key=category+':'+normalized;
      const matches=renameGroups.get(key)||[];
      const matchIndex=matches.find(index=>
        String(answer[index].name||'').toLocaleLowerCase('pl-PL')!==String(lib.name||'').toLocaleLowerCase('pl-PL') &&
        (prettyScore(answer[index])>0 || prettyScore(lib)>0));
      if(matchIndex!==undefined){
        // One label has word spaces and the other does not. Prefer the spaced
        // label as the current human-readable name, with its own live ID/URL.
        if(prettyScore(lib)>prettyScore(answer[matchIndex])){
          seenIds.delete(compactId(answer[matchIndex].id));
          answer[matchIndex]=lib;
          seenIds.set(id,matchIndex);
        }
        continue;
      }
      const next=answer.length;
      answer.push(lib);seenIds.set(id,next);
      matches.push(next);renameGroups.set(key,matches);
    }
    return answer;
  }
  // Local calendar days, not rolling 24-hour windows (also DST-safe).
  function historyDateGroup(value,now=new Date()){
    const date=new Date(value);
    const day=d=>Date.UTC(d.getFullYear(),d.getMonth(),d.getDate())/86400000;
    const age=day(now)-day(date);
    if(age<=0)return {key:'today',label:'Dzisiaj'};
    if(age===1)return {key:'yesterday',label:'Wczoraj'};
    if(age<7)return {key:'week',label:'Ostatnie 7 dni'};
    const month=date.toLocaleDateString('pl-PL',{month:'long',year:'numeric'});
    return {key:`${date.getFullYear()}-${date.getMonth()+1}`,label:month.charAt(0).toUpperCase()+month.slice(1)};
  }
  function historyMatches(row,filter){
    return globalThis.MisioFlixCatalogRules.matchesMediaKind(row,filter,{requireKnownNonAnime:true});
  }
  // Reconcile date groups and cards as separate keyed structures. A calendar
  // boundary can move an unchanged card to a different group without rebuilding it.
  function reconcileHistoryGroups(host,groups,previous,targets,createGroup,render,change){
    const next=new Map(),wantedGroups=new Map();
    const equal=(a,b)=>a===b||JSON.stringify(a)===JSON.stringify(b);
    for(const target of targets){
      const key=compactId(target.item.id);if(next.has(key))continue;
      let group=wantedGroups.get(target.date.key);
      if(!group){
        group=groups.get(target.date.key)||createGroup(target.date);
        wantedGroups.set(target.date.key,group);
      }
      const old=previous.get(key);
      const reuse=old&&old.node?.parentNode&&!change.headerChanged&&!change.ids.has(key)&&equal(old.item,target.item)&&equal(old.history,target.history);
      const node=reuse?old.node:render(target.item);
      next.set(key,{...target,node});
    }
    const keep=new Set([...next.values()].map(x=>x.node));
    for(const old of previous.values())if(!keep.has(old.node))old.node.remove();
    const positions=new Map();
    for(const entry of next.values()){
      const grid=wantedGroups.get(entry.date.key),i=positions.get(grid)||0;
      if(grid.children[i]!==entry.node)grid.insertBefore(entry.node,grid.children[i]||null);
      positions.set(grid,i+1);
    }
    for(const [key,grid] of groups)if(!wantedGroups.has(key))grid.parentNode?.remove();
    let i=0;for(const grid of wantedGroups.values()){
      const section=grid.parentNode;if(host.children[i]!==section)host.insertBefore(section,host.children[i]||null);i++;
    }
    groups.clear();for(const [key,grid] of wantedGroups)groups.set(key,grid);
    return next;
  }
  function openHistory(saved=null){
    if(!homeRoot?.isConnected)return;
    closeSearch();
    const serial=epoch,opener=document.activeElement;
    const {overlay,dialog,header,close,main:scroller}=createListingShell('Historia oglądania',{dialogClass:'mf-home-recommendation-dialog mf-home-history-dialog'});
    const summary=own('p','mf-home-search-summary','Ostatnio oglądane · faktyczne odtwarzanie');
    const refresh=own('button','mf-home-button','Odśwież historię');refresh.type='button';
    const tools=own('div','mf-home-history-tools'),filters=own('div','mf-home-history-filters');filters.setAttribute('role','group');filters.setAttribute('aria-label','Rodzaj produkcji');
    const groupsHost=own('div','mf-home-history-groups');
    const status=own('p','mf-home-search-status','Odczyt historii oglądania…');status.setAttribute('role','status');
    const more=own('button','mf-home-button','Wczytaj kolejne');more.type='button';more.hidden=true;
    append(tools,filters,refresh);append(scroller,summary,tools,groupsHost,status,more);
    const state={kind:'history',opener,overlay,cleanup:null};
    let allRows=[],ordered=[],offset=0,loading=false,indexLoading=false,observer=null,ready=false,job=0,indexJob=0,filter=saved?.filter||'all',rendered=0,groupNow=new Date(),historyEntries=new Map();
    state.returnView=()=>({kind:'history',filter,depth:offset,position:listingPosition(scroller,historyEntries.values())});
    const groups=new Map(),buttons=new Map();
    const alive=()=>activeSearch===state&&searchModal===overlay&&isCurrent(serial)&&overlay.isConnected;
    for(const [key,label] of [['all','Wszystkie'],['anime','Anime'],['movie','Filmy'],['series','Seriale']]){
      const button=own('button','mf-home-button',label);button.type='button';button.setAttribute('aria-pressed',String(key===filter));
      button.classList.toggle('mf-home-view-active',key===filter);buttons.set(key,button);filters.appendChild(button);
      button.addEventListener('click',()=>{if(!alive()||filter===key)return;saved=null;filter=key;for(const [k,b] of buttons){b.setAttribute('aria-pressed',String(k===filter));b.classList.toggle('mf-home-view-active',k===filter);}if(ready)applyFilter();});
    }
    function createHistoryGroup(date){
      const section=own('section','mf-home-history-group'),grid=nativeItemsContainer('mf-home-search-grid mf-home-recommendation-grid');
      append(section,own('h3','mf-home-history-group-title',date.label),grid);groupsHost.appendChild(section);return grid;
    }
    function renderHistoryEntry(item){const card=historyCard(item,true);card.classList.add('mf-home-genre-card');card.querySelector('.mf-home-card-desc')?.remove();return card;}
    function appendHistoryItem(item,entry){
      if(!entry||historyEntries.has(compactId(item.id)))return;
      const date=historyDateGroup(entry.lastPlayed,groupNow);
      let grid=groups.get(date.key);if(!grid){grid=createHistoryGroup(date);groups.set(date.key,grid);}
      const node=renderHistoryEntry(item);grid.appendChild(node);
      historyEntries.set(compactId(item.id),{item,history:entry,date,node});rendered++;
    }
    async function next(){
      if(!alive()||loading||!ready||offset>=ordered.length)return;
      const work=job;loading=true;more.disabled=true;delete more.dataset.mfFeedRetry;status.textContent='Wczytywanie kolejnych pozycji…';
      try{
        const page=await historyCardPage(ordered,offset,24);
        if(!alive()||work!==job)return;
        const entries=new Map(ordered.slice(offset,page.nextStartIndex).map(row=>[compactId(row.id),row]));
        offset=page.nextStartIndex;
        for(const item of page.items)appendHistoryItem(item,entries.get(compactId(item.id)));
        globalThis.window?.MisioFlixPaintSearchHistory?.();
        more.hidden=!page.hasMore;more.textContent='Wczytaj kolejne';
        status.textContent='Wyświetlono '+rendered+' z '+ordered.length+' pozycji'+(page.hasMore?'':' · koniec listy');
      }catch{if(alive()&&work===job){status.textContent='Nie udało się pobrać kart.';more.hidden=false;more.textContent='Spróbuj ponownie';more.dataset.mfFeedRetry='1';}}
      finally{if(work===job){loading=false;more.disabled=false;}}
    }
    function resetGroups(){job++;loading=false;offset=0;rendered=0;groups.clear();historyEntries.clear();groupsHost.replaceChildren();more.hidden=true;more.disabled=false;delete more.dataset.mfFeedRetry;}
    function applyFilter(){
      resetGroups();ordered=allRows.filter(row=>historyMatches(row,filter));groupNow=new Date();
      summary.textContent='Ostatnio oglądane · '+ordered.length+' produkcji';
      scroller.scrollTop=0;
      if(!ordered.length){status.textContent=filter==='all'?'Brak historii oglądania.':'Brak produkcji w tej kategorii.';saved=null;return;}
      const u=typeof unitedRuntime==='function'?unitedRuntime():null;
      if(saved&&u?.store.ready()&&!u.dirty){
        offset=listingRestoreDepth(saved,ordered.map(r=>compactId(r.id)),24);
        for(const entry of ordered.slice(0,offset)){const item=u.views.card(entry.id);if(item)appendHistoryItem(item,entry);}
        more.hidden=offset>=ordered.length;status.textContent='Wyświetlono '+rendered+' z '+ordered.length+' pozycji';
        restoreListingPosition(scroller,historyEntries.values(),saved.position);saved=null;
        globalThis.window?.MisioFlixPaintSearchHistory?.();return;
      }
      saved=null;void next();
    }
    async function initialize(force=false){
      if(indexLoading||!alive())return;
      resetGroups();const work=++indexJob;indexLoading=true;refresh.disabled=true;ready=false;
      status.textContent='Odczyt historii oglądania…';
      try{
        if(force){const u=typeof unitedRuntime==='function'?unitedRuntime():null;if(u&&!u.unsupported)await ensureUnited(u,true,false,true);}
        const result=await loadHistoryIndex(force);if(!alive()||work!==indexJob)return;
        allRows=result;ready=true;applyFilter();
      }catch{if(alive()&&work===indexJob)status.textContent='Nie udało się odczytać historii. Użyj przycisku Odśwież historię.';}
      finally{if(work===indexJob){indexLoading=false;refresh.disabled=false;}}
    }
    state.applyUnitedGeneration=(ids=new Set(),headerChanged=false)=>{
      const u=unitedRuntime();if(!alive()||!u?.store.ready()||u.dirty)return;
      const shown=offset,position=scroller.scrollTop,result=readUnitedHistoryIndex();if(!Array.isArray(result))return;
      // Supersede both the initial index read and any in-flight page.
      indexJob++;job++;indexLoading=false;loading=false;ready=true;refresh.disabled=false;more.disabled=false;delete more.dataset.mfFeedRetry;
      allRows=result;ordered=allRows.filter(row=>historyMatches(row,filter));groupNow=new Date();
      summary.textContent='Ostatnio oglądane · '+ordered.length+' produkcji';
      offset=saved?listingRestoreDepth(saved,ordered.map(r=>compactId(r.id)),24):Math.min(shown||24,ordered.length);
      const targets=[];for(const row of ordered.slice(0,offset)){const item=u.views.card(row.id);if(item)targets.push({item,history:row,date:historyDateGroup(row.lastPlayed,groupNow)});}
      historyEntries=reconcileHistoryGroups(groupsHost,groups,historyEntries,targets,createHistoryGroup,renderHistoryEntry,{ids,headerChanged});
      rendered=historyEntries.size;
      more.hidden=offset>=ordered.length;more.textContent='Wczytaj kolejne';status.textContent='Wyświetlono '+rendered+' z '+ordered.length+' pozycji';
      if(saved){restoreListingPosition(scroller,historyEntries.values(),saved.position);saved=null;}else scroller.scrollTop=position;
      globalThis.window?.MisioFlixPaintSearchHistory?.();
    };
    refresh.addEventListener('click',()=>void initialize(true));
    groupsHost.addEventListener('click',e=>closeListingForDetails(state,e));
    mountListing(state,close);
    observer=bindListingFeed(scroller,more,next);
    state.cleanup=()=>observer?.disconnect();
    void initialize();
  }
  // Positive local history, verified cached MAL entries, no full catalogue scans.
  let pendingMalCountTimer=0,pendingMalCountRun=0;
  function schedulePendingMalCount(){
    window.clearTimeout(pendingMalCountTimer);
    pendingMalCountTimer=window.setTimeout(async()=>{
      const button=discoveryRefs?.folderButtons?.querySelector('.mf-home-pending-mal-launch');
      if(!button?.isConnected||!isCurrent(epoch))return;
      const serial=epoch,uid=currentUserId(),run=++pendingMalCountRun;
      try{
        const data=await request('/home/pending-mal?countOnly=true','GET',undefined,60000);
        if(!isCurrent(serial)||run!==pendingMalCountRun||uid!==currentUserId()||!button.isConnected)return;
        updatePendingMalBadge(data);
      }catch{if(isCurrent(serial)&&button.isConnected)button.removeAttribute('data-mf-pending-count');}
    },500);
  }
  function updatePendingMalBadge(report){
    const button=discoveryRefs?.folderButtons?.querySelector('.mf-home-pending-mal-launch');if(!button)return;
    if(report?.connected&&Number.isSafeInteger(report.count)){
      button.dataset.mfPendingCount=String(report.count);button.setAttribute('aria-label',`Aktualizuj MAL-a (${report.count})`);
      button.title=report.unknown?`Niezweryfikowane dane MAL: ${report.unknown}`:'Pozycje wymagające aktualizacji';
    }else{button.removeAttribute('data-mf-pending-count');button.setAttribute('aria-label','Aktualizuj MAL-a');}
  }
  function openPendingMal(saved=null){
    if(!homeRoot?.isConnected)return;
    closeSearch();
    const serial=epoch,token=currentToken(),uid=currentUserId(),opener=document.activeElement;
    const {overlay,dialog,header,heading,close,main}=createListingShell('Aktualizuj MAL-a',{dialogClass:'mf-home-recommendation-dialog mf-viewing-dialog'});
    const actions=own('div','mf-viewing-stats-actions'),refresh=own('button','mf-home-button','Odśwież');refresh.type='button';append(actions,refresh);
    header.replaceChildren(heading,actions,close);
    const status=own('p','mf-home-search-status');status.setAttribute('role','status');
    const list=own('div','mf-pending-mal-list');
    const more=own('button','mf-home-button','Wczytaj kolejne');more.type='button';more.hidden=true;
    append(main,own('p','mf-home-search-helper','Porównanie lokalnego postępu z ostatnimi dostępnymi danymi MAL. Brak danych nie jest rozbieżnością. Nic nie jest zapisywane automatycznie.'),status,list,more);
    
    const state={kind:'pending-mal',opener,overlay,reload:()=>reload()};let matches=[],shown=0,job=0,unknown=0,entries=[];
    state.returnView=()=>({kind:'pending-mal',depth:shown,position:listingPosition(main,entries)});
    const alive=()=>activeSearch===state&&isCurrent(serial)&&token===currentToken()&&uid===currentUserId()&&overlay.isConnected;
    function next(limit=24){
      if(!alive())return;
      for(const item of matches.slice(shown,shown+limit)){
        const card=own('article','mf-pending-mal-row');
        append(card,own('h3','',item.title),own('p','mf-pending-mal-reason',(item.reasons||[]).join(' · ')));
        const l=item.local,r=item.remote,compare=own('div','mf-pending-mal-compare');
        const statusText=l.state==='watched'?'Obejrzane':l.state==='started'?(l.count>0?'Ponowne oglądanie':'Oglądane'):'Nierozpoczęte';
        const remoteStatus=({completed:'Obejrzane',watching:'Oglądane',on_hold:'Wstrzymane',dropped:'Porzucone',plan_to_watch:'Do obejrzenia',not_in_list:'Nie dodano do MAL'})[r.status]||'Nieznany';
        const local=own('div','mf-pending-mal-data'),remote=own('div','mf-pending-mal-data');
        append(local,own('strong','','MisioFlix'),own('span','',statusText),own('span','',`Odcinki: ${l.watched}/${l.total}`),own('span','',`Pełne obejrzenia: ${l.count}`));
        append(remote,own('strong','','MyAnimeList'),own('span','',remoteStatus+(r.rewatching?' · Rewatch':'')),own('span','',`Odcinki: ${r.episodes??'Brak danych'}`),own('span','',`Pełne obejrzenia: ${r.count ?? 'Brak danych'}`));
        append(compare,local,remote);card.appendChild(compare);
        const actions=own('div','mf-pending-mal-actions');
        const details=set(own('a','mf-home-button','Szczegóły'),'href','#/details?id='+encodeURIComponent(compactId(item.scopeId)));
        details.addEventListener('click',event=>closeListingForDetails(state,event));
        const edit=own('button','mf-home-button','Edytuj MAL');edit.type='button';const editor=own('div','mf-pending-mal-editor');editor.hidden=true;
        edit.addEventListener('click',()=>{
          if(!alive())return;
          if(!editor.hidden){editor.hidden=true;edit.textContent='Edytuj MAL';return;}
          editor.hidden=false;edit.textContent='Zwiń edytor';
          if(editor.children.length)return;
          if(typeof window.MisioFlixMountPopupMal!=='function'){editor.textContent='Edytor MAL niedostępny.';return;}
          void window.MisioFlixMountPopupMal(editor,{id:compactId(item.id),type:item.type},()=>alive()&&card.isConnected,{editorOpen:true,onSaved:()=>void reload()}).catch(()=>{if(alive())editor.textContent='Nie można otworzyć edytora.';});
        });
        append(actions,details,edit);append(card,actions,editor);list.appendChild(card);entries.push({key:compactId(item.id)+':'+compactId(item.scopeId),node:card});
      }
      shown=Math.min(shown+limit,matches.length);more.hidden=shown>=matches.length;
      status.textContent=(matches.length?`Do aktualizacji: ${matches.length} · pokazano ${shown}`:'Brak potwierdzonych rozbieżności.')+(unknown?` · Brak aktualnych danych MAL: ${unknown}`:'');
    }
    async function reload(){
      if(!alive())return;const run=++job;refresh.disabled=true;more.hidden=true;
      const hint=saved||(entries.length?state.returnView():null);
      list.replaceChildren();shown=0;matches=[];entries=[];status.textContent='Sprawdzanie lokalnego postępu…';
      try{
        const report=await request('/home/pending-mal','GET',undefined,60000);if(!alive()||run!==job)return;
        updatePendingMalBadge(report);
        if(!report?.connected){status.textContent='Połącz konto MyAnimeList.';return;}
        if(!Array.isArray(report.items))throw Error('Nieprawidłowy raport');
        matches=report.items.filter(x=>validId(x.id)&&validId(x.scopeId)&&x.local&&x.remote);unknown=Number(report.unknown)||0;
        next(hint?listingRestoreDepth(hint,matches.map(x=>compactId(x.id)+':'+compactId(x.scopeId)),24):24);
        if(hint)restoreListingPosition(main,entries,hint.position);saved=null;
      }catch{if(alive()&&run===job)status.textContent='Nie udało się odczytać listy. Użyj „Odśwież listę”.';}
      finally{if(alive()&&run===job)refresh.disabled=false;}
    }
    refresh.addEventListener('click',()=>void refreshUnitedThen(()=>reload()));more.addEventListener('click',()=>next());
    mountListing(state,close);void reload();
  }
  function viewingTime(seconds){
    const n=Math.max(0,Math.floor(Number(seconds)||0)),hours=Math.floor(n/3600),minutes=Math.floor(n%3600/60);
    return hours?`${hours} h ${minutes} min`:minutes?`${minutes} min ${n%60} s`:`${n} s`;
  }
  function openViewingStatistics(){
    if(!homeRoot?.isConnected)return;
    closeSearch();const serial=epoch,token=currentToken(),uid=currentUserId(),opener=document.activeElement;
    const {overlay,dialog,header,heading,close,main}=createListingShell('Moje statystyki',{dialogClass:'mf-home-recommendation-dialog mf-viewing-dialog',overlayClass:'mf-viewing-stats-overlay'});
    const actions=own('div','mf-viewing-stats-actions');header.replaceChildren(heading,actions);
    const periods=own('div','mf-home-history-filters'),types=own('div','mf-home-history-filters'),status=own('p','mf-home-search-status'),body=own('div','mf-viewing-stats-body');status.setAttribute('role','status');
    let period='all',kind='all',job=0;const controls=[];
    const state={kind:'viewing-statistics',overlay,opener};const alive=()=>activeSearch===state&&isCurrent(serial)&&token===currentToken()&&uid===currentUserId()&&overlay.isConnected;
    for(const [host,choices,group] of [[periods,[['month','Miesiąc'],['year','Rok'],['all','Całość']],'period'],[types,[['all','Wszystkie'],['movie','Filmy'],['series','Seriale'],['anime','Anime']],'kind']]){
      host.setAttribute('role','group');host.setAttribute('aria-label',group==='period'?'Okres':'Rodzaj produkcji');
      for(const [key,label] of choices){const btn=own('button','mf-home-button',label);btn.type='button';controls.push({btn,key,group});btn.addEventListener('click',()=>{if(group==='period')period=key;else kind=key;void load();});host.appendChild(btn);}
    }
    function bars(title,rows,activity=false){
      const section=own('section','mf-viewing-stats-chart');section.appendChild(own('h3','',title));
      if(!rows.some(row=>Number(row.seconds)>0)){section.appendChild(own('p','mf-home-search-helper','Brak danych.'));return section;}
      const max=Math.max(1,...rows.map(x=>Number(x.seconds)||0));
      function lineFor(row){
        const line=own('div','mf-viewing-stats-bar-row'),label=own('span','',row.label??row.name),bar=own('progress','mf-viewing-history-bar');
        bar.max=max;bar.value=Math.max(0,Number(row.seconds)||0);bar.setAttribute('aria-label',label.textContent);
        append(line,label,bar,own('span','',viewingTime(row.seconds)));return line;
      }
      if(activity){
        const plot=own('div','mf-viewing-stats-plot'),axis=own('div','mf-viewing-stats-axis');plot.setAttribute('role','img');plot.setAttribute('aria-label',title+'; maksimum '+viewingTime(max)+'. Dokładne wartości w szczegółach.');
        for(const row of rows){const column=own('span','mf-viewing-stats-column');const value=Math.max(0,Number(row.seconds)||0);column.style.setProperty('--mf-stat-height',`${100*value/max}%`);column.title=`${row.label}: ${viewingTime(value)}`;column.setAttribute('aria-hidden','true');plot.appendChild(column);}
        append(axis,own('span','',rows[0].label),own('span','','max. '+viewingTime(max)),own('span','',rows[rows.length-1].label));append(section,plot,axis);
      }else for(const row of rows.slice(0,4))section.appendChild(lineFor(row));
      const remaining=activity?rows:rows.slice(4);
      if(remaining.length){const more=own('details','mf-viewing-stats-more');more.appendChild(own('summary','',activity?'Dokładne wartości':'Pozostałe gatunki ('+remaining.length+')'));for(const row of remaining)more.appendChild(lineFor(row));section.appendChild(more);}
      return section;
    }
    async function load(){
      if(!alive())return;const run=++job;
      for(const c of controls)c.btn.setAttribute('aria-pressed',String((c.group==='period'?period:kind)===c.key));
      body.replaceChildren();status.textContent='Wczytywanie statystyk…';
      try{
        const data=await request(`/home/viewing-statistics?period=${period}&kind=${kind}`,'GET',undefined,60000);if(!alive()||run!==job)return;
        if(!data||typeof data.seconds!=='number')throw Error('Nieprawidłowe dane');
        const start=new Date(data.startedAt);status.textContent='Dane zbierane od '+(Number.isFinite(start.getTime())?start.toLocaleString('pl-PL'):'uruchomienia wersji 0.4.218.0')+'.';
        const grid=own('div','mf-viewing-stats-grid');
        const metrics=[['Czas oglądania',viewingTime(data.seconds)],['Obejrzane filmy',data.movies],['Obejrzane odcinki',data.episodes],['Ukończone sezony',data.seasons],['Ukończone seriale',data.series],['Anime (ukończone sezony i filmy)',data.anime],['Ponowne obejrzenia',data.rewatches],['Średnia zapisanych ocen',data.average==null?'Brak danych':Number(data.average).toLocaleString('pl-PL',{maximumFractionDigits:2})+'/10'],['Ocenione pozycje',data.rated]];
        for(const [label,value] of metrics){const cell=own('div','mf-viewing-stat-cell');append(cell,own('span','',label),own('strong','',value));grid.appendChild(cell);}
        const charts=own('div','mf-viewing-stats-charts'),note=own('details','mf-viewing-stats-note');
        append(charts,bars(period==='month'?'Aktywność dzienna':'Aktywność miesięczna',data.activity||[],true),bars('Najczęściej oglądane gatunki',data.genres||[]));
        append(note,own('summary','','Jak liczymy statystyki?'),own('p','mf-home-search-helper','Czas z obserwowanych przedziałów odtwarzania; bez przerw, przeskoków i importu starej historii. Przy brakujących raportach może być niepełny. Gatunki mogą się nakładać.'));append(body,grid,charts,note);
      }catch{if(alive()&&run===job)status.textContent='Nie udało się odczytać statystyk.';}
    }
    const refresh=own('button','mf-home-button','Odśwież');refresh.type='button';refresh.addEventListener('click',()=>void load());
    const filters=own('div','mf-viewing-stats-filters');append(filters,periods,types);append(actions,refresh,close);append(main,filters,status,body);
    mountListing(state,close);void load();
  }
  let legendDialog=null;
  function closeLegend(){
    if(!legendDialog)return;const dialog=legendDialog;legendDialog=null;
    if(dialog.open)dialog.close();dialog.remove();
  }
  function openLegend(){
    closeLegend();closeSearch();
    const dialog=own('dialog','mf-rating-offer-dialog mf-home-legend-dialog');
    if(typeof dialog.showModal!=='function')return;
    dialog.setAttribute('aria-label','Legenda oznaczeń MisioFlix');
    const head=own('div','mf-home-legend-head');
    const close=own('button','mf-home-button','Zamknij');close.type='button';close.addEventListener('click',closeLegend);
    append(head,own('h2','','Legenda oznaczeń'),close);
    const grid=own('div','mf-home-legend-grid');
    const group=(title)=>{const box=own('section','mf-home-legend-group');box.appendChild(own('h3','',title));grid.appendChild(box);return box;};
    const line=(parent,mark,title,desc)=>{const row=own('div','mf-home-legend-row'),copy=own('div','mf-home-legend-copy');append(copy,own('strong','',title),own('span','',desc));append(row,mark,copy);parent.appendChild(row);};
    const frames=group('Ramki oglądania');
    for(const [state,title,desc] of [
      ['unwatched','Różowa','Nieobejrzane w pierwszej rundzie.'],
      ['started','Złota','Rozpoczęte oglądanie.'],
      ['watched','Zielona','Obejrzane w bieżącej rundzie.'],
      ['rewatch-waiting','Zielono-różowa','Obejrzane wcześniej, jeszcze nieobejrzane w nowej rundzie.'],
      ['rewatching','Zielono-złota','Ponowne oglądanie w toku.'],
      ['on_hold','Szaro-złota','Wstrzymane (status MAL).'],
      ['dropped','Czerwono-złota','Porzucone (status MAL).'],
    ]){const mark=own('span','mf-home-legend-frame');mark.dataset.mfRoundState=state;line(frames,mark,title,desc);}
    const pending=own('span','mf-home-legend-frame');pending.dataset.mfRoundState='watched';pending.dataset.mfRoundPending='1';
    line(frames,pending,'Fioletowy obrys','Lokalny postęp wymaga uzgodnienia z MAL. Niezależny od koloru ramki.');
    frames.appendChild(own('p','mf-home-legend-note','Przy odcinkach pierwszy kolor jest po lewej, a drugi na dole.'));
    const counters=group('Łapki i liczniki');
    for(const [value,color,title,desc] of [
      ['3',globalThis.MisioFlixMarks.colors.season,'Złota łapka','Liczba sezonów.'],['24',globalThis.MisioFlixMarks.colors.episodes,'Niebieska łapka','Liczba odcinków.'],
      ['02',globalThis.MisioFlixMarks.colors.ordinal,'Czerwona łapka','Numer sezonu anime.'],['8',globalThis.MisioFlixMarks.colors.rating,'Różowa łapka','Twoja ocena MAL (anime) albo Jellyfin (film i serial).']
    ]){const mark=own('span','mf-home-legend-paw');append(mark,own('strong','',value),paw(color));line(counters,mark,title,desc);}
    line(counters,own('span','mf-home-legend-number','2×'),'Licznik obejrzeń','Liczba pełnych obejrzeń; pojawia się od 2.');
    line(counters,own('span','mf-home-legend-number','6 📦'),'Kolekcja','Liczba pozycji w kolekcji, do której należy produkcja.');
    line(counters,own('span','mf-home-legend-number','6 🎬'),'Karta kolekcji','Liczba produkcji w kolekcji.');
    const flags=group('Flagi językowe');
    for(const [mode,shape,title,desc] of [['audio','○','Koło','Dostępny dźwięk.'],['subtitles','◇','Romb','Dostępne napisy.'],['both','⬟','Pięciokąt','Dostępny dźwięk i napisy.']]){
      const mark=own('span','mf-home-legend-flags');for(const lang of ['pl','en']){const svg=window.MisioFlixLegendLanguageFlag?.(lang,mode);if(svg)mark.appendChild(svg);else mark.appendChild(own('span','',shape+' '+lang.toUpperCase()));}line(flags,mark,title,desc);
    }
    flags.appendChild(own('p','mf-home-legend-note','🇵🇱 Polski · 🇬🇧 Angielski. W serialach oznaczenia mogą dotyczyć tylko części odcinków.'));
    append(dialog,head,grid);legendDialog=dialog;document.body.appendChild(dialog);
    dialog.addEventListener('cancel',event=>{event.preventDefault();closeLegend();});
    dialog.addEventListener('close',()=>{if(legendDialog===dialog)closeLegend();});
    try{dialog.showModal();}catch{closeLegend();}
  }
  function paintFolderButtons(){
    const box=discoveryRefs?.folderButtons;
    if(!box)return;
    // Repainting shortcuts must NEVER remove the logo from the wrapping row.
    box.replaceChildren(discoveryRefs.logo);
    if(!librariesCache.length){
      box.appendChild(own('p','mf-home-search-helper','Brak dostępnych bibliotek.'));
    }
    // v0.4.113: all library shortcuts (including Collections) are alphabetic.
    // Search buttons follow them; MAL buttons are appended by independent
    // modules. CSS order keeps History last, after MAL, regardless of mount timing.
    const libraryLinks=[];
    for(const lib of librariesCache){
      if(lib.category==='collections')continue;
      const link=set(own('a','mf-home-folder-button',lib.name),'href',safeLibraryHref(lib.href,lib.id));
      link.setAttribute('aria-label',`Otwórz bibliotekę ${lib.name}`);
      libraryLinks.push({name:lib.name,link});
    }
    const collectionButton=set(own('a','mf-home-folder-button','Kolekcje'),'href',COLLECTIONS_URL);
    collectionButton.setAttribute('aria-label','Otwórz listę wszystkich kolekcji');
    libraryLinks.push({name:'Kolekcje',link:collectionButton});
    libraryLinks.sort((a,b)=>a.name.localeCompare(b.name,'pl',{sensitivity:'base',numeric:true}));
    for(const entry of libraryLinks)box.appendChild(entry.link);
    for(const [kind,name] of [['anime','Wyszukiwarka anime'],['media','Wyszukiwarka filmów i seriali']]){
      const btn=own('button','mf-home-folder-button mf-home-search-launch',name);
      btn.type='button';btn.setAttribute('aria-haspopup','dialog');
      btn.addEventListener('click',()=>openSearch(kind));
      box.appendChild(btn);
    }
    const history=own('button','mf-home-folder-button mf-home-history-launch','Historia');
    history.type='button';history.setAttribute('aria-haspopup','dialog');history.addEventListener('click',()=>openHistory());box.appendChild(history);
    const planned=own('button','mf-home-folder-button mf-home-watchlist-launch','Do obejrzenia');planned.type='button';planned.setAttribute('aria-haspopup','dialog');planned.addEventListener('click',()=>openWatchlist());box.appendChild(planned);
    const pendingMal=own('button','mf-home-folder-button mf-home-pending-mal-launch','Aktualizuj MAL-a');pendingMal.type='button';pendingMal.setAttribute('aria-haspopup','dialog');pendingMal.addEventListener('click',()=>openPendingMal());box.appendChild(pendingMal);
    const statistics=own('button','mf-home-folder-button mf-home-viewing-stats-launch','Moje statystyki');statistics.type='button';statistics.setAttribute('aria-haspopup','dialog');statistics.addEventListener('click',openViewingStatistics);box.appendChild(statistics);
    const appearance=own('button','mf-home-folder-button mf-home-appearance-launch','Personalizacja');appearance.type='button';appearance.addEventListener('click',()=>window.MisioFlixAppearance?.open());box.appendChild(appearance);
    const engine=own('button','mf-home-folder-button mf-own-library-toggle',ownLibrariesEnabled()?'Biblioteki MisioFlixa: włączone':'Włącz własne biblioteki (test)');
    engine.type='button';engine.setAttribute('aria-pressed',String(ownLibrariesEnabled()));engine.title='Tryb testowy własnych bibliotek. Powrót do Jellyfina jest możliwy na każdej podstronie.';
    engine.addEventListener('click',()=>{if(!setOwnLibrariesEnabled(!ownLibrariesEnabled())){window.alert('Nie można zapisać ustawienia tej przeglądarki.');return;}paintFolderButtons();reconcileOwnMenuLinks();if(homeRoot?.isConnected)void loadLibraries(epoch);});box.appendChild(engine);
    schedulePendingMalCount();
  }
  let retainedCollections=null;
  function collectionScrollOwner(){
    const v=homeViewport(),isWindow=v.node===window;
    return {get scrollTop(){return isWindow?window.scrollY:v.node.scrollTop;},set scrollTop(y){if(isWindow)window.scrollTo(0,y);else v.node.scrollTop=y;},getBoundingClientRect:()=>({top:v.top}),clientTop:0};
  }
  function rememberCollectionsView(){
    if(!homeRoot?.isConnected||!homeRoot.classList.contains('mf-collections-page-active')||!collectionsLoad.loaded||!registryIdentity()||owner!==currentToken())return;
    retainedCollections={identity:registryIdentity(),depth:collectionsLoad.offset,position:listingPosition(collectionScrollOwner(),collectionsPage.entries)};
  }
  function applyCollectionPrefix(page,state,u,hint,change=null){
    if(!u?.store.ready()||u.dirty||!u.views.collectionIds)return false;
    const ids=u.views.collectionIds(),depth=listingRestoreDepth(hint,ids,24);
    const entries=ids.slice(0,depth).map(id=>u.views.card(id,'collections')).filter(Boolean).map(item=>({key:compactId(item.id),item}));
    page.entries=reconcileListingCards(page.grid,page.entries,entries,makeCard,change);
    state.offset=depth;state.hasMore=depth<ids.length;state.loaded=true;
    page.feed.hidden=!state.hasMore;page.feed.textContent='Przewiń niżej, aby wczytać kolejne kolekcje…';page.retry.hidden=true;
    page.summary.textContent=depth?'Pobrano '+depth+' kolekcji':'Brak kolekcji';
    if(!entries.length)page.grid.appendChild(own('p','mf-home-empty','Nie znaleziono kolekcji.'));
    if(hint?.position)restoreListingPosition(collectionScrollOwner(),page.entries,hint.position);
    return true;
  }
  function refreshCollectionView(u,ids,headerChanged){
    const page=collectionsPage,state=collectionsLoad;
    if(!collectionsRoute()||!page?.section.isConnected||!state.loaded||!u?.store.ready()||u.dirty)return;
    const hint={depth:state.offset,position:listingPosition(collectionScrollOwner(),page.entries)};
    state.requestId++;state.busy=false;
    applyCollectionPrefix(page,state,u,hint,{ids,headerChanged});
  }
  function createCollectionsPage(){
    const section=own('section','mf-collections-page');
    section.setAttribute('aria-label','Wszystkie kolekcje');
    const header=own('div','mf-collections-page-header');
    const back=set(own('a','mf-collections-page-back','← Strona główna'),'href','#/home');
    const heading=own('h1','','Kolekcje');
    const summary=own('p','mf-collections-page-summary','Wszystkie kolekcje filmów i seriali');
    append(header,back,heading,summary);
    const grid=own('div','mf-collections-page-grid');
    const message=own('p','mf-home-empty','Ładowanie kolekcji…');
    grid.appendChild(message);
    const feed=own('div','mf-collections-page-feed','Wczytywanie kolejnych kolekcji…');
    feed.hidden=true;feed.setAttribute('role','status');
    const retry=own('button','mf-home-button mf-collections-page-retry','Spróbuj ponownie');
    retry.type='button';retry.hidden=true;
    retry.addEventListener('click',()=>{retry.hidden=true;void loadCollectionsPage(false);});
    append(section,header,grid,feed,retry);
    return {section,grid,feed,retry,summary,observer:null,entries:[]};
  }
  function scheduleCollectionsAutoLoad(){
    if(!collectionsPage?.section.isConnected||!collectionsRoute()||
       collectionsLoad.busy||!collectionsLoad.hasMore||
       collectionsPage.feed.hidden||!collectionsPage.retry.hidden)return;
    // The Jellyfin SPA may scroll inside a nested element. getBoundingClientRect
    // and IntersectionObserver work even when window itself does not scroll.
    if(typeof requestAnimationFrame!=='function')return;
    requestAnimationFrame(()=>{
      if(!collectionsPage?.section.isConnected||!collectionsRoute()||
         collectionsLoad.busy||!collectionsLoad.hasMore||
         collectionsPage.feed.hidden||!collectionsPage.retry.hidden)return;
      if(collectionsPage.feed.getBoundingClientRect().top<=window.innerHeight+650)
        void loadCollectionsPage(false);
    });
  }
  function observeCollectionsFeed(){
    if(!collectionsPage||typeof IntersectionObserver==='undefined')return;
    collectionsPage.observer?.disconnect();
    collectionsPage.observer=window.MisioFlixMarks.observeFeed(collectionsPage.feed,scheduleCollectionsAutoLoad,{root:null,rootMargin:'0px 0px 650px 0px'});
  }
  async function loadCollectionsPage(reset=false){
    if(!collectionsPage || !collectionsRoute() || !homeRoot?.isConnected || collectionsLoad.busy)return;
    if(!reset && (!collectionsLoad.hasMore || collectionsLoad.loaded===false && collectionsLoad.offset>0))return;
    const serial=epoch,page=collectionsPage,state=collectionsLoad;
    const id=++state.requestId;
    state.busy=true;
    const current=()=>isCurrent(serial)&&collectionsPage===page&&collectionsLoad===state&&id===state.requestId&&page.section.isConnected&&collectionsRoute();
    const start=reset?0:collectionsLoad.offset;
    if(reset){collectionsLoad.offset=0;collectionsLoad.hasMore=true;page.entries=[];collectionsPage.grid.replaceChildren(own('p','mf-home-empty','Ładowanie kolekcji…'));}
    collectionsPage.retry.hidden=true;
    collectionsPage.feed.hidden=false;
    collectionsPage.feed.textContent='Wczytywanie kolejnych kolekcji…';
    try{
      // The server caps one authorized request at 24 items; paginate instead
      // of fetching the entire database or relying on a separate BoxSet view.
      const data=await request('/home/collections?mode=latest&startIndex='+start+'&limit=24');
      if(!current())return;
      const hint=reset&&retainedCollections?.identity===registryIdentity()?retainedCollections:null,u=typeof unitedRuntime==='function'?unitedRuntime():null;
      if(hint&&applyCollectionPrefix(page,state,u,hint)){retainedCollections=null;return;}
      const items=Array.isArray(data.items)?data.items.filter(item=>item.type==='BoxSet'):[];
      if(reset || start===0)collectionsPage.grid.replaceChildren();
      for(const item of items){const node=makeCard(item);collectionsPage.grid.appendChild(node);page.entries.push({key:compactId(item.id),item,node});}
      collectionsLoad.offset=start+items.length;
      collectionsLoad.hasMore=Boolean(data.hasMore)&&items.length>0;
      collectionsLoad.loaded=true;
      collectionsPage.feed.hidden=!collectionsLoad.hasMore;
      collectionsPage.feed.textContent='Przewiń niżej, aby wczytać kolejne kolekcje…';
      collectionsPage.summary.textContent=items.length||start ? 'Pobrano '+collectionsLoad.offset+' kolekcji' : 'Brak kolekcji';
      if(!collectionsPage.grid.childElementCount)collectionsPage.grid.appendChild(own('p','mf-home-empty','Nie znaleziono kolekcji.'));
    }catch{
      if(current()){
        if(reset)collectionsPage.grid.replaceChildren(own('p','mf-home-empty','Nie udało się pobrać kolekcji.'));
        collectionsPage.feed.hidden=true;
        collectionsPage.retry.hidden=false;
      }
    }finally{
      if(collectionsPage===page&&collectionsLoad===state&&id===state.requestId){state.busy=false;if(page.section.isConnected&&state.hasMore)scheduleCollectionsAutoLoad();}
    }
  }
  function syncCollectionsPage(){
    if(!homeRoot?.isConnected || !collectionsPage)return;
    const isList=collectionsRoute(),wasList=homeRoot.classList.contains('mf-collections-page-active');
    if(wasList&&!isList)rememberCollectionsView();
    homeRoot.classList.toggle('mf-collections-page-active',isList);
    if(isList&&!wasList&&collectionsLoad.loaded){const u=typeof unitedRuntime==='function'?unitedRuntime():null,hint=retainedCollections?.identity===registryIdentity()?retainedCollections:null;if(hint&&applyCollectionPrefix(collectionsPage,collectionsLoad,u,hint))retainedCollections=null;}
    if(isList&&genrePicker)closeGenrePicker();
    if(isList && !collectionsLoad.loaded && !collectionsLoad.busy)void loadCollectionsPage(true);
  }
  function hero(shortcuts){
    const hero=own('section','mf-home-hero');
    // Logo, libraries, both searches and MAL now share ONE flex-wrap.
    // No separate logo column: after the first row, buttons use full width.
    hero.appendChild(shortcuts);
    return hero;
  }
  function resumeShelf(){
    // All of the current user's resume items, not just the three that fit in the hero.
    const watch=own('section','mf-home-resume mf-home-resume-shelf');
    watch.setAttribute('aria-label','Oglądaj dalej');
    const header=own('div','mf-home-resume-head');
    const title=own('h2','','Oglądaj dalej');
    const actions=own('div','mf-home-actions');
    const toggle=own('button','mf-home-button mf-home-hidden-toggle','Pokaż ukryte (0)');
    toggle.type='button';toggle.disabled=true;toggle.setAttribute('aria-expanded','false');
    const {prev,next}=shelfArrows('Oglądaj dalej');
    append(actions,toggle,prev,next);
    append(header,title,actions);
    const scroll=nativeItemsContainer('mf-home-resume-items');
    scroll.setAttribute('aria-label','Wszystkie pozycje Oglądaj dalej');
    scroll.appendChild(own('p','mf-home-empty','Ładowanie oglądanych…'));
    // Reuse the tested carousel drag/touch behavior without any pagination trigger.
    connectShelfNavigation(scroll,{prev,next,busy:true,hasMore:false,mode:'resume'});
    toggle.addEventListener('click',()=>{showHiddenResume=!showHiddenResume;paintResume();});
    append(watch,header,scroll);
    return watch;
  }
  // v0.4.107: optional Netflix-style genre rails. The administrator selects
  // their names in the original Jellyfin plugin settings page; personal media
  // are always sourced from the CURRENT user's authenticated catalog. A small
  // authorized item-ID batch hydrates real HomeTile posters/paws/frames.
  // Never load this full catalog on initial Home or when the switch is OFF.
  // Mutually exclusive Home sections. Green proposals are the default; blue
  // libraries are the alternative. One control replaces two independent switches.
  // No permanent preference or library/recommendation configuration is modified.
  function libraryFiltersActive(){return Object.values(libraryFilters).some(x=>x!=='all'&&x!=='default');}
  function libraryCandidateMatches(item,filters,snapshot){
    if(!globalThis.MisioFlixCatalogRules.languageMatches(item,'audio',filters.audio))return false;
    if(!globalThis.MisioFlixCatalogRules.languageMatches(item,'subtitles',filters.subtitles))return false;
    if(filters.watch==='all')return true;
    return globalThis.MisioFlixCatalogRules.shelfWatchMatches(snapshot?.get(compactId(item.id)),filters.watch);
  }
  function getLibraryFilterIndex(filters){
    const key=JSON.stringify(filters);if(libraryFilterIndex?.key===key)return libraryFilterIndex.promise;
    const serial=epoch;
    const pending=(async()=>{
      const [catalog,statuses]=await Promise.all([getRecommendationCatalog(),filters.watch==='all'?null:readWatchIndex('/home/recommendation-watch-status')]);
      if(!isCurrent(serial))throw Error('Zmieniono użytkownika');
      const snapshot=new Map();
      if(filters.watch!=='all'){
        if(!statuses||typeof statuses!=='object'||Array.isArray(statuses))throw Error('Nieprawidłowe statusy');
        const malFrame=window.MisioFlixMalProposalFrames?.();
        for(const [id,input] of Object.entries(statuses))if(validId(id))snapshot.set(compactId(id),normalizeRecommendationWatchStatus(recommendationFrameStatus(id,input,malFrame)));
      }
      const byLibrary=new Map();
      for(const item of catalog.items||[]){
        if(!validId(item.id)||!['Movie','Series'].includes(item.type)||!libraryCandidateMatches(item,filters,snapshot))continue;
        for(const lib of new Set((item.library_ids||[]).map(compactId))){if(!byLibrary.has(lib))byLibrary.set(lib,[]);byLibrary.get(lib).push(item);}
      }
      return byLibrary;
    })();
    libraryFilterIndex={key,promise:pending};pending.catch(()=>{if(libraryFilterIndex?.promise===pending)libraryFilterIndex=null;});return pending;
  }
  async function libraryOrderedPool(row,mode){
    const pool=(await getLibraryFilterIndex(row.filtered)).get(compactId(row.lib.id))||[];
    if(mode==='recent'){
      const ids=new Set(pool.map(item=>compactId(item.id)));
      return (await loadHistoryIndex()).filter(item=>ids.has(compactId(item.id)));
    }
    if(mode==='random')return randomizeRecommendations(pool);
    return [...pool].sort((a,b)=>String(b.date_added||'').localeCompare(String(a.date_added||'')));
  }
  async function filteredLibraryPage(row,mode,start,reset){
    if(reset||!row.filteredOrder||row.filteredOrderMode!==mode){
      row.filteredOrder=await libraryOrderedPool(row,mode);row.filteredOrderMode=mode;
    }
    if(!row.section.isConnected)return {items:[],hasMore:false};
    // The random carousel still has its original cap; the full grid does not.
    const ordered=mode==='random'?row.filteredOrder.slice(0,RANDOM_LIMIT):row.filteredOrder;
    return historyCardPage(ordered,start,mode==='random'?RANDOM_LIMIT:reset?SHELF_LIMIT:SHELF_MORE_LIMIT,()=>row.section.isConnected,row.lib.id);
  }
  function openFilteredLibraryListing(row){
    if(!row.filtered||!row.section.isConnected||!homeRoot?.isConnected)return;
    const mode=row.mode;
    if(ownLibrariesEnabled()&&ownLibraryKinds.has(ownRegistryCurrent()?.byId.get(compactId(row.lib.id))?.category)){window.location.hash=ownLibraryHref(row.lib.id,{sort:mode,filters:row.filtered});return;}
    if(mode==='finish'){openRecommendationListing({genre:libraryShelfTitle(row.lib),mode,ordered:row.finishOrder||[],isLibrary:true,libId:row.lib.id,sourceRow:row});return;}
    const snapshot=row.filteredOrderMode===mode&&row.filteredOrder?row.filteredOrder.slice():null;
    openRecommendationListing({genre:libraryShelfTitle(row.lib),mode,ordered:snapshot||[],isLibrary:true,libId:row.lib.id,sourceRow:row,
      loadOrdered:snapshot?null:()=>libraryOrderedPool(row,mode)});
  }
  function libraryFilterToggle(kind){
    const control=own('div','mf-home-libraries-control mf-home-library-filter-control');control.hidden=true;
    const button=own('button','mf-home-libraries-toggle mf-home-'+kind+'-toggle');button.type='button';
    const track=own('span','mf-home-libraries-track');track.setAttribute('aria-hidden','true');const label=own('span','mf-home-libraries-label');append(button,track,label);
    const labels=kind==='audio'?{default:'🔊 Audio',pl:'🔊 PL',original:'🔊 niePL',all:'🔊 Wszystkie'}:kind==='subtitles'?{default:'Napisy',pl:'PL',other:'niePL',all:'Wszystkie'}:{all:'🚦 Status',unwatched:'🚦 Nierozpoczęte',started:'🚦 Rozpoczęte',completed:'🚦 Zakończone'};
    const modes=Object.keys(labels);const dataKey=kind==='audio'?'mfAudioMode':kind==='subtitles'?'mfSubtitlesMode':'mfWatchMode';
    function show(){const mode=libraryFilters[kind];button.dataset[dataKey]=mode;button.setAttribute('aria-pressed',String(mode!=='all'&&mode!=='default'));button.setAttribute('aria-label','Filtr bibliotek: '+kind+' '+labels[mode]);button.title='Filtr bibliotek: '+labels[mode];label.textContent=labels[mode];}
    show();button.addEventListener('click',()=>{libraryFilters[kind]=modes[(modes.indexOf(libraryFilters[kind])+1)%modes.length];show();libraryFilterIndex=null;if(libraryChoicesReady)renderLibraryRows();if(kind!=='watch')void globalThis.window?.MisioFlixCheckHomeLanguageRevision?.();});control.appendChild(button);return control;
  }
  function refreshLibraryWatchFilter(){
    if(libraryFilters.watch==='all'||!libraryChoicesReady)return;
    libraryFilterIndex=null;if(homeRoot?.querySelector('#mf-home-rows')?.hidden===false)renderLibraryRows();
  }
  function homeContentModeToggle(){
    const control=own('div','mf-home-libraries-control mf-home-content-mode-control');
    const button=own('button','mf-home-libraries-toggle mf-home-content-mode-toggle');
    button.type='button';button.setAttribute('role','switch');
    button.setAttribute('aria-controls','mf-home-recommendations mf-home-rows');
    const track=own('span','mf-home-libraries-track');track.setAttribute('aria-hidden','true');
    const icon=own('span','mf-home-content-mode-icon');icon.setAttribute('aria-hidden','true');
    const label=own('span','mf-home-libraries-label');
    append(button,track,icon,label);
    function setMode(mode){
      const recommendations=homeRoot?.querySelector('#mf-home-recommendations');
      const libraries=homeRoot?.querySelector('#mf-home-rows');
      if(!recommendations||!libraries)return;
      const showProposals=mode==='recommendations';
      if(!showProposals)clearPartialProposalNodes(unitedState);
      // Apply both in one synchronous event; never allow both kinds of shelves.
      recommendations.hidden=!showProposals;
      libraries.hidden=showProposals;
      button.dataset.mfHomeMode=showProposals?'recommendations':'libraries';
      button.setAttribute('aria-checked',String(showProposals));
      button.setAttribute('aria-label',showProposals?
        'Propozycje. Kliknij, aby pokazać biblioteki.':
        'Biblioteki. Kliknij, aby pokazać propozycje.');
      button.title=showProposals?'Pokaż biblioteki':'Pokaż propozycje';
      icon.textContent=showProposals?'💡':'📚';
      label.textContent=showProposals?'Propozycje':'Biblioteki';
      const picker=homeRoot?.querySelector('.mf-home-genre-picker-toggle');if(picker)picker.hidden=!showProposals;
      const libraryPicker=homeRoot?.querySelector('.mf-home-library-picker-toggle');if(libraryPicker)libraryPicker.hidden=showProposals;
      for(const control of homeRoot?.querySelectorAll?.('.mf-home-proposal-filter-control')||[])control.hidden=!showProposals;
      for(const control of homeRoot?.querySelectorAll?.('.mf-home-library-filter-control')||[])control.hidden=showProposals;
      closeGenrePicker();
      if(!showProposals&&typeof libraryChoicesReady!=='undefined'&&libraryChoicesReady){if(libraryFilters.watch!=='all'&&!libraryFilterIndex)renderLibraryRows();else renderLibraryRows(true);}
      if(showProposals&&!recommendationInitialized){const serial=epoch;void Promise.resolve(prepareRecommendations(serial));}
      else if(showProposals&&!recommendationCatalogReady&&homePreferencesReady){
        const serial=epoch,generation=recommendationCatalogGeneration,state=unitedState;
        if(partialCurrent(state))void previewRecommendations(state,recommendations,()=>isCurrent(serial)&&recommendations.isConnected&&generation===recommendationCatalogGeneration).catch(()=>{});
      }
      if(showProposals){for(const row of recommendationRows.values())if(row.syncAnchor)row.rail?.sync();}else{for(const row of rows.values())if(row.syncAnchor)row.rail?.sync();}
    }
    // Initial visual state agrees with the Home mount's visible sections.
    button.dataset.mfHomeMode='recommendations';
    button.setAttribute('aria-checked','true');
    button.setAttribute('aria-label','Propozycje. Kliknij, aby pokazać biblioteki.');
    button.title='Pokaż biblioteki';
    icon.textContent='💡';label.textContent='Propozycje';
    button.mfRestoreMode=setMode;
    button.addEventListener('click',()=>{
      if(!homeRoot?.isConnected)return;
      const nextMode=button.dataset.mfHomeMode==='recommendations'?'libraries':'recommendations';if(genrePicker?.mfRequestExit){genrePicker.mfRequestExit(button,()=>setMode(nextMode));return;}setMode(nextMode);
    });
    control.appendChild(button);
    return control;
  }
  // v0.4.108: this filter is personal and presentation-only, never affects MAL,
  // administrator-defined genre rules. Default ON on each Home mount.
  function recommendationAnimeToggle(){
    const control=own('div','mf-home-libraries-control mf-home-anime-control mf-home-proposal-filter-control');
    const button=own('button','mf-home-libraries-toggle mf-home-anime-toggle');
    button.type='button';button.setAttribute('role','switch');
    button.setAttribute('aria-checked',String(recommendationIncludeAnime));
    button.setAttribute('aria-label','Uwzględnij anime w propozycjach');
    const track=own('span','mf-home-libraries-track');track.setAttribute('aria-hidden','true');
    const label=own('span','mf-home-libraries-label','Uwzględnij anime');
    append(button,track,label);
    button.addEventListener('click',()=>{
      stopUnitedPartial(unitedState);
      recommendationIncludeAnime=!recommendationIncludeAnime;
      button.setAttribute('aria-checked',String(recommendationIncludeAnime));
      const diagEnd=globalThis.window?.MisioFlixDiagnosticSession?.start('filterChange');
      if(recommendationInitialized&&recommendationCandidates.length)paintRecommendationSets();
      diagEnd?.();
    });
    control.appendChild(button);return control;
  }
  // Four states for proposals: default inherits the saved carousel selection. The reusable language-flags index on the
  // server is authoritative; this never probes videos, starts playback or scans NFO.
  function recommendationAudioToggle(){
    const control=own('div','mf-home-libraries-control mf-home-audio-control mf-home-proposal-filter-control');
    const button=own('button','mf-home-libraries-toggle mf-home-audio-toggle');
    button.type='button';
    const track=own('span','mf-home-libraries-track');track.setAttribute('aria-hidden','true');
    const label=own('span','mf-home-libraries-label');
    append(button,track,label);
    const titles={
      default:'🔊 Audio',
      pl:'🔊 PL',
      original:'🔊 niePL',
      all:'🔊 Wszystkie'
    };
    function showState(){
      const mode=recommendationAudioMode;
      button.dataset.mfAudioMode=mode;
      button.setAttribute('aria-label','Język audio w propozycjach: '+titles[mode]+'. Kliknij, aby zmienić filtr.');
      button.setAttribute('aria-pressed',String(mode!=='default'));
      button.title='Filtr audio propozycji: '+titles[mode]+'. Audio + Napisy = ustawienia karuzeli; każdy ręczny wybór je zastępuje. PL → niePL → Wszystkie → Audio.';
      label.textContent=titles[mode];
    }
    showState();
    button.addEventListener('click',()=>{
      const modes=['default','pl','original','all'];
      stopUnitedPartial(unitedState);
      recommendationAudioMode=modes[(modes.indexOf(recommendationAudioMode)+1)%modes.length];
      showState();
      const diagEnd=globalThis.window?.MisioFlixDiagnosticSession?.start('filterChange');
      if(recommendationInitialized && recommendationCandidates.length)paintRecommendationSets();
      void globalThis.window?.MisioFlixCheckHomeLanguageRevision?.();
      diagEnd?.();
    });
    control.appendChild(button);
    return control;
  }
  function recommendationHasRequestedAudio(item){
    return globalThis.MisioFlixCatalogRules.languageMatches(item,'audio',recommendationAudioMode);
  }
  // Independent four-state subtitle filter for genre recommendations only.
  // It uses flags from the same manually refreshed server-side language index as
  // the audio toggle: NO new request, NFO read, stream scan or extra database.
  function recommendationSubtitlesToggle(){
    const control=own('div','mf-home-libraries-control mf-home-subtitles-control mf-home-proposal-filter-control');
    const button=own('button','mf-home-libraries-toggle mf-home-subtitles-toggle');
    button.type='button';
    const track=own('span','mf-home-libraries-track');track.setAttribute('aria-hidden','true');
    const label=own('span','mf-home-libraries-label');
    append(button,track,label);
    const titles={default:'Napisy',pl:'PL',other:'niePL',all:'Wszystkie'};
    function showState(){
      const mode=recommendationSubtitlesMode;
      button.dataset.mfSubtitlesMode=mode;
      button.setAttribute('aria-label','Język napisów w propozycjach: '+titles[mode]+'. Kliknij, aby zmienić filtr.');
      button.setAttribute('aria-pressed',String(mode!=='default'));
      button.title='Filtr napisów propozycji: '+titles[mode]+'. Audio + Napisy = ustawienia karuzeli; każdy ręczny wybór je zastępuje. PL → niePL (angielskie) → Wszystkie → Napisy.';
      label.textContent=titles[mode];
    }
    showState();
    button.addEventListener('click',()=>{
      const modes=['default','pl','other','all'];
      stopUnitedPartial(unitedState);
      recommendationSubtitlesMode=modes[(modes.indexOf(recommendationSubtitlesMode)+1)%modes.length];
      showState();
      const diagEnd=globalThis.window?.MisioFlixDiagnosticSession?.start('filterChange');
      if(recommendationInitialized && recommendationCandidates.length)paintRecommendationSets();
      void globalThis.window?.MisioFlixCheckHomeLanguageRevision?.();
      diagEnd?.();
    });
    control.appendChild(button);
    return control;
  }
  function recommendationHasRequestedSubtitles(item){
    return globalThis.MisioFlixCatalogRules.languageMatches(item,'subtitles',recommendationSubtitlesMode);
  }
  // The watch filter is separate from search and from MAL writes.
  function normalizeRecommendationWatchStatus(status){
    return globalThis.MisioFlixCatalogRules.normalizeWatchStatus(status,{caseInsensitive:true});
  }
  function recommendationFrameStatus(id,input,malFrame){
    return globalThis.MisioFlixCatalogRules.recommendationFrameStatus(id,input,malFrame);
  }
  function recommendationWatchToggle(){
    const control=own('div','mf-home-libraries-control mf-home-watch-control mf-home-proposal-filter-control');
    const button=own('button','mf-home-libraries-toggle mf-home-watch-toggle');
    button.type='button';
    const track=own('span','mf-home-libraries-track');track.setAttribute('aria-hidden','true');
    const label=own('span','mf-home-libraries-label');
    append(button,track,label);
    const titles={
      all:'🚦 Status',
      unwatched:'🚦 Nierozpoczęte',
      started:'🚦 Rozpoczęte',
      completed:'🚦 Zakończone'
    };
    function showState(){
      const mode=recommendationWatchMode;
      button.dataset.mfWatchMode=mode;
      button.setAttribute('aria-label','Status oglądania: '+titles[mode]+'. Kliknij, aby zmienić filtr.');
      button.setAttribute('aria-pressed',String(mode!=='all'));
      button.title='Status oglądania w propozycjach: '+titles[mode]+'. Kolejność: wszystkie → nierozpoczęte → rozpoczęte → zakończone.';
      label.textContent=titles[mode];
    }
    showState();
    button.addEventListener('click',()=>{
      stopUnitedPartial(unitedState);
      const previous=recommendationWatchMode;
      recommendationWatchMode=previous==='all'?'unwatched':
        previous==='unwatched'?'started':previous==='started'?'completed':'all';
      showState();
      if(recommendationWatchMode!=='all' && (!recommendationWatchSnapshot||!watchIndexFresh()))
        void refreshRecommendationWatchStatuses();
      else if(recommendationInitialized&&recommendationCandidates.length)paintRecommendationSets();
    });
    control.appendChild(button);return control;
  }
  function recommendationHasRequestedWatchStatus(item){
    if(recommendationWatchMode==='all')return true;
    const status=normalizeRecommendationWatchStatus(recommendationWatchSnapshot?.get(compactId(item.id)));
    return globalThis.MisioFlixCatalogRules.shelfWatchMatches(status,recommendationWatchMode);
  }
  function resetRecommendationWatchStatuses(){
    recommendationWatchSnapshot=null;recommendationWatchPending=null;recommendationWatchError=false;
  }
  async function refreshRecommendationWatchStatuses(forPreview=false){
    if(!forPreview&&!recommendationPresets.length&&recommendationWatchMode==='all')return;
    if(recommendationWatchPending){if(recommendationWatchMode!=='all'&&!recommendationWatchSnapshot&&recommendationInitialized&&recommendationCandidates.length)paintRecommendationSets();if(forPreview)try{await recommendationWatchPending;}catch{}return;}
    const serial=epoch;
    // Never filter against the potentially 14-day-old catalog snapshot.
    recommendationWatchError=false;recommendationWatchSnapshot=null;
    const pending=readWatchIndex('/home/recommendation-watch-status');
    recommendationWatchPending=pending;
    if(recommendationWatchMode!=='all'&&!watchIndexFresh()&&recommendationInitialized&&recommendationCandidates.length)paintRecommendationSets();
    try{
      const data=await pending;
      if(!isCurrent(serial)||recommendationWatchPending!==pending)return;
      if(!data||typeof data!=='object'||Array.isArray(data))throw Error('Nieprawidłowe statusy');
      const malFrame=globalThis.window?.MisioFlixMalProposalFrames?.();
      const snapshot=new Map();
      for(const [id,input] of Object.entries(data)){
        if(!validId(id))continue;
        const status=normalizeRecommendationWatchStatus(recommendationFrameStatus(id,input,malFrame));
        if(['unwatched','started','completed','mixed'].includes(status))snapshot.set(compactId(id),status);
      }
      recommendationWatchSnapshot=snapshot;
    }catch(error){
      if(!isCurrent(serial)||recommendationWatchPending!==pending)return;
      recommendationWatchError=true;
    }finally{
      if(isCurrent(serial)&&recommendationWatchPending===pending){
        recommendationWatchPending=null;
        if(recommendationWatchMode!=='all'&&recommendationInitialized&&recommendationCandidates.length)paintRecommendationSets();
      }
    }
  }
  function randomizeRecommendations(pool){
    // Fisher–Yates over the ENTIRE eligible list: no five-item random limit.
    const result=[...pool];
    for(let i=result.length-1;i>0;i--){
      const j=Math.floor(Math.random()*(i+1));
      [result[i],result[j]]=[result[j],result[i]];
    }
    return result;
  }
  // All tiles are authorized by /home/recommendation-cards BEFORE entering
  // this in-memory cache. Missing/forbidden IDs are never cached, and this
  // cache is cleared on Home teardown, user change and browser return.
  // Coalesce requests from concurrently visible rails by individual ID, not by
  // the exact comma-separated list. Keep at most two batches on the wire.
  let recommendationCardQueue = [];
  let recommendationCardActive = 0;
  let recommendationCardFlushScheduled = false;
  function scheduleRecommendationCardFlush(){
    if(recommendationCardFlushScheduled)return;
    recommendationCardFlushScheduled=true;
    Promise.resolve().then(()=>{
      recommendationCardFlushScheduled=false;
      while(recommendationCardActive<2&&recommendationCardQueue.length){
        const batch=recommendationCardQueue.splice(0,25);
        const generation=recommendationCardGeneration;
        const jobs=batch.filter(job=>job.generation===generation&&(!job.consumers||job.consumers.some(alive=>!alive||alive())));
        for(const job of batch)if(!jobs.includes(job)){if(recommendationCardInFlight.get(job.id)===job.promise)recommendationCardInFlight.delete(job.id);job.resolve();}
        if(!jobs.length)continue;
        recommendationCardActive++;
        void fetchRecommendationCardBatch(jobs,generation);
      }
    });
  }
  async function fetchRecommendationCardBatch(jobs,generation){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('home.fetchRecommendationCardBatch');try{
    const missing=jobs.map(job=>job.id);
    try{
      const list=await request('/home/recommendation-cards?ids='+encodeURIComponent(missing.join(',')));
      if(generation===recommendationCardGeneration){
        const allowed=new Set(missing);
        for(const job of jobs)if(recommendationCardInFlight.get(job.id)!==job.promise)allowed.delete(job.id);
        for(const item of (Array.isArray(list)?list:[])){
          const id=compactId(item?.id);
          if(!allowed.has(id))continue;
          recommendationCardCache.delete(id);
          recommendationCardCache.set(id,{at:Date.now(),item,bytes:2*JSON.stringify(item).length+192});
        }
        let bytes=[...recommendationCardCache.values()].reduce((n,x)=>n+(x.bytes||0),0);
        while(recommendationCardCache.size>RECOMMENDATION_CARD_CACHE_LIMIT||bytes>(typeof RECOMMENDATION_CARD_BYTES==='number'?RECOMMENDATION_CARD_BYTES:24*1024*1024)){const id=recommendationCardCache.keys().next().value;bytes-=recommendationCardCache.get(id).bytes||0;recommendationCardCache.delete(id);}
      }
      for(const job of jobs)job.resolve();
    }catch(error){
      for(const job of jobs)job.reject(error);
    }finally{
      for(const job of jobs)if(recommendationCardInFlight.get(job.id)===job.promise)
        recommendationCardInFlight.delete(job.id);
      recommendationCardActive--;
      scheduleRecommendationCardFlush();
    }
  }finally{mfPerfEnd243?.();}}
  function queueRecommendationCard(id,generation,alive=null){
    const existing=recommendationCardInFlight.get(id);
    if(existing){existing.mfConsumers?.push(alive);return existing;}
    let resolve,reject;
    const promise=new Promise((ok,fail)=>{resolve=ok;reject=fail;});
    recommendationCardInFlight.set(id,promise);
    const consumers=[alive];promise.mfConsumers=consumers;
    recommendationCardQueue.push({id,generation,promise,resolve,reject,consumers});
    scheduleRecommendationCardFlush();
    return promise;
  }
  function recommendationCardUsable(id,entry,now=Date.now()){
    return !!entry&&now-entry.at<RECOMMENDATION_CARD_TTL_MS;
  }
  async function recommendationCards(ids,alive=null){
    const requested=[...new Set(ids.filter(validId).map(compactId))].slice(0,25);
    if(!requested.length)return [];
    if(typeof unitedRead==='function'){
      const result=await unitedRead('/home/recommendation-cards?ids='+encodeURIComponent(requested.join(',')),'GET');
      if(result!==undefined){if(alive&&!alive())throw Error('Zmieniono widok');return result;}
    }
    const now=Date.now();
    const missing=requested.filter(id=>{
      const saved=recommendationCardCache.get(id);
      return !(typeof recommendationCardUsable==='function'?recommendationCardUsable(id,saved,now):saved&&now-saved.at<RECOMMENDATION_CARD_TTL_MS);
    });
    const diag=globalThis.window?.MisioFlixDiagnosticSession;
    const diagGeneration=recommendationCardGeneration;
    const diagCache=!missing.length?'warm':missing.length===requested.length&&!missing.some(id=>recommendationCardInFlight.has(id))?'cold':'unknown';
    const diagEnd=diag?.start('recommendationCards',diagCache);
    if(diag?.isEnabled()){
      for(let i=0;i<requested.length-missing.length;i++)diag.cacheResult(true);
      for(let i=0;i<missing.length;i++)diag.cacheResult(false);
    }
    try{
      await Promise.all(missing.map(id=>queueRecommendationCard(id,diagGeneration,alive)));
      if(diagGeneration!==recommendationCardGeneration)throw new Error('Dane propozycji zostały odświeżone');
      const current=Date.now();
      return requested.filter(id=>typeof recommendationCardUsable==='function'?recommendationCardUsable(id,recommendationCardCache.get(id),current):recommendationCardCache.has(id)&&current-recommendationCardCache.get(id).at<RECOMMENDATION_CARD_TTL_MS).map(id=>recommendationCardCache.get(id).item);
    }finally{
      if(diagGeneration===recommendationCardGeneration)diagEnd?.();
    }
  }
  // v0.4.110: Clicking a genre rail opens its entire authorized catalog as
  // a paginated modal (all matched titles, same current random/latest order).
  // No new server endpoint, no MAL writes and no global route changes.
  async function currentLibraryListingOrder(row,mode){
    const libraryId=compactId(row.lib.id);
    if(mode==='finish'){
      const [facts,pool]=await Promise.all([finishFacts(),row.filtered?getLibraryFilterIndex(row.filtered).then(map=>map.get(libraryId)||[]):getRecommendationCatalog().then(c=>c.items.filter(item=>item.library_ids?.some(id=>compactId(id)===libraryId)))]);
      return finishOrdered(pool,facts);
    }
    return libraryOrderedPool(row,mode);
  }
  function openRecommendationListing(row,saved=null){
    if(!homeRoot?.isConnected||!row||(!saved&&!row.isLibrary&&(!row.ordered?.length||(row.mode==='recent'&&row.needsLoad))))return;
    closeSearch();
    const opener=document.activeElement;
    const {overlay,dialog,header,close,main:scroller}=createListingShell(row.genre,{label:(row.isLibrary?'Przefiltrowana biblioteka: ':'Wszystkie propozycje: ')+row.genre,dialogClass:'mf-home-recommendation-dialog'});
    const summary=own('p','mf-home-search-summary',
      'Wszystkie pasujące tytuły · '+(row.mode==='recent'?'Ostatnio oglądane':['random','latest'].includes(row.mode)?(row.mode==='random'?'Losowo':'Ostatnio dodane'):customSortLabel(row.mode)));
    const grid=nativeItemsContainer('mf-home-search-grid mf-home-recommendation-grid');
    const status=own('p','mf-home-search-status','Ładowanie pozycji…');
    const more=own('button','mf-home-button','Wczytaj kolejne');more.type='button';
    append(scroller,summary,grid,status,more);
    let ordered=window.MisioFlixUnitedViews?.mergeListingOrder([...row.ordered],saved?.randomOrder)||[...row.ordered]; // Current authorized membership, prior random draw.
    const recentMode=row.mode==='recent',listingMode=row.mode,libraryId=row.libId||null,sourceKey=row.section?.dataset?.mfGenreKey;
    const listingCards=(ids,aliveCheck)=>{const u=typeof unitedRuntime==='function'?unitedRuntime():null;return libraryId&&u?.store.ready()&&!u.dirty&&u.views.compatible(libraryId)?Promise.resolve(ids.map(id=>u.views.card(id,libraryId)).filter(Boolean)):recommendationCards(ids,aliveCheck);};
    const serial=epoch;
    const state={kind:row.isLibrary?'library':'proposal',opener,overlay,cleanup:null};
    let offset=0,loading=false,observer=null,orderReady=!row.loadOrdered,finished=false,virtual=null,listingGeneration=0,listingEntries=[],listingUpdateJob=0,listingUpdating=false,pendingListingChange=null;
    const renderListingCard=item=>{const card=recentMode?historyCard(item,true):makeCard(item);card.classList.add('mf-home-genre-card');return card;};
    state.returnView=()=>({kind:state.kind,sourceKey,libId:libraryId,filters:row.sourceRow?.filtered?{...row.sourceRow.filtered}:null,mode:listingMode,depth:offset,position:listingPosition(scroller,listingEntries),virtualPosition:virtual?.remember()||null,randomOrder:listingMode==='random'&&ordered.length<=30000?ordered.map(x=>compactId(x.id)):null});
    const alive=()=>activeSearch===state&&searchModal===overlay&&isCurrent(serial)&&overlay.isConnected;
    async function next(){
      if(!alive()||loading||finished||listingUpdating)return;
      const run=listingGeneration,u=typeof unitedRuntime==='function'?unitedRuntime():null,revision=u?.store.ready()?u.store.viewRevision():null;
      const current=()=>alive()&&run===listingGeneration&&(!revision||u.store.ready()&&!u.dirty&&u.store.viewRevision()===revision);
      loading=true;more.disabled=true;delete more.dataset.mfFeedRetry;
      status.textContent='Wczytywanie kolejnych pozycji…';
      try{
        if(!orderReady){
          const loaded=await row.loadOrdered();if(!current())return;
          for(const item of loaded)ordered.push(item);orderReady=true;
        }
        // Large library/proposal popouts share the bounded virtual window.
        // Keep the existing feed for short lists and non-grid compatibility CSS.
        if(ordered.length>=96&&getComputedStyle(grid).display==='grid'){
          const seen=new Set(),unique=ordered.filter(x=>{const id=compactId(x?.id);if(!validId(id)||seen.has(id))return false;seen.add(id);return true;});
          observer?.disconnect();observer=null;finished=true;listingEntries=[];
          grid.classList.add('mf-virtual-listing-grid');
          virtual=ownLibraryWindow(grid,more,status,alive,
            (ids,signal)=>listingCards(ids,()=>alive()&&!signal.aborted),
            ()=>{virtual.reset([]);status.textContent='Brak dostępu do pozycji.';},
            {metric:'listing',maxAge:RECOMMENDATION_CARD_TTL_MS,
              render:(item,poster)=>{const card=recentMode?historyCard(item,true,poster):renderPreparedCard(item,false,poster);card.classList.add('mf-home-genre-card');return card;},
              afterMount:recentMode?()=>globalThis.window?.MisioFlixPaintSearchHistory?.():null});
          virtual.reset(unique,listingVirtualPosition(saved));saved=null;return;
        }
        if(saved&&u?.store.ready()&&!u.dirty){
          const position=listingReturnPosition(saved);
          const depth=listingRestoreDepth(saved,ordered.map(r=>compactId(r.id)),24);
          const entries=ordered.slice(0,depth).map(r=>u.views.card(r.id,libraryId)).filter(Boolean).map(item=>({key:compactId(item.id),item}));
          listingEntries=reconcileListingCards(grid,listingEntries,entries,renderListingCard);
          offset=depth;finished=offset>=ordered.length;more.hidden=finished;more.textContent='Wczytaj kolejne';
          status.textContent='Wyświetlono '+listingEntries.length+' pozycji';
          restoreListingPosition(scroller,listingEntries,position);saved=null;
          if(recentMode)globalThis.window?.MisioFlixPaintSearchHistory?.();if(finished)observer?.disconnect();return;
        }
        let added=0,attempts=0;
        // One page of at most 24 IDs: match the authorization gate and server
        // recommendation-cards limit; skip removed/inaccessible entries safely.
        while(alive()&&offset<ordered.length&&added===0&&attempts<5){
          const ids=ordered.slice(offset,offset+24).map(x=>compactId(x.id));
          if(!ids.length)break;
          const start=offset;attempts++;
          const list=await listingCards(ids,current);
          if(!current())return;
          offset=start+ids.length;
          for(const item of (Array.isArray(list)?list:[])){
            const card=renderListingCard(item);
            // Keep the description in the DOM; profile appearance controls visibility.
            grid.appendChild(card);listingEntries.push({key:compactId(item.id),item,node:card});added++;
          }
        }
        if(!current())return;
        if(recentMode)globalThis.window?.MisioFlixPaintSearchHistory?.();
        const displayed=grid.querySelectorAll('.mf-home-card').length;
        status.textContent=displayed?
          'Wyświetlono '+displayed+' pozycji'+(offset<ordered.length?' · przewiń niżej po kolejne':' · koniec listy'):
          (offset<ordered.length?'Nie znaleziono dostępnych kafelków w tej partii.':'Brak dostępnych pozycji.');
        finished=offset>=ordered.length;more.hidden=finished;
        if(finished)observer?.disconnect();
        more.textContent='Wczytaj kolejne';
      }catch(e){
        if(!current())return;
        status.textContent='Nie udało się pobrać kolejnych pozycji.';
        more.hidden=false;more.textContent='Spróbuj ponownie';more.dataset.mfFeedRetry='1';
      }finally{
        if(run===listingGeneration){loading=false;more.disabled=false;}
      }
    }
    grid.addEventListener('click',e=>closeListingForDetails(state,e));
    mountListing(state,close);
    observer=bindListingFeed(scroller,more,next);
    state.applyUnitedGeneration=async(ids,headerChanged=false)=>{
      if(!alive())return;const u=unitedRuntime();if(!u?.store.ready()||u.dirty)return;
      const pending=pendingListingChange;pendingListingChange={ids:new Set([...(pending?.ids||[]),...ids]),headerChanged:!!(pending?.headerChanged||headerChanged)};
      const change=pendingListingChange,updateJob=++listingUpdateJob;listingUpdating=true;
      const revision=u.store.viewRevision();let updated=null;
      try{
      if(libraryId&&row.sourceRow&&u.views.compatible(libraryId)){
        try{updated=await currentLibraryListingOrder(row.sourceRow,listingMode);}catch{return;}
        if(!alive()||updateJob!==listingUpdateJob||!u.store.ready()||u.dirty||u.store.viewRevision()!==revision)return;
      }else if(sourceKey){const source=recommendationRows.get(sourceKey);if(source?.mode===listingMode)updated=authorizedProposalOrder(source,source.matching)??(!source.needsLoad||!['recent','finish'].includes(listingMode)?source.ordered:null);else if(!source&&recommendationInitialized)updated=[];}
      if(updated&&listingMode==='random')updated=window.MisioFlixUnitedViews.mergeListingOrder(updated,ordered.map(x=>compactId(x.id)));
      if(!alive()||updateJob!==listingUpdateJob||!u.store.ready()||u.dirty||u.store.viewRevision()!==revision)return;
      const visibleAffected=ordered.some(x=>change.ids.has(compactId(x.id)));if(!visibleAffected&&!change.headerChanged&&orderReady&&!loading&&(!updated||updated.length===ordered.length&&updated.every((x,i)=>compactId(x.id)===compactId(ordered[i].id)))){pendingListingChange=null;return;}
      const previousOffset=offset,position=listingPosition(scroller,listingEntries);
      listingGeneration++;loading=false;more.disabled=false;
      const previousOrder=ordered;
      ordered=(updated||ordered).map(x=>u.store.get(compactId(x.id))).filter(Boolean);
      if(virtual){const anchor=virtual.remember();virtual.invalidate?.(change.headerChanged?new Set([...previousOrder,...ordered].map(x=>compactId(x.id))):change.ids);virtual.reset(ordered,anchor,true,true);pendingListingChange=null;return;}
      offset=0;finished=false;orderReady=true;
      const count=Math.min(previousOffset||24,ordered.length);
      const entries=ordered.slice(0,count).map(row=>u.views.card(row.id,libraryId)).filter(Boolean).map(item=>({key:compactId(item.id),item}));
      listingEntries=reconcileListingCards(grid,listingEntries,entries,renderListingCard,change);
      if(recentMode)globalThis.window?.MisioFlixPaintSearchHistory?.();
      offset=count;finished=offset>=ordered.length;more.hidden=finished;restoreListingPosition(scroller,listingEntries,position);
      if(!finished){observer?.disconnect();observer=bindListingFeed(scroller,more,next);}
      status.textContent='Wyświetlono '+grid.querySelectorAll('.mf-home-card').length+' pozycji';pendingListingChange=null;
      }finally{if(updateJob===listingUpdateJob)listingUpdating=false;}
    };
    state.cleanup=()=>{observer?.disconnect();observer=null;virtual?.dispose();virtual=null;};
    void next();
  }
  function recommendationShelf(genre,items,fullPool=items,pinKey='genre:'+genre){
    const section=own('section','mf-home-shelf mf-home-genre-shelf');
    section.dataset.mfGenre=genre;
    const top=own('div','mf-home-shelf-heading mf-home-shelf-history-heading');
    // The heading is a real action: open the complete genre set, not just
    // the first twelve tiles. It uses the exact AND/OR result and current sort.
    const heading=own('h2');
    const headingButton=own('button','mf-home-genre-heading-link',genre);
    headingButton.type='button';headingButton.setAttribute('aria-label','Zobacz wszystkie propozycje: '+genre);
    heading.appendChild(headingButton);
    setShelfKey(section,pinKey);
    const controls=standardShelfControls(section,top,heading,{label:genre,scrollLabel:'Propozycje: '+genre,mode:'random',message:'Wczytywanie pozycji…'});
    const base=[...items].sort((a,b)=>String(b.date_added||'').localeCompare(String(a.date_added||'')));
    // Shuffle the complete preset, then restrict that order to the active filters.
    // The relative order of surviving titles remains stable until explicit shuffle.
    const eligible=new Set(items.map(item=>compactId(item.id)));
    const randomPool=typeof retainedRecommendationPool==='function'&&typeof retainedOrder!=='undefined'?retainedRecommendationPool(pinKey,fullPool,items):randomizeRecommendations(fullPool);
    const row={...controls,isGenre:true,genre,
      matching:items,randomPool,base,ordered:randomPool.filter(item=>eligible.has(compactId(item.id))),
      mode:'random',offset:0,hasMore:base.length>0,busy:false,generation:0,needsLoad:true,renderedCards:new Map()};
    connectShelfNavigation(row.scroll,row);
    headingButton.addEventListener('click',()=>openRecommendationListing(row));
    row.mfSyncSort=()=>syncShelfSort(row);
    const swap=mode=>{
      if(row.busy){row.mfSyncSort?.();return;}
      row.retainedRail=null;delete row.syncAnchor;delete row.syncScroll;const changedHistoryMode=(row.mode==='recent')!==(mode==='recent');
      row.mode=mode;
      if(changedHistoryMode){row.rail?.clear();row.renderedCards.clear();row.scroll.replaceChildren();}
      if(mode==='random')row.randomPool=randomizeRecommendations(row.randomPool);
      const eligible=new Set(row.base.map(item=>compactId(item.id)));
      row.ordered=mode==='random'?row.randomPool.filter(item=>eligible.has(compactId(item.id))):row.customFacts?customOrdered(row.base,mode,row.customFacts):mode==='recent'||mode==='finish'?[]:row.base;
      row.offset=0;row.hasMore=row.ordered.length>0;row.needsLoad=true;
      row.mfSyncSort();
      void loadRecommendationPage(row,true);
    };
    row.mfSwap=swap;connectShelfSort(row,swap);
    if(typeof restoreRailView==='function'&&restoreRailView(row)){row.ordered=row.mode==='random'?row.randomPool.filter(item=>eligible.has(compactId(item.id))):row.mode==='recent'||row.mode==='finish'?[]:row.base;row.hasMore=!!row.ordered.length;row.mfSyncSort();}
    return row;
  }
  async function loadRecommendationPage(row,reset){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('home.loadRecommendationPage');try{
    if(row.busy||!homeRoot?.isConnected||!row.section.isConnected)return;
    reset=reset||row.needsLoad===true;
    if(reset&&typeof restoreProposalPages==='function'&&restoreProposalPages(row))return;
    row.busy=true;
    const serial=epoch,generation=row.generation;
    const alive=()=>isCurrent(serial)&&row.section.isConnected&&row.generation===generation;
    row.renderedCards??=new Map();
    if(reset)row.rail?.clear();
    setShelfSortBusy(row,true);
    try{
      if(reset&&row.mode==='finish'){const facts=await (row.customFacts?carouselFacts():finishFacts());if(!alive())return;row.ordered=row.customFacts?customOrdered(row.base,'finish',facts):finishOrdered(row.base,facts);row.offset=0;}
      if(reset&&row.mode==='recent'&&row.customFacts){row.ordered=customOrdered(row.base,'recent',row.customFacts);row.offset=0;}
      if(reset&&row.mode==='recent'&&!row.customFacts){
        row.section.hidden=false;
        if(!row.renderedCards.size)row.scroll.replaceChildren(own('p','mf-home-empty','Ładowanie…'));
        const entries=await loadHistoryIndex();
        if(!alive())return;
        // Intersect the actual playback index with the existing authorized
        // genre/library/personal-filter pool. The index supplies chronological order.
        const eligible=new Set(row.base.map(item=>compactId(item.id)));
        row.ordered=entries.filter(entry=>eligible.has(compactId(entry.id)));
        row.offset=0;
      }
      if(reset){
        row.section.hidden=false;row.scroll.scrollLeft=0;
        // Only keep nodes in the requested first page while the API revalidates.
        const wanted=new Set(row.ordered.slice(0,SHELF_LIMIT).map(item=>compactId(item.id)));
        for(const [id,entry] of row.renderedCards){
          if(!wanted.has(id)){entry.node?.remove();row.renderedCards.delete(id);}
        }
        if(!row.renderedCards.size)row.scroll.replaceChildren(own('p','mf-home-empty','Ładowanie…'));
      }
      // Ten initially, 25 afterwards; the full eligible pool remains available.
      const batchLimit=reset?SHELF_LIMIT:SHELF_MORE_LIMIT;
      let added=0,tries=0;
      while(row.offset<row.ordered.length&&added===0&&tries<5){
        const batch=row.ordered.slice(row.offset,row.offset+batchLimit).map(x=>compactId(x.id));
        if(!batch.length)break;
        const pageStart=row.offset;
        row.offset+=batch.length;tries++;
        let list;
        try{list=await recommendationCards(batch,alive);}
        catch(error){if(alive())row.offset=pageStart;throw error;}
        if(!alive())return;
        const diagEnd=globalThis.window?.MisioFlixDiagnosticSession?.start('carouselRender');
        const nodes=[],nextCards=new Map();
        for(const item of (Array.isArray(list)?list:[])){
          const id=compactId(item.id);
          if(nextCards.has(id)||(!reset&&row.renderedCards.has(id)))continue;
          const previous=row.renderedCards.get(id);
          // Reuse only the same authorized, still-current cached tile object.
          let card=previous?.item===item?previous.node:null;
          if(!card){
            card=row.mode==='recent'?historyCard(item):makeCard(item);card.classList.add('mf-home-genre-card');
            // Keep the description in the DOM; profile appearance controls visibility.
          }
          const entry={item,node:card};row.rail?.record(card,item,row.mode,entry);nextCards.set(id,entry);nodes.push(card);added++;
        }
        if(reset){
          // Move only nodes whose position changes; keep the other DOM nodes,
          // their images, metadata decorators and event handlers intact.
          const keep=new Set(nodes);
          for(const child of Array.from(row.scroll.children))if(!keep.has(child))child.remove();
          nodes.forEach((card,index)=>{
            const current=row.scroll.children[index];
            if(current!==card)row.scroll.insertBefore(card,current||null);
          });
          row.renderedCards=nextCards;
          if(added){reset=false;row.needsLoad=false;}
        }else{
          for(const [id,entry] of nextCards){row.scroll.appendChild(entry.node);row.renderedCards.set(id,entry);}
        }
        row.rail?.sync();if(row.syncScroll!==undefined&&!row.syncAnchor){row.scroll.scrollLeft=row.syncScroll;delete row.syncScroll;}if(added&&typeof noteStartupRail==='function')noteStartupRail(row.scroll,2);diagEnd?.();
      }
      if(row.section.style)row.section.style.minHeight="";row.hasMore=row.offset<row.ordered.length;
      if(reset){row.scroll.replaceChildren();row.renderedCards.clear();}
      row.needsLoad=false;
      for(const stale of row.scroll.querySelectorAll('.mf-home-empty'))stale.remove();
      if(!row.scroll.querySelector('.mf-home-card') && !row.hasMore){
        if(row.mode==='recent')row.scroll.appendChild(own('p','mf-home-empty','Brak historii oglądania dla tego gatunku.'));
        else if(row.mode==='finish')row.scroll.appendChild(own('p','mf-home-empty','Brak rozpoczętych produkcji z potwierdzoną liczbą pozostałych odcinków.'));
        else row.section.hidden=true;
      }
    }catch(e){
      if(!alive())return;
      const msg=own('p','mf-home-empty','Nie udało się wczytać propozycji. ');
      const again=own('button','mf-home-button','Spróbuj ponownie');again.type='button';
      again.addEventListener('click',()=>loadRecommendationPage(row,row.needsLoad===true));
      msg.appendChild(again);
      if(reset){row.scroll.replaceChildren(msg);row.renderedCards.clear();row.needsLoad=true;}
      else row.scroll.appendChild(msg);
    }finally{
      if(alive()){
        row.busy=false;setShelfSortBusy(row,false);
        if(row.mode==='recent')globalThis.window?.MisioFlixPaintSearchHistory?.();
      }
    }
  }finally{mfPerfEnd243?.();}}
  // Home's own role-based library list is authoritative, including after
  // rename/move. Also guards against a stale authorized catalog snapshot.
  function recommendationIsAnime(item){
    return globalThis.MisioFlixCatalogRules.isAnime(item,recommendationAnimeIds);
  }
  // Filter the existing authorized catalog for each independently configured
  // AND/OR proposal. Status snapshot is fetched separately; no library/search cache changes.
  // Candidate arrays are immutable snapshots. Keep only the main candidate
  // lookup; smaller per-rail pools use their own short-lived maps.
  let indexedCandidatePool=null,indexedCandidateMap=null;
  let proposalGenreBaseline=null,proposalPredicateMemo=null;
  function selectMaterializedMembers(pool,ids,residual){
    let positions;
    if(pool===recommendationCandidates){
      if(indexedCandidatePool!==pool){indexedCandidatePool=pool;indexedCandidateMap=new Map(pool.map((row,index)=>[compactId(row.id),{row,index}]));}
      positions=indexedCandidateMap;
    }else positions=new Map(pool.map((row,index)=>[compactId(row.id),{row,index}]));
    const selected=[];
    for(const id of ids){const entry=positions.get(id);if(entry&&(!residual||residual(entry.row)))selected.push(entry);}
    return selected.sort((a,b)=>a.index-b.index).map(x=>x.row);
  }
  function indexedCarouselMembers(key,pool,predicate,signature,opts={}){
    const u=typeof unitedRuntime==='function'?unitedRuntime():null;
    if(!u?.store.ready()||u.dirty)return pool.filter(predicate);
    // Candidate pool can include only a subset of the authorized records; the
    // predicate always intersects with that live pool. Indexes contain IDs only.
    if(opts.serverKey){
      const serverIds=u.store.materialized?.(opts.serverKey,opts.definition||null);
      if(Array.isArray(serverIds))return selectMaterializedMembers(pool,serverIds,opts.residual);
    }
    // Materialized server membership always wins. Only memoize local predicates
    // whose complete cross-row dependencies are explicitly declared.
    let read=predicate;
    if(opts.memoDependency&&window.MisioFlixUnitedViews?.createProposalPredicateMemo){
      proposalPredicateMemo??=window.MisioFlixUnitedViews.createProposalPredicateMemo();
      read=proposalPredicateMemo.predicate(key,signature,pool.length,predicate,opts.memoDependency,u.store,epoch,u.store.stats().authorizationEpoch);
    }
    if(opts.volatile)return pool.filter(read);
    const candidates=new Map(pool.map(row=>[compactId(row.id),row]));
    const ids=u.store.view('carousel:'+window.MisioFlixUnited.sha256(key),{filter:row=>candidates.has(row.id)&&read(candidates.get(row.id)),version:signature,persistent:true,rowLocal:!!opts.rowLocal});
    const accepted=new Set(ids);return pool.filter(row=>accepted.has(compactId(row.id)));
  }
  function paintRecommendationSets(){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('home.paintRecommendationSets');try{
    const area=homeRoot?.querySelector('#mf-home-recommendations');
    if(!area||!recommendationInitialized)return;
    recommendationObserver?.disconnect();recommendationObserver=null;
    if(!recommendationPresets.length){
      for(const row of recommendationRows.values()){row.generation++;row.hasMore=false;row.rail?.clear();row.section.remove();}
      recommendationRows.clear();area.replaceChildren(own('p','mf-home-empty','Nie wybrano gatunków. Użyj przycisku 🎞️ Karuzele.'));return;
    }
    if(recommendationWatchMode!=='all'&&!recommendationWatchSnapshot){
      // Keep the existing DOM for keyed reuse, but never display an unverified result.
      for(const row of recommendationRows.values())row.section.hidden=true;
      const sections=new Set(Array.from(recommendationRows.values(),row=>row.section));
      for(const child of Array.from(area.children))if(!sections.has(child))child.remove();
      const message=own('p','mf-home-empty',recommendationWatchError
          ?'Nie udało się odczytać statusów oglądania. ':'Wczytywanie statusów oglądania…');
      if(recommendationWatchError){
        const retry=own('button','mf-home-button','Ponów');retry.type='button';
        retry.addEventListener('click',()=>void refreshRecommendationWatchStatuses());message.appendChild(retry);
      }
      area.appendChild(message);return;
    }
    // Evaluate all personal filters once, not once per configured preset.
    const isAnime=item=>globalThis.MisioFlixCatalogRules.isAnime(item,recommendationAnimeIds);
    const animeRoles=typeof recommendationAnimeIds==='undefined'?[]:[...recommendationAnimeIds].sort();
    const globalRules=JSON.stringify([recommendationIncludeAnime,recommendationAudioMode,recommendationSubtitlesMode,recommendationWatchMode,animeRoles]);
    const eligible=new Set(indexedCarouselMembers('eligible',recommendationCandidates,item=>{
      if(!recommendationIncludeAnime&&isAnime(item))return false;
      if(!recommendationHasRequestedAudio(item))return false;
      if(!recommendationHasRequestedSubtitles(item))return false;
      if(!recommendationHasRequestedWatchStatus(item))return false;
      return true;
    },globalRules,{rowLocal:recommendationWatchMode==='all',volatile:recommendationWatchMode!=='all',memoDependency:item=>recommendationWatchMode==='all'?null:recommendationWatchSnapshot?.get(compactId(item.id))}));
    const customPresets=recommendationPresets.filter(p=>p.definition);
    const needsPending=customPresets.some(p=>p.definition.pending==='yes');
    const immediate=customPresets.length&&typeof readUnitedCarouselFacts==='function'?readUnitedCarouselFacts(needsPending):null;
    const facts=immediate||(customPresets.length&&carouselFactsCache?.serial===epoch&&carouselFactsCache?.token===currentToken()&&Date.now()-carouselFactsCache.at<=60000?carouselFactsCache.data:null);
    if(customPresets.length&&(!facts||needsPending&&facts.pending===null&&!carouselFactsCache?.pendingSettled)){
      const serial=epoch,areaNow=area;
      const loading=carouselFacts(needsPending);const cache=carouselFactsCache;
      if(cache&&!cache.paintWaiting){cache.paintWaiting=true;loading.then(()=>{if(!isCurrent(serial)||carouselFactsCache!==cache)return;cache.pendingSettled=needsPending;cache.paintWaiting=false;paintRecommendationSets();}).catch(()=>{if(isCurrent(serial)&&areaNow.isConnected){cache.paintWaiting=false;const msg=own('p','mf-home-empty','Nie udało się wczytać własnych karuzel. '),retry=own('button','mf-home-button','Ponów');retry.type='button';retry.addEventListener('click',()=>{carouselFactsCache=null;clearFinishFacts();paintRecommendationSets();});msg.appendChild(retry);areaNow.appendChild(msg);}});}
    }
    const useCarouselLanguages=recommendationAudioMode==='default'&&recommendationSubtitlesMode==='default';
    const nextRows=new Map();
    let index=0;
    for(const preset of recommendationPresets){
      index++;
      const selected=preset.normalizedGenres;
      if(preset.definition){
        if(!facts||preset.definition.pending==='yes'&&facts.pending===null)continue;
        const definition=preset.definition,id=definition.key,matching=indexedCarouselMembers('custom:'+id,recommendationCandidates,item=>eligible.has(item)&&customDefinitionMatches(definition,item,facts,recommendationGenresById.get(compactId(item.id)),isAnime(item)),JSON.stringify([globalRules,definition,new Date().getTimezoneOffset()]),{volatile:true,serverKey:id,definition,residual:item=>eligible.has(item),memoDependency:Array.isArray(definition.ranges?.days)?null:item=>customMembershipDependency(definition,item,facts,recommendationGenresById.get(compactId(item.id)),eligible.has(item))});
        if(!matching.length)continue;
        let row=recommendationRows.get(id);const signature=JSON.stringify(definition);
        if(row&&row.customSignature!==signature){row.generation++;row.section.remove();row=null;}
        if(row){const changed=row.customFacts!==facts;row.customFacts=facts;updateRecommendationRow(row,matching,changed);}
        else{row=recommendationShelf(definition.name,matching,matching,id);row.customSignature=signature;row.customFacts=facts;row.mode=(typeof homeViewSaved==='function'&&homeViewSaved()?.rails.get(id)?.mode)||definition.sort||'random';row.ordered=row.mode==='random'?row.randomPool:customOrdered(matching,row.mode,facts);row.hasMore=!!row.ordered.length;row.mfSyncSort?.();const edit=own('button','mf-home-button','✎');edit.type='button';edit.setAttribute('aria-label','Edytuj '+definition.name);edit.addEventListener('click',()=>{openGenrePicker(id);});row.finish?.parentNode?.insertBefore(edit,row.finish);row.customSort=own('select','mf-custom-sort');row.customSort.setAttribute('aria-label','Sortowanie '+definition.name);for(const [v,t] of customSortOptions){const opt=own('option','',t);opt.value=v;row.customSort.appendChild(opt);}row.customSort.value=row.mode;row.customSort.addEventListener('change',()=>row.mfSwap?.(row.customSort.value));row.finish?.parentNode?.insertBefore(row.customSort,row.finish);}
        if(['finish','recent','oldest-played'].includes(definition.sort)&&row.mode===definition.sort&&!row.ordered.length){row.generation++;row.section.remove();continue;}
        commitPartialProposal(unitedState,row,id);
        row.section.dataset.mfGenreKey=id;nextRows.set(id,row);continue;
      }
      if(!selected.length)continue;
      // Genre/library rules are immutable for the lifetime of this catalog.
      // Compute their intersection once; only personal filters change on Home.
      const activeUnited=typeof unitedRuntime==='function'?unitedRuntime():null;
      const serverGenre=activeUnited?.store.ready()&&!activeUnited.dirty?activeUnited.store.materialized?.(genrePinKey(preset)):null;
      if(Array.isArray(serverGenre)){
        preset.candidatePool=selectMaterializedMembers(recommendationCandidates,serverGenre);
      }
      if(!preset.candidatePool){
        const allowed=preset.allLibraries===false?new Set(preset.libraryIds):null;
        const excluded=preset.allLibraries!==false&&preset.excludedLibraryIds.length
          ?new Set(preset.excludedLibraryIds):null;
        preset.candidatePool=indexedCarouselMembers("genre-base:"+genrePinKey(preset),recommendationCandidates,item=>{
          if(allowed){
            if(!Array.isArray(item.library_ids)||!item.library_ids.some(id=>allowed.has(compactId(id))))return false;
          }else if(excluded&&Array.isArray(item.library_ids)&&item.library_ids.length){
            if(item.library_ids.every(id=>excluded.has(compactId(id))))return false;
          }
          const genres=recommendationGenresById.get(compactId(item.id));
          if(!genres)return false;
          return globalThis.MisioFlixCatalogRules.genresMatch(genres,preset.matchAll?{and:selected}:{or:selected});
        },JSON.stringify([selected,preset.matchAll,preset.allLibraries,preset.libraryIds,preset.excludedLibraryIds,animeRoles]),{serverKey:genrePinKey(preset),memoDependency:item=>recommendationGenresById.get(compactId(item.id))});
      }
      // Any explicit global language selection replaces the entire saved
      // language filter. Only when BOTH controls are default is saved OR used.
      const inherited=useCarouselLanguages&&preset.languageSelection?.length!==4?(preset.languageSelection||[]):[];
      const savedLanguages=activeUnited?.store.ready()?activeUnited.store.header().carouselRules?.genreLanguages?.[genrePinKey(preset)]:null;
      const sameLanguages=inherited.length&&Array.isArray(savedLanguages)&&JSON.stringify([...savedLanguages].sort())===JSON.stringify([...inherited].sort());
      const matching=indexedCarouselMembers("genre-final:"+genrePinKey(preset),preset.candidatePool,item=>eligible.has(item)&&(!inherited.length||inherited.some(key=>proposalTrackMatches(item,key))),JSON.stringify([globalRules,selected,preset.matchAll,preset.allLibraries,preset.libraryIds,preset.excludedLibraryIds,inherited]),{volatile:recommendationWatchMode!=='all',serverKey:sameLanguages?'genre-lang:'+genrePinKey(preset):!inherited.length?genrePinKey(preset):null,residual:item=>eligible.has(item),memoDependency:item=>eligible.has(item)});
      if(!matching.length)continue;
      const heading=preset.genres.join(preset.matchAll?' + ':' / ');
      const id=preset.personalRowId||'proposal-'+index;
      let row=recommendationRows.get(id);
      if(row)updateRecommendationRow(row,matching);
      else row=recommendationShelf(heading,matching,preset.candidatePool,genrePinKey(preset));
      commitPartialProposal(unitedState,row,genrePinKey(preset));
      row.section.dataset.mfGenreKey=id;
      nextRows.set(id,row);
    }
    for(const [id,row] of recommendationRows){
      if(!nextRows.has(id)){row.generation++;row.hasMore=false;row.rail?.clear();row.section.remove();}
    }
    recommendationRows=nextRows;
    const sections=preferenceOrder(Array.from(nextRows.values(),row=>row.section),section=>section.dataset.mfPin);
    const keep=new Set(sections);
    for(const child of Array.from(area.children))if(!keep.has(child))child.remove();
    sections.forEach((section,i)=>{
      const current=area.children[i];
      if(current!==section)area.insertBefore(section,current||null);
    });
    for(const row of nextRows.values())if(row.partialProposalAdopted){
      delete row.partialProposalAdopted;row.rail?.sync();
      if(row.syncScroll!==undefined){row.scroll.scrollLeft=row.syncScroll;delete row.syncScroll;}
      noteStartupRail(row.scroll,2);
      globalThis.window?.MisioFlixDiagnosticSession?.united?.('preview-proposal-adopted',{rows:row.offset});
      const demand=row.partialProposalDemand,state=unitedState,generation=row.generation;delete row.partialProposalDemand;
      if(demand&&row.hasMore)queueMicrotask(()=>{if(unitedState===state&&unitedSessionAlive(state)&&state.store.ready()&&!state.dirty&&
        row.generation===generation&&row.section.isConnected&&!row.needsLoad&&shelfCanPage(row))void shelfNextPage(row);});
    }
    clearPartialProposalNodes(unitedState,true);
    syncPinButtons();if(typeof restoreHomePositionSoon==='function')restoreHomePositionSoon();
    if(!recommendationRows.size){
      if(customPresets.length){area.appendChild(own('p','mf-home-empty',!facts||needsPending&&facts.pending===null&&!carouselFactsCache?.pendingSettled?'Wczytywanie własnych karuzel…':needsPending&&facts.pending===null?'Brak dostępnego stanu MAL dla wybranych karuzel.':'Brak wyników dla aktywnych karuzel i filtrów.'));return;}
      if(homePreferences.genres!==null&&!homePreferences.genres.length)area.appendChild(own('p','mf-home-empty','Nie wybrano gatunków. Użyj przycisku 🎞️ Karuzele.'));
      else if(recommendationWatchMode!=='all')area.appendChild(own('p','mf-home-empty','Brak propozycji dla wybranego stanu oglądania i aktywnych filtrów.'));
      else if((recommendationAudioMode==='pl'&&recommendationCandidates.some(item=>!proposalTrackKnown(item,'pl_audio'))) ||
         (recommendationAudioMode==='original'&&recommendationCandidates.some(item=>!proposalTrackKnown(item,'other_audio'))) ||
         (recommendationSubtitlesMode==='pl'&&recommendationCandidates.some(item=>!proposalTrackKnown(item,'pl_subtitles'))) ||
         (recommendationSubtitlesMode==='other'&&recommendationCandidates.some(item=>!proposalTrackKnown(item,'other_subtitles'))) ||
         (useCarouselLanguages&&recommendationPresets.some(p=>p.languageSelection?.length&&p.languageSelection.length!==4&&recommendationCandidates.some(item=>p.languageSelection.some(key=>!proposalTrackKnown(item,key))))))
        area.appendChild(own('p','mf-home-empty',
          'Brak propozycji z potwierdzonymi ścieżkami audio lub napisami. Odśwież bazę języków w ustawieniach MisioFlixa albo wybierz „Wszystkie”.'));
      return;
    }
    // Hydrate only new/changed rows. Old queued callbacks cannot load a new row.
    if(typeof IntersectionObserver==='function'){
      const observer=new IntersectionObserver(entries=>{const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.observerStart?.('home.IntersectionObserver.2',entries);try{
        if(recommendationObserver!==observer)return;
        for(const entry of entries){
          if(!entry.isIntersecting)continue;
          observer.unobserve(entry.target);
          const row=recommendationRows.get(entry.target.dataset.mfGenreKey);
          if(row?.section===entry.target&&row.needsLoad&&!row.busy)void loadRecommendationPage(row,true);
        }
      }finally{mfPerfEnd243?.();}},{rootMargin:'400px 0px'});
      recommendationObserver=observer;
      for(const row of recommendationRows.values())if(row.needsLoad&&!row.busy)observer.observe(row.section);
    }else for(const row of recommendationRows.values())if(row.needsLoad&&!row.busy)void loadRecommendationPage(row,true);
  }finally{mfPerfEnd243?.();}}
  function authorizedProposalOrder(row,matching){
    const u=typeof unitedRuntime==='function'?unitedRuntime():null;
    if(!u?.store.ready()||u.dirty)return null;
    if(row.mode==='random')return null;
    if(row.customFacts)return customOrdered(matching,row.mode,row.customFacts);
    if(row.mode==='finish'){
      const facts=readUnitedFinishFacts();return facts?finishOrdered(matching,facts):null;
    }
    if(row.mode==='recent'){
      const history=readUnitedHistoryIndex();if(!history)return null;
      const eligible=new Set(matching.map(item=>compactId(item.id)));
      return history.filter(entry=>eligible.has(compactId(entry.id)));
    }
    return null;
  }
  function updateRecommendationRow(row,matching,factsChanged=false){
    // An unchanged candidate set needs no re-render unless its authorization
    // cache has expired or been explicitly invalidated (e.g. MAL update).
    const now=Date.now();
    const fresh=(id,entry)=>{
      const unified=typeof unitedRuntime==='function'?unitedRuntime():null;
      if(unified?.store.ready()&&!unified.dirty)return unified.views.card(id)===entry.item;
      const cached=recommendationCardCache.get(id);
      return cached?.item===entry.item&&(typeof recommendationCardUsable==='function'?recommendationCardUsable(id,cached,now):cached&&now-cached.at<RECOMMENDATION_CARD_TTL_MS);
    };
    const sameMatching=row.matching.length===matching.length&&row.matching.every((item,i)=>item===matching[i]);
    const syncing=typeof startupSyncApplying!=='undefined'&&startupSyncApplying;
    const ranked=(syncing||factsChanged)?authorizedProposalOrder(row,matching):null;
    const sameRank=!ranked||ranked.length===row.ordered.length&&ranked.every((item,i)=>compactId(item.id)===compactId(row.ordered[i]?.id));
    const needsRank=['recent','finish'].includes(row.mode);
    if(sameMatching&&sameRank&&(!factsChanged||ranked||row.mode==='random')&&(!syncing||!needsRank||ranked)&&
      !row.section.hidden&&Array.from(row.renderedCards).every(([id,entry])=>fresh(id,entry))){if(ranked)row.ordered=ranked;return;}
    const unified=typeof unitedRuntime==='function'?unitedRuntime():null;
    const selective=syncing&&unified?.store.ready()&&!unified.dirty&&row.rail?.reconcile&&!row.needsLoad&&
      (!needsRank||ranked!==null)&&(!row.busy||row.renderedCards.size>0);
    // An in-flight append advanced offset optimistically. Only retain the
    // materialized depth; its superseded response is guarded by generation.
    const loadedDepth=row.busy?row.renderedCards.size:row.offset;
    if(typeof startupSyncApplying!=='undefined'&&startupSyncApplying)row.syncScroll=row.scroll.scrollLeft;
    row.matching=matching;
    row.generation++; // invalidate ANY in-flight page before touching its state
    row.busy=false;row.needsLoad=true;setShelfSortBusy(row,false);
    row.base=[...matching].sort((a,b)=>String(b.date_added||'').localeCompare(String(a.date_added||'')));
    const eligible=new Set(matching.map(item=>compactId(item.id)));
    if(row.customFacts||(typeof startupSyncApplying!=='undefined'&&startupSyncApplying)){
      const current=new Map(matching.map(item=>[compactId(item.id),item]));
      const known=new Set(row.randomPool.map(item=>compactId(item.id)));
      if(typeof startupSyncApplying!=='undefined'&&startupSyncApplying){const present=new Set(recommendationCandidates.map(item=>compactId(item.id)));row.randomPool=row.randomPool.map(item=>current.get(compactId(item.id))||item).filter(item=>present.has(compactId(item.id)));}
      row.randomPool.push(...randomizeRecommendations(matching.filter(item=>!known.has(compactId(item.id)))));
    }
    row.ordered=ranked??(row.mode==='random'?row.randomPool.filter(item=>eligible.has(compactId(item.id))):row.customFacts?customOrdered(matching,row.mode,row.customFacts):row.mode==='recent'||row.mode==='finish'?row.ordered.filter(item=>eligible.has(compactId(item.id))):row.base);
    if(selective){
      const depth=Math.min(row.ordered.length,Math.max(SHELF_LIMIT,loadedDepth));
      const cards=row.ordered.slice(0,depth).map(item=>unified.views.card(compactId(item.id)));
      if(cards.every(Boolean)){
        const rendered=row.rail.reconcile(cards,row.mode);
        if(rendered){
          row.renderedCards=rendered;row.offset=depth;row.hasMore=depth<row.ordered.length;
          row.needsLoad=false;row.retainedRail=null;row.section.hidden=false;
          if(!depth&&needsRank)row.scroll.appendChild(own('p','mf-home-empty',row.mode==='recent'?'Brak historii oglądania dla tego gatunku.':'Brak rozpoczętych produkcji z potwierdzoną liczbą pozostałych odcinków.'));
          if(row.mode==='recent')globalThis.window?.MisioFlixPaintSearchHistory?.();return;
        }
      }
    }
    row.rail?.clear();
    row.offset=0;row.hasMore=row.ordered.length>0;row.section.hidden=false;row.scroll.scrollLeft=0;
    const wanted=new Set(row.ordered.slice(0,SHELF_LIMIT).map(item=>compactId(item.id)));
    // Remove nonmatching and expired tiles synchronously, even for offscreen rows.
    // Reuse visible nodes only while their authorization cache entry is current.
    for(const [id,entry] of row.renderedCards){
      if(!wanted.has(id)||!fresh(id,entry)){
        entry.node?.remove();row.renderedCards.delete(id);
      }
    }
    for(const stale of row.scroll.querySelectorAll('.mf-home-empty'))stale.remove();
    if(!row.renderedCards.size)row.scroll.appendChild(own('p','mf-home-empty','Ładowanie…'));
  }
  // Retain view state and order; only United can authorize retained proposal cards.
  let startupSyncApplying=false,startupSyncMutation=0;
  let retainedOrder=null,retainedView=null;
  const STARTUP_RECHECK_MS=60000; // Scoped native shelf only.
  let homePositionPending=null,homePositionFrame=0,homePositionObserver=null,homePositionTimer=0,homePositionCancel=null;
  function homeViewport(){
    for(let n=homeRoot?.parentElement;n&&n!==document.body&&n!==document.documentElement;n=n.parentElement)if(/^(auto|scroll|overlay)$/.test(getComputedStyle(n).overflowY)&&n.clientHeight>0)return {node:n,top:n.getBoundingClientRect().top+n.clientTop};
    return {node:window,top:0};
  }
  function rememberHomePosition(){
    if(!homeRoot?.isConnected)return null;const v=homeViewport();
    const sections=[...homeRoot.querySelectorAll("#mf-home-rows > [data-mf-pin],#mf-home-recommendations > [data-mf-pin]")].filter(n=>n.getClientRects().length&&n.getBoundingClientRect().height>0);
    const heights=new Map(sections.map(n=>[n.dataset.mfPin,n.getBoundingClientRect().height]));
    const viewportBottom=v.node===window?window.innerHeight:v.top+v.node.clientHeight;
    const index=sections.findIndex(n=>{const r=n.getBoundingClientRect();return r.bottom>v.top&&r.top<viewportBottom;});
    const anchor=index<0?null:sections[index];
    const neighbors=anchor?window.MisioFlixUnitedViews?.captureViewAnchor?.(sections.map(n=>n.dataset.mfPin),index,0):null;
    const offsets=new Map((neighbors?.neighbors||[]).map(({key})=>[key,sections.find(n=>n.dataset.mfPin===key).getBoundingClientRect().top-v.top]));
    return {key:anchor?.dataset.mfPin||null,offset:anchor?anchor.getBoundingClientRect().top-v.top:0,y:v.node===window?window.scrollY:v.node.scrollTop,heights,neighbors,offsets};
  }
  function stopHomePositionRestore(){
    homePositionPending=null;if(homePositionFrame)cancelAnimationFrame(homePositionFrame);homePositionFrame=0;
    homePositionObserver?.disconnect();homePositionObserver=null;clearTimeout(homePositionTimer);homePositionTimer=0;
    if(homePositionCancel){for(const name of ['wheel','touchstart','pointerdown','keydown'])window.removeEventListener(name,homePositionCancel,true);homePositionCancel=null;}
  }
  function beginHomePositionRestore(){
    if(!homePositionPending)return;
    homePositionCancel=()=>stopHomePositionRestore();
    for(const name of ['wheel','touchstart','pointerdown','keydown'])window.addEventListener(name,homePositionCancel,{capture:true,passive:true});
    // A few startup layout changes may shift the reserved anchor; observe
    // only during restoration, never fight the user's own navigation.
    if(typeof ResizeObserver==='function'){homePositionObserver=new ResizeObserver(()=>restoreHomePositionSoon());homePositionObserver.observe(homeRoot);}
    // Wait for the first usable layout, then bound its correction window.
    homePositionTimer=setTimeout(()=>stopHomePositionRestore(),15000);
    restoreHomePositionSoon();
  }
  function restoreHomePositionSoon(){
    if(!homePositionPending||homePositionFrame)return;
    homePositionFrame=requestAnimationFrame(()=>{homePositionFrame=0;const p=homePositionPending;
      if(!p||!isCurrent(p.serial))return;
      const container=homeRoot.querySelector(homeViewSaved()?.mode==='libraries'?'#mf-home-rows':'#mf-home-recommendations');
      if(!container||container.hidden)return;
      const sections=[...container.children].filter(n=>n.dataset.mfPin);
      if(!sections.length&&!p.settled)return;
      // Reserve earlier rail heights once. Later observations must not
      // reinstate a reservation that an authorized empty rail has cleared.
      p.reserved??=new Set();
      for(const section of sections){const key=section.dataset.mfPin,h=p.position.heights.get(key);if(!p.reserved.has(key)){p.reserved.add(key);if(h&&!section.querySelector('.mf-home-card'))section.style.minHeight=h+'px';}}
      const v=homeViewport();
      let anchor=sections.find(n=>n.dataset.mfPin===p.position.key);
      if(!anchor&&p.position.key&&!p.settled)return;
      if(!anchor&&p.position.neighbors){const resolved=window.MisioFlixUnitedViews?.resolveViewAnchor?.(p.position.neighbors,sections.map(n=>n.dataset.mfPin));if(resolved)anchor=sections[resolved.index];}
      if(!p.applied){p.applied=true;clearTimeout(homePositionTimer);homePositionTimer=setTimeout(()=>stopHomePositionRestore(),3000);}
      if(anchor){const offset=p.position.offsets?.get(anchor.dataset.mfPin)??p.position.offset;const dy=anchor.getBoundingClientRect().top-v.top-offset;if(Math.abs(dy)>.5){if(v.node===window)window.scrollBy(0,dy);else v.node.scrollTop+=dy;}}
      else if(v.node===window)window.scrollTo(0,p.position.y);else v.node.scrollTop=p.position.y;
    });
  }
  function rememberHomeView(){
    if(!homeRoot?.isConnected||!registryIdentity()||homeViewIdentity!==registryIdentity()||owner!==currentToken())return;
    const rails=new Map();for(const row of [...rows.values(),...recommendationRows.values()]){const key=row.section?.dataset?.mfPin;if(!key)continue;
      const depth=row.isGenre&&row.busy?row.renderedCards?.size||0:row.offset||0;
      const saved={mode:row.mode,scroll:row.syncScroll??row.scroll?.scrollLeft??0,anchor:row.rail?.remember?.()||null,depth};
      rails.set(key,saved);
    }
    retainedView={identity:registryIdentity(),scope:catalogFullKey('proposals'),mode:homeRoot.querySelector('.mf-home-content-mode-toggle')?.dataset.mfHomeMode||'recommendations',anime:recommendationIncludeAnime,audio:recommendationAudioMode,subtitles:recommendationSubtitlesMode,watch:recommendationWatchMode,libraryFilters:{...libraryFilters},rails,position:rememberHomePosition(),mutation:startupSyncMutation};
  }
  function homeViewSaved(){return typeof registryIdentity==='function'&&retainedView?.identity===registryIdentity()&&retainedView.scope===catalogFullKey('proposals')?retainedView:null;}
  function restoreRailView(row){const saved=homeViewSaved()?.rails.get(row.section?.dataset?.mfPin);if(saved){row.mode=saved.mode||row.mode;row.syncScroll=saved.scroll;row.syncAnchor=saved.anchor;row.retainedRail=saved;return true;}return false;}

  const HOME_SHELF_BYTES=8*1024*1024; // bounded retained loaded pages; no navigation/idle eviction
  const retainedShelves=new Map();let retainedShelfBytes=0;
  function dropRetainedShelf(id){const old=retainedShelves.get(id);if(old){retainedShelfBytes-=old.bytes;retainedShelves.delete(id);}}
  function clearRetainedHome(preserveListing=false){stopHomePositionRestore();if(!preserveListing){retainedListing=null;retainedCollections=null;listingPlayerSeason=null;clearTimeout(listingPlaybackTimer);listingReturnJob++;}retainedOrder=null;retainedView=null;retainedShelfAccess=null;retainedShelves.clear();retainedShelfBytes=0;}
  function trimRetainedHome(){
    const identity=registryIdentity(),scope=catalogFullKey('proposals');
    for(const [id,entry] of retainedShelves)if(entry.identity!==identity||entry.scope!==scope)dropRetainedShelf(id);
  }
  function restoreProposalPages(row){
    const saved=row.retainedRail,view=homeViewSaved();
    const unified=typeof unitedRuntime==='function'?unitedRuntime():null;
    const authorized=unified?.store.ready()&&!unified.dirty;
    if(!saved?.depth||!authorized||!row.rail||saved.mode!==row.mode||!view)return false;
    const candidates=new Map(row.base.map(item=>[compactId(item.id),item]));
    // Recompute the rank from the authorized generation, including history
    // and finish facts. Retained IDs are a position hint, never a membership grant.
    const expected=authorizedProposalOrder(row,row.matching)||(!['recent','finish'].includes(row.mode)?row.ordered:null);
    if(!Array.isArray(expected))return false;
    const keys=expected.map(x=>compactId(x.id));
    const exact=window.MisioFlixUnitedViews.resolveViewAnchor(saved.anchor,keys);
    const depth=Math.min(expected.length,Math.max(SHELF_LIMIT,saved.depth,exact?exact.index+SHELF_LIMIT:0));
    const items=[];for(const id of keys.slice(0,depth)){const item=unified.views.card(id);if(!candidates.has(id)||!item)return false;items.push(item);}
    row.section.style.minHeight="";row.ordered=expected;row.offset=depth;row.hasMore=row.offset<row.ordered.length;row.needsLoad=false;row.section.hidden=false;
    row.renderedCards=new Map(items.map(item=>[compactId(item.id),{item,node:null}]));
    row.rail.hydrate(items,row.mode,row.renderedCards);row.retainedRail=null;
    if(!items.length)row.scroll.appendChild(own('p','mf-home-empty','Brak pozycji dla aktualnych warunków.'));
    if(typeof noteStartupRail==='function')noteStartupRail(row.scroll,2);
    restoreHomePositionSoon();return true;
  }
  function retainedRecommendationPool(key,pool,eligible=null){
    const u=unitedState,preview=u?.partialProposalOrders;
    if(preview&&u.store.ready()&&!u.dirty){
      const ids=preview.orders.get(key);preview.orders.delete(key);
      if(preview.revision===u.store.revision()&&ids){
        const adopted=Array.isArray(ids)?window.MisioFlixUnitedViews.adoptProposalOrder(pool,ids):
          window.MisioFlixUnitedViews.adoptSeededProposalOrder(pool,eligible,ids,window.MisioFlixUnited.sha256);
        if(adopted)return adopted;
      }
    }
    const saved=retainedOrder;
    if(!saved||saved.identity!==registryIdentity()||saved.scope!==catalogFullKey('proposals'))return randomizeRecommendations(pool);
    const prior=saved.orders.get(key);if(!prior)return randomizeRecommendations(pool);
    const remaining=new Map(pool.map(row=>[compactId(row.id),row])),ordered=[];
    for(const id of prior){const row=remaining.get(id);if(row){ordered.push(row);remaining.delete(id);}}
    return ordered.concat(randomizeRecommendations([...remaining.values()]));
  }
  function rememberHomeOrder(job){
    const orders=new Map();let total=0;
    for(const row of recommendationRows.values()){
      const key=row.section?.dataset?.mfPin,ids=row.randomPool?.map(x=>compactId(x.id));
      if(!key||!ids?.length||total+ids.length>30000)continue;
      total+=ids.length;orders.set(key,ids);
    }
    retainedOrder={identity:job.identity,scope:job.scope,at:Date.now(),orders};
  }
  function invalidateHomeCards(ids=null){
    sharedCardGeneration++;
    if(!ids){clearSharedCards();clearRecommendationCardCache();retainedShelves.clear();retainedShelfBytes=0;return;}
    for(const id of ids){recommendationCardCache.delete(id);dropSharedCard(id);recommendationCardInFlight.delete(id);}
    for(let i=recommendationCardQueue.length-1;i>=0;i--)if(ids.has(recommendationCardQueue[i].id)){const [task]=recommendationCardQueue.splice(i,1);task.resolve();}
    for(const [lib,entry] of retainedShelves)if(entry.data.items.some(item=>ids.has(compactId(item.id))))dropRetainedShelf(lib);
  }
  function shelfRetentionKey(row,mode=row.mode){return row.lib.id+'|'+mode+'|'+JSON.stringify(row.filtered||null);}
  let retainedShelfAccess=null;
  function startRetainedShelfAccess(serial,requested){
    const identity=registryIdentity(),scope=catalogFullKey('proposals');
    if(!identity||!scope)return null;
    if(retainedShelfAccess?.serial!==serial||retainedShelfAccess.identity!==identity||retainedShelfAccess.scope!==scope)retainedShelfAccess={serial,identity,scope,reads:new Map()};
    const reads=retainedShelfAccess.reads,groups={},covered=new Map();let total=0;
    for(const row of requested){const key=shelfRetentionKey(row),entry=retainedShelves.get(key);
      if(!entry?.data.items.length||entry.unitedRevision||entry.identity!==identity||entry.scope!==scope||reads.get(key)?.covered.get(key)===entry)continue;
      const group=groups[entry.lib]||(groups[entry.lib]={});
      const add=entry.data.items.filter(item=>!Object.prototype.hasOwnProperty.call(group,compactId(item.id)));
      if(total+add.length>6000){if(!Object.keys(group).length)delete groups[entry.lib];continue;}
      for(const item of add)group[compactId(item.id)]=item.type;
      total+=add.length;covered.set(key,entry);
    }
    if(!Object.keys(groups).length)return reads;
    const mutation=startupSyncMutation,entry={identity,scope,serial,covered,mutation,promise:null};
    entry.promise=request('/catalog/shelf-access','POST',{groups},18000).then(answer=>{
      if(!isCurrent(serial)||identity!==registryIdentity()||mutation!==startupSyncMutation||!validId(answer?.profile)||compactId(answer.profile)!==currentUserId()||!Array.isArray(answer.libraries)||!answer.allowed||typeof answer.allowed!=='object')return null;
      return answer;
    }).catch(()=>null);
    for(const key of covered.keys())reads.set(key,entry);
    return reads;
  }
  function rememberInitialShelf(row,data,mode,start){
    const identity=registryIdentity(),scope=catalogFullKey('proposals');
    if(!identity||!scope||!isCurrent(epoch)||!row.section?.isConnected||!Array.isArray(data?.items)||data.items.some(item=>!validId(item?.id)||!['Movie','Series','BoxSet'].includes(item.type)))return;
    const key=shelfRetentionKey(row,mode),prior=start===0?null:row.retainedShelf;
    if(start!==0&&(!prior||prior.key!==key||prior.data.nextStartIndex!==start))return;
    const u=typeof unitedRuntime==='function'?unitedRuntime():null;
    const unified=!!(u?.store.ready()&&!u.dirty&&u.views.compatible(row.lib.id)&&data.items.every(item=>u.views.card(compactId(item.id),row.lib.id)===item));
    if(prior&&(!!prior.unitedRevision!==unified||unified&&prior.unitedRevision!==u.store.viewRevision()))return;
    const items=[...(prior?.data.items||[]),...data.items.map(item=>unified?{id:compactId(item.id),type:item.type}:item)];
    const nextStartIndex=Number.isInteger(data.nextStartIndex)&&data.nextStartIndex>start?data.nextStartIndex:start+data.items.length;
    const saved={items,nextStartIndex,hasMore:!!data.hasMore&&!!data.items.length};
    const ordered=mode==='finish'?row.finishOrder:row.filtered?row.filteredOrder:row.historyRows;
    const source=Array.isArray(ordered)?unified?ordered.map(x=>compactId(x.id)):ordered:null;
    const bytes=2*JSON.stringify({saved,source}).length+items.length*64;
    if(bytes>HOME_SHELF_BYTES)return;
    const entry={key,lib:row.lib.id,identity,scope,unitedRevision:unified?u.store.viewRevision():null,at:Date.now(),mutation:startupSyncMutation,languageRevision:languageIndexRevision,data:saved,source,bytes,mode};
    dropRetainedShelf(key);retainedShelves.set(key,entry);retainedShelfBytes+=bytes;row.retainedShelf=entry;
    while(retainedShelves.size>128||retainedShelfBytes>HOME_SHELF_BYTES)dropRetainedShelf(retainedShelves.keys().next().value);
  }
  async function restoreRetainedShelf(row){
    if(row.loaded||row.busy||!row.section?.isConnected)return false;
    const key=shelfRetentionKey(row),entry=retainedShelves.get(key),serial=epoch;
    if(!entry||!entry.data.items.length||entry.identity!==registryIdentity()||entry.scope!==catalogFullKey('proposals'))return false;
    const u=typeof unitedRuntime==='function'?unitedRuntime():null;
    if(entry.unitedRevision&&!(u?.store.ready()&&!u.dirty&&u.views.compatible(entry.lib)))return false;
    if(u?.store.ready()&&!u.dirty&&u.views.compatible(entry.lib)&&entry.unitedRevision===u.store.viewRevision()){
      const cards=entry.data.items.map(x=>u.views.card(x.id,entry.lib));if(cards.some((card,i)=>!card||card.type!==entry.data.items[i].type))return false;
      const ordered=entry.source?.map(id=>row.mode==='recent'?u.store.get(id)?.history:u.store.get(id))||null;
      if(ordered?.some(x=>!x))return false;
      if(row.mode==='finish')row.finishOrder=ordered;else if(row.filtered){row.filteredOrder=ordered;row.filteredOrderMode=row.mode;}else if(row.mode==='recent')row.historyRows=ordered;
      row.loaded=true;row.section.style.minHeight='';row.retainedShelf=entry;row.offset=entry.data.nextStartIndex;row.hasMore=entry.data.hasMore;
      row.rail.hydrate(cards,row.mode);if(typeof noteStartupRail==='function')noteStartupRail(row.scroll,2);syncShelfSort(row);restoreHomePositionSoon();return true;
    }
    if(u?.store.ready()&&!u.dirty&&u.views.compatible(entry.lib)&&entry.unitedRevision!==u.store.viewRevision()){
      // Recompute the same loaded extent from the current local catalogue.
      // No request for an obsolete ID list or stale membership.
      const revision=u.store.viewRevision(),copy={...row,historyRows:null,finishOrder:null,filteredOrder:null,unitedShuffle:false};
      const items=[];let start=0,more=false;
      try{
        if(row.filtered&&row.mode==='random'){const pool=await libraryOrderedPool(copy,'random'),byId=new Map(pool.map(x=>[compactId(x.id),x]));const retained=[];for(const x of entry.data.items){const id=compactId(x.id);if(byId.has(id)){retained.push(byId.get(id));byId.delete(id);}}copy.filteredOrder=retained.concat([...byId.values()]);copy.filteredOrderMode='random';}
        do{const data=await fetchShelfData(copy,row.mode,start,start===0&&!copy.filteredOrder,serial);if(!data||!isCurrent(serial)||!row.section.isConnected||row.loaded||row.busy||!u.store.ready()||u.store.viewRevision()!==revision)return false;
          items.push(...data.items);const next=Number.isInteger(data.nextStartIndex)&&data.nextStartIndex>start?data.nextStartIndex:start+data.items.length;more=!!data.hasMore&&next>start&&!!data.items.length;start=next;
        }while(more&&items.length<entry.data.items.length&&start<30000);
        row.loaded=true;row.offset=start;row.hasMore=more;row.finishOrder=copy.finishOrder;row.filteredOrder=copy.filteredOrder;row.filteredOrderMode=copy.filteredOrderMode;row.historyRows=copy.historyRows;row.section.style.minHeight='';
        rememberInitialShelf(row,{items,nextStartIndex:start,hasMore:more},row.mode,0);row.rail.hydrate(items,row.mode);if(typeof noteStartupRail==='function')noteStartupRail(row.scroll,2);if(!items.length)row.scroll.appendChild(own('p','mf-home-empty','Brak pozycji w tej bibliotece.'));syncShelfSort(row);restoreHomePositionSoon();return true;
      }catch{return false;}
    }
    const grant=startRetainedShelfAccess(serial,[row])?.get(key);if(!grant||grant.covered.get(key)!==entry)return false;
    const answer=await grant.promise;
    if(!isCurrent(serial)||!row.section.isConnected||row.loaded||row.busy||retainedShelves.get(key)!==entry||grant.mutation!==startupSyncMutation||answer?.allowed?.[entry.lib]!==true||String(answer.languageRevision)!==String(entry.languageRevision)||!accessMatchesRegistry(answer,ownRegistryCurrent()?.rows))return false;
    row.restoringInitialShelf=true;
    try{
      row.loaded=true;row.section.style.minHeight="";row.retainedShelf=entry;row.offset=entry.data.nextStartIndex;row.hasMore=entry.data.hasMore;
      if(row.mode==='finish')row.finishOrder=entry.source;else if(row.filtered){row.filteredOrder=entry.source;row.filteredOrderMode=row.mode;}else if(row.mode==='recent')row.historyRows=entry.source;
      const united=typeof unitedRuntime==='function'?unitedRuntime():null;
      const restored=united?.store.ready()&&united.views.compatible(entry.lib)?entry.data.items.map(x=>united.views.card(x.id,entry.lib)).filter(Boolean):entry.data.items;
      if(restored.length!==entry.data.items.length){row.loaded=false;return false;}
      row.rail.hydrate(restored,row.mode);syncShelfSort(row);restoreHomePositionSoon();
      // The authorized snapshot is visible before a stale metadata/order check.
      if(!(typeof unitedRuntime==='function'&&unitedRuntime()?.store.ready())&&(Date.now()-entry.at>=STARTUP_RECHECK_MS||entry.mutation!==startupSyncMutation))refreshRetainedShelfLater(row,entry,serial);
      return true;
    }finally{row.restoringInitialShelf=false;}
  }
  // Retain original mode/order on ordinary navigation. Rechecking old
  // deterministic pages never clears visible cards or moves the scroll anchor.
  function refreshRetainedShelfLater(row,entry,serial){
    setTimeout(async()=>{
      if(!isCurrent(serial)||!row.section.isConnected||row.retainedShelf!==entry||row.busy||row.mode!==entry.mode||document.hidden)return;
      const unified=typeof unitedRuntime==='function'?unitedRuntime():null;
      if(row.mode==='random'&&!row.filtered&&unified?.store.ready()&&!unified.dirty&&unified.views.compatible(entry.lib)){
        const data=unified.views.read((entry.lib==='collections'?'/home/collections?':'/home/shelf?libraryId='+encodeURIComponent(entry.lib)+'&')+'mode=random');
        if(data){rememberInitialShelf(row,data,row.mode,0);row.offset=data.nextStartIndex;row.hasMore=data.hasMore;
          if(!row.rail?.reconcile(data.items,row.mode)){row.syncScroll=row.scroll.scrollLeft;row.rail?.hydrate(data.items,row.mode);}
          if(!data.items.length)row.scroll.appendChild(own('p','mf-home-empty','Brak pozycji w tej bibliotece.'));
          return;}
      }
      if(entry.unitedRevision&&!(unified?.store.ready()&&!unified.dirty&&unified.views.compatible(entry.lib)))return;
      if(row.mode==='random'&&!row.filtered){
        // Refresh exact drawn IDs, never ask the random endpoint to draw again.
        try{
          const mutation=startupSyncMutation,ids=entry.data.items.map(x=>compactId(x.id)),items=[];
          for(let i=0;i<ids.length;i+=25){const batch=ids.slice(i,i+25),group=Object.fromEntries(batch.map(id=>[id,entry.data.items.find(x=>compactId(x.id)===id).type]));
            const answer=await request('/catalog/shelf-access','POST',{groups:{[entry.lib]:group},hydrate:true});
            if(!isCurrent(serial)||row.retainedShelf!==entry||row.mode!==entry.mode||row.busy||startupSyncMutation!==mutation||compactId(answer?.profile)!==currentUserId())return;
            if(answer.allowed?.[entry.lib]!==true){dropRetainedShelf(entry.key);row.rail.clear();row.scroll.replaceChildren(own('p','mf-home-empty','Biblioteka niedostępna.'));row.hasMore=false;return;}
            if(!Array.isArray(answer.cards?.[entry.lib]))return;
            const byId=new Map(answer.cards[entry.lib].map(x=>[compactId(x.id),x]));if(batch.some(id=>!byId.has(id)))return;items.push(...batch.map(id=>byId.get(id)));
          }
          const data={...entry.data,items};rememberInitialShelf(row,data,row.mode,0);
          if(JSON.stringify(items)!==JSON.stringify(entry.data.items)){row.syncScroll=row.scroll.scrollLeft;row.rail.hydrate(items,row.mode);}
        }catch{/* existing authorized draw remains; next request may retry */}
        return;
      }
      const mutation=startupSyncMutation,revision=unified?.store.ready()?unified.store.viewRevision():null,copy={...row,historyRows:null,finishOrder:null,filteredOrder:null};
      const current=()=>isCurrent(serial)&&row.section.isConnected&&row.retainedShelf===entry&&mutation===startupSyncMutation&&!row.busy&&row.mode===entry.mode&&
        (!revision||unified?.store.ready()&&!unified.dirty&&unified.store.viewRevision()===revision);
      try{
        const items=[];let start=0,more=false;
        if(row.mode==='random'&&row.filtered){
          const pool=await libraryOrderedPool(copy,'random');
          const eligible=new Map(pool.map(x=>[compactId(x.id),x]));const prior=entry.data.items.map(x=>compactId(x.id));
          const retained=prior.filter(id=>eligible.has(id));copy.filteredOrder=retained.map(id=>eligible.get(id)).concat(pool.filter(x=>!retained.includes(compactId(x.id))));copy.filteredOrderMode='random';
        }
        do{
          const data=await fetchShelfData(copy,row.mode,start,start===0&&!(row.mode==='random'&&copy.filteredOrder),serial);
          if(!data||!current())return;
          items.push(...data.items);const next=Number.isInteger(data.nextStartIndex)&&data.nextStartIndex>start?data.nextStartIndex:start+data.items.length;
          more=!!data.hasMore&&next>start&&!!data.items.length;start=next;
        }while(more&&items.length<entry.data.items.length&&start<40000);
        if(!current())return;
        const data={items,hasMore:more,nextStartIndex:start};
        if(row.mode==='finish')row.finishOrder=copy.finishOrder;else if(row.filtered){row.filteredOrder=copy.filteredOrder;row.filteredOrderMode=row.mode;}else if(row.mode==='recent')row.historyRows=copy.historyRows;
        const changed=entry.unitedRevision?entry.unitedRevision!==unified?.store.viewRevision()||JSON.stringify(data.items.map(x=>x.id))!==JSON.stringify(entry.data.items.map(x=>x.id))||data.hasMore!==entry.data.hasMore||data.nextStartIndex!==entry.data.nextStartIndex:JSON.stringify(data)!==JSON.stringify(entry.data);rememberInitialShelf(row,data,row.mode,0);
        if(!changed)return;
        row.offset=start;row.hasMore=more;
        if(!revision||!unified?.views.compatible(row.lib.id)||!row.rail?.reconcile(items,row.mode)){row.syncScroll=row.scroll.scrollLeft;row.rail?.hydrate(items,row.mode);}
        syncShelfSort(row);
        if(!items.length)row.scroll.appendChild(own('p','mf-home-empty','Brak pozycji w tej bibliotece.'));
      }catch(error){if(isCurrent(serial)&&row.section.isConnected&&/^HTTP (401|403)$/.test(error.message)){dropRetainedShelf(entry.key);row.rail.clear();row.scroll.replaceChildren(own('p','mf-home-empty','Biblioteka niedostępna.'));row.hasMore=false;}}
    },500);
  }
  function invalidateHomeMutation(detail){
    const changed=detail?.rows;
    if(detail?.complete!==true||!Array.isArray(changed)||!changed.length){invalidateHomeCards();return;}
    const ids=new Set(changed.map(row=>compactId(['Season','Episode'].includes(row?.type)?row.rootId:row?.id)));
    if([...ids].some(id=>!validId(id))){invalidateHomeCards();return;}
    invalidateHomeCards(ids);
  }
  function retainUnitedHomeOrder(preserve=false){
    const unified=typeof unitedRuntime==='function'?unitedRuntime():null;
    if(preserve&&unified?.store.ready())rememberHomeOrder({identity:registryIdentity(),scope:catalogFullKey('proposals')});
    else if(!preserve){clearRetainedHome();clearRecommendationCardCache();}
  }
  async function prepareRecommendations(serial){
    if(homePreferencesPromise)await homePreferencesPromise;
    if(!isCurrent(serial)||recommendationInitialized)return;
    const area=homeRoot?.querySelector('#mf-home-recommendations');if(!area)return;
    if(!homePreferencesReady){area.replaceChildren(own('p','mf-home-empty','Nie udało się odczytać preferencji. Odśwież stronę.'));return;}
    if(homePreferences.genreOrder?.length||homePreferences.genres?.length||homePreferences.customCarousels?.some(d=>!d.hidden)){await initializeRecommendations(serial);return;}
    area.replaceChildren(own('p','mf-home-empty','Nie wybrano gatunków. Użyj przycisku 🎞️ Karuzele.'));syncPinButtons();
  }
  async function initializeRecommendations(serial){
    const area=homeRoot?.querySelector('#mf-home-recommendations');
    if(!area||recommendationInitialized)return;
    const diagEnd=globalThis.window?.MisioFlixDiagnosticSession?.start('recommendations');
    const generation=++recommendationCatalogGeneration;
    const alive=()=>isCurrent(serial)&&area.isConnected&&generation===recommendationCatalogGeneration;
    recommendationInitialized=true;syncPinButtons();
    area.replaceChildren(own('p','mf-home-empty','Wczytywanie propozycji…'));
    try{
      area.replaceChildren(own('p','mf-home-empty','Wczytywanie katalogu propozycji…'));
      if(homePreferencesPromise)await homePreferencesPromise;
      if(!alive())return;
      if(!homePreferencesReady)throw Error('Nie udało się odczytać preferencji');
      if(unitedPartialEnabled()&&unitedState)unitedState.partialProposalTrace={stage:'initialize',active:partialCurrent(unitedState)};
      // Startup metadata already binds proposal plans to authorized libraries.
      // Do not wait for unrelated registry UI work before dispatching previews.
      const partial=unitedRuntime();
      if(partialCurrent(partial))void previewRecommendations(partial,area,alive).catch(()=>{});
      if(librariesReadyPromise)await librariesReadyPromise;
      if(!alive())return;
      const data=await getRecommendationCatalog();
      if(!alive())return;
      if(recommendationWatchMode!=='all'&&watchIndexFresh())await refreshRecommendationWatchStatuses(true);
      if(!alive())return;
      if(!canKeepPartialProposals(partial))clearPartialProposalNodes(partial,true);
      try{applyRecommendationCatalog(data);}finally{clearPartialProposalNodes(partial);}
      if(recommendationWatchMode!=='all'&&!recommendationWatchSnapshot)void refreshRecommendationWatchStatuses();
      // Scoped search catalogs are loaded on demand.
      diagEnd?.();
    }catch(e){
      if(!alive())return;
      clearPartialProposalNodes(unitedState);
      recommendationInitialized=false;recommendationCandidates=[];indexedCandidatePool=null;indexedCandidateMap=null;proposalGenreBaseline=null;proposalPredicateMemo?.clear();recommendationPresets=[];
      recommendationCatalogReady=false;syncPinButtons();
      area.replaceChildren(own('p','mf-home-empty','Nie udało się pobrać propozycji. Użyj przycisku 🎞️ Karuzele, aby spróbować jeszcze raz.'));
    }
  }

  function applyRecommendationCatalog(data){
      const all=Array.isArray(data?.items)?data.items:[];
      recommendationAnimeIds=new Set(librariesCache.filter(lib=>lib.category==='anime').map(lib=>compactId(lib.id)));
      const build=globalThis.window?.MisioFlixUnitedViews?.proposalGenreIndex;
      if(build){
        const u=typeof unitedRuntime==='function'?unitedRuntime():null,authorized=u?.store.ready()&&!u.dirty;
        const access=authorized?u.store.stats().authorizationEpoch:null,b=proposalGenreBaseline;
        const prior=authorized&&b?.store===u.store&&b.epoch===epoch&&b.access===access&&b.index.candidates===recommendationCandidates?b.index:null;
        const index=build(all,recommendationIsAnime,normalized,prior);
        proposalGenreBaseline=authorized?{store:u.store,epoch,access,index}:null;
        recommendationCandidates=index.candidates;recommendationSeasonGenres=index.seasonGenres;
        recommendationGenresById=index.genresById;recommendationGenreOptions=index.options;
        defaultRecommendationPresets=[...index.options].filter(([key])=>index.pools.has(key)).sort((a,b)=>a[1].localeCompare(b[1],'pl')).map(([key,name])=>{
          const preset={genres:[name],normalizedGenres:[key],matchAll:false,allLibraries:true,libraryIds:[],excludedLibraryIds:[],candidatePool:index.pools.get(key)};
          preset.personalRowId='custom:'+genrePinKey(preset);return preset;
        });
        recommendationCatalogReady=true;applyPersonalGenres();syncPinButtons();paintRecommendationSets();return;
      }
      proposalGenreBaseline=null;
      recommendationSeasonGenres=new Map();
      for(const item of all){
        if(item?.type!=='Season'||!validId(item.parent_series_id)||!recommendationIsAnime(item))continue;
        const id=compactId(item.parent_series_id);
        const values=recommendationSeasonGenres.get(id)||[];
        if(Array.isArray(item.genres))values.push(...item.genres);
        recommendationSeasonGenres.set(id,values);
      }
      recommendationCandidates=all.filter(x=>validId(x?.id)&&(x.type==='Movie'||x.type==='Series'));
      recommendationGenresById=new Map(recommendationCandidates.map(item=>{
        const anime=recommendationIsAnime(item);
        const inherited=anime&&item.type==='Series'
          ?(recommendationSeasonGenres.get(compactId(item.id))||[]):[];
        const genres=new Set([...(Array.isArray(item.genres)?item.genres:[]),...inherited].map(normalized));
        return [compactId(item.id),genres];
      }));
      // Construct every available single-genre rail in one pass over the
      // authorized catalogue and reuse these pools on every filter change.
      recommendationGenreOptions=new Map();
      const pools=new Map();
      for(const item of recommendationCandidates){
        const names=[...(Array.isArray(item.genres)?item.genres:[]),...(recommendationSeasonGenres.get(compactId(item.id))||[])];
        for(const name of names){
          if(typeof name!=='string'||!name.trim())continue;
          const key=normalized(name);if(!key)continue;
          if(!recommendationGenreOptions.has(key))recommendationGenreOptions.set(key,name.trim());
        }
        for(const key of recommendationGenresById.get(compactId(item.id))||[]){
          if(!key||!recommendationGenreOptions.has(key))continue;
          if(!pools.has(key))pools.set(key,[]);pools.get(key).push(item);
        }
      }
      defaultRecommendationPresets=[...recommendationGenreOptions].filter(([key])=>pools.has(key)).sort((a,b)=>a[1].localeCompare(b[1],'pl')).map(([key,name])=>{
        const preset={genres:[name],normalizedGenres:[key],matchAll:false,allLibraries:true,libraryIds:[],excludedLibraryIds:[],candidatePool:pools.get(key)};
        preset.personalRowId='custom:'+genrePinKey(preset);return preset;
      });
      recommendationCatalogReady=true;applyPersonalGenres();syncPinButtons();
      paintRecommendationSets();
  }

  let languageRevisionCheck=null,languageRevisionCheckedAt=0,languageRevisionCheckEpoch=-1;
  async function checkHomeLanguageRevision(force=false){
    if(!isCurrent(epoch))return;
    const serial=epoch;
    if(languageRevisionCheckEpoch!==serial){languageRevisionCheckEpoch=serial;languageRevisionCheckedAt=0;languageRevisionCheck=null;}
    if(languageRevisionCheck||(!force&&Date.now()-languageRevisionCheckedAt<5000))return languageRevisionCheck;
    languageRevisionCheckedAt=Date.now();
    const work=(async()=>{
      try{
        const data=await request('/language-flags/revision','GET',undefined,5000);
        if(!isCurrent(serial)||genrePicker?.mfRequestExit||!setLanguageIndexRevision(data?.revision))return;
        libraryFilterIndex=null;
        if(libraryChoicesReady&&libraryFiltersActive()&&!homeRoot?.querySelector('#mf-home-rows')?.hidden)renderLibraryRows();
        if(recommendationInitialized){
          closeGenrePicker();recommendationObserver?.disconnect();recommendationObserver=null;
          for(const row of recommendationRows.values()){row.generation++;row.hasMore=false;row.rail?.clear();row.section.remove();}
          recommendationRows.clear();clearRecommendationCardCache();recommendationInitialized=false;recommendationCatalogReady=false;syncPinButtons();
          await initializeRecommendations(serial);
        }
      }catch{/* Keep the last complete generation; never rescan streams from a toggle. */}
    })();
    languageRevisionCheck=work;
    try{await work;}finally{if(languageRevisionCheck===work)languageRevisionCheck=null;}
  }
  function renderLibraryRows(reuse=false){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('home.renderLibraryRows');try{
    if(!homePreferencesReady)return;
    const container=homeRoot?.querySelector('#mf-home-rows');if(!container)return;
    libraryObserver?.disconnect();libraryObserver=null;
    const prior=new Map(rows);const next=new Map();
    const selected=selectedLibraryChoices(libraryChoices,homePreferences.libraries);
    for(const lib of selected){
      const old=prior.get(lib.id);const row=reuse&&old?old:shelfShell(lib);
      if(row!==old){row.mode=old?.mode||'latest';if(!old&&typeof restoreRailView==='function')restoreRailView(row);}next.set(lib.id,row);
    }
    for(const [id,row] of prior)if(next.get(id)!==row){row.hasMore=false;row.rail?.clear();row.section.remove();}
    rows.clear();for(const [id,row] of next)rows.set(id,row);
    const sections=[...rows.values()].map(row=>row.section);const keep=new Set(sections);
    for(const child of [...container.children])if(!keep.has(child))child.remove();
    sections.forEach((section,i)=>{const current=container.children[i];if(current!==section)container.insertBefore(section,current||null);});
    if(typeof restoreHomePositionSoon==='function')restoreHomePositionSoon();
    if(!rows.size){container.appendChild(own('p','mf-home-empty','Nie wybrano bibliotek. Użyj przycisku 🎞️ Karuzele.'));return;}
    if(typeof IntersectionObserver==='function'){
      const observer=new IntersectionObserver(entries=>{const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.observerStart?.('home.IntersectionObserver.3',entries);try{
        if(libraryObserver!==observer)return;const ready=[];
        for(const entry of entries){if(!entry.isIntersecting)continue;const row=rows.get(entry.target.getAttribute('data-mf-library'));if(!row||row.section!==entry.target||row.loaded||row.busy)continue;observer.unobserve(entry.target);ready.push(row);}
        if(ready.length&&typeof startRetainedShelfAccess==='function')startRetainedShelfAccess(epoch,ready);
        const latest=ready.filter(row=>row.mode==='latest');for(let i=0;i<latest.length;i+=12)void loadInitialShelfRowsBatch(latest.slice(i,i+12));
        for(const row of ready.filter(row=>row.mode!=='latest'))void loadShelf(row,row.mode,true);
      }finally{mfPerfEnd243?.();}},{rootMargin:'600px 0px'});libraryObserver=observer;for(const row of rows.values())if(!row.loaded&&!row.busy)observer.observe(row.section);
    }else if(!container.hidden)for(const row of rows.values())if(!row.loaded&&!row.busy)void loadShelf(row,row.mode,true);
  }finally{mfPerfEnd243?.();}}
  async function loadLibraries(serial,background=false){
    const container=homeRoot?.querySelector('.mf-home-rows');
    if(!container)return;
    try{
      const libs=registryIdentity()?await readLibraryRegistry(true):libraryRegistryRows(await request('/home/libraries'));
      if(!isCurrent(serial))return;
      const nextSignature=JSON.stringify(libs);
      const changed=libraryChoicesReady&&homeLibrarySignature!==nextSignature;
      if(background&&libraryChoicesReady&&homeLibrarySignature===nextSignature)return;
      homeLibrarySignature=nextSignature;
      for(const r of rows.values())r.rail?.clear();container.replaceChildren();rows.clear();
      // Every successful admin map save changes the safe revision in this response.
      // The scope revision binds retained views to the current library registry.
      const rawRevision=String(Array.isArray(libs)&&libs.length?libs[0].catalogRevision||'':'');
      const languageRevision=/:audio:(\d+)$/.exec(rawRevision)?.[1];
      if(languageRevision!==undefined)setLanguageIndexRevision(languageRevision);
      const revision=rawRevision.replace(/:audio:\d+$/,'')+'|views:'+JSON.stringify((Array.isArray(libs)?libs:[]).filter(lib=>validId(lib?.id)).map(lib=>compactId(lib.id)+'/'+String(lib.category||'')).sort());
      if(revision!==libraryPathsRevision){
        libraryPathsRevision=revision;
      }
      // Do not cache stale library *names*; resolve each fresh /Views response.
      librariesCache = coalesceRenamedLibraryViews(libs);
      if(ownLibrariesEnabled())librariesCache=libs.slice();
      paintFolderButtons();
      maybeOpenLinkedGenre();
      if(!libs.length)container.appendChild(own('p','mf-home-empty','Nie znaleziono dostępnych bibliotek.'));
      // Collections are a separate home row, never Jellyfin's optional
      // 'group movies into collections' setting. Place directly after AnimePL.
      const valid=librariesCache.filter(lib=>validId(lib.id) && ['anime','movies','series','mixed','collections'].includes(lib.category));
      // A global BoxSet shelf is always available; /Users/Me/Views commonly
      // omits the Collections library entirely. No made-up parent GUIDs.
      const collectionsShelf={id:'collections',name:'Kolekcje',category:'collections',href:''};
      const animeViews=valid.filter(lib=>lib.category==='anime');
      const otherViews=valid.filter(lib=>lib.category!=='anime');
      const defaultOrder=[...animeViews,collectionsShelf,...otherViews];
      // No legacy global order or visibility. Only the authenticated live views.
      if(homePreferencesPromise)await homePreferencesPromise;
      if(!isCurrent(serial))return;
      libraryChoices=defaultOrder;libraryChoicesReady=true;
      if(homePreferencesReady){if(!container.hidden)renderLibraryRows();}else container.replaceChildren(own('p','mf-home-empty','Nie udało się odczytać preferencji. Odśwież stronę.'));syncPinButtons();
      if(changed&&recommendationInitialized){
        closeGenrePicker();recommendationObserver?.disconnect();recommendationObserver=null;
        for(const row of recommendationRows.values()){row.generation++;row.hasMore=false;row.rail?.clear();row.section.remove();}
        recommendationRows.clear();recommendationInitialized=false;recommendationCatalogReady=false;
        void initializeRecommendations(serial);
      }
    }catch(e){
      if(!isCurrent(serial))return;
      if(background&&libraryChoicesReady)return; // A transport failure is never a successful deletion.
      librariesCache=[];paintFolderButtons();
      container.replaceChildren(own('p','mf-home-empty','Nie udało się pobrać bibliotek. Odśwież stronę lub sprawdź wtyczkę.'));
    }
  }
  // 0.4.249: independent media-library directory. Opt in per browser/server;
  // never navigate through a native library route on the way to this view.
  const ownLibraryKinds=new Set(['anime','movies','series','mixed']);
  const ownLibraryFilters={audio:['default','all','pl','original'],subtitles:['default','all','pl','other'],watch:['all','unwatched','started','completed']};
  const ownLibrarySorts=['title','title-desc','latest','oldest','recent','finish','random','year-desc','year-asc'];
  let registry=null,registryPending=null,registryTimer=0,ownPage=null,menuTimer=0,homeLibrarySignature="";
  const menuOriginals=new Map();
  function registryIdentity(){
    try{const api=window.ApiClient||window.ConnectionManager?.getApiClient?.();
    const server=typeof api?.serverId==='function'?api.serverId():api?.serverId;
    const user=currentUserId(),token=currentToken();
    return validId(server)&&validId(user)&&token?JSON.stringify([compactId(server),user,token]):'';}catch{return '';}
  }
  function ownLibrariesEnabled(){
    const identity=registryIdentity();if(!identity)return false;
    try{return localStorage.getItem('mf-own-libraries-v1:'+JSON.parse(identity)[0])==='1';}catch{return false;}
  }
  function setOwnLibrariesEnabled(enabled){
    const identity=registryIdentity();if(!identity)return false;
    try{localStorage.setItem('mf-own-libraries-v1:'+JSON.parse(identity)[0],enabled?'1':'0');return ownLibrariesEnabled()===enabled;}catch{return false;}
  }
  function libraryRegistryRows(raw){
    if(!Array.isArray(raw))throw Error('Nieprawidłowa lista bibliotek');
    const byId=new Map();
    for(const lib of raw){
      if(!validId(lib?.id)||typeof lib.name!=='string'||typeof lib.href!=='string'||typeof lib.category!=='string')throw Error('Nieprawidłowa biblioteka');
      const id=compactId(lib.id);if(!byId.has(id))byId.set(id,{...lib,id});
    }
    return [...byId.values()];
  }
  function ownRegistryCurrent(){return registry?.identity===registryIdentity()&&registry?.rows?registry:null;}
  async function readLibraryRegistry(force=false){
    const identity=registryIdentity();if(!identity||owner!==currentToken())throw Error('Brak sesji Jellyfin');
    const previous=ownRegistryCurrent();
    const u=typeof unitedRuntime==='function'?unitedRuntime():null;
    if(previous&&(!u||u.unsupported)&&Date.now()-previous.at<30000&&!force)return previous.rows;
    if(previous&&u?.store.ready()&&!u.dirty&&accessMatchesRegistry({libraries:u.store.header().libraries},previous.rows))return previous.rows;
    if(registryPending?.identity===identity)return registryPending.promise;
    const pending={identity,promise:null};
    pending.promise=(async()=>{
      const startup=partialCurrent(u)?await partialStartup(u):null;
      return startup?{raw:startup.metadata.libraries,partial:true}:{raw:await request('/home/libraries'),partial:false};
    })().then(async answer=>{
      // Full publication or revocation may occur between promise turns.
      if(answer.partial&&!partialCurrent(u))answer={raw:await request('/home/libraries'),partial:false};
      const list=libraryRegistryRows(answer.raw);
      if(identity!==registryIdentity()||owner!==currentToken()||registryPending!==pending)throw Error('Zmieniono sesję Jellyfin');
      const old=ownRegistryCurrent(),signature=JSON.stringify(list);
      const removed=new Set(old?.removed||[]),byId=new Map(list.map(lib=>[lib.id,lib]));
      for(const lib of old?.rows||[])if(!byId.has(lib.id))removed.add(lib.id);
      for(const lib of list)removed.delete(lib.id);
      registry={identity,rows:list,byId,removed,signature,at:Date.now()};
      if(answer.partial)u.partialRegistry=true;
      // Establish the language generation before the first scoped card read,
      // including a direct deep link to an independent library.
      const revision=/:audio:(\d+)$/.exec(String(list[0]?.catalogRevision||''))?.[1];
      if(revision!==undefined&&typeof setLanguageIndexRevision==='function')setLanguageIndexRevision(revision);
      if(old?.signature!==signature){
        if(old){const united=typeof unitedRuntime==='function'?unitedRuntime():null;if(united?.store.ready()&&!accessMatchesRegistry({libraries:united.store.header().libraries},list))invalidateUnitedAccess(true);clearRetainedHome(true);clearWatchForChange();clearSharedMetadata();clearSharedPosters();libraryFilterIndex=null;clearRecommendationCardCache();clearFinishFacts();}
        if(ownPage?.identity===identity){
          const lib=byId.get(ownPage.spec.id);
          if(!lib||!ownLibraryKinds.has(lib.category))ownPage.deny('Biblioteka została usunięta lub nie jest już dostępna.');
          else if(ownPage.library&&ownPage.library.category!==lib.category)ownPage.deny('Zmieniono rodzaj biblioteki. Otwórz ją ponownie.');
          else {const changed=ownPage.library&&ownPage.library.catalogRevision!==lib.catalogRevision;ownPage.rename(lib);if(changed)ownPage.reloadForRevision();}
          ownPage.refreshLinks();
        }
      }
      reconcileOwnMenuLinks();
      return list;
    }).finally(()=>{if(registryPending===pending)registryPending=null;});
    registryPending=pending;return pending.promise;
  }
  function ownLibraryRoute(hash=window.location.hash){
    if(!/^#\/home\?/i.test(hash||''))return null;
    const q=new URLSearchParams(String(hash).split('?')[1]||'');
    if(!q.has('mfLibrary'))return null;
    const keys=new Set(['mfLibrary','serverId','sort','audio','subtitles','watch','genre','search']);
    const seen=new Set();for(const [k] of q){if(!keys.has(k)||seen.has(k))return {invalid:true};seen.add(k);}
    const id=q.get('mfLibrary'),server=q.get('serverId');
    if(!validId(id)||!validId(server))return {invalid:true};
    const sort=q.get('sort')||'title';if(!ownLibrarySorts.includes(sort))return {invalid:true};
    const filters={audio:q.get('audio')||'default',subtitles:q.get('subtitles')||'default',watch:q.get('watch')||'all'};
    for(const k of Object.keys(filters))if(!ownLibraryFilters[k].includes(filters[k]))return {invalid:true};
    return {id:compactId(id),server:compactId(server),sort,filters,genre:(q.get('genre')||'').slice(0,200),search:(q.get('search')||'').slice(0,200)};
  }
  function ownLibraryHref(id,options={}){
    const identity=registryIdentity();if(!identity||!validId(id))return '';
    const q=new URLSearchParams({mfLibrary:compactId(id),serverId:JSON.parse(identity)[0]});
    if(options.sort&&ownLibrarySorts.includes(options.sort)&&options.sort!=='title')q.set('sort',options.sort);
    for(const [k,allowed] of Object.entries(ownLibraryFilters))if(allowed.includes(options.filters?.[k])&&options.filters[k]!==allowed[0])q.set(k,options.filters[k]);
    for(const k of ['genre','search'])if(options[k])q.set(k,String(options[k]).slice(0,200));
    return '#/home?'+q.toString();
  }
  function nativeOwnLibraryTarget(href){
    const identity=registryIdentity();if(!identity)return '';
    const match=/^#\/(movies|tv|mixed|list)\?([^#]+)$/i.exec(href||'');if(!match)return '';
    const q=new URLSearchParams(match[2]),seen=new Set();
    const parentKey=match[1].toLowerCase()==='list'?'parentId':'topParentId';
    for(const [k] of q){if(![parentKey,'serverId','collectionType','tab'].includes(k)||seen.has(k))return '';seen.add(k);}
    if(q.has('tab')&&q.get('tab')!=='0'||q.has('serverId')&&compactId(q.get('serverId'))!==JSON.parse(identity)[0])return '';
    const id=q.get(parentKey);return validId(id)?compactId(id):'';
  }
  const ownMenuSelector=['header','.skinHeader','.MuiAppBar-root','.headerTabs','.mainDrawer','.mainDrawerScrollContainer','nav'].flatMap(scope=>['a[href*="topParentId"]','a[href^="#/list?parentId="]','a[href*="mfLibrary="]'].map(a=>scope+' '+a)).join(',');
  function restoreOwnMenuLink(link,entry){
    if(link.getAttribute('href')===entry.target)link.setAttribute('href',entry.original);
    if(entry.hidden&&link.hasAttribute('data-mf-own-library-removed'))link.removeAttribute('data-mf-own-library-removed');
    if(entry.labelNode?.isConnected&&entry.labelNode.nodeValue===entry.newLabel)entry.labelNode.nodeValue=entry.oldLabel;
  }
  function reconcileOwnMenuLinks(){
    const current=ownRegistryCurrent(),enabled=ownLibrariesEnabled()&&!!current;
    for(const [link,entry] of menuOriginals){
      if(!link.isConnected){menuOriginals.delete(link);continue;}
      if(!enabled||link.getAttribute('href')!==entry.target&&link.getAttribute('href')!==entry.original){restoreOwnMenuLink(link,entry);menuOriginals.delete(link);}
    }
    if(!enabled)return;
    for(const link of document.querySelectorAll(ownMenuSelector)){
      if(link.closest('#mf-home-0412,.mf-menu-editing,[role="dialog"]'))continue;
      let entry=menuOriginals.get(link);const original=entry?.original||link.getAttribute('href')||'';
      const id=nativeOwnLibraryTarget(original);if(!id)continue;
      const lib=current.byId.get(id);
      if(!lib&&!current.removed.has(id))continue;
      if(!entry){entry={original,target:original,hidden:false,label:link.textContent.trim()};menuOriginals.set(link,entry);}
      if(!lib){link.setAttribute('data-mf-own-library-removed','1');entry.hidden=true;continue;}
      if(entry.hidden){link.removeAttribute('data-mf-own-library-removed');entry.hidden=false;}
      if(!ownLibraryKinds.has(lib.category)){restoreOwnMenuLink(link,entry);menuOriginals.delete(link);continue;}
      const target=ownLibraryHref(id);if(target&&link.getAttribute('href')!==target){entry.target=target;link.setAttribute('href',target);}
      // Only rename a plain text node we can identify; never replace icon/React subtrees.
      if(entry.label!==lib.name){
        const walker=document.createTreeWalker(link,NodeFilter.SHOW_TEXT);let node;
        while((node=walker.nextNode()))if(node.nodeValue.trim()===entry.label){
          if(!entry.labelNode||entry.labelNode!==node)entry.oldLabel=node.nodeValue;
          entry.labelNode=node;entry.newLabel=node.nodeValue.replace(entry.label,lib.name);node.nodeValue=entry.newLabel;entry.label=lib.name;break;
        }
      }
    }
  }
  function scheduleOwnMenu(){if(menuTimer)return;menuTimer=setTimeout(()=>{menuTimer=0;reconcileOwnMenuLinks();},200);}
  function syncOwnRegistry(){
    sharedPosterIdentity();
    const identity=registryIdentity();
    if(watchlistCache&&watchlistCache.scope!==identity)watchlistCache=null;
    if(registryPending&&registryPending.identity!==identity)registryPending=null;
    if(registry&&registry.identity!==identity){registry=null;reconcileOwnMenuLinks();}
    if(ownPositionOwner&&ownPositionOwner!==identity){ownPositionOwner='';ownLibraryPositions.clear();}
    if(ownPage&&ownPage.identity!==identity){closeOwnLibraryPage();schedule();}
    if(!identity||owner!==currentToken()||document.hidden||globalThis.window?.MisioFlixPlayerActive?.()||registryTimer||(!homeRoute()&&!ownLibrariesEnabled()))return;
    registryTimer=setTimeout(async()=>{
      registryTimer=0;
      if(document.hidden||globalThis.window?.MisioFlixPlayerActive?.()||identity!==registryIdentity()||owner!==currentToken()||(!homeRoute()&&!ownLibrariesEnabled()))return;
      if(homeRoot?.isConnected&&!ownPage){await loadLibraries(epoch,true);}
      else try{await readLibraryRegistry(true);}catch{/* A failed request is not a deletion. */}
    },30000);
  }
  // No card data from an old snapshot is shown until the current session has
  // fetched the permitted library catalogue. Sorting/filtering does not read
  // the catalogue again during this visit; card hydration is independently scoped.
  const ownOrderedCache=new WeakMap();
  function ownLibraryOrder(items,spec,watch){
    // Watch-dependent orders always use the current watch index.
    const cacheable=!watch&&spec.filters.watch==='all'&&spec.sort!=='finish';
    const key=cacheable?JSON.stringify([spec.filters,spec.genre,spec.search,spec.sort]):null;
    let cached=cacheable?ownOrderedCache.get(items):null;
    if(cached?.has(key))return cached.get(key);
    const keep=result=>{if(cacheable){if(!cached){cached=new Map();ownOrderedCache.set(items,cached);}cached.set(key,result);while(cached.size>4)cached.delete(cached.keys().next().value);}return result;};
    const seen=new Set(),rows=[],searchText=normalized(spec.search);
    for(const item of items){
      if(!validId(item?.id)||!['Movie','Series'].includes(item.type)||seen.has(compactId(item.id)))continue;
      seen.add(compactId(item.id));
      if(!libraryCandidateMatches(item,spec.filters,watch))continue;
      if(spec.genre&&!(item.genres||[]).includes(spec.genre))continue;
      if(searchText&&!normalized([item.title,...(item.search_titles||[])].join(' ')).includes(searchText))continue;
      if(spec.sort==='recent'&&!item.last_played)continue;
      if(spec.sort==='finish'&&!globalThis.MisioFlixCatalogRules.shelfWatchMatches(watch?.get(compactId(item.id)),'started'))continue;
      rows.push(item);
    }
    const collator=new Intl.Collator('pl',{sensitivity:'base',numeric:true});
    const name=(a,b)=>collator.compare(String(a.title||''),String(b.title||''))||String(a.id).localeCompare(String(b.id));
    const date=(a,b,k)=>String(a[k]||'').localeCompare(String(b[k]||''));
    const year=x=>Number(String(x.year||'').match(/\d{4}/)?.[0]||0);
    if(spec.sort==='random')return keep(randomizeRecommendations(rows));
    const compare={title:name,'title-desc':(a,b)=>name(b,a),latest:(a,b)=>date(b,a,'date_added'),oldest:(a,b)=>date(a,b,'date_added'),recent:(a,b)=>date(b,a,'last_played'),finish:(a,b)=>date(b,a,'last_played'),'year-desc':(a,b)=>year(b)-year(a),'year-asc':(a,b)=>year(a)-year(b)}[spec.sort]||name;
    return keep(rows.sort((a,b)=>compare(a,b)||name(a,b)));
  }
  // 0.4.250: bounded DOM, variable-height virtual rows. Only the authenticated
  // page adapter supplies card DTOs; the catalogue is never used as permission
  // to paint a card. Keep the existing renderer and native playback controls.
  let retainedFilterCards=0;
  window.MisioFlixRetainedFilterStats=()=>({retained:retainedFilterCards});
  const windowWork260={started:0,completed:0,canceled:0,scopeCanceled:0,errors:0,reusedInFlight:0,grace:0,deferredOverscan:0,observerHeights:0,layoutReads:0,readMs:0,commitMs:0,readCount:0,commitCount:0,anchorReads:0,unchangedSlots:0,slotWrites:0,priorityPages:0,measuredRows:0,skippedRows:0,placeholderSlotsDeferred:0,skippedSlots:0,cancelVisibleNear:0,cancelVisibleFar:0,cancelScopeReset:0,cancelScopeDispose:0,cancelSpeculative:0,cancelForeground:0,cancelAgeMs:0,keptOverscan:0,coalescedVisible:0,visiblePromotions:0};
  window.MisioFlixWindowWorkStats=()=>({...windowWork260});
  function ownLibraryWindow(grid,more,status,alive,fetchBatch,onDenied,{metric='own-library',maxAge=120000,render=(dto,poster)=>renderPreparedCard(dto,false,poster),afterMount=null,readRetained=null}={}){
    const BATCH=24,MAX_BATCHES=48,BUFFER=1.25,MAX_AGE=maxAge;
    const POOL_LIMIT=navigator.deviceMemory>0&&navigator.deviceMemory<=4?24:48,POOL_AGE=20000;
    const recycled=new Map();let recycleTimer=0,reuseCount=0;
    // Separate bounded poster-only buffer; uses exactly the renderer URL.
    const POSTER_LIMIT=POOL_LIMIT===24?6:12,POSTER_AGE=20000,POSTER_BUFFER_BYTES=(POOL_LIMIT===24?6:12)*1024*1024;
    const posters=new Map(),posterFailures=new Set();let posterTimer=0,posterExpiry=0,posterReuse=0,posterStarted=0,posterLatency=0,posterBlockedUntil=0;
    const posterConnection=navigator.connection;
    const warmBudget=getPosterBudget();let waitingPosterBudget=false;
    const unsubscribePosterBudget=warmBudget?.subscribe(()=>{if(waitingPosterBudget){waitingPosterBudget=false;schedulePosters();}});
    const recycleEvents=['misioflix-appearance-changed','misioflix-local-watch-changed','misioflix-mal-cache-changed','misioflix-personal-rating-changed','misioflix-language-index-revision','misioflix-language-index-observed'];
    let rows=[],generation=0,dead=false,raf=0,frameTicket=null,layout=null,heights=new Map(),prefix=[0],range=[0,0],busy=null,failed=false;
    const changedIds=new Set();let reconcileAll=true;
    let cached=new Map(),mounted=new Map(),prefetchTimer=0,scrollAt=0,dirty=true,measure=true,restore=null,layoutDirty=false,lastPosition=null,prefetchRetryAt=0,prefetchKey=-1,lastScrollY=null,direction=1;
    let motionAt=0,reverseUntil=0,fastUntil=0,latency=0,lastPreemptAt=0;
    const top=own('div','mf-own-library-spacer'),bottom=own('div','mf-own-library-spacer');
    top.setAttribute('aria-hidden','true');bottom.setAttribute('aria-hidden','true');
    // Ignore spacer-only height changes, but retain real card size changes.
    let observedWidth=-1,measureAll=true;const observedSizes=new WeakMap(),measuredBoxes=new WeakMap(),measureRows=new Set();
    const resize=typeof ResizeObserver==='function'?new ResizeObserver(entries=>{
      let changed=false;
      for(const entry of entries){
        if(entry.target===grid){const w=entry.contentRect.width;if(w!==observedWidth){observedWidth=w;measureAll=true;changed=true;}continue;}
        if(!entry.target.isConnected)continue;
        const box=entry.borderBoxSize?.[0],h=box?.blockSize??entry.contentRect.height,w=box?.inlineSize??entry.contentRect.width;
        const old=observedSizes.get(entry.target);observedSizes.set(entry.target,{h,w});
        if(box&&h>0)measuredBoxes.set(entry.target,{h,w});else measuredBoxes.delete(entry.target);
        if(!old||Math.abs(old.h-h)>.5||Math.abs(old.w-w)>.5){if(layout&&entry.target.dataset.mfOwnLibraryIndex!==undefined)measureRows.add(Math.floor(Number(entry.target.dataset.mfOwnLibraryIndex)/layout.cols));else measureAll=true;changed=true;}
      }
      if(changed){measure=true;queue();}
    }):null;
    function viewport(){
      for(let node=grid.parentElement;node&&node!==document.body&&node!==document.documentElement;node=node.parentElement){
        if(/^(auto|scroll|overlay)$/.test(getComputedStyle(node).overflowY)&&node.clientHeight>0){const r=node.getBoundingClientRect(),t=Math.max(0,r.top+node.clientTop);return {node,top:t,bottom:Math.min(innerHeight,r.top+node.clientTop+node.clientHeight)};}
      }
      return {node:window,top:0,bottom:innerHeight};
    }
    function adjust(v,dy){if(Math.abs(dy)<.5)return;if(v.node===window)window.scrollBy(0,dy);else v.node.scrollTop+=dy;}
    function geometry(){
      const s=getComputedStyle(grid),tracks=s.gridTemplateColumns.trim().split(/\s+/).map(x=>/^\d+(?:\.\d+)?px$/.test(x)?parseFloat(x):0).filter(x=>x>0);
      if(!tracks.length||!grid.clientWidth)return null;
      const gap=parseFloat(s.rowGap)||0,padding=parseFloat(s.paddingTop)||0,width=tracks[0];
      return {cols:tracks.length,width,gap,padding,key:[tracks.length,width,gap,padding].join('|'),estimate:Math.max(32,width*1.5+70)};
    }
    function rebuild(from=0){
      const n=Math.ceil(rows.length/layout.cols);if(prefix.length!==n+1||from===0){prefix=new Array(n+1);prefix[0]=0;from=0;}
      for(let i=from;i<n;i++)prefix[i+1]=prefix[i]+(heights.get(i)??layout.estimate)+layout.gap;
    }
    function rowAt(y){let lo=0,hi=Math.max(0,prefix.length-1);while(lo<hi){const mid=(lo+hi+1)>>1;if(prefix[mid]<=y)lo=mid;else hi=mid-1;}return Math.min(lo,Math.max(0,prefix.length-2));}
    function queue(){if(dead||raf||frameTicket)return;
      const read=()=>{raf=0;frameTicket=null;return paint();};
      if(window.MisioFlixFrameBatch)frameTicket=window.MisioFlixFrameBatch.request(read);
      else raf=requestAnimationFrame(()=>read()?.());
    }
    function scroll(){scrollAt=Date.now();queue();}
    function libraryPosterHeight(){return layout?measuredPosterHeight({width:layout.width,height:layout.width*1.5}):480;}
    function bufferPosterBytes(p){return p.img.complete&&p.img.naturalWidth&&p.img.naturalHeight?p.img.naturalWidth*p.img.naturalHeight*4:p.bytes;}
    function bufferedPosterBytes(){return [...posters.values()].reduce((sum,p)=>sum+bufferPosterBytes(p),0);}
    function posterStats(){
      for(const [key,value] of Object.entries({mfOwnPosterWarm:posters.size,mfOwnPosterStarted:posterStarted,mfOwnPosterReuse:posterReuse,mfOwnPosterEstimatedBytes:bufferedPosterBytes()})){
        if(grid.dataset[key]!==String(value))grid.dataset[key]=String(value);
      }
    }
    function dropPoster(id,share=false){const p=posters.get(id);if(!p)return;posters.delete(id);clearTimeout(p.timeout);p.img.onload=p.img.onerror=null;if(!p.img.complete)p.img.removeAttribute('src');else if(share)offerSharedPoster(p.img);p.release?.();}
    function clearPosters(share=false){clearTimeout(posterTimer);clearTimeout(posterExpiry);posterTimer=posterExpiry=0;for(const id of posters.keys())dropPoster(id,share);posterFailures.clear();posterStats();}
    function prunePosters(){
      clearTimeout(posterExpiry);posterExpiry=0;const now=Date.now();
      const height=libraryPosterHeight();
      for(const [id,p] of posters){if(now-p.at>=POSTER_AGE||cached.get(id)?.dto!==p.dto)dropPoster(id);else if(p.height<height)dropPoster(id,true);}
      while(bufferedPosterBytes()>POSTER_BUFFER_BYTES&&posters.size){
        const completed=[...posters].find(([,p])=>p.img.complete);if(!completed)break;
        dropPoster(completed[0],true);
      }
      if(posters.size)posterExpiry=setTimeout(prunePosters,Math.max(1,POSTER_AGE-(now-Math.min(...[...posters.values()].map(p=>p.at)))));
      posterStats();
    }
    function takePoster(id,dto){
      const p=posters.get(id);if(!p)return null;
      if(p.dto!==dto||Date.now()-p.at>=POSTER_AGE||posterVariantHeight(dto,p.url)!==p.height||p.img.getAttribute('src')!==p.url||p.img.complete&&!p.img.naturalWidth){dropPoster(id);posterStats();return null;}
      if(p.height<libraryPosterHeight()){dropPoster(id,true);posterStats();return null;}
      posters.delete(id);clearTimeout(p.timeout);p.img.onload=p.img.onerror=null;if(p.img.complete)p.release?.();else p.leaseTimeout=setTimeout(()=>{if(!p.img.complete){if(p.img.isConnected)p.img.fetchPriority='auto';else p.img.removeAttribute('src');}p.release?.();},15000);posterReuse++;posterStats();return p.img;
    }
    function posterConstrained(){return navigator.connection?.saveData===true||latency>600||Date.now()<posterBlockedUntil;}
    function onPosterConnection(){if(posterConstrained())clearPosters();else schedulePosters();}
    function schedulePosters(){
      if(posterTimer||dead||!alive()||document.hidden||failed||posterConstrained())return;
      const hold=adaptiveDelay();if(hold>0)adaptiveMetrics.posterDeferred++;
      posterTimer=setTimeout(()=>{posterTimer=0;warmPosters();},Math.max(180,hold+20));
    }
    function warmPosters(){
      if(dead||!alive()||document.hidden||failed||!layout||posterConstrained()){clearPosters();return;}
      if(adaptiveDelay()>0||Date.now()-scrollAt<180){schedulePosters();return;}
      // A completed data read schedules another paint; image load/error events
      // wake the poster buffer. Do not poll every 180 ms while waiting.
      if(busy||prefetchTimer)return;
      prunePosters();const v=viewport(),origin=grid.getBoundingClientRect().top+layout.padding;
      if(v.bottom<=origin||v.top>=origin+prefix.at(-1))return;
      const first=rowAt(Math.max(0,v.top-origin)),last=Math.min(prefix.length-1,rowAt(Math.max(0,v.bottom-origin))+1),cols=layout.cols;
      for(let i=first*cols;i<Math.min(rows.length,last*cols);i++){
        const node=mounted.get(i);if(!node?.dataset.mfOwnLibraryItem)return;
        const image=node.querySelector('.mf-home-cover');if(image&&(!image.complete||image.dataset?.mfPosterPending==='1'))return;
      }
      const candidates=[];
      for(let i=Math.max(0,first-3)*cols;i<Math.min(rows.length,(last+3)*cols);i++){
        if(mounted.has(i))continue;
        const id=itemKey(i),entry=cached.get(id);if(!entry?.dto||need(i)||!imageFor(entry.dto)||recycled.has(id))continue;
        const r=Math.floor(i/cols),distance=Math.max(first-r,r-last+1,0);
        candidates.push({id,dto:entry.dto,score:distance*2+((direction<0?r>=last:r<first)?1:0)});
      }
      candidates.sort((a,b)=>a.score-b.score);
      const wanted=candidates.slice(0,POSTER_LIMIT),keep=new Set(wanted.map(x=>x.id));
      for(const id of posters.keys())if(!keep.has(id))dropPoster(id);
      let active=[...posters.values()].filter(p=>!p.img.complete).length;
      const height=libraryPosterHeight(),bytes=Math.ceil(height*2/3)*height*4;
      let used=bufferedPosterBytes();
      for(const {id,dto} of wanted){
        if(active>=2||posters.size>=POSTER_LIMIT||used+bytes>POSTER_BUFFER_BYTES)break;
        if(posters.has(id)||posterFailures.has(id)||adequateSharedPosterUrl(dto,height))continue;
        const url=imageFor(dto,height);if(!url)continue;
        const lease=warmBudget?.acquire();if(warmBudget&&!lease){waitingPosterBudget=true;break;}
        const img=own('img','mf-home-cover');img.alt='';img.loading='eager';img.decoding='async';img.fetchPriority='low';
        const release=()=>{clearTimeout(p.leaseTimeout);img.removeEventListener('load',release);img.removeEventListener('error',release);lease?.();};
        img.addEventListener('load',release,{once:true});img.addEventListener('error',release,{once:true});
        const p={img,dto,url,height,bytes,at:Date.now(),timeout:0,leaseTimeout:0,release};posters.set(id,p);posterStarted++;active++;used+=bytes;
        const done=(ok)=>{if(posters.get(id)!==p)return;clearTimeout(p.timeout);img.onload=img.onerror=null;const elapsed=Date.now()-p.at;posterLatency=posterLatency?posterLatency*.75+elapsed*.25:elapsed;if(posterLatency>1200)posterBlockedUntil=Date.now()+15000;if(!ok){dropPoster(id);posterFailures.add(id);while(posterFailures.size>24)posterFailures.delete(posterFailures.values().next().value);}prunePosters();schedulePosters();};
        img.onload=()=>done(true);img.onerror=()=>done(false);p.timeout=setTimeout(()=>done(false),10000);trackPoster(img,url);img.src=url;adaptiveMetrics.posterSrcAssignments++;
      }
      prunePosters();
    }
    function cancelPrefetch(){clearTimeout(prefetchTimer);prefetchTimer=0;prefetchKey=-1;}
    function invalidateLayout(){layoutDirty=true;dirty=true;reconcileAll=true;measure=true;measureAll=true;for(const node of mounted.values())measuredBoxes.delete(node);queue();}
    function poolStats(){const size=String(recycled.size),hits=String(reuseCount);if(grid.dataset.mfOwnLibraryRecycled!==size)grid.dataset.mfOwnLibraryRecycled=size;if(grid.dataset.mfOwnLibraryReuse!==hits)grid.dataset.mfOwnLibraryReuse=hits;}
    function prunePool(){
      const now=Date.now();
      for(const [id,value] of recycled)if(now-value.at>=POOL_AGE)recycled.delete(id);
      while(recycled.size>POOL_LIMIT){const id=recycled.keys().next().value;shareDiscardedPosters(recycled.get(id).node);recycled.delete(id);}
      poolStats();if(!recycled.size){clearTimeout(recycleTimer);recycleTimer=0;}else if(!recycleTimer)recycleTimer=setTimeout(()=>{recycleTimer=0;prunePool();},Math.max(1,POOL_AGE-(now-recycled.values().next().value.at)));
    }
    function clearPool(share=false){const transfer=share===true;clearPosters(transfer);clearTimeout(recycleTimer);recycleTimer=0;if(transfer)for(const p of recycled.values())shareDiscardedPosters(p.node);recycled.clear();poolStats();}
    // Decoration changes invalidate private card DOM, not the underlying poster.
    // Only the existing identity-bound image cache may accept detached images.
    function onPoolDecoration(event){
      const changes=event?.type==='misioflix-local-watch-changed'&&event.detail?.complete===true?event.detail.rows:null;
      if(metric==='own-library'&&readRetained&&['misioflix-local-watch-changed','misioflix-personal-rating-changed','misioflix-mal-cache-changed','misioflix-language-index-revision'].includes(event?.type)){
        const ids=event.type==='misioflix-personal-rating-changed'&&validId(event.detail?.id)?[compactId(event.detail.id)]:Array.isArray(changes)&&changes.length?changes.map(r=>compactId(r.rootId||r.id)):null;
        if(ids&&ids.every(validId)){const relevant=ids.filter(id=>cached.has(id));for(const id of relevant){cached.delete(id);changedIds.add(id);}if(relevant.length){if(busy)abortPage('reset');dirty=true;queue();}}else{cached.clear();reconcileAll=true;if(busy)abortPage('reset');dirty=true;queue();}
      }
      if(Array.isArray(changes)&&changes.length&&alive()&&sharedPosterIdentity()){
        const roots=changes.map(row=>['Movie','Series'].includes(row?.type)&&validId(row.id)?compactId(row.id):['Season','Episode'].includes(row?.type)&&validId(row.id)&&validId(row.rootId)?compactId(row.rootId):null);
        if(roots.every(Boolean)){
          for(const id of new Set(roots)){const saved=recycled.get(id);if(saved){recycled.delete(id);adaptiveMetrics.posterPoolInvalidated++;shareDiscardedPosters(saved.node);}}
          poolStats();return;
        }
      }
      adaptiveMetrics.posterPoolInvalidated+=recycled.size;clearPool(alive()&&!!sharedPosterIdentity());
    }
    function retire(node){
      resize?.unobserve(node);measuredBoxes.delete(node);const id=node.dataset.mfOwnLibraryItem,dto=node._mfOwnDto;
      const entry=cached.get(id),img=node.querySelector('.mf-home-cover');
      // Same authorised page and fresh DTO. No placeholders, broken posters or popup openers.
      if(id&&dto&&entry?.dto===dto&&Date.now()-entry.at<MAX_AGE&&(!dto.hasPrimary||img&&(!img.complete||img.naturalWidth>0))&&(!cardInfoOpener||!node.contains(cardInfoOpener))){
        recycled.delete(id);recycled.set(id,{node,dto,at:Date.now()});prunePool();
      }
      node.remove();if(recycled.get(id)?.node!==node)shareDiscardedPosters(node);
    }
    function takeCard(id,dto){
      const saved=recycled.get(id);if(!saved)return null;
      recycled.delete(id);prunePool();
      const img=saved.node.querySelector('.mf-home-cover');
      if(saved.dto!==dto||Date.now()-saved.at>=POOL_AGE||dto.hasPrimary&&(!img||img.complete&&!img.naturalWidth)){
        shareDiscardedPosters(saved.node);return null;
      }
      reuseCount++;poolStats();return saved.node;
    }
    function clearMounted(){clearPool();for(const node of mounted.values())resize?.unobserve(node);mounted.clear();grid.replaceChildren();}
    function reset(items,position=null,preserve=false,retainMounted=false){
      generation++;changedIds.clear();reconcileAll=true;rows=items||[];if(!preserve)cached.clear();if(busy){abortPage("reset");}busy=null;
      if(preserve&&retainMounted&&rows.length){
        // Only same-page, local filter/sort changes may keep a confirmed DTO's DOM.
        // All scope/revision/status reloads still use the original full reset.
        const indexes=new Map(rows.map((item,index)=>[compactId(item.id),index]));
        const kept=new Map();
        for(const node of mounted.values()){
          const id=node.dataset.mfOwnLibraryItem,entry=cached.get(id),index=indexes.get(id);
          if(index!==undefined&&entry?.dto&&entry.dto===node._mfOwnDto&&Date.now()-entry.at<MAX_AGE&&
            (!cardInfoOpener||!node.contains(cardInfoOpener))){node.dataset.mfOwnLibraryIndex=String(index);kept.set(index,node);retainedFilterCards++;}
          else retire(node);
        }
        mounted=kept;dirty=true;
      }else clearMounted();
      failed=false;cancelPrefetch();lastScrollY=null;direction=1;lastPreemptAt=0;motionAt=0;reverseUntil=0;fastUntil=0;layout=null;heights.clear();measureRows.clear();measureAll=true;prefix=[0];range=[0,0];restore=position;dirty=true;measure=true;layoutDirty=false;lastPosition=null;prefetchRetryAt=0;
      more.hidden=true;more.disabled=false;more.textContent='Spróbuj ponownie';grid.dataset.mfOwnLibraryTotal=String(rows.length);grid.dataset.mfOwnLibraryCached=String(cached.size);
      if(rows.length){top.hidden=true;bottom.hidden=true;if(top.parentNode!==grid)grid.prepend(top);if(bottom.parentNode!==grid)grid.append(bottom);resize?.observe(grid);if(!position){const v=viewport(),y=v.top-grid.getBoundingClientRect().top;if(y>0)adjust(v,-y);}queue();}else{resize?.unobserve(grid);status.textContent='Brak pozycji pasujących do filtrów.';}
    }
    function remember(){
      if(restore)return restore;
      if(!lastPosition)return null;
      const i=lastPosition.index,from=Math.max(0,i-8),to=Math.min(rows.length,i+9);
      const anchor=window.MisioFlixUnitedViews?.captureViewAnchor?.(rows.slice(from,to).map(x=>compactId(x.id)),i-from,0);
      if(anchor)anchor.index=i;
      return {id:lastPosition.id,offset:lastPosition.offset,anchor};
    }
    const itemKey=i=>compactId(rows[i]?.id);
    function readKnown(i){const id=itemKey(i);let value=cached.get(id);if(!value&&readRetained){value=readRetained(id,rows[i]);if(value)cached.set(id,value);}return value;}
    function need(i){const value=readKnown(i);return !value||Date.now()-value.at>=MAX_AGE;}
    function missingInPage(key){for(let i=key*BATCH;i<Math.min(rows.length,(key+1)*BATCH);i++)if(need(i))return true;return false;}
    function trim(){
      const a=range[0]*(layout?.cols||1),b=Math.min(rows.length,range[1]*(layout?.cols||1));
      const protectedIds=new Set(rows.slice(a,b).map(x=>compactId(x.id)));
      for(const id of cached.keys()){if(cached.size<=MAX_BATCHES*BATCH)break;if(!protectedIds.has(id))cached.delete(id);}
      const count=String(cached.size);if(grid.dataset.mfOwnLibraryCached!==count)grid.dataset.mfOwnLibraryCached=count;
    }
    function abortPage(reason){
      const p=busy;if(!p)return;
      if(reason==='reset'||reason==='dispose'){windowWork260.scopeCanceled++;windowWork260[reason==='reset'?'cancelScopeReset':'cancelScopeDispose']++;}
      else{lastPreemptAt=Date.now();windowWork260.canceled++;windowWork260[reason==='near'?'cancelVisibleNear':'cancelVisibleFar']++;}
      windowWork260[p.speculative?'cancelSpeculative':'cancelForeground']++;
      windowWork260.cancelAgeMs+=Math.max(0,performance.now()-p.started);
      busy=null;p.control.abort();
    }
    function requestPage(key,speculative=false){
      if(dead||!alive()||busy||failed||document.hidden||key<0||key*BATCH>=rows.length)return;
      const job=generation,ids=[];
      for(let i=key*BATCH;i<Math.min(rows.length,(key+1)*BATCH);i++)if(need(i))ids.push(itemKey(i));
      if(!ids.length)return;
      const pending={key,job,speculative,started:performance.now(),control:new AbortController()};busy=pending;windowWork260.started++;
      const finish=globalThis.window?.MisioFlixDiagnosticSession?.start?.(metric==='own-library'?'own-library.fetchBatch':'listing.fetchBatch');
      void Promise.resolve().then(()=>fetchBatch(ids,pending.control.signal)).then(list=>{
        if(dead||!alive()||job!==generation||busy!==pending)return;
        if(!Array.isArray(list))throw Error('Nieprawidłowe karty');
        const elapsed=Math.max(1,performance.now()-pending.started);latency=latency?latency*.75+elapsed*.25:elapsed;
        const allowed=new Set(ids),items=new Map(list.filter(x=>validId(x?.id)&&allowed.has(compactId(x.id))).map(x=>[compactId(x.id),x]));
        for(const id of ids){const old=cached.get(id),dto=items.get(id)||null;const stable=old&&JSON.stringify(old.dto)===JSON.stringify(dto)?old.dto:dto;cached.delete(id);cached.set(id,{at:Date.now(),dto:stable});changedIds.add(id);}
        trim();dirty=true;windowWork260.completed++;
      }).catch(error=>{
        if(dead||!alive()||job!==generation||busy!==pending||pending.control.signal.aborted)return;
        windowWork260.errors++;if(/^HTTP (401|403)$/.test(error.message)){onDenied();return;}
        if(pending.speculative){prefetchRetryAt=Date.now()+15000;return;}
        failed=true;more.hidden=false;status.textContent='Nie udało się pobrać kart. Spróbuj ponownie.';
      }).finally(()=>{finish?.();if(busy===pending){busy=null;queue();}});
    }
    function scheduleData(v,start,end,origin=grid.getBoundingClientRect().top+layout.padding){
      if(failed||document.hidden)return;
      const first=Math.max(start,rowAt(Math.max(0,v.top-origin))),last=Math.min(end,rowAt(Math.max(0,v.bottom-origin))+1);
      // Select by missing slots INSIDE the requested interval, not by
      // unrelated missing items in the same 24-item page. Never preempt a
      // useful foreground read merely to fill a non-visible buffer.
      function missingPage(a,b,foreground){
        const lo=Math.max(0,a*layout.cols),hi=Math.min(rows.length,b*layout.cols);
        let best=-1,bestScore=Infinity;
        const left=Math.floor(first*layout.cols/BATCH),right=Math.floor(Math.max(first*layout.cols,last*layout.cols-1)/BATCH);
        for(let i=lo;i<hi;i++)if(need(i)){
          const key=Math.floor(i/BATCH);
          const score=foreground?(direction>0?-key:key):Math.max(left-key,key-right,0)*2+((direction<0?key<left:key>right)?0:1);
          if(score<bestScore){best=key;bestScore=score;}
        }
        return best;
      }
      const visibleKey=missingPage(first,last,true),bufferKey=visibleKey<0?missingPage(start,end,false):-1;
      const key=visibleKey>=0?visibleKey:bufferKey;
      if(key>=0){
        const visible=visibleKey>=0;
        cancelPrefetch();
        if(busy){
          const overlaps=(lo,hi)=>busy.key*BATCH<hi*layout.cols&&(busy.key+1)*BATCH>lo*layout.cols;
          if(busy.key===key||overlaps(first,last)){
            if(visible&&busy.speculative){busy.speculative=false;windowWork260.visiblePromotions++;}
            if(!busy.reused){busy.reused=true;windowWork260.reusedInFlight++;}return;
          }
          if(!visible){if(!busy.keptOverscan){busy.keptOverscan=true;windowWork260.keptOverscan++;}return;}
          const nearby=overlaps(start,end)||Math.abs(busy.key-key)<=1;
          const age=performance.now()-busy.started;
          // Give a nearby request a single, bounded opportunity to finish.
          // The deadline belongs to the request, never extends on scroll.
          if(nearby&&latency>0&&latency<=350&&age<latency+90){
            if(!busy.grace){busy.grace=true;busy.graceUntil=performance.now()+Math.min(90,Math.max(1,latency+30-age));windowWork260.grace++;}
            if(performance.now()<busy.graceUntil){prefetchTimer=setTimeout(()=>{prefetchTimer=0;queue();},Math.max(1,busy.graceUntil-performance.now()));return;}
          }
          abortPage(nearby?'near':'far');
        }
        // During rapid scroll coalesce successive visible misses only after
        // a preemption; first paint and stable viewport are never delayed.
        if(visible&&lastPreemptAt&&Date.now()-lastPreemptAt<110&&Date.now()-scrollAt<35){
          windowWork260.coalescedVisible++;prefetchTimer=setTimeout(()=>{prefetchTimer=0;queue();},35);return;
        }
        if(!visible&&Date.now()<prefetchRetryAt){prefetchTimer=setTimeout(()=>{prefetchTimer=0;queue();},Math.max(1,prefetchRetryAt-Date.now()));return;}
        if(!visible&&Date.now()-scrollAt<100){windowWork260.deferredOverscan++;prefetchTimer=setTimeout(()=>{prefetchTimer=0;queue();},100);return;}
        if(visible)windowWork260.priorityPages++;
        requestPage(key,!visible);return;
      }
      if(busy)return;
      // Data-only buffer: three rows on BOTH sides of the actual viewport.
      // Do not mount extra DOM or prepare unbounded pages while idle. The
      // observed request duration is a pressure signal, not a network type.
      const now=Date.now(),constrained=latency>600||navigator.connection?.saveData===true||adaptiveDelay()>0;
      const reversing=now<reverseUntil,fast=now<fastUntil;
      const extra=constrained?0:fast||reversing?3:2;
      const dataStart=Math.max(0,Math.min(start,first-3)-(direction<0||reversing?extra:0));
      const dataEnd=Math.min(prefix.length-1,Math.max(end,last+3)+(direction>0||reversing?extra:0));
      const left=Math.floor(dataStart*layout.cols/BATCH),right=Math.floor((Math.min(rows.length,dataEnd*layout.cols)-1)/BATCH);
      const visibleLeft=Math.floor(first*layout.cols/BATCH),visibleRight=Math.floor((Math.min(rows.length,last*layout.cols)-1)/BATCH);
      let nextKey=-1,best=Infinity;
      // Nearest missing page wins; direction is only a tie-breaker. The
      // opposite side is always considered, even if the preferred side is full.
      for(let key=left;key<=right;key++){
        if(!missingInPage(key))continue;
        const distance=Math.max(visibleLeft-key,key-visibleRight,0);
        const score=distance*2+((direction<0?key<visibleLeft:key>visibleRight)?0:1);
        if(score<best){best=score;nextKey=key;}
      }
      if(Date.now()<prefetchRetryAt||nextKey<0){cancelPrefetch();return;}
      if(prefetchTimer&&prefetchKey===nextKey)return;
      cancelPrefetch();prefetchKey=nextKey;
      if(constrained)adaptiveMetrics.dataConstrained++;
      const job=generation;
      const idle=()=>{prefetchTimer=0;if(job!==generation||dead||!alive()||busy||failed||document.hidden){prefetchKey=-1;return;}
        // Recompute the speculative extent if pressure appeared after scheduling.
        if(!constrained&&(adaptiveDelay()>0||navigator.connection?.saveData===true)){prefetchKey=-1;queue();return;}
        const quiet=constrained?350:100,remaining=quiet-(Date.now()-scrollAt);
        if(remaining>0){prefetchTimer=setTimeout(idle,remaining+20);return;}
        prefetchKey=-1;requestPage(nextKey,true);};
      prefetchTimer=setTimeout(idle,constrained?400:120);
    }
    function paint(){
      if(dead||!alive()||!rows.length||document.hidden)return;
      const diag=globalThis.window?.MisioFlixDiagnosticSession,op=metric==='own-library'?'own-library':'listing';
      const finish=diag?.measure?.(op+'.renderWindow'),legacyFinish=!finish?diag?.start?.(op+'.renderWindow'):null;
      const readFinish=diag?.measure?.(op+'.readWindow');
      const paintStarted=performance.now(),job=generation;let prepared=false,readMs=0;
      try{
        const v=viewport();
        // Avoid parsing grid tracks on every scroll frame. Resize and
        // personalization still invalidate the measured geometry.
        const width=grid.clientWidth;
        const g=layout&&!layoutDirty&&layout.clientWidth===width?layout:geometry();
        if(!g||v.bottom<=v.top)return;g.clientWidth=width;
        let origin=grid.getBoundingClientRect().top+g.padding;
        const old=layout,oldY=v.top-origin,oldRow=old?rowAt(Math.max(0,oldY)):0;
        const anchor=old&&oldY>0?{index:oldRow*old.cols,offset:oldY-prefix[oldRow]}:null;
        let targetY=null;
        const geometryChanged=!old||old.key!==g.key||layoutDirty;
        if(geometryChanged){for(const node of mounted.values())measuredBoxes.delete(node);layout=g;layoutDirty=false;heights.clear();measureRows.clear();measureAll=true;rebuild();dirty=true;reconcileAll=true;measure=true;if(anchor){const row=Math.floor(anchor.index/g.cols);targetY=prefix[row]+Math.min(anchor.offset,g.estimate);}}
        if(restore){
          const resolved=restore.anchor?window.MisioFlixUnitedViews?.resolveViewAnchor?.(restore.anchor,rows.map(x=>compactId(x.id))):null;
          const i=resolved?.index??rows.findIndex(x=>compactId(x.id)===restore.id);
          if(i>=0)targetY=prefix[Math.floor(i/layout.cols)]+Math.min(resolved&&resolved.key!==restore.id?0:restore.offset,layout.estimate);
          restore=null;
        }
        const y=v.top-origin,height=v.bottom-v.top;
        if(measure&&!geometryChanged){
          measure=false;let changed=false,earliest=Infinity;const anchorRow=rowAt(Math.max(0,y)),before=prefix[anchorRow];
          for(let r=range[0];r<range[1];r++){
            if(!measureAll&&!measureRows.has(r)){windowWork260.skippedRows++;continue;}
            windowWork260.measuredRows++;let h=0,complete=true;
            for(let i=r*layout.cols;i<Math.min(rows.length,(r+1)*layout.cols);i++){const node=mounted.get(i);if(!node?.dataset.mfOwnLibraryItem){complete=false;break;}const box=measuredBoxes.get(node);if(box&&Math.abs(box.w-layout.width)<1){h=Math.max(h,box.h);windowWork260.observerHeights++;}else{h=Math.max(h,node.getBoundingClientRect().height);windowWork260.layoutReads++;}}
            if(complete&&h>0){if(Math.abs((heights.get(r)??layout.estimate)-h)>.5){changed=true;earliest=Math.min(earliest,r);}heights.set(r,h);}
          }
          measureRows.clear();measureAll=false;
          if(changed){
            // Calibrate unknown rows once per layout from real, complete rows.
            // Keep individual measured heights, never change actual card CSS.
            if(!layout.calibrated&&heights.size){const samples=[...heights.values()].sort((a,b)=>a-b);layout.estimate=samples[Math.floor(samples.length/2)];layout.calibrated=true;earliest=0;}
            rebuild(earliest);if(y>0)targetY=y+prefix[anchorRow]-before;dirty=true;reconcileAll=true;
          }
        }
        const localTop=targetY??(v.top-origin);
        if(targetY===null&&lastScrollY!==null&&Math.abs(localTop-lastScrollY)>2){
          const now=Date.now(),next=localTop<lastScrollY?-1:1,delta=Math.abs(localTop-lastScrollY),dt=Math.max(1,now-motionAt);
          if(next!==direction&&motionAt&&dt<700)reverseUntil=now+1500;
          if(delta>height||motionAt&&dt<250&&delta/dt>height/300)fastUntil=now+1500;
          direction=next;motionAt=now;
        }else if(targetY!==null){motionAt=0;}
        lastScrollY=localTop;
        const buffer=Math.max(150,height*BUFFER),n=prefix.length-1;
        let start=rowAt(Math.max(0,localTop-buffer)),end=Math.min(n,rowAt(Math.max(0,localTop+height+buffer))+1);
        if(end<=start)end=Math.min(n,start+1);
        // Keep the focused row until the user actually scrolls it out of range.
        const focused=document.activeElement?.closest?.('[data-mf-own-library-index]');
        if(focused&&grid.contains(focused)){const r=Math.floor(Number(focused.dataset.mfOwnLibraryIndex)/layout.cols);if(r>=start-1&&r<=end){start=Math.min(start,r);end=Math.min(n,Math.max(end,r+1));}}
        // Preserve the full desired data buffer, but do not mount rows of
        // placeholders outside the viewport. Expand as adjacent data arrives.
        const desiredStart=start,desiredEnd=end;
        const visibleStart=Math.max(start,rowAt(Math.max(0,localTop))),visibleEnd=Math.min(end,rowAt(Math.max(0,localTop+height))+1);
        const rowReady=r=>{for(let i=r*layout.cols;i<Math.min(rows.length,(r+1)*layout.cols);i++)if(need(i)&&!(mounted.get(i)?.dataset.mfOwnLibraryItem===itemKey(i)))return false;return true;};
        start=visibleStart;end=visibleEnd;
        while(start>desiredStart&&rowReady(start-1))start--;
        while(end<desiredEnd&&rowReady(end))end++;
        if(focused&&grid.contains(focused)){const r=Math.floor(Number(focused.dataset.mfOwnLibraryIndex)/layout.cols);if(r>=desiredStart&&r<desiredEnd){start=Math.min(start,r);end=Math.max(end,r+1);}}
        windowWork260.placeholderSlotsDeferred+=Math.max(0,(desiredEnd-desiredStart-end+start)*layout.cols);
        const changedWindow=dirty||range[0]!==start||range[1]!==end;
        scheduleData(v,desiredStart,desiredEnd,v.top-localTop);
        readMs=performance.now()-paintStarted;windowWork260.readCount++;windowWork260.readMs+=readMs;readFinish?.(readMs);
        prepared=true;
        return ()=>{
        const commitFinish=diag?.measure?.(op+'.commitWindow'),commitStarted=performance.now();
        try{
        if(dead||!alive()||generation!==job||document.hidden)return;
        if(changedWindow){
          const partial=!reconcileAll&&range[0]===start&&range[1]===end&&changedIds.size>0;
          const affectedRows=new Set();if(partial)for(let i=start*layout.cols;i<Math.min(rows.length,end*layout.cols);i++)if(changedIds.has(itemKey(i)))affectedRows.add(Math.floor(i/layout.cols));
          dirty=false;reconcileAll=false;changedIds.clear();range=[start,end];const a=start*layout.cols,b=Math.min(rows.length,end*layout.cols);
          for(const [i,node] of mounted)if(i<a||i>=b){retire(node);mounted.delete(i);}
          const topHeight=Math.max(0,prefix[start]-layout.gap),bottomHeight=Math.max(0,prefix[n]-prefix[end]-layout.gap);
          if(top.hidden!==(start===0))top.hidden=start===0;if(bottom.hidden!==(end===n))bottom.hidden=end===n;
          if(top.style.height!==topHeight+'px')top.style.height=topHeight+'px';if(bottom.style.height!==bottomHeight+'px')bottom.style.height=bottomHeight+'px';
          let cursor=bottom,changedCards=false;
          // Reverse insertion avoids replacing retained cards, preserving handlers and focus.
          for(let i=b-1;i>=a;i--){
            // A confirmed batch only changes its own rows. Other rows retain
            // their nodes, order, handlers and measurements.
            if(partial&&!affectedRows.has(Math.floor(i/layout.cols))&&mounted.has(i)&&mounted.get(i).nextSibling===cursor){cursor=mounted.get(i);windowWork260.skippedSlots++;continue;}
            const id=itemKey(i),entry=readKnown(i);let node=mounted.get(i);
            const known=entry&&(entry.authorized||Date.now()-entry.at<MAX_AGE||node?.dataset.mfOwnLibraryItem),dto=known?entry.dto:null;
            if(entry){cached.delete(id);cached.set(id,entry);}
            if(!node||dto&&node._mfOwnDto!==dto||!dto&&!node.classList.contains('mf-own-library-placeholder')){
              if(node){resize?.unobserve(node);measuredBoxes.delete(node);node.remove();shareDiscardedPosters(node);}
              if(dto){node=takeCard(id,dto)||render(dto,takePoster(id,dto));node._mfOwnDto=dto;node.dataset.mfOwnLibraryItem=id;resize?.observe(node);changedCards=true;}
              else{node=own('div','mf-own-library-placeholder');node.setAttribute('aria-hidden','true');}
              node.dataset.mfOwnLibraryIndex=String(i);mounted.set(i,node);measureRows.add(Math.floor(i/layout.cols));measure=true;
            }
            if(!dto){const h=(heights.get(Math.floor(i/layout.cols))??layout.estimate)+'px',label=known?'Pozycja niedostępna':'';if(node.style.height!==h)node.style.height=h;if(node.textContent!==label)node.textContent=label;}
            if(node.nextSibling!==cursor){grid.insertBefore(node,cursor);windowWork260.slotWrites++;}else windowWork260.unchangedSlots++;cursor=node;
          }
          if(!failed){const label='Pozycje '+(a+1)+'–'+b+' z '+rows.length;if(status.textContent!==label)status.textContent=label;}
          trim();if(changedCards)afterMount?.();if(measure)queue();
        }
        // Ordinary scroll: reuse pre-commit geometry. Anchor correction is
        // retained for changed row heights and restoring scroll position.
        if(targetY!==null){windowWork260.anchorReads++;adjust(v,grid.getBoundingClientRect().top+g.padding+targetY-v.top);queue();}
        const actualY=localTop,firstRow=rowAt(Math.max(0,actualY)),i=firstRow*layout.cols;
        lastPosition={id:itemKey(i),index:i,offset:Math.max(0,actualY-prefix[firstRow])};
        schedulePosters();
        }finally{const ms=performance.now()-commitStarted;windowWork260.commitCount++;windowWork260.commitMs+=ms;commitFinish?.(ms);if(!adaptiveObserver)adaptiveNoteCpu(readMs+ms,'paint');finish?.(readMs+ms);legacyFinish?.();}
        };
      }finally{if(!prepared){const ms=performance.now()-paintStarted;if(!adaptiveObserver)adaptiveNoteCpu(ms,'paint');readFinish?.(ms);finish?.(ms);legacyFinish?.();}}
    }
    function retry(){failed=false;more.hidden=true;queue();}
    function onVisibility(){if(document.hidden)clearPool();else{dirty=true;reconcileAll=true;measure=true;queue();}}
    grid.addEventListener('load',schedulePosters,true);grid.addEventListener('error',schedulePosters,true);
    posterConnection?.addEventListener?.('change',onPosterConnection);
    for(const name of recycleEvents)window.addEventListener(name,onPoolDecoration);
    window.addEventListener('scroll',scroll,{capture:true,passive:true});window.addEventListener('resize',invalidateLayout);window.addEventListener('misioflix-appearance-changed',invalidateLayout);document.addEventListener('visibilitychange',onVisibility);more.addEventListener('click',retry);
    return {reset,remember,invalidate(ids){for(const id of ids){cached.delete(id);changedIds.add(id);}if(busy)abortPage("reset");dirty=true;queue();},dispose(){dead=true;generation++;if(busy)abortPage("dispose");cancelPrefetch();if(raf)cancelAnimationFrame(raf);if(frameTicket)window.MisioFlixFrameBatch?.cancel(frameTicket);resize?.disconnect();unsubscribePosterBudget?.();clearPool(true);grid.removeEventListener('load',schedulePosters,true);grid.removeEventListener('error',schedulePosters,true);posterConnection?.removeEventListener?.('change',onPosterConnection);for(const name of recycleEvents)window.removeEventListener(name,onPoolDecoration);window.removeEventListener('scroll',scroll,true);window.removeEventListener('resize',invalidateLayout);window.removeEventListener('misioflix-appearance-changed',invalidateLayout);document.removeEventListener('visibilitychange',onVisibility);more.removeEventListener('click',retry);cached.clear();mounted.clear();}};
  }
  const ownLibraryPositions=new Map();let ownPositionOwner='';
  function ownPositionKey(identity,hash){if(identity!==ownPositionOwner){ownLibraryPositions.clear();ownPositionOwner=identity;}return hash;}
  function saveOwnPosition(identity,hash,position){if(!position||identity!==registryIdentity())return;const key=ownPositionKey(identity,hash);ownLibraryPositions.delete(key);ownLibraryPositions.set(key,position);while(ownLibraryPositions.size>20)ownLibraryPositions.delete(ownLibraryPositions.keys().next().value);}
  function closeOwnLibraryPage(){
    if(!ownPage)return;
    const old=ownPage;ownPage=null;old.dispose();closeCardInfo();
    document.documentElement.classList.remove('mf-own-library-active');
  }
  function mountOwnLibraryPage(host,spec){
    const identity=registryIdentity();
    closeOwnLibraryPage();
    const root=own('section','mf-home-0412 mf-own-library-root');root.id='mf-home-0412';
    const header=own('header','mf-collections-page-header'),heading=own('h1','','Biblioteka'),back=set(own('a','mf-collections-page-back','← Strona główna'),'href','#/home');
    const compatibility=own('button','mf-home-button','Otwórz w Jellyfinie');compatibility.type='button';compatibility.hidden=true;
    const toolbar=own('div','mf-own-library-tools'),nav=own('nav','mf-own-library-nav'),status=own('p','mf-home-search-status','Sprawdzanie dostępu do biblioteki…');status.setAttribute('role','status');
    const grid=nativeItemsContainer('mf-own-library-grid');const more=own('button','mf-home-button mf-own-library-retry','Spróbuj ponownie');more.type='button';more.hidden=true;
    const refresh=own('button','mf-home-button','Odśwież');refresh.type='button';refresh.hidden=true;
    append(header,back,heading,refresh,compatibility);append(root,header,nav,toolbar,status,grid,more);host.classList.add('mf-own-library-host');host.prepend(root);
    document.documentElement.classList.add('mf-own-library-active');
    let accessRows=null;let generation=0,disposed=false,ordered=[],catalog=null,watch=null,pendingPosition=ownLibraryPositions.get(ownPositionKey(identity,window.location.hash))||null;
    const page={identity,host,root,spec,hash:window.location.hash,library:null,updateSpec,applyUnitedGeneration(ids,watchChanged=false){
      if(!catalog||!page.library||!alive())return;
      const u=unitedRuntime(),data=u?.store.ready()?u.views.catalog('own',page.library.id):null;if(!data)return;
      const next=new Set(data.items.map(x=>compactId(x.id)));const changed=new Set([...ids].filter(id=>next.has(id)||catalog.some(x=>compactId(x.id)===id)));
      const needsWatch=page.spec.filters.watch!=='all'||page.spec.sort==='finish';
      if(!changed.size&&!(watchChanged&&needsWatch))return;
      pendingPosition=virtual.remember();if(changed.size)virtual.invalidate?.(changed);accessRows=next;
      setOwnCatalog(data,needsWatch?u.views.read('/home/recommendation-watch-status'):null,needsWatch);renderOrdered(true);
    },refreshWatch(detail){if(!catalog)return;
      const changes=detail?.complete===true&&Array.isArray(detail.rows)&&detail.rows.length?detail.rows:null;
      if(changes&&watch){const roots=changes.map(row=>['Movie','Series'].includes(row?.type)&&validId(row.id)?compactId(row.id):['Season','Episode'].includes(row?.type)&&validId(row.id)&&validId(row.rootId)?compactId(row.rootId):null);
        if(roots.every(Boolean)){const changed=new Set(roots);if(!catalog.some(item=>changed.has(compactId(item.id))))return;}}
      watch=null;if(page.spec.filters.watch!=='all'||page.spec.sort==='finish')refreshWatchOnly();},rename(lib){page.library=lib;heading.textContent=lib.name;},refreshLinks,deny,reloadForRevision(){if(catalog){pendingPosition=virtual.remember();void load();}},dispose(){saveOwnPosition(identity,page.hash,virtual.remember());disposed=true;generation++;virtual.dispose();root.remove();shareDiscardedPosters(root);host.classList.remove('mf-own-library-host');}};
    ownPage=page;
    const alive=()=>!disposed&&ownPage===page&&root.isConnected&&identity===registryIdentity()&&owner===currentToken()&&page.hash===window.location.hash&&Boolean(ownLibraryRoute())&&(page.spec.invalid?ownLibraryRoute()?.invalid:ownLibraryRoute()?.id===page.spec.id&&ownLibraryRoute()?.server===page.spec.server);
    const virtual=ownLibraryWindow(grid,more,status,alive,(ids,signal)=>request('/home/library-cards?libraryId='+encodeURIComponent(spec.id)+'&ids='+encodeURIComponent(ids.join(',')),'GET',undefined,18000,signal),()=>deny('Biblioteka nie istnieje lub nie masz do niej dostępu.'),{readRetained:(id,row)=>{
      if(!accessRows?.has(id)||identity!==registryIdentity())return null;
      const u=typeof unitedRuntime==='function'?unitedRuntime():null;if(u?.store.ready()&&!u.dirty){const dto=u.views.card(id,spec.id);return dto&&dto.type===row.type?{dto,at:Date.now(),authorized:true}:null;}
      if(metadataIdentity!==identity)return null;
      const e=scopedSharedCard(id,spec.id);if(!e)return null;
      try{const dto=JSON.parse(e.json);return compactId(dto.id)===id&&dto.type===row.type?{dto,at:e.at,authorized:true}:null;}catch{return null;}
    }});
    function current(job){return alive()&&job===generation;}
    function refreshLinks(){
      if(!alive())return;
      const registry=ownRegistryCurrent();nav.replaceChildren();
      for(const lib of registry?.rows||[]){if(!ownLibraryKinds.has(lib.category))continue;const a=set(own('a','mf-home-folder-button',lib.name),'href',ownLibraryHref(lib.id));if(lib.id===spec.id)a.setAttribute('aria-current','page');nav.append(a);}
    }
    function deny(message){
      generation++;accessRows=null;ordered=[];catalog=null;watch=null;pendingPosition=null;ownLibraryPositions.delete(ownPositionKey(identity,page.hash));virtual.reset([]);toolbar.hidden=true;more.hidden=true;more.disabled=false;refresh.hidden=false;compatibility.hidden=true;page.library=null;heading.textContent='Biblioteka niedostępna';status.textContent=message;
      closeCardInfo();
    }
    function applyOptions(){
      if(!alive()||!page.library||!catalog)return;
      const next={...page.spec,sort:sort.value,filters:{audio:audio.value,subtitles:subtitles.value,watch:watchFilter.value},genre:genre.value,search:search.value};
      window.location.hash=ownLibraryHref(spec.id,next);
    }
    const field=(label,control)=>{const box=own('label','mf-own-library-field',label);box.append(control);toolbar.append(box);return control;};
    function select(label,values,selected){const e=own('select','mf-home-button');for(const [v,t] of values)e.append(optionNode(v,t));e.value=selected;e.addEventListener('change',applyOptions);return field(label,e);}
    const sort=select('Sortowanie',[['title','Nazwa A–Z'],['title-desc','Nazwa Z–A'],['latest','Ostatnio dodane'],['oldest','Najstarsze dodane'],['recent','Ostatnio oglądane'],['finish','Dokończ'],['random','Losowo'],['year-desc','Rok malejąco'],['year-asc','Rok rosnąco']],spec.sort);
    const audio=select('Audio',[['default','Domyślne'],['all','Wszystkie'],['pl','PL'],['original','Inne']],spec.filters?.audio);
    const subtitles=select('Napisy',[['default','Domyślne'],['all','Wszystkie'],['pl','PL'],['other','EN']],spec.filters?.subtitles);
    const watchFilter=select('Status',[['all','Wszystkie'],['unwatched','Nierozpoczęte'],['started','Rozpoczęte'],['completed','Zakończone']],spec.filters?.watch);
    const genre=select('Gatunek',[['','Wszystkie']],spec.genre||'');
    const search=own('input','mf-home-button');search.type='search';search.maxLength=200;search.value=spec.search||'';search.addEventListener('change',applyOptions);field('Tytuł',search);
    toolbar.hidden=true;
    function renderOrdered(retainMounted=false){
      generation++;
      ordered=ownLibraryOrder(catalog,page.spec,watch);toolbar.hidden=false;status.textContent=ordered.length+' pozycji';
      virtual.reset(ordered,pendingPosition,true,retainMounted);pendingPosition=null;
    }
    function updateSpec(nextSpec){
      saveOwnPosition(identity,page.hash,virtual.remember());page.spec=nextSpec;page.hash=window.location.hash;pendingPosition=null;
      sort.value=nextSpec.sort;audio.value=nextSpec.filters.audio;subtitles.value=nextSpec.filters.subtitles;watchFilter.value=nextSpec.filters.watch;
      if(nextSpec.genre&&![...genre.options].some(o=>o.value===nextSpec.genre))genre.append(optionNode(nextSpec.genre,nextSpec.genre));genre.value=nextSpec.genre;search.value=nextSpec.search;
      if(!catalog){void load();return;}
      if((nextSpec.filters.watch!=='all'||nextSpec.sort==='finish')&&(!watch||!watchIndexFresh()))refreshWatchOnly(false);
      else renderOrdered(true);
    }
    function refreshWatchOnly(preserve=true){
      if(preserve)pendingPosition=virtual.remember();
      const job=++generation;virtual.reset([]);more.hidden=true;toolbar.hidden=true;status.textContent='Pobieranie statusów oglądania…';
      void readWatchIndex('/home/recommendation-watch-status').then(statuses=>{if(!current(job))return;watch=makeWatchMap(statuses);renderOrdered();}).catch(()=>{if(current(job)){status.textContent='Nie udało się odczytać statusów. Odśwież bibliotekę.';refresh.hidden=false;}});
    }
    function makeWatchMap(statuses){
      if(!statuses||typeof statuses!=='object'||Array.isArray(statuses))throw Error('Nieprawidłowe statusy');
      const map=new Map(),malFrame=window.MisioFlixMalProposalFrames?.();for(const [id,value] of Object.entries(statuses))if(validId(id))map.set(compactId(id),normalizeRecommendationWatchStatus(recommendationFrameStatus(id,value,malFrame)));return map;
    }
    function setOwnCatalog(raw,statuses,needsWatch){
      if(!Array.isArray(raw?.items))throw Error('Nieprawidłowy katalog');
      catalog=raw.items;watch=needsWatch?makeWatchMap(statuses):null;
      const names=[...new Set(catalog.filter(x=>['Movie','Series'].includes(x.type)).flatMap(x=>Array.isArray(x.genres)?x.genres:[]).filter(x=>typeof x==='string'&&x.trim()))].sort((a,b)=>a.localeCompare(b,'pl'));
      genre.replaceChildren(optionNode('','Wszystkie'),...names.map(name=>optionNode(name,name)));if(page.spec.genre&&!names.includes(page.spec.genre))genre.append(optionNode(page.spec.genre,page.spec.genre));genre.value=page.spec.genre;
    }
    async function load(force=false){
      const job=++generation;accessRows=null;ordered=[];catalog=null;watch=null;virtual.reset([]);toolbar.hidden=true;more.hidden=true;status.textContent='Sprawdzanie dostępu do biblioteki…';refresh.disabled=true;
      try{
        if(spec.invalid||!identity||spec.server!==JSON.parse(identity)[0]){deny('Nieprawidłowy adres biblioteki lub inny serwer.');return;}
        const unified=typeof unitedRuntime==='function'?unitedRuntime():null;
        if(force&&unified&&!unified.unsupported)await ensureUnited(unified,true,false,true);
        if(!current(job))return;
        const libs=await readLibraryRegistry(false);if(!current(job))return;
        const lib=libs.find(row=>row.id===spec.id&&ownLibraryKinds.has(row.category));if(!lib){deny('Biblioteka nie istnieje lub nie masz do niej dostępu.');return;}
        page.rename(lib);refreshLinks();compatibility.hidden=false;refresh.hidden=false;
        status.textContent='Ładowanie katalogu biblioteki…';
        const needsWatch=page.spec.filters.watch!=='all'||page.spec.sort==='finish';
        const statusRead=needsWatch?readWatchIndex('/home/recommendation-watch-status'):Promise.resolve(null);statusRead.catch(()=>{});
        const [raw,statuses]=await Promise.all([readOwnCatalog(lib),statusRead]);
        if(!current(job))return;
        // A successful canonical scoped sync also authorizes its current rows.
        // Reuse cards obtained from the same library's shelves on first entry.
        if(lib.catalogSync===true&&raw.languageRevision!=null&&String(raw.languageRevision)===String(languageIndexRevision)&&Array.isArray(raw.items))accessRows=new Set(raw.items.map(x=>compactId(x.id)));
        setOwnCatalog(raw,statuses,needsWatch);
        renderOrdered();
      }catch(error){if(current(job)){if(/^HTTP (401|403)$/.test(error.message)){deny('Biblioteka nie istnieje lub nie masz do niej dostępu.');return;}virtual.reset([]);status.textContent='Nie udało się otworzyć biblioteki. Odśwież lub użyj trybu Jellyfin.';refresh.hidden=false;}}
      finally{if(alive())refresh.disabled=false;}
    }
    refresh.addEventListener('click',()=>{invalidateWatchIndex();clearSharedMetadata();clearSharedPosters();pendingPosition=virtual.remember();void load(true);});
    compatibility.addEventListener('click',()=>{
      if(!alive()||!page.library)return;
      const href=page.library.href;
      if(!setOwnLibrariesEnabled(false)){status.textContent='Nie można zapisać trybu zgodności w tej przeglądarce.';return;}
      reconcileOwnMenuLinks();closeOwnLibraryPage();window.location.hash=LIBRARY_ROUTE.test(href)?libraryListUrl(spec.id,href)||href:href;
    });
    void load();return page;
  }

  let startupProbe=null,startupPosterPriority=null;
  function noteStartupRail(area,kind){startupProbe?.note(area,kind);startupPosterPriority?.note(area);visiblePosterLoader?.note?.(area,startupPosterPriority);if(kind===1&&partialCurrent(unitedState))unitedState.startupGate?.watch(area);}
  function mount(host){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('home.mount');try{
    if(mounting)return;
    mounting=true;
    try{
      epoch++;homeViewIdentity=registryIdentity();historyIndexCache=null;carouselFactsCache=null;clearFinishFacts();
      const serial=epoch;
      startupProbe?.stop();startupProbe=window.MisioFlixDiagnosticSession?.homeStartup?.(serial)||null;
      startupPosterPriority?.stop();startupPosterPriority=window.MisioFlixDiagnostics?.createHomePosterPriority?.(window,()=>isCurrent(serial))||null;
      homePreferences={pins:[],genres:[],libraries:null,genreOrder:[]};homePreferencesReady=false;homePreferencesBusy=false;
      recommendationCatalogReady=false;defaultRecommendationPresets=[];recommendationGenreOptions.clear();closeGenrePicker();
      homeRoot=own('div','mf-home-0412');
      homeRoot.id='mf-home-0412';
      homeHost=host;
      discoveryRefs = discoverySection();
      homeRoot.appendChild(hero(discoveryRefs.section));
      paintFolderButtons();
      showHiddenResume=false;
      resumeData={items:[],hidden:[]};nativePlayUntil=0;
      homeRoot.appendChild(resumeShelf());
      homeRoot.appendChild(makeWatchlistShelf());
      const savedView=homeViewSaved();homePositionPending=!collectionsRoute()&&savedView?.position?{serial,position:savedView.position}:null;
      recommendationIncludeAnime=savedView?.anime??true;
      recommendationAudioMode=savedView?.audio||'default';
      recommendationSubtitlesMode=savedView?.subtitles||'default';
      recommendationWatchMode=savedView?.watch||'all';resetRecommendationWatchStatuses();
      libraryObserver?.disconnect();libraryObserver=null;libraryChoices=[];libraryChoicesReady=false;libraryFilters=savedView?.libraryFilters?{...savedView.libraryFilters}:{audio:"default",subtitles:"default",watch:"all"};libraryFilterIndex=null;
      const switches=own('div','mf-home-switches');
      append(switches,homeContentModeToggle(),recommendationAnimeToggle());
      switches.appendChild(recommendationAudioToggle());
      switches.appendChild(recommendationSubtitlesToggle());
      switches.appendChild(recommendationWatchToggle());
      append(switches,libraryFilterToggle('audio'),libraryFilterToggle('subtitles'),libraryFilterToggle('watch'),genrePickerToggle(),libraryPickerToggle());
      homeRoot.appendChild(switches);
      collectionsPage=createCollectionsPage();
      collectionsLoad={busy:false,loaded:false,offset:0,hasMore:true,requestId:0};
      homeRoot.appendChild(collectionsPage.section);
      const rowsArea=own('div','mf-home-rows');
      rowsArea.id='mf-home-rows';
      rowsArea.hidden=true; // Hidden whenever the proposals view is active.
      rowsArea.appendChild(own('p','mf-home-empty','Ładowanie bibliotek…'));
      homeRoot.appendChild(rowsArea);
      const genreArea=own('div','mf-home-rows mf-home-recommendations');
      genreArea.id='mf-home-recommendations';genreArea.hidden=false; // Default green proposals mode.
      homeRoot.appendChild(genreArea);
      recommendationInitialized=false;for(const r of recommendationRows.values())r.rail?.clear();recommendationRows.clear();
      clearRecommendationCardCache();recommendationGenresById.clear();
      host.prepend(homeRoot);startupProbe?.setRoot?.(homeRoot);startupProbe?.mark('home-shell');
      beginHomePositionRestore();observeCollectionsFeed();
      document.documentElement.classList.add('mf-home-custom-active');
      syncCollectionsPage();
      // Launch the shared small authenticated read immediately after the
      // shell exists. Preferences, registry and independent panels can
      // proceed in parallel; none owns the start of the preview anymore.
      const earlyUnited=unitedRuntime();
      if(partialCurrent(earlyUnited))void partialStartup(earlyUnited).catch(()=>stopUnitedPartial(earlyUnited,false,true));
      homePreferencesPromise=loadHomePreferences(serial);
      librariesReadyPromise=loadLibraries(serial).catch(()=>{});
      if(savedView?.mode==='libraries')homeRoot.querySelector('.mf-home-content-mode-toggle')?.mfRestoreMode?.('libraries');
      // Full search catalogs and the global watch index are fetched on demand.
      // The shared watch index is also prepared after visible foreground work.
      const startup=beginStartupWatchlist(serial);
      const resumeReady=loadResume(serial),watchlistReady=paintWatchlistShelf(),proposalsReady=savedView?.mode==='libraries'?Promise.resolve():prepareRecommendations(serial);
      // Cache hit/no selected rails/failed proposal request => ordinary watchlist.
      void proposalsReady.then(()=>finishStartupWatchlist(startup),()=>finishStartupWatchlist(startup));
      void Promise.allSettled([librariesReadyPromise,resumeReady,watchlistReady,proposalsReady]).then(()=>{if(isCurrent(serial))startupProbe?.mark('home-startup-tasks-settled');if(homePositionPending?.serial===serial){homePositionPending.settled=true;restoreHomePositionSoon();}});
      void Promise.allSettled([librariesReadyPromise,proposalsReady,homePreferencesPromise]).then(()=>{
        if(isCurrent(serial)&&homePreferencesReady){scheduleWatchWarmup(serial);void restoreListingOnHome(serial);}
      });
    }finally{mounting=false;}
  }finally{mfPerfEnd243?.();}}
  function unmountHome(){
    startupProbe?.stop();startupProbe=null;startupPosterPriority?.stop();startupPosterPriority=null;
    if(homeRoot?.classList.contains('mf-collections-page-active'))rememberCollectionsView();else if(homeRoot)rememberHomeView();
    stopUnitedPartial(unitedState);
    stopHomePositionRestore();
    retainUnitedHomeOrder(true);retainedShelfAccess=null;
    if(startupWatchlist?.cache&&watchlistCache===startupWatchlist.cache&&(!watchlistCache.ids||watchlistCache.promise))watchlistCache=null;
    finishStartupWatchlist(startupWatchlist);
    clearWatchlistRemove();closeLegend();
    closeGenrePicker();
    closeCardInfo();
    if(homeRoot){
      closeSearch();collectionsPage?.observer?.disconnect();
      recommendationObserver?.disconnect();recommendationObserver=null;
      libraryObserver?.disconnect();libraryObserver=null;libraryChoices=[];libraryChoicesReady=false;libraryFilterIndex=null;
      recommendationInitialized=false;for(const r of recommendationRows.values())r.rail?.clear();recommendationRows.clear();
      recommendationCandidates=[];indexedCandidatePool=null;indexedCandidateMap=null;proposalGenreBaseline=null;proposalPredicateMemo?.clear();recommendationPresets=[];recommendationSeasonGenres.clear();resetRecommendationWatchStatuses();
      recommendationGenresById.clear();recommendationAnimeIds.clear();clearRecommendationCardCache();
      homeRoot.remove();shareDiscardedPosters(homeRoot);homeRoot=null;homeHost=null;
      librariesReadyPromise=null;homePreferencesPromise=null;homePreferencesReady=false;homePreferencesBusy=false;
      homePreferences={pins:[],genres:[],libraries:null,genreOrder:[]};defaultRecommendationPresets=[];recommendationCatalogReady=false;recommendationGenreOptions.clear();
      discoveryRefs=null;collectionsPage=null;collectionsLoad.requestId++;epoch++;historyIndexCache=null;carouselFactsCache=null;clearFinishFacts();watchlistShelf=null;for(const r of rows.values())r.rail?.clear();rows.clear();
    }
    document.documentElement.classList.remove('mf-home-custom-active');
  }
  function reconcile(){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('home.reconcile');try{
    const token=currentToken();
    const identityNow=registryIdentity(),identityChanged=homeCacheIdentity!==identityNow;
    if(identityChanged){if(typeof invalidateUnitedAccess==='function')invalidateUnitedAccess();homeCacheIdentity=identityNow;clearRetainedHome();clearSharedMetadata();clearSharedPosters();clearRecommendationCardCache();watchlistCache=null;invalidateWatchIndex(true);}
    if(globalThis.window?.MisioFlixPlayerActive?.()||unitedState?.identity===identityNow&&unitedState.expired)return;
    const visible=homeRoute() && Boolean(token);
    const host=visible ? (document.querySelector('#indexPage') || document.querySelector('.homePage') || document.querySelector('main')) : null;
    const ownSpec=ownLibraryRoute();
    if(ownSpec&&visible&&host){
      const identity=registryIdentity();
      if(!identity){closeOwnLibraryPage();return;}
      if(homeRoot)unmountHome();
      if(owner!==token||identityChanged){clearRecommendationCardCache();owner=token;}
      if(ownPage?.identity===identity&&ownPage.host===host&&ownPage.root.isConnected&&ownPage.spec.id===ownSpec.id&&ownPage.spec.server===ownSpec.server&&!ownSpec.invalid&&!ownPage.spec.invalid){
        if(ownPage.hash!==window.location.hash)ownPage.updateSpec(ownSpec);
      }else if(!ownPage||ownPage.hash!==window.location.hash||ownPage.identity!==identity||ownPage.host!==host||!ownPage.root.isConnected)mountOwnLibraryPage(host,ownSpec);
      syncOwnRegistry();return;
    }
    closeOwnLibraryPage();
    if(!visible||!host){
      watchIndexScope(); // TTL, session, registry and mutation checks still apply; navigation alone is not a data change.
      processedGenreLink='';
      unmountHome();
      librariesCache=[];
      owner=token;
      return;
    }
    if(owner!==token||identityChanged||homeRoot&&homeViewIdentity!==identityNow){
      retainUnitedHomeOrder();
      closeLegend();closeGenrePicker();
      owner=token;epoch++;historyIndexCache=null;watchlistCache=null;carouselFactsCache=null;clearFinishFacts();watchlistShelf=null;
      closeSearch();recommendationObserver?.disconnect();recommendationObserver=null;for(const r of recommendationRows.values())r.rail?.clear();recommendationRows.clear();recommendationInitialized=false;
      recommendationCandidates=[];indexedCandidatePool=null;indexedCandidateMap=null;proposalGenreBaseline=null;proposalPredicateMemo?.clear();recommendationPresets=[];recommendationSeasonGenres.clear();resetRecommendationWatchStatuses();
      recommendationGenresById.clear();recommendationAnimeIds.clear();clearRecommendationCardCache();
      homeRoot?.remove();homeRoot=null;homeHost=null;discoveryRefs=null;collectionsPage=null;collectionsLoad.requestId++;for(const r of rows.values())r.rail?.clear();rows.clear();resumeData={items:[],hidden:[]};librariesCache=[];
    }
    if(homeRoot && homeRoot.isConnected && homeHost===host){syncCollectionsPage();maybeOpenLinkedGenre();if(homePreferencesReady&&libraryChoicesReady)void restoreListingOnHome(epoch);return;}
    for(const r of rows.values())r.rail?.clear();for(const r of recommendationRows.values())r.rail?.clear();
    homeRoot?.remove();
    window.MisioFlixDiagnosticSession?.homeMounted?.('0.4.143.0');
    mount(host);
  }finally{mfPerfEnd243?.();}}
  // Bound retries for synchronous construction errors; never reload the document.
  let startKey='',startFailures=0,startRetryAt=0,lastStartPhase='';
  function startPhase(phase){if(phase!==lastStartPhase){lastStartPhase=phase;window.MisioFlixStartup?.record?.('home.js',phase);}}
  function safeReconcile(){
    try{
      const token=currentToken(),key=window.location.hash+'|'+token;
      if(key!==startKey){startKey=key;startFailures=0;startRetryAt=0;lastStartPhase='';}
      if(homeRoute()&&token){
        if(!window.MisioFlixMarks||!window.MisioFlixCatalogRules){startPhase('waiting-dependencies');return;}
        if(!document.querySelector('#indexPage,.homePage,main')){startPhase('waiting-host');return;}
      }else if(homeRoute())startPhase('waiting-session');
      if(startFailures>=3||Date.now()<startRetryAt)return;
      reconcile();if(homeRoot?.isConnected||ownPage?.root?.isConnected){startFailures=0;startPhase('ready');}
    }catch{
      startFailures++;startRetryAt=Date.now()+1000*startFailures;startPhase('mount-error');
      try{unmountHome();}catch{}try{closeOwnLibraryPage();}catch{}
      homeRoot?.remove();homeRoot=null;homeHost=null;ownPage?.root?.remove();ownPage=null;
      // A failure before ownPage was assigned can leave the host marker behind.
      for(const host of document.querySelectorAll('.mf-own-library-host')){host.querySelector(':scope > .mf-own-library-root')?.remove();host.classList.remove('mf-own-library-host');}
      document.documentElement.classList.remove('mf-home-custom-active','mf-own-library-active');
      startPhase(startFailures>=3?'fallback':'retry');
    }
  }
  let queued=false;
  function schedule(){
    if(queued)return;
    queued=true;
    window.setTimeout(()=>{queued=false;safeReconcile();},180);
  }
  // Jellyfin 12.4 can occasionally attach its native /mixed scroll component
  // before its scroll-controller method is available on the first cold load.
  // That failure is rendered by the native error boundary; normal navigation
  // remains entirely native. Recover only this exact error ONCE per library
  // visit, then leave it visible if it reoccurs (no refresh loops).
  const MIXED_RECOVERY_KEY = 'misioflix-native-mixed-scroll-retry';
  const mixedRoute = () => /^#\/mixed(?:[?&#]|$)/i.test(window.location.hash || '');
  let mixedRecoveryCheck = 0;
  function checkMixedScrollerError(){
    if(!mixedRoute() || mixedRecoveryCheck)return;
    mixedRecoveryCheck=window.setTimeout(()=>{
      mixedRecoveryCheck=0;
      if(!mixedRoute() || !document.body)return;
      const bodyText=document.body.textContent||'';
      if(!bodyText.includes('TypeError') ||
         !bodyText.includes('e.addScrollEventListener is not a function'))return;
      try{
        if(sessionStorage.getItem(MIXED_RECOVERY_KEY)==='1')return;
        sessionStorage.setItem(MIXED_RECOVERY_KEY,'1');
      }catch{return;} // fail closed: never reload in a loop if storage is blocked
      window.location.reload(); // one retry, same user/library/filter/URL
    },300);
  }

  // A user may have rated/watched items in another tab; never keep that
  // personalized state after the document has been in the background.
  document.addEventListener('visibilitychange',()=>{
    if(document.hidden){stopUnitedPartial(unitedState,false,true);unitedWasHidden=true;return;}
    if(!document.hidden){
      const u=typeof unitedRuntime==='function'?unitedRuntime():null;
      if(u&&!u.unsupported){if(!unitedWasHidden)return;unitedWasHidden=false;touchUnitedActivity();if(!u.store.ready()&&!u.pending){void ensureUnited(u,true).catch(()=>{});return;}
        if(u.streamConnected&&!u.pending&&!u.mutationPromise&&!u.dirty&&!u.verifyNext&&!u.latestSignal&&Date.now()-u.last<UNITED_REFRESH_MS){scheduleUnitedRefresh(u);return;}
        // Foreground authorization joins a live exchange or the confirmed
        // write's queued exchange. Its old presentation stays hidden until
        // the authenticated reply, without aborting other consumers.
        void ensureUnited(u,true,true).catch(()=>{});return;}
      if(typeof invalidateUnitedAccess==='function')invalidateUnitedAccess();
      // Keep technical/version baseline on same-session foreground; revalidate private state.
      for(const entry of retainedShelves.values())entry.at=0;
      clearWatchForChange();
      void checkHomeLanguageRevision(true);
      schedulePendingMalCount();
      clearRecommendationCardCache();
      watchlistCache=null;
      if(homeRoot?.isConnected&&isCurrent(epoch))void paintWatchlistShelf(true);
      if(activeSearch?.kind==='watchlist')activeSearch.reload?.(true);
      if(homeRoot?.isConnected&&isCurrent(epoch)){if(recommendationWatchMode!=='all')void refreshRecommendationWatchStatuses();else scheduleWatchWarmup(epoch);}
      if(homeRoot?.isConnected&&isCurrent(epoch))refreshLibraryWatchFilter();
    }
  });
  // MAL changes can also occur without leaving Home. The next filter redraw
  // must use fresh personalized user state, not a previously hydrated tile.
  window.addEventListener('misioflix-mal-cache-changed',()=>{
    // A local MAL display/cache notification is not a source mutation.
    if(unitedApplying||unitedRuntime()?.store.ready())return;
    clearRecommendationCardCache();
    retainedShelves.clear();retainedShelfBytes=0;
    startupSyncMutation++;
    clearWatchForChange();
    schedulePendingMalCount();
    if(homeRoot?.isConnected&&isCurrent(epoch)){if(recommendationWatchMode!=='all')void refreshRecommendationWatchStatuses();else scheduleWatchWarmup(epoch);}
      if(homeRoot?.isConnected&&isCurrent(epoch))refreshLibraryWatchFilter();
  });
  window.addEventListener('misioflix-mal-updated',()=>{if(!unitedApplying)markUnitedDirty();});
  window.addEventListener('misioflix-watchlist-mal-changed',()=>{
    if(typeof unitedApplying!=='undefined'&&unitedApplying)return;
    if(typeof markUnitedDirty==='function')markUnitedDirty();
    startupSyncMutation++;
    schedulePendingMalCount();
    watchlistCache=null;
    if(homeRoot?.isConnected&&isCurrent(epoch))void paintWatchlistShelf(true);
    if(activeSearch?.kind==='watchlist')activeSearch.reload?.(true);
  });
  // mal-cards-updated only signals DOM decoration (including new posters).
  // It does not change the authenticated Jellyfin tile DTO. Invalidating here
  // made ordinary rendering evict the cache and discard other rails' requests.
  // Actual MAL data changes still invalidate above via mal-cache-changed.
  window.addEventListener('misioflix-local-watch-changed',event=>{
    if(typeof unitedApplying!=='undefined'&&unitedApplying)return;
    if(event.detail?.unitedCommitted===true)return;
    if(event.detail?.mutation===true&&typeof markUnitedDirty==='function')markUnitedDirty();
    if(typeof unitedRuntime==='function'&&unitedRuntime()?.store.ready()&&event.detail?.mutation!==true)return;
    startupSyncMutation++;
    invalidateHomeMutation(event.detail);
    watchlistCache=null;
    clearWatchForChange(event.detail);
    schedulePendingMalCount();
    // Update an existing history row, without creating a playback event.
    if(historyCacheCurrent()&&Array.isArray(event.detail?.rows)){
      for(const row of event.detail.rows){
        const existing=historyIndexCache.map?.get(compactId(row.id));
        if(existing&&!Object.isFrozen(existing)&&['watched','unwatched','started'].includes(row.watchStatus))Object.assign(existing,row);
      }
      globalThis.window?.MisioFlixPaintSearchHistory?.();
    }
    if(homeRoot?.isConnected&&isCurrent(epoch)){if(recommendationWatchMode!=='all')void refreshRecommendationWatchStatuses();else scheduleWatchWarmup(epoch);}
      if(homeRoot?.isConnected&&isCurrent(epoch))refreshLibraryWatchFilter();
  });
  function invalidateCustomCarouselFacts(event){if(unitedApplying||event?.detail?.unitedCommitted===true)return;const u=unitedRuntime();if(u&&!u.unsupported&&(u.store.ready()||u.pending))return;carouselFactsCache=null;clearFinishFacts();if(homeRoot?.isConnected&&isCurrent(epoch)&&recommendationInitialized&&recommendationPresets.some(p=>p.definition))paintRecommendationSets();}
  for(const name of ['misioflix-local-watch-changed','misioflix-mal-cache-changed','misioflix-watchlist-mal-changed','misioflix-personal-rating-changed'])window.addEventListener(name,invalidateCustomCarouselFacts);
  window.addEventListener('misioflix-personal-rating-changed',event=>{
    const id=compactId(event.detail?.id),score=Number(event.detail?.rating);
    if(!currentToken()||!validId(id)||!Number.isInteger(score)||score<1||score>10)return;
    if(!(typeof patchUnitedRating==='function'&&patchUnitedRating(id,score))&&typeof markUnitedDirty==='function')markUnitedDirty();
    startupSyncMutation++; // A late catalogue refresh cannot supersede a confirmed edit.
    invalidateHomeCards(new Set([id]));
    for(const poster of document.querySelectorAll('.mf-home-poster.mf-local-media-poster[data-mf-local-id]')){
      if(compactId(poster.dataset.mfLocalId)!==id)continue;
      let holder=poster.querySelector('.mf-home-stats');
      if(!holder){holder=own('div','mf-home-stats mf-local-media-stats');poster.appendChild(holder);}
      let stat=holder.querySelector('[title="Moja ocena Jellyfin"]');
      if(!stat){
        stat=own('div','mf-home-stat mf-local-media-stat');stat.setAttribute('title','Moja ocena Jellyfin');
        const collection=holder.querySelector('.mf-home-member-collection');
        holder.insertBefore(stat,collection||null);
      }
      globalThis.MisioFlixMarks.fillRow(own,stat,'',score,paw(globalThis.MisioFlixMarks.colors.rating));
    }
  });
  function start(){
    window.MisioFlixCheckHomeLanguageRevision=checkHomeLanguageRevision;
    window.MisioFlixSharedPosterStats=sharedPosterStats;
    window.MisioFlixAdaptiveStats=adaptiveStats;startAdaptiveObserver();
    window.MisioFlixSharedMetadataStats=sharedMetadataStats;
    window.MisioFlixSharedCardStats=sharedCardStats;
    window.MisioFlixWatchlistReadStats=()=>({...watchlistReadMetrics});
    window.MisioFlixWatchIndexStats=()=>({...watchIndexMetrics,entries:unitedState?.store.ready()?Object.keys(unitedState.views.read('/home/recommendation-watch-status')).length:watchIndexFresh()?Object.keys(watchIndex.data).length:0});
    for(const name of ['misioflix-language-index-revision','misioflix-mal-cache-changed'])window.addEventListener(name,clearSharedMetadata);
    // Watch/rating updates invalidate only in-flight dynamic snapshots, not static descriptions.
    for(const name of ['misioflix-local-watch-changed','misioflix-personal-rating-changed'])window.addEventListener(name,()=>{sharedReads.clear();sharedCardGeneration++;});
    document.addEventListener('visibilitychange',clearSharedMetadata);
    for(const name of ['misioflix-language-index-revision','misioflix-language-index-observed','misioflix-mal-cache-changed'])window.addEventListener(name,event=>{if(event.detail?.unitedCommitted===true)return;clearSharedPosters();});
    document.addEventListener('visibilitychange',clearSharedPosters);
    window.addEventListener('misioflix-language-index-observed',event=>{const u=typeof unitedRuntime==='function'?unitedRuntime():null;if(u?.store.ready()&&event.detail?.revision!==u.store.header().languageRevision){markUnitedDirty();return;}void checkHomeLanguageRevision(true);});
    window.MisioFlixHistoryWatchRow=id=>{const u=typeof unitedRuntime==='function'?unitedRuntime():null;return u?.store.ready()&&!u.dirty?u.store.get(compactId(id))?.history||null:historyCacheCurrent()?historyIndexCache.map?.get(compactId(id))||null:null;};
    window.MisioFlixSearchWatchRow=id=>{
      const state=activeSearch;
      if(!state?.watchSnapshot || owner!==currentToken() || state.watchSnapshotToken!==currentToken() || state.watchSnapshotScope!==catalogScope())return null;
      return state.watchSnapshot.get(compactId(id))||null;
    };
    window.MisioFlixAppearanceCard=renderCard;
    window.MisioFlixAppearanceToolbar=()=>shelfToolbar({label:"Podgląd",mode:"latest"}).tools;
    window.MisioFlixNativeCardResume=nativeCardResume;
    window.MisioFlixOpenLegend=openLegend;
    window.MisioFlixCloseLegend=closeLegend;
    document.addEventListener('keydown',event=>{
      if(event.key==='Escape' && cardInfoModal){event.preventDefault();closeCardInfo();}
      else if(event.key==='Escape' && searchModal){event.preventDefault();closeSearch();}
    });
    window.addEventListener('click',interceptLibraryNavigation,true);
    // Registry heartbeat is independent of DOM mutations and user navigation.
    window.setInterval?.(()=>{metadataScope();trimSharedCards();trimRetainedHome();watchIndexFresh();if(!unitedState?.expired)syncOwnRegistry();if(ownLibrariesEnabled()||menuOriginals.size)scheduleOwnMenu();
      if(!document.hidden&&homeRoute()&&!unitedState?.expired){let retry=!homeRoot?.isConnected&&!ownPage?.root?.isConnected;try{retry=retry||owner!==currentToken()||homeCacheIdentity!==registryIdentity();}catch{retry=true;}if(retry)schedule();}
    },1000);
    syncOwnRegistry();
    for(const action of ['pointerdown','keydown','wheel','touchstart'])document.addEventListener(action,event=>{if(event.isTrusted)touchUnitedActivity();},{capture:true,passive:true});
    window.addEventListener('focus',()=>{touchUnitedActivity();if(ownLibrariesEnabled()||homeRoute()){if(homeRoot?.isConnected&&!ownPage)void loadLibraries(epoch,true);else if(owner===currentToken()&&registryIdentity())void readLibraryRegistry(true).catch(()=>{});}});
    // The native header lives OUTSIDE our injected home. Clear our subtree on
    // pointerdown, before Jellyfin's React click router mounts a different view.
    // Never remove a clicked card/modal from under its own handler.
    document.addEventListener('pointerdown',event=>{
      if(!homeRoot || event.button!==0)return;
      const link=event.target.closest?.('header a[href],.skinHeader a[href],.MuiAppBar-root a[href],nav a[href]');
      // The hero's library shortcuts are inside our OWN <nav>. Removing
      // homeRoot on pointerdown destroys the <a> BEFORE the browser's click
      // event and default navigation. Collection links were unaffected because
      // they target a home subroute; AnimePL / other libraries ended at blank
      // #/home. Let our links navigate first; hashchange handles unmounting.
      if(!link || homeRoot.contains(link))return;
      // A genuine Jellyfin header link lives outside MisioFlix's subtree.
      if(!homeRouteFor(link.getAttribute('href')||''))unmountHome();
    },true);
    document.addEventListener('play',event=>{if(event.target?.tagName==='VIDEO')watchlistCache=null;},true);
    window.addEventListener('misioflix-player-season-return',event=>{
      const d=event.detail,identity=registryIdentity();if(retainedListing&&identity===retainedListing.identity&&d?.from===window.location.hash&&validId(d.seasonId)&&d.to)listingPlayerSeason={identity,from:d.from,to:d.to,id:compactId(d.seasonId),at:Date.now()};
    });
    window.addEventListener('hashchange',event=>{
      if(retainedListing){const hash=url=>{try{return new URL(url).hash;}catch{return '';}};advanceListingReturn(hash(event.oldURL),hash(event.newURL));}
      touchUnitedActivity();
      if(/^#\/?(?:video|playback|player)(?:[?/#&]|$)/i.test(window.location.hash||'')){watchlistCache=null;invalidateWatchIndex(true);}
      // Once the user leaves the library a future cold load may retry once.
      if(!mixedRoute()){
        if(mixedRecoveryCheck){window.clearTimeout(mixedRecoveryCheck);mixedRecoveryCheck=0;}
        try{sessionStorage.removeItem(MIXED_RECOVERY_KEY);}catch{}
      }
      if(!homeRoute())unmountHome();
      const target=ownLibraryRoute();
      if(!target||ownPage&&(target.invalid||target.id!==ownPage.spec.id||target.server!==ownPage.spec.server))closeOwnLibraryPage();
      if(!normalizeLibraryRoute()){
        if(homeRoute()&&owner===currentToken()&&registryIdentity()===homeCacheIdentity&&unitedState?.store.ready())window.setTimeout(safeReconcile,0);else schedule();
      }
      checkMixedScrollerError();
    });
    window.addEventListener('pageshow',schedule);
    window.addEventListener('misioflix-player-returned',()=>{touchUnitedActivity();const u=unitedRuntime();if(u?.sourceRevision&&u.streamConnected)queueUnitedSignal(u);else if(typeof markUnitedDirty==='function')markUnitedDirty();watchlistCache=null;schedule();if(homeRoot?.isConnected&&isCurrent(epoch))void paintWatchlistShelf();});
    document.addEventListener('viewshow',schedule);
    const observer=new (window.MisioFlixBodyObserver||MutationObserver)(mutations=>{const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.observerStart?.('home.MutationObserver.4',mutations);try{
      // The native error boundary is outside MisioFlix's home route. Only
      // inspect it on /mixed; do not alter a functioning scroll component.
      if(mixedRoute())checkMixedScrollerError();
      if(ownLibrariesEnabled())scheduleOwnMenu();
      if(ownPage&&!ownPage.root.isConnected)schedule();
      if(!homeRoute() && !homeRoot)return;
      // Do not rescan due to MisioFlix card insertion or image load.
      if(mutations.some(m=>[...m.addedNodes].some(n=>n.nodeType===1 && !n.closest?.('#mf-home-0412'))))schedule();
      if(homeRoot && !homeRoot.isConnected)schedule();
    }finally{mfPerfEnd243?.();}});
    observer.observe(document.body,{childList:true,subtree:true});
    checkMixedScrollerError();
    if(!normalizeLibraryRoute())safeReconcile();
  }
  if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',start,{once:true});
  else start();
})();
