import "./features/auth/auth.css";
import { useCallback, useEffect, useState } from "react";
import { request } from "./api/http";
import type { Company, Edition, SetupStatus } from "./api/types";
import { AppShell } from "./app/AppShell";
import { ChangePasswordPage, LoginPage } from "./features/auth/LoginPage";
import { CompanyPicker } from "./features/company/CompanyPicker";
import { clearProgress, loadProgress, newProgress, type WizardProgress } from "./features/setup/progress";
import { SetupWizard } from "./features/setup/SetupWizard";
import { SessionProvider, useSession } from "./session/session";
import { Notice } from "./ui/Form";

export function App() {
  return (
    <SessionProvider>
      <Root />
    </SessionProvider>
  );
}

type Phase =
  | { kind: "starting"; offline: boolean }
  | { kind: "wizard"; progress: WizardProgress }
  | { kind: "signed-out"; notice: string | null }
  | { kind: "loading" }
  | { kind: "no-company" }
  | { kind: "pick"; companies: Company[] }
  | { kind: "home"; company: Company };

const RETRY_MS = 2000;

/**
 * Start-up flow: first run → 啟用精靈; otherwise 登入 → (forced password change) →
 * resume a saved wizard or choose a company → 首頁.
 */
function Root() {
  const { session, call } = useSession();
  const [phase, setPhase] = useState<Phase>({ kind: "starting", offline: false });
  const [edition, setEdition] = useState<Edition>("trial");
  const [hasCompany, setHasCompany] = useState(true);

  useEffect(() => {
    let cancelled = false;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const check = async () => {
      try {
        const { data } = await request<SetupStatus>("/setup/status");
        if (cancelled) return;
        setEdition(data.edition);
        setHasCompany(data.hasCompany);
        if (data.needsAdmin) {
          const saved = loadProgress();
          // A saved wizard that already created an administrator belongs to another data folder.
          setPhase({ kind: "wizard", progress: saved && !saved.userId ? saved : newProgress() });
        } else {
          setPhase({ kind: "signed-out", notice: null });
        }
      } catch {
        if (cancelled) return;
        setPhase({ kind: "starting", offline: true });
        timer = setTimeout(check, RETRY_MS);
      }
    };
    void check();
    return () => {
      cancelled = true;
      if (timer) clearTimeout(timer);
    };
  }, []);

  const enter = useCallback(async () => {
    if (!session) return;
    setPhase({ kind: "loading" });
    const saved = loadProgress();
    if (saved && saved.userId === session.user.id && saved.step >= 3) {
      setPhase({ kind: "wizard", progress: saved });
      return;
    }
    const { data } = await call<Company[]>("/companies");
    const companies = data.filter((c) => !c.sandboxOf);
    if (companies.length === 0) {
      setPhase(hasCompany ? { kind: "no-company" } : { kind: "wizard", progress: { ...newProgress(), step: 3, userId: session.user.id } });
    } else if (companies.length === 1) {
      setPhase({ kind: "home", company: companies[0] });
    } else {
      setPhase({ kind: "pick", companies });
    }
  }, [session, call, hasCompany]);

  // Signing in (or finishing a forced password change) leads into the app.
  useEffect(() => {
    if (phase.kind === "signed-out" && session && !session.mustChangePassword) void enter();
  }, [phase.kind, session, enter]);

  // A session that ends (logout, expiry) returns to the login screen.
  useEffect(() => {
    if (!session && (phase.kind === "home" || phase.kind === "pick" || phase.kind === "no-company" || phase.kind === "loading")) {
      setPhase({ kind: "signed-out", notice: null });
    }
  }, [session, phase.kind]);

  const finishWizard = async (companyId: string) => {
    clearProgress();
    setHasCompany(true);
    const { data } = await call<Company>(`/companies/${companyId}`);
    setPhase({ kind: "home", company: data });
  };

  switch (phase.kind) {
    case "starting":
      return (
        <main className="auth-page" aria-busy={!phase.offline}>
          {phase.offline ? <Notice tone="warning">正在等待小帳房服務啟動…</Notice> : <p>啟動中…</p>}
        </main>
      );
    case "wizard":
      return (
        <SetupWizard
          initial={phase.progress}
          edition={edition}
          onFinished={(cid) => void finishWizard(cid)}
          onSavedForLater={() => setPhase({ kind: "signed-out", notice: "設定進度已儲存，下次登入後會從中斷的步驟繼續。" })}
        />
      );
    case "signed-out":
      if (session?.mustChangePassword) return <ChangePasswordPage />;
      return <LoginPage notice={phase.notice} />;
    case "loading":
      return (
        <main className="auth-page" aria-busy="true">
          <p>載入中…</p>
        </main>
      );
    case "no-company":
      return (
        <main className="auth-page">
          <Notice tone="warning">您的帳號還沒有被指派到任何公司，請洽系統管理員設定後再登入。</Notice>
        </main>
      );
    case "pick":
      return <CompanyPicker companies={phase.companies} onPick={(company) => setPhase({ kind: "home", company })} />;
    case "home":
      return (
        <AppShell
          key={phase.company.id}
          company={phase.company}
          onSignOut={() => setPhase({ kind: "signed-out", notice: null })}
          onOpenCompany={(company) => setPhase({ kind: "home", company })}
        />
      );
  }
}
