'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const src=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/language-flags.js'),'utf8');
let player=false,token='test-token',seq=0;
const frames=[],timers=new Map(),events=new Map(),docEvents=new Map(),calls=[],cards=[];
const window={ApiClient:{accessToken:()=>token},MisioFlixPlayerActive:()=>player,requestAnimationFrame:fn=>frames.push(fn),
 addEventListener:(name,fn)=>events.set(name,fn),dispatchEvent(){}};
const document={hidden:false,body:{},addEventListener:(name,fn)=>docEvents.set(name,fn),
 querySelector:()=>null,querySelectorAll:s=>s.startsWith('.mf-language-flags:')?[]:cards};
class Card{
 constructor(n){this.id=n.toString(16).padStart(32,'0');this.isConnected=true;this.attrs=new Map([['data-id',this.id]]);this.paints=[];}
 closest(){return null;}matches(s){return s==='.mf-home-poster';}getAttribute(k){return this.attrs.get(k)||null;}
 setAttribute(k,v){this.attrs.set(k,v);}querySelector(){return null;}appendChild(node){this.paints.push(node);}
}
const ctx={window,document,AbortController,Event,CustomEvent:class{constructor(type,options){this.type=type;this.detail=options?.detail;}},
 MutationObserver:class{observe(){}disconnect(){}},
 setTimeout:(fn,ms)=>{const n=++seq;timers.set(n,{fn,ms});return n;},clearTimeout:n=>timers.delete(n),setInterval:()=>1,
 MisioFlixMarks:{flagRow:(_doc,info)=>({info})},
 fetch:(url,opts)=>new Promise(resolve=>calls.push({url,opts,reply:values=>resolve({ok:true,json:async()=>values,headers:{get:()=>null}})}))};
const drain=()=>new Promise(r=>setImmediate(r));
function frame(){assert(frames.length,'scheduled scan');frames.shift()();}
function timer(){const entry=[...timers].find(([,v])=>v.ms<30000);assert(entry,'pending batch timer');timers.delete(entry[0]);entry[1].fn();}
(async()=>{
 cards.push(new Card(1));
 vm.runInNewContext(src,ctx);frame();assert.equal(timers.size,1);
 document.hidden=true;timer();await drain();
 assert.equal(calls.length,0);assert.equal(timers.size,0,'hidden batch remains queued without retries');
 document.hidden=false;docEvents.get('visibilitychange')();frame();timer();
 assert.equal(calls.length,1);calls[0].reply([{id:cards[0].id,pl:'audio'}]);await drain();
 assert.equal(cards[0].paints.length,1);
 cards.push(new Card(2));events.get('hashchange')();frame();player=true;timer();await drain();
 assert.equal(calls.length,1);assert.equal(timers.size,0,'player pauses queued reads');
 player=false;events.get('misioflix-player-returned')();frame();timer();
 assert.equal(calls.length,2);
 document.hidden=true;calls[1].reply([{id:cards[1].id,en:'subtitles'}]);await drain();
 assert.equal(cards[1].paints.length,0,'late read may cache but not paint hidden tab');
 document.hidden=false;docEvents.get('visibilitychange')();frame();await drain();
 assert.equal(cards[1].paints.length,1,'return paints cached response without another network read');
 assert.equal(calls.length,2);
 console.log('PASS language flags: pending batches pause during player/hidden, resume and reuse cached late response');
})().catch(e=>{console.error(e);process.exitCode=1;});
