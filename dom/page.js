// Evaluated in a named, isolated world of the selected main frame. This is a
// fixed function. Callers supply validated data only, never script or selectors.
async function deskOar(args) {
  const {op, snapshot, id, waitFor, limit = 100} = args;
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
      globalThis.__deskOar = {};
      for (const event of ['visibilitychange','pagehide','popstate','hashchange'])
        addEventListener(event, () => { delete globalThis.__deskOar.last; }, true);
    }
    const session = globalThis.__deskOar;
    const before = session.last;
    delete session.last;
    const href = location.href;
    const clean = value => String(value || '').replace(/[\p{Cc}\p{Cf}]/gu,' ')
      .replace(/(?:[a-z]+:\/\/|www\.)\S+|\S*\?\S+|\S*(?:\.|:|localhost)\S*#\S+/gi,'[url]').replace(/\s+/gu,' ').trim()
      .slice(0,256).replace(/[\ud800-\udbff]$/,'');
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
    function scan() {
      const items=[], nodes=new Map(), started=performance.now();
      let visited=0, truncated=false;
      const view={left:0,top:0,right:innerWidth,bottom:innerHeight};
      function add(kind,text,e,acts=[]) {
        if (!text && !acts.length) return;
        if (items.length >= limit) { truncated=true; return; }
        const row={kind,text};
        if (acts.length) {
          row.id=String(items.length+1);
          row.actions=acts;
          const prior=e.matches(fields) ? e.value : undefined;
          const node={e,prior,form:e.form,group:e.closest('[role=search]'),signature:JSON.stringify(identity(e)),acts};
          nodes.set(row.id,node);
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
          const acts=actions(e);
          const kind = e.matches('a[href],[role=link]')?'link':e.matches('select')?'select':
            e.matches(clickable)?'button':isField(e)?'field':e.matches('img')?'image':
            e.matches('tr,[role=row]')?'row':e.matches('h1,h2,h3,h4,h5,h6,[role=heading]')?'heading':null;
          if (kind) {
            add(kind,label(e),e,acts);
            if (kind!=='row' && kind!=='heading') return;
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
          else if (!skipText && n.nodeType===3 && n.length && css.color!=='rgba(0, 0, 0, 0)') {
            range.selectNodeContents(n);
            if (boxVisible(range.getBoundingClientRect(),clip)) add('text',clean(n.data.slice(0,1024)));
          }
        }
      }
      if (exposed(document.body)) walk(document.body,view,0);
      return {items,nodes,truncated,visited};
    }
    function verify(e) {
      current();
      if (!e?.isConnected || e.ownerDocument!==document || !exposed(e) || sensitive(e) || inert(e) ||
          href!==location.href || !e.checkVisibility({opacityProperty:true,visibilityProperty:true})) changed();
      const r=e.getBoundingClientRect();
      const x=(Math.max(0,r.left)+Math.min(innerWidth,r.right))/2;
      const y=(Math.max(0,r.top)+Math.min(innerHeight,r.bottom))/2;
      if (!e.contains(document.elementFromPoint(x,y))) changed();
    }
    const searchField=e=>e.matches('input') && (e.type==='search' || /^(search( box| field| keywords| term| query)?|find|搜索(框|关键词|内容)?|查找|请输入关键词)$/i.test(label(e)));
    if (op!=='read') {
      if (!before || before.key!==snapshot || before.expires<performance.now() || before.href!==href ||
          before.root!==document.documentElement)
        fail('STALE_SNAPSHOT','Read the selected page again.');
      if (op==='check') return {ok:true};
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
        if (!node || !node.acts.includes(op==='search'?'fill':op)) unavailable();
        verify(e);
        if (node.form!==e.form || JSON.stringify(identity(e))!==node.signature ||
            (node.prior!==undefined && e.value!==node.prior)) changed();
      }
      if (op==='scroll') {
        dirty=true;
        (e || window).scrollBy({top:args.pixels,behavior:'instant'});
      } else if (op==='click') {
        if (!actions(e).includes('click')) changed();
        dirty=true;
        const link=e.matches('a[href]');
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
    // Only a read can repeat. A changed document gets no old handles.
    const deadline=performance.now()+(args.waitMs??(waitFor?1400:0));
    let page, matched;
    do {
      current();
      page=scan();
      matched=waitFor ? page.items.some(i=>i.text.toLowerCase().includes(waitFor.toLowerCase())) : undefined;
      const left=deadline-performance.now();
      if (matched || left<=0) break;
      await new Promise(resolve=>setTimeout(resolve,Math.min(left,waitFor?35:left)));
    } while (true);
    current();
    const key=token();
    session.last={key,nodes:page.nodes,href:location.href,root:document.documentElement,
      truncated:page.truncated,expires:performance.now()+120000};
    return {ok:true,origin:location.origin,snapshot:key,items:page.items,truncated:page.truncated,
            visited:page.visited,matched,scrollY:window.scrollY,outcome:dirty?'dispatched':'verified'};
  } catch (error) {
    return {ok:false,code:error.code && typeof error.code==='string'?error.code:'DOM_UNAVAILABLE',
      message:dirty?'Action may have reached the page. Read again without repeating it.':
        (typeof error.code==='string'?error.message:'The page could not be inspected.'),
      outcome:dirty?'unknown':'failed'};
  }
}
