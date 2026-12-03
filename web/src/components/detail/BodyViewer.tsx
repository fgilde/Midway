import { useState } from "react";
import { Download, Paperclip } from "lucide-react";
import { api } from "../../api/client";
import { useT, type Key } from "../../i18n";
import { download, size } from "../../lib/format";
import { b64bytes, bodyBytes, bodyKind, tryJson, type BodyKind } from "../../lib/http";
import { fail } from "../../state/store";
import type { Body, BodyPart } from "../../types";
import { JsonView, KvTable } from "../ui";

type View = "json" | "form" | "parts" | "image" | "html" | "text" | "hex";
const VIEWS: Record<BodyKind, View[]> = {
  json: ["json", "text", "hex"], form: ["form", "text", "hex"], parts: ["parts", "text", "hex"],
  image: ["image", "hex"], html: ["text", "html", "hex"], text: ["text", "hex"], hex: ["hex"], empty: [],
};
const LABEL: Record<View, Key> = {
  json: "body.json", form: "body.form", parts: "body.parts", image: "body.image", html: "body.preview", text: "body.text", hex: "body.hex",
};

const HEX_LIMIT = 65536;
function HexDump({ bytes }: { bytes: Uint8Array }) {
  const t = useT();
  const lim = Math.min(bytes.length, HEX_LIMIT);
  const lines = [];
  for (let i = 0; i < lim; i += 16) {
    const ch = [...bytes.subarray(i, Math.min(i + 16, lim))];
    lines.push(
      <div key={i}>
        <span className="off">{i.toString(16).padStart(8, "0")}</span>{"  "}
        {ch.map(b => b.toString(16).padStart(2, "0")).join(" ").padEnd(47)}{"  "}
        <span className="asc">{ch.map(b => (b >= 32 && b < 127 ? String.fromCharCode(b) : ".")).join("")}</span>
      </div>);
  }
  return (
    <pre className="code hex">
      {lines.length ? lines : <span className="off">{t("body.emptyHex")}</span>}
      {bytes.length > lim && <span className="off">… {t("body.more", { size: size(bytes.length - lim) })}</span>}
    </pre>
  );
}

/** Text, pretty-printed when it is JSON. */
export function TextBlock({ text, contentType }: { text: string; contentType?: string | null }) {
  const json = (contentType ?? "").includes("json") || /^\s*[[{]/.test(text) ? tryJson(text) : undefined;
  return json !== undefined ? <JsonView value={json} /> : <pre className="code">{text}</pre>;
}

const isImage = (ct: string | null | undefined) => /^image\/[\w.+-]+$/i.test((ct ?? "").split(";")[0].trim());

function Part({ p, i }: { p: BodyPart; i: number }) {
  const t = useT();
  const ct = p.contentType ?? "";
  return (
    <div className="part">
      <div className="ph">
        <b>{p.name ?? t("body.partN", { n: i + 1 })}</b>
        {p.fileName && <span><Paperclip size={12} /> {p.fileName}</span>}
        {ct && <span>{ct}</span>}
        <span>{size(p.size)}</span>
      </div>
      {isImage(ct) && p.base64
        ? <div style={{ padding: 12 }}><div className="imgbox"><img alt={p.fileName ?? ""} src={`data:${ct.split(";")[0].trim()};base64,${p.base64}`} /></div></div>
        : p.text != null ? <TextBlock text={p.text} contentType={ct} /> : <div className="bin">{t("body.binary")}</div>}
    </div>
  );
}

export function BodyViewer({ body, exchangeId, side }: { body: Body | null; exchangeId: number; side: "request" | "response" }) {
  const t = useT();
  const [view, setView] = useState<View | null>(null);
  const kind = bodyKind(body);
  if (!body || kind === "empty") return <div className="note">{t(side === "request" ? "body.noneRequest" : "body.noneResponse")}</div>;
  const views = VIEWS[kind];
  const v = view && views.includes(view) ? view : views[0];
  const ct = body.contentType ?? "";

  const save = async () => {
    try { download(await api.bodyBlob(exchangeId, side), `${side}-${exchangeId}`); } catch (e) { fail(e); }
  };

  return (
    <>
      <div className="bar">
        <div className="seg" role="tablist" aria-label={t("body.view")}>
          {views.map(x => <button key={x} type="button" role="tab" aria-selected={x === v} className={x === v ? "on" : ""} onClick={() => setView(x)}>{t(LABEL[x])}</button>)}
        </div>
        <span className="note">{size(body.size)}{ct && ` · ${ct}`}</span>
        {body.encoding && <span className="note">{body.decoded ? t("body.decoded", { enc: body.encoding }) : `Content-Encoding: ${body.encoding}`}</span>}
        {body.truncated && <span className="note warn">{t("body.truncated")}</span>}
        <span className="spacer" />
        <button type="button" className="btn ghost sm" onClick={() => void save()} title={t("body.downloadHint")}><Download />{t("body.download")}</button>
      </div>
      {v === "json" && <JsonView value={tryJson(body.text)} />}
      {v === "text" && (body.text != null ? <pre className="code">{body.text}</pre> : <div className="note">{t("body.binary")}</div>)}
      {v === "form" && <KvTable rows={[...new URLSearchParams(body.text ?? "")]} />}
      {v === "image" && body.base64 && isImage(ct) && (
        <div className="imgbox"><img alt={t("body.imageAlt")} src={`data:${ct.split(";")[0].trim()};base64,${body.base64}`} /></div>
      )}
      {/* sandbox with no allowances: no scripts, no forms, no same-origin access. */}
      {v === "html" && <iframe className="preview" sandbox="" srcDoc={body.text ?? ""} title={t("body.preview")} referrerPolicy="no-referrer" />}
      {v === "parts" && body.parts?.map((p, i) => <Part key={i} p={p} i={i} />)}
      {v === "hex" && <HexDump bytes={body.text != null ? bodyBytes(body) : body.base64 ? b64bytes(body.base64) : new Uint8Array()} />}
    </>
  );
}
