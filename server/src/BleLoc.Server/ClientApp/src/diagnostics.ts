// SPDX-License-Identifier: Apache-2.0
import { FloorMap, Geometry } from "./map";
import { getJson, svgEl, h, labelCells } from "./util";

interface Filter { raw: number; filtered: number; sigma: number; ageSeconds: number }
interface DiagData {
  latency: { count: number; median: number | null; p95: number | null };
  counters: Record<string, number>;
  nodeNames: Record<string, string>;
  device: { rssi: Record<string, Filter>; lateration: number[] | null; fingerprint: number[] | null; particles: number[][] } | null;
  estimate: { floorId: string | null; x: number | null; y: number | null; roomName: string | null } | null;
}

/** Refreshes RSSI table, latency and estimator overlays once per second. */
export async function initDiagnostics(root: HTMLElement): Promise<void> {
  const map = new FloorMap(root.querySelector<HTMLElement>("[data-map]")!, "diag-map");
  const select = root.querySelector<HTMLSelectElement>("[name=diagDevice]")!;
  const table = root.querySelector<HTMLElement>("[data-rssi-body]")!;
  const geo = await getJson<Geometry>("Home/Geometry");
  map.setGeometry(geo);

  const set = (key: string, value: string) => {
    const e = root.querySelector<HTMLElement>(`[data-value="${key}"]`);
    if (e) e.textContent = value;
  };

  const refresh = async () => {
    const d = await getJson<DiagData>(`Diagnostics/Data?deviceId=${encodeURIComponent(select.value)}`);
    set("latency-median", d.latency.median === null ? "–" : `${Math.round(d.latency.median * 1000)} ms`);
    set("latency-p95", d.latency.p95 === null ? "–" : `${Math.round(d.latency.p95 * 1000)} ms`);
    set("latency-count", String(d.latency.count));
    for (const [k, v] of Object.entries(d.counters)) set(k, String(v));

    table.innerHTML = "";
    const rows = Object.entries(d.device?.rssi ?? {}).sort((a, b) => b[1].filtered - a[1].filtered);
    for (const [node, f] of rows) {
      const tr = h("tr");
      tr.append(h("td", {}, d.nodeNames[node] ?? node), h("td", {}, String(f.raw)), h("td", {}, f.filtered.toFixed(1)),
        h("td", {}, `±${f.sigma.toFixed(1)}`), h("td", {}, `${f.ageSeconds.toFixed(1)} s`));
      const bar = h("div", { class: "h-2 rounded-full bg-primary" });
      bar.style.width = `${Math.max(2, Math.min(100, (f.filtered + 100) * 1.6))}%`;
      const td = h("td", { class: "w-40" });
      td.append(bar);
      tr.append(td);
      table.append(tr);
    }
    if (!rows.length) {
      const tr = h("tr");
      tr.append(h("td", { colspan: "6", class: "muted" }, "Keine aktuellen Messwerte."));
      table.append(tr);
    }
    const t = table.closest("table");
    if (t) labelCells(t);

    const est = d.estimate;
    if (est?.floorId) {
      const f = geo.floors.find((x) => x.id === est.floorId);
      if (f && f.id !== map.floor?.id) map.setFloor(f);
    }
    const floorIndex = geo.floors.findIndex((x) => x.id === map.floor?.id);
    const o = map.layers.overlay;
    o.innerHTML = "";
    for (const p of d.device?.particles ?? []) if (p[0] === floorIndex) svgEl("circle", { cx: p[1], cy: p[2], r: 0.04, class: "map-particle" }, o);
    if (d.device?.lateration) {
      const [x, y] = d.device.lateration;
      svgEl("rect", { x: x - 0.15, y: y - 0.15, width: 0.3, height: 0.3, fill: "none", stroke: "rgb(16 185 129)", "stroke-width": 0.06 }, o);
    }
    if (d.device?.fingerprint && d.device.fingerprint[0] === floorIndex) {
      const [, x, y] = d.device.fingerprint;
      svgEl("polygon", { points: `${x},${y - 0.2} ${x + 0.2},${y + 0.15} ${x - 0.2},${y + 0.15}`, fill: "none", stroke: "rgb(168 85 247)", "stroke-width": 0.06 }, o);
    }
    if (est && est.x !== null && est.y !== null && est.floorId === map.floor?.id) {
      svgEl("circle", { cx: est.x, cy: est.y, r: 0.18, class: "map-device" }, o);
    }
    set("estimate-room", est?.roomName ?? "–");
  };

  select.addEventListener("change", () => void refresh());
  await refresh();
  setInterval(() => void refresh().catch(() => undefined), 1000);
  root.dataset.ready = "true";
}
