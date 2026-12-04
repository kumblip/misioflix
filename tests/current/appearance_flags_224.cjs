'use strict';
const assert=require('node:assert/strict');
const {defaults,normalize,settings,cssFor}=require('../../src/Jellyfin.Plugin.MisioFlix/Web/appearance.js');
const id='a'.repeat(32),v='phonePortrait',c='libraryRail';
function state(config){return normalize({templates:[{id,name:'Mój',views:{[v]:{[c]:config}}}],active:{[v]:id}});}
let st=state({tile:121,showaudio:false,showsubtitles:true,sizeaudio:80,sizesubtitles:130});
assert.equal(settings(st,v,c).tile,121);assert.equal(settings(st,v,c).showflagPl,true);assert.equal(settings(st,v,c).showflagOther,true);assert.equal(settings(st,v,c).sizeflagPl,100);assert(!('sizeaudio' in st.templates[0].views[v][c]));
st=state({showaudio:false,showsubtitles:false,sizeaudio:83,sizesubtitles:83});assert.equal(settings(st,v,c).showflagPl,false);assert.equal(settings(st,v,c).showflagOther,false);assert.equal(settings(st,v,c).sizeflagPl,83);assert.equal(settings(st,v,c).sizeflagOther,83);
st=state({showflagPl:true,showflagOther:false,sizeflagPl:121,sizeflagOther:97,tile:111});assert.deepEqual(normalize(st),st);assert.equal(settings(st,v,c).tile,111);
for(const view of ['phonePortrait','phoneLandscape','tablet','desktop'])for(const cat of ['libraryRail','libraryPopup','proposalRail','proposalPopup','library'])for(const preview of [true,false]){
 const s={...defaults(view,cat),showflagPl:false,sizeflagOther:131};const css=cssFor(view,cat,s,preview);assert(css.includes('[data-language="pl"]{display:none!important}'));assert(css.includes('[data-language]:not([data-language="pl"]){zoom:1.31!important}'));assert(!css.includes('[data-mode='));assert(!css.includes('mf-ap-flag-alternate'));
 const reverse=cssFor(view,cat,{...defaults(view,cat),showflagOther:false,sizeflagPl:93},preview);assert(reverse.includes('[data-language]:not([data-language="pl"]){display:none!important}'));assert(reverse.includes('[data-language="pl"]{zoom:0.93!important}'));
 assert(cssFor(view,cat,{...defaults(view,cat),showflagPl:false,showflagOther:false},preview).includes('.mf-language-flags{display:none!important}'));
}
const cs=require('node:fs').readFileSync(require('node:path').join(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Services/MisioFlixAppearance.cs'),'utf8');assert(cs.includes('"flagPl", "flagOther"'));
console.log('PASS 224: language-based visibility and scale, migration, all view/category scopes, server keys');
