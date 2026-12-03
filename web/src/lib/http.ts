import type { Body, Exchange, Header, Listener } from "../types";

export const header = (headers: Header[] | undefined, name: string) =>
  headers?.find(([k]) => k.toLowerCase() === name.toLowerCase())?.[1];

export const b64bytes = (b64: string) => Uint8Array.from(atob(b64), c => c.charCodeAt(0));

export function bodyBytes(b: { text: string | null; base64: string | null } | null): Uint8Array {
  if (!b) return new Uint8Array();
  if (b.text != null) return new TextEncoder().encode(b.text);
  return b.base64 ? b64bytes(b.base64) : new Uint8Array();
}

export function b64urlText(s: string): string {
  s = s.replace(/-/g, "+").replace(/_/g, "/");
  s += "===".slice((s.length + 3) % 4);
  return new TextDecoder().decode(b64bytes(s));
}

export function tryJson(text: string | null | undefined): unknown {
  if (text == null || !/^\s*[[{"\d\-tfn]/.test(text)) return undefined;
  try { return JSON.parse(text); } catch { return undefined; }
}

export const bodyText = (b: Body | null | undefined) => b?.text ?? b?.base64 ?? "";

/** Shell-quotes for POSIX shells. */
const sq = (s: string) => "'" + s.replace(/'/g, `'\\''`) + "'";

// Headers the client recomputes, or that would be wrong after Midway decoded the body.
const HOP = new Set(["host", "content-length", "connection", "transfer-encoding", "keep-alive", "proxy-connection"]);

export function curl(x: Exchange): string {
  const r = x.request;
  const skip = new Set([...HOP, ...(r.body?.decoded ? ["content-encoding"] : [])]);
  let c = `curl${x.scheme === "https" ? " -k" : ""} -X ${r.method} ${sq(x.originalUrl || x.url)}`;
  for (const [k, v] of r.headers) if (!skip.has(k.toLowerCase())) c += ` \\\n  -H ${sq(`${k}: ${v}`)}`;
  if (r.body?.size) c += r.body.text != null ? ` \\\n  --data-raw ${sq(r.body.text)}` : " \\\n  --data-binary @body.bin";
  return c;
}

function pathOf(url: string) {
  try { const u = new URL(url); return u.pathname + u.search; } catch { return url; }
}

export function rawRequest(x: Exchange): string {
  const r = x.request;
  return `${r.method} ${pathOf(r.url)} ${r.httpVersion}\n${r.headers.map(([k, v]) => `${k}: ${v}`).join("\n")}\n\n${bodyText(r.body)}`;
}

export function rawResponse(x: Exchange): string {
  const r = x.response;
  if (!r) return "";
  return `${r.httpVersion} ${r.status} ${r.reason}\n${r.headers.map(([k, v]) => `${k}: ${v}`).join("\n")}\n\n${bodyText(r.body)}`;
}

function harContent(b: Body | null, fallbackType: string | null) {
  return {
    size: b?.size ?? 0,
    mimeType: b?.contentType ?? fallbackType ?? "",
    ...(b?.text != null ? { text: b.text } : b?.base64 ? { text: b.base64, encoding: "base64" } : {}),
  };
}

const ms = (a: string | null, b: string | null) => (a && b ? Math.max(0, Date.parse(b) - Date.parse(a)) : -1);

/** One HAR 1.2 `entries[]` item. */
export function harEntry(x: Exchange) {
  const req = x.request, res = x.response;
  const query = [...new URL(x.url, "http://x").searchParams].map(([name, value]) => ({ name, value }));
  const t = x.timings;
  return {
    startedDateTime: x.time,
    time: x.durationMs ?? 0,
    request: {
      method: req.method, url: req.url, httpVersion: req.httpVersion,
      headers: req.headers.map(([name, value]) => ({ name, value })),
      queryString: query, cookies: [], headersSize: -1, bodySize: req.body?.size ?? 0,
      ...(req.body?.size ? { postData: { mimeType: req.body.contentType ?? "", text: bodyText(req.body) } } : {}),
    },
    response: {
      status: res?.status ?? 0, statusText: res?.reason ?? "", httpVersion: res?.httpVersion ?? "",
      headers: (res?.headers ?? []).map(([name, value]) => ({ name, value })),
      cookies: [], content: harContent(res?.body ?? null, x.responseContentType),
      redirectURL: header(res?.headers, "location") ?? "", headersSize: -1, bodySize: res?.body?.size ?? 0,
    },
    cache: {},
    timings: { send: 0, wait: ms(t.upstreamStart, t.upstreamHeaders), receive: ms(t.upstreamHeaders, t.completed) },
    serverIPAddress: "", _midwayId: x.id,
  };
}

export function parseCookies(cookie: string): Header[] {
  return cookie.split(/;\s*/).filter(Boolean).map(c => {
    const i = c.indexOf("=");
    return i < 0 ? [c, ""] : [c.slice(0, i), c.slice(i + 1)];
  });
}

export interface SetCookie { name: string; value: string; attrs: Header[] }
export function parseSetCookie(line: string): SetCookie {
  const [first, ...rest] = line.split(/;\s*/);
  const i = first.indexOf("=");
  return {
    name: i < 0 ? first : first.slice(0, i),
    value: i < 0 ? "" : first.slice(i + 1),
    attrs: rest.filter(Boolean).map(a => { const j = a.indexOf("="); return j < 0 ? [a, ""] : [a.slice(0, j), a.slice(j + 1)]; }),
  };
}

export type Auth =
  | { kind: "basic"; user: string; password: string }
  | { kind: "jwt"; header: unknown; payload: Record<string, unknown> }
  | { kind: "other"; scheme: string; value: string };

export function decodeAuth(value: string): Auth {
  const [scheme, cred = ""] = value.split(/\s+(.*)/s);
  try {
    if (/^basic$/i.test(scheme)) {
      const t = b64urlText(cred), i = t.indexOf(":");
      return { kind: "basic", user: i < 0 ? t : t.slice(0, i), password: i < 0 ? "" : t.slice(i + 1) };
    }
    const token = /^bearer$/i.test(scheme) ? cred : value;
    if (token.split(".").length === 3) {
      const [h, p] = token.split(".").slice(0, 2).map(part => JSON.parse(b64urlText(part)));
      return { kind: "jwt", header: h, payload: p };
    }
  } catch { /* not decodable: shown as is */ }
  return { kind: "other", scheme, value: cred };
}

/** Host the browser can reach a listener on. */
export function listenerUrl(l: Listener): string {
  const host = l.bind === "127.0.0.1" || l.bind === "localhost" ? "localhost" : location.hostname || "localhost";
  return `http://${host.includes(":") ? `[${host}]` : host}:${l.port}`;
}

export function exampleCurl(l: Listener): string {
  const url = listenerUrl(l);
  if (l.mode === "forward") return `curl -x ${url} http://example.com/`;
  if (l.mode === "capture") return `curl -X POST ${url}/hello?x=1 -H "Content-Type: application/json" -d '{"hello":"world"}'`;
  return `curl ${url}/`;
}

export type BodyKind = "empty" | "json" | "form" | "parts" | "image" | "html" | "text" | "hex";

export function bodyKind(b: Body | null): BodyKind {
  if (!b || (!b.size && !b.text && !b.base64)) return "empty";
  const ct = (b.contentType ?? "").toLowerCase();
  if (b.parts?.length) return "parts";
  if (b.text != null && (ct.includes("json") || /^\s*[[{]/.test(b.text)) && tryJson(b.text) !== undefined) return "json";
  if (b.text != null && ct.includes("x-www-form-urlencoded")) return "form";
  if (ct.startsWith("image/") && b.base64) return "image";
  if (b.text != null && ct.includes("html")) return "html";
  return b.text != null ? "text" : "hex";
}

/** Monaco language id for a content type. */
export function languageOf(contentType: string | null | undefined): string {
  const ct = (contentType ?? "").toLowerCase();
  if (ct.includes("json")) return "json";
  if (ct.includes("html")) return "html";
  if (ct.includes("xml")) return "xml";
  if (ct.includes("javascript")) return "javascript";
  if (ct.includes("css")) return "css";
  return "plaintext";
}
