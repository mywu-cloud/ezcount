import { useCallback, useEffect, useRef, useState } from "react";
import { TRIAL_LIMIT_EVENT } from "../api/http";
import { connectNotifications } from "../api/notify";
import type { TrialStatus } from "../api/trial";
import type { Company, TaxParamPackage } from "../api/types";
import { useApiHealth } from "../api/useApiHealth";
import { formatRocMonth } from "../lib/rocDate";
import { JournalEditor } from "../features/journal/JournalEditor";
import { JournalList } from "../features/journal/JournalList";
import { QuickEntryCard } from "../features/quick/QuickEntryCard";
import { BankAccounts } from "../features/banking/BankAccounts";
import { WithholdingPage } from "../features/withholding/WithholdingPage";
import { PeriodsPage } from "../features/periods/PeriodsPage";
import { Dashboard } from "../features/dashboard/Dashboard";
import { loadMode, saveMode } from "../features/dashboard/model";
import { ReportsPage } from "../features/reports/ReportsPage";
import { defaultQuery } from "../features/reports/model";
import { AgingReport } from "../features/receivables/AgingReport";
import { CustomerList } from "../features/receivables/CustomerList";
import { ReceiptEditor } from "../features/receivables/ReceiptEditor";
import { ReceiptList } from "../features/receivables/ReceiptList";
import { HelpPage } from "../features/help/HelpPage";
import { BackupPage } from "../features/backup/BackupPage";
import { AdminPage } from "../features/admin/AdminPage";
import type { HelpTarget } from "../features/help/content";
import type { FromStatement, PeriodEvent, PeriodEventKind, QuickEntryKind, ReportQuery } from "../api/types";
import { useSession } from "../session/session";
import { Notice } from "../ui/Form";
import { Logo } from "../ui/Logo";
import { TrialIndicator, trialToast } from "./TrialIndicator";
import { UpgradeDialog } from "./UpgradeDialog";
import "./AppShell.css";

export type View =
  | { kind: "home" }
  | { kind: "quick"; entryKind: QuickEntryKind; from?: FromStatement }
  | { kind: "journal" }
  | { kind: "journal-edit"; id: string | null; back?: View }
  | { kind: "customers" }
  | { kind: "receipts" }
  | { kind: "receipt-edit"; id: string | null; from?: FromStatement }
  | { kind: "aging" }
  | { kind: "bank" }
  | { kind: "withholding" }
  | { kind: "periods" }
  | { kind: "reports"; query: ReportQuery }
  | { kind: "backup" }
  | { kind: "admin" }
  | { kind: "help" };

/** `pro`: shown only in 專業模式 (簡易模式 hides them from the menu; permissions are unchanged). */
const MENU: { label: string; view: View; active: View["kind"][]; pro?: boolean }[] = [
  { label: "首頁", view: { kind: "home" }, active: ["home"] },
  { label: "收支記帳", view: { kind: "quick", entryKind: "expense" }, active: ["quick"] },
  { label: "傳票", view: { kind: "journal" }, active: ["journal", "journal-edit"], pro: true },
  { label: "客戶與廠商", view: { kind: "customers" }, active: ["customers"] },
  { label: "收款單", view: { kind: "receipts" }, active: ["receipts", "receipt-edit"] },
  { label: "應收帳齡", view: { kind: "aging" }, active: ["aging"] },
  { label: "銀行對帳", view: { kind: "bank" }, active: ["bank"] },
  { label: "扣繳與補充保費", view: { kind: "withholding" }, active: ["withholding"] },
  { label: "報表", view: { kind: "reports", query: defaultQuery() }, active: ["reports"] },
  { label: "月結關帳", view: { kind: "periods" }, active: ["periods"], pro: true },
  { label: "使用者與權限", view: { kind: "admin" }, active: ["admin"] },
  { label: "備份與還原", view: { kind: "backup" }, active: ["backup"] },
  { label: "使用說明", view: { kind: "help" }, active: ["help"] },
];

/** 關帳廣播 (02-architecture.md: 關帳前廣播，關帳後該期間寫入一律拒絕). */
export function periodNoticeText(kind: PeriodEventKind, e: PeriodEvent): string {
  const month = formatRocMonth(e.period);
  switch (kind) {
    case "closing":
      return `${e.displayName} 正在關帳 ${month}，請先儲存正在編輯的 ${month} 資料；關帳後這個月改為唯讀。`;
    case "closed":
      return `${month} 已由 ${e.displayName} 關帳，這個月的資料改為唯讀。`;
    case "reopened":
      return `${month} 已由 ${e.displayName} 反關帳，可以再修改這個月的資料。`;
  }
}

/** Views that start a new record (counted toward the trial). */
export function isNewRecord(v: View): boolean {
  switch (v.kind) {
    case "quick":
      return true;
    case "journal-edit":
    case "receipt-edit":
      return v.id === null;
    default:
      return false;
  }
}

interface Props {
  company: Company;
  onSignOut(): void;
  /** Switches to another company: a sandbox made from a backup, or back to the real books. */
  onOpenCompany(company: Company): void;
}

/**
 * Application frame (docs/05-ui-spec.md「外框」): top bar, side menu, work area and the
 * status bar 「連線狀態｜帳套｜會計期間｜法規參數版本｜試用版 已用 N／20 筆｜升級」.
 */
export function AppShell({ company, onSignOut, onOpenCompany }: Props) {
  const api = useApiHealth();
  const { session, call, signOut } = useSession();
  const [trial, setTrial] = useState<TrialStatus | null>(null);
  const [taxVersion, setTaxVersion] = useState<string | null>(null);
  const [upgradeOpen, setUpgradeOpen] = useState(false);
  const [toast, setToast] = useState<string | null>(null);
  const [view, showView] = useState<View>({ kind: "home" });
  const lastUsed = useRef<number | null>(null);
  const [periodNotice, setPeriodNotice] = useState<{ kind: PeriodEventKind; event: PeriodEvent } | null>(null);
  const [periodVersion, setPeriodVersion] = useState(0);
  const [live, setLive] = useState(false);
  const accessToken = session?.accessToken ?? "";
  const userId = session?.user.id;
  const [mode, setMode] = useState(() => loadMode(userId));
  const helpDialog = useRef<HTMLDialogElement>(null);
  const [helpOpen, setHelpOpen] = useState(false);

  /** Every new status; while 16–19 are used, a record just added shows 「還可以新增 X 筆」 for a moment. */
  const updateTrial = useCallback((next: TrialStatus) => {
    const before = lastUsed.current;
    lastUsed.current = next.used;
    setTrial(next);
    const text = before !== null && next.used > before ? trialToast(next) : null;
    if (text) setToast(text);
  }, []);

  const reloadTrial = useCallback(
    () => call<TrialStatus>(`/companies/${company.id}/trial-status`).then(({ data }) => updateTrial(data), () => undefined),
    [call, company.id, updateTrial],
  );

  useEffect(() => {
    if (!toast) return;
    const t = setTimeout(() => setToast(null), 4000);
    return () => clearTimeout(t);
  }, [toast]);

  // Any create the API refuses with 402 opens the upgrade dialog (and refreshes the count).
  useEffect(() => {
    const open = () => {
      setUpgradeOpen(true);
      void reloadTrial();
    };
    window.addEventListener(TRIAL_LIMIT_EVENT, open);
    return () => window.removeEventListener(TRIAL_LIMIT_EVENT, open);
  }, [reloadTrial]);

  /** New records go through here: with the trial full, the add buttons open the upgrade dialog instead. */
  const setView = (next: View) => {
    if (trial?.full && isNewRecord(next)) {
      setUpgradeOpen(true);
      return;
    }
    showView(next);
  };

  // F1 opens 使用說明 on top of the current screen, so nothing being typed is lost.
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== "F1") return;
      e.preventDefault();
      setHelpOpen(true);
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, []);

  useEffect(() => {
    const d = helpDialog.current;
    if (!d) return;
    if (helpOpen && !d.open) d.showModal?.();
    if (!helpOpen && d.open) d.close();
  }, [helpOpen]);

  /** A 使用說明 step's button: go to that screen (or open the upgrade dialog). */
  const goFromHelp = (target: HelpTarget) => {
    setHelpOpen(false);
    if (target === "upgrade") return setUpgradeOpen(true);
    const item = MENU.find((m) => m.view.kind === target);
    if (item) setView(item.view);
  };

  useEffect(() => {
    let cancelled = false;
    call<TrialStatus>(`/companies/${company.id}/trial-status`).then(
      ({ data }) => !cancelled && updateTrial(data),
      () => undefined,
    );
    call<TaxParamPackage[]>("/tax-params/packages").then(
      ({ data }) => !cancelled && setTaxVersion(data[0]?.packageId ?? null),
      () => undefined,
    );
    return () => {
      cancelled = true;
    };
  }, [call, company.id]);

  useEffect(() => {
    let stop: (() => void) | undefined;
    let cancelled = false;
    const onPeriod = (kind: PeriodEventKind, event: PeriodEvent) => {
      // The person closing sees the result on the page itself.
      if (event.userId !== userId) setPeriodNotice({ kind, event });
      if (kind !== "closing") setPeriodVersion((v) => v + 1);
    };
    connectNotifications(company.id, () => accessToken, updateTrial, onPeriod).then(
      (c) => {
        if (cancelled) return void c.stop();
        setLive(true);
        stop = () => {
          setLive(false);
          void c.stop();
        };
      },
      () => undefined, // live updates are a convenience; the status is still fetched above
    );
    return () => {
      cancelled = true;
      stop?.();
    };
  }, [company.id, accessToken, userId, updateTrial]);

  const today = new Date();
  const period = formatRocMonth(
    `${today.getFullYear()}-${String(today.getMonth() + 1).padStart(2, "0")}`,
  );

  const backToBooks = async () => {
    if (!company.sandboxOf) return;
    const { data } = await call<Company>(`/companies/${company.sandboxOf}`);
    onOpenCompany(data);
  };

  return (
    <div className="shell">
      <header className="shell-topbar">
        <span className="shell-logo"><Logo size={32} /></span>
        <span className="shell-company">{company.shortName}</span>
        <span className="shell-spacer" />
        {session && (
          <span className="shell-user">{session.user.displayName}</span>
        )}
        <button type="button" className="btn btn-link" aria-keyshortcuts="F1" onClick={() => setHelpOpen(true)}>
          說明
        </button>
        <button
          type="button"
          className="btn btn-link"
          onClick={() => void signOut().then(onSignOut)}
        >
          登出
        </button>
      </header>
      <nav className="shell-sidebar" aria-label="主選單">
        <ul className="shell-menu">
          {MENU.filter((m) => mode === "pro" || !m.pro).map((m) => (
            <li key={m.label}>
              <button
                type="button"
                className="shell-menu-item"
                aria-current={m.active.includes(view.kind === "journal-edit" && view.back ? view.back.kind : view.kind) ? "page" : undefined}
                onClick={() => setView(m.view)}
              >
                {m.label}
              </button>
            </li>
          ))}
        </ul>
      </nav>
      <main className="shell-main">
        {periodNotice && (
          <div className="shell-period-notice">
            <Notice tone={periodNotice.kind === "closing" ? "warning" : "info"}>
              {periodNoticeText(periodNotice.kind, periodNotice.event)}
              <button type="button" className="btn btn-link" onClick={() => setPeriodNotice(null)}>知道了</button>
            </Notice>
          </div>
        )}
        {company.sandboxOf && (
          <div className="shell-period-notice">
            <Notice tone="warning">
              你正在查看從備份還原出來的沙盒帳套「{company.name}」，只能查看，不能修改；正式帳套不受影響。
              <button type="button" className="btn btn-link" onClick={() => void backToBooks()}>回到正式帳套</button>
            </Notice>
          </div>
        )}
        {view.kind === "admin" && <AdminPage company={company} />}
        {view.kind === "backup" && <BackupPage company={company} onOpenCompany={onOpenCompany} />}
        {view.kind === "customers" && <CustomerList companyId={company.id} />}
        {view.kind === "receipts" && <ReceiptList companyId={company.id} onOpen={(id) => setView({ kind: "receipt-edit", id })} />}
        {view.kind === "receipt-edit" && (
          <ReceiptEditor
            key={view.id ?? view.from?.statementLineId ?? "new"}
            companyId={company.id}
            receiptId={view.id}
            fromStatement={view.from}
            onClose={() => setView(view.from ? { kind: "bank" } : { kind: "receipts" })}
          />
        )}
        {view.kind === "aging" && <AgingReport companyId={company.id} />}
        {view.kind === "withholding" && <WithholdingPage companyId={company.id} />}
        {view.kind === "periods" && <PeriodsPage companyId={company.id} version={periodVersion} />}
        {view.kind === "bank" && (
          <BankAccounts
            companyId={company.id}
            onCreate={(kind, from) =>
              setView(kind === "quick" ? { kind: "quick", entryKind: "expense", from } : { kind: "receipt-edit", id: null, from })
            }
          />
        )}
        {view.kind === "quick" && (
          <QuickEntryCard
            key={view.from?.statementLineId ?? view.entryKind}
            companyId={company.id}
            initialKind={view.entryKind}
            fromStatement={view.from}
            onSaved={() => setView({ kind: "bank" })}
          />
        )}
        {view.kind === "journal" && (
          <JournalList
            companyId={company.id}
            onOpen={(id) => setView({ kind: "journal-edit", id })}
          />
        )}
        {view.kind === "journal-edit" && (
          <JournalEditor
            key={view.id ?? "new"}
            companyId={company.id}
            entryId={view.id}
            onClose={() => setView(view.back ?? { kind: "journal" })}
            closeLabel={view.back?.kind === "reports" ? "回報表" : undefined}
          />
        )}
        {view.kind === "reports" && (
          <ReportsPage
            companyId={company.id}
            query={view.query}
            onQuery={(query) => setView({ kind: "reports", query })}
            onOpenEntry={(id) => setView({ kind: "journal-edit", id, back: view })}
          />
        )}
        {view.kind === "help" && <HelpPage onGo={goFromHelp} version={api.state === "online" ? api.health.version : undefined} />}
        {view.kind === "home" && (
          <>
            <Dashboard
              companyId={company.id}
              trial={trial}
              mode={mode}
              onMode={(m) => {
                setMode(m);
                saveMode(userId, m);
              }}
              onIncome={() => setView({ kind: "quick", entryKind: "income" })}
              onExpense={() => setView({ kind: "quick", entryKind: "expense" })}
              onReceipt={() => setView({ kind: "receipt-edit", id: null })}
              onJournal={() => setView({ kind: "journal-edit", id: null })}
              onOpen={(target) => setView(target === "journal" ? { kind: "journal" } : { kind: target })}
            />
          </>
        )}
      </main>
      {/* data-live: the live-update connection (SignalR) is up; end-to-end tests wait for it. */}
      <footer className="shell-statusbar" data-live={live ? "on" : "off"}>
        <span
          className="shell-connection"
          role="status"
          data-state={api.state}
          title={api.state === "offline" ? api.reason : undefined}
        >
          <span className="shell-dot" aria-hidden="true" />
          {api.state === "online" && "已連線"}
          {api.state === "connecting" && "連線中…"}
          {api.state === "offline" && "主機未連線"}
        </span>
        <span>單機模式</span>
        <span>帳套：{company.shortName}</span>
        <span>會計期間：{period}</span>
        {taxVersion && <span>法規參數：{taxVersion}</span>}
        {api.state === "online" && <span>版本 {api.health.version}</span>}
        <TrialIndicator status={trial} onUpgrade={() => setUpgradeOpen(true)} />
      </footer>
      <div className="visually-hidden" role="status" aria-live="polite">{toast ?? ""}</div>
      {toast && <div className="trial-toast" aria-hidden="true">{toast}</div>}
      <dialog ref={helpDialog} className="help-dialog" aria-label="使用說明與常見問題" onClose={() => setHelpOpen(false)}>
        {helpOpen && (
          <>
            <div className="help-dialog-bar">
              <button type="button" className="btn btn-secondary" onClick={() => setHelpOpen(false)}>
                關閉（Esc）
              </button>
            </div>
            <HelpPage onGo={goFromHelp} version={api.state === "online" ? api.health.version : undefined} />
          </>
        )}
      </dialog>
      {upgradeOpen && (
        <UpgradeDialog status={trial} onClose={() => setUpgradeOpen(false)} onActivated={() => void reloadTrial()} />
      )}
    </div>
  );
}
