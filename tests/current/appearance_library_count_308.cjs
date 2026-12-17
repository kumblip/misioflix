'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const base='../../src/Jellyfin.Plugin.MisioFlix/Web/';
const a=require(base+'appearance.js'),source=fs.readFileSync(require.resolve(base+'appearance.js'),'utf8');
const lib=(v,w,extra={},padding=0)=>a.libraryRowCapacity(v,{...a.defaults(v,'library'),...extra},w,padding);
assert.equal(lib('desktop',1437),7);assert.equal(lib('desktop',1436),6);
assert.equal(lib('desktop',1437,{outer:100,_explicit:['outer']}),6);
assert.equal(lib('desktop',1437,{},16),6);
assert.equal(lib('desktop',1440,{tile:80}),8);
assert.equal(lib('desktop',1440,{orientation:'horizontal'}),4);
assert.equal(lib('desktop',1437,{gap:160}),6);
assert.equal(lib('tablet',736),5);
assert.equal(lib('phonePortrait',368),3);
assert.equal(lib('phonePortrait',368,{tile:60}),4);
assert.equal(lib('phonePortrait',368,{tile:160}),1);
assert.equal(lib('phonePortrait',40,{tile:160}),2);assert.equal(lib('phonePortrait',1,{tile:160}),1);
assert.equal(a.homeSidePadding(390),11);assert.equal(a.homeSidePadding(844),16);assert(Math.abs(a.homeSidePadding(1440)-41.76)<1e-8);
assert.equal(a.libraryCountText(3,false),'3 kafelki w rzędzie');
assert.equal(a.libraryCountText(1,true),'ok. 1 kafelek w rzędzie');
assert.equal(a.libraryCountText(12,false),'12 kafelków w rzędzie');
const start=source.indexOf('    function libraryPreviewMetrics(s){'),end=source.indexOf('    function refreshPreview(){',start);
assert(start>=0&&end>start);
const node=(width,pad=0,own=false)=>({clientWidth:width,getClientRects:()=>width?[{}]:[],paddingLeft:pad,paddingRight:pad,classList:{contains:()=>own}});
let grids=[],home=null,actual='desktop',queries=0;
const ctx={
 view:'desktop',state:a.normalize(null),currentView:()=>actual,settings:a.settings,libraryRowCapacity:a.libraryRowCapacity,libraryCountText:a.libraryCountText,
 hasOuterOverride:s=>s.outer!==100||s._explicit?.includes('outer'),homeSidePadding:a.homeSidePadding,simulatedViewportWidth:v=>({desktop:1440,tablet:768,phonePortrait:390,phoneLandscape:844})[v],
 scopes:{library:'.mf-native-library-route .itemsContainer:has(> .card[data-mf-card="1"])'},
 document:{querySelectorAll:sel=>{queries++;assert(sel.includes(':not(#mf-appearance-preview *)'));return grids;},querySelector:()=>home,documentElement:{clientWidth:1440}},
 window:{innerWidth:1440},getComputedStyle:n=>n
};
vm.createContext(ctx);vm.runInContext(source.slice(start,end),ctx);
const original=a.defaults('desktop','library');
grids=[node(0),node(1437,0,true)];assert.equal(ctx.libraryPreviewCount(original),'7 kafelków w rzędzie');
assert.equal(ctx.libraryPreviewCount({...original,tile:80}),'8 kafelków w rzędzie');
assert.equal(ctx.libraryPreviewCount({...original,outer:100,_explicit:['outer']}),'6 kafelków w rzędzie');
grids=[];home=node(1437,40);assert.equal(ctx.libraryPreviewCount(original),'ok. 6 kafelków w rzędzie');
ctx.view='tablet';const before=queries;assert.equal(ctx.libraryPreviewCount(a.defaults('tablet','library')),'ok. 5 kafelków w rzędzie');assert.equal(queries,before,'other views do not inspect live grid');
assert(source.includes("libraryMetrics?' • '+libraryPreviewCount(s,libraryMetrics):''"),'only full library uses the capacity label');
console.log('PASS 308: full-width library capacity, phone percentage widths, gaps, orientation, outer padding, real grid vs approximate viewport, other views, no carousel count');
