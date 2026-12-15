'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),{execFileSync}=require('node:child_process');
module.exports=async({origin,username,password,server,admin,a,b,list,genre,custom,definition,req,post,wait,login,sync,verifyTitles,compact,limitedName,health})=>{
 const before='0.4.280.0',after='0.4.281.0',work=process.env.MF_LIVE_WORK,archive=process.env.MF_LIVE_UPGRADE_ZIP;
 assert.equal(health.version,before);assert.ok(work&&archive&&fs.existsSync(archive));
 const prefs='/MisioFlix/api/home/preferences',watch='/MisioFlix/api/home/watchlist';
 const rating=id=>'/MisioFlix/api/item/'+id+'/rating';
 const legacy={...definition,sort:'community',ranges:{community_rating:[0,10]}};
 await post(prefs,{action:'genre-layout',genres:['Drama'],order:[genre,custom],customCarousels:[legacy]},admin.token);
 const saved=(await req(prefs,{token:admin.token})).data;
 // 0.4.280 already normalizes legacy community rules on save.
 assert.deepEqual(saved.customCarousels,[definition]);
 const other=(await post('/Users/New',{Name:limitedName,Password:password},admin.token)).data;
 const otherId=compact(other.Id),policy=(await req('/Users/'+otherId,{token:admin.token})).data.Policy;
 await post('/Users/'+otherId+'/Policy',{...policy,EnableAllFolders:false,EnabledFolders:[a.Id],IsAdministrator:false},admin.token);
 const limited=await login(limitedName),pin='library:'+compact(a.Id);
 await post(prefs,{action:'pin',key:pin,pinned:true},limited.token);
 const privatePrefs=(await req(prefs,{token:limited.token})).data;
 const movies=list.filter(x=>x.Name.startsWith('MF Fixture A '));
 assert.equal(movies.length,12);const scored=compact(movies[0].Id),planned=compact(movies[1].Id),privatePlanned=compact(movies[2].Id);
 await post(rating(scored),{rating:8},admin.token);await post(rating(scored),{rating:6},limited.token);
 await post(watch+'/'+planned,{planned:true},admin.token);await post(watch+'/'+privatePlanned,{planned:true},limited.token);
 const plans=(await req(watch,{token:admin.token})).data,privatePlans=(await req(watch,{token:limited.token})).data;
 assert.deepEqual(Object.keys(plans).map(compact),[planned]);assert.deepEqual(Object.keys(privatePlans).map(compact),[privatePlanned]);
 let idle=0;await wait('upgrade library scan idle',async()=>{const tasks=(await req('/ScheduledTasks',{token:admin.token})).data;const scan=tasks.find(t=>t.Key==='RefreshLibrary'||t.Name==='Scan Media Library');assert.ok(scan);idle=scan.State==='Idle'?idle+1:0;return idle>=3;},60000);
 const old=await sync(admin,server,null,{fresh:true,label:'upgrade-old-admin'}),oldPrivate=await sync(limited,server,null,{fresh:true,label:'upgrade-old-limited'});
 verifyTitles(old.state,['A','B']);verifyTitles(oldPrivate.state,['A'],['B']);
 assert.equal(old.reply.data.diskPersisted,true);assert.equal(oldPrivate.reply.data.diskPersisted,true);
 assert.equal(old.state.entries.get(scored).row.card.userRating,8);assert.equal(oldPrivate.state.entries.get(scored).row.card.userRating,6);
 const plugins=path.join(work,'config','plugins'),oldDir=path.join(plugins,'MisioFlix_'+before),newDir=path.join(plugins,'MisioFlix_'+after);
 let newState,newPrivateState,changedPrefs,changedPlans,changedPrivatePlans;
 const install=async()=>{
  execFileSync('docker',['stop','mf-clean-live'],{stdio:'inherit'});
  assert.ok(fs.existsSync(oldDir));assert.ok(!fs.existsSync(newDir));
  // Preserve previous binary outside the plugin loader; do not touch config,
  // profiles, database, cache, media or browser storage.
  fs.renameSync(oldDir,path.join(work,'previous-plugin'));fs.mkdirSync(newDir);
  execFileSync('python3',['-m','zipfile','-e',archive,newDir],{stdio:'inherit'});
  assert.deepEqual(fs.readdirSync(newDir).sort(),['Jellyfin.Plugin.MisioFlix.dll','meta.json']);
  assert.equal(JSON.parse(fs.readFileSync(path.join(newDir,'meta.json'))).version,after);
  execFileSync('docker',['start','mf-clean-live'],{stdio:'inherit'});
  await wait('candidate loaded on same server',async()=>{const h=(await req('/MisioFlix/api/health',{token:admin.token})).data;return h?.enabled&&h.version===after;});
  assert.equal(compact((await req('/System/Info/Public')).data.Id),server);
  assert.equal(compact((await req('/Users/Me',{token:admin.token})).data.Id),admin.id);
  assert.equal(compact((await req('/Users/Me',{token:limited.token})).data.Id),limited.id);
  const updated=(await req(prefs,{token:admin.token})).data;
  assert.deepEqual(updated,saved);
  assert.deepEqual((await req(prefs,{token:limited.token})).data,privatePrefs);
  assert.deepEqual((await req(watch,{token:admin.token})).data,plans);
  assert.deepEqual((await req(watch,{token:limited.token})).data,privatePlans);
  assert.equal((await req(rating(scored),{token:admin.token})).data.rating,8);
  assert.equal((await req(rating(scored),{token:limited.token})).data.rating,6);
  const next=await sync(admin,server,old.state,{label:'upgrade-existing-admin'}),nextPrivate=await sync(limited,server,oldPrivate.state,{label:'upgrade-existing-limited'});
  verifyTitles(next.state,['A','B']);verifyTitles(nextPrivate.state,['A'],['B']);
  for(const [state,score,id] of [[next.state,8,planned],[nextPrivate.state,6,privatePlanned]]){
   assert.equal(state.entries.get(scored).row.card.userRating,score);assert.ok(state.entries.get(id).row.plannedAt);
  }
  // Make new changes on the candidate: rollback must not merely restore an
  // old backup that loses everything done after the upgrade.
  await post(prefs,{action:'genre-layout',genres:['Drama'],order:[genre,custom],customCarousels:[{...definition,name:'MF Own after upgrade'}]},admin.token);
  changedPrefs=(await req(prefs,{token:admin.token})).data;
  assert.equal(changedPrefs.customCarousels[0].name,'MF Own after upgrade');
  await post(rating(scored),{rating:9},admin.token);
  await post(rating(scored),{rating:7},limited.token);
  await post(watch+'/'+planned,{planned:false},admin.token);
  await post(watch+'/'+privatePlanned,{planned:false},limited.token);
  await post(watch+'/'+privatePlanned,{planned:true},admin.token);
  await post(watch+'/'+planned,{planned:true},limited.token);
  changedPlans=(await req(watch,{token:admin.token})).data;changedPrivatePlans=(await req(watch,{token:limited.token})).data;
  assert.deepEqual(Object.keys(changedPlans).map(compact),[privatePlanned]);assert.deepEqual(Object.keys(changedPrivatePlans).map(compact),[planned]);
  newState=(await sync(admin,server,next.state,{label:'candidate-changed-admin'})).state;
  newPrivateState=(await sync(limited,server,nextPrivate.state,{label:'candidate-changed-limited'})).state;
  assert.equal(newState.entries.get(scored).row.card.userRating,9);assert.equal(newPrivateState.entries.get(scored).row.card.userRating,7);
  console.log('MF_CLEAN_UPGRADE_DATA '+JSON.stringify({before,after,sameServer:true,sameUsers:true,preferences:true,legacySortMigrated:true,ratings:true,watchlists:true,isolated:true,adminRows:next.state.entries.size,limitedRows:nextPrivate.state.entries.size,adminMode:next.reply.data.mode,limitedMode:nextPrivate.reply.data.mode}));
 };
 const rollback=async()=>{
  assert.ok(newState&&newPrivateState);
  execFileSync('docker',['stop','mf-clean-live'],{stdio:'inherit'});
  fs.renameSync(newDir,path.join(work,'candidate-plugin'));
  fs.renameSync(path.join(work,'previous-plugin'),oldDir);
  execFileSync('docker',['start','mf-clean-live'],{stdio:'inherit'});
  await wait('reference reloaded on same server',async()=>{const h=(await req('/MisioFlix/api/health',{token:admin.token})).data;return h?.enabled&&h.version===before;});
  assert.equal(compact((await req('/System/Info/Public')).data.Id),server);
  assert.equal(compact((await req('/Users/Me',{token:admin.token})).data.Id),admin.id);
  assert.equal(compact((await req('/Users/Me',{token:limited.token})).data.Id),limited.id);
  assert.deepEqual((await req(prefs,{token:admin.token})).data,changedPrefs);
  assert.deepEqual((await req(prefs,{token:limited.token})).data,privatePrefs);
  assert.deepEqual((await req(watch,{token:admin.token})).data,changedPlans);
  assert.deepEqual((await req(watch,{token:limited.token})).data,changedPrivatePlans);
  assert.equal((await req(rating(scored),{token:admin.token})).data.rating,9);
  assert.equal((await req(rating(scored),{token:limited.token})).data.rating,7);
  const back=await sync(admin,server,newState,{label:'rollback-admin'}),backPrivate=await sync(limited,server,newPrivateState,{label:'rollback-limited'});
  verifyTitles(back.state,['A','B']);verifyTitles(backPrivate.state,['A'],['B']);
  for(const [state,score,id] of [[back.state,9,privatePlanned],[backPrivate.state,7,planned]]){
   assert.equal(state.entries.get(scored).row.card.userRating,score);assert.ok(state.entries.get(id).row.plannedAt);
  }
  console.log('MF_CLEAN_ROLLBACK_DATA '+JSON.stringify({from:after,to:before,sameServer:true,sameUsers:true,postUpgradeWritesRetained:true,ratings:true,watchlists:true,preferences:true,isolatedCatalogue:true,adminRows:back.state.entries.size,limitedRows:backPrivate.state.entries.size,adminMode:back.reply.data.mode,limitedMode:backPrivate.reply.data.mode}));
 };
 await require('./live-home.cjs')({origin,username,password,server,admin,variant:'reference',upgrade:{before,after,install,rollback}});
};
