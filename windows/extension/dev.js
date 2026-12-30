// What a developer needs to know about a page, for the tabs agents work in: everything the console says with its file and
// line, every request from the first byte with its headers and bodies, how the page loads and what is wrong with it, how a
// control gets its looks, and other screens and networks. Recorded from before the page starts, so nothing is missed.
// Loaded by bridge.js, whose cdp, inPage, parseRef and frameSession it uses.
const dev = new Map(); // tab -> { log, net, loads, doc, main, sheets, emu, count }
const LOG_MOST = 500, NET_MOST = 800;
// Runs in a world of its own in every document, before its first script: the long tasks as they come, and since when.
const RECORDER = "if (!globalThis.coflowSince) { globalThis.coflowSince = performance.now(); globalThis.coflowTasks = []; globalThis.coflowWatch = new PerformanceObserver(l => { for (const t of l.getEntries()) coflowTasks.push([t.name, Math.round(t.startTime), Math.round(t.duration)]); }); coflowWatch.observe({ type: 'longtask', buffered: true }); }";
function devOf(tab) {
  if (!dev.has(tab)) dev.set(tab, { log: [], net: [], loads: 0, doc: {}, main: null, sheets: new Map(), emu: {}, count: 0, contexts: new Map() });
  return dev.get(tab);
}
async function watch(tab, session) {
  const to = session ? { tabId: tab, sessionId: session } : { tabId: tab };
  for (const [method, params] of [['Page.enable'], ['Runtime.enable'], ['Log.enable'], ['Network.enable', { maxTotalBufferSize: 30e6, maxResourceBufferSize: 6e6, maxPostDataSize: 65536 }]])
    try { await chrome.debugger.sendCommand(to, method, params || {}); } catch (e) { }
  // Long tasks are only remembered once somebody asked for them, so somebody asks before the page's first script.
  try { await chrome.debugger.sendCommand(to, 'Page.addScriptToEvaluateOnNewDocument', { worldName: 'coflow', runImmediately: true, source: RECORDER }); } catch (e) { }
  if (!session) try { devOf(tab).main = (await chrome.debugger.sendCommand(to, 'Page.getFrameTree')).frameTree.frame.id; } catch (e) { }
}

// ---- secrets stay in the browser: keys, tokens, cookies, passwords and card numbers never leave it ----
const SECRET = /(^|[^a-z])(authorization|cookie|passw(or)?d|passwd|pwd|secret|token|jwt|api[-_]?key|access[-_]?key|private[-_]?key|session([-_]?id)?|sid|csrf|xsrf|signature|sig|hmac|otp|cvv|cvc|card[-_]?number|pan)([^a-z]|$)|token|secret|password|authorization|cookie|api_?key/i;
const HIDDEN = '[hidden]';
// Brave's own blocker, or an extension: nothing is wrong with the site.
const SHIELDED = 'blocked by this browser (Shields or an ad blocker), not a fault of the page';
const cards = (s) => s.replace(/\b(?:\d[ -]?){13,19}\b/g, (m) => { const d = m.replace(/\D/g, ''); let sum = 0; for (let i = 0; i < d.length; i++) { let n = +d[d.length - 1 - i]; if (i % 2) { n *= 2; if (n > 9) n -= 9; } sum += n; } return d.length >= 13 && sum % 10 === 0 ? HIDDEN : m; });
function safeUrl(url) {
  const at = url.indexOf('?');
  if (url.startsWith('data:')) return url.slice(0, 60) + (url.length > 60 ? '...' : '');
  if (at < 0) return url;
  return url.slice(0, at + 1) + url.slice(at + 1).replace(/([^&=#]+)=([^&#]*)/g, (m, k) => { let n = k; try { n = decodeURIComponent(k); } catch (e) { } return SECRET.test(n) || /^(code|key|auth|state|hmac|host)$/i.test(n) ? k + '=' + HIDDEN : m; });
}
const safeHeaders = (h) => Object.fromEntries(Object.entries(h || {}).map(([k, v]) => [k, SECRET.test(k) ? HIDDEN : /^(referer|location)$/i.test(k) ? safeUrl(String(v)) : String(v).slice(0, 300)]));
function safeBody(s) {
  return cards(String(s)
    .replace(/("([^"\\]{1,80})"\s*:\s*)("(?:[^"\\]|\\.)*"|-?\d[\d.]*)/g, (m, a, k) => SECRET.test(k) ? a + '"' + HIDDEN + '"' : m)
    .replace(/(^|&)([^&=\s{}"]{1,80})=([^&\s]*)/g, (m, a, k) => { let n = k; try { n = decodeURIComponent(k); } catch (e) { } return SECRET.test(n) ? a + k + '=' + HIDDEN : m; })
    .replace(/\beyJ[\w-]{10,}\.[\w-]{10,}\.[\w-]+/g, HIDDEN).replace(/\bBearer\s+[\w.~+/=-]{12,}/gi, 'Bearer ' + HIDDEN));
}

// ---- what happens in the tab ----
const place = (f) => f && f.url ? safeUrl(f.url) + ':' + ((f.lineNumber || 0) + 1) + ':' + ((f.columnNumber || 0) + 1) : '';
function worded(a) {
  if (a.value !== undefined) return typeof a.value === 'string' ? a.value : JSON.stringify(a.value);
  if (a.unserializableValue) return a.unserializableValue;
  const p = a.preview;
  if (p && a.subtype !== 'error' && p.properties) {
    const one = (x) => (p.subtype === 'array' ? '' : x.name + ': ') + (x.type === 'string' ? '"' + x.value + '"' : x.value);
    const inside = p.properties.map(one).join(', ') + (p.overflow ? ', ...' : '');
    return p.subtype === 'array' ? '[' + inside + ']' : (p.description && p.description !== 'Object' ? p.description + ' ' : '') + '{' + inside + '}';
  }
  return a.description || a.type;
}
function logged(d, level, text, at, stack, fid) {
  text = safeBody(text).slice(0, 2000);
  level = { warn: 'warning', assert: 'error', verbose: 'debug' }[level] || level;
  const same = d.log.length && d.log[d.log.length - 1];
  if (same && same.level === level && same.text === text && same.at === at && same.load === d.loads && same.fid === fid) { same.n++; return; }
  d.log.push({ level, text, at: at || '', stack: stack || [], n: 1, load: d.loads, fid });
  if (d.log.length > LOG_MOST) d.log.shift();
}
const frames = (t) => ((t && t.callFrames) || []).slice(0, 8).map(f => (f.functionName || '(anonymous)') + ' ' + place(f));
/** Takes one event of the debugger. True when it was one of these. */
function devEvent(tab, session, method, p) {
  const d = devOf(tab), find = () => d.net.findLast(x => x.id === p.requestId);
  // The frame something came from: a script's context says it; else it is the frame this session is for.
  const root = () => session ? ((sessions.get(tab) || new Map()).get(session) || {}).targetId || '' : d.main || '', from = (context) => d.contexts.get((session || '') + '|' + context) || root();
  switch (method) {
    case 'Runtime.consoleAPICalled': {
      if (/^(endGroup|clear|profile|profileEnd)$/.test(p.type)) return true;
      const st = frames(p.stackTrace), top = p.stackTrace && p.stackTrace.callFrames[0];
      logged(d, p.type === 'trace' ? 'log' : p.type, (p.args || []).map(worded).join(' '), place(top), /error|warn|assert|trace/.test(p.type) ? st.slice(0, 6) : [], from(p.executionContextId)); return true;
    }
    case 'Runtime.exceptionThrown': {
      const x = p.exceptionDetails, words = (x.exception && (x.exception.description || worded(x.exception))) || x.text || '';
      // The description of an error holds its stack already, one line for each call.
      const [head, ...rest] = String(words).split('\n    at ');
      logged(d, 'error', (/^Uncaught/.test(x.text || '') ? x.text.replace(/\s*$/, '') + ' ' : '') + head, place(x), rest.length ? rest.slice(0, 8).map(l => safeUrl(l.trim())) : frames(x.stackTrace), from(x.executionContextId)); return true;
    }
    case 'Log.entryAdded': { const e = p.entry; logged(d, e.level, (e.source && e.source !== 'other' ? '(' + e.source + ') ' : '') + e.text, e.url ? safeUrl(e.url) + (e.lineNumber ? ':' + (e.lineNumber + 1) : '') : '', [], (e.networkRequestId && (d.net.findLast(x => x.id === e.networkRequestId) || {}).fid) || root()); return true; }
    case 'Runtime.executionContextCreated': { const c = p.context; if (c.auxData && c.auxData.frameId) d.contexts.set((session || '') + '|' + c.id, c.auxData.frameId); break; }
    case 'Network.requestWillBeSent': {
      const old = find(), again = p.redirectResponse;
      if (old && again) { old.done = true; old.status = again.status; old.type = p.type; old.moved = safeUrl(p.request.url); old.rh = safeHeaders(again.headers); old.ms = Math.round((p.timestamp - old.start) * 1000); }
      const doc = p.type === 'Document' && !session && (!d.main || p.frameId === d.main);
      if (doc && !again) { d.loads++; d.doc = { url: safeUrl(p.request.url) }; d.hard = !!d.hardNext; d.hardNext = false; }
      const by = p.initiator || {}, from = by.stack && by.stack.callFrames.length ? place(by.stack.callFrames[0]) : by.url ? safeUrl(by.url) + (by.lineNumber ? ':' + (by.lineNumber + 1) : '') : '';
      d.net.push({ no: ++d.count, id: p.requestId, session, doc, fid: p.frameId || root(), method: p.request.method, url: safeUrl(p.request.url).slice(0, 1500), type: p.type || 'Other', status: null, start: p.timestamp, load: d.loads, by: from, qh: safeHeaders(p.request.headers), post: p.request.postData ? safeBody(p.request.postData).slice(0, 20000) : '', hasPost: !!p.request.hasPostData });
      if (d.net.length > NET_MOST) d.net.shift();
      return true;
    }
    case 'Network.responseReceived': {
      const r = find(); if (!r) return true; const a = p.response;
      Object.assign(r, { seen: Date.now(), status: a.status, words: a.statusText, mime: a.mimeType, type: p.type || r.type, rh: safeHeaders(a.headers), via: a.fromServiceWorker ? 'service worker' : a.fromDiskCache || a.fromPrefetchCache || r.cached ? 'cache' : '', first: Math.round(a.timing && a.timing.receiveHeadersEnd > 0 ? a.timing.receiveHeadersEnd : (p.timestamp - r.start) * 1000) });
      if (r.doc) d.doc.status = a.status;
      return true;
    }
    case 'Network.dataReceived': { const r = find(); if (r) r.seen = Date.now(); return true; }
    case 'Network.requestServedFromCache': { const r = find(); if (r) { r.cached = true; r.via = 'cache'; } return true; }
    case 'Network.loadingFinished': { const r = find(); if (r) { r.done = true; r.size = p.encodedDataLength; r.ms = Math.round((p.timestamp - r.start) * 1000); } return true; }
    case 'Network.loadingFailed': {
      const r = find(); if (!r) return true;
      Object.assign(r, { done: true, ms: Math.round((p.timestamp - r.start) * 1000), canceled: !!p.canceled, error: p.errorText === 'net::ERR_BLOCKED_BY_CLIENT' ? SHIELDED : p.corsErrorStatus ? 'blocked by CORS: ' + p.corsErrorStatus.corsError + (p.corsErrorStatus.failedParameter ? ' (' + p.corsErrorStatus.failedParameter + ')' : '') : p.blockedReason ? 'blocked: ' + p.blockedReason : p.errorText || 'failed' });
      if (r.doc && !p.canceled) d.doc.error = p.errorText;
      return true;
    }
    case 'Network.webSocketCreated': d.net.push({ no: ++d.count, id: p.requestId, session, method: 'WS', url: safeUrl(p.url), type: 'WebSocket', status: null, start: 0, load: d.loads, by: '', qh: {}, live: true, fid: root() }); return true;
    case 'Network.webSocketHandshakeResponseReceived': { const r = find(); if (r) r.status = p.response.status; return true; }
    case 'Network.webSocketFrameError': { const r = find(); if (r) r.error = p.errorMessage; return true; }
    case 'Network.webSocketClosed': { const r = find(); if (r) { r.live = false; r.done = true; } return true; }
    case 'CSS.styleSheetAdded': d.sheets.set(p.header.styleSheetId, { url: p.header.sourceURL || '', line: p.header.startLine || 0, inline: p.header.isInline }); return true;
    case 'Inspector.targetCrashed': d.doc.error = 'the page crashed'; logged(d, 'error', 'The page crashed (Aw, Snap).', '', []); return true;
  }
  return /^(Runtime\.executionContext|Network|CSS|DOM|Page\.(frame|lifecycle|load|dom|navigated))/.test(method);
}

/**
 * The browser gives the density of a phone (3 dots for a point) to the page but not to a frame of another site in it. An
 * app in the Shopify admin was drawn 148 points wide on a phone of 390. So once such a frame begins, the tab keeps the
 * density of this screen, and only the size, touch and the rest are the phone's.
 */
async function sameDensity(tab) {
  const d = devOf(tab);
  if (!d.metrics || !d.metrics.deviceScaleFactor) return;
  d.metrics.deviceScaleFactor = 0;
  await cdp(tab, 'Emulation.setDeviceMetricsOverride', d.metrics).catch(() => { });
}

/** A frame or worker that begins in a process of its own stands still until it is watched and has the tab's settings. */
async function begun(tab, session, info) {
  const send = (method, params) => chrome.debugger.sendCommand({ tabId: tab, sessionId: session }, method, params || {}).catch(() => { });
  try {
    if (info.type === 'iframe') { await sameDensity(tab); await send('Target.setAutoAttach', { autoAttach: true, waitForDebuggerOnStart: true, flatten: true }); await watch(tab, session); if (devOf(tab).noCache) await uncached(tab, session); }
    await settle(tab, session);
  } finally { await send('Runtime.runIfWaitingForDebugger'); }
}

/**
 * A first visit: no cache and no service worker, for the page and for every frame in it. The browser's own hard reload
 * leaves the frames of other sites their cache.
 */
async function firstVisit(tab, yes) {
  const d = devOf(tab);
  if (!!d.noCache === !!yes) return;
  d.noCache = !!yes;
  for (const [id, v] of [[undefined, { type: 'page' }], ...(sessions.get(tab) || new Map())]) if (v.type === 'page' || v.type === 'iframe') await uncached(tab, id);
}
async function uncached(tab, session) {
  const yes = !!devOf(tab).noCache, to = session ? { tabId: tab, sessionId: session } : { tabId: tab };
  for (const [method, params] of [['Network.setCacheDisabled', { cacheDisabled: yes }], ['Network.setBypassServiceWorker', { bypass: yes }]]) await chrome.debugger.sendCommand(to, method, params).catch(() => { });
}

/** Runs what leads to another page and waits for it: its address, title, and whether the server and the network were fine. */
async function travel(tab, go, ms, first) {
  await attach(tab).catch(() => { });
  await firstVisit(tab, first);
  const d = devOf(tab), before = d.loads;
  // A tab nobody sees is not drawn, and its first content would only "appear" when somebody touched it, seconds later.
  await draw(tab, 40000);
  await go();
  for (let i = 0; i < 20 && d.loads === before; i++) await new Promise(r => setTimeout(r, 40));
  const t = await loaded(tab, ms);
  await draw(tab, 12000);
  return Object.assign(t, d.loads > before ? { status: d.doc.status, error: d.doc.error } : {});
}

// ---- the questions ----
const SLOW_NEVER = /^(WebSocket|EventSource|Ping|Media|Preflight|Prefetch)$/;
// A frame from another site and a worker go on in a process of their own, and their end is told there: they count as come
// once they are there. So does an answer that brought nothing more for a while.
const pending = (tab, d) => {
  const there = new Set(); for (const v of (sessions.get(tab) || new Map()).values()) { there.add(v.targetId); there.add(safeUrl(v.url || '').slice(0, 1500)); }
  return d.net.filter(r => !r.done && !r.error && r.load === d.loads && !SLOW_NEVER.test(r.type) && !r.live && !(r.type === 'Document' && there.has(r.fid)) && !(r.doc === false && there.has(r.url)) && !(r.status !== null && Date.now() - r.seen > 2500));
};
async function idle(tab, ms) {
  const d = devOf(tab), until = Date.now() + Math.min(ms || 10000, 25000); let quiet = 0, calm = 0;
  for (;;) {
    const open = pending(tab, d);
    quiet = open.length ? 0 : quiet || Date.now();
    if (quiet && Date.now() - quiet >= 500) return { idle: true };
    // Many shops measure without end: one or two open requests for a while are as quiet as they get.
    calm = open.length > 2 ? 0 : calm || Date.now();
    const still = () => open.slice(0, 5).map(r => r.method + ' ' + r.url.slice(0, 160));
    if (calm && Date.now() - calm >= 1500) return { idle: true, open: still() };
    if (Date.now() > until) return { idle: false, open: still() };
    await new Promise(r => setTimeout(r, 60));
  }
}
async function request(tab, no, max) {
  const d = devOf(tab), r = d.net.find(x => x.no === +no);
  if (!r) throw new Error('there is no request #' + no + ' (the oldest are dropped): list them again');
  // Answered, but the body is still coming.
  for (let i = 0; i < 40 && r.status !== null && !r.done && !r.error && !r.live; i++) await new Promise(x => setTimeout(x, 100));
  const out = { no: r.no, method: r.method, url: r.url, type: r.type, status: r.status, words: r.words, error: r.error, moved: r.moved, by: r.by, via: r.via, ms: r.ms, first: r.ms === undefined ? r.first : Math.min(r.first, r.ms), size: r.size, mime: r.mime, asked: r.qh, answered: r.rh, post: r.post };
  if (!out.post && r.hasPost) try { out.post = safeBody((await cdp(tab, 'Network.getRequestPostData', { requestId: r.id }, r.session)).postData).slice(0, 20000); } catch (e) { }
  if (r.done && !r.error && !r.moved && r.method !== 'WS') try {
    const b = await cdp(tab, 'Network.getResponseBody', { requestId: r.id }, r.session), text = /json|text|javascript|xml|html|css|svg|graphql|x-www-form/i.test(r.mime || '');
    if (!text) out.binary = Math.round(b.body.length * (b.base64Encoded ? 0.75 : 1));
    else { const s = safeBody(b.base64Encoded ? new TextDecoder().decode(Uint8Array.from(atob(b.body), c => c.charCodeAt(0))) : b.body); out.whole = s.length; out.body = s.slice(0, max || 4000); }
  } catch (e) { out.gone = true; }
  return out;
}

/** Looks at one document, from inside it. Runs in the page and in each of its frames. */
async function lookAt() {
  // The browser writes a long task down a moment after it ended. A look right at the end of loading would miss the longest.
  const end = () => (performance.getEntriesByType('navigation')[0] || {}).loadEventEnd || 0;
  for (let i = 0; i < 4 && performance.now() - end() < 500; i++) await new Promise(r => setTimeout(r, 300));
  const got = {}, watchFor = (type) => { try { const o = new PerformanceObserver((l) => { got[type] = (got[type] || []).concat(l.getEntries()); }); o.observe({ type, buffered: true }); return o; } catch (e) { return null; } };
  const all = ['largest-contentful-paint', 'layout-shift', 'longtask', 'paint'].map(watchFor);
  await new Promise(r => setTimeout(r, 150)); for (const o of all) if (o) { for (const e of o.takeRecords()) (got[e.entryType] = got[e.entryType] || []).push(e); o.disconnect(); }
  const nav = performance.getEntriesByType('navigation')[0] || {}, lcp = (got['largest-contentful-paint'] || []).at(-1), fcp = (got.paint || []).find(p => p.name === 'first-contentful-paint');
  const tag = (e) => { if (!e || !e.tagName) return ''; const c = typeof e.className === 'string' ? e.className.trim().split(/\s+/).slice(0, 2).filter(Boolean).map(x => '.' + x).join('') : ''; return e.tagName.toLowerCase() + (e.id ? '#' + e.id : '') + c; };
  // Layout shift as Google counts it: the worst burst, bursts at most 5 s long with less than 1 s between shifts.
  let cls = 0, burst = 0, start = 0, last = 0; const moved = new Map();
  for (const s of got['layout-shift'] || []) { if (s.hadRecentInput) continue; if (s.startTime - last > 1000 || s.startTime - start > 5000) { burst = 0; start = s.startTime; } burst += s.value; last = s.startTime; cls = Math.max(cls, burst); for (const x of s.sources || []) if (x.node) moved.set(tag(x.node), (moved.get(tag(x.node)) || 0) + s.value); }
  // Work of this document only: a frame that shares the processor thread is told apart by name, and counted in its own report.
  const own = (got.longtask || []).filter(t => !/descendant|ancestor|cross-origin|multiple/.test(t.name));
  const vis = (e) => { const r = e.getBoundingClientRect(); return r.width > 0 && r.height > 0 && getComputedStyle(e).visibility !== 'hidden'; };
  // Web components keep their controls in a tree of their own.
  const deep = (q, root = document, to = []) => { for (const e of root.querySelectorAll('*')) { if (e.matches(q)) to.push(e); if (e.shadowRoot) deep(q, e.shadowRoot, to); } return to; };
  const imgs = [...document.images], wide = [], ids = {}, over = document.documentElement.scrollWidth - innerWidth;
  if (over > 1 && document.body) for (const e of document.body.querySelectorAll('*')) { const r = e.getBoundingClientRect(); if (r.right > innerWidth + 1 && r.width > 0 && !wide.some(w => w[0].contains(e))) wide.push([e, Math.round(r.right - innerWidth)]); if (wide.length >= 5) break; }
  for (const e of document.querySelectorAll('[id]')) ids[e.id] = (ids[e.id] || 0) + 1;
  const words = (s) => (s || '').replace(/\s+/g, ' ').trim();
  const by = (e) => (e.getAttribute('aria-labelledby') || '').split(/\s+/).map(i => i && (e.getRootNode().getElementById ? e.getRootNode().getElementById(i) : null)).map(x => x ? x.textContent : '').join(' ');
  const labelled = (e) => words([...(e.labels || [])].map(l => l.textContent).join(' ')) || words(e.getAttribute('aria-label')) || words(by(e)) || words(e.title);
  // The same name a screen reader says: text, the alt of a picture, the title of a drawing, or words a component passes in.
  const called = (e) => labelled(e) || words(e.innerText) || words(e.textContent && !e.querySelector('style,script') ? e.textContent : '') || words([...e.querySelectorAll('img[alt],[aria-label],svg title')].map(x => x.getAttribute('alt') || x.getAttribute('aria-label') || x.textContent).join(' ')) || words([...e.querySelectorAll('slot')].map(s => s.assignedNodes({ flatten: true }).map(n => n.textContent + ' ' + (n.getAttribute && (n.getAttribute('alt') || n.getAttribute('aria-label')) || '')).join(' ')).join(' ')) || (() => { const h = e.getRootNode().host; return h ? words(h.getAttribute('aria-label') || h.getAttribute('accessibilitylabel') || h.getAttribute('label')) : ''; })();
  const near = (e) => { const r = e.getBoundingClientRect(), h = e.getRootNode().host, path = []; for (let p = e.parentElement || h; p && path.length < 2; p = p.parentElement) if (tag(p)) path.push(tag(p)); return tag(e) + (h ? ' in ' + tag(h) : '') + ', at ' + Math.round(r.x) + ',' + Math.round(r.y) + (path.length ? ', inside ' + path.join(' < ') : ''); };
  const list = (a, f) => ({ count: a.length, first: a.slice(0, 5).map(f) }), hidden = (e) => !!(e.closest('[aria-hidden=true]'));
  const meta = (n) => (document.querySelector('meta[name="' + n + '"]') || {}).content || '';
  return {
    title: document.title, url: location.href, ready: document.readyState === 'complete', began: performance.timeOrigin, size: [innerWidth, innerHeight], lang: document.documentElement.lang, viewport: meta('viewport'), description: meta('description').length, canonical: (document.querySelector('link[rel=canonical]') || {}).href || '', robots: meta('robots'), quirks: document.compatMode !== 'CSS1Compat',
    h1: document.querySelectorAll('h1').length, elements: document.getElementsByTagName('*').length, screen: innerWidth + ' by ' + innerHeight,
    ttfb: Math.round(nav.responseStart || 0), fcp: fcp ? Math.round(fcp.startTime) : null, lcp: lcp ? Math.round(lcp.startTime) : null, lcpWhat: lcp ? tag(lcp.element) + (lcp.url ? ' ' + lcp.url.slice(0, 160) : '') : '', opened: performance.timing ? performance.timing.domLoading - performance.timing.navigationStart : 0, dom: Math.round(nav.domContentLoadedEventEnd || 0), load: Math.round(nav.loadEventEnd || 0),
    cls: Math.round(cls * 1000) / 1000, moved: [...moved].sort((a, b) => b[1] - a[1]).slice(0, 3).map(m => m[0]), blocked: Math.round(own.reduce((a, t) => a + Math.max(0, t.duration - 50), 0)), longest: Math.round(Math.max(0, ...own.map(t => t.duration))),
    broken: list(imgs.filter(i => i.complete && !i.naturalWidth && (i.currentSrc || i.src)), i => (i.currentSrc || i.src).slice(0, 160)),
    noAlt: list(imgs.filter(i => !i.hasAttribute('alt')), i => (i.currentSrc || i.src).slice(0, 120)),
    big: list(imgs.filter(i => vis(i) && i.naturalWidth > 200 && !/\.svg([?#]|$)|^data:image\/svg/i.test(i.currentSrc || i.src) && i.naturalWidth > 2 * i.getBoundingClientRect().width * devicePixelRatio), i => i.naturalWidth + ' px wide, shown at ' + Math.round(i.getBoundingClientRect().width) + ': ' + (i.currentSrc || i.src).slice(0, 120)),
    noLabel: list(deep('input:not([type=hidden]):not([type=submit]):not([type=button]),select,textarea').filter(e => vis(e) && !hidden(e) && !labelled(e) && !words(e.placeholder) && !called(e)), near),
    noName: list(deep('button,a[href],[role=button],[role=link],[role=tab],[role=menuitem]').filter(e => vis(e) && !hidden(e) && !called(e)), near),
    twice: list(Object.keys(ids).filter(i => ids[i] > 1), i => '#' + i + ' x' + ids[i]), over: over > 1 ? over : 0, wide: wide.map(([e, by]) => tag(e) + ' by ' + by + ' px'),
    mixed: location.protocol === 'https:' ? list([...document.querySelectorAll('img[src^="http:"],script[src^="http:"],iframe[src^="http:"],link[href^="http:"][rel=stylesheet]')], e => (e.src || e.href).slice(0, 120)) : { count: 0, first: [] },
  };
}

/** The browser's own number of a frame (as in f7e12) -> the debugger's, matched by address, in the page's order. */
async function frameNumbers(tab) {
  const known = [], walk = (t, session) => { known.push({ id: t.frame.id, session, url: (t.frame.url || '').split('#')[0] }); for (const c of t.childFrames || []) walk(c, session); };
  for (const [id, v] of [[undefined, { type: 'page' }], ...(sessions.get(tab) || new Map())]) if (v.type === 'page' || v.type === 'iframe') try { walk((await cdp(tab, 'Page.getFrameTree', {}, id)).frameTree, id); } catch (e) { }
  const to = new Map([[0, { id: devOf(tab).main }]]);
  for (const f of await chrome.webNavigation.getAllFrames({ tabId: tab }) || []) if (f.frameId) { const i = known.findIndex(k => k.url === f.url.split('#')[0] && k.id !== devOf(tab).main); if (i >= 0) to.set(f.frameId, known.splice(i, 1)[0]); }
  return to;
}

/** What the recorder of a frame wrote down: [name, start, length] of each long task, and since when it ran. */
async function recorded(tab, frameId, session) {
  try {
    const { executionContextId: contextId } = await cdp(tab, 'Page.createIsolatedWorld', { frameId, worldName: 'coflow' }, session);
    return (await cdp(tab, 'Runtime.evaluate', { contextId, returnByValue: true, expression: "({ since: globalThis.coflowSince ?? null, tasks: globalThis.coflowTasks || [] })" }, session)).result.value;
  } catch (e) { return null; }
}

/** One look at everything that is usually wrong with a page, and with every app in a frame of it. */
async function check(tab) {
  const d = devOf(tab), seen = await inFrames(tab, lookAt, []), numbers = await frameNumbers(tab), page = (seen.find(f => f.frameId === 0) || { result: null }).result;
  // Blocking from the recorder. One that came after the first scripts missed something: then it is not measured, never 0.
  for (const f of seen) {
    const n = numbers.get(f.frameId), was = n && n.id && await recorded(tab, n.id, n.session); f.result.since = was ? was.since : null; f.result.tasks = was ? was.tasks : [];
    if (!was || was.since === null || was.since - f.result.opened > 60) { f.result.blocked = null; f.result.longest = null; continue; }
    const own = was.tasks.filter(t => !/descendant|ancestor|cross-origin|multiple/.test(t[0])); f.result.blocked = own.reduce((a, t) => a + Math.max(0, t[2] - 50), 0); f.result.longest = Math.max(0, ...own.map(t => t[2]));
  }
  if (!page) throw new Error('the page cannot be looked at now: it is still loading, or it is a page of the browser itself');
  const line = (r) => '#' + r.no + ' ' + (r.error || r.status) + ' ' + r.method + ' ' + r.url.slice(0, 200), wrong = (r) => (r.error && !r.canceled) || r.status >= 400;
  const every = d.net.filter(r => r.load === d.loads), waits = new Set(pending(tab, d));
  // What came from one frame: its own requests and its own console.
  const traffic = (fits) => {
    const all = every.filter(r => fits(r.fid)), mine = all.filter(r => r.error !== SHIELDED), sizes = {}, logs = d.log.filter(l => l.load === d.loads && fits(l.fid) && !/ERR_BLOCKED_BY_CLIENT/.test(l.text)), errors = logs.filter(l => l.level === 'error');
    for (const r of mine) { sizes[r.type] = sizes[r.type] || { n: 0, size: 0 }; sizes[r.type].n++; sizes[r.type].size += r.size || 0; }
    return {
      sizes, requests: mine.length, shielded: all.length - mine.length, cached: d.hard ? 0 : mine.filter(r => r.via === 'cache').length, waiting: mine.filter(r => waits.has(r)).length,
      failed: { count: mine.filter(wrong).length, first: mine.filter(wrong).slice(0, 8).map(line) },
      slow: mine.filter(r => r.ms > 1000 && !SLOW_NEVER.test(r.type)).sort((a, b) => b.ms - a.ms).slice(0, 5).map(r => '#' + r.no + ' ' + r.ms + ' ms ' + r.url.slice(0, 160)),
      heavy: mine.filter(r => r.size > 100000).sort((a, b) => b.size - a.size).slice(0, 5).map(r => '#' + r.no + ' ' + Math.round(r.size / 1000) + ' kB ' + r.type + ' ' + r.url.slice(0, 160)),
      errors: { count: errors.reduce((a, l) => a + l.n, 0), first: errors.slice(0, 6).map(l => l.text.slice(0, 300) + (l.at ? ' (' + l.at + ')' : '')) },
      warnings: logs.filter(l => l.level === 'warning').reduce((a, l) => a + l.n, 0),
    };
  };
  // A frame somebody can see is reported by itself. Small and empty ones (measuring, sign-in) are the page's business.
  const others = seen.filter(f => f.frameId).map(f => Object.assign(f.result, { ref: 'f' + f.frameId, fid: (numbers.get(f.frameId) || {}).id })), shown = others.filter(f => f.size[0] >= 200 && f.size[1] >= 120 && /^https?:/.test(f.url) && (f.elements > 8 || !f.ready)), named = new Set(shown.map(f => f.fid).filter(Boolean));
  const frames = shown.sort((a, b) => b.size[0] * b.size[1] - a.size[0] * a.size[1]).slice(0, 6).map(f => {
    const doc = every.findLast(r => r.fid === f.fid && r.type === 'Document');
    return Object.assign(f, f.fid ? traffic(id => id === f.fid) : {}, { url: safeUrl(f.url), after: Math.round(f.began - page.began), status: doc && doc.status, error: doc && doc.error, unmatched: !f.fid });
  });
  return Object.assign(page, traffic(id => !named.has(id)), { url: safeUrl(page.url), status: d.doc.status, error: d.doc.error, emu: d.emu.name || '', frames, small: others.length - frames.length });
}

// ---- other screens, networks and settings, in this tab only ----
const SCREENS = { phone: [390, 844, 3, true], android: [412, 915, 2.625, true], small_phone: [360, 640, 2, true], tablet: [820, 1180, 2, true], laptop: [1366, 768, 1, false], desktop: [1920, 1080, 1, false] };
// As Chrome DevTools has them: latency in ms, down and up in bytes a second.
const NETS = { offline: [true, 0, 0, 0], slow_3g: [false, 2000, 50000, 50000], fast_3g: [false, 562, 180000, 84375], slow_4g: [false, 562, 180000, 84375], fast_4g: [false, 165, 1012500, 168750] };
/** The tab's settings in one more process of its page. What does not exist there (a worker has no screen) is left out. */
async function settle(tab, session) {
  for (const [method, params] of devOf(tab).settings || []) await chrome.debugger.sendCommand({ tabId: tab, sessionId: session }, method, params).catch((e) => { devOf(tab).refused = method + ': ' + String(e && e.message || e).slice(0, 120); });
}
async function emulate(tab, m) {
  const d = devOf(tab), e = m.reset ? {} : Object.assign({}, d.emu), said = [];
  for (const k of ['screen', 'width', 'height', 'network', 'cpu', 'colors', 'motion', 'print', 'timezone', 'locale']) if (m[k] !== undefined && m[k] !== null) e[k] = m[k];
  if (m.screen) { delete e.width; delete e.height; }
  if (e.screen && !SCREENS[e.screen] && e.screen !== 'off') throw new Error('screens: ' + Object.keys(SCREENS).join(', ') + ', or off');
  if (e.network && !NETS[e.network] && e.network !== 'off') throw new Error('networks: ' + Object.keys(NETS).join(', ') + ', or off');
  const s = SCREENS[e.screen] || (e.width ? [e.width, e.height || 800, 1, e.width < 600] : null);
  if (s) {
    d.metrics = { width: s[0], height: s[1], deviceScaleFactor: s[2], mobile: s[3], screenWidth: s[0], screenHeight: s[1] };
    // A frame of another site never gets a pixel density of its own: it would shrink by the difference. See sameDensity.
    if ([...(sessions.get(tab) || new Map()).values()].some(v => v.type === 'iframe')) d.metrics.deviceScaleFactor = 0;
    await cdp(tab, 'Emulation.setDeviceMetricsOverride', d.metrics);
    said.push(s[0] + ' by ' + s[1] + (s[3] ? ' (phone or tablet, touch)' : ''));
  } else { d.metrics = null; await cdp(tab, 'Emulation.clearDeviceMetricsOverride'); }
  const phone = !!(s && s[3]), n = NETS[e.network] || [false, 0, -1, -1], features = [];
  if (NETS[e.network]) said.push('network ' + e.network);
  if (e.cpu > 1) said.push('processor ' + e.cpu + ' times slower');
  if (e.colors && e.colors !== 'off') { features.push({ name: 'prefers-color-scheme', value: e.colors }); said.push(e.colors + ' colors'); }
  if (e.motion === 'reduce') { features.push({ name: 'prefers-reduced-motion', value: 'reduce' }); said.push('reduced motion'); }
  if (e.print) said.push('as printed'); if (e.timezone) said.push(e.timezone); if (e.locale) said.push(e.locale);
  const ua = navigator.userAgent.replace(/\([^)]*\)/, '(Linux; Android 10; K)').replace(/(Chrome\/[\d.]+)/, '$1 Mobile');
  // Every process of the page gets these: an app in a frame of another site runs in one of its own, and would stay fast.
  d.settings = [
    ['Emulation.setTouchEmulationEnabled', phone ? { enabled: true, maxTouchPoints: 5 } : { enabled: false }],
    ['Emulation.setUserAgentOverride', phone ? { userAgent: ua, platform: 'Linux armv81' } : { userAgent: '' }],
    ['Network.emulateNetworkConditions', { offline: n[0], latency: n[1], downloadThroughput: n[2], uploadThroughput: n[3] }],
    ['Emulation.setCPUThrottlingRate', { rate: Math.min(20, Math.max(1, e.cpu || 1)) }],
    ['Emulation.setEmulatedMedia', { media: e.print ? 'print' : '', features }],
    ['Emulation.setTimezoneOverride', { timezoneId: e.timezone || '' }],
    ['Emulation.setLocaleOverride', e.locale ? { locale: e.locale } : {}],
  ];
  for (const [method, params] of d.settings) await cdp(tab, method, params).catch((x) => { if (method !== 'Emulation.setLocaleOverride') throw x; });
  for (const id of (sessions.get(tab) || new Map()).keys()) await settle(tab, id);
  d.emu = Object.assign(e, { name: said.join(', ') });
  return d.emu.name || 'as the browser is';
}

/** Why a control looks and behaves as it does: its HTML, place, the rules that style it with their files, and what listens. */
async function inspect(tab, m) {
  const at = m.ref ? parseRef(m.ref) : { frame: 0 }, session = at.frame ? await frameSession(tab, at.frame) : null, send = (method, params) => cdp(tab, method, params, session || undefined);
  if (at.frame && !session) throw new Error('that frame shares the page: give a selector and leave the ref out');
  const find = m.ref ? "(() => { const q = '[data-coflow-ref=\"" + at.ref + "\"]', deep = r => { const x = r.querySelector(q); if (x) return x; for (const e of r.querySelectorAll('*')) if (e.shadowRoot) { const y = deep(e.shadowRoot); if (y) return y; } return null; }; return deep(document); })()" : 'document.querySelector(' + JSON.stringify(String(m.selector)) + ')';
  const got = await send('Runtime.evaluate', { expression: find, objectGroup: 'coflow' });
  if (got.exceptionDetails) throw new Error('that selector is not valid: ' + (got.exceptionDetails.exception || {}).description);
  const id = got.result.objectId; if (!id) throw new Error('nothing on the page is ' + (m.ref || m.selector) + ' now');
  const call = async (fn, arg) => (await send('Runtime.callFunctionOn', { objectId: id, functionDeclaration: fn, arguments: arg === undefined ? [] : [{ value: arg }], returnByValue: true })).result.value;
  const out = await call(`function (wanted) {
    const r = this.getBoundingClientRect(), s = getComputedStyle(this), mid = document.elementFromPoint(r.x + r.width / 2, r.y + r.height / 2), short = (e) => e ? e.tagName.toLowerCase() + (e.id ? '#' + e.id : '') + (typeof e.className === 'string' && e.className ? '.' + e.className.trim().split(/\\s+/).slice(0, 3).join('.') : '') : 'nothing';
    const c = this.cloneNode(true); for (const p of [c, ...c.querySelectorAll('*')]) { p.removeAttribute('data-coflow-ref'); if (p.matches('input[type=password]')) p.removeAttribute('value'); }
    const names = wanted && wanted.length ? wanted : ['display', 'position', 'z-index', 'width', 'height', 'margin', 'padding', 'border', 'font-family', 'font-size', 'font-weight', 'line-height', 'color', 'background-color', 'opacity', 'visibility', 'overflow', 'pointer-events', 'cursor', 'flex', 'gap', 'align-items', 'justify-content', 'grid-template-columns', 'transform'];
    const dull = /^(none|normal|auto|visible|static|0px|0px none .*|rgba\\(0, 0, 0, 0\\)|0 1 auto|1)$/;
    const why = []; if (s.display === 'none') why.push('display: none'); if (s.visibility === 'hidden') why.push('visibility: hidden'); if (+s.opacity === 0) why.push('opacity: 0'); if (!r.width || !r.height) why.push('no size'); if (this.disabled) why.push('disabled'); if (s.pointerEvents === 'none') why.push('pointer-events: none');
    if (r.width && r.height && (r.bottom < 0 || r.top > innerHeight || r.right < 0 || r.left > innerWidth)) why.push('outside the screen, scroll to it'); else if (mid && r.width && !this.contains(mid) && !mid.contains(this)) why.push('covered by ' + short(mid));
    const path = []; for (let e = this.parentElement; e && path.length < 6; e = e.parentElement) path.push(short(e));
    return { html: c.outerHTML.slice(0, 1500), box: [r.x, r.y, r.width, r.height].map(Math.round), why, path, styles: Object.fromEntries(names.map(n => [n, s.getPropertyValue(n)]).filter(([n, v]) => v && (wanted && wanted.length || !dull.test(v)))) };
  }`, m.styles || []);
  out.html = safeBody(out.html);
  try {
    await send('DOM.enable'); await send('DOM.getDocument', { depth: 0 }); await send('CSS.enable');
    const { nodeId } = await send('DOM.requestNode', { objectId: id }), css = await send('CSS.getMatchedStylesForNode', { nodeId }), d = devOf(tab);
    const said = (style) => style.cssProperties.filter(p => !p.implicit && !p.disabled && p.value && (p.range || p.text || !style.styleSheetId)).map(p => p.name + ': ' + p.value + (p.important && !/!important/.test(p.value) ? ' !important' : '')).join('; ').slice(0, 400);
    out.rules = (css.matchedCSSRules || []).map(x => x.rule).filter(r => r.origin === 'regular').reverse().slice(0, 14).map(r => {
      const h = d.sheets.get(r.styleSheetId) || {}, line = r.style.range ? r.style.range.startLine + 1 + (h.inline ? h.line : 0) : 0;
      return r.selectorList.text.slice(0, 160) + ' { ' + said(r.style) + ' }' + (r.media && r.media.length ? ' @media ' + r.media.map(x => x.text).join(', ') : '') + '  ' + (h.url ? safeUrl(h.url) + (line ? ':' + line : '') : 'in a script');
    });
    if (css.inlineStyle && css.inlineStyle.cssProperties.length) out.rules.unshift('style="" { ' + said(css.inlineStyle) + ' }');
  } catch (e) { out.rulesError = String(e && e.message || e).slice(0, 200); } finally { await send('CSS.disable').catch(() => { }); await send('DOM.disable').catch(() => { }); }
  try { out.listens = (await send('DOMDebugger.getEventListeners', { objectId: id, depth: 1 })).listeners.map(l => l.type + (l.once ? ' once' : '') + (l.passive ? ' passive' : '') + (l.handler && l.handler.description ? ': ' + l.handler.description.replace(/\s+/g, ' ').slice(0, 120) : '')).slice(0, 12); } catch (e) { out.listens = []; }
  await send('Runtime.releaseObjectGroup', { objectGroup: 'coflow' }).catch(() => { });
  return out;
}
