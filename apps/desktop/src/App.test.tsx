import { render, screen } from "@testing-library/react";
import { App } from "./App";
import { resetApiEndpointForTests, TOKEN_HEADER } from "./api/client";

describe("App", () => {
  beforeEach(() => resetApiEndpointForTests());
  afterEach(() => vi.unstubAllGlobals());

  it("renders the empty shell with the product name", async () => {
    vi.stubGlobal("fetch", vi.fn(() => new Promise<Response>(() => {})));
    render(<App />);
    expect(screen.getByRole("heading", { level: 1 })).toHaveTextContent("歡迎使用小帳房");
    expect(screen.getByRole("navigation", { name: "主選單" })).toBeInTheDocument();
    expect(screen.getByRole("status")).toHaveTextContent("連線中");
  });

  it("shows 已連線 when the API health check succeeds", async () => {
    const fetchMock = vi.fn(async () =>
      Response.json({ status: "ok", product: "小帳房", version: "0.1.0" }),
    );
    vi.stubGlobal("fetch", fetchMock);
    render(<App />);
    expect(await screen.findByText("已連線")).toBeInTheDocument();
    const [url, init] = fetchMock.mock.calls[0] as unknown as [string, RequestInit];
    expect(url).toMatch(/\/api\/v1\/health$/);
    expect(new Headers(init.headers).has(TOKEN_HEADER)).toBe(false);
  });

  it("shows 主機未連線 when the API cannot be reached", async () => {
    vi.stubGlobal("fetch", vi.fn(async () => new Response(null, { status: 401 })));
    render(<App />);
    expect(await screen.findByText("主機未連線")).toBeInTheDocument();
  });
});
