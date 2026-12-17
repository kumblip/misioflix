'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/configPage.html'),'utf8');
const code=source.split('const memoryMaintenance=',2)[1].split('  const compatibility=',1)[0];
const stub=()=>({disabled:false,checked:false,textContent:'',handlers:{},addEventListener(n,f){this.handlers[n]=f;}});
const nodes=Object.fromEntries(['auto','request','now','refresh','status'].map(k=>['#mf-memory-'+k,stub()]));
const panel={...stub(),open:false,querySelector(k){return nodes[k];}};
const requests=[];
const ctx={view:{querySelector:()=>panel},ApiClient:{accessToken:()=>'token',getUrl:p=>'/'+p},
 fetch:(url,opts)=>new Promise(resolve=>requests.push({url,opts,reply:data=>resolve({ok:true,json:async()=>data})}))};
vm.runInNewContext('const memoryMaintenance='+code,ctx);
const drain=()=>new Promise(r=>setImmediate(r));
(async()=>{
 const n=nodes['#mf-memory-now'],s=nodes['#mf-memory-status'];
 n.handlers.click();
 assert.equal(requests.length,1);assert.equal(requests[0].url,'/MisioFlix/api/diagnostics/memory-maintenance?immediate=true');
 assert.equal(requests[0].opts.method,'POST');assert(n.disabled);
 assert(Object.values(nodes).filter(x=>x!==s).every(x=>x.disabled));
 n.handlers.click();assert.equal(requests.length,1);
 requests[0].reply({outcome:'blocked',queued:false,automatic:true});await drain();
 assert(s.textContent.startsWith('Nie wykonano:'));assert(!n.disabled);
 n.handlers.click();requests[1].reply({outcome:'completed',queued:false,automatic:false,last:{lastRunUtc:'2026-12-17T00:00:00Z',removedNfo:2,removedSeasons:3,workingSetBefore:104857600,workingSetAfter:104857600}});await drain();
 assert(s.textContent.includes('Konserwacja wykonana.'));assert(s.textContent.includes('Usunięte wpisy NFO: 2, sezonów: 3'));
 nodes['#mf-memory-request'].handlers.click();
 assert.equal(requests[2].url,'/MisioFlix/api/diagnostics/memory-maintenance');requests[2].reply({queued:true,automatic:false});await drain();
 assert(s.textContent.startsWith('Zlecono'));
 console.log('PASS 311: immediate POST, no overlapping UI actions, blocked and completed feedback, legacy queue preserved');
})().catch(err=>{console.error(err);process.exitCode=1;});
