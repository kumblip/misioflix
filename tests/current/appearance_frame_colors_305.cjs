'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs');
const base='../../src/Jellyfin.Plugin.MisioFlix/';
const appearance=require(base+'Web/appearance.js');
const css=fs.readFileSync(require.resolve(base+'Web/theme.css'),'utf8'),malCss=fs.readFileSync(require.resolve(base+'Web/mal-frames.css'),'utf8'),home=fs.readFileSync(require.resolve(base+'Web/home.js'),'utf8'),server=fs.readFileSync(require.resolve(base+'Services/MisioFlixAppearance.cs'),'utf8');
const {normalize,frameColors,frameColorCss,FRAME_GROUPS,hexColor,cleanFrameColors}=appearance;
const id='a'.repeat(32),id2='b'.repeat(32);
const defaults=normalize(null);
assert.equal(frameColorCss(defaults,'desktop'),'');
assert.equal(frameColors(defaults,'desktop').waitingFirst,'#45b879');
assert.equal(FRAME_GROUPS.length,9);assert.equal(FRAME_GROUPS.flatMap(g=>g[1]).length,14);
assert.equal(hexColor(' #AbC '),'#aabbcc');assert.equal(hexColor('123ABC'),'#123abc');
for(const unsafe of ['#12','url(x)','red','123456;body{}','#12345678',null,5])assert.equal(hexColor(unsafe),null);
const raw={templates:[{id,name:'A',views:{},frameColors:{unwatched:'#ABCDEF',watched:'#123456',waitingSecond:'#654321',holdFirst:'#010203',malMixedFirst:'#456789',bad:'#ff0011',pending:'url(x)'}},{id:id2,name:'B',views:{},frameColors:{started:'#999999'}}],active:{desktop:id,phonePortrait:id,tablet:id2,phoneLandscape:'default'}};
const state=normalize(raw);
assert.deepEqual(state.templates[0].frameColors,{unwatched:'#abcdef',watched:'#123456',waitingSecond:'#654321',holdFirst:'#010203',malMixedFirst:'#456789'});
const colors=frameColors(state,'desktop');
assert.equal(colors.waitingFirst,'#123456');assert.equal(colors.waitingSecond,'#654321');assert.equal(colors.rewatchingFirst,'#123456');assert.equal(colors.malMixedSecond,'#123456');assert.equal(colors.pending,'#d38bff');
assert.deepEqual(frameColors(state,'phonePortrait'),colors);assert.equal(frameColors(state,'tablet').started,'#999999');assert.equal(frameColorCss(state,'phoneLandscape'),'');
const live=frameColorCss(state,'desktop');assert.match(live,/^html\.misioflix-skin\{/);assert(live.includes('--mf-frame-hold-first:#010203'));assert(!live.includes('url('));
assert.match(frameColorCss(state,'desktop','default',true),/^html\.misioflix-skin #mf-appearance-preview\{/);assert(frameColorCss(state,'desktop','default',true).includes('--mf-frame-pink:#f4a5ce'));
assert.deepEqual(normalize(state),state);
const draft={watched:'#234567'};
assert.equal(frameColors(state,'desktop',id,draft).waitingFirst,'#234567');
assert.equal(frameColors(state,'desktop',id,draft).malMixedSecond,'#234567');
assert.equal(state.templates[0].frameColors.watched,'#123456');
assert.equal(frameColorCss(state,'desktop',id,false,draft),live);
assert(frameColorCss(state,'desktop',id,true,draft).includes('--mf-frame-green:#234567'));
for(const [gradient,first,second] of [['rewatch-waiting','rewatch-waiting-first','rewatch-waiting-second'],['rewatching','rewatching-first','rewatching-second'],['hold-mixed','hold-first','hold-second'],['dropped-mixed','dropped-first','dropped-second'],['mal-mixed','mal-mixed-first','mal-mixed-second']]){
  assert(css.includes('--mf-frame-'+gradient+':linear-gradient(90deg,var(--mf-frame-'+first+') 0 50%,var(--mf-frame-'+second+') 50% 100%)'));
}
for(const [stateName,key] of [['rewatch-waiting','rewatch-waiting'],['rewatching','rewatching'],['on_hold','hold'],['dropped','dropped']]){
 assert(css.includes('[data-mf-round-state="'+stateName+'"]{--mf-episode-left:var(--mf-frame-'+key+'-first);--mf-episode-bottom:var(--mf-frame-'+key+'-second)')||css.includes('--mf-episode-left:var(--mf-frame-'+key+'-first);--mf-episode-bottom:var(--mf-frame-'+key+'-second)'));
}
for(const v of ['pink','gold','green','purple','rewatch-waiting-first','rewatch-waiting-second','rewatching-first','rewatching-second','hold-first','hold-second','dropped-first','dropped-second','mal-mixed-first','mal-mixed-second'])assert(css.includes('--mf-frame-'+v+':'));
assert(malCss.includes('background:var(--mf-frame-mal-mixed-first)'));assert(malCss.includes('--mf-mal-episode-left:var(--mf-frame-mal-mixed-second)'));
assert(css.includes('.mf-home-legend-frame:is([data-mf-round-state],[data-mf-watch])'));
assert(home.includes("mixed.dataset.mfWatch='watched';mixed.dataset.mfMalFrame='mixed'"));
assert(home.includes("'Obrys synchronizacji MAL'"));assert(!home.includes("'Zielono-różowa'"));
assert(server.includes('IsFrameColors(colors)'));for(const key of FRAME_GROUPS.flatMap(g=>g[1]))assert(server.includes('"'+key+'"'));
assert(server.includes('char.IsAsciiHexDigit'));
console.log('PASS 305: nine frame states, 14 independent hex colors, linked defaults, safe persisted palette, profile isolation, preview, fallback episode colors and live legend');
