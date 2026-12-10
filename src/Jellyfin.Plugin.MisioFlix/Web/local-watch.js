/* Local, read-only Jellyfin viewing frames. Never writes playback state. */
(()=>{
  'use strict';
  if(window.__MISIOFLIX_LOCAL_WATCH__)return;
  window.__MISIOFLIX_LOCAL_WATCH__=true;
  const compact=id=>String(id||'').replace(/-/g,'').toLowerCase();
  const valid=id=>/^[0-9a-f]{32}$/.test(compact(id));
  const states=new Set(['unwatched','started','watched']);
  const roundState=(state,count)=>globalThis.MisioFlixCatalogRules.roundState(state,count);
  const api=()=>window.ApiClient||window.ConnectionManager?.getApiClient?.();
  const identity=()=>{
    const a=api();const uid=compact(a?.getCurrentUserId?.());
    const token=typeof a?.accessToken==='function'?a.accessToken():a?.accessToken;
    const server=typeof a?.serverId==='function'?a.serverId():a?.serverId;
    return valid(uid)&&typeof token==='string'&&token?{uid,token,server:String(server||'')}:null;
  };
  const same=(a,b)=>a?.uid===b?.uid&&a?.token===b?.token&&a?.server===b?.server;
  const cache=new Map();let owner=null,busy=false,timer=0,revision=0,retryAt=0,scrollUntil=0,activeController=null;
  const set=(node,attr,value)=>{if(value){if(node.getAttribute(attr)!==value)node.setAttribute(attr,value);}else if(node.hasAttribute(attr))node.removeAttribute(attr);};
  // Badge ownership matters when the page itself has no badge (e.g. 1×)
  // but nested episode cards have 2× or more.
  const directCountBadge=anchor=>Array.from(anchor?.children||[]).find(child=>child.classList?.contains('mf-round-count')||child.className==='mf-round-count');
  const directRewatchBadge=anchor=>Array.from(anchor?.children||[]).find(child=>child.classList?.contains('mf-ap-rewatch-count')||child.className==='mf-ap-rewatch-count');
  function playCount(node,count){
    // The Play button is a sibling of the Home poster, or a child of the native card surface.
    const btn=node.matches?.('.mf-home-poster')?node.parentElement?.querySelector(':scope > .mf-home-native-play'):node.querySelector?.('.cardScalable .mf-native-detail-play');
    if(!btn)return;
    set(btn,'data-mf-play-full',count>0?String(count)+'×':null);
    set(btn,'data-mf-play-rewatch',count>1?String(count-1)+'↻':null);
  }
  function clearRound(node){
    if(node.closest?.('#mf-appearance-preview'))return;
    playCount(node,0);
    for(const attr of ['data-mf-round-state','data-mf-round-count','data-mf-round-pending','data-mf-round-episode'])node.removeAttribute(attr);
    directCountBadge(node)?.remove();directRewatchBadge(node)?.remove();
    const anchor=node.matches?.('.card')?node.querySelector('.cardScalable'):
      (node.matches?.('#itemDetailPage')||node.dataset?.mfDetailId)?node.querySelector('.detailImageContainer'):null;
    directCountBadge(anchor)?.remove();directRewatchBadge(anchor)?.remove();
    if(node.matches?.('.listItem,.episodeCard,.mf-mal-episode-row'))node.querySelector?.('.mf-round-episode-edges')?.remove();
  }
  function clear(){
    cache.clear();revision++;retryAt=0;activeController?.abort();
    for(const node of document.querySelectorAll('[data-mf-round-state],[data-mf-round-count],[data-mf-round-pending]'))clearRound(node);
    for(const node of document.querySelectorAll('[data-mf-local-watch],[data-mf-local-episode-watch]')){
      node.removeAttribute('data-mf-local-watch');node.removeAttribute('data-mf-local-episode-watch');
    }
    for(const node of document.querySelectorAll('[data-mf-local-painted]')){
      node.removeAttribute('data-mf-local-painted');if(node.dataset.mfAnime!=='1')node.removeAttribute('data-mf-watch');
    }
  }
  function checkOwner(){const now=identity();if(!same(now,owner)){clear();owner=now;}return now;}
  window.MisioFlixLocalWatchState=(id,fallback)=>{
    if(!same(identity(),owner)||!owner)return fallback;
    const local=window.MisioFlixUnitedLocalWatch?.([compact(id)],owner.token);
    const saved=Array.isArray(local)&&local.length?local[0].watchStatus:cache.get(compact(id))?.state;
    return states.has(saved)?saved:fallback;
  };
  function visible(node){
    if(!node.isConnected||node.closest('[hidden],.hide'))return false;
    const rect=node.getBoundingClientRect();
    return rect.width>0&&rect.height>0&&rect.bottom>=-180&&rect.top<=window.innerHeight+180&&rect.right>=-180&&rect.left<=window.innerWidth+180;
  }
  function episodeId(row){
    const values=[row.getAttribute('data-id'),row.getAttribute('data-itemid'),row.getAttribute('data-item-id'),
      row.querySelector('.btnPlaystate[data-id]')?.getAttribute('data-id'),row.querySelector('[data-id]')?.getAttribute('data-id'),row.querySelector('[data-itemid]')?.getAttribute('data-itemid')];
    for(const value of values)if(valid(value))return compact(value);
    for(const link of row.querySelectorAll('a[href]')){
      const match=String(link.getAttribute('href')||'').match(/(?:[?&#]|%3[fF])id=([0-9a-f-]{32,36})(?:[&#]|$)/i);
      if(match&&valid(match[1]))return compact(match[1]);
    }
    return '';
  }
  const posterSelector='.mf-home-poster[data-mf-local-id],.mf-home-poster[data-mf-item-id]';
  const scopeSelector='.mf-home-search-dialog,.mf-home-history-dialog,.mf-home-recommendation-dialog,.mf-own-library-root,#mf-home-0412';
  const scanStats={full:0,partial:0,candidates:0,ignoredBatches:0};
  window.MisioFlixLocalWatchScanStats=()=>({...scanStats});
  let fullPending=false,dirtyScope=null;
  const dirtyPosters=new Set();
  function ownWatchScope(){
    if(document.querySelector?.('.mf-home-search-dialog:not(.mf-home-recommendation-dialog),.mf-home-history-dialog,.mf-viewing-dialog'))return null;
    return document.querySelector?.('.mf-home-recommendation-dialog')||document.querySelector?.('.mf-own-library-root')||(/^#\/home(?:\?|$)/i.test(location.hash||'')?document.querySelector?.('#mf-home-0412'):null)||null;
  }
  function collect(only=null){
    const rows=[];
    const add=(node,id,kind,search=false)=>{const history=node.dataset?.mfHistorySummary==='1';if(valid(id)&&visible(node))rows.push({node,id:compact(id),kind,search:search||history,history});};
    // Search has its own complete title snapshot. Never run full episode/MAL
    // import queries for cards behind the modal or its progressively rendered results.
    const searchDialog=document.querySelector?.('.mf-home-search-dialog:not(.mf-home-recommendation-dialog)')||document.querySelector?.('.mf-home-history-dialog');
    if(searchDialog){
      for(const node of searchDialog.querySelectorAll('.mf-home-poster[data-mf-local-id],.mf-home-poster[data-mf-item-id]'))add(node,node.dataset.mfLocalId||node.dataset.mfItemId,'poster',true);
      return rows;
    }
    // Only the active owned surface is eligible for targeted updates. Search
    // and history keep their separate snapshot and native fallback contracts.
    if(only&&only.scope===ownWatchScope()){
      for(const node of only.nodes)if(node.isConnected&&only.scope.contains(node)&&node.matches(posterSelector))add(node,node.dataset.mfLocalId||node.dataset.mfItemId,'poster');
      return rows;
    }
    const listing=document.querySelector?.('.mf-home-recommendation-dialog');
    if(listing){
      for(const node of listing.querySelectorAll('.mf-home-poster[data-mf-local-id],.mf-home-poster[data-mf-item-id]'))add(node,node.dataset.mfLocalId||node.dataset.mfItemId,'poster');
      return rows;
    }
    const ownLibrary=document.querySelector?.('.mf-own-library-root');
    if(ownLibrary){for(const node of ownLibrary.querySelectorAll(posterSelector))add(node,node.dataset.mfLocalId||node.dataset.mfItemId,'poster');return rows;}
    for(const node of document.querySelectorAll('.mf-home-poster[data-mf-local-id],.mf-home-poster[data-mf-item-id]'))add(node,node.dataset.mfLocalId||node.dataset.mfItemId,'poster');
    for(const node of document.querySelectorAll('.card[data-mf-card="1"][data-mf-overlay-ready="1"]:is([data-mf-local-media="1"],[data-mf-anime="1"])')){
      if(node.classList.contains('mf-collection-card'))continue;
      add(node,node.getAttribute('data-id'),'native');
    }
    const route=String(location.hash||'');
    if(/^#\/details\?/i.test(route)){
      const id=compact(new URLSearchParams(route.split('?')[1]||'').get('id'));
      const pages=[...document.querySelectorAll('#itemDetailPage.mf-detail-compact')];
      const page=pages.reverse().find(n=>compact(n.dataset.mfDetailId)===id&&n.isConnected&&n.getClientRects().length&&!n.closest('[hidden],.hide'));
      if(page){
        // The entire page may be scrolled; its native poster still owns the frame.
        if(valid(id))rows.push({node:page,id,kind:'detail'});
        const area=page.querySelector('#listChildrenCollapsible #childrenContent');
        if(area)for(const row of area.querySelectorAll('.listItem,.episodeCard,.mf-mal-episode-row'))add(row,episodeId(row),'episode');
      }
    }
    return rows;
  }
  function paint(rows,source=cache){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('local-watch.paint');try{
    for(const {node,id,kind,search} of rows){
      const item=source.get(id);
      if(kind==='native'&&compact(node.getAttribute('data-id'))!==id)continue;
      if(kind==='poster'&&compact(node.dataset.mfLocalId||node.dataset.mfItemId)!==id)continue;
      if(kind==='detail'&&compact(node.dataset.mfDetailId)!==id)continue;
      if(kind==='episode'&&episodeId(node)!==id)continue;
      const oldId=node.getAttribute('data-mf-local-bound-id');
      if(oldId!==id){
        clearRound(node);
        set(node,'data-mf-local-bound-id',id);
        if(kind==='detail')set(node,'data-mf-local-watch',null);
        if(kind==='episode')set(node,'data-mf-local-episode-watch',null);
        if((kind==='native'||kind==='poster')&&node.hasAttribute('data-mf-local-painted')){
          set(node,'data-mf-watch',null);set(node,'data-mf-local-painted',null);
        }
      }
      if(!item){clearRound(node);continue;}
      const state=states.has(item.state)?item.state:null;
      const anime=node.dataset.mfAnime==='1'||node.hasAttribute('data-mf-mal-id')||node.classList?.contains('mf-detail-mal-rating')||node.classList?.contains('mf-mal-episode-row');
      if(state&&(search||item.round>0||(!anime&&item.count>0)||(!anime&&item.type==='Episode'))){
        set(node,'data-mf-round-episode',item.type==='Episode'?'1':null);
        set(node,'data-mf-round-state',item.pendingStatus||roundState(state,item.count));
        set(node,'data-mf-round-count',item.count>0?String(item.count):null);
        if(kind==='native'||kind==='poster')playCount(node,item.count);
        set(node,'data-mf-round-pending',item.pending?'1':null);
        // A list row is wider than its artwork: attach the non-clickable edge
        // decoration to the thumbnail, not the text/actions of the episode.
        if(kind==='episode'&&item.type==='Episode'&&typeof document.createElement==='function'){
          let thumb=node.querySelector('.listItemImage, .episodeCardImage, .cardScalable');
          if(thumb?.tagName==='IMG')thumb=thumb.parentElement;
          const edgeAnchor=thumb||node;
          let edges=node.querySelector('.mf-round-episode-edges');
          if(edges&&edges.parentElement!==edgeAnchor){edges.remove();edges=null;}
          if(!edges){edges=document.createElement('span');edges.className='mf-round-episode-edges';edges.setAttribute('aria-hidden','true');edgeAnchor.appendChild(edges);}
        }else if(kind==='episode')node.querySelector('.mf-round-episode-edges')?.remove();
        const anchor=kind==='detail'?node.querySelector('.detailImageContainer'):kind==='native'?node.querySelector('.cardScalable'):node;
        let badge=directCountBadge(anchor);
        if(anchor&&item.count>=2&&typeof document.createElement==='function'){
          if(!badge){badge=document.createElement('span');badge.className='mf-round-count';anchor.appendChild(badge);}
          if(badge.textContent!==item.count+'×')badge.textContent=item.count+'×';badge.title='Historyczna liczba ukończeń';
        }else badge?.remove();
        let repeat=directRewatchBadge(anchor);
        if(anchor&&item.count>=2&&(kind==='native'||kind==='poster')&&typeof document.createElement==='function'){
          if(!repeat){repeat=document.createElement('span');repeat.className='mf-ap-rewatch-count';anchor.appendChild(repeat);}
          const count=String(item.count-1)+'↻';if(repeat.textContent!==count)repeat.textContent=count;repeat.title='Ukończone ponowne obejrzenia';
        }else repeat?.remove();
      }else clearRound(node);
      if(anime)continue; // MAL retains its own attributes; round CSS is independent.

      if(kind==='detail')set(node,'data-mf-local-watch',state);
      else if(kind==='episode')set(node,'data-mf-local-episode-watch',item.type==='Episode'||item.type==='Season'?state:null);
      else {set(node,'data-mf-watch',state);set(node,'data-mf-local-painted',state?id:null);}
    }
  }finally{mfPerfEnd243?.();}}
  function normalizedRow(row){
    return {state:states.has(row?.watchStatus)?row.watchStatus:null,type:row?.type||null,root:valid(row?.rootId)?compact(row.rootId):null,count:Math.max(0,Number(row?.count)||0),round:Number(row?.round)||0,pending:row?.malPending===true,pendingStatus:['on_hold','dropped'].includes(row?.malStatus)?row.malStatus:null,at:Date.now()};
  }
  function paintSearchRows(rows){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('local-watch.paintSearchRows');try{
    const source=new Map();
    for(const {id,history} of rows){const row=history?window.MisioFlixHistoryWatchRow?.(id):window.MisioFlixSearchWatchRow?.(id);if(row)source.set(id,normalizedRow(row));}
    paint(rows,source);
  }finally{mfPerfEnd243?.();}}
  window.MisioFlixPaintSearchHistory=()=>{if(checkOwner())paintSearchRows(collect().filter(row=>row.search));};
  function schedule(delay=500,partial=false){
    if(!partial){fullPending=true;dirtyPosters.clear();dirtyScope=null;}
    if(busy){
      // A different profile must clear old decorations and cancel its request
      // immediately, even while ordinary same-profile refreshes are coalesced.
      if(!same(identity(),owner)){checkOwner();fullPending=true;dirtyPosters.clear();dirtyScope=null;}
      return;
    }
    if(timer)return; // The active read schedules one catch-up scan in finally.
    timer=window.setTimeout(()=>{
      timer=0;
      const only=!fullPending&&dirtyScope&&dirtyPosters.size?{scope:dirtyScope,nodes:[...dirtyPosters]}:null;
      fullPending=false;dirtyPosters.clear();dirtyScope=null;
      void refresh(only);
    },delay);
  }
  // Our library, rail and popout renderers own the card identities. Do not trigger
  // a complete visible-card scan for its own badges, flags or unrelated DOM.
  // Scope changes, removal of cards (which can reveal others), and ambiguous
  // native views retain the full path; scroll/expiry/account events also do.
  function noteMutations(records){
    if(!same(identity(),owner)){schedule(0);return;}
    const scope=ownWatchScope();
    if(!scope){
      // Native and search surfaces still use their full scan, but unrelated admin
      // panels, player chrome and plugin badges outside any media surface do not.
      const selector=scopeSelector+',.mf-viewing-dialog,.card,[data-mf-detail-id],#itemDetailPage,.listItem,.episodeCard';
      const relevant=node=>node?.nodeType===1&&(node.matches?.(selector)||node.querySelector?.(selector));
      if(records.some(record=>record.target?.closest?.(selector)||[...record.addedNodes||[],...record.removedNodes||[]].some(relevant)))schedule();
      else scanStats.ignoredBatches++;
      return;
    }
    if(dirtyScope&&dirtyScope!==scope){schedule();return;}
    const note=node=>{
      if(node.matches?.(posterSelector)&&scope.contains(node))dirtyPosters.add(node);
      for(const poster of node.querySelectorAll?.(posterSelector)||[])if(scope.contains(poster))dirtyPosters.add(poster);
    };
    const homeScope=scope.id==='mf-home-0412'&&!scope.classList.contains('mf-own-library-root');
    const nativeSelector='.card,[data-mf-detail-id],#itemDetailPage,.listItem,.episodeCard';
    for(const record of records){
      // Preserve the native Home fallback, including cards outside our root.
      if(homeScope&&!scope.contains(record.target)){
        const native=node=>node?.nodeType===1&&(node.matches?.(nativeSelector)||node.querySelector?.(nativeSelector));
        if(record.target.closest?.(nativeSelector)||[...record.addedNodes||[],...record.removedNodes||[]].some(native)){schedule();return;}
      }
      if(record.type==='attributes'){
        if(scope.contains(record.target)){
          const poster=record.target.closest?.(posterSelector)||record.target.closest?.('.mf-home-card')?.querySelector(posterSelector);
          if(poster)dirtyPosters.add(poster);
          // Losing both identity attributes must remove the old local frame.
          else if(record.target.matches?.('.mf-home-poster')){clearRound(record.target);set(record.target,'data-mf-local-painted',null);if(record.target.hasAttribute('data-mf-local-bound-id'))set(record.target,'data-mf-watch',null);set(record.target,'data-mf-local-bound-id',null);}
        }
        if(dirtyPosters.size>256){schedule();return;}
        continue;
      }
      for(const node of record.removedNodes||[]){
        if(node.nodeType!==1)continue;
        if(node.matches?.(scopeSelector)||node.querySelector?.(scopeSelector)){schedule();return;}
        if(scope.contains(record.target)&&(node.matches?.(posterSelector)||node.querySelector?.(posterSelector))&&!node.isConnected){
          // Virtual slots are replaced, not exposed by removing an off-screen card.
          // Added/rebound cards below and the existing scroll listener cover the new window.
          if(!scope.classList.contains('mf-own-library-root')){schedule();return;}
          continue;
        }
        if(scope.contains(record.target)&&node.matches?.('.mf-round-count,.mf-ap-rewatch-count')){const poster=record.target.closest?.(posterSelector);if(poster)dirtyPosters.add(poster);}
      }
      for(const node of record.addedNodes||[]){
        if(node.nodeType!==1)continue;
        if(node.matches?.(scopeSelector)||node.querySelector?.(scopeSelector)){schedule();return;}
        if(!scope.contains(node))continue;
        note(node);
        if(node.matches?.('.mf-home-native-play')||node.querySelector?.('.mf-home-native-play')){
          const poster=node.closest?.('.mf-home-card')?.querySelector(posterSelector);if(poster)dirtyPosters.add(poster);
        }
      }
      if(dirtyPosters.size>256){schedule();return;}
    }
    if(dirtyPosters.size){dirtyScope=scope;schedule(500,true);}
    else scanStats.ignoredBatches++;
  }
  async function refresh(only=null){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('local-watch.refresh');try{
    const previousOwner=owner;const who=checkOwner();
    if(previousOwner!==owner||(only&&only.scope!==ownWatchScope()))only=null;
    if(!who||document.hidden||window.MisioFlixPlayerActive?.()||/^#\/video(?:\?|$)/i.test(location.hash||''))return;
    if(Date.now()<scrollUntil){schedule(Math.max(100,scrollUntil-Date.now()));return;}
    // Preserve queued changes before any DOM collection while another read owns the batch.
    if(busy){
      if(only&&!fullPending&&(!dirtyScope||dirtyScope===only.scope)){
        dirtyScope=only.scope;for(const node of only.nodes)dirtyPosters.add(node);schedule(400,true);
      }else schedule(400);
      return;
    }
    const allRows=collect(only);scanStats[only?'partial':'full']++;scanStats.candidates+=allRows.length;paintSearchRows(allRows.filter(r=>r.search));
    let rows=allRows.filter(r=>!r.search);
    const owned=rows.filter(r=>r.kind==='poster'&&ownWatchScope()?.contains(r.node));
    const homeNative=/^#\/(?:home)?(?:\?|$)/i.test(location.hash||'#/')?rows.filter(r=>r.kind==='native'):[];
    if(owned.length||homeNative.length){
      const ids=[...new Set([...owned,...homeNative].map(r=>r.id))],local=window.MisioFlixUnitedLocalWatch?.(ids,who.token);
      if(Array.isArray(local)){
        const source=new Map(local.map(r=>[compact(r.id),normalizedRow(r)]));
        const covered=rows.filter(r=>owned.includes(r)||r.kind==='native'&&source.has(r.id));
        paint(covered,source);rows=rows.filter(r=>!covered.includes(r));
      }else if(window.MisioFlixUnitedOwnedRead){
        // Join cold/dirty catalogue once rather than launch a duplicate import.
        busy=true;const ownedRevision=revision,ownedRoute=location.hash;
        try{const parts=await Promise.all(Array.from({length:Math.ceil(ids.length/80)},(_,i)=>window.MisioFlixUnitedOwnedRead('/local-watch?summaryOnly=true&ids='+encodeURIComponent(ids.slice(i*80,i*80+80).join(',')),who.token)));const local=parts.every(Array.isArray)?parts.flat():undefined;
          if(!same(who,identity())||ownedRevision!==revision||ownedRoute!==location.hash)return;
          if(Array.isArray(local)){const source=new Map(local.map(r=>[compact(r.id),normalizedRow(r)]));const covered=rows.filter(r=>owned.includes(r)||r.kind==='native'&&source.has(r.id));paint(covered,source);rows=rows.filter(r=>!covered.includes(r));}
        }catch{return;}finally{busy=false;if(fullPending||dirtyPosters.size)schedule(400);}
      }
    }
    paint(rows);
    if(Date.now()<retryAt)return;
    const now=Date.now();
    const missing=[...new Set(rows.map(r=>r.id))].filter(id=>!cache.has(id)||now-cache.get(id).at>=30000);
    const ids=missing.slice(0,80);
    if(!ids.length)return;
    // Continue only if this batch really has unfinished work or new events arrived.
    if(missing.length>ids.length)fullPending=true;
    const requestScope=ownWatchScope(),requestRoute=location.hash;
    busy=true;const rev=revision;const controller=new AbortController();activeController=controller;const timeout=window.setTimeout(()=>controller.abort(),12000);
    try{
      const token=who.token.replace(/["\r\n]/g,'');
      const response=await fetch('/MisioFlix/api/local-watch?ids='+encodeURIComponent(ids.join(',')),{
        headers:{Authorization:`MediaBrowser Client="MisioFlix", Device="Jellyfin Web", DeviceId="misioflix-local-watch", Version="0.4.180", Token="${token}"`},
        cache:'no-store',credentials:'same-origin',signal:controller.signal
      });
      if(!response.ok)throw Error('Local watch HTTP '+response.status);
      const result=await response.json();if(!Array.isArray(result))throw Error('Invalid local watch data');
      if(rev!==revision||!same(who,identity()))return;
      const requested=new Set(ids),found=new Map();
      for(const row of result){const id=compact(row?.id);if(requested.has(id)&&['Movie','Series','Season','Episode'].includes(row.type))found.set(id,row);}
      const changedRows=[];let changed=false,complete=true;
      for(const id of ids){
        const row=found.get(id),old=cache.get(id);
        const current=normalizedRow(row);
        if(old&&(old.state!==current.state||old.count!==current.count||old.round!==current.round||old.pending!==current.pending||old.pendingStatus!==current.pendingStatus)){
          changed=true;if(row)changedRows.push(row);else complete=false;
        }
        cache.set(id,current);
      }
      // Bound the in-memory cache; never save private viewing state to browser storage.
      while(cache.size>1200)cache.delete(cache.keys().next().value);
      const notify=()=>{if(changed){const event=new Event('misioflix-local-watch-changed');event.detail={rows:changedRows,complete};window.dispatchEvent(event);}};
      const prepare=()=>{
        if(rev!==revision||!same(who,identity()))return;
        const active=!document.hidden&&!window.MisioFlixPlayerActive?.()&&requestRoute===location.hash&&requestScope===ownWatchScope();
        // Repaint the actual requested cards; a recycled node is checked again by paint().
        // New/rebound nodes have their own observer/scroll work queued while busy.
        const currentRows=active?rows.filter(r=>requested.has(r.id)&&r.node.isConnected!==false&&!r.node.closest?.('[hidden],.hide')):[];
        return ()=>{
          if(rev!==revision||!same(who,identity()))return;
          if(active&&!document.hidden&&requestRoute===location.hash&&requestScope===ownWatchScope()&&!window.MisioFlixPlayerActive?.()){
            const live=currentRows.filter(r=>r.node.isConnected!==false);
            paint(live.filter(r=>!r.search));paintSearchRows(live.filter(r=>r.search));
          }
          notify();
        };
      };
      if(window.MisioFlixFrameBatch&&!document.hidden)window.MisioFlixFrameBatch.request(prepare);
      else prepare()?.();
    }catch{if(rev===revision&&same(who,identity()))retryAt=Date.now()+15000;}
    finally{clearTimeout(timeout);if(activeController===controller)activeController=null;busy=false;if(fullPending||dirtyPosters.size)schedule(400,true);}
  }finally{mfPerfEnd243?.();}}
  function invalidate(){for(const item of cache.values())item.at=0;revision++;activeController?.abort();retryAt=0;schedule(700);}
  // A changed episode can start/finish a rewatch round, so siblings in that
  // family may need new frames; unrelated films and series must remain fresh.
  function invalidateFamily(ids){
    const affected=new Set((ids||[]).map(compact).filter(valid));
    if(!affected.size){invalidate();return;}
    const roots=new Set(affected);
    for(const id of affected){const root=cache.get(id)?.root;if(root)roots.add(root);}
    for(const [id,item] of cache)if(affected.has(id)||roots.has(id)||item.root&&roots.has(item.root))item.at=0;
    revision++;activeController?.abort();retryAt=0;schedule(700);
  }
  // Native Jellyfin manual playstate, never playback reporting or a MAL write.
  // The existing TogglePlayed history listener retains all historic counts.
  window.MisioFlixMountPopupWatch=async(host,item,alive,onChanged)=>{
    const who=identity(),id=compact(item.id);
    const current=()=>host.isConnected&&alive()&&same(who,identity());
    if(!who||!valid(id)||!current())return;
    const button=document.createElement('button');button.type='button';button.className='mf-home-button mf-home-card-info-mark';button.disabled=true;button.textContent='Sprawdzanie statusu…';
    const note=document.createElement('span');note.className='mf-home-card-info-quick-note';note.setAttribute('role','status');host.append(button,note);
    const a=api();const url=path=>typeof a?.getUrl==='function'?a.getUrl(path):'/'+path;
    const headers={Authorization:`MediaBrowser Client="MisioFlix", Device="Jellyfin Web", DeviceId="misioflix-local-watch", Version="1", Token="${who.token.replace(/["\r\n]/g,'')}"`};
    const read=async(path,method='GET')=>{
      const response=await fetch(url(path),{method,cache:'no-store',credentials:'same-origin',headers});
      if(!response.ok)throw Error('HTTP '+response.status);
      if(method==='GET')return response.json();
    };
    const path=`Users/${who.uid}/Items/${id}`;
    let played,affected=[];
    const draw=()=>{button.textContent=played?'Oznacz jako nieobejrzane':'Oznacz jako obejrzane';button.setAttribute('aria-pressed',String(played));button.title='Lokalny status Jellyfin (nie zmienia MAL)';};
    const refresh=async()=>{
      const data=await read(path);
      if(!current())return false;
      if(compact(data?.Id)!==id||data.Type!==item.type||typeof data.UserData?.Played!=='boolean')throw Error('Nieprawidłowy status');
      played=data.UserData.Played;affected=[id,data.SeriesId,data.SeasonId].map(compact).filter(valid);draw();return true;
    };
    try{if(!await refresh())return;button.disabled=false;}catch{if(current()){button.hidden=true;note.textContent='Status Jellyfin niedostępny.';}return;}
    button.addEventListener('click',async()=>{
      if(!current()||button.disabled)return;
      const target=!played;
      if(['Series','Season'].includes(item.type)&&!window.confirm(target?'Oznaczyć wszystkie odcinki jako obejrzane?':'Oznaczyć wszystkie odcinki jako nieobejrzane? Historia poprzednich obejrzeń zostanie zachowana.'))return;
      button.disabled=true;note.textContent='Zapisywanie…';
      const overlay=host.closest('.mf-home-card-info-overlay');overlay?.setAttribute('data-mf-manual-watch-busy','true');
      let changed=false;
      try{
        await read(`Users/${who.uid}/PlayedItems/${id}`,target?'POST':'DELETE');changed=true;
        if(!current())return;
        if(!await refresh())return;
        if(played!==target)throw Error('Status niepotwierdzony');
        note.textContent='Zapisano w Jellyfin.';
      }catch{if(current()){
        note.textContent='Nie potwierdzono zmiany. Sprawdź status i spróbuj ponownie.';
        try{await refresh();}catch{}
      }}finally{
        try{
          if(same(who,identity())){
            if(changed)invalidateFamily(affected);else schedule();
            // Re-read only the affected root/season summaries for cached
            // search/history cards. No catalogue refresh or MAL write.
            if(changed){
              const ids=[...new Set(affected)].filter(x=>item.type!=='Episode'||x!==id);
              if(ids.length){
                const action={}; // one identity for this confirmed write, distinct from later writes
                const unified=await window.MisioFlixUnitedMutationRead?.(ids,who.token,action,true);
                const unitedCommitted=Array.isArray(unified?.items);
                const missing=unitedCommitted?unified.missing:ids;
                const response=missing.length?await fetch('/MisioFlix/api/local-watch?includeNative=true&summaryOnly=true&ids='+encodeURIComponent(missing.join(',')),{headers,cache:'no-store'}):null;
                if(unitedCommitted||response?.ok){
                  const nativeRows=response?.ok?await response.json():[];
                  const result=unitedCommitted?[...unified.items,...(Array.isArray(nativeRows)?nativeRows:[])]:nativeRows;
                  if(Array.isArray(result)&&same(who,identity())){
                    checkOwner();
                    const rows=result.filter(row=>ids.includes(compact(row?.id)));
                    for(const row of rows)cache.set(compact(row.id),normalizedRow(row));
                    const event=new Event('misioflix-local-watch-changed');event.detail={rows,complete:rows.length===ids.length,mutation:true,unitedCommitted};window.dispatchEvent(event);schedule(0);
                  }
                }
              }
            }
          }
        }catch{/* Next normal visible-state refresh will retry. */}
        try{if(current()&&changed)await onChanged?.();}catch{}
        overlay?.removeAttribute('data-mf-manual-watch-busy');
        if(current())button.disabled=false;
      }
    });
  };
  function init(){
    const observer=new (window.MisioFlixBodyObserver||MutationObserver)(records=>{const end=globalThis.window?.MisioFlixDiagnosticSession?.observerStart?.('local-watch.MutationObserver.1',records);try{noteMutations(records);}finally{end?.();}});observer.observe(document.body,{subtree:true,childList:true,attributes:true,attributeFilter:['data-id','data-mf-overlay-ready','data-mf-detail-id','data-played','data-mf-local-id','data-mf-item-id']});
    window.addEventListener('hashchange',event=>{
      for(const node of document.querySelectorAll('[data-mf-local-watch],[data-mf-local-episode-watch]')){
        node.removeAttribute('data-mf-local-watch');node.removeAttribute('data-mf-local-episode-watch');
      }
      const homeHash=url=>/#\/(?:home)?(?:\?|$)/i.test(String(url||''));
      if(homeHash(event?.oldURL)&&homeHash(event?.newURL))schedule();
      else invalidate();
    });
    window.addEventListener('misioflix-search-toggle',()=>schedule());
    window.addEventListener('misioflix-united-generation',event=>{
      const ids=[...(event.detail?.changed||[]),...(event.detail?.removed||[])];
      // Detailed episode cache is separate from the root/season catalogue.
      // Refresh only cached families affected by a published generation.
      const domains=event.detail?.domains;
      if(!Array.isArray(domains)||domains.includes('watch')||domains.includes('membership')){
        const changed=new Set(ids.map(compact));
        if([...cache].some(([id,row])=>changed.has(id)||changed.has(row.root)))invalidateFamily(ids);
      }
      schedule(0);
    });
    window.addEventListener('pageshow',invalidate);
    window.addEventListener('misioflix-player-returned',invalidate);
    // A manual MAL edit refreshes the same MAL ID's aliases and affected
    // family frames. The canonical United generation handles the remaining
    // dependency changes; unrelated cached LocalWatch rows stay fresh.
    window.addEventListener('misioflix-watchlist-mal-changed',event=>{
      const d=event.detail;if(!d?.malId)return;
      const aliases=window.MisioFlixUnitedMalAliases?.([d.malId],identity()?.token)||[];
      const ids=[...aliases,d.seasonId||d.catalogId].filter(Boolean);
      if(ids.length)invalidateFamily(ids);
    });
    window.addEventListener('misioflix-mal-cache-changed',invalidate);
    window.addEventListener('misioflix-mal-updated',invalidate);
    window.addEventListener('scroll',()=>{scrollUntil=Date.now()+180;schedule(200);},{passive:true,capture:true});
    document.addEventListener('visibilitychange',()=>{if(!document.hidden)invalidate();});
    document.addEventListener('viewshow',()=>schedule());
    document.addEventListener('click',event=>{const target=event.target?.closest?.('.btnPlaystate,[data-action="markplayed"],[data-action="markunplayed"]');if(target){const id=compact(target.getAttribute?.('data-id')||target.closest?.('[data-id]')?.getAttribute('data-id'));window.setTimeout(()=>{if(valid(id)&&cache.get(id)?.root)invalidateFamily([id]);else invalidate();},900);}},{passive:true});
    window.setInterval(()=>{if(!document.hidden)schedule();},15000);
    schedule();
  }
  if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',init,{once:true});else init();
})();
