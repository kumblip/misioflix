'use strict';
const {test}=require('node:test'),assert=require('node:assert/strict');
const A=require('../../src/Jellyfin.Plugin.MisioFlix/Web/appearance.js');
const storage=()=>{const m=new Map();return {getItem:k=>m.get(k)||null,setItem:(k,v)=>m.set(k,v)};};
test('device key stable in one browser, isolated in another, never shared on storage failure',()=>{
 const a=storage(),b=storage();let n=0;const rand=x=>x.fill(++n);
 const first=A.deviceCapability(a,rand),second=A.deviceCapability(b,rand);
 assert.match(first,/^[a-f0-9]{64}$/);assert.notEqual(first,second);assert.equal(A.deviceCapability(a,rand),first);
 assert.equal(A.deviceCapability({getItem(){throw Error('disabled');}},rand),null);
 assert.equal(A.deviceCapability({getItem(){return null;},setItem(){}},rand),null);
 a.setItem('mf-device-appearance-v1','invalid');assert.notEqual(A.deviceCapability(a,rand),first);
});
test('portable phone templates copy both orientations, not desktop, and never mutate source',()=>{
 const template={id:'a'.repeat(32),name:'Phone',views:{phonePortrait:{libraryRail:{tile:120}},phoneLandscape:{proposalRail:{tile:90}},desktop:{library:{tile:150}}}};
 const source=structuredClone(template),phone=A.normalize({templates:[],active:{}}),desktop=A.normalize({templates:[],active:{}}),id='b'.repeat(32);
 assert.equal(A.copyPortable(phone,template,id,'phonePortrait'),true);
 assert.equal(phone.active.phonePortrait,id);assert.equal(phone.active.phoneLandscape,id);assert.equal(phone.active.desktop,'default');
 assert.deepEqual(Object.keys(phone.templates[0].views).sort(),['phoneLandscape','phonePortrait']);
 phone.templates[0].views.phonePortrait.libraryRail.tile=80;assert.deepEqual(template,source);
 assert.equal(A.copyPortable(desktop,template,'c'.repeat(32),'desktop'),true);assert.deepEqual(Object.keys(desktop.templates[0].views),['desktop']);
 assert.equal(A.copyPortable(phone,{id:template.id,name:'Desktop',views:{desktop:template.views.desktop}},'d'.repeat(32),'phonePortrait'),false);
 assert.deepEqual(Object.keys(A.allowedViews('tablet')),['tablet']);assert.equal(A.copyPortable(phone,template,id,'phonePortrait'),false);
});
