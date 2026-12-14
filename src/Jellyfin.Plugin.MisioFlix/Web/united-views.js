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
        const sets={anime:new Set(),media:new Set()};
        for(const row of items)if(row.anime===true||row.anime===false)for(const genre of row.genres||[])sets[row.anime?'anime':'media'].add(genre);
        const genres={anime:[...sets.anime].sort((a,b)=>a.localeCompare(b,'pl')),media:[...sets.media].sort((a,b)=>a.localeCompare(b,'pl'))};
        return {items,genres,languageRevision:header().languageRevision};
      });
    }
    function shelf(scope,mode='latest',start=0,limit=10,shuffle=false){
      if(scope!=='collections'&&!lib(scope))return {libraryId:scope,libraryName:'',mode,startIndex:start,items:[],hasMore:false,nextStartIndex:start};
      if(!compatible(scope))return undefined;
      const view=lib(scope),collection=scope==='collections'||view?.category==='collections';
      if(!['latest','random'].includes(mode)||!Number.isInteger(start)||start<0||!Number.isInteger(limit)||limit<1||limit>25)return undefined;
      const project=scopedCard(scope);
      const filter=r=>(scope==='collections'?r.type==='BoxSet':r.shelf_ids?.includes(scope)&&(collection?r.type==='BoxSet':root(r)))&&!!project(r);
      const ordered=store.view('shelf:'+scope+':'+mode,{filter,compare:(a,b)=>String(b.date_added||'').localeCompare(String(a.date_added||'')),random:mode==='random',shuffle,persistent:true,rowLocal:true,version:'shelf-v1',candidateIds:store.materialized?.('library:'+scope)??null});
      const from=mode==='random'?0:start,items=store.page(ordered,from,mode==='random'?5:limit).map(project).filter(Boolean);
      return {libraryId:scope,libraryName:view?.name||'Kolekcje',mode,startIndex:start,items,hasMore:mode!=='random'&&from+limit<ordered.length,nextStartIndex:from+items.length};
    }
    function watchlist(){return once('watchlist',()=>Object.fromEntries(rows('watchlist',r=>typeof r.plannedAt==='string').map(r=>[r.id,r.plannedAt])));}
    function watch(){return once('watch',()=>Object.fromEntries(rows('watch',r=>!!r.watch).map(r=>[r.id,r.watch])));}
    // An authorized generation already owns every fact. Do not copy all
    // facts into another map for each Home mount. Season groups are only
    // needed for the explicit season-scoped episode condition.
    function carouselFacts(){
      const revision=store.viewRevision?.()||store.revision();
      const current=()=>store.ready()&&(store.viewRevision?.()||store.revision())===revision;
      const byId={get:key=>{if(!current())return;const fact=store.get(id(key))?.facts;return fact&&guid(id(fact.id))&&id(fact.id)===id(key)?fact:undefined;}};
      const planned={has:key=>current()&&typeof store.get(id(key))?.plannedAt==='string'};
      const seasons={get:key=>{
        if(!current())return;
        const groups=once('fact-seasons',()=>{
          const groups=new Map();
          for(const row of rows('fact-seasons',r=>r.facts?.type==='Season'&&guid(id(r.facts.id))&&guid(id(r.facts.parent_series_id)))){
            const f=row.facts,parent=id(f.parent_series_id);
            if(!groups.has(parent))groups.set(parent,[]);groups.get(parent).push(f);
          }
          return groups;
        });
        return groups.get(id(key));
      }};
      return {current,byId,planned,seasons,pending:null};
    }
    const historyCompare=(a,b)=>String(b.history.lastPlayed).localeCompare(String(a.history.lastPlayed))||String(a.history.name).localeCompare(String(b.history.name));
    const finishEligible=r=>r?.nativeType==='Series'&&r.facts?.watch_status==='started'&&r.facts.remaining>0;
    function selectedRows(ids){
      return [...new Set(ids.map(id).filter(guid))].map(key=>store.get(key)).filter(Boolean);
    }
    function historyFor(ids){
      return selectedRows(ids).filter(r=>!!r.history).sort((a,b)=>historyCompare(a,b)||(a.id<b.id?-1:a.id>b.id?1:0)).map(r=>r.history);
    }
    function finishFor(ids){return selectedRows(ids).filter(finishEligible).map(r=>r.facts);}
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
        case '/home/recommendation-watch-status':return ids.length?Object.fromEntries(ids.map(x=>[x,store.get(x)?.watch]).filter(([,value])=>!!value)):watch();
        case '/home/history-index':return once('history-rows',()=>rows('history',r=>!!r.history,historyCompare).map(r=>r.history));
        case '/home/carousel-facts':return {items:rows('facts',r=>!!r.facts).map(r=>r.facts),planned:Object.keys(watchlist())};
        case '/home/finish-facts':return {items:rows('finish',finishEligible).map(r=>r.facts)};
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
    return {read,catalog,card,flags,decorations,watchlist,carouselFacts,historyFor,finishFor,compatible,legacy,legacyRead,store};
  }
  return Object.freeze({create,supports,required});
});
