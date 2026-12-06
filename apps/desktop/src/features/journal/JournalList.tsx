import { useEffect, useState } from "react";
import { ApiError } from "../../api/http";
import type { EntryStatus, JournalEntry } from "../../api/types";
import { formatNtd } from "../../lib/money";
import { formatRoc } from "../../lib/rocDate";
import { useSession } from "../../session/session";
import { Notice } from "../../ui/Form";
import { ENTRY_TYPE_NAMES, STATUS_NAMES } from "./model";
import "./journal.css";

interface Props {
  companyId: string;
  onOpen(id: string | null): void;
}

/** 傳票清單: newest first, filtered by status; opens the editor. */
export function JournalList({ companyId, onOpen }: Props) {
  const { call } = useSession();
  const [status, setStatus] = useState<"" | EntryStatus>("");
  const [entries, setEntries] = useState<JournalEntry[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    call<JournalEntry[]>(
      `/companies/${companyId}/journal-entries${status ? `?status=${status}` : ""}`,
    ).then(
      ({ data }) => !cancelled && setEntries(data),
      (err) =>
        !cancelled &&
        setError(
          err instanceof ApiError ? `${err.title}：${err.detail}` : String(err),
        ),
    );
    return () => {
      cancelled = true;
    };
  }, [call, companyId, status]);

  return (
    <div className="journal-list">
      <div className="journal-head">
        <h1 className="shell-title">傳票</h1>
        <span className="shell-spacer" />
        <label className="field-label" htmlFor="status-filter">
          狀態
        </label>
        <select
          id="status-filter"
          className="input"
          value={status}
          onChange={(e) => setStatus(e.target.value as "" | EntryStatus)}
        >
          <option value="">全部</option>
          {(Object.keys(STATUS_NAMES) as EntryStatus[]).map((s) => (
            <option key={s} value={s}>
              {STATUS_NAMES[s]}
            </option>
          ))}
        </select>
        <button
          type="button"
          className="btn btn-primary"
          onClick={() => onOpen(null)}
        >
          ＋ 新增傳票
        </button>
      </div>
      {error && <Notice tone="danger">{error}</Notice>}
      {entries === null ? (
        !error && <p>載入中…</p>
      ) : entries.length === 0 ? (
        <p className="shell-empty">還沒有傳票，按「＋ 新增傳票」開始記帳。</p>
      ) : (
        <table className="journal-table">
          <thead>
            <tr>
              <th scope="col">日期</th>
              <th scope="col">傳票號碼</th>
              <th scope="col">類別</th>
              <th scope="col">摘要</th>
              <th scope="col" className="amount">
                金額
              </th>
              <th scope="col">狀態</th>
            </tr>
          </thead>
          <tbody>
            {entries.map((e) => (
              <tr key={e.id}>
                <td>{formatRoc(e.entryDate)}</td>
                <td>
                  <button
                    type="button"
                    className="btn btn-link"
                    onClick={() => onOpen(e.id)}
                  >
                    {e.entryNo ?? "（未編號）"}
                  </button>
                </td>
                <td>{ENTRY_TYPE_NAMES[e.entryType]}</td>
                <td>{e.memo}</td>
                <td className="amount">{formatNtd(e.totalDebit)}</td>
                <td>
                  <span className="status-badge" data-status={e.status}>
                    {STATUS_NAMES[e.status]}
                    {e.status === "pending" && e.approvedBy ? "（已審核）" : ""}
                  </span>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </div>
  );
}
