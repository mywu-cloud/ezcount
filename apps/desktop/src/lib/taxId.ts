/**
 * 統一編號 hint on the client (the API checks again). Same rule as the server
 * (LittleLedger.Core.Validation.TaxIdValidator) and the wording of 05-ui-spec.md.
 */
const WEIGHTS = [1, 2, 1, 2, 1, 2, 4, 1];

export function isValidTaxId(taxId: string): boolean {
  if (!/^\d{8}$/.test(taxId)) return false;
  let sum = 0;
  for (let i = 0; i < 8; i++) {
    const product = Number(taxId[i]) * WEIGHTS[i];
    let digits = Math.floor(product / 10) + (product % 10);
    if (digits >= 10) digits = Math.floor(digits / 10) + (digits % 10);
    sum += digits;
  }
  return sum % 5 === 0 || (taxId[6] === "7" && (sum - 1) % 5 === 0);
}

/** Error message to show, or null when the value is acceptable (empty = not entered). */
export function taxIdError(input: string): string | null {
  const s = input.trim();
  if (s === "") return null;
  if (!/^\d+$/.test(s)) return "統一編號只能輸入數字。";
  if (s.length !== 8) return s.length < 8 ? `統一編號應為 8 碼數字，目前只有 ${s.length} 碼` : `統一編號應為 8 碼數字，目前有 ${s.length} 碼`;
  if (!isValidTaxId(s)) return "統一編號檢查碼不正確，請對照營業登記資料重新輸入。";
  return null;
}
