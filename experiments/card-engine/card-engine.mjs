// Experimental renderer: no dependency on Jellyfin DOM or React.
// A layout adapter supplies exact drawing commands and action rectangles.
// The production adapter is intentionally not implemented here.
export function cacheKey(scope, model, layout, dpr) {
  if (!scope || !model.id || model.revision == null || !layout.revision) throw new Error('Missing cache identity');
  return JSON.stringify([scope,model.id,model.revision,layout.revision,layout.width,layout.height,dpr]);
}
export function hitTest(zones,x,y) {
  return [...zones].reverse().find(z=>x>=z.x && y>=z.y && x<z.x+z.width && y<z.y+z.height) || null;
}
export function visibleRange({count,columns,rowHeight,scrollTop,height,overscan=2}) {
  if (!Number.isInteger(columns)||columns<1||rowHeight<=0||count<0) throw new Error('Invalid grid');
  const rows=Math.ceil(count/columns);
  const first=Math.min(rows,Math.max(0,Math.floor(scrollTop/rowHeight)-overscan));
  const last=Math.max(first,Math.min(rows,Math.ceil((scrollTop+height)/rowHeight)+overscan));
  return {start:Math.min(count,first*columns),end:Math.min(count,last*columns),height:rows*rowHeight};
}
export class BitmapCache {
  constructor(limit=32*1024*1024){this.limit=limit;this.bytes=0;this.entries=new Map();}
  get(key){const v=this.entries.get(key);if(!v)return null;this.entries.delete(key);this.entries.set(key,v);return v.blob;}
  put(key,blob){this.delete(key);if(blob.size>this.limit)return;this.entries.set(key,{blob});this.bytes+=blob.size;while(this.bytes>this.limit)this.delete(this.entries.keys().next().value);}
  delete(key){const v=this.entries.get(key);if(v){this.bytes-=v.blob.size;this.entries.delete(key);}}
  clear(){this.entries.clear();this.bytes=0;}
}
export async function compose(layout, commands, {dpr=1,signal,loadImage=async (url,signal)=>{const r=await fetch(url,{credentials:'same-origin',signal});if(!r.ok)throw new Error('Image fetch failed');return createImageBitmap(await r.blob());}}={}) {
  const check=()=>{if(signal?.aborted)throw new DOMException('Rendering canceled','AbortError');};check();
  const width=Math.ceil(layout.width*dpr),height=Math.ceil(layout.height*dpr);
  if(!Number.isFinite(width)||!Number.isFinite(height)||width<1||height<1||width*height>4000000)throw new Error('Invalid bitmap dimensions');
  const canvas=typeof OffscreenCanvas==='function'?new OffscreenCanvas(width,height):Object.assign(document.createElement('canvas'),{width,height});
  const ctx=canvas.getContext('2d');if(!ctx)throw new Error('Canvas unavailable');
  ctx.scale(dpr,dpr);
  for(const c of commands){
    check();ctx.save();
    try{
      if(c.kind==='image'){
        const img=c.blob instanceof Blob?await createImageBitmap(c.blob):await loadImage(c.url,signal);
        try{check();const scale=Math.max(c.width/img.width,c.height/img.height);const sw=c.width/scale,sh=c.height/scale;ctx.drawImage(img,(img.width-sw)/2,(img.height-sh)/2,sw,sh,c.x,c.y,c.width,c.height);}finally{img.close?.();}
      }else if(c.kind==='rect'){
        ctx.fillStyle=c.color;ctx.fillRect(c.x,c.y,c.width,c.height);
      }else if(c.kind==='text'){
        ctx.font=c.font;ctx.fillStyle=c.color;ctx.textBaseline=c.baseline||'top';ctx.textAlign=c.align||'left';ctx.fillText(String(c.text),c.x,c.y,c.maxWidth||layout.width);
      }else if(c.kind==='path'){
        const path=new Path2D(c.path);if(c.fill){ctx.fillStyle=c.fill;ctx.fill(path);}if(c.stroke){ctx.strokeStyle=c.stroke;ctx.lineWidth=c.lineWidth||1;ctx.stroke(path);}
      }else throw new Error('Unknown draw command');
    }finally{ctx.restore();}
  }
  check();return canvas.convertToBlob?canvas.convertToBlob({type:'image/png'}):new Promise((resolve,reject)=>canvas.toBlob(b=>b?resolve(b):reject(new Error('Encoding failed')),'image/png'));
}
// A single visual image, real accessible buttons for the actions. No cloned DOM.
export function mountCard(container,{blob,layout,zones,label,onAction}){
  const root=document.createElement('article');root.style.position='relative';root.style.width=layout.width+'px';root.style.height=layout.height+'px';root.setAttribute('aria-label',label);
  const image=document.createElement('img');const url=URL.createObjectURL(blob);image.src=url;image.alt='';image.draggable=false;image.style.cssText='display:block;width:100%;height:100%;pointer-events:none';root.append(image);
  for(const z of zones){const b=document.createElement('button');b.type='button';b.setAttribute('aria-label',z.label);b.style.cssText=`position:absolute;left:${z.x}px;top:${z.y}px;width:${z.width}px;height:${z.height}px;background:transparent;border:0;cursor:pointer;`;b.addEventListener('click',()=>onAction(z.action));root.append(b);}
  container.append(root);let disposed=false;return {root,dispose(){if(disposed)return;disposed=true;root.remove();URL.revokeObjectURL(url);}};
}

// Standalone virtual grid. The caller supplies already-authorized models and
// an async render(model) => {blob,layout,zones,label,onAction} adapter.
// This does not claim ownership of any Jellyfin route.
export function mountVirtualGrid(container,{models,columns,rowHeight,overscan=2,render,onError=()=>{}}){
  const spacer=document.createElement('div');spacer.style.position='relative';container.append(spacer);
  const mounted=new Map(),pending=new Map();let disposed=false,frame=0,generation=0;
  function update(){
    frame=0;if(disposed)return;
    const range=visibleRange({count:models.length,columns,rowHeight,scrollTop:container.scrollTop,height:container.clientHeight,overscan});
    spacer.style.height=range.height+'px';
    for(const [index,entry] of mounted){if(index<range.start||index>=range.end){entry.dispose();mounted.delete(index);}}
    for(const [index] of pending){if(index<range.start||index>=range.end)pending.delete(index);}
    // Limit in-flight work, not only mounted cards. Nearest visible rows first.
    const firstVisible=Math.floor(container.scrollTop/rowHeight)*columns;
    const order=Array.from({length:range.end-range.start},(_,i)=>range.start+i).sort((a,b)=>Math.abs(a-firstVisible)-Math.abs(b-firstVisible));
    for(const index of order){
      if(mounted.has(index)||pending.has(index)||failed.has(index))continue;
      if(inFlight>=2)break;
      const job={generation};pending.set(index,job);inFlight++;
      Promise.resolve().then(()=>render(models[index])).then(result=>{
        if(disposed||generation!==job.generation||pending.get(index)!==job)return;
        const entry=mountCard(spacer,result);entry.root.style.position='absolute';entry.root.style.top=Math.floor(index/columns)*rowHeight+'px';entry.root.style.left=(index%columns)*100/columns+'%';mounted.set(index,entry);
      }).catch(error=>{if(!disposed&&pending.get(index)===job){failed.add(index);onError(error,index);}}).finally(()=>{if(pending.get(index)===job)pending.delete(index);inFlight--;schedule();});
    }
  }
  let inFlight=0;const failed=new Set();
  // Failed items are not retried automatically on every animation frame.
  // update checks failed indices below; explicit invalidate retries them.
  function schedule(){if(!disposed&&!frame)frame=requestAnimationFrame(update);}
  container.addEventListener('scroll',schedule,{passive:true});
  const resize=typeof ResizeObserver==='function'?new ResizeObserver(schedule):null;resize?.observe(container);
  schedule();
  return {invalidate(index){failed.delete(index);pending.delete(index);mounted.get(index)?.dispose();mounted.delete(index);schedule();},dispose(){if(disposed)return;disposed=true;generation++;cancelAnimationFrame(frame);resize?.disconnect();container.removeEventListener('scroll',schedule);pending.clear();for(const entry of mounted.values())entry.dispose();mounted.clear();spacer.remove();}};
}
