'use strict';
// A full native Jellyfin page, including its injected plugin assets. Login
// credentials are only the temporary CI account. Never log the storage state.
const assert=require('node:assert/strict'),{chromium}=require('playwright');
module.exports=async({origin,username,password,server,admin,variant='clean',upgrade=null})=>{
 const browser=await chromium.launch({headless:true});
 const mobile={viewport:{width:390,height:844},deviceScaleFactor:1,isMobile:true,hasTouch:true};
 try{
  const loginContext=await browser.newContext(mobile),login=await loginContext.newPage();
  await login.goto(origin+'/web/index.html',{waitUntil:'domcontentloaded'});
  const user=login.locator('input[autocomplete="username"]:visible,input[name="username"]:visible,input[type="text"]:visible').first();
  const pass=login.locator('input[type="password"]:visible').first();
  // Jellyfin can initially display the public account tiles instead of a form.
  // With multiple accounts the native tile list can be replaced while
  // loading. Re-query visible controls instead of clicking a stale tile.
  const manual=login.getByText(/manual login|sign in manually/i).filter({visible:true}).first();
  const account=login.getByText(username,{exact:true}).filter({visible:true}).first();
  for(let attempt=0;attempt<8&&!await pass.isVisible();attempt++){
   await Promise.race([pass.waitFor({state:'visible',timeout:5000}),manual.waitFor({state:'visible',timeout:5000}),account.waitFor({state:'visible',timeout:5000})]).catch(()=>{});
   if(await pass.isVisible())break;
   const target=await account.isVisible()?account:await manual.isVisible()?manual:null;
   if(target){try{await target.click({timeout:3000});}catch(error){if(!await pass.isVisible()&&attempt===7)throw error;}}
   await pass.waitFor({state:'visible',timeout:3000}).catch(()=>{});
  }
  await pass.waitFor({state:'visible',timeout:30000});
  if(await user.isVisible())await user.fill(username);
  await pass.fill(password);
  const submit=login.getByRole('button',{name:/sign in|log in|login/i}).first();
  if(await submit.isVisible())await submit.click();else await pass.press('Enter');
  await login.waitForFunction(()=>{try{const a=window.ApiClient||window.ConnectionManager?.getApiClient?.();return !!a?.getCurrentUserId?.()&&!!(typeof a.accessToken==='function'?a.accessToken():a.accessToken);}catch{return false;}},{},{timeout:60000});
  await login.locator('#mf-home-0412').waitFor({state:'attached',timeout:60000});
  const session=await loginContext.storageState();
  await loginContext.close();
  // storageState contains cookies/localStorage, not IndexedDB. A fresh
  // context is a new cold browser cache, but the server catalogue exists.
  async function measurePage(context,warm=false,assetVersion=null){
   const page=await context.newPage();
   try{
    const cdp=await context.newCDPSession(page);
    await cdp.send('Emulation.setCPUThrottlingRate',{rate:4});
    await cdp.send('Network.enable');
    await cdp.send('Network.emulateNetworkConditions',{offline:false,latency:40,downloadThroughput:625000,uploadThroughput:125000,connectionType:'cellular4g'});
    let fast=0,sync=0,images=0,firstRevisionHint=null;
    page.on('request',r=>{const u=new URL(r.url());if(u.pathname.endsWith('/catalog/united/sync')){sync++;if(sync===1)firstRevisionHint=typeof r.postDataJSON()?.revision==='string';}if(u.searchParams.has('carouselKey'))fast++;if(u.pathname.includes('/Images/Primary'))images++;});
    await page.addInitScript(()=>{
     const metrics=window.__mfFullHome={api:null,mount:null,tile:null,poster:null,full:null,initialCards:null};
     // Record only timing markers, never database keys, credentials or payloads.
     const phases=metrics.startupPhases={};
     const mark=name=>{if(phases[name]===undefined)phases[name]=performance.now()/1000;};
     const originalOpen=IDBFactory.prototype.open;
     IDBFactory.prototype.open=function(name,...args){
      const request=originalOpen.call(this,name,...args);
      if(name==='mf-united-database-v1'){
       mark('idbOpen');request.addEventListener('success',()=>mark('idbOpenDone'),{once:true});
      }
      return request;
     };
     const originalTransaction=IDBDatabase.prototype.transaction;
     IDBDatabase.prototype.transaction=function(names,mode,...args){
      const tx=originalTransaction.call(this,names,mode,...args);
      if(this.name==='mf-united-database-v1'&&(!mode||mode==='readonly')&&phases.revisionTransaction===undefined){
       mark('revisionTransaction');phases.revisionStores=Array.from(tx.objectStoreNames).length;
       if(phases.revisionTransactionDone===undefined)tx.addEventListener('complete',()=>mark('revisionTransactionDone'),{once:true});
      }
      return tx;
     };
     const originalFetch=window.fetch;
     window.fetch=function(input,...args){
      const url=typeof input==='string'?input:input?.url;
      if(url&&url.split('?')[0].endsWith('/catalog/united/sync'))mark('syncFetch');
      return originalFetch.call(this,input,...args);
     };
     function watch(){
      const now=performance.now()/1000;
      if(metrics.api===null){try{const a=window.ApiClient||window.ConnectionManager?.getApiClient?.();if(a?.getCurrentUserId?.()&&(typeof a.accessToken==='function'?a.accessToken():a.accessToken))metrics.api=now;}catch{}}
      if(metrics.mount===null&&document.querySelector('#mf-home-0412'))metrics.mount=now;
      const area=document.querySelector('#mf-home-recommendations');
      if(area&&!area.hidden){
       const first=Array.from(area.querySelectorAll('.mf-home-card')).find(x=>x.getBoundingClientRect().width>0);
       if(first&&metrics.tile===null){metrics.tile=performance.now()/1000;metrics.initialCards=area.querySelectorAll('.mf-home-card').length;}
       const poster=first?.querySelector('img.mf-home-cover');
       if(metrics.poster===null&&poster?.complete&&poster.naturalWidth>0)metrics.poster=performance.now()/1000;
       if(metrics.full===null&&area.querySelector('.mf-home-genre-heading-link')&&first)metrics.full=performance.now()/1000;
      }
      if(metrics.poster===null||metrics.full===null)requestAnimationFrame(watch);
     }
     requestAnimationFrame(watch);
    });
    const response=await page.goto(origin+'/web/index.html#/home',{waitUntil:'domcontentloaded',timeout:60000});
    assert.ok(response?.ok());const html=await response.text();assert.ok(html.includes('data-misioflix="home"'),'native HTML lacks plugin injection');
    if(upgrade)assert.ok(html.includes('home.js?v='+(assetVersion|| (warm?upgrade.after:upgrade.before))),'wrong injected asset version');
    await page.locator('#mf-home-recommendations .mf-home-card').first().waitFor({state:'visible',timeout:120000});
    // Native resume/hero can push proposals below the initial viewport.
    // The test measures actual first rail at its visible scroll position.
    // The early tile can be replaced while Playwright waits for a stable
    // element handle. Scroll the currently connected tile synchronously,
    // re-querying on every attempt instead of retaining a detached handle.
    await page.waitForFunction(()=>{
      const card=document.querySelector('#mf-home-recommendations .mf-home-card');
      if(!card?.isConnected||!card.getBoundingClientRect().width)return false;
      card.scrollIntoView({block:'nearest',inline:'nearest'});return true;
    },{},{timeout:30000});
    await page.waitForFunction(()=>window.__mfFullHome?.poster!==null&&window.__mfFullHome?.full!==null,{},{timeout:120000});
    const result=await page.evaluate(()=>{
      const requests=performance.getEntriesByType('resource').flatMap(entry=>{
        const url=new URL(entry.name),path=url.pathname;
        const key=path.endsWith('/catalog/united/sync')?'sync':path.endsWith('/home/preferences')?'preferences':path.endsWith('/home/libraries')?'libraries':url.searchParams.has('carouselKey')?'earlyPage':null;
        return key?[{key,start:entry.startTime/1000,fetch:entry.fetchStart/1000,sent:entry.requestStart/1000,headers:entry.responseStart/1000,end:entry.responseEnd/1000,duration:entry.duration/1000}]:[];
      });
      const startup=window.MisioFlixStartup?.snapshot?.()?.timing||null;
      return {...window.__mfFullHome,visibleCards:document.querySelectorAll('#mf-home-recommendations .mf-home-card').length,requests,...(startup?{startupEvidence:{marks:startup.marks,spans:startup.spans,resourceCount:startup.resourceCount,resources:startup.resources.filter(x=>x.kind==='mf:catalog/united/sync'),droppedSpans:startup.droppedSpans}}:{})};
    });
    assert.ok(result.tile>0&&result.poster>=result.tile&&result.full>0&&result.visibleCards>0);
    assert.ok(sync>0&&images>0,'missing native requests');
    assert.ok(result.mount>0&&result.tile>=result.mount,'missing full home mount metric');
    if(variant==='clean'||upgrade&&warm&&assetVersion!==upgrade.before){assert.equal(fast,0,'speculative proposal request during Home');
     const evidence=result.startupEvidence;assert.ok(evidence,'missing production startup diagnostics');if(evidence){for(const k of ['home-mounted','catalog-authorized','preferences-ready','libraries-ready','proposal-first-card','proposal-first-poster-ready'])assert.ok(Number.isFinite(evidence.marks[k]),'missing startup mark '+k);
      for(const op of ['idb.open','united.transport','united.wireDecode','united.publish','home.projection','home.rail'])assert.ok(evidence.spans.some(x=>x.operation===op),'missing startup span '+op);
      if(warm)assert.ok(evidence.spans.some(x=>x.operation==='idb.snapshot'),'missing startup snapshot read');
     }
    }
    assert.equal(firstRevisionHint,warm,'unexpected first revision hint');
    const measured={...result,apiToTile:result.tile-result.api,apiToPoster:result.poster-result.api,fastRequests:fast,syncRequests:sync,imageRequests:images,firstRevisionHint};
    // Outside timed interval: confirm durable persistence before the second document.
    if(!warm||upgrade)assert.equal(await page.evaluate(()=>window.MisioFlixSyncUnitedNow()),true);
    return measured;
   }finally{await page.close();}
  }
  if(upgrade){
   const context=await browser.newContext({...mobile,storageState:session});
   try{
    const before=await measurePage(context);await upgrade.install();const after=await measurePage(context,true);
    console.log('MF_CLEAN_UPGRADE_BROWSER '+JSON.stringify({before:upgrade.before,after:upgrade.after,oldIndexedDBReused:after.firstRevisionHint,newAssets:true,oldPoster:before.poster,newPoster:after.poster}));
    if(upgrade.rollback){await upgrade.rollback();const back=await measurePage(context,true,upgrade.before);console.log('MF_CLEAN_ROLLBACK_BROWSER '+JSON.stringify({from:upgrade.after,to:upgrade.before,indexedDBReused:back.firstRevisionHint,referenceAssets:true,poster:back.poster}));}
   }finally{await context.close();}
   return;
  }
  const samples=[],warmSamples=[];
  for(let i=0;i<3;i++){
   const context=await browser.newContext({...mobile,storageState:session});
   try{samples.push(await measurePage(context));warmSamples.push(await measurePage(context,true));}finally{await context.close();}
  }
  const mediansOf=rows=>Object.fromEntries(['api','mount','tile','poster','full','apiToTile','apiToPoster','imageRequests','syncRequests'].map(key=>[key,rows.map(x=>x[key]).sort((a,b)=>a-b)[1]]));
  console.log('MF_CLEAN_FULL_HOME '+JSON.stringify({variant,current:samples[1],samples,medians:mediansOf(samples),warmSamples,warmMedians:mediansOf(warmSamples),cpuThrottle:4,width:390,height:844,latencySeconds:0.04,downloadMbps:5,fixtureRows:24,physicalPhone:false,controlDefinition:'three paired cold and warm document loads; warm uses the same browser context with verified persisted catalogue'}));
 }finally{await browser.close();}
};
