import { apiFetch } from "./client";

/** GET /companies/{cid}/trial-status (limit/remaining are null for licensed editions). */
export interface TrialStatus {
  edition: "trial" | "personal" | "business" | "pro";
  used: number;
  limit: number | null;
  remaining: number | null;
  warning: boolean;
  full: boolean;
}

export async function fetchTrialStatus(companyId: string, accessToken: string): Promise<TrialStatus> {
  const response = await apiFetch(`/api/v1/companies/${companyId}/trial-status`, {
    headers: { Authorization: `Bearer ${accessToken}` },
  });
  if (!response.ok) throw new Error(`trial-status failed: ${response.status}`);
  return (await response.json()) as TrialStatus;
}
