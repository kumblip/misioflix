/* MisioFlix: bounded document-only startup evidence; no credentials, URLs or storage. */
(()=>{
 'use strict';if(window.MisioFlixStartup)return;
 const names=new Set(['startup.js','catalog-rules.js','united-catalog.js','united-views.js','marks.js','client.js','diagnostics.js','home.js','appearance.js','details.js','library-scroll.js','next-episode-watch.js','player-back.js','mal.js','local-watch.js','language-flags.js','theme.css','mal-archive.css','mal-frames.css','language-flags.css']);
 const phases=new Set(['loaded','asset-error','script-error','rejection','waiting-dependencies','waiting-session','waiting-host','ready','mount-error','retry','fallback']);
 const events=[];let dropped=0;
 // Absolute document times, not sums of overlapping asynchronous operations.
 // No polling, network interception, storage writes or per-card layout reads.
 const LIMIT=90000,SPAN_LIMIT=192,RESOURCE_LIMIT=160,WORK_LIMIT=64;
 const marks=new Map(),spans=[],work=[],workKeys=new Set();
 const phasesAllowed=new Set(['idb.open','idb.readonly','idb.readwrite','idb.snapshot','idb.profileRows','idb.sharedRows','idb.malRows','idb.reconstructHeader','united.diskRead','united.diskDecode','united.transport','united.wireDecode','united.decodeHeader','united.decodeRecords','united.decodeRelations','united.decodeCarousels','united.decodeManifest','united.publish','united.persist','united.persistPrepare','united.persistTransaction','united.responseHeaders','united.responseJson','home.mount','home.scheduleWait','home.preferences','home.libraries','home.resume','home.watchlist','home.recommendations','home.projection','home.rail','home.carouselRender']);
 const marksAllowed=new Set(['api-session-ready','schedule-ready','dependencies-ready','host-ready','home-mounted','idb-created','idb-open-blocked','idb-open-error','idb-revision-hint','idb-missing-snapshot','catalog-authorized','preferences-ready','libraries-ready','proposals-indexed','proposal-first-card','proposal-first-poster-ready','proposal-first-poster-error','home-initial-jobs-settled']);
 let droppedSpans=0,droppedWork=0,resourceBufferFull=false;
 const round=n=>Math.round(n*10)/10,finite=n=>Number.isFinite(n)&&n>=0,clock=()=>performance.now();
 function mark(name){if(!marksAllowed.has(name)||marks.has(name))return;const at=clock();if(at<=LIMIT)marks.set(name,round(at));}
 function span(name){if(!phasesAllowed.has(name)||spans.length>=SPAN_LIMIT){if(phasesAllowed.has(name))droppedSpans++;return;}const start=clock();if(start>LIMIT)return;let ended=false;return ()=>{if(ended)return;ended=true;const end=clock();if(spans.length>=SPAN_LIMIT){droppedSpans++;return;}spans.push({operation:name,startMs:round(start),endMs:round(end),durationMs:round(end-start)});};}
 function cards(root){if(marks.has('proposal-first-poster-ready')||clock()>LIMIT)return;
  const card=root?.querySelector?.('.mf-home-card');if(!card?.isConnected)return;
  mark('proposal-first-card');const img=card.querySelector?.('img.mf-home-cover');
  if(img?.complete&&img.naturalWidth>0)mark('proposal-first-poster-ready');
 }
 function posterEvent(e,ok){const img=e.target;if(img?.tagName!=='IMG'||!img.isConnected||!img.classList?.contains('mf-home-cover')||marks.has('proposal-first-poster-ready')||clock()>LIMIT)return;
  const root=img.closest?.('#mf-home-recommendations');if(!root)return;
  if(ok)cards(root);else if(root.querySelector?.('.mf-home-card')?.querySelector?.('img.mf-home-cover')===img)mark('proposal-first-poster-error');
 }
 function workEntry(type,e){if(!['longtask','long-animation-frame'].includes(type)||!finite(e?.startTime)||e.startTime>LIMIT||!finite(e.duration))return;
  const key=type+':'+e.startTime+':'+e.duration;if(workKeys.has(key))return;
  if(work.length>=WORK_LIMIT){droppedWork++;return;}workKeys.add(key);
  work.push({type,startMs:round(e.startTime),durationMs:round(e.duration),...(finite(e.blockingDuration)?{blockingMs:round(e.blockingDuration)}:{})});
 }
 const endpoints=['catalog/united/sync','home/preferences','home/libraries','home/resume','home/watchlist','home/shelf','home/collections','home/library-cards','home/recommendation-cards','overlays','local-watch','language-flags','mal/status','mal/archive/status'];
 function resourceName(e){try{const u=new URL(e.name,location.href);if(u.origin!==location.origin)return 'external';const p=u.pathname.toLowerCase(),a=assetName(e.name);if(a)return 'mf:asset:'+a;
  const m=p.match(/\\/misioflix\\/api\\/(.+)$/);if(m)return 'mf:'+(endpoints.find(x=>m[1]===x)||'other');
  if(/\\/items\\/[^/]+\\/images\\//.test(p))return 'jf:image';
  if(/\\/users\\/me$/.test(p))return 'jf:identity';
  if(/\\/system\\/info(?:\\/public)?$/.test(p))return 'jf:server-info';
  if(/\\/users\\/[^/]+\\/views$/.test(p))return 'jf:views';
  if(/\\/items(?:\\/|$)/.test(p))return 'jf:items';
  if(/\\/sessions(?:\\/|$)/.test(p))return 'jf:sessions';
  return ['script','link','css','font'].includes(e.initiatorType)?'web:asset':e.initiatorType==='img'?'image:other':'other';
 }catch{return 'other';}}
 function timings(e){const out={};for(const k of ['startTime','fetchStart','domainLookupStart','domainLookupEnd','connectStart','connectEnd','secureConnectionStart','requestStart','responseStart','responseEnd','duration','transferSize','encodedBodySize','decodedBodySize','responseStatus'])if(finite(e[k]))out[k]=round(e[k]);
  const server={};for(const x of (e.serverTiming||[])){if(['mf-action','mf-auth','mf-identity','mf-storage','mf-external','mf-sync','mf-wait','mf-disk','mf-build','mf-save','mf-access','mf-projection','mf-pages','mf-final'].includes(x.name)&&finite(x.duration))server[x.name]=round(x.duration);}
  if(Object.keys(server).length)out.serverTiming=server;if(server['mf-action']!==undefined)out.serverActionMs=server['mf-action'];
  return out;
 }
 function startupEvidence(){
  const nav=performance.getEntriesByType?.('navigation')?.[0],paint=performance.getEntriesByType?.('paint')||[];
  const settled=marks.get('home-initial-jobs-settled'),poster=marks.get('proposal-first-poster-ready');
  const cutoff=settled!==undefined&&poster!==undefined?Math.min(LIMIT,Math.max(settled,poster)):LIMIT;
  const resources=(performance.getEntriesByType?.('resource')||[]).filter(e=>finite(e.startTime)&&e.startTime<=cutoff);
  // Keep the entire critical MisioFlix/native image subset first if the buffer is large.
  const sorted=resources.map(e=>({kind:resourceName(e),...timings(e)})).sort((a,b)=>a.startTime-b.startTime);
  const critical=sorted.filter(x=>x.kind.startsWith('mf:')||x.kind.startsWith('jf:')),other=sorted.filter(x=>!x.kind.startsWith('mf:')&&!x.kind.startsWith('jf:'));
  const firstSync=critical.filter(x=>x.kind==='mf:catalog/united/sync'),rest=critical.filter(x=>x.kind!=='mf:catalog/united/sync');
  const selected=firstSync.concat(rest,other).slice(0,RESOURCE_LIMIT).sort((a,b)=>a.startTime-b.startTime);
  return {clock:'document-performance-ms',limitMs:LIMIT,resourceStartCutoffMs:cutoff,marks:Object.fromEntries(marks),spans:spans.map(x=>({...x})).sort((a,b)=>a.startMs-b.startMs),droppedSpans,
   navigation:nav?{...timings(nav),...Object.fromEntries(['domInteractive','domContentLoadedEventEnd','loadEventEnd','redirectStart','redirectEnd','workerStart'].filter(k=>finite(nav[k])).map(k=>[k,round(nav[k])]))}:null,
   paints:paint.filter(x=>['first-paint','first-contentful-paint'].includes(x.name)&&finite(x.startTime)).map(x=>({kind:x.name,atMs:round(x.startTime)})),
   resources:selected,resourceCount:resources.length,droppedResources:Math.max(0,resources.length-selected.length),resourceBufferFull,work:work.map(x=>({...x})),droppedWork,
   workSemantics:'buffered entries available only when diagnostic recording observes them; missing is not zero',posterSemantics:'first connected proposal card and completed image, not guaranteed viewport paint'};
 }
 performance.addEventListener?.('resourcetimingbufferfull',()=>{resourceBufferFull=true;});
 function record(asset,phase){if(!names.has(asset)||!phases.has(phase))return;if(events.length===64){events.shift();dropped++;}events.push({asset,phase,atMs:Math.round(performance.now())});}
 function assetName(value){if(!value)return null;try{const u=new URL(value,location.href);if(u.origin!==location.origin)return null;const m=u.pathname.match(/\/MisioFlix\/assets\/([^/]+)$/i);return m&&names.has(m[1])?m[1]:null;}catch{return null;}}
 window.addEventListener('error',e=>{posterEvent(e,false);const target=e.target;const asset=assetName(target?.src||target?.href||e.filename);if(asset)record(asset,target?.tagName==='SCRIPT'||target?.tagName==='LINK'?'asset-error':'script-error');},true);
 window.addEventListener('load',e=>{posterEvent(e,true);const asset=assetName(e.target?.src||e.target?.href);if(asset)record(asset,'loaded');},true);
 window.addEventListener('unhandledrejection',e=>{try{const stack=typeof e.reason?.stack==='string'?e.reason.stack:'';for(const m of stack.matchAll(/https?:\/\/[^\s)]+/g)){const asset=assetName(m[0].replace(/:\d+:\d+$/,''));if(asset){record(asset,'rejection');break;}}}catch{}});
 window.MisioFlixStartup=Object.freeze({record,mark,span,cards,work:workEntry,snapshot:()=>({schemaVersion:2,dropped,events:events.map(x=>({...x})),timing:startupEvidence()})});record('startup.js','ready');
})();
