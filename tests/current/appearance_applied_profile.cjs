'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const source=require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/appearance.js'),a=require(source);
const cats=['libraryRail','libraryPopup','proposalRail','proposalPopup','library','searchPopup'];
const views=['phonePortrait','phoneLandscape','tablet','desktop'];
const id='a'.repeat(32),preference={templates:[{id,name:'Independent',views:Object.fromEntries(views.map((v,i)=>[v,Object.fromEntries(cats.map((c,j)=>[c,{tile:75+i*10+j*3,orientation:j===4?'horizontal':'vertical',showdescription:j%2===0}]))]))}],active:Object.fromEntries(views.map(v=>[v,id]))};
function expected(v,p){const s=a.normalize(p);return cats.map(c=>a.cssFor(v,c,a.settings(s,v,c))).concat(a.cssFor(v,'library',a.settings(s,v,'library'),false,true)) .filter(Boolean).join('\n');}
let uid='first',token='first-token',style,changes=0;const requests=[],events=new Map();
const window={innerWidth:1528,innerHeight:682,ApiClient:{getCurrentUserId:()=>uid,accessToken:()=>token},
 addEventListener:(name,fn)=>events.set(name,fn),dispatchEvent:e=>{if(e.type==='misioflix-appearance-changed')changes++;else events.get(e.type)?.(e);}};
const document={readyState:'complete',hidden:false,addEventListener:()=>{},createElement:()=>({textContent:''}),head:{append:n=>{style=n;}}};
const context={window,document,Event,AbortController,setTimeout:()=>1,clearTimeout:()=>{},setInterval:()=>1,
 fetch:(url,opts)=>new Promise(resolve=>requests.push({url,opts,reply:p=>resolve({ok:true,json:async()=>({appearance:p})})}))};
const drain=()=>new Promise(resolve=>setImmediate(resolve));
(async()=>{
 vm.runInNewContext(fs.readFileSync(source,'utf8'),context);
 assert.equal(style.id,'mf-appearance-rules');assert.equal(style.textContent,expected('desktop',null));assert.equal(requests.length,1);
 requests[0].reply(preference);await drain();assert.equal(style.textContent,expected('desktop',preference));
 assert.equal(typeof window.MisioFlixAppearance.open,'function');assert.equal(window.MisioFlixAppearance.renderContext,undefined);
 for(const [w,h,v] of [[390,844,'phonePortrait'],[844,390,'phoneLandscape'],[768,1024,'tablet'],[1528,682,'desktop']]){
  window.innerWidth=w;window.innerHeight=h;window.dispatchEvent(new Event('resize'));assert.equal(style.textContent,expected(v,preference),v);
 }
 uid='second';token='second-token';window.dispatchEvent(new Event('pageshow'));assert.equal(style.textContent,expected('desktop',null));assert.equal(requests.length,2);
 uid='third';token='third-token';window.dispatchEvent(new Event('pageshow'));assert.equal(requests.length,3);assert.equal(style.textContent,expected('desktop',null));
 requests[1].reply(preference);await drain();assert.equal(style.textContent,expected('desktop',null),'old response must not reapply previous profile');
 requests[2].reply(null);await drain();assert.equal(style.textContent,expected('desktop',null));assert(changes>=7);
 console.log('PASS production appearance: all 24 contexts, resize, actual CSS reset, stale account response rejected');
})().catch(e=>{console.error(e);process.exitCode=1;});
