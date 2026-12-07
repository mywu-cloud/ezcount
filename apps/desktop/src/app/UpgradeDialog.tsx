import { useEffect, useRef, useState } from "react";
import { ApiError } from "../api/http";
import type { TrialStatus } from "../api/trial";
import type { Edition, LicenseStatus } from "../api/types";
import { formatRoc } from "../lib/rocDate";
import { useSession } from "../session/session";
import { Notice } from "../ui/Form";
import "./UpgradeDialog.css";

export const EDITION_LABEL: Record<Edition, string> = {
  trial: "試用版",
  personal: "個人版",
  business: "商務版",
  pro: "專業版",
};

/** What the dialog says about the trial (01-product-and-trial.md 升級對話框). */
export function upgradeSummary(status: TrialStatus | null): string {
  if (!status || status.limit === null) return "正式版不限交易筆數。";
  return status.full
    ? `試用版最多可建立 ${status.limit} 筆交易紀錄，目前已用 ${status.used} 筆，已達上限。`
    : `試用版可建立 ${status.limit} 筆交易紀錄，目前已用 ${status.used} 筆，還可以新增 ${status.remaining ?? 0} 筆。`;
}

interface Props {
  status: TrialStatus | null;
  onClose: () => void;
  /** After a licence is imported; the shell reloads the trial status. */
  onActivated: (license: LicenseStatus) => void;
}

/**
 * 升級為正式版 (T3): the limit, that data is kept, what the licensed editions add, and importing the
 * licence file (T2). Only administrators can import; others are told whom to ask. A modal
 * <dialog>: focus stays inside, Esc or 「稍後再說」 closes it.
 */
export function UpgradeDialog({ status, onClose, onActivated }: Props) {
  const { call } = useSession();
  const dialog = useRef<HTMLDialogElement>(null);
  const input = useRef<HTMLInputElement>(null);
  const [canImport, setCanImport] = useState<boolean | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [done, setDone] = useState<LicenseStatus | null>(null);

  useEffect(() => {
    const d = dialog.current;
    if (d && !d.open) {
      if (typeof d.showModal === "function") d.showModal();
      else d.setAttribute("open", "");
    }
  }, []);

  useEffect(() => {
    // GET /license needs the system right that importing needs, so it tells us whether to offer it.
    call<LicenseStatus>("/license").then(
      () => setCanImport(true),
      (err) => setCanImport(err instanceof ApiError && err.status === 403 ? false : true),
    );
  }, [call]);

  const importFile = async (file: File | undefined) => {
    if (!file) return;
    setBusy(true);
    setError(null);
    const form = new FormData();
    form.append("file", file, file.name);
    try {
      const { data } = await call<LicenseStatus>("/license/activate", { form });
      setDone(data);
      onActivated(data);
    } catch (err) {
      setError(err instanceof ApiError ? `${err.title}：${err.detail}` : String(err));
    } finally {
      setBusy(false);
    }
  };

  return (
    <dialog
      ref={dialog}
      className="upgrade-dialog"
      aria-labelledby="upgrade-title"
      onCancel={(e) => {
        e.preventDefault();
        onClose();
      }}
    >
      <h2 id="upgrade-title" className="upgrade-title">升級為正式版</h2>
      {done ? (
        <>
          <Notice tone="success">
            已升級為{EDITION_LABEL[done.edition]}
            {done.licensee ? `（授權給 ${done.licensee}）` : ""}，交易筆數不再限制。
            {done.expiresAt ? `授權到 ${formatRoc(done.expiresAt)}。` : ""}
          </Notice>
          <div className="upgrade-actions">
            <button type="button" className="btn btn-primary" autoFocus onClick={onClose}>開始使用</button>
          </div>
        </>
      ) : (
        <>
          <p className="upgrade-lead">{upgradeSummary(status)}</p>
          <p>
            <strong>您的資料不會遺失。</strong>
            升級後，現有的記錄、附件與設定都原樣保留，不需要匯出或重新輸入。
          </p>
          <h3 className="upgrade-subtitle">正式版可以</h3>
          <ul className="upgrade-list">
            <li>不限交易筆數，可建立多個公司帳套</li>
            <li>多人在區域網路共用同一套帳</li>
            <li>使用更多模組：進銷存、電子發票、薪資</li>
          </ul>
          <h3 className="upgrade-subtitle">已經購買了嗎？</h3>
          {canImport === false ? (
            <p>只有系統管理員可以啟用正式版，請洽貴公司的系統管理員。</p>
          ) : (
            <div className="upgrade-import">
              <p>匯入我們寄給您的授權檔（副檔名 .lllic）即可立即升級。輸入序號線上啟用將於正式發行時開放。</p>
              <button type="button" className="btn btn-primary" disabled={busy || canImport === null} onClick={() => input.current?.click()}>
                {busy ? "匯入中…" : "匯入授權檔"}
              </button>
              <input
                ref={input}
                type="file"
                accept=".lllic"
                hidden
                aria-label="選擇授權檔"
                onChange={(e) => {
                  void importFile(e.target.files?.[0]);
                  e.target.value = "";
                }}
              />
            </div>
          )}
          {error && <Notice tone="danger">{error}</Notice>}
          <div className="upgrade-actions">
            <button type="button" className="btn btn-secondary" autoFocus onClick={onClose}>稍後再說</button>
          </div>
        </>
      )}
    </dialog>
  );
}
