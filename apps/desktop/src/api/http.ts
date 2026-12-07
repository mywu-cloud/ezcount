import { apiFetch } from "./client";

/** problem+json from the API (ApiErrors): Chinese title/detail, machine code, field errors. */
export class ApiError extends Error {
  constructor(
    readonly status: number,
    readonly code: string,
    readonly title: string,
    readonly detail: string,
    readonly fieldErrors: Record<string, string[]> = {},
    /** The whole problem+json body, for extensions such as <code>problems</code>. */
    readonly extra: Record<string, unknown> = {},
  ) {
    super(detail || title);
  }

  /** First message for a field (camelCase name as the API reports it). */
  field(name: string): string | undefined {
    return this.fieldErrors[name]?.[0];
  }
}

export interface ApiResult<T> {
  data: T;
  etag: string | null;
}

export interface RequestOptions {
  method?: string;
  body?: unknown;
  token?: string | null;
  ifMatch?: string | null;
  /** Multipart upload instead of a JSON body. */
  form?: FormData;
  /** Return the body as a Blob (file downloads). */
  asBlob?: boolean;
}

/** Network failure while the local API is unreachable. */
/** Window event fired when the API answers 402 TRIAL_LIMIT_REACHED. */
export const TRIAL_LIMIT_EVENT = "ll:trial-limit";

export const OFFLINE_ERROR = new ApiError(0, "OFFLINE", "主機未連線", "無法連線到小帳房服務，請確認程式仍在執行後再試一次。");

export async function request<T>(path: string, options: RequestOptions = {}): Promise<ApiResult<T>> {
  const headers = new Headers();
  if (options.token) headers.set("Authorization", `Bearer ${options.token}`);
  if (options.ifMatch) headers.set("If-Match", options.ifMatch);

  let response: Response;
  try {
    response = await apiFetch(`/api/v1${path}`, {
      method: options.method ?? (options.body === undefined && !options.form ? "GET" : "POST"),
      headers,
      body: options.form ?? (options.body === undefined ? undefined : JSON.stringify(options.body)),
    });
  } catch {
    throw OFFLINE_ERROR;
  }

  if (!response.ok) {
    const error = await toError(response);
    // Any create refused by the trial limit opens the upgrade dialog (T3), wherever it happened.
    if (error.code === "TRIAL_LIMIT_REACHED" && typeof window !== "undefined") window.dispatchEvent(new CustomEvent(TRIAL_LIMIT_EVENT));
    throw error;
  }
  if (options.asBlob) return { data: (await response.blob()) as T, etag: response.headers.get("ETag") };
  const text = await response.text();
  return { data: (text ? JSON.parse(text) : undefined) as T, etag: response.headers.get("ETag") };
}

async function toError(response: Response): Promise<ApiError> {
  try {
    const p = (await response.json()) as {
      code?: string;
      title?: string;
      detail?: string;
      errors?: Record<string, string[]>;
    } & Record<string, unknown>;
    return new ApiError(response.status, p.code ?? "HTTP_" + response.status, p.title ?? "發生錯誤", p.detail ?? "", p.errors ?? {}, p);
  } catch {
    return new ApiError(response.status, "HTTP_" + response.status, "發生錯誤", `伺服器回應 ${response.status}，請稍後再試。`);
  }
}
