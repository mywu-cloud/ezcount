import { describe, expect, it } from "vitest";
import type { WithholdingCodes } from "../../api/types";
import { checkDetailCode, detailField, mediaFileName } from "./model";

const codes: WithholdingCodes = {
  taxOffices: [{ code: "E02", name: "高雄國稅局新興稽徵所" }],
  professionalKinds: [{ code: "11", name: "會計師" }],
  royaltyKinds: [{ code: "98", name: "非自行出版" }, { code: "99", name: "自行出版" }],
  otherIncomeKinds: [{ code: "8Z", name: "其他" }],
};

describe("withholding detail code", () => {
  it("is a list for 9A, 9B and 92 and free text otherwise", () => {
    expect(detailField("professional", codes).kind).toBe("select");
    expect(detailField("rent", codes)).toMatchObject({ kind: "text", required: true });
    expect(detailField("interest", codes)).toMatchObject({ kind: "text", required: false });
  });

  it("checks like the server", () => {
    expect(checkDetailCode("professional", "", codes)).toContain("業別代號");
    expect(checkDetailCode("royalty", "11", codes)).toContain("清單");
    expect(checkDetailCode("royalty", "99", codes)).toBeUndefined();
    expect(checkDetailCode("rent", "a01010000001", codes)).toBeUndefined();
    expect(checkDetailCode("rent", "12345", codes)).toContain("12 碼");
    expect(checkDetailCode("salary_non_fixed", "", codes)).toBeUndefined();
    expect(checkDetailCode("interest", "員工", codes)).toBeDefined();
  });

  it("names the media file after the tax ID and ROC year", () => {
    expect(mediaFileName("22099131", 2026)).toBe("22099131.115.U8");
  });
});
