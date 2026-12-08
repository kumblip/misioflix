const assert=require('node:assert/strict');const path=require('node:path');
const appearance=require('../../src/Jellyfin.Plugin.MisioFlix/Web/appearance.js');
(async()=>{
const {bindAppearance,AppearanceBoundLab}=await import('../../experiments/card-engine/appearance-bound.mjs');
const views=['phonePortrait','phoneLandscape','tablet','desktop'],categories=['libraryRail','libraryPopup','proposalRail','proposalPopup','library'];
const state=appearance.normalize({templates:[]});const opts={width:160,height:240,themeRevision:'theme260',fontRevision:'fonts1'};
function context(view,category){const settings=appearance.settings(state,view,category);return {view,category,ready:true,settings,geometry:appearance.dimensions(view,category,settings),dpr:1.25};}
const keys=new Set();for(const view of views)for(const category of categories){const c=context(view,category),base=bindAppearance(c,opts);keys.add(base.revision);for(const [k,v] of [['tile',130],['orientation','horizontal'],['showflagPl',false],['roundMode','off'],['frame',150],['descriptionLines',1],['showinfo',false]]){const changed={...c,settings:{...c.settings,[k]:v}};assert.notEqual(bindAppearance(changed,opts).revision,base.revision,k);}assert.notEqual(bindAppearance({...c,dpr:2},opts).revision,base.revision);}
assert.equal(keys.size,20);assert.throws(()=>bindAppearance({...context(views[0],categories[0]),ready:false},opts));
let allowed=true,revision='r1',scope='server/user',calls=0,rendered=0,release;const events=new EventTarget();let ctx=context('desktop','library');
const lab=new AppearanceBoundLab({context:()=>ctx,authorize:async id=>{calls++;return allowed?{scope,model:{id,revision},commands:[]}:null;},events,runtimeFactory:()=>({async render(){rendered++;return new Blob(['png']);},async dispose(){}})});
const x=await lab.prepare('id','library',opts);assert.equal(x.parityVerified,false);assert.equal(calls,2);assert.equal(rendered,1);
allowed=false;await assert.rejects(lab.prepare('id','library',opts),/Not authorized/);assert.equal(rendered,1);allowed=true;
ctx={...ctx,settings:{...ctx.settings,tile:120}};events.dispatchEvent(new Event('misioflix-appearance-changed'));const y=await lab.prepare('id','library',opts);assert.notEqual(x.layout.revision,y.layout.revision);
await lab.dispose();await assert.rejects(lab.prepare('id','library',opts),{name:'AbortError'});
const slow=new AppearanceBoundLab({context:()=>ctx,authorize:async id=>({scope,model:{id,revision},commands:[]}),events,runtimeFactory:()=>({render(){return new Promise(r=>release=r)},async dispose(){}})});
const p=slow.prepare('id','library',opts);await new Promise(r=>setImmediate(r));events.dispatchEvent(new Event('misioflix-appearance-changed'));release(new Blob(['stale']));await assert.rejects(p,{name:'AbortError'});await slow.dispose();
console.log('PASS 20 contexts, changes to actual appearance settings, DPR, fresh authorization, cancellation, no production replacement');
})().catch(e=>{console.error(e);process.exit(1)});
