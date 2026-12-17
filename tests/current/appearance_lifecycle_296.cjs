'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const source=require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/appearance.js'),a=require(source);
const original=fs.readFileSync(source,'utf8');
const code=original.replace('window.MisioFlixAppearance={open};','window.MisioFlixAppearance={open,sync,save};');
assert.notEqual(code,original,'test-only hooks must reach production sync and save');
const home=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
const cats=['libraryRail','libraryPopup','proposalRail','proposalPopup','library'];
const id='a'.repeat(32),user1='1'.repeat(32),user2='2'.repeat(32),server1='3'.repeat(32),server2='4'.repeat(32);
const preset=tile=>({templates:[{id,name:'Szablon',views:{desktop:{libraryRail:{tile}}}}],active:{desktop:id}});
const expected=p=>{const s=a.normalize(p);return cats.map(c=>a.cssFor('desktop',c,a.settings(s,'desktop',c))).concat(a.cssFor('desktop','library',a.settings(s,'desktop','library'),false,true)).join('\n');};
const drain=()=>new Promise(resolve=>setImmediate(resolve));
function deferred(){let resolve,reject;const promise=new Promise((r,j)=>{resolve=r;reject=j;});return {promise,resolve,reject};}
function setup({hidden=false,uid=user1,token='token-a',server=server1,pending=()=>null}={}){
  const events=new Map(),docEvents=new Map(),requests=[],timers=[];const styles=new Map();let changes=0;
  const window={innerWidth:1528,innerHeight:682,ApiClient:{getCurrentUserId:()=>uid,accessToken:()=>token,serverId:()=>server},MisioFlixPendingHomePreferences:pending,
    addEventListener:(name,fn)=>events.set(name,fn),dispatchEvent:e=>{if(e.type==='misioflix-appearance-changed')changes++;else events.get(e.type)?.(e);}};
  const document={hidden,readyState:'complete',createElement:()=>({textContent:'',remove(){styles.delete(this.id);}}),head:{append:n=>{styles.set(n.id,n);}},addEventListener:(n,f)=>docEvents.set(n,f)};
  const context={window,document,Event,AbortController,setTimeout:()=>1,clearTimeout:()=>{},setInterval:f=>{timers.push(f);return 1;},
    fetch:(url,opts)=>new Promise((resolve,reject)=>requests.push({url,opts,reply:p=>resolve({ok:true,json:async()=>({appearance:p})}),reject}))};
  vm.runInNewContext(code,context);
  return {window,document,requests,timers,docEvents,get css(){return styles.get('mf-appearance-rules').textContent;},get palette(){return styles.get('mf-appearance-frame-colors')?.textContent||'';},get changes(){return changes;},
    setIdentity:(u,t,s=server1)=>{uid=u;token=t;server=s;window.dispatchEvent(new Event('pageshow'));}};
}
(async()=>{
  // Initial CSS once, including identical/unused templates and server change.
  const x=setup();assert.equal(x.changes,1);assert.equal(x.requests.length,1);assert.equal(x.css,expected(null));
  x.requests[0].reply(null);await drain();assert.equal(x.changes,1);
  const refresh=x.window.MisioFlixAppearance.sync(true);
  x.requests[1].reply({...preset(130),active:{desktop:'default'}});assert(await refresh);assert.equal(x.changes,1,'inactive template is not rendered');
  x.setIdentity(user2,'token-b');x.setIdentity(user1,'token-a');const stale=x.requests[3];
  x.setIdentity(user2,'token-b');x.setIdentity(user1,'token-a');x.requests[5].reply(preset(130));await drain();
  assert.equal(x.css,expected(preset(130)));const count=x.changes;
  stale.reply(preset(70));x.requests[2].reply(preset(50));x.requests[4].reply(preset(60));await drain();
  assert.equal(x.css,expected(preset(130)));assert.equal(x.changes,count,'A/B/A old reads cannot change CSS');
  x.setIdentity(user1,'token-a',server2);assert.equal(x.requests.length,7);assert.equal(x.css,expected(null),'server participates in identity');
  x.requests[6].reply(preset(90));await drain();assert.equal(x.css,expected(preset(90)));
  // A read from a hidden tab must not be initiated, even with an authenticated client.
  const hidden=setup({hidden:true});assert.equal(hidden.requests.length,0);assert.equal(hidden.changes,1);
  hidden.timers[0]();assert.equal(hidden.requests.length,0);
  hidden.document.hidden=false;hidden.docEvents.get('visibilitychange')();assert.equal(hidden.requests.length,1);
  hidden.requests[0].reply(null);await drain();assert.equal(hidden.changes,1);
  // Only an already-running Home GET can be joined. No new GET for appearance.
  const shared=deferred();let scopeChecked;
  const joined=setup({pending:scope=>{scopeChecked=scope;return shared.promise;}});
  assert.equal(scopeChecked,JSON.stringify([server1,user1,'token-a']));assert.equal(joined.requests.length,0);assert.equal(joined.changes,1);
  shared.resolve({appearance:preset(115)});await drain();assert.equal(joined.css,expected(preset(115)));
  const manual=joined.window.MisioFlixAppearance.sync(true);assert.equal(joined.requests.length,1,'explicit editor GET is independent');
  joined.requests[0].reply(preset(115));assert(await manual);assert.equal(joined.changes,2);
  const broken=deferred(),fallback=setup({pending:()=>broken.promise});broken.reject(Error('Home timeout'));await drain();
  assert.equal(fallback.requests.length,1,'appearance retries on independent path after shared failure');
  fallback.requests[0].reply(null);await drain();
  const old=deferred();let used=false;const switcher=setup({pending:()=>{if(used)return null;used=true;return old.promise;}});
  switcher.setIdentity(user2,'token-b');old.reject(Error('old Home read'));await drain();assert.equal(switcher.requests.length,1,'stale shared failure does not issue another request');
  switcher.requests[0].reply(null);await drain();
  // Save completion and refresh must not cross profile epochs or race one another.
  const y=setup();y.requests[0].reply(preset(90));await drain();
  const write=y.window.MisioFlixAppearance.save(preset(110));assert.equal(y.requests[1].opts.method,'POST');
  const pendingRefresh=y.window.MisioFlixAppearance.sync(true);assert.equal(y.requests.length,2,'editor refresh waits only for its own pending save');
  y.requests[1].reply(preset(110));await write;await drain();assert.equal(y.requests.length,3);
  assert.equal(y.css,expected(preset(110)));const savedChanges=y.changes;
  y.requests[2].reply(preset(110));assert(await pendingRefresh);assert.equal(y.changes,savedChanges,'verified unchanged profile does not redraw');
  const olderWrite=y.window.MisioFlixAppearance.save(preset(70));
  const rejected=assert.rejects(olderWrite,/Zmieniono profil/);
  y.setIdentity(user2,'token-b');y.setIdentity(user1,'token-a');
  y.requests[5].reply(preset(125));await drain();y.requests[3].reply(preset(70));await rejected;
  assert.equal(y.css,expected(preset(125)),'old save after A/B/A must not override latest profile');
  y.requests[4].reply(null);await drain();
  // A palette-only save or switch never rewrites geometry/dispatches Home changes.
  const palette=setup(),one=preset(100);palette.requests[0].reply(one);await drain();
  const colored=preset(100);colored.templates[0].frameColors={unwatched:'#123456',waitingSecond:'#234567'};
  const oldCss=palette.css,oldChanges=palette.changes,savePalette=palette.window.MisioFlixAppearance.save(colored);assert.equal(palette.requests.length,2);palette.requests[1].reply(colored);await savePalette;
  assert.equal(palette.css,oldCss);assert.equal(palette.changes,oldChanges);assert.match(palette.palette,/--mf-frame-pink:#123456/);assert.match(palette.palette,/--mf-frame-rewatch-waiting-second:#234567/);
  palette.setIdentity(user2,'token-b');assert.equal(palette.palette,'','new account cannot inherit former colors');assert.equal(palette.requests.length,3);palette.requests[2].reply(null);await drain();
  // Test the production Home helper in isolation, using its real read lifecycle.
  const start=home.indexOf('  let homePreferenceRead=null;'),end=home.indexOf('  function orderedBy',start);
  assert(start>=0&&end>start);
  let epoch=1,identity='scope-a',reads=0;const get=deferred();
  const ctx={isCurrent:s=>s===epoch,registryIdentity:()=>identity,request:(path,method,payload,timeout)=>{
    assert.deepEqual([path,method,payload,timeout],['/home/preferences','GET',undefined,5000]);reads++;return get.promise;
  },readHomePreferences:x=>x,homePreferences:null,homePreferencesReady:false};
  vm.createContext(ctx);vm.runInContext(home.slice(start,end),ctx);
  const mounted=ctx.loadHomePreferences(1);assert.equal(reads,1);assert.equal(ctx.pendingHomePreferences('scope-a'),get.promise);
  assert.equal(ctx.pendingHomePreferences('scope-b'),null);identity='scope-b';assert.equal(ctx.pendingHomePreferences('scope-a'),null);
  identity='scope-a';epoch=2;assert.equal(ctx.pendingHomePreferences('scope-a'),null);epoch=1;
  get.resolve({pins:[]});await mounted;assert.equal(ctx.homePreferencesReady,true);assert.equal(ctx.pendingHomePreferences('scope-a'),null,'no completed response cache');
  // Cleanup must remove the exact capture listener and disconnect the observer.
  const closeStart=original.indexOf('    function close(){'),closeEnd=original.indexOf('    function disarmConfirm',closeStart);
  let disconnected=0,removed=0,focused=0,capture=null;const key=()=>{};
  const cleanup={busy:false,resizeObserver:{disconnect:()=>disconnected++},overlay:{remove:()=>removed++},key,editor:{},opener:{focus:()=>focused++},document:{removeEventListener:(name,fn,cap)=>{assert.equal(name,'keydown');assert.equal(fn,key);capture=cap;}}};
  vm.createContext(cleanup);vm.runInContext(original.slice(closeStart,closeEnd)+'\nclose();',cleanup);
  assert.equal(capture,true);assert.equal(disconnected,1);assert.equal(cleanup.resizeObserver,null);assert.equal(removed,1);assert.equal(focused,1);
  console.log('PASS appearance lifecycle: single initial CSS, inactive templates, A/B/A GET+POST, server, hidden tab, one-way Home join + failure fallback, save/read ordering, editor cleanup');
})().catch(e=>{console.error(e);process.exitCode=1;});
