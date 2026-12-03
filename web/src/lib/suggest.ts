import { api } from "../api/client";
import type { Exchange, ExchangeSummary } from "../types";

// Header names seen in exchange details the UI has loaded, for the filter builder's key input.
const COMMON_REQ = ["accept", "authorization", "content-type", "cookie", "traceparent", "user-agent", "x-correlation-id", "x-request-id"];
const COMMON_RES = ["cache-control", "content-type", "location", "set-cookie", "www-authenticate", "x-request-id"];
const reqHeaders = new Set(COMMON_REQ);
const resHeaders = new Set(COMMON_RES);
const looked = new Set<number>();

export function remember(x: Exchange) {
  looked.add(x.id);
  for (const [k] of x.request.headers) reqHeaders.add(k.toLowerCase());
  for (const [k] of x.response?.headers ?? []) resHeaders.add(k.toLowerCase());
}

/** Loads a few recent details so the suggestions reflect real traffic. */
export async function learnFrom(recent: ExchangeSummary[]) {
  const todo = recent.filter(x => !looked.has(x.id)).slice(0, 15);
  await Promise.all(todo.map(x => api.exchange(x.id).then(remember, () => looked.add(x.id))));
}

export function keySuggestions(field: string, summaries: Iterable<ExchangeSummary>): string[] {
  if (field === "h") return [...reqHeaders].sort();
  if (field === "rh") return [...resHeaders].sort();
  if (field === "q") {
    const names = new Set<string>();
    for (const x of summaries) if (x.query) for (const k of new URLSearchParams(x.query).keys()) names.add(k);
    return [...names].sort();
  }
  return [];
}
