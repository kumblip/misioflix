'use strict';
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm'),assert=require('node:assert/strict');
const source=fs.readFileSync(path.join(__dirname,'../../src/Jellyfin.Plugin.MisioFlix/Web/home.js'),'utf8');
function cut(a,b){const i=source.indexOf(a),j=source.indexOf(b,i+a.length);assert(i>=0&&j>i);return source.slice(i,j);}
function own(tag,cls='',text=''){return {tag,cls,text,children:[],value:'',attrs:{},appendChild(x){this.children.push(x);},replaceChildren(...x){this.children=x;},setAttribute(k,v){this.attrs[k]=v;}};}
const ctx={own,append:(n,...c)=>c.forEach(x=>n.appendChild(x)),optionNode:(value,text)=>({value,text})};vm.createContext(ctx);
vm.runInContext(cut('  function searchYear(value){','  function fitsSearch(')+cut('  function createDateFilters(kind){','  function createSearchModal(kind){'),ctx);
const anime=ctx.createDateFilters('anime'),media=ctx.createDateFilters('media');
assert.equal(media.airYear,null);assert.equal(media.airSeason,null);assert.ok(anime.airYear&&anime.airSeason);
const pool=[{year:'2017',air_year:2017,air_season:'summer'},{year:'2023',air_year:2023,air_season:'autumn'},{year:'2026',air_year:2026,air_season:'winter'},{year:'2026',air_year:2026,air_season:''},{year:''}];
const s={...anime,kind:'anime',pool,advanced:own('div'),advancedToggle:own('button'),advancedExpanded:false,libraryStates:new Map(),typeStates:new Map(),watchMode:0,includeSeasons:{checked:false},lektor:{value:'lektor'}};
ctx.refreshDateChoices(s);assert.deepEqual(s.yearFrom.children.map(x=>x.value),['','2026','2023','2017']);
assert.equal(pool.filter(x=>ctx.matchesSearchDates(x,s)).length,5);
s.yearFrom.value='2023';s.yearTo.value='2026';assert.equal(pool.filter(x=>ctx.matchesSearchDates(x,s)).length,3);
s.airSeason.value='winter';assert.equal(pool.filter(x=>ctx.matchesSearchDates(x,s)).length,1);
s.airYear.value='2023';assert.equal(pool.filter(x=>ctx.matchesSearchDates(x,s)).length,0);
s.airYear.value='2026';assert.equal(pool.filter(x=>ctx.matchesSearchDates(x,s)).length,1);
ctx.syncAdvancedSearch(s);assert.equal(s.advanced.hidden,true);assert.match(s.advancedToggle.textContent,/\(4\)/);
s.advancedExpanded=true;ctx.syncAdvancedSearch(s);assert.equal(s.advanced.hidden,false);assert.equal(s.airYear.value,'2026');
s.pool=pool.slice(0,2);ctx.refreshDateChoices(s);assert.equal(s.yearTo.value,'2026');assert.equal(s.airYear.value,'2026');
assert.equal(ctx.matchesSearchDates({year:'',air_year:2026,air_season:'winter'},s),true);
assert.equal(ctx.matchesSearchDates({year:'2026',air_year:2026,air_season:'',season_number:1},s),false,'season ordinal never treated as air season');
const m={...media,kind:'media'};m.yearFrom.value='1990';m.yearTo.value='2010';assert.equal(ctx.matchesSearchDates({year:'1990'},m),true);assert.equal(ctx.matchesSearchDates({year:'2010'},m),true);assert.equal(ctx.matchesSearchDates({year:'1989'},m),false);assert.equal(ctx.matchesSearchDates({},m),false);
console.log('PASS 191: separate date controls, inclusive ranges, calendar season, unknown dates, preserve selections and collapse state');
