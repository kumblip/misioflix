'use strict';
// Exercise actual shared asset cache independently from mocked transport.
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const src=fs.readFileSync(path.resolve(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
const from=src.indexOf('  // Shared primary-image pool'),to=src.indexOf('  function ensureHomeCollectionPreviewObserver(){',from);
assert(from>=0&&to>from);
function fixture(memory){
 let now=1000,identity='server:user:token',token='token',next=0;
 const timers=new Map();
 const ctx={navigator:{deviceMemory:memory},document:{hidden:false},owner:'token',registryIdentity:()=>identity,currentToken:()=>token,Date:{now:()=>now},setTimeout:(fn,ms)=>{timers.set(++next,{fn,at:now+ms});return next;},clearTimeout:id=>timers.delete(id)};
 vm.createContext(ctx);vm.runInContext(src.slice(from,to)+'\nthis.api={trackPoster,offerSharedPoster,shareDiscardedPosters,takeSharedPoster,sharedPosterStats,clearSharedPosters};',ctx);
 const api=ctx.api;
 function advance(ms){now+=ms;for(const [id,t] of timers)if(t.at<=now){timers.delete(id);t.fn();}}
 return {api,ctx,advance,identity:v=>identity=v,token:v=>token=v};
}
function image(url,w=320,h=480){return {url,naturalWidth:w,naturalHeight:h,complete:true,isConnected:false,removed:0,handlers:0,getAttribute:k=>k==='src'?url:null,remove(){this.removed++;},removeEventListener(k,f){assert.equal(k,'error');assert.equal(typeof f,'function');this.handlers++;}};}
for(const memory of [undefined,2]){
 const {api,ctx,advance,identity,token}=fixture(memory),url='/Items/a/Images/Primary?maxHeight=480&quality=84';
 const img=image(url);api.trackPoster(img,url,()=>{});api.offerSharedPoster(img);
 assert.equal(img.handlers,1);assert.equal(api.sharedPosterStats().size,1);assert.equal(api.takeSharedPoster(url),img);assert.equal(api.takeSharedPoster(url),null);
 api.trackPoster(img,url);api.offerSharedPoster(img);advance(20000);assert.equal(api.sharedPosterStats().size,0);
 const old=image(url);api.trackPoster(old,url);api.clearSharedPosters();api.offerSharedPoster(old);assert.equal(api.sharedPosterStats().size,0);
 api.trackPoster(img,url);api.offerSharedPoster(img);identity('server:other:token');assert.equal(api.takeSharedPoster(url),null);
 const wrong=image(url);api.trackPoster(wrong,url+'2');api.offerSharedPoster(wrong);assert.equal(api.sharedPosterStats().size,0);
 for(const field of ['isConnected','complete','naturalWidth']){const bad=image(url);bad[field]=field==='isConnected';api.trackPoster(bad,url);api.offerSharedPoster(bad);assert.equal(api.sharedPosterStats().size,0);}
 for(let i=0;i<40;i++){const u=url+i,x=image(u);api.trackPoster(x,u);api.offerSharedPoster(x);}
 assert.equal(api.sharedPosterStats().size,memory?12:24);
 assert.equal(api.takeSharedPoster(url+'0'),null);assert(api.takeSharedPoster(url+'39'));
 api.clearSharedPosters();for(let i=0;i<40;i++){const u=url+i,x=image(u,1000,1000);api.trackPoster(x,u);api.offerSharedPoster(x);}
 assert(api.sharedPosterStats().estimatedBytes<=(memory?12:24)*1024*1024);assert(api.sharedPosterStats().size<(memory?12:24));
 ctx.document.hidden=true;api.clearSharedPosters();api.trackPoster(img,url);api.offerSharedPoster(img);assert.equal(api.takeSharedPoster(url),null);
 ctx.document.hidden=false;token('new');assert.equal(api.takeSharedPoster(url),null);
}
// Three completed ten-tile rails exceed the existing low-memory budget.
// Cold handoff offers trailing rails and tiles first, retaining the leading
// ten without increasing the count or pixel budget.
for(const memory of [2,8]){
 const {api}=fixture(memory);
 const rails=Array.from({length:3},(_,r)=>Array.from({length:10},(_,i)=>image('/Items/'+(r*10+i)+'/Images/Primary')));
 for(const rail of rails)for(const img of rail)api.trackPoster(img,img.url);
 for(let i=rails.length-1;i>=0;i--)api.shareDiscardedPosters({isConnected:false,querySelectorAll:()=>rails[i]},true);
 assert.equal(api.sharedPosterStats().size,memory===2?12:24);
 assert(api.sharedPosterStats().estimatedBytes<=(memory===2?12:24)*1024*1024);
 for(const img of rails[0])assert.equal(api.takeSharedPoster(img.url),img,'leading rail must retain its exact image node');
 assert.equal(api.takeSharedPoster(rails[2][9].url),null);
}
console.log('PASS 252: shared image URL, transfer, account/epoch isolation, TTL, count and pixel budget, bad images and visibility');
