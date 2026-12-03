'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
const src=fs.readFileSync(path.resolve(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web/details.js'),'utf8');
const a=src.indexOf('  // A personal rating belongs'),b=src.indexOf('  // v0.4.98:',a);assert(a>=0&&b>a);
class Element {
 constructor(tag,cls,text){this.tag=tag;this.className=cls||'';this.textContent=text??'';this.children=[];this.handlers={};this.parentElement=null;this.value='';this.disabled=false;}
 setAttribute(){} addEventListener(name,fn){this.handlers[name]=fn;} append(...els){for(const e of els){e.parentElement=this;this.children.push(e);}}
 prepend(e){e.remove();e.parentElement=this;this.children.unshift(e);} remove(){if(this.parentElement)this.parentElement.children=this.parentElement.children.filter(x=>x!==this);this.parentElement=null;}
}
const id='a'.repeat(32), uid='b'.repeat(32), row=new Element('div'),year=new Element('span','','2003');row.append(year);
let route=id,owner=uid,eligible=true,initial=null,calls=[],reads=0,fail=false,mismatch=false,hasRow=true,readFail=false;
const page={isConnected:true,querySelector(q){return q==='.mf-detail-personal-rating'?row.children.find(e=>e.className.includes('mf-detail-personal-rating')):hasRow&&q.includes('.itemMiscInfo-primary')?row:null;}};
const create=(...args)=>new Element(...args);
const ratingEvents=[];globalThis.window={dispatchEvent:e=>ratingEvents.push(e)};
globalThis.CustomEvent=class {constructor(type,options){this.type=type;this.detail=options.detail;}};
const api=new Function('create','serverId','compact','userId','token','itemRoute','activeDetailsPage','fetch','headers','API',`let generation=1,ratingContext=null;${src.slice(a,b)};return {preparePersonalRating,mountPersonalRating,clearPersonalRating,createPersonalRating};`)(create,()=> 'server',x=>x,()=>owner,()=> 'token',()=>route,()=>page,async(url,options)=>{if(options.method!=='POST'){reads++;return {ok:!readFail,json:async()=>({eligible,rating:initial})};}calls.push({url,options});return {ok:!fail,status:fail?500:200,json:async()=>({rating:mismatch?1:JSON.parse(options.body).rating})};},()=>({Authorization:'token'}),'/MisioFlix/api');
(async()=>{
 for(const type of ['BoxSet','Folder','Person'])await api.preparePersonalRating(page,{Type:type},id,1);
 assert.equal(row.children.length,1);assert.equal(reads,0);
 eligible=false;for(const type of ['Movie','Series','Season','Episode'])await api.preparePersonalRating(page,{Type:type},id,1);
 assert.equal(row.children.length,1);assert.equal(reads,4);
 eligible=true;readFail=true;await api.preparePersonalRating(page,{Type:'Movie'},id,1);assert.equal(row.children.length,1);readFail=false;
 for(const type of ['Movie','Season','Episode']){await api.preparePersonalRating(page,{Type:type},id,1);assert.equal(row.children.length,2);api.clearPersonalRating(page);}
 hasRow=false;initial=8;await api.preparePersonalRating(page,{Type:'Series'},id,1);assert.equal(row.children.length,1);
 hasRow=true;api.mountPersonalRating(page);
 assert.equal(row.children[1],year);const node=row.children[0];const [select,save,notice]=node.children;
 assert.equal(select.value,'8');assert.equal(save.disabled,true);
 assert.deepEqual(select.children.filter(x=>!x.disabled).map(x=>Number(x.value)),[1,2,3,4,5,6,7,8,9,10]);
 await api.preparePersonalRating(page,{Type:'Series'},id,1);assert.equal(row.children.length,2);
 select.value='9';select.handlers.change();assert.equal(save.disabled,false);assert.equal(calls.length,0);
 fail=true;await save.handlers.click();assert.equal(save.disabled,false);assert.match(notice.textContent,/Nie zapisano/);
 fail=false;mismatch=true;await save.handlers.click();assert.match(notice.textContent,/Nie zapisano/);
 mismatch=false;await save.handlers.click();assert.equal(notice.textContent,'Zapisano');assert.equal(save.disabled,true);
 assert.deepEqual(ratingEvents.map(e=>({type:e.type,detail:e.detail})),[{type:'misioflix-personal-rating-changed',detail:{id,rating:9}}]);
 assert.equal(calls.at(-1).url,`/MisioFlix/api/item/${id}/rating`);assert.deepEqual(JSON.parse(calls.at(-1).options.body),{rating:9});
 select.value='10';select.handlers.change();owner='other';await save.handlers.click();assert.equal(calls.length,3,'old account must not submit');
 owner=uid;
 const popup=api.createPersonalRating({id,owner:'server:'+uid+':token',isCurrent:()=>true},9);
 const [popupSelect,popupSave]=popup.children;popupSelect.value='7';popupSelect.handlers.change();await popupSave.handlers.click();
 assert.equal(select.value,'7','confirmed popup save must immediately update existing details');assert.equal(save.disabled,true);
 api.clearPersonalRating(page);assert.equal(row.children.length,1);
 initial=0;await api.preparePersonalRating(page,{Type:'Movie'},id,1);assert.equal(row.children[0].children[0].value,'');
 api.clearPersonalRating(page);initial=7.5;await api.preparePersonalRating(page,{Type:'Movie'},id,1);assert.equal(row.children[0].children[0].value,'7.5');
 console.log('PASS 185: library-role eligibility, strict native row, local season/episode, confirmed save, errors, owner guard, no duplicate control');
})().catch(err=>{console.error(err);process.exitCode=1;});
