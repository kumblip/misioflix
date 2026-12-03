'use strict';
const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict');
const src=fs.readFileSync(require('node:path').join(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
const ctx={};vm.createContext(ctx);
function extract(a,b){const start=src.indexOf(a),end=src.indexOf(b,start);assert(start>=0&&end>start);vm.runInContext(src.slice(start,end),ctx);}
extract('  function hasPolishAudio(','  // Match any of the selected, positively known track types.');
extract('  function recommendationAudioToggle(){','  // The watch filter is separate from search and from MAL writes.');
extract('  function libraryCandidateMatches(','  function getLibraryFilterIndex(');
const both={pl_audio:true,other_audio:true,pl_subtitles:true,en_subtitles:true};
for(const audio of ['default','pl','original','all'])for(const subtitles of ['default','pl','other','all']){
  ctx.recommendationAudioMode=audio;ctx.recommendationSubtitlesMode=subtitles;
  assert(ctx.recommendationHasRequestedAudio(both)&&ctx.recommendationHasRequestedSubtitles(both),audio+'/'+subtitles);
  assert(ctx.libraryCandidateMatches(both,{audio,subtitles,watch:'all'},null));
}
assert(ctx.hasEnglishSubtitles({en_subtitles:true}));
assert(!ctx.hasEnglishSubtitles({en_subtitles:false,other_subtitles:true}),'French or Japanese subtitles are not English');
assert(!ctx.hasEnglishSubtitles({other_subtitles:true}),'unknown English is not confirmed');
assert(ctx.hasNonPolishAudio({pl_audio:false}));
assert(!ctx.hasNonPolishAudio({pl_audio:false,other_audio:false}),'explicit negative takes priority');
assert(ctx.proposalTrackMatches(both,'other_subtitles'),'legacy saved key refers to English subtitles');
assert(!ctx.proposalTrackMatches({en_subtitles:false,other_subtitles:true},'other_subtitles'));
console.log('PASS 203: both tracks, 16 combined filter states in both views, English-only subtitles, legacy saved key');
