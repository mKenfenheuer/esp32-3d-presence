// SPDX-License-Identifier: Apache-2.0
import { FloorMap, Geometry, Pt, pts } from "./map";
import { getJson, postJson, svgEl, round, showError } from "./util";

type Mode = "room" | "wall" | "stairs" | "passage" | "scale" | "delete";

const HINTS: Record<Mode, string> = {
  room: "Klicken Sie die Ecken des Raums nacheinander an und schließen Sie mit „Fertig“ ab.",
  wall: "Klicken Sie Anfang und Ende jeder Wand. Folgeklicks setzen die Wand fort, „Fertig“ beendet die Kette.",
  stairs: "Klicken Sie die Ecken der Treppenzone an. Sie muss auf beiden Etagen an derselben Stelle liegen.",
  passage: "Klicken Sie die Ecken des Durchgangs (z. B. Terrassentür zwischen Haus und Garten) an.",
  scale: "Klicken Sie zwei Punkte mit bekanntem Abstand an und geben Sie die Strecke in Metern ein.",
  delete: "Klicken Sie auf einen Raum, eine Wand oder eine Zone, um sie zu löschen.",
};

export async function initEditor(root: HTMLElement): Promise<void> {
  const floorId = root.dataset.floorId!;
  const map = new FloorMap(root.querySelector<HTMLElement>("[data-map]")!, "editor-map");
  const hint = root.querySelector<HTMLElement>("[data-hint]")!;
  const error = root.querySelector<HTMLElement>("[data-error]");
  const finish = root.querySelector<HTMLButtonElement>("[data-finish]")!;
  const cancel = root.querySelector<HTMLButtonElement>("[data-cancel]")!;
  const coords = root.querySelector<HTMLElement>("[data-coords]");
  const input = (name: string) => root.querySelector<HTMLInputElement>(`[name="${name}"]`)!;
  let mode: Mode = "room";
  let draft: Pt[] = [];

  const load = async () => {
    const geo = await getJson<Geometry>("Home/Geometry");
    const floor = geo.floors.find((f) => f.id === floorId);
    if (!floor) throw new Error("Etage nicht gefunden");
    map.geometry = geo;
    map.setFloor(floor);
  };

  const drawDraft = () => {
    const g = map.layers.draft;
    g.innerHTML = "";
    if (draft.length > 1) {
      if (mode === "wall" || mode === "scale") svgEl("polyline", { points: pts(draft), class: "map-draft", fill: "none" }, g);
      else svgEl("polygon", { points: pts(draft), class: "map-draft" }, g);
    }
    for (const [x, y] of draft) svgEl("circle", { cx: x, cy: y, r: 0.08, class: "map-point" }, g);
    finish.disabled = !((mode === "room" || mode === "stairs" || mode === "passage") ? draft.length >= 3 : mode === "scale" ? draft.length === 2 : draft.length >= 1);
  };

  const setMode = (m: Mode) => {
    mode = m;
    draft = [];
    hint.textContent = HINTS[m];
    root.querySelectorAll<HTMLButtonElement>("[data-mode]").forEach((b) => b.classList.toggle("tab-active", b.dataset.mode === m));
    root.querySelectorAll<HTMLElement>("[data-for-mode]").forEach((e) => e.classList.toggle("hidden", !e.dataset.forMode!.split(" ").includes(m)));
    drawDraft();
  };

  const run = async (fn: () => Promise<unknown>) => {
    error?.classList.add("hidden");
    try { await fn(); await load(); } catch (e) { showError(error, e); }
  };

  const snap = (v: number) => round(Math.round(v * 10) / 10, 1);

  map.svg.addEventListener("click", async (evt) => {
    const [mx, my] = map.toMap(evt);
    const p: Pt = [snap(mx), snap(my)];
    if (mode === "delete") {
      const t = evt.target as Element;
      const room = t.closest("[data-room]")?.getAttribute("data-room");
      const wall = t.closest("[data-wall]")?.getAttribute("data-wall");
      const zone = t.closest("[data-zone]")?.getAttribute("data-zone");
      const target = wall ? { kind: "wall", id: wall } : zone ? { kind: "zone", id: zone } : room ? { kind: "room", id: room } : null;
      if (target && confirm("Element löschen?")) await run(() => postJson("FloorPlan/DeleteElement", { floorId, ...target }));
      return;
    }
    if (mode === "wall" && draft.length >= 1) {
      const [a] = draft.slice(-1);
      await run(() => postJson("FloorPlan/AddWall", { floorId, x1: a[0], y1: a[1], x2: p[0], y2: p[1], attenuationDb: Number(input("attenuationDb").value || 4) }));
      draft = [p];
      drawDraft();
      return;
    }
    if (mode === "scale" && draft.length >= 2) draft = [];
    draft.push(p);
    drawDraft();
  });

  map.svg.addEventListener("mousemove", (evt) => {
    if (!coords) return;
    const [x, y] = map.toMap(evt);
    coords.textContent = `x ${snap(x).toFixed(1)} m · y ${snap(y).toFixed(1)} m`;
  });

  finish.addEventListener("click", async () => {
    if (mode === "room") {
      const name = input("roomName").value.trim();
      if (!name) { showError(error, "Bitte einen Raumnamen eingeben."); return; }
      await run(() => postJson("FloorPlan/AddRoom", { floorId, name, id: input("roomId").value.trim() || null, haAreaId: input("haAreaId").value.trim() || null, polygon: draft }));
      input("roomName").value = ""; input("roomId").value = ""; input("haAreaId").value = "";
    } else if (mode === "stairs" || mode === "passage") {
      await run(() => postJson("FloorPlan/AddZone", { floorId, kind: mode, name: input("zoneName").value.trim(), polygon: draft }));
    } else if (mode === "scale") {
      const distance = Number(input("distance").value.replace(",", "."));
      if (!(distance > 0)) { showError(error, "Bitte die Strecke in Metern eingeben."); return; }
      const [a, b] = draft;
      await run(() => postJson("FloorPlan/SetScale", { floorId, x1: a[0], y1: a[1], x2: b[0], y2: b[1], distance }));
    }
    draft = [];
    drawDraft();
  });

  cancel.addEventListener("click", () => { draft = []; drawDraft(); });
  document.addEventListener("keydown", (e) => { if (e.key === "Escape") { draft = []; drawDraft(); } });
  root.querySelectorAll<HTMLButtonElement>("[data-mode]").forEach((b) => b.addEventListener("click", () => setMode(b.dataset.mode as Mode)));

  await load();
  setMode("room");
  root.dataset.ready = "true";
}
