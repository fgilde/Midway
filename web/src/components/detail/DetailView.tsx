import { useEffect, useState, type ReactNode } from "react";
import { AlertTriangle, ExternalLink, Filter, PencilLine, RotateCw, Wand2 } from "lucide-react";
import { api, ApiError } from "../../api/client";
import { useLang, useT, type Key } from "../../i18n";
import { ago, date, duration, hmsMs, methodClass, size, statusClass } from "../../lib/format";
import { curl, harEntry, header, rawRequest, rawResponse } from "../../lib/http";
import { remember } from "../../lib/suggest";
import { addToFilter, copy, fail, select, useCan, useStore } from "../../state/store";
import type { Exchange, Header } from "../../types";
import { KvTable, Menu } from "../ui";
import { BodyViewer } from "./BodyViewer";
import { Insights } from "./Insights";
import { Frames, MiniTiming, Modifications, Timing } from "./Panels";
import { PausedEditor } from "./PausedEditor";

/** The full exchange for an id, refetched (debounced) whenever its summary changes. */
function useExchange(id: number) {
  const summary = useStore(s => s.byId.get(id));
  const paused = useStore(s => s.paused.get(id));
  const [fetched, setX] = useState<Exchange | null>(null);
  useEffect(() => {
    if (paused) { remember(paused.exchange); return; }
    let live = true;
    const h = setTimeout(() => {
      api.exchange(id).then(
        e => { if (live) { setX(e); remember(e); } },
        e => { if (live && !(e instanceof ApiError && e.status === 404)) fail(e); });
    }, 60);
    return () => { live = false; clearTimeout(h); };
  }, [id, summary, paused]);
  const x = paused?.exchange ?? fetched;
  return x?.id === id ? x : null;
}

type Tab = "request" | "response" | "query" | "insights" | "frames" | "mods" | "timing";
const HOP = new Set(["host", "content-length", "connection", "transfer-encoding", "keep-alive"]);

export function DetailView({ id }: { id: number }) {
  const t = useT();
  const lang = useLang(s => s.lang);
  const x = useExchange(id);
  const isPaused = useStore(s => s.paused.has(id));
  const dashboardUrl = useStore(s => s.info?.dashboardUrl);
  const listener = useStore(s => s.listeners.find(l => l.id === x?.listener));
  const can = useCan();
  const [tab, setTab] = useState<Tab>("request");
  const [, tick] = useState(0);
  useEffect(() => { const h = setInterval(() => tick(n => n + 1), 5000); return () => clearInterval(h); }, []);

  if (!x) return <div className="detail-in"><div className="note">{t("common.loading")}</div></div>;

  const url = x.url, qi = url.indexOf("?");
  const received = new Date(x.time);
  const ua = header(x.request.headers, "user-agent");
  const query = [...new URL(url, "http://x").searchParams];
  const cookies = header(x.request.headers, "cookie") ? 1 : 0;
  const insightsCount = cookies + (x.response?.headers ?? []).filter(([k]) => k.toLowerCase() === "set-cookie").length
    + (header(x.request.headers, "authorization") ? 1 : 0);
  const tabs: [Tab, Key, string | number][] = [
    ["request", "tab.request", x.request.headers.length],
    ["response", "tab.response", x.response ? x.response.status : ""],
    ["query", "tab.query", query.length],
    ["insights", "tab.insights", insightsCount],
    ...(x.kind === "websocket" || x.frames > 0 ? [["frames", "tab.frames", x.frames] as [Tab, Key, number]] : []),
    ["mods", "tab.mods", x.modifications.length],
    ["timing", "tab.timing", ""],
  ];
  const active = tabs.some(([k]) => k === tab) ? tab : "request";

  const filterHeader = (field: "h" | "rh") => (k: string, v: string) => void addToFilter({ field, key: k.toLowerCase(), value: v });
  const bodyOf = active === "response" ? x.response?.body : x.request.body;

  const replay = async () => {
    try { const { id: newId } = await api.replay(x.id); select(newId); } catch (e) { fail(e); }
  };
  const editResend = () => useStore.setState({
    dialog: {
      kind: "compose", draft: {
        listener: x.listener, method: x.request.method, url: x.originalUrl || x.url,
        headers: x.request.headers.filter(([k]) => !HOP.has(k.toLowerCase())) as Header[],
        body: x.request.body?.text ?? "",
      },
    },
  });
  const createRule = () => useStore.setState({
    view: "rules",
    editingRule: { id: "", name: `${x.method} ${x.path}`, enabled: true, when: `${x.method} ${x.path}`, stop: false, source: "user", hits: 0, actions: [] },
  });

  const statusText = x.status ? `${x.status}${x.response?.reason ? ` ${x.response.reason}` : ""}` : t(`state.${x.state}`);

  return (
    <div className="detail-in">
      {isPaused && <PausedEditor key={`${x.id}-${x.state}`} x={x} />}
      <div className="dhead">
        <span className={`${methodClass(x.method)} big`}>{x.method}</span>
        <div className="url">
          {qi < 0 ? url : <>{url.slice(0, qi)}<span className="q">{url.slice(qi)}</span></>}
          {x.originalUrl && x.originalUrl !== x.url && <span className="orig">{t("detail.originalUrl")}: {x.originalUrl}</span>}
        </div>
        <Menu label={t("detail.filterMenu")} button={<Filter />} className="btn ghost sm icon">
          {close => <>
            <div className="hint">{t("detail.filterMenuHint")}</div>
            {([["method", x.method], ["host", x.host], ["path", x.path], ...(x.status ? [["status", String(x.status)]] : []), ["listener", x.listener], ...(x.traceId ? [["trace", x.traceId]] : [])] as [string, string][])
              .map(([f, v]) => (
                <button key={f} type="button" role="menuitem" onClick={() => { close(); void addToFilter({ field: f, value: v }); }}>
                  <Filter /><span className="mono">{f}:{v.length > 40 ? `${v.slice(0, 40)}…` : v}</span>
                </button>
              ))}
          </>}
        </Menu>
      </div>
      <div className="actions">
        <button type="button" className="btn ghost sm" onClick={() => void copy(curl(x))} title={t("detail.copyCurl")}>cURL</button>
        <button type="button" className="btn ghost sm" onClick={() => void copy(active === "response" ? rawResponse(x) : rawRequest(x))} title={t("detail.copyRaw")}>Raw</button>
        <button type="button" className="btn ghost sm" onClick={() => void copy(bodyOf?.text ?? bodyOf?.base64 ?? "")} title={t("detail.copyBody")}>Body</button>
        <button type="button" className="btn ghost sm" onClick={() => void copy(JSON.stringify(x, null, 2))} title={t("detail.copyJson")}>JSON</button>
        <button type="button" className="btn ghost sm" onClick={() => void copy(JSON.stringify(harEntry(x), null, 2))} title={t("detail.copyHar")}>HAR</button>
        {can.edit && <span className="sep" />}
        {can.edit && x.kind === "http" && <>
          <button type="button" className="btn ghost sm" onClick={() => void replay()} title={t("detail.replayHint")}><RotateCw />{t("detail.replay")}</button>
          <button type="button" className="btn ghost sm" onClick={editResend}><PencilLine />{t("detail.editResend")}</button>
        </>}
        {can.edit && <button type="button" className="btn ghost sm" onClick={createRule}><Wand2 />{t("detail.createRule")}</button>}
      </div>

      {x.error && <div className="errbox" role="alert"><AlertTriangle />{x.error}</div>}

      <div className="meta">
        <Card l={t("card.received")} v={hmsMs(received)} s={`${date(received, lang)} · ${ago(received, lang)}`} />
        <Card l={t("card.duration")} v={duration(x.durationMs)} s={<MiniTiming x={x} />} />
        <Card l={t("card.status")} v={<span className={statusClass(x.status)}>{statusText}</span>}
          s={x.tags.length ? x.tags.join(", ") : x.response?.httpVersion ?? x.request.httpVersion}
          onFilter={x.status ? () => void addToFilter({ field: "status", value: String(x.status) }) : undefined} />
        <Card l={t("card.size")} v={`↑ ${size(x.requestSize)} · ↓ ${size(x.responseSize)}`} s={x.responseContentType ?? x.requestContentType ?? ""} />
        <Card l={t("card.host")} v={x.host} s={x.scheme.toUpperCase()} onFilter={() => void addToFilter({ field: "host", value: x.host })} />
        <Card l={t("card.client")} v={x.client.ip} s={t("card.port", { port: x.client.port })} onFilter={() => void addToFilter({ field: "client", value: x.client.ip })} />
        <Card l={t("card.listener")} v={listener?.name ?? x.listener} s={listener ? `${t(`mode.${listener.mode}`)} · :${listener.port}` : ""}
          onFilter={() => void addToFilter({ field: "listener", value: x.listener })} />
        {x.tls && <Card l="TLS" v={x.tls.version} s={x.tls.sni ? `SNI ${x.tls.sni}` : ""} />}
        {x.traceId && <Card l={t("card.trace")} v={dashboardUrl
          ? <a href={`${dashboardUrl.replace(/\/$/, "")}/traces/detail/${x.traceId}`} target="_blank" rel="noreferrer noopener">{x.traceId} <ExternalLink size={11} /></a>
          : x.traceId} s={dashboardUrl ? t("card.traceHint") : ""} onFilter={() => void addToFilter({ field: "trace", value: x.traceId! })} />}
        {ua && <Card wide l="User-Agent" v={ua} onFilter={() => void addToFilter({ field: "h", key: "user-agent", value: ua })} />}
      </div>

      <nav className="tabs" role="tablist">
        {tabs.map(([k, l, n]) => (
          <button key={k} type="button" role="tab" aria-selected={active === k} className={`tab${active === k ? " on" : ""}`} onClick={() => setTab(k)}>
            {t(l)}{n !== "" && <span className={`n${k === "mods" && n ? " amber" : ""}`}>{n}</span>}
          </button>
        ))}
      </nav>

      <div role="tabpanel">
        {active === "request" && <>
          <h4 className="sec">{t("common.headers")} <span className="badge dim">{x.request.httpVersion}</span></h4>
          <KvTable rows={x.request.headers} onFilter={filterHeader("h")} />
          <h4 className="sec">{t("common.body")}</h4>
          <BodyViewer key={`q${x.id}`} body={x.request.body} exchangeId={x.id} side="request" />
        </>}
        {active === "response" && (x.response ? <>
          <h4 className="sec">{t("common.headers")} <span className="badge dim">{x.response.httpVersion}</span></h4>
          <KvTable rows={x.response.headers} onFilter={filterHeader("rh")} />
          <h4 className="sec">{t("common.body")}</h4>
          <BodyViewer key={`s${x.id}`} body={x.response.body} exchangeId={x.id} side="response" />
        </> : <div className="note">{x.state === "pending" || isPaused ? t("detail.noResponseYet") : t("detail.noResponse")}</div>)}
        {active === "query" && <KvTable rows={query} empty={t("detail.noQuery")} onFilter={(k, v) => void addToFilter({ field: "q", key: k, value: v })} />}
        {active === "insights" && <Insights x={x} onFilter={filterHeader("h")} />}
        {active === "frames" && <Frames x={x} />}
        {active === "mods" && <Modifications x={x} />}
        {active === "timing" && <Timing x={x} />}
      </div>
    </div>
  );
}

function Card({ l, v, s, wide, onFilter }: { l: string; v: ReactNode; s?: ReactNode; wide?: boolean; onFilter?: () => void }) {
  const t = useT();
  return (
    <div className={`card${wide ? " wide" : ""}`}>
      <div className="l">{l}</div>
      <div className="v" title={typeof v === "string" ? v : undefined}>{v}</div>
      {s && <div className="s">{s}</div>}
      {onFilter && <button type="button" className="fby" aria-label={t("detail.filterBy", { what: l })} title={t("detail.filterBy", { what: l })} onClick={onFilter}><Filter /></button>}
    </div>
  );
}
