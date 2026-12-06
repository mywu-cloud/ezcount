import { invoke, isTauri } from "@tauri-apps/api/core";

/** Port and one-time token of the local API, handed over by the Tauri shell. */
export interface ApiEndpoint {
  baseUrl: string;
  port: number;
  token: string;
}

/** Must match SidecarOptions.TokenHeader in LittleLedger.Api. */
export const TOKEN_HEADER = "X-LittleLedger-Token";

let endpointPromise: Promise<ApiEndpoint> | undefined;

/**
 * Resolves the API endpoint. Inside Tauri it waits for the sidecar to report ready;
 * in a plain browser (`pnpm dev`) it uses VITE_API_URL / VITE_API_TOKEN.
 */
export function getApiEndpoint(): Promise<ApiEndpoint> {
  endpointPromise ??= isTauri()
    ? invoke<ApiEndpoint>("api_endpoint")
    : Promise.resolve(browserEndpoint());
  // Do not cache failures, so a later call can retry.
  endpointPromise.catch(() => (endpointPromise = undefined));
  return endpointPromise;
}

/**
 * Plain browser: VITE_API_URL, or same origin when it is empty (the Vite dev server and
 * `vite preview` proxy /api and /hubs to the API; see vite.config.ts).
 */
function browserEndpoint(): ApiEndpoint {
  const configured = import.meta.env.VITE_API_URL;
  const baseUrl = configured === undefined ? "http://127.0.0.1:5012" : configured.replace(/\/$/, "");
  const url = new URL(baseUrl || "/", globalThis.location?.href ?? "http://localhost/");
  return { baseUrl, port: Number(url.port), token: import.meta.env.VITE_API_TOKEN ?? "" };
}

export async function apiFetch(path: string, init: RequestInit = {}): Promise<Response> {
  const endpoint = await getApiEndpoint();
  const headers = new Headers(init.headers);
  if (endpoint.token) headers.set(TOKEN_HEADER, endpoint.token);
  // FormData sets its own multipart boundary.
  if (init.body && !(init.body instanceof FormData) && !headers.has("Content-Type")) headers.set("Content-Type", "application/json");
  return fetch(endpoint.baseUrl + path, { ...init, headers });
}

export interface HealthResponse {
  status: string;
  product: string;
  version: string;
}

export async function getHealth(): Promise<HealthResponse> {
  const response = await apiFetch("/api/v1/health");
  if (!response.ok) throw new Error(`health check failed: ${response.status}`);
  return (await response.json()) as HealthResponse;
}

/** Test hook. */
export function resetApiEndpointForTests() {
  endpointPromise = undefined;
}
