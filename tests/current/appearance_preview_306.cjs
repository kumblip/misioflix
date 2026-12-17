'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const base='../../src/Jellyfin.Plugin.MisioFlix/Web/';
const source=fs.readFileSync(require.resolve(base+'appearance.js'),'utf8'),css=fs.readFileSync(require.resolve(base+'theme.css'),'utf8');
const a=require(base+'appearance.js');
const slice=(x,y)=>{const i=source.indexOf(x),j=source.indexOf(y,i);assert(i>=0&&j>i,[x,y]);return source.slice(i,j);};
class Element {
  constructor(tag,cls='',text=''){this.tag=tag;this.className=cls;this.textContent=text;this.children=[];this.attrs={};this.events={};this.dataset={};this.style={values:{},setProperty:(k,v)=>this.style.values[k]=v};this.isConnected=true;}
  append(...nodes){this.children.push(...nodes);}
  insertBefore(node,ref){this.children.splice(this.children.indexOf(ref),0,node);}
  setAttribute(k,v){this.attrs[k]=String(v);}
  addEventListener(k,f){this.events[k]=f;}
  querySelectorAll(tag){return this.children.flatMap(n=>[...(n.tag===tag?[n]:[]),...n.querySelectorAll(tag)]);}
}
const el=(...args)=>new Element(...args);
const select=(options,value,fn)=>{const e=el('select');e.value=value;e.options=options;e.events.change=()=>fn(e.value);return e;};
const preview=el('div'),previewFrame=el('div'),previewTitle=el('div'),previewStyle=el('style'),gapInfo=el('div'),pane=el('div');
preview.append(previewTitle,gapInfo,previewFrame,previewStyle);
const id='default',view='phonePortrait',working=a.normalize(null),s=a.defaults(view,'libraryRail');let refreshes=0;
const ctx={el,select,preview,previewFrame,previewTitle,previewStyle,gapInfo,pane,working,id,view,get:()=>s,
  opened:'',gapPreview:false,previewFocus:'',selectedFrame:'',draftFrame:null,framePreview:null,framePreviewParts:null,
  refreshPreview(){refreshes++;if(a.framePanel(ctx.opened))ctx.refreshFramePreview();else if(ctx.framePreview){ctx.framePreview.hidden=true;previewFrame.hidden=false;}}
};
vm.createContext(ctx);
vm.runInContext(slice('  const GEOMETRY_PANEL=','  const phoneView=')+slice('    function makeFramePreview(){','    function focusCardPreview(){')+slice('    function panel(name,build){','    function render(){'),ctx);
const build=e=>e.append(el('span'));
ctx.panel('Tytuł, opis i nagłówki',build);ctx.panel('Kolory ramek statusu oglądania',build);ctx.panel('Ramki plakatów — status i MAL',build);
const [text,colors,size]=pane.children;
const click=d=>d.children[0].events.click({preventDefault(){}});
click(text);assert.equal(ctx.opened,'Tytuł, opis i nagłówki');assert.equal(ctx.previewFocus,'text');assert.equal(refreshes,1);
text.events.toggle();assert.equal(refreshes,1,'queued native toggle does not redraw');
click(colors);assert.equal(ctx.opened,'Kolory ramek statusu oglądania');assert(!text.open);assert.equal(refreshes,2);assert.equal(previewFrame.hidden,true);
text.events.toggle();colors.events.toggle();assert.equal(refreshes,2);
const grid=ctx.framePreview,parts=ctx.framePreviewParts;
assert.equal(grid.children.length,2,'one chooser and one pair of samples, no grid of all frames');
assert.equal(Object.keys(parts.chooser.options).length,9);assert.equal(parts.poster.dataset.mfRoundState,'unwatched');
const before=JSON.stringify(working);
ctx.previewFrameColor('holdSecond','#123abc');assert.equal(parts.chooser.value,'holdFirst');assert.equal(parts.poster.dataset.mfRoundState,'on_hold');assert.equal(parts.episode.dataset.mfRoundState,'on_hold');assert(previewStyle.textContent.includes('--mf-frame-hold-second:#123abc'));assert.equal(JSON.stringify(working),before);
ctx.previewFrameColor('malMixedSecond','#010203');assert.equal(parts.chooser.value,'malMixedFirst');assert.equal(parts.poster.dataset.mfMalFrame,'mixed');assert.equal(parts.episode.dataset.mfPreviewMalMixed,'1');assert.equal(parts.episode.dataset.mfRoundState,undefined);
parts.chooser.value='pending';parts.chooser.events.change();assert.equal(parts.poster.dataset.mfRoundPending,'1');assert.equal(parts.episode.dataset.mfRoundPending,'1');assert.equal(parts.poster.dataset.mfMalFrame,undefined);assert.equal(ctx.draftFrame,null);
assert.equal(ctx.framePreview,grid);assert.equal(grid.children.length,2,'selection reuses nodes');
click(size);assert.equal(ctx.opened,'Ramki plakatów — status i MAL');assert.equal(parts.chooser.value,'unwatched');assert.equal(parts.episode.dataset.mfRoundPending,undefined);
click(size);assert.equal(ctx.opened,'');assert.equal(grid.hidden,true);assert.equal(previewFrame.hidden,false);assert.equal(refreshes,4);
colors.open=true;colors.events.toggle();assert.equal(ctx.opened,'Kolory ramek statusu oglądania');assert.equal(refreshes,5);assert.equal(grid.hidden,false);
ctx.panel('Kafelki — odstępy i zaokrąglenia',build);
const geometry=pane.children.at(-1);
ctx.gapPreview=true;click(geometry);assert.equal(ctx.gapPreview,false,'opening the panel starts with the first control, not the last');
ctx.gapPreview=true;click(geometry);click(geometry);assert.equal(ctx.gapPreview,false,'reopening also starts with a single rail');
assert(css.includes('.mf-ap-frame-preview[hidden]{display:none!important}'));
assert(css.includes('var(--mf-ap-preview-frame-width,2px)!important'));
assert(css.includes('--mf-episode-left:var(--mf-frame-mal-mixed-second);--mf-episode-bottom:var(--mf-frame-mal-mixed-first)'));
assert(css.includes('.mf-ap-frame-poster{width:32px;height:42px}'));
console.log('PASS 306: immediate accordion refresh, no duplicate render on toggle, one compact selectable poster/episode pair, real status attributes, live draft palette and no profile writes');
