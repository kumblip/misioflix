const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm'),assert=require('node:assert/strict'),test=require('node:test');
const web=path.join(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web');
const home=fs.readFileSync(path.join(web,'home.js'),'utf8'),mal=fs.readFileSync(path.join(web,'mal.js'),'utf8');
const id=n=>n.toString(16).padStart(32,'0'),h=n=>n.repeat(64);
const row=n=>({id:id(n),type:'Movie',anime:false,library_ids:[id(9)],genres:['Fantasy']});
function context(){
 const c=vm.createContext({validId:v=>/^[a-f0-9]{32}$/i.test(v),compactId:v=>String(v||'').replace(/-/g,'').toLowerCase(),Error});
 vm.runInContext(home.slice(home.indexOf('  function startupVersionMap('),home.indexOf('  function startupAlive(')),c);return c;
}
test('delta preserves unchanged row identities, adds and removes only specified rows',()=>{
 const c=context(),a=row(1),b=row(2),d=row(3),base=c.startupVersionMap([a,b],{[a.id]:h('a'),[b.id]:h('b')});
 assert.equal(c.mergeStartupCatalog(base,{unchanged:true}),base);
 const result=c.mergeStartupCatalog(base,{changed:[d],versions:{[d.id]:h('c')},removed:[b.id],count:2});
 assert.equal(result.get(a.id),base.get(a.id));assert.equal(result.get(d.id).row,d);assert.equal(result.has(b.id),false);assert.equal(base.size,2);
 const changed={...a,genres:['Drama']};const next=c.mergeStartupCatalog(result,{changed:[changed],versions:{[a.id]:h('d')},removed:[],count:2});assert.equal(next.get(d.id),result.get(d.id));assert.equal(next.get(a.id).row,changed);
});
test('malformed catalog delta fails closed without mutating known rows',()=>{
 const c=context(),a=row(1),base=c.startupVersionMap([a],{[a.id]:h('a')});
 for(const packet of [{changed:[],versions:{},removed:[],count:2},{changed:[a],versions:{},removed:[],count:1},{changed:[],versions:{},removed:[id(5)],count:0}])assert.throws(()=>c.mergeStartupCatalog(base,packet));assert.equal(base.get(a.id).row,a);
});
function malContext(){
 const s={server:id(10),uid:id(11),token:'token',paint:0};const window={};const c=vm.createContext({window,document:{querySelectorAll:()=>[]},apiClient:()=>({serverId:s.server}),valid:v=>/^[a-f0-9]{32}$/i.test(v),compact:v=>String(v),userId:()=>s.uid,token:()=>s.token,homeRoute:()=>true,onUserSwitch:()=>{},loadBindings:()=>({}),decorateMalCards:()=>s.paint++,storedIndexState:()=>({entries:{},full:false}),saveCache:()=>{},saveIndexEntry:()=>{},sessionValidated:new Set(),Date});
 vm.runInContext(mal.slice(mal.indexOf('  let homeArchive='),mal.indexOf('  function loadIndex('))+'\n'+mal.slice(mal.indexOf('  function storeVisible('),mal.indexOf('  function showDetailMalRating(')),c);
 return {s,c,window,apply:p=>window.MisioFlixApplyStartupMal(p,window.MisioFlixStartupMalGeneration())};
}
const entry=(n,status='watching')=>({mal_id:n,status,score:7});
const full=(account=42)=>({account,complete:true,full:true,asOf:'2025-01-01T00:00:00Z',count:1,entries:{1:entry(1)},versions:{1:h('a')},removed:[]});
test('MAL complete snapshot and delta are isolated; incomplete same account retains last complete data',()=>{
 const {s,c,apply,window}=malContext();assert.ok(apply(full()));const first=s.paint;assert.equal(c.currentHomeArchive(s.uid).entries[1].status,'watching');
 assert.equal(apply({account:42,complete:false}).changed,false);assert.equal(s.paint,first);
 assert.equal(apply({...full(),full:false,entries:{},versions:{},removed:[]}).changed,false);assert.equal(s.paint,first);
 assert.ok(apply({...full(),full:false,entries:{2:entry(2)},versions:{2:h('b')},removed:[1]}));assert.equal(c.currentHomeArchive(s.uid).entries[1],undefined);
 const old=window.MisioFlixStartupMalGeneration();s.uid=id(12);c.resetHomeArchive();assert.equal(window.MisioFlixApplyStartupMal(full(),old),null);assert.equal(c.currentHomeArchive(s.uid),null);
 assert.ok(apply(full(84)));s.server=id(13);assert.equal(c.currentHomeArchive(s.uid),null);
});
test('newer individual MAL edit survives older archive and account switch discards old entries',()=>{
 const {s,c,apply,window}=malContext();apply(full());const old=window.MisioFlixStartupMalGeneration();c.storeVisible(s.uid,1,entry(1,'completed'));
 assert.equal(window.MisioFlixApplyStartupMal(full(),old),null);assert.ok(apply(full()));assert.equal(c.currentHomeArchive(s.uid).entries[1].status,'completed');
 assert.ok(apply({account:99,complete:false}));assert.equal(c.currentHomeArchive(s.uid).full,false);assert.equal(c.currentHomeArchive(s.uid).entries[1],undefined);
});
test('Home does not initiate a MAL archive pulse while capability is unresolved',async()=>{
 let calls=0;const window={MisioFlixHomeUsesStartupMal:()=>null};const c=vm.createContext({window,homeRoute:()=>true,userId:()=>id(11),valid:()=>true,token:()=> 't',request:async()=>{calls++;},Date});
 vm.runInContext('let lastArchivePulse=0,archivePulseUser="";'+mal.slice(mal.indexOf('  async function archivePulse('),mal.indexOf('  async function renderArchive(')),c);
 await c.archivePulse();assert.equal(calls,0);window.MisioFlixHomeUsesStartupMal=()=>true;await c.archivePulse();assert.equal(calls,0);window.MisioFlixHomeUsesStartupMal=()=>false;await c.archivePulse();assert.equal(calls,1);
});

const personal={nativeKnown:true,rating:8,nativeStatus:'watched',nativePlayCount:2,positionTicks:0,lastPlayed:'2026-01-01',favorite:false,localState:'watched',completedCount:2,round:2,hasLocalActivity:true,malPending:false,malStatus:null};
test('private delta retains technical identity and untouched records; profile is mandatory for private rows',()=>{
 const c=context(),a={...row(1),personal},b=row(2),base=c.startupVersionMap([a,b],{[a.id]:h('a'),[b.id]:h('b')});
 assert.equal(c.startupProfileMatches({profile:id(11),items:[a]},id(11)),true);
 assert.equal(c.startupProfileMatches({profile:id(11),items:[a]},id(12)),false);
 assert.equal(c.startupProfileMatches({items:[a]},id(11)),false);
 assert.equal(c.startupProfileMatches({items:[b]},id(11)),true);
 assert.equal(c.startupProfileMatches({unchanged:true},id(11),true),false);
 const changed={...a,personal:{...personal,rating:3}};
 const next=c.mergeStartupCatalog(base,{changed:[changed],versions:{[a.id]:h('c')},removed:[],count:2});
 assert.equal(next.get(a.id).technical,base.get(a.id).technical);assert.equal(next.get(a.id).technical.personal,undefined);
 assert.equal(next.get(a.id).row.personal.rating,3);assert.equal(base.get(a.id).row.personal.rating,8);assert.equal(next.get(b.id),base.get(b.id));
 const changes=c.startupPersonalChanges(base,next,[changed]);assert.equal(changes.size,1);assert.equal(changes.get(a.id).watch,false);
 const watch={...changed,personal:{...changed.personal,completedCount:3,round:3}};
 const updated=c.mergeStartupCatalog(next,{changed:[watch],versions:{[a.id]:h('d')},removed:[],count:2});
 assert.equal(c.startupPersonalChanges(next,updated,[watch]).get(a.id).watch,true);
 assert.throws(()=>c.startupVersionMap([{...a,personal:{...personal,rating:99}}],{[a.id]:h('a')}));
});
test('season personal change invalidates only its root',()=>{
 const c=context(),a={...row(1),type:'Season',parent_series_id:id(7),personal},b=row(2),base=c.startupVersionMap([a,b],{[a.id]:h('a'),[b.id]:h('b')});
 const change={...a,personal:{...personal,round:3}};const next=c.mergeStartupCatalog(base,{changed:[change],versions:{[a.id]:h('c')},removed:[],count:2});
 const affected=c.startupPersonalChanges(base,next,[change]);assert.equal(affected.size,1);assert.equal(affected.get(id(7)).type,'Series');assert.equal(affected.get(id(7)).watch,true);
});

test('technical-only initial baseline stays unknown, full personal delta is accepted and invalidates affected cards',()=>{
 const c=context(),a={...row(1),personal:null},b={...row(2),personal:null},base=c.startupVersionMap([a,b],{[a.id]:h('a'),[b.id]:h('b')});
 assert.equal(base.get(a.id).technical.personal,undefined);assert.equal(base.get(a.id).row.personal,null);
 const changed={...a,personal},next=c.mergeStartupCatalog(base,{changed:[changed],versions:{[a.id]:h('c')},removed:[],count:2});
 assert.equal(next.get(a.id).technical,base.get(a.id).technical);
 assert.equal(next.get(a.id).row.personal.rating,8);assert.equal(base.get(a.id).row.personal,null);
 assert.equal(c.startupPersonalChanges(base,next,[changed]).get(a.id).watch,true);
});

test('ready watchlist probe follows the existing startup abort signal',()=>{
 const legacy=home.slice(home.indexOf('  async function fetchCurrentCatalog('),home.indexOf('  async function getCatalogForSearch('));
 const startup=home.slice(home.indexOf('  async function getStartupRecommendationCatalog('),home.indexOf('  function acceptStartupMal('));
 assert.ok(legacy.includes("request('/home/watchlist/ready','GET',undefined,5000)"));
 assert.ok(!legacy.includes('job.controller.signal'));
 assert.ok(startup.includes("request('/home/watchlist/ready','GET',undefined,5000,job.controller.signal)"));
});
