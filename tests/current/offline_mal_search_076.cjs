// Search uses the authenticated merged history endpoint, including offline archive.
const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict'),path=require('node:path');
const root=path.resolve(__dirname,'../..');
const source=fs.readFileSync(path.join(root,'src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
const css=fs.readFileSync(path.join(root,'src/Jellyfin.Plugin.MisioFlix/Web/theme.css'),'utf8');
const begin=source.indexOf('  function watchClassification(item,state){');
const end=source.indexOf('  function fitsSearch(',begin);assert(begin>=0&&end>begin);
const a='a'.repeat(32),b='b'.repeat(32),c='c'.repeat(32),requests=[];
const ctx={activeSearch:undefined,owner:'token',currentToken:()=> 'token',catalogScope:()=> 'server:user',compactId:x=>String(x||'').replace(/-/g,'').toLowerCase(),validId:x=>/^[a-f0-9]{32}$/.test(x),fitsSearch:()=>true,
 request:async url=>{requests.push(url);if(url.startsWith('/mal/status'))throw Error('offline');if(url.startsWith('/local-watch?'))return [{id:a,watchStatus:'watched',count:3},{id:b,watchStatus:'started',count:0}];throw Error('Unexpected '+url);},paintSearchResults:()=>{}};
vm.createContext(Object.assign(ctx,{MisioFlixCatalogRules:require("../../src/Jellyfin.Plugin.MisioFlix/Web/catalog-rules.js")}));vm.runInContext(source.slice(begin,end),ctx);
const state={kind:'anime',watchSnapshot:new Map(),watchLoaded:new Set(),watchMode:1,watchLoading:false,watchRequestId:0,overlay:{isConnected:true},pool:[{id:a},{id:b},{id:c}],status:{}};ctx.activeSearch=state;
(async()=>{
 await ctx.loadWatchStatusSnapshot(state);
 assert.equal(ctx.watchClassification({id:a},state),'watched');
 assert.equal(ctx.watchClassification({id:b},state),'unwatched');
 assert.equal(ctx.watchClassification({id:c},state),'unknown');
 assert.equal(state.watchLoaded.size,3);assert.equal(state.watchError,undefined);
 assert.deepEqual(requests,['/local-watch?includeNative=true&summaryOnly=true&ids='+encodeURIComponent([a,b,c].join(','))]);
 await ctx.loadWatchStatusSnapshot(state);assert.equal(requests.length,1,'no duplicate calls on the same snapshot');
 assert(!source.slice(0,source.indexOf('  function installShortcutEditor(')).includes('localStorage.setItem('));assert(!source.slice(source.indexOf('  function discoverySection('),source.indexOf('  // 0.4.249: independent media-library directory.')).includes('localStorage.setItem('));assert(source.includes('.slice(0,18);'));
 assert(css.includes('max-height:min(55dvh,540px)'));assert(css.includes('overflow-wrap:anywhere!important'));
 console.log('PASS 076/179: offline MAL cache fallback through authenticated merged history, no stale/unknown guesses');
})().catch(e=>{console.error(e);process.exitCode=1});
