/* United read adapters. Keep the 268 predicates, sort rules, view state and
 * renderers in home.js. These functions supply data, never mutate production
 * records or grant an item missing from the authenticated snapshot. */
(function(root,factory){const api=factory();if(typeof module==='object'&&module.exports)module.exports=api;else root.MisioFlixUnitedViews=api;})(globalThis,function(){'use strict';
  const required=['media','cards','collections','search','watch','history','finish','flags','mal','watchlist','resume','localWatchSummary'];
  const guid=x=>/^[a-f0-9]{32}$/.test(x||''),id=x=>String(x||'').replace(/-/g,'').toLowerCase();
  const root=r=>r.type==='Movie'||r.type==='Series',native=r=>r.nativeType===r.type;
  const paths=new Set(['/home/libraries','/home/recommendation-cards','/home/library-cards','/home/shelf','/home/shelves','/home/collections','/home/recommendation-watch-status','/home/history-index','/home/carousel-facts','/home/finish-facts','/home/watchlist','/home/watchlist/ready','/home/resume','/home/startup-mal','/mal/connection/local','/home/pending-mal','/resume/active','/language-flags/revision','/language-flags']);
  function supports(path,method){const key=path.split('?')[0];return method==='GET'&&(paths.has(key)||key==='/local-watch'&&new URLSearchParams(path.split('?')[1]||'').get('summaryOnly')==='true')||method==='POST'&&['/catalog/shelf-access','/catalog/access'].includes(key);}
  function create(store){
    let memoRevision='',memo=new Map();
    function once(key,make){const rev=store.viewRevision?.()||store.revision();if(rev!==memoRevision){memoRevision=rev;memo=new Map();}if(!memo.has(key)){memo.set(key,make());if(memo.size>64)memo.delete(memo.keys().next().value);}return memo.get(key);}
    const header=()=>store.header(),lib=key=>header().libraries.find(x=>x.id===key);
    const legacy=key=>!!lib(key)&&(header().legacyLibraries||[]).includes(key);
    const compatible=key=>key==='collections'||!!lib(key)&&!legacy(key);
    function legacyRead(path,method,payload){const key=path.split('?')[0],q=new URLSearchParams(path.split('?')[1]||'');
      return method==='GET'&&['/home/library-cards','/home/shelf'].includes(key)&&legacy(id(q.get('libraryId')))||method==='POST'&&key==='/catalog/access'&&legacy(id(payload?.libraryId));
    }
    const inScope=(r,key)=>r.library_ids.includes(key);
    function rows(key,filter,compare=null,random=false){const ids=store.view(key,{filter,compare,random});return ids.map(x=>store.get(x));}
    // Capture the authenticated scope once per synchronous shelf read,
    // instead of re-entering store.get/header for every candidate record.
    function scopedCard(scope){
      if(!scope)return r=>r?.card&&native(r)&&root(r)?r.card:null;
      if(scope==='collections')return r=>r?.card&&r.type==='BoxSet'?r.card:null;
      const h=header(),view=h.libraries.find(x=>x.id===scope);
      if(!view||(h.legacyLibraries||[]).includes(scope))return ()=>null;
      const collection=view.category==='collections',cat=view.category==='anime'?'anime':'movies';
      return r=>{
        if(!r?.card||!inScope(r,scope))return null;
        if(collection)return r.type==='BoxSet'?r.card:null;
        if(!root(r))return null;
        const c=r.cardVariants?.[cat]||r.card;
        return c.anime===(cat==='anime')?c:null;
      };
    }
    function card(key,scope=null){const r=store.get(id(key));return r?.card?scopedCard(scope)(r):null;}
    function catalog(kind,scope=''){
      if(kind==='proposals'&&scope==='proposals')scope='';
      const supplied=scope;scope=guid(id(scope))?id(scope):'';
      if(supplied&&(!scope||!lib(scope)))return {items:[],genres:{anime:[],media:[]},languageRevision:header().languageRevision};
      if(scope&&!compatible(scope))return undefined;
      return once('catalog:'+kind+':'+scope,()=>{
        const items=rows('catalog:'+kind+':'+scope,r=>{
          if(scope&&!inScope(r,scope))return false;
          if(r.type==='BoxSet')return false;
          const animeScope=scope&&lib(scope)?.category==='anime';
          if(r.nativeType==='Folder'&&!animeScope)return false;
          return kind==='own'?root(r):root(r)||r.type==='Season'&&r.anime;
        });
        const genres={anime:[],media:[]};for(const [key,anime] of [['anime',true],['media',false]])genres[key]=[...new Set(items.filter(r=>r.anime===anime).flatMap(r=>r.genres||[]))].sort((a,b)=>a.localeCompare(b,'pl'));
        return {items,genres,languageRevision:header().languageRevision};
      });
    }
    function shelfOrder(scope,mode,shuffle=false){
      const view=lib(scope),collection=scope==='collections'||view?.category==='collections',project=scopedCard(scope);
      const filter=r=>(scope==='collections'?r.type==='BoxSet':r.shelf_ids?.includes(scope)&&(collection?r.type==='BoxSet':root(r)))&&!!project(r);
      return store.view('shelf:'+scope+':'+mode,{filter,compare:(a,b)=>String(b.date_added||'').localeCompare(String(a.date_added||'')),random:mode==='random',shuffle,persistent:true,rowLocal:true,version:'shelf-v1',candidateIds:store.materialized?.('library:'+scope)??null});
    }
    function collectionIds(){return shelfOrder('collections','latest');}
    function shelf(scope,mode='latest',start=0,limit=10,shuffle=false){
      if(scope!=='collections'&&!lib(scope))return {libraryId:scope,libraryName:'',mode,startIndex:start,items:[],hasMore:false,nextStartIndex:start};
      if(!compatible(scope))return undefined;
      const view=lib(scope);
      if(!['latest','random'].includes(mode)||!Number.isInteger(start)||start<0||!Number.isInteger(limit)||limit<1||limit>25)return undefined;
      const ordered=shelfOrder(scope,mode,shuffle);
      const from=mode==='random'?0:start,project=scopedCard(scope),items=store.page(ordered,from,mode==='random'?5:limit).map(project).filter(Boolean);
      return {libraryId:scope,libraryName:view?.name||'Kolekcje',mode,startIndex:start,items,hasMore:mode!=='random'&&from+limit<ordered.length,nextStartIndex:from+items.length};
    }
    function watchlist(){return once('watchlist',()=>Object.fromEntries(rows('watchlist',r=>typeof r.plannedAt==='string').map(r=>[r.id,r.plannedAt])));}
    function watch(){return once('watch',()=>Object.fromEntries(rows('watch',r=>!!r.watch).map(r=>[r.id,r.watch])));}
    function resume(){const project=e=>{const c=card(e.catalog_id);return c?{item:c,resumeId:e.id,progress:e.progress_percent,season:e.season,episode:e.episode,nextUp:e.next_up,positionTicks:e.position_ticks,resumeType:e.resume_type}:null;};return {items:(header().resume?.items||[]).map(project).filter(Boolean),hidden:(header().resume?.hidden||[]).map(project).filter(Boolean)};}
    function access(payload){if(!payload?.groups||typeof payload.groups!=='object'||Array.isArray(payload.groups))return undefined;const allowed={},cards={};for(const [scope,group] of Object.entries(payload.groups)){
      if(!compatible(scope)){allowed[scope]=false;continue;}
      const entries=Object.entries(group),items=entries.map(([key,type])=>{const c=card(key,scope);return c?.type===type?c:null;});allowed[scope]=items.length>0&&items.every(Boolean);if(allowed[scope]&&payload.hydrate)cards[scope]=items;
    }return {profile:header().profile,libraries:header().libraries,languageRevision:header().languageRevision,malAccount:header().malAccount,allowed,cards};}
    function read(path,method='GET',payload){
      if(!supports(path,method))return undefined;
      const key=path.split('?')[0],q=new URLSearchParams(path.split('?')[1]||''),ids=[...new Set((q.get('ids')||'').split(',').map(id).filter(guid))],scope=id(q.get('libraryId'));
      switch(key){
        case '/home/libraries':return header().libraries;
        case '/home/recommendation-cards':return ids.slice(0,25).map(x=>card(x)).filter(Boolean);
        case '/home/library-cards':return !lib(scope)?[]:compatible(scope)?ids.slice(0,25).map(x=>card(x,scope)).filter(Boolean):undefined;
        case '/home/shelf':case '/home/collections':return shelf(key.endsWith('/collections')?'collections':scope,q.get('mode')||'latest',Number(q.get('startIndex')||0),Number(q.get('limit')||10),q.get('shuffle')==='1');
        case '/home/shelves':{const result=ids.slice(0,12).map(x=>shelf(x));return result.every(Boolean)?result:undefined;}
        case '/local-watch':return ids.slice(0,80).map(x=>store.get(x)?.localWatch).filter(Boolean);
        case '/home/recommendation-watch-status':{const all=watch();return ids.length?Object.fromEntries(ids.filter(x=>all[x]).map(x=>[x,all[x]])):all;}
        case '/home/history-index':return once('history-rows',()=>rows('history',r=>!!r.history,(a,b)=>String(b.history.lastPlayed).localeCompare(String(a.history.lastPlayed))||String(a.history.name).localeCompare(String(b.history.name))).map(r=>r.history));
        case '/home/carousel-facts':return once('carousel-facts',()=>({items:rows('facts',r=>!!r.facts).map(r=>r.facts),planned:Object.keys(watchlist())}));
        case '/home/finish-facts':return once('finish-facts',()=>({items:rows('finish',r=>r.nativeType==='Series'&&r.facts?.watch_status==='started'&&r.facts.remaining>0).map(r=>r.facts)}));
        case '/home/watchlist':return watchlist();
        case '/home/watchlist/ready':return {ready:true,items:watchlist()};
        case '/home/resume':return resume();
        case '/home/startup-mal':return header().mal;
        case '/mal/connection/local':return header().malConnection;
        case '/language-flags':return flags(ids.slice(0,80));
        case '/language-flags/revision':return {revision:header().languageRevision};
        case '/resume/active':return {items:(header().resume?.items||[]).filter(r=>!r.next_up&&r.position_ticks>0),hidden:(header().resume?.hidden||[]).filter(r=>!r.next_up&&r.position_ticks>0)};
        case '/home/pending-mal':{const report=header().pendingMal;if(!report)return undefined;return q.get('countOnly')==='true'?{...report,items:[]}:report;}
        case '/catalog/access':{const scope=id(payload?.libraryId),items=payload?.ids;if(!Array.isArray(items)||!items.length||scope&&lib(scope)&&!compatible(scope))return undefined;return {profile:header().profile,libraries:header().libraries,languageRevision:header().languageRevision,malAccount:header().malAccount,newRoots:false,allowed:items.every(key=>{const r=store.get(id(key));return r&&(!scope||inScope(r,scope))&&r.type===payload.types?.[key]&&(r.type!=='Season'||r.parent_series_id===id(payload.parents?.[key]));})};}
        case '/catalog/shelf-access':return access(payload);
      }
    }
    function flags(ids){const items=ids.map(x=>store.get(id(x))?.flags).filter(Boolean);return {items,revision:header().languageRevision};}
    function decorations(ids){return ids.map(x=>store.get(id(x))?.localWatch).filter(Boolean);}
    return {read,catalog,card,flags,decorations,watchlist,compatible,legacy,legacyRead,store,collectionIds};
  }
  // A COMPLETE bounded view only. Reuse the production shelf adapter,
  // not canonical ID order masquerading as newest. Never supply coverage
  // or make a partial store available to other consumers.
  function partialShelf(startup,page,scope,limit=10){
    if(startup?.kind!=='startup'||!['view','latest'].includes(page?.kind)||startup.revision!==page.revision||
      startup.server!==page.server||startup.profile!==page.profile||startup.malAccount!==page.malAccount||
      (startup.reconciliationPending||page.reconciliationPending)&&
        !(startup.previewOnly===true&&page.previewOnly===true&&startup.reconciliationPending&&page.reconciliationPending&&page.kind==='latest')||
      page.key!=='library:'+scope||
      page.offset!==0||page.nextOffset!==null||!Array.isArray(page.rows)||page.rows.length>128||
      !Number.isInteger(limit)||limit<1||limit>25||!startup.metadata)return undefined;
    const h=startup.metadata,byId=new Map(page.rows.map(r=>[r.id,r]));
    if(byId.size!==page.rows.length)return undefined;
    const store={header:()=>h,revision:()=>page.revision,get:id=>byId.get(id),
      view:(_key,{filter,compare})=>page.rows.filter(filter).slice().sort((a,b)=>compare(a,b)||(a.id<b.id?-1:a.id>b.id?1:0)).map(r=>r.id),
      page:(ids,offset,count)=>ids.slice(offset,offset+count).map(id=>byId.get(id))};
    const adapter=create(store);
    if(!adapter.compatible(scope))return undefined;
    // The full adapter filters out incompatible cards; do not silently
    // present a smaller view if the returned row set does not match.
    if(page.rows.some(r=>!adapter.card(r.id,scope)||scope!=='collections'&&!r.shelf_ids?.includes(scope)))return undefined;
    const result=adapter.read(scope==='collections'?'/home/collections?limit='+limit:
      '/home/shelf?libraryId='+encodeURIComponent(scope)+'&limit='+limit);
    if(page.kind==='latest'){
      // Do not mistake a ranked prefix for the complete library, or silently
      // repair an incorrectly ranked server prefix. The expanded prefix
      // is still not a proof of further continuation.
      if(![10,25].includes(limit)||(page.limit??10)!==limit||page.rows.length>limit||!result||
        result.items.length!==page.rows.length||!result.items.every((card,i)=>card.id===page.rows[i]?.id))return undefined;
      return {...result,hasMore:false};
    }
    return result;
  }
  function extendPartialShelf(startup,page,scope,previous){
    if(page?.kind!=='latest'||page.limit!==25||!Array.isArray(previous)||previous.length<1||previous.length>10)return undefined;
    const shelf=partialShelf(startup,page,scope,25);
    if(!shelf||shelf.items.length<previous.length||
      !previous.every((item,i)=>item===shelf.items[i]||JSON.stringify(item)===JSON.stringify(shelf.items[i])))return undefined;
    return shelf;
  }
  // Proposal views are complete bounded membership sets, not ranked prefixes.
  // Match the exact current saved predicate and the same client residual rules.
  // No second catalogue and no claiming that a prefix is a complete pool.
  const proposalGenreKey=(genres,all=false)=>'genre:'+JSON.stringify([genres,all,true,[],[]]);
  const normalized=value=>String(value||'').normalize('NFD').replace(/[\u0300-\u036f]/g,'').toLocaleLowerCase('pl-PL').trim();
  const same=(a,b)=>a===b||!!a&&!!b&&typeof a==='object'&&typeof b==='object'&&
    Array.isArray(a)===Array.isArray(b)&&Object.keys(a).length===Object.keys(b).length&&
    Object.keys(a).every(k=>Object.hasOwn(b,k)&&same(a[k],b[k]));
  const predicate=d=>Object.fromEntries(Object.entries(d).filter(([k])=>!['name','sort','hidden'].includes(k)));
  // ReadUnitedCarouselRules seals sorted sets, whereas HomePreferences
  // retains the user's visual rail order. Compare membership, render in
  // the actual UI order. Never require alphabetical visual ordering.
  const sameStringSet=(a,b)=>Array.isArray(a)&&Array.isArray(b)&&
    a.every(x=>typeof x==='string')&&b.every(x=>typeof x==='string')&&
    same([...new Set(a)].sort(),[...new Set(b)].sort());
  const tracks=value=>{
    if(!Array.isArray(value))return [];
    const selected=[...new Set(value.map(x=>x==='en_subtitles'?'other_subtitles':x))].sort();
    return selected.length===4&&selected.every(k=>['pl_audio','pl_subtitles','other_audio','other_subtitles'].includes(k))?[]:selected;
  };
  function partialProposalPlans(startup,prefs,savedModes=new Map()){
    const rules=startup?.metadata?.carouselRules;
    if(startup?.kind!=='startup'||startup.reconciliationPending&&!startup.previewOnly||!rules||!prefs||
      !(prefs.genreOrder===null||Array.isArray(prefs.genreOrder))||!Array.isArray(rules.genreOrder)||
      !sameStringSet(prefs.genreOrder??[],rules.genreOrder)||!sameStringSet(prefs.genres??[],rules.genres))return [];
    const savedOrder=prefs.genreOrder??[];
    const names=new Map((prefs.genres||[]).filter(n=>typeof n==='string'&&normalized(n)).map(n=>[normalized(n),n.trim()]));
    const configured=savedOrder.length?savedOrder:[...names.keys()].map(g=>proposalGenreKey([g]));
    const plans=new Map();
    function mode(key,defaultMode,custom=false){
      const saved=savedModes.get(key);
      // A loaded/scrolling rail must be restored by the full catalogue.
      if(saved?.ids?.length||saved?.scroll>0)return null;
      const chosen=saved?.mode||defaultMode;
      return ['latest','random','recent','finish',...(custom?['oldest-played','rewatches']:[])].includes(chosen)?chosen:null;
    }
    for(const key of configured){
      if(typeof key!=='string'||!key.startsWith('genre:'))continue;
      try{
        const a=JSON.parse(key.slice(6));
        if(!Array.isArray(a)||a.length!==5||!Array.isArray(a[0])||!a[0].length||a[0].length>64||
          !a[0].every(g=>typeof g==='string'&&names.has(g))||typeof a[1]!=='boolean'||a[2]!==true||
          !Array.isArray(a[3])||a[3].length||!Array.isArray(a[4])||a[4].length)continue;
        const genres=[...new Set(a[0])].sort(),all=genres.length===1?false:a[1];
        // Noncanonical older keys are resolved by the normal full adapter.
        if(key!==proposalGenreKey(genres,all))continue;
        const saved=tracks(prefs.genreLanguages?.[key]),actual=tracks(rules.genreLanguages?.[key]);
        if(!same(saved,actual)||saved.length>4||saved.some(k=>!['pl_audio','pl_subtitles','other_audio','other_subtitles'].includes(k)))continue;
        const m=mode(key,'random');if(!m)continue;
        plans.set(key,{key,label:genres.map(g=>names.get(g)).join(all?' + ':' / '),mode:m,kind:'genre',savedTracks:saved});
      }catch{/* malformed preference: no preview */}
    }
    for(const def of prefs.customCarousels||[]){
      if(!def||def.hidden||typeof def.name!=='string'||!/^custom:[0-9a-f]{32}$/.test(def.key)||
         def.pending==='yes'||Array.isArray(def.ranges?.days))continue;
      const matches=(rules.customCarousels||[]).filter(x=>x?.key===def.key);
      if(matches.length!==1||!same(predicate(matches[0]),predicate(def)))continue;
      const m=mode(def.key,def.sort||'random',true);if(!m)continue;
      plans.set(def.key,{key:def.key,label:def.name,mode:m,kind:'custom',savedTracks:[]});
    }
    const ranks=new Map(savedOrder.map((k,i)=>[k,i]));
    return [...plans.values()].sort((a,b)=>(ranks.get(a.key)??Number.MAX_SAFE_INTEGER)-(ranks.get(b.key)??Number.MAX_SAFE_INTEGER));
  }
  function historyMode(plan){return ['recent','finish'].includes(plan?.mode)||plan?.kind==='custom'&&['oldest-played','rewatches'].includes(plan?.mode);}
  // Keep the history comparator identical to Home's existing semantics.
  // Unrecognized facts or ambiguous source ties decline partial rendering.
  function historyOrder(pool,plan,rules){
    const history=plan.mode==='recent'&&plan.kind==='genre',mode=plan.mode,ranked=[];
    for(const row of pool){
      const f=history?row.history:row.facts;
      if(!f){if(history)continue;return undefined;}
      if(f.id!==row.id||f.type!==row.type)return undefined;
      const raw=history?f.lastPlayed:f.last_played;
      const date=raw==null||raw===''?null:Date.parse(raw);
      if(date!==null&&(!Number.isFinite(date)||typeof raw!=='string'||!/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:Z|[+-]\d{2}:\d{2})$/.test(raw)))return undefined;
      let n=date;
      if(mode==='finish'){
        if(row.type!=='Series'||row.nativeType!=='Series'||rules.normalizeWatchStatus(f.watch_status)!=='started')continue;
        if(f.remaining==null||f.remaining===0)continue;
        if(!Number.isSafeInteger(f.remaining)||f.remaining<1)return undefined;
        n=f.remaining;
      }else if(mode==='rewatches'){
        if(!Number.isSafeInteger(f.completed_count)||f.completed_count<0)return undefined;
        n=Math.max(0,f.completed_count-1);
      }
      if(n!==null)ranked.push({row,n,date});
    }
    if(history&&new Set(ranked.map(x=>x.n)).size!==ranked.length)return undefined;
    const dir=mode==='finish'||mode==='oldest-played'?1:-1;
    return ranked.sort((a,b)=>dir*(a.n-b.n)||((b.date??0)-(a.date??0))||String(a.row.id).localeCompare(String(b.row.id))).map(x=>x.row);
  }
  function partialProposal(startup,page,plan,filters,rules,orderPool,limit=10){
    if(startup?.kind!=='startup'||page?.kind!=='view'||startup.revision!==page.revision||
      startup.server!==page.server||startup.profile!==page.profile||startup.malAccount!==page.malAccount||
      (startup.reconciliationPending||page.reconciliationPending)&&
        !(startup.previewOnly===true&&page.previewOnly===true&&startup.reconciliationPending&&page.reconciliationPending&&filters?.watch==='all')||page.key!==plan?.key||
      page.offset!==0||page.nextOffset!==null||!Array.isArray(page.rows)||page.rows.length>128||
      !startup.metadata||!rules||typeof orderPool!=='function'||![10,25].includes(limit)||
      !['genre','custom'].includes(plan.kind)||!['random','latest'].includes(plan.mode)&&!historyMode(plan)||
      typeof filters?.anime!=='boolean'||!['default','pl','original','all'].includes(filters.audio)||
      !['default','pl','other','all'].includes(filters.subtitles)||
      !['all','unwatched','started','completed'].includes(filters.watch))return undefined;
    const h=startup.metadata,visible=new Set(h.libraries.map(l=>l.id)),animeIds=new Set(h.libraries.filter(l=>l.category==='anime').map(l=>l.id));
    if(new Set(page.rows.map(r=>r.id)).size!==page.rows.length||
      page.rows.some(r=>!guid(r.id)||!root(r)||!native(r)||r.card?.id!==r.id||r.card?.type!==r.type||
        !Array.isArray(r.library_ids)||!r.library_ids.length||r.library_ids.some(id=>!visible.has(id))))return undefined;
    const saved=plan.kind==='genre'&&filters.audio==='default'&&filters.subtitles==='default'&&
      plan.savedTracks?.length<4?plan.savedTracks:[];
    const eligible=[];
    for(const row of page.rows){
      if(!filters.anime&&rules.isAnime(row,animeIds))continue;
      if(!rules.languageMatches(row,'audio',filters.audio)||!rules.languageMatches(row,'subtitles',filters.subtitles))continue;
      if(filters.watch!=='all'){
        // Same frame as Home: local history first. Only the exact scoped
        // server receipt can supply MAL-dependent state, including absence
        // from a complete archive. No localStorage or full MAL hydration.
        const input=row.watch;
        if(!input||typeof input!=='object')return undefined;
        let malFrame=null;
        if(input.anime===true&&!rules.localWatchState(input.localState)){
          const key=String(input.malId);
          if(page.malAccount<=0||!Number.isSafeInteger(input.malId)||input.malId<=0||
            !page.malFrames||!Object.hasOwn(page.malFrames,key))return undefined;
          const state=page.malFrames[key]==='absent'?'unwatched':rules.malWatchState(page.malFrames[key]);
          if(state==='unknown')return undefined;
          malFrame=(_id,malId,resuming)=>rules.malFrameState(state,malId,resuming);
        }
        const status=rules.normalizeWatchStatus(rules.recommendationFrameStatus(row.id,input,malFrame),{caseInsensitive:true});
        if(!['unwatched','started','completed','mixed'].includes(status))return undefined;
        if(!rules.shelfWatchMatches(status,filters.watch))continue;
      }
      if(saved?.length&&!saved.some(k=>rules.trackMatches(row,k)))continue;
      eligible.push(row);
    }
    if(historyMode(plan)){
      const ordered=historyOrder(eligible,plan,rules);
      return ordered?{items:ordered.slice(0,limit).map(r=>r.card),hasMore:false}:undefined;
    }
    // Genre random order is over its unfiltered pool; custom random order
    // is over its already filtered membership, exactly as recommendationShelf.
    const pool=plan.kind==='genre'?page.rows:eligible;
    const random=orderPool(plan.key,pool.slice());
    if(!Array.isArray(random)||random.length!==pool.length||
      new Set(random.map(r=>r.id)).size!==pool.length||random.some(r=>!pool.includes(r)))return undefined;
    const eligibleIds=new Set(eligible.map(r=>r.id));
    let ordered;
    if(plan.mode==='random')ordered=random.filter(r=>eligibleIds.has(r.id));
    else{
      // Full Home's latest comparator has a stable input-order tie break.
      // Avoid changing it before that full pool is available.
      const dates=eligible.map(r=>String(r.date_added||''));
      if(new Set(dates).size!==dates.length)return undefined;
      ordered=eligible.slice().sort((a,b)=>String(b.date_added||'').localeCompare(String(a.date_added||'')));
    }
    return {items:ordered.slice(0,limit).map(r=>r.card),order:random.map(r=>r.id),hasMore:false};
  }
  // A latest prefix has no random pool, total or continuation. Use only a
  // server-materialized predicate when there is no additional residual.
  function partialProposalRankKey(plan,filters){
    if(plan?.mode!=='latest'||!['genre','custom'].includes(plan.kind)||filters?.anime!==true||filters.watch!=='all'||
       !['default','all'].includes(filters.audio)||!['default','all'].includes(filters.subtitles))return null;
    const saved=plan.kind==='genre'&&filters.audio==='default'&&filters.subtitles==='default'&&plan.savedTracks?.length;
    return saved?'genre-lang:'+plan.key:plan.key;
  }
  function partialRankedProposal(startup,page,plan,filters,rules){
    const key=partialProposalRankKey(plan,filters);
    if(!key||page?.kind!=='latest'||page.key!==key||startup?.kind!=='startup'||
       page.revision!==startup.revision||page.server!==startup.server||page.profile!==startup.profile||
       page.malAccount!==startup.malAccount||page.reconciliationPending||startup.reconciliationPending||
       page.offset!==0||page.nextOffset!==null||!Array.isArray(page.rows)||page.rows.length>10)return undefined;
    // Reuse ordinary shape/filter/order validation, with the original
    // logical key. Reject the entire prefix if any residual removes a row.
    const result=partialProposal(startup,{...page,key:plan.key,kind:'view'},plan,filters,rules,(_k,p)=>p);
    if(!result||result.items.length!==page.rows.length||
       !result.items.every((r,i)=>r.id===page.rows[i].id))return undefined;
    return {items:result.items,hasMore:false};
  }
  // A bounded rank prefix can support residual filters if it contains
  // enough matches to fill the first page, or is shorter than its bound
  // (the server returned every member of that ranked set). Otherwise do
  // not substitute a biased sample, a short page or a false empty rail.
  function partialPrefixRequest(plan,filters){
    if(!['latest','random'].includes(plan?.mode)&&!historyMode(plan)||!['genre','custom'].includes(plan.kind)||
       typeof filters?.anime!=='boolean'||!['default','pl','original','all'].includes(filters.audio)||
       !['default','pl','other','all'].includes(filters.subtitles)||
       !['all','unwatched','started','completed'].includes(filters.watch))return null;
    const saved=plan.kind==='genre'&&filters.audio==='default'&&filters.subtitles==='default'&&plan.savedTracks?.length;
    const residual=!filters.anime||filters.watch!=='all'||!['default','all'].includes(filters.audio)||!['default','all'].includes(filters.subtitles);
    return {key:saved?'genre-lang:'+plan.key:plan.key,kind:historyMode(plan)?'history':plan.mode,limit:residual?25:10,...(historyMode(plan)?{mode:plan.mode}:{})};
  }
  function seededProposalOrder(pool,seed,sha256){
    if(!guid(seed)||/^0+$/.test(seed)||typeof sha256!=='function'||pool.length>50000)return null;
    const keys=new Set(),ranked=[];
    for(const row of pool){
      const key=id(row.id);if(!guid(key)||keys.has(key))return null;keys.add(key);
      ranked.push({row,key,rank:sha256(seed+':'+key)});
    }
    return ranked.sort((a,b)=>a.rank<b.rank?-1:a.rank>b.rank?1:a.key<b.key?-1:a.key>b.key?1:0).map(x=>x.row);
  }
  function partialFilteredPrefix(startup,page,plan,filters,rules,sha256,depth=10){
    if(![10,25].includes(depth))return undefined;
    const req=partialPrefixRequest(plan,filters);
    if(req&&depth===25)req.limit=25;
    if(!req||page?.kind!==req.kind||page.key!==req.key||page.limit!==req.limit||
      !Array.isArray(page.rows)||page.rows.length>req.limit||page.nextOffset!==null)return undefined;
    if(req.kind==='random'){
      const sorted=seededProposalOrder(page.rows,page.seed,sha256);
      if(!sorted||sorted.some((r,i)=>r!==page.rows[i]))return undefined;
    }else if(req.kind==='history'){
      if(page.mode!==req.mode)return undefined;
      const sorted=historyOrder(page.rows,plan,rules);
      if(!sorted||sorted.length!==page.rows.length||sorted.some((r,i)=>r!==page.rows[i]))return undefined;
    }else{
      const dates=page.rows.map(r=>String(r.date_added||''));
      if(new Set(dates).size!==dates.length||dates.some((d,i)=>i>0&&dates[i-1].localeCompare(d)<0))return undefined;
    }
    const result=partialProposal(startup,{...page,key:plan.key,kind:'view'},plan,filters,rules,(_k,p)=>p,depth);
    if(!result||result.items.length<10&&page.rows.length===req.limit)return undefined;
    return {items:result.items,hasMore:false,...(req.kind==='random'?{seed:page.seed,prefix:result.items.map(r=>id(r.id)),...(depth===25?{depth:25}:{})}:{})};
  }
  function extendPartialProposal(startup,page,plan,filters,rules,sha256,previous){
    if(!previous||!Array.isArray(previous.items)||!previous.items.length||previous.items.length>10||
      page?.kind==='random'&&(!previous.seed||page.seed!==previous.seed))return undefined;
    const next=partialFilteredPrefix(startup,page,plan,filters,rules,sha256,25);
    if(!next||next.items.length<previous.items.length||
      !previous.items.every((item,i)=>item===next.items[i]||JSON.stringify(item)===JSON.stringify(next.items[i])))return undefined;
    return next;
  }
  // Recreate the full permutation only after full authorization. Require
  // the exact visible prefix to agree with the full eligible pool. This
  // also detects mismatches in server predicates or live MAL status.
  function adoptSeededProposalOrder(pool,eligible,proof,sha256){
    if(!proof||!Array.isArray(eligible)||!Array.isArray(proof.prefix)||!proof.prefix.length||proof.prefix.length>(proof.depth===25?25:10))return null;
    const ordered=seededProposalOrder(pool,proof.seed,sha256);if(!ordered)return null;
    const allowed=new Set(eligible.map(r=>id(r.id)));
    const actual=ordered.filter(r=>allowed.has(id(r.id))).slice(0,proof.depth===25?proof.prefix.length:10).map(r=>id(r.id));
    if(actual.length!==proof.prefix.length||actual.some((k,i)=>k!==proof.prefix[i]))return null;
    return ordered;
  }
  // Handoff is allowed only on exact pool equality; never resurrect a removed
  // ID or replace a new full pool with the smaller preview.
  function adoptProposalOrder(pool,ids){
    if(!Array.isArray(ids)||ids.length!==pool.length||new Set(ids).size!==ids.length)return null;
    const byId=new Map(pool.map(row=>[id(row.id),row]));
    if(byId.size!==pool.length||ids.some(k=>!byId.has(k)))return null;
    return ids.map(k=>byId.get(k));
  }
  // Match only the latest authenticated card payload, not just its ID.
  // Never reuse an old click closure for a card whose contents changed.
  function reconcileRailEntries(previous,items,mode){
    if(!Array.isArray(previous)||!Array.isArray(items))return null;
    const before=new Map(),seen=new Set(),next=[];
    for(const entry of previous){
      const key=id(entry?.item?.id);
      if(!guid(key)||before.has(key))return null;
      before.set(key,entry);
    }
    for(const item of items){
      const key=id(item?.id);
      if(!guid(key)||seen.has(key))return null;
      seen.add(key);
      const old=before.get(key);
      if(old&&old.mode===mode&&(old.item===item||JSON.stringify(old.item)===JSON.stringify(item))){
        next.push({entry:old,item,reused:true});before.delete(key);
      }else next.push({entry:{item,mode,node:null},item,reused:false});
    }
    return {next,removed:[...before.values()]};
  }
  // The canonical rows remain owned by United. Reuse normalized genre sets and
  // untouched single-genre pools across generations; season inputs include the
  // old AND new parent through comparison of the complete authorized input.
  function proposalGenreIndex(items,isAnime,normalize,prior=null){
    const seasonGenres=new Map(),candidates=[];
    for(const row of items){
      if(row?.type==='Season'&&guid(id(row.parent_series_id))&&isAnime(row)){
        const key=id(row.parent_series_id),names=seasonGenres.get(key)||[];
        if(Array.isArray(row.genres))names.push(...row.genres);
        seasonGenres.set(key,names);
      }
      if(guid(id(row?.id))&&['Movie','Series'].includes(row.type))candidates.push(row);
    }
    const same=(a,b)=>a===b||a.length===b.length&&a.every((x,i)=>x===b[i]);
    const sources=new Map(),genresById=new Map(),changed=new Set();
    let stable=!!prior&&prior.candidates.length===candidates.length;
    for(let i=0;i<candidates.length;i++){
      const row=candidates[i],key=id(row.id),own=Array.isArray(row.genres)?row.genres:[],
        inherited=seasonGenres.get(key)||[],anime=isAnime(row),old=prior?.sources.get(key);
      const equal=!!old&&old.anime===anime&&old.row.type===row.type&&same(old.own,own)&&same(old.inherited,inherited);
      if(!equal||id(prior?.candidates[i]?.id)!==key)stable=false;
      const genres=equal?prior.genresById.get(key):new Set([...own,...(anime&&row.type==='Series'?inherited:[])].map(normalize));
      genresById.set(key,genres);sources.set(key,{row,own,inherited,anime});
      if(old?.row!==row)changed.add(key);
    }
    if(stable){
      const pools=new Map(prior.pools),dirty=new Set();
      for(const key of changed)for(const genre of genresById.get(key))if(pools.has(genre))dirty.add(genre);
      for(const genre of dirty)pools.set(genre,pools.get(genre).map(row=>sources.get(id(row.id)).row));
      return {candidates,seasonGenres,genresById,sources,options:prior.options,pools,stable:true,updatedPools:dirty.size};
    }
    // Structural changes can alter vocabulary, label precedence and ordering.
    // Rebuild these inexpensive lists, while unrelated roots keep their sets.
    const options=new Map(),pools=new Map();
    for(const row of candidates){
      const key=id(row.id),s=sources.get(key);
      for(const name of [...s.own,...s.inherited]){
        if(typeof name!=='string'||!name.trim())continue;
        const genre=normalize(name);if(genre&&!options.has(genre))options.set(genre,name.trim());
      }
      for(const genre of genresById.get(key)){
        if(!genre||!options.has(genre))continue;
        if(!pools.has(genre))pools.set(genre,[]);pools.get(genre).push(row);
      }
    }
    // Even on structural edits, reuse an exactly identical pool.
    if(prior)for(const [genre,pool] of pools){const old=prior.pools.get(genre);if(old&&same(old,pool))pools.set(genre,old);}
    return {candidates,seasonGenres,genresById,sources,options,pools,stable:false,updatedPools:[...pools].filter(([g,p])=>prior?.pools.get(g)!==p).length};
  }
  // Bounded weak memo of boolean predicate results, not another catalog or
  // persisted view. Cache size is an optimization budget, never a rail limit.
  // A fresh dependency (e.g. inherited genre set or watch status) invalidates
  // even a byte-identical root. Only immutable canonical rows are eligible.
  function createProposalPredicateMemo(maxViews=128,maxEntries=120000){
    const entries=new Map();let weight=0,scope=null,epoch=null,authorization=null;
    function clear(){entries.clear();weight=0;scope=null;epoch=null;authorization=null;}
    function predicate(key,signature,size,read,dependency,owner,serial,access){
      if(scope!==owner||epoch!==serial||authorization!==access){clear();scope=owner;epoch=serial;authorization=access;}
      let entry=entries.get(key);
      if(entry){entries.delete(key);weight-=entry.size;}
      if(size>maxEntries||maxViews<1)return read;
      if(!entry||entry.signature!==signature)entry={signature,values:new WeakMap(),size};
      entry.size=size;entries.set(key,entry);weight+=size;
      while(entries.size>maxViews||weight>maxEntries){const k=entries.keys().next().value;weight-=entries.get(k).size;entries.delete(k);}
      return row=>{
        if(!row||!Object.isFrozen(row))return read(row);
        const dep=dependency(row),old=entry.values.get(row);
        if(old&&(Object.is(old.dep,dep)||Array.isArray(dep)&&Array.isArray(old.dep)&&dep.length===old.dep.length&&dep.every((value,i)=>Object.is(value,old.dep[i]))))return old.result;
        const result=!!read(row);entry.values.set(row,{dep,result});return result;
      };
    }
    return {predicate,clear,stats:()=>({views:entries.size,weight})};
  }
  // Anchors contain IDs and relative offsets only, never authorization or DTOs.
  function captureViewAnchor(keys,index,fraction=0){
    if(!keys.length||!Number.isFinite(index))return null;
    index=Math.max(0,Math.min(keys.length-1,Math.floor(index)));
    const neighbors=[];
    for(let d=0;d<=8;d++)for(const i of d?[index+d,index-d]:[index])if(i>=0&&i<keys.length&&keys[i])neighbors.push({key:keys[i],delta:i-index});
    return {index,fraction:Number.isFinite(fraction)?Math.max(-1,Math.min(1,fraction)):0,neighbors};
  }
  function resolveViewAnchor(anchor,keys){
    if(!anchor||!keys.length)return null;
    const positions=new Map(keys.map((key,i)=>[key,i]));
    for(const entry of anchor.neighbors||[])if(positions.has(entry.key))return {index:positions.get(entry.key),fraction:entry.delta===0?anchor.fraction:0,key:entry.key};
    const index=Math.max(0,Math.min(keys.length-1,Number.isFinite(anchor.index)?anchor.index:0));
    return {index,fraction:0,key:keys[index]};
  }
  // A navigation ticket contains only UI state and the expected detail route.
  // Never reopen a modal on an unrelated home visit or under a different token.
  function listingReturnPhase(ticket,from,to,identity,proof={}){
    if(!ticket||ticket.identity!==identity)return null;
    const detail=hash=>{if(!/^#\/details\?/i.test(hash||''))return '';const key=id(new URLSearchParams(hash.split('?')[1]||'').get('id'));return guid(key)?key:'';};
    const player=hash=>/^#\/?(?:video|playback|player)(?:[?/#&]|$)/i.test(hash||'');
    const target=detail(to),previous=detail(from);
    if(ticket.phase==='leave'){
      if(from!==ticket.origin)return null;
      if(target===ticket.target)return {...ticket,phase:'detail',lastDetail:target};
      if(ticket.play&&player(to))return {...ticket,phase:'player'};
      return null;
    }
    if(ticket.phase==='detail'){
      if(previous!==(ticket.lastDetail||ticket.target))return null;
      if(to===ticket.origin)return {...ticket,phase:'return'};
      if(player(to))return {...ticket,phase:'player',lastDetail:previous};
      if(target&&proof.related===true)return {...ticket,lastDetail:target};
      return null;
    }
    if(ticket.phase==='player'&&player(from)){
      if(to===ticket.origin)return {...ticket,phase:'return'};
      if(player(to))return ticket;
      if(target&&(target===ticket.target||target===ticket.lastDetail||proof.playerSeason===target||proof.related===true))return {...ticket,phase:'detail',lastDetail:target};
    }
    return null;
  }
  function mergeListingOrder(rows,prior){
    if(!Array.isArray(prior)||!prior.length)return rows;
    const available=new Map(rows.map(row=>[id(row.id),row])),retained=[];
    for(const key of prior)if(available.has(key)){retained.push(available.get(key));available.delete(key);}
    return retained.concat([...available.values()]);
  }
  return Object.freeze({create,supports,required,reconcileRailEntries,captureViewAnchor,resolveViewAnchor,listingReturnPhase,mergeListingOrder,proposalGenreIndex,createProposalPredicateMemo,partialShelf,extendPartialShelf,partialProposalPlans,partialProposal,partialProposalRankKey,partialRankedProposal,partialPrefixRequest,partialFilteredPrefix,extendPartialProposal,seededProposalOrder,adoptSeededProposalOrder,adoptProposalOrder});
});
