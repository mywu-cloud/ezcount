import { useCallback, useEffect, useId, useState } from "react";
import { ApiError } from "../../api/http";
import type { Backup, BackupSettings, Company } from "../../api/types";
import { saveBlob } from "../../lib/download";
import { formatRocDateTime } from "../../lib/rocDate";
import { useSession } from "../../session/session";
import { Notice } from "../../ui/Form";
import { ImportBackupForm } from "./ImportBackupForm";
import { checkBackupPassword, formatSize, KIND_LABEL, restoreWarning } from "./model";
import "../journal/journal.css";
import "../quick/quick.css";
import "../receivables/receivables.css";
import "./backup.css";

type Message = { tone: "info" | "success" | "warning" | "danger"; text: string; sandbox?: Company } | null;

const describe = (err: unknown) =>
  err instanceof ApiError
    ? err.status === 403
      ? "只有系統管理員可以管理備份與還原，請洽貴公司的系統管理員。"
      : `${err.title}：${err.detail}`
    : String(err);

interface Props {
  company: Company;
  /** Switches the app to another company (the sandbox made from a backup). */
  onOpenCompany(company: Company): void;
}

/**
 * 備份與還原 (A9): backup password, daily schedule, manual backup, download the encrypted .llbak,
 * restore to a read-only 沙盒帳套 to look around, or restore the real books (a 還原前自動備份
 * is taken first). Sandboxes cannot be backed up, so the page only explains that there.
 */
export function BackupPage({ company, onOpenCompany }: Props) {
  const { call } = useSession();
  const base = `/companies/${company.id}`;
  const ids = useId();
  const [settings, setSettings] = useState<BackupSettings | null>(null);
  const [backups, setBackups] = useState<Backup[]>([]);
  const [message, setMessage] = useState<Message>(null);
  const [busy, setBusy] = useState(false);
  const [editingPassword, setEditingPassword] = useState(false);
  const [password, setPassword] = useState("");
  const [confirm, setConfirm] = useState("");
  const [importing, setImporting] = useState(false);
  const [restoring, setRestoring] = useState<{ id: string; checked: boolean } | null>(null);

  const load = useCallback(() => {
    Promise.all([call<BackupSettings>(`${base}/backup-settings`), call<Backup[]>(`${base}/backups`)]).then(
      ([s, b]) => {
        setSettings(s.data);
        setBackups(b.data);
      },
      (err) => setMessage({ tone: "danger", text: describe(err) }),
    );
  }, [call, base]);

  useEffect(() => {
    if (!company.sandboxOf) load();
  }, [load, company.sandboxOf]);

  async function run(action: () => Promise<Message>) {
    setBusy(true);
    try {
      const result = await action();
      if (result) setMessage(result);
      load();
    } catch (err) {
      setMessage({ tone: "danger", text: describe(err) });
    } finally {
      setBusy(false);
    }
  }

  const savePassword = () => {
    const problem = checkBackupPassword(password, confirm);
    if (problem) {
      setMessage({ tone: "warning", text: problem });
      return;
    }
    void run(async () => {
      await call<BackupSettings>(`${base}/backup-settings`, { method: "PUT", body: { password } });
      setPassword("");
      setConfirm("");
      setEditingPassword(false);
      return { tone: "success", text: "備份密碼已設定。請把密碼記在安全的地方：忘記密碼就無法還原這之後的備份，客服也無法幫你解開。" };
    });
  };

  const setSchedule = (enabled: boolean) =>
    void run(async () => {
      await call<BackupSettings>(`${base}/backup-settings`, { method: "PUT", body: { scheduleEnabled: enabled } });
      return { tone: "success", text: enabled ? "已開啟每日自動備份。" : "已關閉每日自動備份，請記得定期手動備份。" };
    });

  const backupNow = () =>
    void run(async () => {
      const { data } = await call<Backup>(`${base}/backups`, { method: "POST", body: {} });
      return { tone: "success", text: `備份完成：${data.fileName}（${formatSize(data.sizeBytes)}）。` };
    });

  const download = (b: Backup) =>
    void run(async () => {
      const { data } = await call<Blob>(`${base}/backups/${b.id}/file`, { asBlob: true });
      saveBlob(data, b.fileName);
      return { tone: "info", text: `已下載 ${b.fileName}。檔案仍以備份密碼加密，可以放到隨身碟或 NAS 保存。` };
    });

  const toSandbox = (b: Backup) =>
    void run(async () => {
      const { data } = await call<{ sandboxCompanyId: string; name: string }>(`${base}/backups/${b.id}/restore-sandbox`, {
        method: "POST",
        body: {},
      });
      const { data: sandbox } = await call<Company>(`/companies/${data.sandboxCompanyId}`);
      return {
        tone: "success",
        text: `已把 ${formatRocDateTime(b.createdAt)} 的備份還原到沙盒帳套「${data.name}」。沙盒是唯讀的，正式帳套不受影響。`,
        sandbox,
      };
    });

  const restore = (b: Backup) =>
    void run(async () => {
      await call(`${base}/backups/${b.id}/restore`, { method: "POST", body: { confirm: true } });
      setRestoring(null);
      return {
        tone: "success",
        text: `已用 ${formatRocDateTime(b.createdAt)} 的備份還原正式帳套。還原前的資料另存為一份「還原前自動備份」，列在下方清單。`,
      };
    });

  if (company.sandboxOf) {
    return (
      <div className="ar-page">
        <h1 className="shell-title">備份與還原</h1>
        <Notice tone="info">這是從備份還原出來的沙盒帳套，只能查看，不能備份或還原。請回到正式帳套操作。</Notice>
      </div>
    );
  }

  return (
    <div className="ar-page backup-page">
      <h1 className="shell-title">備份與還原</h1>
      <p className="shell-empty">
        備份檔以你設定的備份密碼加密，可以下載到隨身碟或 NAS 另外保存；在別台電腦用「從檔案還原」加上備份密碼就能取回。想確認某份備份的內容，先「還原到沙盒」查看；確定要回到那個時間點，再用「正式還原」。
      </p>
      {message && (
        <Notice tone={message.tone}>
          {message.text}
          {message.sandbox && (
            <>
              {" "}
              <button type="button" className="btn btn-link" onClick={() => onOpenCompany(message.sandbox!)}>
                開啟沙盒帳套
              </button>
            </>
          )}
        </Notice>
      )}

      {settings && (
        <section className="backup-settings" aria-labelledby={`${ids}-settings`}>
          <h2 id={`${ids}-settings`} className="backup-heading">備份設定</h2>
          <dl className="backup-facts">
            <dt>備份密碼</dt>
            <dd>{settings.passwordSet ? "已設定" : "尚未設定（設定後才能備份）"}</dd>
            <dt>最近一次備份</dt>
            <dd>{settings.lastBackupAt ? formatRocDateTime(settings.lastBackupAt) : "還沒有備份"}</dd>
            <dt>備份資料夾</dt>
            <dd className="backup-folder">{settings.folder}</dd>
          </dl>

          {editingPassword || !settings.passwordSet ? (
            <form
              className="backup-password"
              onSubmit={(e) => {
                e.preventDefault();
                savePassword();
              }}
            >
              <label htmlFor={`${ids}-pw`}>{settings.passwordSet ? "新的備份密碼" : "備份密碼"}</label>
              <input
                id={`${ids}-pw`}
                className="input"
                type="password"
                autoComplete="new-password"
                value={password}
                onChange={(e) => setPassword(e.target.value)}
              />
              <label htmlFor={`${ids}-pw2`}>再輸入一次</label>
              <input
                id={`${ids}-pw2`}
                className="input"
                type="password"
                autoComplete="new-password"
                value={confirm}
                onChange={(e) => setConfirm(e.target.value)}
              />
              <p className="shell-empty">
                至少 8 個字元。更換密碼只影響之後的備份，之前的備份仍用當時的密碼還原，請一併保存。
              </p>
              <div className="backup-actions">
                <button type="submit" className="btn btn-primary" disabled={busy}>儲存備份密碼</button>
                {settings.passwordSet && (
                  <button type="button" className="btn btn-link" onClick={() => setEditingPassword(false)}>取消</button>
                )}
              </div>
            </form>
          ) : (
            <div className="backup-actions">
              <button type="button" className="btn btn-primary" disabled={busy} onClick={backupNow}>立即備份</button>
              <button type="button" className="btn btn-secondary" disabled={busy} onClick={() => setEditingPassword(true)}>
                更換備份密碼
              </button>
              <label className="backup-toggle">
                <input
                  type="checkbox"
                  checked={settings.scheduleEnabled}
                  disabled={busy}
                  onChange={(e) => setSchedule(e.target.checked)}
                />
                每天自動備份（保留 30 天，另每月留 1 份）
              </label>
            </div>
          )}
        </section>
      )}

      {settings && (
        <section aria-labelledby={`${ids}-list`}>
          <h2 id={`${ids}-list`} className="backup-heading">備份清單</h2>
          {backups.length === 0 ? (
            <p className="shell-empty">還沒有備份。</p>
          ) : (
            <table className="journal-table" aria-label="備份清單">
              <thead>
                <tr>
                  <th scope="col">時間</th>
                  <th scope="col">種類</th>
                  <th scope="col">大小</th>
                  <th scope="col">程式版本</th>
                  <th scope="col"><span className="visually-hidden">操作</span></th>
                </tr>
              </thead>
              <tbody>
                {backups.map((b) => {
                  const when = formatRocDateTime(b.createdAt);
                  const confirming = restoring?.id === b.id;
                  return (
                    <tr key={b.id}>
                      <th scope="row">{when}</th>
                      <td>{KIND_LABEL[b.kind]}</td>
                      <td>{formatSize(b.sizeBytes)}</td>
                      <td>{b.appVersion}</td>
                      <td>
                        {confirming ? (
                          <div className="backup-confirm" role="group" aria-label={`正式還原 ${when}`}>
                            <p>{restoreWarning(when, company.name)}</p>
                            <label className="backup-toggle">
                              <input
                                type="checkbox"
                                checked={restoring.checked}
                                onChange={(e) => setRestoring({ id: b.id, checked: e.target.checked })}
                              />
                              我了解目前的資料會被取代
                            </label>
                            <div className="backup-actions">
                              <button
                                type="button"
                                className="btn btn-danger"
                                disabled={busy || !restoring.checked}
                                onClick={() => restore(b)}
                              >
                                確定還原
                              </button>
                              <button type="button" className="btn btn-link" onClick={() => setRestoring(null)}>取消</button>
                            </div>
                          </div>
                        ) : (
                          <div className="backup-actions">
                            <button type="button" className="btn btn-secondary" disabled={busy} onClick={() => toSandbox(b)}>
                              還原到沙盒
                            </button>
                            <button type="button" className="btn btn-link" disabled={busy} onClick={() => download(b)}>
                              下載
                            </button>
                            <button
                              type="button"
                              className="btn btn-link"
                              disabled={busy}
                              onClick={() => setRestoring({ id: b.id, checked: false })}
                            >
                              正式還原
                            </button>
                          </div>
                        )}
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          )}
        </section>
      )}

      {settings && (
        <section aria-labelledby={`${ids}-import`}>
          <h2 id={`${ids}-import`} className="backup-heading">從檔案還原</h2>
          <p className="shell-empty">
            把在其他電腦下載的備份檔加進上面的清單，再用「還原到沙盒」查看或「正式還原」。需要建立那份備份時的備份密碼。
          </p>
          {importing ? (
            <ImportBackupForm<{ backup: Backup; sourceCompany: string | null }>
              url={`${base}/backups/import`}
              submitLabel="加入備份清單"
              onDone={(r) => {
                setImporting(false);
                setMessage({
                  tone: "success",
                  text:
                    `已加入 ${formatRocDateTime(r.backup.createdAt)} 的備份` +
                    (r.sourceCompany ? `（來自「${r.sourceCompany}」）` : "") +
                    (r.sourceCompany && r.sourceCompany !== company.name ? "。注意：這份備份不是這家公司的資料，正式還原會以它取代「" + company.name + "」目前的帳。" : "。") +
                    "建議先「還原到沙盒」確認內容。",
                });
                load();
              }}
            />
          ) : (
            <div className="backup-actions">
              <button type="button" className="btn btn-secondary" onClick={() => setImporting(true)}>選擇備份檔…</button>
            </div>
          )}
        </section>
      )}
    </div>
  );
}
