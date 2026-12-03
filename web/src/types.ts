// Mirrors spec/contract.md. JSON is camelCase, enums are strings.

export type Header = [string, string];

export type ListenerMode = "reverse" | "forward" | "capture";
export type Source = "config" | "user";

export interface CaptureResponse {
  status: number;
  contentType: string;
  body: string;
  headers: Header[];
}

export interface Listener {
  id: string;
  name: string;
  mode: ListenerMode;
  port: number;
  bind: string;
  target?: string | null;
  running: boolean;
  source: Source;
  error: string | null;
  decryptHttps?: boolean;
  response?: CaptureResponse | null;
}

export type ExchangeKind = "http" | "websocket" | "tunnel";
export type ExchangeState =
  | "pending" | "pausedRequest" | "pausedResponse" | "completed" | "mocked" | "failed" | "aborted";

export interface ExchangeSummary {
  id: number;
  time: string;
  listener: string;
  kind: ExchangeKind;
  state: ExchangeState;
  method: string;
  url: string;
  scheme: string;
  host: string;
  path: string;
  query: string;
  status: number | null;
  durationMs: number | null;
  requestSize: number;
  responseSize: number;
  requestContentType: string | null;
  responseContentType: string | null;
  clientIp: string;
  error: string | null;
  tags: string[];
  color: string | null;
  ruleHits: string[];
  modified: boolean;
  traceId: string | null;
  retryOf: number | null;
  frames: number;
}

export interface BodyPart {
  name: string | null;
  fileName: string | null;
  contentType: string | null;
  size: number;
  headers: Header[];
  text: string | null;
  base64: string | null;
}

export interface Body {
  size: number;
  contentType: string | null;
  encoding: string | null;
  decoded: boolean;
  text: string | null;
  base64: string | null;
  truncated: boolean;
  parts: BodyPart[] | null;
}

export interface RequestData {
  method: string;
  url: string;
  httpVersion: string;
  headers: Header[];
  body: Body | null;
}

export interface ResponseData {
  status: number;
  reason: string;
  httpVersion: string;
  headers: Header[];
  body: Body | null;
}

export interface Timings {
  received: string;
  requestPausedMs: number;
  upstreamStart: string | null;
  upstreamHeaders: string | null;
  responsePausedMs: number;
  completed: string | null;
}

export interface Modification {
  ruleId: string;
  ruleName: string;
  phase: "request" | "response";
  description: string;
}

export interface Frame {
  time: string;
  direction: "up" | "down";
  type: "text" | "binary" | "close";
  size: number;
  text: string | null;
  base64: string | null;
}

// `GET /api/exchanges/{id}`: the summary plus the details. `frames` stays the count.
export interface Exchange extends ExchangeSummary {
  originalUrl: string;
  request: RequestData;
  response: ResponseData | null;
  timings: Timings;
  client: { ip: string; port: number };
  tls: { version: string; sni: string | null } | null;
  modifications: Modification[];
  frameList: Frame[];
}

export type Phase = "request" | "response";

export type RuleAction =
  | { type: "breakpoint"; on?: "request" | "response" | "both" }
  | { type: "mock"; phase?: Phase; status?: number; headers?: Header[]; body?: string; contentType?: string }
  | { type: "redirect"; phase?: Phase; url?: string }
  | { type: "setHeader"; phase?: Phase; name?: string; value?: string }
  | { type: "removeHeader"; phase?: Phase; name?: string }
  | { type: "setQuery"; phase?: Phase; name?: string; value?: string | null }
  | { type: "replaceBody"; phase?: Phase; find?: string; replace?: string; regex?: boolean }
  | { type: "setBody"; phase?: Phase; body?: string; contentType?: string }
  | { type: "setJson"; phase?: Phase; path?: string; value?: string }
  | { type: "setStatus"; phase?: Phase; status?: number }
  | { type: "delay"; phase?: Phase; ms?: number }
  | { type: "fail"; phase?: Phase; kind?: "abort" | "timeout" | "status"; status?: number }
  | { type: "tag"; phase?: Phase; label?: string; color?: string };

export type ActionType = RuleAction["type"];

export interface Rule {
  id: string;
  name: string;
  enabled: boolean;
  when: string;
  stop: boolean;
  source: Source;
  hits: number;
  actions: RuleAction[];
}

export type Ast =
  | { type: "and" | "or"; children: Ast[] }
  | { type: "not"; child: Ast }
  | { type: "cond"; field: string; key: string | null; op: string; value: string }
  | { type: "text"; value: string };

export interface ParseResult {
  ok: boolean;
  ast: Ast | null;
  normalized: string | null;
  error: { message: string; position: number } | null;
  warnings: string[];
}

export type FieldType = "text" | "keyword" | "status" | "json" | "duration" | "size";

export interface FieldInfo {
  name: string;
  aliases: string[];
  type: FieldType;
  hasKey: boolean;
  group?: "request" | "response" | "meta";
  description: string;
  example: string;
  ops: string[];
}

export interface Settings {
  maxExchanges: number;
  maxBodyBytes: number;
  breakAll: boolean;
  breakpointTimeoutSeconds: number;
  ignoreUpstreamCertificateErrors: boolean;
  recording: boolean;
}

export interface Info {
  name: string;
  /** MIDWAY_TITLE, shown instead of the name when set. */
  title?: string | null;
  version: string;
  dataDir: string;
  uiUrl: string;
  ca: { subject: string; fingerprint: string; notAfter: string } | null;
  dashboardUrl: string | null;
}

export interface EditedRequest { method: string; url: string; headers: Header[]; body: string }
export interface EditedResponse { status: number; headers: Header[]; body: string }

export interface ResumeBody {
  action: "continue" | "abort" | "mock";
  request?: EditedRequest;
  response?: EditedResponse;
}

export type Role = "admin" | "editor" | "viewer";

/** `GET /api/auth/me`, also returned by `POST /api/auth/login`. */
export interface Me {
  authenticated: boolean;
  user: string | null;
  role: Role | null;
  authRequired: boolean;
  methods: { password: boolean; oidc: boolean; oidcLabel: string | null };
}
