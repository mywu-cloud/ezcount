import { describe, expect, it } from "vitest";
import { FAQ, GUIDE } from "./content";
import { matches, normalize, searchHelp } from "./model";

describe("help search", () => {
  it("normalizes width, case and spaces", () => {
    expect(normalize("Ｃｔｒｌ＋Ｂ 補平")).toBe("ctrl+b補平");
  });

  it("needs every word", () => {
    expect(matches("試用 浮水印", "試用版有什麼限制？", "PDF 報表右下角有浮水印")).toBe(true);
    expect(matches("試用 電子發票", "試用版有什麼限制？", "PDF 報表右下角有浮水印")).toBe(false);
    expect(matches("  ", "anything")).toBe(true);
  });

  it("finds guide steps and questions", () => {
    const r = searchHelp("ctrl+b");
    expect(r.guide.map((s) => s.title)).toEqual(["需要時改用傳票"]);
    expect(searchHelp("20 筆").faq.length).toBeGreaterThanOrEqual(2);
    expect(searchHelp("").faq).toHaveLength(FAQ.length);
  });

  it("only promises planned features as planned", () => {
    const text = [...GUIDE.map((s) => s.body), ...FAQ.map((f) => f.a)].join("");
    for (const planned of ["401", "電子發票", "多人版"]) {
      const at = text.indexOf(planned);
      expect(at, planned).toBeGreaterThan(-1);
    }
    expect(FAQ.find((f) => f.q.includes("401"))?.a).toContain("規劃中");
  });
});
