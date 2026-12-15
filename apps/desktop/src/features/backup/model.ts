import type { BackupKind } from "../../api/types";

export const KIND_LABEL: Record<BackupKind, string> = {
  manual: "手動",
  scheduled: "每日排程",
  pre_restore: "還原前自動備份",
  imported: "從檔案匯入",
};

/** 1.2 MB style sizes; backups are small, so KB and MB are enough. */
export function formatSize(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(bytes < 10 * 1024 ? 1 : 0)} KB`;
  return `${(bytes / 1024 / 1024).toFixed(1)} MB`;
}

/**
 * Checks done before sending the backup password; the server checks the policy again
 * (AccountPolicy). Returns the message to show, or null when it can be sent.
 */
export function checkBackupPassword(password: string, confirm: string): string | null {
  if (password.length === 0) return "請輸入備份密碼。";
  if (password.length < 8) return "備份密碼至少 8 個字元。";
  if (password !== confirm) return "兩次輸入的備份密碼不一致。";
  return null;
}

/** What 正式還原 must spell out before the person confirms (07-tasks A9, 05-ui-spec). */
export function restoreWarning(createdAtText: string, companyName: string): string {
  return `「${companyName}」目前的帳套資料會被 ${createdAtText} 的備份取代，之後新增或修改的資料都會不見。還原前系統會先自動備份目前的資料，萬一還原錯了，可以再用那份「還原前自動備份」復原。`;
}
