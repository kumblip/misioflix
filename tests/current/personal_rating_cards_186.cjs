'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const web=path.resolve(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web');
const client=fs.readFileSync(path.join(web,'client.js'),'utf8'),home=fs.readFileSync(path.join(web,'home.js'),'utf8');
const api=new Function('globalThis',client.slice(client.indexOf('  function shortNumber('),client.indexOf('  function genres('))+';return stats;')({MisioFlixMarks:require('../../src/Jellyfin.Plugin.MisioFlix/Web/marks.js')});
const card=(rating)=>({getAttribute:key=>({'data-mf-user-rating':rating,'data-mf-seasons':'4','data-mf-episodes':'85'})[key]??null});
for(const kind of ['film','serial','odcinek']){
 const rows=api(card('9'),kind);assert.deepEqual(rows.at(-1),{value:'9',label:'Moja ocena Jellyfin',cls:'rating',color:'#ee9fc9'});
 for(const val of [null,'','0','11','-1','NaN'])assert(!api(card(val),kind).some(x=>x.cls==='rating'));
}
assert.equal(api(card('9'),'anime').at(-1).label,'Moja ocena MAL');
assert(!api(card('9'),'').some(x=>x.cls==='rating'));
class Elem {
 constructor(tag,cls='',value=''){this.tag=tag;this.className=cls;this.textContent=String(value);this.children=[];this.attributes={};this.dataset={};this.classList={add:()=>{}};}
 get childElementCount(){return this.children.length}
 appendChild(child){this.children.push(child);return child}
 setAttribute(k,v){this.attributes[k]=String(v)}
 addEventListener(){}
}
const id='a'.repeat(32),common={id,title:'Batman',type:'Series',hasPrimary:true,seasons:4,episodes:85,genres:[],userRating:9};
let override;
const ctx={registryIdentity:()=>'', // renderer-only fixture: no authenticated image pool
own:(...a)=>new Elem(...a),set:(el,k,v)=>{el.setAttribute(k,v);return el},append:(el,...children)=>children.forEach(c=>el.appendChild(c)),validId:()=>true,compactId:x=>x,nativeDetails:()=> '#/details',short:v=>v==null?'':String(v),paw:color=>new Elem('svg','paw',color),document:{createElement:tag=>new Elem(tag)},window:{MisioFlixPersonalRatingFor:()=>override}};
ctx.MisioFlixMarks=require('../../src/Jellyfin.Plugin.MisioFlix/Web/marks.js');vm.createContext(ctx);vm.runInContext(home.slice(home.indexOf('  function imageFor(item){'),home.indexOf('  // Pointer-driven mouse / stylus drag')),ctx);
const descend=x=>x.children.flatMap(c=>[c,...descend(c)]);
const ratings=x=>descend(ctx.makePoster(x)).filter(e=>e.attributes.title==='Moja ocena Jellyfin');
for(const type of ['Movie','Series','Season']){const result=ratings({...common,type});assert.equal(result.length,1);assert.equal(result[0].children[0].textContent,'9');assert.equal(result[0].children[1].textContent,'#ee9fc9');}
for(const item of [{...common,anime:true},{...common,type:'BoxSet'},{...common,userRating:0},{...common,userRating:null},{...common,userRating:11}])assert.equal(ratings(item).length,0);
override=10;assert.equal(ratings(common)[0].children[0].textContent,'10');assert.equal(ratings({...common,anime:true}).length,0);
// Exercise the real session-scoped override getter, including account change.
const begin=client.indexOf('  const personalRatingOverrides=new Map();'),end=client.indexOf('  // Jellyfin',begin);
let token='first';const win={ApiClient:{accessToken:()=>token}};const overrides=new Function('window','getToken',client.slice(begin,end)+';return {personalRatingFor,personalRatingOverrides};')(win,()=>token);
assert.equal(overrides.personalRatingFor(id),undefined);overrides.personalRatingOverrides.set(id,9);assert.equal(win.MisioFlixPersonalRatingFor(id),9);token='second';assert.equal(win.MisioFlixPersonalRatingFor(id),undefined);token='first';assert.equal(win.MisioFlixPersonalRatingFor(id),undefined);
console.log('PASS 186: native and custom local score paws, range, MAL separation, account scope');
