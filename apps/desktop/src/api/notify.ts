import { HubConnectionBuilder, LogLevel, type HubConnection } from "@microsoft/signalr";
import { getApiEndpoint } from "./client";
import type { TrialStatus } from "./trial";
import type { PeriodEvent, PeriodEventKind } from "./types";

/**
 * /hubs/notify (T1): join a company and receive trial.updated, and (B7) period.closing／closed／reopened. WebSockets cannot carry headers,
 * so the sidecar token goes in the query string (the access token via accessTokenFactory).
 */
export async function connectNotifications(
  companyId: string,
  accessToken: () => string,
  onTrialUpdated: (status: TrialStatus) => void,
  onPeriod?: (kind: PeriodEventKind, event: PeriodEvent) => void,
): Promise<HubConnection> {
  const endpoint = await getApiEndpoint();
  const base = endpoint.baseUrl || globalThis.location.origin;
  const url = new URL(base + "/hubs/notify");
  if (endpoint.token) url.searchParams.set("sidecar_token", endpoint.token);

  const connection = new HubConnectionBuilder()
    // No cookies are used; credentials mode would need Access-Control-Allow-Credentials in sidecar CORS.
    .withUrl(url.toString(), { accessTokenFactory: accessToken, withCredentials: false })
    .withAutomaticReconnect()
    .configureLogging(LogLevel.Warning)
    .build();
  connection.on("trial.updated", onTrialUpdated);
  if (onPeriod) {
    for (const kind of ["closing", "closed", "reopened"] as const)
      connection.on(`period.${kind}`, (event: PeriodEvent) => onPeriod(kind, event));
  }
  connection.onreconnected(() => void connection.invoke("JoinCompany", companyId));
  await connection.start();
  await connection.invoke("JoinCompany", companyId);
  return connection;
}
