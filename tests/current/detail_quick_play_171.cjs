'use strict';
const assert=require('node:assert/strict');
const fs=require('node:fs');
const path=require('node:path');
const vm=require('node:vm');
const source=fs.readFileSync(path.join(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web/details.js'),'utf8');
const code=source.slice(source.indexOf('  function quickEpisodeResume(identity)'),source.indexOf('  // The primary details'));
const A='a'.repeat(32), E='b'.repeat(32), S='c'.repeat(32), U='d'.repeat(32);
function fixture({home=true,ready=true}={}){
  let hash=A,uid=U,auth='token',server=S,clock=1000,serial=1,dispatch=[],warnings=[],timers=[],nativeClicks=0;
  class Node {
    constructor(tag){this.tag=tag;this.attrs={};this.children=[];this.style={};this.isConnected=true;this.classList={add(){}};this.events={};}
    setAttribute(k,v){this.attrs[k]=String(v);}
    append(...n){for(const c of n){c.parent=this;this.children.push(c);}}
    appendChild(n){this.append(n);return n;}
    replaceChildren(...n){for(const c of this.children)c.isConnected=false;this.children=[];this.append(...n);}
    addEventListener(k,f){this.events[k]=f;}
    remove(){this.isConnected=false;if(this.parent)this.parent.children=this.parent.children.filter(x=>x!==this);}
    set innerHTML(html){this.firstElementChild=make(html.startsWith('<button')?'button':'div',html.includes('emby-itemscontainer')?'emby-itemscontainer':'');}
    click(){if(this.events.click)this.events.click({preventDefault(){},stopPropagation(){}});else{
      const card=this.parent.parent;dispatch.push({id:card.attrs['data-id'],server:card.attrs['data-serverid'],type:card.attrs['data-type'],ticks:Number(card.attrs['data-positionticks']||0)});
      assert.equal(this.attrs['data-action'],'resume');assert.equal(card.attrs['data-isfolder'],'false');assert.equal(card.parent.hidden,true);
    }}
  }
  class Native extends Node{}
  function make(tag,opts){return ready&&(opts==='emby-itemscontainer'||opts?.is==='emby-itemscontainer')?new Native(tag):new Node(tag);}
  const body=new Node('body');const append=body.append.bind(body);body.append=(...n)=>{append(...n);for(const x of n)if(x.className==='mf-home-play-warning')warnings.push(x);};
  const slot=new Node('div'),rail=new Node('div');rail.querySelector=()=>slot;
  const page=new Node('div');page.dataset={};
  const window={location:{get hash(){return '#/details?id='+hash},set hash(v){throw Error('must not navigate: '+v)}},customElements:{get:()=>ready?Native:undefined},setTimeout:f=>timers.push(f)};
  if(home)window.MisioFlixNativeCardResume=i=>{dispatch.push({...i});return ready;};
  const ctx={window,document:{body,createElement:make},create:(tag,cls,text)=>{const n=make(tag);n.className=cls;n.textContent=text;return n;},valid:v=>/^[a-f0-9]{32}$/i.test(v),compact:v=>String(v||'').replace(/-/g,'').toLowerCase(),itemRoute:()=>hash,userId:()=>uid,token:()=>auth,serverId:()=>server,Date:{now:()=>clock},get generation(){return serial;},activeDetailsPage:()=>page,nativePlayButton:()=>({click(){nativeClicks++;}}),getItem:async()=>({Type:'Series'}),syncAnimeDetailsControls(){},recentEpisode:async()=>({id:E,season:1,episode:2,next_up:false,position_ticks:123456,progress_percent:42}),firstEpisode:async()=>({Id:E,ParentIndexNumber:1,IndexNumber:1}),console};
  vm.createContext(ctx);vm.runInContext(code+'\nglobalThis.setQuickCard=setQuickCard;globalThis.loadQuick=loadQuick;',ctx);
  return {ctx,rail,page,slot,dispatch,warnings,timers,body,click:()=>slot.children[0].click(),render:(opts={})=>ctx.setQuickCard(rail,{id:E,label:'Kontynuuj oglądanie',active:true,positionTicks:123456,...opts},serial,'episode'),change:(k,v)=>{if(k==='hash')hash=v;if(k==='uid')uid=v;if(k==='auth')auth=v;if(k==='server')server=v;if(k==='serial')serial=v;if(k==='clock')clock=v;},nativeClicks:()=>nativeClicks};
}
(async()=>{
 let f=fixture();await f.ctx.loadQuick(f.page,A,f.rail,1);f.click();f.click();assert.deepEqual(f.dispatch,[{id:E,server:S,type:'Episode',ticks:123456}]);
 f=fixture();f.ctx.recentEpisode=async()=>({id:E,next_up:true,position_ticks:123456});await f.ctx.loadQuick(f.page,A,f.rail,1);f.click();assert.equal(f.dispatch[0].ticks,0,'NextUp always starts at zero');
 f=fixture();f.ctx.recentEpisode=async()=>null;await f.ctx.loadQuick(f.page,A,f.rail,1);f.click();assert.equal(f.dispatch[0].ticks,0,'first episode starts at zero');
 for(const [key,val] of [['hash',E],['uid',E],['auth','other'],['server',E],['serial',2]]){f=fixture();f.render();f.change(key,val);f.click();assert.equal(f.dispatch.length,0,key+' stale card must not dispatch');}
 f=fixture();f.render();f.slot.children[0].isConnected=false;f.click();assert.equal(f.dispatch.length,0);
 f=fixture({home:false});f.render();f.click();f.click();assert.deepEqual(f.dispatch,[{id:E,server:S,type:'Episode',ticks:123456}]);assert.equal(f.body.children.length,1);f.timers.forEach(cb=>cb());assert.equal(f.body.children.length,0,'bridge cleaned up');
 f=fixture({home:false,ready:false});f.render();f.click();assert.equal(f.dispatch.length,0);assert.equal(f.warnings.length,1);assert.equal(f.body.children.length,1,'only warning remains');
 f=fixture({ready:false});f.render();f.click();assert.equal(f.warnings.length,1,'no navigation on bridge failure');
 f=fixture();f.ctx.setQuickCard(f.rail,{id:A,label:'Odtwórz',active:false},1,'native');f.click();assert.equal(f.nativeClicks(),1);assert.equal(f.dispatch.length,0);
 f=fixture();let resolve;f.ctx.getItem=()=>new Promise(r=>{resolve=r;});const pending=f.ctx.loadQuick(f.page,A,f.rail,1);f.change('auth','other');resolve({Type:'Series'});await pending;assert.notEqual(f.slot.children[0].tag,'button','stale async load cannot render');
 console.log('PASS 171: direct exact episode, resume ticks, NextUp/first, stale session, double click, Home disabled, unavailable native bridge, existing native movie action');
})().catch(err=>{console.error(err);process.exitCode=1;});
