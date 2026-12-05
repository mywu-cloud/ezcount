import type { ChartTemplate, OrgType, VatType } from "../../api/types";

/**
 * 「儲存並稍後繼續」: wizard progress kept on this computer. Holds no passwords or tokens;
 * resuming needs the administrator to sign in again.
 */
export interface CompanyForm {
  name: string;
  shortName: string;
  orgType: OrgType;
  taxId: string;
  taxRegNo: string;
  ownerName: string;
  phone: string;
  address: string;
}

export interface SettingsForm {
  vatType: VatType;
  fiscalStartMonth: string;
  /** As typed (民國 115/01 or 2026-01). */
  startMonth: string;
  singleUser: "" | "yes" | "no";
}

export interface CreatedUser {
  id: string;
  username: string;
  displayName: string;
}

export interface WizardProgress {
  step: number;
  userId: string | null;
  company: CompanyForm;
  settings: SettingsForm;
  companyId: string | null;
  companyVersion: number | null;
  template: ChartTemplate | null;
  templateImported: boolean;
  opening: "todo" | "done" | "skipped";
  openingNote: string | null;
  users: CreatedUser[];
}

export const STEPS = [
  "安裝並選模式",
  "建立系統管理員",
  "建立公司行號",
  "會計基本設定",
  "版本與科目表",
  "期初開帳",
  "建立使用者",
  "指派資料範圍",
] as const;

const KEY = "littleledger.setup.v1";

export function newProgress(today: Date = new Date()): WizardProgress {
  const rocYear = today.getFullYear() - 1911;
  return {
    step: 1,
    userId: null,
    company: { name: "", shortName: "", orgType: "company", taxId: "", taxRegNo: "", ownerName: "", phone: "", address: "" },
    settings: {
      vatType: "general_401",
      fiscalStartMonth: "1",
      startMonth: `${rocYear}/${String(today.getMonth() + 1).padStart(2, "0")}`,
      singleUser: "",
    },
    companyId: null,
    companyVersion: null,
    template: null,
    templateImported: false,
    opening: "todo",
    openingNote: null,
    users: [],
  };
}

export function loadProgress(): WizardProgress | null {
  try {
    const raw = globalThis.localStorage?.getItem(KEY);
    if (!raw) return null;
    const parsed = JSON.parse(raw) as WizardProgress;
    return typeof parsed.step === "number" ? { ...newProgress(), ...parsed } : null;
  } catch {
    return null;
  }
}

export function saveProgress(progress: WizardProgress) {
  try {
    globalThis.localStorage?.setItem(KEY, JSON.stringify(progress));
  } catch {
    // Storage can be unavailable; the wizard still works, only resuming is lost.
  }
}

export function clearProgress() {
  try {
    globalThis.localStorage?.removeItem(KEY);
  } catch {
    // ignore
  }
}
