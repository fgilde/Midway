// Development stand-in for Midway.Server: implements docs/spec/contract.md with fake traffic, so the
// UI can be built and screenshotted before the real server exists. Not shipped.
//   node scripts/mock-server.mjs            → http://localhost:4180 (serves dist/ too, if built)
//   MOCK_AUTH=1 node scripts/mock-server.mjs → requires sign-in (admin/admin, editor/editor, viewer/viewer)
//   MOCK_RATE=50 → exchanges per second (default ~1)
import http from "node:http";
import fs from "node:fs";
import path from "node:path";
import crypto from "node:crypto";

const PORT = Number(process.env.PORT ?? 4180);
const AUTH = process.env.MOCK_AUTH === "1";
const RATE = Number(process.env.MOCK_RATE ?? 1);
const DIST = path.resolve(import.meta.dirname, "../dist");

/* ---------------- state ---------------- */
let settings = { maxExchanges: 5000, maxBodyBytes: 2097152, breakAll: false, breakpointTimeoutSeconds: 120, ignoreUpstreamCertificateErrors: true, recording: true };
let listeners = process.env.MOCK_EMPTY ? [] : [
  { id: "api", name: "api", mode: "reverse", port: 9001, bind: "0.0.0.0", target: "http://localhost:5123", running: true, source: "config", error: null },
  { id: "payments", name: "payments", mode: "reverse", port: 9002, bind: "0.0.0.0", target: "https://payments.internal:7443", running: true, source: "config", error: null },
  { id: "proxy", name: "proxy", mode: "forward", port: 8888, bind: "127.0.0.1", running: true, source: "user", error: null, decryptHttps: true },
  { id: "hooks", name: "hooks", mode: "capture", port: 9100, bind: "0.0.0.0", running: false, source: "user", error: "Port 9100 is already in use", response: { status: 200, contentType: "application/json", body: '{"ok":true}', headers: [] } },
];
let rules = [
  { id: "r1", name: "Pause order creation", enabled: false, when: "POST /orders/**", stop: false, source: "user", hits: 3, actions: [{ type: "breakpoint", on: "request" }] },
  { id: "r2", name: "Fake 503 for payments", enabled: true, when: "listener:payments and path:/charges/**", stop: true, source: "config", hits: 12, actions: [{ type: "setStatus", status: 503 }, { type: "tag", label: "chaos", color: "#f87171" }] },
  { id: "r3", name: "Slow users", enabled: true, when: "path:/users/** duration>500ms", stop: false, source: "user", hits: 0, actions: [{ type: "delay", ms: 1500 }, { type: "setHeader", name: "X-Debug", value: "1" }, { type: "tag", label: "slow", color: "#f59f00" }] },
];
const exchanges = new Map(); // id -> detail
let nextId = 1;
const paused = new Map(); // id -> resolve
const sessions = new Map(); // token -> {user, role}
const USERS = { admin: "admin", editor: "editor", viewer: "viewer" };

/* ---------------- SSE ---------------- */
const clients = new Set();
function emit(type, data) {
  const msg = `event: ${type}\ndata: ${JSON.stringify(data)}\n\n`;
  for (const c of clients) c.write(msg);
}
setInterval(() => { for (const c of clients) c.write(": ping\n\n"); }, 15000);

/* ---------------- expression language ---------------- */
const FIELDS = [
  ["method", ["m"], "text", false, "Request method", "method:POST"],
  ["url", [], "text", false, "Upstream URL", "url:*stripe*"],
  ["host", [], "text", false, "Upstream host[:port]", "host:localhost:5123"],
  ["path", ["p"], "text", false, "Request path (glob)", "path:/orders/**"],
  ["query", [], "text", false, "Raw query string", "query:page=2"],
  ["q", ["query."], "text", true, "Query parameter", "q.page:2"],
  ["h", ["header.", "req.h."], "text", true, "Request header", "h.x-tenant:acme"],
  ["rh", ["res.h.", "resheader."], "text", true, "Response header", "rh.content-type:json"],
  ["status", ["s"], "status", false, "Response status", "status:5xx"],
  ["body", ["req.body"], "text", false, "Request body text", "body:sku"],
  ["resbody", ["res.body"], "text", false, "Response body text", "resbody:error"],
  ["json", ["req.json."], "json", true, "Value in the request JSON", "json.order.total>100"],
  ["resjson", ["res.json."], "json", true, "Value in the response JSON", "resjson.error.code:E42"],
  ["duration", ["d", "time"], "duration", false, "Total duration", "duration>1s"],
  ["size", ["req.size"], "size", false, "Request body size", "size>10kb"],
  ["ressize", ["res.size"], "size", false, "Response body size", "ressize>1mb"],
  ["type", ["ct", "res.type"], "text", false, "Response content type", "type:json"],
  ["reqtype", ["req.type"], "text", false, "Request content type", "reqtype:multipart"],
  ["listener", ["l", "route"], "text", false, "Listener id", "listener:api"],
  ["client", [], "text", false, "Client IP", "client:172.17.*"],
  ["scheme", [], "text", false, "http / https / ws / wss", "scheme:https"],
  ["kind", [], "text", false, "http / websocket / tunnel", "kind:websocket"],
  ["state", [], "text", false, "Exchange state", "state:failed"],
  ["tag", [], "text", false, "Any tag", "tag:slow"],
  ["error", [], "text", false, "Error message", "error:refused"],
  ["trace", [], "text", false, "Trace id", "trace:4bf92f*"],
];
const OPS = {
  text: [":", "=", "!=", "~"], status: [":", "=", "!=", ">", ">=", "<", "<="], json: [":", "=", "!=", ">", ">=", "<", "<=", "~"],
  duration: [">", ">=", "<", "<=", "=", "!="], size: [">", ">=", "<", "<=", "=", "!="],
};
const fieldInfo = FIELDS.map(([name, aliases, type, hasKey, description, example]) => ({ name, aliases, type, hasKey, description, example, ops: OPS[type] }));
const METHODS = new Set(["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"]);

function resolveField(raw) {
  const f = raw.toLowerCase();
  for (const [name, aliases, , hasKey] of FIELDS) {
    if (!hasKey && (f === name || aliases.includes(f))) return { field: name, key: null };
    if (hasKey) for (const p of [name + ".", ...aliases.filter(a => a.endsWith("."))])
      if (f.startsWith(p) && f.length > p.length) return { field: name, key: raw.slice(p.length) };
  }
  return null;
}

function lex(text) {
  const toks = [];
  let i = 0;
  while (i < text.length) {
    const c = text[i];
    if (/\s/.test(c)) { i++; continue; }
    if (c === "(" || c === ")") { toks.push({ t: c, pos: i }); i++; continue; }
    if (text.startsWith("&&", i) || text.startsWith("||", i)) { toks.push({ t: text.slice(i, i + 2) === "&&" ? "and" : "or", pos: i }); i += 2; continue; }
    const start = i;
    let word = "", quoted = false;
    while (i < text.length && !/[\s()]/.test(text[i])) {
      if (text[i] === '"') {
        quoted = true;
        const end = text.indexOf('"', i + 1);
        if (end < 0) throw { message: "Unterminated quote", position: i };
        word += text.slice(i + 1, end); i = end + 1;
      } else word += text[i++];
    }
    const low = word.toLowerCase();
    if (!quoted && (low === "and" || low === "or" || low === "not")) toks.push({ t: low, pos: start });
    else toks.push({ t: "word", v: word, raw: text.slice(start, i), quoted, pos: start });
  }
  return toks;
}

function parse(text) {
  const warnings = [];
  const toks = lex(text);
  let p = 0;
  const peek = () => toks[p];
  function or() {
    const kids = [and()];
    while (peek()?.t === "or") { p++; kids.push(and()); }
    return kids.length === 1 ? kids[0] : { type: "or", children: kids };
  }
  function and() {
    const kids = [unary()];
    while (peek() && peek().t !== "or" && peek().t !== ")") { if (peek().t === "and") p++; kids.push(unary()); }
    return kids.length === 1 ? kids[0] : { type: "and", children: kids };
  }
  function unary() {
    const tk = peek();
    if (!tk) throw { message: "Expression ends too early", position: text.length };
    if (tk.t === "not") { p++; return { type: "not", child: unary() }; }
    if (tk.t === "word" && !tk.quoted && (tk.v.startsWith("!") || tk.v.startsWith("-")) && tk.v.length > 1) {
      p++; toks.splice(p, 0, { ...tk, v: tk.v.slice(1), raw: tk.raw.slice(1), pos: tk.pos + 1 });
      return { type: "not", child: unary() };
    }
    if (tk.t === "(") {
      p++; const e = or();
      if (peek()?.t !== ")") throw { message: "Missing )", position: peek()?.pos ?? text.length };
      p++; return e;
    }
    if (tk.t === ")") throw { message: "Unexpected )", position: tk.pos };
    if (tk.t !== "word") throw { message: `Unexpected '${tk.t}'`, position: tk.pos };
    p++;
    if (!tk.quoted && METHODS.has(tk.v) && peek()?.t === "word" && peek().v.startsWith("/")) {
      const pathTok = toks[p++];
      return { type: "and", children: [{ type: "cond", field: "method", key: null, op: ":", value: tk.v }, { type: "cond", field: "path", key: null, op: ":", value: pathTok.v }] };
    }
    const m = /^([a-zA-Z][\w.\-[\]]*?)(>=|<=|!=|:|=|>|<|~)(.*)$/s.exec(tk.quoted ? "" : tk.raw);
    if (m) {
      const f = resolveField(m[1]);
      if (f) {
        let value = m[3];
        if (value.startsWith('"') && value.endsWith('"') && value.length > 1) value = value.slice(1, -1);
        if (value === "") throw { message: `Missing value after '${m[1]}${m[2]}'`, position: tk.pos + m[1].length + m[2].length };
        return { type: "cond", field: f.field, key: f.key, op: m[2], value };
      }
      warnings.push(`'${m[1]}' is not a field — searched as text`);
    }
    return { type: "text", value: tk.v };
  }
  if (!text.trim()) return { ok: true, ast: null, normalized: "", error: null, warnings };
  try {
    const ast = or();
    if (p < toks.length) throw { message: `Unexpected '${toks[p].raw ?? toks[p].t}'`, position: toks[p].pos };
    return { ok: true, ast, normalized: format(ast), error: null, warnings };
  } catch (e) {
    if (e instanceof Error) throw e;
    return { ok: false, ast: null, normalized: null, error: e, warnings };
  }
}

const quote = v => (/^[^\s()"]+$/.test(v) && !/^(and|or|not)$/i.test(v) ? v : `"${v.replace(/"/g, "")}"`);
function format(n, parent) {
  if (!n) return "";
  switch (n.type) {
    case "cond": return `${n.field}${n.key ? "." + n.key : ""}${n.op}${quote(n.value)}`;
    case "text": return quote(n.value);
    case "not": return `not ${n.child.type === "and" || n.child.type === "or" ? `(${format(n.child)})` : format(n.child)}`;
    case "and": { const s = n.children.map(c => format(c, "and")).join(" "); return parent === "not" ? `(${s})` : s; }
    case "or": { const s = n.children.map(c => format(c, "or")).join(" or "); return parent === "and" ? `(${s})` : s; }
  }
}

const glob = (pattern, s) => new RegExp("^" + pattern.replace(/[.+^${}()|[\]\\]/g, "\\$&").replace(/\*\*/g, "§§").replace(/\*/g, "[^/]*").replace(/§§/g, ".*").replace(/\?/g, ".") + "$", "i").test(s);
const unit = (v, type) => {
  const m = /^([\d.]+)\s*(ms|s|m|b|kb|mb|gb)?$/i.exec(v.trim());
  if (!m) return Number(v);
  const n = Number(m[1]), u = (m[2] ?? "").toLowerCase();
  if (type === "duration") return u === "s" ? n * 1000 : u === "m" ? n * 60000 : n;
  return u === "kb" ? n * 1024 : u === "mb" ? n * 1048576 : u === "gb" ? n * 1073741824 : n;
};
function cmp(actual, op, value, type) {
  if (actual == null || actual === "") return op === "!=";
  if (op === ":" && value === "*") return true;
  if (type === "status") {
    if (/^\dxx$/i.test(value)) return op === "!=" ? String(actual)[0] !== value[0] : String(actual)[0] === value[0];
  }
  if (type === "status" || type === "duration" || type === "size" || (type === "json" && !isNaN(Number(value)) && typeof actual === "number")) {
    const a = Number(actual), v = unit(value, type);
    return { ":": a === v, "=": a === v, "!=": a !== v, ">": a > v, ">=": a >= v, "<": a < v, "<=": a <= v }[op] ?? false;
  }
  const s = String(actual);
  switch (op) {
    case ":": return /[*?]/.test(value) ? glob(value, s) : s.toLowerCase().includes(value.toLowerCase());
    case "=": return s.toLowerCase() === value.toLowerCase();
    case "!=": return s.toLowerCase() !== value.toLowerCase();
    case "~": try { return new RegExp(value, "i").test(s); } catch { return false; }
    default: return false;
  }
}
const hdr = (headers, k) => headers?.find(([n]) => n.toLowerCase() === k.toLowerCase())?.[1];
function jsonAt(text, keyPath) {
  try {
    let v = JSON.parse(text);
    for (const part of keyPath.replace(/\[(\d+)\]/g, ".$1").split(".").filter(Boolean)) v = v?.[part];
    return v;
  } catch { return undefined; }
}
function evaluate(n, x) {
  if (!n) return true;
  switch (n.type) {
    case "and": return n.children.every(c => evaluate(c, x));
    case "or": return n.children.some(c => evaluate(c, x));
    case "not": return !evaluate(n.child, x);
    case "text": {
      const v = n.value.toLowerCase();
      return [x.method, x.url, ...x.request.headers.flat(), ...(x.response?.headers.flat() ?? []), x.request.body?.text ?? "", x.response?.body?.text ?? ""].some(s => String(s).toLowerCase().includes(v));
    }
    case "cond": {
      const type = FIELDS.find(f => f[0] === n.field)?.[2] ?? "text";
      const val = {
        method: x.method, url: x.url, host: x.host, path: x.path, query: x.query, status: x.status, body: x.request.body?.text, resbody: x.response?.body?.text,
        duration: x.durationMs, size: x.requestSize, ressize: x.responseSize, type: x.responseContentType, reqtype: x.requestContentType,
        listener: x.listener, client: x.clientIp, scheme: x.scheme, kind: x.kind, state: x.state, error: x.error, trace: x.traceId,
        q: n.key && new URLSearchParams(x.query).get(n.key), h: n.key && hdr(x.request.headers, n.key), rh: n.key && hdr(x.response?.headers, n.key),
        json: n.key && jsonAt(x.request.body?.text, n.key), resjson: n.key && jsonAt(x.response?.body?.text, n.key),
      }[n.field];
      if (n.field === "tag") return x.tags.some(t => cmp(t, n.op, n.value, "text"));
      if (n.field === "path" && n.op === ":" && !/[*?]/.test(n.value)) return x.path.toLowerCase().startsWith(n.value.toLowerCase());
      return cmp(val, n.op, n.value, type);
    }
  }
}
const matches = (text, x) => { const r = parse(text ?? ""); return r.ok && evaluate(r.ast, x); };

/* ---------------- fake traffic ---------------- */
const pick = a => a[Math.floor(Math.random() * a.length)];
const b64u = o => Buffer.from(JSON.stringify(o)).toString("base64url");
const jwt = (exp) => `${b64u({ alg: "RS256", typ: "JWT", kid: "k1" })}.${b64u({ sub: "user-42", name: "Ada Lovelace", roles: ["admin"], iat: Math.floor(Date.now() / 1000) - 600, exp })}.c2lnbmF0dXJl`;
const PNG = "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAYAAAAf8/9hAAAAPklEQVR4nGNgGAWjYBSMglEwCkbBKBgFgwYwMjD8Z2BgYGBgYGRk+M/AwMDA8J+BgYGBgYGBgYGBgYGBgQEAp1kEBJ2wRqIAAAAASUVORK5CYII=";
const body = (text, contentType, extra = {}) => text == null ? null : ({ size: Buffer.byteLength(text), contentType, encoding: null, decoded: false, text, base64: null, truncated: false, parts: null, ...extra });
const json = o => JSON.stringify(o);

const SCENARIOS = [
  () => ({ l: "api", m: "GET", p: "/orders", q: "?page=2&pageSize=20", st: 200, res: body(json({ items: [{ id: 1001, sku: "A-1", qty: 2, total: 39.9 }, { id: 1002, sku: "B-7", qty: 1, total: 12.5, tags: ["gift", null], shipped: false }], page: 2, total: 48 }), "application/json; charset=utf-8", { encoding: "gzip", decoded: true }) }),
  () => ({ l: "api", m: "POST", p: "/orders", q: "", st: 201, req: body(json({ customerId: "c-77", items: [{ sku: "A-1", qty: 2 }], note: "Leave at the door" }), "application/json"), res: body(json({ id: 1003, status: "created" }), "application/json"), resH: [["Location", "/orders/1003"]] }),
  () => ({ l: "api", m: "GET", p: `/users/${Math.ceil(Math.random() * 99)}`, q: "", st: pick([200, 200, 404]), res: body(json({ id: 42, name: "Ada", email: "ada@example.com" }), "application/json") }),
  () => ({ l: "api", m: "PUT", p: "/users/42/preferences", q: "", st: 204, req: body("theme=dark&lang=de&notify=true", "application/x-www-form-urlencoded"), res: null }),
  () => ({ l: "api", m: "DELETE", p: "/sessions/8f3a", q: "", st: 401, res: body(json({ error: "token expired" }), "application/json"), resH: [["WWW-Authenticate", 'Bearer error="invalid_token"']] }),
  () => ({ l: "payments", m: "POST", p: "/charges", q: "", st: 503, req: body(json({ amount: 4990, currency: "EUR", source: "tok_visa" }), "application/json"), res: body(json({ error: { code: "E503", message: "upstream overloaded" } }), "application/json") }),
  () => ({ l: "api", m: "GET", p: "/assets/logo.png", q: "", st: 200, res: { size: 120, contentType: "image/png", encoding: null, decoded: false, text: null, base64: PNG, truncated: false, parts: null } }),
  () => ({ l: "api", m: "GET", p: "/status", q: "", st: 200, res: body("<!doctype html><html><body style='font-family:sans-serif'><h1>All systems go</h1><script>alert('xss')</script><p>3 services healthy</p></body></html>", "text/html") }),
  () => ({ l: "api", m: "POST", p: "/upload", q: "?folder=avatars", st: 200,
    req: { size: 2048, contentType: "multipart/form-data; boundary=x", encoding: null, decoded: false, text: null, base64: null, truncated: false,
      parts: [{ name: "title", fileName: null, contentType: "text/plain", size: 11, headers: [["Content-Disposition", 'form-data; name="title"']], text: "My avatar 1", base64: null },
        { name: "meta", fileName: null, contentType: "application/json", size: 30, headers: [], text: json({ crop: [0, 0, 64, 64] }), base64: null },
        { name: "file", fileName: "avatar.png", contentType: "image/png", size: 120, headers: [], text: null, base64: PNG }] },
    res: body(json({ url: "/files/avatar.png" }), "application/json") }),
  () => ({ l: "proxy", m: "CONNECT", p: "", host: "api.stripe.com:443", kind: "tunnel", st: 200, res: null, scheme: "https" }),
  () => ({ l: "proxy", m: "GET", p: "/v1/customers", q: "?limit=3", host: "api.github.com", scheme: "https", st: 200, tls: { version: "Tls13", sni: "api.github.com" }, res: body(json([{ login: "octocat", id: 1 }]), "application/json") }),
  () => ({ l: "api", m: "GET", p: "/ws/chat", q: "", kind: "websocket", scheme: "ws", st: 101, res: null }),
  () => ({ l: "api", m: "GET", p: "/reports/export", q: "?year=2026&format=csv&include=a-very-long-parameter-value-that-should-overflow-nicely-in-the-list", st: 200, slow: true, res: body("id;name;total\n1;Ada;39.90\n2;Grace;12.50\n", "text/csv") }),
  () => ({ l: "api", m: "GET", p: "/inventory", q: "", fail: "Connection refused (localhost:5123)", st: null }),
];

function makeExchange(s) {
  const l = listeners.find(x => x.id === s.l) ?? listeners[0];
  const id = nextId++;
  const now = new Date();
  const scheme = s.scheme ?? "http";
  const host = s.host ?? (l?.target ? new URL(l.target).host : `localhost:${l?.port ?? 9001}`);
  const url = s.kind === "tunnel" ? `https://${host}` : `${scheme}://${host}${s.p}${s.q ?? ""}`;
  const reqH = [["Host", host], ["User-Agent", pick(["curl/8.10.1", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36", "OrdersService/1.4 (.NET 9; Microsoft.Extensions.Http)"])],
    ["Accept", "application/json"], ["traceparent", `00-${crypto.randomBytes(16).toString("hex")}-${crypto.randomBytes(8).toString("hex")}-01`]];
  if (Math.random() < .5) reqH.push(["Authorization", Math.random() < .3 ? "Basic " + Buffer.from("ada:s3cret!").toString("base64") : `Bearer ${jwt(Math.floor(Date.now() / 1000) + (Math.random() < .5 ? 3600 : -60))}`]);
  if (Math.random() < .4) reqH.push(["Cookie", "session=abc123; theme=dark; consent=yes"]);
  if (s.req) reqH.push(["Content-Type", s.req.contentType], ["Content-Length", String(s.req.size)]);
  const traceId = reqH.find(h => h[0] === "traceparent")[1].split("-")[1];
  const resH = s.st ? [["Content-Type", s.res?.contentType ?? "text/plain"], ["Date", now.toUTCString()], ["Server", "Kestrel"], ...(s.resH ?? []),
    ...(Math.random() < .3 ? [["Set-Cookie", "session=xyz789; Path=/; HttpOnly; Secure; SameSite=Lax"], ["Set-Cookie", "theme=dark; Max-Age=31536000"]] : [])] : [];
  if (s.res?.encoding) resH.push(["Content-Encoding", s.res.encoding]);
  return {
    id, time: now.toISOString(), listener: l?.id ?? "api", kind: s.kind ?? "http", state: "pending", method: s.m, url, scheme, host,
    path: s.p, query: s.q ?? "", status: null, durationMs: null, requestSize: s.req?.size ?? 0, responseSize: 0,
    requestContentType: s.req?.contentType ?? null, responseContentType: null, clientIp: pick(["172.17.0.1", "127.0.0.1", "10.0.0.12"]),
    error: null, tags: [], color: null, ruleHits: [], modified: false, traceId: s.kind === "tunnel" ? null : traceId, retryOf: null, frames: 0,
    originalUrl: s.kind === "tunnel" ? url : `http://localhost:${l?.port ?? 9001}${s.p}${s.q ?? ""}`,
    request: { method: s.m, url, httpVersion: "HTTP/1.1", headers: reqH, body: s.req ?? null },
    response: null, timings: { received: now.toISOString(), requestPausedMs: 0, upstreamStart: null, upstreamHeaders: null, responsePausedMs: 0, completed: null },
    client: { ip: "172.17.0.1", port: 50000 + Math.floor(Math.random() * 9999) }, tls: s.tls ?? null, modifications: [], frameList: [],
    _scenario: s,
  };
}

const DETAIL_ONLY = new Set(["originalUrl", "request", "response", "timings", "client", "tls", "modifications", "frameList", "_scenario"]);
const summary = x => Object.fromEntries(Object.entries(x).filter(([k]) => !DETAIL_ONLY.has(k)));
const detail = x => Object.fromEntries(Object.entries(x).filter(([k]) => k !== "_scenario"));
const sleep = ms => new Promise(r => setTimeout(r, ms));

function store(x) {
  if (!settings.recording) return;
  exchanges.set(x.id, x);
  while (exchanges.size > settings.maxExchanges) {
    const oldest = exchanges.keys().next().value;
    exchanges.delete(oldest);
  }
  emit("exchange", summary(x));
}

async function pause(x, phase) {
  x.state = phase === "request" ? "pausedRequest" : "pausedResponse";
  store(x);
  emit("paused", detail(x));
  const started = Date.now();
  const decision = await new Promise(resolve => {
    paused.set(x.id, resolve);
    if (settings.breakpointTimeoutSeconds > 0) setTimeout(() => resolve({ action: "continue" }), settings.breakpointTimeoutSeconds * 1000);
  });
  paused.delete(x.id);
  emit("resumed", { id: x.id });
  if (phase === "request") x.timings.requestPausedMs = Date.now() - started; else x.timings.responsePausedMs = Date.now() - started;
  return decision;
}

async function run(s) {
  const x = makeExchange(s);
  // Retries of recent failures, like Aspire's resilience handler.
  const prev = [...exchanges.values()].reverse().find(e => e.method === x.method && e.path === x.path && (e.state === "failed" || e.state === "aborted") && Date.now() - Date.parse(e.time) < 60000);
  if (prev) x.retryOf = prev.id;
  store(x);
  const t0 = Date.now();
  const active = rules.filter(r => r.enabled && matches(r.when, x));
  let mocked = null, failWith = null, delay = 0, setStatus = null;
  let bpRequest = settings.breakAll, bpResponse = false;
  for (const r of active) {
    r.hits++;
    x.ruleHits.push(r.id);
    for (const a of r.actions) {
      if (a.type === "breakpoint") { if (a.on !== "response") bpRequest = true; if (a.on !== "request") bpResponse = true; }
      if (a.type === "mock") mocked = a;
      if (a.type === "delay") delay += a.ms ?? 0;
      if (a.type === "fail") failWith = a;
      if (a.type === "setStatus") setStatus = a.status;
      if (a.type === "tag") { x.tags.push(a.label); x.color = a.color ?? x.color; }
      if (a.type === "setHeader") { x.request.headers.push([a.name, a.value]); x.modifications.push({ ruleId: r.id, ruleName: r.name, phase: "request", description: `header ${a.name}: ${a.value}` }); x.modified = true; }
      if (a.type === "redirect") { x.url = a.url; x.modifications.push({ ruleId: r.id, ruleName: r.name, phase: "request", description: `redirect → ${a.url}` }); x.modified = true; }
    }
    if (r.stop) break;
  }
  if (active.length) emit("rules", rules);
  if (bpRequest) {
    const d = await pause(x, "request");
    if (d.action === "abort") { x.state = "aborted"; x.error = "Aborted at breakpoint"; x.durationMs = Date.now() - t0; return store(x); }
    if (d.action === "mock") mocked = { status: d.response.status, headers: d.response.headers, body: d.response.body };
    if (d.request) {
      Object.assign(x.request, { method: d.request.method, url: d.request.url, headers: d.request.headers, body: body(d.request.body, hdr(d.request.headers, "content-type") ?? null) });
      x.method = d.request.method; x.url = d.request.url; x.modified = true;
      x.modifications.push({ ruleId: "", ruleName: "Breakpoint", phase: "request", description: "edited by hand" });
    }
    x.state = "pending"; store(x);
  }
  if (delay) await sleep(delay);
  x.timings.upstreamStart = new Date().toISOString();
  await sleep(s.slow ? 1200 + Math.random() * 2000 : 15 + Math.random() * 180);
  x.timings.upstreamHeaders = new Date().toISOString();
  if (s.fail && !mocked) { x.state = "failed"; x.error = s.fail; x.durationMs = Date.now() - t0; x.timings.completed = new Date().toISOString(); return store(x); }
  if (failWith && failWith.kind !== "status") { x.state = failWith.kind === "abort" ? "aborted" : "failed"; x.error = failWith.kind === "abort" ? "Connection dropped by rule" : "Timed out (rule)"; x.durationMs = Date.now() - t0; return store(x); }
  if (mocked) {
    x.response = { status: mocked.status ?? 200, reason: "OK", httpVersion: "HTTP/1.1", headers: mocked.headers ?? [], body: body(mocked.body ?? "", mocked.contentType ?? hdr(mocked.headers, "content-type") ?? "text/plain") };
    x.state = "mocked";
  } else {
    x.response = { status: failWith ? failWith.status ?? 502 : s.st, reason: http.STATUS_CODES[s.st] ?? "", httpVersion: "HTTP/1.1", headers: s.st ? [...(x._scenario.resH ?? []), ...[["Content-Type", s.res?.contentType ?? "text/plain"], ["Date", new Date().toUTCString()], ["Server", "Kestrel"]]] : [], body: s.res ?? null };
    x.state = "completed";
  }
  if (setStatus) { x.modifications.push({ ruleId: "r2", ruleName: "Fake 503 for payments", phase: "response", description: `status ${x.response.status} → ${setStatus}` }); x.response.status = setStatus; x.modified = true; }
  if (bpResponse) {
    const d = await pause(x, "response");
    if (d.action === "abort") { x.state = "aborted"; x.error = "Aborted at breakpoint"; x.durationMs = Date.now() - t0; return store(x); }
    if (d.response) { x.response = { ...x.response, status: d.response.status, headers: d.response.headers, body: body(d.response.body, hdr(d.response.headers, "content-type") ?? null) }; x.modified = true; }
    x.state = "completed";
  }
  x.status = x.response.status;
  x.responseSize = x.response.body?.size ?? 0;
  x.responseContentType = x.response.body?.contentType ?? null;
  x.durationMs = Date.now() - t0 + Math.random();
  x.timings.completed = new Date().toISOString();
  if (x.kind === "websocket") {
    x.frameList = [
      { time: new Date().toISOString(), direction: "up", type: "text", size: 31, text: json({ type: "join", room: "general" }), base64: null },
      { time: new Date().toISOString(), direction: "down", type: "text", size: 45, text: json({ type: "message", from: "bot", text: "Welcome!" }), base64: null },
      { time: new Date().toISOString(), direction: "up", type: "binary", size: 8, text: null, base64: "AAECAwQFBgc=" },
      { time: new Date().toISOString(), direction: "down", type: "close", size: 2, text: "1000 normal closure", base64: null },
    ];
    x.frames = x.frameList.length;
  }
  store(x);
}

function generate() {
  if (listeners.length && settings.recording) void run(pick(SCENARIOS)());
  setTimeout(generate, (300 + Math.random() * 1400) / RATE);
}

/* ---------------- HTTP ---------------- */
const send = (res, status, data, type = "application/json") => {
  res.writeHead(status, { "Content-Type": type });
  res.end(data === undefined ? "" : typeof data === "string" || Buffer.isBuffer(data) ? data : JSON.stringify(data));
};
const readBody = req => new Promise(r => { let d = ""; req.on("data", c => (d += c)); req.on("end", () => { try { r(d ? JSON.parse(d) : {}); } catch { r({}); } }); });
const slug = s => s.toLowerCase().replace(/[^a-z0-9]+/g, "-").replace(/^-|-$/g, "") || "listener";
const ROLE_RANK = { viewer: 0, editor: 1, admin: 2 };

function me(req) {
  const token = /midway_session=([\w-]+)/.exec(req.headers.cookie ?? "")?.[1];
  const s = token && sessions.get(token);
  return {
    authenticated: !AUTH || !!s, user: s?.user ?? null, role: AUTH ? s?.role ?? null : "admin", authRequired: AUTH,
    methods: { password: AUTH, oidc: AUTH, oidcLabel: AUTH ? "Sign in with Entra ID" : null },
  };
}

const server = http.createServer(async (req, res) => {
  const u = new URL(req.url, "http://x");
  const p = u.pathname;
  if (!p.startsWith("/api/")) {
    const file = path.join(DIST, p === "/" ? "index.html" : p);
    if (file.startsWith(DIST) && fs.existsSync(file) && fs.statSync(file).isFile()) {
      const ext = path.extname(file);
      return send(res, 200, fs.readFileSync(file), { ".html": "text/html", ".js": "text/javascript", ".css": "text/css", ".svg": "image/svg+xml" }[ext] ?? "application/octet-stream");
    }
    return fs.existsSync(path.join(DIST, "index.html")) ? send(res, 200, fs.readFileSync(path.join(DIST, "index.html")), "text/html") : send(res, 404, "build the UI or use vite");
  }
  const m = req.method;
  const who = me(req);
  if (p === "/api/health") return send(res, 200, { status: "ok" });
  if (p === "/api/auth/me") return send(res, 200, who);
  if (p === "/api/auth/login" && m === "POST") {
    const b = await readBody(req);
    if (!AUTH || USERS[b.user] !== b.password) return send(res, 401, { error: "Wrong user name or password" });
    const token = crypto.randomUUID();
    sessions.set(token, { user: b.user, role: b.user });
    res.setHeader("Set-Cookie", `midway_session=${token}; Path=/; HttpOnly; SameSite=Lax`);
    return send(res, 200, { ...who, authenticated: true, user: b.user, role: b.user });
  }
  if (p === "/api/auth/logout") { res.setHeader("Set-Cookie", "midway_session=; Path=/; Max-Age=0"); return send(res, 204); }
  if (p === "/api/auth/oidc") { res.writeHead(302, { Location: u.searchParams.get("returnUrl") ?? "/" }); return res.end(); }
  if (!who.authenticated) return send(res, 401, { error: "Sign in first" });
  const need = r => { if (ROLE_RANK[who.role] < ROLE_RANK[r]) { send(res, 403, { error: `Your role (${who.role}) may not do this` }); return false; } return true; };

  if (p === "/api/events") {
    res.writeHead(200, { "Content-Type": "text/event-stream", "Cache-Control": "no-cache", Connection: "keep-alive" });
    res.write(": hello\n\n");
    clients.add(res);
    req.on("close", () => clients.delete(res));
    return;
  }
  if (p === "/api/info") return send(res, 200, { name: process.env.MIDWAY_TITLE ?? "Midway", version: "0.1.0-mock", dataDir: "./data", uiUrl: `http://localhost:${PORT}`, ca: { subject: "CN=Midway Development CA", fingerprint: "3F:A2:9C:11:7B:0E:54:D8:22:91:AF:6C:3D:88:E0:12:9B:44:5A:7F:C1:D3:28:6E:90:B7:2A:4F:11:E5:6D:08", notAfter: "2036-12-04T00:00:00Z" }, dashboardUrl: "http://localhost:18888" });
  if (p === "/api/ca.crt") return send(res, 200, "-----BEGIN CERTIFICATE-----\nMIIBmock\n-----END CERTIFICATE-----\n", "application/x-pem-file");
  if (p === "/api/settings") {
    if (m === "PUT") { if (!need("admin")) return; settings = { ...settings, ...(await readBody(req)) }; emit("settings", settings); }
    return send(res, 200, settings);
  }
  if (p === "/api/listeners") {
    if (m === "POST") {
      if (!need("admin")) return;
      const b = await readBody(req);
      if (listeners.some(l => l.port === b.port && b.port)) return send(res, 409, { error: `Port ${b.port} is already in use` });
      const l = { ...b, id: slug(b.name), port: b.port || 9000 + Math.floor(Math.random() * 900), running: true, error: null, source: "user" };
      listeners.push(l); emit("listener", l); return send(res, 200, l);
    }
    return send(res, 200, listeners);
  }
  let mm;
  if ((mm = /^\/api\/listeners\/([^/]+)(?:\/(start|stop))?$/.exec(p))) {
    if (!need("admin")) return;
    const l = listeners.find(x => x.id === mm[1]);
    if (!l) return send(res, 404, { error: "No such listener" });
    if (m === "DELETE") { listeners = listeners.filter(x => x !== l); emit("listenerRemoved", { id: l.id }); return send(res, 204); }
    if (mm[2]) { l.running = mm[2] === "start"; l.error = null; }
    else Object.assign(l, await readBody(req), { id: l.id });
    emit("listener", l); return send(res, 200, l);
  }
  if (p === "/api/exchanges" && m === "GET") {
    const filter = u.searchParams.get("filter");
    const parsed = filter ? parse(filter) : null;
    if (parsed && !parsed.ok) return send(res, 400, { error: parsed.error.message });
    const limit = Number(u.searchParams.get("limit") ?? 1000), after = Number(u.searchParams.get("afterId") ?? 0);
    const list = [...exchanges.values()].filter(x => x.id > after && (!parsed || evaluate(parsed.ast, x))).slice(-limit).map(summary);
    return send(res, 200, list);
  }
  if (p === "/api/exchanges" && m === "DELETE") {
    if (!need("editor")) return;
    const filter = u.searchParams.get("filter");
    if (!filter) { exchanges.clear(); emit("cleared", { ids: null }); return send(res, 204); }
    const ids = [...exchanges.values()].filter(x => matches(filter, x)).map(x => x.id);
    for (const id of ids) exchanges.delete(id);
    emit("cleared", { ids }); return send(res, 204);
  }
  if (p === "/api/exchanges/export") {
    const list = [...exchanges.values()].filter(x => !u.searchParams.get("filter") || matches(u.searchParams.get("filter"), x)).map(detail);
    return send(res, 200, u.searchParams.get("format") === "har" ? { log: { version: "1.2", creator: { name: "Midway", version: "mock" }, entries: list.length } } : list);
  }
  if (p === "/api/exchanges/import") { if (!need("editor")) return; await readBody(req); return send(res, 200, { imported: 0 }); }
  if ((mm = /^\/api\/exchanges\/(\d+)$/.exec(p))) {
    const x = exchanges.get(Number(mm[1]));
    return x ? send(res, 200, detail(x)) : send(res, 404, { error: "No such exchange" });
  }
  if ((mm = /^\/api\/exchanges\/(\d+)\/body\/(request|response)$/.exec(p))) {
    const x = exchanges.get(Number(mm[1]));
    const b = mm[2] === "request" ? x?.request.body : x?.response?.body;
    if (!b) return send(res, 404, { error: "No body" });
    return send(res, 200, b.text != null ? b.text : Buffer.from(b.base64 ?? "", "base64"), b.contentType ?? "application/octet-stream");
  }
  if ((mm = /^\/api\/exchanges\/(\d+)\/replay$/.exec(p))) {
    if (!need("editor")) return;
    const x = exchanges.get(Number(mm[1]));
    if (!x) return send(res, 404, { error: "No such exchange" });
    const id = nextId;
    void run({ ...x._scenario });
    return send(res, 200, { id });
  }
  if (p === "/api/compose") {
    if (!need("editor")) return;
    const b = await readBody(req);
    const url = new URL(b.url);
    const id = nextId;
    void run({ l: b.listener || listeners[0]?.id, m: b.method, p: url.pathname, q: url.search, host: url.host, st: 200, req: b.body ? body(b.body, hdr(b.headers, "content-type") ?? "text/plain") : undefined, res: body(json({ echoed: true }), "application/json") });
    return send(res, 200, { id });
  }
  if (p === "/api/rules") {
    if (m === "PUT") { if (!need("editor")) return; rules = await readBody(req); emit("rules", rules); }
    if (m === "POST") { if (!need("editor")) return; const r = { ...(await readBody(req)), id: "r" + Date.now(), hits: 0, source: "user" }; rules.push(r); emit("rules", rules); return send(res, 200, r); }
    return send(res, 200, rules);
  }
  if ((mm = /^\/api\/rules\/([^/]+)$/.exec(p))) {
    if (!need("editor")) return;
    if (m === "DELETE") { rules = rules.filter(r => r.id !== mm[1]); emit("rules", rules); return send(res, 204); }
    const r = await readBody(req);
    rules = rules.map(x => (x.id === mm[1] ? { ...x, ...r } : x)); emit("rules", rules);
    return send(res, 200, rules.find(x => x.id === mm[1]));
  }
  if (p === "/api/expressions/parse") { const b = await readBody(req); return send(res, 200, parse(b.text ?? "")); }
  if (p === "/api/expressions/format") { const b = await readBody(req); return send(res, 200, { text: format(b.ast) }); }
  if (p === "/api/expressions/fields") return send(res, 200, fieldInfo);
  if (p === "/api/paused") return send(res, 200, [...paused.keys()].map(id => detail(exchanges.get(id))).filter(Boolean));
  if (p === "/api/paused/resume-all") { if (!need("editor")) return; for (const r of paused.values()) r({ action: "continue" }); return send(res, 204); }
  if ((mm = /^\/api\/paused\/(\d+)\/resume$/.exec(p))) {
    if (!need("editor")) return;
    const r = paused.get(Number(mm[1]));
    if (!r) return send(res, 404, { error: "Not paused" });
    r(await readBody(req)); return send(res, 204);
  }
  send(res, 404, { error: "Not found" });
});

server.listen(PORT, () => console.log(`mock Midway on http://localhost:${PORT}${AUTH ? " (sign-in required)" : ""}`));
if (!process.env.MOCK_QUIET) generate();
if (process.env.MOCK_SEED) for (let i = 0; i < Number(process.env.MOCK_SEED); i++) void run(pick(SCENARIOS)());
