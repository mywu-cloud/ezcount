import { useState, type FormEvent } from "react";
import { ApiError, request } from "../../api/http";
import type { SignedIn, TotpRequired } from "../../api/types";
import { PRODUCT_NAME } from "../../app/product";
import { useSession } from "../../session/session";
import { Notice, TextField } from "../../ui/Form";
import { Logo } from "../../ui/Logo";
import "./auth.css";

/** 登入: username and password, then a TOTP code when the account has one. */
export function LoginPage({ notice }: { notice?: string | null }) {
  const { signIn } = useSession();
  const [username, setUsername] = useState("");
  const [password, setPassword] = useState("");
  const [challenge, setChallenge] = useState<string | null>(null);
  const [code, setCode] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      if (challenge) {
        const { data } = await request<SignedIn>("/auth/totp", { body: { challengeToken: challenge, code: code.trim() } });
        signIn(data);
      } else {
        const { data } = await request<SignedIn | TotpRequired>("/auth/login", { body: { username: username.trim(), password } });
        if (data.status === "totp_required") setChallenge(data.challengeToken);
        else signIn(data);
      }
    } catch (err) {
      if (err instanceof ApiError && err.code === "TOTP_CHALLENGE_EXPIRED") {
        setChallenge(null);
        setCode("");
      }
      setError(err instanceof ApiError ? `${err.title}：${err.detail}` : String(err));
    } finally {
      setBusy(false);
    }
  };

  return (
    <main className="auth-page">
      <form className="auth-card card" onSubmit={submit} noValidate>
        <Logo size={48} wordmark={false} />
        <h1 className="auth-title">登入{PRODUCT_NAME}</h1>
        {notice && <Notice tone="success">{notice}</Notice>}
        {error && <Notice tone="danger">{error}</Notice>}
        {challenge ? (
          <TextField
            label="驗證碼"
            value={code}
            onValueChange={setCode}
            inputMode="numeric"
            autoComplete="one-time-code"
            autoFocus
            hint="請輸入驗證器 App 顯示的 6 位數字。"
            required
          />
        ) : (
          <>
            <TextField label="帳號" value={username} onValueChange={setUsername} autoComplete="username" autoFocus required />
            <TextField label="密碼" type="password" value={password} onValueChange={setPassword} autoComplete="current-password" required />
          </>
        )}
        <button type="submit" className="btn btn-primary" disabled={busy}>
          {busy ? "登入中…" : "登入（Enter）"}
        </button>
      </form>
    </main>
  );
}

/** Forced change after an administrator set a temporary password (PasswordChangeGate). */
export function ChangePasswordPage() {
  const { call, setMustChangePassword, signOut } = useSession();
  const [current, setCurrent] = useState("");
  const [next, setNext] = useState("");
  const [confirm, setConfirm] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (next !== confirm) {
      setError("兩次輸入的新密碼不一致，請重新輸入。");
      return;
    }
    setBusy(true);
    setError(null);
    try {
      await call("/auth/change-password", { body: { currentPassword: current, newPassword: next } });
      setMustChangePassword(false);
    } catch (err) {
      setError(err instanceof ApiError ? (err.field("newPassword") ?? err.field("currentPassword") ?? `${err.title}：${err.detail}`) : String(err));
    } finally {
      setBusy(false);
    }
  };

  return (
    <main className="auth-page">
      <form className="auth-card card" onSubmit={submit} noValidate>
        <h1 className="auth-title">請設定新密碼</h1>
        <Notice>管理員為您設定的是臨時密碼，請改成只有您知道的密碼後再繼續。</Notice>
        {error && <Notice tone="danger">{error}</Notice>}
        <TextField label="臨時密碼" type="password" value={current} onValueChange={setCurrent} autoComplete="current-password" required />
        <TextField label="新密碼" type="password" value={next} onValueChange={setNext} autoComplete="new-password" hint="至少 8 個字元，不可與帳號相同。" required />
        <TextField label="再輸入一次新密碼" type="password" value={confirm} onValueChange={setConfirm} autoComplete="new-password" required />
        <button type="submit" className="btn btn-primary" disabled={busy}>
          儲存新密碼
        </button>
        <button type="button" className="btn btn-link" onClick={() => void signOut()}>
          登出
        </button>
      </form>
    </main>
  );
}
