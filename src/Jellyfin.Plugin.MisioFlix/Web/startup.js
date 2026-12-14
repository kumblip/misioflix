/* MisioFlix: bounded document-only startup evidence; no credentials, URLs or storage. */
(()=>{
 'use strict';if(window.MisioFlixStartup)return;
 const names=new Set(['startup.js','catalog-rules.js','united-catalog.js','united-views.js','marks.js','client.js','diagnostics.js','home.js','appearance.js','details.js','library-scroll.js','next-episode-watch.js','player-back.js','mal.js','local-watch.js','language-flags.js','theme.css','mal-archive.css','mal-frames.css','language-flags.css']);
 const phases=new Set(['loaded','asset-error','script-error','rejection','waiting-dependencies','waiting-session','waiting-host','ready','mount-error','retry','fallback']);
 const events=[];let dropped=0;
 function record(asset,phase){if(!names.has(asset)||!phases.has(phase))return;if(events.length===64){events.shift();dropped++;}events.push({asset,phase,atMs:Math.round(performance.now())});}
 function assetName(value){if(!value)return null;try{const u=new URL(value,location.href);if(u.origin!==location.origin)return null;const m=u.pathname.match(/\/MisioFlix\/assets\/([^/]+)$/i);return m&&names.has(m[1])?m[1]:null;}catch{return null;}}
 window.addEventListener('error',e=>{const target=e.target;const asset=assetName(target?.src||target?.href||e.filename);if(asset)record(asset,target?.tagName==='SCRIPT'||target?.tagName==='LINK'?'asset-error':'script-error');},true);
 window.addEventListener('load',e=>{const asset=assetName(e.target?.src||e.target?.href);if(asset)record(asset,'loaded');},true);
 window.addEventListener('unhandledrejection',e=>{try{const stack=typeof e.reason?.stack==='string'?e.reason.stack:'';for(const m of stack.matchAll(/https?:\/\/[^\s)]+/g)){const asset=assetName(m[0].replace(/:\d+:\d+$/,''));if(asset){record(asset,'rejection');break;}}}catch{}});
 window.MisioFlixStartup=Object.freeze({record,snapshot:()=>({schemaVersion:1,dropped,events:events.map(x=>({...x}))})});record('startup.js','ready');
})();
