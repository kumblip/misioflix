/* 0.4.230 — shared read-only visual ornaments; data ownership stays in callers. */
(function(root){
  'use strict';
  const SVG='http://www.w3.org/2000/svg';
  let sequence=0;
  const colors=Object.freeze({season:'#f7b449',episodes:'#6bd1f6',ordinal:'#ff606b',rating:'#ee9fc9'});
  const kinds=Object.freeze({anime:'ANIME',film:'FILM',serial:'SERIAL',odcinek:'ODCINEK',collection:'KOLEKCJA'});
  function kindLabel(kind){return Object.hasOwn(kinds,kind)?kinds[kind]:'';}
  // The host chooses year text (e.g. format suffix) and positioning classes.
  function headerBadges(make,parent,{kind,year,kindClass,yearClass}){
    const label=kindLabel(kind);
    if(label)parent.appendChild(make('span',kindClass,label));
    if(year)parent.appendChild(make('span',yearClass,year));
    return parent;
  }
  function countText(value,{decimal=false,native=false}={}){
    if(value===undefined||value===null||String(value).trim()==='')return '';
    const n=Number(native?String(value).trim().replace(',','.'):value);
    if(!Number.isFinite(n)||n<0||(!native&&n===0))return '';
    if(decimal)return native&&(n>10||n<=0)?'':n.toFixed(1);
    return n>99?'99+':String(Math.floor(n));
  }
  function fillRow(make,row,numberClass,value,icon){
    row.replaceChildren(make('span',numberClass,String(value)),icon);return row;
  }
  function statRow(make,{tag='div',cls,numberClass='',label,value,icon}){
    const row=make(tag,cls);row.setAttribute('title',label);
    row.appendChild(make('span',numberClass,String(value)));row.appendChild(icon);return row;
  }
  function collectionRow(make,{tag='div',cls,numberClass,iconClass,value,name}){
    const icon=make('span',iconClass,'📦');icon.setAttribute('aria-hidden','true');
    return statRow(make,{tag,cls,numberClass,value,icon,label:`Kolekcja: ${name||'bez nazwy'} · ${value} pozycji`});
  }
  // Share the original vector geometry once per document. No bitmap scaling,
  // no changed curves or colours; a card only needs svg + use.
  const pawShapeId='mf-shared-paw-shape-v248';
  function appendPawGeometry(document,host){
    for(const [cx,cy] of [[5,8.7],[9.5,5.8],[14.5,5.8],[19,8.7]]){
      const node=document.createElementNS(SVG,'ellipse');
      for(const [k,v] of [['cx',cx],['cy',cy],['rx',1.9],['ry',2.55],['fill','currentColor']])node.setAttribute(k,String(v));
      host.appendChild(node);
    }
    const foot=document.createElementNS(SVG,'path');
    foot.setAttribute('d','M12.2 10.6c-2.2 0-3.5 1.9-5.2 4-.9 1.1-1.8 2.3-1.8 3.6 0 1.6 1.3 2.7 2.8 2.7 1.4 0 2.5-.9 4-.9s2.6.9 4 .9c1.5 0 2.8-1.1 2.8-2.7 0-1.3-.9-2.5-1.8-3.6-1.7-2.1-3-4.8-4 0Z');
    foot.setAttribute('fill','currentColor');host.appendChild(foot);
  }
  function sharedPawShape(document){
    if(!document.body||!document.getElementById||!document.createElementNS)return null;
    if(document.getElementById(pawShapeId))return pawShapeId;
    const defsRoot=document.createElementNS(SVG,'svg');
    defsRoot.setAttribute('aria-hidden','true');defsRoot.setAttribute('focusable','false');
    defsRoot.setAttribute('width','0');defsRoot.setAttribute('height','0');
    defsRoot.style.cssText='position:absolute;width:0;height:0;overflow:hidden;pointer-events:none';
    const defs=document.createElementNS(SVG,'defs');
    const group=document.createElementNS(SVG,'g');group.setAttribute('id',pawShapeId);
    appendPawGeometry(document,group);defs.appendChild(group);defsRoot.appendChild(defs);
    document.body.appendChild(defsRoot);return pawShapeId;
  }
  function paw(document,color,...classes) {
    const svg=document.createElementNS(SVG,'svg');
    svg.setAttribute('viewBox','0 0 24 24');
    svg.setAttribute('aria-hidden','true');
    for(const cls of classes)svg.classList.add(cls);
    svg.style.color=color;
    const shared=sharedPawShape(document);
    if(shared){
      const use=document.createElementNS(SVG,'use');
      // A Jellyfin base element may point elsewhere: resolve against the
      // actual page rather than its base URL (fragment-only on non-HTTP fixtures).
      const url=String(document.URL||'').split('#')[0];
      const href=(/^https?:/i.test(url)?url:'')+'#'+shared;
      use.setAttribute('href',href);
      use.setAttributeNS('http://www.w3.org/1999/xlink','xlink:href',href);
      svg.appendChild(use);
    }else appendPawGeometry(document,svg);
    return svg;
  }
  function node(document,name, attributes = {}) {
    const result = document.createElementNS(SVG, name);
    for (const [key,value] of Object.entries(attributes)) result.setAttribute(key, String(value));
    return result;
  }
  function flagShape(document,mode) {
    if (mode === 'audio') return node(document,'circle',{cx:16,cy:16,r:13});
    if (mode === 'subtitles') return node(document,'path',{d:'M16 1 L31 16 L16 31 L1 16 Z'});
    return node(document,'path',{d:'M16 1 L30 11 L25 30 L7 30 L2 11 Z'});
  }
  function flagSvg(document,language, mode) {
    if(!['pl','en'].includes(language)||!['audio','subtitles','both'].includes(mode))return null;
    const svg = node(document,'svg',{viewBox:'0 0 32 32','aria-hidden':'true',focusable:'false'});
    svg.classList.add('mf-language-flag');
    const id = `mf-flag-clip-${++sequence}`;
    const defs = node(document,'defs');
    const clip = node(document,'clipPath',{id});
    clip.appendChild(flagShape(document,mode));defs.appendChild(clip);svg.appendChild(defs);
    const contents = node(document,'g',{'clip-path':`url(#${id})`});
    if (language === 'pl') {
      contents.appendChild(node(document,'rect',{x:0,y:0,width:32,height:16,fill:'#fff'}));
      contents.appendChild(node(document,'rect',{x:0,y:16,width:32,height:16,fill:'#dc143c'}));
    } else {
      // Locally drawn Union Jack; no network requests or third-party flag assets.
      contents.appendChild(node(document,'rect',{x:0,y:0,width:32,height:32,fill:'#012169'}));
      contents.appendChild(node(document,'path',{d:'M-4 -4 L36 36 M36 -4 L-4 36',stroke:'#fff','stroke-width':8}));
      contents.appendChild(node(document,'path',{d:'M-4 -4 L36 36 M36 -4 L-4 36',stroke:'#c8102e','stroke-width':3.1}));
      contents.appendChild(node(document,'path',{d:'M16 -2 V34 M-2 16 H34',stroke:'#fff','stroke-width':9}));
      contents.appendChild(node(document,'path',{d:'M16 -2 V34 M-2 16 H34',stroke:'#c8102e','stroke-width':5}));
    }
    svg.appendChild(contents);
    const outline=flagShape(document,mode);
    outline.setAttribute('fill','none');
    outline.setAttribute('stroke','#f7eef5');
    outline.setAttribute('stroke-width','1.4');
    svg.appendChild(outline);
    return svg;
  }
  const modeLabel=Object.freeze({audio:'dźwięk',subtitles:'napisy',both:'dźwięk i napisy'});
  function flagRow(document,info){
    const modes=['pl','en'].map(lang=>[lang,info?.[lang]]).filter(([,value])=>Object.hasOwn(modeLabel,value));
    if(!modes.length)return null;
    const row=document.createElement('span');row.className='mf-language-flags';row.setAttribute('aria-hidden','true');
    for(const [language,mode] of modes){
      const mark=document.createElement('span');mark.className='mf-language-flags-item';
      mark.setAttribute('data-language',language);mark.setAttribute('data-mode',mode);
      mark.title=`${language==='pl'?'Polski':'Angielski'}: ${modeLabel[mode]}`+(info.partial?' (sprawdzono część odcinków)':'');
      mark.appendChild(flagSvg(document,language,mode));
      if(mode==='both')for(const variant of ['audio','subtitles']){const svg=flagSvg(document,language,variant);svg.classList.add('mf-ap-flag-alternate','mf-ap-flag-'+variant);mark.appendChild(svg);}
      row.appendChild(mark);
    }
    return row;
  }
  // Common UI construction, not a playback or catalogue data source. All host
  // classes, link ownership, positions and native event delegation stay intact.
  function titleText(value,fallback='Brak tytułu'){return value||fallback;}
  function descriptionText(value,mode='card'){
    if(mode==='native')return String(value||'').replace(/\s+/g,' ').trim();
    if(mode==='full')return typeof value==='string'&&value.trim()?value.trim():'Brak opisu.';
    return value||'';
  }
  // The shared metadata pool supplies frozen arrays; do not memoize mutable inputs.
  const genreMemo=new WeakMap();
  function genreNames(values,{limit=Infinity,normalize=false,unique=false,lowercase=false}={}){
    const memo=Array.isArray(values)&&Object.isFrozen(values)&&values.every(v=>typeof v==='string');
    const key=[limit,normalize,unique,lowercase].join('|');
    let variants=memo?genreMemo.get(values):null;
    if(variants?.has(key))return variants.get(key).slice();
    const result=[];
    for(const value of (Array.isArray(values)?values:[])){
      if(typeof value!=='string'||!value.trim())continue;
      const name=normalize?value.trim():value;
      const label=lowercase?name.toLocaleLowerCase('pl-PL'):name;
      if(!unique||!result.includes(label))result.push(label);
      if(result.length>=limit)break;
    }
    if(memo){if(!variants){variants=new Map();genreMemo.set(values,variants);}if(variants.size<8)variants.set(key,result.slice());}
    return result;
  }
  function genreChips(make,{cls,chipClass,values,options}){
    const row=make('div',cls);
    for(const name of genreNames(values,options))row.appendChild(make('span',chipClass,name));
    return row;
  }
  function infoControl(make,{tag='button',cls,label,hint,href}){
    const node=make(tag,cls,'i');
    if(tag==='button')node.type='button';
    if(href!==undefined)node.setAttribute('href',href);
    node.setAttribute('aria-label',label);
    node.title=hint;return node;
  }
  function playGlyph(make,{cls='material-icons play_arrow',text=''}={}){
    const icon=make('span',cls,text);icon.setAttribute('aria-hidden','true');return icon;
  }
  function playControl(make,button,{cls,label='Odtwarzaj / wznów',native=true}){
    button.className=cls;button.type='button';
    if(native){button.setAttribute('is','paper-icon-button-light');button.setAttribute('data-action','resume');}
    button.setAttribute('aria-label',label);button.title='Odtwarzaj / wznów';
    button.appendChild(playGlyph(make));return button;
  }
  // One composite poster component. Host adapters provide already resolved
  // metadata and existing CSS classes; Jellyfin retains its own DOM and events.
  // The optional top wrapper preserves the native card layout, without a second renderer.
  function posterContent(make,host,{header,topClass,statsClass,stats=[],collection,collectionTotal,genres}){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('marks.posterContent');try{
    const top=topClass?make('div',topClass):host;
    const left=make('div',header.cls);
    headerBadges(make,left,header);
    top.appendChild(left);
    if(collectionTotal){
      const total=make('span',collectionTotal.cls,collectionTotal.value+' 🎬');
      const label=collectionTotal.value+' filmów w kolekcji';
      total.setAttribute('aria-label',label);total.setAttribute('title',label);
      top.appendChild(total);
    }
    if(stats.length||collection){
      const stack=make('div',statsClass);
      for(const row of stats)stack.appendChild(statRow(make,row));
      if(collection)stack.appendChild(collectionRow(make,collection));
      top.appendChild(stack);
    }
    if(topClass)host.appendChild(top);
    const tags=genreChips(make,genres);
    if(tags.children.length)host.appendChild(tags);
    return host;
  }finally{mfPerfEnd243?.();}}
  function nativePosterContent(make,pawIcon,overlay,{kind,year,stats,collectionSize,collectionName,genres}){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('marks.nativePosterContent');try{
    return posterContent(make,overlay,{
      topClass:'mf-native-top',header:{cls:'mf-native-top-left',kind,year,kindClass:'mf-native-kind',yearClass:'mf-native-year'},statsClass:'mf-native-stats',
      stats:stats.map(s=>({cls:`mf-native-stat mf-native-stat-${s.cls}`,numberClass:'mf-native-stat-number',label:s.label,value:s.value,icon:pawIcon(s.color)})),
      collection:collectionSize?{cls:'mf-native-stat mf-native-stat-collection mf-native-collection-member',numberClass:'mf-native-stat-number',iconClass:'mf-native-box-icon',value:collectionSize,name:collectionName}:null,
      genres:{cls:'mf-native-genres',chipClass:'mf-native-genre',values:genres}
    });
  }finally{mfPerfEnd243?.();}}
  function cardDescription(make,{tag='p',cls,value,mode='card'}){
    return make(tag,cls,descriptionText(value,mode));
  }
  // Standard card layout. Compact variants may omit or relocate these slots;
  // the native adapter adds only the missing description to its own cardBox.
  function cardContent(make,card,{poster,bodyClass,titleRowClass,title,info,alias,description}){
    const body=make('div',bodyClass), titleRow=make('div',titleRowClass);
    titleRow.appendChild(title);titleRow.appendChild(info);
    if(alias)body.appendChild(make('span',alias.cls,alias.text));
    body.appendChild(titleRow);body.appendChild(cardDescription(make,description));
    card.appendChild(poster);card.appendChild(body);
    return card;
  }
  // Shared vertical feed primitives. The caller owns its request, offset,
  // retry, route/authentication guards and React-owned DOM.
  function nearFeedEnd(scroller,threshold){
    return !!scroller && scroller.scrollHeight-scroller.scrollTop-scroller.clientHeight<=threshold;
  }
  function observeFeed(target,load,{root=null,rootMargin='360px 0px'}={}){
    if(typeof IntersectionObserver!=='function')return null;
    const observer=new IntersectionObserver(entries=>{const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.observerStart?.('marks.IntersectionObserver.1',entries);try{
      if(entries.some(entry=>entry.isIntersecting))load();
    }finally{mfPerfEnd243?.();}},{root,rootMargin});
    observer.observe(target);return observer;
  }
  const api=Object.freeze({colors,kindLabel,headerBadges,countText,paw,statRow,fillRow,collectionRow,flagSvg,flagRow,titleText,descriptionText,genreNames,genreChips,infoControl,playGlyph,playControl,posterContent,nativePosterContent,cardDescription,cardContent,nearFeedEnd,observeFeed});
  if(typeof module!=='undefined'&&module.exports)module.exports=api;else root.MisioFlixMarks=api;
})(globalThis);
