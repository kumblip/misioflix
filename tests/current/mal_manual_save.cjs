'use strict';
// Run the production editor and its event handlers with a minimal DOM and fake API.
// No network or real MAL credentials are involved.
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
const src=fs.readFileSync(path.join(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web/mal.js'),'utf8');
function part(a,b){const i=src.indexOf(a),j=src.indexOf(b,i+a.length);assert(i>=0&&j>i,a);return src.slice(i,j);}
function disconnect(node){node.isConnected=false;for(const child of node.children)disconnect(child);}
function el(tag,cls='',text=''){
  return {tag,className:cls,textContent:text,children:[],events:{},value:'',disabled:false,isConnected:true,
    setAttribute(){},addEventListener(k,fn){this.events[k]=fn;},
    append(...children){this.children.push(...children);},
    appendChild(n){this.append(n);return n;},
    replaceChildren(...children){this.children.forEach(disconnect);this.children=children;}};
}
const walk=n=>[n,...n.children.flatMap(walk)];
const calls=[],saved=[];
let active=true,release=null,hold=false;
let entry={status:'watching',score:7,episodes_watched:4,times_rewatched:2};
const request=async(url,method='GET',body)=>{
  calls.push({url,method,body});
  if(method==='GET')return {connected:true,entry,totalEpisodes:12};
  assert.equal(url,'/update');assert.equal(method,'POST');
  if(hold)await new Promise(r=>release=r);
  return {...entry};
};
const id='a'.repeat(32),season='b'.repeat(32),uid='c'.repeat(32);
const ctx={catalogId:id,seasonId:season,userId:uid,malId:123,totalEpisodes:12,popupCurrent:()=>active,completionOffer:true};
const main=el('div'),panel={isConnected:true,querySelector:()=>main};
const build=new Function('el','request','localMalViews','loadLocalMalView','storeVisible','window','applySavedDetailEntry','showMalSaveToast','showDetailMalRating',
  part('  function value(', '  let currentUser=')+
  part('  const statuses=', '  function detailPage(')+
  '\nconst statusLabel=status=>Object.fromEntries(statuses)[status]||"Nieznany";\n'+
  part('  function renderEntry(', '  // Read only the selected anime when its preview opens.')+
  '\nreturn renderEntry;');
const render=build(el,request,new Map(),()=>{},(...args)=>saved.push(args),{dispatchEvent(){}},()=>{},()=>{},()=>{});
const form=()=>walk(main).find(n=>n.tag==='form');
const controls=()=>walk(form()).filter(n=>n.tag==='input');
const button=text=>walk(main).find(n=>n.tag==='button'&&n.textContent===text);
const submit=f=>f.events.submit({preventDefault(){}});
(async()=>{
  render(panel,entry,ctx,false,true);
  assert.equal(calls.length,0,'opening completion offer must not write');
  let [episodes,rewatches]=controls();
  episodes.value='5';episodes.events.input();rewatches.value='3';rewatches.events.input();
  assert.equal(calls.length,0,'editing must not write');
  await button('Odśwież z MAL').events.click();
  assert.equal(calls.length,1);assert.equal(calls[0].method,'GET');
  // Refresh discards unsaved edits; untouched counters must stay null in payload.
  await submit(form());
  assert.equal(calls.length,2);
  assert.deepEqual(calls[1].body,{catalogId:id,seasonId:season,status:'completed',score:7,episodesWatched:null,timesRewatched:null});
  [episodes,rewatches]=controls();episodes.value='0';episodes.events.input();rewatches.value='-1';rewatches.events.input();
  await submit(form());assert.equal(calls.length,2,'invalid counter blocked');
  rewatches.value='3';rewatches.events.input();
  hold=true;const original=form();const first=submit(original);
  assert.equal(calls.length,3);assert.equal(calls[2].body.episodesWatched,0);assert.equal(calls[2].body.timesRewatched,3);
  await submit(original);assert.equal(calls.length,3,'double submit blocked');
  active=false;const before=saved.length;release();await first;
  assert.equal(saved.length,before,'late response must not update different profile');
  await submit(original);assert.equal(calls.length,3,'stale form blocked');
  active=true;hold=false;render(panel,entry,ctx,false,true);
  const stale=form();render(panel,entry,ctx,false,true);await submit(stale);
  assert.equal(calls.length,3,'detached form blocked');
  assert.equal(calls.filter(c=>c.method==='POST').length,2);
  console.log('PASS manual MAL writes: opening/editing/refresh read only, explicit save, nullable counters, intentional zero, duplicate and stale form guards');
})().catch(e=>{console.error(e);process.exitCode=1;});
