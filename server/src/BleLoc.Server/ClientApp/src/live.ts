// SPDX-License-Identifier: Apache-2.0
import * as signalR from "@microsoft/signalr";
import { FloorMap, Geometry, floorTabs, cssEscape } from "./map";
import { getJson, svgEl, url, h } from "./util";

export interface DeviceDto {
  id: string; name: string; kind: string; person: string | null; icon: string; home: boolean;
  room_id: string | null; room_name: string | null; ha_area_id: string | null; floor_id: string | null; floor_name: string | null;
  x: number | null; y: number | null; z: number | null; uncertainty: number | null; confidence: number; last_seen: string | null;
}
export interface RoomDto { id: string; name: string; floor_id: string; ha_area_id: string | null; occupied: boolean; person_count: number; devices: string[] }
export interface NodeDto { id: string; name: string; room_id: string | null; online: boolean; firmware: string | null; wifi_rssi: number | null; last_seen: string | null }
export interface SnapshotDto { devices: DeviceDto[]; rooms: RoomDto[]; nodes: NodeDto[] }
export interface LiveEvent { type: string; data: any }

/** Opens the SignalR connection to the live hub; reconnects automatically. */
export async function connectLive(onEvent: (e: LiveEvent) => void, onReconnected?: () => void): Promise<signalR.HubConnection> {
  const conn = new signalR.HubConnectionBuilder()
    .withUrl(url("hubs/live"))
    .withAutomaticReconnect([0, 1000, 2000, 5000, 10000, 30000])
    .configureLogging(signalR.LogLevel.Warning)
    .build();
  conn.on("event", onEvent);
  if (onReconnected) conn.onreconnected(onReconnected);
  conn.onclose(() => setTimeout(() => conn.start().catch(() => undefined), 5000));
  await conn.start();
  return conn;
}

export async function initLive(root: HTMLElement): Promise<void> {
  const map = new FloorMap(root.querySelector<HTMLElement>("[data-map]")!, "live-map");
  const tabs = root.querySelector<HTMLElement>("[data-floor-tabs]")!;
  const list = root.querySelector<HTMLElement>("[data-device-list]")!;
  const status = root.querySelector<HTMLElement>("[data-connection]");
  const devices = new Map<string, DeviceDto>();
  const rooms = new Map<string, RoomDto>();
  let geometry: Geometry;

  const loadGeometry = async () => {
    geometry = await getJson<Geometry>("Home/Geometry");
    map.setGeometry(geometry);
    floorTabs(tabs, geometry.floors, map.floor?.id ?? null, (f) => { map.setFloor(f); renderAllDevices(); applyRooms(); });
  };

  const applyRooms = () => rooms.forEach((r) => map.setRoomOccupied(r.id, r.occupied));

  const renderDevice = (d: DeviceDto) => {
    const layer = map.layers.devices;
    let g = layer.querySelector<SVGGElement>(`g[data-device="${cssEscape(d.id)}"]`);
    const visible = d.home && d.x !== null && d.y !== null && d.floor_id === map.floor?.id;
    if (!visible) { g?.remove(); return; }
    if (!g) {
      g = svgEl("g", { "data-device": d.id }, layer);
      svgEl("circle", { class: "map-uncertainty", r: 0.5 }, g);
      svgEl("circle", { class: "map-device" + (d.kind === "item" ? " item" : ""), r: 0.18, "data-testid": `device-dot-${d.id}` }, g);
      svgEl("text", { class: "map-device-label", "text-anchor": "middle" }, g);
    }
    const [unc, dot, label] = Array.from(g.children) as SVGElement[];
    unc.setAttribute("cx", String(d.x)); unc.setAttribute("cy", String(d.y));
    unc.setAttribute("r", String(Math.max(0.2, d.uncertainty ?? 0.5)));
    dot.setAttribute("cx", String(d.x)); dot.setAttribute("cy", String(d.y));
    dot.dataset.room = d.room_id ?? "";
    label.setAttribute("x", String(d.x)); label.setAttribute("y", String((d.y ?? 0) - 0.3));
    label.textContent = d.name;
  };

  const renderAllDevices = () => {
    map.layers.devices.innerHTML = "";
    devices.forEach(renderDevice);
  };

  const renderListItem = (d: DeviceDto) => {
    let li = list.querySelector<HTMLElement>(`[data-testid="device-item-${cssEscape(d.id)}"]`);
    if (!li) {
      li = h("li", { "data-testid": `device-item-${d.id}`, class: "flex items-center justify-between gap-2 py-2 cursor-pointer" });
      li.innerHTML = `<div><div class="font-medium" data-name></div><div class="muted" data-person></div></div>
        <div class="text-right"><div data-testid="device-room-${d.id}" class="text-sm font-medium"></div><div class="muted text-xs" data-detail></div></div>`;
      li.addEventListener("click", () => {
        const cur = devices.get(d.id);
        const f = geometry?.floors.find((x) => x.id === cur?.floor_id);
        if (f) { map.setFloor(f); floorTabs(tabs, geometry.floors, f.id, (ff) => { map.setFloor(ff); renderAllDevices(); applyRooms(); }); renderAllDevices(); applyRooms(); }
      });
      const items = Array.from(list.children) as HTMLElement[];
      const after = items.find((x) => (x.querySelector("[data-name]")?.textContent ?? "") > d.name);
      list.insertBefore(li, after ?? null);
    }
    li.querySelector("[data-name]")!.textContent = d.name;
    li.querySelector("[data-person]")!.textContent = d.person ?? (d.kind === "item" ? "Gegenstand" : "");
    li.querySelector(`[data-testid="device-room-${cssEscape(d.id)}"]`)!.textContent = d.home ? d.room_name ?? "unbekannt" : "abwesend";
    li.querySelector("[data-detail]")!.textContent = d.home
      ? `${d.floor_name ?? ""} · ${Math.round(d.confidence * 100)} %${d.uncertainty !== null ? ` · ±${d.uncertainty.toFixed(1)} m` : ""}`
      : "";
  };

  const apply = (snap: SnapshotDto) => {
    devices.clear();
    rooms.clear();
    list.innerHTML = "";
    snap.devices.forEach((d) => { devices.set(d.id, d); renderListItem(d); });
    snap.rooms.forEach((r) => rooms.set(r.id, r));
    snap.nodes.forEach((n) => map.setNodeOnline(n.id, n.online));
    renderAllDevices();
    applyRooms();
  };

  await loadGeometry();
  let conn: signalR.HubConnection;
  const refresh = async () => apply(await conn.invoke<SnapshotDto>("Snapshot"));
  conn = await connectLive(async (e) => {
    switch (e.type) {
      case "device": devices.set(e.data.id, e.data); renderDevice(e.data); renderListItem(e.data); break;
      case "room": rooms.set(e.data.id, e.data); map.setRoomOccupied(e.data.id, e.data.occupied); break;
      case "node": map.setNodeOnline(e.data.id, e.data.online); break;
      case "config_changed": await loadGeometry(); await refresh(); break;
      case "removed":
        if (e.data.kind === "device") { devices.delete(e.data.id); renderAllDevices(); list.querySelector(`[data-testid="device-item-${cssEscape(e.data.id)}"]`)?.remove(); }
        break;
    }
  }, () => void refresh());
  if (status) { status.textContent = "verbunden"; status.className = "badge-on"; }
  conn.onreconnecting(() => { if (status) { status.textContent = "getrennt"; status.className = "badge-off"; } });
  conn.onreconnected(() => { if (status) { status.textContent = "verbunden"; status.className = "badge-on"; } });
  await refresh();
  root.dataset.ready = "true";
}
