const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict');
const web='src/Jellyfin.Plugin.MisioFlix/Web/';const mal=fs.readFileSync(web+'mal.js','utf8'),home=fs.readFileSync(web+'home.js','utf8'),details=fs.readFileSync(web+'details.js','utf8');
function fn(s,start,end,name){return vm.runInNewContext(s.slice(s.indexOf(start),s.indexOf(end,s.indexOf(start)+1))+'\n'+name)}
const labels=fn(mal,'  function localMalSummaryLabels','  async function loadLocalMalView','localMalSummaryLabels');
assert.equal(labels({localActivity:false}),null);const first=labels({localActivity:true,state:'started',count:0,round:1,cycle:1,watched:7,total:10});assert.equal(first.Status,'Oglądane');assert.equal(first['Obejrzane odcinki'],'7/10');assert.equal(first['Ponowne obejrzenia'],'Pierwsza runda');
const re=labels({localActivity:true,state:'started',count:2,round:8,cycle:3,watched:7,total:10});assert.equal(re.Status,'Ponowne oglądanie');assert.equal(re['Ponowne obejrzenia'],'Runda 3 · Rewatch 2');
const time=fn(home,'  function viewingTime','  function openViewingStatistics','viewingTime');assert.equal(time(3665),'1 h 1 min');assert.equal(time(65),'1 min 5 s');assert.equal(time(-1),'0 s');
assert(details.includes("'?summaryOnly='+String(!expandedAtRequest)"));assert(details.includes("panel.addEventListener('toggle'"));assert(mal.includes('summaryOnly=true&malId='));
console.log('PASS 218: local MAL independent labels, exact scope cycle, observed time formatting, lazy history');
