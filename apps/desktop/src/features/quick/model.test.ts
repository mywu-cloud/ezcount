import type { QuickEntrySetup } from "../../api/types";
import { isInvoiceNo, keypad, preview, toAmount } from "./model";

const acct = (name: string, code: string | null) => ({ accountId: code ? `id-${code}` : null, accountName: name, accountCode: code });
const setup: QuickEntrySetup = {
  categories: [
    { code: "rent", kind: "expense", label: "店面租金", account: acct("租金支出", "6252") },
    { code: "sales", kind: "income", label: "銷貨收入", account: acct("銷貨收入", "4111") },
  ],
  paymentMethods: [
    { method: "cash", label: "現金", paying: acct("現金", "1111"), receiving: acct("現金", "1111") },
    { method: "bank", label: "銀行存款", paying: acct("銀行存款", "1113"), receiving: acct("銀行存款", "1113") },
    { method: "credit_card", label: "信用卡", paying: acct("應付帳款－信用卡", "2142"), receiving: acct("應收帳款－信用卡", "1142") },
  ],
};

describe("簡易記帳", () => {
  it("previews the same entry as the server", () => {
    expect(preview(setup, "expense", "rent", "bank", null)).toMatchObject({ debit: { accountName: "租金支出" }, credit: { accountName: "銀行存款" } });
    expect(preview(setup, "income", "sales", "credit_card", null)).toMatchObject({ debit: { accountName: "應收帳款－信用卡" }, credit: { accountName: "銷貨收入" } });
    expect(preview(setup, "transfer", null, "bank", "credit_card")).toMatchObject({ debit: { accountName: "應付帳款－信用卡" }, credit: { accountName: "銀行存款" } });
    expect(preview(setup, "expense", "sales", "cash", null).debit).toBeNull();
  });

  it("types amounts on the keypad", () => {
    let a = "";
    for (const k of ["2", "5", "00", "00"]) a = keypad(a, k);
    expect(a).toBe("250000");
    expect(keypad(a, "⌫")).toBe("25000");
    expect(keypad("0", "5")).toBe("5");
    expect(keypad("0", "00")).toBe("0");
    expect(keypad("12.3", "4")).toBe("12.34");
    expect(keypad("12.34", "5")).toBe("12.34");
    expect(keypad("9999999999999", "9")).toBe("9999999999999");
  });

  it("checks amounts and invoice numbers", () => {
    expect(toAmount("25,000")).toBe("25000.00");
    expect(toAmount("0")).toBeNull();
    expect(toAmount("")).toBeNull();
    expect(toAmount("1.234")).toBeNull();
    expect(isInvoiceNo("ab12345678")).toBe(true);
    expect(isInvoiceNo("AB-12345678")).toBe(true);
    expect(isInvoiceNo("A123456789")).toBe(false);
  });
});
