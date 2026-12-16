'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs');
const base='../../src/Jellyfin.Plugin.MisioFlix/Web/';
const read=f=>fs.readFileSync(require.resolve(base+f),'utf8');
const css=read('theme.css'),home=read('home.js'),appearance=require(base+'appearance.js');
const rules=css.slice(css.indexOf('/* v0.4.298: reserve the widest label'));
assert(rules.startsWith('/* v0.4.298:'));
assert(rules.includes('display:inline-grid'));
assert(rules.includes('grid-template-columns:var(--mf-home-switch-grid-columns,max-content max-content)'));
assert(rules.includes('grid-template-columns:var(--mf-home-content-grid-columns,max-content max-content max-content)'));
assert(/> \.mf-home-libraries-label,[^{}]*::after,[^{}]*::before\{\s*grid-row:1;grid-column:-2\/-1;justify-self:start;white-space:nowrap/.test(rules),'reserve and visible label must overlay in the same grid cell');
assert(rules.includes('visibility:hidden;pointer-events:none'));
for(const [kind,label] of [['anime','Tylko anime'],['audio','🔊 Wszystkie'],['subtitles','Wszystkie'],['watch','🚦 Nierozpoczęte'],['content-mode','Propozycje']]){
  assert(rules.includes('.mf-home-'+kind+'-toggle::after{'));
  assert(new RegExp('\\.mf-home-'+kind+'-toggle::after\\{\\s*content:"'+label+'"').test(rules));
  assert(home.includes("'"+label+"'"),'reserve must match a real state');
}
assert(rules.includes('.mf-home-content-mode-toggle::before{content:"Biblioteki"}'));
assert(rules.includes('padding-inline-start:calc(22px + 3.24px)'),'reserve the CC badge too');
assert(rules.includes('grid-column:-3/-2;inline-size:1.15em'),'icon stays in its own fixed-width column');
assert(!/background:|border-color:|color:|animation:/.test(rules),'layout only');
for(const view of ['phonePortrait','phoneLandscape'])for(const preview of [false,true])for(const wrap of [false,true]){
  const compact=appearance.homeSwitchCss(view,{wrap,hideTrack:true},preview);
  const normal=appearance.homeSwitchCss(view,{wrap,hideTrack:false},preview);
  assert(compact.includes('--mf-home-switch-grid-columns:max-content;--mf-home-content-grid-columns:max-content max-content'));
  assert(compact.includes('.mf-home-libraries-toggle > .mf-home-libraries-track{display:none!important}'));
  assert(!normal.includes('--mf-home-switch-grid-columns'));
  assert.equal(compact.includes('flex-flow:row wrap'),wrap);
  assert(compact.includes(preview?'#mf-appearance-preview':' .mf-home-0412'));
}
for(const view of ['desktop','tablet'])assert.equal(appearance.homeSwitchCss(view,{wrap:true,hideTrack:true}),'');
assert(read('appearance.js').includes("['anime','','Z anime','mfAnimeMode','all']"),'appearance preview uses the same three-state palette');
console.log('PASS 298: widest-state intrinsic Home switch widths, shared sizing cell, CC and content icon, compact phone track removal, live/preview scope, unchanged colors');
