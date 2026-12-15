'use strict';
const fs=require('node:fs'),assert=require('node:assert/strict');
function read(path,variant){
 const lines=fs.readFileSync(path,'utf8').split('\n').filter(x=>x.startsWith('MF_CLEAN_FULL_HOME '));
 assert.equal(lines.length,1);const value=JSON.parse(lines[0].slice('MF_CLEAN_FULL_HOME '.length));
 assert.equal(value.variant,variant);assert.equal(value.samples.length,3);assert.equal(value.warmSamples.length,3);
 assert.ok(value.samples.every(x=>x.firstRevisionHint===false)&&value.warmSamples.every(x=>x.firstRevisionHint===true));
 for(const x of [...value.samples,...value.warmSamples])assert.ok(x.poster>=x.tile&&x.tile>=x.api&&x.syncRequests>=1);
 return value;
}
function build(path,variant){
 const lines=fs.readFileSync(path,'utf8').split('\n').filter(x=>x.startsWith('MF_CLEAN_FULL_BUILD '));
 assert.equal(lines.length,1);const value=JSON.parse(lines[0].slice('MF_CLEAN_FULL_BUILD '.length));
 assert.equal(value.variant,variant);assert.equal(value.samples.length,3);assert.ok(value.samples.every(x=>Number.isFinite(x)&&x>0));
 assert.ok(value.projectionSeconds>0);return value;
}
const before=read(process.argv[2],'reference'),after=read(process.argv[3],'clean');
const buildBefore=build(process.argv[2],'reference'),buildAfter=build(process.argv[3],'clean');
assert.equal(buildBefore.fixtureRows,buildAfter.fixtureRows);
console.log('MF_CLEAN_FULL_BUILD_COMPARISON '+JSON.stringify({before:buildBefore,after:buildAfter,difference:buildAfter.median-buildBefore.median}));
function emptyServer(path,variant){
 const lines=fs.readFileSync(path,'utf8').split('\n').filter(x=>x.startsWith('MF_CLEAN_EMPTY_SERVER '));
 assert.equal(lines.length,1);const value=JSON.parse(lines[0].slice('MF_CLEAN_EMPTY_SERVER '.length));
 assert.equal(value.variant,variant);assert.equal(value.samples.length,3);assert.ok(value.samples.every(x=>x.response>0&&x.confirm>0));
 return value;
}
const emptyBefore=emptyServer(process.argv[2],'reference'),emptyAfter=emptyServer(process.argv[3],'clean');
assert.equal(emptyBefore.fixtureRows,emptyAfter.fixtureRows);
console.log('MF_CLEAN_EMPTY_SERVER_COMPARISON '+JSON.stringify({before:emptyBefore,after:emptyAfter,difference:emptyAfter.median-emptyBefore.median}));
for(const key of ['cpuThrottle','width','height','latencySeconds','downloadMbps','fixtureRows'])assert.equal(before[key],after[key]);
const compare=(b,a)=>Object.fromEntries(['api','mount','tile','poster','apiToTile','apiToPoster','imageRequests','syncRequests'].map(key=>[key,{before:b[key],after:a[key],difference:a[key]-b[key]}]));
console.log('MF_CLEAN_FULL_COMPARISON '+JSON.stringify({reference:'c098a0f640b6f0ac8e9f527f1e023ca260ddbb65',cold:compare(before.medians,after.medians),warm:compare(before.warmMedians,after.warmMedians),referenceSamples:{cold:before.samples.map(x=>x.poster),warm:before.warmSamples.map(x=>x.poster)},cleanSamples:{cold:after.samples.map(x=>x.poster),warm:after.warmSamples.map(x=>x.poster)},sameRunner:true,sequentialServers:true,fixtureRows:before.fixtureRows,physicalPhone:false}));
