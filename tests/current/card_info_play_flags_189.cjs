'use strict';
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm'),assert=require('node:assert/strict');
const web=path.join(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web');
const src=fs.readFileSync(path.join(web,'home.js'),'utf8');
const css=fs.readFileSync(path.join(web,'language-flags.css'),'utf8');
const id='a'.repeat(32), episode='b'.repeat(32), uid='c'.repeat(32), server='d'.repeat(32), season='e'.repeat(32);
class El {
 constructor(tag,cls='',val='') {this.tag=tag;this.className=cls;this.textContent=String(val);this.children=[];this.listeners={};this.attrs={};this.isConnected=true;this.classList={add(){},remove(){}};this.disabled=false;}
 appendChild(v){this.children.push(v);v.parentNode=this;return v}
 setAttribute(k,v){this.attrs[k]=String(v)}
 removeAttribute(k){delete this.attrs[k]}
 addEventListener(k,v){(this.listeners[k]??=[]).push(v)}
 remove(){this.isConnected=false}
 focus(){}
 dispatchClick(){if(this.disabled)return null;const e={target:this,defaultPrevented:false,stopped:false,preventDefault(){this.defaultPrevented=true},stopPropagation(){this.stopped=true},stopImmediatePropagation(){this.stopped=true}};for(let n=this;n&&!e.stopped;n=n.parentNode)for(const cb of n.listeners.click||[]){cb(e);if(e.stopped)break;}return e}
}
function harness(responses=[],{ready=true,consume=true,saved=[],fallback=true}={}){
 const body=new El('body'),calls=[],played=[],warnings=[],fallbacks=[],timers=[];let token='token',clock=10000;
 const ctx={own:(...args)=>new El(...args),set:(n,k,v)=>{n.setAttribute(k,v);return n},append:(n,...c)=>{c.forEach(x=>n.appendChild(x));return n},imageFor:()=>'',nativeDetails:i=>'#/details?id='+i,closeSearch(){},document:{body,activeElement:null},
 window:{location:{hash:'#/home'},setTimeout:(fn,delay)=>{const t={fn,delay,cancelled:false};timers.push(t);return t},clearTimeout:t=>{t.cancelled=true},...(fallback?{MisioFlixPlayItem:async i=>{fallbacks.push(i);return true}}:{})},AbortController,API:'/MisioFlix/api',currentToken:()=>token,loadWatchlist:async()=>[],currentUserId:()=>uid,validId:x=>/^[a-f0-9]{32}$/.test(x||''),compactId:x=>String(x||'').replace(/-/g,'').toLowerCase(),
 Date:{now:()=>clock},nativePlayUntil:0,resumeData:{items:saved,hidden:[]},
 nativePlayIdentity:(item,i,type,ticks)=>/^[a-f0-9]{32}$/.test(i||'')?{id:i,type,ticks:Math.max(0,Number(ticks)||0),server}:null,
 nativeItemsContainer:cls=>{const el=new El('div',cls);el.setAttribute('is','emby-itemscontainer');if(ready&&consume)el.addEventListener('click',event=>{const card=event.target.parentNode;assert.equal(event.target.attrs['data-action'],'resume');played.push({id:card.attrs['data-id'],type:card.attrs['data-type'],ticks:Number(card.attrs['data-positionticks']||0)});event.preventDefault();event.stopPropagation()});return el;},
 nativeContainerReady:()=>ready,createNativeElement:tag=>new El(tag),stampNativePlayCard:(el,x)=>{el.setAttribute('data-id',x.id);el.setAttribute('data-type',x.type);el.setAttribute('data-serverid',x.server);if(x.ticks)el.setAttribute('data-positionticks',x.ticks);else el.removeAttribute('data-positionticks')},
 nativeCardResume:()=>{throw Error('Hidden bridge must never be used by the preview')},showNativePlaybackWarning:()=>warnings.push(true),console,
 fetch:async(url,opt)=>{calls.push(url);assert.match(opt.headers.Authorization,/Token="token"/);const response=responses.shift();if(response instanceof Error)throw response;return {ok:true,json:async()=>response};}};
 ctx.MisioFlixMarks=require("../../src/Jellyfin.Plugin.MisioFlix/Web/marks.js");vm.createContext(ctx);vm.runInContext(src.slice(src.indexOf('  let cardInfoModal = null;'),src.indexOf('  function sortCatalog(')),ctx);
 const open=(type,positionTicks,itemId=id)=>{ctx.openCardInfo({id:itemId,type,positionTicks,title:'Przykład',genres:[]});const overlay=body.children.at(-1),actions=overlay.children[0].children[2].children;return {overlay,actions,watch:actions[0]?.children[0]?.children[0]}};
 const flush=()=>new Promise(resolve=>setImmediate(resolve));
 const tick=delay=>{clock+=delay;for(const t of timers.splice(0)){if(!t.cancelled&&t.delay<=delay)t.fn();else if(!t.cancelled)timers.push(t)}};
 return {ctx,calls,played,warnings,fallbacks,open,flush,tick,setToken:v=>{token=v}};
}
(async()=>{
 let h=harness([[{id,type:'Series',nextItem:episode,nextPosition:12345}]]),m=h.open('Series');
 assert.equal(m.watch.disabled,true,'unresolved playback is not clickable');assert.equal(m.watch.dispatchClick(),null);assert.equal(h.played.length,0);
 await h.flush();assert.equal(h.calls.length,1);assert.equal(m.watch.disabled,false);assert.equal(m.actions[0].attrs.is,'emby-itemscontainer');assert.equal(m.actions[1].textContent,'Otwórz');assert.equal(m.actions[2].textContent,'Zamknij');
 assert.equal(m.watch.dispatchClick().defaultPrevented,true);assert.equal(h.played.length,1);assert.equal(h.played[0].id,episode);assert.equal(h.played[0].ticks,12345);assert.equal(m.overlay.isConnected,true,'do not close before playback navigation');
 m.watch.dispatchClick();assert.equal(h.played.length,1,'no duplicate playback');h.tick(0);assert.equal(m.watch.disabled,true);h.tick(8000);assert.equal(m.watch.disabled,false);assert.equal(h.warnings.length,1);assert.equal(h.fallbacks.length,0,'no fallback after a native action');
 h=harness([[{id,type:'Season',nextItem:episode,nextPosition:0}]]);m=h.open('Season');await h.flush();m.watch.dispatchClick();assert.equal(h.played[0].id,episode);assert.equal(h.played[0].type,'Episode');
 h=harness([[{id,type:'Movie',positionTicks:345}]]);m=h.open('Movie');await h.flush();m.watch.dispatchClick();assert.equal(h.played[0].ticks,345);assert.equal(h.played[0].id,id);
 h=harness([[],{Id:id,Type:'Movie',UserData:{PlaybackPositionTicks:567}}]);m=h.open('Movie');await h.flush();m.watch.dispatchClick();assert.equal(h.played[0].ticks,567);assert.equal(h.calls.length,2);
 h=harness([[],{Items:[{Id:episode,Type:'Episode',SeriesId:id,UserData:{PlaybackPositionTicks:987}}]}]);m=h.open('Series');await h.flush();m.watch.dispatchClick();assert.equal(h.played[0].id,episode);assert.equal(h.played[0].ticks,987);assert.match(h.calls[1],/Shows\/NextUp\?SeriesId=/);
 h=harness([[],{SeriesId:id},{Items:[{Id:episode,Type:'Episode',SeriesId:id,SeasonId:season,UserData:{PlaybackPositionTicks:99}}]}]);m=h.open('Season',0,season);await h.flush();m.watch.dispatchClick();assert.equal(h.played[0].id,episode);
 h=harness([[],{Items:[]}]);m=h.open('Series');await h.flush();m.watch.dispatchClick();assert.equal(h.played[0].type,'Series','native folder selects first episode if no next-up exists');
 h=harness([[]],{saved:[{item:{id},resumeType:'Episode',resumeId:episode,positionTicks:15}]});m=h.open('Series');await h.flush();m.watch.dispatchClick();assert.equal(h.played[0].ticks,15);assert.equal(h.calls.length,1,'reuse existing resume data');
 h=harness([[{id,positionTicks:0}]],{ready:false});m=h.open('Movie',999);await h.flush();m.watch.dispatchClick();await h.flush();assert.equal(h.fallbacks[0],id);assert.equal(h.played.length,0);assert.equal(m.overlay.isConnected,false);
 h=harness([[{id,positionTicks:0}]],{consume:false});m=h.open('Movie');await h.flush();m.watch.dispatchClick();h.tick(0);assert.equal(h.warnings.length,1);assert.equal(h.fallbacks.length,0);assert.equal(m.overlay.isConnected,true);
 h=harness([[{id,nextItem:episode,nextPosition:1}]]);m=h.open('Series');h.setToken('new');await h.flush();assert.equal(m.watch.disabled,true);assert.equal(h.played.length,0,'no playback after switching accounts');
 h=harness([[{id,nextItem:episode}]]);m=h.open('Series');h.ctx.closeCardInfo();await h.flush();assert.equal(m.watch.disabled,true);assert.equal(h.played.length,0,'no playback after closing preview');
 h=harness();m=h.open('BoxSet');assert.equal(m.watch,undefined);assert.equal(h.calls.length,0);
 const resume=src.slice(src.indexOf('  function resumeTile('),src.indexOf('  function paintResume('));
 assert.match(resume,/data-mf-language-id',compactId\(entry\.resumeId\)/);
 const rule=css.match(/\.mf-home-resume-card > \.mf-language-flags\s*\{([^}]+)\}/)[1];assert.match(rule,/flex-direction:row/);assert.match(rule,/grid-column:3/);assert.match(rule,/grid-row:1/);
 assert.ok(!src.includes('-1.7-2.1-3-4.8-4Z'),'invalid cubic SVG path removed');
 console.log('PASS 190: genuine native popup click, exact episode/ticks, NextUp, fallback, no duplicate or premature close, account guard and flags');
})().catch(err=>{console.error(err);process.exitCode=1;});
