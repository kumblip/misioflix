'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs');
const base='../../src/Jellyfin.Plugin.MisioFlix/Web/';
const read=f=>fs.readFileSync(require.resolve(base+f),'utf8'),css=read('theme.css'),home=read('home.js'),appearance=read('appearance.js');
const icons={};
for(const state of ['all','without','only']){
 const selector='.mf-home-anime-toggle[data-mf-anime-mode="'+state+'"] > .mf-home-libraries-label::before{';
 const start=css.indexOf(selector);assert(start>=0,state);
 const rule=css.slice(start,css.indexOf('}',start)+1);
 const uri=rule.match(/background-image:url\("data:image\/svg\+xml,([^"]+)"\)/);
 assert(uri,state+' uses an embedded, local decorative image');
 icons[state]=decodeURIComponent(uri[1]);
 assert(icons[state].startsWith('<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24">'));
 assert(icons[state].endsWith('</svg>'));
 assert(!/<(?:image|script|foreignObject)|href=|url\(/i.test(icons[state]),'no external assets or active SVG content');
}
assert(icons.without.includes(icons.all.slice(0,-6)),'crossed icon reuses the same neutral head');
assert(icons.without.includes('M3 3l18 18')&&!icons.all.includes('M3 3l18 18'));
assert(icons.only.includes('M7.1 14.6q1.4-2.8 2.8 0')&&icons.only.includes('M9.8 17.1h4.4'),'only anime has smiling eyes and mouth');
assert(!icons.only.includes('M3 3l18 18'));
assert(css.includes('--mf-anime-emoji-size:20px;--mf-anime-emoji-gap:4px'));
assert(css.includes('--mf-anime-emoji-size:18px'));
assert(css.includes('content:"";display:inline-block;inline-size:var(--mf-anime-emoji-size);block-size:var(--mf-anime-emoji-size)'));
assert(css.includes('margin-inline-end:var(--mf-anime-emoji-gap);vertical-align:middle'));
assert(css.includes('content:"Tylko anime";\n  padding-inline-start:calc(var(--mf-anime-emoji-size) + var(--mf-anime-emoji-gap));'),'reserve the icon and the widest text, even when track is hidden');
assert(home.includes("const titles={all:'Z anime',without:'Bez anime',only:'Tylko anime'}"));
assert(appearance.includes("['anime','','Z anime','mfAnimeMode','all']"));
console.log('PASS 302: three original embedded chibi illustrations, correct state mapping, responsive icon size, shared preview, stable label width, no external resources');
