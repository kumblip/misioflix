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
  'ensureIndexFromSelectedAnime','cacheTime', `${readSource}\nreturn startDetailRead;`);
const id='a'.repeat(32), parent='b'.repeat(32), uid='c'.repeat(32);
async function checkReader(type, anime, entry, overlaysError=false) {
  const calls=[], statuses=[];
  const start = buildReader(async url => {
    calls.push(url);
    if (url.startsWith('/Users/')) return {Type: type, SeriesId: parent};
    if (url.includes('/api/overlays?')) {
      if (overlaysError) throw new Error('Unavailable overlays');
      return [{id, anime}];
    }
    if (url.includes('/api/mal/resolve?')) return {anime:true,malId:12345};
    throw new Error('Unexpected GET: '+url);
  }, (s, phase, message, extra) => {
    s.phase=phase; s.message=message; if (extra)Object.assign(s, extra);
    statuses.push({phase, verified: s.animeVerified});
  }, x=>String(x||'').replace(/-/g,'').toLowerCase(),
  x=>/^[a-f0-9]{32}$/.test(x),
  async()=>({connected:true}),()=>null,()=>{},
  async endpoint=>{calls.push(endpoint);return {connected:true,entry,totalEpisodes:24};},
  ()=>{},()=>{},60*60*1000);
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
  assert(unlisted.calls.some(s=>s.includes('/api/mal/resolve?catalogId='+parent+'&seasonId='+id)),
    'Season MAL resolve must keep the parent SeriesId and season id');
  // Some API serializers omit JSON keys whose value is null; the actual
  // /item response can therefore have NO `entry` property at all.
  const omitted = await checkReader('Series',true,undefined);
  assert.equal(omitted.session.phase,'ready');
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
  // Former standalone portal OAuth tests now exercise the production MAL dialog and request helper.
  const calls=[],opened=[];
  function element(tag,cls='',text=''){
    return {tag,className:cls,textContent:text,children:[],events:{},value:'',
      setAttribute(){},addEventListener(name,fn){this.events[name]=fn;},
      append(...nodes){this.children.push(...nodes);},appendChild(n){this.append(n);return n;},
      replaceChildren(...nodes){this.children=nodes;},remove(){this.removed=true;}};
  }
  const doc={body:element('body')},win={open:(...args)=>opened.push(args),dispatchEvent(){}};
  let connected=false;
  const username='<img src=x onerror=alert(1)> & Friends';
  const fetchMock=async(url,opts)=>{
    calls.push({url,opts});
    if(url.endsWith('/connect'))return {ok:true,json:async()=>({url:'https://myanimelist.net/mock-oauth'})};
    if(url.endsWith('/complete')){connected=true;return {ok:true,json:async()=>({connected:true})};}
    throw Error('Unexpected request: '+url);
  };
  const makeDialog=new Function('document','window','el','fetch','headers','API','connectionStatus','renderArchive','clearCache','syncHomeButton','sessionValidated','currentUser',
    'let dialog=null,connection=null,connectionPromise=null,currentConnectionScope="test-session",connectionEpoch=1;const valid=()=>true,token=()=>"test-token",onUserSwitch=()=>{},connectionScope=()=>currentConnectionScope;\n'+part('  async function request(', '  function value(')+'\n'+part('  function closeDialog()', '  const statuses=')+'\nreturn {openDialog,closeDialog};');
  const dialogTest=makeDialog(doc,win,element,fetchMock,()=>({Authorization:'test-only'}),'/MisioFlix/api/mal',async()=>({connected,username}),async()=>{},()=>{},()=>{},new Set(),uid);
  await dialogTest.openDialog();
  const overlay=doc.body.children[0];
  const walk=n=>[n,...n.children.flatMap(walk)];
  const button=text=>walk(overlay).find(n=>n.tag==='button'&&n.textContent===text);
  await button('Zaloguj przez MyAnimeList').events.click();
  assert.deepEqual(opened,[['https://myanimelist.net/mock-oauth','_blank','noopener,noreferrer']]);
  const input=walk(overlay).find(n=>n.tag==='input');
  assert.equal(input.autocomplete,'off');
  input.value='https://invalid.example/callback?code=x&state=y';
  await button('Zakończ łączenie').events.click();
  assert.equal(calls.length,1,'invalid callback does not send anything');
  const callback='http://localhost:8765/callback?code=one-time&state=test-state';
  input.value=callback;
  await button('Zakończ łączenie').events.click();
  assert.equal(calls[1].url,'/MisioFlix/api/mal/complete');
  assert.equal(calls[1].opts.method,'POST');
  assert.deepEqual(JSON.parse(calls[1].opts.body),{redirectUrl:callback});
  assert.equal(input.value,'','one-time code is cleared after success');
  assert(walk(overlay).some(n=>n.textContent.includes(username)),'username is plain text, not markup');
  assert(walk(overlay).every(n=>!('innerHTML' in n)));
  dialogTest.closeDialog();assert.equal(overlay.removed,true);
  console.log('PASS production MAL OAuth dialog: POST body, invalid callback rejected, cleared input and text-only identity');
  // Run real connectionStatus with controlled concurrent requests and session epochs.
  const pending=[],published=[];
  let account='a',tokenValue='token-a';
  const createConnection=new Function('request','readScope','published','valid',
    'let currentUser="a",currentConnectionScope=readScope(),connectionEpoch=0,connection=null,connectionPromise=null;const token=()=>readScope().split(":")[1],connectionScope=readScope,homeRoute=()=>true;function onUserSwitch(){const scope=readScope();if(scope!==currentConnectionScope){currentConnectionScope=scope;connectionEpoch++;connection=null;connectionPromise=null;}}function syncHomeButton(){published.push(connection);}\n'+part('  async function connectionStatus(', '  function syncHomeButton(')+'\nreturn {connectionStatus,get:()=>connection,pending:()=>connectionPromise};');
  const state=createConnection(endpoint=>new Promise(resolve=>pending.push({endpoint,resolve})),()=>account+':'+tokenValue,published,()=>true);
  const old=state.connectionStatus(),oldResult=old.catch(e=>e.message);
  assert.equal(pending[0].endpoint,'/connection/local');
  const forced=state.connectionStatus(true);
  assert.equal(pending[1].endpoint,'/connection');
  pending[0].resolve({connected:true,username:'old'});
  assert.equal(await oldResult,'Zmieniono sesję Jellyfin');
  assert(state.pending(),'old finally must not release newer request');
  pending[1].resolve({connected:true,username:'fresh'});
  assert.equal((await forced).username,'fresh');
  assert.equal(state.get().username,'fresh');
  const late=state.connectionStatus(true),lateResult=late.catch(e=>e.message);
  account='b';tokenValue='token-b';
  const other=state.connectionStatus();
  account='a';tokenValue='token-a';
  const returned=state.connectionStatus();
  const otherResult=other.catch(e=>e.message);
  pending[2].resolve({connected:true,username:'stale A'});
  pending[3].resolve({connected:true,username:'stale B'});
  assert.equal(await lateResult,'Zmieniono sesję Jellyfin');
  assert.equal(await otherResult,'Zmieniono sesję Jellyfin');
  pending[4].resolve({connected:true,username:'new A'});
  assert.equal((await returned).username,'new A');
  assert.deepEqual(published.map(x=>x.username),['fresh','new A']);
  console.log('PASS MAL connection: forced read, A/B/A epoch isolation and stale promise cleanup');
  console.log('PASS 0.4.44: MAL null/omitted=pink only after verified read, green/gold unchanged, non-anime hidden');
})().catch(e=>{console.error(e);process.exitCode=1;});
