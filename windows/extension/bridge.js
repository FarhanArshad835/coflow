// Coflow's bridge: requests come from Coflow on this PC through its native host (Coflow.exe) and nothing else.
// Each request is {id, op, tab?, client, ...}; each answer is {id, ok, result} or {id, ok:false, error}.
// client: which connection to the native host it came over. Coflow itself is one; each Claude Code session that uses the
// browser tools (AgentTools.cs) is another, and says so with join.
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
    result => { const said = m.tab !== undefined && notes.get(m.tab); if (said) notes.delete(m.tab); send(said ? { id: m.id, ok: true, result, notes: said } : { id: m.id, ok: true, result }); },
    e => send({ id: m.id, ok: false, error: String(e && e.message || e) })));
  p.onDisconnect.addListener(() => {
    void chrome.runtime.lastError;
    if (port === p) port = null;
    allLeft();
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
let lastFresh = null, lastAgentWork = 0, updateSince = 0;
async function fresh() {
  const disk = await diskVersion();
  lastFresh = new Date().toISOString().slice(11, 19) + ' saw ' + disk;
  if (disk && !disk.startsWith('unread') && disk !== chrome.runtime.getManifest().version) {
    // Not under the hands of an agent: it waits until none did anything for a while, ten minutes at most.
    updateSince = updateSince || Date.now();
    if (Date.now() - lastAgentWork > 45000 || Date.now() - updateSince > 600000) chrome.runtime.reload();
  }
}
chrome.alarms.onAlarm.addListener(fresh);
fresh();

importScripts('dev.js');

// ---- agents: several at once, each in tabs of its own, never in the owner's ----
const agents = new Map();  // client -> { groups: Map(agent's name -> tab group) }
const owner = new Map();   // tab -> client
const agentOf = new Map(); // tab -> the name of the agent it was opened for
const kept = new Map();    // window -> the tab the owner looks at
const notes = new Map();   // tab -> what the page asked (alert, confirm) since the last answer
// What an agent may ask for. Not the list of the owner's windows and tabs, and not bringing a tab to the front.
const AGENT_OPS = new Set(['join', 'gone', 'open', 'goto', 'back', 'forward', 'mine', 'close', 'keep', 'read', 'mouse', 'what', 'focus', 'type', 'scroll', 'text', 'click', 'fill', 'choose', 'js', 'key', 'drag', 'upload', 'console', 'network', 'wait', 'shot', 'zoom', 'release', 'version', 'where', 'reload', 'request', 'idle', 'check', 'emulate', 'inspect']);

async function workWindow() {
  const fits = (w) => w && w.type === 'normal' && !w.incognito;
  const last = await chrome.windows.getLastFocused({ windowTypes: ['normal'] }).catch(() => null);
  if (fits(last)) return last.id;
  const any = (await chrome.windows.getAll({ windowTypes: ['normal'] })).find(fits);
  return any ? any.id : (await chrome.windows.create({ focused: false })).id;
}
let grouping = Promise.resolve();
function own(tab, client, name) {
  owner.set(tab, client); agentOf.set(tab, name); save();
  return grouping = grouping.then(() => group(tab, client, name)).catch(() => { });
}
async function group(tab, client, name) {
  if (!agents.has(client)) return;
  const groups = agents.get(client).groups;
  try { groups.set(name, await chrome.tabs.group(groups.has(name) ? { tabIds: [tab], groupId: groups.get(name) } : { tabIds: [tab], createProperties: { windowId: (await chrome.tabs.get(tab)).windowId } })); }
  catch (e) { groups.delete(name); try { groups.set(name, await chrome.tabs.group({ tabIds: [tab], createProperties: { windowId: (await chrome.tabs.get(tab)).windowId } })); } catch (e2) { } }
}
async function loaded(tab, ms) {
  const until = Date.now() + Math.min(ms || 15000, 30000);
  // A new address starts loading a moment after it was asked for.
  await new Promise(r => setTimeout(r, 150));
  for (;;) {
    const t = await chrome.tabs.get(tab);
    if (t.status === 'complete' || Date.now() > until) return { id: t.id, title: t.title, url: t.url || t.pendingUrl, loaded: t.status === 'complete' };
    await new Promise(r => setTimeout(r, 100));
  }
}
// The browser draws a tab nobody sees once or twice a second, so a menu that opens on the next picture took seconds. While
// an agent works in a tab, its picture is asked for, stamp-sized: then it is drawn as if it were in front. It ends by
// itself a few seconds after the last step, so a page an agent only leaves open costs nothing.
const lively = new Map(); // tab -> the timer that ends it
const drawnUntil = new Map();
async function draw(tab, ms) {
  const on = lively.has(tab);
  // A shorter wish never cuts a longer one.
  ms = Math.max(ms || 4000, (drawnUntil.get(tab) || 0) - Date.now()); drawnUntil.set(tab, Date.now() + ms);
  if (on) clearTimeout(lively.get(tab));
  lively.set(tab, setTimeout(() => { lively.delete(tab); chrome.debugger.sendCommand({ tabId: tab }, 'Page.stopScreencast').catch(() => { }); drawnUntil.delete(tab); }, ms));
  if (!on) await cdp(tab, 'Page.startScreencast', { format: 'jpeg', quality: 1, maxWidth: 16, maxHeight: 16, everyNthFrame: 1 }).catch(() => { });
}
// A click or Enter may lead to another page: the answer waits until it is there, and says so.
async function arrived(tab, was) {
  let t = await chrome.tabs.get(tab).catch(() => null);
  if (t && t.status === 'loading') t = await loaded(tab, 8000).catch(() => null);
  return t && t.url && t.url !== was ? { moved: { title: t.title, url: t.url } } : {};
}
async function letGo(tab) {
  clearTimeout(lively.get(tab)); lively.delete(tab); drawnUntil.delete(tab);
  if (attached.has(tab)) { try { await chrome.debugger.detach({ tabId: tab }); } catch (e) { } }
  attached.delete(tab); sessions.delete(tab); logs.delete(tab); nets.delete(tab); notes.delete(tab);
}
const clicking = new Map(); // tab with a click under way -> the tabs that click opened, named in its answer
const forget = (tab) => { owner.delete(tab); agentOf.delete(tab); dev.delete(tab); save(); };
// Which session has which tabs, kept through an update of this extension or a break of the link: the session says its own
// secret name when it comes back and gets its tabs again. Forgotten when the browser starts, as tab numbers mean others then.
let saving = null;
function save() {
  for (const [client, a] of agents) if (a.session) held[a.session] = [...owner].filter(([, c]) => c === client).map(([t]) => [t, agentOf.get(t)]);
  if (!saving) saving = setTimeout(() => { saving = null; chrome.storage.local.set({ held }).catch(() => { }); }, 50);
}
let held = {};
const heldReady = chrome.storage.local.get('held').then(x => { held = Object.assign(x.held || {}, held); for (const k of Object.keys(held).slice(0, -30)) delete held[k]; }).catch(() => { });
chrome.runtime.onStartup.addListener(() => { held = {}; chrome.storage.local.remove('held').catch(() => { }); });
/** The link to all sessions is gone: nobody has a tab until they come back and say who they are. */
function allLeft() { agents.clear(); owner.clear(); agentOf.clear(); }
// A page in an agent's tab may open another tab or a small window: it belongs to the same agent, and the owner keeps what
// they look at. Only this event names the page that did it: a tab's openerTabId is the tab in front, which is the owner's.
chrome.webNavigation.onCreatedNavigationTarget.addListener(async ({ sourceTabId: from, tabId: made }) => {
  const client = owner.get(from);
  if (client === undefined || !agents.has(client) || owner.has(made)) return;
  owner.set(made, client); agentOf.set(made, agentOf.get(from));
  if (clicking.has(from)) clicking.get(from).push(made);
  else notes.set(from, [...(notes.get(from) || []), 'the page opened a new tab: tabs_context gives its tabId'].slice(-5));
  const t = await chrome.tabs.get(made).catch(() => null);
  if (!t) return;
  if (t.windowId !== (await chrome.tabs.get(from).catch(() => t)).windowId) { await chrome.windows.update(t.windowId, { focused: false }).catch(() => { }); return; }
  const front = kept.get(t.windowId);
  if (t.active && front && front !== made) await chrome.tabs.update(front, { active: true }).catch(() => { });
  await own(made, client, agentOf.get(from));
});
// The tab the owner looks at, once it has been in front for a moment.
chrome.tabs.onActivated.addListener(({ tabId, windowId }) => setTimeout(async () => { const t = await chrome.tabs.get(tabId).catch(() => null); if (t && t.active && t.windowId === windowId) kept.set(windowId, tabId); }, 400));
chrome.tabs.query({ active: true }).then(ts => { for (const t of ts) kept.set(t.windowId, t.id); });
chrome.tabs.onRemoved.addListener(tab => { forget(tab); attached.delete(tab); sessions.delete(tab); logs.delete(tab); nets.delete(tab); notes.delete(tab); dev.delete(tab); });

// ---- the debugger, only for what a page script cannot do; detached when Coflow is done ----
const attached = new Set(), logs = new Map(), nets = new Map();
// A frame from another site runs in a process of its own: the debugger reaches it through a child session.
const sessions = new Map(); // tab -> Map(sessionId -> { url, type, targetId })
const attaching = new Map();
function attach(tab) {
  if (attached.has(tab)) return Promise.resolve();
  if (!attaching.has(tab)) attaching.set(tab, attachNow(tab).finally(() => attaching.delete(tab)));
  return attaching.get(tab);
}
async function attachNow(tab) {
  await chrome.debugger.attach({ tabId: tab }, '1.3');
  attached.add(tab);
  sessions.set(tab, new Map());
  try { await chrome.debugger.sendCommand({ tabId: tab }, 'Target.setAutoAttach', { autoAttach: true, waitForDebuggerOnStart: owner.has(tab), flatten: true }); } catch (e) { }
  // A page behind the owner's window has no focus, and keys go to the focused page: it gets focus of its own, the
  // owner's windows keep theirs.
  try { await chrome.debugger.sendCommand({ tabId: tab }, 'Emulation.setFocusEmulationEnabled', { enabled: true }); } catch (e) { }
  // Nobody looks at an agent's tab, so nobody could answer a box the page opens, and the page stands still until then.
  // What the page logs and loads is recorded from here on, before the page itself starts.
  if (owner.has(tab)) await watch(tab);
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
async function where(tab, frame) {
  const url = frame ? await inPage(tab, () => location.href, [], frame) : (await chrome.tabs.get(tab)).url || '';
  let host = ''; try { host = new URL(url).host; } catch (e) { }
  return { url, host };
}
async function evaluateIn(tab, frame, code) {
  const params = { expression: code, returnByValue: true, awaitPromise: true, userGesture: true, replMode: true };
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
chrome.debugger.onDetach.addListener(s => { clearTimeout(lively.get(s.tabId)); lively.delete(s.tabId); attached.delete(s.tabId); sessions.delete(s.tabId); });
chrome.debugger.onEvent.addListener((s, method, p) => {
  const mine = sessions.get(s.tabId);
  if (method === 'Page.screencastFrame') { chrome.debugger.sendCommand({ tabId: s.tabId }, 'Page.screencastFrameAck', { sessionId: p.sessionId }).catch(() => { }); return; }
  if (method === 'Page.javascriptDialogOpening' && owner.has(s.tabId)) {
    // Never yes to a question: only a plain notice, and leaving the page for the address the agent asked for.
    const yes = p.type === 'alert' || p.type === 'beforeunload';
    chrome.debugger.sendCommand({ tabId: s.tabId }, 'Page.handleJavaScriptDialog', { accept: yes }).catch(() => { });
    notes.set(s.tabId, [...(notes.get(s.tabId) || []), 'the page ' + (p.type === 'alert' ? 'said' : 'asked') + ' "' + String(p.message || '').slice(0, 200) + '"; answered ' + (yes ? 'OK' : 'Cancel')].slice(-5));
    return;
  }
  if (owner.has(s.tabId) && !/^Target\./.test(method) && devEvent(s.tabId, s.sessionId, method, p)) return;
  if (mine && method === 'Target.attachedToTarget') {
    mine.set(p.sessionId, { url: p.targetInfo.url, type: p.targetInfo.type, targetId: p.targetInfo.targetId });
    if (owner.has(s.tabId)) { begun(s.tabId, p.sessionId, p.targetInfo); return; }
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
  // A button inside a web component (Shopify's s-button) has its words outside itself: in its slot, or on its host.
  const outside = (e) => { let s = [...e.querySelectorAll('slot')].map(x => x.assignedNodes({ flatten: true }).map(n => n.textContent).join(' ')).join(' ').replace(/\s+/g, ' ').trim(); for (let h = e.getRootNode().host; h && !s; h = h.getRootNode().host) { const w = (h.getAttribute('aria-label') || h.getAttribute('accessibilitylabel') || h.getAttribute('label') || h.innerText || '').replace(/\s+/g, ' ').trim(); if (w.length > 80) break; s = w; } return s; };
  const nameOf = el => {
    const t = (s) => (s || '').replace(/\s+/g, ' ').trim();
    if (el.getAttribute('aria-label')) return t(el.getAttribute('aria-label'));
    const by = el.getAttribute('aria-labelledby'); if (by) { const x = by.split(' ').map(i => document.getElementById(i)).filter(Boolean).map(e => e.innerText).join(' '); if (t(x)) return t(x); }
    // A label holds its control too: its own words only, without a list's options or a field's value.
    if (el.labels && el.labels.length) return t([...el.labels].map(l => { const c = l.cloneNode(true); c.querySelectorAll('select,input,textarea,button').forEach(x => x.remove()); return c.textContent; }).join(' '));
    if (el.tagName === 'INPUT' && /^(submit|button|reset)$/i.test(el.type)) return t(el.value);
    return t(el.innerText || el.placeholder || el.title || el.alt || (el.querySelector('img[alt]') || {}).alt || (/^(BUTTON|A)$/.test(el.tagName) ? outside(el) : '') || el.getAttribute('name') || '').slice(0, 80);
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

function doInPage(op, ref, value, strict) {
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
    const outside = (e) => { let s = [...e.querySelectorAll('slot')].map(x => x.assignedNodes({ flatten: true }).map(n => n.textContent).join(' ')).join(' ').replace(/\s+/g, ' ').trim(); for (let h = e.getRootNode().host; h && !s; h = h.getRootNode().host) { const w = (h.getAttribute('aria-label') || h.getAttribute('accessibilitylabel') || h.getAttribute('label') || h.innerText || '').replace(/\s+/g, ' ').trim(); if (w.length > 80) break; s = w; } return s; };
    const label = el.getAttribute('aria-label') || (el.labels && el.labels.length ? el.labels[0].textContent : '') || el.innerText || el.value || outside(el) || el.tagName;
    return { did: 'clicked ' + String(label).replace(/\s+/g, ' ').trim().slice(0, 60) + (el.checked !== undefined && /checkbox|radio/i.test(el.type) ? (el.checked ? ', now checked' : ', now not checked') : '') };
  }
  // An agent never fills in what only the owner may type.
  if (strict && op === 'fill' && (el.type === 'password' || /\b(cc-(number|csc|exp\S*)|one-time-code|current-password|new-password)\b/i.test(el.getAttribute('autocomplete') || '')))
    return { error: 'that field takes a password, card details or a one-time code: only the owner fills it in. Ask them to' };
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
  if (mods & 8 && k.length === 1) k = k.toUpperCase();
  const base = { modifiers: mods, key: k, windowsVirtualKeyCode: code, code: key.length === 1 ? (/[a-z]/.test(key) ? 'Key' + key.toUpperCase() : /\d/.test(key) ? 'Digit' + key : '') : k === ' ' ? 'Space' : k };
  // Enter without its character is only a key going down: no form is sent and no line is broken.
  const text = mods & ~8 ? undefined : k === 'Enter' ? '\r' : k.length === 1 ? k : undefined;
  await cdp(tab, 'Input.dispatchKeyEvent', Object.assign({ type: mods & ~8 ? 'rawKeyDown' : 'keyDown', text }, base));
  await cdp(tab, 'Input.dispatchKeyEvent', Object.assign({ type: 'keyUp' }, base));
}

// Keys go where the page's own cursor is: never into a field that only the owner fills in.
async function noSecret(tab) {
  const secret = await inFrames(tab, () => { let e = document.activeElement; while (e && e.shadowRoot && e.shadowRoot.activeElement) e = e.shadowRoot.activeElement; return e && (e.type === 'password' || e.getAttribute && /\b(cc-(number|csc|exp\S*)|one-time-code)\b/i.test(e.getAttribute('autocomplete') || '')) || null; }, []);
  if (secret.length) throw new Error('the keyboard is in a field for a password, card details or a one-time code: only the owner types there');
}
// Where a control is on the page now, scrolled into view, what it is called, and whether something lies over it.
function spot(ref) {
  const q = '[data-coflow-ref="' + ref + '"]';
  const deep = (root) => { const x = root.querySelector(q); if (x) return x; for (const e of root.querySelectorAll('*')) if (e.shadowRoot) { const y = deep(e.shadowRoot); if (y) return y; } return null; };
  const el = deep(document);
  if (!el) return { error: 'no control ' + ref + ' on the page now: read the page again' };
  el.scrollIntoView({ block: 'center', inline: 'center', behavior: 'instant' });
  const r = el.getBoundingClientRect(), x = r.x + r.width / 2, y = r.y + r.height / 2;
  let top = document.elementFromPoint(x, y); while (top && top.shadowRoot && top.shadowRoot.elementFromPoint(x, y) && top.shadowRoot.elementFromPoint(x, y) !== top) top = top.shadowRoot.elementFromPoint(x, y);
  const outside = (e) => { let s = [...e.querySelectorAll('slot')].map(x => x.assignedNodes({ flatten: true }).map(n => n.textContent).join(' ')).join(' ').replace(/\s+/g, ' ').trim(); for (let h = e.getRootNode().host; h && !s; h = h.getRootNode().host) { const w = (h.getAttribute('aria-label') || h.getAttribute('accessibilitylabel') || h.getAttribute('label') || h.innerText || '').replace(/\s+/g, ' ').trim(); if (w.length > 80) break; s = w; } return s; };
  // What lies there may be the button's own words, which a web component keeps outside it.
  let own = top; while (own && own !== el) own = own.assignedSlot || own.parentElement || own.getRootNode().host;
  // Over bare words the browser names only the component around the button.
  for (let h = el.getRootNode().host; h && own !== el; h = h.getRootNode().host) if (h === top) own = el;
  const labels = el.labels ? [...el.labels] : [];
  const mine = top && (own === el || el.contains(top) || top.contains(el) && top.closest && top.closest('a,button,label,[role]') === el.closest('a,button,label,[role]') || labels.some(l => l.contains(top)));
  const name = String(el.getAttribute('aria-label') || (labels[0] && labels[0].textContent) || el.innerText || el.value || outside(el) || el.tagName).replace(/\s+/g, ' ').trim().slice(0, 60);
  const link = el.closest('a[href][target]');
  return { x, y, name, leaves: !!link && !/^(_self|_top|_parent)?$/i.test(link.target), covered: !mine || r.width === 0 || r.height === 0, url: location.href, w: innerWidth, h: innerHeight };
}

const PAGE_OPS = new Set(['read', 'mouse', 'what', 'focus', 'type', 'scroll', 'text', 'click', 'fill', 'choose', 'js', 'key', 'drag', 'upload', 'console', 'network', 'wait', 'shot', 'frames', 'check', 'emulate', 'inspect']);
async function handle(m) {
  const tab = m.tab, agent = agents.get(m.client);
  if (agent && m.op !== 'join') lastAgentWork = Date.now();
  if (agent) {
    if (!AGENT_OPS.has(m.op)) throw new Error('agents cannot use ' + m.op);
    if (tab !== undefined && owner.get(tab) !== m.client) throw new Error('tab ' + tab + ' is not one you opened, or it is closed. Open a tab of your own');
  }
  if (PAGE_OPS.has(m.op)) await wake(tab);
  if (agent && PAGE_OPS.has(m.op)) await draw(tab);
  switch (m.op) {
    case 'join': {
      agents.set(m.client, { groups: new Map(), session: m.session }); const again = [];
      if (m.session && m.again) {
        await heldReady;
        for (const [t, name] of held[m.session] || []) if (!owner.has(t) && await chrome.tabs.get(t).catch(() => null)) { again.push(t); await own(t, m.client, name); }
      }
      return { version: chrome.runtime.getManifest().version, again };
    }
    // The connection ended: its tabs go, except one the owner is looking at.
    case 'gone': {
      if (!agent) return 'was not an agent';
      const its = [...owner].filter(([, c]) => c === m.client).map(([t]) => t);
      for (const t of its) { await letGo(t); forget(t); const now = await chrome.tabs.get(t).catch(() => null); if (now && !now.active) await chrome.tabs.remove(t).catch(() => { }); }
      if (agent.session) delete held[agent.session];
      agents.delete(m.client); chrome.storage.local.set({ held }).catch(() => { });
      return 'closed ' + its.length;
    }
    case 'open': {
      if (!agent) throw new Error('only an agent opens tabs this way');
      // Empty first, so that the page's first request and first error are already seen.
      const t = await chrome.tabs.create({ windowId: await workWindow(), url: 'about:blank', active: false });
      await own(t.id, m.client, String(m.agent || 'main'));
      return travel(t.id, () => chrome.tabs.update(t.id, { url: m.url }), m.ms);
    }
    case 'goto': return travel(tab, () => chrome.tabs.update(tab, { url: m.url }), m.ms);
    case 'reload': devOf(tab).hardNext = !!m.hard; return travel(tab, () => cdp(tab, 'Page.reload', { ignoreCache: !!m.hard }), m.ms, !!m.hard);
    case 'back': return travel(tab, () => chrome.tabs.goBack(tab), m.ms);
    case 'forward': return travel(tab, () => chrome.tabs.goForward(tab), m.ms);
    case 'request': return request(tab, m.no, m.max);
    case 'idle': return idle(tab, m.ms);
    case 'check': return check(tab);
    case 'emulate': return emulate(tab, m);
    case 'inspect': return inspect(tab, m);
    // The real mouse of this tab, not events made in the page: many sites listen only to those. To a control by its ref,
    // or to a point. When something else covers the control, or it is in a frame that cannot be placed, the page is asked
    // to click it itself.
    case 'mouse': {
      const opened = [], was = (await chrome.tabs.get(tab)).url; clicking.set(tab, opened);
      const come = async (leaves) => { await new Promise(r => setTimeout(r, 80)); for (let i = 0; leaves && !opened.length && i < 20; i++) await new Promise(r => setTimeout(r, 50)); };
      let leaves = false;
      try {
        let p = { x: m.x, y: m.y }, did = 'at ' + m.x + ',' + m.y;
        if (m.ref) {
          const at = parseRef(m.ref), b = await inPage(tab, spot, [at.ref], at.frame);
          if (b.error) throw new Error(b.error);
          did = b.name; p = b; leaves = b.leaves && (!m.kind || m.kind === 'left');
          if (at.frame) { const o = await frameOffset(tab, b).catch(() => null); if (o) { p = { x: b.x + o.x, y: b.y + o.y }; } else b.covered = true; }
          if (b.covered && m.kind !== 'hover') {
            if (m.kind && m.kind !== 'left') throw new Error('something covers ' + m.ref + ': scroll to it or close what is in front');
            const r = await inPage(tab, doInPage, ['click', at.ref, '', true], at.frame); if (r.error) throw new Error(r.error);
            await come(leaves); return Object.assign({ did: r.did + ' (something covered it, so the page clicked it itself)' }, opened.length ? { opened } : {}, await arrived(tab, was));
          }
        }
        const mods = (m.mods || []).reduce((a, k) => a | ({ alt: 1, ctrl: 2, win: 4, shift: 8 }[k] || 0), 0), button = m.kind === 'right' ? 'right' : 'left', times = { double: 2, triple: 3 }[m.kind] || 1;
        const send = (type, more) => cdp(tab, 'Input.dispatchMouseEvent', Object.assign({ type, x: p.x, y: p.y, modifiers: mods }, more));
        // A tab nobody sees is drawn about once a second, and a move is answered with the next picture. The press does not
        // wait for that: the page gets the move just before it.
        const moved = send('mouseMoved'); if (m.kind === 'hover') await moved; else moved.catch(() => { });
        if (m.kind !== 'hover') for (let i = 1; i <= times; i++) { await send('mousePressed', { button, clickCount: i }); await send('mouseReleased', { button, clickCount: i }); }
        await come(leaves);
        return Object.assign({ did: (m.kind === 'hover' ? 'pointed at ' : { right: 'right-clicked ', double: 'double-clicked ', triple: 'triple-clicked ' }[m.kind] || 'clicked ') + did }, opened.length ? { opened } : {}, m.kind === 'hover' ? {} : await arrived(tab, was));
      } finally { clicking.delete(tab); }
    }
    // What a click there would press, for the rules about sending, paying and deleting, before it happens.
    case 'what': {
      const at = parseRef(m.ref);
      return inPage(tab, (ref, x, y) => {
        const q = '[data-coflow-ref="' + ref + '"]', deep = (root) => { const f = root.querySelector(q); if (f) return f; for (const e of root.querySelectorAll('*')) if (e.shadowRoot) { const g = deep(e.shadowRoot); if (g) return g; } return null; };
        let el = ref ? deep(document) : document.elementFromPoint(x, y);
        if (!ref) while (el && el.shadowRoot && el.shadowRoot.elementFromPoint(x, y) && el.shadowRoot.elementFromPoint(x, y) !== el) el = el.shadowRoot.elementFromPoint(x, y);
        if (!el) return null;
        const outside = (e) => { let s = [...e.querySelectorAll('slot')].map(x => x.assignedNodes({ flatten: true }).map(n => n.textContent).join(' ')).join(' ').replace(/\s+/g, ' ').trim(); for (let h = e.getRootNode().host; h && !s; h = h.getRootNode().host) { const w = (h.getAttribute('aria-label') || h.getAttribute('accessibilitylabel') || h.getAttribute('label') || h.innerText || '').replace(/\s+/g, ' ').trim(); if (w.length > 80) break; s = w; } return s; };
        // Up through web components too: the words, their slot, the button around it, the component, the page.
        const up = (e, q) => { for (; e; e = e.assignedSlot || e.parentElement || e.getRootNode().host) if (e.matches && e.matches(q)) return e; return null; };
        el = up(el, 'a,button,input,select,textarea,summary,label,[role],[onclick],[tabindex]') || el;
        const label = (e) => String(e.getAttribute('aria-label') || (e.labels && e.labels[0] && e.labels[0].textContent) || (e.tagName === 'INPUT' && /submit|button|reset/.test(e.type) ? e.value : '') || (e.innerText || '').slice(0, 200) || e.title || e.placeholder || outside(e) || '').replace(/\s+/g, ' ').trim().slice(0, 120);
        const type = (el.type || '').toLowerCase(), role = el.getAttribute('role') || { A: 'link', BUTTON: 'button', SELECT: 'combobox', TEXTAREA: 'textbox', INPUT: { checkbox: 'checkbox', radio: 'radio', submit: 'button', button: 'button', reset: 'button', password: 'password', file: 'file' }[type] || 'textbox' }[el.tagName] || el.tagName.toLowerCase();
        const form = el.form || el.closest('form'), send = form && [...form.querySelectorAll('button,input[type=submit]')].find(b => !b.type || b.type === 'submit');
        const box = up(el, 'dialog,[role=dialog],[role=alertdialog],s-modal');
        return { role, name: label(el), frame: el.tagName === 'IFRAME' || el.tagName === 'FRAME', submits: send ? label(send) : '', dialog: box ? String(box.getAttribute('aria-label') || (box.innerText || '')).replace(/\s+/g, ' ').trim().slice(0, 160) : '', typing: /^(INPUT|TEXTAREA)$/.test(el.tagName) || el.isContentEditable };
      }, [m.ref ? at.ref : '', m.x || 0, m.y || 0], at.frame);
    }
    // The same for the control the keyboard is in: Enter there may send its form.
    case 'focus': {
      const all = await inFrames(tab, () => { let e = document.activeElement; while (e && e.shadowRoot && e.shadowRoot.activeElement) e = e.shadowRoot.activeElement; if (!e || /^(BODY|HTML|IFRAME|FRAME)$/.test(e.tagName)) return null; const outside = (e) => { let s = [...e.querySelectorAll('slot')].map(x => x.assignedNodes({ flatten: true }).map(n => n.textContent).join(' ')).join(' ').replace(/\s+/g, ' ').trim(); for (let h = e.getRootNode().host; h && !s; h = h.getRootNode().host) { const w = (h.getAttribute('aria-label') || h.getAttribute('accessibilitylabel') || h.getAttribute('label') || h.innerText || '').replace(/\s+/g, ' ').trim(); if (w.length > 80) break; s = w; } return s; }; const label = (b) => String(b.getAttribute('aria-label') || b.value && b.tagName === 'INPUT' && b.value || b.innerText || outside(b) || '').replace(/\s+/g, ' ').trim().slice(0, 120); const f = e.form || e.closest('form'), send = f && [...f.querySelectorAll('button,input[type=submit]')].find(b => !b.type || b.type === 'submit'); return { role: e.tagName.toLowerCase(), name: /^(BUTTON|A|SUMMARY)$/.test(e.tagName) || e.getAttribute('role') === 'button' ? label(e) : '', submits: send ? label(send) : '' }; }, []);
      return all.length ? all[0].result : null;
    }
    case 'type': await noSecret(tab); await cdp(tab, 'Input.insertText', { text: String(m.text) }); return 'typed ' + String(m.text).length + ' characters';
    case 'scroll': {
      if (m.ref) { const at = parseRef(m.ref); const b = await inPage(tab, spot, [at.ref], at.frame); if (b.error) throw new Error(b.error); return 'scrolled to ' + b.name; }
      const by = 100 * (m.amount || 3), way = { up: [0, -by], down: [0, by], left: [-by, 0], right: [by, 0] }[m.way];
      if (!way) throw new Error('scroll up, down, left or right');
      const mid = m.x === undefined ? await inPage(tab, () => ({ x: innerWidth / 2, y: innerHeight / 2 })) : { x: m.x, y: m.y };
      await cdp(tab, 'Input.dispatchMouseEvent', { type: 'mouseWheel', x: mid.x, y: mid.y, deltaX: way[0], deltaY: way[1] });
      await new Promise(r => setTimeout(r, 120));
      return 'scrolled ' + m.way + ', now at ' + await inPage(tab, () => Math.round(scrollY) + ' of ' + Math.max(0, document.documentElement.scrollHeight - innerHeight));
    }
    case 'text': {
      const most = m.max || 30000;
      const parts = (await inFrames(tab, (max) => {
        const e = document.querySelector('article,main,[role=main]'), root = e && e.innerText.trim().length > 200 ? e : document.body || document.documentElement;
        const all = root.innerText || ''; let s = all;
        // Menus of the site come first on many pages, and are in read_page: here is what the page is about.
        for (const n of root.querySelectorAll('nav,[role=navigation]')) { const t = (n.innerText || '').trim(); if (t.length > 3) s = s.replace(t, () => ''); }
        if (s.trim().length < 200) s = all;
        s = s.replace(/[ \t]+\n/g, '\n').replace(/\n{3,}/g, '\n\n').trim();
        return s ? { text: s.slice(0, max), whole: s.length } : null;
      }, [most])).map(p => p.result), t = await chrome.tabs.get(tab);
      return { url: t.url, title: t.title, text: parts.map(p => p.text).join('\n\n').slice(0, most), whole: parts.reduce((a, p) => a + p.whole, 0) };
    }
    case 'mine': {
      const list = [];
      for (const [t, c] of owner) if (c === m.client) { const x = await chrome.tabs.get(t).catch(() => null); if (x) list.push({ id: t, agent: agentOf.get(t), title: x.title, url: x.url || x.pendingUrl }); }
      return list;
    }
    case 'close': await letGo(tab); forget(tab); await chrome.tabs.remove(tab); return 'closed tab ' + tab;
    // The owner wants to see this one: it stays open and is theirs from now on.
    case 'keep': await letGo(tab); forget(tab); try { await chrome.tabs.ungroup(tab); } catch (e) { } return 'tab ' + tab + ' stays open and belongs to the owner now';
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
      const r = await inPage(tab, doInPage, [m.op, at.ref, m.value == null ? '' : String(m.value), !!agent], at.frame);
      if (r && r.error) throw new Error(r.error);
      return r.did;
    }
    case 'where': return where(tab, m.frame ? +String(m.frame).replace(/^f/, '') : 0);
    case 'js': {
      const frame = m.frame ? +String(m.frame).replace(/^f/, '') : 0;
      // The owner's yes was for one site: a page that moved on since then does not get the script.
      if (m.site && (await where(tab, frame)).host !== m.site) throw new Error('the page is on another site now, so the script was not run there');
      const r = await evaluateIn(tab, frame, m.code);
      if (r.exceptionDetails) throw new Error((r.exceptionDetails.exception && r.exceptionDetails.exception.description || r.exceptionDetails.text || 'error').slice(0, 500));
      const v = r.result.value !== undefined ? r.result.value : r.result.description;
      return typeof v === 'string' ? v.slice(0, 6000) : JSON.stringify(v === undefined ? null : v).slice(0, 6000);
    }
    case 'key': {
      if (agent && !/^(tab|escape|esc|shift\+tab)$/i.test(m.keys)) await noSecret(tab);
      const was = agent && (await chrome.tabs.get(tab)).url;
      await press(tab, m.keys);
      if (!agent || !/(^|\+)(enter|return|space)$/i.test(m.keys)) return 'pressed ' + m.keys;
      await new Promise(r => setTimeout(r, 80)); return Object.assign({ did: 'pressed ' + m.keys }, await arrived(tab, was));
    }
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
      if (agent) { await attach(tab); const d = devOf(tab), all = d.log.filter(l => m.all || l.load === d.loads), older = d.log.length - all.length; if (m.clear) d.log = []; return m.dev ? { log: all, older } : all.slice(-60); }
      if (!logs.has(tab)) { logs.set(tab, []); await cdp(tab, 'Runtime.enable'); await cdp(tab, 'Log.enable'); await new Promise(r => setTimeout(r, 300)); }
      return logs.get(tab).slice(-60);
    }
    case 'network': {
      if (agent) { await attach(tab); const d = devOf(tab), all = d.net.filter(r => m.all || r.load === d.loads); if (!m.dev) return { started: false, requests: all.slice(-60) }; return { net: all.map(r => ({ no: r.no, method: r.method, url: r.url, type: r.type, status: r.status, error: r.error, canceled: r.canceled, moved: r.moved, ms: r.ms, size: r.size, via: r.via, done: r.done, live: r.live })), older: d.net.length - all.length }; }
      const fresh = !nets.has(tab);
      if (fresh) { nets.set(tab, []); await cdp(tab, 'Network.enable'); }
      return { started: fresh, requests: nets.get(tab).slice(-60) };
    }
    case 'wait': {
      const until = Date.now() + Math.min(m.ms || 5000, 20000);
      while (Date.now() < until) {
        const has = await inFrames(tab, (t) => (document.body && document.body.innerText.toLowerCase().includes(t)) || null, [String(m.text).toLowerCase()]).catch(() => []);
        if (m.gone) { if (!has.length) return 'no longer shows "' + m.text + '"'; }
        else if (has.length) return 'shows "' + m.text + '"' + (has[0].frameId ? ' in frame f' + has[0].frameId : '');
        await new Promise(r => setTimeout(r, 250));
      }
      throw new Error('"' + m.text + (m.gone ? '" is still there' : '" did not show'));
    }
    case 'zoom': await chrome.tabs.setZoom(tab, m.percent / 100); return 'zoom ' + Math.round(await chrome.tabs.getZoom(tab) * 100) + '%';
    case 'newtab': { const t = await chrome.tabs.create({ windowId: m.window, url: m.url, active: true }); return { id: t.id }; }
    case 'closetab': await chrome.tabs.remove(tab); return 'closed';
    case 'activate': await chrome.tabs.update(tab, { active: true }); return 'switched';
    case 'shot': {
      // m.dev and m.sized: a session that started before an update asks without them, and gets the answer it knows.
      // The whole page, or one control: also what is off screen.
      if (m.full || m.ref) {
        let c, w, h;
        if (m.ref) { const at = parseRef(m.ref); if (at.frame) throw new Error('a picture of a control inside a frame: take the whole page or a region'); const b = await inPage(tab, (ref) => { const q = '[data-coflow-ref="' + ref + '"]', deep = (r) => { const x = r.querySelector(q); if (x) return x; for (const e of r.querySelectorAll('*')) if (e.shadowRoot) { const y = deep(e.shadowRoot); if (y) return y; } return null; }; const e = deep(document); if (!e) return null; const r = e.getBoundingClientRect(); return { x: r.x + scrollX, y: r.y + scrollY, w: r.width, h: r.height, dots: devicePixelRatio }; }, [at.ref]); if (!b) throw new Error('no control ' + m.ref + ' on the page now: read the page again'); c = b; w = Math.round(b.w); h = Math.round(b.h); }
        else { c = await inPage(tab, () => ({ x: 0, y: 0, w: document.documentElement.clientWidth, h: Math.max(document.documentElement.scrollHeight, document.body ? document.body.scrollHeight : 0), dots: devicePixelRatio })); w = c.w; h = c.h; }
        if (!w || !h) throw new Error('it has no size, so there is nothing to see');
        const long = Math.min(c.h, 12000), fit = Math.min((m.scale || 1) / c.dots, 7000 / c.dots / long);
        const r = await cdp(tab, 'Page.captureScreenshot', { format: 'jpeg', quality: 70, captureBeyondViewport: true, clip: { x: c.x, y: c.y, width: c.w, height: long, scale: fit } });
        return { data: r.data, w, h, cut: c.h > long, scale: fit * c.dots };
      }
      // Smaller pictures cost an agent less; points stay in the page's own size.
      const v = m.scale || m.region ? await inPage(tab, () => ({ w: innerWidth, h: innerHeight, x: scrollX, y: scrollY, dots: devicePixelRatio })) : null;
      // One point of the page is one dot of the picture at scale 1, also on a zoomed page or a scaled screen: a place read
      // off the picture is then the place to click.
      const size = (m.scale || 1) / (v && !m.region ? v.dots : 1);
      const [x0, y0, x1, y1] = m.region || (v ? [0, 0, v.w, v.h] : []);
      const r = await cdp(tab, 'Page.captureScreenshot', Object.assign({ format: 'jpeg', quality: 70 }, v ? { clip: { x: x0 + v.x, y: y0 + v.y, width: x1 - x0, height: y1 - y0, scale: size } } : {}));
      return m.sized && v ? { data: r.data, w: v.w, h: v.h } : r.data;
    }
    // Coflow lets go of the owner's tabs, an agent of its own: neither pulls the page away from the other.
    case 'release': {
      for (const t of [...attached]) if (agent ? owner.get(t) === m.client : !owner.has(t)) await letGo(t);
      return 'released';
    }
    default: throw new Error('unknown op ' + m.op);
  }
}
