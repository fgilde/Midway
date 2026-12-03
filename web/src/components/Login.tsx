import { useEffect, useState } from "react";
import { KeyRound, LogIn, LogOut } from "lucide-react";
import { api, ApiError } from "../api/client";
import { useLang, useT } from "../i18n";
import { signIn, signOut, useStore } from "../state/store";
import { Logo } from "./Header";
import { Seg } from "./ui";

export function LoginPage() {
  const t = useT();
  const { lang, setLang } = useLang();
  const me = useStore(s => s.me);
  const [name, setName] = useState("Midway");
  const [user, setUser] = useState("");
  const [password, setPassword] = useState("");
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);

  // /api/info may itself need a session; the title is only a nicety here.
  useEffect(() => { api.info().then(i => setName(i.title || i.name || "Midway"), () => {}); }, []);

  const submit = async () => {
    setError("");
    setBusy(true);
    try { await signIn(user, password); } catch (e) {
      setError(e instanceof ApiError && e.status === 401 ? t("login.failed") : e instanceof Error ? e.message : String(e));
      setBusy(false);
    }
  };

  const methods = me?.methods;
  return (
    <div className="login">
      <div className="login-lang"><Seg label={t("header.language")} value={lang} onChange={setLang} options={[["de", "DE"], ["en", "EN"]]} /></div>
      <div className="login-card">
        <div className="brand login-brand"><Logo /><span>{name === "Midway" ? <>Mid<b>way</b></> : <b>{name}</b>}</span></div>
        <p className="note" style={{ textAlign: "center", margin: "0 0 18px" }}>{t("login.subtitle")}</p>
        {methods?.password && (
          <form className="login-form" onSubmit={e => { e.preventDefault(); void submit(); }}>
            <label className="field">{t("login.user")}
              <input value={user} onChange={e => setUser(e.target.value)} autoComplete="username" autoFocus required />
            </label>
            <label className="field">{t("login.password")}
              <input type="password" value={password} onChange={e => setPassword(e.target.value)} autoComplete="current-password" required />
            </label>
            {error && <div className="ferr" role="alert">{error}</div>}
            <button type="submit" className="btn primary" disabled={busy}><LogIn />{t("login.submit")}</button>
          </form>
        )}
        {methods?.password && methods.oidc && <div className="login-or"><span>{t("login.or")}</span></div>}
        {methods?.oidc && (
          <a className="btn ghost login-sso" href={api.oidcUrl()}><KeyRound />{methods.oidcLabel || t("login.sso")}</a>
        )}
        {!methods?.password && !methods?.oidc && <div className="note">{t("login.unavailable")}</div>}
      </div>
    </div>
  );
}

/** Signed-in user, role and sign-out, for the header. */
export function UserChip() {
  const t = useT();
  const me = useStore(s => s.me);
  if (!me?.authRequired || !me.user) return null;
  return (
    <div className="userchip" title={t("auth.signedInAs", { user: me.user })}>
      <span className="avatar" aria-hidden>{me.user.slice(0, 1).toUpperCase()}</span>
      <span className="uname">{me.user}</span>
      {me.role && <span className={`badge role-${me.role}`}>{t(`role.${me.role}`)}</span>}
      <button type="button" className="btn ghost sm icon" aria-label={t("auth.signOut")} title={t("auth.signOut")} onClick={() => void signOut()}><LogOut /></button>
    </div>
  );
}
