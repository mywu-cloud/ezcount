import { describe, expect, it } from "vitest";
import { checkFile, formatSize, previewKind } from "./model";

describe("attachments", () => {
  it("previews images and PDFs but not HEIC", () => {
    expect(previewKind("image/png")).toBe("image");
    expect(previewKind("application/pdf")).toBe("pdf");
    expect(previewKind("image/heic")).toBe("none");
  });

  it("formats sizes and checks files before upload", () => {
    expect(formatSize(512)).toBe("512 B");
    expect(formatSize(2048)).toBe("2 KB");
    expect(formatSize(3 * 1024 * 1024)).toBe("3.0 MB");
    expect(checkFile({ name: "a.png", size: 100, type: "image/png" })).toBeNull();
    expect(checkFile({ name: "big.jpg", size: 11 * 1024 * 1024, type: "image/jpeg" })).toContain("超過 10 MB");
    expect(checkFile({ name: "x.exe", size: 10, type: "application/x-msdownload" })).toContain("不是");
    expect(checkFile({ name: "noext", size: 10, type: "" })).toBeNull(); // the API decides from the bytes
  });
});
