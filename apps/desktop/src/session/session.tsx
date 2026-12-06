import { createContext, useCallback, useContext, useMemo, useRef, useState, type ReactNode } from "react";
import { ApiError, request, type ApiResult, type RequestOptions } from "../api/http";
import type { SignedIn, UserSummary } from "../api/types";

/**
 * Signed-in session. Tokens live in memory only (never localStorage): closing the app signs
 * out. An expired access token is renewed once with the refresh token.
 */
export interface Session {
  user: UserSummary;
  accessToken: string;
  mustChangePassword: boolean;
}

interface SessionContextValue {
  session: Session | null;
  signIn(result: SignedIn): void;
  signOut(): Promise<void>;
  /** Authorised request; signs out when the session can no longer be renewed. */
  call<T>(path: string, options?: Omit<RequestOptions, "token">): Promise<ApiResult<T>>;
  setMustChangePassword(value: boolean): void;
}

const SessionContext = createContext<SessionContextValue | null>(null);

export function SessionProvider({ children }: { children: ReactNode }) {
  const [session, setSession] = useState<Session | null>(null);
  const tokens = useRef<{ access: string; refresh: string } | null>(null);

  const signIn = useCallback((result: SignedIn) => {
    tokens.current = { access: result.accessToken, refresh: result.refreshToken };
    setSession({ user: result.user, accessToken: result.accessToken, mustChangePassword: result.mustChangePassword });
  }, []);

  const clear = useCallback(() => {
    tokens.current = null;
    setSession(null);
  }, []);

  const call = useCallback(
    async <T,>(path: string, options: Omit<RequestOptions, "token"> = {}): Promise<ApiResult<T>> => {
      const current = tokens.current;
      try {
        return await request<T>(path, { ...options, token: current?.access });
      } catch (error) {
        if (!(error instanceof ApiError) || error.status !== 401 || !current) throw error;
        // A reply to a request sent before signing out (or before someone else signed in) must not
        // touch the session that is current now.
        if (tokens.current !== current) throw error;
        try {
          const { data } = await request<SignedIn>("/auth/refresh", { body: { refreshToken: current.refresh } });
          if (tokens.current !== current) throw error;
          signIn(data);
        } catch {
          if (tokens.current === current) clear();
          throw error;
        }
        return request<T>(path, { ...options, token: tokens.current?.access });
      }
    },
    [signIn, clear],
  );

  const signOut = useCallback(async () => {
    if (tokens.current) {
      try {
        await request("/auth/logout", { method: "POST", token: tokens.current.access });
      } catch {
        // Signing out locally is enough when the API is gone; the token expires on its own.
      }
    }
    clear();
  }, [clear]);

  const setMustChangePassword = useCallback(
    (value: boolean) => setSession((s) => (s ? { ...s, mustChangePassword: value } : s)),
    [],
  );

  const value = useMemo(
    () => ({ session, signIn, signOut, call, setMustChangePassword }),
    [session, signIn, signOut, call, setMustChangePassword],
  );
  return <SessionContext.Provider value={value}>{children}</SessionContext.Provider>;
}

export function useSession(): SessionContextValue {
  const value = useContext(SessionContext);
  if (!value) throw new Error("useSession must be used inside SessionProvider");
  return value;
}
