import type {
  Ast, Exchange, ExchangeSummary, FieldInfo, Header, Info, Listener, Me, ParseResult, ResumeBody, Rule, Settings,
} from "../types";

const KEY_STORAGE = "midway.apiKey";

export const apiKey = {
  get: () => localStorage.getItem(KEY_STORAGE) ?? "",
  set: (key: string) => key ? localStorage.setItem(KEY_STORAGE, key) : localStorage.removeItem(KEY_STORAGE),
};

export class ApiError extends Error {
  readonly status: number;
  constructor(status: number, message: string) {
    super(message);
    this.status = status;
  }
}

// Called on every 401, so the app can ask for the key once.
let onUnauthorized: () => void = () => {};
export function setUnauthorizedHandler(handler: () => void) { onUnauthorized = handler; }

// Paths are relative ("api/..."), so the build works behind a path prefix too.
export function apiUrl(path: string, query?: Record<string, string | number | undefined>) {
  const params = new URLSearchParams();
  for (const [k, v] of Object.entries(query ?? {})) if (v !== undefined && v !== "") params.set(k, String(v));
  const qs = params.toString();
  return `api/${path}${qs ? `?${qs}` : ""}`;
}

async function send(method: string, url: string, body?: unknown, raw?: BodyInit): Promise<Response> {
  const headers: Record<string, string> = {};
  const key = apiKey.get();
  if (key) headers["X-Midway-Key"] = key;
  if (body !== undefined) headers["Content-Type"] = "application/json";
  const res = await fetch(url, { method, headers, body: raw ?? (body === undefined ? undefined : JSON.stringify(body)) });
  if (res.status === 401 && !url.startsWith("api/auth/")) onUnauthorized();
  if (!res.ok) {
    const json = await res.json().catch(() => null) as { error?: string } | null;
    throw new ApiError(res.status, json?.error || `${res.status} ${res.statusText}`);
  }
  return res;
}

async function json<T>(method: string, path: string, body?: unknown, query?: Record<string, string | number | undefined>) {
  const res = await send(method, apiUrl(path, query), body);
  return (res.status === 204 ? undefined : await res.json()) as T;
}

export const api = {
  me: () => json<Me>("GET", "auth/me"),
  login: (user: string, password: string) => json<Me>("POST", "auth/login", { user, password }),
  logout: () => json<void>("POST", "auth/logout"),
  oidcUrl: () => apiUrl("auth/oidc", { returnUrl: location.pathname + location.search }),

  health: () => json<{ status: string }>("GET", "health"),
  info: () => json<Info>("GET", "info"),

  listeners: () => json<Listener[]>("GET", "listeners"),
  createListener: (l: Omit<Listener, "id">) => json<Listener>("POST", "listeners", l),
  updateListener: (l: Listener) => json<Listener>("PUT", `listeners/${encodeURIComponent(l.id)}`, l),
  deleteListener: (id: string) => json<void>("DELETE", `listeners/${encodeURIComponent(id)}`),
  startListener: (id: string) => json<Listener>("POST", `listeners/${encodeURIComponent(id)}/start`),
  stopListener: (id: string) => json<Listener>("POST", `listeners/${encodeURIComponent(id)}/stop`),

  exchanges: (q: { filter?: string; afterId?: number; limit?: number }) =>
    json<ExchangeSummary[]>("GET", "exchanges", undefined, q),
  exchange: (id: number) => json<Exchange>("GET", `exchanges/${id}`),
  bodyBlob: async (id: number, side: "request" | "response") =>
    (await send("GET", apiUrl(`exchanges/${id}/body/${side}`, { decoded: "true" }))).blob(),
  clear: (filter?: string) => json<void>("DELETE", "exchanges", undefined, { filter }),
  replay: (id: number, edits?: { method: string; url: string; headers: Header[]; body: string }) =>
    json<{ id: number }>("POST", `exchanges/${id}/replay`, edits ?? {}),
  compose: (r: { listener?: string; method: string; url: string; headers: Header[]; body: string }) =>
    json<{ id: number }>("POST", "compose", r),
  exportBlob: async (format: "har" | "json", filter?: string) =>
    (await send("GET", apiUrl("exchanges/export", { format, filter }))).blob(),
  import: async (file: File) =>
    (await (await send("POST", apiUrl("exchanges/import"), undefined, file)).json()) as { imported: number },

  rules: () => json<Rule[]>("GET", "rules"),
  saveRules: (rules: Rule[]) => json<Rule[]>("PUT", "rules", rules),
  createRule: (r: Omit<Rule, "id">) => json<Rule>("POST", "rules", r),
  updateRule: (r: Rule) => json<Rule>("PUT", `rules/${encodeURIComponent(r.id)}`, r),
  deleteRule: (id: string) => json<void>("DELETE", `rules/${encodeURIComponent(id)}`),

  parse: (text: string) => json<ParseResult>("POST", "expressions/parse", { text }),
  format: (ast: Ast | null) => json<{ text: string }>("POST", "expressions/format", { ast }),
  fields: () => json<FieldInfo[]>("GET", "expressions/fields"),

  paused: () => json<Exchange[]>("GET", "paused"),
  resume: (id: number, body: ResumeBody) => json<void>("POST", `paused/${id}/resume`, body),
  resumeAll: () => json<void>("POST", "paused/resume-all"),

  settings: () => json<Settings>("GET", "settings"),
  saveSettings: (s: Settings) => json<Settings>("PUT", "settings", s),

  caBlob: async () => (await send("GET", apiUrl("ca.crt"))).blob(),
  eventsUrl: () => apiUrl("events", { key: apiKey.get() || undefined }),
};
