/* 0.4.237 — pure catalogue rules; no DOM, network or persistence. */
(function(root){
  'use strict';
  const compactId=id=>String(id||'').replace(/-/g,'').toLowerCase();
  function trackMatches(item,key){
    switch(key){
      case 'pl_audio':return item?.pl_audio===true;
      case 'other_audio':return item?.other_audio===true||(item?.other_audio==null&&item?.pl_audio===false);
      case 'pl_subtitles':return item?.pl_subtitles===true;
      case 'other_subtitles':case 'en_subtitles':return item?.en_subtitles===true;
      default:return false;
    }
  }
  function trackKnown(item,key){
    switch(key){
      case 'pl_audio':return typeof item?.pl_audio==='boolean';
      case 'other_audio':return typeof item?.other_audio==='boolean'||typeof item?.pl_audio==='boolean';
      case 'pl_subtitles':return typeof item?.pl_subtitles==='boolean';
      case 'other_subtitles':case 'en_subtitles':return typeof item?.en_subtitles==='boolean';
      default:return false;
    }
  }
  // Saved 'other' subtitle mode means verified EN, never any non-PL language.
  function languageMatches(item,group,mode){
    const pl=group==='audio'?'pl_audio':'pl_subtitles',other=group==='audio'?'other_audio':'en_subtitles';
    if(mode==='pl')return trackMatches(item,pl);
    if(mode==='other'||mode==='original')return trackMatches(item,other);
    if(mode==='both')return trackMatches(item,pl)&&trackMatches(item,other);
    return true;
  }
  function isAnime(item,animeLibraryIds){
    return item?.anime===true||(Array.isArray(item?.library_ids)&&item.library_ids.some(id=>animeLibraryIds?.has(compactId(id))));
  }
  function mediaKind(type,anime,{includeSeason=false}={}){
    if(anime===true)return 'anime';
    if(type==='Movie')return 'movie';
    if(type==='Series'||includeSeason&&type==='Season')return 'series';
    return null;
  }
  function matchesMediaKind(item,filter,{includeSeason=false,requireKnownNonAnime=false}={}){
    if(filter==='all')return true;
    if(filter==='anime')return item?.anime===true;
    if(requireKnownNonAnime?item?.anime!==false:!!item?.anime)return false;
    return mediaKind(item?.type,false,{includeSeason})===filter;
  }
  // The search catalogue is deliberately partitioned before genre vocabulary is built.
  function searchCatalogIncludes(item,kind){
    const types=kind==='anime'?['Series','Movie','Season']:['Series','Movie'];
    return (kind==='anime'?!!item?.anime:!item?.anime)&&types.includes(item?.type);
  }
  function customWatchMatches(state,count,mode){
    return mode==='rewatch'?state==='started'&&count!==null&&count>=1:mode==='all'||state===mode;
  }
  function genresMatch(genres,{and=[],or=[],not=[]}={}){
    const set=genres||new Set();
    return and.every(g=>set.has(g))&&not.every(g=>!set.has(g))&&(!or.length||or.some(g=>set.has(g)));
  }
  function genreChoicesMatch(genres,choices){
    for(const [term,mode] of choices){if(mode===1&&!genres.has(term)||mode===2&&genres.has(term))return false;}
    return true;
  }
  // Facets are derived from the COMPLETE already-filtered result set, not
  // the displayed page. Neutral = require this genre in addition; green/red
  // = number satisfying the current required/excluded condition respectively.
  // One pass over matching titles, each genre counted at most once per title.
  function genreCountsForMatches(matches,termsForItem,choices,vocabulary){
    const counts=new Map([...vocabulary].map(term=>[term,0]));
    for(const item of matches){
      for(const term of new Set(termsForItem(item))){
        if(counts.has(term)&&choices.get(term)!==2)counts.set(term,counts.get(term)+1);
      }
    }
    for(const term of counts.keys())if(choices.get(term)===2)counts.set(term,matches.length);
    return counts;
  }
  function groupMatches(value,map){
    if(!map||!map.size)return true;
    let hasAllowed=false,allowed=false;
    for(const [key,mode] of map){if(mode===2&&key===value)return false;if(mode===1){hasAllowed=true;if(key===value)allowed=true;}}
    return !hasAllowed||allowed;
  }
  function normalizeWatchStatus(status,{caseInsensitive=false}={}){
    const value=caseInsensitive?String(status||'').toLowerCase():status;
    return value==='watched'?'completed':value;
  }
  // The mixed MAL frame belongs to both global started and completed filters.
  function shelfWatchMatches(status,mode){
    return mode==='all'||status===mode||status==='mixed'&&(mode==='started'||mode==='completed');
  }
  function searchWatchClassification(status){
    return status==='watched'?'watched':status==='started'||status==='unwatched'?'unwatched':'unknown';
  }
  function localWatchState(status){return ['unwatched','started','watched'].includes(status)?status:null;}
  function roundState(state,count){return state==='watched'?'watched':count>0?(state==='started'?'rewatching':'rewatch-waiting'):state;}
  function malWatchState(status){
    if(status==='completed')return 'watched';
    if(['watching','on_hold','dropped'].includes(status))return 'started';
    if(status==='plan_to_watch')return 'unwatched';
    return 'unknown';
  }
  function malFrameState(state,malId,resuming){return state==='watched'&&Number(malId)>0&&resuming?'mixed':state;}
  function recommendationFrameStatus(id,input,malFrame){
    if(!input||typeof input!=='object')return 'unknown';
    if(localWatchState(input.localState))return input.localState;
    if(input.anime)return malFrame?malFrame(id,input.malId,input.resuming===true):'unknown';
    return input.resuming===true?'started':input.watchStatus;
  }
  const api=Object.freeze({trackMatches,trackKnown,languageMatches,isAnime,mediaKind,matchesMediaKind,searchCatalogIncludes,customWatchMatches,genresMatch,genreChoicesMatch,genreCountsForMatches,groupMatches,normalizeWatchStatus,shelfWatchMatches,searchWatchClassification,localWatchState,roundState,malWatchState,malFrameState,recommendationFrameStatus});
  if(typeof module!=='undefined'&&module.exports)module.exports=api;else root.MisioFlixCatalogRules=api;
})(globalThis);
