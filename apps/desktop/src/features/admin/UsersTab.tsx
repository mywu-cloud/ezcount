import { useCallback, useEffect, useState } from "react";
import { ApiError } from "../../api/http";
import type { Company, Role, User } from "../../api/types";
import { formatNtd, parseAmount } from "../../lib/money";
import { useSession } from "../../session/session";
import { Notice, SelectField, TextField } from "../../ui/Form";

type Message = { tone: "info" | "success" | "warning" | "danger"; text: string } | null;

const describe = (err: unknown) => (err instanceof ApiError ? `${err.title}：${err.detail}` : String(err));
const fieldErrors = (err: unknown) =>
  err instanceof ApiError ? Object.fromEntries(Object.entries(err.fieldErrors).map(([k, v]) => [k, v[0]])) : {};

interface Draft {
  displayName: string;
  email: string;
  active: boolean;
  roleId: string;
  approveLimit: string;
  canViewSensitive: boolean;
}

function draftOf(u: User, cid: string): Draft {
  const r = u.companies.find((c) => c.companyId === cid);
  return {
    displayName: u.displayName,
    email: u.email ?? "",
    active: u.status !== "disabled",
    roleId: r?.roleId ?? "",
    approveLimit: r?.approveLimit ?? "",
    canViewSensitive: r?.canViewSensitive ?? false,
  };
}

/** 使用者 tab: list, add (with a temporary password), edit role and limits in this company, disable, reset password, unlock. */
export function UsersTab({ company, roles }: { company: Company; roles: Role[] }) {
  const { call, session } = useSession();
  const cid = company.id;
  const [users, setUsers] = useState<User[] | null>(null);
  const [message, setMessage] = useState<Message>(null);
  const [busy, setBusy] = useState(false);
  const [adding, setAdding] = useState(false);
  const [form, setForm] = useState({ username: "", displayName: "", email: "", password: "", roleId: "" });
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [editing, setEditing] = useState<{ id: string; draft: Draft } | null>(null);
  const [resetting, setResetting] = useState<{ id: string; password: string } | null>(null);

  const load = useCallback(() => {
    call<User[]>("/users").then(({ data }) => setUsers(data), (err) => setMessage({ tone: "danger", text: describe(err) }));
  }, [call]);
  useEffect(() => load(), [load]);

  const roleName = (id: string | undefined) => roles.find((r) => r.id === id)?.name;
  const roleOptions = [{ value: "", label: "請選擇角色" }, ...roles.map((r) => ({ value: r.id, label: r.name }))];

  async function act(action: () => Promise<string>) {
    setBusy(true);
    setErrors({});
    try {
      setMessage({ tone: "success", text: await action() });
      load();
      return true;
    } catch (err) {
      const f = fieldErrors(err);
      if (Object.keys(f).length) {
        setErrors(f);
        setMessage(null);
      } else setMessage({ tone: "danger", text: describe(err) });
      return false;
    } finally {
      setBusy(false);
    }
  }

  const add = () => {
    const e: Record<string, string> = {};
    if (form.username.trim().length < 3) e.username = "登入帳號至少 3 個字元。";
    if (!form.displayName.trim()) e.displayName = "請輸入顯示名稱。";
    if (form.password.length < 8) e.password = "臨時密碼至少 8 個字元。";
    if (!form.roleId) e.roleId = "請選擇角色。";
    setErrors(e);
    if (Object.keys(e).length) return;
    void act(async () => {
      const { data } = await call<User>("/users", {
        body: {
          username: form.username.trim(),
          displayName: form.displayName.trim(),
          email: form.email.trim() || null,
          password: form.password,
        },
      });
      await call(`/users/${data.id}/companies/${cid}`, { method: "PUT", body: { roleId: form.roleId, approveLimit: null, canViewSensitive: false } });
      setForm({ username: "", displayName: "", email: "", password: "", roleId: "" });
      setAdding(false);
      return `已新增「${data.displayName}」（${roleName(form.roleId)}）。請把登入帳號與臨時密碼交給對方，第一次登入時必須更改密碼。`;
    });
  };

  const save = (u: User, d: Draft) => {
    const e: Record<string, string> = {};
    if (!d.displayName.trim()) e.displayName = "請輸入顯示名稱。";
    if (!d.roleId) e.roleId = "請選擇角色。";
    if (d.approveLimit.trim() && !parseAmount(d.approveLimit)) e.approveLimit = "請輸入金額，最多 2 位小數；不限金額請留空。";
    setErrors(e);
    if (Object.keys(e).length) return;
    void act(async () => {
      await call(`/users/${u.id}`, {
        method: "PUT",
        ifMatch: `"${u.version}"`,
        body: { displayName: d.displayName.trim(), email: d.email.trim() || null, status: d.active ? "active" : "disabled", expiresAt: u.expiresAt ?? null },
      });
      const existing = u.companies.find((c) => c.companyId === cid);
      await call(`/users/${u.id}/companies/${cid}`, {
        method: "PUT",
        ifMatch: existing ? `"${existing.version}"` : null,
        body: {
          roleId: d.roleId,
          approveLimit: d.approveLimit.trim() ? parseAmount(d.approveLimit) : null,
          canViewSensitive: d.canViewSensitive,
        },
      });
      setEditing(null);
      return `已更新「${d.displayName.trim()}」。${d.active ? "" : "帳號已停用，對方會立即被登出。"}`;
    });
  };

  const resetPassword = (u: User, password: string) => {
    if (password.length < 8) {
      setErrors({ temporaryPassword: "臨時密碼至少 8 個字元。" });
      return;
    }
    void act(async () => {
      await call(`/users/${u.id}/reset-password`, { body: { temporaryPassword: password } });
      setResetting(null);
      return `已重設「${u.displayName}」的密碼，對方用臨時密碼登入後必須更改；原本的登入已全部登出。`;
    });
  };

  const unlock = (u: User) =>
    void act(async () => {
      await call(`/users/${u.id}/unlock`, { body: {} });
      return `已解除「${u.displayName}」的登入鎖定。`;
    });

  return (
    <div className="admin-tab">
      {message && <Notice tone={message.tone}>{message.text}</Notice>}
      {company.edition === "trial" && <p className="shell-empty">試用版最多 3 位使用者（含系統管理員），停用的帳號仍佔名額。</p>}
      {users && (
        <table className="journal-table" aria-label="使用者">
          <thead>
            <tr>
              <th scope="col">登入帳號</th>
              <th scope="col">顯示名稱</th>
              <th scope="col">角色（{company.shortName}）</th>
              <th scope="col">單筆審核上限</th>
              <th scope="col">狀態</th>
              <th scope="col"><span className="visually-hidden">操作</span></th>
            </tr>
          </thead>
          <tbody>
            {users.map((u) => {
              const r = u.companies.find((c) => c.companyId === cid);
              const isMe = u.id === session?.user.id;
              const open = editing?.id === u.id;
              const d = editing?.draft;
              return (
                <tr key={u.id} className={open ? "admin-row-open" : undefined}>
                  <th scope="row">
                    {u.username}
                    {isMe && <span className="shell-empty">（你）</span>}
                  </th>
                  <td>{u.displayName}</td>
                  <td>{roleName(r?.roleId) ?? <span className="shell-empty">未指派</span>}</td>
                  <td>{r?.approveLimit ? formatNtd(r.approveLimit) : "不限"}</td>
                  <td>
                    <span className="status-badge" data-status={u.status === "disabled" ? "void" : "posted"}>
                      {u.status === "disabled" ? "停用" : "啟用"}
                    </span>
                    {u.mustChangePassword && <span className="shell-empty"> 待改密碼</span>}
                    {u.totpEnabled && <span className="shell-empty"> 兩步驟驗證</span>}
                  </td>
                  <td>
                    {open && d ? (
                      <div className="admin-edit" role="group" aria-label={`編輯 ${u.displayName}`}>
                        <TextField label="顯示名稱" value={d.displayName} error={errors.displayName} required
                          onValueChange={(v) => setEditing({ id: u.id, draft: { ...d, displayName: v } })} />
                        <TextField label="電子郵件" type="email" value={d.email} error={errors.email}
                          onValueChange={(v) => setEditing({ id: u.id, draft: { ...d, email: v } })} />
                        <SelectField label="角色" value={d.roleId} options={roleOptions} error={errors.roleId} required
                          onValueChange={(v) => setEditing({ id: u.id, draft: { ...d, roleId: v } })} />
                        <TextField label="單筆審核上限" inputMode="decimal" placeholder="不限" value={d.approveLimit}
                          error={errors.approveLimit} hint="超過這個金額的單據要由上限更高的人審核；留空表示不限。"
                          onValueChange={(v) => setEditing({ id: u.id, draft: { ...d, approveLimit: v } })} />
                        <label className="backup-toggle">
                          <input type="checkbox" checked={d.canViewSensitive}
                            onChange={(e) => setEditing({ id: u.id, draft: { ...d, canViewSensitive: e.target.checked } })} />
                          可看敏感欄位（完整銀行帳號、身分證號）
                        </label>
                        <label className="backup-toggle">
                          <input type="checkbox" checked={d.active} disabled={isMe}
                            onChange={(e) => setEditing({ id: u.id, draft: { ...d, active: e.target.checked } })} />
                          帳號啟用{isMe ? "（不能停用自己）" : ""}
                        </label>
                        <div className="backup-actions">
                          <button type="button" className="btn btn-primary" disabled={busy} onClick={() => save(u, d)}>儲存</button>
                          <button type="button" className="btn btn-link" onClick={() => setEditing(null)}>取消</button>
                        </div>
                      </div>
                    ) : resetting?.id === u.id ? (
                      <div className="admin-edit" role="group" aria-label={`重設 ${u.displayName} 的密碼`}>
                        <TextField label="臨時密碼" type="password" autoComplete="new-password" value={resetting.password}
                          error={errors.temporaryPassword} hint="對方用它登入後必須立即更改。"
                          onValueChange={(v) => setResetting({ id: u.id, password: v })} />
                        <div className="backup-actions">
                          <button type="button" className="btn btn-primary" disabled={busy} onClick={() => resetPassword(u, resetting.password)}>
                            重設密碼
                          </button>
                          <button type="button" className="btn btn-link" onClick={() => setResetting(null)}>取消</button>
                        </div>
                      </div>
                    ) : (
                      <div className="backup-actions">
                        <button type="button" className="btn btn-secondary" disabled={busy}
                          onClick={() => { setErrors({}); setResetting(null); setEditing({ id: u.id, draft: draftOf(u, cid) }); }}>
                          編輯
                        </button>
                        {!isMe && (
                          <>
                            <button type="button" className="btn btn-link" disabled={busy}
                              onClick={() => { setErrors({}); setEditing(null); setResetting({ id: u.id, password: "" }); }}>
                              重設密碼
                            </button>
                            <button type="button" className="btn btn-link" disabled={busy} onClick={() => unlock(u)}>解除鎖定</button>
                          </>
                        )}
                      </div>
                    )}
                  </td>
                </tr>
              );
            })}
          </tbody>
        </table>
      )}

      {adding ? (
        <form className="card admin-add" onSubmit={(e) => { e.preventDefault(); add(); }} aria-label="新增使用者">
          <h2 className="backup-heading">新增使用者</h2>
          <div className="admin-grid">
            <TextField label="登入帳號" value={form.username} error={errors.username} required autoComplete="off"
              hint="英文字母、數字與 . _ @ -" onValueChange={(v) => setForm({ ...form, username: v })} />
            <TextField label="顯示名稱" value={form.displayName} error={errors.displayName} required
              onValueChange={(v) => setForm({ ...form, displayName: v })} />
            <TextField label="電子郵件" type="email" value={form.email} error={errors.email}
              onValueChange={(v) => setForm({ ...form, email: v })} />
            <TextField label="臨時密碼" type="password" autoComplete="new-password" value={form.password} error={errors.password}
              required hint="對方第一次登入時必須更改。" onValueChange={(v) => setForm({ ...form, password: v })} />
            <SelectField label="角色" value={form.roleId} options={roleOptions} error={errors.roleId} required
              onValueChange={(v) => setForm({ ...form, roleId: v })} />
          </div>
          <div className="backup-actions">
            <button type="submit" className="btn btn-primary" disabled={busy}>新增</button>
            <button type="button" className="btn btn-link" onClick={() => { setAdding(false); setErrors({}); }}>取消</button>
          </div>
        </form>
      ) : (
        <div className="backup-actions">
          <button type="button" className="btn btn-secondary" onClick={() => { setErrors({}); setAdding(true); }}>＋ 新增使用者</button>
        </div>
      )}
    </div>
  );
}
