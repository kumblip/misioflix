const fs=require('fs'),path=require('path'),assert=require('node:assert/strict');
const text=fs.readFileSync(path.resolve(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web/configPage.html'),'utf8');
const start=text.indexOf('rows=libraries.filter(lib=>normalizedId(lib.ItemId)).map(lib=>{');
const end=text.indexOf('loaded=true;render();',start);
assert(start>0 && end>start,'active library path classification missing');
const section=text.slice(start,end);
const classify=new Function('libraries','prior','config','normalizedId','equalPaths','guessRole','guessAudio','let rows;'+section+'return rows;');
const norm=x=>String(x||'').replace(/-/g,'').toLowerCase();
const libraries=[
  {ItemId:'a'.repeat(32),Name:'Anime PL',Locations:['/media/raid/anime_lektor']},
  {ItemId:'b'.repeat(32),Name:'Anime ENG',CollectionType:null,Locations:['/media/raid/anime']},
  {ItemId:'c'.repeat(32),Name:'Filmy PL',CollectionType:'movies',Locations:['/media/raid/filmy_lektor']},
  {ItemId:'d'.repeat(32),Name:'Music',CollectionType:'music',Locations:['/media/raid/muzyka']}
];
const prior=new Map([
  ['a'.repeat(32),{Role:'anime_pl',Paths:['/custom/anime'],JellyfinPaths:['/media/raid/anime_lektor']}],
  ['b'.repeat(32),{Role:'anime_eng',Paths:['/media/raid/old'],JellyfinPaths:['/media/raid/old']}]
]);
const result=classify(libraries,prior,{LibraryPathsConfigured:true},norm,(a,b)=>JSON.stringify(a)===JSON.stringify(b),()=> 'other',()=> 'auto');
assert.deepEqual(new Set(result.map(x=>x.name)),new Set(['Anime PL','Anime ENG','Filmy PL','Music']));
const byId=new Map(result.map(x=>[x.id,x]));
assert.deepEqual(byId.get('a'.repeat(32)).paths,['/custom/anime'],'explicit path remains');
assert.deepEqual(byId.get('b'.repeat(32)).paths,['/media/raid/anime'],'unmodified path follows current Jellyfin');
assert.equal(byId.get('b'.repeat(32)).role,'anime_eng');
assert.equal(byId.get('b'.repeat(32)).kind,'mixed');
assert.equal(byId.get('d'.repeat(32)).kind,'music');
process.stdout.write('PASS active library discovery: all types, saved roles, custom paths and live rename\n');
