import { formatNtd, isZero, parseAmount, subtract, sum } from "./money";
import { formatRoc, formatRocDateTime, formatRocMonth, parseDateInput, parseMonthInput } from "./rocDate";
import { isValidTaxId, taxIdError } from "./taxId";

describe("民國日期", () => {
  it.each([
    ["1151205", "2026-12-05"],
    ["115/12/05", "2026-12-05"],
    ["115-12-05", "2026-12-05"],
    ["2026/12/05", "2026-12-05"],
    ["2026-12-05", "2026-12-05"],
    ["115/2/9", "2026-02-09"],
    [" 1150101 ", "2026-01-01"],
  ])("parses %s", (input, expected) => expect(parseDateInput(input)).toBe(expected));

  it.each(["1150230", "115/13/01", "abc", "", "115/12", "20261205x"])("rejects %s", (input) =>
    expect(parseDateInput(input)).toBeNull(),
  );

  it("formats and parses months", () => {
    expect(formatRoc("2026-12-05")).toBe("115/12/05");
    expect(parseMonthInput("115/01")).toBe("2026-01");
    expect(parseMonthInput("11501")).toBe("2026-01");
    expect(parseMonthInput("2026-1")).toBe("2026-01");
    expect(parseMonthInput("115/13")).toBeNull();
    expect(parseMonthInput("x")).toBeNull();
    expect(formatRocMonth("2026-01")).toBe("115/01");
    const local = new Date(2026, 11, 5, 9, 7);
    expect(formatRocDateTime(local.toISOString())).toBe("115/12/05 09:07");
  });
});

describe("統一編號", () => {
  it("validates with the 2023 rule", () => {
    for (const ok of ["22099131", "04595257", "10458574", "10458575", "10000004"]) expect(isValidTaxId(ok)).toBe(true);
    for (const bad of ["12345678", "22099132", "10458576", "1234567"]) expect(isValidTaxId(bad)).toBe(false);
  });

  it("uses the wording of the UI spec", () => {
    expect(taxIdError("2209913")).toBe("統一編號應為 8 碼數字，目前只有 7 碼");
    expect(taxIdError("220991310")).toBe("統一編號應為 8 碼數字，目前有 9 碼");
    expect(taxIdError("2209913A")).toBe("統一編號只能輸入數字。");
    expect(taxIdError("22099132")).toContain("檢查碼");
    expect(taxIdError("")).toBeNull();
    expect(taxIdError("22099131")).toBeNull();
  });
});

describe("金額", () => {
  it("parses strings without floating point", () => {
    expect(parseAmount("12,345.5")).toBe("12345.50");
    expect(parseAmount("0.1")).toBe("0.10");
    expect(parseAmount("1.005")).toBeNull();
    expect(parseAmount("abc")).toBeNull();
    expect(parseAmount("")).toBeNull();
    expect(sum(["0.10", "0.20", null])).toBe("0.30");
    expect(subtract("100", "100.01")).toBe("-0.01");
    expect(isZero("0.00")).toBe(true);
  });

  it("formats NT$ with parentheses for negatives", () => {
    expect(formatNtd("12345")).toBe("NT$ 12,345");
    expect(formatNtd("1234.5")).toBe("NT$ 1,234.50");
    expect(formatNtd("-12345")).toBe("NT$ (12,345)");
    expect(formatNtd("0")).toBe("NT$ 0");
  });
});
