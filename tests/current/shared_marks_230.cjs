'use strict';
const assert=require('node:assert/strict');
const marks=require('../../src/Jellyfin.Plugin.MisioFlix/Web/marks.js');
class Node{
 constructor(tag,cls='',value=''){this.tag=tag;this.className=cls;this.textContent=String(value);this.attrs={};this.children=[];this.style={};this.classList={add:(...names)=>{this.className=[this.className,...names].filter(Boolean).join(' ');}};}
 setAttribute(k,v){this.attrs[k]=String(v)}
 appendChild(n){this.children.push(n);return n}
 replaceChildren(...n){this.children=n}
}
const doc={createElement:t=>new Node(t),createElementNS:(_,t)=>new Node(t)},make=(...args)=>new Node(...args);
const paws=['mf-paw','mf-home-paw','mf-mal-rating-paw'].map((cls,i)=>marks.paw(doc,Object.values(marks.colors)[i],cls));
assert(paws.every(p=>p.children.length===5&&p.attrs.viewBox==='0 0 24 24'));
assert(paws.every(p=>p.children[4].attrs.d===paws[0].children[4].attrs.d));
assert(paws[0].children[4].attrs.d.endsWith('-4.8-4 0Z'));
assert.equal(marks.countText(123),'99+');assert.equal(marks.countText(0),'');assert.equal(marks.countText(0,{native:true}),'0');assert.equal(marks.countText('8,5',{native:true,decimal:true}),'8.5');assert.equal(marks.countText('bogus'),'');
const parent=make('div');marks.headerBadges(make,parent,{kind:'anime',year:'2019 · Seria TV',kindClass:'k',yearClass:'y'});assert.deepEqual(parent.children.map(n=>n.textContent),['ANIME','2019 · Seria TV']);
const row=marks.collectionRow(make,{cls:'member',numberClass:'number',iconClass:'icon',value:4,name:'Test'});assert.equal(row.attrs.title,'Kolekcja: Test · 4 pozycji');assert.deepEqual(row.children.map(n=>n.textContent),['4','📦']);assert.equal(row.children[1].attrs['aria-hidden'],'true');
marks.fillRow(make,row,'number',8,paws[1]);assert.equal(row.children[0].textContent,'8');
const flags=marks.flagRow(doc,{pl:'both',en:'subtitles',partial:true});assert.deepEqual(flags.children.map(n=>[n.attrs['data-language'],n.attrs['data-mode'],n.children.length]),[['pl','both',3],['en','subtitles',1]]);assert(flags.children[0].title.includes('sprawdzono część'));
const ids=flags.children.flatMap(n=>n.children.map(svg=>svg.children[0].children[0].attrs.id));assert.equal(new Set(ids).size,4);assert(!marks.flagRow(doc,{pl:'unknown',en:'toString'}));assert(!marks.flagSvg(doc,'de','audio'));
console.log('PASS 230: shared paw geometry, palette, count formatting, badges, collection rows, flags and unique clip IDs');
