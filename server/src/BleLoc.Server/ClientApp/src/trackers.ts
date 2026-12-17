// SPDX-License-Identifier: Apache-2.0
// Tracker page: the list of AirTags and other trackers, refreshed every 5 s, with "play sound".
import { getJson, postJson, labelCells, showError, h } from "./util";

interface Tracker {
  id: string;
  currentId: string;
  network: string;
  type: string;
  separated: boolean;
  known: boolean;
  deviceName: string | null;
  alert: boolean;
  present: boolean;
  nodeName: string | null;
  rssi: number;
  roomName: string | null;
  floorName: string | null;
  presentSince: string;
  lastSeen: string;
  canSound: boolean;
  soundStatus: string | null;
}

const TYPES: Record<string, string> = {
  airtag: "AirTag",
  findmy_accessory: "„Wo ist?“-Zubehör",
  airpods: "AirPods",
  apple_device: "Apple-Gerät („Wo ist?“)",
  findhub: "„Mein Gerät finden“-Tracker",
  smarttag: "Galaxy SmartTag",
  tile: "Tile",
  dult: "Tracker",
  dult_apple: "Tracker (Apple-Netzwerk)",
  dult_google: "Tracker (Google-Netzwerk)",
  dult_samsung: "Tracker (Samsung-Netzwerk)",
  dult_amazon: "Tracker (Amazon-Netzwerk)",
};

const NETWORKS: Record<string, string> = {
  apple: "Apple „Wo ist?“",
  google: "Google „Mein Gerät finden“",
  samsung: "Samsung SmartThings Find",
  tile: "Tile",
  dult: "DULT",
};

function since(iso: string): string {
  const minutes = Math.max(0, Math.round((Date.now() - new Date(iso).getTime()) / 60000));
  if (minutes < 60) return `${minutes} min`;
  const hours = Math.floor(minutes / 60);
  if (hours >= 24) return `${Math.floor(hours / 24)} d`;
  return minutes % 60 ? `${hours} h ${minutes % 60} min` : `${hours} h`;
}

function soundText(s: string | null): string | null {
  if (!s) return null;
  if (s === "requested" || s === "started") return "Verbinde …";
  if (s === "ok") return "Spielt Ton ab";
  if (s === "no service") return "Kein Ton für Fremde";
  return `Fehlgeschlagen (${s})`;
}

export async function initTrackers(root: HTMLElement): Promise<void> {
  const body = root.querySelector<HTMLElement>("[data-tracker-body]")!;
  const table = root.querySelector<HTMLTableElement>("table")!;
  const error = root.querySelector<HTMLElement>("[data-error]");
  // A refused sound request stays next to its tracker until the next try; the list refreshes every 5 s.
  const soundErrors = new Map<string, string>();

  const render = (list: Tracker[]) => {
    body.replaceChildren();
    if (!list.length) {
      const tr = h("tr");
      tr.append(h("td", { colspan: "7", class: "muted" }, "Noch keine Tracker empfangen."));
      body.append(tr);
      return;
    }
    for (const t of list) {
      const tr = h("tr", { "data-testid": `tracker-${t.id}` });
      const name = h("td");
      name.append(h("div", { class: "font-medium" }, t.known && t.deviceName ? t.deviceName : TYPES[t.type] ?? t.type));
      name.append(h("div", { class: "muted text-xs" }, NETWORKS[t.network] ?? t.network));
      const status = h("td");
      const badges = h("div", { class: "flex flex-wrap gap-1" });
      if (t.alert) badges.append(h("span", { class: "badge-off" }, "Fremder Tracker"));
      if (t.known) badges.append(h("span", { class: "badge-on" }, "Eigenes Gerät"));
      badges.append(h("span", { class: "badge-neutral" }, !t.present ? "Weg" : t.separated ? "Ohne Besitzer" : "Beim Besitzer"));
      status.append(badges);
      const room = h("td", {}, t.present ? [t.roomName ?? t.nodeName, t.floorName].filter(Boolean).join(" · ") || "–" : "–");
      const rssi = h("td", {}, t.present ? `${Math.round(t.rssi)} dBm` : "–");
      const present = h("td", {}, t.present ? since(t.presentSince) : "–");
      const last = h("td", {}, new Date(t.lastSeen).toLocaleTimeString("de-DE", { hour: "2-digit", minute: "2-digit" }));
      const action = h("td");
      if (t.canSound) {
        const btn = h("button", { class: "btn btn-secondary btn-sm", type: "button", "data-testid": "tracker-sound" }, "Ton abspielen");
        btn.addEventListener("click", async () => {
          btn.disabled = true;
          soundErrors.delete(t.id);
          try {
            await postJson(`Trackers/Sound?id=${encodeURIComponent(t.id)}`, {});
            window.setTimeout(refresh, 1500);
          } catch (e) {
            soundErrors.set(t.id, e instanceof Error ? e.message : String(e));
          }
          btn.disabled = false;
          await refresh();
        });
        action.append(btn);
      }
      const refused = soundErrors.get(t.id);
      const sound = soundText(t.soundStatus);
      if (refused) action.append(h("div", { class: "text-error text-xs mt-1 max-w-64", "data-testid": "tracker-sound-error" }, refused));
      else if (sound) action.append(h("div", { class: "muted text-xs mt-1" }, sound));
      tr.append(name, status, room, rssi, present, last, action);
      body.append(tr);
    }
    labelCells(table);
  };

  const refresh = async () => {
    try {
      render(await getJson<Tracker[]>("Trackers/Data"));
      error?.classList.add("hidden");
    } catch (e) {
      showError(error, e);
    }
  };
  await refresh();
  window.setInterval(() => {
    if (document.visibilityState === "visible") void refresh();
  }, 5000);
}
