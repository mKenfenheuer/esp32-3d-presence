// SPDX-License-Identifier: Apache-2.0
import { initLive } from "./live";
import { initEditor } from "./editor";
import { initNodePlacement } from "./nodes";
import { initSurvey, initCheckPoints, initTaskButtons } from "./calibration";
import { initHistory } from "./history";
import { initDiagnostics } from "./diagnostics";
import { pollTask, postJson, getJson, showError } from "./util";

const modules: Record<string, (root: HTMLElement) => Promise<void>> = {
  live: initLive,
  editor: initEditor,
  "node-placement": initNodePlacement,
  survey: initSurvey,
  checkpoints: initCheckPoints,
  history: initHistory,
  diagnostics: initDiagnostics,
  enrollment: initEnrollment,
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

document.addEventListener("DOMContentLoaded", () => {
  document.querySelectorAll<HTMLElement>("[data-module]").forEach((el) => {
    const init = modules[el.dataset.module!];
    if (init) init(el).catch((e) => { console.error(e); el.dataset.error = String(e); });
  });
  initTaskButtons();
  // Confirmation for destructive forms.
  document.querySelectorAll<HTMLFormElement>("form[data-confirm]").forEach((f) =>
    f.addEventListener("submit", (e) => { if (!confirm(f.dataset.confirm!)) e.preventDefault(); }));
  // Mobile navigation toggle.
  document.querySelector("[data-nav-toggle]")?.addEventListener("click", () => document.querySelector("[data-nav]")?.classList.toggle("hidden"));
});

// Exposed for inline use and tests.
(window as unknown as Record<string, unknown>).bleloc = { pollTask };
