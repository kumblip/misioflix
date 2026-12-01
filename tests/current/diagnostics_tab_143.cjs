const {test}=require('node:test');
const assert=require('node:assert/strict');
const vm=require('node:vm'), fs=require('node:fs');
const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/diagnostics.js'),'utf8');
const homeSource=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
function tab(storage=new Map(),auth={user:'a',server:'s',token:'secret'},startTime=1000){
 let now=startTime, elapsed=0;const listeners={};
 const c={ApiClient:{getCurrentUserId:()=>auth.user,serverId:()=>auth.server,accessToken:()=>auth.token},performance:{now:()=>elapsed},Date:class extends Date{static now(){return now;}},sessionStorage:{getItem:k=>storage.get(k)||null,setItem:(k,v)=>storage.set(k,v),removeItem:k=>storage.delete(k)},addEventListener:(name,fn)=>listeners[name]=fn};
 c.window=c;vm.createContext(c);vm.runInContext(source,c);
 return {c,d:c.MisioFlixDiagnosticSession,storage,auth,advance:ms=>{now+=ms;elapsed+=ms;},hide:()=>listeners.pagehide(),hash:()=>listeners.hashchange()};
}
test('same-tab reload keeps actual duration, counters and Home visit marker',()=>{
 const a=tab();a.d.setEnabled(true);a.d.homeMounted('0.4.143.0');const end=a.d.start('filterChange');a.advance(42);end();a.d.cacheResult(true);a.d.cacheResult(false);a.hide();
 const b=tab(a.storage,a.auth,1042);const report=b.d.snapshot();assert.equal(report.enabled,true);assert.equal(report.metrics[0].meanMs,42);assert.equal(report.cache.hits,1);assert.equal(report.cache.misses,1);assert.equal(report.runtime.homeVisits,1);assert.equal(report.runtime.documentLoads,2);assert.equal(report.runtime.measuredHomeVersion,'0.4.143.0');assert.ok(!JSON.stringify([...a.storage]).includes('secret'));
});
test('different user or server, expiry, off and reset invalidate aggregates',()=>{
 for(const auth of [{user:'b',server:'s',token:'secret'},{user:'a',server:'q',token:'secret'}]){const a=tab();a.d.setEnabled(true);assert.equal(tab(a.storage,auth).d.isEnabled(),false);assert.equal(a.storage.size,0);}
 const a=tab();a.d.setEnabled(true);assert.equal(tab(a.storage,a.auth,3601001).d.isEnabled(),false);
 const b=tab();b.d.setEnabled(true);b.d.cacheResult(true);b.d.reset();assert.equal(tab(b.storage,b.auth).d.snapshot().cache.hits,0);b.d.setEnabled(false);assert.equal(tab(b.storage,b.auth).d.isEnabled(),false);
});
test('same document token change discards old timings',()=>{const a=tab();a.d.setEnabled(true);const end=a.d.start('catalog');a.auth.token='new';a.hash();end();assert.equal(a.d.isEnabled(),false);assert.equal(a.storage.size,0);});
test('unavailable storage does not prevent local instrumentation',()=>{const a=tab();Object.defineProperty(a.c,'sessionStorage',{get(){throw Error('denied')}});a.d.setEnabled(true);const end=a.d.start('filterChange');a.advance(5);end();assert.equal(a.d.snapshot().metrics[0].meanMs,5);assert.equal(a.d.snapshot().runtime.storageAvailable,false);});
test('Home asset sets version and actual mount calls diagnostics',()=>{assert.match(homeSource,/window\.__MISIOFLIX_DIAGNOSTICS_HOME_VERSION__ = '0\.4\.143\.0'/);assert.match(homeSource,/window\.MisioFlixDiagnosticSession\?\.homeMounted\?\.\('0\.4\.143\.0'\);\s*mount\(host\)/);});
test('restored rolling sample remains bounded and correctly overwrites oldest',()=>{const a=tab();a.d.setEnabled(true);for(let i=1;i<=300;i++){const end=a.d.start('catalog');a.advance(i);end();}const b=tab(a.storage,a.auth,50000);const end=b.d.start('catalog');b.advance(301);end();const m=b.d.snapshot().metrics[0];assert.equal(m.sampleCount,256);assert.equal(m.totalCount,301);assert.equal(m.meanMs,(46+301)/2);});
