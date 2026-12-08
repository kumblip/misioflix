const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict');
const src=fs.readFileSync(require('node:path').join(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web/client.js'),'utf8');
const code=src.slice(src.indexOf('  if(!window.MisioFlixFrameBatch'),src.indexOf('  // One observer for body-wide'));
let frames=[],errors=[];const window={requestAnimationFrame(fn){frames.push(fn);return frames.length||1;}};
vm.runInNewContext(code,{window,setTimeout(fn){errors.push(fn);}});const batch=window.MisioFlixFrameBatch,order=[];
batch.request(()=>{order.push('read1');return ()=>{order.push('write1');batch.request(()=>{order.push('read3');return()=>order.push('write3');});};});
const canceled=batch.request(()=>{order.push('canceled');});batch.cancel(canceled);
batch.request(()=>{order.push('read2');return()=>order.push('write2');});
assert.equal(frames.length,1);frames.shift()();assert.deepEqual(order,['read1','read2','write1','write2']);assert.equal(frames.length,1);frames.shift()();assert.deepEqual(order,['read1','read2','write1','write2','read3','write3']);assert.equal(batch.stats().pending,0);assert.equal(batch.stats().canceled,1);
// An exception in one module cannot starve the other module's write.
batch.request(()=>{throw Error('test');});batch.request(()=>()=>order.push('survived'));frames.shift()();assert.equal(order.at(-1),'survived');assert.equal(errors.length,1);assert.throws(errors[0],/test/);
const d=require('../../src/Jellyfin.Plugin.MisioFlix/Web/diagnostics.js').createDiagnostics({enabled:true});d.record('own-library.readWindow',2);d.record('own-library.commitWindow',3);d.record('own-library.renderWindow',5);assert.equal(d.snapshot().metrics.length,3);assert.equal(d.snapshot().metrics.find(x=>x.operation==='own-library.renderWindow').meanMs,5);
console.log('PASS 261: shared frame reads before writes, coalescing, cancellation, reentrant next frame, failure isolation and phase metrics');
