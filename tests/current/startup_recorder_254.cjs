const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict');
const listeners={},window={addEventListener:(name,cb)=>listeners[name]=cb};
const ctx={window,URL,location:{href:'https://test.invalid/web/index.html',origin:'https://test.invalid'},performance:{now:()=>123}};
vm.runInNewContext(fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/startup.js','utf8'),ctx);
listeners.error({target:{tagName:'SCRIPT',src:'https://test.invalid/MisioFlix/assets/home.js?v=0.4.254.0&token=secret'}});
listeners.error({target:window,filename:'https://test.invalid/MisioFlix/assets/marks.js',message:'secret'});
listeners.error({target:{tagName:'SCRIPT',src:'https://foreign.invalid/MisioFlix/assets/home.js'}});
listeners.load({target:{tagName:'LINK',href:'https://test.invalid/MisioFlix/assets/theme.css?v=0.4.254.0'}});
listeners.unhandledrejection({reason:{stack:'Error secret\n at a (https://test.invalid/MisioFlix/assets/home.js?v=0.4.254.0:1:5)'}});
let data=window.MisioFlixStartup.snapshot();assert.equal(data.events.length,5);assert.equal(data.events[1].phase,'asset-error');assert.equal(data.events[2].phase,'script-error');assert.equal(data.events[4].phase,'rejection');assert.ok(!JSON.stringify(data).includes('secret'));assert.ok(!JSON.stringify(data).includes('https:'));
for(let i=0;i<100;i++)window.MisioFlixStartup.record('home.js','retry');assert.equal(window.MisioFlixStartup.snapshot().events.length,64);assert.ok(window.MisioFlixStartup.snapshot().dropped>0);
console.log('PASS 254: early load/error/rejection recorder, privacy filtering and capacity');

const home=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const begin=home.indexOf('  let queued=false;\n  function schedule(){'),end=home.indexOf('  // Jellyfin 12.4',begin);
assert.ok(begin>=0&&end>begin);
const scheduler=home.slice(begin,end);
function checkSchedule(overrides={},windowOverrides={},documentOverrides={},expected=0){
 const timers=[];let mounts=0;
 const host={};
 const c={homeRoot:null,ownPage:null,unitedState:null,startFailures:0,startRetryAt:0,
  homeRoute:()=>true,registryIdentity:()=> 'verified-session',safeReconcile:()=>mounts++,
  window:{MisioFlixMarks:{},MisioFlixCatalogRules:{},MisioFlixUnited:{},MisioFlixUnitedViews:{},
   setTimeout:(fn,delay)=>timers.push({fn,delay}),...windowOverrides},
  document:{hidden:false,querySelector:()=>host,...documentOverrides},...overrides};
 vm.createContext(c);vm.runInContext(scheduler,c);
 c.schedule();c.schedule();assert.equal(timers.length,1);assert.equal(timers[0].delay,expected);
 timers.shift().fn();assert.equal(mounts,1);
 c.schedule();assert.equal(timers.length,1);
}
checkSchedule();
checkSchedule({homeRoot:{isConnected:true}},{},{},180);
checkSchedule({ownPage:{root:{isConnected:true}}},{},{},180);
checkSchedule({registryIdentity:()=>''},{},{},180);
checkSchedule({startFailures:1},{},{},180);
checkSchedule({startRetryAt:Date.now()+10000},{},{},180);
checkSchedule({unitedState:{expired:true}},{},{},180);
checkSchedule({homeRoute:()=>false},{},{},180);
checkSchedule({}, {MisioFlixUnited:null},{},180);
checkSchedule({}, {MisioFlixPlayerActive:()=>true},{},180);
checkSchedule({}, {},{hidden:true},180);
checkSchedule({}, {},{querySelector:()=>null},180);
console.log('PASS cold mount scheduling: ready home without maintenance debounce, coalescing and existing retry guards');
