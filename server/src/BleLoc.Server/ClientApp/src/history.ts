// SPDX-License-Identifier: Apache-2.0
import { FloorMap, Geometry, floorTabs } from "./map";
import { getJson, svgEl } from "./util";

interface Sample { t: string; floorId: string | null; x: number; y: number; u: number }

/** Plays back the stored 1 Hz position samples of a device on the map. */
export async function initHistory(root: HTMLElement): Promise<void> {
  const map = new FloorMap(root.querySelector<HTMLElement>("[data-map]")!, "history-map");
  const tabs = root.querySelector<HTMLElement>("[data-floor-tabs]")!;
  const play = root.querySelector<HTMLButtonElement>("[data-play]")!;
  const speed = root.querySelector<HTMLInputElement>("[data-speed]")!;
  const speedLabel = root.querySelector<HTMLElement>("[data-speed-label]");
  const seek = root.querySelector<HTMLInputElement>("[data-seek]")!;
  const time = root.querySelector<HTMLElement>("[data-time]")!;
  const q = new URLSearchParams({ deviceId: root.dataset.device ?? "", from: root.dataset.from ?? "", to: root.dataset.to ?? "" });

  const geo = await getJson<Geometry>("Home/Geometry");
  const samples = await getJson<Sample[]>(`History/Samples?${q}`);
  map.setGeometry(geo);
  const selectFloor = (id: string | null) => {
    const f = geo.floors.find((x) => x.id === id);
    if (f && f.id !== map.floor?.id) { map.setFloor(f); floorTabs(tabs, geo.floors, f.id, (ff) => map.setFloor(ff)); }
  };
  floorTabs(tabs, geo.floors, map.floor?.id ?? null, (f) => map.setFloor(f));

  root.querySelector<HTMLElement>("[data-sample-count]")!.textContent = String(samples.length);
  if (samples.length === 0) { play.disabled = true; root.dataset.ready = "true"; return; }

  // Track of the whole period, then a moving dot.
  const times = samples.map((s) => Date.parse(s.t));
  seek.min = "0";
  seek.max = String(samples.length - 1);
  seek.value = "0";
  let index = 0;
  let playing = false;
  let last = performance.now();
  let clock = times[0];

  const show = (i: number) => {
    index = Math.max(0, Math.min(samples.length - 1, i));
    const s = samples[index];
    selectFloor(s.floorId);
    map.layers.overlay.innerHTML = "";
    const track = samples.filter((x) => x.floorId === map.floor?.id).map((x) => `${x.x},${x.y}`).join(" ");
    svgEl("polyline", { points: track, fill: "none", stroke: "rgb(14 165 233 / 0.35)", "stroke-width": 0.05 }, map.layers.overlay);
    svgEl("circle", { cx: s.x, cy: s.y, r: Math.max(0.2, s.u), class: "map-uncertainty" }, map.layers.overlay);
    svgEl("circle", { cx: s.x, cy: s.y, r: 0.18, class: "map-device", "data-testid": "playback-dot" }, map.layers.overlay);
    time.textContent = new Date(times[index]).toLocaleString("de-DE");
    seek.value = String(index);
  };

  const tick = (now: number) => {
    if (!playing) return;
    clock += (now - last) * Number(speed.value);
    last = now;
    let i = index;
    while (i < samples.length - 1 && times[i + 1] <= clock) i++;
    if (i !== index) show(i);
    if (index >= samples.length - 1) { playing = false; play.textContent = "Wiedergabe"; return; }
    requestAnimationFrame(tick);
  };

  play.addEventListener("click", () => {
    playing = !playing;
    play.textContent = playing ? "Pause" : "Wiedergabe";
    if (playing) {
      if (index >= samples.length - 1) show(0);
      clock = times[index];
      last = performance.now();
      requestAnimationFrame(tick);
    }
  });
  seek.addEventListener("input", () => { show(Number(seek.value)); clock = times[index]; });
  const updateSpeed = () => { if (speedLabel) speedLabel.textContent = `${speed.value}×`; };
  speed.addEventListener("input", updateSpeed);
  updateSpeed();
  show(0);
  root.dataset.ready = "true";
}
