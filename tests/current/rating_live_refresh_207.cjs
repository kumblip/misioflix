'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs');
const mal=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/mal.js','utf8');
const code=mal.slice(mal.indexOf('  function applySavedDetailEntry('),mal.indexOf('  function newDetailSession('));
const rows=[{userId:'a',animeVerified:true,malId:12},{userId:'a',animeVerified:true,malId:12},{userId:'b',animeVerified:true,malId:12},{userId:'a',animeVerified:true,malId:13},{userId:'a',animeVerified:false,malId:12}];
const painted=[];const apply=new Function('detailSessions','paintSession',code+'return applySavedDetailEntry')(new Map(rows.map((r,i)=>[i,r])),r=>painted.push(r));
const entry={score:9,status:'completed',episodesWatched:23,timesRewatched:1};
apply({userId:'a',malId:12,popupCurrent:()=>true},entry);
assert.deepEqual(painted,rows.slice(0,2));for(const r of rows.slice(0,2)){assert.equal(r.entry,entry);assert.equal(r.phase,'ready');assert.equal(r.fromCache,false);assert.equal(r.savedRevision,1);}
for(const r of rows.slice(2))assert.equal(r.entry,undefined);
apply({userId:'a',malId:12},entry);assert.equal(painted.length,2);assert.equal(rows[0].savedRevision,2);
console.log('PASS 207: popup MAL save repaints matching sessions; unrelated accounts and MAL IDs untouched');
