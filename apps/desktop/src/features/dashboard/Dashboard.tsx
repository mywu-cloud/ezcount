import { useEffect, useState } from "react";
import { ApiError } from "../../api/http";
import type { TrialStatus } from "../../api/trial";
import type { Dashboard as DashboardData } from "../../api/types";
import { formatNtd } from "../../lib/money";
import { formatRoc, formatRocMonth } from "../../lib/rocDate";
import { useSession } from "../../session/session";
import { Notice } from "../../ui/Form";
import { type Mode, type TodoTarget, todoText, trendBars } from "./model";
import "./dashboard.css";

interface Props {
  companyId: string;
  trial: TrialStatus | null;
  mode: Mode;
  onMode: (mode: Mode) => void;
  onIncome: () => void;
  onExpense: () => void;
  onReceipt: () => void;
  onJournal: () => void;
  onOpen: (target: TodoTarget) => void;
}

/**
 * 首頁儀表板 (B9, 05-ui-spec.md): 4 張金額卡（試用版第 4 張是筆數）、快捷按鈕、收支趨勢、待辦提醒、
 * 簡易／專業模式. Figures come from /dashboard, which uses the report rules; without report.view the
 * cards are left out and only the shortcuts show.
 */
export function Dashboard({ companyId, trial, mode, onMode, onIncome, onExpense, onReceipt, onJournal, onOpen }: Props) {
  const { call } = useSession();
  const [data, setData] = useState<DashboardData | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [hidden, setHidden] = useState(false);
  const used = trial?.used;

  useEffect(() => {
    let cancelled = false;
    call<DashboardData>(`/companies/${companyId}/dashboard`).then(
      ({ data }) => {
        if (cancelled) return;
        setData(data);
        setError(null);
      },
      (err) => {
        if (cancelled) return;
        if (err instanceof ApiError && err.status === 403) setHidden(true);
        else setError(err instanceof ApiError ? `${err.title}：${err.detail}` : String(err));
      },
    );
    return () => {
      cancelled = true;
    };
    // `used` changes whenever a record is added or removed (trial.updated), so the figures follow.
  }, [call, companyId, used]);

  const isTrial = trial?.edition === "trial" && trial.limit !== null;
  const bars = data ? trendBars(data.trend) : [];

  return (
    <div className="dash">
      <div className="journal-head">
        <h1 className="shell-title">首頁</h1>
        <span className="shell-spacer" />
        <div className="dash-mode" role="radiogroup" aria-label="介面模式">
          {(["simple", "pro"] as const).map((m) => (
            <label key={m} className="segment">
              <input type="radio" name="dash-mode" checked={mode === m} onChange={() => onMode(m)} />
              {m === "simple" ? "簡易模式" : "專業模式"}
            </label>
          ))}
        </div>
      </div>

      {error && <Notice tone="danger">{error}</Notice>}

      {data && !hidden && (
        <section className="dash-cards" aria-label="金額摘要">
          <Card label={`本月收入（${formatRocMonth(data.month)}）`} value={formatNtd(data.current.income)} />
          <Card label="本月支出" value={formatNtd(data.current.expense)} note={`本月淨利 ${formatNtd(data.current.net)}`} />
          <Card
            label="應收未收"
            value={formatNtd(data.receivables.total)}
            note={data.receivables.overdueCustomers > 0 ? `其中逾期 ${formatNtd(data.receivables.overdue)}` : "沒有逾期"}
          />
          {isTrial ? (
            <Card label="試用版" value={`已用 ${trial.used}／${trial.limit} 筆`} note={trial.full ? "已達上限，升級後可繼續新增" : `還可建立 ${trial.remaining} 筆`} />
          ) : data.vat ? (
            <Card
              label={`本期營業稅預估（${formatRocMonth(data.vat.periodFrom.slice(0, 7))}–${formatRocMonth(data.vat.periodTo.slice(0, 7))}）`}
              value={data.vat.payable.startsWith("-") ? `留抵 ${formatNtd(data.vat.payable.slice(1))}` : formatNtd(data.vat.payable)}
              note={`銷項 ${formatNtd(data.vat.output)}－進項 ${formatNtd(data.vat.input)}`}
            />
          ) : (
            <Card label="本期營業稅預估" value="不適用" note="非 401／403 申報的營業人" />
          )}
        </section>
      )}

      {isTrial && (
        <Notice tone={trial.warning || trial.full ? "warning" : "info"}>
          試用版可建立 {trial.limit} 筆交易紀錄，已用 {trial.used} 筆
        </Notice>
      )}

      <div className="shell-quick">
        <button type="button" className="btn btn-primary" onClick={onIncome}>＋記收入</button>
        <button type="button" className="btn btn-primary" onClick={onExpense}>＋記支出</button>
        <button type="button" className="btn btn-primary" onClick={onReceipt}>＋收款</button>
        {mode === "pro" && <button type="button" className="btn btn-secondary" onClick={onJournal}>＋傳票</button>}
      </div>

      {data && !hidden && (
        <div className="dash-panels">
          <section className="dash-panel" aria-labelledby="dash-trend-title">
            <h2 id="dash-trend-title" className="dash-panel-title">收支趨勢（近 6 個月）</h2>
            <div className="dash-legend" aria-hidden="true">
              <span className="dash-key dash-key-income" />收入
              <span className="dash-key dash-key-expense" />支出
            </div>
            <div className="dash-chart" aria-hidden="true">
              {bars.map((b) => (
                <div key={b.month} className="dash-chart-group">
                  <div className="dash-chart-bars">
                    <span className="dash-bar dash-bar-income" style={{ height: `${b.incomeRatio * 100}%` }} title={`收入 ${formatNtd(b.income)}`} />
                    <span className="dash-bar dash-bar-expense" style={{ height: `${b.expenseRatio * 100}%` }} title={`支出 ${formatNtd(b.expense)}`} />
                  </div>
                  <span className="dash-chart-label">{b.label}</span>
                </div>
              ))}
            </div>
            <table className="visually-hidden">
              <caption>收支趨勢</caption>
              <thead>
                <tr><th scope="col">月份</th><th scope="col">收入</th><th scope="col">支出</th></tr>
              </thead>
              <tbody>
                {data.trend.map((m) => (
                  <tr key={m.month}><th scope="row">{formatRocMonth(m.month)}</th><td>{formatNtd(m.income)}</td><td>{formatNtd(m.expense)}</td></tr>
                ))}
              </tbody>
            </table>
          </section>

          <section className="dash-panel" aria-labelledby="dash-todo-title">
            <h2 id="dash-todo-title" className="dash-panel-title">待辦提醒</h2>
            {data.todos.length === 0 ? (
              <p className="shell-empty">目前沒有待辦事項。</p>
            ) : (
              <ul className="dash-todos">
                {data.todos.map((t) => {
                  const { text, target, action } = todoText(t);
                  return (
                    <li key={t.kind} className="dash-todo">
                      <span>{text}</span>
                      <button type="button" className="btn btn-link" onClick={() => onOpen(target)}>{action}</button>
                    </li>
                  );
                })}
              </ul>
            )}
            <p className="dash-asof">資料截至 {formatRoc(data.asOf)}，只計已過帳的傳票。</p>
          </section>
        </div>
      )}
    </div>
  );
}

function Card({ label, value, note }: { label: string; value: string; note?: string }) {
  return (
    <div className="dash-card">
      <span className="dash-card-label">{label}</span>
      <span className="dash-card-value">{value}</span>
      {note && <span className="dash-card-note">{note}</span>}
    </div>
  );
}
