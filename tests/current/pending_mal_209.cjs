// Regression for the pending-MAL dialog originally introduced in 0.4.209.
// Since 0.4.218 selection is performed by the authenticated server endpoint,
// not by the retired client-side pendingMalItems catalogue filter.
const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict');
const js=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const css=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/theme.css','utf8');
const server=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Services/MisioFlixViewingCatalog.cs','utf8');
const id=n=>String(n).padStart(32,'0');
function element(tag,cls='',text=''){
  return {tag,cls,textContent:text,children:[],dataset:{},listeners:{},attrs:{},hidden:false,isConnected:true,
    appendChild(x){this.children.push(x);return x},replaceChildren(...nodes){this.children=nodes},
    setAttribute(k,v){this.attrs[k]=v},addEventListener(k,f){this.listeners[k]=f},focus(){}};
}
function find(el,cls){if(el.cls===cls)return el;for(const child of el.children){const found=find(child,cls);if(found)return found;}}
const row=(n,scope=n,type='Season')=>({id:id(n),scopeId:id(scope),type,title:'Anime '+n,local:{state:'started',count:0,watched:7,total:10},remote:{status:'watching',episodes:3,count:0},reasons:['Rozbieżność postępu']});
async function main(){
  const body=element('body');body.classList={add(){}};
  const requests=[],badges=[];
  let report={connected:true,count:26,unknown:1,items:[row(1,2,'Series'),...Array.from({length:25},(_,i)=>row(i+3)),{...row(100),scopeId:'invalid'},{...row(101),remote:null}]};
  const context={homeRoot:{isConnected:true},closeSearch(){},epoch:1,currentToken:()=> 'token',currentUserId:()=> 'uid',
    document:{activeElement:null,body},own:element,append:(el,...children)=>children.forEach(x=>el.appendChild(x)),
    set:(el,k,v)=>{el.setAttribute(k,v);return el},compactId:x=>x,validId:x=>/^[a-f0-9]{32}$/.test(x),isCurrent:n=>n===1,
    activeSearch:null,searchModal:null,window:{dispatchEvent(){}},Event:class{},
    request:async(path,method)=>{requests.push([path,method]);return report},updatePendingMalBadge:r=>badges.push(r)};
  const start=js.indexOf('  function openPendingMal('),end=js.indexOf('  function viewingTime(',start);
  assert(start>=0&&end>start,'pending MAL dialog must exist');
  vm.runInNewContext(js.slice(js.indexOf('  function createListingShell('),js.indexOf('  function closeSearch(){'))+js.slice(start,end)+'\nopenPendingMal()',context);
  await new Promise(resolve=>setImmediate(resolve));
  const overlay=context.searchModal,list=find(overlay,'mf-pending-mal-list'),status=find(overlay,'mf-home-search-status');
  const mainEl=find(overlay,'mf-home-search-modal-main');
  const more=mainEl.children.find(x=>x.textContent==='Wczytaj kolejne');
  assert.deepEqual(requests,[['/home/pending-mal','GET']]);
  assert.equal(badges[0].count,26);assert.equal(list.children.length,24);assert.equal(more.hidden,false);
  assert.equal(find(list.children[0],'mf-pending-mal-actions').children[0].attrs.href,'#/details?id='+id(2),'series MAL fallback links to exact season');
  assert.match(status.textContent,/Brak aktualnych danych MAL: 1/);
  more.listeners.click();assert.equal(list.children.length,26);assert.equal(more.hidden,true);
  report={connected:true,count:0,unknown:0,items:[]};await context.activeSearch.reload();
  assert.equal(list.children.length,0);assert.match(status.textContent,/Brak potwierdzonych rozbieżności/);
  report={connected:false,count:0,unknown:0,items:[]};await context.activeSearch.reload();assert.match(status.textContent,/Połącz konto/);
  // Selection moved to C#: check the original guarantees at their new boundary.
  assert(server.includes('AuthorizedViewingRows(origin,auth,uid,ids,cancel)'));
  assert(server.includes('AnimeSourceForItem(_library,item).Length==0'));
  assert(server.includes('if(item is not (Movie or Season))continue;'));
  assert(server.includes('siblings.Length==1'));assert(server.includes('siblings.Count(x=>ReadNfo'));
  assert(server.includes('editorId=parent.Id;editorType="Series"'));
  assert(server.includes('if(remote is null){unknown++;continue;}'));
  assert(server.includes('comparison.reasons.Length==0'));
  assert(css.includes('outline:4px solid var(--mf-frame-purple)'));assert(css.includes('--mf-frame-purple:#d38bff'));
  console.log('PASS 209/218 pending MAL: authenticated report contract, exact scope links, unknown exclusion, paging, empty/disconnected states, stronger outline');
}
main().catch(e=>{console.error(e);process.exitCode=1;});
