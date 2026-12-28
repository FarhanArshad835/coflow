// Coflow's bridge: requests come from Coflow on this PC through its native host (Coflow.exe) and nothing else.
// Each request is {id, op, tab?, ...}; each answer is {id, ok, result} or {id, ok:false, error}.
const HOST = 'com.coflow.bridge';
let port = null;

// When the link drops (its relay was stopped, Coflow was updated), it comes back within seconds instead of at the next
// minute: after 1, 3, 10 and 30 s, then each minute. A link that stays up for 30 s starts the count again.
let retries = 0, retryTimer = null;
function connect() {
  if (port) return;
  clearTimeout(retryTimer); retryTimer = null;
  let p;
  try { p = chrome.runtime.connectNative(HOST); } catch (e) { port = null; return; }
  port = p;
  p.onMessage.addListener(m => handle(m).then(
    result => send({ id: m.id, ok: true, result }),
    e => send({ id: m.id, ok: false, error: String(e && e.message || e) })));
  p.onDisconnect.addListener(() => {
    void chrome.runtime.lastError;
    if (port === p) port = null;
    const wait = [1, 3, 10, 30][retries++];
    if (wait && !retryTimer) retryTimer = setTimeout(connect, wait * 1000);
  });
  setTimeout(() => { if (port === p) retries = 0; }, 30000);
  send({ hello: 'coflow', version: chrome.runtime.getManifest().version });
}
function send(o) { try { port && port.postMessage(o); } catch (e) { } }

// Coflow may start after the browser: try again every minute. An open port keeps the worker alive.
chrome.alarms.create('coflow', { periodInMinutes: 1 });
chrome.alarms.onAlarm.addListener(connect);
chrome.runtime.onStartup.addListener(connect);
chrome.runtime.onInstalled.addListener(connect);
connect();

// Coflow updates these files in place. Chrome keeps running the old copy until the extension reloads, so it reloads
// itself when the manifest on disk names another version.
async function diskVersion() {
  try { return (await (await fetch(chrome.runtime.getURL('manifest.json'), { cache: 'no-store' })).json()).version || null; }
  catch (e) { return 'unread: ' + String(e && e.message || e).slice(0, 80); }
}
let lastFresh = null;
async function fresh() {
  const disk = await diskVersion();
  lastFresh = new Date().toISOString().slice(11, 19) + ' saw ' + disk;
  if (disk && !disk.startsWith('unread') && disk !== chrome.runtime.getManifest().version) chrome.runtime.reload();
}
chrome.alarms.onAlarm.addListener(fresh);
fresh();

// ---- the debugger, only for what a page script cannot do; detached when Coflow is done ----
const attached = new Set(), logs = new Map(), nets = new Map();
// A frame from another site runs in a process of its own: the debugger reaches it through a child session.
const sessions = new Map(); // tab -> Map(sessionId -> { url, type, targetId })
async function attach(tab) {
  if (attached.has(tab)) return;
  await chrome.debugger.attach({ tabId: tab }, '1.3');
  attached.add(tab);
  sessions.set(tab, new Map());
  try { await chrome.debugger.sendCommand({ tabId: tab }, 'Target.setAutoAttach', { autoAttach: true, waitForDebuggerOnStart: false, flatten: true }); } catch (e) { }
  // A page behind the owner's window has no focus, and keys go to the focused page: it gets focus of its own, the
  // owner's windows keep theirs.
  try { await chrome.debugger.sendCommand({ tabId: tab }, 'Emulation.setFocusEmulationEnabled', { enabled: true }); } catch (e) { }
}
// A window behind the owner's is not drawn: Chromium marks its pages hidden, so animation frames stop and a dialog that
// opens on the next frame never shows. The debugger's focus emulation keeps the tab counted as shown and drawn, so the
// tab gets it before Coflow reads or acts there; 'release' gives it back when the request ends. Where the debugger
// cannot attach (another debugger, a browser page), the page is still read with scripts.
async function wake(tab) {
  if (!tab || attached.has(tab)) return;
  try { await attach(tab); } catch (e) { return; }
  for (let i = 0; i < 10; i++) {
    try { const [r] = await chrome.scripting.executeScript({ target: { tabId: tab }, func: () => document.visibilityState }); if (r && r.result === 'visible') break; } catch (e) { break; }
    await new Promise(r => setTimeout(r, 50));
  }
  // A frame that waited for a frame to draw gets it now.
  await new Promise(r => setTimeout(r, 120));
}
async function cdp(tab, method, params, session) { await attach(tab); return chrome.debugger.sendCommand(session ? { tabId: tab, sessionId: session } : { tabId: tab }, method, params || {}); }

// The debugger's way into a frame: the child session of a frame from another site, or null when the frame shares the
// top page's process (then the top page's session reaches it). Frames are matched by their address.
async function frameSession(tab, frame) {
  if (!frame) return null;
  const url = await inPage(tab, () => location.href, [], frame);
  await attach(tab);
  for (let i = 0; i < 10; i++) {
    for (const [id, v] of sessions.get(tab) || []) if (v.type === 'iframe' && v.url === url) return id;
    await new Promise(r => setTimeout(r, 100));
  }
  return null;
}
// Runs code in a frame's own page, also a frame of the top page's process (there in a world for Coflow, which sees the
// same page but not the page's own variables).
async function evaluateIn(tab, frame, code) {
  const params = { expression: code, returnByValue: true, awaitPromise: true, userGesture: true };
  if (!frame) return cdp(tab, 'Runtime.evaluate', params);
  const session = await frameSession(tab, frame);
  if (session) return cdp(tab, 'Runtime.evaluate', params, session);
  const url = await inPage(tab, () => location.href, [], frame);
  const find = (t) => t.frame.url === url ? t.frame.id : (t.childFrames || []).map(find).find(Boolean);
  const id = find((await cdp(tab, 'Page.getFrameTree')).frameTree);
  if (!id) throw new Error('the debugger cannot find that frame: read the page again');
  const world = await cdp(tab, 'Page.createIsolatedWorld', { frameId: id, worldName: 'coflow' });
  return cdp(tab, 'Runtime.evaluate', Object.assign(params, { contextId: world.executionContextId }));
}
chrome.debugger.onDetach.addListener(s => { attached.delete(s.tabId); sessions.delete(s.tabId); });
chrome.debugger.onEvent.addListener((s, method, p) => {
  const mine = sessions.get(s.tabId);
  if (mine && method === 'Target.attachedToTarget') {
    mine.set(p.sessionId, { url: p.targetInfo.url, type: p.targetInfo.type, targetId: p.targetInfo.targetId });
    // Attaching is not passed down: a frame inside this frame comes only when this session asks for it too.
    if (p.targetInfo.type === 'iframe') chrome.debugger.sendCommand({ tabId: s.tabId, sessionId: p.sessionId }, 'Target.setAutoAttach', { autoAttach: true, waitForDebuggerOnStart: false, flatten: true }).catch(() => { });
    return;
  }
  if (mine && method === 'Target.detachedFromTarget') { mine.delete(p.sessionId); return; }
  if (mine && method === 'Target.targetInfoChanged') { for (const v of mine.values()) if (v.targetId === p.targetInfo.targetId) v.url = p.targetInfo.url; return; }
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

// ---- frames: a page may hold others, also from another site (a Shopify app inside the Shopify admin) ----
// A control's ref is e12 in the top page and f<frame>e12 in a frame, where frame is the browser's id for it.
function parseRef(ref) { const m = /^f(\d+)e\d+$/.exec(String(ref || '')); return { frame: m ? +m[1] : 0, ref: String(ref || '') }; }
const host = (u) => { try { return new URL(u).host || u; } catch (e) { return u; } };

// Every frame the extension may enter answers; frames that are hidden or too small to use answer null. With each,
// the function gets the frame's ref prefix (f7 for frame 7, nothing for the top page) after its own arguments.
async function inFrames(tab, fn, args) {
  let ids;
  try { ids = (await chrome.scripting.executeScript({ target: { tabId: tab, allFrames: true }, func: () => true })).map(r => r.frameId); }
  catch (e) { return [{ frameId: 0, result: await inPage(tab, fn, [...(args || []), '']) }]; }
  if (!ids.includes(0)) ids.unshift(0);
  const all = await Promise.all(ids.map(id => inPage(tab, fn, [...(args || []), id ? 'f' + id : ''], id).then(result => ({ frameId: id, result }), () => null)));
  return all.filter(r => r && r.result != null).sort((a, b) => a.frameId - b.frameId);
}

// ---- running code in the page: a script where the browser allows it, else the debugger (file pages, strict sites) ----
async function inPage(tab, fn, args, frame) {
  frame = frame || 0;
  try {
    const [r] = await chrome.scripting.executeScript({ target: frame ? { tabId: tab, frameIds: [frame] } : { tabId: tab, allFrames: false }, func: fn, args: args || [] });
    if (r && r.result !== undefined) return r.result;
    if (r && r.error) throw new Error(r.error);
    return r ? r.result : null;
  } catch (e) {
    if (frame) throw new Error('frame ' + frame + ' is gone or cannot be entered: read the page again (' + String(e && e.message || e).slice(0, 120) + ')');
    const expr = '(' + fn.toString() + ')(...' + JSON.stringify(args || []) + ')';
    const r = await cdp(tab, 'Runtime.evaluate', { expression: expr, returnByValue: true, awaitPromise: true });
    if (r.exceptionDetails) throw new Error((r.exceptionDetails.exception && r.exceptionDetails.exception.description) || r.exceptionDetails.text);
    return r.result.value;
  }
}

// What the page has: its controls, each with a ref that stays the same between reads, and its text, past the screen too.
function readPage(max, prefix) {
  prefix = prefix || '';
  const top = window === window.top;
  // A frame without a page of its own (about:blank, srcdoc) is read with its parent; one too small to use is skipped.
  if (!top && (location.protocol === 'about:' || innerWidth < 40 || innerHeight < 24 || document.visibilityState === 'hidden')) return null;
  const seen = new Set(), lines = [];
  let n = +(document.documentElement.dataset.coflowNext || 1);
  const pick = 'a[href],button,input,select,textarea,summary,[role=button],[role=link],[role=checkbox],[role=radio],[role=switch],[role=tab],[role=menuitem],[role=option],[role=combobox],[role=textbox],[role=slider],[contenteditable=""],[contenteditable=true],[onclick],[draggable=true],[tabindex]:not([tabindex="-1"])';
  // A form control laid transparent over a box the page draws is still the one people use: Polaris Select puts the
  // real select on top at opacity 0, as styled file buttons do. Dropped as hidden, the AI had no ref for it and opened
  // the browser's own list with the mouse, which does not open behind the owner's window.
  const overlay = el => /^(SELECT|INPUT|TEXTAREA)$/.test(el.tagName);
  const shown = el => { const s = getComputedStyle(el); if (s.display === 'none' || s.visibility === 'hidden' || (+s.opacity === 0 && !overlay(el))) return false; const r = el.getBoundingClientRect(); return r.width > 1 && r.height > 1; };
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
      if (!el.dataset.coflowRef) el.dataset.coflowRef = prefix + 'e' + (n++);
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
  // Frames the browser does not run scripts in on their own: those without an address (about:blank, srcdoc).
  for (const f of document.querySelectorAll('iframe,frame')) { try { if (f.contentDocument && f.contentWindow.location.protocol === 'about:') walk(f.contentDocument); } catch (e) { } }
  document.documentElement.dataset.coflowNext = n;
  const text = (document.body ? document.body.innerText : '').replace(/\n{3,}/g, '\n\n').slice(0, max || 15000);
  if (!top && !lines.length && !text.trim()) return null;
  // The frames this page shows, so the ones the extension may not enter can be named.
  const shownFrames = [...document.querySelectorAll('iframe,frame')].filter(f => { const r = f.getBoundingClientRect(); return r.width >= 40 && r.height >= 24 && shown(f); })
    .map(f => { let u = ''; try { u = new URL(f.src, location.href).host; } catch (e) { } return { host: u, size: Math.round(f.clientWidth) + 'x' + Math.round(f.clientHeight), title: f.title || '' }; }).filter(f => f.host);
  return { frameList: shownFrames, url: location.href, title: document.title, scrolled: Math.round(scrollY) + ' of ' + Math.max(0, document.documentElement.scrollHeight - innerHeight), controls: lines, text, size: innerWidth + 'x' + innerHeight };
}

function doInPage(op, ref, value) {
    const find = (ref) => {
    const q = '[data-coflow-ref="' + ref + '"]';
    let el = document.querySelector(q);
    const deep = (root) => { for (const e of root.querySelectorAll('*')) { if (e.shadowRoot) { const x = e.shadowRoot.querySelector(q) || deep(e.shadowRoot); if (x) return x; } } return null; };
    if (!el) el = deep(document);
    if (!el) for (const f of document.querySelectorAll('iframe,frame')) { try { el = f.contentDocument && f.contentDocument.querySelector(q); if (el) break; } catch (e) { } }
    // Not a ref but words: the smallest element that shows them, as a drop place without a name of its own.
    if (!el && !/^(f\d+)?e\d+$/.test(ref)) {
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
  if (op === 'box') { const r = el.getBoundingClientRect(); return { x: r.x + r.width / 2, y: r.y + r.height / 2, html5: el.getAttribute('draggable') === 'true', url: location.href, w: innerWidth, h: innerHeight }; }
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

// Where a frame's view starts on the top page, for the debugger's mouse, which works in top-page points. Each frame lists
// the frames it holds (place, size, address); the frame is the one of the same size and address, and its parents'
// places add up the same way. Best effort: equal frames side by side cannot be told apart.
function framesHere() {
  const list = [...document.querySelectorAll('iframe,frame')].map(f => {
    const r = f.getBoundingClientRect(), cs = getComputedStyle(f);
    return { x: r.left + f.clientLeft + parseFloat(cs.paddingLeft || 0), y: r.top + f.clientTop + parseFloat(cs.paddingTop || 0), w: f.clientWidth, h: f.clientHeight, src: f.src || '' };
  });
  return { url: location.href, w: innerWidth, h: innerHeight, top: window === window.top, list };
}
async function frameOffset(tab, point) {
  const all = (await chrome.scripting.executeScript({ target: { tabId: tab, allFrames: true }, func: framesHere })).filter(r => r && r.result).map(r => r.result);
  const sameSite = (a, b) => { try { return new URL(a).host === new URL(b).host; } catch (e) { return false; } };
  let me = { url: point.url, w: point.w, h: point.h }, x = 0, y = 0;
  for (let depth = 0; depth < 8; depth++) {
    let best = null;
    for (const fr of all) for (const f of fr.list) {
      if (Math.abs(f.w - me.w) > 2 || Math.abs(f.h - me.h) > 2) continue;
      const score = (sameSite(f.src, me.url) ? 2 : 0) + (f.src === me.url ? 1 : 0);
      if (!best || score > best.score) best = { score, f, parent: fr };
    }
    if (!best) throw new Error('could not find where frame (' + host(me.url) + ') sits on the page');
    x += best.f.x; y += best.f.y;
    if (best.parent.top) return { x, y };
    me = best.parent;
  }
  throw new Error('frames nested too deep');
}

// A drag made with events inside the page: pointer and mouse events from the start to the end, on what is under each
// point, as a person's drag fires them. Pages that check for the browser's own events do not take it.
function frameDrag(fromRef, toRef) {
  const q = (r) => document.querySelector('[data-coflow-ref="' + r + '"]');
  const a = q(fromRef), b = q(toRef);
  if (!a) return { error: 'no control ' + fromRef + ' on the page now: read the page again' };
  if (!b) return { error: 'no place ' + toRef + ' on the page now' };
  a.scrollIntoView({ block: 'center' });
  const ra = a.getBoundingClientRect(), rb = b.getBoundingClientRect();
  const p0 = { x: ra.x + ra.width / 2, y: ra.y + ra.height / 2 }, p1 = { x: rb.x + rb.width / 2, y: rb.y + rb.height / 2 };
  const fire = (type, p, buttons) => {
    const target = document.elementFromPoint(p.x, p.y) || a;
    const o = { bubbles: true, cancelable: true, composed: true, view: window, clientX: p.x, clientY: p.y, button: 0, buttons, pointerId: 1, pointerType: 'mouse', isPrimary: true };
    target.dispatchEvent(new PointerEvent('pointer' + type, o)); target.dispatchEvent(new MouseEvent('mouse' + type, o));
  };
  fire('down', p0, 1);
  for (let i = 1; i <= 10; i++) fire('move', { x: p0.x + (p1.x - p0.x) * i / 10, y: p0.y + (p1.y - p0.y) * i / 10 }, 1);
  fire('up', p1, 0);
  return { did: 'dragged ' + fromRef + ' to ' + toRef + ' with events inside the frame' };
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

const PAGE_OPS = new Set(['read', 'click', 'fill', 'choose', 'js', 'key', 'drag', 'upload', 'console', 'network', 'wait', 'shot', 'frames']);
async function handle(m) {
  const tab = m.tab;
  if (PAGE_OPS.has(m.op)) await wake(tab);
  switch (m.op) {
    case 'frames': {
      // Every frame the extension may enter, with what it says of itself: for finding out why one is left out of a read.
      const all = await chrome.scripting.executeScript({ target: { tabId: tab, allFrames: true }, func: () => ({ url: location.href, w: innerWidth, h: innerHeight, visibility: document.visibilityState, top: window === window.top }) });
      return all.map(r => Object.assign({ frameId: r.frameId }, r.result || {}));
    }
    case 'version': return { running: chrome.runtime.getManifest().version, disk: await diskVersion(), alarms: (await chrome.alarms.getAll()).map(a => a.name + ' every ' + a.periodInMinutes + ' min, next in ' + Math.round((a.scheduledTime - Date.now()) / 1000) + ' s'), checked: lastFresh };
    case 'windows': {
      const ws = await chrome.windows.getAll({ populate: true, windowTypes: ['normal', 'popup', 'app'] });
      return ws.map(w => ({ id: w.id, focused: w.focused, state: w.state, tabs: w.tabs.map(t => ({ id: t.id, title: t.title, url: t.url, active: t.active })) }));
    }
    case 'read': {
      const max = m.max || 15000;
      const parts = await inFrames(tab, readPage, [max]);
      const topPart = parts.find(p => p.frameId === 0);
      const page = topPart ? topPart.result : await inPage(tab, readPage, [max, '']);
      const frames = parts.filter(p => p.frameId !== 0);
      // Per address, frames shown beyond the frames read are the ones the extension was not let into.
      const readCount = {}; for (const f of frames) { const h = host(f.result.url); readCount[h] = (readCount[h] || 0) + 1; }
      const closed = parts.flatMap(p => p.result.frameList || []).filter(f => { if (readCount[f.host] > 0) { readCount[f.host]--; return false; } return true; });
      const closedNote = closed.length ? '\n\n--- frames the browser does not let the extension into: ' + closed.map(f => f.host + ' (' + f.size + (f.title ? ', "' + f.title + '"' : '') + ')').join(', ') + '. Use look and click for them ---' : '';
      for (const p of parts) delete p.result.frameList;
      if (!frames.length) { page.text += closedNote; return page; }
      // The app inside a frame is usually what the request is about, so the top page's text gets only part of the room.
      const room = Math.max(2000, Math.floor(max / (frames.length + 1)));
      let text = page.text.length > room ? page.text.slice(0, room) + ' ...' : page.text;
      const controls = page.controls.slice();
      for (const f of frames) {
        const r = f.result, id = f.frameId;
        for (const line of r.controls) if (controls.length < 700) controls.push(line);
        text += '\n\n--- frame f' + id + ' (' + host(r.url) + ', ' + r.size + ', scrolled ' + r.scrolled + '): its controls have refs starting f' + id + ' ---\n' + r.text.slice(0, Math.max(room, max - text.length));
      }
      return { url: page.url, title: page.title, scrolled: page.scrolled, controls, text: text.slice(0, max * 2) + closedNote, frames: frames.map(f => ({ id: f.frameId, url: f.result.url })) };
    }
    case 'click': case 'fill': case 'choose': {
      const at = parseRef(m.ref);
      const r = await inPage(tab, doInPage, [m.op, at.ref, m.value == null ? '' : String(m.value)], at.frame);
      if (r && r.error) throw new Error(r.error);
      return r.did;
    }
    case 'js': {
      const frame = m.frame ? +String(m.frame).replace(/^f/, '') : 0;
      const r = await evaluateIn(tab, frame, m.code);
      if (r.exceptionDetails) throw new Error((r.exceptionDetails.exception && r.exceptionDetails.exception.description || r.exceptionDetails.text || 'error').slice(0, 500));
      const v = r.result.value !== undefined ? r.result.value : r.result.description;
      return typeof v === 'string' ? v.slice(0, 6000) : JSON.stringify(v === undefined ? null : v).slice(0, 6000);
    }
    case 'key': await press(tab, m.keys); return 'pressed ' + m.keys;
    case 'drag': {
      const from = parseRef(m.ref), to = /^(f\d+)?e\d+$/.test(m.to) ? parseRef(m.to) : { frame: from.frame, ref: m.to };
      const a = await inPage(tab, doInPage, ['box', from.ref, ''], from.frame);
      if (a.error) throw new Error(a.error);
      if (a.html5 && to.frame === from.frame) { const r = await inPage(tab, doInPage, ['html5drag', from.ref, to.ref], from.frame); if (r.error) throw new Error(r.error); return r.did; }
      const b = await inPage(tab, doInPage, ['box', to.ref, ''], to.frame);
      if (b.error) throw new Error(b.error);
      // A point in a frame is in that frame's own view: the frame's place on the page is added.
      // Behind the owner's window the browser may not pass the debugger's mouse into a frame from another site, so a
      // press in a frame is checked; when it did not land, the same drag is made with events inside the frame.
      if (from.frame && from.frame === to.frame) {
        {
          let landed = false;
          if (!m.synthetic) {
            const local = { x: a.x, y: a.y }, end = { x: b.x, y: b.y };
            const o = await frameOffset(tab, a).catch(() => null);
            if (o) {
              await inPage(tab, () => { window.__coflowHit = false; addEventListener('mousedown', () => { window.__coflowHit = true; }, { capture: true, once: true }); return true; }, [], from.frame);
              const mouse = (type, p, buttons) => cdp(tab, 'Input.dispatchMouseEvent', { type, x: p.x + o.x, y: p.y + o.y, button: 'left', buttons, clickCount: 1 });
              await mouse('mouseMoved', local, 0); await mouse('mousePressed', local, 1);
              landed = await inPage(tab, () => window.__coflowHit === true, [], from.frame);
              if (landed) {
                for (let i = 1; i <= 10; i++) await mouse('mouseMoved', { x: local.x + (end.x - local.x) * i / 10, y: local.y + (end.y - local.y) * i / 10 }, 1);
                await mouse('mouseReleased', end, 0);
                return 'dragged ' + m.ref + ' to ' + m.to;
              }
              await mouse('mouseReleased', local, 0);
            }
          }
          const r = await inPage(tab, frameDrag, [from.ref, to.ref], from.frame);
          if (r.error) throw new Error(r.error);
          return r.did;
        }
      }
      for (const [p, f] of [[a, from.frame], [b, to.frame]]) if (f) { const o = await frameOffset(tab, p); p.x += o.x; p.y += o.y; }
      const mouse = (type, p, buttons) => cdp(tab, 'Input.dispatchMouseEvent', { type, x: p.x, y: p.y, button: 'left', buttons, clickCount: 1 });
      await mouse('mouseMoved', a, 0); await mouse('mousePressed', a, 1);
      for (let i = 1; i <= 10; i++) await mouse('mouseMoved', { x: a.x + (b.x - a.x) * i / 10, y: a.y + (b.y - a.y) * i / 10 }, 1);
      await mouse('mouseReleased', b, 0);
      return 'dragged ' + m.ref + ' to ' + m.to;
    }
    case 'upload': {
      const session = await frameSession(tab, parseRef(m.ref).frame), sel = '[data-coflow-ref="' + m.ref + '"]';
      const doc = await cdp(tab, 'DOM.getDocument', { depth: -1, pierce: true }, session);
      let node = (await cdp(tab, 'DOM.querySelector', { nodeId: doc.root.nodeId, selector: sel }, session)).nodeId;
      // A frame of the top page's process has a document of its own inside the tree: a search covers them all.
      if (!node) {
        const found = await cdp(tab, 'DOM.performSearch', { query: sel }, session);
        if (found.resultCount) node = (await cdp(tab, 'DOM.getSearchResults', { searchId: found.searchId, fromIndex: 0, toIndex: 1 }, session)).nodeIds[0];
        try { await cdp(tab, 'DOM.discardSearchResults', { searchId: found.searchId }, session); } catch (e) { }
      }
      if (!node) throw new Error('no file field ' + m.ref + ' on the page now');
      await cdp(tab, 'DOM.setFileInputFiles', { nodeId: node, files: m.files }, session);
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
        const has = await inFrames(tab, (t) => (document.body && document.body.innerText.toLowerCase().includes(t)) || null, [String(m.text).toLowerCase()]).catch(() => []);
        if (has.length) return 'shows "' + m.text + '"' + (has[0].frameId ? ' in frame f' + has[0].frameId : '');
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
      attached.clear(); sessions.clear(); logs.clear(); nets.clear(); return 'released';
    }
    default: throw new Error('unknown op ' + m.op);
  }
}
