'use strict';
// Regression for 171/172: model the actual bubbling event (including a click
// on text or thumbnail), not a stub that claims the hidden bridge played.
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const source=fs.readFileSync(path.join(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web/details.js'),'utf8');
const code=source.slice(source.indexOf('  function quickNativeReady(node)'),source.indexOf('  // The primary details'));
const serverCode=source.slice(source.indexOf('  function serverId()'),source.indexOf('  function detailsRoute('));
const A='a'.repeat(32), E='b'.repeat(32), S='c'.repeat(32), U='d'.repeat(32);
function fixture({ready=true,legacy=false,missingServer=false}={}){
  let hash=A,uid=U,auth='token',server=missingServer?'':S,clock=1000,serial=1,dispatch=[],warnings=[],timers=[],nativeClicks=0,fallback=[],ratingCalls=[],pageActive=true;
  class Node {
    constructor(tag){this.tag=tag;this.attrs={};this.children=[];this.style={};this.isConnected=true;this.className='';this.classList={add:(...names)=>{this.className+=' '+names.join(' ');}};this.events={};}
    setAttribute(k,v){this.attrs[k]=String(v);}
    removeAttribute(k){delete this.attrs[k];}
    append(...n){for(const c of n){c.parent=this;this.children.push(c);}}
    appendChild(n){this.append(n);return n;}
    replaceChildren(...n){for(const c of this.children)c.isConnected=false;this.children=[];this.append(...n);}
    addEventListener(k,f){(this.events[k]??=[]).push(f);}
    remove(){this.isConnected=false;if(this.parent)this.parent.children=this.parent.children.filter(x=>x!==this);}
    closest(selector){for(let n=this;n;n=n.parent){if(selector==='#itemDetailPage'&&n.id==='itemDetailPage')return n;if(selector==='.card'&&n.className.split(/\s+/).includes('card'))return n;if(selector==='.itemAction'&&n.className.split(/\s+/).includes('itemAction'))return n;}return null;}
    set innerHTML(html){this.firstElementChild=make(html.startsWith('<button')?'button':'div',html.includes('emby-itemscontainer')?'emby-itemscontainer':'');}
    click(){const event={target:this,stopped:false,defaultPrevented:false,preventDefault(){this.defaultPrevented=true;},stopImmediatePropagation(){this.stopped=true;}};
      for(let node=this;node&&!event.stopped;node=node.parent){for(const fn of node.events.click||[]){fn(event);if(event.stopped)break;}}
      return event;
    }
  }
  function record(event){const button=event.target.closest('.itemAction');if(!button||button.attrs['data-action']!=='resume')return;const card=button.closest('.card');assert(card);assert(!this.hidden);assert(!event.defaultPrevented);assert.equal(card.attrs['data-isfolder'],'false');assert.equal(card.attrs['data-mediatype'],'Video');assert.equal(card.attrs['data-context'],'home');dispatch.push({id:card.attrs['data-id'],server:card.attrs['data-serverid'],type:card.attrs['data-type'],ticks:Number(card.attrs['data-positionticks']||0)});}
  class Native extends Node {constructor(t){super(t);this.addEventListener('click',record.bind(this));}}
  class Legacy extends Native {attachedCallback(){} detachedCallback(){}}
  function make(tag,opts){return ready&&(opts==='emby-itemscontainer'||opts?.is==='emby-itemscontainer')?new (legacy?Legacy:Native)(tag):new Node(tag);}
  const body=new Node('body');const append=body.append.bind(body);body.append=(...n)=>{append(...n);for(const x of n)if(x.className==='mf-home-play-warning')warnings.push(x);};
  const slot=new Node('div'),rail=new Node('div');rail.querySelector=()=>slot;
  const page=new Node('div');page.dataset={};page.id='itemDetailPage';body.append(page);page.append(rail);rail.append(slot);
  const window={location:{get hash(){return '#/details?id='+hash},set hash(v){throw Error('direct playback must not navigate: '+v)}},customElements:{get:()=>ready&&!legacy?Native:undefined},setTimeout:f=>timers.push(f)};
  // Deliberately fail if the old hidden bridge is called at all.
  window.MisioFlixNativeCardResume=()=>{throw Error('hidden bridge used');};
  const ctx={window,document:{body,createElement:make},create:(tag,cls,text)=>{const n=make(tag);n.className=cls||'';n.textContent=text;return n;},valid:v=>/^[a-f0-9]{32}$/i.test(String(v||'').replace(/-/g,'')),compact:v=>String(v||'').replace(/-/g,'').toLowerCase(),itemRoute:()=>hash,userId:()=>uid,token:()=>auth,serverId:()=>server,Date:{now:()=>clock},get generation(){return serial;},activeDetailsPage:()=>pageActive?page:null,nativePlayButton:()=>({click(){nativeClicks++;}}),playEpisode:async id=>{fallback.push(id);return true;},getItem:async()=>({Type:'Series'}),syncAnimeDetailsControls(){},preparePersonalRating(p,item,id,g){ratingCalls.push({page:p,type:item?.Type,id,g});},API:'/MisioFlix/api',headers:()=>({Authorization:auth}),fetch:async()=>({ok:true,json:async()=>[]}),recentEpisode:async()=>({id:E,season:1,episode:2,next_up:false,position_ticks:123456,progress_percent:42}),firstEpisode:async()=>({Id:E,ParentIndexNumber:1,IndexNumber:1}),console};
  ctx.MisioFlixMarks=require("../../src/Jellyfin.Plugin.MisioFlix/Web/marks.js");vm.createContext(ctx);vm.runInContext(code+'\nglobalThis.setQuickCard=setQuickCard;globalThis.loadQuick=loadQuick;',ctx);
  function button(){const child=slot.children[0];return child.tag==='button'?child:child.children[0].children[0];}
  return {ctx,rail,page,slot,dispatch,warnings,timers,body,fallback,ratingCalls,button,click:()=>button().click(),render:(opts={})=>ctx.setQuickCard(rail,{id:E,label:'Kontynuuj oglądanie',active:true,positionTicks:123456,...opts},serial,'episode'),change:(k,v)=>{if(k==='hash')hash=v;if(k==='uid')uid=v;if(k==='auth')auth=v;if(k==='server')server=v;if(k==='serial')serial=v;if(k==='clock')clock=v;if(k==='pageActive')pageActive=v;},nativeClicks:()=>nativeClicks};
}
(async()=>{
 let f=fixture();await f.ctx.loadQuick(f.page,A,f.rail,1);assert.equal(f.ratingCalls.length,1);assert.equal(f.ratingCalls[0].page,f.page);assert.equal(f.ratingCalls[0].id,A);assert.equal(f.ratingCalls[0].type,'Series');assert.equal(f.ratingCalls[0].g,1);const original=f.button();assert.equal(f.slot.children[0].attrs.is,'emby-itemscontainer');assert.equal(original.parent.attrs['data-id'],E);assert(!f.slot.children[0].hidden);
 // click actual nested content; real delegation receives it once, without a proxy.
 original.children[0].click();f.click();assert.deepEqual(f.dispatch,[{id:E,server:S,type:'Episode',ticks:123456}]);assert.equal(f.fallback.length,0);
 f=fixture();f.ctx.recentEpisode=async()=>({id:E,next_up:true,position_ticks:123456});await f.ctx.loadQuick(f.page,A,f.rail,1);f.click();assert.equal(f.dispatch[0].ticks,0,'NextUp always starts at zero');
 f=fixture();f.ctx.recentEpisode=async()=>null;await f.ctx.loadQuick(f.page,A,f.rail,1);f.click();assert.equal(f.dispatch[0].ticks,0,'first episode starts at zero');
 for(const [key,val] of [['hash',E],['uid',E],['auth',''],['server',E],['pageActive',false]]){f=fixture();f.render();f.change(key,val);f.click();assert.equal(f.dispatch.length,0,key+' stale card must not dispatch');assert.equal(f.fallback.length,0);assert.equal(f.warnings.length,1);}
 f=fixture();f.render();f.change('auth','refreshed');f.change('serial',2);f.click();assert.equal(f.dispatch.length,1,'same active page after token refresh/route bounce must work');
 f=fixture();f.render();f.button().isConnected=false;f.click();assert.equal(f.dispatch.length,0);
 f=fixture({legacy:true});f.render();f.click();assert.deepEqual(f.dispatch,[{id:E,server:S,type:'Episode',ticks:123456}]);
 for(const opts of [{ready:false},{missingServer:true}]){f=fixture(opts);f.render();f.click();f.click();assert.equal(f.dispatch.length,0);assert.deepEqual(f.fallback,[E],'known unavailable native handler uses old exact path once');}
 f=fixture({missingServer:true});f.render();f.change('server',S);f.click();assert.equal(f.dispatch[0].server,S,'server may appear after rendering');
 f=fixture();f.ctx.setQuickCard(f.rail,{id:A,label:'Odtwórz',active:false},1,'native');f.click();assert.equal(f.nativeClicks(),1);assert.equal(f.dispatch.length,0);
 f=fixture();let resolve;f.ctx.getItem=()=>new Promise(r=>{resolve=r;});const pending=f.ctx.loadQuick(f.page,A,f.rail,1);f.change('auth','other');resolve({Type:'Series'});await pending;assert.equal(f.slot.children[0].className,'mf-detail-loading','stale async load cannot render');assert.equal(f.ratingCalls.length,0,'stale async load cannot prepare personal rating');
 const serverCtx={window:{ConnectionManager:{getCurrentServer:()=>({Id:S})},location:{hash:'#/details?id='+A}},client:()=>({}),compact:v=>String(v||'').replace(/-/g,'').toLowerCase(),valid:v=>/^[a-f0-9]{32}$/i.test(String(v||'')),URLSearchParams};vm.createContext(serverCtx);vm.runInContext(serverCode,serverCtx);assert.equal(serverCtx.serverId(),S,'use current server even without serverId in hash');
 console.log('PASS 172: visible bubbling, exact episode and ticks, NextUp/first, stale page/account, token refresh, native legacy, known-unavailable fallback, server resolution');
})().catch(err=>{console.error(err);process.exitCode=1;});
