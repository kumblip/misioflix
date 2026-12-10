'use strict';
const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict');
const src=fs.readFileSync(require('node:path').join(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
const ctx={};vm.createContext(Object.assign(ctx,{MisioFlixCatalogRules:require("../../src/Jellyfin.Plugin.MisioFlix/Web/catalog-rules.js")}));
function extract(a,b){const start=src.indexOf(a),end=src.indexOf(b,start);assert(start>=0&&end>start);vm.runInContext(src.slice(start,end),ctx);}
extract('  function proposalTrackMatches(','  // Match any of the selected, positively known track types.');
extract('  function recommendationAudioToggle(){','  // The watch filter is separate from search and from MAL writes.');
extract('  function libraryCandidateMatches(','  function getLibraryFilterIndex(');
const both={pl_audio:true,other_audio:true,pl_subtitles:true,en_subtitles:true};
for(const audio of ['default','pl','original','all'])for(const subtitles of ['default','pl','other','all']){
  ctx.recommendationAudioMode=audio;ctx.recommendationSubtitlesMode=subtitles;
  assert(ctx.recommendationHasRequestedAudio(both)&&ctx.recommendationHasRequestedSubtitles(both),audio+'/'+subtitles);
  assert(ctx.libraryCandidateMatches(both,{audio,subtitles,watch:'all'},null));
}
assert(ctx.MisioFlixCatalogRules.trackMatches({en_subtitles:true},'en_subtitles'));
assert(!ctx.MisioFlixCatalogRules.trackMatches({en_subtitles:false,other_subtitles:true},'en_subtitles'),'French or Japanese subtitles are not English');
assert(!ctx.MisioFlixCatalogRules.trackMatches({other_subtitles:true},'en_subtitles'),'unknown English is not confirmed');
assert(ctx.MisioFlixCatalogRules.trackMatches({pl_audio:false},'other_audio'));
assert(!ctx.MisioFlixCatalogRules.trackMatches({pl_audio:false,other_audio:false},'other_audio'),'explicit negative takes priority');
assert(ctx.proposalTrackMatches(both,'other_subtitles'),'legacy saved key refers to English subtitles');
assert(!ctx.proposalTrackMatches({en_subtitles:false,other_subtitles:true},'other_subtitles'));
// Full truth table including incomplete and single-track titles. Explicit audio
// and subtitle selectors must be ANDed, never ORed.
const variants=[
 {pl_audio:true,other_audio:false,pl_subtitles:false,en_subtitles:false},
 {pl_audio:false,other_audio:true,pl_subtitles:false,en_subtitles:true},
 {pl_audio:true,other_audio:true,pl_subtitles:false,en_subtitles:true},
 {pl_audio:true,other_audio:true,pl_subtitles:true,en_subtitles:true},
 {pl_audio:true,other_audio:false,pl_subtitles:true,en_subtitles:false,other_subtitles:true},
 {pl_audio:null,other_audio:null,pl_subtitles:null,en_subtitles:null}
];
for(const audio of ['default','pl','original','all'])for(const subtitles of ['default','pl','other','all']){
  ctx.recommendationAudioMode=audio;ctx.recommendationSubtitlesMode=subtitles;
  for(const item of variants){
    const expected=(audio==='default'||audio==='all'||(audio==='pl'?item.pl_audio===true:item.other_audio===true))&&
      (subtitles==='default'||subtitles==='all'||(subtitles==='pl'?item.pl_subtitles===true:item.en_subtitles===true));
    assert.equal(ctx.recommendationHasRequestedAudio(item)&&ctx.recommendationHasRequestedSubtitles(item),expected,audio+'/'+subtitles);
    assert.equal(ctx.libraryCandidateMatches(item,{audio,subtitles,watch:'all'},null),expected);
  }
}
console.log('PASS 204: both tracks, 16 combined filter states in both views, English-only subtitles, legacy saved key');
