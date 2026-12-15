'use strict';
// A full native Jellyfin page, including its injected plugin assets. Login
// credentials are only the temporary CI account. Never log the storage state.
const assert=require('node:assert/strict'),{chromium}=require('playwright');
module.exports=async({origin,username,password,server,admin})=>{
 const browser=await chromium.launch({headless:true});
 const mobile={viewport:{width:390,height:844},deviceScaleFactor:1,isMobile:true,hasTouch:true};
 try{
  const loginContext=await browser.newContext(mobile),login=await loginContext.newPage();
  await login.goto(origin+'/web/index.html',{waitUntil:'domcontentloaded'});
  const user=login.locator('input[autocomplete="username"]:visible,input[name="username"]:visible,input[type="text"]:visible').first();
  const pass=login.locator('input[type="password"]:visible').first();
  // Jellyfin can initially display the public account tiles instead of a form.
  if(!await pass.isVisible()){
   const manual=login.getByText(/manual login|sign in manually/i).first(),account=login.getByText(username,{exact:true}).first();
   await Promise.race([pass.waitFor({state:'visible',timeout:30000}),manual.waitFor({state:'visible',timeout:30000}),account.waitFor({state:'visible',timeout:30000})]).catch(()=>{});
   if(!await pass.isVisible()){
    if(await manual.isVisible())await manual.click();
    else if(await account.isVisible())await account.click();
   }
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
  async function measure(disableEarly=false){
   const context=await browser.newContext({...mobile,storageState:session});
   try{
    // Both arms install the same routing rule, so disabling the browser's
    // HTTP cache does not favor either arm. Only the optional bounded request
    // receives a 409 in the control arm; all other responses are real.
    let rejected=0;
    await context.route('**/MisioFlix/api/home/recommendation-cards?**',route=>{
      const url=new URL(route.request().url());
      if(disableEarly&&url.searchParams.has('carouselKey')){
        rejected++;return route.fulfill({status:409,headers:{'cache-control':'private, no-store'},body:''});
      }
      return route.continue();
    });
    const page=await context.newPage(),cdp=await context.newCDPSession(page);
    await cdp.send('Emulation.setCPUThrottlingRate',{rate:4});
    await cdp.send('Network.enable');
    await cdp.send('Network.emulateNetworkConditions',{offline:false,latency:40,downloadThroughput:625000,uploadThroughput:125000,connectionType:'cellular4g'});
    let fast=0,sync=0,images=0;
    page.on('request',r=>{const u=new URL(r.url());if(u.pathname.endsWith('/catalog/united/sync'))sync++;if(u.searchParams.has('carouselKey'))fast++;if(u.pathname.includes('/Images/Primary'))images++;});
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
      return {...window.__mfFullHome,visibleCards:document.querySelectorAll('#mf-home-recommendations .mf-home-card').length,requests};
    });
    assert.ok(result.tile>0&&result.poster>=result.tile&&result.full>0&&result.visibleCards>0);
    assert.ok(sync>0&&images>0,'missing native requests');
    assert.ok(result.mount>0&&result.tile>=result.mount,'missing full home mount metric');
    return {...result,fastRequests:fast,rejected,syncRequests:sync,imageRequests:images};
   }finally{await context.close();}
  }
  const current=await measure(),control=await measure(true);
  assert.equal(control.rejected,control.fastRequests,'control must not accept an early page');
  console.log('MF_CLEAN_FULL_HOME '+JSON.stringify({current,control,cpuThrottle:4,width:390,height:844,latencySeconds:0.04,downloadMbps:5,fixtureRows:24,physicalPhone:false,controlDefinition:'same current build; early proposal requests return 409'}));
 }finally{await browser.close();}
};
