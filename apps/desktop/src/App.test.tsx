import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { App } from "./App";
import { resetApiEndpointForTests } from "./api/client";

vi.mock("./api/notify", () => ({ connectNotifications: vi.fn(() => new Promise(() => {})) }));

type Handler = (body: unknown, init: RequestInit) => Response | Promise<Response>;

/** Routes "METHOD /path" (path after /api/v1, without query) to a handler. */
function stubApi(routes: Record<string, Handler>) {
  const calls: { key: string; body: unknown; init: RequestInit }[] = [];
  const fetchMock = vi.fn(async (url: string, init: RequestInit = {}) => {
    const path = new URL(url, "http://localhost").pathname.replace(/^\/api\/v1/, "");
    const key = `${init.method ?? "GET"} ${path}`;
    const body = init.body ? JSON.parse(String(init.body)) : undefined;
    calls.push({ key, body, init });
    const handler = routes[key];
    if (!handler) return Response.json({ code: "NOT_FOUND", title: "找不到", detail: key }, { status: 404 });
    return handler(body, init);
  });
  vi.stubGlobal("fetch", fetchMock);
  return calls;
}

const health = () => Response.json({ status: "ok", product: "小帳房", version: "0.1.0" });
const signedIn = {
  status: "ok",
  accessToken: "lla_test",
  accessExpiresAt: "2026-12-05T01:15:00Z",
  refreshToken: "llr_test",
  refreshExpiresAt: "2026-12-05T09:00:00Z",
  mustChangePassword: false,
  user: { id: "u1", username: "admin", displayName: "王小明" },
};
const company = {
  id: "c1",
  name: "小明工作室有限公司",
  shortName: "小明工作室",
  taxId: "22099131",
  sandboxOf: null,
  version: 1,
};

describe("App", () => {
  beforeEach(() => {
    resetApiEndpointForTests();
    localStorage.clear();
  });
  afterEach(() => vi.unstubAllGlobals());

  it("starts the setup wizard on first run with the trial limits and single-machine mode", async () => {
    stubApi({ "GET /setup/status": () => Response.json({ needsAdmin: true, hasCompany: false, edition: "trial" }) });
    render(<App />);
    expect(await screen.findByRole("heading", { level: 1 })).toHaveTextContent("第 1 步：安裝並選模式");
    expect(screen.getByText(/20 筆交易紀錄/)).toBeInTheDocument();
    expect(screen.getByRole("radio", { name: /^單機/ })).toBeChecked();
    expect(screen.getByRole("radio", { name: /多人連線/ })).toBeDisabled();
    expect(screen.getAllByRole("listitem")).toHaveLength(8 + 4);
  });

  it("creates the administrator and checks the 統一編號 length", async () => {
    const calls = stubApi({
      "GET /setup/status": () => Response.json({ needsAdmin: true, hasCompany: false, edition: "trial" }),
      "POST /setup/admin": () => Response.json(signedIn, { status: 201 }),
    });
    render(<App />);
    fireEvent.click(await screen.findByRole("button", { name: "開始設定" }));
    fireEvent.change(await screen.findByLabelText(/^帳號/), { target: { value: "admin" } });
    fireEvent.change(screen.getByLabelText(/^姓名/), { target: { value: "王小明" } });
    fireEvent.change(screen.getByLabelText(/^密碼/), { target: { value: "admin-pass-123" } });
    fireEvent.change(screen.getByLabelText(/^再輸入一次密碼/), { target: { value: "admin-pass-123" } });
    fireEvent.click(screen.getByRole("button", { name: "建立管理員" }));

    expect(await screen.findByRole("heading", { level: 1 })).toHaveTextContent("第 3 步：建立公司行號");
    expect(calls.find((c) => c.key === "POST /setup/admin")?.body).toMatchObject({ username: "admin", password: "admin-pass-123" });

    const taxId = screen.getByLabelText(/^統一編號/);
    fireEvent.change(taxId, { target: { value: "2209913" } });
    fireEvent.blur(taxId);
    expect(await screen.findByText("統一編號應為 8 碼數字，目前只有 7 碼")).toBeInTheDocument();
    expect(taxId).toHaveAttribute("aria-invalid", "true");
    expect(screen.getByRole("button", { name: "儲存並稍後繼續" })).toBeInTheDocument();
  });

  it("signs in and shows the home page with the trial status", async () => {
    const calls = stubApi({
      "GET /health": health,
      "GET /setup/status": () => Response.json({ needsAdmin: false, hasCompany: true, edition: "trial" }),
      "POST /auth/login": () => Response.json(signedIn),
      "GET /companies": () => Response.json([company]),
      "GET /companies/c1/trial-status": () =>
        Response.json({ edition: "trial", used: 3, limit: 20, remaining: 17, warning: false, full: false }),
      "GET /tax-params/packages": () => Response.json([{ packageId: "builtin-2026.12", issuedAt: "", description: "" }]),
    });
    render(<App />);
    fireEvent.change(await screen.findByLabelText(/^帳號/), { target: { value: "admin" } });
    fireEvent.change(screen.getByLabelText(/^密碼/), { target: { value: "admin-pass-123" } });
    fireEvent.click(screen.getByRole("button", { name: /登入/ }));

    expect(await screen.findByRole("heading", { level: 1, name: "首頁" })).toBeInTheDocument();
    expect(await screen.findByText(/試用版\s*已用 3／20 筆/)).toBeInTheDocument();
    expect(screen.getByText("法規參數：builtin-2026.12")).toBeInTheDocument();
    expect(screen.getByText("帳套：小明工作室")).toBeInTheDocument();
    expect(await screen.findByText("已連線")).toBeInTheDocument();
    const trialCall = calls.find((c) => c.key === "GET /companies/c1/trial-status")!;
    expect(new Headers(trialCall.init.headers).get("Authorization")).toBe("Bearer lla_test");
  });

  it("explains a wrong password", async () => {
    stubApi({
      "GET /setup/status": () => Response.json({ needsAdmin: false, hasCompany: true, edition: "trial" }),
      "POST /auth/login": () =>
        Response.json({ code: "INVALID_CREDENTIALS", title: "帳號或密碼錯誤", detail: "請確認後重新輸入。" }, { status: 401 }),
    });
    render(<App />);
    fireEvent.change(await screen.findByLabelText(/^帳號/), { target: { value: "admin" } });
    fireEvent.change(screen.getByLabelText(/^密碼/), { target: { value: "nope" } });
    fireEvent.click(screen.getByRole("button", { name: /登入/ }));
    expect(await screen.findByRole("alert")).toHaveTextContent("帳號或密碼錯誤");
  });

  it("resumes a saved wizard after signing in", async () => {
    localStorage.setItem(
      "littleledger.setup.v1",
      JSON.stringify({ step: 4, userId: "u1", companyId: null, company: { name: "小明", shortName: "小明", orgType: "company", taxId: "22099131" } }),
    );
    stubApi({
      "GET /setup/status": () => Response.json({ needsAdmin: false, hasCompany: false, edition: "trial" }),
      "POST /auth/login": () => Response.json(signedIn),
    });
    render(<App />);
    fireEvent.change(await screen.findByLabelText(/^帳號/), { target: { value: "admin" } });
    fireEvent.change(screen.getByLabelText(/^密碼/), { target: { value: "admin-pass-123" } });
    fireEvent.click(screen.getByRole("button", { name: /登入/ }));
    await waitFor(() => expect(screen.getByRole("heading", { level: 1 })).toHaveTextContent("第 4 步：會計基本設定"));
    expect(screen.getByText("只有您一個人記帳嗎？")).toBeInTheDocument();
  });
});
