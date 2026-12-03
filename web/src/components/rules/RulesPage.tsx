import { useState } from "react";
import { ArrowDown, ArrowUp, Copy, FlaskConical, GripVertical, Plus, Save, SlidersHorizontal, Trash2, Wand2, X } from "lucide-react";
import { api } from "../../api/client";
import { useT, type Key } from "../../i18n";
import { applyFilter, fail, toast, useCan, useStore } from "../../state/store";
import type { ActionType, Rule, RuleAction } from "../../types";
import { ExpressionInput } from "../filter/ExpressionInput";
import { FilterBuilder } from "../filter/FilterBuilder";
import { Check } from "../ui";
import { ActionForm, PhaseSelect } from "./actions";
import { ACTION_ICON, ACTION_TYPES, newAction, summarize } from "./model";

const blank = (): Rule => ({ id: "", name: "", enabled: true, when: "", stop: false, source: "user", hits: 0, actions: [] });

const TEMPLATES: { key: Key; desc: Key; icon: ActionType; rule: () => Partial<Rule> }[] = [
  { key: "tpl.mock", desc: "tpl.mock.desc", icon: "mock", rule: () => ({ when: "GET /api/example", actions: [newAction("mock")] }) },
  { key: "tpl.503", desc: "tpl.503.desc", icon: "fail", rule: () => ({ when: "path:/api/**", actions: [{ type: "fail", kind: "status", status: 503 }] }) },
  { key: "tpl.latency", desc: "tpl.latency.desc", icon: "delay", rule: () => ({ when: "path:/api/**", actions: [{ type: "delay", ms: 2000 }] }) },
  { key: "tpl.pause", desc: "tpl.pause.desc", icon: "breakpoint", rule: () => ({ when: "POST /orders/**", actions: [{ type: "breakpoint", on: "request" }] }) },
  { key: "tpl.header", desc: "tpl.header.desc", icon: "setHeader", rule: () => ({ when: "", actions: [{ type: "setHeader", name: "X-Tenant", value: "test" }] }) },
  { key: "tpl.redirect", desc: "tpl.redirect.desc", icon: "redirect", rule: () => ({ when: "path:/api/payments/**", actions: [{ type: "redirect", url: "http://localhost:5200" }] }) },
];

// Gives every opened draft its own editor instance, so its local state starts fresh.
const draftKeys = new WeakMap<Rule, number>();
let nextDraft = 0;
const draftKey = (r: Rule) => { if (!draftKeys.has(r)) draftKeys.set(r, ++nextDraft); return draftKeys.get(r)!; };

export function RulesPage() {
  const t = useT();
  const can = useCan();
  const rules = useStore(s => s.rules);
  const editing = useStore(s => s.editingRule);
  const [drag, setDrag] = useState<number | null>(null);
  const [over, setOver] = useState<number | null>(null);
  const open = (r: Rule) => useStore.setState({ editingRule: r });

  const saveOrder = async (list: Rule[]) => {
    useStore.setState({ rules: list });
    try { useStore.setState({ rules: await api.saveRules(list) }); } catch (e) { fail(e); }
  };
  const drop = (to: number) => {
    if (drag === null || drag === to) return;
    const list = rules.slice();
    const [moved] = list.splice(drag, 1);
    list.splice(to > drag ? to - 1 : to, 0, moved);
    void saveOrder(list);
  };
  const toggle = async (r: Rule, enabled: boolean) => {
    useStore.setState(s => ({ rules: s.rules.map(x => (x.id === r.id ? { ...x, enabled } : x)) }));
    try { await api.updateRule({ ...r, enabled }); } catch (e) { fail(e); }
  };

  return (
    <div className={`rules${editing ? "" : " solo"}`}>
      <div className="rlist">
        <div className="rlist-head">
          <h2>{t("rules.title")}</h2>
          <span className="pill">{rules.length}</span>
          <span className="spacer" />
          {can.edit && <button type="button" className="btn primary" onClick={() => open(blank())}><Plus />{t("rules.new")}</button>}
        </div>
        <p className="note" style={{ margin: "-6px 0 14px" }}>{t("rules.intro")}</p>
        {rules.map((r, i) => (
          <div key={r.id} className={`rule${r.enabled ? "" : " off"}${editing?.id === r.id ? " sel" : ""}${drag === i ? " drag" : ""}${over === i && drag !== null && drag !== i ? " over" : ""}`}
            draggable={can.edit} onClick={() => open(r)}
            onDragStart={e => { setDrag(i); e.dataTransfer.effectAllowed = "move"; }}
            onDragOver={e => { if (drag !== null) { e.preventDefault(); setOver(i); } }}
            onDragEnd={() => { setDrag(null); setOver(null); }}
            onDrop={e => { e.preventDefault(); drop(i); setDrag(null); setOver(null); }}>
            <span className="grip" aria-hidden title={t("rules.drag")}><GripVertical /></span>
            <input type="checkbox" className="switch" checked={r.enabled} disabled={!can.edit} aria-label={t("rules.enabled")}
              onClick={e => e.stopPropagation()} onChange={e => void toggle(r, e.target.checked)} />
            <div style={{ minWidth: 0 }}>
              <div className="nm">
                <span className="t">{r.name || t("rules.unnamed")}</span>
                {r.source === "config" && <span className="badge info" title={t("rules.configHint")}>{t("rules.config")}</span>}
                {r.stop && <span className="badge warn" title={t("rules.stopHint")}>{t("rules.stop")}</span>}
              </div>
              <div className="when" title={r.when}>{r.when || t("rules.always")}</div>
              <div className="acts">
                {r.actions.map((a, j) => <span key={j} className={`achip ${a.type}`} title={summarize(a, t)}>{summarize(a, t)}</span>)}
                {!r.actions.length && <span className="achip">{t("rules.noActions")}</span>}
              </div>
            </div>
            <div className="hits"><b>{r.hits}</b>{t("rules.hits")}</div>
          </div>
        ))}
        {rules.length > 1 && <div style={{ height: 30 }} className={over === rules.length ? "rule over" : ""}
          onDragOver={e => { if (drag !== null) { e.preventDefault(); setOver(rules.length); } }}
          onDrop={e => { e.preventDefault(); drop(rules.length); setDrag(null); setOver(null); }} />}
        {!rules.length && <div className="note" style={{ padding: "10px 2px" }}>{t("rules.empty")}</div>}
        {can.edit && <>
          <h4 className="sec" style={{ marginTop: 20 }}>{t("rules.templates")}</h4>
          <div className="templates">
            {TEMPLATES.map(tp => {
              const Icon = ACTION_ICON[tp.icon];
              return (
                <button key={tp.key} type="button" className="tpl" onClick={() => open({ ...blank(), name: t(tp.key), ...tp.rule() })}>
                  <b><Icon />{t(tp.key)}</b><span>{t(tp.desc)}</span>
                </button>
              );
            })}
          </div>
        </>}
      </div>
      {editing && <RuleEditor key={draftKey(editing)} rule={editing} />}
    </div>
  );
}

function RuleEditor({ rule }: { rule: Rule }) {
  const t = useT();
  const can = useCan();
  const total = useStore(s => s.order.length);
  const max = useStore(s => s.settings?.maxExchanges);
  const [r, setR] = useState(rule);
  const [builder, setBuilder] = useState(false);
  const [test, setTest] = useState<number | null>(null);
  const [valid, setValid] = useState(true);
  const [busy, setBusy] = useState(false);
  const readOnly = !can.edit || r.source === "config";
  const close = () => useStore.setState({ editingRule: null });

  const setAction = (i: number, a: RuleAction) => setR({ ...r, actions: r.actions.map((x, j) => (j === i ? a : x)) });
  const move = (i: number, d: number) => {
    const list = r.actions.slice();
    [list[i], list[i + d]] = [list[i + d], list[i]];
    setR({ ...r, actions: list });
  };

  const runTest = async () => {
    try { setTest((await api.exchanges({ filter: r.when, limit: max })).length); } catch (e) { fail(e); }
  };

  const save = async () => {
    setBusy(true);
    try {
      const saved = r.id ? await api.updateRule(r) : await api.createRule({ ...r, id: undefined } as Omit<Rule, "id">);
      useStore.setState(s => ({
        rules: s.rules.some(x => x.id === saved.id) ? s.rules.map(x => (x.id === saved.id ? saved : x)) : [...s.rules, saved],
        editingRule: saved,
      }));
      toast(t("rules.saved"));
    } catch (e) { fail(e); }
    setBusy(false);
  };

  const remove = async () => {
    if (!confirm(t("rules.deleteConfirm", { name: r.name }))) return;
    try {
      await api.deleteRule(r.id);
      useStore.setState(s => ({ rules: s.rules.filter(x => x.id !== r.id), editingRule: null }));
    } catch (e) { fail(e); }
  };

  return (
    <form className="redit" onSubmit={e => { e.preventDefault(); void save(); }}>
      <div className="redit-head">
        <h2>{r.id ? t("rules.edit") : t("rules.new")}</h2>
        {r.source === "config" && can.edit && (
          <button type="button" className="btn ghost sm" onClick={() => useStore.setState({ editingRule: { ...r, id: "", source: "user", hits: 0, name: `${r.name} (${t("rules.copy")})` } })}>
            <Copy />{t("rules.duplicate")}
          </button>
        )}
        <button type="button" className="btn ghost sm icon" aria-label={t("common.close")} title={t("common.close")} onClick={close}><X /></button>
      </div>
      {r.source === "config" && <div className="callout">{t("rules.configEditHint")}</div>}
      {!can.edit && <div className="callout amber">{t("auth.readOnly")}</div>}

      <div className="row2" style={{ gridTemplateColumns: "1fr auto" }}>
        <label className="field">{t("common.name")}
          <input value={r.name} disabled={readOnly} onChange={e => setR({ ...r, name: e.target.value })} placeholder={t("rules.namePh")} />
        </label>
        <div className="field" style={{ justifyContent: "flex-end", paddingBottom: 6 }}>
          <Check checked={r.enabled} disabled={!can.edit} onChange={enabled => setR({ ...r, enabled })} label={t("rules.enabled")} />
        </div>
      </div>

      <div className="field">
        {t("rules.when")}
        <ExpressionInput value={r.when} onChange={when => { setR(x => ({ ...x, when })); setTest(null); }}
          onParsed={(_, res) => setValid(res.ok)} placeholder={t("rules.whenPh")} label={t("rules.when")}
          extra={<>
            <button type="button" className={`btn${builder ? " on" : " ghost"}`} aria-expanded={builder} onClick={() => setBuilder(b => !b)}><SlidersHorizontal /><span className="lbltxt">{t("builder.button")}</span></button>
            <button type="button" className="btn ghost" onClick={() => void runTest()} disabled={!valid} title={t("rules.testHint")}><FlaskConical />{t("rules.test")}</button>
          </>} />
        {builder && !readOnly && <FilterBuilder inline text={r.when} onChange={when => { setR(x => ({ ...x, when })); setTest(null); }} />}
        {test !== null && (
          <div className="testres">
            <span>{t("rules.testResult", { n: test, total })}</span>
            {test > 0 && <button type="button" className="link" onClick={() => { useStore.setState({ view: "traffic" }); void applyFilter(r.when); }}>{t("rules.showMatches")}</button>}
          </div>
        )}
        <span className="h">{t("rules.whenHint")}</span>
      </div>

      <h4 className="sec">{t("rules.actions")}</h4>
      {r.actions.map((a, i) => {
        const Icon = ACTION_ICON[a.type];
        return (
          <div key={i} className="action">
            <div className="action-h">
              <span className="ty"><Icon />{t(`action.${a.type}`)}</span>
              <PhaseSelect a={a} onChange={x => setAction(i, x)} disabled={readOnly} />
              <span className="spacer" />
              {!readOnly && <>
                <button type="button" className="btn ghost sm icon" disabled={i === 0} aria-label={t("common.moveUp")} title={t("common.moveUp")} onClick={() => move(i, -1)}><ArrowUp /></button>
                <button type="button" className="btn ghost sm icon" disabled={i === r.actions.length - 1} aria-label={t("common.moveDown")} title={t("common.moveDown")} onClick={() => move(i, 1)}><ArrowDown /></button>
                <button type="button" className="btn ghost sm icon danger" aria-label={t("common.remove")} title={t("common.remove")} onClick={() => setR({ ...r, actions: r.actions.filter((_, j) => j !== i) })}><X /></button>
              </>}
            </div>
            <div className="action-b"><ActionForm a={a} onChange={x => setAction(i, x)} disabled={readOnly} /></div>
          </div>
        );
      })}
      {!r.actions.length && <div className="note">{t("rules.noActionsHint")}</div>}
      {!readOnly && (
        <div style={{ display: "flex", gap: 8, alignItems: "center" }}>
          <select className="inp" value="" aria-label={t("rules.addAction")} onChange={e => e.target.value && setR({ ...r, actions: [...r.actions, newAction(e.target.value as ActionType)] })}>
            <option value="">+ {t("rules.addAction")}</option>
            {ACTION_TYPES.map(ty => <option key={ty} value={ty}>{t(`action.${ty}`)} — {t(`action.${ty}.desc`)}</option>)}
          </select>
        </div>
      )}

      <Check checked={r.stop} disabled={readOnly} onChange={stop => setR({ ...r, stop })} label={t("rules.stopLabel")} hint={t("rules.stopHint")} />

      <div className="dlgactions" style={{ justifyContent: "flex-start" }}>
        {can.edit && <button type="submit" className="btn primary" disabled={busy || !valid || (readOnly && r.enabled === rule.enabled)}><Save />{t("common.save")}</button>}
        <button type="button" className="btn ghost" onClick={close}>{t("common.close")}</button>
        <span className="spacer" />
        {r.id && r.source === "user" && can.edit && <button type="button" className="btn ghost danger" onClick={() => void remove()}><Trash2 />{t("common.delete")}</button>}
        {r.hits > 0 && <span className="note"><Wand2 size={12} /> {t("rules.hitCount", { n: r.hits })}</span>}
      </div>
    </form>
  );
}
