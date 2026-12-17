/* 0.4.241 – shared responsive card geometry and profile appearance. */
(() => {
  'use strict';
  const VIEWS={phonePortrait:'Telefon pionowo',phoneLandscape:'Telefon poziomo',tablet:'Tablet',desktop:'Komputer'};
  const CATS={libraryRail:'Karuzele bibliotek',libraryPopup:'Popouty bibliotek',proposalRail:'Karuzele propozycji',proposalPopup:'Popouty propozycji',library:'Biblioteki',searchPopup:'Wyszukiwarki'};
  // Hide only the editor choice: the fallback still needs its saved appearance.
  const availableCategories=own=>Object.fromEntries(Object.entries(CATS).filter(([c])=>!own||c!=='libraryPopup'));
  const HOME_SWITCH_PANEL='Przełączniki strony głównej';
  const GEOMETRY_PANEL='Kafelki — odstępy i zaokrąglenia';
  // One sparse palette per template, independent of device/category geometry.
  const FRAME_COLORS={
    unwatched:['pink','#f4a5ce'],started:['gold','#e6a23c'],watched:['green','#45b879'],
    waitingFirst:['rewatch-waiting-first','watched'],waitingSecond:['rewatch-waiting-second','unwatched'],
    rewatchingFirst:['rewatching-first','watched'],rewatchingSecond:['rewatching-second','started'],
    holdFirst:['hold-first','#93939d'],holdSecond:['hold-second','started'],
    droppedFirst:['dropped-first','#e04444'],droppedSecond:['dropped-second','started'],
    malMixedFirst:['mal-mixed-first','started'],malMixedSecond:['mal-mixed-second','watched'],
    pending:['purple','#d38bff']
  };
  const FRAME_GROUPS=[
    ['Nieobejrzane',['unwatched']],['Rozpoczęte',['started']],['Obejrzane',['watched']],
    ['Nowa runda — jeszcze nieobejrzane',['waitingFirst','waitingSecond']],
    ['Ponowne oglądanie w toku',['rewatchingFirst','rewatchingSecond']],
    ['Wstrzymane (MAL)',['holdFirst','holdSecond']],['Porzucone (MAL)',['droppedFirst','droppedSecond']],
    ['Ukończone w MAL, rozpoczęte w Jellyfin',['malMixedFirst','malMixedSecond']],
    ['Obrys — synchronizacja MAL',['pending']]
  ];
  const FRAME_PANEL='Kolory ramek statusu oglądania';
  const FRAME_SIZE_PANEL='Ramki plakatów — status i MAL';
  const FRAME_STATES=['unwatched','started','watched','rewatch-waiting','rewatching','on_hold','dropped','mal-mixed','pending'];
  const FRAME_SIDES=(key,index)=>key.startsWith('malMixed')?(index===0?'Lewa plakatu / dół odcinka':'Prawa plakatu / lewa odcinka'):(index===0?'Lewa plakatu i odcinka':'Prawa plakatu / dół odcinka');
  const framePanel=name=>name===FRAME_PANEL||name===FRAME_SIZE_PANEL;
  function hexColor(value){
    if(typeof value!=='string')return null;
    const hex=value.trim().replace(/^#/,'').toLowerCase();
    if(/^[0-9a-f]{6}$/.test(hex))return '#'+hex;
    if(/^[0-9a-f]{3}$/.test(hex))return '#'+hex.split('').map(c=>c+c).join('');
    return null;
  }
  function cleanFrameColors(raw){
    const out={};for(const k of Object.keys(FRAME_COLORS)){const value=hexColor(raw?.[k]);if(value)out[k]=value;}return out;
  }
  function frameColors(state,v,id=state.active[v],draft=null){
    const raw={...cleanFrameColors(state.templates.find(t=>t.id===id)?.frameColors),...cleanFrameColors(draft)};
    const colors={};for(const [k,[,fallback]] of Object.entries(FRAME_COLORS))colors[k]=raw[k]||(fallback.startsWith('#')?fallback:colors[fallback]);
    return colors;
  }
  function frameColorCss(state,v,id=state.active[v],preview=false,draft=null){
    const raw=cleanFrameColors(state.templates.find(t=>t.id===id)?.frameColors);
    if(!preview&&!Object.keys(raw).length)return '';
    const colors=frameColors(state,v,id,preview?draft:null);
    const selector='html.misioflix-skin'+(preview?' #mf-appearance-preview':'');
    return selector+'{'+Object.entries(FRAME_COLORS).map(([k,[name]])=>'--mf-frame-'+name+':'+colors[k]).join(';')+'}';
  }
  const phoneView=v=>v==='phonePortrait'||v==='phoneLandscape';
  const MARKS={kind:'Rodzaj produkcji',year:'Rok',seasons:'Sezony',episodes:'Odcinki',personal:'Moja ocena Jellyfin',malRating:'Moja ocena MAL',collection:'Kolekcja',flagPl:'Polskie (PL)',flagOther:'Angielskie / inne',genres:'Gatunki',play:'Play',info:'Informacje (i)',title:'Tytuł',description:'Opis',arrows:'Strzałki',sort:'Sortowanie',scrollbar:'Pasek przewijania'};
  const COUNTS=['seasons','episodes','personal','malRating','collection'];
  const NAV=['sort','arrows'];
  const ROUND_MODES=['full','rewatch','off'];
  const ROUND_LABELS={full:'Pełne obejrzenia',rewatch:'Ponowne obejrzenia',off:'Obejrzenia: wyłączone'};
  const nextRoundMode=mode=>ROUND_MODES[(ROUND_MODES.indexOf(mode)+1)%ROUND_MODES.length];
  const SCALES=['sizecounts','sizenavigation','tile','gap','rowGap','padding','radius','heading','outer','shelfGap','popupWidth','popupRadius','frame','malFrame','malOffset','popupOpacity'];
  const LIMITS={radius:[0,200],popupRadius:[0,200],malOffset:[0,200],tile:[60,160],frame:[50,160],malFrame:[50,160],popupOpacity:[60,100],titleLines:[0,4],descriptionLines:[0,8],genreCount:[0,64]};
  const clone=x=>JSON.parse(JSON.stringify(x));
  const canonical=x=>JSON.stringify(x,(_k,v)=>v&&typeof v==='object'&&!Array.isArray(v)?Object.fromEntries(Object.keys(v).sort().map(k=>[k,v[k]])):v);
  const fresh=()=>({templates:[],active:Object.fromEntries(Object.keys(VIEWS).map(v=>[v,'default']))});
  const clamp=(n,min,max)=>Math.max(min,Math.min(max,n));
  function history(limit=10){const past=[],future=[];return {
    record(before){past.push(clone(before));if(past.length>limit)past.shift();future.length=0;},
    undo(now){if(!past.length)return null;future.push(clone(now));return past.pop();},
    redo(now){if(!future.length)return null;past.push(clone(now));if(past.length>limit)past.shift();return future.pop();},
    get canUndo(){return past.length>0;},get canRedo(){return future.length>0;}
  };}
  function activate(state,view,id){if(!Object.hasOwn(VIEWS,view)||!(id==='default'||state.templates.some(t=>t.id===id)))return false;state.active[view]=id;return true;}
  function viewFor(w,h){return w<600?(h>=w?'phonePortrait':'phoneLandscape'):h<600&&w<1024?'phoneLandscape':w<1024?'tablet':'desktop';}
  function defaults(view,cat){const small=view==='phonePortrait'||view==='phoneLandscape',search=cat==='searchPopup';return {orientation:'vertical',roundMode:'full',sizecounts:100,sizenavigation:100,tile:100,gap:100,rowGap:100,padding:100,radius:100,heading:100,outer:100,shelfGap:100,popupWidth:100,popupRadius:100,frame:100,malFrame:100,malOffset:100,popupOpacity:100,titleLines:search&&view==='phonePortrait'?1:2,descriptionLines:search&&view==='phonePortrait'?6:4,genreCount:3,...Object.fromEntries(Object.keys(MARKS).flatMap(k=>[...(!COUNTS.includes(k)&&!NAV.includes(k)?[['size'+k,100]]:[]),['show'+k,!(k==='description'&&!search&&(small||cat==='proposalRail'))]]))};}
  function cleanConfig(raw){const result={};for(const [k,v] of Object.entries(raw||{})){if(k==='roundMode'&&ROUND_MODES.includes(v))result[k]=v;else if(k==='orientation'&&['vertical','horizontal'].includes(v))result[k]=v;else if(k.startsWith('show')&&Object.hasOwn(MARKS,k.slice(4))&&typeof v==='boolean')result[k]=v;else if((SCALES.includes(k)||Object.hasOwn(LIMITS,k)||k.startsWith('size')&&Object.hasOwn(MARKS,k.slice(4)))&&Number.isInteger(v)){const [min,max]=LIMITS[k]||[50,200];result[k]=clamp(v,min,max);}}
    // Old audio/subtitle preferences cannot generally be mapped to languages.
    // Preserve a common value only, otherwise use the language defaults.
    for(const [prefix,fallback] of [['show',true],['size',100]]){
      const a=raw?.[prefix+'audio']??fallback,b=raw?.[prefix+'subtitles']??fallback;
      if(a!==b||a===fallback||typeof a!==typeof fallback||prefix==='size'&&!Number.isInteger(a))continue;
      for(const key of ['flagPl','flagOther'])if(!Object.hasOwn(result,prefix+key))result[prefix+key]=prefix==='size'?clamp(a,50,200):a;
    }
    // Consolidate legacy independent scales. Preserve the first explicitly saved valid value.
    for(const [key,group] of [['sizecounts',COUNTS],['sizenavigation',NAV]]){
      if(!Object.hasOwn(result,key)){const old=group.map(k=>raw?.['size'+k]).find(Number.isInteger);if(old!==undefined)result[key]=clamp(old,50,200);}
      for(const k of group)delete result['size'+k];
    }
    if(!Object.hasOwn(result,'roundMode')){if(raw?.showrewatches===true&&raw?.showrounds===false)result.roundMode='rewatch';else if(raw?.showrounds===false)result.roundMode='off';}
    return result;}
  // One shared Home switch bar per phone view and template, not per card category.
  function cleanHomeSwitches(raw){const result={};for(const k of ['wrap','hideTrack'])if(raw?.[k]===true)result[k]=true;return result;}
  function homeSwitchSettings(state,v,id=state.active[v]){
    const raw=phoneView(v)?state.templates.find(t=>t.id===id)?.views?.[v]?.homeSwitches:null;
    return {wrap:raw?.wrap===true,hideTrack:raw?.hideTrack===true};
  }
  function homeSwitchCss(v,s,preview=false){
    if(!phoneView(v))return '';
    const scope='html'+'.misioflix-skin'.repeat(8)+(preview?' #mf-appearance-preview':' .mf-home-0412'),bar=scope+' .mf-home-switches';
    const rules=[];
    if(s.wrap)rules.push(bar+'{flex-flow:row wrap!important;overflow:visible!important;align-content:flex-start!important}');
    if(s.hideTrack){
      rules.push(bar+'{--mf-home-switch-grid-columns:max-content;--mf-home-content-grid-columns:max-content max-content}');
      rules.push(bar+' .mf-home-libraries-toggle > .mf-home-libraries-track{display:none!important}');
    }
    if(preview)rules.push(bar+'{margin-top:0!important}');
    return rules.join('\n');
  }
  function normalize(raw){const out=fresh();if(!raw||!Array.isArray(raw.templates))return out;for(const t of raw.templates.slice(0,20)){if(!t||!/^\w{32}$/.test(t.id)||!(/^[a-f0-9]{32}$/i.test(t.id))||typeof t.name!=='string'||!t.name.trim()||out.templates.some(x=>x.id===t.id))continue;const views={};for(const v of Object.keys(VIEWS)){for(const c of Object.keys(CATS)){const cfg=cleanConfig(t.views?.[v]?.[c]);if(Object.keys(cfg).length)(views[v]??={})[c]=cfg;}if(phoneView(v)){const switches=cleanHomeSwitches(t.views?.[v]?.homeSwitches);if(Object.keys(switches).length)(views[v]??={}).homeSwitches=switches;}}const frameColors=cleanFrameColors(t.frameColors);out.templates.push({id:t.id,name:t.name.trim().slice(0,80),views,...(Object.keys(frameColors).length?{frameColors}:{})});}for(const v of Object.keys(VIEWS)){if(out.templates.some(t=>t.id===raw.active?.[v]))out.active[v]=raw.active[v];}return out;}
  function settings(state,v,c,id=state.active[v]){const raw=state.templates.find(t=>t.id===id)?.views?.[v]?.[c]||{};return {...defaults(v,c),...raw,_explicit:Object.keys(raw)};}
  // Copy the effective values, not just overrides. Keep the destination sparse
  // except where source defaults differ or the source explicitly set a value.
  function copyCategory(state,fromView,fromCat,fromId,toView,toCat,toId){
    if(!Object.hasOwn(VIEWS,fromView)||!Object.hasOwn(CATS,fromCat)||!Object.hasOwn(VIEWS,toView)||!Object.hasOwn(CATS,toCat))return false;
    if(fromId!=='default'&&!state.templates.some(t=>t.id===fromId))return false;
    const target=state.templates.find(t=>t.id===toId);if(!target)return false;
    const source=settings(state,fromView,fromCat,fromId),base=defaults(toView,toCat),raw={};
    for(const k of Object.keys(base)){
      const val=k==='orientation'&&(fromView==='phonePortrait'||toView==='phonePortrait')?'vertical':source[k];
      if(val!==base[k]||source._explicit.includes(k))raw[k]=val;
    }
    const cfg=cleanConfig(raw);
    if(Object.keys(cfg).length)(target.views[toView]??={})[toCat]=cfg;
    else if(target.views[toView])delete target.views[toView][toCat];
    return activate(state,toView,toId);
  }
  // All widths are final CSS pixels. No nested card zoom or compensating width.
  const CARD_BASE={phonePortrait:{rail:112,popup:112,library:112},phoneLandscape:{rail:112,popup:112,library:112},tablet:{rail:146,popup:146,library:132},desktop:{rail:184,popup:145,library:195}};
  function dimensions(v,c,s){
    const phone=v==='phonePortrait',horizontal=!phone&&s.orientation==='horizontal';
    const kind=c==='library'?'library':c.endsWith('Popup')?'popup':'rail';
    const search=c==='searchPopup',base=search&&!phone?162:CARD_BASE[v][kind],gap=Math.round((search?(phone?8:16):v.startsWith('phone')?8:12)*s.gap/100);
    const rowGap=Math.round((search?(phone?8:16):phone?12:24)*s.rowGap/100),px=Math.round(base*(horizontal?1.55:1)*s.tile/100);
    const width=phone?`min(100%,max(1px,calc((100% - ${2*gap}px) / 3 * ${s.tile/100})))`:`min(100%,${px}px)`;
    return {phone,horizontal,gap,rowGap,px,width,ratio:horizontal?'16/9':'2/3',...(search?{adaptive:true}:{})};
  }
  // Match repeat(auto-fill, min(100%, trackSize)) and the native flex
  // fallback. The count is for the full library, never the editor viewport.
  const hasOuterOverride=s=>s.outer!==100||s._explicit?.includes('outer');
  const simulatedViewportWidth=v=>({phonePortrait:390,phoneLandscape:844,tablet:768,desktop:1440})[v];
  const homeSidePadding=width=>width<=560?11:width<=920?16:Math.min(55,Math.max(16,width*.029));
  const gridPadding=(s,defaultPadding=0)=>hasOuterOverride(s)?16*s.outer/100:defaultPadding;
  function rowCapacity(v,c,s,gridWidth,padding=0){
    const available=Math.max(1,gridWidth-padding),d=dimensions(v,c,s);
    const track=Math.min(available,Math.max(1,d.phone?(available-2*d.gap)/3*s.tile/100:d.px));
    return Math.max(1,Math.floor((available+d.gap)/(track+d.gap)+1e-8));
  }
  function libraryRowCapacity(v,s,gridWidth,defaultPadding=0){return rowCapacity(v,'library',s,gridWidth,gridPadding(s,defaultPadding));}
  const fullRowPreview=opened=>opened==='Kafelki — rozmiar i orientacja';
  function libraryCountText(count,approximate){
    const unit=count===1?'kafelek':count%10>=2&&count%10<=4&&!(count%100>=12&&count%100<=14)?'kafelki':'kafelków';
    return (approximate?'ok. ':'')+count+' '+unit+' w rzędzie';
  }
  // A phone preview simulates the full device width (including three-column
  // sizing). Tablet/desktop show a readable fragment of the real list instead
  // of squeezing its entire width into the editor. Scale is independent of
  // the edited tile size so a larger tile really becomes larger on screen.
  function previewGeometry(v,c,s,w,h,referenceWidth,fullRow=false){
    const phone=v.startsWith('phone'),rail=c.endsWith('Rail'),popup=c.endsWith('Popup'),base=dimensions(v,c,defaults(v,c));
    const available=Math.max(1,w-8),reference=Math.max(80,referenceWidth);
    // In size/orientation mode, preserve the entire reference width. A tall
    // row can scroll vertically; horizontal fit must not depend on tile size.
    if(fullRow){const logical=reference,popupLogical=popup?Math.max(1,Math.min(logical,Math.min(1540,logical)*s.popupWidth/100)):logical;
      return {z:Math.min(1,available/reference),logical,popupLogical};}
    const cardW=base.phone?Math.max(1,(reference-4-2*base.gap)/3):base.px;
    const targetH=phone?cardW*2.15+64:cardW*1.5+115;
    const z=phone?Math.min(1,available/reference,Math.max(.10,(h-12)/targetH)):
      Math.min(1,Math.max(.82,(h-12)/targetH));
    const logical=Math.max(80,phone?reference:rail?Math.min(reference,available/z):available/z);
    const popupLogical=popup?Math.max(1,Math.min(logical,Math.min(1540,logical)*s.popupWidth/100)):logical;
    return {z,logical,popupLogical};
  }
  // Preserve native grid/flex ownership (Jellyfin can virtualize its list).
  // Both layouts consume the same track width; the preview uses the same rules.
  function layoutRules(d,rail,native,preview){
    const width=d.width;
    const container=`${native?(preview?'display:grid!important;':''):rail?'display:flex!important;flex-flow:row nowrap!important;':'display:grid!important;'}grid-template-columns:repeat(auto-fill,${d.adaptive?`minmax(${width},1fr)`:width})!important;column-gap:${d.gap}px!important;row-gap:${d.rowGap}px!important;align-items:start!important;justify-content:${preview?'safe center':'start'}!important;${native?'flex-wrap:wrap!important;':''}min-height:0!important;`;
    const tile=`zoom:1!important;--mf-shelf-card-width:${width};box-sizing:border-box!important;flex:${rail||native?'0 0 '+width:'none'}!important;width:${rail?width:'100%'}!important;max-width:${rail?width:'100%'}!important;min-width:0!important;height:auto!important;align-self:start!important;${native?'margin:0!important;padding:0!important;':preview?'overflow:visible!important;':''}`;
    return {container,tile};
  }
  const scopes={libraryRail:'.mf-home-0412 .mf-home-shelf[data-mf-library]',proposalRail:'.mf-home-0412 .mf-home-genre-shelf',libraryPopup:'.mf-home-recommendation-dialog[aria-label^="Przefiltrowana biblioteka:"]',proposalPopup:'.mf-home-recommendation-dialog[aria-label^="Wszystkie propozycje:"]',searchPopup:'.mf-home-search-dialog[data-mf-search-kind]',library:'.mf-native-library-route .itemsContainer:has(> .card[data-mf-card="1"])'};
  // Match the native and Home renderers without replacing DOM or handlers.
  const selectors={kind:'.mf-home-kind,.mf-native-kind',year:'.mf-home-year,.mf-native-year',seasons:'.mf-home-stat[title="Sezony"],.mf-native-stat-season,.mf-home-stat[title^="Season "]',episodes:'.mf-home-stat[title="Odcinki"],.mf-native-stat-episodes',personal:'.mf-home-stat[title="Moja ocena Jellyfin"],.mf-native-stat[title="Moja ocena Jellyfin"]',malRating:'.mf-home-mal-score,.mf-native-stat[title="Moja ocena MAL"]',collection:'.mf-home-member-collection,.mf-native-collection-member,.mf-home-collection-count',flagPl:'.mf-language-flags-item[data-language="pl"]',flagOther:'.mf-language-flags-item[data-language]:not([data-language="pl"])',genres:'.mf-home-genre,.mf-native-genre',play:'.mf-home-native-play,.mf-native-detail-play',info:'.mf-home-card-info-button,.mf-native-info-button',title:'.mf-home-card-title,.cardText-first',description:'.mf-home-card-desc,.mf-native-description',arrows:'.mf-home-nav',sort:'.mf-home-shuffle,.mf-home-latest,.mf-home-recent,.mf-home-finish,.mf-custom-sort',scrollbar:'.mf-home-shelf-scroll'};
  function cssFor(v,c,s,preview=false,ownLibrary=false){const d=dimensions(v,c,s),native=c==='library'&&!ownLibrary,rail=c.endsWith('Rail'),popup=c.endsWith('Popup'),search=c==='searchPopup';
    // Older desktop library text rules include a long structural selector.
    const root='html'+'.misioflix-skin'.repeat(8);
    const scope=ownLibrary?root+' .mf-own-library-root':preview?root+' #mf-appearance-preview':native?root+'.mf-native-library-route.mf-native-library-route '+scopes.library.split(' ').slice(1).join(' ')+':where(:not(#mf-appearance-preview *))':root+' '+scopes[c];
    const grid=ownLibrary?scope+' .mf-own-library-grid':preview?scope+' .mf-ap-preview-grid':native?scope:scope+(rail?' .mf-home-shelf-scroll.mf-native-play-container':search?' .mf-home-search-grid':' .mf-home-recommendation-grid');
    const card=grid+' > '+(native?'.card':'.mf-home-card.mf-home-card');
    const rules=[];const add=(sel,body)=>rules.push(`${sel}{${body}}`);const inScope=(sel)=>sel.split(',').map(x=>scope+' '+x).join(',');
    const base=defaults(v,c),changed=k=>s[k]!==base[k]||s._explicit?.includes(k);
    // Until a search category is customized, keep its existing styling intact
    // and avoid adding any search rules to the live stylesheet.
    if(search&&!preview&&!Object.keys(base).some(changed))return '';
    // Both Home rail renderers must obey the same effective text settings,
    // including defaults that were not stored as explicit overrides.
    const homeText=!native; const sharedText=k=>k==='description'||k==='title';
    const layout=layoutRules(d,rail,native,preview);
    add(grid,layout.container);add(card,layout.tile);
    // The sample rail is a cropped viewport, not a smaller real library.
    // Keep an oversized tile scrollable rather than silently clamping its size.
    if(preview&&rail&&!v.startsWith('phone'))add(card,`--mf-shelf-card-width:${d.px}px;flex:0 0 ${d.px}px!important;width:${d.px}px!important;max-width:${d.px}px!important`);
    if(native)add(card+' > .cardBox','width:100%!important;max-width:100%!important;min-width:0!important;margin:0!important;box-sizing:border-box!important');
    add(inScope('.mf-home-card:has(.mf-home-poster[data-mf-round-pending="1"])'),'overflow:visible!important');
    // Explicit aspect ratio prevents viewport-specific legacy poster rules from
    // making the same template differ between real and preview cards.
    if(!native){add(inScope('.mf-home-poster'),`aspect-ratio:${d.ratio}!important`);add(inScope('.mf-home-cover'),`object-fit:${d.horizontal?'contain':'cover'}!important`);}
    if(native&&(preview||d.phone||d.horizontal||changed('orientation'))){add(inScope('.cardScalable'),`aspect-ratio:${d.ratio}!important;height:auto!important`);add(inScope('.cardPadder'),`height:0!important;min-height:0!important;aspect-ratio:auto!important;padding:0 0 ${d.horizontal?56.25:150}% 0!important`);add(inScope('.cardImageContainer'),`background-size:${d.horizontal?'contain':'cover'}!important;background-repeat:no-repeat!important;background-position:center!important`);}
    // Direct baseline sizes replace the former whole-card .85 zoom. Keep
    // user marker scales independent of tile width and preview viewport.
    const small=v.startsWith('phone'),homePlay=small?30:search?34:v==='tablet'?25.5:28.9;
    if(!native){
      add(inScope('.mf-home-card-title'),`font-size:${small?10.5:search?13:11.05}px!important;line-height:1.3!important`);
      add(inScope('.mf-home-card-info-button'),`width:${small?19:21.25}px!important;min-width:${small?19:21.25}px!important;height:${small?19:21.25}px!important;flex-basis:${small?19:21.25}px!important;font-size:${small?11:12.75}px!important`);
      add(inScope('.mf-home-kind,.mf-home-year'),`font-size:${small?10:10.2}px!important;padding:2px 4px!important`);
      add(inScope('.mf-home-stat,.mf-home-mal-score'),`font-size:${small?10:10.2}px!important;line-height:1.1!important`);
      add(inScope('.mf-home-paw,.mf-mal-rating-paw'),`width:${small?10:11.05}px!important;height:${small?10:11.05}px!important;flex-basis:${small?10:11.05}px!important`);
      add(inScope('.mf-home-genre'),`font-size:${small?9:v==='tablet'?8.5:11.9}px!important;padding:${small?'2px 4px':'2px 5px'}!important`);
      add(inScope('.mf-home-card-body'),`padding:${small?'5px 4px 7px':'8px 9px 10px'}!important;min-height:0!important;gap:3px!important`);
      add(inScope('.mf-home-play-poster-wrap'),`--mf-home-play-size:${homePlay*s.sizeplay/100}px!important;--mf-home-play-inset:${small?5:5.1}px!important`);
      add(inScope('.mf-home-poster > .mf-language-flags'),`top:${small?56:51.85}px!important;left:${small?4:5.1}px!important`);
      add(inScope('svg.mf-language-flag'),`width:${small?14:13.6}px!important;height:${small?14:13.6}px!important`);
    }
    if(native){
      const narrow=v==='phonePortrait';
      add(inScope('.cardText-first'),`font-size:${narrow?10.5:14}px!important;line-height:${narrow?1.26:1.28}!important;padding-right:${narrow?23:31}px!important;box-sizing:border-box!important`);
      add(inScope('.mf-native-info-button'),`position:absolute!important;right:${narrow?3:6}px!important;width:${narrow?19:25}px!important;min-width:${narrow?19:25}px!important;height:${narrow?19:25}px!important;font-size:${narrow?11:15}px!important`);
      add(inScope('.mf-native-description'),`font-size:${narrow?11:14}px!important;line-height:1.45!important`);
      add(inScope('.cardScalable.mf-detail-play-surface'),`--mf-detail-play-size:${small?30:34}px!important;--mf-detail-play-inset:${small?5:6}px!important`);
    }
    if(native&&changed('sizeinfo'))add(inScope('.cardText-first'),`padding-right:${(v==='phonePortrait'?23:31)*s.sizeinfo/100}px!important`);
    if(native&&changed('sizeplay'))add(inScope('.cardScalable.mf-detail-play-surface'),`--mf-detail-play-size:${(v.startsWith('phone')?30:34)*s.sizeplay/100}px!important`);
    if(changed('radius'))add(inScope('.mf-home-card,.mf-home-poster,.cardBox,.cardScalable'),`border-radius:${12*s.radius/100}px!important`);
    if(changed('padding'))add(inScope('.mf-home-card-body,.mf-native-description'),`padding:${8*s.padding/100}px!important;min-height:0!important`);
    if(changed('outer'))add(grid,`padding-inline:${8*s.outer/100}px!important;box-sizing:border-box!important`);
    if(rail){const shelfGap=32*s.shelfGap/100;if(preview)add(scope+' .mf-ap-preview-stack',`row-gap:${shelfGap}px!important`);else if(changed('shelfGap'))add(root+' .mf-home-0412 '+(c==='libraryRail'?'#mf-home-rows':'#mf-home-recommendations'),`row-gap:${shelfGap}px!important`);}
    // The editor label is chrome, not a configurable catalogue heading.
    const headingBase=popup?(v==='phonePortrait'?18:22):(v==='phonePortrait'?17:21);
    if(rail||preview||ownLibrary||changed('heading'))add(inScope(preview?'.mf-ap-sample-heading':ownLibrary?'.mf-collections-page-header h1':'.mf-home-shelf-heading h2,.mf-home-search-modal-header h2,.mf-home-genre-heading-link'),`font-size:${headingBase*s.heading/100}px!important`);
    if(popup&&!preview){if(changed('popupWidth'))add(scope,`width:min(100%,calc(min(1540px,100%) * ${s.popupWidth/100}))!important`);if(changed('popupRadius'))add(scope,`border-radius:${18*s.popupRadius/100}px!important`);if(changed('popupOpacity'))add(scope,`background:rgba(31,19,32,${s.popupOpacity/100})!important`);}
    if(popup&&preview){add(scope,`--mf-ap-popup-width:${s.popupWidth}%;--mf-ap-popup-radius:${18*s.popupRadius/100}px;--mf-ap-popup-opacity:${s.popupOpacity/100}`);}
    // Shared logical control metrics. Preview inherits editor chrome styles otherwise.
    // Both layouts use the same intrinsic metrics; only the completed preview is scaled to fit.
    if(rail){const nav=selectors.arrows,sort=selectors.sort;
      add(inScope('.mf-home-standard-heading'),'display:flex!important;flex-wrap:wrap!important;align-items:center!important;justify-content:space-between!important;gap:8px!important;min-width:0!important;width:100%!important;box-sizing:border-box!important;-webkit-text-size-adjust:100%;text-size-adjust:100%');
      add(inScope('.mf-home-standard-heading .mf-home-actions'),'display:flex!important;align-items:center!important;justify-content:flex-start!important;flex:0 1 auto!important;flex-wrap:wrap!important;gap:6px!important;min-width:0!important;max-width:100%!important');
      add(inScope('.mf-home-standard-heading h2'),'margin:0!important;padding:0!important;min-width:0!important;overflow-wrap:anywhere');
      if(v==='phonePortrait')add(inScope('.mf-home-standard-heading.mf-home-shelf-history-heading .mf-home-actions'),'flex-basis:100%!important;width:100%!important');
      if(preview)add(grid,'padding:3px 2px 9px!important;justify-content:start!important');
      add(inScope(sort),`box-sizing:border-box!important;font-family:system-ui,-apple-system,"Segoe UI",Roboto,"Noto Sans",sans-serif!important;font-size:12px!important;font-weight:400!important;line-height:1.3!important;min-height:28px!important;padding:6px 11px!important;margin:0!important;border-width:1px!important;border-radius:9px!important;white-space:nowrap!important;flex:0 0 auto!important;zoom:${s.sizenavigation/100}!important`);
      add(inScope(nav),`box-sizing:border-box!important;font-family:system-ui,-apple-system,"Segoe UI",Roboto,"Noto Sans",sans-serif!important;font-size:21px!important;font-weight:400!important;line-height:22px!important;min-height:28px!important;min-width:30px!important;padding:1px 10px!important;margin:0!important;border-width:1px!important;border-radius:9px!important;flex:0 0 auto!important;zoom:${s.sizenavigation/100}!important`);
    }
    // Use selectors for individual semantic markers; MAL pending visibility never adjustable.
    for(const k of Object.keys(MARKS)){const sel=inScope(selectors[k]),show=s['show'+k],sizeKey=COUNTS.includes(k)?'sizecounts':NAV.includes(k)?'sizenavigation':'size'+k,size=s[sizeKey];
      if(k==='scrollbar'){if(!show)add(grid,'scrollbar-width:none!important');else if(changed('sizescrollbar')){add(grid,'scrollbar-width:auto!important');add(grid+'::-webkit-scrollbar',`height:${8*size/100}px`);}continue;}
      if(!show){if(changed('show'+k)||sharedText(k))add(sel,'display:none!important');continue;}
      if(changed('show'+k)||sharedText(k)||k==='kind'||k==='arrows')add(sel,`display:${['title','description'].includes(k)?'-webkit-box':k==='play'?'grid':k==='info'?'inline-flex':['genres','kind','year'].includes(k)?'inline-block':'flex'}!important;visibility:visible!important`);
      if(changed(sizeKey)&&k!=='play')add(sel,`zoom:${size/100}!important`);if(k==='play'){const factor=(native?1:homePlay/34)*size/100;add(inScope('.mf-home-native-play .play_arrow,.mf-native-detail-play .play_arrow'),`border-top-width:${7*factor}px!important;border-bottom-width:${7*factor}px!important;border-left-width:${11*factor}px!important`);}
      if(k==='title'||k==='description'){
        const lines=s[k+'Lines'];if(changed(k+'Lines')||changed('show'+k)||preview||sharedText(k))add(sel,`display:-webkit-box!important;-webkit-box-orient:vertical!important;-webkit-line-clamp:${lines===0?'unset':lines}!important;white-space:normal!important;overflow:hidden!important;min-height:0!important;max-height:none!important;height:auto!important;overflow-wrap:anywhere!important`);
      }
    }
    // The common count stack is present only while at least one enabled row exists.
    const visibleCounts=COUNTS.filter(k=>s['show'+k]).flatMap(k=>selectors[k].split(','));
    for(const stack of ['.mf-home-stats','.mf-native-stats']){
      const matching=visibleCounts.filter(sel=>stack==='.mf-home-stats'?sel.startsWith('.mf-home-'):sel.startsWith('.mf-native-'));
      add(scope+' '+stack+(matching.length?`:not(:has(> :is(${matching.join(',')})))`:''),'display:none!important');
    }
    if(homeText&&s.showdescription){
      // Do not reserve space for missing metadata. Match the library rail's
      // desktop text scale in proposals, using final CSS pixels.
      add(inScope('.mf-home-card-desc'),`font-size:${v.startsWith('phone')?11:rail?14:search?12:10.2}px!important;line-height:1.45!important;margin:0!important`);
      add(inScope('.mf-home-card-desc:empty'),'display:none!important');
      if(rail)add(inScope('.mf-home-card-body'),'gap:3px!important');
    }
    // Old badges remain available on details/history outside these five scopes.
    add(inScope('.mf-round-count,.mf-ap-rewatch-count'),'display:none!important');
    const playSelector=inScope('.mf-home-native-play,.mf-native-detail-play');
    if(s.showplay&&s.roundMode!=='off'){
      const attribute=s.roundMode==='rewatch'?'data-mf-play-rewatch':'data-mf-play-full';
      const populated=playSelector.split(',').map(x=>x+'['+attribute+']');
      const sizeExpr=n=>`calc(var(--mf-home-play-size,var(--mf-detail-play-size,34px)) * ${n})`;
      add(populated.join(','),'display:flex!important;flex-direction:column!important;justify-content:center!important;align-items:center!important;gap:0!important;overflow:hidden!important');
      add(populated.map(x=>x+' .play_arrow').join(','),`border-top-width:${sizeExpr(.13)}!important;border-bottom-width:${sizeExpr(.13)}!important;border-left-width:${sizeExpr(.20)}!important;margin:0 0 0 1px!important`);
      add(populated.map(x=>x+'::after').join(','),`content:attr(${attribute})!important;display:block!important;position:static!important;font-size:${sizeExpr(.28)}!important;line-height:1.12!important;font-weight:700!important;color:#a8efbd!important;white-space:nowrap;pointer-events:none;max-width:95%;overflow:hidden;text-overflow:ellipsis`);
    }
    if(s.showgenres){const count=s.genreCount===0?64:s.genreCount;add(inScope(`.mf-home-genre:nth-child(n+${count+1}),.mf-native-genre:nth-child(n+${count+1})`),'display:none!important');if(count>3)add(inScope(`.mf-home-genre:nth-child(n+4):nth-child(-n+${count}),.mf-native-genre:nth-child(n+4):nth-child(-n+${count})`),'display:inline-block!important');}
    if(s.showplay){add(inScope('.mf-home-play-poster-wrap:has(> .mf-home-native-play) .mf-home-genres'),`right:calc(var(--mf-home-play-size,34px) + var(--mf-home-play-inset,6px) + 5px)!important;min-width:0!important;overflow:hidden!important`);add(inScope('.cardScalable.mf-detail-play-surface .mf-native-genres'),'padding-right:calc(var(--mf-detail-play-size,34px) + var(--mf-detail-play-inset,6px) + 5px)!important;box-sizing:border-box!important');}else{add(inScope('.mf-home-play-poster-wrap .mf-home-genres'),'right:5px!important;max-width:none!important');add(inScope('.cardScalable.mf-detail-play-surface .mf-native-genres'),'padding-right:5px!important');}
    if(v.startsWith('phone'))add(inScope('.mf-language-flags,.mf-language-flags-item'),'flex-direction:column!important;gap:2px!important;align-items:flex-start!important');
    if(!s.showflagPl&&!s.showflagOther)add(inScope('.mf-language-flags'),'display:none!important');
    // Shared frame compositor owns all geometry; appearance provides only parameters.
    add(scope,`--mf-frame-width:${2*s.frame/100}px;--mf-frame-pending-width:${Math.max(2,4*s.malFrame/100)}px;--mf-frame-pending-offset:${s.malOffset/100}px`);
    return rules.join('\n');
  }
  if(typeof module!=='undefined'&&module.exports){module.exports={availableCategories,viewFor,defaults,normalize,settings,dimensions,previewGeometry,fullRowPreview,rowCapacity,gridPadding,libraryRowCapacity,libraryCountText,homeSidePadding,layoutRules,cssFor,history,activate,nextRoundMode,copyCategory,homeSwitchSettings,homeSwitchCss,FRAME_GROUPS,FRAME_SIDES,FRAME_STATES,framePanel,hexColor,cleanFrameColors,frameColors,frameColorCss};return;}
  const el=(tag,cls,text)=>{const n=document.createElement(tag);if(cls)n.className=cls;if(text!==undefined)n.textContent=text;return n;};
  const button=(text,fn)=>{const b=el('button','mf-home-button',text);b.type='button';b.addEventListener('click',fn);return b;};
  const select=(options,value,fn)=>{const n=el('select','mf-ap-select');for(const [k,t] of Object.entries(options)){const o=el('option','',t);o.value=k;n.append(o);}n.value=value;n.addEventListener('change',()=>fn(n.value));return n;};
  const api=()=>window.ApiClient||window.ConnectionManager?.getApiClient?.();
  const account=()=>{try{const a=api(),uid=a?.getCurrentUserId?.(),token=typeof a?.accessToken==='function'?a.accessToken():a?.accessToken,server=typeof a?.serverId==='function'?a.serverId():a?.serverId;
    if(!uid||typeof token!=='string'||!token)return null;
    const compact=x=>String(x||'').replace(/-/g,'').toLowerCase(),sid=compact(server),user=compact(uid);
    const sharedKey=/^[a-f0-9]{32}$/.test(sid)&&/^[a-f0-9]{32}$/.test(user)?JSON.stringify([sid,user,token]):'';
    return {key:JSON.stringify([String(server||''),String(uid),token]),sharedKey,token};
  }catch{return null;}};
  const currentView=()=>viewFor(window.innerWidth,window.innerHeight);
  let state=fresh(),session='',generation=0,ready=false,loading=null,saving=null,editor=null,style=null,frameStyle=null,lastFrameCss='',lastView='',lastCssKey='',failedAt=0;
  const sessionCurrent=(key,serial)=>generation===serial&&session===key&&account()?.key===key;
  function styleNode(){if(!style){style=el('style');style.id='mf-appearance-rules';document.head.append(style);}return style;}
  function apply(){
    const v=currentView(),active=state.templates.find(t=>t.id===state.active[v])?.views?.[v]||{};
    // Only the active view's effective overrides affect the stylesheet.
    const key=v+':'+canonical(active);lastView=v;
    // Palette changes touch only one root CSS rule; no geometry/event refresh.
    const paletteCss=frameColorCss(state,v);
    if(paletteCss!==lastFrameCss){
      if(paletteCss){if(!frameStyle){frameStyle=el('style');frameStyle.id='mf-appearance-frame-colors';document.head.append(frameStyle);}frameStyle.textContent=paletteCss;}
      else if(frameStyle){frameStyle.remove();frameStyle=null;}
      lastFrameCss=paletteCss;
    }
    if(style&&lastCssKey===key)return;
    const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('appearance.apply');
    try{styleNode().textContent=Object.keys(CATS).map(c=>cssFor(v,c,settings(state,v,c))).concat(cssFor(v,'library',settings(state,v,'library'),false,true),homeSwitchCss(v,homeSwitchSettings(state,v))).filter(Boolean).join('\n');lastCssKey=key;window.dispatchEvent(new Event('misioflix-appearance-changed'));}finally{mfPerfEnd243?.();}
  }
  async function req(a,payload){const controller=new AbortController(),timeout=setTimeout(()=>controller.abort(),15000);try{const r=await fetch('/MisioFlix/api/home/preferences',{method:payload?'POST':'GET',cache:'no-store',headers:{Authorization:`MediaBrowser Client="MisioFlix", Device="Jellyfin Web", DeviceId="misioflix-appearance", Version="0.4.240", Token="${a.token.replace(/["\r\n]/g,'')}"`,...(payload?{'Content-Type':'application/json'}:{})},...(payload?{body:JSON.stringify(payload)}:{}),signal:controller.signal});if(!r.ok)throw Error('HTTP '+r.status);return await r.json();}finally{clearTimeout(timeout);}}
  async function sync(force=false){
    const a=account(),key=a?.key||'';
    if(key!==session){
      editor?.close();session=key;generation++;state=fresh();ready=false;loading=null;saving=null;failedAt=0;
      apply();
    }else if(lastView!==currentView())apply();
    if(!a||ready&&!force)return ready;
    if(!force&&document.hidden)return false;
    const serial=generation;
    // Do not open an editor from a read that raced a save on the same profile.
    if(saving){try{await saving;}catch{}return sessionCurrent(key,serial)?sync(force):false;}
    if(loading)return loading;
    if(!force&&Date.now()-failedAt<10000)return false;
    // Only appearance may join an already running Home read. Home is never
    // delayed by this module; explicit editor refreshes always read directly.
    const shared=!force&&a.sharedKey?window.MisioFlixPendingHomePreferences?.(a.sharedKey):null;
    const current=()=>loading===job&&sessionCurrent(key,serial);
    const read=shared?shared.catch(error=>{if(!current()||document.hidden)throw error;return req(a);}):req(a);
    const job=read.then(data=>{
      if(!current())return false;
      state=normalize(data.appearance);ready=true;failedAt=0;apply();return true;
    }).catch(()=>{if(current())failedAt=Date.now();return false;}).finally(()=>{if(loading===job)loading=null;});
    loading=job;return job;
  }
  async function save(next){
    const a=account(),serial=generation;
    if(!a||!sessionCurrent(a.key,serial)||saving)throw Error('Zmieniono profil lub trwa zapis');
    const payload=normalize(next);loading=null;
    const job=req(a,{action:'appearance',appearance:payload}).then(data=>{
      if(!sessionCurrent(a.key,serial)||saving!==job)throw Error('Zmieniono profil');
      const verified=normalize(data.appearance);
      if(canonical(verified)!==canonical(payload))throw Error('Serwer nie potwierdził zapisu');
      state=verified;ready=true;failedAt=0;apply();
    });
    saving=job;try{await job;}finally{if(saving===job)saving=null;}
  }
  function sampleData(i,images){const image=images[i%2];return {title:i%2?'Przykładowy serial':'Przykładowe anime',type:'Series',anime:!(i%2),year:2024,seasons:2,episodes:24,userRating:8,malRating:9,memberCollectionCount:3,genres:['Akcja','Fantasy','Komedia','Dramat','Magia'],description:'Przykładowy opis produkcji. Zobacz, jak zmienia się tekst, wielkość oznaczeń oraz proporcje plakatu.',previewImage:image?.src,flags:i%2?{pl:'both',en:'audio'}:{pl:'audio',en:'subtitles'},roundState:i%2?'rewatching':'watched',pending:!(i%2),full:i%2?'1×':'2×',rewatch:i%2?'':'1↻'};}
  // Native Jellyfin owns the real card DOM. Use a read-only representative
  // skeleton, with the exact same overlay adapter as client.js, never fake IDs.
  function nativeExample(sample){const m=globalThis.MisioFlixMarks,card=el('article','card'),box=el('div','cardBox'),surface=el('div','cardScalable mf-detail-play-surface'),pad=el('div','cardPadder'),image=el('div','cardImageContainer'),overlay=el('div','mf-native-overlay');
    card.dataset.mfCard='1';card.dataset.mfPreviewCard='1';card.dataset.mfHasSummary='1';card.dataset.mfRoundState=sample.roundState;if(sample.pending)card.dataset.mfRoundPending='1';
    if(sample.previewImage)image.style.backgroundImage=`url(${JSON.stringify(sample.previewImage)})`;
    const stats=[{cls:'season',label:'Sezony',value:sample.seasons,color:m.colors.season},{cls:'episodes',label:'Odcinki',value:sample.episodes,color:m.colors.episodes},{cls:'rating',label:sample.anime?'Moja ocena MAL':'Moja ocena Jellyfin',value:sample.anime?sample.malRating:sample.userRating,color:m.colors.rating}];
    m.nativePosterContent(el,color=>m.paw(document,color,'mf-paw'),overlay,{kind:sample.anime?'anime':'serial',year:String(sample.year),stats,collectionSize:sample.anime?0:sample.memberCollectionCount,genres:sample.genres});
    const flags=m.flagRow(document,sample.flags);flags.dataset.mfPreviewFlags='1';const play=m.playControl(el,el('button'),{cls:'mf-native-detail-play mf-detail-added-play cardOverlayButton cardOverlayFab-primary itemAction paper-icon-button-light',native:false});play.dataset.mfPlayFull=sample.full;if(sample.rewatch)play.dataset.mfPlayRewatch=sample.rewatch;
    surface.append(pad,image,overlay,flags,play);const title=el('div','cardText-first',m.titleText(sample.title)),info=m.infoControl(el,{cls:'mf-native-info-button',label:'Informacje: '+sample.title,hint:'Pełna nazwa, plakat, gatunki i opis'});box.append(surface,title,m.cardDescription(el,{tag:'div',cls:'mf-native-description',value:sample.description,mode:'native'}),info);card.append(box);card.inert=true;return card;
  }
  function exampleCard(i,native,images){const sample=sampleData(i,images);return native?nativeExample(sample):window.MisioFlixAppearanceCard(sample,true);}
  async function open(){if(editor)return;const ok=await sync(true);if(editor)return;if(!ok){window.alert('Nie można odczytać personalizacji profilu. Spróbuj ponownie.');return;}const opener=document.activeElement;let working=clone(state),original=clone(state);const edits=history(10);let view=currentView(),cat='libraryRail',id=working.active[view],busy=false,dirty=false,opened='',gapPreview=false;const phoneOnly=view.startsWith('phone');
    const overlay=el('div','mf-ap-overlay');const dlg=el('section','mf-ap-dialog');dlg.setAttribute('role','dialog');dlg.setAttribute('aria-modal','true');dlg.setAttribute('aria-label','Personalizacja');overlay.append(dlg);document.body.append(overlay);
    const header=el('div','mf-ap-header'),title=el('strong','','Personalizacja'),status=el('small','mf-ap-status'),controls=el('div','mf-ap-top'),workspace=el('div','mf-ap-workspace'),preview=el('div','mf-ap-preview'),pane=el('div','mf-ap-settings'),footer=el('div','mf-ap-footer'),previewStyle=el('style');preview.id='mf-appearance-preview';preview.setAttribute('aria-label','Podgląd wyglądu');const previewTitle=el('div','mf-ap-preview-title','Podgląd • przykładowe dane'),previewGrid=el('div','mf-ap-preview-grid');let renderedCategory='';const previewFrame=el('div','mf-ap-preview-frame'),previewTools=window.MisioFlixAppearanceToolbar();previewTools.classList.add('mf-ap-preview-tools');previewTools.inert=true;const previewSizer=el('div','mf-ap-preview-sizer'),previewStack=el('div','mf-ap-preview-stack'),firstShelf=el('section','mf-ap-preview-shelf'),secondShelf=el('section','mf-ap-preview-shelf'),sampleHeading=el('h2','mf-ap-sample-heading'),secondHeading=el('h2','mf-ap-sample-heading'),secondGrid=el('div','mf-ap-preview-grid'),gapInfo=el('small','mf-ap-gap-info');const sampleHeader=el('div','mf-home-shelf-heading mf-home-shelf-history-heading mf-home-standard-heading'),secondHeader=sampleHeader.cloneNode();sampleHeader.append(sampleHeading,previewTools);secondHeader.append(secondHeading,previewTools.cloneNode(true));secondShelf.append(secondHeader,secondGrid);firstShelf.append(sampleHeader,previewGrid);previewStack.append(firstShelf,secondShelf);previewSizer.append(previewStack);previewFrame.append(previewSizer);preview.append(previewTitle,gapInfo,previewFrame,previewStyle);workspace.append(preview,pane);dlg.append(header,controls,workspace,status,footer);
    let gesture=null,armed=null,resizeObserver=null,switchPreview=null,framePreview=null,selectedFrame='',draftFrame=null,previewFocus='';
    let framePreviewParts=null;
    const snapshot=()=>({working:clone(working),view,cat,id});
    function updateStatus(){dirty=canonical(normalize(working))!==canonical(normalize(original));const chosen=tpl()?.name||'Domyślne';status.textContent=dirty?'Niezapisane zmiany • '+chosen:'Aktywny: '+chosen;const u=footer.querySelector('[data-mf-undo]'),r=footer.querySelector('[data-mf-redo]');if(u)u.disabled=busy||!edits.canUndo;if(r)r.disabled=busy||!edits.canRedo;}
    function change(fn,group=null){if(busy)return false;disarmConfirm();const before=snapshot();fn();const after=snapshot();if(JSON.stringify(before)===JSON.stringify(after))return false;if(!group||gesture!==group)edits.record(before);gesture=group;updateStatus();return true;}
    function finishGesture(){gesture=null;}
    function restore(which){if(busy)return;disarmConfirm();finishGesture();const value=edits[which](snapshot());if(!value)return;working=value.working;view=value.view;cat=value.cat;id=value.id;render();}
    function close(){if(busy)return;resizeObserver?.disconnect();resizeObserver=null;overlay.remove();document.removeEventListener('keydown',key,true);editor=null;opener?.focus?.();}
    function disarmConfirm(){if(!armed)return;const {button:btn,label}=armed;armed=null;btn.textContent=label;updateStatus();}
    function confirmAction(trigger,btn,action,message){
      if(busy)return;
      if(armed?.trigger===trigger){disarmConfirm();action();return;}
      disarmConfirm();finishGesture();armed={trigger,button:btn,label:btn.textContent};btn.textContent='Na pewno?';status.textContent=message;
    }
    function requestExit(trigger){const btn=trigger===overlay?footer.querySelector('[data-mf-exit]'):trigger;if(!btn)return;confirmAction(trigger,btn,close,dirty?'Na pewno wyjść? Niezapisane zmiany zostaną odrzucone.':'Na pewno wyjść z personalizacji?');}
    function confirmedButton(label,action,message){const btn=button(label,()=>confirmAction(btn,btn,action,message));return btn;}
    function cancelOnOther(e){if(!armed)return;const same=armed.trigger===overlay?e.target===overlay:armed.trigger.contains(e.target);if(!same)disarmConfirm();}
    function key(e){if(!overlay.isConnected)return;if(e.key==='Escape'){e.preventDefault();e.stopImmediatePropagation();requestExit(footer.querySelector('[data-mf-exit]'));return;}if(armed&&!(e.target===armed.trigger&&['Enter',' ','Spacebar'].includes(e.key)))disarmConfirm();}
    document.addEventListener('keydown',key,true);editor={close:()=>{busy=false;close();}};
    const cross=button('✕',()=>requestExit(cross));cross.dataset.mfExitTrigger='1';header.append(title,cross);
    // Capture before the target handler, including taps on inactive controls,
    // focus changes, keyboard activation, and clicks in the preview.
    for(const event of ['pointerdown','click','focusin'])overlay.addEventListener(event,cancelOnOther,true);
    for(const event of ['input','change','wheel'])overlay.addEventListener(event,disarmConfirm,true);
    overlay.addEventListener('click',e=>{if(e.target===overlay)requestExit(overlay);});
    async function persist(message='Zapisano ustawienia'){
      if(busy)return false;finishGesture();disarmConfirm();activate(working,view,id);busy=true;dlg.inert=true;status.textContent='Zapisywanie…';
      try{await save(working);if(!overlay.isConnected)return false;working=clone(state);original=clone(state);id=working.active[view];busy=false;dlg.inert=false;updateStatus();status.textContent=message+' • '+(tpl()?.name||'Domyślne');return true;}
      catch(e){if(overlay.isConnected){busy=false;dlg.inert=false;updateStatus();status.textContent='Nie zapisano: '+e.message;}return false;}
    }
    function restoreSaved(){if(busy)return;finishGesture();change(()=>{working=clone(original);id=working.active[view];});render();status.textContent='Przywrócono ostatnio zapisane ustawienia';}
    const get=()=>settings(working,view,cat,id);function tpl(){return working.templates.find(t=>t.id===id);}
    function createTemplate(name,source){if(working.templates.length>=20){status.textContent='Limit 20 szablonów.';return null;}const uuid=crypto.randomUUID?.().replace(/-/g,'')||Array.from(crypto.getRandomValues(new Uint8Array(16)),x=>x.toString(16).padStart(2,'0')).join('');working.templates.push({id:uuid,name,views:clone(source?.views||{}),...(source?.frameColors?{frameColors:clone(source.frameColors)}:{})});return uuid;}
    function create(name,source){const uuid=createTemplate(name,source);if(!uuid)return false;id=uuid;dirty=true;return true;}
    function named(text,source){const value=window.prompt(text,source?.name||'Mój wygląd');return value?.trim().slice(0,80)||null;}
    function ensure(){if(tpl())return true;let name='Mój wygląd',i=2;while(working.templates.some(t=>t.name===name))name='Mój wygląd '+i++;const ok=create(name,null);if(ok){const selector=controls.querySelectorAll('select')[2];if(selector){const option=el('option','',name);option.value=id;selector.append(option);selector.value=id;}working.active[view]=id;const b=controls.querySelector('.mf-ap-tools button:last-child');if(b)b.textContent='Aktywny ✓';}return ok;}
    function set(k,val,group=null){if(busy||get()[k]===val)return;change(()=>{if(!ensure())return;const t=tpl();const cfg=((t.views[view]??={})[cat]??={});cfg[k]=val;activate(working,view,id);},group);refreshPreview();}
    const getHomeSwitches=()=>homeSwitchSettings(working,view,id);
    function toggleHomeSwitch(k){
      if(busy||!phoneView(view))return;const value=!getHomeSwitches()[k];
      change(()=>{if(!ensure())return;const cfg=(tpl().views[view]??={});const switches=(cfg.homeSwitches??={});
        if(value)switches[k]=true;else delete switches[k];
        if(!Object.keys(switches).length)delete cfg.homeSwitches;
        activate(working,view,id);
      });render();
    }
    function makeSwitchPreview(){
      const wrap=el('div','mf-ap-home-switch-preview'),bar=el('div','mf-home-switches');wrap.append(bar);bar.setAttribute('aria-label','Przykładowe przełączniki');
      const samples=[['content-mode','💡','Propozycje','mfHomeMode','recommendations'],['anime','','Z anime','mfAnimeMode','all'],['audio','','🔊 niePL','mfAudioMode','original'],['subtitles','','niePL','mfSubtitlesMode','other'],['watch','','🚦 Zakończone','mfWatchMode','completed']];
      for(const [kind,icon,label,key,value] of samples){
        const control=el('div','mf-home-libraries-control'),b=el('button','mf-home-libraries-toggle mf-home-'+kind+'-toggle'),track=el('span','mf-home-libraries-track');
        b.type='button';b.tabIndex=-1;track.setAttribute('aria-hidden','true');if(key==='checked')b.setAttribute('aria-checked',value);else b.dataset[key]=value;
        b.append(track);if(icon)b.append(el('span','mf-home-content-mode-icon',icon));b.append(el('span','mf-home-libraries-label',label));control.append(b);bar.append(control);
      }
      const manager=el('button','mf-home-button mf-home-genre-picker-toggle','🎞️ Karuzele');manager.type='button';manager.tabIndex=-1;bar.append(manager);
      wrap.inert=true;previewStack.prepend(wrap);return wrap;
    }
    function refreshSwitchPreview(){
      if(!switchPreview)switchPreview=makeSwitchPreview();
      switchPreview.hidden=false;firstShelf.hidden=true;secondShelf.hidden=true;gapInfo.hidden=true;
      preview.dataset.view=view;preview.dataset.category='homeSwitches';previewTitle.textContent='Podgląd • '+VIEWS[view]+' • przełączniki';
      previewStyle.textContent=homeSwitchCss(view,getHomeSwitches(),true);
      const ref=currentView()===view?window.innerWidth:view==='phonePortrait'?390:844;
      const logical=Math.max(80,ref-2*(ref<=560?11:16)),available=Math.max(80,preview.clientWidth-22),z=Math.min(1,available/logical);
      previewFrame.dataset.phone='true';previewFrame.style.width=Math.max(1,logical*z+8)+'px';previewFrame.style.borderRadius='10px';previewFrame.style.background='#120a14';
      previewStack.style.background='transparent';previewStack.style.borderRadius='0';previewStack.style.width=logical+'px';previewStack.dataset.scale=String(z);previewStack.style.transform='scale('+z+')';previewSizer.style.width=logical*z+'px';previewSizer.style.height=Math.ceil(previewStack.getBoundingClientRect().height)+'px';
    }
    function makeFramePreview(){
      const grid=el('div','mf-ap-frame-preview');grid.setAttribute('aria-label','Podgląd ramki');
      const choices=Object.fromEntries(FRAME_GROUPS.map(([label,keys])=>[keys[0],label]));
      const chooser=select(choices,FRAME_GROUPS[0][1][0],k=>previewFrameColor(k));chooser.setAttribute('aria-label','Status ramki do podglądu');
      const images=el('div','mf-ap-frame-sample-images'),poster=el('span','mf-home-legend-frame mf-ap-frame-poster'),episode=el('span','mf-ap-frame-episode');
      const p=el('div','mf-ap-frame-example'),e=el('div','mf-ap-frame-example');
      p.append(poster,el('span','mf-ap-frame-caption','Plakat'));e.append(episode,el('span','mf-ap-frame-caption','Odcinek'));
      images.append(p,e);grid.append(chooser,images);
      framePreviewParts={chooser,poster,episode,state:null};
      preview.insertBefore(grid,previewFrame);return grid;
    }
    function displayFrame(key){
      const index=Math.max(0,FRAME_GROUPS.findIndex(([,keys])=>keys.includes(key)));
      const state=FRAME_STATES[index],{chooser,poster,episode}=framePreviewParts;
      chooser.value=FRAME_GROUPS[index][1][0];
      if(framePreviewParts.state===state)return;
      framePreviewParts.state=state;
      for(const node of [poster,episode])for(const attr of ['mfRoundState','mfRoundPending','mfWatch','mfMalFrame','mfPreviewMalMixed'])delete node.dataset[attr];
      if(state==='mal-mixed'){poster.dataset.mfWatch='watched';poster.dataset.mfMalFrame='mixed';episode.dataset.mfPreviewMalMixed='1';}
      else {poster.dataset.mfRoundState=episode.dataset.mfRoundState=state==='pending'?'watched':state;
        if(state==='pending'){poster.dataset.mfRoundPending=episode.dataset.mfRoundPending='1';}}
    }
    function refreshFramePreview(){
      if(!framePreview)framePreview=makeFramePreview();
      framePreview.hidden=false;previewFrame.hidden=true;gapInfo.hidden=true;
      preview.dataset.view=view;preview.dataset.category='frames';
      previewTitle.textContent='Podgląd • '+(opened===FRAME_PANEL?'kolory ramek':'grubość i obrys ramek');
      // The exact same palette resolver and status compositor as the live cards.
      // During picker drag, only the small preview stylesheet is changed.
      previewStyle.textContent=frameColorCss(working,view,id,true,draftFrame);
      const s=get();framePreview.style.setProperty('--mf-ap-preview-frame-width',2*s.frame/100+'px');
      framePreview.style.setProperty('--mf-frame-pending-width',Math.max(2,4*s.malFrame/100)+'px');
      framePreview.style.setProperty('--mf-frame-pending-offset',s.malOffset/100+'px');
      displayFrame(selectedFrame);
    }
    function previewFrameColor(k,value=null){
      if(!framePanel(opened))return;
      selectedFrame=k;const color=hexColor(value);draftFrame=color?{[k]:color}:null;
      refreshFramePreview();
    }
    function focusForPanel(name){
      if(name==='Tytuł, opis i nagłówki'||name==='Tytuł i opis kafelków')return 'text';
      if(name==='Oznaczenia i liczniki na plakatach')return 'marks';
      if(name==='Flagi językowe na plakatach')return 'flags';
      if(name==='Gatunki na plakatach')return 'genres';
      if(name==='Przyciski na kafelkach')return 'play';
      if(name==='Nagłówek i nawigacja karuzeli')return 'navigation';
      return '';
    }
    function focusCardPreview(){
      if(!previewFocus){previewFrame.scrollTop=0;return;}
      const selectors={
        text:'.mf-home-card-body,.cardText-first,.mf-native-description',
        marks:'.mf-home-kind,.mf-native-kind,.mf-home-stat,.mf-native-stat',
        flags:'.mf-language-flags,.mf-language-flags-item',
        genres:selectors.genres,
        play:'.mf-home-native-play,.mf-detail-added-play,.mf-native-detail-play',
        info:selectors.info
      };
      if(previewFocus==='heading'||previewFocus==='navigation'){previewFrame.scrollTop=0;return;}
      const target=[...previewGrid.querySelectorAll(selectors[previewFocus]||'.mf-home-card,.card')].find(n=>n.getClientRects().length);
      if(!target){previewFrame.scrollTop=0;return;}
      const bounds=previewFrame.getBoundingClientRect(),r=target.getBoundingClientRect();
      if(r.top<bounds.top+5)previewFrame.scrollTop+=r.top-bounds.top-5;
      else if(r.bottom>bounds.bottom-5)previewFrame.scrollTop+=r.bottom-bounds.bottom+5;
    }
    function libraryPreviewMetrics(s){
      const actual=currentView()===view;
      const paddingOf=node=>{const style=getComputedStyle(node);return (parseFloat(style.paddingLeft)||0)+(parseFloat(style.paddingRight)||0);};
      if(actual){
        // Only inspect a mounted library (never the sample grid). Existing
        // live CSS remains untouched while the draft settings are edited.
        const live=[...document.querySelectorAll('.mf-own-library-root .mf-own-library-grid,'+scopes.library+':not(#mf-appearance-preview *)')].find(n=>n.clientWidth>0&&n.getClientRects().length);
        if(live){
          const applied=settings(state,view,'library'),liveOverride=hasOuterOverride(applied);
          const basePadding=liveOverride?0:paddingOf(live);
          const approximate=Boolean(liveOverride&&!hasOuterOverride(s)&&!live.classList.contains('mf-own-library-grid'));
          return {width:live.clientWidth,basePadding,approximate};
        }
        const home=document.querySelector('.mf-home-0412');
        if(home?.clientWidth>0&&home.getClientRects().length)return {width:home.clientWidth-paddingOf(home),basePadding:0,approximate:true};
      }
      const width=actual?(document.documentElement.clientWidth||window.innerWidth):simulatedViewportWidth(view);
      return {width:width-2*homeSidePadding(width),basePadding:0,approximate:true};
    }
    function libraryPreviewCount(s,metrics=libraryPreviewMetrics(s)){return libraryCountText(libraryRowCapacity(view,s,metrics.width,metrics.basePadding),metrics.approximate);}
    function refreshPreview(){const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.start?.('appearance.refreshPreview');try{if(framePanel(opened)){refreshFramePreview();return;}if(framePreview)framePreview.hidden=true;previewFrame.hidden=false;if(phoneView(view)&&opened===HOME_SWITCH_PANEL){refreshSwitchPreview();return;}if(switchPreview)switchPreview.hidden=true;firstShelf.hidden=false;const s=get(),rail=cat.endsWith('Rail'),fullRow=fullRowPreview(opened),two=rail&&opened===GEOMETRY_PANEL&&gapPreview;previewStyle.textContent=cssFor(view,cat,s,true)+'\n'+frameColorCss(working,view,id,true);if(renderedCategory!==cat){renderedCategory=cat;const native=cat==='library',images=[...document.querySelectorAll('.mf-home-0412 .mf-home-cover')].slice(0,2);for(const [grid,offset] of [[previewGrid,0],[secondGrid,1]]){grid.classList.toggle('itemsContainer',native);grid.replaceChildren(...Array.from({length:rail?12:18},(_,i)=>exampleCard(i+offset,native,images)));}}preview.dataset.view=view;preview.dataset.category=cat;const phone=view.startsWith('phone'),libraryMetrics=cat==='library'?libraryPreviewMetrics(s):null;previewTitle.textContent=`Podgląd • ${opened||VIEWS[view]} • Kafelki ${s.tile}%`+(libraryMetrics?' • '+libraryPreviewCount(s,libraryMetrics):'');previewTools.hidden=!rail;secondShelf.hidden=!two;gapInfo.hidden=!two;gapInfo.textContent=`Odstęp karuzel: ${(32*s.shelfGap/100).toLocaleString('pl-PL',{maximumFractionDigits:2})} px · fragmenty karuzel`;sampleHeading.textContent=cat==='libraryRail'?'Anime ENG':cat==='proposalRail'?'Fantasy':cat==='libraryPopup'?'Przefiltrowana biblioteka':cat==='proposalPopup'?'Wszystkie propozycje':cat==='searchPopup'?'Wyszukiwarka anime':'Filmy PL';secondHeading.textContent=cat==='libraryRail'?'Seriale PL':'Akcja';previewFrame.dataset.phone=String(phone);previewFrame.style.background='#120a14';previewStack.style.background=cat.endsWith('Popup')?`rgba(31,19,32,${s.popupOpacity/100})`:'transparent';previewStack.style.borderRadius=cat.endsWith('Popup')?`${18*s.popupRadius/100}px`:'0';
      const w=Math.max(80,preview.clientWidth-14),h=Math.max(60,preview.clientHeight-previewTitle.offsetHeight-(two?gapInfo.offsetHeight+5:0)-16);const actual=currentView()===view;const ref=rail||phone||fullRow?(actual?window.innerWidth:simulatedViewportWidth(view)):w;
      // Match the actual rail's content width, not the outer window or the editor.
      // Hidden/missing rails use the same Home padding breakpoints as the live page.
      const liveHeading=rail&&actual?[...document.querySelectorAll(scopes[cat]+' .mf-home-standard-heading')].find(el=>el.getBoundingClientRect().width>0):null;
      const liveWidth=liveHeading?.getBoundingClientRect().width||0;
      const railWidth=liveWidth>0?liveWidth:ref-2*homeSidePadding(ref);
      // Only the size/orientation section fits a complete row across the pane.
      // All other sections retain the existing readable detail scale.
      const liveRail=fullRow&&liveHeading?.closest('.mf-home-shelf')?.querySelector('.mf-home-shelf-scroll');
      const referenceWidth=Math.max(80,rail?(liveRail?.clientWidth||railWidth):fullRow&&libraryMetrics?libraryMetrics.width:fullRow&&cat.endsWith('Popup')?ref-(ref<=680?0:32):phone?ref-12:w);
      const {z,logical,popupLogical}=previewGeometry(view,cat,s,w,h,referenceWidth,fullRow);
      if(fullRow){
        // Use the live list's horizontal padding (or the known default).
        // Popout width includes the modal body's padding and border.
        let basePadding=rail?4:libraryMetrics?.basePadding||0;
        if(liveRail&&!hasOuterOverride(settings(state,view,cat))){const st=getComputedStyle(liveRail);basePadding=(parseFloat(st.paddingLeft)||0)+(parseFloat(st.paddingRight)||0);}
        const padding=gridPadding(s,basePadding)+(cat.endsWith('Popup')?(ref<=680?26:46):0);
        previewGrid.style.setProperty('padding-inline',padding/2+'px','important');
        previewGrid.style.setProperty('justify-content','start','important');
        previewGrid.scrollLeft=0;
        // A wide screen or very small tile may need more than the usual 12
        // samples. Extend only when necessary; reuse them throughout editing.
        const needed=rowCapacity(view,cat,s,popupLogical,padding)+1;
        if(previewGrid.children.length<needed){
          const images=[...document.querySelectorAll('.mf-home-0412 .mf-home-cover')].slice(0,2),native=cat==='library';
          for(let i=previewGrid.children.length;i<needed;i++)previewGrid.append(exampleCard(i,native,images));
        }
      }else{
        previewGrid.style.removeProperty('padding-inline');previewGrid.style.removeProperty('justify-content');
      }
      previewFrame.style.width=phone?`${Math.max(1,logical*z+8)}px`:'100%';previewFrame.style.borderRadius=phone?'10px':'0';// Fit only after layout: CSS zoom changes intrinsic text metrics at small
      // scales, so the same logical toolbar could wrap differently in the editor.
      previewStack.dataset.scale=String(z);previewStack.style.transform=`scale(${z})`;previewStack.style.width=`${popupLogical}px`;previewSizer.style.width=`${popupLogical*z}px`;
      if(cat==='library')for(const card of previewGrid.children){const title=card.querySelector('.cardText-first'),box=card.querySelector('.cardBox'),info=card.querySelector('.mf-native-info-button');info.style.top=Math.max(0,(title.getBoundingClientRect().top-box.getBoundingClientRect().top)/z+2)+'px';}

      // Keep the frame at normal width. In gap mode show the bottom of the
      // first shelf and the beginning of the next, rather than tiny posters.
      previewGrid.style.maxHeight='none';secondGrid.style.maxHeight='none';
      if(two){const chrome=[...previewStack.querySelectorAll('.mf-ap-sample-heading,.mf-ap-preview-tools')].reduce((sum,n)=>sum+n.getBoundingClientRect().height,0)/z;const maxGap=32*1.6;const crop=Math.max(24,Math.floor(((h-12)/z-chrome-maxGap-24)/2));previewGrid.style.maxHeight=crop+'px';secondGrid.style.maxHeight=crop+'px';previewGrid.scrollTop=previewGrid.scrollHeight;secondGrid.scrollTop=0;}else previewGrid.scrollTop=0;previewSizer.style.height=`${Math.ceil(previewStack.getBoundingClientRect().height)}px`;focusCardPreview();}finally{mfPerfEnd243?.();}}



    const row=(text,control)=>{const l=el('label','mf-ap-field');l.append(el('span','',text),control);return l;};
    // Native range controls can emit input as soon as a finger touches the
    // track, before the browser decides whether the gesture is a scroll.
    // Keep that provisional value out of the profile/history/preview until
    // a horizontal drag or a short intentional tap is confirmed.
    function bindSliderGesture(n,update,end){
      let touch=null;
      const matches=e=>touch&&e.pointerId===touch.id;
      const accept=()=>{if(touch){if(n.value===touch.value)return;touch.value=n.value;}update();};
      const direction=e=>{
        if(!matches(e)||touch.axis)return;
        const x=Math.abs(e.clientX-touch.x),y=Math.abs(e.clientY-touch.y);
        if(Math.max(x,y)<7)return;
        touch.axis=x>y*1.35?'horizontal':'vertical';
        if(touch.axis==='vertical')n.value=touch.value;
      };
      const abandon=()=>{if(touch)n.value=touch.value;touch=null;};
      n.addEventListener('pointerdown',e=>{
        abandon();
        if(e.pointerType==='touch')touch={id:e.pointerId,x:e.clientX,y:e.clientY,value:n.value,axis:''};
      });
      n.addEventListener('pointermove',e=>{if(!matches(e))return;direction(e);if(touch.axis==='horizontal')accept();});
      n.addEventListener('input',()=>{if(!touch||touch.axis==='horizontal')accept();else if(touch.axis==='vertical')n.value=touch.value;});
      n.addEventListener('pointerup',e=>{
        if(matches(e)){direction(e);if(touch.axis!=='vertical')accept();abandon();}
        end();
      });
      n.addEventListener('pointercancel',e=>{if(matches(e))abandon();end();});
      n.addEventListener('keydown',abandon);
      n.addEventListener('blur',()=>{abandon();end();});
      for(const event of ['change','keyup'])n.addEventListener(event,end);
    }
    // Each control owns its full-width slider. Label, visibility, related
    // choices, value and reset share the heading, never the range input's row.
    function slider(label,k,{leading=null,extra=null,enabled=true}={}){
      const wrap=el('div','mf-ap-setting mf-ap-slider'),head=el('div','mf-ap-slider-head'),main=el('div','mf-ap-slider-main'),tools=el('div','mf-ap-slider-tools'),n=el('input');
      main.append(leading||el('span','mf-ap-slider-name',label));if(extra)main.append(extra);
      n.type='range';const [min,max]=LIMITS[k]||[50,160];n.min=min;n.max=max;n.step='1';n.value=get()[k];n.disabled=!enabled;n.setAttribute('aria-label',label);
      const out=el('output','',n.value+'%'),reset=button('↺',()=>{if(opened===GEOMETRY_PANEL)gapPreview=k==='shelfGap';change(()=>{if(tpl()?.views?.[view]?.[cat])delete tpl().views[view][cat][k];});render();});
      reset.title='Przywróć domyślną wartość: '+label;reset.setAttribute('aria-label',reset.title);
      tools.append(out,reset);head.append(main,tools);wrap.append(head,n);
      const choosePreview=()=>{if(opened===GEOMETRY_PANEL&&gapPreview!==(k==='shelfGap')){gapPreview=k==='shelfGap';refreshPreview();}else if(opened===FRAME_SIZE_PANEL){const key=k==='frame'?'unwatched':'pending';if(selectedFrame!==key)previewFrameColor(key);}else {const focus={heading:'heading',sizetitle:'text',sizedescription:'text',sizecounts:'marks',sizekind:'marks',sizeyear:'marks',sizeflagPl:'flags',sizeflagOther:'flags',sizegenres:'genres',sizeplay:'play',sizeinfo:'info',sizenavigation:'navigation',sizescrollbar:'navigation'}[k];if(focus&&previewFocus!==focus){previewFocus=focus;refreshPreview();}}};
      n.addEventListener('focus',choosePreview);
      bindSliderGesture(n,()=>{choosePreview();set(k,Number(n.value),n);out.textContent=n.value+'%';},finishGesture);
      return wrap;
    }
    function paletteControls(p){
      p.append(el('small','','Wspólne dla wszystkich kategorii i widoków korzystających z tego szablonu. Dwa kolory można zmieniać niezależnie.'));
      const fields=[];
      function updateFields(){
        const colors=frameColors(working,view,id);
        for(const {k,picker,hex,reset} of fields){picker.value=hex.value=colors[k];reset.disabled=!Object.hasOwn(tpl()?.frameColors||{},k);}
      }
      function setColor(k,value){
        draftFrame=null;
        const color=hexColor(value);
        if(!color){updateFields();previewFrameColor(k);status.textContent='Nieprawidłowy kolor. Wpisz np. #A1B2C3.';return;}
        if(color!==frameColors(working,view,id)[k]){
          change(()=>{if(!ensure())return;(tpl().frameColors??={})[k]=color;activate(working,view,id);});
        }
        updateFields();previewFrameColor(k);
      }
      function resetColor(k){
        if(!tpl()?.frameColors)return;change(()=>{delete tpl().frameColors[k];if(!Object.keys(tpl().frameColors).length)delete tpl().frameColors;});updateFields();previewFrameColor(k);
      }
      for(const [label,keys] of FRAME_GROUPS){
        const group=el('div','mf-ap-setting mf-ap-frame-color-group');group.append(el('span','mf-ap-slider-name',label));
        group.addEventListener('click',e=>{if(!e.target.closest('input,button'))previewFrameColor(keys[0]);});
        for(const [i,k] of keys.entries()){
          const row=el('div','mf-ap-frame-color-row'),labelText=keys.length>1?'Kolor '+(i+1)+' — '+(i===0?'lewa':'prawa'):'Kolor';
          if(keys.length>1)row.title=FRAME_SIDES(k,i);
          const picker=el('input','mf-ap-color-picker'),hex=el('input','mf-ap-color-hex');
          picker.type='color';picker.setAttribute('aria-label',label+' — '+labelText+' (paleta)');
          hex.type='text';hex.spellcheck=false;hex.autocomplete='off';hex.setAttribute('aria-label',label+' — '+labelText+' (HEX)');hex.setAttribute('data-mf-frame-color',k);hex.placeholder='#RRGGBB';
          const reset=button('↺',()=>resetColor(k));reset.title='Przywróć domyślny lub powiązany kolor';reset.setAttribute('aria-label',label+' — '+labelText+': przywróć domyślny');
          const chooseFrame=()=>{if(selectedFrame!==k)previewFrameColor(k);};
          for(const control of [picker,hex]){control.addEventListener('pointerdown',chooseFrame);control.addEventListener('focus',chooseFrame);}
          picker.addEventListener('input',()=>{hex.value=picker.value;previewFrameColor(k,picker.value);});
          picker.addEventListener('change',()=>setColor(k,picker.value));
          hex.addEventListener('input',()=>{const value=hexColor(hex.value);if(value){picker.value=value;previewFrameColor(k,value);}});
          hex.addEventListener('change',()=>setColor(k,hex.value));
          picker.addEventListener('blur',()=>{if(draftFrame){hex.value=frameColors(working,view,id)[k];draftFrame=null;refreshFramePreview();}});
          hex.addEventListener('keydown',e=>{if(e.key==='Enter'){e.preventDefault();setColor(k,hex.value);}});
          row.append(el('span','mf-ap-color-label',labelText),picker,hex,reset);group.append(row);fields.push({k,picker,hex,reset});
        }if(keys[0]==='malMixedFirst')group.append(el('small','','W odcinkach tej ramki kolejność istniejących krawędzi jest odwrotna: kolor 1 na dole, kolor 2 po lewej.'));p.append(group);
      }
      p.append(button('Przywróć domyślne kolory',()=>{draftFrame=null;change(()=>{if(tpl())delete tpl().frameColors;});updateFields();refreshPreview();}));
      updateFields();
    }
    function toggle(k){const b=button(MARKS[k],()=>{set('show'+k,!get()['show'+k]);render();});b.classList.toggle('mf-ap-on',get()['show'+k]);b.setAttribute('aria-pressed',String(get()['show'+k]));b.title=(get()['show'+k]?'Ukryj: ':'Pokaż: ')+MARKS[k];return b;}
    function grouped(keys,label,scale){const buttons=el('div','mf-ap-group-toggles');for(const k of keys)buttons.append(toggle(k));const control=slider(label,scale,{enabled:keys.some(k=>get()['show'+k])});control.prepend(buttons);return control;}
    function marker(k,extra=null){const control=slider('Rozmiar: '+MARKS[k],'size'+k,{leading:toggle(k),extra,enabled:get()['show'+k]});control.classList.add('mf-ap-marker');return control;}
    function textLines(k){const picker=select(Object.fromEntries(Array.from({length:k==='title'?5:9},(_,i)=>[i,i===0?'Bez limitu':String(i)])),String(get()[k+'Lines']),x=>set(k+'Lines',Number(x)));picker.setAttribute('aria-label',k==='title'?'Liczba linii tytułu':'Liczba linii opisu');return row('Linie',picker);}
    function panel(name,build){
      const details=el('details','mf-ap-panel'),summary=el('summary','',name),box=el('div','mf-ap-panel-inner');details.open=opened===name;details.append(summary,box);if(details.open)build(box);
      function selectPanel(){
        if(!details.isConnected)return;
        if(!details.open){if(opened===name){opened='';previewFocus='';selectedFrame='';draftFrame=null;refreshPreview();}return;}
        if(opened===name&&box.children.length)return;
        if(opened!==name&&name===GEOMETRY_PANEL)gapPreview=false;
        opened=name;previewFocus=focusForPanel(name);selectedFrame='';draftFrame=null;
        for(const other of pane.querySelectorAll('details'))if(other!==details)other.open=false;
        if(!box.children.length)build(box);
        refreshPreview();
      }
      // Summary is keyboard-activatable natively. Refresh in the same click,
      // not after the asynchronously delivered/coalesced details toggle event.
      summary.addEventListener('click',event=>{event.preventDefault();details.open=!details.open;selectPanel();});
      details.addEventListener('toggle',selectPanel);pane.append(details);
    }
    function render(){draftFrame=null;const categories=availableCategories(window.MisioFlixOwnLibrariesEnabled?.()===true);if(!Object.hasOwn(categories,cat))cat='library';const rail=cat.endsWith('Rail');if(rail&&opened==='Tytuł, opis i nagłówki')opened='Tytuł i opis kafelków';else if(!rail&&opened==='Tytuł i opis kafelków')opened='Tytuł, opis i nagłówki';else if(!rail&&opened==='Nagłówek i nawigacja karuzeli'){opened='';previewFocus='';}disarmConfirm();const y=pane.scrollTop;controls.replaceChildren();pane.replaceChildren();footer.replaceChildren();const allowed=Object.fromEntries(Object.entries(VIEWS).filter(([v])=>!phoneOnly||v.startsWith('phone')));controls.append(row('Widok',select(allowed,view,v=>{finishGesture();view=v;id=working.active[v];render();})),row('Kategoria',select(categories,cat,c=>{finishGesture();cat=c;render();})),row('Szablon',select({default:'Domyślne',...Object.fromEntries(working.templates.map(t=>[t.id,t.name]))},id,v=>{change(()=>{id=v;activate(working,view,id);});render();})));const tools=el('div','mf-ap-tools');tools.append(button('+ Nowy',()=>{const name=named('Nazwa nowego szablonu');if(name){change(()=>{if(create(name,null))activate(working,view,id);});render();}}),button('Kopiuj',()=>{const t=tpl(),name=named('Nazwa kopii',t);if(name){change(()=>{if(create(name,t))activate(working,view,id);});render();}}),button('Zmień nazwę',()=>{const t=tpl();if(!t)return;const name=named('Nowa nazwa',t);if(name){change(()=>{t.name=name;});render();}}),button('Usuń',()=>{if(!tpl()||!window.confirm('Usunąć ten szablon?'))return;change(()=>{working.templates=working.templates.filter(t=>t.id!==id);for(const v of Object.keys(VIEWS))if(working.active[v]===id)working.active[v]='default';id=working.active[view];});render();}),button(working.active[view]===id?'Aktywny ✓':'Użyj dla widoku',()=>{change(()=>activate(working,view,id));render();}));controls.append(tools);
      if(phoneView(view))panel(HOME_SWITCH_PANEL,p=>{
        p.append(el('small','','Wspólne dla Bibliotek i Propozycji w wybranym widoku telefonu.'));
        for(const [k,label] of [['wrap','Zawijaj do kolejnych rzędów'],['hideTrack','Ukryj graficzny przełącznik z lewej']]){
          const b=button(label,()=>toggleHomeSwitch(k)),selected=getHomeSwitches()[k];b.classList.toggle('mf-ap-on',selected);b.setAttribute('aria-pressed',String(selected));p.append(b);
        }
        p.append(el('small','','Przyciski, etykiety, kolory oraz wszystkie filtry działają tak samo.'));
      });else if(opened===HOME_SWITCH_PANEL)opened='';
      panel('Kafelki — rozmiar i orientacja',p=>{const orientation=row('Orientacja plakatu',select(view==='phonePortrait'?{vertical:'Pionowa (zawsze)'}:{vertical:'Pionowa',horizontal:'Pozioma'},view==='phonePortrait'?'vertical':get().orientation,x=>set('orientation',x)));orientation.classList.add('mf-ap-setting');p.append(orientation,slider('Wielkość kafelka','tile'));});
      panel(GEOMETRY_PANEL,p=>{for(const [label,k] of [['Odstęp między kafelkami','gap'],['Odstęp między rzędami kafelków','rowGap'],[cat==='library'?'Wewnętrzny margines opisu':'Wewnętrzny margines tekstu kafelka','padding'],['Zaokrąglenie rogów kafelka i plakatu','radius'],['Margines po bokach listy kafelków','outer']])if(k!=='rowGap'||!cat.endsWith('Rail'))p.append(slider(label,k));if(cat.endsWith('Rail'))p.append(slider('Odstęp między karuzelami','shelfGap'));});
      panel(cat.endsWith('Rail')?'Tytuł i opis kafelków':'Tytuł, opis i nagłówki',p=>{for(const k of ['title','description'])p.append(marker(k,textLines(k)));if(!cat.endsWith('Rail'))p.append(slider(cat.endsWith('Popup')?'Rozmiar nagłówka okna':'Rozmiar nagłówka biblioteki','heading'));});
      panel('Oznaczenia i liczniki na plakatach',p=>{for(const k of ['kind','year'])p.append(marker(k));p.append(grouped(COUNTS,'Wielkość liczników','sizecounts'));const mode=button(ROUND_LABELS[get().roundMode],()=>{set('roundMode',nextRoundMode(get().roundMode));render();});mode.classList.toggle('mf-ap-on',get().roundMode!=='off');mode.setAttribute('aria-label','Licznik na Play: '+ROUND_LABELS[get().roundMode]+' – zmień tryb');const group=el('div','mf-ap-setting mf-ap-choice');group.append(el('span','mf-ap-slider-name','Licznik obejrzeń na przycisku Play'),mode,el('small','','Rozmiar licznika zależy od wielkości Play.'));p.append(group);});
      panel('Flagi językowe na plakatach',p=>{p.append(marker('flagPl'),marker('flagOther'));});
      panel('Gatunki na plakatach',p=>{const count=select({0:'Wszystkie',1:'1',2:'2',3:'3',4:'4',5:'5'},String(get().genreCount),x=>set('genreCount',Number(x)));count.setAttribute('aria-label','Maksymalna liczba gatunków');p.append(marker('genres',row('Liczba',count)));});
      panel('Przyciski na kafelkach',p=>{p.append(marker('play'),marker('info'));});
      if(cat.endsWith('Rail'))panel('Nagłówek i nawigacja karuzeli',p=>{p.append(slider('Rozmiar nagłówka karuzeli','heading'),grouped(NAV,'Wielkość sortowania i strzałek','sizenavigation'),marker('scrollbar'));});
      panel(FRAME_PANEL,paletteControls);
      panel(FRAME_SIZE_PANEL,p=>{p.append(slider('Grubość ramki statusu','frame'),slider('Grubość obrysu MAL','malFrame'),slider('Odstęp obrysu MAL od plakatu','malOffset'),el('small','','Obrys MAL zawsze widoczny, jeśli potrzebna jest aktualizacja.'));});
      if(cat.endsWith('Popup'))panel(cat==='searchPopup'?'Okno wyszukiwarki — rozmiar i tło':'Okno popoutu — rozmiar i tło',p=>p.append(slider('Szerokość okna','popupWidth'),slider('Zaokrąglenie rogów okna','popupRadius'),slider('Krycie tła okna','popupOpacity')));
      panel('Kopiowanie wyglądu do innej kategorii lub widoku',p=>{
        const targetView=select(allowed,view,()=>updateCopy()),targetCat=select(categories,cat,()=>updateCopy());
        const note=el('small'),copy=button('Kopiuj tę kategorię',async()=>{
          const toView=targetView.value,toCat=targetCat.value,fromView=view,fromCat=cat,fromId=id;
          if(copy.disabled||busy)return;
          finishGesture();let toId=working.active[toView];
          if(toId==='default'&&working.templates.length>=20){status.textContent='Limit 20 szablonów – wybierz własny szablon docelowy.';return;}
          const copied=change(()=>{
            if(toId==='default'){let name='Mój wygląd – '+VIEWS[toView],i=2;const base=name;while(working.templates.some(t=>t.name===name))name=base+' '+i++;toId=createTemplate(name,null);}
            if(!copyCategory(working,fromView,fromCat,fromId,toView,toCat,toId))return;
            // Same view with an immutable default source: activate its new editable copy.
            // Keep the source category selected, and never navigate to the destination.
            if(toView===view)id=working.active[view];
          });
          if(!copied){if(dirty)await persist('Ustawienia docelowe są identyczne. Zapisano bieżące zmiany');else status.textContent='Ustawienia docelowe są już identyczne.';return;}
          render();await persist('Skopiowano i zapisano do: '+VIEWS[toView]+' / '+CATS[toCat]);
        });
        function updateCopy(){copy.disabled=targetView.value===view&&targetCat.value===cat;const target=working.templates.find(t=>t.id===working.active[targetView.value]);note.textContent=copy.disabled?'Wybierz inny widok lub kategorię.':('Kopiowanie zastąpi tylko docelową kategorię w '+(target?'aktywnym szablonie „'+target.name+'”':'nowym własnym szablonie')+'. Zapisze wszystkie bieżące zmiany bez opuszczania tej kategorii.');}
        p.append(row('Do widoku',targetView),row('Do kategorii',targetCat),note,copy);updateCopy();
      });
      panel('Przywracanie wyglądu domyślnego',p=>{p.append(button('Reset tej kategorii',()=>{change(()=>{if(tpl())delete tpl().views[view]?.[cat];});render();}),button('Reset ustawień tego widoku',()=>{change(()=>{if(tpl())delete tpl().views[view];});render();}),button('Użyj domyślnych dla tego widoku',()=>{change(()=>{id='default';activate(working,view,id);});render();}),button('Domyślne we wszystkich widokach',()=>{change(()=>{for(const v of Object.keys(VIEWS))activate(working,v,'default');id='default';});render();}));});
      const undo=button('Cofnij',()=>restore('undo')),redo=button('Ponów',()=>restore('redo')),saveButton=button('Zapisz',()=>void persist()),exitButton=button('Wyjdź',()=>requestExit(exitButton));undo.dataset.mfUndo='1';redo.dataset.mfRedo='1';saveButton.dataset.mfSave='1';exitButton.dataset.mfExit='1';footer.append(confirmedButton('Domyślne',()=>{change(()=>{if(tpl())delete tpl().views[view]?.[cat];});render();},'Na pewno przywrócić domyślne ustawienia tej kategorii?'),confirmedButton('Przywróć',restoreSaved,'Na pewno przywrócić ostatnio zapisane ustawienia?'),undo,redo,saveButton,exitButton);disarmConfirm();updateStatus();pane.scrollTop=y;refreshPreview();}

    render();resizeObserver=new ResizeObserver(entries=>{const mfPerfEnd243=globalThis.window?.MisioFlixDiagnosticSession?.observerStart?.('appearance.ResizeObserver.1',entries);try{if(!overlay.isConnected)return;refreshPreview();}finally{mfPerfEnd243?.();}});resizeObserver.observe(preview);header.querySelector('button').focus();
  }
  window.MisioFlixAppearance={open};
  function start(){
    void sync();window.addEventListener('resize',()=>{if(lastView!==currentView())apply();});
    window.addEventListener('hashchange',()=>{editor?.close();void sync();});window.addEventListener('pageshow',()=>void sync());
    document.addEventListener('visibilitychange',()=>{if(!document.hidden)void sync();});
    setInterval(()=>{if(!document.hidden)void sync();},2500);
  }
  if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',start,{once:true});else start();
})();
