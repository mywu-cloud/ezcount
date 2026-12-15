import { useCallback, useEffect, useId, useState } from "react";
import { ApiError } from "../../api/http";
import type { AuditEntry, AuditPage, AuditVerifyResult, User } from "../../api/types";
import { formatRocDateTime, parseDateInput } from "../../lib/rocDate";
import { useSession } from "../../session/session";
import { Notice, SelectField, TextField } from "../../ui/Form";
import { actionLabel, ENTITY_FILTERS, entityLabel, LOGIN_ACTIONS, loginDetail, pretty } from "./model";

const describe = (err: unknown) => (err instanceof ApiError ? `${err.title}：${err.detail}` : String(err));

/**
 * 登入紀錄 (`mode = "login"`: login, failures, logout, lockouts) and 稽核日誌 (everything, with
 * entity filter, 變更前／變更後 and the hash-chain check). Read-only: the log is append-only.
 */
export function AuditTab({ mode }: { mode: "login" | "all" }) {
  const { call } = useSession();
  const ids = useId();
  const [users, setUsers] = useState<User[]>([]);
  const [filter, setFilter] = useState({ user: "", entity: "", from: "", to: "" });
  const [applied, setApplied] = useState(filter);
  const [items, setItems] = useState<AuditEntry[] | null>(null);
  const [next, setNext] = useState<number | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [verify, setVerify] = useState<AuditVerifyResult | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    call<User[]>("/users").then(({ data }) => setUsers(data), () => undefined);
  }, [call]);

  const url = useCallback(
    (beforeId: number | null) => {
      const q = new URLSearchParams({ limit: "50" });
      if (mode === "login") q.set("action", LOGIN_ACTIONS.join(","));
      if (applied.user) q.set("user", applied.user);
      if (mode === "all" && applied.entity) q.set("entity", applied.entity);
      const from = applied.from ? parseDateInput(applied.from) : null;
      const to = applied.to ? parseDateInput(applied.to) : null;
      if (from) q.set("from", from);
      if (to) q.set("to", to);
      if (beforeId !== null) q.set("beforeId", String(beforeId));
      return `/audit-log?${q}`;
    },
    [mode, applied],
  );

  const load = useCallback(
    (beforeId: number | null) => {
      setBusy(true);
      call<AuditPage>(url(beforeId))
        .then(
          ({ data }) => {
            setItems((old) => (beforeId === null ? data.items : [...(old ?? []), ...data.items]));
            setNext(data.nextBeforeId);
            setError(null);
          },
          (err) => setError(describe(err)),
        )
        .finally(() => setBusy(false));
    },
    [call, url],
  );

  useEffect(() => load(null), [load]);

  const dateError = (v: string) => (v && !parseDateInput(v) ? "日期格式例如 115/12/05" : null);

  const runVerify = () => {
    setBusy(true);
    call<AuditVerifyResult>("/audit-log/verify")
      .then(({ data }) => setVerify(data), (err) => setError(describe(err)))
      .finally(() => setBusy(false));
  };

  return (
    <div className="admin-tab">
      <form
        className="admin-filters"
        aria-label={mode === "login" ? "登入紀錄條件" : "稽核日誌條件"}
        onSubmit={(e) => {
          e.preventDefault();
          if (!dateError(filter.from) && !dateError(filter.to)) setApplied(filter);
        }}
      >
        <SelectField label="使用者" value={filter.user} onValueChange={(v) => setFilter({ ...filter, user: v })}
          options={[{ value: "", label: "全部" }, ...users.map((u) => ({ value: u.id, label: `${u.displayName}（${u.username}）` }))]} />
        {mode === "all" && (
          <SelectField label="資料類別" value={filter.entity} onValueChange={(v) => setFilter({ ...filter, entity: v })}
            options={[{ value: "", label: "全部" }, ...ENTITY_FILTERS]} />
        )}
        <TextField label="從" placeholder="115/12/01" value={filter.from} error={dateError(filter.from)}
          onValueChange={(v) => setFilter({ ...filter, from: v })} />
        <TextField label="到" placeholder="115/12/31" value={filter.to} error={dateError(filter.to)}
          onValueChange={(v) => setFilter({ ...filter, to: v })} />
        <div className="admin-filter-actions">
          <button type="submit" className="btn btn-secondary">查詢</button>
          {mode === "all" && (
            <button type="button" className="btn btn-link" disabled={busy} onClick={runVerify}>驗證日誌完整性</button>
          )}
        </div>
      </form>

      {verify && <Notice tone={verify.valid ? "success" : "danger"}>{verify.message}</Notice>}
      {error && <Notice tone="danger">{error}</Notice>}
      {mode === "all" && (
        <p className="shell-empty">稽核日誌只能新增、不能修改或刪除；每筆都帶前一筆的雜湊，被改動時「驗證日誌完整性」會指出位置。</p>
      )}

      {items && items.length === 0 && <p className="shell-empty">沒有符合條件的紀錄。</p>}
      {items && items.length > 0 && (
        <table className="journal-table" aria-label={mode === "login" ? "登入紀錄" : "稽核日誌"} aria-describedby={`${ids}-count`}>
          <thead>
            <tr>
              <th scope="col">時間</th>
              <th scope="col">使用者</th>
              <th scope="col">動作</th>
              {mode === "all" ? <th scope="col">資料</th> : <th scope="col">說明</th>}
              <th scope="col">裝置</th>
            </tr>
          </thead>
          <tbody>
            {items.map((e) => (
              <tr key={e.id}>
                <th scope="row">{formatRocDateTime(e.at)}</th>
                <td>{e.username ?? "—"}</td>
                <td>
                  <span className="status-badge" data-status={e.action === "login_failed" || e.action === "account_locked" ? "void" : "draft"}>
                    {actionLabel(e.action)}
                  </span>
                </td>
                {mode === "all" ? (
                  <td>
                    {entityLabel(e.entity)}
                    {(e.before != null || e.after != null) && (
                      <details className="admin-details">
                        <summary>變更內容</summary>
                        <div className="admin-diff">
                          <div>
                            <h3>變更前</h3>
                            <pre>{pretty(e.before)}</pre>
                          </div>
                          <div>
                            <h3>變更後</h3>
                            <pre>{pretty(e.after)}</pre>
                          </div>
                        </div>
                      </details>
                    )}
                  </td>
                ) : (
                  <td>{loginDetail(e)}</td>
                )}
                <td>{e.device}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      <p id={`${ids}-count`} className="shell-empty">{items ? `顯示 ${items.length} 筆，由新到舊。` : "載入中…"}</p>
      {next !== null && (
        <div className="backup-actions">
          <button type="button" className="btn btn-secondary" disabled={busy} onClick={() => load(next)}>載入更早的紀錄</button>
        </div>
      )}
    </div>
  );
}
