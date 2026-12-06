import { act, renderHook } from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { SessionProvider, useSession } from "./session";

const user = (id: string) => ({ id, username: id, displayName: id });
const signed = (id: string) => ({
  status: "ok", accessToken: `lla_${id}`, accessExpiresAt: "2026-12-05T01:15:00Z", refreshToken: `llr_${id}`,
  refreshExpiresAt: "2026-12-05T09:00:00Z", user: user(id), mustChangePassword: false,
});

describe("session", () => {
  afterEach(() => vi.unstubAllGlobals());

  it("a late 401 from a signed-out session does not sign out the next user", async () => {
    let answerSlow: (r: Response) => void = () => {};
    const fetchMock = vi.fn((url: string) => {
      if (url.includes("/slow")) return new Promise<Response>((resolve) => (answerSlow = resolve));
      if (url.includes("/auth/refresh")) return Promise.resolve(Response.json({ code: "INVALID", title: "x", detail: "" }, { status: 401 }));
      return Promise.resolve(new Response(null, { status: 204 }));
    });
    vi.stubGlobal("fetch", fetchMock);
    const wrapper = ({ children }: { children: ReactNode }) => <SessionProvider>{children}</SessionProvider>;
    const { result } = renderHook(() => useSession(), { wrapper });

    act(() => result.current.signIn(signed("admin") as never));
    const pending = result.current.call("/slow").catch((e: unknown) => e);
    await act(async () => {
      await result.current.signOut();
      result.current.signIn(signed("mei") as never);
    });
    await act(async () => {
      answerSlow(Response.json({ code: "UNAUTHORIZED", title: "x", detail: "" }, { status: 401 }));
      await pending;
    });

    expect(result.current.session?.user.id).toBe("mei");
    expect(fetchMock.mock.calls.some(([url]) => String(url).includes("/auth/refresh"))).toBe(false);
  });
});
