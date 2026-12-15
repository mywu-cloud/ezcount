import { describe, expect, it } from "vitest";
import { checkBackupPassword, formatSize, KIND_LABEL, restoreWarning } from "./model";

describe("backup model", () => {
  it("formats sizes", () => {
    expect(formatSize(512)).toBe("512 B");
    expect(formatSize(1536)).toBe("1.5 KB");
    expect(formatSize(200 * 1024)).toBe("200 KB");
    expect(formatSize(3.25 * 1024 * 1024)).toBe("3.3 MB");
  });

  it("checks the backup password before sending it", () => {
    expect(checkBackupPassword("", "")).toBe("請輸入備份密碼。");
    expect(checkBackupPassword("short", "short")).toBe("備份密碼至少 8 個字元。");
    expect(checkBackupPassword("long-enough-1", "long-enough-2")).toBe("兩次輸入的備份密碼不一致。");
    expect(checkBackupPassword("long-enough-1", "long-enough-1")).toBeNull();
  });

  it("labels every kind and spells out the restore", () => {
    expect(KIND_LABEL.pre_restore).toBe("還原前自動備份");
    const text = restoreWarning("115/12/05 09:30", "測試商行");
    expect(text).toContain("測試商行");
    expect(text).toContain("115/12/05 09:30");
    expect(text).toContain("還原前自動備份");
  });
});
