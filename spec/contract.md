# Midway — contract

Midway is a debugging proxy for developers: it sits between services (reverse proxy per route),
or in front of a client as a forward proxy, records every exchange, and lets you filter, pause,
edit, mock, redirect, delay and fail traffic by rules. A browser UI shows everything live. A .NET
client (`Midway.Client`) drives it from tests, and `Nextended.Aspire.Hosting.Midway` wires it into
an Aspire app host.

This file is the contract between the server (`src/Midway.Server`), the UI (`web/`), the client
(`src/Midway.Client`) and the Aspire package. JSON is camelCase everywhere. Enums are strings.

## Processes and ports

- **Control app** (UI + REST API + SSE): `ASPNETCORE_URLS`, default `http://localhost:4180`
  standalone, `http://+:8080` in the container. Serves the SPA from `wwwroot` (fallback to
  `index.html` for client routes).
- **Listeners**: one Kestrel server per listener, started and stopped at runtime. Each listener
  has its own port.

## Listener

```json
{ "id": "api", "name": "api", "mode": "reverse", "port": 9001, "bind": "0.0.0.0",
  "target": "http://localhost:5123", "running": true, "source": "config", "error": null,
  "decryptHttps": true }
```

- `id`: slug of the name, unique. `name`: display name.
- `mode`: `reverse` (forward everything to `target`, a base URL whose path is prefixed),
  `forward` (classic HTTP proxy: absolute-form requests and `CONNECT`; HTTPS is decrypted with
  Midway's CA when `decryptHttps` is true, otherwise tunnelled and recorded as one `tunnel`
  exchange), `capture` (answers every request itself with the listener's `response`, like a
  request bin).
- `response` (capture mode only): `{ "status": 200, "contentType": "application/json", "body": "{\"ok\":true}", "headers": [] }`.
- `port`: 0 = pick a free port (the actual port is reported back).
- `source`: `config` (from environment/app host: recreated on every start, editable at runtime
  but not persisted) or `user` (created in the UI, persisted in `listeners.json`).
- `error`: last start error (e.g. port in use), null when fine.

## Exchange

Summary (list rows, SSE):

```json
{ "id": 42, "time": "2026-12-04T10:15:22.123Z", "listener": "api", "kind": "http",
  "state": "completed", "method": "POST", "url": "http://localhost:5123/orders?x=1",
  "scheme": "http", "host": "localhost:5123", "path": "/orders", "query": "?x=1",
  "status": 201, "durationMs": 12.4, "requestSize": 120, "responseSize": 54,
  "requestContentType": "application/json", "responseContentType": "application/json",
  "clientIp": "172.17.0.1", "error": null, "tags": ["slow"], "color": "#f59f00",
  "ruleHits": ["r1"], "modified": true, "traceId": "4bf92f3577b34da6a3ce929d0e0e4736",
  "retryOf": null, "frames": 0 }
```

- `kind`: `http`, `websocket`, `tunnel` (undecrypted CONNECT).
- `state`: `pending`, `pausedRequest`, `pausedResponse`, `completed`, `mocked`, `failed`
  (upstream error, see `error`), `aborted`.
- `url` is the URL that was (or will be) sent upstream, after redirects by rules.
  `originalUrl` (detail only) is the URL as the client sent it to Midway.
- `retryOf`: id of an earlier exchange on the same listener with the same method + url + request
  body hash, seen in the last 60 s, that failed, was aborted, is still pending or paused, or
  answered 5xx — Aspire resilience handlers retry, and the UI groups these.
- `traceId`: from the W3C `traceparent` request header.

Detail (`GET /api/exchanges/{id}`) = summary plus:

```json
{
  "originalUrl": "http://localhost:9001/orders?x=1",
  "request":  { "method": "POST", "url": "...", "httpVersion": "HTTP/1.1",
                "headers": [["Content-Type","application/json"]], "body": Body },
  "response": { "status": 201, "reason": "Created", "httpVersion": "HTTP/1.1",
                "headers": [["..."]], "body": Body } | null,
  "timings":  { "received": "...", "requestPausedMs": 0, "upstreamStart": "...",
                "upstreamHeaders": "...", "responsePausedMs": 0, "completed": "..." },
  "client":   { "ip": "172.17.0.1", "port": 51234 },
  "tls":      { "version": "Tls13", "sni": "api.stripe.com" } | null,
  "modifications": [ { "ruleId": "r1", "ruleName": "fake 503", "phase": "response", "description": "status 200 → 503" } ],
  "frameList": [ { "time": "...", "direction": "up"|"down", "type": "text"|"binary"|"close", "size": 12, "text": "...", "base64": null } ]
}
```

(`frames` in the summary is the frame count; the detail carries the frames themselves as
`frameList`. Parse results also carry `warnings: string[]`, e.g. an unknown field that was searched
as free text.)

Body:

```json
{ "size": 1234, "contentType": "application/json", "encoding": "gzip", "decoded": true,
  "text": "{...}", "base64": null, "truncated": false,
  "parts": [ { "name": "file", "fileName": "a.png", "contentType": "image/png", "size": 10,
               "headers": [["Content-Disposition","..."]], "text": null, "base64": "..." } ] | null }
```

- `text` is set when the (decoded) body is valid UTF-8, otherwise `base64`. Bodies above
  `settings.maxBodyBytes` are forwarded in full but stored truncated (`truncated: true`).
- `encoding` is the `Content-Encoding`; `decoded` says Midway inflated gzip/deflate/br for display.
- `parts` only for `multipart/*`.

## Rules

```json
{ "id": "r1", "name": "Pause orders", "enabled": true, "when": "POST /orders/**",
  "stop": false, "source": "user", "hits": 3,
  "actions": [ { "type": "breakpoint", "on": "request" } ] }
```

Rules run in list order. Request-phase actions run when the request arrives, response-phase
actions when the response is back. `stop: true` ends rule processing for that exchange.
`source`: `user` (persisted in `rules.json`) or `config` (seeded by the app host/env, recreated on
every start).

Action types (all fields optional unless noted; `phase` is `request` or `response` and defaults
as listed):

| type | fields | default phase | effect |
|---|---|---|---|
| `breakpoint` | `on`: `request`/`response`/`both` | – | pause; UI or API decides |
| `mock` | `status`, `headers` [[k,v]], `body`, `contentType` | request | answer without calling upstream |
| `redirect` | `url` (new base URL or absolute URL) | request | send upstream elsewhere |
| `setHeader` | `name`, `value` | request | add/replace header |
| `removeHeader` | `name` | request | remove header |
| `setQuery` | `name`, `value` (null = remove) | request | change a query parameter |
| `replaceBody` | `find`, `replace`, `regex` (bool) | request | text replace in body |
| `setBody` | `body`, `contentType` | request | replace body |
| `setJson` | `path` (JSONPath subset `$.a.b[0].c`), `value` (JSON literal text) | request | set a JSON value |
| `setStatus` | `status` | response | change status code |
| `delay` | `ms` | request | wait before forwarding (response phase: before answering) |
| `fail` | `kind`: `abort` (drop connection) / `timeout` (hang until client gives up) / `status` (+`status`, default 502) | request | simulate failure |
| `tag` | `label`, `color` | request | mark the exchange (list colour + tag) |

## Expression language (filters and rule conditions)

One language for list filters, rule `when`, and the client API. Parsing and evaluation live in
`Midway.Client` (C#) only — the UI asks the server to parse and gets the AST back.

```
expr      := or
or        := and (("or" | "||") and)*
and       := unary (("and" | "&&")? unary)*        juxtaposition = and
unary     := ("not" | "!" | "-") unary | primary
primary   := "(" expr ")" | condition | text
condition := field op value
text      := bare word or "quoted string"         free-text search
shorthand := METHOD /path-glob                    "POST /orders/**" = method:POST path:/orders/**
```

Operators: `:` matches (glob when the value has `*`/`?`, otherwise: contains for text, equals for
numbers/method/status), `=` equals (case-insensitive), `!=`, `>`, `>=`, `<`, `<=`, `~` regex
(case-insensitive). `field:*` = present/non-empty.

Fields:

| field | aliases | type | meaning |
|---|---|---|---|
| `method` | `m` | text | request method |
| `url` | | text | upstream URL |
| `host` | | text | upstream host[:port] |
| `path` | `p` | text | path |
| `query` | | text | raw query string |
| `q.<name>` | `query.<name>` | text | query parameter |
| `h.<name>` | `header.<name>`, `req.h.<name>` | text | request header |
| `rh.<name>` | `res.h.<name>`, `resheader.<name>` | text | response header |
| `status` | `s` | status | response status; values `404`, `4xx`, `5xx` |
| `body` | `req.body` | text | request body text |
| `resbody` | `res.body` | text | response body text |
| `json.<path>` | `req.json.<path>` | json | value in request JSON (`json.order.items[0].sku`) |
| `resjson.<path>` | `res.json.<path>` | json | value in response JSON |
| `duration` | `d`, `time` | duration | `250ms`, `1.5s`, `2m`; bare number = ms |
| `size` | `req.size` | size | request body size `10kb`, `2mb`; bare = bytes |
| `ressize` | `res.size` | size | response body size |
| `type` | `ct`, `res.type` | text | response content type |
| `reqtype` | `req.type` | text | request content type |
| `listener` | `l`, `route` | text | listener id |
| `client` | | text | client IP |
| `scheme` | | text | `http`/`https`/`ws`/`wss` |
| `kind` | | text | `http`/`websocket`/`tunnel` |
| `state` | | text | exchange state |
| `tag` | | text | any tag |
| `error` | | text | error message |
| `trace` | | text | trace id |

Free text matches method, URL, header names and values, and both bodies.

AST (what `POST /api/expressions/parse` returns, what the UI builder edits):

```json
{ "type": "and", "children": [ ... ] }
{ "type": "or",  "children": [ ... ] }
{ "type": "not", "child": { ... } }
{ "type": "cond", "field": "status", "key": null, "op": ">=", "value": "400" }
{ "type": "cond", "field": "h", "key": "x-tenant", "op": ":", "value": "acme" }
{ "type": "text", "value": "timeout" }
```

`field` is the canonical field name (`h`, `rh`, `q`, `json`, `resjson` carry the rest in `key`).
An empty expression is `null` (matches everything).

## REST API (control app)

| method & path | body / query | returns |
|---|---|---|
| `GET /api/health` | | `{status:"ok"}` |
| `GET /api/info` | | `{name, version, dataDir, uiUrl, ca:{subject, fingerprint, notAfter}, dashboardUrl}` |
| `GET /api/events` | `?key=` when an API key is set | SSE stream, see below |
| `GET /api/listeners` | | `Listener[]` |
| `POST /api/listeners` | `Listener` (no id) | `Listener` (started) — 409 + `{error}` when the port is taken |
| `PUT /api/listeners/{id}` | `Listener` | `Listener` (restarted) |
| `DELETE /api/listeners/{id}` | | 204 |
| `POST /api/listeners/{id}/start` / `stop` | | `Listener` |
| `GET /api/exchanges` | `filter`, `afterId`, `limit` (default 1000, newest last) | `ExchangeSummary[]` |
| `GET /api/exchanges/{id}` | | `Exchange` |
| `GET /api/exchanges/{id}/body/{request\|response}` | `?decoded=false` for the bytes as sent (default: content encoding removed) | bytes with content type |
| `DELETE /api/exchanges` | `filter` (optional: only matching) | 204 |
| `POST /api/exchanges/{id}/replay` | optional `{method, url, headers, body}` edits | `{id}` of the new exchange |
| `POST /api/compose` | `{listener?, method, url, headers, body}` | `{id}` — send a hand-made request through the pipeline |
| `GET /api/exchanges/export` | `format=har\|json`, `filter` | file |
| `POST /api/exchanges/import` | HAR or Midway JSON | `{imported}` |
| `GET /api/rules` | | `Rule[]` |
| `PUT /api/rules` | `Rule[]` (whole list, order matters) | `Rule[]` |
| `POST /api/rules` | `Rule` (no id) | `Rule` |
| `PUT /api/rules/{id}` | `Rule` | `Rule` |
| `DELETE /api/rules/{id}` | | 204 |
| `POST /api/expressions/parse` | `{text}` | `{ok, ast, normalized, error:{message, position}}` |
| `POST /api/expressions/format` | `{ast}` | `{text}` |
| `GET /api/expressions/fields` | | `[{name, aliases, type, hasKey, description, example, ops}]` |
| `GET /api/paused` | | `Exchange[]` currently paused |
| `POST /api/paused/{id}/resume` | `{action:"continue"\|"abort"\|"mock", request?:{method,url,headers,body}, response?:{status,headers,body}}` | 204 |
| `POST /api/paused/resume-all` | | 204 |
| `GET /api/settings` / `PUT /api/settings` | Settings | Settings |
| `GET /api/ca.crt` | | the CA certificate (PEM) |

`body` in edit payloads is text (UTF-8). Errors: `{ "error": "message" }` with 400/404/409.

Settings:

```json
{ "maxExchanges": 5000, "maxBodyBytes": 2097152, "breakAll": false,
  "breakpointTimeoutSeconds": 120, "ignoreUpstreamCertificateErrors": true, "recording": true }
```

`breakAll` pauses every request (request phase). After `breakpointTimeoutSeconds` a paused
exchange continues unchanged (`0` = wait forever). `recording: false` still proxies but stores
nothing.

## SSE (`GET /api/events`)

`event: <type>` + `data: <json>`:

| event | data |
|---|---|
| `exchange` | `ExchangeSummary` (new or changed — same id replaces) |
| `cleared` | `{ ids: number[] \| null }` (null = all) |
| `listener` | `Listener` |
| `listenerRemoved` | `{ id }` |
| `rules` | `Rule[]` |
| `paused` | `Exchange` (full detail, it is about to be edited) |
| `resumed` | `{ id }` |
| `settings` | `Settings` |

A comment line `: ping` every 15 s.

## Configuration (environment)

- `MIDWAY_DATA` — data dir (default `/data` in the image, the user's local app data folder `Midway` standalone): `rules.json`,
  `listeners.json`, `settings.json`, `ca/`.
- `Midway__Routes__<name>__Target`, `__Port`, `__Mode`, `__Bind`, `__DecryptHttps` (forward),
  `__Response__Status`/`__Response__ContentType`/`__Response__Body` (capture) — config listeners.
- `Midway__Settings__<Setting>` (e.g. `Midway__Settings__BreakAll=true`) — settings applied on top of
  the persisted ones at start, not persisted.
- `MIDWAY_RULES` — JSON `Rule[]`, seeded with `source: "config"`.
- `MIDWAY_API_KEY` — a key for automation (tests, scripts, the Aspire commands): header
  `X-Midway-Key` (or `?key=` for SSE) signs a call in as `admin`. With no login configured it
  is also required for every `/api` call (an open instance with a key is a locked instance).
- Login — see "Sign-in" below: `MIDWAY_USER`/`MIDWAY_PASSWORD`, `MIDWAY_USERS`, `MIDWAY_OIDC_*`,
  `MIDWAY_REQUIRE_AUTH`.
- `MIDWAY_DASHBOARD_URL` — Aspire dashboard base URL; the UI links trace ids to
  `<url>/traces/detail/<traceId>`.
- `MIDWAY_TITLE` — shown in the UI header.
- OpenTelemetry: standard `OTEL_*` variables; when `OTEL_EXPORTER_OTLP_ENDPOINT` is set Midway
  exports its own traces (one span per proxied exchange).

## Sign-in (optional)

Without any account, provider or API key configured, Midway is open: no login screen, everybody
is `admin`. As soon as one is configured, every `/api` call except `/api/health` and
`/api/auth/*` needs a signed-in session (cookie) or the API key.

Roles: `admin` (everything: listeners, settings, rules, breakpoints, clear), `editor` (rules,
breakpoints, compose/replay, clear, import — not listeners or settings), `viewer` (read only:
lists, details, export, live stream). A call above the caller's role answers 403 `{error}`.

| variable | meaning |
|---|---|
| `MIDWAY_USER`, `MIDWAY_PASSWORD` | one `admin` account |
| `MIDWAY_USERS` | several accounts: `name:role:secret` entries separated by `;`. `secret` is the password in clear text or a hash `pbkdf2$<iterations>$<salt b64>$<hash b64>` (SHA-256, 32-byte hash); `midway hash-password <pw>` prints one |
| `MIDWAY_OIDC_AUTHORITY`, `MIDWAY_OIDC_CLIENT_ID`, `MIDWAY_OIDC_CLIENT_SECRET` | sign in with an OpenID Connect provider (Entra, Keycloak, Auth0, Google, GitHub via a broker …) |
| `MIDWAY_OIDC_SCOPES` | space separated, default `openid profile email` |
| `MIDWAY_OIDC_LABEL` | text of the sign-in button, default `Sign in with SSO` |
| `MIDWAY_OIDC_CALLBACK_PATH` | default `/signin-oidc` — the redirect URI to register is `https://<midway>/signin-oidc` |
| `MIDWAY_OIDC_REQUIRE_HTTPS` | `false` allows provider metadata over plain http (local Keycloak) |
| `MIDWAY_OIDC_ADMINS`, `MIDWAY_OIDC_EDITORS`, `MIDWAY_OIDC_VIEWERS` | comma separated groups, roles or e-mail addresses (matched against the `groups`, `roles`, `role` and `email` claims) that get that role |
| `MIDWAY_OIDC_DEFAULT_ROLE` | role for everybody else the provider lets in: `viewer` (default), `editor`, `admin` or `none` (refused) |
| `MIDWAY_REQUIRE_AUTH` | `true` refuses to start when nobody could sign in |

Auth endpoints (all anonymous):

| method & path | body | returns |
|---|---|---|
| `GET /api/auth/me` | | `{ authenticated, user, role, authRequired, methods: { password: bool, oidc: bool, oidcLabel } }` — with no login configured: `{authenticated:true, user:null, role:"admin", authRequired:false, …}` |
| `POST /api/auth/login` | `{ user, password }` | same as `me`; 401 `{error}` on bad credentials |
| `POST /api/auth/logout` | | 204 |
| `GET /api/auth/oidc?returnUrl=/` | | redirects to the provider and back |

The UI: on a 401 it shows its own login screen (user/password form when `methods.password`, the
SSO button when `methods.oidc` — a navigation to `/api/auth/oidc?returnUrl=<current path>`),
shows the signed-in user and role in the header with a sign-out action, and hides or disables
what the role may not do. The API-key prompt stays as a fallback when only a key is configured.

Command line (standalone): `midway [--ui <port>] [--listen <port>=<targetUrl>]... [--capture <port>] [--forward <port>] [--data <dir>]`, `midway hash-password <pw>`.
