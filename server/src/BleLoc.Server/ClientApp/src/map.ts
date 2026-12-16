// SPDX-License-Identifier: Apache-2.0
import { svgEl } from "./util";

export type Pt = [number, number];

export interface GeoRoom { id: string; name: string; haAreaId: string | null; polygon: Pt[] }
export interface GeoWall { id: number; x1: number; y1: number; x2: number; y2: number; attenuationDb: number }
export interface GeoZone { id: number; kind: string; name: string; polygon: Pt[] }
export interface GeoFloor {
  id: string; name: string; level: number; elevation: number; width: number; depth: number; haFloorId: string | null;
  pixelsPerMetre: number; plan: { url: string; width: number; height: number } | null;
  rooms: GeoRoom[]; walls: GeoWall[]; zones: GeoZone[];
}
export interface GeoNode { id: string; name: string; floorId: string | null; x: number | null; y: number | null; z: number; online: boolean }
export interface Geometry { floors: GeoFloor[]; nodes: GeoNode[] }

const MARGIN = 0.5;

/**
 * SVG rendering of one floor. The viewBox is in metres with y pointing down, so all
 * overlays can use floor plan coordinates directly.
 */
export class FloorMap {
  readonly svg: SVGSVGElement;
  readonly layers: Record<"plan" | "grid" | "zones" | "rooms" | "walls" | "nodes" | "overlay" | "devices" | "draft", SVGGElement>;
  floor: GeoFloor | null = null;
  geometry: Geometry | null = null;
  showNodeLabels = true;

  constructor(container: HTMLElement, testId = "map") {
    this.svg = svgEl("svg", { class: "map-svg", "data-testid": testId, preserveAspectRatio: "xMidYMid meet" });
    container.innerHTML = "";
    container.appendChild(this.svg);
    const names = ["plan", "grid", "zones", "rooms", "walls", "nodes", "overlay", "devices", "draft"] as const;
    this.layers = {} as FloorMap["layers"];
    for (const n of names) this.layers[n] = svgEl("g", { "data-layer": n }, this.svg);
    // Labels keep a fixed screen size like on the BLE-Loc page: CSS scales them by metres per pixel.
    if (typeof ResizeObserver !== "undefined") new ResizeObserver(() => this.updateScale()).observe(this.svg);
  }

  private updateScale(): void {
    const vb = this.svg.viewBox.baseVal;
    const { width, height } = this.svg.getBoundingClientRect();
    if (!vb || !vb.width || !width || !height) return;
    this.svg.style.setProperty("--mpp", String(Math.max(vb.width / width, vb.height / height)));
  }

  setGeometry(geometry: Geometry): void {
    this.geometry = geometry;
    if (this.floor) {
      const f = geometry.floors.find((x) => x.id === this.floor!.id);
      if (f) { this.setFloor(f); return; }
    }
    if (geometry.floors.length) this.setFloor(geometry.floors[0]);
  }

  setFloor(floor: GeoFloor): void {
    this.floor = floor;
    const w = Math.max(floor.width, 1);
    const d = Math.max(floor.depth, 1);
    this.svg.setAttribute("viewBox", `${-MARGIN} ${-MARGIN} ${w + 2 * MARGIN} ${d + 2 * MARGIN}`);
    this.svg.dataset.floor = floor.id;
    this.updateScale();
    this.render();
  }

  render(): void {
    const f = this.floor;
    if (!f) return;
    for (const k of ["plan", "grid", "zones", "rooms", "walls", "nodes"] as const) this.layers[k].innerHTML = "";
    if (f.plan) {
      svgEl("image", { href: f.plan.url, x: 0, y: 0, width: f.plan.width, height: f.plan.height, preserveAspectRatio: "none", opacity: 0.85 }, this.layers.plan);
    } else {
      svgEl("rect", { x: 0, y: 0, width: f.width, height: f.depth, fill: "none", class: "map-grid" }, this.layers.grid);
      for (let x = 1; x < f.width; x++) svgEl("line", { x1: x, y1: 0, x2: x, y2: f.depth, class: "map-grid" }, this.layers.grid);
      for (let y = 1; y < f.depth; y++) svgEl("line", { x1: 0, y1: y, x2: f.width, y2: y, class: "map-grid" }, this.layers.grid);
    }
    for (const z of f.zones) {
      svgEl("polygon", { points: pts(z.polygon), class: "map-zone", "data-zone": z.id }, this.layers.zones);
    }
    for (const r of f.rooms) {
      svgEl("polygon", { points: pts(r.polygon), class: "map-room", "data-room": r.id, "data-testid": `room-${r.id}` }, this.layers.rooms);
      const [cx, cy] = centroid(r.polygon);
      const t = svgEl("text", { x: cx, y: cy, "text-anchor": "middle", class: "map-room-label" }, this.layers.rooms);
      t.textContent = r.name;
    }
    for (const w of f.walls) {
      svgEl("line", { x1: w.x1, y1: w.y1, x2: w.x2, y2: w.y2, class: "map-wall", "data-wall": w.id }, this.layers.walls);
    }
    this.renderNodes();
  }

  renderNodes(): void {
    const f = this.floor;
    this.layers.nodes.innerHTML = "";
    if (!f || !this.geometry) return;
    for (const n of this.geometry.nodes) {
      if (n.floorId !== f.id || n.x === null || n.y === null) continue;
      const g = svgEl("g", { "data-node": n.id }, this.layers.nodes);
      svgEl("rect", { x: n.x - 0.12, y: n.y - 0.12, width: 0.24, height: 0.24, rx: 0.12, class: "map-node" + (n.online ? "" : " offline"), "data-testid": `node-${n.id}` }, g);
      if (this.showNodeLabels) {
        const t = svgEl("text", { x: n.x, y: n.y - 0.2, "text-anchor": "middle", class: "map-node-label" }, g);
        t.textContent = n.name;
      }
    }
  }

  setNodeOnline(id: string, online: boolean): void {
    const n = this.geometry?.nodes.find((x) => x.id === id);
    if (n) n.online = online;
    this.svg.querySelectorAll(`[data-node="${cssEscape(id)}"] rect`).forEach((r) => r.classList.toggle("offline", !online));
  }

  setRoomOccupied(id: string, occupied: boolean): void {
    this.svg.querySelectorAll(`[data-room="${cssEscape(id)}"]`).forEach((r) => r.classList.toggle("occupied", occupied));
  }

  /** Converts a pointer event to floor plan metres. */
  toMap(evt: { clientX: number; clientY: number }): Pt {
    const p = this.svg.createSVGPoint();
    p.x = evt.clientX;
    p.y = evt.clientY;
    const m = this.svg.getScreenCTM();
    if (!m) return [0, 0];
    const r = p.matrixTransform(m.inverse());
    return [r.x, r.y];
  }

  roomAt(x: number, y: number): GeoRoom | null {
    if (!this.floor) return null;
    // Smallest room first, like the server.
    const rooms = [...this.floor.rooms].sort((a, b) => area(a.polygon) - area(b.polygon));
    return rooms.find((r) => contains(r.polygon, x, y)) ?? null;
  }
}

export function pts(polygon: Pt[]): string {
  return polygon.map(([x, y]) => `${x},${y}`).join(" ");
}

export function centroid(polygon: Pt[]): Pt {
  if (!polygon.length) return [0, 0];
  let x = 0, y = 0;
  for (const p of polygon) { x += p[0]; y += p[1]; }
  return [x / polygon.length, y / polygon.length];
}

export function area(polygon: Pt[]): number {
  let a = 0;
  for (let i = 0, j = polygon.length - 1; i < polygon.length; j = i++) a += (polygon[j][0] + polygon[i][0]) * (polygon[j][1] - polygon[i][1]);
  return Math.abs(a / 2);
}

export function contains(polygon: Pt[], x: number, y: number): boolean {
  let inside = false;
  for (let i = 0, j = polygon.length - 1; i < polygon.length; j = i++) {
    const [xi, yi] = polygon[i];
    const [xj, yj] = polygon[j];
    if ((yi > y) !== (yj > y) && x < ((xj - xi) * (y - yi)) / (yj - yi) + xi) inside = !inside;
  }
  return inside;
}

export function cssEscape(s: string): string {
  return s.replace(/["\\]/g, "\\$&");
}

/** Renders floor tabs into a container and calls onSelect with the chosen floor. */
export function floorTabs(container: HTMLElement, floors: GeoFloor[], current: string | null, onSelect: (f: GeoFloor) => void): void {
  container.innerHTML = "";
  for (const f of floors) {
    const b = document.createElement("button");
    b.type = "button";
    b.className = "tab" + (f.id === current ? " tab-active" : "");
    b.textContent = f.name;
    b.dataset.floorTab = f.id;
    b.addEventListener("click", () => {
      container.querySelectorAll("button").forEach((x) => x.classList.remove("tab-active"));
      b.classList.add("tab-active");
      onSelect(f);
    });
    container.appendChild(b);
  }
}
