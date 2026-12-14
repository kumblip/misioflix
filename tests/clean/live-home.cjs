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
  async function measure(){
   const context=await browser.newContext({...mobile,storageState:session});
   try{
    const page=await context.newPage(),cdp=await context.newCDPSession(page);
    await cdp.send('Emulation.setCPUThrottlingRate',{rate:4});
    await cdp.send('Network.enable');
    await cdp.send('Network.emulateNetworkConditions',{offline:false,latency:40,downloadThroughput:625000,uploadThroughput:125000,connectionType:'cellular4g'});
    let fast=0,sync=0,images=0;
    page.on('request',r=>{const u=new URL(r.url());if(u.pathname.endsWith('/catalog/united/sync'))sync++;if(u.searchParams.has('carouselKey'))fast++;if(u.pathname.includes('/Images/Primary'))images++;});
    await page.addInitScript(()=>{
     const metrics=window.__mfFullHome={tile:null,poster:null,full:null,initialCards:null};
     function watch(){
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
    await page.locator('#mf-home-recommendations .mf-home-card').first().scrollIntoViewIfNeeded();
    await page.waitForFunction(()=>window.__mfFullHome?.poster!==null&&window.__mfFullHome?.full!==null,{},{timeout:120000});
    const result=await page.evaluate(()=>({...window.__mfFullHome,visibleCards:document.querySelectorAll('#mf-home-recommendations .mf-home-card').length}));
    assert.ok(result.tile>0&&result.poster>=result.tile&&result.full>0&&result.visibleCards>0);
    assert.ok(sync>0&&images>0,'missing native requests');
    return {...result,fastRequests:fast,syncRequests:sync,imageRequests:images};
   }finally{await context.close();}
  }
  const current=await measure();
  console.log('MF_CLEAN_FULL_HOME '+JSON.stringify({current,cpuThrottle:4,width:390,height:844,latencySeconds:0.04,downloadMbps:5,fixtureRows:24,physicalPhone:false}));
 }finally{await browser.close();}
};
