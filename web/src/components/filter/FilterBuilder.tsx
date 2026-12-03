import { useEffect, useRef, useState } from "react";
import { Braces, FolderPlus, Plus, Type, X } from "lucide-react";
import { api } from "../../api/client";
import { useT, type Key } from "../../i18n";
import { keySuggestions, learnFrom } from "../../lib/suggest";
import { fail, useStore } from "../../state/store";
import type { Ast, FieldInfo } from "../../types";
import { Seg } from "../ui";

/* The builder edits its own tree and turns it into the AST the server formats. */
type Cond = { kind: "cond"; not: boolean; field: string; key: string; op: string; value: string };
type Text = { kind: "text"; not: boolean; value: string };
type Group = { kind: "group"; not: boolean; op: "and" | "or"; children: Node[] };
type Node = Cond | Text | Group;

const emptyGroup = (): Group => ({ kind: "group", not: false, op: "and", children: [] });

function fromAst(ast: Ast, not = false): Node {
  switch (ast.type) {
    case "not": return fromAst(ast.child, !not);
    case "and": case "or": return { kind: "group", not, op: ast.type, children: ast.children.map(c => fromAst(c)) };
    case "cond": return { kind: "cond", not, field: ast.field, key: ast.key ?? "", op: ast.op, value: ast.value };
    case "text": return { kind: "text", not, value: ast.value };
  }
}

function rootOf(ast: Ast | null): Group {
  if (!ast) return emptyGroup();
  const n = fromAst(ast);
  return n.kind === "group" && !n.not ? n : { ...emptyGroup(), children: [n] };
}

/** Incomplete rows (no value yet, empty groups) are left out until they are filled in. */
function toAst(n: Node): Ast | null {
  let ast: Ast | null;
  if (n.kind === "cond") ast = n.value.trim() === "" ? null : { type: "cond", field: n.field, key: n.key.trim() || null, op: n.op, value: n.value };
  else if (n.kind === "text") ast = n.value.trim() ? { type: "text", value: n.value } : null;
  else {
    const children = n.children.map(toAst).filter((c): c is Ast => c !== null);
    ast = children.length === 0 ? null : children.length === 1 ? children[0] : { type: n.op, children };
  }
  return ast && n.not ? { type: "not", child: ast } : ast;
}

const REQUEST = new Set(["method", "url", "host", "path", "query", "q", "h", "body", "json", "size", "reqtype", "scheme"]);
const RESPONSE = new Set(["status", "rh", "resbody", "resjson", "ressize", "type"]);
const groupOf = (f: FieldInfo) => f.group ?? (REQUEST.has(f.name) ? "request" : RESPONSE.has(f.name) ? "response" : "meta");

const OP_LABEL: Record<string, Key> = {
  ":": "op.match", "=": "op.eq", "!=": "op.ne", ">": "op.gt", ">=": "op.ge", "<": "op.lt", "<=": "op.le", "~": "op.regex",
};

const METHODS = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS", "CONNECT"];
const STATES = ["pending", "pausedRequest", "pausedResponse", "completed", "mocked", "failed", "aborted"];
const PRESETS: Record<string, string[]> = {
  status: ["2xx", "3xx", "4xx", "5xx", "404", "500", "503"],
  duration: ["100ms", "500ms", "1s", "5s"],
  size: ["1kb", "100kb", "1mb"],
};

export function FilterBuilder({ text, onChange, inline, onClose }: {
  text: string; onChange: (text: string) => void; inline?: boolean; onClose?: () => void;
}) {
  const t = useT();
  const fields = useStore(s => s.fields);
  const [root, setRoot] = useState<Group>(emptyGroup);
  const emitted = useRef<string | null>(null);
  const seq = useRef(0);

  // Text edited elsewhere: rebuild the tree from the server's parse. Our own output is skipped,
  // so half-filled rows the text cannot hold yet survive.
  useEffect(() => {
    if (text === emitted.current) return;
    let live = true;
    (text.trim() ? api.parse(text) : Promise.resolve({ ok: true, ast: null })).then(r => { if (live && r.ok) setRoot(rootOf(r.ast)); }, fail);
    return () => { live = false; };
  }, [text]);

  useEffect(() => {
    const s = useStore.getState();
    void learnFrom(s.order.slice(-15).reverse().map(id => s.byId.get(id)!).filter(Boolean));
  }, []);

  const update = (next: Group) => {
    setRoot(next);
    const n = ++seq.current;
    const ast = toAst(next);
    (ast ? api.format(ast) : Promise.resolve({ text: "" })).then(r => {
      if (n !== seq.current) return;
      emitted.current = r.text;
      onChange(r.text);
    }, fail);
  };

  return (
    <div className={`builder${inline ? " inline" : ""}`} role="group" aria-label={t("builder.title")}>
      {!inline && (
        <div className="bhead">
          <h4>{t("builder.title")}</h4>
          <span className="dim" style={{ fontSize: 12 }}>{t("builder.hint")}</span>
          <span className="spacer" />
          <button type="button" className="btn ghost sm icon" aria-label={t("common.close")} onClick={onClose}><X /></button>
        </div>
      )}
      <GroupView group={root} fields={fields} onChange={update} />
    </div>
  );
}

function GroupView({ group, fields, onChange, onRemove }: {
  group: Group; fields: FieldInfo[]; onChange: (g: Group) => void; onRemove?: () => void;
}) {
  const t = useT();
  const setChild = (i: number, n: Node) => onChange({ ...group, children: group.children.map((c, j) => (j === i ? n : c)) });
  const removeChild = (i: number) => onChange({ ...group, children: group.children.filter((_, j) => j !== i) });
  const add = (n: Node) => onChange({ ...group, children: [...group.children, n] });
  const first = fields.find(f => f.name === "path") ?? fields[0];
  const newCond = (): Cond => ({ kind: "cond", not: false, field: first?.name ?? "path", key: "", op: first?.ops[0] ?? ":", value: "" });

  return (
    <div className={`group ${group.op}${group.not ? " neg" : ""}`}>
      <div className="ghead">
        <Seg label={t("builder.combine")} value={group.op} onChange={op => onChange({ ...group, op })}
          options={[["and", t("builder.and")], ["or", t("builder.or")]]} />
        <button type="button" className={`notbtn${group.not ? " on" : ""}`} aria-pressed={group.not} title={t("builder.notHint")}
          onClick={() => onChange({ ...group, not: !group.not })}>{t("builder.not")}</button>
        <span className="hint">{group.not ? t(group.op === "and" ? "builder.notAll" : "builder.notAny") : t(group.op === "and" ? "builder.all" : "builder.any")}</span>
        <span className="spacer" />
        {onRemove && <button type="button" className="btn ghost sm icon" aria-label={t("builder.removeGroup")} title={t("builder.removeGroup")} onClick={onRemove}><X /></button>}
      </div>
      {group.children.map((c, i) => (
        <div key={i} style={{ display: "contents" }}>
          {i > 0 && <div className="joiner">{group.op === "and" ? t("builder.and") : t("builder.or")}</div>}
          {c.kind === "group"
            ? <GroupView group={c} fields={fields} onChange={n => setChild(i, n)} onRemove={() => removeChild(i)} />
            : c.kind === "text"
              ? <TextRow node={c} onChange={n => setChild(i, n)} onRemove={() => removeChild(i)} />
              : <CondRow node={c} fields={fields} onChange={n => setChild(i, n)} onRemove={() => removeChild(i)} />}
        </div>
      ))}
      {!group.children.length && <div className="dim" style={{ fontSize: 12, padding: "2px 2px 4px" }}>{t("builder.empty")}</div>}
      <div className="gadd">
        <button type="button" className="btn ghost sm" onClick={() => add(newCond())}><Plus />{t("builder.addCond")}</button>
        <button type="button" className="btn ghost sm" onClick={() => add({ ...emptyGroup(), op: group.op === "and" ? "or" : "and", children: [newCond()] })}><FolderPlus />{t("builder.addGroup")}</button>
        <button type="button" className="btn ghost sm" onClick={() => add({ kind: "text", not: false, value: "" })}><Type />{t("builder.addText")}</button>
      </div>
    </div>
  );
}

function TextRow({ node, onChange, onRemove }: { node: Text; onChange: (n: Text) => void; onRemove: () => void }) {
  const t = useT();
  return (
    <div className="cond">
      <button type="button" className={`notbtn${node.not ? " on" : ""}`} aria-pressed={node.not} title={t("builder.notHint")} onClick={() => onChange({ ...node, not: !node.not })}>{t("builder.not")}</button>
      <span className="badge dim" style={{ height: 22, display: "inline-flex", alignItems: "center" }}><Type size={12} style={{ marginRight: 4 }} />{t("builder.freeText")}</span>
      <input className="inp val" value={node.value} placeholder={t("builder.freeTextPh")} aria-label={t("builder.freeText")} onChange={e => onChange({ ...node, value: e.target.value })} />
      <button type="button" className="btn ghost sm icon" aria-label={t("common.remove")} title={t("common.remove")} onClick={onRemove}><X /></button>
    </div>
  );
}

function CondRow({ node, fields, onChange, onRemove }: { node: Cond; fields: FieldInfo[]; onChange: (n: Cond) => void; onRemove: () => void }) {
  const t = useT();
  const listeners = useStore(s => s.listeners);
  const field = fields.find(f => f.name === node.field);
  const ops = field?.ops.length ? field.ops : [node.op];
  const listId = `keys-${node.field}`;
  const keys = field?.hasKey ? keySuggestions(node.field, useStore.getState().byId.values()) : [];

  const grouped = (["request", "response", "meta"] as const).map(g => [g, fields.filter(f => groupOf(f) === g)] as const);
  const setField = (name: string) => {
    const f = fields.find(x => x.name === name);
    onChange({ ...node, field: name, key: f?.hasKey ? node.key : "", op: f && !f.ops.includes(node.op) ? f.ops[0] : node.op });
  };

  const choices = node.field === "method" ? METHODS : node.field === "state" ? STATES : node.field === "kind" ? ["http", "websocket", "tunnel"]
    : node.field === "scheme" ? ["http", "https", "ws", "wss"] : node.field === "listener" ? listeners.map(l => l.id) : null;
  const presets = field ? PRESETS[field.type] : undefined;

  return (
    <div className="cond">
      <button type="button" className={`notbtn${node.not ? " on" : ""}`} aria-pressed={node.not} title={t("builder.notHint")} onClick={() => onChange({ ...node, not: !node.not })}>{t("builder.not")}</button>
      <select className="inp fld" value={node.field} aria-label={t("builder.field")} onChange={e => setField(e.target.value)}>
        {!field && <option value={node.field}>{node.field}</option>}
        {grouped.map(([g, fs]) => fs.length > 0 && (
          <optgroup key={g} label={t(`builder.group.${g}`)}>
            {/* The chosen field shows just its name (the description is below the row); the list shows both. */}
            {fs.map(f => <option key={f.name} value={f.name} title={f.description}>{f.name}{f.hasKey ? ".…" : ""}{f.name === node.field ? "" : ` — ${f.description}`}</option>)}
          </optgroup>
        ))}
      </select>
      {field?.hasKey && <>
        <input className="inp key" list={listId} value={node.key} spellCheck={false} aria-label={t("builder.key")}
          placeholder={node.field === "json" || node.field === "resjson" ? "order.items[0].sku" : t("builder.keyPh")}
          onChange={e => onChange({ ...node, key: e.target.value })} />
        <datalist id={listId}>{keys.map(k => <option key={k} value={k} />)}</datalist>
      </>}
      <select className="inp op" value={node.op} aria-label={t("builder.op")} onChange={e => onChange({ ...node, op: e.target.value })} style={{ width: 128 }}>
        {ops.map(o => <option key={o} value={o}>{o}  {OP_LABEL[o] ? t(OP_LABEL[o]) : ""}</option>)}
      </select>
      {choices && node.op !== "~" ? (
        <select className="inp val" value={node.value} aria-label={t("builder.value")} onChange={e => onChange({ ...node, value: e.target.value })}>
          <option value="">{t("builder.choose")}</option>
          {!choices.includes(node.value) && node.value && <option value={node.value}>{node.value}</option>}
          {choices.map(c => <option key={c} value={c}>{c}</option>)}
        </select>
      ) : (
        <input className="inp val" value={node.value} spellCheck={false} aria-label={t("builder.value")}
          placeholder={field?.example ? t("builder.example", { ex: field.example }) : t("builder.value")}
          onChange={e => onChange({ ...node, value: e.target.value })} />
      )}
      {presets && <div className="presets">{presets.map(p => <button key={p} type="button" onClick={() => onChange({ ...node, value: p })}>{p}</button>)}</div>}
      {field?.type === "json" && <Braces size={14} className="dim" aria-hidden />}
      <button type="button" className="btn ghost sm icon" aria-label={t("common.remove")} title={t("common.remove")} onClick={onRemove}><X /></button>
      {field && <div className="desc">{field.description}{field.example && <> · <span className="mono">{field.example}</span></>}{node.op === ":" && <> · {t("builder.presentHint")}</>}</div>}
    </div>
  );
}
