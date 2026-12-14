/* MisioFlix United: one session-scoped, immutable record store.
 * No automatic installation or network requests on view navigation.
 * Transport/auth and the existing view rules are injected by home.js.
 */
(function(root,factory){
  const api=factory();if(typeof module==='object'&&module.exports)module.exports=api;else {
    root.MisioFlixUnited=api;
    if(typeof DedicatedWorkerGlobalScope!=='undefined'&&root instanceof DedicatedWorkerGlobalScope)api.installDiskWorker();
  }
})(globalThis,function(){'use strict';
  // Use the exact same versioned asset as the page, not a second codec.
  const workerAsset=globalThis.document?.currentScript?.src||null;
  const SCHEMA=1,MAX_ROWS=60000,MAX_HEADER_BYTES=4*1024*1024,MAX_BYTES=512*1024*1024,MAX_VIEW_BYTES=8*1024*1024,MAX_CAROUSEL_BYTES=32*1024*1024,MAX_CAROUSEL_VIEWS=16384;
  const guid=x=>typeof x==='string'&&/^[a-f0-9]{32}$/.test(x)&&x!=='0'.repeat(32);
  const hash=x=>typeof x==='string'&&/^[a-f0-9]{64}$/.test(x);
  const types=new Set(['Movie','Series','Season','BoxSet']);
  const need=(v,msg)=>{if(!v)throw Error(msg);};
  const plain=x=>x!==null&&typeof x==='object'&&!Array.isArray(x);
  const frozen=x=>{if(x&&typeof x==='object'&&!Object.isFrozen(x)){for(const v of Object.values(x))frozen(v);Object.freeze(x);}return x;};
  // JSON.parse without a reviver produces an exclusively owned, acyclic
  // graph. Avoid repeated Object.isFrozen checks and primitive recursion.
  // Never apply this shortcut to application objects or reused baselines.
  function freezeParsed(x){
    if(x===null||typeof x!=='object')return x;
    if(Array.isArray(x)){
      for(let i=0;i<x.length;i++){const v=x[i];if(v!==null&&typeof v==='object')freezeParsed(v);}
    }else{
      for(const k of Object.keys(x)){const v=x[k];if(v!==null&&typeof v==='object')freezeParsed(v);}
    }
    return Object.freeze(x);
  }
  // The one-shot worker verifies its private graph, sends only authenticated
  // raw frames, then terminates. The public decoder cannot opt into this.
  const PRIVATE_WORKER=Symbol('private worker verification');
  // Pure SHA-256 fallback for a Jellyfin server served over HTTP (no secure WebCrypto context).
  const K=new Uint32Array([0x428a2f98,0x71374491,0xb5c0fbcf,0xe9b5dba5,0x3956c25b,0x59f111f1,0x923f82a4,0xab1c5ed5,0xd807aa98,0x12835b01,0x243185be,0x550c7dc3,0x72be5d74,0x80deb1fe,0x9bdc06a7,0xc19bf174,0xe49b69c1,0xefbe4786,0x0fc19dc6,0x240ca1cc,0x2de92c6f,0x4a7484aa,0x5cb0a9dc,0x76f988da,0x983e5152,0xa831c66d,0xb00327c8,0xbf597fc7,0xc6e00bf3,0xd5a79147,0x06ca6351,0x14292967,0x27b70a85,0x2e1b2138,0x4d2c6dfc,0x53380d13,0x650a7354,0x766a0abb,0x81c2c92e,0x92722c85,0xa2bfe8a1,0xa81a664b,0xc24b8b70,0xc76c51a3,0xd192e819,0xd6990624,0xf40e3585,0x106aa070,0x19a4c116,0x1e376c08,0x2748774c,0x34b0bcb5,0x391c0cb3,0x4ed8aa4a,0x5b9cca4f,0x682e6ff3,0x748f82ee,0x78a5636f,0x84c87814,0x8cc70208,0x90befffa,0xa4506ceb,0xbef9a3f7,0xc67178f2]);
  const encoder=new TextEncoder(),hexTable=Array.from({length:256},(_,x)=>x.toString(16).padStart(2,'0'));
  const hex=xs=>{let result='';for(const x of xs)result+=hexTable[x];return result;};
  const trace=(event,counts)=>globalThis.MisioFlixDiagnosticSession?.united?.(event,counts);
  const phase=name=>globalThis.MisioFlixDiagnosticSession?.start?.('united.'+name)||(()=>{});
  const rotate=(x,n)=>(x>>>n)|(x<<(32-n));
  // Synchronous SHA has no await or externally supplied callback while these
  // buffers are in use. Reuse bounded scratch for small UTF-8 records; large
  // inputs still allocate only their actual encoded length.
  const hashScratch=new Uint8Array(16384),hashInput=new DataView(hashScratch.buffer);
  const hashTail=new Uint8Array(128),hashPadded=new DataView(hashTail.buffer),W=new Uint32Array(64);
  function sha256(value){
    let bytes,n,input;
    if(typeof value==='string'&&value.length<=5461&&typeof encoder.encodeInto==='function'){
      const encoded=encoder.encodeInto(value,hashScratch);
      need(encoded.read===value.length,'Incomplete United UTF-8 input');
      bytes=hashScratch;n=encoded.written;input=hashInput;
    }else{
      bytes=encoder.encode(value);n=bytes.length;input=new DataView(bytes.buffer,bytes.byteOffset,n);
    }
    const full=n-n%64,tailLength=n%64<56?64:128;
    hashTail.fill(0,0,tailLength);hashTail.set(bytes.subarray(full,n));hashTail[n%64]=128;
    hashPadded.setUint32(tailLength-8,Math.floor(n/0x20000000));hashPadded.setUint32(tailLength-4,n*8);
    let h0=0x6a09e667,h1=0xbb67ae85,h2=0x3c6ef372,h3=0xa54ff53a,h4=0x510e527f,h5=0x9b05688c,h6=0x1f83d9ab,h7=0x5be0cd19;
    for(let i=0;i<full+tailLength;i+=64){
      const v=i<full?input:hashPadded,offset=i<full?i:i-full;
      for(let j=0;j<16;j++)W[j]=v.getUint32(offset+j*4);
      for(let j=16;j<64;j++){const a=W[j-15],b=W[j-2];W[j]=(W[j-16]+(rotate(a,7)^rotate(a,18)^(a>>>3))+W[j-7]+(rotate(b,17)^rotate(b,19)^(b>>>10)))>>>0;}
      let a=h0,b=h1,c=h2,d=h3,e=h4,f=h5,g=h6,h=h7;
      for(let j=0;j<64;j++){const t1=(h+(rotate(e,6)^rotate(e,11)^rotate(e,25))+((e&f)^(~e&g))+K[j]+W[j])>>>0,t2=((rotate(a,2)^rotate(a,13)^rotate(a,22))+((a&b)^(a&c)^(b&c)))>>>0;h=g;g=f;f=e;e=(d+t1)>>>0;d=c;c=b;b=a;a=(t1+t2)>>>0;}
      h0=(h0+a)>>>0;h1=(h1+b)>>>0;h2=(h2+c)>>>0;h3=(h3+d)>>>0;h4=(h4+e)>>>0;h5=(h5+f)>>>0;h6=(h6+g)>>>0;h7=(h7+h)>>>0;
    }
    const word=x=>x.toString(16).padStart(8,'0');
    return word(h0)+word(h1)+word(h2)+word(h3)+word(h4)+word(h5)+word(h6)+word(h7);
  }
  // HTTP has no asynchronous WebCrypto. Yield only after a bounded amount
  // of synchronous work; no partial generation is ever published.
  function cooperativeHashBudget(){
    if(globalThis.crypto?.subtle||!globalThis.performance?.now||typeof globalThis.setTimeout!=='function')return null;
    let since=performance.now();
    return ()=>{
      if(performance.now()-since<12)return null;
      const wait=typeof globalThis.scheduler?.yield==='function'?globalThis.scheduler.yield():new Promise(resolve=>setTimeout(resolve,0));
      return wait.then(()=>{since=performance.now();});
    };
  }
  async function digest(text){if(globalThis.crypto?.subtle){return hex(new Uint8Array(await globalThis.crypto.subtle.digest('SHA-256',encoder.encode(text))));}return sha256(text);}
  const sessionKey=s=>s&&guid(s.server)&&guid(s.profile)&&typeof s.session==='string'&&s.session.length?JSON.stringify([s.server,s.profile,s.session]):null;
  const diskKey=s=>s.server+':'+s.profile;
  const manifest=(headerHash,entries)=>headerHash+'\n'+[...entries].sort((a,b)=>a[0]<b[0]?-1:a[0]>b[0]?1:0).map(([id,e])=>id+':'+e.hash+'\n').join('');
  function checkEntryEnvelope(e){
    need(plain(e)&&guid(e.id)&&hash(e.hash)&&typeof e.json==='string'&&e.json.length<=1024*1024,'Invalid United record envelope');
  }
  function checkedEntry(e,actualHash,privateWorker=false){
    need(actualHash===e.hash,'United record checksum mismatch');
    const row=JSON.parse(e.json);
    need(plain(row)&&row.id===e.id&&types.has(row.type)&&typeof row.title==='string'&&Array.isArray(row.library_ids)&&row.library_ids.every(guid)&&new Set(row.library_ids).size===row.library_ids.length,'Invalid United record');
    return {id:e.id,hash:e.hash,json:e.json,row:privateWorker?row:freezeParsed(row)};
  }
  async function parseEntry(e,privateWorker=false){
    checkEntryEnvelope(e);return checkedEntry(e,await digest(e.json),privateWorker);
  }
  function parseEntrySync(e,privateWorker=false){
    checkEntryEnvelope(e);return checkedEntry(e,sha256(e.json),privateWorker);
  }
  async function decodeHeader(json,expected,privateWorker=false){
    need(typeof json==='string'&&json.length<=MAX_HEADER_BYTES,'Invalid United header');const h=JSON.parse(json);
    need(plain(h)&&h.schemaVersion===SCHEMA&&h.server===expected.server&&h.profile===expected.profile&&Array.isArray(h.libraries)&&Array.isArray(h.coverage)&&h.coverage.every(x=>typeof x==='string')&&new Set(h.coverage).size===h.coverage.length,'United scope or schema mismatch');
    need((h.malAccount===null||Number.isSafeInteger(h.malAccount)&&h.malAccount>=0)&&typeof h.languageRevision==='string','Invalid United header revisions');
    const ids=new Set();for(const lib of h.libraries){need(plain(lib)&&guid(lib.id)&&typeof lib.name==='string'&&typeof lib.category==='string'&&!ids.has(lib.id),'Invalid library');ids.add(lib.id);}
    return {header:privateWorker?h:freezeParsed(h),headerHash:await digest(json),ids};
  }
  function checkLocalRelations(row,libraries){
    need(row.library_ids.every(id=>libraries.has(id)),'United row references inaccessible library');
    if(row.shelf_ids!==undefined)need(Array.isArray(row.shelf_ids)&&row.shelf_ids.every(id=>row.library_ids.includes(id)),'Invalid shelf membership');
    if(row.card!==undefined)need(plain(row.card)&&row.card.id===row.id&&row.card.type===row.type,'Invalid United card');
    if(row.cardVariants!==undefined)need(plain(row.cardVariants)&&Object.values(row.cardVariants).every(c=>plain(c)&&c.id===row.id&&c.type===row.type),'Invalid United card variant');
  }
  function checkRelations(entries,libraries,privateWorker=false){
    for(const {row} of entries.values()){
      if(!privateWorker)checkLocalRelations(row,libraries);
      if(row.type==='Season')need(guid(row.parent_series_id)&&entries.get(row.parent_series_id)?.row.type==='Series','Orphaned season');
      if(row.collection_ids!==undefined)need(Array.isArray(row.collection_ids)&&row.collection_ids.every(id=>guid(id)&&entries.get(id)?.row.type==='BoxSet'),'Invalid collection reference');
      if(row.member_ids!==undefined)need(row.type==='BoxSet'&&Array.isArray(row.member_ids)&&row.member_ids.every(id=>guid(id)&&entries.has(id)),'Invalid collection member');
    }
  }
  function carouselBits(value,count){
    if(typeof value!=='string'||!/^b1:[A-Za-z0-9_-]*$/.test(value))return null;
    try{const encoded=value.slice(3),raw=atob(encoded.replace(/-/g,'+').replace(/_/g,'/'));
      if(raw.length!==Math.ceil(count/8)||btoa(raw).replace(/=+$/,'').replace(/\+/g,'-').replace(/\//g,'_')!==encoded||count%8&&raw.charCodeAt(raw.length-1)>>(count%8))return null;
      return Uint8Array.from(raw,c=>c.charCodeAt(0));
    }catch{return null;}
  }
  const carouselViewList=views=>views==null?undefined:[...views].map(([key,membersJson])=>({key,membersJson}));
  async function decodeCarouselViews(packet,baseline,header,entries){
    if(header.carouselIndexHash===undefined){need(packet.carouselViews==null&&packet.removedCarouselViews==null,'Unexpected United carousel payload');return {views:null,bytes:0};}
    need(hash(header.carouselIndexHash)&&header.carouselIndex===undefined,'Invalid United carousel manifest');
    const changes=packet.carouselViews,removed=packet.removedCarouselViews;
    need(Array.isArray(changes)&&Array.isArray(removed)&&changes.length<=MAX_CAROUSEL_VIEWS&&removed.length<=MAX_CAROUSEL_VIEWS,'Invalid United carousel delta');
    const views=packet.mode==='full'?new Map():new Map(baseline?.carouselViews||[]),touched=new Set();
    need(packet.mode!=='full'||removed.length===0,'Invalid full carousel removal');
    for(const key of removed){need(typeof key==='string'&&views.has(key)&&!touched.has(key),'Invalid United carousel removal');touched.add(key);views.delete(key);}
    for(const view of changes){need(plain(view)&&typeof view.key==='string'&&view.key.length>0&&view.key.length<=20064&&typeof view.membersJson==='string'&&!touched.has(view.key),'Invalid United carousel record');touched.add(view.key);views.set(view.key,view.membersJson);}
    need(views.size<=MAX_CAROUSEL_VIEWS,'Too many United carousel views');
    let bytes=0,wireBytes=0;const hashes=[];
    for(const key of [...views.keys()].sort()){
      const raw=views.get(key);wireBytes+=encoder.encode(key).length+encoder.encode(raw).length+128;bytes+=6*(key.length+raw.length)+128;
      need(wireBytes<=MAX_CAROUSEL_BYTES&&bytes<=MAX_BYTES,'United carousel data budget exceeded');
      const list=JSON.parse(raw);need(Array.isArray(list)?new Set(list).size===list.length&&list.every(id=>guid(id)&&entries.has(id)):!!carouselBits(list,entries.size),'Invalid United carousel member');
      hashes.push(await digest(key)+':'+await digest(raw)+'\n');
    }
    need(await digest(hashes.join(''))===header.carouselIndexHash,'United carousel manifest checksum mismatch');
    return {views,bytes};
  }
  async function decode(packet,baseline,session,onVerifiedBatch=null,mode=null){
    const privateWorker=mode===PRIVATE_WORKER;
    need(plain(packet)&&packet.schemaVersion===SCHEMA&&hash(packet.revision)&&['full','delta','unchanged'].includes(packet.mode),'Invalid United response');
    need(Array.isArray(packet.changed)&&Array.isArray(packet.removed)&&packet.changed.length<=MAX_ROWS&&packet.removed.length<=MAX_ROWS,'Invalid United delta');
    // A verified, byte-identical header from the same bound session needs no
    // repeat JSON parse or SHA-256. No disk/wire data bypasses the first validation.
    if(packet.mode==='unchanged'){
      need(packet.headerEdits==null&&packet.carouselViews==null&&packet.removedCarouselViews==null,'Unexpected unchanged header delta');
      need(baseline&&packet.baseRevision===baseline.revision&&packet.changed.length===0&&packet.removed.length===0&&packet.revision===baseline.revision&&(packet.headerJson===''||packet.headerJson===baseline.headerJson)&&packet.count===baseline.entries.size&&baseline.header.server===session.server&&baseline.header.profile===session.profile,'Invalid unchanged packet');
      return {...baseline,changed:[],removed:[]};
    }
    if(privateWorker)need(packet.mode==='full'&&!baseline&&typeof onVerifiedBatch==='function','Invalid private United decode');
    if(packet.mode==='full')need(packet.baseRevision===null&&packet.removed.length===0&&packet.headerJson!=='','Invalid full snapshot');
    else need(baseline&&packet.baseRevision===baseline.revision&&baseline.header.server===session.server&&baseline.header.profile===session.profile,'United delta base mismatch');
    // Negotiated compact headers refer ONLY to the verified matching base.
    const edits=packet.headerEdits;
    if(edits!=null)need(packet.mode==='delta'&&packet.headerJson===''&&baseline&&Array.isArray(edits),'Invalid United header delta');
    const headerJson=edits!=null?patchHeader(baseline.headerJson,edits):packet.headerJson===''?baseline?.headerJson:packet.headerJson;
    const headerEnd=phase("decodeHeader");
    const {header,headerHash,ids}=baseline&&baseline.headerJson===headerJson&&baseline.header.server===session.server&&baseline.header.profile===session.profile&&baseline.headerHash
      ? {header:baseline.header,headerHash:baseline.headerHash,ids:new Set(baseline.header.libraries.map(x=>x.id))}:await decodeHeader(headerJson,session,privateWorker);
    headerEnd();const recordsEnd=phase("decodeRecords");
    const entries=packet.mode==='full'?new Map():new Map(baseline.entries),touched=new Set();
    for(const id of packet.removed){need(guid(id)&&entries.has(id)&&!touched.has(id),'Invalid removal');touched.add(id);entries.delete(id);}
    // Bound payload before parsing and hash only new/changed records; unchanged records retain object identity.
    let incoming=0;for(const e of packet.changed){need(plain(e)&&typeof e.json==='string','Invalid record');incoming+=6*e.json.length+1024;need(incoming<=MAX_BYTES,'United data budget exceeded');}
    const hashBudget=cooperativeHashBudget(),syncHash=!globalThis.crypto?.subtle;
    const reuse=e=>{
      const old=baseline?.entries.get(e.id);
      return old&&old.id===e.id&&old.hash===e.hash&&old.json===e.json?old:null;
    };
    function accept(entry){
      need(!touched.has(entry.id),'Duplicate United update');touched.add(entry.id);
      if(privateWorker){
        // Verify local fields while the full parsed row still exists. Keep
        // only cross-row relations and the hash for the final manifest.
        // The raw frame is independently rebuilt by the private receiver.
        const row=entry.row;checkLocalRelations(row,ids);
        const links={type:row.type};
        for(const k of ['parent_series_id','collection_ids','member_ids'])if(row[k]!==undefined)links[k]=row[k];
        entries.set(entry.id,{hash:entry.hash,row:links});
      }else{
        const old=entries.get(entry.id)||baseline?.entries.get(entry.id);
        entries.set(entry.id,old?.hash===entry.hash?old:entry);
      }
    }
    for(let i=0;i<packet.changed.length;i+=64){
      const end=Math.min(i+64,packet.changed.length);
      // HTTP: no per-row Promise, Promise.all array or async continuation
      // for a synchronous checksum. HTTPS keeps parallel native WebCrypto.
      if(syncHash){
        for(let j=i;j<end;j++){const e=packet.changed[j];accept(reuse(e)||parseEntrySync(e,privateWorker));}
      }else{
        const batch=await Promise.all(packet.changed.slice(i,end).map(e=>reuse(e)||parseEntry(e,privateWorker)));
        for(const entry of batch)accept(entry);
      }
      if(onVerifiedBatch)await onVerifiedBatch(packet.changed.slice(i,end));
      // Only a one-shot worker owns this packet. Never mutate public input.
      if(privateWorker)packet.changed.fill(null,i,end);
      if(end<packet.changed.length){const pause=hashBudget?.();if(pause)await pause;}
    }
    recordsEnd();const relationsEnd=phase("decodeRelations");
    need(entries.size===packet.count&&entries.size<=MAX_ROWS,'United count mismatch');
    let bytes=6*headerJson.length;
    if(privateWorker)bytes+=incoming;else for(const e of entries.values())bytes+=6*e.json.length+1024;
    need(bytes<=MAX_BYTES,'United data budget exceeded');checkRelations(entries,ids,privateWorker);
    if(header.carouselNextCheck!==undefined)need(Number.isSafeInteger(header.carouselNextCheck)&&header.carouselNextCheck>=0,'Invalid United carousel deadline');
    if(header.carouselIndex!==undefined){
      need(plain(header.carouselIndex),'Invalid United carousel index');
      for(const [key,list] of Object.entries(header.carouselIndex))need(typeof key==='string'&&(Array.isArray(list)?new Set(list).size===list.length&&list.every(id=>guid(id)&&entries.has(id)):!!carouselBits(list,entries.size)),'Invalid United carousel member');
    }
    relationsEnd();const carouselEnd=phase("decodeCarousels");
    const external=await decodeCarouselViews(packet,baseline,header,entries);bytes+=external.bytes;need(bytes<=MAX_BYTES,'United data budget exceeded');
    carouselEnd();const manifestEnd=phase("decodeManifest");
    need(await digest(manifest(headerHash,entries))===packet.revision,'United manifest checksum mismatch');
    manifestEnd();
    const changed=[],removed=[];for(const [id,e] of entries)if(baseline?.entries.get(id)?.hash!==e.hash)changed.push(id);
    if(baseline)for(const id of baseline.entries.keys())if(!entries.has(id))removed.push(id);
    return {revision:packet.revision,header,headerHash,headerJson,entries,bytes,changed,removed,carouselOrder:null,carouselViews:external.views};
  }
  const serialize=s=>({schemaVersion:SCHEMA,mode:'full',baseRevision:null,revision:s.revision,headerJson:s.headerJson,count:s.entries.size,changed:[...s.entries.values()].map(({id,hash,json})=>({id,hash,json})),removed:[],carouselViews:carouselViewList(s.carouselViews),removedCarouselViews:s.carouselViews==null?undefined:[]});
  // Disk codec preserves exact original wire bytes (including escaped Unicode,
  // number spellings and property order). JSON.stringify(JSON.parse(wire)) is
  // NOT a valid substitute for the canonical bytes authenticated by the server.
  const diskTechnical=new Set(['id','type','nativeType','title','search_titles','year','air_year','air_season','plot','kind','genres','has_image','date_added','season_number','mal_id','parent_series_id','pl_audio','pl_subtitles','en_subtitles','other_audio','other_subtitles','community_rating','duration_minutes','flags']);
  const diskCard=new Set(['id','serverId','type','title','year','format','description','genres','hasPrimary','malId']);
  const diskFacts=new Set(['id','type','title','year','parent_series_id','community_rating','duration_minutes']);
  function rawMembers(raw){
    if(typeof raw!=='string'||raw[0]!=='{'||raw.at(-1)!=='}')return null;
    const body=raw.slice(1,-1);if(body==='')return [];if(!body.trim())return null;
    const result=[];let depth=0,quoted=false,escaped=false,start=0;
    function add(end){const member=body.slice(start,end),match=/^\s*("(?:[^"\\]|\\.)*")\s*:\s*/s.exec(member);need(match,'Invalid United disk member');result.push({name:JSON.parse(match[1]),member,prefix:match[0],value:member.slice(match[0].length)});}
    for(let i=0;i<body.length;i++){
      const c=body[i];if(quoted){if(escaped)escaped=false;else if(c==='\\')escaped=true;else if(c==='"')quoted=false;continue;}
      if(c==='"')quoted=true;else if(c==='{'||c==='[')depth++;else if(c==='}'||c===']')depth--;else if(c===','&&depth===0){add(i);start=i+1;}
    }
    need(!quoted&&depth===0,'Invalid United disk object');add(body.length);return result;
  }
  function patchHeader(raw,edits){
    need(Array.isArray(edits)&&edits.length>0&&edits.length<=2048,'Invalid United header delta');
    const tree=new Map();let total=0;
    for(const edit of edits){
      need(plain(edit)&&Array.isArray(edit.path)&&edit.path.length>0&&edit.path.length<=3&&edit.path.every(k=>typeof k==='string'&&/^[A-Za-z0-9_]+$/.test(k))&&(edit.json===null||typeof edit.json==='string'),'Invalid United header edit');
      total+=edit.json?.length||0;need(total<=MAX_HEADER_BYTES,'United header delta too large');
      let map=tree;for(const k of edit.path.slice(0,-1)){if(!map.has(k))map.set(k,new Map());need(map.get(k) instanceof Map,'Conflicting United header edit');map=map.get(k);}
      const last=edit.path.at(-1);need(!map.has(last),'Duplicate United header edit');map.set(last,edit.json);
    }
    function apply(value,map){const members=rawMembers(value);need(members,'Invalid United header delta target');const out=new Map(members.map(m=>[m.name,m.member]));const prior=new Map(members.map(m=>[m.name,m]));
      for(const [name,change] of map){const old=prior.get(name);if(change instanceof Map){need(old,'Missing United header member');out.set(name,old.prefix+apply(old.value,change));}else if(change===null){need(old,'Missing United header removal');out.delete(name);}else{JSON.parse(change);out.set(name,(old?.prefix||JSON.stringify(name)+':')+change);}}
      return '{'+[...out.keys()].sort().map(k=>out.get(k)).join(',')+'}';
    }
    return apply(raw,tree);
  }
  // Only the private persistence preparation shares immutable tokens.
  // The persisted layout is unchanged; callers of diskCodec get fresh arrays.
  const layoutTokens=new Map([...new Set([...diskTechnical,...diskCard,...diskFacts])].map(name=>[name,Object.freeze(['s',name])]));
  function splitDiskObject(raw,kind,parsed=undefined,compact=false){
    const members=parsed===undefined?rawMembers(raw):parsed;if(!members)return {shared:{},layout:raw};
    const shared=Object.create(null),layout=[];
    for(const {name,member,prefix,value} of members){
      const fields=kind==='row'?diskTechnical:kind==='card'?diskCard:kind==='facts'?diskFacts:null;
      if(fields?.has(name)){shared[name]=member;layout.push(compact?layoutTokens.get(name):['s',name]);continue;}
      const nested=kind==='row'&&name==='facts'?'facts':kind==='row'&&name==='card'?'card':kind==='row'&&name==='cardVariants'?'variants':kind==='variants'&&(name==='anime'||name==='movies')?'card':null;
      const nestedMembers=nested?rawMembers(value):null;
      if(nestedMembers!==null){const part=splitDiskObject(value,nested,nestedMembers,compact);shared[name]=part.shared;layout.push(['n',name,prefix,part.layout]);}
      else layout.push(member);
    }
    return {shared,layout};
  }
  function joinDiskObject(shared,layout){
    if(typeof layout==='string')return layout;
    need(Array.isArray(layout)&&plain(shared),'Invalid United shared layout');
    // Preserve the raw canonical member bytes, without allocating a
    // temporary array of reconstructed members for every nested object.
    let result='{';
    for(let i=0;i<layout.length;i++){
      const part=layout[i];if(i)result+=',';
      if(typeof part==='string'){result+=part;continue;}
      need(Array.isArray(part)&&Object.hasOwn(shared,part[1]),'Missing United shared field');
      const value=shared[part[1]];
      if(part[0]==='s'){need(typeof value==='string','Invalid United shared field');result+=value;continue;}
      need(part[0]==='n'&&typeof part[2]==='string','Invalid United nested field');result+=part[2]+joinDiskObject(value,part[3]);
    }
    return result+'}';
  }
  function splitDiskHeader(raw){
    const parts=new Map();
    function walk(value,kind){const members=rawMembers(value);if(!members)return value;
      return members.map(m=>{
        if(kind==='entries'||kind==='versions'){const key=kind+':'+m.name;parts.set(key,m.member);return ['p',key];}
        const next=kind==='header'&&m.name==='mal'?'mal':kind==='mal'&&['entries','versions'].includes(m.name)?m.name:null;
        return next&&rawMembers(m.value)!==null?['n',m.prefix,walk(m.value,next)]:m.member;
      });
    }
    return {layout:walk(raw,'header'),parts};
  }
  function joinDiskHeader(layout,parts){
    if(typeof layout==='string')return layout;need(Array.isArray(layout),'Invalid United header layout');
    return '{'+layout.map(part=>{if(typeof part==='string')return part;need(Array.isArray(part),'Invalid United header member');if(part[0]==='p'){need(parts.has(part[1]),'Missing United MAL record');return parts.get(part[1]);}need(part[0]==='n','Invalid United header member');return part[1]+joinDiskHeader(part[2],parts);}).join(',')+'}';
  }
  const PARTIAL_ROWS=128,PARTIAL_BYTES=4*1024*1024,STARTUP_BYTES=256*1024;
  const startupFields=['schemaVersion','server','profile','malAccount','languageRevision','malConnection','libraries','legacyLibraries','carouselRules'];
  function partialIds(ids){return Array.isArray(ids)&&ids.length<=PARTIAL_ROWS&&ids.every(guid)&&new Set(ids).size===ids.length;}
  function startupFragment(raw){
    const h=JSON.parse(raw),small={};
    for(const k of startupFields)if(Object.hasOwn(h,k))small[k]=h[k];
    if(!Array.isArray(h.resume?.items))return null;
    small.resumeItems=h.resume.items.slice(0,16);small.resumeHasMore=h.resume.items.length>16;
    const ids=small.resumeItems.map(x=>x.catalog_id);
    if(!partialIds(ids))return null;
    const json=JSON.stringify(small);return encoder.encode(json).length<=STARTUP_BYTES?json:null;
  }
  // A separate physical DB, NOT an in-place upgrade of the rollback stores.
  // One transaction updates shared references, profile rows, MAL entries and
  // revision. Old data is never displayed before the authenticated exchange.
  // Dedicated one-shot worker: no token, network request, writes or
  // authorization decision. The returned state is only a private candidate.
  const DISK_WORKER_PROTOCOL=4;
  // A raw frame avoids JSON-stringifying and parsing the enclosing array of
  // record envelopes. UTF-16 lengths refer to the decoded text, not bytes.
  // Escape strings containing surrogate code units so TextEncoder cannot
  // silently replace a lone surrogate from an otherwise valid wire record.
  function frameWorkerBatch(batch){
    need(Array.isArray(batch)&&batch.length>0&&batch.length<=64,'Invalid United worker frame count');
    const parts=[];
    for(const e of batch){
      checkEntryEnvelope(e);
      const escaped=/[\uD800-\uDFFF]/.test(e.json),body=escaped?JSON.stringify(e.json):e.json;
      parts.push(e.id,e.hash,escaped?'1':'0',body.length.toString(16).padStart(8,'0'),body);
    }
    return encoder.encode(parts.join('')).buffer;
  }
  function createWorkerReceiver(scope){
    const entries=new Map(),decoder=new TextDecoder('utf-8',{fatal:true});
    let next=0,bytes=0,estimated=0,closed=false;
    function consume(index,buffer){
      need(!closed&&index===next&&next<MAX_ROWS&&buffer instanceof ArrayBuffer&&buffer.byteLength>0&&buffer.byteLength<=MAX_BYTES,'Invalid United worker sequence');
      bytes+=buffer.byteLength;need(bytes<=MAX_BYTES,'United worker transfer budget exceeded');
      const text=decoder.decode(buffer);let at=0,count=0;
      while(at<text.length){
        need(text.length-at>=105&&++count<=64,'Invalid United worker frame');
        const id=text.slice(at,at+32),hashValue=text.slice(at+32,at+96),flag=text[at+96],lengthText=text.slice(at+97,at+105);
        need(/^[0-9a-f]{8}$/.test(lengthText)&&['0','1'].includes(flag),'Invalid United worker frame length');
        const n=parseInt(lengthText,16);at+=105;
        need(n>0&&n<=6*1024*1024+2&&at+n<=text.length,'Invalid United worker frame length');
        const body=text.slice(at,at+n);at+=n;
        const json=flag==='1'?JSON.parse(body):body,e={id,hash:hashValue,json};
        checkEntryEnvelope(e);need(!entries.has(id)&&entries.size<MAX_ROWS,'Duplicate United worker record');
        estimated+=6*json.length+1024;need(estimated<=MAX_BYTES,'United worker data budget exceeded');
        entries.set(id,checkedEntry(e,hashValue));
      }
      need(count>0,'Empty United worker batch');next++;
    }
    function finish(metadata,total){
      need(!closed&&total===next,'Incomplete United worker stream');closed=true;
      if(metadata===null){need(next===0,'Unexpected United worker records');return null;}
      need(metadata instanceof ArrayBuffer&&bytes+metadata.byteLength<=MAX_BYTES,'United worker transfer budget exceeded');
      const m=JSON.parse(decoder.decode(metadata));
      need(plain(m)&&hash(m.revision)&&hash(m.headerHash)&&typeof m.headerJson==='string'&&m.headerJson.length<=MAX_HEADER_BYTES&&m.count===entries.size&&Number.isFinite(m.bytes)&&m.bytes>=0&&m.bytes<=MAX_BYTES&&estimated+6*m.headerJson.length<=MAX_BYTES,'Invalid United worker manifest');
      const header=JSON.parse(m.headerJson);
      need(plain(header)&&header.schemaVersion===SCHEMA&&header.server===scope.server&&header.profile===scope.profile,'United scope or schema mismatch');
      freezeParsed(header);
      const carouselViews=m.carouselViews===undefined?null:new Map(m.carouselViews.map(v=>[v.key,v.membersJson]));
      return {revision:m.revision,header,headerHash:m.headerHash,headerJson:m.headerJson,entries,bytes:m.bytes,changed:[...entries.keys()],removed:[],carouselOrder:null,carouselViews};
    }
    return {consume,finish};
  }
  function workerMetadata(state){
    return state?encoder.encode(JSON.stringify({
      revision:state.revision,headerHash:state.headerHash,headerJson:state.headerJson,
      bytes:state.bytes,count:state.entries.size,carouselViews:carouselViewList(state.carouselViews)
    })).buffer:null;
  }
  const WORKER_CHUNK_CHARS=256*1024,WORKER_CHUNK_ROWS=128;
  // Only canonical record text and the verified manifest cross the boundary.
  // Never structured-clone the expanded row graph; the receiver builds its
  // own normal JS objects from bounded UTF-8 batches.
  function packWorkerState(state){
    if(!state)return null;
    const metadata=workerMetadata(state);
    const chunks=[];let batch=[],chars=0,total=metadata.byteLength;
    function flush(){
      if(!batch.length)return;
      const buffer=encoder.encode(JSON.stringify(batch)).buffer;
      total+=buffer.byteLength;need(total<=MAX_BYTES,'United worker transfer budget exceeded');
      chunks.push(buffer);batch=[];chars=0;
    }
    for(const {id,hash,json} of state.entries.values()){
      if(batch.length&&(batch.length>=WORKER_CHUNK_ROWS||chars+json.length>WORKER_CHUNK_CHARS))flush();
      batch.push({id,hash,json});chars+=json.length;
    }
    flush();
    need(total<=MAX_BYTES,'United worker transfer budget exceeded');
    return {metadata,chunks};
  }
  async function unpackWorkerState(packed,scope,signal){
    if(packed===null)return null;
    need(plain(packed)&&packed.metadata instanceof ArrayBuffer&&Array.isArray(packed.chunks)&&packed.chunks.length<=MAX_ROWS,'Invalid United worker transfer');
    let bytes=packed.metadata.byteLength;
    for(const b of packed.chunks){need(b instanceof ArrayBuffer&&b.byteLength>0&&b.byteLength<=6*1024*1024+4096,'Invalid United worker batch');bytes+=b.byteLength;need(bytes<=MAX_BYTES,'United worker transfer budget exceeded');}
    need(bytes<=MAX_BYTES,'United worker transfer budget exceeded');
    const decoder=new TextDecoder('utf-8',{fatal:true});
    const m=JSON.parse(decoder.decode(packed.metadata));
    need(plain(m)&&hash(m.revision)&&hash(m.headerHash)&&typeof m.headerJson==='string'&&m.headerJson.length<=MAX_HEADER_BYTES&&Number.isSafeInteger(m.count)&&m.count>=0&&m.count<=MAX_ROWS&&Number.isFinite(m.bytes)&&m.bytes>=0&&m.bytes<=MAX_BYTES,'Invalid United worker manifest');
    const header=JSON.parse(m.headerJson);
    need(plain(header)&&header.schemaVersion===SCHEMA&&header.server===scope.server&&header.profile===scope.profile,'United scope or schema mismatch');
    freezeParsed(header);
    const entries=new Map();let since=performance.now(),size=6*m.headerJson.length;
    for(let i=0;i<packed.chunks.length;i++){
      need(!signal?.aborted,'United session superseded');
      const batch=JSON.parse(decoder.decode(packed.chunks[i]));
      need(Array.isArray(batch)&&batch.length>0&&batch.length<=WORKER_CHUNK_ROWS,'Invalid United worker batch');
      // Release the transferred backing store as soon as it is consumed.
      packed.chunks[i]=null;
      for(const e of batch){
        checkEntryEnvelope(e);need(!entries.has(e.id),'Duplicate United update');
        size+=6*e.json.length+1024;need(size<=MAX_BYTES&&entries.size<m.count,'United worker data budget exceeded');
        // The same versioned worker has already verified the raw bytes,
        // checksum, manifest and relations. Do not hash the record twice.
        entries.set(e.id,checkedEntry(e,e.hash));
      }
      if(performance.now()-since>=12&&i+1<packed.chunks.length){
        if(typeof globalThis.scheduler?.yield==='function')await globalThis.scheduler.yield();else await new Promise(resolve=>setTimeout(resolve,0));
        since=performance.now();
      }
    }
    need(!signal?.aborted,'United session superseded');
    need(entries.size===m.count,'United count mismatch');
    const carouselViews=m.carouselViews===undefined?null:new Map(m.carouselViews.map(v=>[v.key,v.membersJson]));
    return {revision:m.revision,header,headerHash:m.headerHash,headerJson:m.headerJson,entries,bytes:m.bytes,changed:[...entries.keys()],removed:[],carouselOrder:null,carouselViews};
  }
  function installDiskWorker(){
    globalThis.onmessage=async({data})=>{
      globalThis.onmessage=null;
      try{
        need(data?.protocol===DISK_WORKER_PROTOCOL&&['restore','wire','save-full'].includes(data.kind)&&typeof data.dbName==='string'&&guid(data.server)&&guid(data.profile),'Invalid United worker request');
        const scope={server:data.server,profile:data.profile},disk=indexedDBStorage({dbName:data.dbName,maxProfiles:data.maxProfiles,maxBytes:data.maxBytes,[PRIVATE_WORKER]:data.kind==='save-full'}),at=performance.now();
        let raw;
        if(data.kind==='restore')raw=await disk.read(diskKey(scope));
        else{
          need(data.blob instanceof Blob&&data.blob.size<=2*MAX_BYTES,'Invalid United wire blob');
          raw=JSON.parse(await data.blob.text());data.blob=null;
          need(raw?.mode==='full','Invalid United cold response');
        }
        const readMs=performance.now()-at;
        if(data.kind==='save-full'){
          // Only dispatched after the identical immutable Blob has passed
          // decode and publication in the bound page. Save the normal
          // serialized fields, not transient response metadata.
          need(raw.revision===data.revision&&Number.isFinite(data.bytes)&&data.bytes>=0&&data.bytes<=MAX_BYTES,'Invalid United save request');
          const {schemaVersion,mode,baseRevision,revision,headerJson,count,changed,removed,carouselViews,removedCarouselViews}=raw;
          const result=await disk.write(diskKey(scope),{schemaVersion,mode,baseRevision,revision,headerJson,count,changed,removed,carouselViews,removedCarouselViews},data.bytes);
          globalThis.postMessage({protocol:DISK_WORKER_PROTOCOL,kind:'saved',result,readMs,saveMs:performance.now()-at-readMs});return;
        }
        // At most two transferred batches remain unacknowledged. The
        // receiver stages records privately; only the final validated manifest
        // can complete the operation. Error/abort discards the entire stream.
        let sent=0,acked=0,wake=null,packMs=0,transferBytes=0,waitMs=0;
        globalThis.onmessage=({data:ack})=>{
          if(ack?.protocol!==DISK_WORKER_PROTOCOL||ack.kind!=='ack'||ack.index!==acked||acked>=sent)return;
          acked++;const resume=wake;wake=null;resume?.();
        };
        async function waitCredit(){
          if(sent-acked<2)return;
          const start=performance.now();await new Promise(resolve=>{wake=resolve;});waitMs+=performance.now()-start;
        }
        async function sendBatch(batch){
          await waitCredit();
          const start=performance.now(),buffer=frameWorkerBatch(batch);packMs+=performance.now()-start;
          transferBytes+=buffer.byteLength;need(transferBytes<=MAX_BYTES,'United worker transfer budget exceeded');
          const index=sent++;globalThis.postMessage({protocol:DISK_WORKER_PROTOCOL,kind:'batch',index,buffer,sendAt:performance.now(),origin:performance.timeOrigin},[buffer]);
        }
        const decoded=raw?await decode(raw,null,scope,async verified=>{
          let batch=[],chars=0;
          for(const e of verified){
            if(batch.length&&chars+e.json.length>WORKER_CHUNK_CHARS){await sendBatch(batch);batch=[];chars=0;}
            batch.push(e);chars+=e.json.length;
          }
          if(batch.length)await sendBatch(batch);
        },PRIVATE_WORKER):null;
        const decodeMs=performance.now()-at-readMs-packMs-waitMs,packAt=performance.now();
        const metadata=workerMetadata(decoded);packMs+=performance.now()-packAt;
        transferBytes+=metadata?.byteLength||0;need(transferBytes<=MAX_BYTES,'United worker transfer budget exceeded');
        const response=data.kind==='wire'?{mode:'full',count:raw.count,sourceRevision:raw.sourceRevision,accessRevision:raw.accessRevision,reconciliationPending:raw.reconciliationPending}:undefined;
        // Worker messages are FIFO; the final manifest follows every batch.
        globalThis.postMessage({protocol:DISK_WORKER_PROTOCOL,kind:'restored',metadata,batches:sent,response,readMs,decodeMs:Math.max(0,decodeMs),packMs,waitMs,transferBytes,sendAt:performance.now(),origin:performance.timeOrigin},metadata?[metadata]:[]);
      }catch(e){globalThis.postMessage({protocol:DISK_WORKER_PROTOCOL,kind:'restore-error',message:String(e?.message||e)});}
    };
  }
  async function callCatalogWorker(url,dbName,key,signal,kind='restore',extra={}){
    const isSave=kind==='save-full';
    if(signal?.aborted)throw Error('United session superseded');
    if(!url||typeof globalThis.Worker!=='function')return undefined;
    let worker;
    try{
      const asset=new URL(url,globalThis.location?.href);
      if(asset.origin!==globalThis.location?.origin||!['http:','https:'].includes(asset.protocol))return undefined;
      worker=new Worker(asset.href,{name:'misioflix-'+kind});
    }catch{return undefined;}
    const end=phase(kind==='restore'?'diskWorker':kind==='wire'?'wireWorker':'persistWorker');let reply,unpackMs=0,maxTransferMs=0,firstBatchAt=null;
    const [server,profile]=key.split(':'),receiver=isSave?null:createWorkerReceiver({server,profile});
    try{
      reply=await new Promise((resolve,reject)=>{
        let timer,finished=false;
        const settle=(value,error=false)=>{if(finished)return;finished=true;clearTimeout(timer);signal?.removeEventListener('abort',cancel);worker.terminate();error?reject(value):resolve(value);};
        const cancel=()=>settle(Error('United session superseded'),true);
        worker.onerror=e=>{e.preventDefault?.();settle(undefined);};
        worker.onmessageerror=()=>settle(undefined);
        worker.onmessage=e=>{
          if(finished)return;
          const message=e.data;
          if(message?.protocol!==DISK_WORKER_PROTOCOL){settle(undefined);return;}
          if(message.kind==='batch'&&!isSave){
            try{
              const at=performance.now();if(firstBatchAt===null){firstBatchAt=at;trace('disk-worker-first-batch');}
              const transfer=performance.timeOrigin+at-message.origin-message.sendAt;
              if(Number.isFinite(transfer)&&transfer>=0)maxTransferMs=Math.max(maxTransferMs,transfer);
              receiver.consume(message.index,message.buffer);unpackMs+=performance.now()-at;
              worker.postMessage({protocol:DISK_WORKER_PROTOCOL,kind:'ack',index:message.index});
            }catch(error){settle(error,true);}
            return;
          }
          settle(message);
        };
        timer=setTimeout(()=>settle(undefined),isSave?120000:15000);
        signal?.addEventListener('abort',cancel,{once:true});
        if(signal?.aborted){cancel();return;}
        try{worker.postMessage({protocol:DISK_WORKER_PROTOCOL,kind,dbName,server,profile,...extra});}catch{settle(undefined);}
      });
    }finally{end();}
    if(signal?.aborted)throw Error('United session superseded');
    if(reply?.protocol!==DISK_WORKER_PROTOCOL)return undefined;
    if(reply.kind==='restore-error')throw Error('United worker '+kind+': '+reply.message);
    if(isSave){
      if(reply.kind!=='saved')return undefined;
      trace('persist-worker-saved',{elapsedMs:Math.round(reply.saveMs)});
      return reply.result;
    }
    if(reply.kind!=='restored')return undefined;
    for(const [event,value] of [['disk-worker-read',reply.readMs],['disk-worker-decode',reply.decodeMs],['disk-worker-pack',reply.packMs],['disk-worker-transfer',Math.max(maxTransferMs,performance.timeOrigin+performance.now()-reply.origin-reply.sendAt)],['disk-worker-credit-wait',reply.waitMs],['disk-worker-unpack-cpu',unpackMs]])if(Number.isFinite(value)&&value>=0)trace(event,{elapsedMs:Math.round(value)});
    if(Number.isSafeInteger(reply.transferBytes)&&reply.transferBytes>=0)trace('disk-worker-bytes',{bytes:reply.transferBytes});
    const unpackEnd=phase(kind==='restore'?'diskWorkerUnpack':'wireWorkerUnpack');let d;
    try{d=receiver.finish(reply.metadata,reply.batches);}finally{unpackEnd();}
    if(kind==='wire'){
      need(d&&reply.response?.mode==='full'&&reply.response.count===d.entries.size,'Invalid United wire worker result');
      trace('wire-worker-decoded',{rows:d.entries.size});return {state:d,response:reply.response};
    }
    if(d)trace('disk-worker-restored',{rows:d.entries.size});
    return d;
  }
  function indexedDBStorage(options={}){
    const dbName=options.dbName||'mf-united-database-v1',maxProfiles=options.maxProfiles||4,limit=options.maxBytes||MAX_BYTES;
    const stores=['snapshots','meta','rows','shared','malEntries'];let promise;
    function open(){if(!globalThis.indexedDB)return Promise.reject(Error('IndexedDB unavailable'));if(!promise){
      let failed=false;const attempt=new Promise((resolve,reject)=>{
        const r=indexedDB.open(dbName,1);const fail=e=>{failed=true;reject(e);};
        r.onupgradeneeded=()=>{if(failed){r.transaction?.abort();return;}const db=r.result;db.createObjectStore('snapshots',{keyPath:'key'});db.createObjectStore('meta',{keyPath:'key'});db.createObjectStore('rows',{keyPath:['key','id']}).createIndex('byShared','sharedKey');db.createObjectStore('shared',{keyPath:'key'});db.createObjectStore('malEntries',{keyPath:['key','part']});};
        r.onsuccess=()=>{const db=r.result;if(failed){db.close();return;}if(!stores.every(x=>db.objectStoreNames.contains(x))){db.close();fail(Error('United database name conflicts with a rollback store'));return;}db.onversionchange=()=>{db.close();if(promise===tracked)promise=null;};resolve(db);};
        r.onerror=()=>fail(r.error);r.onblocked=()=>fail(Error('IndexedDB blocked'));
      });const tracked=attempt.catch(e=>{if(promise===tracked)promise=null;throw e;});promise=tracked;
    }return promise;}
    async function tx(mode,fn){const db=await open();return new Promise((resolve,reject)=>{
      const t=db.transaction(stores,mode);let value,error;const safe=cb=>event=>{try{cb(event);}catch(e){error=e;try{t.abort();}catch{};}};
      t.oncomplete=()=>resolve(value);t.onerror=()=>reject(error||t.error);t.onabort=()=>reject(error||t.error||Error('IndexedDB aborted'));
      try{fn(Object.fromEntries(stores.map(name=>[name,t.objectStore(name)])),x=>value=x,safe);}catch(e){error=e;try{t.abort();}catch{}reject(e);}
    });}
    const range=key=>IDBKeyRange.bound([key,''],[key,'\uffff']);
    const readReq=(r,safe,fn)=>{r.onsuccess=safe(()=>fn(r.result));};
    // Full restore only. Read a bounded key directory, then bulk-read exact
    // contiguous runs of required shared keys. Never fetch another profile's
    // unreferenced metadata merely because its hash lies between two keys.
    // Small/sparse sets and older IDB implementations retain point reads.
    function readSharedRows(s,key,rows,safe,done){
      const server=key.split(':')[0],prefix=server+':',positions=new Map();
      need(rows.length<=MAX_ROWS,'United disk row count exceeded');
      const changed=new Array(rows.length);
      let bytes=0;
      for(let i=0;i<rows.length;i++){
        const row=rows[i];
        need(row?.key===key&&guid(row.id)&&hash(row.hash)&&typeof row.sharedKey==='string'&&row.sharedKey.startsWith(prefix)&&hash(row.sharedKey.slice(prefix.length)),'Invalid United disk row');
        // Most shared hashes belong to exactly one row in this profile.
        // Avoid allocating a separate array for every single-row group.
        const group=positions.get(row.sharedKey);
        if(group===undefined)positions.set(row.sharedKey,i);
        else if(typeof group==='number')positions.set(row.sharedKey,[group,i]);
        else group.push(i);
      }
      const keys=[...positions.keys()].sort();
      if(!keys.length){done(changed);return;}
      function consume(k,entry){
        need(entry?.key===k&&entry.refs>0&&typeof entry.json==='string'&&entry.json.length<=6*1024*1024+4096,'Missing United shared record');
        const shared=JSON.parse(entry.json);
        const group=positions.get(k);
        function restore(i){
          const {id,hash,layout}=rows[i],json=joinDiskObject(shared,layout);
          bytes+=6*json.length+1024;need(bytes<=MAX_BYTES,'United data budget exceeded');
          changed[i]={id,hash,json};rows[i]=null;
        }
        if(typeof group==='number')restore(group);else for(const i of group)restore(i);
      }
      function dispatch(groups){
        const points=groups.filter(g=>g.length===1),bulk=groups.filter(g=>g.length>1);
        let pointCursor=0,bulkCursor=0,left=groups.length;
        const complete=next=>{if(!--left){done(changed);return;}next();};
        const nextPoint=()=>{
          if(pointCursor>=points.length)return;
          const k=points[pointCursor++][0];
          readReq(s.shared.get(k),safe,entry=>{consume(k,entry);complete(nextPoint);});
        };
        const nextBulk=()=>{
          if(bulkCursor>=bulk.length)return;
          const group=bulk[bulkCursor++];
          readReq(s.shared.getAll(IDBKeyRange.bound(group[0],group.at(-1)),group.length),safe,entries=>{
            need(entries.length===group.length,'Missing United shared record');
            for(let i=0;i<group.length;i++)consume(group[i],entries[i]);complete(nextBulk);
          });
        };
        for(let i=0;i<Math.min(128,points.length);i++)nextPoint();
        for(let i=0;i<Math.min(4,bulk.length);i++)nextBulk();
      }
      const point=()=>dispatch(keys.map(k=>[k]));
      if(keys.length<128||typeof s.shared.getAllKeys!=='function'){point();return;}
      // The listing is keys only, never raw metadata, bounded even if the
      // database contains many profiles or orphaned records.
      const cap=4*MAX_ROWS+1;
      readReq(s.shared.getAllKeys(IDBKeyRange.bound(keys[0],keys.at(-1)),cap),safe,directory=>{
        if(directory.length>=cap){point();return;}
        const groups=[];let group=[],matched=0;
        const flush=()=>{if(group.length){groups.push(group);group=[];}};
        for(const k of directory){
          if(!positions.has(k)){flush();continue;}
          group.push(k);matched++;
          if(group.length===256)flush();
        }
        flush();need(matched===keys.length,'Missing United shared record');
        dispatch(groups);
      });
    }
    async function prepare(key,packet){
      const server=key.split(':')[0];need(guid(server)&&guid(key.split(':')[1])&&key.split(':').length===2,'Invalid United disk scope');
      const changed=[],hashBudget=cooperativeHashBudget(),syncHash=!globalThis.crypto?.subtle;
      function split(e){
        const {shared,layout}=splitDiskObject(e.json,'row',undefined,true),json=JSON.stringify(shared);
        return {e,layout,json};
      }
      function record({e,layout,json},hashValue){
        return {row:{key,id:e.id,hash:e.hash,sharedKey:server+':'+hashValue,layout},json};
      }
      for(let i=0;i<packet.changed.length;i+=64){
        const end=Math.min(i+64,packet.changed.length);
        if(syncHash){
          // HTTP fallback is synchronous: do not schedule one Promise per row.
          for(let j=i;j<end;j++){const part=split(packet.changed[j]);changed.push(record(part,sha256(part.json)));}
        }else changed.push(...await Promise.all(packet.changed.slice(i,end).map(async e=>{
          const part=split(e);return record(part,await digest(part.json));
        })));
        // A private save worker owns the immutable Blob's decoded packet.
        // Keep only prepared rows as it progresses; public packets are intact.
        if(options[PRIVATE_WORKER]===true)packet.changed.fill(null,i,end);
        if(end<packet.changed.length){const pause=hashBudget?.();if(pause)await pause;}
      }
      const header=splitDiskHeader(packet.headerJson),headerHash=await digest(packet.headerJson);
      for(const view of packet.carouselViews||[])header.parts.set('carousel:'+view.key,view.membersJson);
      return {changed,header,headerHash,startup:startupFragment(packet.headerJson)};
    }
    function adjustReferences(s,oldRows,newRows,safe){
      const touched=new Map();for(const row of oldRows)if(row){need(typeof row.sharedKey==='string','Invalid United shared reference');touched.set(row.sharedKey,undefined);}
      for(const {row,json} of newRows)touched.set(row.sharedKey,json);
      // All profile row changes were queued first. The index supplies the
      // exact reference count even if the cached count was corrupted.
      for(const [key,newJson] of touched)readReq(s.rows.index('byShared').count(key),safe,refs=>readReq(s.shared.get(key),safe,old=>{
        if(refs===0){if(old)s.shared.delete(key);return;}
        const json=newJson??old?.json;need(typeof json==='string','Missing United shared metadata');
        if(!old||old.refs!==refs||old.json!==json)s.shared.put({key,json,refs});
      }));
    }
    // Yield to the IDB request event loop without leaving the transaction.
    // The next chunk is queued inside the previous chunk's last success.
    function putChunks(values,put,safe,done){
      const iterator=values[Symbol.iterator]();
      function next(){
        let last=null;
        for(let i=0;i<256;i++){const value=iterator.next();if(value.done){if(last)readReq(last,safe,done);else done();return;}last=put(value.value);}
        readReq(last,safe,next);
      }
      next();
    }
    async function save(key,baseRevision,packet,bytes,full){
      if(bytes>limit)return false;const prepEnd=phase("persistPrepare");let prepared;try{prepared=await prepare(key,packet);}finally{prepEnd();}
      const transactionEnd=phase("persistTransaction");let result;try{result=await tx('readwrite',(s,done,safe)=>{
        readReq(s.snapshots.get(key),safe,old=>{
          const delta=baseRevision!=null;
          if(delta&&!(old?.format===3&&old.packet.revision===baseRevision)){done({conflict:true});return;}
          const headerChanged=!delta||old.headerHash!==prepared.headerHash;
          readReq(s.meta.getAll(),safe,all=>{
            const evicted=[];let used=bytes,count=1;
            for(const x of all.filter(x=>x.key!==key).sort((a,b)=>b.at-a.at)){if(count>=maxProfiles||used+x.bytes>limit)evicted.push(x.key);else{used+=x.bytes;count++;}}
            const oldRows=[];let previousParts=[],exclusive=false;
            function readOldRows(){
              const requests=[];
              if(!delta)requests.push([s.rows.getAll(range(key)),x=>{for(const row of x)oldRows.push(row);}]);
              else for(const id of new Set([...packet.removed,...prepared.changed.map(x=>x.row.id)]))requests.push([s.rows.get([key,id]),x=>{if(x)oldRows.push(x);}]);
              for(const evict of evicted)requests.push([s.rows.getAll(range(evict)),x=>{for(const row of x)oldRows.push(row);}]);
              if(headerChanged&&delta)requests.push([s.malEntries.getAll(range(key)),x=>previousParts=x]);
              if(!requests.length)commit();else{let left=requests.length;for(const [request,consume] of requests)readReq(request,safe,value=>{consume(value);if(!--left)commit();});}
            }
            function commit(){
              if(!delta){s.rows.delete(range(key));s.malEntries.delete(range(key));}
              for(const id of packet.removed)s.rows.delete([key,id]);
              for(const evict of evicted){s.snapshots.delete(evict);s.meta.delete(evict);s.rows.delete(range(evict));s.malEntries.delete(range(evict));}
              function finish(){
              if(headerChanged){const before=new Map(previousParts.map(p=>[p.part,p.value]));
                for(const part of before.keys())if(!prepared.header.parts.has(part))s.malEntries.delete([key,part]);
                for(const [part,value] of prepared.header.parts)if(before.get(part)!==value)s.malEntries.put({key,part,value});
              }
              const {changed,removed,headerJson,carouselViews,removedCarouselViews,...manifest}=packet;
              s.snapshots.put({key,format:3,headerHash:prepared.headerHash,headerLayout:prepared.header.layout,packet:{...manifest,mode:'full',baseRevision:null},viewIndexes:old?.packet?.revision===packet.revision?old.viewIndexes:undefined});
              s.meta.put({key,bytes,at:Date.now(),revision:packet.revision,startup:prepared.startup});done({full:!delta,changed:packet.changed.length,removed:packet.removed.length});
              }
              if(exclusive){
                // Counts were read in this same readwrite transaction.
                // No other profile has a row referencing this shared store.
                // Rebuild exact references in bulk; do not read retired rows
                // or issue two requests per previous/new shared key.
                s.shared.clear();
                const refs=new Map();
                function* drainPrepared(){
                  for(let i=0;i<prepared.changed.length;i++){
                    const value=prepared.changed[i];prepared.changed[i]=null;yield value;
                  }
                }
                putChunks(drainPrepared(),({row,json})=>{
                  const old=refs.get(row.sharedKey);need(!old||old.json===json,'Conflicting United shared metadata');refs.set(row.sharedKey,{key:row.sharedKey,json,refs:(old?.refs||0)+1});
                  return s.rows.put(row);
                },safe,()=>putChunks(refs.values(),value=>{refs.delete(value.key);return s.shared.put(value);},safe,finish));
              }else{
                for(const {row} of prepared.changed)s.rows.put(row);
                adjustReferences(s,oldRows,prepared.changed,safe);finish();
              }
            }
            if(delta||new Set(prepared.changed.map(x=>x.row.id)).size!==prepared.changed.length){readOldRows();return;}
            readReq(s.rows.count(),safe,total=>{
              if(total===0){exclusive=true;commit();return;}
              readReq(s.rows.count(range(key)),safe,owned=>{
                if(owned===total){exclusive=true;commit();}
                else readOldRows();
              });
            });
          });
        });
      });
      }finally{transactionEnd();}
      if(result?.conflict){need(typeof full==='function','United disk base changed');return save(key,null,full(),bytes,null);}return result;
    }
    return {
      ...(options.worker?{readVerified:(key,signal)=>callCatalogWorker(options.workerUrl||workerAsset,dbName,key,signal)}:{}),
      ...(options.wireWorker?{
        decodeFull:(key,blob,signal)=>blob.size<=2*MAX_BYTES?callCatalogWorker(options.workerUrl||workerAsset,dbName,key,signal,'wire',{blob}):Promise.resolve(undefined),
        writeVerifiedFull:(key,blob,revision,bytes)=>blob.size<=2*MAX_BYTES?callCatalogWorker(options.workerUrl||workerAsset,dbName,key,null,'save-full',{blob,revision,bytes,maxProfiles,maxBytes:limit}):Promise.resolve(undefined)
      }:{}),
      // Only a transport hint, never a proof of disk integrity or access.
      // Old format-3 snapshots remain readable without a schema migration.
      readRevision:key=>tx('readonly',(s,done,safe)=>readReq(s.meta.get(key),safe,meta=>{
        if(hash(meta?.revision)){done(meta.revision);return;}
        readReq(s.snapshots.get(key),safe,value=>done(value?.format===3&&hash(value.packet?.revision)?value.packet.revision:null));
      })),
      // Private candidate, not an authorized response. Read meta and exact
      // row/shared primary keys in one transaction. Never read MAL parts,
      // view memberships or the full snapshot. Old records without E.2
      // startup metadata are a cache miss, not a reason to migrate here.
      readPartial:(key,revision,requested=null)=>{
        const parts=typeof key==='string'?key.split(':'):[];
        if(parts.length!==2||!parts.every(guid)||!hash(revision)||requested!==null&&!partialIds(requested))return Promise.resolve(null);
        const explicit=requested===null?null:requested.slice();
        return tx('readonly',(s,done,safe)=>readReq(s.meta.get(key),safe,meta=>{
          if(meta?.revision!==revision){done(null);return;}
          let metadataJson=null,ids=explicit;
          if(ids===null){
            if(typeof meta.startup!=='string'||encoder.encode(meta.startup).length>STARTUP_BYTES){done(null);return;}
            const h=JSON.parse(meta.startup);
            if(!plain(h)||h.server!==parts[0]||h.profile!==parts[1]||!Array.isArray(h.resumeItems)||
                h.resumeItems.length>16||typeof h.resumeHasMore!=='boolean'){done(null);return;}
            ids=h.resumeItems.map(x=>x.catalog_id);
            if(!partialIds(ids)){done(null);return;}
            metadataJson=meta.startup;
          }
          if(!ids.length){done({revision,metadataJson,rows:[]});return;}
          const rows=new Map(),common=new Map();let remaining=ids.length,bytes=metadataJson?encoder.encode(metadataJson).length:0;
          function finish(){
            const result=[];
            for(const id of ids){
              const row=rows.get(id),shared=common.get(row.sharedKey);
              const json=joinDiskObject(shared,row.layout);
              bytes+=encoder.encode(json).length+256;
              need(bytes<=PARTIAL_BYTES,'United partial data budget exceeded');
              result.push({id,hash:row.hash,json});
            }
            done({revision,metadataJson,rows:result});
          }
          for(const id of ids)readReq(s.rows.get([key,id]),safe,row=>{
            need(row?.key===key&&row.id===id&&hash(row.hash)&&typeof row.sharedKey==='string'&&
                row.sharedKey.startsWith(parts[0]+':')&&hash(row.sharedKey.slice(33)),'Invalid United partial row');
            rows.set(id,row);
            if(!--remaining){
              const keys=[...new Set([...rows.values()].map(r=>r.sharedKey))];let left=keys.length;
              for(const k of keys)readReq(s.shared.get(k),safe,entry=>{
                need(entry?.key===k&&entry.refs>0&&typeof entry.json==='string'&&
                    entry.json.length<=PARTIAL_BYTES,'Missing United partial shared record');
                common.set(k,JSON.parse(entry.json));if(!--left)finish();
              });
            }
          });
        }));
      },
      read:key=>tx('readonly',(s,done,safe)=>readReq(s.snapshots.get(key),safe,value=>{
        if(!value){done(null);return;}need(value.format===3,'Invalid United disk format');
        let changed=null,mal=null;
        function finish(){
          if(changed===null||mal===null)return;
          const headerJson=joinDiskHeader(value.headerLayout,new Map(mal.map(x=>[x.part,x.value])));
          const external=JSON.parse(headerJson).carouselIndexHash!==undefined;
          const carouselViews=external?mal.filter(x=>x.part.startsWith('carousel:')).map(x=>({key:x.part.slice(9),membersJson:x.value})):undefined;
          done({...value.packet,headerJson,changed,removed:[],carouselViews,removedCarouselViews:external?[]:undefined});
        }
        // Independent reads within one consistent transaction. Start both
        // before waiting for the shared row reconstruction.
        readReq(s.rows.getAll(range(key)),safe,rows=>readSharedRows(s,key,rows,safe,result=>{changed=result;finish();}));
        readReq(s.malEntries.getAll(range(key)),safe,result=>{mal=result;finish();});
      })),
      readViews:(key,revision)=>tx('readonly',(s,done,safe)=>readReq(s.snapshots.get(key),safe,value=>done(value?.packet?.revision===revision?value.viewIndexes||[]:[]))),
      writeViews:(key,revision,indexes)=>tx('readwrite',(s,done,safe)=>readReq(s.snapshots.get(key),safe,value=>{if(value?.packet?.revision!==revision){done(false);return;}s.snapshots.put({...value,viewIndexes:indexes});done(true);})),
      write:(key,packet,bytes)=>save(key,null,packet,bytes,null),
      writeDelta:(key,baseRevision,packet,bytes,full)=>save(key,baseRevision,packet,bytes,full),
      remove:key=>tx('readwrite',(s,done,safe)=>readReq(s.rows.getAll(range(key)),safe,rows=>{s.snapshots.delete(key);s.meta.delete(key);s.rows.delete(range(key));s.malEntries.delete(range(key));adjustReferences(s,rows,[],safe);})),
      clear:()=>tx('readwrite',s=>{for(const store of Object.values(s))store.clear();})
    };
  }
  // Experimental consumer of bounded server-authorized responses. The
  // injected transport MUST be authenticated and bind every returned field
  // (including optional row hashes) to this request. A disk revision or
  // local hash alone is never permission. No HTTP route or home.js switch
  // yet; this contract is intentionally distinct from full sync packets.
  // A shared, work-conserving queue. Concurrency is not a shelf count.
  // Re-evaluate priority at dispatch, not at enqueue, so scrolling can
  // promote a waiting shelf. Closing settles waiting promises immediately.
  function createPreviewQueue(limit=3){
    need(Number.isInteger(limit)&&limit>=1&&limit<=8,'Invalid United preview concurrency');
    const waiting=[];let active=0,closed=false,scheduled=false;
    function schedule(){
      if(closed||scheduled)return;scheduled=true;
      queueMicrotask(()=>{scheduled=false;pump();});
    }
    function pump(){
      if(closed)return;
      while(active<limit&&waiting.length){
        for(let i=waiting.length-1;i>=0;i--){
          let valid=false;try{valid=waiting[i].valid();}catch{}
          if(!valid)waiting.splice(i,1)[0].resolve(null);
        }
        if(!waiting.length)return;
        let best=0,bestPriority=Infinity;
        for(let i=0;i<waiting.length;i++){
          let value=Infinity;try{const p=waiting[i].priority();if(Number.isFinite(p))value=p;}catch{}
          if(value<bestPriority){best=i;bestPriority=value;}
        }
        const task=waiting.splice(best,1)[0];active++;
        Promise.resolve().then(()=>closed||!task.valid()?null:task.run())
          .then(value=>task.resolve(closed?null:value),error=>task.reject(error))
          .finally(()=>{active--;schedule();});
      }
    }
    return Object.freeze({
      enqueue:(run,priority=()=>0,valid=()=>true)=>new Promise((resolve,reject)=>{
        if(closed){resolve(null);return;}
        waiting.push({run,priority,valid,resolve,reject});schedule();
      }),
      close:()=>{closed=true;for(const task of waiting.splice(0))task.resolve(null);},
      stats:()=>({active,waiting:waiting.length,closed,limit})
    });
  }
  // One bounded, optional head start for authenticated visible previews.
  // Never grants access or changes catalog validation; cancellation releases
  // listeners and rejects a pending wait rather than dispatching a stale sync.
  function createStartupGate(maxWait=900){
    need(Number.isFinite(maxWait)&&maxWait>=0&&maxWait<=1500,'Invalid United startup gate');
    let released=false,timer=null,finish,reason=null;
    const watched=new Map(),done=new Promise(resolve=>{finish=resolve;});
    function release(why='released'){
      if(released)return;released=true;reason=why;clearTimeout(timer);
      for(const [area,listener] of watched)area.removeEventListener('load',listener,true);
      watched.clear();finish(why);
    }
    function visible(img){
      if(!img?.isConnected||!img.complete||!img.naturalWidth||!img.matches?.('img.mf-home-cover'))return false;
      const r=img.getBoundingClientRect(),w=img.ownerDocument?.defaultView;
      return !!w&&r.width>0&&r.height>0&&r.right>0&&r.bottom>0&&r.left<w.innerWidth&&r.top<w.innerHeight;
    }
    function watch(area){
      if(released||!area?.isConnected||watched.has(area))return;
      const listener=e=>{if(visible(e.target))release('poster');};
      watched.set(area,listener);area.addEventListener('load',listener,true);
      if([...area.querySelectorAll('img.mf-home-cover')].some(visible))release('poster');
    }
    async function wait(signal){
      if(signal?.aborted){release('cancelled');throw Error('United session superseded');}
      if(!released&&timer===null)timer=setTimeout(()=>release('timeout'),maxWait);
      const abort=()=>release('cancelled');signal?.addEventListener('abort',abort,{once:true});
      try{const result=await done;need(!signal?.aborted,'United session superseded');return result;}
      finally{signal?.removeEventListener('abort',abort);}
    }
    return Object.freeze({wait,watch,release,reason:()=>reason});
  }
  function createPartialReader({getSession,transport,storage=null,onError=()=>{}}){
    need(typeof getSession==='function'&&typeof transport==='function','Missing United partial adapter');
    let epoch=0;const controllers=new Set();
    function invalidate(){epoch++;for(const c of controllers)c.abort();controllers.clear();}
    async function read(kind,requested,expectedRevision,viewKey=null,rankLimit=10,seed=null,mode=null,includeMalFrames=false){
      const session=getSession(),identity=sessionKey(session),gen=epoch;
      need(identity,'No authenticated United session');
      need(expectedRevision===null||hash(expectedRevision),'Invalid United partial revision');
      need(typeof includeMalFrames==='boolean'&&(!includeMalFrames||kind!=='startup'&&hash(expectedRevision)),'Invalid United MAL frame request');
      if(kind==='slice')need(partialIds(requested)&&requested.length>0,'Invalid United partial IDs');
      if(['view','latest','random','history'].includes(kind))need(hash(expectedRevision)&&typeof viewKey==='string'&&viewKey.length>0&&viewKey.length<=20064,'Invalid United partial view');
      if(kind==='history')need(['recent','finish','oldest-played','rewatches'].includes(mode),'Invalid United history mode');
      if(['latest','random','history'].includes(kind))need([10,25].includes(rankLimit)&&(kind!=='random'||guid(seed)&&!/^0+$/.test(seed)),'Invalid United rank request');
      const ids=requested===null?null:requested.slice(),scope={server:session.server,profile:session.profile};
      const current=()=>epoch===gen&&sessionKey(getSession())===identity;
      const controller=new AbortController();controllers.add(controller);
      try{
        let hint=expectedRevision;
        if(!hint&&typeof storage?.readRevision==='function')try{
          const value=await storage.readRevision(diskKey(scope));if(hash(value))hint=value;
        }catch(e){if(current())onError(e);}
        need(current(),'United partial session superseded');
        const reply=Promise.resolve().then(()=>transport({kind,revision:hint,ids,key:viewKey,...(rankLimit!==10?{limit:rankLimit}:{}),...(seed?{seed}:{}),...(mode?{mode}:{}),...(includeMalFrames?{includeMalFrames:true}:{})},
          {signal:controller.signal,scope})).then(value=>({value}),error=>({failed:true,error}));
        // Local read overlaps the authenticated request; a failure here
        // does not prevent a complete live partial response.
        let candidate=null;
        if(!['view','latest','random','history'].includes(kind)&&hint&&typeof storage?.readPartial==='function')try{
          candidate=await storage.readPartial(diskKey(scope),hint,ids);
        }catch(e){if(current())onError(e);}
        const result=await reply;need(current(),'United partial session superseded');
        if(result.failed)throw result.error;
        const p=result.value;
        need(plain(p)&&p.kind===kind&&p.server===scope.server&&p.profile===scope.profile&&hash(p.revision)&&
          (!expectedRevision||p.revision===expectedRevision)&&Number.isSafeInteger(p.malAccount)&&p.malAccount>=0&&
          typeof p.reconciliationPending==='boolean'&&Array.isArray(p.rows)&&p.rows.length<=PARTIAL_ROWS,
          'Invalid authorized United partial response');
        const previewOnly=p.previewOnly===true;
        need((p.previewOnly===undefined||typeof p.previewOnly==='boolean')&&(!previewOnly||
          p.reconciliationPending&&!includeMalFrames&&(kind==='startup'&&p.resumeDeferred===true||
            kind==='latest'&&/^library:[0-9a-f]{32}$/.test(viewKey)||
            ['latest','random','history'].includes(kind)&&/^(genre:|genre-lang:genre:|custom:[0-9a-f]{32}$)/.test(viewKey))),
          'Invalid United provisional preview');
        let metadata=null,expectedIds=ids,bytes=0;
        if(kind==='startup'){
          need(typeof p.metadataJson==='string'&&typeof p.resumeDeferred==='boolean','Invalid United startup metadata');
          bytes=encoder.encode(p.metadataJson).length;need(bytes<=STARTUP_BYTES,'United startup metadata budget exceeded');
          metadata=JSON.parse(p.metadataJson);
          need(plain(metadata)&&metadata.schemaVersion===SCHEMA&&metadata.server===scope.server&&metadata.profile===scope.profile&&
            metadata.malAccount===p.malAccount&&Array.isArray(metadata.libraries)&&
            typeof metadata.languageRevision==='string'&&
            Object.keys(metadata).every(k=>startupFields.includes(k)||k==='resumeItems'||k==='resumeHasMore'),
            'Invalid United startup scope or fields');
          const libIds=metadata.libraries.map(l=>l?.id);
          need(libIds.every(guid)&&new Set(libIds).size===libIds.length,'Invalid United startup libraries');
          if(p.resumeDeferred){
            need(!Object.hasOwn(metadata,'resumeItems')&&!Object.hasOwn(metadata,'resumeHasMore'),'Deferred United resume leaked');
            expectedIds=[];
          }else{
            need(Array.isArray(metadata.resumeItems)&&metadata.resumeItems.length<=16&&typeof metadata.resumeHasMore==='boolean','Invalid United startup resume');
            expectedIds=metadata.resumeItems.map(x=>x?.catalog_id);
          }
        }
        if(['view','latest','random','history'].includes(kind)){
          need(p.key===viewKey&&p.offset===0&&p.nextOffset===null&&(!p.reconciliationPending||previewOnly)&&
            (kind==='view'||p.rows.length<=rankLimit&&(p.limit===undefined?rankLimit===10:p.limit===rankLimit))&&
            (kind!=='random'||p.seed===seed)&&(kind!=='history'||p.mode===mode),'Incomplete United partial view');
          expectedIds=p.rows.map(r=>r?.id);
        }
        need(partialIds(expectedIds)&&p.rows.length===expectedIds.length&&p.rows.every((r,i)=>plain(r)&&r.id===expectedIds[i]),
          'Invalid United partial row identities');
        const local=new Map(candidate?.revision===p.revision&&Array.isArray(candidate.rows)?candidate.rows.map(r=>[r.id,r]):[]);
        const rows=[];
        for(const proof of p.rows){
          // Hash-only receipts are an optional future transport form. For
          // D's existing full-row response, verify the live bytes directly.
          const e=typeof proof.json==='string'?{id:proof.id,json:proof.json,hash:proof.hash??await digest(proof.json)}:local.get(proof.id);
          need(e&&e.id===proof.id&&(!Object.hasOwn(proof,'json')||typeof proof.json==='string')&&
            (typeof proof.json==='string'||hash(proof.hash)&&e.hash===proof.hash),'Missing verified United partial row');
          bytes+=typeof e.json==='string'?encoder.encode(e.json).length+256:PARTIAL_BYTES+1;
          need(bytes<=PARTIAL_BYTES,'United partial data budget exceeded');
          const entry=await parseEntry(e);
          if(metadata)need(entry.row.library_ids.every(id=>metadata.libraries.some(l=>l.id===id)),'United partial inaccessible library');
          rows.push(entry.row);
        }
        let malFrames=null;
        if(includeMalFrames){
          const ids=new Set();
          for(const row of rows){
            const w=row.watch;
            if(w?.anime!==true||['unwatched','started','watched'].includes(w.localState))continue;
            need(Number.isSafeInteger(w.malId)&&w.malId>0&&w.malId<=2147483647,'Invalid United MAL binding');
            ids.add(String(w.malId));
          }
          need(!p.reconciliationPending&&plain(p.malFrames)&&Object.keys(p.malFrames).length===ids.size&&
            (!ids.size||p.malAccount>0)&&Object.entries(p.malFrames).every(([k,s])=>ids.has(k)&&
              ['completed','watching','on_hold','dropped','plan_to_watch','absent'].includes(s)),'Invalid United MAL frame receipt');
          malFrames={...p.malFrames};
        }else need(p.malFrames==null,'Unexpected United MAL frame receipt');
        need(current()&&!controller.signal.aborted,'United partial session superseded');
        // Not a full projection: no ready()/coverage or writes to full cache.
        return frozen({kind,server:scope.server,profile:scope.profile,revision:p.revision,malAccount:p.malAccount,
          metadata,rows,...(includeMalFrames?{malFrames}:{}),...(['view','latest','random','history'].includes(kind)?{key:viewKey,offset:0,nextOffset:null}:{}),...(['latest','random','history'].includes(kind)?{limit:rankLimit,seed,mode}: {}),resumeDeferred:kind==='startup'?p.resumeDeferred:false,reconciliationPending:p.reconciliationPending,...(previewOnly?{previewOnly:true}:{})});
      }finally{controllers.delete(controller);}
    }
    return Object.freeze({startup:(revision=null)=>read('startup',null,revision),
      slice:(ids,revision=null,mal=false)=>read('slice',ids,revision,null,10,null,null,mal),
      view:(key,revision,mal=false)=>read('view',null,revision,key,10,null,null,mal),
      latest:(key,revision,limit=10,mal=false)=>read('latest',null,revision,key,limit,null,null,mal),
      random:(key,revision,seed,limit=10,mal=false)=>read('random',null,revision,key,limit,seed,null,mal),
      history:(key,revision,mode,limit=10,mal=false)=>read('history',null,revision,key,limit,null,mode,mal),invalidate});
  }
  function create({getSession,transport,storage=null,onError=()=>{},requireCoverage=[]}){
    need(typeof getSession==='function'&&typeof transport==='function','Missing United adapter');
    let identity=null,scope=null,active=null,candidate=null,flight=null,generation=0,controller=null,authorizationEpoch=0;
    let writes=Promise.resolve(),persistedRevision=null,persistenceError=null;const overlays=new Map();let headerOverlay=null,localRevision=0;const views=new Map(),listeners=new Set();let viewSaveQueued=false;let stats={requests:0,full:0,delta:0,unchanged:0,localViews:0,discarded:0};
    const tell=event=>{for(const fn of listeners)try{fn(event);}catch(e){onError(e);}};
    function clear(reason){trace('cleared',{reasonCode:({'session':1,'invalid authorized response':2,'authorization or integrity':3,'access changed':4,'reset':5})[reason]||0});const old=active;generation++;authorizationEpoch++;controller?.abort();controller=null;flight=null;active=null;candidate=null;overlays.clear();headerOverlay=null;localRevision++;views.clear();if(old)tell({kind:'clear',reason});}
    function bind(){const next=getSession(),key=sessionKey(next);if(key!==identity){identity=key;scope=key?{server:next.server,profile:next.profile}:null;persistedRevision=null;persistenceError=null;clear('session');}return key;}
    function ready(){bind();return !!identity&&!!active;}
    function requireActive(){need(ready(),'United catalog not authorized');return active;}
    function current(key,gen){return sessionKey(getSession())===key&&identity===key&&generation===gen;}
    function persist(s,key,gen,previous,wireBlob=null){if(!storage)return;const disk=diskKey(scope);writes=writes.catch(onError).then(async()=>{if(!current(key,gen))return;
      const end=phase("persist");try{
      let result;
      if(previous&&typeof storage.writeDelta==='function'&&persistedRevision===previous.revision){
        const changed=s.changed.map(id=>{const {hash,json}=s.entries.get(id);return {id,hash,json};});
        const packet={schemaVersion:SCHEMA,mode:'delta',baseRevision:previous.revision,revision:s.revision,headerJson:s.headerJson,count:s.entries.size,changed,removed:s.removed,carouselViews:carouselViewList(s.carouselViews),removedCarouselViews:s.carouselViews==null?undefined:[]};
        result=await storage.writeDelta(disk,previous.revision,packet,s.bytes,()=>serialize(s));
      }else{
        // Full cold write uses the same verified immutable response, avoiding
        // main-thread preparation and large object cloning. Do not cancel
        // an in-flight write: reset and later writes await this queue.
        if(wireBlob&&typeof storage.writeVerifiedFull==='function')result=await storage.writeVerifiedFull(disk,wireBlob,s.revision,s.bytes);
        if(result===undefined)result=await storage.write(disk,serialize(s),s.bytes);
      }
      if(result===false)throw Error('Przekroczono limit IndexedDB');
      if(current(key,gen)){persistedRevision=s.revision;persistenceError=null;}
      }finally{end();}
    }).catch(error=>{if(current(key,gen)){persistedRevision=null;persistenceError=String(error?.message||error);}onError(error);});}
    async function loadDisk(expected,key,gen,workerSignal=null){if(!storage)return null;try{
      let decoded;
      if(workerSignal&&typeof storage.readVerified==='function'){
        decoded=await storage.readVerified(diskKey(expected),workerSignal);
        if(!current(key,gen)||workerSignal.aborted)return null;
        if(decoded===undefined)trace('disk-worker-fallback');
      }
      if(decoded===undefined){
        const end=phase("diskRead");let raw;try{raw=await storage.read(diskKey(expected));}finally{end();}
        if(!current(key,gen))return null;
        if(raw){const decodeEnd=phase("diskDecode");try{decoded=await decode(raw,null,expected);}finally{decodeEnd();}}
      }
      if(!current(key,gen))return null;if(!decoded){persistedRevision=null;return null;}persistedRevision=decoded.revision;
      if(!active&&storage.readViews){try{const list=await storage.readViews(diskKey(expected),decoded.revision);if(current(key,gen)&&!active)restoreViews(list,decoded);}catch(e){onError(e);}}
      return decoded;}catch(e){if(current(key,gen)){persistedRevision=null;persistenceError=String(e?.message||e);}onError(e);return null;}}
    function saveViews(){
      if(!storage?.writeViews||viewSaveQueued||overlays.size||headerOverlay||!active)return;
      viewSaveQueued=true;const key=identity,gen=generation;
      Promise.resolve().then(()=>{viewSaveQueued=false;if(!current(key,gen)||!active||overlays.size||headerOverlay)return;const s=active,disk=diskKey(scope),revision=s.revision,viewRev=s.revision+':'+localRevision;
        const indexes=[...views].filter(([,v])=>v.persistent&&v.revision===viewRev).map(([key,v])=>({key,version:v.version,ids:v.ids,random:v.random}));
        writes=writes.catch(onError).then(()=>current(key,gen)&&active?.revision===revision?storage.writeViews(disk,revision,indexes):null).catch(onError);
      });
    }
    function restoreViews(list,state){
      if(!Array.isArray(list)||list.length>128)return;
      let used=0;for(const v of list){if(!plain(v)||typeof v.key!=='string'||v.key.length>2048||typeof v.version!=='string'||v.version.length>32768||!Array.isArray(v.ids)||v.ids.length>MAX_ROWS||new Set(v.ids).size!==v.ids.length||!v.ids.every(id=>state.entries.has(id)))continue;
        used+=v.ids.length*72+v.key.length*2+v.version.length*2+512;if(used>MAX_VIEW_BYTES)break;
        views.set(v.key,{ids:Object.freeze(v.ids.slice()),revision:'disk:'+state.revision,version:v.version,persistent:true,random:!!v.random});
      }
    }
    function impact(previous,next,ids,headerChanged){
      const libraries=new Set(),domains=new Set(),panels=new Set();
      const different=(a,b)=>a!==b&&JSON.stringify(a)!==JSON.stringify(b);
      const oldHeader=headerOverlay||previous?.header,h=next.header;
      const affectedIds=new Set(ids);
      if(!oldHeader||oldHeader.malAccount!==h.malAccount||different(oldHeader.resume,h.resume)||different(oldHeader.libraries,h.libraries)||
        different(oldHeader.legacyLibraries,h.legacyLibraries)||oldHeader.languageRevision!==h.languageRevision||
        different(oldHeader.malConnection,h.malConnection)||different(oldHeader.mal,h.mal))panels.add('resume');
      if(!oldHeader||oldHeader.malAccount!==h.malAccount||different(oldHeader.libraries,h.libraries)||different(oldHeader.legacyLibraries,h.legacyLibraries)||
        oldHeader.languageRevision!==h.languageRevision||different(oldHeader.malConnection,h.malConnection)||
        different(oldHeader.mal,h.mal))panels.add('watchlist');
      for(const header of [oldHeader,h]){
        for(const part of ['items','hidden']){
          const entries=header?.resume?.[part];
          if(!Array.isArray(entries)||entries.some(e=>affectedIds.has(e?.catalog_id)||affectedIds.has(e?.id)))panels.add('resume');
        }
      }
      for(const id of ids){
        const before=overlays.get(id)||previous?.entries.get(id)?.row,after=next.entries.get(id)?.row;
        for(const row of [before,after])if(row){for(const lib of row.library_ids)libraries.add(lib);if(row.type==='BoxSet'||row.collection_ids?.length)libraries.add('collections');}
        if(!before||!after||different(before.library_ids,after.library_ids)||different(before.shelf_ids,after.shelf_ids)||before.parent_series_id!==after.parent_series_id||different(before.member_ids,after.member_ids))domains.add('membership');
        if(!before||!after||['watch','localWatch','history','watch_status','facts'].some(k=>different(before[k],after[k])))domains.add('watch');
        if(before?.plannedAt!==after?.plannedAt)domains.add('watchlist');
        if(typeof before?.plannedAt==='string'||typeof after?.plannedAt==='string')panels.add('watchlist');
      }
      if(headerChanged){const old=headerOverlay||previous?.header;const h=next.header;
        if(different(old?.libraries,h.libraries)||different(old?.legacyLibraries,h.legacyLibraries)||old?.languageRevision!==h.languageRevision)domains.add('membership');
        if(different(old?.mal,h.mal)||different(old?.resume,h.resume)||old?.malAccount!==h.malAccount||different(old?.malConnection,h.malConnection))domains.add('watch');
      }
      return {libraries:[...libraries],domains:[...domains],panels:[...panels]};
    }
    // First publication has no old records, overlays or removed rows.
    // Compute the exact initial impact without repeated before/after checks
    // and keep it private until the authenticated generation is committed.
    // In a browser, separate worker completion, impact and UI consumers
    // into tasks; slice the scan if a slow device exceeds the CPU budget.
    async function prepareColdImpact(next,key,gen,signal){
      const libraries=new Set(),domains=['membership','watch'];
      let watchlist=false;
      const yieldTask=typeof globalThis.scheduler?.yield==='function'
        ?()=>globalThis.scheduler.yield():()=>new Promise(resolve=>setTimeout(resolve,0));
      const valid=()=>need(current(key,gen)&&!signal?.aborted,'United session superseded');
      const cooperative=!!globalThis.document?.documentElement&&next.changed.length>=2048;
      if(cooperative){await yieldTask();valid();}
      const end=phase('publishImpact');
      try{
        let since=performance.now(),processed=0;
        for(const id of next.changed){
          const row=next.entries.get(id)?.row;
          if(row){
            for(const lib of row.library_ids)libraries.add(lib);
            if(row.type==='BoxSet'||row.collection_ids?.length)libraries.add('collections');
            if(row.plannedAt!==undefined)watchlist=true;
          }
          if(cooperative&&++processed%128===0&&performance.now()-since>=8){
            await yieldTask();valid();since=performance.now();
          }
        }
        if(watchlist)domains.push('watchlist');
      }finally{end();}
      if(cooperative){await yieldTask();valid();}
      return {libraries:[...libraries],domains,panels:['resume','watchlist']};
    }
    function publish(next,key,gen,alreadyStored=false,signal=null,wireBlob=null,coldAffected=null){
      need(current(key,gen),'United session superseded');need(requireCoverage.every(c=>next.header.coverage.includes(c)),'United projection is incomplete');
      const previous=active||candidate,patched=[...overlays.keys()],patchedHeader=!!headerOverlay;
      const changed=patched.length?[...new Set([...next.changed,...patched.filter(id=>next.entries.has(id))])]:next.changed.slice(),headerChanged=patchedHeader||previous?.headerJson!==next.headerJson;
      let affected=coldAffected&&!previous&&!patched.length&&!patchedHeader?coldAffected:null;
      if(!affected){const impactEnd=phase('publishImpact');try{affected=impact(previous,next,[...changed,...next.removed],headerChanged);}finally{impactEnd();}}
      const oldViewRev=previous?.revision+':'+localRevision;
      for(const v of views.values()){
        if(v.revision==='disk:'+next.revision&&!patched.length&&!patchedHeader){v.revision=next.revision+':'+(localRevision+(previous?.revision!==next.revision?1:0));continue;}
        if(!headerChanged&&!patched.length&&!patchedHeader&&previous&&v.revision===oldViewRev){v.pendingIds=new Set([...changed,...next.removed]);v.pendingTo=next.revision;}
        else if(previous&&v.pendingIds&&v.pendingTo===previous.revision&&!headerChanged&&!patched.length&&!patchedHeader){for(const id of [...changed,...next.removed])v.pendingIds.add(id);v.pendingTo=next.revision;}
        else {v.pendingIds=null;v.pendingTo=null;}
      }
      overlays.clear();headerOverlay=null;if(previous?.revision!==next.revision||patched.length||patchedHeader)localRevision++;
      active=next;candidate=null;if(!alreadyStored&&(previous?.revision!==next.revision||persistedRevision!==next.revision))persist(next,key,gen,previous,wireBlob);
      const listenerEnd=phase('publishListeners');
      try{tell({kind:previous?'delta':'ready',revision:next.revision,changed,removed:next.removed,headerChanged,...affected,sourceRevision:signal?.sourceRevision,accessRevision:signal?.accessRevision,reconciliationPending:signal?.reconciliationPending===true});}finally{listenerEnd();}
    }
    function fetch(force=false,fresh=false,fullCheck=false){
      const key=bind();if(!key)return Promise.reject(Error('No authenticated United session'));
      if(flight)return flight;if(active&&!force)return Promise.resolve(active.revision);
      const gen=generation,expected={...scope};controller=new AbortController();const signal=controller.signal;
      let job;job=(async()=>{
        const baselineSource=active?'ram':candidate?'candidate':'disk';
        let baseline=active||candidate,packet;
        async function request(revision,source,rowCount=0,retry=false){
          need(current(key,gen)&&!signal.aborted,'United session superseded');
          const startup=!revision&&!force&&!fresh&&!fullCheck&&!retry;
          trace('request-'+source,{rows:rowCount,force:+!!force,fresh:+!!fresh,fullCheck:+!!fullCheck,startup:+startup});
          stats.requests++;const transportEnd=phase("transport");
          try{return await transport({revision,schemaVersion:SCHEMA,compactHeader:true,headerDelta:true,...(startup?{startup:true}:{}),...(fresh?{fresh:true}:{}),...(fullCheck?{fullCheck:true}:{})},{signal,scope:expected});}finally{transportEnd();}
        }
        let hint=null;
        if(!baseline&&typeof storage?.readRevision==='function'){
          const end=phase("diskRevision");
          try{const value=await storage.readRevision(diskKey(expected));if(hash(value))hint=value;}
          catch(e){if(current(key,gen))onError(e);}finally{end();}
          need(current(key,gen),'United session superseded');
        }
        if(!baseline&&hint){
          // Start authenticated exchange before the expensive full row
          // reconstruction/hashing. Both must finish before publication.
          // Convert rejection to data immediately to avoid an unhandled
          // rejection while IndexedDB is still busy. Keep validated candidate
          // on transient failure, just like the sequential path.
          const reply=request(hint,'disk',0).then(value=>({value}),error=>({failed:true,error}));
          baseline=await loadDisk(expected,key,gen,signal);
          need(current(key,gen),'United session superseded');
          if(baseline)candidate=baseline;
          const outcome=await reply;need(current(key,gen),'United session superseded');
          if(outcome.failed)throw outcome.error;
          packet=outcome.value;
          // Revision hints may race another tab, or refer to corrupted
          // rows. Never decode a delta against that unverified base.
          // Exactly one authenticated no-base recovery; no retry on denial
          // or on malformed/unrelated responses.
          if((packet?.mode==='delta'||packet?.mode==='unchanged')&&packet.baseRevision===hint&&baseline?.revision!==hint){
            trace('disk-baseline-mismatch');
            packet=await request(null,'empty',0,true);
            need(current(key,gen),'United session superseded');
            need(packet?.mode==='full','Invalid United recovery response');
          }
        }else{
          if(!baseline)baseline=await loadDisk(expected,key,gen);
          need(current(key,gen),'United session superseded');
          if(!active&&baseline)candidate=baseline;
          packet=await request(baseline?.revision||null,baseline?baselineSource:'empty',baseline?.entries.size||0);
        }
        if(!current(key,gen)){stats.discarded++;throw Error('United session superseded');}
        let next,wireBlob=null;const decodeEnd=phase("wireDecode");try{
          // The authenticated transport may return an immutable Blob only
          // for a no-revision startup. Delta/unchanged keep their old path.
          if(typeof Blob!=='undefined'&&packet instanceof Blob){
            need(!baseline,'Unexpected United wire blob with baseline');wireBlob=packet;
            const decoded=await storage?.decodeFull?.(diskKey(expected),wireBlob,signal);
            need(current(key,gen)&&!signal.aborted,'United session superseded');
            if(decoded){next=decoded.state;packet=decoded.response;}
            else{trace('wire-worker-fallback');packet=JSON.parse(await wireBlob.text());need(packet?.mode==='full','Invalid United cold response');}
          }
          if(['full','delta','unchanged'].includes(packet?.mode))trace('response-'+packet.mode,{rows:packet.count,changed:packet.changed?.length??next?.entries.size,removed:packet.removed?.length??0,headerEdits:packet.headerEdits?.length,carouselViews:packet.carouselViews?.length});
          if(!next)next=await decode(packet,baseline,expected);
          need(requireCoverage.every(c=>next.header.coverage.includes(c)),'United projection is incomplete');
        }catch(e){if(current(key,gen))clear('invalid authorized response');throw e;}finally{decodeEnd();}
        let coldAffected=null;
        if(!active&&!candidate&&!overlays.size&&!headerOverlay&&!next.removed.length&&packet.mode==='full'&&next.changed.length>=2048&&globalThis.document?.documentElement){
          coldAffected=await prepareColdImpact(next,key,gen,signal);
          need(current(key,gen)&&!signal.aborted,'United session superseded');
        }
        const publishEnd=phase("publish");try{publish(next,key,gen,!active&&persistedRevision===next.revision&&packet.mode==='unchanged',packet,wireBlob,coldAffected);}finally{publishEnd();}stats[packet.mode]++;trace('published',{rows:next.entries.size,changed:next.changed.length,removed:next.removed.length});return next.revision;
      })().catch(e=>{trace('request-failed');if(current(key,gen)&&(e.status===401||e.status===403||/^HTTP (401|403)$/.test(String(e.message))||/scope or schema mismatch|manifest checksum|Orphaned season|inaccessible library|Invalid collection/.test(String(e.message))))clear('authorization or integrity');throw e;}).finally(()=>{if(flight===job){flight=null;controller=null;}});
      flight=job;return job;
    }
    function view(key,{filter=()=>true,compare=null,random=false,shuffle=false,version='',persistent=false,rowLocal=false,candidateIds=null }={}){
      const state=requireActive();need(typeof key==='string'&&key.length<=2048,'Invalid view key');need(typeof filter==='function','Invalid view predicate');
      const rev=state.revision+':'+localRevision;const old=views.get(key);if(!shuffle&&old?.revision===rev&&old.version===version)return old.ids;
      let matches;const filterEnd=phase('viewFilter');
      try{if(Array.isArray(candidateIds)&&!overlays.size&&!headerOverlay)matches=candidateIds.map(id=>state.entries.get(id)?.row).filter(row=>row&&filter(row));
      else if(rowLocal&&!shuffle&&old?.version===version&&old.pendingTo===state.revision&&old.pendingIds&&!overlays.size&&!headerOverlay){
        const ids=new Set(old.ids);for(const id of old.pendingIds){ids.delete(id);const row=state.entries.get(id)?.row;if(row&&filter(row))ids.add(id);}
        matches=[...ids].map(id=>state.entries.get(id)?.row).filter(Boolean);
      }else{
        matches=[];
        for(const e of state.entries.values()){const row=overlays.get(e.id)||e.row;if(filter(row))matches.push(row);}
      }
      }finally{filterEnd();}
      if(compare){const sortEnd=phase('viewSort');try{matches.sort((a,b)=>compare(a,b)||(a.id<b.id?-1:a.id>b.id?1:0));}finally{sortEnd();}}
      let ids=matches.map(r=>r.id);
      if(random){const pool=new Set(ids);const retained=!shuffle&&old?.version===version?old.ids.filter(id=>pool.delete(id)):[];const rest=[...pool];for(let i=rest.length-1;i>0;i--){const j=Math.floor(Math.random()*(i+1));[rest[i],rest[j]]=[rest[j],rest[i]];}ids=retained.concat(rest);}
      ids=Object.freeze(ids);views.delete(key);views.set(key,{ids,revision:rev,version,position:old?.position||null,persistent,random});let used=[...views.values()].reduce((n,v)=>n+v.ids.length*72+v.version.length*2+512,0);while(views.size>128||used>MAX_VIEW_BYTES){const k=views.keys().next().value;used-=views.get(k).ids.length*72+views.get(k).version.length*2+512;views.delete(k);}stats.localViews++;if(persistent)saveViews();return ids;
    }
    return Object.freeze({
      open:()=>fetch(false),sync:(fresh=false,fullCheck=false)=>fetch(true,fresh,fullCheck),ready,
      // Permission revocation / logout must call this before any cached view is displayed.
      invalidateAccess:()=>{bind();clear('access changed');},
      // Same-session verification retains a delta baseline, not a permission grant.
      // The public read methods remain closed until the authenticated reply arrives.
      revalidate:(fullCheck=false)=>{bind();if(!identity)return Promise.reject(Error('No authenticated United session'));
        if(active){trace('suspended');candidate=active;active=null;authorizationEpoch++;tell({kind:'suspended'});}
        // A live authenticated exchange already performs final scope checks.
        // Hide the old generation while it finishes instead of aborting it
        // and requesting the identical catalog a second time.
        if(flight)return flight;
        return fetch(true,true,fullCheck);
      },
      // A confirmed mutation supersedes earlier reads. A later mutation can supersede this refresh too.
      supersede:()=>{trace('superseded');bind();generation++;controller?.abort();controller=null;flight=null;},
      afterMutation:(fullCheck=false)=>{trace('mutation',{fullCheck:+!!fullCheck});bind();generation++;controller?.abort();controller=null;flight=null;return fetch(true,true,fullCheck);},
      // Overlays are never stored to disk or advertised as server revisions. The
      // next authenticated sync reconciles them against the canonical manifest.
      patchConfirmed({rows=[],header=null,domains=[]}={}){
        const state=requireActive(),next=[],suppliedHeader=header!=null;
        for(const row of rows){const old=overlays.get(row.id)||state.entries.get(row.id)?.row;need(old&&row.type===old.type&&row.library_ids===old.library_ids,'Invalid confirmed patch');if(row!==old&&JSON.stringify(row)!==JSON.stringify(old))next.push(frozen(row));}
        if(header){need(header.server===state.header.server&&header.profile===state.header.profile&&header.libraries===state.header.libraries,'Invalid confirmed header patch');if(JSON.stringify(header)===JSON.stringify(headerOverlay||state.header))header=null;}
        if(!next.length&&!header)return rows.length>0||suppliedHeader; // already applied; do not cancel a useful exchange

        generation++;controller?.abort();controller=null;flight=null;
        for(const v of views.values()){v.pendingIds=null;v.pendingTo=null;}for(const row of next)overlays.set(row.id,row);if(header)headerOverlay=frozen(header);localRevision++;
        tell({kind:'local',revision:state.revision,changed:next.map(r=>r.id),removed:[],headerChanged:!!header,domains:[...domains],libraries:[...new Set(next.flatMap(r=>r.library_ids))]});return true;
      },
      get:id=>{const state=requireActive();return overlays.get(id)||state.entries.get(id)?.row||null;},
      header:()=>{const state=requireActive();return headerOverlay||state.header;},
      // Index is valid only for the authenticated generation and not for a local
      // overlay or a definition edited since the server made its projection.
      materialized:(key,definition=null)=>{
        const state=requireActive();if(overlays.size||headerOverlay)return null;
        const index=state.header.carouselIndex,external=state.carouselViews?.get(key);if(external===undefined&&(!index||!Object.prototype.hasOwnProperty.call(index,key)))return null;
        if(definition&&Array.isArray(definition.ranges?.days)&&Number.isFinite(state.header.carouselNextCheck)&&Date.now()>=state.header.carouselNextCheck)return null;
        if(definition){
          const saved=state.header.carouselRules?.customCarousels?.find(d=>d.key===key);
          const same=(a,b)=>a===b||!!a&&!!b&&typeof a==='object'&&typeof b==='object'&&Array.isArray(a)===Array.isArray(b)&&Object.keys(a).length===Object.keys(b).length&&Object.keys(a).every(k=>Object.prototype.hasOwnProperty.call(b,k)&&same(a[k],b[k]));
          const predicate=d=>Object.fromEntries(Object.entries(d).filter(([k])=>!['name','sort','hidden'].includes(k)));
          if(!saved||!same(predicate(saved),predicate(definition)))return null;
        }
        const encoded=external===undefined?index[key]:JSON.parse(external);if(Array.isArray(encoded))return Object.freeze(encoded);
        const bits=carouselBits(encoded,state.entries.size);if(!bits)return null;
        const ids=state.carouselOrder||(state.carouselOrder=[...state.entries.keys()].sort());
        const selected=[];for(let byte=0;byte<bits.length;byte++){let mask=bits[byte];while(mask){const bit=31-Math.clz32(mask&-mask);selected.push(ids[byte*8+bit]);mask&=mask-1;}}return Object.freeze(selected);
      },
      revision:()=>requireActive().revision,viewRevision:()=>requireActive().revision+':'+localRevision,
      view,
      page:(ids,offset=0,limit=24)=>{const s=requireActive();need(Array.isArray(ids)&&Number.isSafeInteger(offset)&&offset>=0&&Number.isSafeInteger(limit)&&limit>=0&&limit<=1000,'Invalid view page');return ids.slice(offset,offset+limit).map(id=>overlays.get(id)||s.entries.get(id)?.row).filter(Boolean);},
      remember:(key,position)=>{requireActive();const v=views.get(key);if(v)v.position=frozen({...position});},
      position:key=>{requireActive();return views.get(key)?.position||null;},
      subscribe:fn=>{listeners.add(fn);return ()=>listeners.delete(fn);},
      stats:()=>({...stats,ready:ready(),rows:active?.entries.size||0,estimatedBytes:active?.bytes||0,views:views.size,authorizationEpoch}),
      flush:()=>writes,
      flushDurable:async()=>{const key=bind(),s=requireActive(),gen=generation;need(!!storage,'IndexedDB unavailable');await writes;if(persistedRevision!==s.revision){persist(s,key,gen,null);await writes;}need(current(key,gen)&&active?.revision===s.revision&&persistedRevision===s.revision,persistenceError||'Nie potwierdzono zapisu IndexedDB');let check=await loadDisk({...scope},key,gen);if(current(key,gen)&&active?.revision===s.revision&&check?.revision!==s.revision){persist(s,key,gen,null);await writes;check=await loadDisk({...scope},key,gen);}need(current(key,gen)&&active?.revision===s.revision&&check?.revision===s.revision,'Nie potwierdzono odczytu IndexedDB');return true;},
      reset:async()=>{bind();const disk=scope?diskKey(scope):null;clear('reset');await writes;persistedRevision=null;persistenceError=null;if(storage&&disk)await storage.remove(disk);}
    });
  }
  return Object.freeze({create,createPartialReader,createPreviewQueue,createStartupGate,installDiskWorker,workerCodec:Object.freeze({packWorkerState,unpackWorkerState,frameWorkerBatch,createWorkerReceiver,workerMetadata}),indexedDBStorage,sha256,digest,manifest,decode,SCHEMA,MAX_ROWS,MAX_BYTES,diskCodec:Object.freeze({splitDiskObject,joinDiskObject,splitDiskHeader,joinDiskHeader,patchHeader})});
});
