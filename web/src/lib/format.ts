import type { Lang } from "../i18n";

export function size(n: number | null | undefined): string {
  if (n == null) return "—";
  return n < 1024 ? `${n} B` : n < 1048576 ? `${(n / 1024).toFixed(1)} KB` : `${(n / 1048576).toFixed(2)} MB`;
}

export function duration(ms: number | null | undefined): string {
  if (ms == null) return "—";
  if (ms < 1) return `${ms.toFixed(2)} ms`;
  if (ms < 1000) return `${Math.round(ms)} ms`;
  if (ms < 60000) return `${(ms / 1000).toFixed(ms < 10000 ? 2 : 1)} s`;
  return `${Math.floor(ms / 60000)} min ${Math.round((ms % 60000) / 1000)} s`;
}

const pad = (n: number, l = 2) => String(n).padStart(l, "0");
export const hms = (d: Date) => `${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}`;
export const hmsMs = (d: Date) => `${hms(d)}.${pad(d.getMilliseconds(), 3)}`;

export function date(d: Date, lang: Lang): string {
  return d.toLocaleDateString(lang === "de" ? "de-DE" : "en-GB");
}

export function fullTime(d: Date, lang: Lang): string {
  return `${date(d, lang)} ${hmsMs(d)}`;
}

export function ago(d: Date, lang: Lang): string {
  const rtf = new Intl.RelativeTimeFormat(lang, { numeric: "auto" });
  const s = Math.round((d.getTime() - Date.now()) / 1000);
  const abs = Math.abs(s);
  if (abs < 60) return rtf.format(s, "second");
  if (abs < 3600) return rtf.format(Math.round(s / 60), "minute");
  if (abs < 86400) return rtf.format(Math.round(s / 3600), "hour");
  return rtf.format(Math.round(s / 86400), "day");
}

const METHODS = new Set(["get", "post", "put", "patch", "delete", "head", "options", "connect"]);
export const methodClass = (m: string) => `m ${METHODS.has(m.toLowerCase()) ? m.toLowerCase() : ""}`;
export const statusClass = (s: number | null) => (s ? `s${String(s)[0]}` : "");

export function download(blob: Blob, name: string) {
  const a = document.createElement("a");
  a.href = URL.createObjectURL(blob);
  a.download = name;
  a.click();
  setTimeout(() => URL.revokeObjectURL(a.href), 1000);
}

export function stamp(d = new Date()) {
  return `${d.getFullYear()}${pad(d.getMonth() + 1)}${pad(d.getDate())}-${pad(d.getHours())}${pad(d.getMinutes())}${pad(d.getSeconds())}`;
}
