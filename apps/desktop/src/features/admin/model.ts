import type { AuditEntry, Permission, PermissionAction } from "../../api/types";

/** Same order and names as Core.Domain.Modules (05-ui-spec 預設角色與權限矩陣). */
export const MODULES: { id: string; label: string }[] = [
  { id: "gl", label: "總帳傳票" },
  { id: "cashbook", label: "收支記帳" },
  { id: "sales", label: "銷售與應收" },
  { id: "purchase", label: "採購與應付" },
  { id: "inventory", label: "庫存" },
  { id: "einvoice", label: "電子發票" },
  { id: "payroll", label: "薪資人事" },
  { id: "report", label: "報表" },
  { id: "system", label: "系統管理" },
];

export const ACTIONS: { id: PermissionAction; label: string }[] = [
  { id: "view", label: "查詢" },
  { id: "create", label: "新增" },
  { id: "update", label: "修改" },
  { id: "delete", label: "刪除" },
  { id: "approve", label: "審核" },
  { id: "post", label: "過帳" },
  { id: "export", label: "匯出" },
];

export const permKey = (p: Permission) => `${p.module}.${p.action}`;

export function toSet(permissions: Permission[] | undefined): Set<string> {
  return new Set((permissions ?? []).map(permKey));
}

/** Back to the API's list, in matrix order. */
export function fromSet(set: Set<string>): Permission[] {
  const list: Permission[] = [];
  for (const m of MODULES) for (const a of ACTIONS) if (set.has(`${m.id}.${a.id}`)) list.push({ module: m.id, action: a.id });
  return list;
}

export function toggle(set: Set<string>, key: string, on: boolean): Set<string> {
  const next = new Set(set);
  if (on) next.add(key);
  else next.delete(key);
  return next;
}

/** A whole row on or off (勾整列). Any action other than 查詢 needs 查詢, so 查詢 stays with the others. */
export function setRow(set: Set<string>, module: string, on: boolean): Set<string> {
  const next = new Set(set);
  for (const a of ACTIONS) {
    if (on) next.add(`${module}.${a.id}`);
    else next.delete(`${module}.${a.id}`);
  }
  return next;
}

export function sameSet(a: Set<string>, b: Set<string>): boolean {
  return a.size === b.size && [...a].every((k) => b.has(k));
}

export const LOGIN_ACTIONS = ["login", "login_failed", "logout", "account_locked"];

const ACTION_LABEL: Record<string, string> = {
  create: "新增",
  update: "修改",
  delete: "刪除",
  post: "過帳",
  void: "作廢",
  close: "關帳",
  reopen: "反關帳",
  export: "匯出",
  import: "匯入",
  import_template: "匯入範本",
  match: "配對",
  unmatch: "取消配對",
  login: "登入",
  login_failed: "登入失敗",
  logout: "登出",
  account_locked: "帳號鎖定",
  unlock: "解除鎖定",
  change_password: "變更密碼",
  reset_password: "重設密碼",
  totp_enable: "啟用兩步驟驗證",
  totp_disable: "停用兩步驟驗證",
  session_revoked: "登入工作階段失效",
  backup: "備份",
  restore: "正式還原",
  restore_sandbox: "還原到沙盒",
  license_activated: "匯入授權",
};

const ENTITY_LABEL: Record<string, string> = {
  user: "使用者",
  user_company_role: "使用者角色",
  role: "角色",
  company: "公司",
  account: "會計科目",
  accounts: "會計科目",
  journal_entry: "傳票",
  journal_template: "常用分錄",
  document: "單據",
  partner: "客戶與廠商",
  bank_account: "銀行帳戶",
  bank_statement: "銀行對帳單",
  bank_statement_line: "對帳單明細",
  attachment: "附件",
  period: "會計期間",
  report: "報表",
  backup: "備份",
  backup_settings: "備份設定",
  tax_params: "法規參數",
  withholding_media: "扣繳媒體檔",
  license: "授權",
  auth_session: "登入工作階段",
};

export const actionLabel = (a: string) => ACTION_LABEL[a] ?? a;
export const entityLabel = (e: string) => ENTITY_LABEL[e] ?? e;

/** Entities offered in the 稽核日誌 filter, in menu order. */
export const ENTITY_FILTERS = Object.entries(ENTITY_LABEL)
  .filter(([k]) => k !== "accounts")
  .map(([value, label]) => ({ value, label }));

/** 登入紀錄 one-liner: why a login failed, which device. */
export function loginDetail(e: AuditEntry): string {
  const after = (e.after ?? {}) as { reason?: string; device?: string; username?: string; method?: string };
  const reasons: Record<string, string> = {
    unknown_user: "帳號不存在",
    wrong_password: "密碼錯誤",
    locked: "帳號鎖定中",
    disabled: "帳號已停用",
    expired: "帳號已到期",
    wrong_totp: "驗證碼錯誤",
    wrong_current_password: "變更密碼時目前密碼錯誤",
  };
  const parts: string[] = [];
  if (after.username && !e.username) parts.push(`輸入帳號 ${after.username}`);
  if (after.reason) parts.push(reasons[after.reason] ?? after.reason);
  if (after.method === "totp") parts.push("兩步驟驗證");
  return parts.join("，");
}

/** Readable JSON for the 變更前／變更後 details. */
export function pretty(value: unknown): string {
  if (value === null || value === undefined) return "（無）";
  return JSON.stringify(value, null, 2);
}
