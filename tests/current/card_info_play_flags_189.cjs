'use strict';
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm'),assert=require('node:assert/strict');
const web=path.join(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web');
const src=fs.readFileSync(path.join(web,'home.js'),'utf8');
const css=fs.readFileSync(path.join(web,'language-flags.css'),'utf8');
const id='a'.repeat(32), episode='b'.repeat(32), uid='c'.repeat(32), server='d'.repeat(32);
class El {
 constructor(tag,cls='',val='') {this.tag=tag;this.className=cls;this.textContent=String(val);this.children=[];this.listeners={};this.attrs={};this.isConnected=true;this.classList={add(){},remove(){}};}
 appendChild(v){this.children.push(v);return v}
 setAttribute(k,v){this.attrs[k]=String(v)}
 addEventListener(k,v){this.listeners[k]=v}
 remove(){this.isConnected=false}
 focus(){}
}
function harness(responses=[],accepted=true){
 const body=new El('body'),calls=[],played=[],warnings=[];let token='token';
 const ctx={own:(...args)=>new El(...args),set:(n,k,v)=>{n.setAttribute(k,v);return n},append:(n,...c)=>{c.forEach(x=>n.appendChild(x));return n},imageFor:()=>'',nativeDetails:i=>'#/details?id='+i,closeSearch(){},document:{body,activeElement:null},
 window:{location:{hash:'#/home'},setTimeout,clearTimeout},AbortController,API:'/MisioFlix/api',currentToken:()=>token,currentUserId:()=>uid,validId:x=>/^[a-f0-9]{32}$/.test(x||''),compactId:x=>String(x||'').replace(/-/g,'').toLowerCase(),
 nativePlayIdentity:(item,i,type,ticks)=>/^[a-f0-9]{32}$/.test(i||'')?{id:i,type,ticks:Math.max(0,Number(ticks)||0),server}:null,
 nativeCardResume:x=>{played.push(x);return accepted},showNativePlaybackWarning:()=>warnings.push(true),fetch:async(url,opt)=>{calls.push(url);assert.match(opt.headers.Authorization,/Token="token"/);const response=responses.shift();if(response instanceof Error)throw response;return {ok:true,json:async()=>response};}};
 vm.createContext(ctx);vm.runInContext(src.slice(src.indexOf('  let cardInfoModal = null;'),src.indexOf('  function sortCatalog(')),ctx);
 const open=(type,positionTicks)=>{ctx.openCardInfo({id,type,positionTicks,title:'Przykład',genres:[]});const overlay=body.children.at(-1),actions=overlay.children[0].children[2].children;return {overlay,actions,watch:actions.find(x=>x.className.includes('info-watch'))}};
 return {ctx,calls,played,warnings,open,setToken:v=>{token=v}};
}
(async()=>{
 let h=harness([[{id,type:'Series',nextItem:episode,nextPosition:12345}]]),m=h.open('Series');
 assert.equal(h.calls.length,0,'opening info must not request playback data');
 assert.deepEqual(m.actions.map(x=>x.textContent),['▶ Oglądaj','Otwórz','Zamknij']);
 await m.watch.listeners.click();assert.equal(h.played.length,1);assert.equal(h.played[0].id,episode);assert.equal(h.played[0].ticks,12345);assert.equal(m.overlay.isConnected,false);
 h=harness([[{id,type:'Season',nextItem:episode,nextPosition:0}]]);m=h.open('Season');await m.watch.listeners.click();assert.equal(h.played[0].id,episode);assert.equal(h.played[0].type,'Episode');
 h=harness([[{id,type:'Movie',positionTicks:345}]]);m=h.open('Movie');await m.watch.listeners.click();assert.equal(h.played[0].ticks,345);assert.equal(h.played[0].id,id);
 h=harness([[],{Id:id,Type:'Movie',UserData:{PlaybackPositionTicks:567}}]);m=h.open('Movie');await m.watch.listeners.click();assert.equal(h.played[0].ticks,567);assert.equal(h.calls.length,2);
 h=harness([[]]);m=h.open('Series');await m.watch.listeners.click();assert.equal(h.played[0].type,'Series','native folder Resume selects first/next when no round exists');
 h=harness([[{id,positionTicks:0}]],false);m=h.open('Movie',999);await m.watch.listeners.click();assert.equal(h.played[0].ticks,0);assert.equal(m.overlay.isConnected,true);assert.equal(m.watch.disabled,false);assert.equal(h.warnings.length,1);
 h=harness([[{id,nextItem:episode,nextPosition:1}]]);m=h.open('Series');const pending=m.watch.listeners.click();h.setToken('new');await pending;assert.equal(h.played.length,0,'no playback after switching accounts');
 h=harness([[{id,nextItem:episode}]]);m=h.open('Series');const playing=m.watch.listeners.click();h.ctx.closeCardInfo();await playing;assert.equal(h.played.length,0,'no playback after closing preview');
 h=harness();m=h.open('BoxSet');assert.equal(m.watch,undefined);assert.equal(h.calls.length,0);
 const resume=src.slice(src.indexOf('  function resumeTile('),src.indexOf('  function paintResume('));
 assert.match(resume,/data-mf-language-id',compactId\(entry\.resumeId\)/);
 const rule=css.match(/\.mf-home-resume-card > \.mf-language-flags\s*\{([^}]+)\}/)[1];assert.match(rule,/flex-direction:row/);assert.match(rule,/left:36px/);assert.match(rule,/top:6px/);
 console.log('PASS 189: preview direct resume, scoped episode, film ticks, native folder fallback, stale account/preview guard and exact-episode horizontal flags');
})().catch(err=>{console.error(err);process.exitCode=1;});
