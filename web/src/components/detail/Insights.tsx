import { useState } from "react";
import { useLang, useT } from "../../i18n";
import { fullTime } from "../../lib/format";
import { decodeAuth, header, parseCookies, parseSetCookie } from "../../lib/http";
import type { Exchange } from "../../types";
import { JsonView, KvTable, type FilterBy } from "../ui";

/** Cookies and credentials, decoded. */
export function Insights({ x, onFilter }: { x: Exchange; onFilter: FilterBy }) {
  const t = useT();
  const lang = useLang(s => s.lang);
  const [now] = useState(() => Date.now());
  const cookie = header(x.request.headers, "cookie");
  const setCookies = (x.response?.headers ?? []).filter(([k]) => k.toLowerCase() === "set-cookie").map(([, v]) => parseSetCookie(v));
  const authValue = header(x.request.headers, "authorization");
  const auth = authValue ? decodeAuth(authValue) : null;

  return (
    <>
      <h4 className="sec">{t("insights.reqCookies")}</h4>
      <KvTable rows={cookie ? parseCookies(cookie) : []} empty={t("insights.noCookies")} />

      <h4 className="sec">{t("insights.resCookies")}</h4>
      {setCookies.length ? (
        <table className="kv">
          <thead><tr><th>{t("common.name")}</th><th>{t("common.value")}</th><th>{t("insights.attributes")}</th></tr></thead>
          <tbody>
            {setCookies.map((c, i) => (
              <tr key={i}>
                <td className="k">{c.name}</td>
                <td className="v">{c.value}</td>
                <td className="v">{c.attrs.map(([k, v]) => (v ? `${k}=${v}` : k)).join("; ")}</td>
              </tr>
            ))}
          </tbody>
        </table>
      ) : <div className="note">{t("insights.noSetCookies")}</div>}

      <h4 className="sec">
        {auth?.kind === "basic" ? t("insights.basic") : auth?.kind === "jwt" ? t("insights.jwt") : t("insights.auth")}
        {auth?.kind === "jwt" && typeof auth.payload.exp === "number" && (
          auth.payload.exp * 1000 < now
            ? <span className="badge bad">{t("insights.expired")}</span>
            : <span className="badge">{t("insights.valid")}</span>
        )}
      </h4>
      {!auth && <div className="note">{t("insights.noAuth")}</div>}
      {auth?.kind === "basic" && <KvTable rows={[[t("insights.user"), auth.user], [t("insights.password"), auth.password]]} />}
      {auth?.kind === "other" && <KvTable rows={[[auth.scheme, auth.value]]} onFilter={() => onFilter("authorization", authValue!)} />}
      {auth?.kind === "jwt" && <>
        <div className="grid2">
          <div><div className="lbl">Header</div><JsonView value={auth.header} /></div>
          <div><div className="lbl">Payload</div><JsonView value={auth.payload} /></div>
        </div>
        {(["iat", "nbf", "exp"] as const).some(k => typeof auth.payload[k] === "number") && (
          <div style={{ marginTop: 10 }}>
            <KvTable rows={(["iat", "nbf", "exp"] as const).filter(k => typeof auth.payload[k] === "number")
              .map(k => [`${t(`insights.${k}`)} (${k})`, fullTime(new Date((auth.payload[k] as number) * 1000), lang)])} />
          </div>
        )}
        <p className="note" style={{ marginTop: 8 }}>{t("insights.jwtNote")}</p>
      </>}
    </>
  );
}
