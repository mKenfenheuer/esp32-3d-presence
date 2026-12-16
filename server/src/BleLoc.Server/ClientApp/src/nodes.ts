// SPDX-License-Identifier: Apache-2.0
import { FloorMap, GeoFloor, GeoNode, Geometry, Pt, floorTabs, cssEscape } from "./map";
import { connectLive } from "./live";
import { getJson, h, postJson, round, showError, svgEl, url } from "./util";

/** Pointer travel in pixels before a press counts as a drag and not as a click. */
const DRAG_THRESHOLD = 4;
const GRID = 0.1;

interface Drag {
  id: string;
  startX: number;
  startY: number;
  moved: boolean;
  /** Ghost that follows the pointer while a node comes from the list. */
  ghost: HTMLElement | null;
  fromList: boolean;
}

/**
 * Node placement: drag nodes from the list onto the plan, move placed nodes on
 * the plan, click a node for its height, identify and removal.
 */
export async function initNodePlacement(root: HTMLElement): Promise<void> {
  const map = new FloorMap(root.querySelector<HTMLElement>("[data-map]")!, "nodes-map");
  const tabs = root.querySelector<HTMLElement>("[data-floor-tabs]")!;
  const palette = root.querySelector<HTMLElement>("[data-node-palette]")!;
  const detail = root.querySelector<HTMLElement>("[data-node-detail]")!;
  const status = root.querySelector<HTMLElement>("[data-map-status]")!;
  const error = root.querySelector<HTMLElement>("[data-error]");
  let geo: Geometry = { floors: [], nodes: [] };
  let selected: string | null = null;
  let drag: Drag | null = null;

  const node = (id: string) => geo.nodes.find((n) => n.id === id) ?? null;
  const floorOf = (n: GeoNode) => geo.floors.find((f) => f.id === n.floorId) ?? null;
  const label = (n: GeoNode) => n.name || n.id;
  const placed = (n: GeoNode) => n.floorId !== null && n.x !== null && n.y !== null;

  const where = (n: GeoNode): string => {
    const f = floorOf(n);
    if (!placed(n) || !f) return "nicht platziert";
    const room = f.id === map.floor?.id ? map.roomAt(n.x!, n.y!) : null;
    return `${f.name}${room ? " · " + room.name : ""} · ${n.x!.toFixed(1)} / ${n.y!.toFixed(1)} m · ${n.z.toFixed(1)} m hoch`;
  };

  /** Floor plan metres for a pointer position, snapped to the grid and kept on the floor. */
  const mapPoint = (evt: PointerEvent): Pt => {
    const f = map.floor!;
    let [x, y] = map.toMap(evt);
    if (!evt.altKey) { x = Math.round(x / GRID) * GRID; y = Math.round(y / GRID) * GRID; }
    return [round(Math.min(Math.max(x, 0), f.width), 2), round(Math.min(Math.max(y, 0), f.depth), 2)];
  };

  const overMap = (evt: PointerEvent): boolean => {
    const r = map.svg.getBoundingClientRect();
    return evt.clientX >= r.left && evt.clientX <= r.right && evt.clientY >= r.top && evt.clientY <= r.bottom;
  };

  const showStatus = (p: Pt | null) => {
    if (!p) { status.textContent = ""; return; }
    const room = map.roomAt(p[0], p[1]);
    status.textContent = `${map.floor!.name}${room ? " · " + room.name : ""} · ${p[0].toFixed(1)} / ${p[1].toFixed(1)} m`;
  };

  const updateTableRow = (n: GeoNode) => {
    const row = document.querySelector(`[data-node-position="${cssEscape(n.id)}"]`);
    const f = floorOf(n);
    if (row) row.textContent = placed(n) && f ? `${f.name} · ${n.x!.toFixed(1)} / ${n.y!.toFixed(1)} m` : "nicht platziert";
  };

  const renderMap = () => {
    map.renderNodes();
    for (const g of map.layers.nodes.querySelectorAll<SVGGElement>("[data-node]")) {
      if (g.dataset.node === selected) g.querySelector("rect")?.classList.add("selected");
    }
  };

  const renderPalette = () => {
    palette.innerHTML = "";
    const current = map.floor?.id ?? null;
    const groups: [string, GeoNode[]][] = [
      ["Nicht platziert", geo.nodes.filter((n) => !placed(n))],
      [map.floor ? `Auf ${map.floor.name}` : "Auf dieser Etage", geo.nodes.filter((n) => placed(n) && n.floorId === current)],
      ["Andere Etagen", geo.nodes.filter((n) => placed(n) && n.floorId !== current)],
    ];
    for (const [title, nodes] of groups) {
      if (!nodes.length) continue;
      const section = h("div");
      section.appendChild(h("div", { class: "muted mb-1 text-xs font-medium uppercase tracking-wide" }, `${title} (${nodes.length})`));
      const list = h("div", { class: "flex flex-col gap-1" });
      for (const n of nodes) {
        const item = h("button", {
          type: "button",
          class: "node-chip" + (n.id === selected ? " selected" : ""),
          "data-palette-node": n.id,
          "data-testid": `palette-${n.id}`,
          title: placed(n) ? "Anklicken zum Auswählen, ziehen zum Verschieben" : "Auf den Plan ziehen",
        });
        item.appendChild(h("span", { class: "node-grip", "aria-hidden": "true", title: "Ziehen" }, "⠿"));
        item.appendChild(h("span", { class: "node-dot" + (n.online ? "" : " offline") }));
        const text = h("span", { class: "min-w-0 flex-1" });
        text.appendChild(h("span", { class: "block truncate" }, label(n)));
        const f = floorOf(n);
        text.appendChild(h("span", { class: "muted block truncate text-xs" }, placed(n) && f ? `${f.name} · ${n.x!.toFixed(1)} / ${n.y!.toFixed(1)} m` : n.id));
        item.appendChild(text);
        list.appendChild(item);
      }
      section.appendChild(list);
      palette.appendChild(section);
    }
    if (!geo.nodes.length) palette.appendChild(h("p", { class: "muted text-sm" }, "Noch keine Knoten. Neue Knoten erscheinen hier nach der Freigabe."));
    if (!geo.floors.length) palette.appendChild(h("p", { class: "muted text-sm" }, "Zum Platzieren zuerst unter Grundriss eine Etage anlegen."));
  };

  const renderDetail = () => {
    const n = selected ? node(selected) : null;
    detail.classList.toggle("hidden", !n);
    if (!n) return;
    detail.querySelector("[data-detail-name]")!.textContent = label(n);
    detail.querySelector("[data-detail-where]")!.textContent = where(n);
    const z = detail.querySelector<HTMLInputElement>("[data-detail-z]")!;
    if (document.activeElement !== z) z.value = n.z.toFixed(1);
    detail.querySelector<HTMLButtonElement>("[data-detail-unplace]")!.disabled = !placed(n);
    detail.querySelector<HTMLAnchorElement>("[data-detail-edit]")!.href = url(`Nodes/Edit/${encodeURIComponent(n.id)}`);
  };

  const render = () => { renderMap(); renderPalette(); renderDetail(); };

  const setFloor = (f: GeoFloor) => {
    map.setFloor(f);
    floorTabs(tabs, geo.floors, f.id, setFloor);
    render();
  };

  const select = (id: string | null) => {
    selected = id;
    detail.querySelector("[data-detail-message]")!.textContent = "";
    const n = id ? node(id) : null;
    const f = n ? floorOf(n) : null;
    if (n && f && placed(n) && f.id !== map.floor?.id) { setFloor(f); return; }
    render();
  };

  const load = async () => {
    geo = await getJson<Geometry>("Home/Geometry");
    map.setGeometry(geo);
    floorTabs(tabs, geo.floors, map.floor?.id ?? null, setFloor);
    render();
  };

  const save = async (id: string, body: { floorId: string | null; x?: number | null; y?: number | null; z?: number }) => {
    const n = node(id);
    if (!n) return;
    // Show the result at once; the reload below brings the server's view.
    if ("x" in body) { n.floorId = body.floorId; n.x = body.x ?? null; n.y = body.y ?? null; }
    if (body.z !== undefined) n.z = body.z;
    render();
    updateTableRow(n);
    try {
      await postJson("Nodes/Position", { id, floorId: body.floorId, x: body.x ?? null, y: body.y ?? null, z: body.z ?? null });
      error?.classList.add("hidden");
    } catch (e) { showError(error, e); }
    await load();
    updateTableRow(node(id) ?? n);
  };

  const place = (id: string, p: Pt) => save(id, { floorId: map.floor!.id, x: p[0], y: p[1] });

  // A node on the plan follows the pointer; the list gets a ghost and a preview marker.
  const preview = (p: Pt | null) => {
    map.layers.draft.innerHTML = "";
    if (!p || !drag) return;
    svgEl("rect", { x: p[0] - 0.12, y: p[1] - 0.12, width: 0.24, height: 0.24, rx: 0.04, class: "map-node selected" }, map.layers.draft);
  };

  const startDrag = (evt: PointerEvent, id: string, fromList: boolean, capture: Element) => {
    if (evt.button !== 0 || !map.floor) return;
    drag = { id, startX: evt.clientX, startY: evt.clientY, moved: false, ghost: null, fromList };
    capture.setPointerCapture(evt.pointerId);
    evt.preventDefault();
  };

  const moveDrag = (evt: PointerEvent) => {
    if (!drag) return;
    if (!drag.moved && Math.hypot(evt.clientX - drag.startX, evt.clientY - drag.startY) < DRAG_THRESHOLD) return;
    drag.moved = true;
    const inside = overMap(evt);
    const p = inside ? mapPoint(evt) : null;
    if (drag.fromList) {
      if (!drag.ghost) {
        const n = node(drag.id);
        drag.ghost = h("div", { class: "node-ghost" }, n ? label(n) : drag.id);
        document.body.appendChild(drag.ghost);
      }
      drag.ghost.style.left = `${evt.clientX + 12}px`;
      drag.ghost.style.top = `${evt.clientY + 12}px`;
      drag.ghost.classList.toggle("over-map", inside);
      preview(p);
    } else if (p) {
      const rect = map.layers.nodes.querySelector<SVGRectElement>(`[data-node="${cssEscape(drag.id)}"] rect`);
      rect?.setAttribute("x", String(p[0] - 0.12));
      rect?.setAttribute("y", String(p[1] - 0.12));
      const text = map.layers.nodes.querySelector<SVGTextElement>(`[data-node="${cssEscape(drag.id)}"] text`);
      text?.setAttribute("x", String(p[0]));
      text?.setAttribute("y", String(p[1] - 0.2));
    }
    showStatus(p);
  };

  const endDrag = async (evt: PointerEvent) => {
    if (!drag) return;
    const d = drag;
    drag = null;
    d.ghost?.remove();
    preview(null);
    showStatus(null);
    if (!d.moved) { select(d.id === selected && !d.fromList ? null : d.id); return; }
    if (!overMap(evt)) { renderMap(); return; }
    selected = d.id;
    await place(d.id, mapPoint(evt));
  };

  const cancelDrag = () => {
    if (!drag) return;
    drag.ghost?.remove();
    drag = null;
    preview(null);
    showStatus(null);
    renderMap();
  };

  map.svg.addEventListener("pointerdown", (evt) => {
    const g = (evt.target as Element).closest<SVGGElement>("[data-node]");
    if (g) { startDrag(evt, g.dataset.node!, false, map.svg); return; }
    if (!selected || evt.button !== 0 || !map.floor) return;
    const n = node(selected);
    // A node picked in the list but not on the plan yet goes where the plan is tapped.
    if (n && !placed(n)) void place(n.id, mapPoint(evt));
    else select(null);
  });
  map.svg.addEventListener("pointermove", (evt) => {
    if (drag) { moveDrag(evt); return; }
    showStatus(map.floor && overMap(evt) ? mapPoint(evt) : null);
  });
  map.svg.addEventListener("pointerleave", () => { if (!drag) showStatus(null); });
  map.svg.addEventListener("pointerup", endDrag);
  map.svg.addEventListener("pointercancel", cancelDrag);

  palette.addEventListener("pointerdown", (evt) => {
    const item = (evt.target as Element).closest<HTMLElement>("[data-palette-node]");
    if (!item) return;
    // On touch screens only the grip starts a drag, so the list still scrolls.
    // A tap selects the node; the next tap on the plan places it.
    if (evt.pointerType !== "mouse" && !(evt.target as Element).closest(".node-grip")) return;
    startDrag(evt, item.dataset.paletteNode!, true, item);
  });
  palette.addEventListener("click", (evt) => {
    const item = (evt.target as Element).closest<HTMLElement>("[data-palette-node]");
    if (item && (evt as PointerEvent).pointerType !== "mouse" && evt.detail > 0) select(item.dataset.paletteNode!);
  });
  palette.addEventListener("pointermove", moveDrag);
  palette.addEventListener("pointerup", endDrag);
  palette.addEventListener("pointercancel", cancelDrag);
  // Keyboard users pick a node in the list with Enter and move it with the arrow keys.
  palette.addEventListener("keydown", (evt) => {
    const item = (evt.target as Element).closest<HTMLElement>("[data-palette-node]");
    if (item && (evt.key === "Enter" || evt.key === " ")) { evt.preventDefault(); select(item.dataset.paletteNode!); }
  });

  let nudgeTimer: number | undefined;
  document.addEventListener("keydown", (evt) => {
    if (evt.key === "Escape") { if (drag) cancelDrag(); else if (selected) select(null); return; }
    const target = evt.target as HTMLElement;
    if (!selected || target.closest("input, select, textarea")) return;
    const steps: Record<string, Pt> = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] };
    const step = steps[evt.key];
    const n = node(selected);
    if (!step || !n || !placed(n) || n.floorId !== map.floor?.id) return;
    evt.preventDefault();
    const by = evt.shiftKey ? 0.5 : GRID;
    const f = map.floor!;
    n.x = round(Math.min(Math.max(n.x! + step[0] * by, 0), f.width), 2);
    n.y = round(Math.min(Math.max(n.y! + step[1] * by, 0), f.depth), 2);
    renderMap();
    renderDetail();
    updateTableRow(n);
    window.clearTimeout(nudgeTimer);
    const id = n.id;
    nudgeTimer = window.setTimeout(() => { const m = node(id); if (m) void place(id, [m.x!, m.y!]); }, 400);
  });

  detail.querySelector("[data-detail-close]")!.addEventListener("click", () => select(null));
  detail.querySelector<HTMLInputElement>("[data-detail-z]")!.addEventListener("change", (evt) => {
    const input = evt.target as HTMLInputElement;
    const z = Number(input.value);
    const n = selected ? node(selected) : null;
    if (!n || !Number.isFinite(z) || z < 0 || z > 10) { showError(error, new Error("Die Höhe liegt zwischen 0 und 10 m.")); return; }
    void save(n.id, { floorId: n.floorId, z: round(z, 2) });
  });
  detail.querySelector("[data-detail-unplace]")!.addEventListener("click", () => {
    if (selected) void save(selected, { floorId: null, x: null, y: null });
  });
  detail.querySelector("[data-detail-identify]")!.addEventListener("click", async () => {
    const message = detail.querySelector<HTMLElement>("[data-detail-message]")!;
    if (!selected) return;
    message.textContent = "Sende …";
    try {
      await postJson("Nodes/Identify", { id: selected });
      message.textContent = "Die LED blinkt 10 Sekunden.";
    } catch (e) {
      message.textContent = e instanceof Error ? e.message : String(e);
    }
  });

  await load();
  await connectLive((e) => {
    if (e.type !== "node") return;
    map.setNodeOnline(e.data.id, e.data.online);
    renderPalette();
    const badge = document.querySelector<HTMLElement>(`[data-node-status="${cssEscape(e.data.id)}"]`);
    if (badge) { badge.textContent = e.data.online ? "online" : "offline"; badge.className = e.data.online ? "badge-on" : "badge-off"; }
  }).catch(() => undefined);
  root.dataset.ready = "true";
}
