const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict');
const html=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/configPage.html'),'utf8');
const start=html.indexOf('   async function install(){'),end=html.indexOf("   refs.check.addEventListener",start);
assert.ok(start>=0&&end>start);
async function scenario(fail){
 const calls=[],messages=[];const version='0.4.188.0';
 const context={snapshot:{installed:'0.4.187.0',remote:{repositoryVersion:version,repositoryTargetAbi:'12.4.0.0',gitHubVersion:version},catalog:{repoOK:true,repoUrl:'verified',versions:[{version}]}},refs:{install:{disabled:false}},norm:x=>String(x||''),window:{confirm:()=>true},GUID:'test',URLSearchParams,status:x=>messages.push(x),query:async(path,method,payload)=>{calls.push({path,method,payload});if(fail&&path.includes('before-update'))throw Error('backup failed');}};
 vm.createContext(context);await vm.runInContext(html.slice(start,end)+'\ninstall()',context);
 assert.equal(calls[0].path,'MisioFlix/api/backups/before-update');assert.equal(calls[0].payload.targetVersion,version);
 if(fail){assert.equal(calls.length,1);assert.match(messages.at(-1),/backup failed/);}else{assert.equal(calls.length,2);assert.match(calls[1].path,/Packages\/Installed\/MisioFlix/);}
}
(async()=>{await scenario(false);await scenario(true);console.log('PASS 187: installation awaits verified backup; failed backup prevents native installation');})().catch(error=>{console.error(error);process.exitCode=1;});
