import { useEffect, useState } from "react";
import { ApiError } from "../../api/http";
import type { EntryStatus, Receipt } from "../../api/types";
import { formatNtd } from "../../lib/money";
import { formatRoc } from "../../lib/rocDate";
import { useSession } from "../../session/session";
import { Notice } from "../../ui/Form";
import { STATUS_NAMES } from "../journal/model";
import "../journal/journal.css";
import "./receivables.css";

/** 收款單清單: newest first, filtered by status. */
export function ReceiptList({ companyId, onOpen }: { companyId: string; onOpen(id: string | null): void }) {
  const { call } = useSession();
  const [status, setStatus] = useState<"" | EntryStatus>("");
  const [receipts, setReceipts] = useState<Receipt[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    call<Receipt[]>(`/companies/${companyId}/receipts${status ? `?status=${status}` : ""}`).then(
      ({ data }) => !cancelled && setReceipts(data),
      (err) => !cancelled && setError(err instanceof ApiError ? `${err.title}：${err.detail}` : String(err)),
    );
    return () => {
      cancelled = true;
    };
  }, [call, companyId, status]);

  return (
    <div className="ar-page">
      <div className="journal-head">
        <h1 className="shell-title">收款單</h1>
        <span className="shell-spacer" />
        <label className="field-label" htmlFor="receipt-status">狀態</label>
        <select id="receipt-status" className="input" value={status} onChange={(e) => setStatus(e.target.value as "" | EntryStatus)}>
          <option value="">全部</option>
          {(Object.keys(STATUS_NAMES) as EntryStatus[]).map((s) => (
            <option key={s} value={s}>{STATUS_NAMES[s]}</option>
          ))}
        </select>
        <button type="button" className="btn btn-primary" onClick={() => onOpen(null)}>＋ 新增收款單</button>
      </div>
      {error && <Notice tone="danger">{error}</Notice>}
      {receipts === null ? (
        !error && <p>載入中…</p>
      ) : receipts.length === 0 ? (
        <p className="shell-empty">還沒有收款單。收到客戶的款項時，按「＋ 新增收款單」沖銷應收帳款。</p>
      ) : (
        <table className="journal-table">
          <thead>
            <tr>
              <th scope="col">日期</th>
              <th scope="col">單號</th>
              <th scope="col">客戶</th>
              <th scope="col" className="amount">金額</th>
              <th scope="col">狀態</th>
              <th scope="col">編輯中</th>
            </tr>
          </thead>
          <tbody>
            {receipts.map((r) => (
              <tr key={r.id}>
                <td>{formatRoc(r.date)}</td>
                <td><button type="button" className="btn btn-link" onClick={() => onOpen(r.id)}>{r.docNo}</button></td>
                <td>{r.partnerName}</td>
                <td className="amount">{formatNtd(r.total)}</td>
                <td><span className="status-badge" data-status={r.status}>{STATUS_NAMES[r.status]}{r.status === "pending" && r.approvedBy ? "（已審核）" : ""}</span></td>
                <td>{r.lock?.displayName ?? ""}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </div>
  );
}
