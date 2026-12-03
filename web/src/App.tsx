import { useEffect, useRef, useState, type PointerEvent as ReactPointerEvent } from "react";
import { api } from "./api/client";
import { DetailView } from "./components/detail/DetailView";
import { ComposeDialog, KeyPrompt, SettingsDialog } from "./components/Dialogs";
import { EmptyState } from "./components/EmptyState";
import { ExchangeList } from "./components/ExchangeList";
import { FilterBar } from "./components/filter/FilterBar";
import { Header } from "./components/Header";
import { ListenerDialog, ListenersBar } from "./components/Listeners";
import { LoginPage } from "./components/Login";
import { RulesPage } from "./components/rules/RulesPage";
import { useT } from "./i18n";
import { applyFilter, fail, pausedKeys, select, useCan, useStore, useVisibleNewestFirst } from "./state/store";

const WIDTH = "midway.listWidth";

function Traffic() {
  const t = useT();
  const selectedId = useStore(s => s.selectedId);
  const ids = useVisibleNewestFirst();
  const filterInput = useRef<HTMLInputElement>(null);
  const [width, setWidth] = useState(() => Number(localStorage.getItem(WIDTH)) || 440);
  const [dragging, setDragging] = useState(false);
  const can = useCan();

  const resize = (w: number) => {
    const next = Math.round(Math.min(Math.max(w, 320), window.innerWidth - 480));
    setWidth(next);
    localStorage.setItem(WIDTH, String(next));
  };

  // Keyboard: arrows move through the list, "/" jumps to the filter, Esc clears it, F8 continues.
  const latest = useRef({ ids, selectedId, can });
  useEffect(() => { latest.current = { ids, selectedId, can }; });
  useEffect(() => {
    const typing = (el: EventTarget | null) => el instanceof HTMLElement
      && (el.matches("input, textarea, select, [contenteditable]") || !!el.closest(".monaco-editor"));
    const onKey = (e: KeyboardEvent) => {
      const { ids, selectedId, can } = latest.current;
      if (e.key === "F8" && can.edit) {
        e.preventDefault();
        e.stopPropagation();
        if (e.shiftKey) api.resumeAll().catch(fail);
        else pausedKeys.continue?.();
        return;
      }
      if (document.querySelector("dialog[open]") || typing(e.target)) return;
      if (e.key === "/") { e.preventDefault(); filterInput.current?.focus(); return; }
      if (e.key === "Escape" && useStore.getState().filter && !document.querySelector(".builder:not(.inline)")) { void applyFilter(""); return; }
      if (e.key !== "ArrowDown" && e.key !== "ArrowUp") return;
      if (!ids.length) return;
      e.preventDefault();
      const i = selectedId === null ? -1 : ids.indexOf(selectedId);
      const next = i < 0 ? 0 : Math.max(0, Math.min(ids.length - 1, i + (e.key === "ArrowDown" ? 1 : -1)));
      select(ids[next]);
    };
    // Capture phase, so F8 wins over Monaco's own binding.
    window.addEventListener("keydown", onKey, true);
    return () => window.removeEventListener("keydown", onKey, true);
  }, []);

  const startDrag = (e: ReactPointerEvent) => {
    e.preventDefault();
    setDragging(true);
    const move = (ev: PointerEvent) => resize(ev.clientX);
    const up = () => { setDragging(false); window.removeEventListener("pointermove", move); window.removeEventListener("pointerup", up); };
    window.addEventListener("pointermove", move);
    window.addEventListener("pointerup", up);
  };

  return (
    <div className="traffic">
      <FilterBar inputRef={filterInput} />
      <div className="split">
        <aside className="list" style={{ width }} aria-label={t("list.label")}>
          <ExchangeList />
        </aside>
        <button type="button" className={`resizer${dragging ? " drag" : ""}`} aria-label={t("list.resize")} title={t("list.resize")}
          onPointerDown={startDrag} onKeyDown={e => {
            if (e.key === "ArrowLeft") resize(width - 24);
            if (e.key === "ArrowRight") resize(width + 24);
          }} />
        <section className="detail" aria-label={t("detail.label")}>
          {selectedId !== null ? <DetailView id={selectedId} /> : <EmptyState />}
        </section>
      </div>
    </div>
  );
}

function Toasts() {
  const toasts = useStore(s => s.toasts);
  return (
    <div className="toasts" role="status" aria-live="polite">
      {toasts.map(t => <div key={t.id} className={`toast${t.error ? " err" : ""}`}>{t.text}</div>)}
    </div>
  );
}

export default function App() {
  const needLogin = useStore(s => s.needLogin);
  const needKey = useStore(s => s.needKey);
  const view = useStore(s => s.view);
  const dialog = useStore(s => s.dialog);

  if (needLogin) return <><LoginPage /><Toasts /></>;
  return (
    <div className="app">
      <Header />
      <ListenersBar />
      {view === "traffic" ? <Traffic /> : <RulesPage />}
      {dialog?.kind === "listener" && <ListenerDialog listener={dialog.listener} />}
      {dialog?.kind === "compose" && <ComposeDialog draft={dialog.draft} />}
      {dialog?.kind === "settings" && <SettingsDialog />}
      {needKey && <KeyPrompt />}
      <Toasts />
    </div>
  );
}
