// Evaluated in a named, isolated world of the selected main frame. This is a
// fixed function. Callers supply validated data only, never script or selectors.
async function deskOar(args) {
  const {op, snapshot, limit = 100} = args;
  const startedAt=performance.now(), budget=startedAt+12000;
  const extracting=op==='extract' || op==='collect';
  const multi=op==='batch' || op==='collect';
  let scans=0;
  const result=data=>({...data,elapsedMs:Math.round(performance.now()-startedAt),scans});
  const fail = (code, message) => { throw {code, message}; };
  const changed = () => fail('TARGET_CHANGED', 'The page or control changed. Read again.');
  const unavailable = () => fail('ACTION_UNAVAILABLE', 'Select a unique, enabled, visible control with a listed action.');
  const token = () => Array.from(crypto.getRandomValues(new Uint8Array(16)),
    n => n.toString(16).padStart(2,'0')).join('');
  let dirty = false;
  try {
    const expected = new URL(args.expectedOrigin);
    const sameOrigin = () => expected.origin === location.origin && !location.username && !location.password;
    if (!sameOrigin() || !/^https?:$/.test(location.protocol) || expected.username || expected.password ||
        expected.pathname !== '/' || expected.search || expected.hash)
      fail('ORIGIN_MISMATCH','Check the tab and expected origin.');
    const current = () => {
      if (!sameOrigin() || document.visibilityState !== 'visible' || window !== top)
        fail('STALE_TAB','Activate the selected tab and read again.');
    };
    current();
    if (!globalThis.__deskOar) {
      globalThis.__deskOar = {revision:0};
      const invalidate=()=>{ globalThis.__deskOar.revision++; delete globalThis.__deskOar.last; };
      for (const event of ['visibilitychange','pagehide','popstate','hashchange'])
        addEventListener(event,invalidate,true);
      globalThis.navigation?.addEventListener('navigate',invalidate);
    }
    const session = globalThis.__deskOar;
    const before = session.last;
    delete session.last;
    const href=location.href, root=document.documentElement, revision=++session.revision;
    function sameDocument() {
      current();
      if (href!==location.href || root!==document.documentElement || revision!==session.revision) changed();
      if (performance.now()>=budget) fail('TIME_LIMIT','Read the page again.');
    }
    const clean = (value,max=256) => String(value || '').replace(/[\p{Cc}\p{Cf}]/gu,' ')
      .replace(/(?:[a-z]+:\/\/|www\.)\S+|\S*\?\S+|\S*(?:\.|:|localhost)\S*#\S+/gi,'[url]').replace(/\s+/gu,' ').trim()
      .slice(0,max).replace(/[\ud800-\udbff]$/,'');
    const blocked = 'script,style,template,iframe,object,embed,canvas,video,svg,dialog:not([open]),'+
      '[hidden],[inert],[aria-hidden="true" i],[contenteditable],[data-private],[data-sensitive],'+
      '[role="textbox"]:not(input):not(textarea),[role="combobox"]:not(input):not(select)';
    const fields = 'input,textarea,select';
    const clickable = 'a[href],button,[role="button"],[role="link"],[role="tab"],[role="checkbox"],'+
      '[role="radio"],[role="option"],input[type=submit],input[type=button],input[type=checkbox],input[type=radio],summary';
    const isField = e => e.matches('textarea,input') && ['search','text','textarea'].includes(e.type);
    function sensitive(e) {
      return e.matches('input,textarea,select') && (!e.matches('select') && !isField(e) && !e.matches(clickable) ||
        ['name','id','autocomplete','aria-label','placeholder'].some(k=>
          /password|passcode|one-time|token|secret|credit.card|cc-|cvc|cvv|密码|验证码|银行卡/i.test(e.getAttribute(k)||'')));
    }
    const inert = e => e.matches(':disabled,[aria-disabled=true i]') || e.readOnly;
    const boxVisible = (r, clip) => r.width > 0 && r.height > 0 && r.right > clip.left &&
      r.left < clip.right && r.bottom > clip.top && r.top < clip.bottom;
    function exposed(e) {
      if (!e || e.closest(blocked)) return false;
      for (let n=e;n;n=n.parentElement) {
        const css=getComputedStyle(n);
        if (css.display==='none' || css.visibility!=='visible' || css.contentVisibility==='hidden' ||
            +css.opacity===0 || css.webkitTextSecurity && css.webkitTextSecurity!=='none') return false;
      }
      return true;
    }
    function choice(o) {
      if (!o || !exposed(o) || o.matches(':disabled,[aria-disabled=true i]')) return '';
      // Only list exact, round-trippable labels. Never publish option values.
      const text=clean(o.label);
      return text===o.label.trim().replace(/\s+/gu,' ') ? text : '';
    }
    function label(e) {
      const labelled = (e.getAttribute('aria-labelledby')||'').split(/\s+/).slice(0,4)
        .map(key=>document.getElementById(key)).filter(n=>exposed(n) && !n.matches(fields));
      const text = e.getAttribute('aria-label') || labelled.map(plain).join(' ') ||
        (e.labels && Array.from(e.labels).slice(0,3).filter(exposed).map(plain).join(' ')) ||
        (e.matches('img') ? e.alt : e.matches('input[type=submit],input[type=button]') ? e.value :
          e.matches(fields) ? e.placeholder : plain(e)) || e.title;
      return clean(text);
    }
    // Never concatenate input/option values, private descendants or hidden nodes.
    function plain(root) {
      let text = '', count = 0;
      function collect(e, depth) {
        if (++count > 128 || depth > 16 || e.matches(blocked+','+fields+',option')) return;
        const css = getComputedStyle(e);
        if (css.display==='none' || css.visibility!=='visible' || css.contentVisibility==='hidden' || +css.opacity===0 ||
            css.webkitTextSecurity && css.webkitTextSecurity!=='none') return;
        for (let n=e.firstChild;n && text.length<512 && count<128;n=n.nextSibling) {
          if (n.nodeType===3) { text+=' '+n.data.slice(0,512); count++; }
          if (n.nodeType===1) collect(n,depth+1);
        }
      }
      collect(root,0);
      return clean(text);
    }
    function actions(e) {
      if (inert(e) || sensitive(e)) return [];
      if (isField(e)) return ['fill'];
      if (e.matches('select:not([multiple])')) return ['select'];
      if (e.matches('a[href]') && !/^https?:$/.test(e.protocol)) return [];
      if (e.matches(clickable)) return ['click'];
      return [];
    }
    function identity(e) {
      const f = e.form;
      return [label(e),e.type,e.name,e.href,e.getAttribute('role'),e.getAttribute('formaction'),
        f?.action,f?.method,f?.target,f?.enctype,e.target,e.checked,e.value && !isField(e) ? e.value : '',
        e.formAction,e.formMethod,e.formTarget,e.formEnctype,e.formNoValidate,e.multiple,
        e.getAttribute('aria-checked'),e.getAttribute('aria-selected')];
    }
    // Only retain headers seen during this scroll, keyed by the actual table.
    const scrollHeaders=op==='collect' && !args.nextLabel ? new WeakMap() : null;
    // Group only text fragments that passed the same viewport and clipping
    // checks as a read. Never use innerText, form values or href as row data.
    function recordBuilder() {
      const row='tr,[role=row]';
      const container=row+',li,[role=listitem],article,[role=article],.card,.product,.item,[data-card]';
      const cell='td,th,[role=cell],[role=gridcell],[role=columnheader],[role=rowheader]';
      const groups=new Map(), headers=new Map();
      const columns=args.columns || [];
      const normalize=s=>s.trim().replace(/[:：]$/,'').trim().toLowerCase();
      function group(e) {
        const owner=e.closest(row) || e.closest(container) || document.body;
        if (!groups.has(owner)) groups.set(owner,{parts:[],cells:new Map(),links:[]});
        return groups.get(owner);
      }
      function text(e,value) {
        const g=group(e);
        if (g.parts.length>=128) return;
        g.parts.push(value);
        if (!g.heading && e.closest('h1,h2,h3,h4,h5,h6,[role=heading]')) g.heading=value;
        const c=e.closest(cell);
        if (c) g.cells.set(c,clean((g.cells.get(c)||'')+' '+value));
      }
      function finish() {
        const rows=[];
        for (const [owner,g] of groups) {
          if (!g.parts.length || (owner===document.body && groups.size>1)) continue;
          const fields=Object.create(null);
          function put(key,value) {
            if (!key || !value || key.length>64 || Object.keys(fields).length>=12) return;
            const name=columns.length ? columns.find(c=>normalize(c)===normalize(key)) : key;
            if (name && !Object.hasOwn(fields,name))
              fields[name]=clean(value).slice(0,128).replace(/[\ud800-\udbff]$/,'');
          }
          if (owner.matches(row) && g.cells.size) {
            const tableSelector='table,[role=table],[role=grid]';
            const table=owner.closest(tableSelector);
            const indexOf=(c,i)=>c.getAttribute('aria-colindex') ?? c.cellIndex ?? i;
            const byIndex=new Map();
            for (const [c,value] of g.cells) {
              byIndex.set(indexOf(c,byIndex.size),value);
            }
            if ([...g.cells.keys()].every(c=>c.matches('th,[role=columnheader]'))) {
              headers.set(table,byIndex);
              if (scrollHeaders && table) scrollHeaders.set(table,{byIndex,cells:[...g.cells.keys()]});
              continue;
            }
            const saved=scrollHeaders?.get(table);
            if (saved && !headers.has(table)) {
              if (saved.cells.some((c,i)=>c.closest(tableSelector)!==table || !exposed(c) ||
                  !c.matches('th,[role=columnheader]') || saved.byIndex.get(indexOf(c,i))!==plain(c))) changed();
              headers.set(table,saved.byIndex);
            }
            for (const [i,value] of byIndex) put(headers.get(table)?.get(i),value);
          } else {
            const parts=g.parts.flatMap(s=>s.split(/\s*[|;；·]\s*(?=[^:：]{1,64}[:：])/u));
            for (const [i,part] of parts.entries()) {
              const match=part.match(/^([^:：]{1,64})[:：]\s*(.*)$/u);
              if (match) put(match[1],match[2] || parts[i+1]);
              else if (columns.length) put(part,parts[i+1]);
            }
            if (g.heading && columns.length) {
              put('Title',g.heading);
              put('Name',g.heading);
            }
          }
          const record={text:clean(g.parts.join(' ')),fields};
          // A public text preview can end before the distinguishing column.
          // This internal identity is discarded when collect projects its rows.
          if (op==='collect') record.key=JSON.stringify([g.parts.join(' '),fields]);
          if (g.links.length) record.linkIds=g.links;
          rows.push(record);
        }
        return rows;
      }
      return {text,finish,link(e,id) {
        const links=group(e).links;
        if (links.length<8) links.push(id);
      }};
    }
    function scan() {
      scans++;
      const records=extracting ? recordBuilder() : null;
      const items=[], nodes=new Map(), started=performance.now();
      let visited=0, truncated=false, busy=false;
      const pageNumbers=[];
      const view={left:0,top:0,right:innerWidth,bottom:innerHeight};
      function add(kind,text,e,acts=[]) {
        if (!text && !acts.length) return;
        if (items.length >= (extracting ? 250 : limit)) { truncated=true; return; }
        const row={kind,text};
        if (acts.length) {
          row.id=String(items.length+1);
          row.actions=acts;
          const prior=e.matches(fields) ? e.value : undefined;
          const node={e,text,prior,form:e.form,group:e.closest('[role=search]'),signature:JSON.stringify(identity(e)),acts};
          nodes.set(row.id,node);
          if (records && e.matches('a[href]')) records.link(e,row.id);
          if (e.matches('select')) {
            row.selected=choice(e.selectedOptions[0]);
            node.choices=[];
            for (let i=0;i<Math.min(e.options.length,20);i++) {
              const o=e.options[i], text=choice(o);
              if (text) node.choices.push({o,text,value:o.value});
            }
            row.options=node.choices.map(c=>c.text);
          }
          if (e.matches('input[type=checkbox],input[type=radio]')) row.checked=e.checked;
        }
        items.push(row);
      }
      const range=document.createRange();
      function walk(e,clip,depth,skipText=false) {
        if (truncated) return;
        if (++visited>8000 || depth>80 || (visited%64===0 && performance.now()-started>80)) {
          truncated=true; return;
        }
        if (e.matches(blocked) || sensitive(e)) return;
        const css=getComputedStyle(e);
        if (css.display==='none' || css.visibility!=='visible' || css.contentVisibility==='hidden' ||
            +css.opacity===0 || css.webkitTextSecurity && css.webkitTextSecurity!=='none') return;
        const r=e.getBoundingClientRect(), visible=boxVisible(r,clip);
        if (visible) {
          if (op==='collect' && args.nextLabel) {
            if (e.matches('[aria-busy=true i],[role=progressbar]')) busy=true;
            if (e.matches('[aria-current=page i]')) {
              const n=clean(e.getAttribute('aria-label') || label(e));
              pageNumbers.push(/^[0-9]{1,6}$/.test(n)?Number(n):null);
            }
          }
          const acts=actions(e);
          const kind = e.matches('a[href],[role=link]')?'link':e.matches('select')?'select':
            e.matches(clickable)?'button':isField(e)?'field':e.matches('img')?'image':
            e.matches('tr,[role=row]')?'row':e.matches('h1,h2,h3,h4,h5,h6,[role=heading]')?'heading':null;
          if (kind) {
            add(kind,label(e),e,acts);
            if (kind!=='row' && kind!=='heading' && !(records && e.matches('a[href]'))) return;
            skipText=true;
          } else if (e!==document.body && e!==document.documentElement &&
              /auto|scroll/.test(css.overflowY) && e.scrollHeight>e.clientHeight)
            add('pane',clean(e.getAttribute('aria-label')),e,['scroll']);
        }
        if (e.matches(fields+',option')) return;
        if (e!==document.body && e!==document.documentElement &&
            (css.overflowX!=='visible' || css.overflowY!=='visible')) {
          if (!visible) return;
          clip={left:Math.max(clip.left,r.left),top:Math.max(clip.top,r.top),
                right:Math.min(clip.right,r.right),bottom:Math.min(clip.bottom,r.bottom)};
        }
        for (let n=e.firstChild;n && !truncated;n=n.nextSibling) {
          if (n.nodeType===1) walk(n,clip,depth+1,skipText);
          else if ((!skipText || records) && n.nodeType===3 && n.length && css.color!=='rgba(0, 0, 0, 0)') {
            range.selectNodeContents(n);
            if (boxVisible(range.getBoundingClientRect(),clip)) {
              const text=clean(n.data.slice(0,1024),records?1024:256);
              if (records && text) records.text(e,text);
              if (!skipText) add('text',text.length>256?clean(text):text);
            }
          }
        }
      }
      if (exposed(document.body)) walk(document.body,view,0);
      return {items,nodes,truncated,visited,records:records?.finish(),busy,
        pageNumber:pageNumbers.length===1?pageNumbers[0]:null};
    }
    function verify(e) {
      if (multi) sameDocument(); else current();
      if (!e?.isConnected || e.ownerDocument!==document || !exposed(e) || sensitive(e) || inert(e) ||
          href!==location.href || !e.checkVisibility({opacityProperty:true,visibilityProperty:true})) changed();
      const r=e.getBoundingClientRect();
      const x=(Math.max(0,r.left)+Math.min(innerWidth,r.right))/2;
      const y=(Math.max(0,r.top)+Math.min(innerHeight,r.bottom))/2;
      if (!e.contains(document.elementFromPoint(x,y))) changed();
    }
    const searchField=e=>e.matches('input') && (e.type==='search' || /^(search( box| field| keywords| term| query)?|find|搜索(框|关键词|内容)?|查找|请输入关键词)$/i.test(label(e)));
    function validateNode(node,action) {
      if (!node?.acts.includes(action)) unavailable();
      const {e}=node;
      verify(e);
      if (node.form!==e.form || JSON.stringify(identity(e))!==node.signature ||
          (node.prior!==undefined && e.value!==node.prior)) changed();
      return e;
    }
    function dispatch(before,args) {
      const {op,id}=args;
      let key=id;
      if (op==='search' && !key) {
        const candidates=Array.from(before.nodes).filter(([,n])=>n.acts.includes('fill') &&
          searchField(n.e));
        if (candidates.length!==1 || before.truncated) unavailable();
        key=candidates[0][0];
      }
      const node=before.nodes.get(key);
      const e=node?.e;
      if (op!=='scroll' || key) {
        validateNode(node,op==='search'?'fill':op);
      }
      if (op==='scroll') {
        dirty=true;
        (e || window).scrollBy({top:args.pixels,behavior:'instant'});
      } else if (op==='click') {
        if (!actions(e).includes('click')) changed();
        const link=e.matches('a[href]');
        if ((args.follow && !link) || (multi && e.closest('a[href]'))) unavailable();
        dirty=true;
        e.click();
        if (link) return {ok:true,origin:location.origin,linkDispatched:true,outcome:'dispatched'};
      } else if (op==='select') {
        const candidates=node.choices.filter(c=>c.text===args.text);
        if (candidates.length!==1 || e.options.length>5000) unavailable();
        const {o,text,value}=candidates[0];
        const valid=()=>o.closest('select')===e && o.value===value && choice(o)===text &&
          Array.from(e.options).filter(n=>clean(n.label)===text && choice(n)===text).length===1;
        if (!actions(e).includes('select') || !valid()) changed();
        dirty=true;
        e.selectedIndex=o.index;
        e.dispatchEvent(new Event('input',{bubbles:true}));
        verify(e);
        if (e.selectedOptions[0]!==o || !valid()) changed();
        e.dispatchEvent(new Event('change',{bubbles:true}));
      } else if (op==='fill' || op==='search') {
        const value=op==='fill'?args.text:args.query;
        const submit=op==='fill'?'live':args.submit||'button';
        if (args.expectedPrevious!==undefined ? e.value!==args.expectedPrevious : e.value && e.value!==value)
          fail('FIELD_NOT_EMPTY','Existing field text was not authorized for replacement.');
        const form=e.form;
        function submitter() {
          if (submit==='live') return null;
          const group=form || e.closest('[role=search]');
          if (!group || (!form && node.group!==group) || group.querySelector('input[type=password]') ||
              (form && (typeof form.action!=='string' || new URL(form.action,href).origin!==location.origin)) ||
              (!form && (submit!=='button' || group.querySelector('form')))) unavailable();
          const controls=Array.from(form ? form.elements : group.querySelectorAll('input,textarea,button'));
          const buttons=controls.filter(b=>b.matches('button,input[type=submit],input[type=button]'));
          const options=buttons.filter(b=>/^(search|find|submit search|搜索|查找|搜索一下|搜一下|开始搜索)$/i.test(label(b)));
          const b=options[0];
          if ((!b && (!searchField(e) || controls.some(n=>n!==e &&
                n.matches('input:not([type=hidden]),textarea,select,button')))) ||
              options.length>1 || (!b && submit==='button') || (submit==='enter' && buttons.length!==options.length) ||
              controls.some(n=>n!==e && (isField(n)||n.matches('input[type=password]')))) unavailable();
          if (b) {
            const seen=Array.from(before.nodes.values()).find(n=>n.e===b);
            if (!seen || seen.form!==form || b.form!==form || !seen.acts.includes('click') ||
                JSON.stringify(identity(b))!==seen.signature || b.type==='reset' ||
                (!form && seen.group!==group)) changed();
            verify(b);
            if (b.hasAttribute('formaction') && new URL(b.formAction,href).origin!==location.origin) unavailable();
          }
          return b;
        }
        const button=submitter();
        if (value!==e.value) {
          dirty=true;
          e.focus({preventScroll:true});
          verify(e);
          if (e.value!==node.prior || e.form!==form || JSON.stringify(identity(e))!==node.signature) changed();
          e.value=value;
          e.dispatchEvent(new InputEvent('input',{bubbles:true,inputType:'insertText',data:value}));
        }
        verify(e);
        if (e.value!==value || e.form!==form || JSON.stringify(identity(e))!==node.signature || submitter()!==button)
          changed();
        if (submit!=='live') {
          dirty=true;
          if (button) button.click();
          else HTMLFormElement.prototype.requestSubmit.call(form);
        }
      } else unavailable();
    }
    async function observe({waitMs,waitFor}) {
      // Only a read can repeat. A changed document gets no old handles.
      const deadline=Math.min(budget,performance.now()+(waitMs??(waitFor?1400:0)));
      const needle=waitFor?.toLowerCase();
      const pollMs=35;
      let nextWake=0;
      function waitForChange(left) {
        return new Promise(resolve=>{
          // Wake immediately on isolated changes. Coalesce a burst to at most
          // one mutation-driven scan per polling interval.
          const observer=new MutationObserver(records=>{
            // A counter or clock may replace one text node many times. Treat
            // short text as a wake-up hint only. A full visible scan decides
            // every match, including combined labels on the fallback timer.
            if (records.length===1) {
              const r=records[0];
              const text=r.type==='characterData' ? r.target :
                r.addedNodes.length===1 ? r.addedNodes[0] : null;
              if (text?.nodeType===3 && text.length<=1024 &&
                  !text.data.toLowerCase().includes(needle)) return;
            }
            observer.disconnect();
            clearTimeout(timer);
            const wake=()=>{
              nextWake=performance.now()+pollMs;
              resolve();
            };
            const delay=Math.min(nextWake,deadline)-performance.now();
            if (delay>0) setTimeout(wake,delay);
            else wake();
          });
          observer.observe(document,{subtree:true,childList:true,characterData:true,attributes:true});
          // Scrolling and CSS changes can reveal text without a DOM mutation.
          const timer=setTimeout(()=>{
            observer.disconnect();
            resolve();
          },Math.min(left,pollMs));
        });
      }
      let page, matched;
      do {
        if (multi) sameDocument(); else current();
        page=scan();
        matched=needle ? page.items.some(i=>i.text.toLowerCase().includes(needle)) : undefined;
        const left=deadline-performance.now();
        if (matched || left<=0) break;
        if (needle) await waitForChange(left);
        else await new Promise(resolve=>setTimeout(resolve,left));
      } while (true);
      if (multi) sameDocument(); else current();
      return {...page,matched};
    }
    function publish(page) {
      const key=token();
      session.last={key,nodes:page.nodes,href:location.href,root:document.documentElement,
        truncated:page.truncated,expires:performance.now()+120000};
      return {ok:true,origin:location.origin,snapshot:key,items:page.items,truncated:page.truncated,
              visited:page.visited,matched:page.matched,scrollY:window.scrollY,outcome:dirty?'dispatched':'verified'};
    }

    const invalid=()=>fail('INVALID_ARGUMENT','Check the operation arguments.');
    const term=(s,max)=>typeof s==='string' && s.trim() && [...s].length<=max &&
      !/[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]/u.test(s);
    function resolveLinks() {
      const {ids}=args;
      if (!Array.isArray(ids) || !ids.length || ids.length>8 || new Set(ids).size!==ids.length) invalid();
      const urls=ids.map(key=>{
        const e=validateNode(before.nodes.get(key),'click');
        if (!e.matches('a[href]') || e.hasAttribute('download') || e.href.length>8192) unavailable();
        const url=new URL(e.href);
        if (!/^https?:$/.test(url.protocol) || url.origin!==location.origin || url.username || url.password)
          unavailable();
        return url.href;
      });
      if (new Set(urls).size!==urls.length) unavailable();
      return {ok:true,urls};
    }

    // Validate every step before dispatching any event. Controls introduced by
    // earlier steps can only be resolved against their new, visible page.
    function validStep(step) {
      if (!step || typeof step!=='object') return false;
      const {op,label,query,submit,text,expectedPrevious,pixels,waitFor,waitMs}=step;
      const allowed=['op','label','waitFor','waitMs'];
      if (op==='search') allowed.push('query','submit','expectedPrevious');
      else if (op==='fill') allowed.push('text','expectedPrevious');
      else if (op==='select') allowed.push('text');
      else if (op==='scroll') allowed.push('pixels');
      else if (op!=='click') return false;
      return Object.keys(step).every(k=>allowed.includes(k)) &&
        ((label===undefined && (op==='search' || op==='scroll')) || term(label,256)) &&
        (op!=='search' || term(query,256)) && (submit===undefined || ['button','enter','live'].includes(submit)) &&
        (op!=='fill' && op!=='select' || term(text,512)) &&
        (expectedPrevious===undefined || term(expectedPrevious,512)) &&
        (op!=='scroll' || Number.isInteger(pixels) && pixels!==0 && Math.abs(pixels)<=5000) &&
        (waitFor===undefined || term(waitFor,256)) &&
        (waitMs===undefined || Number.isInteger(waitMs) && waitMs>=0 && waitMs<=5000);
    }
    function runStep(page,step) {
      sameDocument();
      const {op,label}=step;
      if (op==='scroll' && !label) return dispatch(page,step);
      const action=op==='search'?'fill':op;
      function unique(view) {
        const matches=Array.from(view.nodes).filter(([,n])=>n.acts.includes(action) &&
          (label ? n.text===label : searchField(n.e)));
        if (view.truncated || matches.length!==1) unavailable();
        return matches[0];
      }
      const [id,node]=unique(page);
      // Recheck uniqueness at dispatch. Even between two steps a microtask
      // may insert a duplicate while leaving the original control unchanged.
      if (unique(scan())[1].e!==node.e) changed();
      dispatch(page,{...step,id});
    }
    const stopCode=error=>typeof error.code==='string'?error.code:'DOM_UNAVAILABLE';
    async function batch() {
      const {steps}=args;
      if (!Array.isArray(steps) || !steps.length || steps.length>5 || !steps.every(validStep)) invalid();
      let page=before, completed=0;
      try {
        for (const step of steps) {
          runStep(page,step);
          page=await observe(step);
          if (page.matched===false) return {...publish(page),completed,partial:true,stopReason:'WAIT_TIMEOUT'};
          completed++;
        }
        return {...publish(page),completed,partial:false,stopReason:'COMPLETED'};
      } catch (error) {
        if (!dirty && completed===0) throw error;
        return {ok:true,completed,partial:true,stopReason:stopCode(error),outcome:'dispatched'};
      }
    }
    async function collect() {
      const {maxPages,nextLabel,waitFor,waitMs}=args;
      if (!Number.isInteger(maxPages) || maxPages<1 || maxPages>10 ||
          nextLabel!==undefined && !term(nextLabel,256)) invalid();
      let pages=0, truncated=false, previousNumber=null;
      const pending=view=>view.busy || view.records.some(r=>
        /^(?:loading|please wait|加载中|正在加载|请稍候|载入中)[. …。0-9%]*$/i.test(r.text));
      const records=[], seen=new Set();
      const finish=stopReason=>({ok:true,origin:expected.origin,records,pages,stopReason,truncated,
        partial:truncated || !['MAX_PAGES','LIMIT','END'].includes(stopReason),outcome:dirty?'dispatched':'verified'});
      try {
        let page=scan();
        while (true) {
          sameDocument();
          if (nextLabel && pending(page)) return finish('NO_PROGRESS');
          truncated ||= page.truncated;
          const count=records.length;
          for (const {text,fields,key} of page.records) {
            if (seen.has(key)) continue;
            if (records.length===limit) { truncated=true; break; }
            seen.add(key);
            records.push({text,fields});
          }
          pages++;
          if (records.length===limit) return finish('LIMIT');
          if (count===records.length) return finish('NO_PROGRESS');
          if (pages>=maxPages) return finish('MAX_PAGES');
          if (!nextLabel && scrollY+innerHeight>=(document.scrollingElement || document.body).scrollHeight)
            return finish('END');
          // New text alone can be a replacement spinner. Require an independent
          // visible page counter before pressing the same button a second time.
          if (nextLabel && pages>1 && (previousNumber===null || page.pageNumber!==previousNumber+1))
            return finish('UNCONFIRMED_PAGE');
          previousNumber=page.pageNumber;
          // A marker already on screen cannot confirm a new button transition.
          if (nextLabel && waitFor && page.items.some(i=>i.text.toLowerCase().includes(waitFor.toLowerCase())))
            return finish('NO_PROGRESS');
          const previous=page.records;
          runStep(pages===1?before:page,nextLabel ? {op:'click',label:nextLabel} :
            {op:'scroll',pixels:Math.max(1,Math.floor(innerHeight*0.8))});
          page=await observe({waitFor,waitMs:waitMs??(waitFor?1400:100)});
          if (page.matched===false) return finish('WAIT_TIMEOUT');
          // A pending request can append a loading row and leave Next enabled.
          // Require replacement, not only additions, before another button click.
          if (nextLabel) {
            const now=new Set(page.records.map(r=>r.key));
            if (previous.every(r=>now.has(r.key))) return finish('NO_PROGRESS');
          }
        }
      } catch (error) {
        return finish(stopCode(error));
      }
    }

    if (extracting && args.columns!==undefined && (!Array.isArray(args.columns) ||
        !args.columns.length || args.columns.length>12 || !args.columns.every(c=>term(c,64)))) invalid();

    if (op!=='read' && op!=='extract') {
      if (!before || before.key!==snapshot || before.expires<performance.now() || before.href!==href ||
          before.root!==document.documentElement)
        fail('STALE_SNAPSHOT','Read the selected page again.');
      if (op==='check') return {ok:true};
      if (op==='resolveLinks') return resolveLinks();
      if (op==='batch') return result(await batch());
      if (op==='collect') return result(await collect());
      const link=dispatch(before,args);
      if (link) return result(link);
    }
    const page=await observe(args);
    if (!extracting) return result(publish(page));
    return result({...publish(page),records:page.records.slice(0,limit),truncated:page.truncated || page.records.length>limit});
  } catch (error) {
    return {ok:false,code:error.code && typeof error.code==='string'?error.code:'DOM_UNAVAILABLE',
      message:dirty?'Action may have reached the page. Read again without repeating it.':
        (typeof error.code==='string'?error.message:'The page could not be inspected.'),
      outcome:dirty?'unknown':'failed'};
  }
}
