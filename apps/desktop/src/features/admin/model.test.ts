import { describe, expect, it } from "vitest";
import type { AuditEntry } from "../../api/types";
import { actionLabel, entityLabel, fromSet, loginDetail, sameSet, setRow, toggle, toSet } from "./model";

describe("permission matrix", () => {
  it("round-trips in matrix order", () => {
    const set = toSet([
      { module: "system", action: "update" },
      { module: "gl", action: "export" },
      { module: "gl", action: "view" },
    ]);
    expect(fromSet(set)).toEqual([
      { module: "gl", action: "view" },
      { module: "gl", action: "export" },
      { module: "system", action: "update" },
    ]);
  });

  it("toggles cells and whole rows", () => {
    let set = toggle(new Set(), "gl.view", true);
    set = setRow(set, "cashbook", true);
    expect(set.size).toBe(8);
    set = setRow(set, "cashbook", false);
    expect([...set]).toEqual(["gl.view"]);
    expect(sameSet(set, new Set(["gl.view"]))).toBe(true);
    expect(sameSet(toggle(set, "gl.view", false), set)).toBe(false);
  });
});

describe("audit labels", () => {
  it("names actions and entities, falling back to the code", () => {
    expect(actionLabel("login_failed")).toBe("登入失敗");
    expect(entityLabel("journal_entry")).toBe("傳票");
    expect(actionLabel("something_new")).toBe("something_new");
  });

  it("explains a failed login", () => {
    const e = { username: null, after: { username: "amy", reason: "unknown_user", device: "PC" } } as unknown as AuditEntry;
    expect(loginDetail(e)).toBe("輸入帳號 amy，帳號不存在");
  });
});
