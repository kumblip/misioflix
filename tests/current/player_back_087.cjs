'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const path = require('node:path');
const source = fs.readFileSync(path.join(__dirname, '../../src/Jellyfin.Plugin.MisioFlix/Web/player-back.js'),'utf8');
const USER='1'.repeat(32), SERVER='2'.repeat(32), EPISODE='3'.repeat(32), SEASON='4'.repeat(32);
const flush=()=>new Promise(resolve=>setImmediate(resolve));

function setup(opts={}){
  let {hash='#/video',hasVideo=true,label='Wstecz',title=null,hasArrow=true,disabled=false,ariaDisabled=false,hidden=false,ended=false,readyState=4,inShell=true,episode=EPISODE,seasonId=SEASON}=opts;
  const callbacks={}, winCallbacks={}, lookups=[];
  let prevented=0,stops=0,immediate=0,changes=0,videoScans=0,requests=0,apiReads=0,observing=false,observerFn=null,button=null,created=0;
  let reply=async()=>({ok:true,status:episode?200:204,json:async()=>({itemId:episode,type:'Episode'})});
  let itemReply=async()=>({Id:episode,Type:'Episode',SeasonId:seasonId});
  const location={get hash(){return hash;},set hash(value){hash=value;changes++;},reload(){throw Error('reload');}};
  const client={accessToken:()=> 'token',deviceId:()=> 'device-1',getCurrentUserId:()=>USER,serverId:()=>SERVER,getUrl:p=>p,getJSON:p=>{lookups.push(p);return itemReply();}};
  const window={location,addEventListener(n,fn){assert(!winCallbacks[n]);winCallbacks[n]=fn;}};
  Object.defineProperty(window,'ApiClient',{get(){apiReads++;return client;}});
  const back={disabled,isConnected:true,nextElementSibling:null,className:'native',
    getAttribute:k=>k==='aria-label'?label:k==='title'?title:k==='aria-disabled'?String(ariaDisabled):null,
    querySelector:q=>hasArrow&&q==='svg[data-testid="ArrowBackIcon"]'?{}:null,
    getClientRects:()=>hidden?[]:[{}],
    closest:q=>q.includes('videoPlayerContainer')&&inShell?{}:null,
    insertAdjacentElement(where,el){assert.equal(where,'afterend');assert(!this.nextElementSibling);this.nextElementSibling=el;el.isConnected=true;button=el;}};
  const icon={closest:q=>q==='button[aria-label],button[title]'?back:null};
  const video={tagName:'VIDEO',isConnected:hasVideo,currentSrc:'episode-1',readyState,ended,getClientRects:()=>hidden?[]:[{}],closest:()=>hidden?{}:null};
  const document={body:{},addEventListener(name,fn,capture){assert.equal(capture,true);assert(!callbacks[name]);callbacks[name]=fn;},
    querySelectorAll:q=>{if(q==='video'){videoScans++;return hasVideo?[video]:[];}assert.equal(q,'svg[data-testid="ArrowBackIcon"]');return hasArrow&&back.isConnected?[icon]:[];},
    createElement(tag){assert.equal(tag,'button');created++;return {style:{},isConnected:false,disabled:false,setAttribute(){},addEventListener(n,fn){this[n]=fn;},remove(){if(back.nextElementSibling===this)back.nextElementSibling=null;this.isConnected=false;if(button===this)button=null;}};}};
  class MutationObserver{constructor(fn){observerFn=fn;}observe(root,config){assert.equal(root,document.body);assert(config.childList&&config.subtree);observing=true;}disconnect(){observing=false;}}
  const fetch=(url,config)=>{requests++;assert.equal(url,'/MisioFlix/api/playback/current-episode?deviceId=device-1');assert(config.headers.Authorization.includes('Token="token"'));assert.equal(config.cache,'no-store');return reply(config);};
  const ctx={window,document,fetch,AbortController,MutationObserver,console:{warn(){}}};
  vm.runInNewContext(source,ctx,{filename:'player-back.js'});
  vm.runInNewContext(source,ctx,{filename:'player-back.js'});
  const ev=target=>({target,preventDefault(){prevented++;},stopPropagation(){stops++;},stopImmediatePropagation(){immediate++;}});
  return {location,video,back,click:(target=icon)=>callbacks.click(ev(target)),
    clickSeason:()=>{assert(button);if(!button.disabled)button.click(ev(button));},
    play:()=>callbacks.play({target:video}),
    metadata:()=>callbacks.loadedmetadata({target:video}),
    hashchange:()=>winCallbacks.hashchange(),
    mountVideo:()=>{hasVideo=true;video.isConnected=true;},
    mutate:()=>{if(observing)observerFn();},
    changeReply:f=>reply=f,changeItem:f=>itemReply=f,lookups,
    get button(){return button;},get created(){return created;},get observing(){return observing;},get prevented(){return prevented;},get stops(){return stops;},get immediate(){return immediate;},
    get changes(){return changes;},get requests(){return requests;},get apiReads(){return apiReads;},get videoScans(){return videoScans;}};
}
(async()=>{
  for(const hash of ['#/video','#/playback','#/player','#/details?id=movie']){
    const f=setup({hash});if(hash.startsWith('#/details'))f.play();
    assert.equal(f.button.textContent,'Sezon');assert.equal(f.back.nextElementSibling,f.button);
    assert.equal(f.requests,0);assert.equal(f.apiReads,0);
    f.click();
    assert.equal(f.location.hash,'#/home','native Back still goes directly to Home');
    assert.equal(f.prevented,1);assert.equal(f.stops,1);assert.equal(f.immediate,1);
    assert.equal(f.changes,1);assert.equal(f.requests,0);assert.equal(f.apiReads,0);assert.equal(f.observing,false);assert.equal(f.button,null);
    f.click();assert.equal(f.changes,1);assert.equal(f.prevented,2);
    f.play();f.click();assert.equal(f.prevented,2);
  }
  for(const opts of [{hasVideo:false},{label:'Dalej'},{hasArrow:false},{disabled:true},{ariaDisabled:true},{hidden:true},{ended:true,hash:'#/details?id=movie'},{hash:'#/home'}]){
    const f=setup(opts);f.click();assert.equal(f.prevented,0);assert.equal(f.changes,0);assert.equal(f.requests,0);
  }
  const unrelated=setup();const scans=unrelated.videoScans;unrelated.click({closest:()=>null});assert.equal(unrelated.videoScans,scans);
  const eng=setup({label:'Back'});eng.click();assert.equal(eng.location.hash,'#/home');
  const titled=setup({label:null,title:'Wstecz'});titled.click();assert.equal(titled.location.hash,'#/home');
  const finished=setup({ended:true});finished.click();assert.equal(finished.location.hash,'#/home');
  const loading=setup({readyState:0});loading.click();assert.equal(loading.location.hash,'#/home');
  const idle=setup({hash:'#/home',hasVideo:false});assert.equal(idle.observing,false);assert.equal(idle.videoScans,0);assert.equal(idle.apiReads,0);
  const overlay=setup({hash:'#/details?id=movie',inShell:false});overlay.play();assert.equal(overlay.button,null,'never add next to unrelated detail page Back');
  const delayed=setup({hasVideo:false});assert(delayed.observing);assert.equal(delayed.button,null);delayed.mountVideo();delayed.mutate();assert(delayed.button);
  const rerender=setup();const initialScans=rerender.videoScans;for(let i=0;i<100;i++)rerender.mutate();assert.equal(rerender.videoScans,initialScans);assert.equal(rerender.created,1);
  rerender.button.remove();rerender.mutate();assert.equal(rerender.created,2);assert(rerender.button);
  rerender.location.hash='#/details?id=x';rerender.hashchange();assert.equal(rerender.observing,false);assert.equal(rerender.button,null);

  const f=setup();f.clickSeason();f.clickSeason();await flush();
  assert.equal(f.requests,1);assert.deepEqual(f.lookups,['Users/'+USER+'/Items/'+EPISODE]);assert.equal(f.location.hash,'#/details?id='+SEASON+'&serverId='+SERVER);assert.equal(f.changes,1);assert.equal(f.button,null);assert.equal(f.observing,false);f.click();assert.equal(f.changes,1,'Back during season teardown cannot redirect to Home');
  const movie=setup({episode:null});movie.clickSeason();await flush();assert.equal(movie.location.hash,'#/video');assert.equal(movie.changes,0);assert.equal(movie.lookups.length,0);assert.equal(movie.button.textContent,'Brak sezonu');assert.equal(movie.button.disabled,false);
  const error=setup();error.changeReply(async()=>({ok:false,status:401}));error.clickSeason();await flush();assert.equal(error.changes,0);assert.equal(error.button.disabled,false);assert.equal(error.button.textContent,'Sezon – ponów');

  const race=setup();let resolve;let signal;
  race.changeReply(config=>{signal=config.signal;return new Promise(r=>resolve=r);});race.clickSeason();race.click();assert(signal.aborted);resolve({ok:true,status:200,json:async()=>({itemId:EPISODE,type:'Episode'})});await flush();
  assert.equal(race.location.hash,'#/home');assert.equal(race.changes,1);assert.equal(race.lookups.length,0);
  const next=setup();let resolveItem;next.changeItem(()=>new Promise(r=>resolveItem=r));next.clickSeason();await flush();
  next.video.currentSrc='next-episode';next.metadata();resolveItem({Id:EPISODE,Type:'Episode',SeasonId:SEASON});await flush();
  assert.equal(next.changes,0);assert.equal(next.button.textContent,'Sezon');assert.equal(next.button.disabled,false);
  console.log('PASS 304: separate Home and Season actions; lazy authenticated lookup, no stale navigation, no duplicates, no observer on Home');
})().catch(error=>{console.error(error);process.exitCode=1;});
