'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const src=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
const editor=src.slice(src.indexOf('  function customEditor('),src.indexOf('  function openGenrePicker('));
assert(editor.includes('append(top,topLine,result,examples)'));
assert(editor.includes('append(editor,top,basics)'));
const start=editor.indexOf('    let previewRun=0'),end=editor.indexOf("    save.addEventListener('click'",start);
assert(start>=0&&end>start);
function element(){return {textContent:'',disabled:false,events:{},isConnected:true,addEventListener(e,fn){this.events[e]=fn;}};}
const d={name:'',kinds:['anime'],ranges:{},genres:{and:[]},sort:'random'},preview=element(),result=element(),examples=element(),panel=element(),requests=[];
const facts={byId:new Map(Array.from({length:9},(_,i)=>[String(i),{title:'Tytuł '+i}]))};
const ctx={d,preview,result,examples,editor:panel,serial:1,isCurrent:()=>true,customNumber:x=>x??null,customRanges:[],recommendationWatchMode:'all',recommendationWatchSnapshot:null,carouselFacts:()=>new Promise((resolve,reject)=>requests.push({resolve,reject})),customFiltered:(def,f)=>Array.from(f.byId.keys()).slice(0,def.genres.and.length?2:9).map(id=>({id})),customOrdered:x=>x,compactId:x=>x};
vm.runInNewContext(editor.slice(start,end),ctx);
(async()=>{
const first=preview.events.click(),second=preview.events.click();assert.equal(preview.disabled,false);assert.equal(requests.length,2);assert.match(result.textContent,/Pobieranie/);
requests[1].resolve(facts);await second;assert.equal(result.textContent,'Pasuje: 9 pozycji');assert.match(examples.textContent,/Podgląd \(5 z 9\)/);assert(!examples.textContent.includes('Tytuł 5'));
requests[0].reject(new Error('old'));await first;assert.equal(result.textContent,'Pasuje: 9 pozycji');
d.genres.and=['fantasy'];panel.events.click();assert.match(result.textContent,/Zmieniono warunki/);assert.equal(examples.textContent,'');
const third=preview.events.click();requests[2].resolve(facts);await third;assert.equal(result.textContent,'Pasuje: 2 pozycji');
const fourth=preview.events.click();d.genres.and=[];panel.events.change();requests[3].resolve(facts);await fourth;assert.match(result.textContent,/Zmieniono warunki/);
const failed=preview.events.click();requests[4].reject(new Error('network'));await failed;assert.match(result.textContent,/Nie udało/);assert.equal(preview.disabled,false);
const empty=preview.events.click();requests[5].resolve({byId:new Map()});await empty;assert.equal(result.textContent,'Pasuje: 0 pozycji');assert.equal(examples.textContent,'');
d.kinds=[];await preview.events.click();assert.match(result.textContent,/Wybierz przynajmniej/);assert.equal(requests.length,6);
console.log('PASS 221: total before sample, preview without name, repeat, invalidation, stale reply, failure and empty results');
})().catch(err=>{console.error(err);process.exitCode=1;});
