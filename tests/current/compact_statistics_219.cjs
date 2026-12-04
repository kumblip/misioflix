const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict');
const web='src/Jellyfin.Plugin.MisioFlix/Web/',home=fs.readFileSync(web+'home.js','utf8'),css=fs.readFileSync(web+'theme.css','utf8');
const source=home.slice(home.indexOf('  function createListingShell('),home.indexOf('  function closeSearch(){'))+home.slice(home.indexOf('  function viewingTime('),home.indexOf('  let legendDialog=null;'));
class Node {
  constructor(tag,cls='',value=''){this.tag=tag;this.className=cls;this.textContent=String(value);this.children=[];this.attrs={};this.events={};this.isConnected=true;this.style={setProperty:(k,v)=>this.style[k]=v};this.classList={add(){}};}
  appendChild(n){this.children.push(n);return n} setAttribute(k,v){this.attrs[k]=v} addEventListener(k,v){this.events[k]=v} replaceChildren(...nodes){this.children=nodes} focus(){};
}
const root=new Node('body');let lastRequest='';const calls=[];
const data={startedAt:'2026-12-04T12:35:51Z',seconds:3600,movies:1,episodes:2,seasons:3,series:4,anime:5,rewatches:6,rated:7,average:8,activity:Array.from({length:31},(_,i)=>({label:'day '+i,seconds:i*100})),genres:Array.from({length:12},(_,i)=>({name:'genre '+i,seconds:1200-i*100}))};
const env={homeRoot:root,epoch:1,activeSearch:null,searchModal:null,currentToken:()=> 't',currentUserId:()=> 'u',isCurrent:()=>true,closeSearch(){},document:{body:root},window:{dispatchEvent(){}},Event:class{},own:(...args)=>new Node(...args),append:(node,...children)=>{children.forEach(c=>node.appendChild(c));return node;},request:async url=>{lastRequest=url;calls.push(url);return data;}};
vm.createContext(env);vm.runInContext(source+'\nopenViewingStatistics();',env);
const descendants=(n)=>[n,...n.children.flatMap(descendants)];const byClass=(c)=>descendants(root).filter(n=>n.className.split(' ').includes(c));
(async()=>{
 await new Promise(resolve=>setImmediate(resolve));
 assert.equal(byClass('mf-viewing-stat-cell').length,9);assert.equal(byClass('mf-viewing-stats-chart').length,2);assert.equal(byClass('mf-viewing-stats-column').length,31);
 const disclosures=byClass('mf-viewing-stats-more');assert.equal(disclosures.length,2);assert.equal(disclosures[0].children.length,32);assert.equal(disclosures[1].children.length,9);
 assert.equal(byClass('mf-viewing-stats-actions')[0].children[0].textContent,'Odśwież');assert.equal(calls.length,1);
 const month=descendants(root).find(n=>n.tag==='button'&&n.textContent==='Miesiąc');month.events.click();await new Promise(resolve=>setImmediate(resolve));assert(lastRequest.includes('period=month&kind=all'));assert.equal(month.attrs['aria-pressed'],'true');
 data.seconds=0;data.activity=[{label:'empty',seconds:0}];data.genres=[];byClass('mf-viewing-stats-actions')[0].children[0].events.click();await new Promise(resolve=>setImmediate(resolve));assert.equal(byClass('mf-viewing-stat-cell').length,9);assert.equal(byClass('mf-viewing-stats-chart').length,2);assert.equal(byClass('mf-viewing-stats-column').length,0);
 assert(css.includes('.mf-viewing-dialog .mf-viewing-stats-grid{grid-template-columns:repeat(3,minmax(0,1fr))'));assert(css.includes('.mf-viewing-dialog{box-sizing:border-box;width:min(760px,100%);height:auto;max-height:90dvh'));
 console.log('PASS 219: compact nine metrics, complete expandable chart data, filters, refresh, empty data, scoped CSS');
})().catch(err=>{console.error(err);process.exitCode=1;});
