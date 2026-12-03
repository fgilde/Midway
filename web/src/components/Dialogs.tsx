import { useState, type ChangeEvent } from "react";
import { Download, KeyRound, Send, Settings as Gear, ShieldCheck } from "lucide-react";
import { api, apiKey } from "../api/client";
import { useLang, useT } from "../i18n";
import { download, fullTime } from "../lib/format";
import { header, languageOf } from "../lib/http";
import { fail, select, submitKey, useCan, useStore, type ComposeDraft } from "../state/store";
import type { Settings } from "../types";
import { CodeEditor } from "./editor/CodeEditor";
import { Check, HeadersEditor, Modal, Seg } from "./ui";

const METHODS = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"];

export function ComposeDialog({ draft }: { draft: ComposeDraft }) {
  const t = useT();
  const listeners = useStore(s => s.listeners);
  const [d, setD] = useState(draft);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const close = () => useStore.setState({ dialog: null });

  const send = async () => {
    setError("");
    if (!/^https?:\/\/.+/i.test(d.url.trim())) return setError(t("compose.urlRequired"));
    setBusy(true);
    try {
      const { id } = await api.compose({ ...d, url: d.url.trim(), listener: d.listener || undefined });
      close();
      useStore.setState({ view: "traffic" });
      select(id);
    } catch (e) { setError(e instanceof Error ? e.message : String(e)); }
    setBusy(false);
  };

  return (
    <Modal onClose={close} wide label={t("compose.title")}>
      <form className="dlg" onSubmit={e => { e.preventDefault(); void send(); }}>
        <h3><Send />{t("compose.title")}</h3>
        <p>{t("compose.intro")}</p>
        <div style={{ display: "grid", gridTemplateColumns: "120px 1fr", gap: 8 }}>
          <select className="inp" value={d.method} aria-label={t("compose.method")} onChange={e => setD({ ...d, method: e.target.value })}>
            {[...new Set([d.method, ...METHODS])].map(m => <option key={m}>{m}</option>)}
          </select>
          <input className="inp" value={d.url} placeholder="http://localhost:5123/orders" aria-label="URL" spellCheck={false} autoFocus onChange={e => setD({ ...d, url: e.target.value })} />
        </div>
        <label className="field">{t("compose.listener")}
          <select value={d.listener} onChange={e => setD({ ...d, listener: e.target.value })}>
            <option value="">{t("compose.direct")}</option>
            {listeners.map(l => <option key={l.id} value={l.id}>{l.name} ({t(`mode.${l.mode}`)} :{l.port})</option>)}
          </select>
          <span className="h">{t("compose.listenerHint")}</span>
        </label>
        <div className="field">{t("common.headers")}<HeadersEditor value={d.headers} onChange={headers => setD({ ...d, headers })} /></div>
        <div className="field">{t("common.body")}
          <CodeEditor value={d.body} onChange={body => setD(x => ({ ...x, body }))} language={languageOf(header(d.headers, "content-type"))} height={200} />
        </div>
        {error && <div className="ferr" role="alert">{error}</div>}
        <div className="dlgactions">
          <button type="button" className="btn ghost" onClick={close}>{t("common.cancel")}</button>
          <button type="submit" className="btn primary" disabled={busy}><Send />{t("compose.send")}</button>
        </div>
      </form>
    </Modal>
  );
}

export function SettingsDialog() {
  const t = useT();
  const lang = useLang(s => s.lang);
  const can = useCan();
  const current = useStore(s => s.settings);
  const info = useStore(s => s.info);
  const [draft, setS] = useState<Settings | null>(null);
  const s = draft ?? current;
  const [key, setKey] = useState(apiKey.get());
  const [os, setOs] = useState<"windows" | "macos" | "linux" | "dotnet">(
    navigator.userAgent.includes("Windows") ? "windows" : navigator.userAgent.includes("Mac") ? "macos" : "linux");
  const close = () => useStore.setState({ dialog: null });

  const save = async () => {
    try {
      if (key !== apiKey.get()) submitKey(key);
      if (s && can.admin && JSON.stringify(s) !== JSON.stringify(current)) useStore.setState({ settings: await api.saveSettings(s) });
      close();
    } catch (e) { fail(e); }
  };
  const downloadCa = async () => { try { download(await api.caBlob(), "midway-ca.crt"); } catch (e) { fail(e); } };
  const num = (k: keyof Settings) => (e: ChangeEvent<HTMLInputElement>) => s && setS({ ...s, [k]: Number(e.target.value) });
  const ro = !can.admin;

  const steps: Record<typeof os, string> = {
    windows: 'certutil -user -addstore Root midway-ca.crt',
    macos: "sudo security add-trusted-cert -d -r trustRoot -k /Library/Keychains/System.keychain midway-ca.crt",
    linux: "sudo cp midway-ca.crt /usr/local/share/ca-certificates/midway-ca.crt && sudo update-ca-certificates",
    dotnet: "var handler = new HttpClientHandler { Proxy = new WebProxy(\"http://localhost:<forward-port>\") };\nvar client = new HttpClient(handler); // trusts Midway once the CA is in the OS store",
  };

  return (
    <Modal onClose={close} wide label={t("settings.title")}>
      <form className="dlg" onSubmit={e => { e.preventDefault(); void save(); }}>
        <h3><Gear />{t("settings.title")}</h3>
        {ro && <div className="callout amber">{t("auth.noSettingsRights")}</div>}
        {s && <>
          <div className="row2">
            <Check checked={s.recording} disabled={ro} onChange={recording => setS({ ...s, recording })} label={t("settings.recording")} hint={t("settings.recordingHint")} />
            <Check checked={s.breakAll} disabled={ro} onChange={breakAll => setS({ ...s, breakAll })} label={t("settings.breakAll")} hint={t("settings.breakAllHint")} />
          </div>
          <div className="row3">
            <label className="field">{t("settings.maxExchanges")}<input type="number" min={100} value={s.maxExchanges} disabled={ro} onChange={num("maxExchanges")} /></label>
            <label className="field">{t("settings.maxBodyBytes")}<input type="number" min={0} value={s.maxBodyBytes} disabled={ro} onChange={num("maxBodyBytes")} />
              <span className="h">{t("settings.maxBodyHint", { mb: (s.maxBodyBytes / 1048576).toFixed(1) })}</span></label>
            <label className="field">{t("settings.timeout")}<input type="number" min={0} value={s.breakpointTimeoutSeconds} disabled={ro} onChange={num("breakpointTimeoutSeconds")} />
              <span className="h">{t("settings.timeoutHint")}</span></label>
          </div>
          <Check checked={s.ignoreUpstreamCertificateErrors} disabled={ro} onChange={v => setS({ ...s, ignoreUpstreamCertificateErrors: v })}
            label={t("settings.ignoreCert")} hint={t("settings.ignoreCertHint")} />
        </>}

        <h4 className="sec"><ShieldCheck size={13} /> {t("settings.ca")}</h4>
        {info?.ca ? <>
          <div className="note">{info.ca.subject} · {t("settings.caValid", { date: fullTime(new Date(info.ca.notAfter), lang).slice(0, 10) })}</div>
          <div className="note mono" style={{ wordBreak: "break-all", fontSize: 11.5 }}>SHA-256 {info.ca.fingerprint}</div>
          <div style={{ display: "flex", gap: 10, alignItems: "center", flexWrap: "wrap" }}>
            <button type="button" className="btn ghost sm" onClick={() => void downloadCa()}><Download />{t("settings.caDownload")}</button>
            <Seg label={t("settings.os")} value={os} onChange={setOs} options={[["windows", "Windows"], ["macos", "macOS"], ["linux", "Linux"], ["dotnet", ".NET"]]} />
          </div>
          <p>{t(`settings.trust.${os}`)}</p>
          <pre className="code" style={{ fontSize: 12 }}>{steps[os]}</pre>
        </> : <div className="note">{t("settings.noCa")}</div>}

        <h4 className="sec"><KeyRound size={13} /> {t("settings.apiKey")}</h4>
        <label className="field">
          <input type="password" value={key} onChange={e => setKey(e.target.value)} placeholder={t("settings.apiKeyPh")} autoComplete="off" />
          <span className="h">{t("settings.apiKeyHint")}</span>
        </label>
        {info && <div className="note dim">Midway {info.version} · {t("settings.dataDir")}: <span className="mono">{info.dataDir}</span></div>}

        <div className="dlgactions">
          <button type="button" className="btn ghost" onClick={close}>{t("common.cancel")}</button>
          <button type="submit" className="btn primary">{t("common.save")}</button>
        </div>
      </form>
    </Modal>
  );
}

export function KeyPrompt() {
  const t = useT();
  const [key, setKey] = useState("");
  return (
    <Modal onClose={() => {}} label={t("key.title")}>
      <form className="dlg" onSubmit={e => { e.preventDefault(); if (key.trim()) submitKey(key.trim()); }}>
        <h3><KeyRound />{t("key.title")}</h3>
        <p>{t("key.text")}</p>
        <label className="field">{t("settings.apiKey")}
          <input type="password" value={key} autoFocus onChange={e => setKey(e.target.value)} autoComplete="off" />
        </label>
        <div className="dlgactions"><button type="submit" className="btn primary" disabled={!key.trim()}>{t("key.submit")}</button></div>
      </form>
    </Modal>
  );
}
