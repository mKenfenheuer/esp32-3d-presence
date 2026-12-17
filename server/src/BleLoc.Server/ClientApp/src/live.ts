// SPDX-License-Identifier: Apache-2.0
import * as signalR from "@microsoft/signalr";
import { url } from "./util";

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
