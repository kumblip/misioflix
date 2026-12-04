'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const marks=require('../../src/Jellyfin.Plugin.MisioFlix/Web/marks.js');
const make=(tag,cls='',text='')=>({tag,className:cls,textContent:text,attrs:{},children:[],setAttribute(k,v){this.attrs[k]=String(v)},appendChild(n){this.children.push(n);return n}});
const home=marks.playControl(make,make('button'),{cls:'mf-home-native-play',label:'Odtwarzaj: Test'});
const native=marks.playControl(make,make('button'),{cls:'mf-native-detail-play'});
const preview=marks.playControl(make,make('button'),{cls:'mf-home-native-play',native:false});
for(const p of [home,native,preview]){assert.equal(p.type,'button');assert.equal(p.children[0].className,'material-icons play_arrow');assert.equal(p.children[0].attrs['aria-hidden'],'true');}
for(const p of [home,native]){assert.equal(p.attrs['data-action'],'resume');assert.equal(p.attrs.is,'paper-icon-button-light');}
assert.equal(preview.attrs['data-action'],undefined);assert.equal(preview.attrs.is,undefined);
const info=marks.infoControl(make,{cls:'mf-home-card-info-button',label:'Informacje: Test',hint:'Pełny opis'});
const resume=marks.infoControl(make,{tag:'a',cls:'mf-home-resume-info',href:'#/details?id=abc',label:'Informacje o: Test',hint:'Szczegóły'});
assert.equal(info.type,'button');assert.equal(resume.type,undefined);assert.equal(resume.attrs.href,'#/details?id=abc');assert.equal(info.textContent,resume.textContent);
assert.deepEqual(marks.genreNames([' Akcja ','Akcja','',null,'Isekai'],{normalize:true,unique:true}),['Akcja','Isekai']);
assert.deepEqual(marks.genreChips(make,{cls:'poster',chipClass:'tag',values:['A','B','C'],options:{limit:2}}).children.map(x=>x.textContent),['A','B']);
assert.equal(marks.descriptionText(' A\n B ','native'),'A B');assert.equal(marks.descriptionText(' A\n B ','full'),'A\n B');assert.equal(marks.descriptionText('','full'),'Brak opisu.');assert.equal(marks.titleText(''),'Brak tytułu');
// Actual search vocabulary functions: separate source pools, shared genres only
// when present in both, linked NFO season genres and no absent allowlist entries.
const source=fs.readFileSync('src/Jellyfin.Plugin.MisioFlix/Web/home.js','utf8');
const cut=(a,b)=>{const i=source.indexOf(a),j=source.indexOf(b,i+a.length);assert(i>=0&&j>i);return source.slice(i,j)};
const ctx={normalized:x=>String(x).toLocaleLowerCase('pl-PL'),validId:x=>/^[a-f0-9]{32}$/.test(x||''),compactId:x=>x,drawGenreButtons:()=>{}};
vm.createContext(ctx);
vm.runInContext(cut('  const ANIME_GENRES =','  let searchModal')+cut('  function catalogGenres(','  function searchTile(')+cut('  function initializeGenres(','  function createDateFilters('),ctx);
const a='a'.repeat(32),b='b'.repeat(32),c='c'.repeat(32),d='d'.repeat(32);
const anime={kind:'anime',pool:[{id:a,type:'Series',anime:true,genres:['Akcja','Isekai']},{id:b,type:'Season',anime:true,parent_series_id:a,genres:['Mecha']}]};
const media={kind:'media',pool:[{id:c,type:'Series',anime:false,genres:['Akcja','Dokumentalny']},{id:d,type:'Movie',anime:false,genres:['Biograficzny']}]};
for(const s of [anime,media]){ctx.indexAnimeSeasons(s);ctx.initializeGenres(s,{});}
assert.deepEqual([...anime.genreNames.values()].sort(),['Akcja','Isekai','Mecha']);
assert.deepEqual([...media.genreNames.values()].sort(),['Akcja','Biograficzny','Dokumentalny']);
console.log('PASS 231: shared control markup, native and inert variants, text/genre renderers, separate real catalogue vocabularies');
