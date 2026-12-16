// SPDX-License-Identifier: Apache-2.0
import { FloorMap, Geometry, floorTabs, cssEscape } from "./map";
import { connectLive } from "./live";
import { getJson, postJson, round, showError } from "./util";

/** Node placement map: drag placed nodes, or pick a node and click its position. */
export async function initNodePlacement(root: HTMLElement): Promise<void> {
  const map = new FloorMap(root.querySelector<HTMLElement>("[data-map]")!, "nodes-map");
  const tabs = root.querySelector<HTMLElement>("[data-floor-tabs]")!;
  const select = root.querySelector<HTMLSelectElement>("[data-place-node]");
  const error = root.querySelector<HTMLElement>("[data-error]");
  let geo: Geometry;

  const load = async () => {
    geo = await getJson<Geometry>("Home/Geometry");
    map.setGeometry(geo);
    floorTabs(tabs, geo.floors, map.floor?.id ?? null, (f) => map.setFloor(f));
  };

  const save = async (id: string, x: number, y: number) => {
    try {
      await postJson("Nodes/Position", { id, floorId: map.floor!.id, x: round(x, 2), y: round(y, 2) });
      const row = document.querySelector(`[data-node-position="${cssEscape(id)}"]`);
      if (row) row.textContent = `${map.floor!.name} · ${x.toFixed(1)} / ${y.toFixed(1)} m`;
      await load();
    } catch (e) { showError(error, e); }
  };

  let drag: { id: string; rect: SVGRectElement } | null = null;
  map.svg.addEventListener("pointerdown", (evt) => {
    const g = (evt.target as Element).closest("[data-node]");
    if (!g) return;
    drag = { id: g.getAttribute("data-node")!, rect: g.querySelector("rect")! };
    map.svg.setPointerCapture(evt.pointerId);
    evt.preventDefault();
  });
  map.svg.addEventListener("pointermove", (evt) => {
    if (!drag) return;
    const [x, y] = map.toMap(evt);
    drag.rect.setAttribute("x", String(x - 0.12));
    drag.rect.setAttribute("y", String(y - 0.12));
  });
  map.svg.addEventListener("pointerup", async (evt) => {
    if (drag) {
      const [x, y] = map.toMap(evt);
      const id = drag.id;
      drag = null;
      await save(id, x, y);
      return;
    }
    if (select && select.value) {
      const [x, y] = map.toMap(evt);
      await save(select.value, x, y);
    }
  });

  await load();
  await connectLive((e) => {
    if (e.type !== "node") return;
    map.setNodeOnline(e.data.id, e.data.online);
    const badge = document.querySelector<HTMLElement>(`[data-node-status="${cssEscape(e.data.id)}"]`);
    if (badge) { badge.textContent = e.data.online ? "online" : "offline"; badge.className = e.data.online ? "badge-on" : "badge-off"; }
  }).catch(() => undefined);
  root.dataset.ready = "true";
}
