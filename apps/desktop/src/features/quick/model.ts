import Decimal from "decimal.js";
import type { MappedAccount, PaymentMethod, QuickEntryKind, QuickEntrySetup } from "../../api/types";

/**
 * 分錄預覽 for the card — the same mapping as the server's QuickEntryRules.Plan
 * (06-taiwan-compliance.md): 支出＝借類別／貸付款；收入＝借收款／貸類別；轉帳＝借轉入／貸轉出.
 * The server decides; this only shows what it will do.
 */
export interface Preview {
  debit: MappedAccount | null;
  credit: MappedAccount | null;
}

export function preview(setup: QuickEntrySetup, kind: QuickEntryKind, category: string | null, method: PaymentMethod | null, to: PaymentMethod | null): Preview {
  const pm = (m: PaymentMethod | null) => setup.paymentMethods.find((x) => x.method === m) ?? null;
  if (kind === "transfer") {
    // In a transfer a credit card is the card payable being paid off.
    return { debit: pm(to)?.paying ?? null, credit: pm(method)?.paying ?? null };
  }
  const cat = setup.categories.find((c) => c.code === category && c.kind === kind)?.account ?? null;
  return kind === "expense" ? { debit: cat, credit: pm(method)?.paying ?? null } : { debit: pm(method)?.receiving ?? null, credit: cat };
}

/** 數字鍵盤: digits, 00 and ⌫ on the amount as typed (at most 2 decimals, no leading zeros). */
export function keypad(current: string, key: string): string {
  if (key === "⌫") return current.slice(0, -1);
  const next = current === "0" && key !== "." ? key.replace(/^0+/, "") || "0" : current + key;
  if (!/^\d*(\.\d{0,2})?$/.test(next)) return current;
  if (next.replace(".", "").length > 13) return current;
  return next;
}

/** "25000" → "25000.00"; null when not a positive amount. */
export function toAmount(typed: string): string | null {
  const s = typed.replace(/,/g, "").trim();
  if (!/^\d+(\.\d{1,2})?$/.test(s)) return null;
  const d = new Decimal(s);
  return d.isZero() ? null : d.toFixed(2);
}

/** 發票號碼: AB12345678 (2 letters + 8 digits); the server normalises and checks again. */
export const isInvoiceNo = (s: string) => /^[A-Za-z]{2}-?\d{8}$/.test(s.trim());
