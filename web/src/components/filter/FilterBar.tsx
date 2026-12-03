import { useEffect, useRef, useState, type RefObject } from "react";
import { AlertOctagon, Braces, Clock, Hand, Plug, SlidersHorizontal, Sparkles, Star, X } from "lucide-react";
import { api } from "../../api/client";
import { useT, type Key } from "../../i18n";
import { applyFilter, fail, useStore } from "../../state/store";
import type { ParseResult } from "../../types";
import { ExpressionInput } from "./ExpressionInput";
import { FilterBuilder } from "./FilterBuilder";

const QUICK: { label: Key; expr: string; icon: typeof Clock }[] = [
  { label: "quick.errors", expr: "status>=400 or state:failed", icon: AlertOctagon },
  { label: "quick.slow", expr: "duration>1s", icon: Clock },
  { label: "quick.paused", expr: "state:paused*", icon: Hand },
  { label: "quick.mocked", expr: "state:mocked", icon: Sparkles },
  { label: "quick.json", expr: "type:json", icon: Braces },
  { label: "quick.websocket", expr: "kind:websocket", icon: Plug },
];

const SAVED = "midway.savedFilters";
type Saved = { name: string; text: string };
const loadSaved = (): Saved[] => { try { return JSON.parse(localStorage.getItem(SAVED) ?? "[]") as Saved[]; } catch { return []; } };

/** Combines two expressions with AND through the server's AST, so precedence stays right. */
async function and(a: string, b: string) {
  if (!a.trim()) return b;
  const [x, y] = await Promise.all([api.parse(a), api.parse(b)]);
  if (!x.ast || !y.ast) return a;
  return (await api.format({ type: "and", children: [x.ast, y.ast] })).text;
}

export function FilterBar({ inputRef }: { inputRef: RefObject<HTMLInputElement | null> }) {
  const t = useT();
  const applied = useStore(s => s.filter);
  const filtered = useStore(s => s.filtered);
  const total = useStore(s => s.order.length);
  const [text, setText] = useState(applied);
  const [builder, setBuilder] = useState(false);
  const [saved, setSaved] = useState(loadSaved);
  const lastApplied = useRef(applied);
  const bar = useRef<HTMLDivElement>(null);

  // The filter changed from elsewhere (listener chip, "filter by this"): show it.
  useEffect(() => {
    if (applied !== lastApplied.current) { lastApplied.current = applied; setText(applied); }
  }, [applied]);

  useEffect(() => {
    if (!builder) return;
    const down = (e: MouseEvent) => { if (!bar.current?.contains(e.target as Node)) setBuilder(false); };
    const key = (e: KeyboardEvent) => { if (e.key === "Escape") setBuilder(false); };
    document.addEventListener("mousedown", down);
    document.addEventListener("keydown", key);
    return () => { document.removeEventListener("mousedown", down); document.removeEventListener("keydown", key); };
  }, [builder]);

  const onParsed = (value: string, r: ParseResult) => {
    if (!r.ok) return; // keep showing the last valid result while the text is broken
    const next = r.ast ? value.trim() : "";
    if (next === lastApplied.current) return;
    lastApplied.current = next;
    void applyFilter(next);
  };

  // Clearing needs no parse: apply it at once (also survives switching to the rules view right away).
  const edit = (value: string) => {
    setText(value);
    if (!value.trim() && lastApplied.current) { lastApplied.current = ""; void applyFilter(""); }
  };

  const quick = async (expr: string, add: boolean) => {
    try { edit(add ? await and(text, expr) : text.trim() === expr ? "" : expr); } catch (e) { fail(e); }
  };

  const persist = (list: Saved[]) => { setSaved(list); localStorage.setItem(SAVED, JSON.stringify(list)); };
  const save = () => {
    const name = prompt(t("filter.saveName"), text.trim().slice(0, 40));
    if (name?.trim()) persist([...saved.filter(s => s.name !== name.trim()), { name: name.trim(), text: text.trim() }]);
  };

  return (
    <div className="filterbar" ref={bar}>
      <ExpressionInput value={text} onChange={edit} onParsed={onParsed} inputRef={inputRef}
        placeholder={t("filter.placeholder")} label={t("filter.label")} onEscape={() => inputRef.current?.blur()}
        extra={<>
          <button type="button" className={`btn${builder ? " on" : " ghost"}`} aria-expanded={builder} onClick={() => setBuilder(b => !b)} title={t("builder.open")}>
            <SlidersHorizontal /><span className="lbltxt">{t("builder.button")}</span>
          </button>
          <button type="button" className="btn ghost icon" disabled={!text.trim()} aria-label={t("filter.save")} title={t("filter.save")} onClick={save}><Star /></button>
          <span className="count" title={t("filter.countHint")}>{filtered ? `${filtered.length} / ${total}` : total}</span>
        </>} />
      <div className="quick">
        {QUICK.map(q => (
          <button key={q.expr} type="button" className={`qchip${text.trim() === q.expr ? " on" : ""}`} title={`${q.expr} — ${t("filter.quickHint")}`}
            onClick={e => void quick(q.expr, e.shiftKey)}><q.icon />{t(q.label)}</button>
        ))}
        {saved.length > 0 && <span className="sep" style={{ height: 14 }} />}
        {saved.map(s => (
          <span key={s.name} className={`qchip${text.trim() === s.text ? " on" : ""}`}>
            <button type="button" className="link" style={{ color: "inherit", display: "inline-flex", gap: 6, alignItems: "center" }} title={s.text}
              onClick={() => edit(text.trim() === s.text ? "" : s.text)}><Star />{s.name}</button>
            <button type="button" className="link x" aria-label={t("filter.deleteSaved", { name: s.name })} title={t("filter.deleteSaved", { name: s.name })}
              onClick={() => persist(saved.filter(x => x !== s))}><X /></button>
          </span>
        ))}
      </div>
      {builder && <FilterBuilder text={text} onChange={setText} onClose={() => setBuilder(false)} />}
    </div>
  );
}
