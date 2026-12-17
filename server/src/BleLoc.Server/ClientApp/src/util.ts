// SPDX-License-Identifier: Apache-2.0
/** Base path of the app ("/" or the Home Assistant ingress path), always with a trailing slash. */
export function basePath(): string {
  const b = document.body.dataset.base || "/";
  return b.endsWith("/") ? b : b + "/";
}

export function url(path: string): string {
  return basePath() + path.replace(/^\//, "");
}

export function token(): string {
  return (document.querySelector('meta[name="csrf-token"]') as HTMLMetaElement | null)?.content ?? "";
}

/**
 * Sends a changing request with the page's antiforgery token. When the server no longer accepts the
 * token (the cookie behind it is gone, for example after the Companion app was in the background),
 * the page fetches a fresh one and repeats the request once instead of asking for a reload.
 */
export async function sendWithToken(input: string, init: RequestInit): Promise<Response> {
  const send = () => fetch(input, { ...init, credentials: "same-origin", headers: { ...(init.headers as Record<string, string>), RequestVerificationToken: token() } });
  const r = await send();
  if (r.status !== 400 || !(await isAntiforgeryError(r.clone()))) return r;
  if (!(await refreshToken())) return r;
  return send();
}

async function isAntiforgeryError(r: Response): Promise<boolean> {
  try {
    return ((await r.json()) as { code?: string } | null)?.code === "antiforgery";
  } catch {
    return false;
  }
}

async function refreshToken(): Promise<boolean> {
  try {
    const r = await fetch(url("ui/api/csrf"), { headers: { Accept: "application/json" }, credentials: "same-origin" });
    if (!r.ok) return false;
    const fresh = ((await r.json()) as { token?: string }).token;
    const meta = document.querySelector('meta[name="csrf-token"]') as HTMLMetaElement | null;
    if (!fresh || !meta) return false;
    meta.content = fresh;
    return true;
  } catch {
    return false;
  }
}

export async function getJson<T>(path: string): Promise<T> {
  const r = await fetch(url(path), { headers: { Accept: "application/json" }, credentials: "same-origin" });
  if (!r.ok) throw new Error(`${r.status} ${r.statusText}`);
  return (await r.json()) as T;
}

export async function postJson<T>(path: string, body: unknown): Promise<T> {
  const r = await sendWithToken(url(path), {
    method: "POST",
    headers: { "Content-Type": "application/json", Accept: "application/json" },
    body: JSON.stringify(body ?? {}),
  });
  const text = await r.text();
  const data = text ? JSON.parse(text) : null;
  if (!r.ok) throw new Error((data && (data.error || data.title)) || `${r.status} ${r.statusText}`);
  return data as T;
}

export function svgEl<K extends keyof SVGElementTagNameMap>(tag: K, attrs: Record<string, string | number> = {}, parent?: Element): SVGElementTagNameMap[K] {
  const e = document.createElementNS("http://www.w3.org/2000/svg", tag);
  for (const [k, v] of Object.entries(attrs)) e.setAttribute(k, String(v));
  if (parent) parent.appendChild(e);
  return e;
}

export function h<K extends keyof HTMLElementTagNameMap>(tag: K, attrs: Record<string, string> = {}, text?: string): HTMLElementTagNameMap[K] {
  const e = document.createElement(tag);
  for (const [k, v] of Object.entries(attrs)) e.setAttribute(k, v);
  if (text !== undefined) e.textContent = text;
  return e;
}

export function round(v: number, digits = 2): number {
  const f = Math.pow(10, digits);
  return Math.round(v * f) / f;
}

export function showError(target: HTMLElement | null, err: unknown): void {
  const msg = err instanceof Error ? err.message : String(err);
  if (target) {
    target.textContent = msg;
    target.classList.remove("hidden");
  } else {
    alert(msg);
  }
}

/** Polls the given endpoint until the returned object has done=true. */
export async function pollTask(path: string, onUpdate: (t: TaskState) => void): Promise<TaskState> {
  for (;;) {
    const t = await getJson<TaskState | null>(path);
    if (t) onUpdate(t);
    if (!t || t.done) return t as TaskState;
    await new Promise((r) => setTimeout(r, 500));
  }
}

export interface TaskState {
  kind: string;
  deviceId: string;
  progress: number;
  samples: number;
  done: boolean;
  result: string | null;
  error: string | null;
}

/** Copies each header text to the cells of its column as data-label. */
export function labelCells(table: HTMLTableElement): void {
  const heads = Array.from(table.tHead?.rows[0]?.cells ?? []).map((c) => c.textContent?.trim() ?? "");
  for (const body of Array.from(table.tBodies))
    for (const row of Array.from(body.rows))
      Array.from(row.cells).forEach((cell, i) => { if (heads[i] && !cell.dataset.label) cell.dataset.label = heads[i]; });
}
