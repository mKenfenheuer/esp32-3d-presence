// SPDX-License-Identifier: Apache-2.0
// "Gerät hinzufügen": scan, pick a device by name, pair at the nearest node, done.
import { getJson, postJson, url } from "./util";

interface Candidate {
  id: string;
  label: string;
  name: string | null;
  vendor: string | null;
  kind: "private" | "fixed" | "ibeacon" | "findmy";
  method: "add" | "pair" | "phone";
  canPhonePair: boolean;
  canNodePair: boolean;
  rssi: number;
  nodeId: string | null;
  nodeName: string | null;
}

interface Status {
  id: string;
  state: "waiting" | "done" | "failed";
  method: string;
  nodeName: string | null;
  deviceId: string | null;
  deviceName: string | null;
  error: string | null;
  hint?: string | null;
  attempts?: number;
}

const KIND_TEXT: Record<Candidate["kind"], string> = {
  private: "wechselnde Adresse",
  fixed: "feste Adresse",
  ibeacon: "iBeacon",
  findmy: "Find My",
};

function el<K extends keyof HTMLElementTagNameMap>(tag: K, cls = "", text = ""): HTMLElementTagNameMap[K] {
  const e = document.createElement(tag);
  if (cls) e.className = cls;
  if (text) e.textContent = text;
  return e;
}

/** Signal strength as 1 to 4 bars. */
function bars(rssi: number): HTMLElement {
  const n = rssi >= -60 ? 4 : rssi >= -70 ? 3 : rssi >= -80 ? 2 : 1;
  const box = el("span", "flex h-4 shrink-0 items-end gap-0.5");
  box.title = `${Math.round(rssi)} dBm`;
  box.setAttribute("aria-label", box.title);
  for (let i = 1; i <= 4; i++) {
    const bar = el("span", `w-1 rounded-sm ${i <= n ? "bg-primary" : "bg-divider"}`);
    bar.style.height = `${i * 25}%`;
    box.append(bar);
  }
  return box;
}

export async function initDeviceSetup(root: HTMLElement): Promise<void> {
  const q = <T extends HTMLElement>(s: string) => root.querySelector<T>(s)!;
  const scanBtn = q<HTMLButtonElement>("[data-scan]");
  const intro = q<HTMLElement>("[data-intro]");
  const listBox = q<HTMLElement>("[data-list-box]");
  const list = q<HTMLUListElement>("[data-list]");
  const filter = q<HTMLInputElement>("[data-filter]");
  const scanState = q<HTMLElement>("[data-scan-state]");
  const formBox = q<HTMLElement>("[data-form-box]");
  const selLabel = q<HTMLElement>("[data-sel-label]");
  const selDetail = q<HTMLElement>("[data-sel-detail]");
  const nameInput = q<HTMLInputElement>("[data-name]");
  const kindSelect = q<HTMLSelectElement>("[data-kind]");
  const personInput = q<HTMLInputElement>("[data-person]");
  const hint = q<HTMLElement>("[data-method-hint]");
  const goBtn = q<HTMLButtonElement>("[data-go]");
  const phoneBtn = q<HTMLButtonElement>("[data-phone]");
  const backBtn = q<HTMLButtonElement>("[data-back]");
  const status = q<HTMLElement>("[data-status]");

  let candidates: Candidate[] = [];
  let selected: Candidate | null = null;
  let polling = false;
  let pollTimer = 0;
  let setupId: string | null = null;
  let otherMethod: "pair" | "phone" | null = null;

  const showStatus = (cls: string, text: string) => {
    status.className = cls;
    status.classList.remove("hidden");
    status.textContent = text;
  };

  const renderList = () => {
    const f = filter.value.trim().toLowerCase();
    const shown = candidates.filter((c) => !f || [c.label, c.vendor, c.nodeName, c.id].some((v) => v?.toLowerCase().includes(f)));
    list.replaceChildren();
    if (!shown.length) {
      list.append(el("li", "muted px-3 py-3", candidates.length ? "Keine Treffer." : "Noch kein Gerät empfangen …"));
      return;
    }
    for (const c of shown) {
      const li = el("li");
      const b = el("button", "flex w-full items-center gap-3 px-3 py-2 text-left hover:bg-surface/60");
      b.type = "button";
      b.dataset.testid = `setup-candidate`;
      const text = el("span", "min-w-0 flex-1");
      text.append(el("span", `block truncate ${c.name ? "font-medium" : ""}`, c.label));
      const detail = [KIND_TEXT[c.kind], c.name && c.vendor ? c.vendor : null, c.nodeName ? `bei ${c.nodeName}` : null].filter(Boolean).join(" · ");
      text.append(el("span", "muted block truncate text-xs", detail));
      b.append(text, bars(c.rssi));
      b.addEventListener("click", () => select(c));
      li.append(b);
      list.append(li);
    }
  };

  const poll = async () => {
    if (!polling) return;
    try {
      const r = await getJson<{ active: boolean; candidates: Candidate[] }>("Devices/Scan");
      candidates = r.candidates;
      scanState.textContent = r.active ? `Suche läuft · ${candidates.length === 1 ? "1 Gerät" : `${candidates.length} Geräte`} in Reichweite` : "Suche beendet.";
      if (!r.active) stopScan(false);
      renderList();
    } catch (e) {
      scanState.textContent = String(e);
    }
    if (polling) pollTimer = window.setTimeout(poll, 2000);
  };

  const startScan = async () => {
    scanBtn.disabled = true;
    try {
      await postJson("Devices/ScanStart", {});
      intro.classList.add("hidden");
      listBox.classList.remove("hidden");
      formBox.classList.add("hidden");
      polling = true;
      scanBtn.textContent = "Suche beenden";
      await poll();
    } catch (e) {
      intro.textContent = String(e);
    } finally {
      scanBtn.disabled = false;
    }
  };

  const stopScan = (tellServer = true) => {
    polling = false;
    window.clearTimeout(pollTimer);
    scanBtn.textContent = "Suchen";
    if (tellServer) postJson("Devices/ScanStop", {}).catch(() => undefined);
  };

  const select = (c: Candidate) => {
    selected = c;
    listBox.classList.add("hidden");
    formBox.classList.remove("hidden");
    status.classList.add("hidden");
    selLabel.textContent = c.label;
    selDetail.textContent = [KIND_TEXT[c.kind], c.vendor, c.nodeName ? `am stärksten bei ${c.nodeName}` : null, `${c.rssi} dBm`].filter(Boolean).join(" · ");
    nameInput.value = c.name ?? "";
    nameInput.placeholder = c.label;
    kindSelect.value = c.kind === "private" ? "person" : "item";
    goBtn.disabled = false;
    const both = c.kind === "private" && c.canNodePair && c.canPhonePair;
    otherMethod = both ? (c.method === "pair" ? "phone" : "pair") : null;
    phoneBtn.classList.toggle("hidden", !otherMethod);
    phoneBtn.textContent = otherMethod === "pair" ? "Knoten sendet Kopplungsanfrage" : "Gerät koppelt selbst";
    if (both) {
      goBtn.textContent = c.method === "pair" ? "Knoten sendet Kopplungsanfrage" : "Gerät koppelt selbst";
      hint.textContent = "Das Gerät wechselt seine Adresse, daher braucht BLE-Loc seinen Schlüssel (IRK). Handys koppeln meist selbst: Einstellungen → Bluetooth öffnen und „BLE-Loc“ antippen. Uhren wie die Pebble können keine Kopplung starten: wähle „Knoten sendet Kopplungsanfrage“ und bestätige die Anfrage auf der Uhr. Solange die Uhr mit einem Handy verbunden ist, nimmt sie kein anderes Gerät an. Schalte deshalb vorher Bluetooth am Handy in den Einstellungen aus.";
    } else if (c.method === "add") {
      goBtn.textContent = "Hinzufügen";
      hint.textContent = "Das Gerät sendet eine feste Kennung. BLE-Loc kann es direkt verfolgen.";
    } else if (c.method === "pair") {
      goBtn.textContent = "Koppeln";
      hint.textContent = `Das Gerät wechselt seine Adresse. ${c.nodeName ?? "Der nächste Knoten"} koppelt sich damit und holt den Schlüssel (IRK). Bestätige danach die Kopplungsanfrage auf dem Gerät.`;
    } else {
      goBtn.textContent = "Koppeln";
      hint.textContent = "Das Gerät wechselt seine Adresse und lässt sich nicht direkt ansprechen. Nach dem Start erscheint der Knoten als „BLE-Loc“ in den Bluetooth-Einstellungen des Geräts.";
    }
    nameInput.focus();
  };

  const run = async (method?: "phone" | "pair") => {
    if (!selected) return;
    goBtn.disabled = true;
    phoneBtn.disabled = true;
    try {
      let s = await postJson<Status>("Devices/Setup", {
        candidateId: selected.id,
        name: nameInput.value.trim() || selected.label,
        kind: kindSelect.value,
        person: personInput.value.trim() || null,
        method: method ?? null,
      });
      setupId = s.id;
      if (s.state === "waiting") {
        showStatus("alert-warn", s.method === "pair"
          ? `${s.nodeName} verbindet sich mit dem Gerät. Bestätige jetzt die Kopplungsanfrage auf dem Gerät …`
          : `Öffne auf dem Gerät Einstellungen → Bluetooth und tippe auf „BLE-Loc“. ${s.nodeName} wartet 90 Sekunden …`);
        let shown: string | null = null;
        while (s.state === "waiting") {
          await new Promise((r) => setTimeout(r, 1000));
          s = await getJson<Status>(`Devices/SetupStatus?id=${encodeURIComponent(s.id)}`);
          const retry = s.state === "waiting" && s.hint ? `${s.hint} (Versuch ${s.attempts ?? 2})` : null;
          if (retry && retry !== shown) {
            shown = retry;
            showStatus("alert-warn", retry);
          }
        }
      }
      if (s.state === "done") {
        stopScan();
        showStatus("alert-info", `„${s.deviceName}“ ist eingelernt. Die Seite lädt neu …`);
        window.setTimeout(() => window.location.reload(), 1200);
        return;
      }
      showStatus("alert-error", s.error ?? "Das Einlernen ist fehlgeschlagen.");
    } catch (e) {
      showStatus("alert-error", e instanceof Error ? e.message : String(e));
    }
    goBtn.disabled = false;
    phoneBtn.disabled = false;
  };

  scanBtn.addEventListener("click", () => (polling ? stopScan() : startScan()));
  filter.addEventListener("input", renderList);
  backBtn.addEventListener("click", () => {
    if (setupId) postJson(`Devices/SetupCancel?id=${encodeURIComponent(setupId)}`, {}).catch(() => undefined);
    setupId = null;
    selected = null;
    formBox.classList.add("hidden");
    listBox.classList.remove("hidden");
    if (!polling) void startScan();
  });
  goBtn.addEventListener("click", () => void run());
  phoneBtn.addEventListener("click", () => void run(otherMethod ?? "phone"));
  window.addEventListener("pagehide", () => {
    if (!polling) return;
    const csrf = document.querySelector<HTMLMetaElement>('meta[name="csrf-token"]')?.content ?? "";
    void fetch(url("Devices/ScanStop"), { method: "POST", keepalive: true, credentials: "same-origin", headers: { RequestVerificationToken: csrf } }).catch(() => undefined);
  });
}
