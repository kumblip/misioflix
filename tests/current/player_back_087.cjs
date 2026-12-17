'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const path = require('node:path');
const source = fs.readFileSync(path.join(__dirname, '../../src/Jellyfin.Plugin.MisioFlix/Web/player-back.js'),'utf8');
function setup({hash='#/video',hasVideo=true,label='Wstecz',title=null,hasArrow=true,disabled=false,ariaDisabled=false,hidden=false,ended=false,readyState=4}={}){
  const callbacks={};let prevented=0,stops=0,immediate=0,changes=0,videoScans=0,requests=0,reloads=0,timers=0,scrolls=0;
  const location={get hash(){return hash;},set hash(value){hash=value;changes++;},reload(){reloads++;}};
  const window={location,scrollTo(){scrolls++;},setTimeout(){timers++;}};
  Object.defineProperty(window,'ApiClient',{get(){throw Error('Home Back must not read the API client');}});
  const back={disabled,getAttribute:k=>k==='aria-label'?label:k==='title'?title:k==='aria-disabled'?String(ariaDisabled):null,
    querySelector:q=>hasArrow&&q==='svg[data-testid="ArrowBackIcon"]'?{}:null};
  const icon={closest:q=>q==='button[aria-label],button[title]'?back:null};
  const video={readyState,ended,getClientRects:()=>hidden?[]:[{}],closest:()=>hidden?{}:null};
  const document={addEventListener(name,fn,capture){assert.equal(capture,true);assert(!callbacks[name]);callbacks[name]=fn;},
    querySelectorAll:q=>{assert.equal(q,'video');videoScans++;return hasVideo?[video]:[];}};
  const fetch=()=>{requests++;throw Error('No network is needed for Home Back');};
  const ctx={window,document,fetch,console};
  vm.runInNewContext(source,ctx,{filename:'player-back.js'});
  // Injecting the asset again must not install a second handler.
  vm.runInNewContext(source,ctx,{filename:'player-back.js'});
  const click=(target=icon)=>callbacks.click({target,preventDefault(){prevented++;},stopPropagation(){stops++;},stopImmediatePropagation(){immediate++;}});
  return {location,click,play:()=>callbacks.play({target:video}),get prevented(){return prevented;},get stops(){return stops;},get immediate(){return immediate;},
    get changes(){return changes;},get requests(){return requests;},get reloads(){return reloads;},get timers(){return timers;},get scrolls(){return scrolls;},get videoScans(){return videoScans;}};
}
for(const hash of ['#/video','#/playback','#/player','#/details?id=movie']){
  const f=setup({hash});f.click();
  assert.equal(f.location.hash,'#/home','all native players go directly to Home');
  assert.equal(f.prevented,1);assert.equal(f.stops,1);assert.equal(f.immediate,1);
  assert.equal(f.changes,1,'exactly one synchronous route transition');
  assert.equal(f.requests,0);assert.equal(f.reloads,0);assert.equal(f.timers,0);assert.equal(f.scrolls,0,'Home owns its restored position');
  f.click();assert.equal(f.changes,1);assert.equal(f.prevented,2,'duplicate during teardown must not run native Back');
  f.play();f.click();assert.equal(f.prevented,2,'native overlay on Home can close after a new playback begins');
}
for(const opts of [{hasVideo:false},{label:'Dalej'},{hasArrow:false},{disabled:true},{ariaDisabled:true},{hidden:true},{ended:true,hash:'#/details?id=movie'},{hash:'#/home'}]){
  const f=setup(opts);f.click();assert.equal(f.prevented,0);assert.equal(f.changes,0);assert.equal(f.requests,0);
}
const unrelated=setup();unrelated.click({closest:()=>null});assert.equal(unrelated.videoScans,0,'ordinary clicks never scan videos');
const eng=setup({label:'Back'});eng.click();assert.equal(eng.location.hash,'#/home');
const titled=setup({label:null,title:'Wstecz'});titled.click();assert.equal(titled.location.hash,'#/home');
const finished=setup({ended:true});finished.click();assert.equal(finished.location.hash,'#/home','visible player still returns Home at the end of playback');
const loading=setup({readyState:0});loading.click();assert.equal(loading.location.hash,'#/home','player route is enough during loading');
assert.match(source,/svg\[data-testid="ArrowBackIcon"\]/);
console.log('PASS 303: one direct Home transition, no API or history, all playback routes, duplicate guard, native Home overlay and unrelated buttons preserved');
