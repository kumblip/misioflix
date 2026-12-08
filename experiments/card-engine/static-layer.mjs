// 0.4.261 laboratory only. No injection, no production replacement.
// The only rasterized layer is the cover. Live CSS, frame, text, flags,
// animation and native controls remain authoritative; never draw them twice.
import {bindAppearance} from './appearance-bound.mjs';
import {CardRuntime,PersistentBitmapCache} from './runtime.mjs';
const abort=()=>new DOMException('Static layer invalidated','AbortError');
export const makeStaticDisk=()=>new PersistentBitmapCache({name:'misioflix-static-card-layer-v1',limit:64*1024*1024,ttl:7*86400000});
function layoutFor(ctx,geometry){
  // Crop support deliberately restricted to the centered cover used by this lab.
  if(geometry.fit!=='cover'||geometry.position!=='50% 50%')throw Error('Unsupported cover geometry');
  const layout=bindAppearance(ctx,geometry);
  return {...layout,revision:JSON.stringify(['static-cover-261-v1',layout.revision,geometry.fit,geometry.position])};
}
function identity(result,id){
  if(!result||typeof result.scope!=='string'||!result.scope||result.id!==id||typeof result.posterRevision!=='string'||!result.posterRevision)throw Error('Not authorized');
  return {scope:result.scope,id,revision:result.posterRevision};
}
export class StaticLayerLab {
  constructor({context,authorize,persistent=null,events=null,runtimeFactory=o=>new CardRuntime(o)}){
    this.context=context;this.authorize=authorize;this.persistent=persistent;this.events=events;this.runtimeFactory=runtimeFactory;
    this.runtime=null;this.scope=null;this.epoch=0;this.closed=false;this.jobs=0;
    this.invalidate=()=>{this.epoch++;const old=this.runtime;this.runtime=null;if(old)void old.dispose().catch(()=>{});};
    // Dynamic watch/rating/flag changes do not change the cover pixels. Fresh
    // authorization is still required on every access. Appearance and route
    // changes cancel the current work; never retain an old scope across them.
    this.names=['misioflix-appearance-changed','hashchange','pagehide'];
    for(const n of this.names)events?.addEventListener(n,this.invalidate);
  }
  async prepare(id,category,geometry){
    if(this.closed||this.jobs>=2)throw abort();this.jobs++;const epoch=this.epoch;
    const check=()=>{if(this.closed||epoch!==this.epoch)throw abort();};
    try{
      const ctx=this.context(category);if(ctx?.category!==category)throw Error('Wrong surface');const layout=layoutFor(ctx,geometry);
      const auth=await this.authorize(id,category);check();const key=identity(auth,id);
      if(this.scope&&this.scope!==key.scope){this.invalidate();this.scope=null;throw abort();}
      this.scope=key.scope;
      if(!this.runtime)this.runtime=this.runtimeFactory({scope:key.scope,persistent:this.persistent,memoryLimit:16*1024*1024});
      // A warm layer does not even read the encoded cover. No URLs or tokens
      // cross the Worker boundary: only a bounded, already authorized Blob.
      const blob=await this.runtime.render(key,layout,async signal=>{
        check();if(typeof auth.readPoster!=='function')throw Error('Missing cover reader');
        const source=await auth.readPoster(signal);check();
        if(!(source instanceof Blob)||!/^image\/(?:png|jpeg|webp)$/i.test(source.type)||source.size>16*1024*1024||!source.size)throw Error('Unsupported cover source');
        return [{kind:'image',blob:source,x:0,y:0,width:layout.width,height:layout.height}];
      },ctx.dpr);check();
      const fresh=identity(await this.authorize(id,category),id);check();
      if(fresh.scope!==key.scope||fresh.revision!==key.revision||layoutFor(this.context(category),geometry).revision!==layout.revision)throw abort();
      return {blob,layout,layer:'cover-only',parityVerified:false};
    }finally{this.jobs--;}
  }
  async dispose({purge=false}={}){this.closed=true;this.epoch++;for(const n of this.names)this.events?.removeEventListener(n,this.invalidate);const runtime=this.runtime;this.runtime=null;if(runtime)await runtime.dispose({purge});else if(purge&&this.scope&&this.persistent)await this.persistent.clearScope(this.scope);}
}
