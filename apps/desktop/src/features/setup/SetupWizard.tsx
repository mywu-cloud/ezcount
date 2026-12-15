import { useEffect, useRef, useState, type FormEvent, type ReactNode } from "react";
import { ApiError } from "../../api/http";
import type { Edition } from "../../api/types";
import { Logo } from "../../ui/Logo";
import { useSession } from "../../session/session";
import { saveProgress, STEPS, type WizardProgress } from "./progress";
import {
  AccountingStep,
  AdminStep,
  AssignStep,
  CompanyStep,
  ModeStep,
  OpeningStep,
  TemplateStep,
  UsersStep,
} from "./steps";
import "./wizard.css";

export interface StepProps {
  progress: WizardProgress;
  edition: Edition;
  update(patch: Partial<WizardProgress>): void;
  /** Runs the step's work, then moves on when it returns true. */
  footer(options: { onNext(): Promise<boolean> | boolean; nextLabel?: string; extra?: ReactNode }): ReactNode;
  /** Ends the wizard early: the company came back from a backup file, so steps 4–8 are not needed. */
  finish(companyId: string): void;
}

const HELP: Record<number, { title: string; body: ReactNode }> = {
  1: {
    title: "單機與多人",
    body: "單機模式把帳務資料存在這台電腦，不需要網路。多人連線模式需要正式版授權，之後升級時可以把資料搬到主機。",
  },
  2: {
    title: "系統管理員",
    body: "系統管理員可以建立公司、管理使用者與權限。請設定只有您知道的密碼；忘記密碼時需要另一位系統管理員協助重設。",
  },
  3: {
    title: "統一編號",
    body: "公司與商號請輸入營業登記上的 8 碼統一編號，系統會用財政部的檢查碼規則檢查。執行業務者與個人可以不填。換電腦時，可以改用下方的「從備份檔還原」，帶回原本的公司資料與帳。",
  },
  4: {
    title: "啟用月份",
    body: "從這個月份開始用小帳房記帳；之前的餘額在第 6 步用期初開帳帶入。只有一個人記帳時，系統會讓您自己審核與過帳。",
  },
  5: {
    title: "科目表",
    body: "公司／商號範本依商業會計法的科目分類；自由工作者範本較精簡。套用後仍可新增或修改科目，只有明細科目可以記帳。",
  },
  6: {
    title: "期初開帳",
    body: "輸入啟用月份前一天的各科目餘額，借貸合計必須相等。期初開帳不計入試用版的 20 筆。現在沒有資料也可以先跳過。",
  },
  7: {
    title: "使用者",
    body: "為每位同事建立自己的帳號，不要共用。您設定的是臨時密碼，對方第一次登入時必須改成自己的密碼。",
  },
  8: {
    title: "資料範圍",
    body: "角色決定能做哪些事；單筆審核上限留空表示不限金額。部門與倉庫範圍在建立部門、倉庫後，可到「使用者與權限」設定。",
  },
};

interface Props {
  initial: WizardProgress;
  edition: Edition;
  onFinished(companyId: string): void;
  onSavedForLater(): void;
}

/** 啟用精靈 (05-ui-spec.md): step bar on top, help card on the right. */
export function SetupWizard({ initial, edition, onFinished, onSavedForLater }: Props) {
  const { session, signOut } = useSession();
  const [progress, setProgress] = useState(initial);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const headingRef = useRef<HTMLHeadingElement>(null);

  useEffect(() => saveProgress(progress), [progress]);
  useEffect(() => headingRef.current?.focus(), [progress.step]);

  const update = (patch: Partial<WizardProgress>) => setProgress((p) => ({ ...p, ...patch }));

  const footer: StepProps["footer"] = ({ onNext, nextLabel, extra }) => {
    const run = async (e?: FormEvent) => {
      e?.preventDefault();
      setBusy(true);
      setError(null);
      try {
        if (!(await onNext())) return;
        if (progress.step === STEPS.length) onFinished(progress.companyId!);
        else setProgress((p) => ({ ...p, step: p.step + 1 }));
      } catch (err) {
        setError(err instanceof ApiError ? `${err.title}：${err.detail}` : String(err));
      } finally {
        setBusy(false);
      }
    };
    // Once the administrator exists there is nothing to change in steps 1–2.
    const canGoBack = progress.step === 2 || progress.step > 3;
    return (
      <div className="wizard-footer">
        {error && (
          <p className="wizard-error" role="alert">
            {error}
          </p>
        )}
        <div className="wizard-actions">
          {canGoBack && (
            <button type="button" className="btn btn-secondary" disabled={busy} onClick={() => update({ step: progress.step - 1 })}>
              上一步
            </button>
          )}
          {session && progress.step >= 3 && (
            <button type="button" className="btn btn-link" disabled={busy} onClick={() => void saveForLater()}>
              儲存並稍後繼續
            </button>
          )}
          <span className="wizard-spacer" />
          {extra}
          <button type="submit" className="btn btn-primary" disabled={busy} onClick={(e) => void run(e)}>
            {busy ? "處理中…" : (nextLabel ?? "下一步")}
          </button>
        </div>
      </div>
    );
  };

  const saveForLater = async () => {
    saveProgress(progress);
    await signOut();
    onSavedForLater();
  };

  const props: StepProps = { progress, edition, update, footer, finish: onFinished };
  const help = HELP[progress.step];

  return (
    <div className="wizard">
      <header className="wizard-header">
        <span className="wizard-logo"><Logo size={32} /></span>
        <span className="wizard-heading">啟用精靈</span>
      </header>
      <ol className="wizard-steps" aria-label="啟用步驟">
        {STEPS.map((name, i) => {
          const n = i + 1;
          const state = n < progress.step ? "done" : n === progress.step ? "current" : "todo";
          return (
            <li key={name} className="wizard-step" data-state={state} aria-current={state === "current" ? "step" : undefined}>
              <span className="wizard-step-no" aria-hidden="true">
                {state === "done" ? "✓" : n}
              </span>
              <span>
                {name}
                {n === 6 && "（可跳過）"}
              </span>
            </li>
          );
        })}
      </ol>
      <div className="wizard-body">
        <section className="wizard-main card" aria-labelledby="wizard-step-title">
          <h1 id="wizard-step-title" className="wizard-title" tabIndex={-1} ref={headingRef}>
            第 {progress.step} 步：{STEPS[progress.step - 1]}
          </h1>
          {progress.step === 1 && <ModeStep {...props} />}
          {progress.step === 2 && <AdminStep {...props} />}
          {progress.step === 3 && <CompanyStep {...props} />}
          {progress.step === 4 && <AccountingStep {...props} />}
          {progress.step === 5 && <TemplateStep {...props} />}
          {progress.step === 6 && <OpeningStep {...props} />}
          {progress.step === 7 && <UsersStep {...props} />}
          {progress.step === 8 && <AssignStep {...props} />}
        </section>
        <aside className="wizard-help card" aria-label="說明">
          <h2 className="wizard-help-title">{help.title}</h2>
          <p>{help.body}</p>
        </aside>
      </div>
    </div>
  );
}
