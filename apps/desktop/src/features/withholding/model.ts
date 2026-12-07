import type { CodeName, IncomeType, WithholdingCodes } from "../../api/types";

/** How 第 11 欄 of the 扣繳憑單 is entered for each income type (docs/specs/withholding-u8-114.md). */
export type DetailField =
  | { kind: "select"; label: string; options: CodeName[]; hint: string }
  | { kind: "text"; label: string; required: boolean; maxLength: number; hint: string };

export function detailField(type: IncomeType, codes: WithholdingCodes | null): DetailField {
  switch (type) {
    case "professional":
      return { kind: "select", label: "業別代號", options: codes?.professionalKinds ?? [], hint: "執行業務者的業別，申報扣繳憑單時需要。" };
    case "royalty":
      return { kind: "select", label: "必要費用別", options: codes?.royaltyKinds ?? [], hint: "出版社等代為出版選 98，作者自行出版選 99。" };
    case "other":
      return { kind: "select", label: "給付項目", options: codes?.otherIncomeKinds ?? [], hint: "其他所得的給付項目，申報扣繳憑單時需要。" };
    case "rent":
      return { kind: "text", label: "房屋稅籍編號", required: true, maxLength: 12, hint: "12 碼，在房屋稅單上，例如 A01010000001。" };
    default:
      return { kind: "text", label: "所得人代號（選填）", required: false, maxLength: 12, hint: "例如員工編號，最多 12 個英文字母或數字。" };
  }
}

/** Same checks as WithholdingCodes.CheckDetailCode on the server; the server has the last word. */
export function checkDetailCode(type: IncomeType, code: string, codes: WithholdingCodes | null): string | undefined {
  const c = code.trim().toUpperCase();
  const field = detailField(type, codes);
  if (field.kind === "select") {
    if (!c) return `請選擇${field.label}。`;
    if (field.options.length && !field.options.some((o) => o.code === c) && type !== "professional") return `請從清單選擇${field.label}。`;
    return undefined;
  }
  if (type === "rent") return /^[A-Z][A-Z0-9]{4}\d{7}$/.test(c) ? undefined : "房屋稅籍編號是 12 碼：第 1 碼英文字母、2～5 碼英文或數字、其餘為數字。";
  return c === "" || /^[A-Z0-9]{1,12}$/.test(c) ? undefined : "所得人代號最多 12 個英文字母或數字。";
}

/** "22099131.115.U8": the media file name for the filer and payment year. */
export const mediaFileName = (taxId: string, year: number) => `${taxId}.${String(year - 1911).padStart(3, "0")}.U8`;

export const ISSUE_METHODS = [
  { value: "electronic", label: "電子憑單" },
  { value: "paper", label: "紙本憑單" },
  { value: "not_required", label: "免填發" },
] as const;
