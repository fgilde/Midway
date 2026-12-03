import { useEffect, useRef, useState, type CSSProperties, type ReactNode } from "react";
import { Filter, Plus, X } from "lucide-react";
import { useT } from "../i18n";
import { copy } from "../state/store";
import type { Header } from "../types";

/** A native modal <dialog>: focus trap, Esc and backdrop come for free. */
export function Modal({ onClose, wide, label, children }: { onClose: () => void; wide?: boolean; label: string; children: ReactNode }) {
  const ref = useRef<HTMLDialogElement>(null);
  useEffect(() => {
    const d = ref.current!;
    d.showModal();
    return () => d.close();
  }, []);
  return (
    <dialog ref={ref} className={wide ? "wide" : ""} aria-label={label}
      onCancel={e => { e.preventDefault(); onClose(); }}
      onMouseDown={e => { if (e.target === ref.current) onClose(); }}>
      {children}
    </dialog>
  );
}

export function Seg<V extends string>({ value, options, onChange, label }: {
  value: V; options: [V, string][]; onChange: (v: V) => void; label: string;
}) {
  return (
    <div className="seg" role="radiogroup" aria-label={label}>
      {options.map(([v, l]) => (
        <button key={v} type="button" role="radio" aria-checked={v === value} className={v === value ? "on" : ""} onClick={() => onChange(v)}>{l}</button>
      ))}
    </div>
  );
}

export function Check({ checked, onChange, label, hint, disabled }: {
  checked: boolean; onChange: (v: boolean) => void; label: ReactNode; hint?: ReactNode; disabled?: boolean;
}) {
  return (
    <label className="check">
      <input type="checkbox" className="switch" checked={checked} disabled={disabled} onChange={e => onChange(e.target.checked)} />
      <span>{label}{hint && <small>{hint}</small>}</span>
    </label>
  );
}

const JSON_TOKEN = /("(?:\\u[a-fA-F0-9]{4}|\\[^u]|[^\\"])*"(\s*:)?|\b(?:true|false)\b|\bnull\b|-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?)/g;
const HIGHLIGHT_LIMIT = 300_000;

/** Pretty JSON with syntax colours, built from React text nodes (never HTML strings). */
export function JsonView({ value }: { value: unknown }) {
  const text = JSON.stringify(value, null, 2) ?? "";
  if (text.length > HIGHLIGHT_LIMIT) return <pre className="code">{text}</pre>;
  const out: ReactNode[] = [];
  let last = 0, i = 0;
  for (const m of text.matchAll(JSON_TOKEN)) {
    if (m.index > last) out.push(text.slice(last, m.index));
    const tok = m[0];
    const cls = tok.startsWith('"') ? (m[2] ? "key" : "str") : tok === "true" || tok === "false" ? "bool" : tok === "null" ? "null" : "num";
    out.push(<span key={i++} className={cls}>{tok}</span>);
    last = m.index + tok.length;
  }
  out.push(text.slice(last));
  return <pre className="code">{out}</pre>;
}

export type FilterBy = (key: string, value: string) => void;

/** Key/value table: click a row to copy the value; optional "filter by this" button per row. */
export function KvTable({ rows, onFilter, empty }: { rows: Header[]; onFilter?: FilterBy; empty?: string }) {
  const t = useT();
  if (!rows.length) return <div className="note">{empty ?? t("common.none")}</div>;
  return (
    <table className="kv">
      <tbody>
        {rows.map(([k, v], i) => (
          <tr key={i} className="cp" title={t("common.clickToCopy")} onClick={() => void copy(v)}>
            <td className="k">{k}</td>
            <td className="v">{v}</td>
            {onFilter && (
              <td className="a">
                <button type="button" className="fby" aria-label={t("detail.filterBy", { what: k })} title={t("detail.filterBy", { what: k })}
                  onClick={e => { e.stopPropagation(); onFilter(k, v); }}><Filter /></button>
              </td>
            )}
          </tr>
        ))}
      </tbody>
    </table>
  );
}

/** Editable list of [name, value] pairs. */
export function HeadersEditor({ value, onChange }: { value: Header[]; onChange: (h: Header[]) => void }) {
  const t = useT();
  const setAt = (i: number, h: Header) => onChange(value.map((x, j) => (j === i ? h : x)));
  return (
    <div className="hedit">
      {value.map(([k, v], i) => (
        <div className="hr" key={i}>
          <input className="k" value={k} placeholder={t("common.name")} aria-label={t("common.name")} spellCheck={false} onChange={e => setAt(i, [e.target.value, v])} />
          <input value={v} placeholder={t("common.value")} aria-label={t("common.value")} spellCheck={false} onChange={e => setAt(i, [k, e.target.value])} />
          <button type="button" aria-label={t("common.remove")} title={t("common.remove")} onClick={() => onChange(value.filter((_, j) => j !== i))}><X /></button>
        </div>
      ))}
      <div><button type="button" className="btn ghost sm" onClick={() => onChange([...value, ["", ""]])}><Plus />{t("common.addHeader")}</button></div>
    </div>
  );
}

/** Button with a dropdown; closes on outside click, Esc, or picking an item. The popup is fixed-
 * positioned so scrolling containers (the listeners bar) cannot clip it. */
export function Menu({ button, label, children, left, className = "btn ghost" }: {
  button: ReactNode; label: string; children: (close: () => void) => ReactNode; left?: boolean; className?: string;
}) {
  const [pos, setPos] = useState<CSSProperties | null>(null);
  const ref = useRef<HTMLDivElement>(null);
  const btn = useRef<HTMLButtonElement>(null);
  const close = () => setPos(null);
  useEffect(() => {
    if (!pos) return;
    const down = (e: MouseEvent) => { if (!ref.current?.contains(e.target as Node)) setPos(null); };
    const key = (e: KeyboardEvent) => { if (e.key === "Escape") { setPos(null); btn.current?.focus(); } };
    document.addEventListener("mousedown", down);
    document.addEventListener("keydown", key);
    window.addEventListener("resize", close);
    return () => {
      document.removeEventListener("mousedown", down);
      document.removeEventListener("keydown", key);
      window.removeEventListener("resize", close);
    };
  }, [pos]);
  const toggle = () => {
    if (pos) return setPos(null);
    const r = btn.current!.getBoundingClientRect();
    setPos(left || r.left < 240
      ? { position: "fixed", top: r.bottom + 6, left: r.left, right: "auto" }
      : { position: "fixed", top: r.bottom + 6, right: window.innerWidth - r.right, left: "auto" });
  };
  return (
    <div className="menu" ref={ref}>
      <button ref={btn} type="button" className={className} aria-haspopup="menu" aria-expanded={!!pos} aria-label={label} title={label} onClick={toggle}>{button}</button>
      {pos && <div className="menu-pop" style={pos} role="menu">{children(close)}</div>}
    </div>
  );
}
