import { ArrowDown, ArrowUp, Wand2, X } from "lucide-react";
import { useT, type Key } from "../../i18n";
import { duration, hmsMs, size } from "../../lib/format";
import { b64bytes, tryJson } from "../../lib/http";
import { useStore } from "../../state/store";
import type { Exchange } from "../../types";
import { JsonView } from "../ui";

interface Segment { key: Key; cls: string; start: number; ms: number }

/** Where the time went, as offsets from `received` in ms. */
function segments(x: Exchange): { total: number; parts: Segment[] } {
  const t = x.timings;
  const at = (s: string | null) => (s ? Math.max(0, Date.parse(s) - Date.parse(t.received)) : null);
  const total = x.durationMs ?? at(t.completed) ?? 0;
  const us = at(t.upstreamStart), uh = at(t.upstreamHeaders);
  const parts: Segment[] = [];
  if (t.requestPausedMs > 0) parts.push({ key: "timing.pausedRequest", cls: "t-pq", start: 0, ms: t.requestPausedMs });
  if (us !== null && us - t.requestPausedMs > 1) parts.push({ key: "timing.before", cls: "t-recv", start: t.requestPausedMs, ms: us - t.requestPausedMs });
  if (us !== null && uh !== null) parts.push({ key: "timing.wait", cls: "t-wait", start: us, ms: uh - us });
  if (uh !== null && t.responsePausedMs > 0) parts.push({ key: "timing.pausedResponse", cls: "t-ps", start: uh, ms: t.responsePausedMs });
  if (uh !== null) {
    const from = uh + t.responsePausedMs;
    if (total - from > 0.5) parts.push({ key: "timing.receive", cls: "t-recv", start: from, ms: total - from });
  }
  return { total, parts };
}

export function MiniTiming({ x }: { x: Exchange }) {
  const t = useT();
  const { total, parts } = segments(x);
  if (!total || !parts.length) return null;
  return (
    <div className="tbar" aria-hidden>
      {parts.map((p, i) => <i key={i} className={p.cls} style={{ width: `${(p.ms / total) * 100}%` }} title={`${t(p.key)}: ${duration(p.ms)}`} />)}
    </div>
  );
}

export function Timing({ x }: { x: Exchange }) {
  const t = useT();
  const { total, parts } = segments(x);
  if (!total) return <div className="note">{t("timing.none")}</div>;
  return (
    <div className="wf">
      {parts.map((p, i) => (
        <div key={i} style={{ display: "contents" }}>
          <span>{t(p.key)}</span>
          <div className="track"><i className={p.cls} style={{ left: `${(p.start / total) * 100}%`, width: `max(2px, ${(p.ms / total) * 100}%)` }} /></div>
          <span className="ms">{duration(p.ms)}</span>
        </div>
      ))}
      <span><b>{t("timing.total")}</b></span>
      <div className="track"><i className="t-wait" style={{ left: 0, width: "100%", opacity: .35 }} /></div>
      <span className="ms"><b>{duration(total)}</b></span>
    </div>
  );
}

export function Frames({ x }: { x: Exchange }) {
  const t = useT();
  if (!x.frameList.length) return <div className="note">{t("frames.none")}</div>;
  return (
    <div className="frames">
      {x.frameList.map((f, i) => {
        const json = f.text != null ? tryJson(f.text) : undefined;
        return (
          <div key={i} className="frame">
            <span className={`dir ${f.direction}`} title={t(f.direction === "up" ? "frames.up" : "frames.down")}>
              {f.type === "close" ? <X /> : f.direction === "up" ? <ArrowUp /> : <ArrowDown />}
            </span>
            <span className="t">{hmsMs(new Date(f.time))}</span>
            <div style={{ minWidth: 0 }}>
              {f.type === "close" ? <span className="note">{t("frames.close")}{f.text ? `: ${f.text}` : ""}</span>
                : json !== undefined && typeof json === "object" ? <JsonView value={json} />
                : f.text != null ? <pre>{f.text}</pre>
                : <pre className="dim">{[...b64bytes(f.base64 ?? "").subarray(0, 48)].map(b => b.toString(16).padStart(2, "0")).join(" ")}{f.size > 48 ? " …" : ""}</pre>}
            </div>
            <span className="sz">{f.type === "binary" ? `bin · ${size(f.size)}` : size(f.size)}</span>
          </div>
        );
      })}
    </div>
  );
}

/** Which rules changed what, plus the URL before and after a redirect. */
export function Modifications({ x }: { x: Exchange }) {
  const t = useT();
  const rules = useStore(s => s.rules);
  const openRule = (id: string) => {
    const rule = rules.find(r => r.id === id);
    if (rule) useStore.setState({ view: "rules", editingRule: rule });
  };
  return (
    <>
      {x.originalUrl && x.originalUrl !== x.url && <>
        <h4 className="sec">{t("mods.url")}</h4>
        <div className="diff"><div className="del">{x.originalUrl}</div><div className="add">{x.url}</div></div>
      </>}
      <h4 className="sec">{t("mods.rules")}</h4>
      {x.modifications.length ? (
        <div className="mods">
          {x.modifications.map((m, i) => (
            <div key={i} className="mod">
              <Wand2 />
              <div style={{ minWidth: 0 }}>
                <div><b>{m.ruleName}</b> <span className={`badge ${m.phase === "request" ? "info" : "mock"}`}>{t(m.phase === "request" ? "phase.request" : "phase.response")}</span></div>
                <div className="d">{m.description}</div>
              </div>
              {rules.some(r => r.id === m.ruleId) && <button type="button" className="link" onClick={() => openRule(m.ruleId)}>{t("mods.openRule")}</button>}
            </div>
          ))}
        </div>
      ) : <div className="note">{t("mods.none")}</div>}
    </>
  );
}
