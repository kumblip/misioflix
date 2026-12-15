'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm'),path=require('node:path');
const src=path.resolve(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web');
let code=fs.readFileSync(path.join(src,'mal.js'),'utf8').replace('  function tick(){',`  window.testResume={owner:id=>{currentUser=id;},refresh:refreshMalResume,route:malResumeNavigation,change:invalidateMalResume,has:malHasActiveResume};\n  function tick(){`);
const user='1'.repeat(32),item='2'.repeat(32);let currentToken='t1',calls=0,held=null,payload={items:[{catalog_id:item,position_ticks:12}]},hold=false;
const win={location:{hash:'#/home'},ApiClient:{getCurrentUserId:()=>user,accessToken:()=>currentToken},addEventListener(){},dispatchEvent(){},setTimeout:()=>1,clearTimeout(){}};
const doc={readyState:'loading',addEventListener(){},querySelector:()=>({}),querySelectorAll:()=>[]};
const fetch=async()=>{calls++;const result=payload;if(hold){hold=false;await new Promise(r=>held=r);}return {ok:true,json:async()=>result};};
vm.runInNewContext(code,{window:win,document:doc,location:win.location,fetch,URLSearchParams,localStorage:{getItem:()=>null,setItem(){}},MisioFlixCatalogRules:require(path.join(src,'catalog-rules.js')),Event:class{},console});
(async()=>{
 const t=win.testResume;t.owner(user);await t.refresh();assert.equal(calls,1);assert(t.has(item));
 for(let i=0;i<34;i++){win.location.hash='#/home?mfLibrary='+i;t.route();await t.refresh();}
 assert.equal(calls,1,'ordinary filter/library navigation must not refetch within TTL');
 win.location.hash='#/video';t.route();win.location.hash='#/home';t.route();payload={items:[]};await t.refresh();assert.equal(calls,2);assert(!t.has(item));
 // Invalidation while a response is pending: old response cannot repaint frames.
 payload={items:[{catalog_id:item,position_ticks:12}]};hold=true;t.change();const first=t.refresh();await Promise.resolve();t.change();payload={items:[]};held();await first;assert(!t.has(item));await t.refresh();assert.equal(calls,4);assert(!t.has(item));
 // New credentials for the same user must not reuse old state.
 currentToken='t2';payload={items:[{catalog_id:item,position_ticks:22}]};await t.refresh();assert.equal(calls,5);assert(t.has(item));
 assert.equal(win.MisioFlixResumeReadStats().discarded,1);console.log('PASS 34 navigation changes / one read; playback exit, invalidation and credential rotation');
})().catch(e=>{console.error(e);process.exitCode=1;});
