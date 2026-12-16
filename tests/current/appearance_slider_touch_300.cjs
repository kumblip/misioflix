'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const base='../../src/Jellyfin.Plugin.MisioFlix/Web/';
const source=fs.readFileSync(require.resolve(base+'appearance.js'),'utf8'),css=fs.readFileSync(require.resolve(base+'theme.css'),'utf8');
const start=source.indexOf('    function bindSliderGesture('),end=source.indexOf('    // Each control owns',start);
assert(start>=0&&end>start);
const ctx={};vm.createContext(ctx);vm.runInContext(source.slice(start,end),ctx);
function fixture(){
  const changes=[],events={};let finish=0;
  const n={value:'100',addEventListener:(k,fn)=>events[k]=fn};
  ctx.bindSliderGesture(n,()=>changes.push(n.value),()=>finish++);
  const ptr=(k,x=10,y=10,pointerType='touch',pointerId=1)=>events[k]({clientX:x,clientY:y,pointerType,pointerId});
  const input=v=>{n.value=String(v);events.input();};
  return {n,changes,events,ptr,input,get finished(){return finish;}};
}
let f=fixture();
// A native range can jump before any movement. A vertical swipe never commits,
// even if input continues after the browser has recognized the scroll.
f.ptr('pointerdown');f.input(145);assert.deepEqual(f.changes,[]);f.ptr('pointermove',12,25);
assert.equal(f.n.value,'100');f.input(155);assert.equal(f.n.value,'100');f.ptr('pointerup',12,70);
assert.deepEqual(f.changes,[]);assert.equal(f.n.value,'100');assert.equal(f.finished,1);
// Browser cancels the pointer when the settings pane takes over scrolling.
f=fixture();f.ptr('pointerdown');f.input(125);f.ptr('pointercancel');assert.deepEqual(f.changes,[]);assert.equal(f.n.value,'100');
// Even when pointermove is skipped, a vertical pointerup detects the scroll.
f=fixture();f.ptr('pointerdown');f.input(130);f.ptr('pointerup',13,30);assert.deepEqual(f.changes,[]);assert.equal(f.n.value,'100');
// A small diagonal motion is treated as vertical, not horizontal.
f=fixture();f.ptr('pointerdown');f.input(140);f.ptr('pointermove',19,19);f.ptr('pointerup',20,25);assert.deepEqual(f.changes,[]);
// Tap-to-set remains available, but only on the confirmed short touch.
f=fixture();f.ptr('pointerdown');f.input(121);assert.deepEqual(f.changes,[]);f.ptr('pointerup',13,12);assert.deepEqual(f.changes,['121']);
// Native horizontal drag updates the model and preview as before.
f=fixture();f.ptr('pointerdown');f.input(107);f.ptr('pointermove',25,12);assert.deepEqual(f.changes,['107']);
f.input(124);f.ptr('pointermove',50,12);f.input(139);f.ptr('pointerup',65,12);
assert.deepEqual(f.changes,['107','124','139']);assert.equal(f.finished,1);
// Cancellation after an intentional drag preserves the last committed value.
f=fixture();f.ptr('pointerdown');f.ptr('pointermove',28,11);f.input(133);f.ptr('pointercancel',28,11);assert.deepEqual(f.changes,['133']);assert.equal(f.n.value,'133');
// Unrelated pointer does not decide the gesture; mouse/keyboard still use native input.
f=fixture();f.ptr('pointerdown');f.input(129);f.ptr('pointermove',65,10,'touch',2);assert.deepEqual(f.changes,[]);
f.ptr('pointercancel');f.ptr('pointerdown',10,10,'mouse');f.input(118);f.ptr('pointerup',10,10,'mouse');
f.events.keydown();f.input(119);f.events.keyup();assert.deepEqual(f.changes,['118','119']);
// Losing focus before confirmation must not leave the provisional value.
f=fixture();f.ptr('pointerdown');f.input(125);f.events.blur();assert.equal(f.n.value,'100');assert.deepEqual(f.changes,[]);
assert(source.includes('bindSliderGesture(n,()=>{choosePreview();set(k,Number(n.value),n);'));
assert(css.includes('border-top:1px solid rgba(220,177,208,.48);padding-top:10px'));
assert(css.includes('.mf-ap-setting{padding:6px 0 9px'));
assert(css.includes('margin:0;padding:0;height:18px;touch-action:pan-y'));
assert(!/preventDefault|setPointerCapture|touch-action:none/.test(source.slice(start,end)),'never block native pane scrolling');
console.log('PASS 300: vertical/diagonal swipe and pointer cancellation never change settings; intentional tap, horizontal drag, mouse, keyboard and thinner range remain available');
