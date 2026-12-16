/* v0.4.138: Home filter visual states stay consistent without touching JS logic. */
'use strict';
const assert=require('node:assert/strict');
const fs=require('node:fs');
const path=require('node:path');
const postcss=require('postcss');
const root=path.resolve(__dirname,'../..');
const css=postcss.parse(fs.readFileSync(path.join(root,'src/Jellyfin.Plugin.MisioFlix/Web/theme.css'),'utf8'));
const home=fs.readFileSync(path.join(root,'src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');

const stateColors=[
  [".mf-home-audio-toggle[data-mf-audio-mode=\"default\"]",'green'],
  [".mf-home-subtitles-toggle[data-mf-subtitles-mode=\"default\"]",'green'],
  [".mf-home-content-mode-toggle[data-mf-home-mode=\"recommendations\"]",'green'],
  [".mf-home-anime-toggle[data-mf-anime-mode=\"all\"]",'green'],
  [".mf-home-audio-toggle[data-mf-audio-mode=\"pl\"]",'blue'],
  [".mf-home-subtitles-toggle[data-mf-subtitles-mode=\"all\"]",'purple'],
  [".mf-home-content-mode-toggle[data-mf-home-mode=\"libraries\"]",'blue'],
  [".mf-home-anime-toggle[data-mf-anime-mode=\"without\"]",'blue'],
  [".mf-home-anime-toggle[data-mf-anime-mode=\"only\"]",'orange'],
  [".mf-home-audio-toggle[data-mf-audio-mode=\"original\"]",'orange'],
  [".mf-home-subtitles-toggle[data-mf-subtitles-mode=\"pl\"]",'blue'],
  [".mf-home-audio-toggle[data-mf-audio-mode=\"all\"]",'purple'],
  [".mf-home-subtitles-toggle[data-mf-subtitles-mode=\"other\"]",'orange'],
];
const palettes={
  purple:{'--mf-home-switch-border':'#b084f5','--mf-home-switch-track':'#9f6df0'},
  green:{'--mf-home-switch-border':'#45b879','--mf-home-switch-track':'#45b879'},
  blue:{'--mf-home-switch-border':'#56b6ef','--mf-home-switch-track':'#329bdb'},
  orange:{'--mf-home-switch-border':'#f0a14a','--mf-home-switch-track':'#dc9335'},
};
const declarations=rule=>Object.fromEntries(rule.nodes.filter(n=>n.type==='decl').map(d=>[d.prop,d.value]));
function lastRule(selector,within){
  let found=null;
  css.walkRules(rule=>{
    if(!rule.selectors.includes(selector))return;
    const media=rule.parent.type==='atrule' && rule.parent.name==='media' ? rule.parent.params : '';
    if(media!==(within||''))return;
    found=rule;
  });
  assert.ok(found,`missing rule ${selector} in media ${within||'root'}`);
  return declarations(found);
}
for(const [state,palette] of stateColors){
  const declarationsForState=lastRule('html.misioflix-skin '+state);
  for(const [prop,value] of Object.entries(palettes[palette]))
    assert.equal(declarationsForState[prop],value,`${state} must be ${palette}`);
}
const shared=lastRule('html.misioflix-skin .mf-home-switches .mf-home-libraries-toggle');
assert.equal(shared.background,'var(--mf-home-switch-bg)');
assert.equal(shared['border-color'],'var(--mf-home-switch-border)');
assert.equal(shared.color,'var(--mf-home-switch-ink)');
const track=lastRule('html.misioflix-skin .mf-home-switches .mf-home-libraries-toggle .mf-home-libraries-track');
assert.equal(track.background,'var(--mf-home-switch-track)');
assert.equal(track['border-color'],'var(--mf-home-switch-track)');
// v0.4.139: the entire button row stays LEFT on desktop and mobile.
assert.equal(lastRule('html.misioflix-skin .mf-home-switches')['justify-content'],'flex-start');
const alignmentValues=[];
css.walkRules(rule=>{
  if(rule.selectors.includes('html.misioflix-skin .mf-home-switches')){
    for(const decl of rule.nodes){
      if(decl.type==='decl' && decl.prop==='justify-content')alignmentValues.push(decl.value);
    }
  }
});
assert.ok(alignmentValues.length>0);
assert.ok(alignmentValues.every(v=>v==='flex-start'),`unexpected alignment: ${alignmentValues}`);

const knob=(state,media='')=>lastRule('html.misioflix-skin .mf-home-switches .mf-home-subtitles-toggle[data-mf-subtitles-mode="'+state+'"] .mf-home-libraries-track::after',media);
assert.equal(knob('all').transform,'translateX(0)');
assert.equal(knob('default').transform,'translateX(42px)');
assert.equal(knob('other').transform,'translateX(14px)');
assert.equal(knob('all','(max-width:560px)').transform,'translateX(0)');
assert.equal(knob('default','(max-width:560px)').transform,'translateX(34px)');
for(const [state,wide,narrow] of [['all',28,26],['without',14,13],['only',0,0]]){
  const selector='html.misioflix-skin .mf-home-switches .mf-home-anime-toggle[data-mf-anime-mode="'+state+'"] .mf-home-libraries-track::after';
  assert.equal(lastRule(selector).transform,wide?'translateX('+wide+'px)':'translateX(0)');
  assert.equal(lastRule(selector,'(max-width:560px)').transform,narrow?'translateX('+narrow+'px)':'translateX(0)');
}
assert.match(home,/let recommendationAnimeMode = 'all'/);
assert.match(home,/let recommendationAudioMode = 'default'/);
assert.match(home,/let recommendationSubtitlesMode = 'default'/);
assert.match(home,/recommendationAnimeMode=savedView\?\.anime==='only'\?'only':savedView\?\.anime==='without'\|\|savedView\?\.anime===false\?'without':'all';/);
assert.match(home,/recommendationAudioMode=savedView\?\.audio\|\|'default';/);
assert.match(home,/recommendationSubtitlesMode=savedView\?\.subtitles\|\|'default';/);
console.log('PASS v0.4.139: default green thumbs RIGHT, full button row LEFT, palette unchanged');
