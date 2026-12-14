const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm'),assert=require('node:assert/strict'),test=require('node:test');
const web=path.join(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web');
const home=fs.readFileSync(path.join(web,'home.js'),'utf8'),mal=fs.readFileSync(path.join(web,'mal.js'),'utf8');
const id=n=>n.toString(16).padStart(32,'0'),h=n=>n.repeat(64);
function malContext(){
 const s={server:id(10),uid:id(11),token:'token',paint:0};const window={};const c=vm.createContext({window,document:{querySelectorAll:()=>[]},apiClient:()=>({serverId:s.server}),valid:v=>/^[a-f0-9]{32}$/i.test(v),compact:v=>String(v),userId:()=>s.uid,token:()=>s.token,homeRoute:()=>true,onUserSwitch:()=>{},loadBindings:()=>({}),decorateMalCards:()=>s.paint++,storedIndexState:()=>({entries:{},full:false}),saveCache:()=>{},saveIndexEntry:()=>{},sessionValidated:new Set(),schedule:()=>{},Date});
 vm.runInContext(mal.slice(mal.indexOf('  let homeArchive='),mal.indexOf('  function storeIndex('))+'\n'+mal.slice(mal.indexOf('  function storeVisible('),mal.indexOf('  function showDetailMalRating(')),c);
 return {s,c,window,apply:p=>window.MisioFlixApplyStartupMal(p,window.MisioFlixStartupMalGeneration())};
}
const entry=(n,status='watching')=>({mal_id:n,status,score:7});
const full=(account=42)=>({account,complete:true,full:true,asOf:'2025-01-01T00:00:00Z',count:1,entries:{1:entry(1)},versions:{1:h('a')},removed:[]});
test('MAL complete United snapshots are isolated; incomplete and obsolete delta packets cannot overwrite them',()=>{
 const {s,c,apply,window}=malContext();assert.ok(apply(full()));const first=s.paint;assert.equal(c.currentHomeArchive(s.uid).entries[1].status,'watching');
 assert.equal(apply({account:42,complete:false}).changed,false);assert.equal(s.paint,first);
 assert.equal(apply(full()).changed,false);assert.equal(s.paint,first);
 assert.equal(apply({...full(),full:false,entries:{},versions:{},removed:[]}),null);assert.equal(s.paint,first);
 assert.equal(apply({...full(),full:false,entries:{2:entry(2)},versions:{2:h('b')},removed:[1]}),null);
 assert.equal(apply({...full(),removed:[1]}),null);assert.equal(c.currentHomeArchive(s.uid).entries[1].status,'watching');
 const update=apply({...full(),entries:{2:entry(2)},versions:{2:h('b')}});assert.ok(update);assert.deepEqual([...update.changedIds].sort(),[1,2]);assert.equal(c.currentHomeArchive(s.uid).entries[1],undefined);assert.equal(c.currentHomeArchive(s.uid).entries[2].status,'watching');
 const old=window.MisioFlixStartupMalGeneration();s.uid=id(12);c.resetHomeArchive();assert.equal(window.MisioFlixApplyStartupMal(full(),old),null);assert.equal(c.currentHomeArchive(s.uid),null);
 assert.ok(apply(full(84)));s.server=id(13);assert.equal(c.currentHomeArchive(s.uid),null);
});
test('newer individual MAL edit survives older archive and account switch discards old entries',()=>{
 const {s,c,apply,window}=malContext();apply(full());const old=window.MisioFlixStartupMalGeneration();c.storeVisible(s.uid,1,entry(1,'completed'),true);
 assert.equal(window.MisioFlixApplyStartupMal(full(),old),null);assert.ok(apply(full()));assert.equal(c.currentHomeArchive(s.uid).entries[1].status,'completed');
 assert.ok(apply({account:99,complete:false}));assert.equal(c.currentHomeArchive(s.uid).full,false);assert.equal(c.currentHomeArchive(s.uid).entries[1],undefined);
});
test('Home never schedules a MAL pull; manual refresh is explicit and coalesced',async()=>{
 let calls=0,release,events=0;const window={dispatchEvent:()=>events++};const scope='server:user:token';
 const c=vm.createContext({window,onUserSwitch:()=>{},homeArchiveScope:()=>scope,request:async(path,method)=>{assert.equal(path,'/refresh');assert.equal(method,'POST');calls++;return await new Promise(r=>release=r);},Error,detailSessions:new Map(),sessionValidated:new Set(),homeArchiveGeneration:0,detailGeneration:0,detailPanel:null,currentDetail:'',currentDetailKey:'',indexRequestedUser:'',CustomEvent:class{constructor(type,opts){this.type=type;this.detail=opts.detail;}}});
 vm.runInContext(mal.slice(mal.indexOf('  const manualPulls='),mal.indexOf('  function mountRefreshButtons(')),c);
 assert.equal(calls,0);const a=c.refreshFromMal(),b=c.refreshFromMal();assert.equal(a,b);assert.equal(calls,1);release({changed:false});await a;assert.equal(events,0);
 const d=c.refreshFromMal();assert.equal(calls,2);release({changed:true});await d;assert.equal(events,1);assert(!mal.includes('function archivePulse('));
});

