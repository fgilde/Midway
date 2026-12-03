import { useRef } from "react";
import { ArrowLeftRight, Circle, Download, Hand, ListChecks, Pause, Send, Settings as Gear, Trash2, Upload } from "lucide-react";
import { api } from "../api/client";
import { useLang, useT } from "../i18n";
import { download, stamp } from "../lib/format";
import { fail, select, toast, useCan, useStore } from "../state/store";
import { UserChip } from "./Login";
import { Menu, Seg } from "./ui";

export function Logo() {
  return (
    <div className="logo" aria-hidden>
      <svg width="18" height="18" viewBox="0 0 32 32"><path d="M4 16h6l4-8 5 16 4-8h5" stroke="#fff" strokeWidth="3" fill="none" strokeLinecap="round" strokeLinejoin="round" /></svg>
    </div>
  );
}

export function Header() {
  const t = useT();
  const { lang, setLang } = useLang();
  const name = useStore(s => s.info?.title || s.info?.name || "Midway");
  const conn = useStore(s => s.conn);
  const settings = useStore(s => s.settings);
  const view = useStore(s => s.view);
  const total = useStore(s => s.order.length);
  const rules = useStore(s => s.rules);
  const paused = useStore(s => s.paused);
  const filter = useStore(s => s.filter);
  const file = useRef<HTMLInputElement>(null);
  const can = useCan();

  const setSetting = async (patch: Partial<NonNullable<typeof settings>>) => {
    if (!settings) return;
    try { useStore.setState({ settings: await api.saveSettings({ ...settings, ...patch }) }); } catch (e) { fail(e); }
  };

  const exportAs = async (format: "har" | "json") => {
    try { download(await api.exportBlob(format, filter || undefined), `midway-${stamp()}.${format}`); } catch (e) { fail(e); }
  };

  const clear = async () => {
    const msg = filter ? t("header.clearFilteredConfirm") : t("header.clearConfirm", { n: total });
    if (total && !confirm(msg)) return;
    try { await api.clear(filter || undefined); } catch (e) { fail(e); }
  };

  const importFile = async (f: File | undefined) => {
    if (!f) return;
    try { toast(t("header.imported", { n: (await api.import(f)).imported })); } catch (e) { fail(e); }
    if (file.current) file.current.value = "";
  };

  const showPaused = () => {
    const first = [...paused.keys()].sort((a, b) => a - b)[0];
    useStore.setState({ view: "traffic" });
    if (first !== undefined) select(first);
  };

  const enabledRules = rules.filter(r => r.enabled).length;

  return (
    <header className="top">
      <div className="brand">
        <Logo />
        <span>{name === "Midway" ? <>Mid<b>way</b></> : <b>{name}</b>}</span>
      </div>
      <nav className="views" aria-label={t("header.views")}>
        <button type="button" className={view === "traffic" ? "on" : ""} aria-current={view === "traffic"} onClick={() => useStore.setState({ view: "traffic" })}>
          <ArrowLeftRight />{t("header.traffic")}<span className="pill">{total}</span>
        </button>
        <button type="button" className={view === "rules" ? "on" : ""} aria-current={view === "rules"} onClick={() => useStore.setState({ view: "rules" })}>
          <ListChecks />{t("header.rules")}<span className="pill">{rules.length ? `${enabledRules}/${rules.length}` : 0}</span>
        </button>
      </nav>
      <div className={`status ${conn}`} role="status">
        <i />{conn === "live" ? t("header.live") : conn === "lost" ? t("header.lost") : t("header.connecting")}
      </div>
      {paused.size > 0 && (
        <button type="button" className="pausedBadge" onClick={showPaused} title={t("header.pausedHint")}>
          <Pause />{t("header.paused", { n: paused.size })}
        </button>
      )}
      <div className="spacer" />
      <div className="tools">
        <button type="button" className={`tgl rec${settings?.recording ? " on" : ""}`} aria-pressed={!!settings?.recording} disabled={!settings || !can.admin}
          title={settings?.recording ? t("header.recordingOnHint") : t("header.recordingOffHint")} onClick={() => setSetting({ recording: !settings?.recording })}>
          <Circle /><span className="lbltxt">{settings?.recording ? t("header.recording") : t("header.notRecording")}</span>
        </button>
        <button type="button" className={`tgl brk${settings?.breakAll ? " on" : ""}`} aria-pressed={!!settings?.breakAll} disabled={!settings || !can.admin}
          title={t("header.breakAllHint")} onClick={() => setSetting({ breakAll: !settings?.breakAll })}>
          <Hand /><span className="lbltxt">{t("header.breakAll")}</span>
        </button>
        <span className="sep" />
        {can.edit && <button type="button" className="btn ghost" title={t("header.composeHint")}
          onClick={() => useStore.setState({ dialog: { kind: "compose", draft: { listener: "", method: "GET", url: "", headers: [], body: "" } } })}>
          <Send /><span className="lbltxt">{t("header.compose")}</span>
        </button>}
        <Menu label={t("header.export")} button={<><Download /><span className="lbltxt">{t("header.export")}</span></>}>
          {close => <>
            <button type="button" role="menuitem" onClick={() => { close(); void exportAs("har"); }}><Download />HAR (HTTP Archive)</button>
            <button type="button" role="menuitem" onClick={() => { close(); void exportAs("json"); }}><Download />Midway JSON</button>
            {filter && <div className="hint">{t("header.exportFiltered")}</div>}
            {can.edit && <>
              <hr />
              <button type="button" role="menuitem" onClick={() => { close(); file.current?.click(); }}><Upload />{t("header.import")}</button>
            </>}
          </>}
        </Menu>
        <input ref={file} type="file" accept=".har,.json,application/json" hidden onChange={e => void importFile(e.target.files?.[0])} />
        {can.edit && <button type="button" className="btn ghost danger icon" aria-label={filter ? t("header.clearFiltered") : t("header.clear")}
          title={filter ? t("header.clearFiltered") : t("header.clear")} onClick={() => void clear()}><Trash2 /></button>}
        <span className="sep" />
        <button type="button" className="btn ghost icon" aria-label={t("header.settings")} title={t("header.settings")}
          onClick={() => useStore.setState({ dialog: { kind: "settings" } })}><Gear /></button>
        <UserChip />
        <Seg label={t("header.language")} value={lang} onChange={setLang} options={[["de", "DE"], ["en", "EN"]]} />
      </div>
    </header>
  );
}

