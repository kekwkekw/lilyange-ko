function(data) {
  'use strict';
  const here=()=>window===top&&location.origin==='https://lilyange.saikyo.biz'&&/^\/gadget_(gamenews|news)$/.test(location.pathname)&&/^(?:\?(?:id=[0-9]{1,10}|[0-9]+|opensocial_viewer_id=[^&#\s]+&session_id=[^&#\s]+&os=[0-9]+))?$/.test(location.search);
  if (!here()) return;
  const q=s=>document.querySelector(s), all=s=>Array.from(document.querySelectorAll(s));
  let body,title,head,timeout;
  if(window.__lilyNews)window.__lilyNews.close();
  let running=true,scheduled=false;
  const edits=new Map(), badges=[], pictures=new Map(), buffers=new Map(), cache=new Map();
  function change(node,value) {
    if(!value||edits.has(node))return;
    const old=node.nodeValue, current=old.replace(old.trim(),()=>value);
    if(old!==current){edits.set(node,{old,current});node.nodeValue=current;}
  }
  function simple(el){
    if(el)for(const t of el.childNodes)if(t.nodeType===3)change(t,data.ui[t.data.trim()]);
  }
  function restore(n){
    const e=edits.get(n);if(e&&n.nodeValue===e.current)n.nodeValue=e.old;
    edits.delete(n);
  }
  // HTML5 reconstructs misnested font elements. Ignore only these formatting wrappers.
  for(const a of Object.values(data.articles))a.sequence=a.sequence.filter(t=>t!=='<font>');
  const menu=new Set();
  function setup(){
    simple(head);
    simple(q('#confirm_window_false'));simple(q('#confirm_window_true'));
    for(const row of all('.menu_btn[data-news_detail]')){
      const m=/^https:\/\/lilyange\.saikyo\.biz\/gadget_news_detail\/(\d+)$/.exec(row.dataset.news_detail);
      const a=m&&data.articles[m[1]],el=row.querySelector('.menu_btn_title');
      if(!a||!el||el.textContent.trim()!==a.title)continue;
      menu.add(m[1]);
      for(const n of el.childNodes)if(n.nodeType===3&&n.data.trim()===a.title)change(n,data.translations[a.title]);
    }
    const colors=['#665c8b','#4682b5','#df6683','#c24560','#59709f','#de8045','#bb5550','#9a65b8','#d57149','#546981','#36998d'];
    for(const [i,label] of data.categories.entries()){
      for(const b of all('.menu_btn_category_'+i)){
        const tag=document.createElement('span');
        tag.textContent='✦ '+label+' ✦';
        tag.style.cssText='display:block;text-align:center;pointer-events:none;color:white;line-height:22px;font-size:14px;font-weight:bold;border-radius:11px;background:linear-gradient(165deg,'+colors[i]+',#493963);';
        badges.push([b,b.style.backgroundImage,tag]);b.style.backgroundImage='none';b.append(tag);
      }
    }
  }
  function put(img,r){
    if(!running||!here()||pictures.get(img)!==r||!img.isConnected||img.getAttribute('src')!==r.url||!cache.has(r.url)||r.loading)return;
    const probe=new Image();r.loading=true;
    probe.onload=()=>{
      if(!running||!here()||pictures.get(img)!==r||!img.isConnected||img.getAttribute('src')!==r.url||!probe.naturalWidth)return;
      if(img.naturalWidth&&(img.naturalWidth!==probe.naturalWidth||img.naturalHeight!==probe.naturalHeight))return;
      r.applied=probe.src;img.src=r.applied;r.note.hidden=true;
    };
    probe.src=cache.get(r.url);
  }
  function revertPictures(){
    for(const [img,r] of pictures){
      if(r.applied&&img.getAttribute('src')===r.applied)img.src=r.url;
      r.note.remove();
    }
    pictures.clear();
  }
  function observe(){
    if(!running)return;
    for(const t of [body,title,q('#confirm_window_main')])if(t)obs.observe(t,{subtree:true,childList:true,characterData:true,attributes:true,attributeFilter:['src']});
  }
  let active=null;
  function render(){
    scheduled=false;
    if(!running)return;
    if(!here())return close();
    obs.disconnect();
    try{
      for(const [n,e] of edits)if(!n.isConnected||e.current!==n.nodeValue)edits.delete(n);
      const confirm=q('#confirm_window_main'),prefix='これより先は、外部のサイトに移動します。';
      if(confirm&&data.ui[prefix])for(const n of confirm.childNodes)if(n.nodeType===3&&n.data.trim().startsWith(prefix))change(n,n.data.trim().replace(prefix,()=>data.ui[prefix]));
      const nodes=[],seq=[];
      function walk(root){
        for(const n of root.childNodes){
          if(n.nodeType===3){
            const v=(edits.get(n)?.old??n.nodeValue).trim();
            if(v){nodes.push([n,v]);seq.push(v);}
          }else if(n.nodeType===1){
            const tag=n.tagName.toLowerCase(),r=pictures.get(n);
            if(n.hasAttribute('data-lily-note'))continue;
            let src=n.getAttribute('src');
            if(r&&r.applied===src)src=r.url;
            if(tag!=='font')seq.push('<'+tag+'>'+(tag==='img'?src:''));
            walk(n);
          }
        }
      }
      walk(body);
      const tn=Array.from(title.childNodes).find(n=>n.nodeType===3&&n.nodeValue.trim());
      const name=(edits.get(tn)?.old??tn?.nodeValue??'').trim();
      const matches=Object.entries(data.articles).filter(([id,a])=>menu.has(id)&&a.title===name&&seq.length===a.sequence.length&&seq.every((v,i)=>v===a.sequence[i]));
      const id=matches.length===1?matches[0][0]:null;
      if(id!==active||!id){
        for(const n of edits.keys())if(body.contains(n)||title.contains(n))restore(n);
        revertPictures();active=id;
      }
      if(!id)return;
      change(tn,data.translations[name]);
      for(const [n,v] of nodes)if(Object.prototype.hasOwnProperty.call(data.translations,v))change(n,data.translations[v]);
      for(const img of body.querySelectorAll('img')){
        if(pictures.has(img))continue;
        const url=img.getAttribute('src'),row=data.images[url];
        if(!row)continue;
        const note=document.createElement('div');
        note.setAttribute('data-lily-note','');
        note.textContent=row.caption;note.style.cssText='font-size:0.88em;line-height:1.45;margin:4px 0 12px;pointer-events:none;word-break:keep-all;';
        img.after(note);
        const r={url,note};pictures.set(img,r);put(img,r);
      }
    }finally{observe();}
  }
  const obs=new MutationObserver(()=>{if(!scheduled){scheduled=true;queueMicrotask(render);}});
  function close(){
    if(!running)return;
    running=false;obs.disconnect();wait.disconnect();clearTimeout(timeout);
    for(const n of edits.keys())restore(n);
    for(const [el,bg,tag] of badges){el.style.backgroundImage=bg;tag.remove();}
    revertPictures();cache.clear();buffers.clear();
    window.removeEventListener('pagehide',close);delete window.__lilyNews;
  }
  function part(url,off,b,last){
    if(!here()||!running||!data.images[url]?.sha)return;
    const prev=off?(buffers.get(url)||''):'';
    if(prev.length!==off||off+b.length>7500000)return;
    if(!last){buffers.set(url,prev+b);return;}
    cache.set(url,'data:image/png;base64,'+prev+b);buffers.delete(url);
    for(const [img,r] of pictures)if(r.url===url)put(img,r);
  }
  // Android can finish loading the shell before the first menu is inserted.
  // Accept the image stream now, then bind only after this document is ready.
  function start(){
    if(!running)return;
    if(!here())return close();
    body=q('#main_data');title=q('#main_title');head=q('#news_head');
    if(!body||!title||!head||!q('.menu_btn[data-news_detail]'))return;
    wait.disconnect();clearTimeout(timeout);
    setup();render();
  }
  const wait=new MutationObserver(start);
  window.__lilyNews={close,part};window.addEventListener('pagehide',close);
  wait.observe(document,{subtree:true,childList:true});
  timeout=setTimeout(close,35000);start();
}
