// 0.4.260 experiment only; never mounted or injected by MisioFlix.
// A real production host must supply a freshly authorized complete scene,
// exact data revisions and verified parity. No tokens or image URLs in keys.
import {CardRuntime} from './runtime.mjs';
const VIEWS=new Set(['phonePortrait','phoneLandscape','tablet','desktop']);
const CATEGORIES=new Set(['libraryRail','libraryPopup','proposalRail','proposalPopup','library']);
const canonical=value=>JSON.stringify(value,(_k,v)=>v&&typeof v==='object'&&!Array.isArray(v)?Object.fromEntries(Object.keys(v).sort().map(k=>[k,v[k]])):v);
const abort=()=>new DOMException('Rendering invalidated','AbortError');
export function bindAppearance(context,{width,height,themeRevision,fontRevision}){
  if(!context?.ready||!VIEWS.has(context.view)||!CATEGORIES.has(context.category)||!context.settings||!context.geometry)throw Error('Appearance not ready');
  if(![width,height,context.dpr].every(x=>Number.isFinite(x)&&x>0)||width*height*context.dpr**2>4000000)throw Error('Invalid measured geometry');
  if(typeof themeRevision!=='string'||!themeRevision||typeof fontRevision!=='string'||!fontRevision)throw Error('Missing style revision');
  // Include all resolved settings, not just template ID: editing a template,
  // resetting it, switching orientation, device or surface changes the key.
  const revision=canonical({engine:'0.4.260-lab1',view:context.view,category:context.category,settings:context.settings,geometry:context.geometry,dpr:context.dpr,themeRevision,fontRevision});
  return {width,height,revision};
}
export function referenceGeometry(card){
  // Read only; current HTML remains authoritative and interactive.
  const rect=card.getBoundingClientRect();const selectors=['.mf-home-poster','.mf-home-cover','.mf-home-card-title','.mf-home-card-desc','.mf-home-card-info-button','.mf-home-native-play','.mf-language-flags','.mf-home-stats'];
  return {width:rect.width,height:rect.height,parts:selectors.flatMap(selector=>[...card.querySelectorAll(selector)].map(node=>{const r=node.getBoundingClientRect(),s=getComputedStyle(node);return {selector,x:r.left-rect.left,y:r.top-rect.top,width:r.width,height:r.height,display:s.display,visibility:s.visibility,font:s.font,color:s.color,borderRadius:s.borderRadius};}))};
}
// Authorize must return an authoritative scope (server/user, NEVER token),
// item revision (cover tag, data, ratings, frames and flags), and scene.
// It is called for every access, even if a blob exists on disk. A second
// authorization before returning prevents exposing a revoked/stale candidate.
export class AppearanceBoundLab {
  constructor({context,authorize,persistent=null,runtimeFactory=options=>new CardRuntime(options),events=null}){
    this.context=context;this.authorize=authorize;this.persistent=persistent;this.runtimeFactory=runtimeFactory;this.events=events;this.epoch=0;this.closed=false;this.runtime=null;this.scope=null;this.jobs=0;
    this.invalidate=()=>{this.epoch++;const old=this.runtime;this.runtime=null;if(old)void old.dispose().catch(()=>{});};
    this.names=['misioflix-appearance-changed','misioflix-local-watch-changed','misioflix-mal-cache-changed','misioflix-personal-rating-changed','misioflix-language-index-revision','misioflix-language-index-observed','misioflix-resume-changed','hashchange','pagehide'];
    for(const n of this.names)events?.addEventListener(n,this.invalidate);
  }
  async prepare(id,category,geometry){
    if(this.closed||this.jobs>=2)throw abort();this.jobs++;const epoch=this.epoch;
    const check=()=>{if(this.closed||epoch!==this.epoch)throw abort();};
    try{
      const ctx=this.context(category),layout=bindAppearance(ctx,geometry);
      const first=await this.authorize(id,category);check();
      if(!first||!first.scope||first.model?.id!==id||typeof first.model.revision!=='string'||!first.model.revision||!Array.isArray(first.commands))throw Error('Not authorized');
      if(this.scope&&this.scope!==first.scope){this.invalidate();this.scope=null;throw abort();}
      this.scope=first.scope;
      if(!this.runtime)this.runtime=this.runtimeFactory({scope:first.scope,persistent:this.persistent,memoryLimit:16*1024*1024});
      const blob=await this.runtime.render(first.model,layout,first.commands,ctx.dpr);check();
      const fresh=await this.authorize(id,category);check();
      if(!fresh||fresh.scope!==first.scope||fresh.model?.id!==id||fresh.model.revision!==first.model.revision||bindAppearance(this.context(category),geometry).revision!==layout.revision)throw abort();
      return {blob,layout,parityVerified:false}; // no automatic production mount
    }finally{this.jobs--;}
  }
  async dispose({purge=false}={}){this.closed=true;this.epoch++;for(const n of this.names)this.events?.removeEventListener(n,this.invalidate);const runtime=this.runtime;this.runtime=null;if(runtime)await runtime.dispose({purge});else if(purge&&this.scope&&this.persistent)await this.persistent.clearScope(this.scope);}
}

// Read-only candidate adapter for a controlled visual comparison. Captures
// real DOM sizes and selected static layers, deliberately reports unsupported
// styling. Never passes a production image URL, token or HTML into the lab.
export function captureStaticCandidate(card){
  const bounds=card.getBoundingClientRect(),width=bounds.width,height=bounds.height;
  if(!(width>0&&height>0))throw Error('Unmeasurable reference');
  const commands=[],unsupported=new Set();
  const rect=node=>{const r=node.getBoundingClientRect();return {x:r.left-bounds.left,y:r.top-bounds.top,width:r.width,height:r.height};};
  const visible=node=>{const r=rect(node),s=getComputedStyle(node);return r.width>0&&r.height>0&&s.display!=='none'&&s.visibility!=='hidden';};
  const fill=node=>{const s=getComputedStyle(node),r=rect(node);if(s.backgroundColor!=='rgba(0, 0, 0, 0)'&&s.backgroundColor!=='transparent')commands.push({kind:'rect',...r,color:s.backgroundColor});if(s.backgroundImage!=='none')unsupported.add('background-image');if(s.boxShadow!=='none'||s.textShadow!=='none')unsupported.add('shadow');if(parseFloat(s.borderRadius)>0)unsupported.add('rounded clipping');};
  fill(card);const poster=card.querySelector('.mf-home-poster');if(poster&&visible(poster))fill(poster);
  const cover=card.querySelector('.mf-home-cover');if(cover&&visible(cover)){
    const url=cover.currentSrc||cover.src;
    if(cover.complete&&cover.naturalWidth&&(/^data:image\/png;base64,/i.test(url)||/^blob:/i.test(url)))commands.push({kind:'image',...rect(cover),url});else unsupported.add('reference image unavailable to isolated compositor');
    if(getComputedStyle(cover).objectFit!=='cover')unsupported.add('image object fit');
  }
  for(const node of card.querySelectorAll('.mf-home-card-title,.mf-home-card-desc,.mf-home-kind,.mf-home-year,.mf-home-genre,.mf-home-stat-number,.mf-mal-score-number')){
    if(!visible(node))continue;fill(node);const s=getComputedStyle(node),r=rect(node),text=node.textContent.trim();if(text)commands.push({kind:'text',x:r.x+parseFloat(s.paddingLeft||0),y:r.y+parseFloat(s.paddingTop||0),text,font:`${s.fontStyle} ${s.fontWeight} ${s.fontSize} ${s.fontFamily}`,color:s.color,maxWidth:r.width,baseline:'top'});
    unsupported.add('CSS text wrapping, ellipsis and font metrics');
  }
  if(card.querySelector('svg'))unsupported.add('SVG marks, flags and counts');
  if(card.querySelector('button,a'))unsupported.add('interactive controls, focus and hover');
  unsupported.add('dynamic frame, animations and pseudo-elements');
  return {width,height,commands,unsupported:[...unsupported],parityVerified:false};
}
