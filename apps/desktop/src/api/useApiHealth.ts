import { useEffect, useState } from "react";
import { getHealth, type HealthResponse } from "./client";

export type ApiHealth =
  | { state: "connecting" }
  | { state: "online"; health: HealthResponse }
  | { state: "offline"; reason: string };

const RETRY_MS = 2000;

/** Checks the local API once it is up; retries while it is still starting. */
export function useApiHealth(): ApiHealth {
  const [health, setHealth] = useState<ApiHealth>({ state: "connecting" });

  useEffect(() => {
    let cancelled = false;
    let timer: ReturnType<typeof setTimeout> | undefined;

    const check = async () => {
      try {
        const result = await getHealth();
        if (!cancelled) setHealth({ state: "online", health: result });
      } catch (error) {
        if (cancelled) return;
        setHealth({ state: "offline", reason: error instanceof Error ? error.message : String(error) });
        timer = setTimeout(check, RETRY_MS);
      }
    };
    void check();

    return () => {
      cancelled = true;
      if (timer) clearTimeout(timer);
    };
  }, []);

  return health;
}
