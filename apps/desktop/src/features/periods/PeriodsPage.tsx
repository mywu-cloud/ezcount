import { useCallback, useEffect, useState } from "react";
import { ApiError } from "../../api/http";
import type { AccountingPeriod, PeriodList } from "../../api/types";
import { formatRocDateTime, formatRocMonth } from "../../lib/rocDate";
import { useSession } from "../../session/session";
import { Notice } from "../../ui/Form";
import "../journal/journal.css";
import "../quick/quick.css";
import "../receivables/receivables.css";

const describe = (err: unknown) => (err instanceof ApiError ? `${err.title}：${err.detail}` : String(err));

type Message = { tone: "info" | "success" | "warning" | "danger"; text: string } | null;

type Pending = { kind: "close"; period: string } | { kind: "reopen"; period: string; reason: string } | null;

/** The month to close next: the oldest open month (months close in order). */
export function nextToClose(periods: AccountingPeriod[]): AccountingPeriod | undefined {
  return [...periods].reverse().find((p) => p.status === "open");
}

/** The month that may be reopened: the newest closed month (months reopen in reverse). */
export function lastClosed(periods: AccountingPeriod[]): AccountingPeriod | undefined {
  return periods.find((p) => p.status === "closed");
}

/**
 * 月結關帳 (B7): close months in order, reopen from the newest closed month back (系統管理員
 * only, with a reason). Closing a fiscal year's last month also books the 年結結轉 entry.
 * `version` changes when another user closes or reopens a month, so the list reloads.
 */
export function PeriodsPage({ companyId, version = 0 }: { companyId: string; version?: number }) {
  const { call } = useSession();
  const base = `/companies/${companyId}/periods`;
  const [data, setData] = useState<PeriodList | null>(null);
  const [message, setMessage] = useState<Message>(null);
  const [pending, setPending] = useState<Pending>(null);
  const [busy, setBusy] = useState(false);

  const load = useCallback(() => {
    call<PeriodList>(base).then(({ data }) => setData(data), (err) => setMessage({ tone: "danger", text: describe(err) }));
  }, [call, base]);

  useEffect(() => load(), [load, version]);

  async function close(period: string) {
    setBusy(true);
    try {
      const { data: p } = await call<AccountingPeriod>(`${base}/${period}/close`, { method: "POST", body: {} });
      setMessage({
        tone: "success",
        text: `${formatRocMonth(period)} 已關帳。` + (p.closingEntryNo ? `已產生年結結轉傳票 ${p.closingEntryNo}（不計試用版筆數）。` : ""),
      });
      setPending(null);
      load();
    } catch (err) {
      setMessage({ tone: "danger", text: describe(err) });
    } finally {
      setBusy(false);
    }
  }

  async function reopen(period: string, reason: string) {
    setBusy(true);
    try {
      await call<AccountingPeriod>(`${base}/${period}/reopen`, { method: "POST", body: { reason } });
      setMessage({ tone: "success", text: `${formatRocMonth(period)} 已反關帳，可以再修改這個月的資料。` });
      setPending(null);
      load();
    } catch (err) {
      setMessage({ tone: "danger", text: describe(err) });
    } finally {
      setBusy(false);
    }
  }

  const periods = data?.periods ?? [];
  const next = nextToClose(periods);
  const reopenable = lastClosed(periods);

  return (
    <div className="ar-page">
      <h1 className="shell-title">月結關帳</h1>
      <p className="shell-empty">
        關帳後，這個月的傳票、收支記帳、收款與扣繳都不能新增、修改或作廢。請依月份順序關帳；年度最後一個月關帳時，系統會把收入與費用結轉到「累積盈虧」（年結結轉傳票不計試用版筆數）。反關帳限系統管理員，並需填寫原因。
      </p>
      {message && <Notice tone={message.tone}>{message.text}</Notice>}
      {data && periods.length === 0 && (
        <p className="shell-empty">從 {formatRocMonth(data.startPeriod)} 開始記帳，第一個月結束後才能關帳。</p>
      )}
      {periods.length > 0 && (
        <table className="journal-table" aria-label="會計期間">
          <thead>
            <tr>
              <th scope="col">月份</th>
              <th scope="col">狀態</th>
              <th scope="col">未過帳</th>
              <th scope="col">關帳紀錄</th>
              <th scope="col">年結傳票</th>
              <th scope="col"><span className="visually-hidden">操作</span></th>
            </tr>
          </thead>
          <tbody>
            {periods.map((p) => {
              const unposted = p.unpostedEntries + p.unpostedDocuments;
              const isNext = next?.period === p.period;
              const isReopenable = reopenable?.period === p.period;
              return (
                <tr key={p.period}>
                  <th scope="row">
                    {formatRocMonth(p.period)}
                    {p.isFiscalYearEnd && <span className="shell-empty">（年度結束）</span>}
                  </th>
                  <td>
                    <span className="status-badge" data-status={p.status === "closed" ? "posted" : "draft"}>
                      {p.status === "closed" ? "已關帳" : "未關帳"}
                    </span>
                  </td>
                  <td>
                    {unposted === 0 ? "—" : [
                      p.unpostedEntries > 0 ? `傳票 ${p.unpostedEntries} 張` : null,
                      p.unpostedDocuments > 0 ? `單據 ${p.unpostedDocuments} 張` : null,
                    ].filter(Boolean).join("、")}
                  </td>
                  <td>
                    {p.status === "closed" && p.closedAt && `${p.closedByName ?? ""} ${formatRocDateTime(p.closedAt)}`}
                    {p.reopenedAt && (
                      <span className="shell-empty">
                        {p.status === "closed" ? "；" : ""}曾於 {formatRocDateTime(p.reopenedAt)} 由 {p.reopenedByName ?? ""} 反關帳（{p.reopenReason}）
                      </span>
                    )}
                  </td>
                  <td>{p.closingEntryNo ?? ""}</td>
                  <td>
                    {isNext && (pending?.kind === "close" && pending.period === p.period ? (
                      <span className="quick-void">
                        <span>關帳後 {formatRocMonth(p.period)} 的資料改為唯讀。</span>
                        <button type="button" className="btn btn-primary" disabled={busy} onClick={() => void close(p.period)}>確定關帳</button>
                        <button type="button" className="btn btn-link" onClick={() => setPending(null)}>取消</button>
                      </span>
                    ) : (
                      <button
                        type="button"
                        className="btn btn-secondary"
                        disabled={busy || unposted > 0}
                        title={unposted > 0 ? "請先過帳或刪除這個月的草稿與待審核資料" : undefined}
                        onClick={() => setPending({ kind: "close", period: p.period })}
                      >
                        關帳
                      </button>
                    ))}
                    {isReopenable && (pending?.kind === "reopen" && pending.period === p.period ? (
                      <span className="quick-void">
                        <input
                          className="input"
                          aria-label="反關帳原因"
                          placeholder="反關帳原因（必填）"
                          value={pending.reason}
                          autoFocus
                          onChange={(e) => setPending({ kind: "reopen", period: p.period, reason: e.target.value })}
                        />
                        <button
                          type="button"
                          className="btn btn-secondary"
                          disabled={busy || !pending.reason.trim()}
                          onClick={() => void reopen(p.period, pending.reason.trim())}
                        >
                          確定反關帳
                        </button>
                        <button type="button" className="btn btn-link" onClick={() => setPending(null)}>取消</button>
                      </span>
                    ) : (
                      <button type="button" className="btn btn-link" disabled={busy} onClick={() => setPending({ kind: "reopen", period: p.period, reason: "" })}>
                        反關帳
                      </button>
                    ))}
                  </td>
                </tr>
              );
            })}
          </tbody>
        </table>
      )}
      {next && next.unpostedEntries + next.unpostedDocuments > 0 && (
        <Notice tone="warning">
          {formatRocMonth(next.period)} 還有未過帳的資料，請到「傳票」或「收款單」過帳或刪除後再關帳。
        </Notice>
      )}
    </div>
  );
}
