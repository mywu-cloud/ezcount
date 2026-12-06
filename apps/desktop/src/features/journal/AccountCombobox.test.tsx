import { fireEvent, render, screen } from "@testing-library/react";
import { useState } from "react";
import type { Account } from "../../api/types";
import { AccountCombobox, matchAccounts } from "./AccountCombobox";

const acct = (id: string, code: string, name: string): Account => ({
  id, code, name, category: "expense", parentId: null, isPostable: true, normalSide: "debit", isActive: true,
});
const accounts = [acct("cash", "1111", "現金"), acct("rent", "6252", "租金支出"), acct("post", "6256", "郵電費"), acct("prepaid", "1251", "預付租金")];

describe("科目自動完成", () => {
  it("matches code prefixes before names", () => {
    expect(matchAccounts(accounts, "625").map((a) => a.id)).toEqual(["rent", "post"]);
    expect(matchAccounts(accounts, "租金").map((a) => a.id)).toEqual(["rent", "prepaid"]);
    expect(matchAccounts(accounts, "").length).toBe(4);
  });

  function Harness({ onCommit }: { onCommit(): void }) {
    const [value, setValue] = useState("rent");
    return <AccountCombobox accounts={accounts} value={value} onChange={setValue} onCommit={onCommit} label="第 1 列科目" />;
  }

  it("chooses with ↓ and Enter, and typing after a chosen account starts a new search", () => {
    const onCommit = vi.fn();
    render(<Harness onCommit={onCommit} />);
    const input = screen.getByRole("combobox", { name: "第 1 列科目" });
    expect(input).toHaveValue("6252 租金支出");

    fireEvent.change(input, { target: { value: "6252 租金支出郵" } });
    expect(input).toHaveValue("郵");
    expect(screen.getByRole("option", { name: /6256/ })).toHaveAttribute("aria-selected", "true");
    fireEvent.keyDown(input, { key: "Enter" });
    expect(input).toHaveValue("6256 郵電費");
    expect(onCommit).toHaveBeenCalledTimes(1);

    fireEvent.change(input, { target: { value: "1" } });
    fireEvent.keyDown(input, { key: "ArrowDown" });
    expect(screen.getAllByRole("option")[1]).toHaveAttribute("aria-selected", "true");
    fireEvent.keyDown(input, { key: "Escape" });
    expect(input).toHaveValue("6256 郵電費");
    expect(screen.queryByRole("listbox")).toBeNull();

    fireEvent.change(input, { target: { value: "1111" } });
    fireEvent.blur(input);
    expect(input).toHaveValue("1111 現金");
  });
});
