'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const base='../../src/Jellyfin.Plugin.MisioFlix/Web/';
const source=fs.readFileSync(require.resolve(base+'appearance.js'),'utf8'),css=fs.readFileSync(require.resolve(base+'theme.css'),'utf8'),a=require(base+'appearance.js');
const slice=(start,end)=>{const i=source.indexOf(start),j=source.indexOf(end,i);assert(i>=0&&j>i,[start,end]);return source.slice(i,j);};
class Element {
  constructor(tag,cls='',text=''){this.tag=tag;this.className=cls;this.textContent=text;this.children=[];this.attrs={};this.events={};this.classList={add:k=>{this.className+=' '+k;},toggle:(k,on)=>{if(on)this.className+=' '+k;}};}
  append(...nodes){this.children.push(...nodes);}
  prepend(...nodes){this.children.unshift(...nodes);}
  setAttribute(k,v){this.attrs[k]=String(v);}
  addEventListener(k,f){this.events[k]=f;}
  find(tag){return this.tag===tag?this:this.children.map(n=>n.find(tag)).find(Boolean);}
  findAll(tag){return [...(this.tag===tag?[this]:[]),...this.children.flatMap(n=>n.findAll(tag))];}
}
const el=(tag,cls,text)=>new Element(tag,cls,text),button=(text,fn)=>{const e=el('button','mf-home-button',text);e.events.click=fn;return e;};
const select=(options,value,fn)=>{const e=el('select');e.value=value;e.options=options;e.events.change=()=>fn(e.value);return e;};
const view='desktop',cat='libraryRail',cfg={tile:125},state={...a.defaults(view,cat),...cfg};
const id='a'.repeat(32),template={id,name:'Szablon',views:{[view]:{[cat]:cfg}}},working={templates:[template],active:{[view]:id}};
const tpl=()=>template;
const edits=[],panels=new Map(),previews=[];let refreshed=0,rendered=0,finished=0;
const ctx={
  el,button,select,view,cat,tpl,id,working,ensure:()=>true,activate:()=>true,status:{},get:()=>state,change:f=>f(),render:()=>rendered++,
  set:(k,v,g)=>{state[k]=v;edits.push([k,v,g]);},refreshPreview:()=>refreshed++,finishGesture:()=>finished++,
  opened:'Kafelki — odstępy i zaokrąglenia',gapPreview:true,previewFocus:'',selectedFrame:'',draftFrame:null,
  previewFrameColor:(k,v)=>{previews.push([k,v]);ctx.selectedFrame=k;ctx.draftFrame=v?{[k]:v}:null;},refreshFramePreview:()=>refreshed++,
  panel:(name,fn)=>{const box=el('div','mf-ap-panel-inner');fn(box);panels.set(name,box);}
};
vm.createContext(ctx);
vm.runInContext(slice('  const GEOMETRY_PANEL=','  const phoneView=')+slice('  const MARKS=','  const clone=')+slice('    const row=','    function panel(name,build)')+
  slice("      panel('Kafelki — rozmiar i orientacja'","      panel('Kopiowanie wyglądu"),ctx);
function check(control,name){
  assert(control.className.includes('mf-ap-slider')&&control.className.includes('mf-ap-setting'));
  const [head,input]=control.children.slice(-2);
  assert.equal(head.className,'mf-ap-slider-head');
  assert.equal(input.tag,'input');assert.equal(input.type,'range');assert.equal(input.attrs['aria-label'],name);
  assert.deepEqual(head.children.map(n=>n.className),['mf-ap-slider-main','mf-ap-slider-tools']);
  assert.equal(head.children[1].children[0].tag,'output');
  assert.equal(head.children[1].children[1].attrs['aria-label'],'Przywróć domyślną wartość: '+name);
  assert.equal(control.findAll('input').length,1);
  return {head,input,value:head.children[1].children[0],reset:head.children[1].children[1]};
}
const orientation=panels.get('Kafelki — rozmiar i orientacja');
const tile=check(orientation.children[1],'Wielkość kafelka');
assert.equal(tile.input.value,125);assert.equal(tile.input.min,60);assert.equal(tile.input.max,160);
tile.input.value='133';tile.input.events.input();assert.equal(tile.value.textContent,'133%');assert.deepEqual(edits.at(-1),['tile',133,tile.input]);
tile.input.events.change();assert.equal(finished,1);tile.reset.events.click();assert.equal(cfg.tile,undefined);assert.equal(rendered,1);
const geom=panels.get('Kafelki — odstępy i zaokrąglenia');assert.equal(geom.children.length,5,'rail includes shelf spacing, not row spacing');
const space=check(geom.children.at(-1),'Odstęp między karuzelami');space.input.events.focus();assert.equal(ctx.gapPreview,true);assert.equal(refreshed,2);
const gap=check(geom.children[0],'Odstęp między kafelkami');gap.input.events.focus();assert.equal(ctx.gapPreview,false);assert.equal(refreshed,3);space.reset.events.click();assert.equal(ctx.gapPreview,true);gap.reset.events.click();assert.equal(ctx.gapPreview,false);
const texts=panels.get('Tytuł i opis kafelków');assert.equal(texts.children.length,2,'rail heading belongs to navigation');
for(const [i,key,label,count] of [[0,'title','Tytuł',5],[1,'description','Opis',9]]){
  const c=check(texts.children[i],'Rozmiar: '+label),main=c.head.children[0];
  const [toggle,lineRow]=main.children;assert.equal(toggle.tag,'button');assert.equal(toggle.textContent,label);
  assert.equal(lineRow.tag,'label');assert.equal(lineRow.children[0].textContent,'Linie');
  const picker=lineRow.find('select');assert.equal(Object.keys(picker.options).length,count);assert.equal(picker.options[0],'Bez limitu');
  assert.equal(picker.attrs['aria-label'],'Liczba linii '+(key==='title'?'tytułu':'opisu'));
  picker.value='3';picker.events.change();assert.deepEqual(edits.at(-1),[key+'Lines',3,undefined]);
  toggle.events.click();assert.equal(state['show'+key],false);
  const marker=vm.runInContext("marker('"+key+"',textLines('"+key+"'))",ctx);
  assert.equal(marker.find('input').disabled,true);assert(marker.find('select'),'line choice remains available');
}
const nav=panels.get('Nagłówek i nawigacja karuzeli');assert.equal(nav.children.length,3);check(nav.children[0],'Rozmiar nagłówka karuzeli');check(nav.children[1],'Wielkość sortowania i strzałek');assert.equal(panels.get('Przyciski na kafelkach').children.length,2);
const counts=panels.get('Oznaczenia i liczniki na plakatach').children[2];
check(counts,'Wielkość liczników');assert.equal(counts.children[0].className,'mf-ap-group-toggles');assert.equal(counts.children[0].children.length,5);
const genre=check(panels.get('Gatunki na plakatach').children[0],'Rozmiar: Gatunki');
assert.equal(genre.head.children[0].find('select').attrs['aria-label'],'Maksymalna liczba gatunków');
assert(!panels.has('Okno popoutu — rozmiar i tło'));
assert(source.includes('two=rail&&opened===GEOMETRY_PANEL&&gapPreview'));
assert(source.includes("name===GEOMETRY_PANEL)gapPreview=false"));
assert(css.includes('.mf-ap-slider{display:grid;grid-template-columns:minmax(0,1fr);'));
assert(css.includes('.mf-ap-slider input{display:block;width:100%;'));
assert(css.includes('.mf-ap-panel-inner > .mf-ap-setting + .mf-ap-setting{border-top:1px solid'));
assert(css.includes('.mf-ap-slider-head,html.misioflix-skin .mf-ap-slider-main{display:flex;flex-wrap:wrap;'));
assert(!css.includes('.mf-ap-marker .mf-ap-slider{grid-template-columns:'),'old half-width layout must be gone');
// Both color picker and editable HEX field are part of the production UI.
const colors=panels.get('Kolory ramek statusu oglądania'),inputs=colors.findAll('input');
assert.equal(inputs.length,28);assert.equal(inputs.filter(n=>n.type==='color').length,14);
const field=key=>inputs.find(n=>n.attrs['data-mf-frame-color']===key);
const picker=key=>inputs[inputs.indexOf(field(key))-1];
assert.equal(field('unwatched').value,'#f4a5ce');assert.equal(field('waitingSecond').value,'#f4a5ce');
field('unwatched').value='#ABC';field('unwatched').events.change();assert.equal(template.frameColors.unwatched,'#aabbcc');assert.equal(picker('unwatched').value,'#aabbcc');assert.equal(field('waitingSecond').value,'#aabbcc');
picker('waitingSecond').value='#123456';picker('waitingSecond').events.input();assert.equal(field('waitingSecond').value,'#123456');assert.equal(template.frameColors.waitingSecond,undefined,'picker drag does not persist');assert.deepEqual(previews.at(-1),['waitingSecond','#123456']);picker('waitingSecond').events.change();assert.equal(template.frameColors.waitingSecond,'#123456');
field('waitingFirst').value='#445566';field('waitingFirst').events.input();assert.equal(picker('waitingFirst').value,'#445566');assert.deepEqual(previews.at(-1),['waitingFirst','#445566']);assert.equal(template.frameColors.waitingFirst,undefined);field('waitingFirst').value='oops';field('waitingFirst').events.change();assert.equal(field('waitingFirst').value,'#45b879');assert.equal(template.frameColors.waitingFirst,undefined);assert.match(ctx.status.textContent,/Nieprawidłowy kolor/);
colors.children.at(-1).events.click();assert.equal(template.frameColors,undefined);assert.equal(field('unwatched').value,'#f4a5ce');assert.equal(field('waitingSecond').value,'#f4a5ce');
console.log('PASS 299+305: actual control structure, full-width slider, inline title/description line count, accessible reset, values and edit events, group scales and disabled marker, shelf gap preview, scoped CSS');
