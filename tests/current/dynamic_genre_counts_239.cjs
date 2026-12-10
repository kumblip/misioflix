'use strict';
const assert=require('node:assert/strict');
const rules=require('../../src/Jellyfin.Plugin.MisioFlix/Web/catalog-rules.js');
const genres=['akcja','fantasy','horror','mecha','komedia'];
const all=Array.from({length:96},(_,i)=>({id:i,genres:genres.filter((g,j)=>(i>>j)&1),language:i%3,year:2020+i%5}));
let cases=0;
// Test all 3^5 combinations in several independent non-genre filter scopes.
for(let mask=0;mask<3**genres.length;mask++){
 let n=mask;const choices=new Map(genres.map(g=>{const mode=n%3;n=Math.floor(n/3);return [g,mode]}));
 for(const source of [all,all.filter(x=>x.language===0),all.filter(x=>x.year>=2023),[]]){
  const matches=source.filter(x=>rules.genreChoicesMatch(new Set(x.genres),choices));
  const counts=rules.genreCountsForMatches(matches,x=>x.genres.concat(x.genres),choices,genres);
  for(const g of genres){
   // Independently predict result count if a neutral genre becomes required;
   // for an active red/green genre keep that condition.
   const hypothetical=new Map(choices);if(!hypothetical.get(g))hypothetical.set(g,1);
   const expected=source.filter(x=>rules.genreChoicesMatch(new Set(x.genres),hypothetical)).length;
   assert.equal(counts.get(g),expected,`${mask} ${source.length} ${g}`);
   cases++;
  }
  assert.equal(counts.size,genres.length);
 }
}
const duplicates=rules.genreCountsForMatches([{genres:['akcja','akcja','unknown']}],x=>x.genres,new Map(),genres);
assert.equal(duplicates.get('akcja'),1);assert.equal(duplicates.get('fantasy'),0);assert(!duplicates.has('unknown'));
console.log(`PASS 239: ${cases} dynamic facet checks, full matching pool, exclusion, deduplicated genres and stable zero-count vocabulary`);
