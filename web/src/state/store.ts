import { useMemo } from "react";
import { create } from "zustand";
import { api, ApiError, apiKey, setUnauthorizedHandler } from "../api/client";
import { t } from "../i18n";
import type { Exchange, ExchangeSummary, FieldInfo, Header, Info, Listener, Me, Rule, Settings } from "../types";

export interface Paused { exchange: Exchange; since: number }
export interface ComposeDraft { listener: string; method: string; url: string; headers: Header[]; body: string }
export type Dialog =
  | { kind: "listener"; listener: Listener | null }
  | { kind: "compose"; draft: ComposeDraft }
  | { kind: "settings" };
export interface Toast { id: number; text: string; error: boolean }

interface State {
  conn: "connecting" | "live" | "lost";
  info: Info | null;
  listeners: Listener[];
  rules: Rule[];
  settings: Settings | null;
  fields: FieldInfo[];
  /** Every known exchange. Mutated in place; `rev` changes whenever it does. */
  byId: Map<number, ExchangeSummary>;
  /** Ids, oldest first. A new array whenever it changes. */
  order: number[];
  rev: number;
  paused: Map<number, Paused>;
  selectedId: number | null;
  /** Keep selecting the newest exchange as traffic comes in. Off once the user picks an older one. */
  follow: boolean;
  /** The applied (valid) filter, and the ids the server says match it, oldest first. */
  filter: string;
  filtered: number[] | null;
  view: "traffic" | "rules";
  editingRule: Rule | null;
  dialog: Dialog | null;
  /** Who is signed in; null until the server answered. */
  me: Me | null;
  needLogin: boolean;
  needKey: boolean;
  toasts: Toast[];
}

export const useStore = create<State>(() => ({
  conn: "connecting", info: null, listeners: [], rules: [], settings: null, fields: [],
  byId: new Map(), order: [], rev: 0, paused: new Map(), selectedId: null, follow: true,
  filter: "", filtered: null, view: "traffic", editingRule: null, dialog: null, me: null, needLogin: false, needKey: false, toasts: [],
}));

const set = useStore.setState;
const get = useStore.getState;

/* ---------- sign-in ---------- */
/** What the signed-in role may do. The server enforces it; the UI only hides what would fail. */
export function useCan() {
  const role = useStore(s => s.me?.role ?? "admin");
  return { edit: role !== "viewer", admin: role === "admin" };
}

export async function start() {
  try {
    const me = await api.me();
    set({ me });
    if (me.authRequired && !me.authenticated) { set({ needLogin: true }); return; }
  } catch { /* unreachable: the live connection reports it and retries */ }
  set({ needLogin: false });
  connect();
}

export async function signIn(user: string, password: string) {
  const me = await api.login(user, password);
  set({ me, needLogin: false });
  connect();
}

export async function signOut() {
  try { await api.logout(); } catch (e) { fail(e); }
  source?.close();
  source = null;
  set({ needLogin: true, conn: "connecting", byId: new Map(), order: [], filtered: null, paused: new Map(), selectedId: null });
  try { set({ me: await api.me() }); } catch { /* the login screen still works */ }
}

export function submitKey(key: string) {
  apiKey.set(key);
  set({ needKey: false });
  connect();
}

// A 401: sign in when the server offers a login, otherwise ask for the API key.
let checking = false;
setUnauthorizedHandler(async () => {
  if (checking) return;
  checking = true;
  try {
    const me = await api.me();
    set({ me });
    if (me.methods.password || me.methods.oidc) { source?.close(); source = null; set({ needLogin: true }); }
    else set({ needKey: true });
  } catch { set({ needKey: true }); }
  checking = false;
});

/* ---------- toasts ---------- */
let toastId = 0;
export function toast(text: string, error = false) {
  const id = ++toastId;
  set(s => ({ toasts: [...s.toasts, { id, text, error }].slice(-4) }));
  setTimeout(() => set(s => ({ toasts: s.toasts.filter(x => x.id !== id) })), error ? 4500 : 1800);
}
export function fail(e: unknown) {
  if (e instanceof ApiError && e.status === 401) return;
  toast(e instanceof Error ? e.message : String(e), true);
}
export async function copy(text: string) {
  try { await navigator.clipboard.writeText(text); toast(t("toast.copied")); }
  catch { toast(t("toast.copyFailed"), true); }
}

/* ---------- selection ---------- */
export function visibleIds(s: Pick<State, "filtered" | "order">) { return s.filtered ?? s.order; }

/** The ids the list shows, newest first. */
export function useVisibleNewestFirst() {
  const order = useStore(s => s.order);
  const filtered = useStore(s => s.filtered);
  return useMemo(() => visibleIds({ order, filtered }).slice().reverse(), [order, filtered]);
}

/** The open breakpoint editor's "continue", for F8. */
export const pausedKeys: { continue: (() => void) | null } = { continue: null };

export function select(id: number | null) {
  const ids = visibleIds(get());
  set({ selectedId: id, follow: id === null || id === ids[ids.length - 1] });
}

function followNewest() {
  const s = get();
  if (!s.follow) return;
  const ids = visibleIds(s);
  const newest = ids[ids.length - 1] ?? null;
  if (newest !== s.selectedId) set({ selectedId: newest });
}

/* ---------- exchanges ---------- */
function upsert(byId: Map<number, ExchangeSummary>, order: number[], x: ExchangeSummary): number[] {
  const known = byId.has(x.id);
  byId.set(x.id, x);
  if (known) return order;
  // Ids grow, so a new one almost always goes last.
  if (!order.length || order[order.length - 1] < x.id) { order.push(x.id); return order; }
  const i = order.findIndex(id => id > x.id);
  order.splice(i, 0, x.id);
  return order;
}

function trim(byId: Map<number, ExchangeSummary>, order: number[]) {
  const max = get().settings?.maxExchanges ?? 5000;
  if (order.length <= max) return order;
  const drop = order.slice(0, order.length - max);
  for (const id of drop) byId.delete(id);
  return order.slice(order.length - max);
}

export function summaryOf(x: Exchange): ExchangeSummary {
  const { originalUrl: _o, request: _r, response: _s, timings: _t, client: _c, tls: _l, modifications: _m, frameList: _f, ...summary } = x;
  return summary;
}

let filterSeq = 0;
export async function applyFilter(text: string) {
  const seq = ++filterSeq;
  if (!text.trim()) { set({ filter: "", filtered: null }); followNewest(); return; }
  try {
    const rows = await api.exchanges({ filter: text, limit: get().settings?.maxExchanges });
    if (seq !== filterSeq) return;
    const s = get();
    let order = s.order.slice();
    for (const r of rows) order = upsert(s.byId, order, r);
    set({ filter: text, filtered: rows.map(r => r.id).sort((a, b) => a - b), order, rev: s.rev + 1 });
    followNewest();
  } catch (e) { fail(e); }
}

// New traffic can change what matches; the server decides, so ask again, at most twice a second.
let requeryTimer = 0;
function requery() {
  if (requeryTimer || !get().filter) return;
  requeryTimer = window.setTimeout(() => { requeryTimer = 0; void applyFilter(get().filter); }, 500);
}

/** Puts a condition next to the current filter (AND) and applies it. */
export async function addToFilter(cond: { field: string; key?: string | null; op?: string; value: string }) {
  try {
    const node = { type: "cond" as const, field: cond.field, key: cond.key ?? null, op: cond.op ?? ":", value: cond.value };
    const current = get().filter ? (await api.parse(get().filter)).ast : null;
    const ast = !current ? node
      : current.type === "and" ? { ...current, children: [...current.children, node] }
      : { type: "and" as const, children: [current, node] };
    const { text } = await api.format(ast);
    set({ view: "traffic" });
    await applyFilter(text);
  } catch (e) { fail(e); }
}

/* ---------- loading ---------- */
function pausedSince(x: Exchange) {
  const at = x.state === "pausedResponse" ? x.timings.upstreamHeaders : x.timings.received;
  return at ? Math.min(Date.parse(at), Date.now()) : Date.now();
}

export async function loadAll() {
  try {
    const [info, listeners, rules, settings, fields, paused] = await Promise.all([
      api.info(), api.listeners(), api.rules(), api.settings(), api.fields(), api.paused(),
    ]);
    set({ info, listeners, rules, settings, fields, needKey: false });
    document.title = info.title || info.name || "Midway";
    const rows = await api.exchanges({ limit: settings.maxExchanges });
    const byId = new Map<number, ExchangeSummary>();
    let order: number[] = [];
    for (const r of rows) order = upsert(byId, order, r);
    for (const p of paused) order = upsert(byId, order, summaryOf(p));
    const s = get();
    set({
      byId, order: trim(byId, order), rev: s.rev + 1,
      paused: new Map(paused.map(p => [p.id, { exchange: p, since: pausedSince(p) }])),
      selectedId: s.selectedId !== null && byId.has(s.selectedId) ? s.selectedId : null,
    });
    if (s.filter) await applyFilter(s.filter);
    followNewest();
  } catch (e) { fail(e); }
}

/* ---------- live events ---------- */
type Event =
  | ["exchange", ExchangeSummary] | ["cleared", { ids: number[] | null }]
  | ["listener", Listener] | ["listenerRemoved", { id: string }] | ["rules", Rule[]]
  | ["paused", Exchange] | ["resumed", { id: number }] | ["settings", Settings];

const EVENTS = ["exchange", "cleared", "listener", "listenerRemoved", "rules", "paused", "resumed", "settings"] as const;
let queue: Event[] = [];
let frame = 0;
let source: EventSource | null = null;
let retry = 0;

export function connect() {
  source?.close();
  if (get().needLogin) return;
  clearTimeout(retry);
  const es = new EventSource(api.eventsUrl());
  source = es;
  es.onopen = () => { set({ conn: "live" }); void loadAll(); };
  es.onerror = () => {
    set({ conn: "lost" });
    // The browser retries by itself unless the stream was refused (e.g. 401): then ask the API,
    // which raises the key prompt, and try again later.
    if (es.readyState === EventSource.CLOSED && source === es) {
      void api.settings().catch(() => {});
      retry = window.setTimeout(connect, 3000);
    }
  };
  for (const type of EVENTS)
    es.addEventListener(type, e => {
      queue.push([type, JSON.parse((e as MessageEvent<string>).data)] as Event);
      // Many events per second become one state update per frame.
      if (!frame) frame = requestAnimationFrame(flush);
    });
}

function flush() {
  frame = 0;
  const events = queue;
  queue = [];
  const s = get();
  const byId = s.byId;
  let order = s.order, paused = s.paused, filtered = s.filtered;
  let changed = false, fresh = false, orderCopied = false, cleared = false;
  const patch: Partial<State> = {};
  const own = () => { if (!orderCopied) { order = order.slice(); orderCopied = true; } return order; };

  for (const [type, data] of events) {
    switch (type) {
      case "exchange":
        if (!byId.has(data.id)) fresh = true;
        order = upsert(byId, own(), data);
        changed = true;
        break;
      case "cleared":
        cleared = true;
        if (data.ids === null) { byId.clear(); order = []; orderCopied = true; filtered = s.filtered && []; }
        else {
          const gone = new Set(data.ids);
          for (const id of gone) byId.delete(id);
          order = order.filter(id => !gone.has(id)); orderCopied = true;
          filtered = filtered && filtered.filter(id => !gone.has(id));
        }
        changed = true;
        break;
      case "listener": {
        const ls = patch.listeners ?? s.listeners;
        patch.listeners = ls.some(l => l.id === data.id) ? ls.map(l => (l.id === data.id ? data : l)) : [...ls, data];
        break;
      }
      case "listenerRemoved":
        patch.listeners = (patch.listeners ?? s.listeners).filter(l => l.id !== data.id);
        break;
      case "rules": patch.rules = data; break;
      case "settings": patch.settings = data; break;
      case "paused":
        if (!byId.has(data.id)) fresh = true;
        order = upsert(byId, own(), summaryOf(data));
        paused = new Map(paused).set(data.id, { exchange: data, since: Date.now() });
        changed = true;
        break;
      case "resumed":
        if (paused.has(data.id)) { paused = new Map(paused); paused.delete(data.id); }
        break;
    }
  }
  if (changed) {
    order = trim(byId, order);
    Object.assign(patch, { order, filtered, rev: s.rev + 1 });
  }
  if (paused !== s.paused) patch.paused = paused;
  // Only a clear drops the selection: a replayed exchange may be selected before its event arrives.
  if (cleared && s.selectedId !== null && !byId.has(s.selectedId)) patch.selectedId = null;
  set(patch);
  if (fresh || changed) requery();
  if (fresh) followNewest();
}
