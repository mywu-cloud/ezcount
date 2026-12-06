import { copyPrevious, fillDifference, fromDto, newLine, toPayload, toTemplateLines, totals } from "./model";

const L = (accountId: string, debit = "", credit = "", memo = "") => newLine({ accountId, debit, credit, memo });

describe("傳票分錄", () => {
  it("adds up with decimals, not floats", () => {
    const t = totals([L("a", "0.10"), L("b", "0.20"), L("c", "", "0.30")]);
    expect(t).toEqual({ debit: "0.30", credit: "0.30", difference: "0.00" });
    expect(totals([L("a", "1,000"), L("b", "", "abc")]).difference).toBe("1000.00");
  });

  it("Ctrl+B fills the short side on the current row", () => {
    const lines = [L("rent", "25000"), L("water", "1234.5"), L("cash")];
    expect(fillDifference(lines, 2)[2]).toMatchObject({ debit: "", credit: "26234.50" });
    const creditHeavy = [L("cash", "", "500"), L("x", "999")];
    expect(fillDifference(creditHeavy, 1)[1]).toMatchObject({ debit: "500.00", credit: "" });
    const balanced = [L("a", "1"), L("b", "", "1")];
    expect(fillDifference(balanced, 1)).toBe(balanced);
  });

  it("keeps the customer of 應收帳款 lines", () => {
    const payload = toPayload([newLine({ accountId: "ar", debit: "500", partnerId: "c1" }), L("sales", "", "500")]);
    expect(payload).toMatchObject({ lines: [{ partnerId: "c1" }, { partnerId: null }] });
    expect(fromDto([{ accountId: "ar", memo: null, debit: "500.00", credit: "0.00", partnerId: "c1" }])[0].partnerId).toBe("c1");
  });

  it("F3 copies the row above", () => {
    const lines = [L("rent", "100", "", "房租"), L("")];
    expect(copyPrevious(lines, 1)[1]).toMatchObject({ accountId: "rent", debit: "100", memo: "房租" });
    expect(copyPrevious(lines, 0)).toBe(lines);
  });

  it("builds the payload or explains the first problem", () => {
    expect(toPayload([L("a", "1,000"), newLine(), L("b", "", "1000", " 付現 ")])).toEqual({
      lines: [
        { accountId: "a", memo: null, debit: "1000.00", credit: "0.00", partnerId: null },
        { accountId: "b", memo: "付現", debit: "0.00", credit: "1000.00", partnerId: null },
      ],
    });
    expect(toPayload([L("a", "1")])).toEqual({ error: expect.stringContaining("至少要有 2 列") });
    expect(toPayload([L("a", "1"), L("", "", "1")])).toEqual({ error: "第 2 列請選擇科目。" });
    expect(toPayload([L("a", "1.005"), L("b", "", "1")])).toEqual({ error: expect.stringContaining("第 1 列的金額格式") });
    expect(toPayload([L("a", "-1"), L("b", "", "1")])).toEqual({ error: expect.stringContaining("不可為負數") });
    expect(toPayload([L("a", "1", "1"), L("b", "", "1")])).toEqual({ error: "第 1 列請在借方或貸方擇一輸入金額。" });
    expect(toPayload([L("a", "0"), L("b", "", "1")])).toEqual({ error: "第 1 列請在借方或貸方擇一輸入金額。" });
  });

  it("templates may leave amounts open", () => {
    expect(toTemplateLines([L("a", "", "", "房租"), L("b")])).toEqual({
      lines: [
        { accountId: "a", memo: "房租", debit: "0.00", credit: "0.00" },
        { accountId: "b", memo: null, debit: "0.00", credit: "0.00" },
      ],
    });
    expect(toTemplateLines([newLine()])).toEqual({ error: "範本至少要有 1 列分錄。" });
    expect(fromDto([{ accountId: "a", memo: null, debit: "0.00", credit: "12.50" }])[0]).toMatchObject({ debit: "", credit: "12.50" });
  });
});
