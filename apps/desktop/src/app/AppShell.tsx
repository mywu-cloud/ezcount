import { useEffect, useState } from "react";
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
import { AgingReport } from "../features/receivables/AgingReport";
import { CustomerList } from "../features/receivables/CustomerList";
import { ReceiptEditor } from "../features/receivables/ReceiptEditor";
import { ReceiptList } from "../features/receivables/ReceiptList";
import type { FromStatement, QuickEntryKind } from "../api/types";
import { useSession } from "../session/session";
import { Notice } from "../ui/Form";
import { PRODUCT_NAME } from "./product";
import { TrialIndicator } from "./TrialIndicator";
import "./AppShell.css";

type View =
  | { kind: "home" }
  | { kind: "quick"; entryKind: QuickEntryKind; from?: FromStatement }
  | { kind: "journal" }
  | { kind: "journal-edit"; id: string | null }
  | { kind: "customers" }
  | { kind: "receipts" }
  | { kind: "receipt-edit"; id: string | null; from?: FromStatement }
  | { kind: "aging" }
  | { kind: "bank" }
  | { kind: "withholding" };

const MENU: { label: string; view: View; active: View["kind"][] }[] = [
  { label: "首頁", view: { kind: "home" }, active: ["home"] },
  { label: "收支記帳", view: { kind: "quick", entryKind: "expense" }, active: ["quick"] },
  { label: "傳票", view: { kind: "journal" }, active: ["journal", "journal-edit"] },
  { label: "客戶與廠商", view: { kind: "customers" }, active: ["customers"] },
  { label: "收款單", view: { kind: "receipts" }, active: ["receipts", "receipt-edit"] },
  { label: "應收帳齡", view: { kind: "aging" }, active: ["aging"] },
  { label: "銀行對帳", view: { kind: "bank" }, active: ["bank"] },
  { label: "扣繳與補充保費", view: { kind: "withholding" }, active: ["withholding"] },
];

interface Props {
  company: Company;
  onSignOut(): void;
}

/**
 * Application frame (docs/05-ui-spec.md「外框」): top bar, side menu, work area and the
 * status bar 「連線狀態｜帳套｜會計期間｜法規參數版本｜試用版 已用 N／20 筆｜升級」.
 */
export function AppShell({ company, onSignOut }: Props) {
  const api = useApiHealth();
  const { session, call, signOut } = useSession();
  const [trial, setTrial] = useState<TrialStatus | null>(null);
  const [taxVersion, setTaxVersion] = useState<string | null>(null);
  const [upgradeNote, setUpgradeNote] = useState(false);
  const [view, setView] = useState<View>({ kind: "home" });
  const accessToken = session?.accessToken ?? "";

  useEffect(() => {
    let cancelled = false;
    call<TrialStatus>(`/companies/${company.id}/trial-status`).then(
      ({ data }) => !cancelled && setTrial(data),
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
    connectNotifications(company.id, () => accessToken, setTrial).then(
      (c) => (cancelled ? void c.stop() : (stop = () => void c.stop())),
      () => undefined, // live updates are a convenience; the status is still fetched above
    );
    return () => {
      cancelled = true;
      stop?.();
    };
  }, [company.id, accessToken]);

  const today = new Date();
  const period = formatRocMonth(
    `${today.getFullYear()}-${String(today.getMonth() + 1).padStart(2, "0")}`,
  );

  return (
    <div className="shell">
      <header className="shell-topbar">
        <span className="shell-logo">{PRODUCT_NAME}</span>
        <span className="shell-company">{company.shortName}</span>
        <span className="shell-spacer" />
        {session && (
          <span className="shell-user">{session.user.displayName}</span>
        )}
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
          {MENU.map((m) => (
            <li key={m.label}>
              <button
                type="button"
                className="shell-menu-item"
                aria-current={m.active.includes(view.kind) ? "page" : undefined}
                onClick={() => setView(m.view)}
              >
                {m.label}
              </button>
            </li>
          ))}
        </ul>
      </nav>
      <main className="shell-main">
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
            onClose={() => setView({ kind: "journal" })}
          />
        )}
        {view.kind === "home" && (
          <>
            <h1 className="shell-title">首頁</h1>
            {trial?.edition === "trial" && trial.limit !== null && (
              <Notice tone={trial.warning || trial.full ? "warning" : "info"}>
                試用版可建立 {trial.limit} 筆交易紀錄，已用 {trial.used} 筆
              </Notice>
            )}
            {upgradeNote && (
              <Notice>
                升級功能將於下一版提供，屆時輸入正式授權即可解除限制，現有資料完整保留。
              </Notice>
            )}
            <div className="shell-quick">
              <button
                type="button"
                className="btn btn-primary"
                onClick={() => setView({ kind: "quick", entryKind: "income" })}
              >
                ＋收入
              </button>
              <button
                type="button"
                className="btn btn-primary"
                onClick={() => setView({ kind: "quick", entryKind: "expense" })}
              >
                ＋支出
              </button>
              <button
                type="button"
                className="btn btn-primary"
                onClick={() => setView({ kind: "receipt-edit", id: null })}
              >
                ＋收款
              </button>
              <button
                type="button"
                className="btn btn-secondary"
                onClick={() => setView({ kind: "journal-edit", id: null })}
              >
                ＋傳票
              </button>
            </div>
          </>
        )}
      </main>
      <footer className="shell-statusbar">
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
        <TrialIndicator status={trial} onUpgrade={() => setUpgradeNote(true)} />
      </footer>
    </div>
  );
}
