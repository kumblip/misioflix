'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const source=fs.readFileSync(require.resolve('../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
function extract(a,b){const i=source.indexOf(a),j=source.indexOf(b,i+a.length);assert(i>=0&&j>i);return source.slice(i,j);}
const id=n=>n.toString(16).padStart(32,'0');
const view=(n,name,category)=>({id:id(n),name,category,catalogRevision:'unchanged'});
(async()=>{
 let views=[view(1,'Anime','anime'),view(2,'Filmy','movies')],paints=0;const calls=[];
 const container={replaceChildren(){},appendChild(){}};
 const ctx={homeRoot:{querySelector:()=>container},homeLibrarySignature:"",ownLibrariesEnabled:()=>false,recommendationInitialized:false,rows:new Map(),librariesCache:[],libraryChoices:[],libraryChoicesReady:false,libraryPathsRevision:'',
   validId:x=>/^[a-f0-9]{32}$/i.test(String(x||'')),compactId:x=>x,
   registryIdentity:()=>"mock",readLibraryRegistry:async ()=>{calls.push('/home/libraries');return views;},isCurrent:()=>true,
   coalesceRenamedLibraryViews:x=>x,paintFolderButtons(){},maybeOpenLinkedGenre(){},own(){},homePreferencesPromise:Promise.resolve(),homePreferencesReady:true,renderLibraryRows:()=>paints++,syncPinButtons(){}};
 vm.createContext(ctx);vm.runInContext(extract('  async function loadLibraries(serial,background=false){','  // 0.4.249: independent media-library directory.'),ctx);
 await ctx.loadLibraries(1);assert.deepEqual(Array.from(ctx.libraryChoices,x=>x.id),[id(1),'collections',id(2)]);
 const rev=ctx.libraryPathsRevision;views.push(view(3,'Nowe seriale','series'));await ctx.loadLibraries(1);
 assert.deepEqual(Array.from(ctx.libraryChoices,x=>x.id),[id(1),'collections',id(2),id(3)]);assert.notEqual(ctx.libraryPathsRevision,rev);
 views=views.filter(x=>x.id!==id(1));await ctx.loadLibraries(1);assert(!ctx.libraryChoices.some(x=>x.id===id(1)));
 await ctx.loadLibraries(1);assert.equal(paints,4);assert.equal(calls.length,4);
 const fresh={items:['fresh']},reads=[];let fail=false;
 const cacheCtx={getCatalogForSearch:async(scope,force)=>{reads.push([scope,!!force]);if(fail)throw Error('offline');return fresh;}};
 vm.createContext(cacheCtx);vm.runInContext(extract('  async function getRecommendationCatalog(){','  let catalogInteractionUntil'),cacheCtx);
 assert.equal(await cacheCtx.getRecommendationCatalog(),fresh);assert.deepEqual(reads,[['proposals',false]]);
 fail=true;await assert.rejects(cacheCtx.getRecommendationCatalog(),/offline/);
 console.log('PASS 200: live library discovery, membership revision, United-only recommendation reads');
})().catch(e=>{console.error(e);process.exitCode=1;});
