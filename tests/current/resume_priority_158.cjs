'use strict';
const {test}=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs'),vm=require('node:vm');
const home=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
const details=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/details.js'),'utf8');
function cut(src,a,b){const i=src.indexOf(a),j=src.indexOf(b,i+a.length);assert.ok(i>=0&&j>i);return src.slice(i,j);}
const A='a'.repeat(32),B='b'.repeat(32),C='c'.repeat(32);
const ticks=735000000;
const entry={resumeId:A,resumeType:'Episode',positionTicks:ticks,nextUp:false,item:{id:C,serverId:B}};
function harness({card={},button={},hidden=false,owned=false,throwClick=false}={}){
  let clock=10000,token='auth',clicks=0,warning=0,diagnostics=0,visible=true;
  const fallback=[],pending=[];
  const cardAttrs={'data-id':A,'data-serverid':B,'data-type':'Episode','data-positionticks':String(ticks),...card};
  const btnAttrs={'data-action':'resume',...button};
  function node(attrs){return {getAttribute:k=>attrs[k]??null,hasAttribute:k=>attrs[k]!=null};}
  const c=node(cardAttrs),b={...node(btnAttrs),isConnected:true,disabled:false,
    closest:selector=>selector==='.card'?c:hidden?{}:null,getClientRects:()=>visible?[{}]:[],
    click(){clicks++;if(throwClick)throw Error('native click failed');}};
  const context={window:{ApiClient:{serverId:()=>B},getComputedStyle:()=>({visibility:'visible'}),setTimeout(){},
      MisioFlixDiagnosticSession:{start:()=>()=>diagnostics++},
      MisioFlixPlayItem:id=>{fallback.push(id);return new Promise(resolve=>pending.push(resolve));}},
    homeHost:{isConnected:true,querySelectorAll:sel=>sel.includes('data-action="'+btnAttrs['data-action']+'"')?[b]:[]},
    homeRoot:{contains:()=>owned},epoch:1,isCurrent:s=>s===1,currentToken:()=>token,
    validId:x=>typeof x==='string'&&/^[a-f0-9]{32}$/i.test(x),compactId:x=>String(x||'').replace(/-/g,'').toLowerCase(),
    Date:{now:()=>clock},console:{warn(){}},document:{body:{appendChild(){warning++}}},own:()=>({setAttribute(){},remove(){}})};
  vm.createContext(context);vm.runInContext(cut(home,'  function existingNativeResumeAction(entry){','  function resumeTile('),context);
  return {context,b,c,fallback,pending,get clicks(){return clicks},get warning(){return warning},get diagnostics(){return diagnostics},
    time:n=>{clock+=n},hide:()=>{visible=false},changeUser:()=>{token='other'}};
}
test('only a matching native resume action is handed off directly; no duplicate dispatch',async()=>{
  const h=harness();await h.context.playResume(entry);await h.context.playResume(entry);
  assert.equal(h.clicks,1);assert.deepEqual(h.fallback,[]);assert.equal(h.diagnostics,1);
  assert.equal(h.context.resumePlaybackHasPriority(),true);h.time(2000);
  assert.equal(h.context.resumePlaybackHasPriority(),false);
});
test('direct native action is refused for wrong ID, server, type, position, owned, hidden or missing DOM',async()=>{
  for(const options of [
    {card:{'data-id':C}},{card:{'data-serverid':C}},{card:{'data-type':'Series'}},
    {card:{'data-positionticks':'100'}},{card:{'data-positionticks':null}},
    {button:{'data-id':C}},{button:{'data-serverid':C}},{button:{'data-type':'Movie'}},
    {button:{'aria-disabled':'true'}},{hidden:true},{owned:true},{button:{'data-action':'play'}}]){
    const h=harness(options);const job=h.context.playResume(entry);
    assert.deepEqual(h.fallback,[A]);assert.equal(h.clicks,0);assert.equal(h.context.resumePlaybackHasPriority(),true);
    await h.context.playResume(entry);assert.deepEqual(h.fallback,[A]);h.pending[0](true);await job;
    assert.equal(h.diagnostics,1);h.time(2000);assert.equal(h.context.resumePlaybackHasPriority(),false);
  }
  const h=harness();h.hide();const job=h.context.playResume(entry);assert.deepEqual(h.fallback,[A]);h.pending[0](false);await job;assert.equal(h.warning,1);assert.equal(h.context.resumePlaybackHasPriority(),false);
});
test('next-up plays only an exact native play action with no resume position',async()=>{
  const h=harness({button:{'data-action':'play'},card:{'data-positionticks':'0'}});
  await h.context.playResume({...entry,positionTicks:0,nextUp:true});assert.equal(h.clicks,1);
  const h2=harness({button:{'data-action':'play'}});const job=h2.context.playResume({...entry,positionTicks:0,nextUp:true});assert.deepEqual(h2.fallback,[A]);h2.pending[0](false);await job;
});
test('after ambiguous native click failure no automatic second attempt is sent',async()=>{
  const h=harness({throwClick:true});await h.context.playResume(entry);assert.equal(h.clicks,1);assert.equal(h.warning,1);assert.deepEqual(h.fallback,[]);
  assert.equal(h.context.resumePlaybackHasPriority(),true);
});
test('fallback waits for exact native controls without launching details decoration; identity changes cancel',async()=>{
  function make(){
    let hash='#/home',clock=0,token='token',clicks=0,scheduled=0,ready=false;
    const timers=[];
    const page={querySelector:()=>({dataset:{id:A}})};
    const ctx={window:{location:{get hash(){return hash},set hash(v){hash=v}},setTimeout(fn,ms){timers.push({fn,ms});}},
      token:()=>token,userId:()=>A,serverId:()=>B,playbackOnly:false,playbackHandoff:null,
      Date:{now:()=>clock},valid:x=>/^[a-f0-9]{32}$/i.test(x),compact:x=>String(x||''),
      detailsRoute:id=>'#/details?id='+id,itemRoute:()=>hash.startsWith('#/details?')?hash.slice(13):'',
      activeDetailsPage:()=>ready?page:null,nativePlayButton:()=>({click(){clicks++}}),schedule:()=>scheduled++,console:{warn(){}}};
    // Avoid relying on hash string length in the fake router.
    ctx.itemRoute=()=>hash.startsWith('#/details?id=')?hash.split('id=')[1]:'';
    vm.createContext(ctx);vm.runInContext('let playbackGeneration=0;'+cut(details,'  async function playEpisode(id) {','  // Expose the already verified native-button path'),ctx);
    return {ctx,timers,get clicks(){return clicks},get scheduled(){return scheduled},ready:()=>{ready=true},switchUser:()=>{token='other'},step:()=>{const t=timers.shift();assert.ok(t);clock+=t.ms;t.fn()}};
  }
  const h=make(),job=h.ctx.playEpisode(A);
  assert.equal(h.ctx.playbackHandoff.target,A);assert.equal(h.ctx.playbackHandoff.until,Infinity);assert.equal(h.clicks,0);
  h.ready();h.step();assert.equal(await job,true);assert.equal(h.clicks,1);assert.equal(h.timers[0].ms,1200);assert.equal(h.scheduled,0);
  h.step();assert.equal(h.ctx.playbackHandoff,null);assert.equal(h.scheduled,1);
  const h2=make(),job2=h2.ctx.playEpisode(A);h2.switchUser();h2.ready();h2.step();assert.equal(await job2,false);assert.equal(h2.clicks,0);h2.step();assert.equal(h2.ctx.playbackHandoff,null);
});
