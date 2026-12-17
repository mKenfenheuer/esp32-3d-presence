// SPDX-License-Identifier: Apache-2.0
import { initHome } from "./home";
import { initEditor } from "./editor";
import { initNodePlacement } from "./nodes";
import { initSurvey, initCheckPoints, initTaskButtons } from "./calibration";
import { initHistory } from "./history";
import { initDiagnostics } from "./diagnostics";
import { pollTask, postJson, getJson, showError, labelCells } from "./util";
import { initDeviceSetup } from "./device-setup";
import { initTrackers } from "./trackers";

// Inside a frame (Home Assistant app) the host keeps clear of the notch; the server marks ingress requests, this covers the rest.
if (window.self !== window.top) document.documentElement.classList.add("embedded");

const modules: Record<string, (root: HTMLElement) => Promise<void>> = {
  home: initHome,
  trackers: initTrackers,
  editor: initEditor,
  "node-placement": initNodePlacement,
  survey: initSurvey,
  checkpoints: initCheckPoints,
  history: initHistory,
  diagnostics: initDiagnostics,
  enrollment: initEnrollment,
  "device-setup": initDeviceSetup,
};

/** Waits for an IRK from a node after ENROLL_START and fills the form. */
async function initEnrollment(root: HTMLElement): Promise<void> {
  const btn = root.querySelector<HTMLButtonElement>("[data-enroll-start]")!;
  const status = root.querySelector<HTMLElement>("[data-enroll-status]")!;
  const irkInput = document.querySelector<HTMLInputElement>("[name=Irk]");
  btn.addEventListener("click", async () => {
    const node = root.querySelector<HTMLSelectElement>("[name=enrollNode]")!.value;
    const name = root.querySelector<HTMLInputElement>("[name=enrollName]")!.value;
    btn.disabled = true;
    try {
      const started = await postJson<{ since: string }>("Devices/EnrollStart", { nodeId: node, name });
      status.className = "alert-warn";
      status.textContent = "Koppeln Sie das Smartphone jetzt in den Bluetooth-Einstellungen mit dem Knoten …";
      for (let i = 0; i < 240; i++) {
        const r = await getJson<{ irk: string; name: string | null } | null>(`Devices/EnrollResult?since=${encodeURIComponent(started.since)}`);
        if (r) {
          status.className = "alert-info";
          status.textContent = `IRK empfangen${r.name ? ` von „${r.name}“` : ""}. Bitte Namen prüfen und speichern.`;
          if (irkInput) irkInput.value = r.irk;
          const nameInput = document.querySelector<HTMLInputElement>("[name=Name]");
          if (nameInput && !nameInput.value) nameInput.value = r.name ?? name;
          return;
        }
        await new Promise((res) => setTimeout(res, 500));
      }
      status.className = "alert-error";
      status.textContent = "Kein Gerät gekoppelt. Bitte erneut versuchen.";
    } catch (e) { showError(status, e); }
    finally { btn.disabled = false; }
  });
}

/** HA floor and area selects: the chosen name fills the name field while it is empty or still auto-filled. */
function initHaSelects(): void {
  document.querySelectorAll<HTMLSelectElement>("select[data-fill]").forEach((sel) => {
    let filled = "";
    sel.addEventListener("change", () => {
      const scope = sel.closest("form, [data-module]") ?? document;
      const option = sel.selectedOptions[0];
      const target = scope.querySelector<HTMLInputElement>(`[name="${sel.dataset.fill}"]`);
      if (target && (target.value.trim() === "" || target.value === filled)) {
        filled = option?.value ? option.text : "";
        target.value = filled;
      }
      const level = scope.querySelector<HTMLInputElement>('input[name="Level"]');
      if (level && option?.dataset.level) level.value = option.dataset.level;
    });
  });
}

document.addEventListener("DOMContentLoaded", () => {
  document.querySelectorAll<HTMLElement>("[data-module]").forEach((el) => {
    const init = modules[el.dataset.module!];
    if (init) init(el).catch((e) => { console.error(e); el.dataset.error = String(e); });
  });
  initTaskButtons();
  initHaSelects();
  // Column names as cell labels: narrow screens show table rows as lists (app.css).
  document.querySelectorAll<HTMLTableElement>("table.data-table").forEach(labelCells);
  // Confirmation for destructive forms.
  document.querySelectorAll<HTMLFormElement>("form[data-confirm]").forEach((f) =>
    f.addEventListener("submit", (e) => { if (!confirm(f.dataset.confirm!)) e.preventDefault(); }));
  // Narrow screens: the tabs live in a drawer like the Home Assistant sidebar.
  const toggle = document.querySelector<HTMLButtonElement>("[data-nav-toggle]");
  const setDrawer = (open: boolean) => {
    document.body.classList.toggle("drawer-open", open);
    toggle?.setAttribute("aria-expanded", String(open));
  };
  toggle?.addEventListener("click", () => setDrawer(!document.body.classList.contains("drawer-open")));
  document.querySelectorAll("[data-nav-close]").forEach((el) => el.addEventListener("click", () => setDrawer(false)));
  document.addEventListener("keydown", (e) => { if (e.key === "Escape") setDrawer(false); });
});

// Exposed for inline use and tests.
(window as unknown as Record<string, unknown>).bleloc = { pollTask };
