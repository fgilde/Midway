import { useState } from "react";
import { AlertTriangle, Copy, MoreHorizontal, Pencil, Play, Plus, Radio, Square, Trash2 } from "lucide-react";
import { api } from "../api/client";
import { useT } from "../i18n";
import { exampleCurl, languageOf, listenerUrl } from "../lib/http";
import { applyFilter, copy, fail, useCan, useStore } from "../state/store";
import type { CaptureResponse, Listener, ListenerMode } from "../types";
import { CodeEditor } from "./editor/CodeEditor";
import { Check, HeadersEditor, Menu, Modal, Seg } from "./ui";

export function ListenersBar() {
  const t = useT();
  const listeners = useStore(s => s.listeners);
  const filter = useStore(s => s.filter);
  const can = useCan();
  const openNew = () => useStore.setState({ dialog: { kind: "listener", listener: null } });

  const run = async (l: Listener) => {
    try { await (l.running ? api.stopListener(l.id) : api.startListener(l.id)); } catch (e) { fail(e); }
  };
  const remove = async (l: Listener) => {
    if (!confirm(t("listener.deleteConfirm", { name: l.name }))) return;
    try { await api.deleteListener(l.id); } catch (e) { fail(e); }
  };

  return (
    <div className="listeners" aria-label={t("listener.title")}>
      <span className="lbl">{t("listener.title")}</span>
      {listeners.map(l => {
        const f = `listener:${l.id}`;
        const on = filter.trim() === f;
        return (
          <div key={l.id} className={`lchip${on ? " on" : ""}${l.error ? " err" : ""}`}>
            <button type="button" className="main" aria-pressed={on}
              title={l.error ?? (on ? t("listener.unfilter") : t("listener.filterHint", { url: listenerUrl(l) }))}
              onClick={() => void applyFilter(on ? "" : f)}>
              <span className={`dot${l.error ? " err" : l.running ? " run" : ""}`} />
              <span>{l.name}</span>
              <span className={`mode ${l.mode}`}>{t(`mode.${l.mode}`)}</span>
              <span className="port">:{l.port}</span>
              {l.mode === "reverse" && l.target && <span className="target">→ {l.target}</span>}
              {l.error && <span className="errtxt"><AlertTriangle size={13} /></span>}
            </button>
            <Menu className="more" label={t("listener.actions", { name: l.name })} button={<MoreHorizontal />}>
              {close => <>
                <button type="button" role="menuitem" onClick={() => { close(); void copy(listenerUrl(l)); }}><Copy />{listenerUrl(l)}</button>
                <button type="button" role="menuitem" onClick={() => { close(); void copy(exampleCurl(l)); }}><Copy />{t("listener.copyCurl")}</button>
                {can.admin && <>
                <hr />
                <button type="button" role="menuitem" onClick={() => { close(); void run(l); }}>{l.running ? <><Square />{t("listener.stop")}</> : <><Play />{t("listener.start")}</>}</button>
                <button type="button" role="menuitem" onClick={() => { close(); useStore.setState({ dialog: { kind: "listener", listener: l } }); }}><Pencil />{t("common.edit")}</button>
                <button type="button" role="menuitem" onClick={() => { close(); void remove(l); }}><Trash2 />{t("common.delete")}</button>
                </>}
                {l.error && <div className="hint" style={{ color: "var(--err)" }}>{l.error}</div>}
              </>}
            </Menu>
          </div>
        );
      })}
      {can.admin && <button type="button" className="btn ghost sm" onClick={openNew}><Plus />{t("listener.add")}</button>}
    </div>
  );
}

const DEFAULT_RESPONSE: CaptureResponse = { status: 200, contentType: "application/json", body: '{"ok":true}', headers: [] };
const STATUSES = [200, 201, 204, 400, 401, 404, 500, 503];

export function ListenerDialog({ listener }: { listener: Listener | null }) {
  const t = useT();
  const close = () => useStore.setState({ dialog: null });
  const [name, setName] = useState(listener?.name ?? "");
  const [mode, setMode] = useState<ListenerMode>(listener?.mode ?? "reverse");
  const [port, setPort] = useState(listener?.port ? String(listener.port) : "");
  const [bind, setBind] = useState(listener?.bind ?? "0.0.0.0");
  const [target, setTarget] = useState(listener?.target ?? "");
  const [decrypt, setDecrypt] = useState(listener?.decryptHttps ?? true);
  const [response, setResponse] = useState<CaptureResponse>(listener?.response ?? DEFAULT_RESPONSE);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);

  const save = async () => {
    setError("");
    if (!name.trim()) return setError(t("listener.nameRequired"));
    if (mode === "reverse" && !/^https?:\/\/.+/i.test(target.trim())) return setError(t("listener.targetRequired"));
    const body = {
      name: name.trim(), mode, port: Number(port) || 0, bind,
      target: mode === "reverse" ? target.trim() : null,
      decryptHttps: mode === "forward" ? decrypt : undefined,
      response: mode === "capture" ? response : null,
      running: listener?.running ?? true, source: listener?.source ?? "user", error: null,
    } satisfies Omit<Listener, "id">;
    setBusy(true);
    try {
      const saved = listener ? await api.updateListener({ ...body, id: listener.id }) : await api.createListener(body);
      useStore.setState(s => ({ listeners: s.listeners.some(l => l.id === saved.id) ? s.listeners.map(l => (l.id === saved.id ? saved : l)) : [...s.listeners, saved] }));
      close();
    } catch (e) { setError(e instanceof Error ? e.message : String(e)); }
    setBusy(false);
  };

  return (
    <Modal onClose={close} wide={mode === "capture"} label={listener ? t("listener.edit") : t("listener.new")}>
      <form className="dlg" onSubmit={e => { e.preventDefault(); void save(); }}>
        <h3><Radio />{listener ? t("listener.edit") : t("listener.new")}</h3>
        {listener?.source === "config" && <div className="callout">{t("listener.configHint")}</div>}
        <div className="row2">
          <label className="field">{t("common.name")}
            <input value={name} onChange={e => setName(e.target.value)} placeholder="api" autoFocus required />
          </label>
          <div className="field">{t("listener.mode")}
            <Seg label={t("listener.mode")} value={mode} onChange={setMode}
              options={[["reverse", t("mode.reverse")], ["forward", t("mode.forward")], ["capture", t("mode.capture")]]} />
          </div>
        </div>
        <p>{t(`mode.${mode}.desc`)}</p>
        <div className="row2">
          <label className="field">{t("listener.port")}
            <input type="number" min={0} max={65535} value={port} onChange={e => setPort(e.target.value)} placeholder={t("listener.portFree")} />
          </label>
          <label className="field">{t("listener.bind")}
            <select value={bind} onChange={e => setBind(e.target.value)}>
              <option value="0.0.0.0">{t("listener.bindAll")}</option>
              <option value="127.0.0.1">{t("listener.bindLocal")}</option>
            </select>
          </label>
        </div>
        {mode === "reverse" && (
          <label className="field">{t("listener.target")}
            <input value={target} onChange={e => setTarget(e.target.value)} placeholder="http://localhost:5123" required />
            <span className="h">{t("listener.targetHint")}</span>
          </label>
        )}
        {mode === "forward" && <Check checked={decrypt} onChange={setDecrypt} label={t("listener.decrypt")} hint={t("listener.decryptHint")} />}
        {mode === "capture" && <>
          <div className="row2">
            <label className="field">{t("common.status")}
              <input type="number" min={100} max={599} value={response.status} onChange={e => setResponse({ ...response, status: Number(e.target.value) })} />
            </label>
            <label className="field">Content-Type
              <input list="ctypes" value={response.contentType} onChange={e => setResponse({ ...response, contentType: e.target.value })} />
            </label>
          </div>
          <div className="presets">{STATUSES.map(s => <button key={s} type="button" onClick={() => setResponse({ ...response, status: s })}>{s}</button>)}</div>
          <div className="field">{t("common.headers")}<HeadersEditor value={response.headers} onChange={headers => setResponse({ ...response, headers })} /></div>
          <div className="field">{t("common.body")}
            <CodeEditor value={response.body} onChange={body => setResponse(r => ({ ...r, body }))} language={languageOf(response.contentType)} height={170} />
          </div>
        </>}
        {error && <div className="ferr" role="alert">{error}</div>}
        <div className="dlgactions">
          <button type="button" className="btn ghost" onClick={close}>{t("common.cancel")}</button>
          <button type="submit" className="btn primary" disabled={busy}>{listener ? t("common.save") : t("listener.create")}</button>
        </div>
      </form>
      <datalist id="ctypes"><option>application/json</option><option>text/plain</option><option>text/html</option><option>application/xml</option></datalist>
    </Modal>
  );
}
