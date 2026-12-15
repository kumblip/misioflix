'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const source=require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/appearance.js'),a=require(source);
const cats=['libraryRail','libraryPopup','proposalRail','proposalPopup','library'];
const views=['phonePortrait','phoneLandscape','tablet','desktop'];
const id='a'.repeat(32),preference={templates:[{id,name:'Independent',views:Object.fromEntries(views.map((v,i)=>[v,Object.fromEntries(cats.map((c,j)=>[c,{tile:75+i*10+j*3,orientation:j===4?'horizontal':'vertical',showdescription:j%2===0}]))]))}],active:Object.fromEntries(views.map(v=>[v,id]))};
function expected(v,p){const s=a.normalize(p);return cats.map(c=>a.cssFor(v,c,a.settings(s,v,c))).concat(a.cssFor(v,'library',a.settings(s,v,'library'),false,true)).join('\n');}
let uid='first',token='first-token',style,changes=0;const requests=[],events=new Map(),docEvents=new Map();let poll;
const window={innerWidth:1528,innerHeight:682,ApiClient:{getCurrentUserId:()=>uid,accessToken:()=>token},
 addEventListener:(name,fn)=>events.set(name,fn),dispatchEvent:e=>{if(e.type==='misioflix-appearance-changed')changes++;else events.get(e.type)?.(e);}};
const document={readyState:'complete',hidden:false,addEventListener:(name,fn)=>docEvents.set(name,fn),createElement:()=>({textContent:''}),head:{append:n=>{style=n;}}};
const context={window,document,Event,AbortController,setTimeout:()=>1,clearTimeout:()=>{},setInterval:fn=>{poll=fn;return 1;},
 fetch:(url,opts)=>new Promise((resolve,reject)=>requests.push({url,opts,fail:()=>reject(Error('offline')),reply:p=>resolve({ok:true,json:async()=>({appearance:p})})}))};
const drain=()=>new Promise(resolve=>setImmediate(resolve));
(async()=>{
 vm.runInNewContext(fs.readFileSync(source,'utf8'),context);
 assert.equal(style.id,'mf-appearance-rules');assert.equal(style.textContent,expected('desktop',null));assert.equal(requests.length,1);assert.equal(changes,1,'startup applies defaults once');
 requests[0].reply(preference);await drain();assert.equal(style.textContent,expected('desktop',preference));
 assert.equal(typeof window.MisioFlixAppearance.open,'function');assert.equal(window.MisioFlixAppearance.renderContext,undefined);
 for(const [w,h,v] of [[390,844,'phonePortrait'],[844,390,'phoneLandscape'],[768,1024,'tablet'],[1528,682,'desktop']]){
  window.innerWidth=w;window.innerHeight=h;window.dispatchEvent(new Event('resize'));assert.equal(style.textContent,expected(v,preference),v);
 }
 uid='second';token='second-token';window.dispatchEvent(new Event('pageshow'));assert.equal(style.textContent,expected('desktop',null));assert.equal(requests.length,2);
 uid='third';token='third-token';window.dispatchEvent(new Event('pageshow'));assert.equal(requests.length,3);assert.equal(style.textContent,expected('desktop',null));
 requests[1].reply(preference);await drain();assert.equal(style.textContent,expected('desktop',null),'old response must not reapply previous profile');
 const beforeDefault=changes;
 requests[2].reply(null);await drain();assert.equal(style.textContent,expected('desktop',null));assert.equal(changes,beforeDefault,'unchanged defaults do not invalidate layout');
 // Return to the same account/token while its earlier read is still pending.
 uid='first';token='first-token';window.dispatchEvent(new Event('pageshow'));
 uid='second';token='second-token';window.dispatchEvent(new Event('pageshow'));
 uid='first';token='first-token';window.dispatchEvent(new Event('pageshow'));
 assert.equal(requests.length,6);
 requests[3].reply(preference);await drain();
 assert.equal(style.textContent,expected('desktop',null),'first A response is stale after A/B/A');
 requests[4].fail();await drain();
 requests[5].reply(preference);await drain();assert.equal(style.textContent,expected('desktop',preference));
 const beforePoll=changes;poll();await drain();assert.equal(requests.length,6);assert.equal(changes,beforePoll,'ready profile poll has no reads or layout invalidation');
 document.hidden=true;uid='fourth';token='fourth-token';poll();await drain();
 assert.equal(requests.length,6,'hidden tab does not poll preferences');
 document.hidden=false;docEvents.get('visibilitychange')();
 assert.equal(requests.length,7);assert.equal(style.textContent,expected('desktop',null));
 requests[6].reply(null);await drain();assert.equal(style.textContent,expected('desktop',null));
 uid='fifth';token='fifth-token';
 let sharedResolve;const shared=new Promise(resolve=>sharedResolve=resolve);
 window.MisioFlixPendingHomePreferences=()=>shared;
 window.dispatchEvent(new Event('pageshow'));
 assert.equal(requests.length,7,'appearance joins live Home preference read instead of issuing a duplicate GET');
 sharedResolve({appearance:preference});await drain();
 assert.equal(style.textContent,expected('desktop',preference));
 window.MisioFlixPendingHomePreferences=()=>null;
 uid='sixth';token='sixth-token';window.dispatchEvent(new Event('pageshow'));
 assert.equal(requests.length,8,'standalone appearance still fetches authenticated preferences');
 requests[7].reply(null);await drain();
 assert.equal(style.textContent,expected('desktop',null));
 console.log('PASS production appearance: 20 contexts, single startup layout, unchanged defaults, A/B/A stale response, visible-only retry and shared Home GET');
})().catch(e=>{console.error(e);process.exitCode=1;});
