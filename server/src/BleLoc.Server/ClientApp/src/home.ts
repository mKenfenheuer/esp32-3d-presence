// SPDX-License-Identifier: Apache-2.0
// Home screen: the map with lists, details and hints. The element in ./home was the Home Assistant panel;
// here a small adapter stands in for Home Assistant's `hass` object and talks to /ui/api directly.
import "./home/bleloc-home.js";
import { basePath } from "./util";

type Msg = { type: string; [key: string]: unknown };
type Listener = (message: unknown) => void;

interface HomeElement extends HTMLElement {
  hass: unknown;
  narrow: boolean;
}

function token(): string {
  return document.querySelector<HTMLMetaElement>('meta[name="csrf-token"]')?.content ?? "";
}

async function api<T = unknown>(method: string, path: string, body?: unknown): Promise<T> {
  const r = await fetch(basePath() + "ui/api/" + path, {
    method,
    credentials: "same-origin",
    headers: {
      Accept: "application/json",
      ...(body !== undefined ? { "Content-Type": "application/json" } : {}),
      ...(method !== "GET" ? { RequestVerificationToken: token() } : {}),
    },
    body: body !== undefined ? JSON.stringify(body) : undefined,
  });
  const text = await r.text();
  let data: unknown = null;
  try {
    data = text ? JSON.parse(text) : null;
  } catch {
    /* not JSON, e.g. a proxy error page */
  }
  if (!r.ok) {
    const message = (data as { error?: string } | null)?.error;
    throw new Error(message || `${r.status} ${r.statusText}`);
  }
  return data as T;
}

const id = (value: unknown) => encodeURIComponent(String(value));
const pick = (msg: Msg, keys: string[]) => Object.fromEntries(keys.filter((k) => msg[k] !== undefined && msg[k] !== "").map((k) => [k, msg[k]]));

interface Floor {
  id: string;
  plan?: { url?: string } | null;
  plan_path?: string | null;
}

/** The commands the element sends, as the integration's WebSocket commands translated them before. */
async function callWS(msg: Msg): Promise<unknown> {
  switch (msg.type) {
    case "bleloc/entries":
      return [{ entry_id: "local", title: "BLE-Loc", connected: true }];
    case "bleloc/state": {
      const [site, state, discovered, placement] = await Promise.all([
        api<{ floors?: Floor[] }>("GET", "site"),
        api("GET", "state"),
        api("GET", "discovered").catch(() => []),
        api("GET", "placement").catch(() => []),
      ]);
      // Plan images load with the page's own login, relative to the app (ingress path included).
      for (const floor of site.floors ?? []) floor.plan_path = floor.plan?.url ? basePath() + floor.plan.url.replace(/^\//, "") : null;
      return { entry_id: "local", title: "BLE-Loc", connected: true, is_admin: true, web_ui: null, site, state, discovered, placement };
    }
    case "auth/sign_path":
      return { path: msg.path };
    case "bleloc/discovered":
      return api("GET", "discovered");
    case "bleloc/node/position":
      return api("PUT", `nodes/${id(msg.node_id)}/position`, { floor_id: msg.floor_id ?? null, x: msg.x ?? null, y: msg.y ?? null, z: msg.z ?? null });
    case "bleloc/placement":
      return api("GET", "placement");
    case "bleloc/node/identify":
      return api("POST", `nodes/${id(msg.node_id)}/identify?seconds=10`);
    case "bleloc/node/update":
      return api("POST", `nodes/${id(msg.node_id)}/update`);
    case "bleloc/node/adopt":
      return api("POST", "discovered/adopt", pick(msg, ["host", "port", "name", "admin"]));
    case "bleloc/setup/scan":
      return api(msg.active === false ? "DELETE" : "POST", "setup/scan");
    case "bleloc/setup/candidates":
      return api("GET", "setup/candidates");
    case "bleloc/setup/start":
      return api("POST", "setup", pick(msg, ["candidate_id", "name", "kind", "person", "method"]));
    case "bleloc/setup/status":
      return api("GET", `setup/${id(msg.setup_id)}`);
    case "bleloc/setup/cancel":
      return api("DELETE", `setup/${id(msg.setup_id)}`);
    case "bleloc/trackers":
      return api("GET", "trackers");
    case "bleloc/tracker/sound":
      return api("POST", `trackers/${id(msg.tracker_id)}/sound`);
    default:
      throw new Error(`Unknown command ${msg.type}`);
  }
}

/** Live messages of the server (snapshot, device, node, room, removed, config_changed); reconnects on its own. */
function subscribe(listener: Listener): () => void {
  let socket: WebSocket | null = null;
  let closed = false;
  let delay = 1000;
  let timer = 0;
  const open = () => {
    const url = new URL(basePath() + "ui/api/ws", location.href);
    url.protocol = url.protocol === "https:" ? "wss:" : "ws:";
    socket = new WebSocket(url);
    socket.onopen = () => (delay = 1000);
    socket.onmessage = (e) => {
      try {
        listener(JSON.parse(e.data as string));
      } catch {
        /* ignore broken messages */
      }
    };
    socket.onclose = () => {
      if (closed) return;
      timer = window.setTimeout(open, delay);
      delay = Math.min(delay * 2, 30000);
    };
  };
  open();
  return () => {
    closed = true;
    clearTimeout(timer);
    socket?.close();
  };
}

export async function initHome(root: HTMLElement): Promise<void> {
  const dark = window.matchMedia("(prefers-color-scheme: dark)");
  const narrow = window.matchMedia("(max-width: 870px)");
  const lang = document.documentElement.lang || "de";
  const hass = () => ({
    language: lang,
    locale: { language: lang },
    themes: { darkMode: dark.matches },
    user: { is_admin: true },
    callWS,
    connection: {
      subscribeMessage: async (listener: Listener, _msg: Msg) => subscribe(listener),
    },
  });

  const el = document.createElement("bleloc-home") as HomeElement;
  el.setAttribute("standalone", "");
  el.narrow = narrow.matches;
  root.append(el);
  el.hass = hass();
  dark.addEventListener("change", () => (el.hass = hass()));
  narrow.addEventListener("change", () => (el.narrow = narrow.matches));
}
