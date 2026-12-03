import { useEffect, useRef, useState, type ReactNode, type RefObject } from "react";
import { Search, X } from "lucide-react";
import { api } from "../../api/client";
import { useT } from "../../i18n";
import type { ParseResult } from "../../types";

/** Text input for the expression language, checked live by the server (it owns the language). */
export function ExpressionInput({ value, onChange, onParsed, inputRef, placeholder, label, extra, onEscape }: {
  value: string;
  onChange: (text: string) => void;
  /** Called with every finished parse of the current text. */
  onParsed?: (text: string, result: ParseResult) => void;
  inputRef?: RefObject<HTMLInputElement | null>;
  placeholder: string;
  label: string;
  extra?: ReactNode;
  onEscape?: () => void;
}) {
  const t = useT();
  const [result, setResult] = useState<{ text: string; r: ParseResult } | null>(null);
  const parsed = useRef(onParsed);
  useEffect(() => { parsed.current = onParsed; });

  useEffect(() => {
    let live = true;
    const h = setTimeout(() => {
      if (!value.trim()) {
        const r: ParseResult = { ok: true, ast: null, normalized: "", error: null, warnings: [] };
        setResult({ text: value, r });
        parsed.current?.(value, r);
        return;
      }
      api.parse(value).then(r => {
        if (!live) return;
        setResult({ text: value, r });
        parsed.current?.(value, r);
      }, () => {});
    }, 150);
    return () => { live = false; clearTimeout(h); };
  }, [value]);

  const r = result?.text === value ? result.r : null;
  const bad = r && !r.ok;
  const normalized = r?.ok && r.normalized && r.normalized !== value.trim() ? r.normalized : null;

  return (
    <div style={{ flex: 1, minWidth: 0 }}>
      <div className="frow">
        <div className={`fx${bad ? " bad" : ""}`}>
          <Search aria-hidden />
          <input ref={inputRef} value={value} spellCheck={false} autoComplete="off" placeholder={placeholder} aria-label={label}
            aria-invalid={!!bad} onChange={e => onChange(e.target.value)}
            onKeyDown={e => { if (e.key === "Escape") { onChange(""); onEscape?.(); } }} />
          {value
            ? <button type="button" className="clear" aria-label={t("filter.clear")} title={t("filter.clear")} onClick={() => onChange("")}><X /></button>
            : <span className="kbd" aria-hidden>/</span>}
        </div>
        {extra}
      </div>
      {(bad || normalized || (r?.warnings.length ?? 0) > 0) && (
        <div className="fmsg" aria-live="polite">
          {bad && r.error && (
            <span className="err">{value}{"\n"}{" ".repeat(Math.max(0, Math.min(r.error.position, value.length)))}^ {r.error.message}</span>
          )}
          {normalized && <span className="norm" title={t("filter.normalized")}><b>≡</b> {normalized}</span>}
          {r?.warnings.map((w, i) => <span key={i} className="wrn">⚠ {w}</span>)}
        </div>
      )}
    </div>
  );
}
