// Coflow's bridge: requests come from Coflow on this PC through its native host (Coflow.exe) and nothing else.
// Each request is {id, op, tab?, ...}; each answer is {id, ok, result} or {id, ok:false, error}.
const HOST = 'com.coflow.bridge';
let port = null;

function connect() {
  if (port) return;
  try { port = chrome.runtime.connectNative(HOST); } catch (e) { port = null; return; }
  port.onMessage.addListener(m => handle(m).then(
    result => send({ id: m.id, ok: true, result }),
    e => send({ id: m.id, ok: false, error: String(e && e.message || e) })));
  port.onDisconnect.addListener(() => { void chrome.runtime.lastError; port = null; });
  send({ hello: 'coflow', version: chrome.runtime.getManifest().version });
}
function send(o) { try { port && port.postMessage(o); } catch (e) { } }

// Coflow may start after the browser: try again every minute. An open port keeps the worker alive.
chrome.alarms.create('coflow', { periodInMinutes: 1 });
chrome.alarms.onAlarm.addListener(connect);
chrome.runtime.onStartup.addListener(connect);
chrome.runtime.onInstalled.addListener(connect);
connect();

// ---- the debugger, only for what a page script cannot do; detached when Coflow is done ----
const attached = new Set(), logs = new Map(), nets = new Map();
async function attach(tab) {
  if (attached.has(tab)) return;
  await chrome.debugger.attach({ tabId: tab }, '1.3');
  attached.add(tab);
  // A page behind the owner's window has no focus, and keys go to the focused page: it gets focus of its own, the
  // owner's windows keep theirs.
  try { await chrome.debugger.sendCommand({ tabId: tab }, 'Emulation.setFocusEmulationEnabled', { enabled: true }); } catch (e) { }
}
async function cdp(tab, method, params) { await attach(tab); return chrome.debugger.sendCommand({ tabId: tab }, method, params || {}); }
chrome.debugger.onDetach.addListener(s => { attached.delete(s.tabId); });
chrome.debugger.onEvent.addListener((s, method, p) => {
  const keep = (map, item) => { const a = map.get(s.tabId) || []; a.push(item); if (a.length > 200) a.shift(); map.set(s.tabId, a); };
  if (method === 'Runtime.consoleAPICalled') keep(logs, { level: p.type, text: (p.args || []).map(a => a.value !== undefined ? String(a.value) : (a.description || a.type)).join(' ').slice(0, 300) });
  else if (method === 'Runtime.exceptionThrown') keep(logs, { level: 'error', text: ((p.exceptionDetails.exception && p.exceptionDetails.exception.description) || p.exceptionDetails.text || '').slice(0, 300) });
  else if (method === 'Log.entryAdded') keep(logs, { level: p.entry.level, text: (p.entry.text || '').slice(0, 300) + (p.entry.url ? ' ' + p.entry.url.slice(0, 120) : '') });
  // A request is kept when it starts, so one that fails still has its address; its answer or failure fills it in.
  else if (method === 'Network.requestWillBeSent') keep(nets, { id: p.requestId, method: p.request.method, url: p.request.url.slice(0, 200), type: p.type, status: null });
  else if (method === 'Network.responseReceived' || method === 'Network.loadingFailed') {
    const r = (nets.get(s.tabId) || []).find(x => x.id === p.requestId);
    if (r) { if (p.response) { r.status = p.response.status; r.mime = p.response.mimeType; } else { r.status = 0; r.error = p.errorText; } }
  }
});

// ---- running code in the page: a script where the browser allows it, else the debugger (file pages, strict sites) ----
async function inPage(tab, fn, args) {
  try {
    const [r] = await chrome.scripting.executeScript({ target: { tabId: tab, allFrames: false }, func: fn, args: args || [] });
    if (r && r.result !== undefined) return r.result;
    if (r && r.error) throw new Error(r.error);
    return r ? r.result : null;
  } catch (e) {
    const expr = '(' + fn.toString() + ')(...' + JSON.stringify(args || []) + ')';
    const r = await cdp(tab, 'Runtime.evaluate', { expression: expr, returnByValue: true, awaitPromise: true });
    if (r.exceptionDetails) throw new Error((r.exceptionDetails.exception && r.exceptionDetails.exception.description) || r.exceptionDetails.text);
    return r.result.value;
  }
}

// What the page has: its controls, each with a ref that stays the same between reads, and its text, past the screen too.
function readPage(max) {
  const seen = new Set(), lines = [];
  let n = +(document.documentElement.dataset.coflowNext || 1);
  const pick = 'a[href],button,input,select,textarea,summary,[role=button],[role=link],[role=checkbox],[role=radio],[role=switch],[role=tab],[role=menuitem],[role=option],[role=combobox],[role=textbox],[role=slider],[contenteditable=""],[contenteditable=true],[onclick],[draggable=true],[tabindex]:not([tabindex="-1"])';
  const shown = el => { const s = getComputedStyle(el); if (s.display === 'none' || s.visibility === 'hidden' || +s.opacity === 0) return false; const r = el.getBoundingClientRect(); return r.width > 1 && r.height > 1; };
  const nameOf = el => {
    const t = (s) => (s || '').replace(/\s+/g, ' ').trim();
    if (el.getAttribute('aria-label')) return t(el.getAttribute('aria-label'));
    const by = el.getAttribute('aria-labelledby'); if (by) { const x = by.split(' ').map(i => document.getElementById(i)).filter(Boolean).map(e => e.innerText).join(' '); if (t(x)) return t(x); }
    // A label holds its control too: its own words only, without a list's options or a field's value.
    if (el.labels && el.labels.length) return t([...el.labels].map(l => { const c = l.cloneNode(true); c.querySelectorAll('select,input,textarea,button').forEach(x => x.remove()); return c.textContent; }).join(' '));
    if (el.tagName === 'INPUT' && /^(submit|button|reset)$/i.test(el.type)) return t(el.value);
    return t(el.innerText || el.placeholder || el.title || el.alt || (el.querySelector('img[alt]') || {}).alt || el.getAttribute('name') || '').slice(0, 80);
  };
  const roleOf = el => el.getAttribute('role') || ({ A: 'link', BUTTON: 'button', SELECT: 'list', TEXTAREA: 'textbox', SUMMARY: 'button' })[el.tagName]
    || (el.tagName === 'INPUT' ? ({ checkbox: 'checkbox', radio: 'radio', submit: 'button', button: 'button', reset: 'button', file: 'file', range: 'slider' })[el.type] || 'textbox' : el.isContentEditable ? 'textbox' : 'clickable');
  const walk = (root) => {
    for (const el of root.querySelectorAll(pick)) {
      if (seen.has(el) || !shown(el) || el.closest('[aria-hidden=true]')) continue;
      seen.add(el);
      if (!el.dataset.coflowRef) el.dataset.coflowRef = 'e' + (n++);
      const role = roleOf(el); let line = el.dataset.coflowRef + ' ' + role + ' "' + nameOf(el) + '"';
      if (el.tagName === 'INPUT' && el.type === 'password') line += ' (password)';
      else if (el.tagName === 'SELECT') line += ' = "' + (el.selectedOptions[0] ? el.selectedOptions[0].text.trim() : '') + '" options: ' + [...el.options].slice(0, 12).map(o => o.text.trim()).join(' | ');
      else if (/^(INPUT|TEXTAREA)$/.test(el.tagName) && !/^(checkbox|radio|submit|button|reset|file)$/i.test(el.type)) line += ' = "' + String(el.value).slice(0, 60) + '"';
      if (el.checked !== undefined && /checkbox|radio/.test(role)) line += el.checked ? ' (checked)' : ' (not checked)';
      if (el.getAttribute('aria-checked')) line += ' (' + (el.getAttribute('aria-checked') === 'true' ? 'checked' : 'not checked') + ')';
      if (el.getAttribute('aria-expanded')) line += el.getAttribute('aria-expanded') === 'true' ? ' (open)' : ' (closed)';
      if (el.disabled || el.getAttribute('aria-disabled') === 'true') line += ' (disabled)';
      const r = el.getBoundingClientRect(); if (r.bottom < 0 || r.top > innerHeight) line += ' (off screen)';
      lines.push(line);
      if (lines.length >= 400) break;
    }
    for (const el of root.querySelectorAll('*')) if (el.shadowRoot) walk(el.shadowRoot);
  };
  walk(document);
  for (const f of document.querySelectorAll('iframe')) { try { if (f.contentDocument) walk(f.contentDocument); } catch (e) { } }
  document.documentElement.dataset.coflowNext = n;
  const text = (document.body ? document.body.innerText : '').replace(/\n{3,}/g, '\n\n').slice(0, max || 15000);
  return { url: location.href, title: document.title, scrolled: Math.round(scrollY) + ' of ' + Math.max(0, document.documentElement.scrollHeight - innerHeight), controls: lines, text };
}

function doInPage(op, ref, value) {
    const find = (ref) => {
    const q = '[data-coflow-ref="' + ref + '"]';
    let el = document.querySelector(q);
    const deep = (root) => { for (const e of root.querySelectorAll('*')) { if (e.shadowRoot) { const x = e.shadowRoot.querySelector(q) || deep(e.shadowRoot); if (x) return x; } } return null; };
    if (!el) el = deep(document);
    if (!el) for (const f of document.querySelectorAll('iframe')) { try { el = f.contentDocument && f.contentDocument.querySelector(q); if (el) break; } catch (e) { } }
    // Not a ref but words: the smallest element that shows them, as a drop place without a name of its own.
    if (!el && !/^e\d+$/.test(ref)) {
      const want = ref.trim().toLowerCase(); let best = null, size = Infinity;
      for (const e of document.body.querySelectorAll('*')) {
        const txt = (e.innerText || '').trim().toLowerCase();
        if (txt !== want && !(txt.includes(want) && txt.length < want.length + 40)) continue;
        const r = e.getBoundingClientRect(), area = r.width * r.height;
        if (area > 0 && area < size) { best = e; size = area; }
      }
      el = best;
    }
    return el;
  };

  const el = find(ref);
  if (!el) return { error: 'no control ' + ref + ' on the page now: read the page again' };
  el.scrollIntoView({ block: 'center', inline: 'center' });
  const fire = (type, Ctor) => el.dispatchEvent(new (Ctor || Event)(type, { bubbles: true, cancelable: true, composed: true, view: window }));
  if (op === 'click') {
    const r = el.getBoundingClientRect(), opt = { bubbles: true, cancelable: true, composed: true, view: window, clientX: r.x + r.width / 2, clientY: r.y + r.height / 2 };
    for (const t of ['pointerdown', 'mousedown']) el.dispatchEvent(new (t.startsWith('pointer') ? PointerEvent : MouseEvent)(t, opt));
    el.focus && el.focus();
    for (const t of ['pointerup', 'mouseup']) el.dispatchEvent(new (t.startsWith('pointer') ? PointerEvent : MouseEvent)(t, opt));
    el.click();
    const label = el.getAttribute('aria-label') || (el.labels && el.labels.length ? el.labels[0].textContent : '') || el.innerText || el.value || el.tagName;
    return { did: 'clicked ' + String(label).replace(/\s+/g, ' ').trim().slice(0, 60) + (el.checked !== undefined && /checkbox|radio/i.test(el.type) ? (el.checked ? ', now checked' : ', now not checked') : '') };
  }
  if (op === 'fill') {
    el.focus();
    if (el.isContentEditable) { document.execCommand('selectAll', false); document.execCommand('insertText', false, value); }
    else {
      const proto = el.tagName === 'TEXTAREA' ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
      Object.getOwnPropertyDescriptor(proto, 'value').set.call(el, value);
      fire('input', InputEvent); fire('change');
    }
    return { did: 'filled with ' + String(el.value !== undefined ? el.value : el.innerText).slice(0, 60) };
  }
  if (op === 'choose') {
    const want = String(value).trim().toLowerCase();
    if (el.tagName === 'SELECT') {
      const o = [...el.options].find(o => o.text.trim().toLowerCase() === want || o.value.toLowerCase() === want) || [...el.options].find(o => o.text.trim().toLowerCase().includes(want));
      if (!o) return { error: 'no option "' + value + '": the options are ' + [...el.options].map(o => o.text.trim()).join(' | ') };
      el.value = o.value; fire('input'); fire('change');
      return { did: 'chose ' + o.text.trim() };
    }
    return { error: 'not a list: click it with page click, then click the option' };
  }
  if (op === 'box') { const r = el.getBoundingClientRect(); return { x: r.x + r.width / 2, y: r.y + r.height / 2, html5: el.getAttribute('draggable') === 'true' }; }
  // A drag the page handles with drag events (draggable): the same events a person's drag fires, with one DataTransfer.
  if (op === 'html5drag') {
    const to = find(value);
    if (!to) return { error: 'no place "' + value + '" on the page now' };
    const dt = new DataTransfer(), at = (e) => { const r = e.getBoundingClientRect(); return { clientX: r.x + r.width / 2, clientY: r.y + r.height / 2 }; };
    const ev = (target, type, where) => target.dispatchEvent(new DragEvent(type, Object.assign({ bubbles: true, cancelable: true, composed: true, dataTransfer: dt }, where)));
    ev(el, 'dragstart', at(el)); ev(to, 'dragenter', at(to)); ev(to, 'dragover', at(to));
    const taken = !ev(to, 'drop', at(to)); ev(el, 'dragend', at(to));
    return { did: 'dragged onto ' + (to.innerText || to.tagName).trim().slice(0, 40) + (taken ? '' : ', but the place did not take it') + ' [' + to.tagName + ' ' + dt.types.join(',') + ']' };
  }
  return { error: 'unknown ' + op };
}

const KEYS = { enter: ['Enter', 13], return: ['Enter', 13], tab: ['Tab', 9], escape: ['Escape', 27], esc: ['Escape', 27], space: [' ', 32], backspace: ['Backspace', 8], delete: ['Delete', 46], up: ['ArrowUp', 38], down: ['ArrowDown', 40], left: ['ArrowLeft', 37], right: ['ArrowRight', 39], home: ['Home', 36], end: ['End', 35], pageup: ['PageUp', 33], pagedown: ['PageDown', 34] };
async function press(tab, combo) {
  const parts = combo.toLowerCase().split('+'), key = parts.pop();
  const mods = (parts.includes('alt') ? 1 : 0) | (parts.includes('ctrl') || parts.includes('control') ? 2 : 0) | (parts.includes('win') || parts.includes('meta') || parts.includes('cmd') ? 4 : 0) | (parts.includes('shift') ? 8 : 0);
  let [k, code] = KEYS[key] || [key.length === 1 ? key : key, key.length === 1 ? key.toUpperCase().charCodeAt(0) : 0];
  if (/^f\d+$/.test(key)) { k = key.toUpperCase(); code = 111 + +key.slice(1); }
  const base = { modifiers: mods, key: k, windowsVirtualKeyCode: code, code: key.length === 1 ? (/[a-z]/.test(key) ? 'Key' + key.toUpperCase() : /\d/.test(key) ? 'Digit' + key : '') : k };
  await cdp(tab, 'Input.dispatchKeyEvent', Object.assign({ type: mods & ~8 ? 'rawKeyDown' : 'keyDown', text: mods & ~8 || key.length > 1 ? undefined : (mods & 8 ? k.toUpperCase() : k) }, base));
  await cdp(tab, 'Input.dispatchKeyEvent', Object.assign({ type: 'keyUp' }, base));
}

async function handle(m) {
  const tab = m.tab;
  switch (m.op) {
    case 'windows': {
      const ws = await chrome.windows.getAll({ populate: true, windowTypes: ['normal', 'popup', 'app'] });
      return ws.map(w => ({ id: w.id, focused: w.focused, state: w.state, tabs: w.tabs.map(t => ({ id: t.id, title: t.title, url: t.url, active: t.active })) }));
    }
    case 'read': return inPage(tab, readPage, [m.max || 15000]);
    case 'click': case 'fill': case 'choose': {
      const r = await inPage(tab, doInPage, [m.op, m.ref, m.value == null ? '' : String(m.value)]);
      if (r && r.error) throw new Error(r.error);
      return r.did;
    }
    case 'js': {
      const r = await cdp(tab, 'Runtime.evaluate', { expression: m.code, returnByValue: true, awaitPromise: true, userGesture: true });
      if (r.exceptionDetails) throw new Error((r.exceptionDetails.exception && r.exceptionDetails.exception.description || r.exceptionDetails.text || 'error').slice(0, 500));
      const v = r.result.value !== undefined ? r.result.value : r.result.description;
      return typeof v === 'string' ? v.slice(0, 6000) : JSON.stringify(v === undefined ? null : v).slice(0, 6000);
    }
    case 'key': await press(tab, m.keys); return 'pressed ' + m.keys;
    case 'drag': {
      const a = await inPage(tab, doInPage, ['box', m.ref, '']);
      if (a.error) throw new Error(a.error);
      if (a.html5) { const r = await inPage(tab, doInPage, ['html5drag', m.ref, m.to]); if (r.error) throw new Error(r.error); return r.did; }
      const b = await inPage(tab, doInPage, ['box', m.to, '']);
      if (b.error) throw new Error(b.error);
      const mouse = (type, p, buttons) => cdp(tab, 'Input.dispatchMouseEvent', { type, x: p.x, y: p.y, button: 'left', buttons, clickCount: 1 });
      await mouse('mouseMoved', a, 0); await mouse('mousePressed', a, 1);
      for (let i = 1; i <= 10; i++) await mouse('mouseMoved', { x: a.x + (b.x - a.x) * i / 10, y: a.y + (b.y - a.y) * i / 10 }, 1);
      await mouse('mouseReleased', b, 0);
      return 'dragged ' + m.ref + ' to ' + m.to;
    }
    case 'upload': {
      const doc = await cdp(tab, 'DOM.getDocument', { depth: -1, pierce: true });
      const q = await cdp(tab, 'DOM.querySelector', { nodeId: doc.root.nodeId, selector: '[data-coflow-ref="' + m.ref + '"]' });
      if (!q.nodeId) throw new Error('no file field ' + m.ref + ' on the page now');
      await cdp(tab, 'DOM.setFileInputFiles', { nodeId: q.nodeId, files: m.files });
      return 'chose ' + m.files.length + ' file(s) in ' + m.ref;
    }
    case 'console': {
      if (!logs.has(tab)) { logs.set(tab, []); await cdp(tab, 'Runtime.enable'); await cdp(tab, 'Log.enable'); await new Promise(r => setTimeout(r, 300)); }
      return logs.get(tab).slice(-60);
    }
    case 'network': {
      const fresh = !nets.has(tab);
      if (fresh) { nets.set(tab, []); await cdp(tab, 'Network.enable'); }
      return { started: fresh, requests: nets.get(tab).slice(-60) };
    }
    case 'wait': {
      const until = Date.now() + Math.min(m.ms || 5000, 20000);
      while (Date.now() < until) {
        const has = await inPage(tab, (t) => document.body && document.body.innerText.toLowerCase().includes(t), [String(m.text).toLowerCase()]);
        if (has) return 'shows "' + m.text + '"';
        await new Promise(r => setTimeout(r, 250));
      }
      throw new Error('"' + m.text + '" did not show');
    }
    case 'zoom': await chrome.tabs.setZoom(tab, m.percent / 100); return 'zoom ' + Math.round(await chrome.tabs.getZoom(tab) * 100) + '%';
    case 'newtab': { const t = await chrome.tabs.create({ windowId: m.window, url: m.url, active: true }); return { id: t.id }; }
    case 'closetab': await chrome.tabs.remove(tab); return 'closed';
    case 'activate': await chrome.tabs.update(tab, { active: true }); return 'switched';
    case 'shot': { const r = await cdp(tab, 'Page.captureScreenshot', { format: 'jpeg', quality: 70 }); return r.data; }
    case 'release': {
      for (const t of [...attached]) { try { await chrome.debugger.detach({ tabId: t }); } catch (e) { } }
      attached.clear(); logs.clear(); nets.clear(); return 'released';
    }
    default: throw new Error('unknown op ' + m.op);
  }
}
