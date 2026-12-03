import { ArrowRightLeft, Ban, Clock, Code2, Eraser, FileJson, Hand, Hash, Link2, PenLine, Replace, Sparkles, Tag, type LucideIcon } from "lucide-react";
import type { T } from "../../i18n";
import type { ActionType, Phase, RuleAction } from "../../types";

export const ACTION_TYPES: ActionType[] = [
  "breakpoint", "mock", "redirect", "setHeader", "removeHeader", "setQuery", "replaceBody", "setBody", "setJson", "setStatus", "delay", "fail", "tag",
];

export const ACTION_ICON: Record<ActionType, LucideIcon> = {
  breakpoint: Hand, mock: Sparkles, redirect: ArrowRightLeft, setHeader: PenLine, removeHeader: Eraser, setQuery: Link2,
  replaceBody: Replace, setBody: Code2, setJson: FileJson, setStatus: Hash, delay: Clock, fail: Ban, tag: Tag,
};

export const DEFAULT_PHASE: Record<ActionType, Phase | null> = {
  breakpoint: null, mock: "request", redirect: "request", setHeader: "request", removeHeader: "request", setQuery: "request",
  replaceBody: "request", setBody: "request", setJson: "request", setStatus: "response", delay: "request", fail: "request", tag: "request",
};

export function newAction(type: ActionType): RuleAction {
  switch (type) {
    case "breakpoint": return { type, on: "request" };
    case "mock": return { type, status: 200, contentType: "application/json", headers: [], body: '{\n  "ok": true\n}' };
    case "redirect": return { type, url: "http://localhost:5000" };
    case "setHeader": return { type, name: "X-Debug", value: "1" };
    case "removeHeader": return { type, name: "Authorization" };
    case "setQuery": return { type, name: "", value: "" };
    case "replaceBody": return { type, find: "", replace: "", regex: false };
    case "setBody": return { type, body: "", contentType: "application/json" };
    case "setJson": return { type, path: "$.", value: "" };
    case "setStatus": return { type, status: 503 };
    case "delay": return { type, ms: 1000 };
    case "fail": return { type, kind: "status", status: 502 };
    case "tag": return { type, label: "", color: "#f59f00" };
  }
}

/** One short line per action, for the rule list. */
export function summarize(a: RuleAction, t: T): string {
  const ph = "phase" in a && a.phase && a.phase !== DEFAULT_PHASE[a.type] ? ` (${t(a.phase === "request" ? "phase.request" : "phase.response")})` : "";
  switch (a.type) {
    case "breakpoint": return `⏸ ${t(`bp.${a.on ?? "request"}`)}`;
    case "mock": return `mock ${a.status ?? 200}${ph}`;
    case "redirect": return `→ ${a.url ?? ""}${ph}`;
    case "setHeader": return `${a.name}: ${a.value ?? ""}${ph}`;
    case "removeHeader": return `− ${a.name ?? ""}${ph}`;
    case "setQuery": return a.value == null ? `?− ${a.name ?? ""}` : `?${a.name}=${a.value}${ph}`;
    case "replaceBody": return `${a.regex ? "s/" : ""}${a.find ?? ""} → ${a.replace ?? ""}${ph}`;
    case "setBody": return `${t("action.setBody")}${ph}`;
    case "setJson": return `${a.path} = ${a.value ?? ""}${ph}`;
    case "setStatus": return `status ${a.status ?? ""}${ph}`;
    case "delay": return `+${a.ms ?? 0} ms${ph}`;
    case "fail": return `${t("action.fail")}: ${a.kind === "status" || !a.kind ? a.status ?? 502 : t(`fail.${a.kind}`)}${ph}`;
    case "tag": return `#${a.label ?? ""}${ph}`;
  }
}
