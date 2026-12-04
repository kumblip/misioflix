"""Chromium smoke test of production catalogue wrappers and genre controls.
Synthetic catalogue: no requests to a Jellyfin server and no playback writes.
"""
from pathlib import Path
import os
from playwright.sync_api import sync_playwright
W=Path(__file__).resolve().parents[1]/'src/Jellyfin.Plugin.MisioFlix/Web'
source=(W/'home.js').read_text()
# Run the actual module, but stop before initialization and account/network observers.
script=source[:source.rindex("  if(document.readyState==='loading')")]+'''
window.testRules=(kind,items)=>{
 const state={kind,pool:items.filter(x=>globalThis.MisioFlixCatalogRules.searchCatalogIncludes(x,kind)),
  genres:document.createElement('div'),summary:document.createElement('div'),toggle:document.createElement('button'),help:document.createElement('div'),
  genresExpanded:true,genreStates:new Map(),genreNames:new Map(),type:{value:'all'},includeSeasons:{checked:false},lektor:{value:'all'},input:{value:''}};
 indexAnimeSeasons(state);initializeGenres(state,{});
 const vocabulary=[...state.genreNames.values()];
 state.genreStates=new Map([['akcja',1]]);const matches=state.pool.filter(x=>fitsSearch(x,state)).map(x=>x.title);
 state.genreStates=new Map([['akcja',2]]);const excluded=state.pool.filter(x=>fitsSearch(x,state)).map(x=>x.title);
 return {vocabulary,matches,excluded,buttons:state.genres.children.length};
};
window.testLanguage=(item,audio,subtitles,watch,status)=>{
 recommendationAudioMode=audio;recommendationSubtitlesMode=subtitles;recommendationWatchMode=watch;
 recommendationWatchSnapshot=new Map([[compactId(item.id),status]]);
 return [libraryCandidateMatches(item,{audio,subtitles,watch},recommendationWatchSnapshot),recommendationHasRequestedAudio(item)&&recommendationHasRequestedSubtitles(item)&&recommendationHasRequestedWatchStatus(item)];
};
})();'''
items=[{'id':'a'*32,'anime':True,'type':'Series','title':'Anime','genres':['Akcja','Isekai']},
       {'id':'b'*32,'anime':True,'type':'Movie','title':'Anime film','genres':['Magia']},
       {'id':'c'*32,'anime':False,'type':'Series','title':'Serial','genres':['Akcja','Kryminalne']},
       {'id':'d'*32,'anime':False,'type':'Movie','title':'Dokument','genres':['Dokumentalny']}]
with sync_playwright() as p:
 b=p.chromium.launch(executable_path=os.environ.get('CHROMIUM','/usr/bin/chromium'),args=['--no-sandbox'])
 for w,h in [(390,844),(844,390),(768,1024),(1900,900)]:
  page=b.new_page(viewport={'width':w,'height':h});errors=[];page.on('pageerror',lambda e:errors.append(str(e)))
  page.set_content('<html><body></body></html>');page.add_script_tag(path=str(W/'catalog-rules.js'));page.add_script_tag(path=str(W/'marks.js'));page.add_script_tag(content=script)
  for kind,expected,included,excluded in [('anime',{'Akcja','Isekai','Magia'},['Anime'],['Anime film']),('media',{'Akcja','Kryminalne','Dokumentalny'},['Serial'],['Dokument'])]:
   result=page.evaluate('([kind,items])=>testRules(kind,items)',[kind,items]);assert set(result['vocabulary'])==expected,result
   assert result['matches']==included and result['excluded']==excluded and result['buttons']==3,result
  item={'id':'e'*32,'pl_audio':True,'other_audio':True,'en_subtitles':True,'pl_subtitles':False}
  for mode in ['started','completed','unwatched','all']:
   assert page.evaluate('([x,m])=>testLanguage(x,"original","other",m,"mixed")',[item,mode])==[mode!='unwatched']*2
  assert page.evaluate('(x)=>testLanguage(x,"pl","other","all",null)',{'id':'e'*32,'pl_audio':True,'other_subtitles':True})==[False,False]
  assert not errors,errors
  print('PASS',w,h,'separate genre lists, real search filtering, library/proposal language and mixed-status equivalence',flush=True);page.close()
 b.close()
