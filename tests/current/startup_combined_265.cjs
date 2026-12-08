'use strict';
const {test}=require('node:test');const assert=require('node:assert/strict');
const fs=require('node:fs'),vm=require('node:vm');
const js=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const extract=(a,b)=>{const i=js.indexOf(a),j=js.indexOf(b,i+a.length);assert.ok(i>=0&&j>i);return js.slice(i,j);};
const A='a'.repeat(32),B='b'.repeat(32),date='2026-12-01T10:00:00Z';
const payload={items:[{id:A,genres:['Fantasy']}],genres:{anime:['Fantasy'],media:[]},languageRevision:'1',watchlist:{[B]:date}};
const plain=x=>JSON.parse(JSON.stringify(x));
function setup(stored=null){
 let token='a',scope='server-a:user-a',now=100000,tick=0;
 const calls=[],writes=[],pending=[],timers=new Map();
 const c={owner:token,epoch:1,currentToken:()=>token,registryIdentity:()=>scope,validId:x=>/^[a-f0-9]{32}$/.test(x),compactId:x=>x,
  isCurrent:s=>s===c.epoch&&token===c.owner,Date:class extends Date{static now(){return now;}},catalogFullKey:key=>scope+':'+key,
  catalogCache:new Map(),catalogRequests:new Map(),catalogFetchedAt:new Map(),languageIndexRevision:'1',SEARCH_CATALOG_FRESH_MS:86400000,
  setLanguageIndexRevision:()=>{},readCatalogSnapshot:async()=>stored,writeCatalogSnapshot:async(k,data)=>writes.push(plain(data)),
  window:{setTimeout:fn=>{timers.set(++tick,fn);return tick;},clearTimeout:id=>timers.delete(id)},
  request:path=>{calls.push(path);return new Promise((resolve,reject)=>pending.push({resolve,reject}));}};
 vm.createContext(c);vm.runInContext(extract('  let watchlistCache=null','  async function changeWatchlist')+extract('  function normalizeCatalogResponse(data){','  async function warmCatalogSnapshot')+`\nthis.start=()=>beginStartupWatchlist(epoch);this.finish=finishStartupWatchlist;this.invalidate=()=>{watchlistCache=null};this.read=loadWatchlist;`,c);
 return {c,calls,writes,pending,timers,change(){token='b';scope='server-a:user-b';c.owner=token;c.epoch++;},advance(){for(const fn of [...timers.values()])fn();}};
}
const flush=()=>new Promise(r=>setImmediate(r));
test('cold catalog and private list share one heavy request; ready probe does no mapping',async()=>{
 const h=setup();h.c.start();const list=h.c.read(),catalog=h.c.getRecommendationCatalog();await flush();
 assert.deepEqual(h.calls,['/catalog?light=true&includeWatchlist=true','/home/watchlist/ready']);assert.equal(h.timers.size,1);
 h.pending[0].resolve(payload);assert.deepEqual(plain(await list),[B]);assert.equal((await catalog).items[0].id,A);
 assert.equal(h.writes.length,1);assert.equal('watchlist' in h.writes[0],false);assert.equal('watchlist' in await catalog,false);assert.equal(h.timers.size,0);
});
test('fresh IndexedDB catalog uses independent list, no network catalog',async()=>{
 const h=setup({savedAt:99999,data:{items:[],genres:{},languageRevision:'1'}});h.c.start();const list=h.c.read(),catalog=h.c.getRecommendationCatalog();await flush();
 assert.deepEqual(h.calls,['/home/watchlist']);h.pending[0].resolve({[A]:date});assert.deepEqual(plain(await list),[A]);await catalog;assert.equal(h.writes.length,0);
});
test('stale IndexedDB catalog uses fresh combined request',async()=>{
 const h=setup({savedAt:-90000000,data:{items:[],genres:{},languageRevision:'1'}});h.c.start();const list=h.c.read(),catalog=h.c.getRecommendationCatalog();await flush();assert.deepEqual(h.calls,['/catalog?light=true&includeWatchlist=true','/home/watchlist/ready']);h.pending[0].resolve(payload);await catalog;assert.deepEqual(plain(await list),[B]);
});
test('no selected rails and slow preflight both release ordinary list',async()=>{
 for(const mode of ['none','timeout']){const h=setup(),job=h.c.start(),list=h.c.read();if(mode==='none')h.c.finish(job);else h.advance();await flush();assert.deepEqual(h.calls,['/home/watchlist']);h.pending[0].resolve({});assert.deepEqual(plain(await list),[]);}
});
test('old API / failed combined watchlist falls back without dropping proposals',async()=>{
 const h=setup();h.c.start();const list=h.c.read(),cat=h.c.getRecommendationCatalog();await flush();h.pending[0].resolve({...payload,watchlist:null});await cat;await flush();assert.deepEqual(h.calls,['/catalog?light=true&includeWatchlist=true','/home/watchlist/ready','/home/watchlist']);h.pending[2].resolve({[A]:date});assert.deepEqual(plain(await list),[A]);
});
test('failed catalog still releases the independent list',async()=>{
 const h=setup();h.c.start();const list=h.c.read(),cat=h.c.getRecommendationCatalog(),fail=assert.rejects(cat,/offline/);await flush();h.pending[0].reject(Error('offline'));await fail;await flush();assert.deepEqual(h.calls,['/catalog?light=true&includeWatchlist=true','/home/watchlist/ready','/home/watchlist']);h.pending[2].resolve({[A]:date});assert.deepEqual(plain(await list),[A]);
});
test('profile switch rejects both old results and writes no old snapshot',async()=>{
 const h=setup();h.c.start();const list=h.c.read(),cat=h.c.getRecommendationCatalog(),checks=Promise.all([assert.rejects(list,/Zmieniono/),assert.rejects(cat,/Zmieniono/)]);await flush();h.change();h.pending[0].resolve(payload);await checks;assert.equal(h.writes.length,0);assert.equal(h.calls.length,2);
});
test('manual invalidation during combined read ignores stale list; new read goes directly',async()=>{
 const h=setup();h.c.start();const list=h.c.read(),cat=h.c.getRecommendationCatalog(),old=assert.rejects(list,/Zmieniono/);await flush();h.c.invalidate();const newer=h.c.read(true);await flush();assert.deepEqual(h.calls,['/catalog?light=true&includeWatchlist=true','/home/watchlist/ready','/home/watchlist']);h.pending[2].resolve({[A]:date});assert.deepEqual(plain(await newer),[A]);h.pending[0].resolve(payload);await cat;await old;assert.deepEqual(plain(await h.c.read()),[A]);
});

test('hung combined response releases list; late catalog cannot overwrite the fallback list',async()=>{
 const h=setup();h.c.start();const list=h.c.read(),cat=h.c.getRecommendationCatalog();await flush();h.advance();await flush();
 assert.deepEqual(h.calls,['/catalog?light=true&includeWatchlist=true','/home/watchlist/ready','/home/watchlist']);h.pending[2].resolve({[A]:date});assert.deepEqual(plain(await list),[A]);
 h.pending[0].resolve(payload);await cat;assert.deepEqual(plain(await h.c.read()),[A]);
});

test('warm server returns watchlist before a slow catalogue; newer result updates same cache',async()=>{
 const h=setup();h.c.start();const list=h.c.read(),cat=h.c.getRecommendationCatalog();await flush();
 h.pending[1].resolve({ready:true,items:{[A]:date}});
 assert.deepEqual(plain(await list),[A]);assert.equal(h.timers.size,0);
 h.pending[0].resolve(payload);await cat;await flush();assert.deepEqual(plain(await h.c.read()),[B]);
 assert.equal(h.calls.length,2);assert.equal('watchlist' in h.writes[0],false);
});
test('warm result followed by a manual edit is not overwritten by late combined data',async()=>{
 const h=setup();h.c.start();const list=h.c.read(),cat=h.c.getRecommendationCatalog();await flush();
 h.pending[1].resolve({ready:true,items:{[A]:date}});await list;
 h.c.invalidate();const newer=h.c.read(true);await flush();h.pending[2].resolve({});await newer;
 h.pending[0].resolve(payload);await cat;await flush();assert.deepEqual(plain(await h.c.read()),[]);
});
test('old-profile ready result cannot release a new profile list',async()=>{
 const h=setup();h.c.start();const list=h.c.read(),cat=h.c.getRecommendationCatalog();
 const checks=Promise.all([assert.rejects(list,/Zmieniono/),assert.rejects(cat,/Zmieniono/)]);await flush();
 h.change();h.pending[1].resolve({ready:true,items:{[A]:date}});h.pending[0].resolve(payload);await checks;
 assert.equal(h.writes.length,0);
});
test('cold probe or unsupported probe cannot start duplicate import',async()=>{
 for(const unsupported of [false,true]){
  const h=setup();h.c.start();const list=h.c.read(),cat=h.c.getRecommendationCatalog();await flush();
  if(unsupported)h.pending[1].reject(Error('HTTP 404'));else h.pending[1].resolve({ready:false});await flush();
  assert.equal(h.calls.length,2);h.pending[0].resolve(payload);await cat;assert.deepEqual(plain(await list),[B]);
 }
});
