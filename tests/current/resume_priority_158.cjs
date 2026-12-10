'use strict';
// Updated in 159: use real visible card action, not synthetic controls or event heuristics.
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const src=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const cut=(a,b)=>src.slice(src.indexOf(a),src.indexOf(b,src.indexOf(a)+a.length));
const A='a'.repeat(32),B='b'.repeat(32),S='c'.repeat(32),X='d'.repeat(32);
class El {
 constructor(tag,cls='',txt=''){this.tag=tag;this.className=cls;this.textContent=txt;this.attrs={};this.children=[];this.listeners={};this.style={};this.classList={add:(...names)=>{this.className=[...new Set([...this.className.split(' '),...names])].join(' ')}};}
 setAttribute(k,v){this.attrs[k]=String(v)}
 removeAttribute(k){delete this.attrs[k]}
 appendChild(c){this.children.push(c);c.parent=this;return c}
 addEventListener(k,v){this.listeners[k]=v}
 querySelector(selector){for(const child of this.children){if(selector==='.'+child.className.split(' ')[0])return child;const found=child.querySelector(selector);if(found)return found;}return null;}
 closest(selector){let e=this;while(e){if(selector==='[is="emby-itemscontainer"]'&&e.attrs.is==='emby-itemscontainer')return e;if(selector==='a,button,input,select,textarea,[role="button"],.mf-home-resume-card-actions'&&(['a','button'].includes(e.tag)||e.className.includes('mf-home-resume-card-actions')))return e;e=e.parent;}return null;}
}
class Native extends El{}
class Legacy extends El{attachedCallback(){} detachedCallback(){}}
function harness(upgraded=true){
 let now=10000,token='token',server=S;
 const fallback=[],actions=[];
 const ctx={window:{ApiClient:{serverId:()=>server},customElements:{get:()=>upgraded===true?Native:undefined},location:{hash:'#/home'}},
   owner:'token',currentToken:()=>token,Date:{now:()=>now},resumeData:{items:[],hidden:[]},
   validId:id=>/^[a-f0-9]{32}$/i.test(String(id||'')),compactId:id=>String(id||'').toLowerCase(),
   document:{createElement:(tag,options)=>{if(upgraded==='legacy'&&options&&typeof options==='object')throw new TypeError('toLowerCase');if(upgraded==='legacy'&&options==='emby-itemscontainer')return new Legacy(tag);return options?.is==='emby-itemscontainer'&&upgraded===true?new Native(tag):new El(tag);}},
   own:(...v)=>new El(...v),set:(e,k,v)=>(e.setAttribute(k,v),e),append:(e,...children)=>(children.forEach(c=>e.appendChild(c)),e),
   nativeDetails:id=>'#/details?id='+id,imageFor:()=>'',makePoster:item=>{const a=new El('a','mf-home-poster');a.setAttribute('href','#/details?id='+item.id);return a},
   openCardInfo:()=>actions.push('info'),request:async()=>{},paintResume:()=>{},showNativePlaybackWarning:()=>fallback.push('warning')};
 ctx.MisioFlixMarks=require("../../src/Jellyfin.Plugin.MisioFlix/Web/marks.js");vm.createContext(ctx);vm.runInContext(cut('  function nativeItemsContainer(cls){','  // Pointer-driven mouse / stylus drag')+cut('  function resumeTile(entry,hidden=false){','  function paintResume(){'),ctx);
 function click(target){let stopped=false,prevented=false;const event={target,get defaultPrevented(){return prevented},preventDefault(){prevented=true},stopImmediatePropagation(){stopped=true}};let n=target;while(n&&!stopped){n.listeners.click?.(event);if((n instanceof Native||n instanceof Legacy)&&!stopped&&target.attrs['data-action']==='resume')actions.push({id:target.parent.parent.attrs['data-id'],type:target.parent.parent.attrs['data-type'],ticks:target.parent.parent.attrs['data-positionticks']});n=n.parent;}return {stopped,prevented};}
 El.prototype.click=function(){return click(this)};
 return {ctx,fallback,actions,click,advance:()=>{now+=2000},token:t=>{token=t},server:s=>{server=s}};
}
const series={id:A,serverId:S,type:'Series',title:'Test'},episode={item:series,resumeId:B,resumeType:'Episode',positionTicks:9278574560,progress:47};
{
 const h=harness(),c=h.ctx,rail=c.nativeItemsContainer('mf-home-resume-items'),card=c.resumeTile(episode);rail.appendChild(card);
 const [poster,play]=card.children[0].children;assert.equal(card.tag,'div');assert.equal(rail.attrs.is,'emby-itemscontainer');assert(rail instanceof Native);assert.equal(card.attrs['data-id'],B);assert.equal(card.attrs['data-serverid'],S);assert.equal(card.attrs['data-type'],'Episode');assert.equal(card.attrs['data-isfolder'],'false');assert.equal(card.attrs['data-positionticks'],'9278574560');assert.equal(play.attrs['data-action'],'resume');assert.equal(play.attrs.tabindex,'-1');assert.equal(play.attrs['aria-hidden'],'true');assert.equal(play.attrs['data-id'],undefined);assert.equal(poster.attrs.href,undefined);assert.equal(card.children[2].attrs.href,'#/details?id='+A);
 h.click(poster);assert.deepEqual(h.actions,[{id:B,type:'Episode',ticks:'9278574560'}]);assert.equal(h.fallback.length,0);
 h.click(card.children[1]);assert.equal(h.actions.length,1); // same duplicate guard as explicit Play
 h.advance();h.click(card.children[1].children[0]);assert.equal(h.actions.length,2);
 h.advance();h.click(card);assert.equal(h.actions.length,3);
 h.advance();const infoClick=h.click(card.children[2]);assert.equal(infoClick.stopped,true);assert.equal(infoClick.prevented,false);assert.equal(h.actions.length,3); // info remains a link
 h.click(card.children[3]);assert.equal(h.actions.length,3); // action area must never play
 h.click(play);assert.equal(h.actions.length,4);assert.equal(c.window.location.hash,'#/home');
 h.click(play);assert.equal(h.actions.length,4);h.advance();c.resumeData.items=[{...episode,positionTicks:456}];h.click(play);assert.equal(h.actions[4].ticks,'456');
 h.advance();h.token('changed');h.click(play);assert.equal(h.actions.length,5);h.token('token');h.server(X);h.click(play);assert.equal(h.actions.length,5);
}
{
 const h=harness(),c=h.ctx,rail=c.nativeItemsContainer('mf-home-resume-items'),card=c.resumeTile(episode,true);rail.appendChild(card);
 const actions=card.children[3]; // exercise actual buttons without side effects in the fixture
 for(const action of actions.children){action.listeners.click=()=>{};h.click(action);}
 assert.equal(h.actions.length,0);
 let prevented=false;card.listeners.keydown({target:card,key:'Enter',repeat:false,preventDefault(){prevented=true}});assert(prevented);assert.equal(h.actions.length,1);
 h.advance();card.listeners.keydown({target:card,key:' ',repeat:true,preventDefault(){}});assert.equal(h.actions.length,1);
 card.listeners.keydown({target:card.children[2],key:'Enter',repeat:false,preventDefault(){}});assert.equal(h.actions.length,1);
 h.click(card.children[1].children[2]);assert.equal(h.actions.length,2); // progress bar
}
{
 const h=harness(),c=h.ctx,rail=c.nativeItemsContainer('mf-home-shelf-scroll');const card=c.makeCard(series);rail.appendChild(card);
 const [poster,play]=card.children[0].children;assert.equal(poster.tag,'a');assert.equal(play.tag,'button');assert.equal(card.attrs['data-isfolder'],'true');assert.equal(card.attrs['data-positionticks'],undefined);h.click(poster);assert.equal(h.actions.length,0);h.click(play);assert.equal(h.actions[0].id,A);assert.equal(h.actions[0].type,'Series');
 const collection=c.makeCard({...series,type:'BoxSet'});assert.equal(collection.children[0].tag,'a');assert.equal(collection.attrs['data-id'],undefined);
}
{
 const h=harness(false),c=h.ctx,rail=c.nativeItemsContainer('mf-home-resume-items'),card=c.resumeTile({...episode,nextUp:true});rail.appendChild(card);
 assert.equal(card.attrs['data-positionticks'],undefined);h.click(card.children[0].children[1]);assert.deepEqual(h.fallback,['warning']);assert.equal(c.window.location.hash,'#/home');assert.equal(h.actions.length,0);
}
{
 const h=harness('legacy'),c=h.ctx,rail=c.nativeItemsContainer('mf-home-shelf-scroll'),card=c.makeCard(series);rail.appendChild(card);assert(rail instanceof Legacy);h.click(card.children[0].children[1]);assert.equal(h.actions[0].id,A);assert.equal(c.window.location.hash,'#/home');assert.equal(h.fallback.length,0);
}
{
 const h=harness(false),c=h.ctx,rail=c.nativeItemsContainer('mf-home-shelf-scroll'),card=c.makeCard(series);rail.appendChild(card);
 h.click(card.children[0].children[1]);assert.deepEqual(h.fallback,['warning']);assert.equal(c.window.location.hash,'#/home');assert.equal(h.actions.length,0);
}
console.log('PASS 161: whole resume card delegates to native Play, info/actions excluded, exact identity/ticks, duplicate/account/server guards, collections excluded');
