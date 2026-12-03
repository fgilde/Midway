import { memo, useEffect, useRef, useState } from "react";
import { useVirtualizer } from "@tanstack/react-virtual";
import { Ban, Loader2, Lock, Pause, Pencil, Play, Plug, Repeat, Sparkles, XCircle } from "lucide-react";
import { api } from "../api/client";
import { useT } from "../i18n";
import { duration, hms, methodClass, size, statusClass } from "../lib/format";
import { fail, select, useStore, useVisibleNewestFirst } from "../state/store";
import type { ExchangeSummary } from "../types";

const ROW = 50;

function retryNumber(x: ExchangeSummary, byId: Map<number, ExchangeSummary>) {
  let n = 1;
  for (let cur = x.retryOf !== null ? byId.get(x.retryOf) : undefined; cur?.retryOf != null && n < 50; cur = byId.get(cur.retryOf)) n++;
  return n;
}

export function ExchangeList() {
  const t = useT();
  const ids = useVisibleNewestFirst();
  const byId = useStore(s => s.byId);
  useStore(s => s.rev); // rows read from the mutable map
  const selectedId = useStore(s => s.selectedId);
  const follow = useStore(s => s.follow);
  const paused = useStore(s => s.paused);
  const filter = useStore(s => s.filter);
  const scroller = useRef<HTMLDivElement>(null);

  const v = useVirtualizer({ count: ids.length, getScrollElement: () => scroller.current, estimateSize: () => ROW, overscan: 12 });

  // Bring a newly selected row into view (the top while following live). Only on selection
  // changes: new traffic must not yank the list back while the user scrolls elsewhere.
  const idsRef = useRef(ids);
  useEffect(() => { idsRef.current = ids; });
  useEffect(() => {
    const index = selectedId === null ? -1 : idsRef.current.indexOf(selectedId);
    if (index >= 0) v.scrollToIndex(index, { align: follow ? "start" : "auto" });
  }, [selectedId, follow, v]);

  const resumeAll = async () => { try { await api.resumeAll(); } catch (e) { fail(e); } };

  return (
    <>
      {paused.size > 0 && (
        <div className="pbanner" role="status">
          <Pause />
          <span>{t("paused.banner", { n: paused.size })}</span>
          <button type="button" className="btn amber sm" onClick={() => void resumeAll()} title="Shift+F8"><Play />{t("paused.continueAll")}</button>
        </div>
      )}
      <div className="rows" ref={scroller} role="listbox" aria-label={t("list.label")} aria-activedescendant={selectedId !== null ? `x${selectedId}` : undefined} tabIndex={0}>
        {!ids.length && <div className="empty-list">{filter ? t("list.noMatches") : t("list.empty")}</div>}
        <div style={{ height: v.getTotalSize(), position: "relative" }}>
          {v.getVirtualItems().map(item => {
            const x = byId.get(ids[item.index]);
            if (!x) return null;
            return <Row key={x.id} x={x} top={item.start} selected={x.id === selectedId}
              retry={x.retryOf !== null ? retryNumber(x, byId) : 0} />;
          })}
        </div>
      </div>
    </>
  );
}

const Row = memo(function Row({ x, top, selected, retry }: { x: ExchangeSummary; top: number; selected: boolean; retry: number }) {
  const t = useT();
  const [fresh] = useState(() => Date.now() - Date.parse(x.time) < 1500);
  const isPaused = x.state === "pausedRequest" || x.state === "pausedResponse";
  const d = new Date(x.time);
  const status = x.status ?? (isPaused ? "⏸" : x.state === "failed" || x.state === "aborted" ? "ERR" : x.state === "pending" ? "…" : "—");

  return (
    <div id={`x${x.id}`} role="option" aria-selected={selected}
      className={`row${selected ? " sel" : ""}${isPaused ? " paused" : ""}${retry ? " retry" : ""}${fresh ? " fresh" : ""}`}
      style={{ top, height: ROW }} onClick={() => select(x.id)}>
      {x.color && <span className="stripe" style={{ background: x.color }} />}
      <span className={methodClass(x.method)} title={x.method}>{x.method}</span>
      <div className="rmain">
        <div className="rpath" title={x.url}>
          {isPaused && <Pause className="ico-paused" aria-label={t(`state.${x.state}`)} />}
          {x.state === "pending" && <Loader2 className="ico-pending" aria-label={t("state.pending")} />}
          {x.state === "failed" && <XCircle className="ico-failed" aria-label={t("state.failed")} />}
          {x.state === "aborted" && <Ban className="ico-failed" aria-label={t("state.aborted")} />}
          {x.state === "mocked" && <Sparkles className="ico-mocked" aria-label={t("state.mocked")} />}
          {x.kind === "websocket" && <Plug className="ico-kind" aria-label="WebSocket" />}
          {x.kind === "tunnel" && <Lock className="ico-kind" aria-label={t("kind.tunnel")} />}
          {x.modified && <Pencil className="ico-mod" aria-label={t("list.modified")} />}
          <span className="p">{x.kind === "tunnel" ? x.host : x.path}<span className="q">{x.kind === "tunnel" ? "" : x.query}</span></span>
        </div>
        <div className="rsub">
          {retry > 0 && <span className="rb" title={t("list.retryOf", { id: x.retryOf! })}><Repeat size={10} /> {t("list.retry", { n: retry })}</span>}
          <span>{hms(d)}</span>
          <span>·</span>
          <span style={{ overflow: "hidden", textOverflow: "ellipsis" }}>{x.host}</span>
          {x.responseSize > 0 && <><span>·</span><span>{size(x.responseSize)}</span></>}
          {x.tags.map(tag => <span key={tag} className="tag" style={x.color ? { color: x.color } : undefined}>{tag}</span>)}
        </div>
      </div>
      <div className="rright">
        <span className={`code ${statusClass(x.status)}`} style={x.status ? undefined : isPaused ? { color: "var(--warn)" } : x.state === "failed" || x.state === "aborted" ? { color: "var(--err)" } : undefined}>{status}</span>
        <span className="dur">{x.durationMs != null ? duration(x.durationMs) : ""}</span>
      </div>
    </div>
  );
});
