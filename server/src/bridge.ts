// HTTP client for the FrataToolsMcpBridge add-in running inside Revit.
// Each Revit version listens on its own port: 47800 + (year % 100), e.g. Revit 2026 -> 47826.
const BASE_PORT = 47800;
const KNOWN_YEARS = [2027, 2026, 2025, 2024, 2023, 2022];
const TIMEOUT_MS = Number(process.env.REVIT_BRIDGE_TIMEOUT_MS ?? 120_000);
const PROBE_TIMEOUT_MS = 800;

const urlForYear = (year: number) => `http://127.0.0.1:${BASE_PORT + (year % 100)}`;

type Envelope<T> = { ok: boolean; result?: T; error?: string };

async function post<T>(baseUrl: string, command: string, args: object, timeoutMs: number): Promise<T> {
  const res = await fetch(`${baseUrl}/rpc`, {
    method: "POST",
    headers: { "content-type": "application/json" },
    body: JSON.stringify({ command, args }),
    signal: AbortSignal.timeout(timeoutMs),
  });
  const body = (await res.json()) as Envelope<T>;
  if (!body.ok) throw new Error(body.error ?? `Bridge error (HTTP ${res.status})`);
  return body.result as T;
}

export type RevitInstance = { year: number; url: string; document: string | null };

/** Every Revit version that currently has the bridge loaded. */
export async function listRevitInstances(): Promise<RevitInstance[]> {
  const probes = KNOWN_YEARS.map(async (year) => {
    try {
      const ping = await post<{ document?: string }>(urlForYear(year), "ping", {}, PROBE_TIMEOUT_MS);
      return { year, url: urlForYear(year), document: ping.document ?? null };
    } catch {
      return null;
    }
  });
  return (await Promise.all(probes)).filter((i): i is RevitInstance => i !== null);
}

/**
 * Resolves which Revit to talk to: REVIT_BRIDGE_URL, else REVIT_VERSION (e.g. "2026"),
 * else the newest running Revit with the bridge loaded.
 */
async function resolveUrl(): Promise<string> {
  if (process.env.REVIT_BRIDGE_URL) return process.env.REVIT_BRIDGE_URL;
  if (process.env.REVIT_VERSION) return urlForYear(Number(process.env.REVIT_VERSION));

  const [newest] = await listRevitInstances();
  if (!newest) {
    throw new Error(
      "No Revit with the FrataToolsMcpBridge add-in was found (ports 47822-47827). " +
        "Open Revit 2022-2027 with the add-in installed, or set REVIT_VERSION / REVIT_BRIDGE_URL.",
    );
  }
  return newest.url;
}

export async function callRevit<T = unknown>(command: string, args: object = {}): Promise<T> {
  const url = await resolveUrl();
  try {
    return await post<T>(url, command, args, TIMEOUT_MS);
  } catch (e) {
    if (e instanceof TypeError || (e instanceof DOMException && e.name !== "AbortError")) {
      throw new Error(`Cannot reach the Revit bridge at ${url}. Is Revit still open? (${e})`);
    }
    throw e;
  }
}
