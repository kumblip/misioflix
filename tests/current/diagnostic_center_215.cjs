'use strict';
const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict');
const src=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/configPage.html','utf8');
const script=src.slice(src.indexOf('  const healthPanel='),src.indexOf('  // Independent status.'));
let token='admin',requests=[],exportedBlobs=[],downloads=[];
function node(){return {textContent:'',disabled:false,children:[],dataset:{},style:{},events:{},appendChild(n){this.children.push(n)},replaceChildren(){this.children=[]},addEventListener(k,f){this.events[k]=f},click(){downloads.push(this.download)},showModal(){this.open=true},close(){this.open=false;this.events.close?.()},remove(){this.removed=true}}}
const status=node(),results=node(),nfo=node(),buttons=['state','scan','export','problems'].map(action=>Object.assign(node(),{dataset:{mfHealth:action}}));
const panel={querySelector:id=>({'#mf-health-status':status,'#mf-health-results':results,'#mf-health-nfo':nfo})[id],querySelectorAll:()=>buttons};
const ctx={view:{querySelector:()=>panel},window:{},ApiClient:{accessToken:()=>token,getUrl:p=>'/jf/'+p},document:{createElement:node,body:node()},AbortController,Blob,URL:{createObjectURL:blob=>{exportedBlobs.push(blob);return 'blob:fixture'},revokeObjectURL(){}},setTimeout:()=>1,clearTimeout(){},fetch:(url,opts)=>new Promise(resolve=>requests.push({url,opts,resolve}))};
vm.createContext(ctx);vm.runInContext(script,ctx);
const click=key=>buttons.find(b=>b.dataset.mfHealth===key).events.click();
const reply=(i,data,status=200)=>requests[i].resolve({ok:status===200,status,json:async()=>data});
const state={version:'0.4.215.0',enabled:true,checks:{mal:{ok:true,data:{connected:false}},storage:{ok:true,data:{historyRoots:5,watchlistEntries:7}},languageIndex:{ok:false,error:'IOException'}},performance:{enabled:false},nfo:{running:false}};
(async()=>{
 await click('export');assert.match(status.textContent,/Najpierw/);assert.equal(requests.length,0);
 const a=click('state');assert.equal(requests[0].url,'/jf/MisioFlix/api/diagnostics/state');assert.match(requests[0].opts.headers.Authorization,/Token="admin"/);assert.ok(buttons.every(x=>x.disabled));reply(0,state);await a;
 assert.equal(results.children.length,8);assert.equal(results.children[2].children[1].textContent,'Nie połączono');assert.equal(results.children[5].children[1].textContent,'IOException');assert.ok(buttons.every(x=>!x.disabled));
 const b=click('scan');assert.match(requests[1].url,/nfo-collections\/scan$/);reply(1,{scanned:4,invalid:1,missing:2,missingProblems:[{id:'12345678-1234-1234-1234-123456789abc',name:'Missing title',path:'/media/missing'}],problems:[{name:'<script>test</script>',path:'/media/x.nfo',error:'XmlException',message:'bad XML',line:7,column:39}]});await b;
 assert.match(nfo.children[0].children[1].textContent,/błędne 1/);assert.equal(nfo.children[1].children[0].children[0].textContent,'<script>test</script>');assert.match(nfo.children[1].children[1].children[1].textContent,/linia 7, kolumna 39/);
 await click('problems');assert.equal(requests.length,2);const dialog=ctx.document.body.children[0];assert.ok(dialog.open);assert.ok(dialog.children.some(x=>x.textContent==='Brak NFO (2)'));const card=dialog.children.find(x=>x.children.some(y=>y.textContent==='Missing title'));assert.equal(card.children.find(x=>x.href).href,'#/details?id=12345678123412341234123456789abc');dialog.close();assert.ok(dialog.removed);
 await click('export');assert.equal(downloads[0],'MisioFlix-centrum-diagnostyczne.json');let report=JSON.parse(await exportedBlobs[0].text());assert.equal(report.state.version,'0.4.215.0');assert.equal(report.nfo.invalid,1);assert.ok(!JSON.stringify(report).includes('Token='));
 const c=click('scan');reply(2,{},403);await c;assert.match(status.textContent,/HTTP 403/);assert.equal(nfo.children.length,0);
 const d=click('state');token='different-admin';reply(3,state);await d;assert.equal(results.children.length,0);assert.equal(nfo.children.length,0);assert.match(status.textContent,/Zmieniono sesję/);
 await click('export');assert.equal(exportedBlobs.length,1);
 console.log('PASS 215: on-demand state and NFO, real admin URL/auth, error handling, line/column, JSON export and account changes');
})().catch(e=>{console.error(e);process.exitCode=1});
