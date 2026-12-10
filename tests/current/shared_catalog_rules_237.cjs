'use strict';
// Pure rules, same input matrix for library/proposal/custom filters.
const assert=require('node:assert/strict');
const rules=require('../../src/Jellyfin.Plugin.MisioFlix/Web/catalog-rules.js');
const vals=[undefined,null,false,true];
let combinations=0;
for(const pl_audio of vals)for(const other_audio of vals)for(const pl_subtitles of vals)for(const en_subtitles of vals){
 const x={pl_audio,other_audio,pl_subtitles,en_subtitles,other_subtitles:true};
 const pl=pl_audio===true,other=other_audio===true||(other_audio==null&&pl_audio===false);
 const subs=pl_subtitles===true,en=en_subtitles===true;
 for(const [group,a,b] of [['audio',pl,other],['subtitles',subs,en]]){
  for(const [mode,expected] of [['default',true],['all',true],['pl',a],['other',b],['both',a&&b]]){
   assert.equal(rules.languageMatches(x,group,mode),expected);combinations++;
  }
 }
 assert.equal(rules.languageMatches(x,'audio','original'),other);
 assert.equal(rules.trackMatches(x,'other_subtitles'),en);
 assert.equal(rules.trackKnown(x,'en_subtitles'),typeof en_subtitles==='boolean');
 assert.equal(rules.trackKnown(x,'other_audio'),typeof other_audio==='boolean'||typeof pl_audio==='boolean');
}
const animeLibrary='a'.repeat(32),libs=new Set([animeLibrary]);
assert.equal(rules.isAnime({anime:false,library_ids:['AAAAAAAA-AAAA-AAAA-AAAA-AAAAAAAAAAAA']},libs),true);
assert.equal(rules.isAnime({anime:true},libs),true);assert.equal(rules.isAnime({anime:false},libs),false);
for(const anime of [true,false,undefined])for(const type of ['Movie','Series','Season','Episode','BoxSet']){
 const x={anime,type};
 assert.equal(rules.searchCatalogIncludes(x,'anime'),Boolean(anime&&['Movie','Series','Season'].includes(type)));
 assert.equal(rules.searchCatalogIncludes(x,'media'),!anime&&['Movie','Series'].includes(type));
 assert.equal(rules.matchesMediaKind(x,'series',{includeSeason:true}),!anime&&['Series','Season'].includes(type));
 assert.equal(rules.matchesMediaKind(x,'series',{requireKnownNonAnime:true}),anime===false&&type==='Series');
 assert.equal(rules.mediaKind(type,anime),anime===true?'anime':type==='Movie'?'movie':type==='Series'?'series':null);
}
const genres=new Set(['Akcja','Fantasy']);
assert(rules.genresMatch(genres,{and:['Akcja'],or:['Fantasy','Dramat'],not:['Horror']}));
for(const g of [{and:['Horror']},{or:['Horror']},{not:['Akcja']}])assert(!rules.genresMatch(genres,g));
assert(rules.genreChoicesMatch(genres,new Map([['Akcja',1],['Horror',2]])));
assert(!rules.genreChoicesMatch(genres,new Map([['Akcja',2]])));
assert(!rules.genreChoicesMatch(genres,new Map([['Horror',1]])));
assert(rules.groupMatches('B',new Map([['A',1],['B',1],['C',2]])));
assert(!rules.groupMatches('C',new Map([['A',1],['B',1],['C',2]])));
assert(!rules.groupMatches('D',new Map([['A',1],['B',1],['C',2]])));
for(const status of [undefined,null,'unknown','unwatched','started','completed','mixed','watched']){
 for(const mode of ['all','unwatched','started','completed']){
  assert.equal(rules.shelfWatchMatches(status,mode),mode==='all'||status===mode||status==='mixed'&&['started','completed'].includes(mode));
 }
 for(const count of [null,0,1,5])for(const mode of ['all','unwatched','started','completed','rewatch']){
  assert.equal(rules.customWatchMatches(status,count,mode),mode==='rewatch'?status==='started'&&count!==null&&count>=1:mode==='all'||status===mode);
 }
}
assert.equal(rules.normalizeWatchStatus('WATCHED',{caseInsensitive:true}),'completed');
assert.equal(rules.normalizeWatchStatus('WATCHED'),'WATCHED');
assert.equal(rules.searchWatchClassification('started'),'unwatched');
assert.equal(rules.searchWatchClassification('mixed'),'unknown');
for(const [input,expected] of [['completed','watched'],['watching','started'],['on_hold','started'],['dropped','started'],['plan_to_watch','unwatched'],[null,'unknown']])assert.equal(rules.malWatchState(input),expected);
assert.equal(rules.roundState('unwatched',1),'rewatch-waiting');assert.equal(rules.roundState('started',1),'rewatching');assert.equal(rules.roundState('watched',1),'watched');
assert.equal(rules.malFrameState('watched',1,true),'mixed');assert.equal(rules.malFrameState('watched',0,true),'watched');
assert.equal(rules.recommendationFrameStatus('x',{anime:true,localState:'started'},()=> 'watched'),'started');
assert.equal(rules.recommendationFrameStatus('x',{anime:true},undefined),'unknown');
assert.equal(rules.recommendationFrameStatus('x',{anime:false,watchStatus:'watched',resuming:true}),'started');
console.log(`PASS 237: ${combinations} language combinations, separate catalogues, genre AND/OR/NOT, distinct status modes and source precedence`);
