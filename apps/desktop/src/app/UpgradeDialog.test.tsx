import { act, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { TRIAL_LIMIT_EVENT, request } from "../api/http";
import type { TrialStatus } from "../api/trial";
import { SessionProvider, useSession } from "../session/session";
import { isNewRecord } from "./AppShell";
import { UpgradeDialog, upgradeSummary } from "./UpgradeDialog";

const full: TrialStatus = { edition: "trial", used: 20, limit: 20, remaining: 0, warning: false, full: true };
const licensed = {
  edition: "business", licensed: true, problem: null, licenseId: "LL-1", licensedEdition: "business", licensee: "大成商行",
  taxId: null, seats: 5, books: 1, issuedAt: "2026-12-01T00:00:00Z", expiresAt: null, updatesUntil: "2027-12-31",
};

function SignedIn({ children }: { children: React.ReactNode }) {
  const { signIn, session } = useSession();
  if (!session)
    signIn({
      status: "ok", accessToken: "lla_x", accessExpiresAt: "2026-12-05T01:15:00Z", refreshToken: "llr_x",
      refreshExpiresAt: "2026-12-05T09:00:00Z", user: { id: "u", username: "admin", displayName: "管理員" }, mustChangePassword: false,
    } as never);
  return session ? <>{children}</> : null;
}

function renderDialog(licenseStatus: number, onActivated = vi.fn()) {
  vi.stubGlobal("fetch", vi.fn((url: string) => {
    if (String(url).endsWith("/license")) return Promise.resolve(Response.json(licenseStatus === 200 ? licensed : { code: "FORBIDDEN" }, { status: licenseStatus }));
    if (String(url).endsWith("/license/activate")) return Promise.resolve(Response.json(licensed));
    return Promise.resolve(new Response(null, { status: 204 }));
  }));
  const onClose = vi.fn();
  render(
    <SessionProvider>
      <SignedIn>
        <UpgradeDialog status={full} onClose={onClose} onActivated={onActivated} />
      </SignedIn>
    </SessionProvider>,
  );
  return { onClose, onActivated };
}

describe("upgrade dialog", () => {
  afterEach(() => vi.unstubAllGlobals());

  it("explains the limit", () => {
    expect(upgradeSummary(full)).toBe("試用版最多可建立 20 筆交易紀錄，目前已用 20 筆，已達上限。");
    expect(upgradeSummary({ ...full, used: 17, remaining: 3, full: false, warning: true })).toContain("還可以新增 3 筆");
    expect(upgradeSummary(null)).toBe("正式版不限交易筆數。");
  });

  it("imports a licence file and reports the new edition", async () => {
    const { onActivated, onClose } = renderDialog(200);
    expect(screen.getByRole("heading", { name: "升級為正式版" })).toBeTruthy();
    expect(screen.getByText(/您的資料不會遺失/)).toBeTruthy();
    const button = await screen.findByRole("button", { name: "匯入授權檔" });
    await vi.waitFor(() => expect((button as HTMLButtonElement).disabled).toBe(false));
    await act(async () => {
      fireEvent.change(screen.getByLabelText("選擇授權檔"), { target: { files: [new File(["{}"], "x.lllic")] } });
    });
    expect(await screen.findByText(/已升級為商務版（授權給 大成商行）/)).toBeTruthy();
    expect(onActivated).toHaveBeenCalledOnce();
    fireEvent.click(screen.getByRole("button", { name: "開始使用" }));
    expect(onClose).toHaveBeenCalledOnce();
  });

  it("tells other users to ask the administrator", async () => {
    const { onClose } = renderDialog(403);
    expect(await screen.findByText(/只有系統管理員可以啟用正式版/)).toBeTruthy();
    expect(screen.queryByRole("button", { name: "匯入授權檔" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "稍後再說" }));
    expect(onClose).toHaveBeenCalledOnce();
  });
});

describe("trial limit wiring", () => {
  afterEach(() => vi.unstubAllGlobals());

  it("a 402 TRIAL_LIMIT_REACHED from any request fires the window event", async () => {
    vi.stubGlobal("fetch", vi.fn(() => Promise.resolve(Response.json({ code: "TRIAL_LIMIT_REACHED", title: "x", detail: "y" }, { status: 402 }))));
    const heard = vi.fn();
    window.addEventListener(TRIAL_LIMIT_EVENT, heard);
    await expect(request("/companies/c/journal-entries", { body: {} })).rejects.toMatchObject({ status: 402 });
    window.removeEventListener(TRIAL_LIMIT_EVENT, heard);
    expect(heard).toHaveBeenCalledOnce();
  });

  it("only new records are stopped when the trial is full", () => {
    expect(isNewRecord({ kind: "quick", entryKind: "income" })).toBe(true);
    expect(isNewRecord({ kind: "journal-edit", id: null })).toBe(true);
    expect(isNewRecord({ kind: "journal-edit", id: "e" })).toBe(false);
    expect(isNewRecord({ kind: "receipt-edit", id: null })).toBe(true);
    expect(isNewRecord({ kind: "reports", query: { name: "trial-balance", from: "", to: "", compare: "none", includeZero: false, accountId: null, partnerId: null } })).toBe(false);
  });
});
