const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm'),crypto=require('node:crypto');
const text=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const code=text.slice(text.indexOf('  const sharedMetadata=new Map()'),text.indexOf('  async function requestUnshared('));
const id='a'.repeat(32),other='b'.repeat(32),hash=x=>crypto.createHash('sha256').update(JSON.stringify(x)).digest('hex');
let now=0,identity='session-A',calls=[],delay=null,denied=false,omit=false,malformed=false,legacy=false;
const tile=(id,extra={})=>({id,type:'Series',anime:true,title:'Anime',description:'Opis '.repeat(100),genres:['Fantasy'],watchStatus:'unwatched',userRating:null,...extra});
let first=tile(id),second=tile(other);
const ctx={owner:'token',currentToken:()=> 'token',registryIdentity:()=>identity,validId:x=>/^[a-f0-9]{32}$/.test(x),compactId:x=>String(x||'').replace(/-/g,'').toLowerCase(),Date:{now:()=>now},requestUnshared:async(path)=>{
 const u=new URL(path,'http://mock.invalid'),ids=u.searchParams.get('ids').split(','),known=new Map((u.searchParams.get('known')||'').split(',').filter(Boolean).map(s=>s.split(':'))), rows=[first,...(omit?[]:[second])].filter(r=>ids.includes(r.id));
 calls.push({path,known:known.size});if(denied)throw Error('HTTP 403');
 let data=rows;if(u.searchParams.get('cardSync')==='true'&&!legacy){const unchanged=[],changed=[];for(const item of rows){const h=hash(item);if(known.get(item.id)===h)unchanged.push(item.id);else changed.push({hash:h,item});}data={cardSync:1,unchanged,changed};if(malformed)data={cardSync:1,unchanged:[other],changed:[]};}
 if(delay){const wait=delay;delay=null;await wait;}
 return JSON.parse(JSON.stringify(data));
}};
vm.createContext(ctx);vm.runInContext(code+'\nthis.api={request,sharedCardStats,clearSharedMetadata,clearSharedCards,bump:()=>sharedCardGeneration++,saveSharedCard};',ctx);
const {request,sharedCardStats,clearSharedMetadata,bump}=ctx.api;
const rec='/home/recommendation-cards?ids='+id+','+other,lib='/home/library-cards?libraryId='+other+'&ids='+id+','+other;
(async()=>{
 let rows=await request(rec);assert.equal(rows.length,2);assert.equal(sharedCardStats().received,2);assert.equal(calls.at(-1).known,0);
 rows[0].title='Mutated UI object';rows=await request(lib);assert.equal(rows[0].title,'Anime');assert.equal(sharedCardStats().confirmed,2);assert.equal(calls.at(-1).known,2);assert.equal(calls.length,2);
 first=tile(id,{watchStatus:'watched',userRating:9,memberCollectionName:'Changed'});omit=true;rows=await request(lib);assert.equal(rows.length,1);assert.equal(rows[0].watchStatus,'watched');assert.equal(rows[0].userRating,9);assert.equal(sharedCardStats().size,1);assert.equal(sharedCardStats().omitted,1);
 denied=true;await assert.rejects(request(lib),/403/);denied=false;
 malformed=true;rows=await request(lib);assert.equal(rows.length,1);assert.equal(sharedCardStats().retries,1);assert.ok(!calls.at(-1).path.includes('cardSync'));malformed=false;
 let release;delay=new Promise(r=>release=r);const p=request(lib);bump();release();await p;assert.equal(sharedCardStats().retries,2);
 delay=new Promise(r=>release=r);const old=request(lib);identity='session-B';release();await assert.rejects(old,/Zmieniono sesję/);assert.equal(sharedCardStats().size,0);
 await request(lib);assert.equal(calls.at(-1).known,0);now=120001;assert.equal(sharedCardStats().size,1);
 legacy=true;rows=await request(lib);assert.equal(rows.length,1);assert.equal(sharedCardStats().legacy,1);legacy=false;
 clearSharedMetadata();await request(lib);assert.equal(sharedCardStats().size,1);clearSharedMetadata();assert.equal(sharedCardStats().size,0);
 const ctl=new AbortController();let releaseAbort;delay=new Promise(r=>releaseAbort=r);const aborted=request(lib,'GET',undefined,18000,ctl.signal);ctl.abort();releaseAbort();await assert.rejects(aborted,/Anulowano odczyt/);assert.equal(sharedCardStats().size,0);
 for(let i=0;i<11000;i++)ctx.api.saveSharedCard(i.toString(16).padStart(32,'0'),hash(i),JSON.stringify(tile(id,{description:'x'.repeat(5000)})));assert.ok(sharedCardStats().size<=16000);assert.ok(sharedCardStats().estimatedBytes<=96*1024*1024);
 console.log('PASS 256: authenticated conditional payloads, fresh changed fields, omitted IDs, denial, malformed fallback, generation and identity isolation, TTL, legacy');
})().catch(e=>{console.error(e);process.exitCode=1;});
