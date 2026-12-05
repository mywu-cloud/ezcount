import { apiFetch, resetApiEndpointForTests, TOKEN_HEADER } from "./client";

const invoke = vi.fn();
vi.mock("@tauri-apps/api/core", () => ({
  isTauri: () => true,
  invoke: (...args: unknown[]) => invoke(...args),
}));

describe("apiFetch inside Tauri", () => {
  beforeEach(() => {
    resetApiEndpointForTests();
    invoke.mockReset();
  });
  afterEach(() => vi.unstubAllGlobals());

  it("asks the shell for the sidecar endpoint and sends the one-time token", async () => {
    invoke.mockResolvedValue({ baseUrl: "http://127.0.0.1:50123", port: 50123, token: "secret" });
    const fetchMock = vi.fn(async () => new Response("{}"));
    vi.stubGlobal("fetch", fetchMock);

    await apiFetch("/api/v1/health");
    await apiFetch("/api/v1/health");

    expect(invoke).toHaveBeenCalledTimes(1);
    expect(invoke).toHaveBeenCalledWith("api_endpoint");
    const [url, init] = fetchMock.mock.calls[0] as unknown as [string, RequestInit];
    expect(url).toBe("http://127.0.0.1:50123/api/v1/health");
    expect(new Headers(init.headers).get(TOKEN_HEADER)).toBe("secret");
  });

  it("retries the endpoint lookup after a failure", async () => {
    invoke.mockRejectedValueOnce(new Error("API 啟動逾時。"));
    await expect(apiFetch("/x")).rejects.toThrow("API 啟動逾時");
    invoke.mockResolvedValue({ baseUrl: "http://127.0.0.1:1", port: 1, token: "t" });
    vi.stubGlobal("fetch", vi.fn(async () => new Response("{}")));
    await expect(apiFetch("/x")).resolves.toBeInstanceOf(Response);
  });
});
