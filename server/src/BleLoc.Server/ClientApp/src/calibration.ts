// SPDX-License-Identifier: Apache-2.0
import { FloorMap, Geometry, floorTabs } from "./map";
import { getJson, postJson, svgEl, round, showError, pollTask, TaskState } from "./util";

interface SurveyPoint { x: number; y: number; nodes: number }
interface CheckPointDto { id: number; name: string; floorId: string; x: number; y: number; roomId: string | null }

function progress(el: HTMLElement | null, t: TaskState) {
  if (!el) return;
  el.classList.remove("hidden");
  const pct = Math.round(t.progress * 100);
  el.textContent = t.done
    ? (t.error ? `Fehler: ${t.error}` : `Fertig: ${t.result}`)
    : `Messung läuft … ${pct} % (${t.samples} Messwerte)`;
  el.dataset.done = String(t.done);
  el.className = t.done ? (t.error ? "alert-error" : "alert-info") : "alert-warn";
}

/** Radio map survey: click a position, the server records 10 s of RSSI for the reference device. */
export async function initSurvey(root: HTMLElement): Promise<void> {
  const map = new FloorMap(root.querySelector<HTMLElement>("[data-map]")!, "survey-map");
  const tabs = root.querySelector<HTMLElement>("[data-floor-tabs]")!;
  const device = root.querySelector<HTMLSelectElement>("[name=surveyDevice]")!;
  const status = root.querySelector<HTMLElement>("[data-status]");
  const error = root.querySelector<HTMLElement>("[data-error]");
  const count = root.querySelector<HTMLElement>("[data-point-count]");
  let busy = false;

  const drawPoints = async () => {
    if (!map.floor) return;
    const points = await getJson<SurveyPoint[]>(`Calibration/SurveyPoints?floorId=${encodeURIComponent(map.floor.id)}`);
    map.layers.overlay.innerHTML = "";
    for (const p of points) svgEl("circle", { cx: p.x, cy: p.y, r: 0.12, class: "map-point", "data-testid": "survey-point" }, map.layers.overlay);
    if (count) count.textContent = String(points.length);
  };

  const geo = await getJson<Geometry>("Home/Geometry");
  map.setGeometry(geo);
  floorTabs(tabs, geo.floors, map.floor?.id ?? null, (f) => { map.setFloor(f); void drawPoints(); });
  await drawPoints();

  map.svg.addEventListener("click", async (evt) => {
    if (busy || !map.floor) return;
    const [x, y] = map.toMap(evt);
    busy = true;
    error?.classList.add("hidden");
    try {
      svgEl("circle", { cx: x, cy: y, r: 0.25, class: "map-marker" }, map.layers.draft);
      await postJson("Calibration/StartSurvey", { deviceId: device.value, floorId: map.floor.id, x: round(x, 2), y: round(y, 2) });
      await pollTask("Calibration/Task", (t) => progress(status, t));
      await drawPoints();
    } catch (e) { showError(error, e); }
    finally { busy = false; map.layers.draft.innerHTML = ""; }
  });

  root.querySelector<HTMLButtonElement>("[data-clear-points]")?.addEventListener("click", async () => {
    if (!map.floor || !confirm("Alle Messpunkte dieser Etage löschen?")) return;
    await postJson("Calibration/ClearSurvey", { floorId: map.floor.id });
    await drawPoints();
  });
  root.dataset.ready = "true";
}

/** Check points: click to create, then validate with a device. */
export async function initCheckPoints(root: HTMLElement): Promise<void> {
  const map = new FloorMap(root.querySelector<HTMLElement>("[data-map]")!, "checkpoint-map");
  const tabs = root.querySelector<HTMLElement>("[data-floor-tabs]")!;
  const nameInput = root.querySelector<HTMLInputElement>("[name=checkPointName]")!;
  const error = root.querySelector<HTMLElement>("[data-error]");

  const draw = async () => {
    if (!map.floor) return;
    const cps = await getJson<CheckPointDto[]>("Calibration/CheckPoints");
    map.layers.overlay.innerHTML = "";
    for (const c of cps.filter((c) => c.floorId === map.floor!.id)) {
      svgEl("circle", { cx: c.x, cy: c.y, r: 0.2, class: "map-marker" }, map.layers.overlay);
      const t = svgEl("text", { x: c.x, y: c.y - 0.3, "text-anchor": "middle", class: "map-device-label" }, map.layers.overlay);
      t.textContent = c.name;
    }
  };

  const geo = await getJson<Geometry>("Home/Geometry");
  map.setGeometry(geo);
  floorTabs(tabs, geo.floors, map.floor?.id ?? null, (f) => { map.setFloor(f); void draw(); });
  await draw();

  map.svg.addEventListener("click", async (evt) => {
    if (!map.floor) return;
    const [x, y] = map.toMap(evt);
    const room = map.roomAt(x, y);
    const name = nameInput.value.trim() || `Prüfpunkt ${room?.name ?? ""}`.trim();
    try {
      await postJson("Calibration/AddCheckPoint", { name, floorId: map.floor.id, x: round(x, 2), y: round(y, 2), roomId: room?.id ?? null });
      location.reload();
    } catch (e) { showError(error, e); }
  });
  root.dataset.ready = "true";
}

/** Generic "start task + poll" buttons (validation, reference RSSI). */
export function initTaskButtons(): void {
  document.querySelectorAll<HTMLButtonElement>("[data-task-start]").forEach((btn) => {
    btn.addEventListener("click", async () => {
      const status = document.querySelector<HTMLElement>(btn.dataset.taskStatus || "[data-task-status]");
      const body: Record<string, unknown> = {};
      for (const [k, v] of Object.entries(btn.dataset)) {
        if (k.startsWith("arg")) body[k.charAt(3).toLowerCase() + k.slice(4)] = v;
      }
      // data-select-node-id="#sel" → body.nodeId = value of #sel
      for (const [k, v] of Object.entries(btn.dataset)) {
        if (k.startsWith("select") && v) body[k.charAt(6).toLowerCase() + k.slice(7)] = document.querySelector<HTMLInputElement | HTMLSelectElement>(v)?.value ?? "";
      }
      btn.disabled = true;
      try {
        await postJson(btn.dataset.taskStart!, body);
        const t = await pollTask("Calibration/Task", (t) => progress(status, t));
        if (t && !t.error && btn.dataset.reload === "true") setTimeout(() => location.reload(), 1500);
      } catch (e) { showError(status, e); }
      finally { btn.disabled = false; }
    });
  });
}
