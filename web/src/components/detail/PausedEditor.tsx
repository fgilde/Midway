import { useEffect, useState } from "react";
import { Ban, Pause, Play, PlayCircle, Sparkles } from "lucide-react";
import { api } from "../../api/client";
import { useT } from "../../i18n";
import { header, languageOf } from "../../lib/http";
import { fail, pausedKeys, useCan, useStore } from "../../state/store";
import type { Exchange, Header, ResumeBody } from "../../types";
import { CodeEditor } from "../editor/CodeEditor";
import { HeadersEditor } from "../ui";

const METHODS = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"];
const STATUSES = [200, 201, 204, 400, 401, 403, 404, 409, 500, 502, 503];

function Countdown({ id }: { id: number }) {
  const t = useT();
  const since = useStore(s => s.paused.get(id)?.since ?? null);
  const timeout = useStore(s => s.settings?.breakpointTimeoutSeconds ?? 0);
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => { const h = setInterval(() => setNow(Date.now()), 250); return () => clearInterval(h); }, []);
  if (!timeout || since === null) return <span className="countdown" title={t("paused.noTimeoutHint")}>{t("paused.noTimeout")}</span>;
  const left = Math.max(0, since + timeout * 1000 - now);
  const frac = left / (timeout * 1000);
  const r = 7, c = 2 * Math.PI * r;
  return (
    <span className="countdown" title={t("paused.timeoutHint", { s: timeout })}>
      <svg className="ring" viewBox="0 0 18 18" aria-hidden>
        <circle cx="9" cy="9" r={r} fill="none" stroke="var(--line2)" strokeWidth="2.5" />
        <circle cx="9" cy="9" r={r} fill="none" stroke={frac < .2 ? "var(--err)" : "var(--warn)"} strokeWidth="2.5"
          strokeDasharray={c} strokeDashoffset={c * (1 - frac)} transform="rotate(-90 9 9)" strokeLinecap="round" />
      </svg>
      {t("paused.autoContinue", { s: Math.ceil(left / 1000) })}
    </span>
  );
}

export function PausedEditor({ x }: { x: Exchange }) {
  const t = useT();
  const can = useCan();
  const phase = x.state === "pausedResponse" ? "response" : "request";
  const src = phase === "request" ? x.request : x.response;
  const body = src?.body ?? null;
  const binary = !!body && body.text == null && !!body.base64;
  const [method, setMethod] = useState(x.request.method);
  const [url, setUrl] = useState(x.request.url);
  const [status, setStatus] = useState(x.response?.status ?? 200);
  const [headers, setHeaders] = useState<Header[]>(src?.headers ?? []);
  const [text, setText] = useState(body?.text ?? "");
  const [mock, setMock] = useState<{ status: number; headers: Header[]; body: string } | null>(null);
  const [busy, setBusy] = useState(false);

  const changed = phase === "request"
    ? method !== x.request.method || url !== x.request.url || JSON.stringify(headers) !== JSON.stringify(x.request.headers) || text !== (body?.text ?? "")
    : status !== x.response?.status || JSON.stringify(headers) !== JSON.stringify(x.response?.headers ?? []) || text !== (body?.text ?? "");

  const resume = async (b: ResumeBody) => {
    setBusy(true);
    try { await api.resume(x.id, b); } catch (e) { fail(e); setBusy(false); }
  };
  const continueEdited = () => void resume(!changed || binary ? { action: "continue" }
    : phase === "request" ? { action: "continue", request: { method, url, headers, body: text } }
    : { action: "continue", response: { status, headers, body: text } });

  useEffect(() => {
    if (!can.edit) return;
    pausedKeys.continue = continueEdited;
    return () => { pausedKeys.continue = null; };
  });

  const resumeAll = async () => { try { await api.resumeAll(); } catch (e) { fail(e); } };
  const disabled = busy || !can.edit;

  return (
    <section className="bp" aria-label={t("paused.title")}>
      <div className="bp-head">
        <h3><Pause />{t(phase === "request" ? "paused.atRequest" : "paused.atResponse")}</h3>
        <Countdown id={x.id} />
        <span className="spacer" />
        {changed && !binary && <span className="badge warn">{t("paused.edited")}</span>}
      </div>
      {!can.edit && <div className="callout amber" style={{ marginTop: 12 }}>{t("auth.readOnlyPaused")}</div>}
      <div className="bp-body">
        {phase === "request" ? (
          <div className="bp-line">
            <select className="inp" value={method} aria-label={t("compose.method")} onChange={e => setMethod(e.target.value)} disabled={!can.edit}>
              {[...new Set([x.request.method, ...METHODS])].map(m => <option key={m}>{m}</option>)}
            </select>
            <input className="inp" value={url} aria-label="URL" spellCheck={false} onChange={e => setUrl(e.target.value)} disabled={!can.edit} />
          </div>
        ) : (
          <div className="bp-line">
            <input className="inp" type="number" min={100} max={599} value={status} aria-label={t("common.status")} onChange={e => setStatus(Number(e.target.value))} disabled={!can.edit} />
            <div className="presets">{STATUSES.map(s => <button key={s} type="button" disabled={!can.edit} onClick={() => setStatus(s)}>{s}</button>)}</div>
          </div>
        )}
        <div className="field">{t("common.headers")}<HeadersEditor value={headers} onChange={setHeaders} /></div>
        <div className="field">{t("common.body")}
          {binary ? <div className="note">{t("paused.binary")}</div>
            : <CodeEditor value={text} onChange={setText} language={languageOf(header(headers, "content-type") ?? body?.contentType)} height={200} readOnly={!can.edit} />}
        </div>
        {mock && (
          <div className="field" style={{ borderTop: "1px solid var(--line)", paddingTop: 12 }}>
            <b style={{ color: "var(--mock)" }}>{t("paused.mockTitle")}</b>
            <div className="bp-line">
              <input className="inp" type="number" min={100} max={599} value={mock.status} aria-label={t("common.status")} onChange={e => setMock({ ...mock, status: Number(e.target.value) })} />
              <div className="presets">{STATUSES.map(s => <button key={s} type="button" onClick={() => setMock({ ...mock, status: s })}>{s}</button>)}</div>
            </div>
            <HeadersEditor value={mock.headers} onChange={h => setMock({ ...mock, headers: h })} />
            <CodeEditor value={mock.body} onChange={b => setMock(m => m && { ...m, body: b })} language={languageOf(header(mock.headers, "content-type"))} height={150} />
          </div>
        )}
      </div>
      <div className="bp-actions">
        {mock ? <>
          <button type="button" className="btn primary" disabled={disabled} onClick={() => void resume({ action: "mock", response: mock })}><Sparkles />{t("paused.sendMock")}</button>
          <button type="button" className="btn ghost" onClick={() => setMock(null)}>{t("common.cancel")}</button>
        </> : <>
          <button type="button" className="btn amber" disabled={disabled} onClick={continueEdited}>
            <Play />{changed && !binary ? t("paused.continueEdited") : t("paused.continue")}<span className="kbd">F8</span>
          </button>
          {changed && !binary && <button type="button" className="btn ghost" disabled={disabled} onClick={() => void resume({ action: "continue" })}><PlayCircle />{t("paused.continueUnchanged")}</button>}
          {phase === "request" && (
            <button type="button" className="btn ghost" disabled={disabled}
              onClick={() => setMock({ status: 200, headers: [["Content-Type", "application/json"]], body: '{\n  "mocked": true\n}' })}><Sparkles />{t("paused.mock")}</button>
          )}
          <button type="button" className="btn ghost danger" disabled={disabled} onClick={() => void resume({ action: "abort" })}><Ban />{t("paused.abort")}</button>
          <span className="spacer" />
          <button type="button" className="btn ghost" disabled={!can.edit} onClick={() => void resumeAll()}>{t("paused.continueAll")}<span className="kbd">⇧F8</span></button>
        </>}
      </div>
    </section>
  );
}
