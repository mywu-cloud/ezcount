import { useEffect, useState } from "react";
import { ApiError } from "../../api/http";
import type { Company, Role } from "../../api/types";
import { useSession } from "../../session/session";
import { Notice, TextField } from "../../ui/Form";
import { ACTIONS, fromSet, MODULES, sameSet, setRow, toggle, toSet } from "./model";

type Message = { tone: "info" | "success" | "warning" | "danger"; text: string } | null;

const describe = (err: unknown) => (err instanceof ApiError ? `${err.title}：${err.detail}` : String(err));

interface Props {
  company: Company;
  roles: Role[];
  onRolesChanged(): void;
}

/**
 * 角色與權限 tab: role list on the left, module × action matrix on the right. The 7 預設角色 are
 * read-only (BUILTIN_ROLE_READONLY); to adjust one, copy it into a 自訂角色. Also the company's
 * 職能分離 switch (建立者不得審核自己的單據).
 */
export function RolesTab({ company, roles, onRolesChanged }: Props) {
  const { call } = useSession();
  const [selectedId, setSelectedId] = useState<string | null>(roles[0]?.id ?? null);
  const selected = roles.find((r) => r.id === selectedId) ?? roles[0];
  const [matrix, setMatrix] = useState<Set<string>>(() => toSet(selected?.permissions));
  const [copyName, setCopyName] = useState<string | null>(null);
  const [nameError, setNameError] = useState<string | null>(null);
  const [message, setMessage] = useState<Message>(null);
  const [busy, setBusy] = useState(false);
  const [sod, setSod] = useState(company.enforceSeparationOfDuties);

  // The company passed in may be stale (the switch below changes it), so read the current value.
  useEffect(() => {
    call<Company>(`/companies/${company.id}`).then(({ data }) => setSod(data.enforceSeparationOfDuties), () => undefined);
  }, [call, company.id]);

  useEffect(() => {
    setMatrix(toSet(selected?.permissions));
    setCopyName(null);
    setNameError(null);
  }, [selected?.id, selected?.version]);

  if (!selected) return null;
  const dirty = !selected.isBuiltin && !sameSet(matrix, toSet(selected.permissions));

  async function run(action: () => Promise<string>): Promise<boolean> {
    setBusy(true);
    try {
      setMessage({ tone: "success", text: await action() });
      return true;
    } catch (err) {
      if (err instanceof ApiError && err.field("name")) setNameError(err.field("name") ?? null);
      else setMessage({ tone: "danger", text: describe(err) });
      return false;
    } finally {
      setBusy(false);
    }
  }

  const save = () =>
    void run(async () => {
      await call(`/roles/${selected.id}/permissions`, {
        method: "PUT",
        ifMatch: `"${selected.version}"`,
        body: { permissions: fromSet(matrix) },
      });
      onRolesChanged();
      return `已更新「${selected.name}」的權限，使用這個角色的人下一次操作就會套用。`;
    });

  const copy = (name: string) => {
    if (!name.trim()) {
      setNameError("請輸入角色名稱。");
      return;
    }
    void run(async () => {
      const { data } = await call<Role>("/roles", {
        body: {
          name: name.trim(),
          description: selected.isBuiltin ? `以「${selected.name}」為範本` : "",
          permissions: fromSet(matrix),
        },
      });
      onRolesChanged();
      setSelectedId(data.id);
      return `已新增自訂角色「${data.name}」，可以調整權限後儲存，再到「使用者」指派。`;
    });
  };

  // Optimistic: the box changes at once and goes back if the server refuses.
  const setSeparation = (on: boolean) => {
    setSod(on);
    void run(async () => {
      const { data: c, etag } = await call<Company>(`/companies/${company.id}`);
      await call(`/companies/${company.id}`, {
        method: "PUT",
        ifMatch: etag ?? `"${c.version}"`,
        body: {
          name: c.name,
          shortName: c.shortName,
          taxId: c.taxId,
          taxRegNo: c.taxRegNo,
          orgType: c.orgType,
          vatType: c.vatType,
          ownerName: c.ownerName,
          phone: c.phone,
          address: c.address,
          fiscalStartMonth: c.fiscalStartMonth,
          startPeriod: c.startPeriod,
          enforceSeparationOfDuties: on,
        },
      });
      return on ? "已開啟職能分離：建立單據的人不能審核自己的單據。" : "已關閉職能分離：只有一兩個人記帳時，建立者可以自己審核（仍受單筆審核上限限制）。";
    }).then((ok) => {
      if (!ok) setSod(!on);
    });
  };

  return (
    <div className="admin-tab">
      {message && <Notice tone={message.tone}>{message.text}</Notice>}
      <label className="backup-toggle">
        <input type="checkbox" checked={sod} disabled={busy} onChange={(e) => setSeparation(e.target.checked)} />
        職能分離：建立單據的人不能審核自己的單據（{company.shortName}）
      </label>

      <div className="admin-roles">
        <nav aria-label="角色清單">
          <ul className="admin-role-list">
            {roles.map((r) => (
              <li key={r.id}>
                <button
                  type="button"
                  className="shell-menu-item"
                  aria-current={r.id === selected.id ? "true" : undefined}
                  onClick={() => setSelectedId(r.id)}
                >
                  {r.name}
                  <span className="shell-empty">{r.isBuiltin ? "預設" : "自訂"}</span>
                </button>
              </li>
            ))}
          </ul>
          <button type="button" className="btn btn-link" onClick={() => { setMatrix(new Set(["report.view"])); setCopyName(""); }}>
            ＋ 新增空白角色
          </button>
        </nav>

        <section aria-labelledby="admin-role-title">
          <h2 id="admin-role-title" className="backup-heading">{selected.name}</h2>
          {selected.description && <p className="shell-empty">{selected.description}</p>}
          {selected.isBuiltin && (
            <Notice tone="info">預設角色的權限固定不變。要調整時，請「以此角色為範本新增」自訂角色。</Notice>
          )}
          <table className="journal-table admin-matrix" aria-label={`${selected.name} 的權限`}>
            <thead>
              <tr>
                <th scope="col">功能</th>
                {ACTIONS.map((a) => (
                  <th scope="col" key={a.id}>{a.label}</th>
                ))}
                {!selected.isBuiltin && <th scope="col"><span className="visually-hidden">整列</span></th>}
              </tr>
            </thead>
            <tbody>
              {MODULES.map((m) => {
                const readOnly = selected.isBuiltin && copyName === null;
                return (
                  <tr key={m.id}>
                    <th scope="row">{m.label}</th>
                    {ACTIONS.map((a) => {
                      const key = `${m.id}.${a.id}`;
                      return (
                        <td key={a.id} className="admin-cell">
                          <input
                            type="checkbox"
                            aria-label={`${m.label} ${a.label}`}
                            checked={matrix.has(key)}
                            disabled={readOnly}
                            onChange={(e) => setMatrix(toggle(matrix, key, e.target.checked))}
                          />
                        </td>
                      );
                    })}
                    {!selected.isBuiltin && (
                      <td>
                        <button type="button" className="btn btn-link" onClick={() => setMatrix(setRow(matrix, m.id, !ACTIONS.every((a) => matrix.has(`${m.id}.${a.id}`))))}>
                          {ACTIONS.every((a) => matrix.has(`${m.id}.${a.id}`)) ? "全不選" : "全選"}
                        </button>
                      </td>
                    )}
                  </tr>
                );
              })}
            </tbody>
          </table>
          <p className="shell-empty">「系統管理」的修改權限可以管理使用者、角色、備份與公司資料；每家公司至少要保留一位有這個權限的啟用使用者。</p>

          {copyName !== null ? (
            <form className="admin-copy" onSubmit={(e) => { e.preventDefault(); copy(copyName); }}>
              <TextField label="新角色名稱" value={copyName} error={nameError} required autoFocus
                onValueChange={(v) => { setCopyName(v); setNameError(null); }} />
              <div className="backup-actions">
                <button type="submit" className="btn btn-primary" disabled={busy}>新增角色</button>
                <button type="button" className="btn btn-link" onClick={() => { setCopyName(null); setMatrix(toSet(selected.permissions)); }}>取消</button>
              </div>
            </form>
          ) : (
            <div className="backup-actions">
              {!selected.isBuiltin && (
                <button type="button" className="btn btn-primary" disabled={busy || !dirty} onClick={save}>儲存權限</button>
              )}
              <button type="button" className="btn btn-secondary" disabled={busy || dirty} onClick={() => setCopyName(selected.isBuiltin ? `${selected.name}（自訂）` : "")}>
                以此角色為範本新增
              </button>
            </div>
          )}
        </section>
      </div>
    </div>
  );
}
