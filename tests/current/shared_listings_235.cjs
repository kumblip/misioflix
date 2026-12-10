// Real common listing lifecycle and scroll helpers, independent of server queries.
'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const home=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const marks=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/marks.js','utf8');
const native=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/library-scroll.js','utf8');
class Node{
 constructor(tag,cls='',text=''){this.tag=tag;this.className=cls;this.textContent=text;this.attrs={};this.children=[];this.events=new Map();this.dataset={};this.hidden=false;this.disabled=false;this.isConnected=true;this.classList={add(){},remove(){}};}
 setAttribute(k,v){this.attrs[k]=v;} appendChild(n){this.children.push(n);return n;}
 addEventListener(k,v){this.events.set(k,v);} removeEventListener(k,v){if(this.events.get(k)===v)this.events.delete(k);}
 fire(k,target=this){this.events.get(k)?.({target});} remove(){this.isConnected=false;} focus(){this.focused=true;}
}
let instance,closed=0,toggles=0;
const ctx={own:(...x)=>new Node(...x),append:(node,...children)=>{children.forEach(c=>node.appendChild(c));return node;},document:{body:new Node('body')},activeSearch:null,searchModal:null,closeCardInfo(){closed++;},shareDiscardedPosters(){},window:{dispatchEvent(){toggles++;}},Event:class{},IntersectionObserver:class{constructor(cb,opts){this.cb=cb;this.opts=opts;instance=this;}observe(n){this.target=n;}disconnect(){this.stopped=true;}}};
vm.createContext(ctx);vm.runInContext(marks,ctx);ctx.window.MisioFlixMarks=ctx.MisioFlixMarks;
vm.runInContext(home.slice(home.indexOf('  function createListingShell('),home.indexOf('  function catalogGenres(')),ctx);
const shell=ctx.createListingShell('Test',{label:'Accessible name',dialogClass:'variant',overlayClass:'special'});
assert.equal(shell.overlay.children[0],shell.dialog);assert.equal(shell.dialog.children[0],shell.header);assert.equal(shell.dialog.children[1],shell.main);assert.equal(shell.dialog.attrs['aria-modal'],'true');assert.equal(shell.dialog.attrs['aria-label'],'Accessible name');
const opener=new Node('button');const state={overlay:shell.overlay,opener};ctx.mountListing(state,shell.close);assert.equal(ctx.activeSearch,state);assert(shell.close.focused);assert.equal(toggles,1);
const more=new Node('button');Object.assign(shell.main,{scrollTop:0,scrollHeight:1200,clientHeight:400});let calls=0;
const binding=ctx.bindListingFeed(shell.main,more,()=>{calls++;},300);state.cleanup=()=>binding.disconnect();
assert.equal(instance.target,more);assert.equal(instance.opts.root,shell.main);shell.main.fire('scroll');assert.equal(calls,0);shell.main.scrollTop=500;shell.main.fire('scroll');assert.equal(calls,1);
more.disabled=true;instance.cb([{isIntersecting:true}]);assert.equal(calls,1);more.disabled=false;more.hidden=true;shell.main.fire('scroll');assert.equal(calls,1);more.hidden=false;
more.dataset.mfFeedRetry='1';instance.cb([{isIntersecting:true}]);shell.main.fire('scroll');assert.equal(calls,1);more.fire('click');assert.equal(calls,2,'manual retry available');
shell.overlay.fire('click',shell.main);assert.equal(ctx.activeSearch,state,'click inside does not close');shell.overlay.fire('click');assert.equal(ctx.activeSearch,null);assert(instance.stopped);assert(opener.focused);assert.equal(closed,1);assert.equal(toggles,2);instance.cb([{isIntersecting:true}]);more.fire('click');assert.equal(calls,2,'queued event after disconnect ignored');
assert(native.includes('MisioFlixMarks.nearFeedEnd(root,'));assert(native.includes('MisioFlixMarks.observeFeed(sentinel,'));assert(native.includes('verifyNativeQuery(s,client,user)'));assert(native.includes('container.insertAdjacentElement(\'afterend\',pane)'));
for(const f of ['createSearchModal','openWatchlist','openHistory','openPendingMal','openViewingStatistics','openRecommendationListing']){const i=home.indexOf('  function '+f+'('),j=home.indexOf('\n  function ',i+1);assert(home.slice(i,j).includes('createListingShell('),f);}
console.log('PASS shared listing shell, focus, outside click, feed guards, manual retry, observer cleanup, native integration');
