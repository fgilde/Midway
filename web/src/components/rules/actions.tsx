import { useT, type Key } from "../../i18n";
import { DEFAULT_PHASE } from "./model";
import { languageOf } from "../../lib/http";
import type { RuleAction } from "../../types";
import { CodeEditor } from "../editor/CodeEditor";
import { Check, HeadersEditor, Seg } from "../ui";

const STATUSES = [200, 201, 204, 400, 401, 403, 404, 429, 500, 502, 503, 504];
const COLORS = ["#f59f00", "#f87171", "#34d399", "#60a5fa", "#c084fc", "#22d3ee"];

export function ActionForm({ a, onChange, disabled }: { a: RuleAction; onChange: (a: RuleAction) => void; disabled?: boolean }) {
  const t = useT();
  // Only the fields of the action's own type are set; the union keeps the rest out.
  const set = (patch: Record<string, unknown>) => onChange({ ...a, ...patch } as RuleAction);
  const statusField = (value: number | undefined, label: Key = "common.status") => <>
    <label className="field">{t(label)}
      <input type="number" min={100} max={599} value={value ?? ""} disabled={disabled} onChange={e => set({ status: e.target.value ? Number(e.target.value) : undefined })} />
    </label>
    <div className="presets">{STATUSES.map(s => <button key={s} type="button" disabled={disabled} onClick={() => set({ status: s })}>{s}</button>)}</div>
  </>;
  const text = (key: string, label: Key, value: string | undefined | null, placeholder?: string) => (
    <label className="field">{t(label)}
      <input value={value ?? ""} placeholder={placeholder} spellCheck={false} disabled={disabled} onChange={e => set({ [key]: e.target.value })} />
    </label>
  );

  switch (a.type) {
    case "breakpoint":
      return <div className="field">{t("action.pauseOn")}
        <Seg label={t("action.pauseOn")} value={a.on ?? "request"} onChange={on => !disabled && set({ on })}
          options={[["request", t("bp.request")], ["response", t("bp.response")], ["both", t("bp.both")]]} />
      </div>;
    case "mock":
      return <>
        <div className="row2">{statusField(a.status)}</div>
        {text("contentType", "action.contentType", a.contentType, "application/json")}
        <div className="field">{t("common.headers")}<HeadersEditor value={a.headers ?? []} onChange={headers => set({ headers })} /></div>
        <div className="field">{t("common.body")}<CodeEditor value={a.body ?? ""} onChange={body => set({ body })} language={languageOf(a.contentType)} height={160} readOnly={disabled} /></div>
      </>;
    case "redirect":
      return <>{text("url", "action.url", a.url, "http://localhost:5200")}<span className="note">{t("action.redirectHint")}</span></>;
    case "setHeader":
      return <div className="row2">{text("name", "common.name", a.name, "X-Tenant")}{text("value", "common.value", a.value, "acme")}</div>;
    case "removeHeader":
      return text("name", "common.name", a.name, "Authorization");
    case "setQuery":
      return <>
        <div className="row2">
          {text("name", "common.name", a.name, "page")}
          {a.value === null ? <div className="field">{t("common.value")}<span className="note" style={{ paddingTop: 7 }}>{t("action.queryRemoved")}</span></div>
            : text("value", "common.value", a.value, "2")}
        </div>
        <Check checked={a.value === null} disabled={disabled} onChange={rm => set({ value: rm ? null : "" })} label={t("action.queryRemove")} />
      </>;
    case "replaceBody":
      return <>
        <div className="row2">{text("find", "action.find", a.find)}{text("replace", "action.replace", a.replace)}</div>
        <Check checked={!!a.regex} disabled={disabled} onChange={regex => set({ regex })} label={t("action.regex")} hint={t("action.regexHint")} />
      </>;
    case "setBody":
      return <>
        {text("contentType", "action.contentType", a.contentType, "application/json")}
        <div className="field">{t("common.body")}<CodeEditor value={a.body ?? ""} onChange={body => set({ body })} language={languageOf(a.contentType)} height={160} readOnly={disabled} /></div>
      </>;
    case "setJson":
      return <>
        <div className="row2">{text("path", "action.jsonPath", a.path, "$.order.items[0].qty")}{text("value", "action.jsonValue", a.value, '42 or "text" or {"a":1}')}</div>
        <span className="note">{t("action.setJsonHint")}</span>
      </>;
    case "setStatus":
      return <div className="row2">{statusField(a.status)}</div>;
    case "delay":
      return <div className="row2">
        <label className="field">{t("action.ms")}
          <input type="number" min={0} value={a.ms ?? 0} disabled={disabled} onChange={e => set({ ms: Number(e.target.value) })} />
        </label>
        <div className="presets" style={{ alignSelf: "end", paddingBottom: 6 }}>{[250, 1000, 3000, 10000].map(ms => <button key={ms} type="button" disabled={disabled} onClick={() => set({ ms })}>{ms} ms</button>)}</div>
      </div>;
    case "fail":
      return <>
        <div className="field">{t("action.failKind")}
          <Seg label={t("action.failKind")} value={a.kind ?? "status"} onChange={kind => !disabled && set({ kind })}
            options={[["status", t("fail.status")], ["abort", t("fail.abort")], ["timeout", t("fail.timeout")]]} />
        </div>
        <span className="note">{t(`fail.${a.kind ?? "status"}.desc`)}</span>
        {(a.kind ?? "status") === "status" && <div className="row2">{statusField(a.status)}</div>}
      </>;
    case "tag":
      return <div className="row2">
        {text("label", "action.label", a.label, "slow")}
        <div className="field">{t("action.color")}
          <div style={{ display: "flex", gap: 6, alignItems: "center" }}>
            <input type="color" value={a.color ?? "#f59f00"} disabled={disabled} onChange={e => set({ color: e.target.value })} style={{ width: 40, height: 30, padding: 2 }} />
            {COLORS.map(c => <button key={c} type="button" aria-label={c} disabled={disabled} onClick={() => set({ color: c })}
              style={{ width: 20, height: 20, borderRadius: 6, background: c, border: a.color === c ? "2px solid #fff" : "1px solid var(--line2)" }} />)}
          </div>
        </div>
      </div>;
  }
}

export function PhaseSelect({ a, onChange, disabled }: { a: RuleAction; onChange: (a: RuleAction) => void; disabled?: boolean }) {
  const t = useT();
  const def = DEFAULT_PHASE[a.type];
  if (!def) return null;
  const value = ("phase" in a && a.phase) || def;
  return (
    <Seg label={t("action.phase")} value={value} onChange={phase => !disabled && onChange({ ...a, phase } as RuleAction)}
      options={[["request", t("phase.request")], ["response", t("phase.response")]]} />
  );
}
