'use strict';
globalThis.MisioFlixCatalogRules=require("../../src/Jellyfin.Plugin.MisioFlix/Web/catalog-rules.js");
// Behavioral regression coverage of the current MAL detail functions.
// Does not need Jellyfin, MyAnimeList, jsdom, or a network connection.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const source = fs.readFileSync(path.join(__dirname, '../../src/Jellyfin.Plugin.MisioFlix/Web/mal.js'), 'utf8');
const part = (from, to) => {
  const a = source.indexOf(from), b = source.indexOf(to, a + from.length);
  assert(a >= 0 && b > a, `Missing source fragment ${from} -> ${to}`);
  return source.slice(a, b);
};

// 1. Exact production status/large-poster mapping; missing verified MAL entries are pink.
const statusSource = part('  const statusState=', '  const statusLabel=');
const ratingSource = part('  function showDetailMalRating(', '  function showMalSaveToast(');
const entryFields = entry => entry?.my_list_status || entry || {};
const el = (_tag, cls, text) => ({className: cls, textContent: text || '', title: ''});
const {statusState, showDetailMalRating} = new Function('entryFields','el','malHasActiveResume',
  `${statusSource}\n${ratingSource}\nreturn {statusState,showDetailMalRating};`)(entryFields,el,()=>false);
function posterStatus(entry) {
  const page = {
    attrs: {}, label: null,
    classList: {add() {}},
    setAttribute(name, value) { this.attrs[name] = value; },
    removeAttribute(name) { delete this.attrs[name]; },
    querySelector(selector) {
      if (selector === '.mf-detail-mal-badge') return this.label;
      if (selector.includes('.itemMiscInfo-primary')) return {prepend: child => {this.label=child; child.parentElement=this;}};
      return null;
    }
  };
  const panel = {closest: () => page};
  showDetailMalRating(panel, entry, {catalogId:'a'.repeat(32),seasonId:null,seasonNumber:null});
  return [page.attrs['data-mf-mal-watch'], page.label?.textContent];
}
assert.deepEqual(posterStatus(null), ['unwatched','★ Bez oceny · MAL']);
assert.equal(posterStatus(undefined)[0], 'unwatched', 'Omitted entry after successful MAL read must turn pink');
assert.equal(posterStatus({status:'plan_to_watch'})[0], 'unwatched');
assert.equal(posterStatus({status:'dropped'})[0], 'started');
assert.equal(posterStatus({status:'watching'})[0], 'started');
assert.equal(posterStatus({status:'on_hold'})[0], 'started');
assert.equal(posterStatus({status:'completed',score:9})[0], 'watched');
assert.equal(statusState({status:'unrecognized'}), 'unknown');
assert.equal(statusState(undefined), 'unknown', 'Pending/failed MAL states are still unknown');

// 2. Exact production async request sequence: non-anime never reaches MAL.
const readSource = part('  function startDetailRead(', '  function mountDetails(');
const buildReader = new Function('readJson', 'updateSession','compact','valid',
  'connectionStatus','loadCache','rememberBinding','request','storeVisible',
  'ensureIndexFromSelectedAnime','cacheTime','homeArchiveScope','acceptDetailMalConnection', `let homeArchiveGeneration=0;\n${part('  const malItemFlights=new Map();','  function value(o,...keys)')}\n${readSource}\nreturn startDetailRead;`);
const id='a'.repeat(32), parent='b'.repeat(32), uid='c'.repeat(32);
async function checkReader(type, anime, entry, overlaysError=false) {
  const calls=[], statuses=[];
  const start = buildReader(async url => {
    calls.push(url);
    if (url.startsWith('/Users/')) return {Type: type, SeriesId: parent};
    if (url.includes('/api/overlays?')) {
      if (overlaysError) throw new Error('Unavailable overlays');
      return [{id, anime, type, malSeriesId:type==='Season'?parent:null,malSeasonNumber:2}];
    }
    if (url.includes('/api/mal/resolve?')) return {anime:true,malId:12345};
    throw new Error('Unexpected GET: '+url);
  }, (s, phase, message, extra) => {
    s.phase=phase; s.message=message; if (extra)Object.assign(s, extra);
    statuses.push({phase, verified: s.animeVerified});
  }, x=>String(x||'').replace(/-/g,'').toLowerCase(),
  x=>/^[a-f0-9]{32}$/.test(x),
  async()=>({connected:true}),()=>null,()=>{},
  async endpoint=>{calls.push(endpoint);return {connected:true,entry,totalEpisodes:24,malId:type==='Season'?22222:12345,malAccount:42};},
  ()=>{},()=>{},60*60*1000,()=>"session",()=>true);
  const session={id,userId:uid,phase:'idle',animeVerified:false};
  await start(session);
  return {session,calls,statuses};
}
(async()=>{
  for (const type of ['Movie','Series','Season']) {
    const {session,calls,statuses} = await checkReader(type,false,null);
    assert.equal(session.phase,'irrelevant',`Non-anime ${type} must be irrelevant`);
    assert.equal(session.animeVerified,false);
    assert(calls.some(url=>url.includes('/api/overlays?ids=')));
    assert(!calls.some(url=>url.includes('/api/mal/resolve?')));
    assert(!calls.some(url=>url.startsWith('/item?')));
    assert(statuses.every(s=>!s.verified));
  }
  const unlisted = await checkReader('Season',true,null);
  assert.equal(unlisted.session.phase,'ready');
  assert.equal(unlisted.session.animeVerified,true);
  assert.equal(unlisted.session.entry,null);
  assert.equal(unlisted.session.totalEpisodes,24);
  assert.equal(unlisted.calls.filter(s=>s.startsWith('/item?')).length,1);
  assert(unlisted.calls.some(s=>s.includes('/item?catalogId='+parent+'&seasonId='+id)), 'Season local MAL read must keep parent and season ID');
  assert(!unlisted.calls.some(s=>s.includes('/api/mal/resolve?')));
  assert.equal(unlisted.session.malAccount,42);
  assert.equal(unlisted.session.malId,22222);
  assert(!unlisted.calls.some(s=>s.startsWith('/Users/')), 'Typed overlay already gives the exact season and parent');
  // Some API serializers omit JSON keys whose value is null; the actual
  // /item response can therefore have NO `entry` property at all.
  const omitted = await checkReader('Series',true,undefined);
  assert.equal(omitted.session.phase,'ready');
  assert.equal(omitted.session.malId,12345);
  assert.equal(omitted.session.entry,undefined);
  assert.equal(posterStatus(omitted.session.entry)[0],'unwatched',
    'A successfully verified anime absent from MAL must have a pink detail poster');
  const watched = await checkReader('Series',true,{status:'completed',score:7});
  assert.equal(watched.session.phase,'ready');
  assert.equal(posterStatus(watched.session.entry)[0],'watched');
  const missing = await checkReader('Movie',true,null,true);
  assert.equal(missing.session.phase,'error');
  assert.equal(missing.session.animeVerified,false);
  assert(!missing.calls.some(s=>s.includes('/api/mal/resolve?')));

  // 3. The real painter must never reveal the panel before anime classification.
  const paintSource=part('  function paintSession(', '  function updateSession(');
  const panel = {isConnected:true, hidden:false,
    querySelector: () => ({replaceChildren(){}, append(){}})};
  const paint = new Function('currentDetailKey','detailId','currentUser','detailPanel',
    'detailGeneration','renderEntry','el','startDetailRead',`${paintSource}\nreturn paintSession;`)(
    'key',()=>id,uid,panel,1,()=>{},()=>({}),()=>{});
  const common={key:'key',id,userId:uid,phase:'loading',animeVerified:false,message:''};
  paint(common);
  assert.equal(panel.hidden,true, 'Initial MAL panel must be invisible even before first response');
  paint({...common,phase:'error'});
  assert.equal(panel.hidden,true, 'Classification error must not show MAL on normal movies');
  paint({...common,animeVerified:true});
  assert.equal(panel.hidden,false, 'Only positively identified anime may show MAL panel');
  paint({...common,animeVerified:true,phase:'irrelevant'});
  assert.equal(panel.hidden,true, 'Non-anime must remain hidden');
  assert(source.includes("panel.hidden=true; // No loading flash"), 'Mounted panel must start hidden');
  console.log('PASS 0.4.44: MAL null/omitted=pink only after verified read, green/gold unchanged, non-anime hidden');
})().catch(e=>{console.error(e);process.exitCode=1;});
