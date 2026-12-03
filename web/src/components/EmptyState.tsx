import { Activity, MousePointerClick, Plus, Radio } from "lucide-react";
import { useT } from "../i18n";
import { exampleCurl } from "../lib/http";
import { copy, useCan, useStore } from "../state/store";
import type { ListenerMode } from "../types";

export function EmptyState() {
  const t = useT();
  const can = useCan();
  const listeners = useStore(s => s.listeners);
  const total = useStore(s => s.order.length);
  const conn = useStore(s => s.conn);

  if (conn !== "live" && !listeners.length) return <div className="empty"><div><div className="wait"><i /><i /><i /></div></div></div>;

  if (!listeners.length && !total) {
    const example = "curl -X POST http://localhost:9001/orders -H \"Content-Type: application/json\" -d '{\"sku\":\"A-1\"}'";
    return (
      <div className="empty">
        <div>
          <div className="ico"><Radio /></div>
          <h2>{t("empty.welcome")}</h2>
          <div>{t("empty.welcomeText")}</div>
          <div className="modes">
            {(["reverse", "forward", "capture"] as ListenerMode[]).map(m => (
              <div key={m} className="card">
                <span className={`mode ${m}`}>{t(`mode.${m}`)}</span>
                <p>{t(`mode.${m}.desc`)}</p>
              </div>
            ))}
          </div>
          {can.admin
            ? <button type="button" className="btn primary" onClick={() => useStore.setState({ dialog: { kind: "listener", listener: null } })}><Plus />{t("listener.addLong")}</button>
            : <div className="note">{t("auth.noListenerRights")}</div>}
          <div className="note" style={{ marginTop: 18 }}>{t("empty.example")}</div>
          <pre className="code copyable" title={t("common.clickToCopy")} onClick={() => void copy(example)}>{example}</pre>
        </div>
      </div>
    );
  }

  if (!total) {
    const l = listeners.find(x => x.running) ?? listeners[0];
    const ex = exampleCurl(l);
    return (
      <div className="empty">
        <div>
          <div className="ico"><Activity /></div>
          <h2>{t("empty.waiting")}</h2>
          <div className="wait"><i /><i /><i /></div>
          <div className="note" style={{ marginTop: 10 }}>{t("empty.waitingText", { name: l.name })}</div>
          <pre className="code copyable" title={t("common.clickToCopy")} onClick={() => void copy(ex)}>{ex}</pre>
        </div>
      </div>
    );
  }

  return (
    <div className="empty">
      <div>
        <div className="ico"><MousePointerClick /></div>
        <h2>{t("empty.select")}</h2>
        <div>{t("empty.selectText")}</div>
      </div>
    </div>
  );
}
