// Styles of <bleloc-home>, the home screen of the web UI (formerly the Home Assistant panel). They follow the Home Assistant network visualizer
// and Digital Twin panels: HA theme variables only, a 56 px app header, a
// sidebar with segmented tabs, floating cards and controls on the canvas and a
// details pane on the right. On narrow screens sidebar and details overlay the map.

export const STYLES = `
:host {
  /* ha-panel-custom gives the panel no height, so size against the viewport. */
  display: flex;
  flex-direction: column;
  position: relative;
  height: 100vh;
  height: calc(100dvh - var(--safe-area-inset-top, 0px) - var(--safe-area-inset-bottom, 0px));
  overflow: hidden;
  color-scheme: light;
  background: var(--primary-background-color);
  color: var(--primary-text-color);
  font-family: var(--ha-font-family-body, Roboto, sans-serif);
  -webkit-font-smoothing: antialiased;
  --bl-node-color: #00acc1;
  --bl-device-color: #ab47bc;
  --bl-tracker-color: #ff7043;
  --bl-good-color: var(--success-color, #43a047);
  --bl-fair-color: var(--warning-color, #ffa600);
  --bl-poor-color: var(--error-color, #db4437);
  --bl-unknown-color: var(--disabled-text-color, #9e9e9e);
  --bl-wall: #3f3f46;
  --bl-room: var(--card-background-color, #fff);
}
:host([dark]) { color-scheme: dark; --bl-wall: #d4d4d8; }
/* In the web UI the page header carries the menu and the title; the element fills the space below it. */
:host([standalone]) { height: 100%; }
:host([standalone]) ha-menu-button, :host([standalone]) .menu-fallback, :host([standalone]) .main-title { display: none !important; }
:host([standalone]) .header {
  position: absolute; top: 12px; left: 12px; right: 12px; z-index: 3; height: 40px; padding: 0; gap: 8px;
  background: none; border: none; color: var(--primary-text-color); pointer-events: none;
}
:host([standalone]) .header > * { pointer-events: auto; }
:host([standalone]) .header .spacer { pointer-events: none; }
:host([standalone]) .updated { display: none; }
:host([standalone]) .header > .header-button, :host([standalone]) .floor-select, :host([standalone]) .bar-actions {
  background: var(--card-background-color, #fff); border: 1px solid var(--divider-color);
  box-shadow: var(--ha-card-box-shadow, 0 2px 6px rgba(0, 0, 0, .15));
}
:host([standalone]) .header > .header-button { border-radius: 12px; }
:host([standalone]) .floor-select { height: 40px; border-radius: 20px; margin-left: 0; }
:host([standalone]) .bar-actions { display: flex; border-radius: 12px; overflow: hidden; }
:host([standalone]) .bar-actions .header-button { border-radius: 0; }
:host([standalone]) .bar-actions .header-button:hover { background: var(--secondary-background-color); }
:host([standalone]) .bar-actions .header-button.active { background: var(--secondary-background-color); color: var(--primary-color); }
:host([standalone]) .header-button svg { width: 20px; height: 20px; }
:host([standalone]) .issues { top: 64px; }
* { box-sizing: border-box; }
svg { width: 24px; height: 24px; fill: currentColor; flex: none; }
button:focus-visible, input:focus-visible, select:focus-visible { outline: 2px solid var(--primary-color); outline-offset: 2px; }

/* ------------------------------------------------------------ app header */
.header {
  flex: none; display: flex; align-items: center; gap: 4px;
  height: var(--header-height, 56px); padding: 0 8px;
  background: var(--app-header-background-color, var(--primary-color));
  color: var(--app-header-text-color, var(--text-primary-color, #fff));
  border-bottom: var(--app-header-border-bottom, none);
}
.spacer { flex: 1; }
.main-title {
  flex: none; margin-left: 8px; font-size: 20px; font-weight: 400;
  white-space: nowrap; overflow: hidden; text-overflow: ellipsis;
}
.floor-select {
  display: flex; align-items: center; gap: 8px; margin-left: 16px; padding: 0 4px 0 12px;
  height: 36px; border-radius: 18px; border: 1px solid var(--divider-color);
  background: var(--card-background-color, transparent); color: var(--primary-text-color); min-width: 0;
}
.floor-select .dot { width: 10px; height: 10px; border-radius: 50%; background: var(--primary-color); flex: none; }
.floor-select select {
  min-width: 0; text-overflow: ellipsis; border: none; background: none; font: inherit; font-size: 14px;
  color: inherit; padding: 0 4px; cursor: pointer; max-width: 260px; outline: none;
}
.floor-select option { color: var(--primary-text-color); background: var(--card-background-color); }
.bar-actions { display: flex; align-items: center; gap: 4px; }
.updated { font-size: 13px; opacity: .8; margin-right: 8px; white-space: nowrap; }
.header-button {
  width: 40px; height: 40px; border: none; border-radius: 50%; background: none; color: inherit;
  cursor: pointer; display: flex; align-items: center; justify-content: center; flex: none;
}
.header-button:hover { background: rgba(127, 127, 127, .15); }
.header-button.active { background: rgba(127, 127, 127, .28); }
.header-button.spin svg { animation: spin 1s linear infinite; }
@keyframes spin { to { transform: rotate(360deg); } }
.progress {
  position: absolute; left: 0; right: 0; height: 3px; z-index: 3;
  background: linear-gradient(90deg, transparent, var(--primary-color), transparent);
  background-size: 200% 100%; animation: slide 1.2s linear infinite;
}
@keyframes slide { from { background-position: 200% 0; } to { background-position: -200% 0; } }

/* ------------------------------------------------------------ layout */
.content { position: relative; display: flex; flex: 1 1 auto; min-height: 0; }
.sidebar {
  width: 300px; flex: none; overflow-y: auto; overflow-x: hidden; overscroll-behavior: contain; touch-action: pan-y; padding: 12px 12px 24px;
  background: var(--card-background-color, #fff); border-right: 1px solid var(--divider-color);
}
.canvas { position: relative; flex: 1; min-width: 0; overflow: hidden; }
.details {
  width: 400px; flex: none; border-left: 1px solid var(--divider-color); overflow: hidden;
  display: flex; flex-direction: column; background: var(--card-background-color, #fff);
}
.hidden { display: none !important; }
.scrim { display: none; }

:host([narrow]) .main-title, :host([narrow]) .updated, :host([narrow]) .spacer { display: none; }
:host([narrow]) .floor-select { margin-left: 4px; flex: 1 1 0; min-width: 0; }
:host([narrow]) .floor-select select { width: 100%; max-width: none; }
:host([narrow]) .sidebar, :host([narrow]) .details {
  position: absolute; top: 0; bottom: 0; z-index: 4; box-shadow: 0 0 16px rgba(0, 0, 0, .25);
}
:host([narrow]) .sidebar { left: 0; width: min(320px, 90vw); }
:host([narrow]) .details { right: 0; left: 0; width: auto; }
:host([narrow]) .scrim:not(.hidden) { display: block; position: absolute; inset: 0; z-index: 3; background: rgba(0, 0, 0, .32); }
:host([narrow]) .issues { align-items: flex-start; padding: 6px 4px 6px 12px; }
:host([narrow]) .issues li { flex-wrap: wrap; font-size: 13px; }
:host([narrow]) .issue-actions { justify-content: flex-end; }

/* ------------------------------------------------------------ sidebar */
.tabs { display: flex; gap: 4px; padding: 4px; border-radius: 12px; background: var(--secondary-background-color); margin-bottom: 12px; }
.tabs button {
  flex: 1; display: flex; align-items: center; justify-content: center; gap: 6px; border: none; border-radius: 9px;
  padding: 8px 6px; font: inherit; font-size: 14px; background: none; color: var(--secondary-text-color); cursor: pointer;
}
.tabs button svg { width: 20px; height: 20px; }
.tabs button.active { background: var(--card-background-color); color: var(--primary-color); font-weight: 500; box-shadow: 0 1px 3px rgba(0, 0, 0, .12); }
.search {
  display: flex; align-items: center; gap: 8px; padding: 0 12px; height: 40px; border-radius: 10px;
  border: 1px solid var(--divider-color); background: var(--card-background-color); color: var(--secondary-text-color); margin-bottom: 8px;
}
.search svg { width: 20px; height: 20px; }
.search input { flex: 1; border: none; outline: none; background: none; font: inherit; color: var(--primary-text-color); min-width: 0; }
.server-select { width: 100%; margin-bottom: 8px; }
.toggles { border-bottom: 1px solid var(--divider-color); padding: 4px 0 8px; }
.switch { display: flex; align-items: center; justify-content: space-between; padding: 8px 4px; font-size: 14px; cursor: pointer; }
.switch input {
  appearance: none; width: 36px; height: 20px; border-radius: 10px; margin: 0; flex: none; position: relative; cursor: pointer;
  background: var(--switch-unchecked-track-color, var(--disabled-color, #bdbdbd)); transition: background .2s;
}
.switch input::after {
  content: ""; position: absolute; top: 2px; left: 2px; width: 16px; height: 16px; border-radius: 50%;
  background: #fff; transition: transform .2s; box-shadow: 0 1px 2px rgba(0, 0, 0, .3);
}
.switch input:checked { background: var(--switch-checked-track-color, var(--primary-color)); }
.switch input:checked::after { transform: translateX(16px); }
section { border-bottom: 1px solid var(--divider-color); }
.section-header {
  display: flex; width: 100%; align-items: center; justify-content: space-between; padding: 12px 4px; border: none;
  background: none; font: inherit; font-size: 14px; font-weight: 500; color: var(--primary-text-color); cursor: pointer;
}
.section-header svg { width: 20px; height: 20px; color: var(--secondary-text-color); }
.section-body { padding-bottom: 8px; }
.item {
  display: flex; align-items: center; gap: 10px; width: 100%; padding: 6px 4px; border: none; border-radius: 8px;
  background: none; font: inherit; font-size: 14px; color: var(--primary-text-color); cursor: pointer; text-align: left;
  touch-action: pan-y;
}
.item:hover { background: var(--secondary-background-color); }
.item.selected { background: color-mix(in srgb, var(--primary-color) 14%, transparent); }
.item .ring { width: 28px; height: 28px; border-radius: 50%; border: 2px solid var(--ring, var(--bl-node-color));
  display: flex; align-items: center; justify-content: center; flex: none; position: relative; }
.item .ring svg { width: 16px; height: 16px; }
.item .ring.dashed { border-style: dashed; }
.item .ring .status { position: absolute; top: -3px; right: -3px; width: 9px; height: 9px; border-radius: 50%;
  border: 2px solid var(--card-background-color); }
.item .text { flex: 1; min-width: 0; display: flex; flex-direction: column; }
.item .text span { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.item .text .secondary { font-size: 12px; color: var(--secondary-text-color); }
.item .count { color: var(--secondary-text-color); font-size: 12px; white-space: nowrap; }
.item .count.update { color: var(--bl-fair-color); }
.signal { display: flex; align-items: flex-end; gap: 2px; height: 14px; flex: none; }
.signal i { width: 3px; border-radius: 1px; background: var(--divider-color, rgba(127,127,127,.3)); }
.signal i.on { background: var(--primary-color); }
.setup-list { margin: 4px -8px 0; }
.dot { width: 8px; height: 8px; border-radius: 50%; flex: none; }
.empty-list { color: var(--secondary-text-color); font-size: 13px; padding: 4px 4px 8px; }
.clear { margin-top: 12px; border: none; background: none; color: var(--primary-color); font: inherit; font-size: 14px; cursor: pointer; padding: 8px 4px; display: flex; align-items: center; gap: 8px; text-decoration: none; }
.clear svg { width: 20px; height: 20px; }

/* ------------------------------------------------------------ canvas */
.map { position: absolute; inset: 0; overflow: hidden; touch-action: none; cursor: grab; user-select: none; -webkit-user-select: none; }
.map:active { cursor: grabbing; }
.map.placing { cursor: crosshair; }
.map > svg { width: 100%; height: 100%; display: block; }
.state { position: absolute; top: 50%; left: 50%; transform: translate(-50%, -50%); color: var(--secondary-text-color); text-align: center; padding: 16px; z-index: 1; max-width: 420px; }
.state.error { color: var(--error-color); }
.state svg { width: 48px; height: 48px; display: block; margin: 0 auto 8px; color: var(--primary-color); }
.issues {
  position: absolute; top: 12px; left: 12px; right: 12px; z-index: 2; display: flex; align-items: flex-start; gap: 8px;
  padding: 8px 8px 8px 16px; border-radius: 12px; background: var(--card-background-color, #fff);
  border: 1px solid var(--divider-color); box-shadow: var(--ha-card-box-shadow, 0 2px 6px rgba(0, 0, 0, .12));
}
.issues ul { flex: 1; list-style: none; margin: 0; padding: 0; }
.issues li { display: flex; align-items: center; gap: 10px; padding: 4px 0; font-size: 14px; }
.issues li.error svg { color: var(--error-color, #db4437); }
.issues li.warning svg { color: var(--warning-color, #ffa600); }
.issues li.info svg { color: var(--info-color, #039be5); }
.issues li.edit svg { color: var(--primary-color); }
.issue-text { flex: 1; }
.issue-actions { display: flex; align-items: center; gap: 4px; }
.issue-text { min-width: 0; overflow-wrap: anywhere; }
.text-button { border: none; background: none; color: var(--primary-color); font: inherit; font-size: 14px; cursor: pointer; white-space: nowrap; padding: 4px 8px; }
.close {
  width: 32px; height: 32px; border: none; background: none; color: var(--secondary-text-color); border-radius: 50%;
  cursor: pointer; display: flex; align-items: center; justify-content: center;
}
.close svg { width: 20px; height: 20px; }
.controls {
  position: absolute; left: 16px; bottom: 16px; z-index: 2; display: flex; flex-direction: column;
  background: var(--card-background-color, #fff); border-radius: 12px; overflow: hidden;
  box-shadow: var(--ha-card-box-shadow, 0 2px 6px rgba(0, 0, 0, .15)); border: 1px solid var(--divider-color);
}
.controls button {
  width: 40px; height: 40px; border: none; background: none; color: var(--primary-text-color);
  cursor: pointer; display: flex; align-items: center; justify-content: center;
}
.controls button:hover { background: var(--secondary-background-color); }
.controls svg { width: 20px; height: 20px; }
.toast {
  position: fixed; bottom: 24px; left: 50%; transform: translateX(-50%); z-index: 10;
  background: var(--primary-text-color); color: var(--primary-background-color);
  padding: 12px 20px; border-radius: 8px; font-size: 14px; box-shadow: 0 2px 8px rgba(0, 0, 0, .3); max-width: calc(100vw - 32px);
}
.ghost { position: fixed; z-index: 20; pointer-events: none; transform: translate(-50%, -50%); width: 48px; height: 48px; }

/* ------------------------------------------------------------ map drawing (metres in a scaled group) */
.m-plan { opacity: .85; }
.m-room { fill: var(--bl-room); stroke: var(--divider-color); stroke-width: 1px; vector-effect: non-scaling-stroke; }
.m-room.plan { fill: transparent; }
.m-room.occupied { fill: color-mix(in srgb, var(--primary-color) 14%, var(--bl-room)); }
.m-room.plan.occupied { fill: color-mix(in srgb, var(--primary-color) 18%, transparent); }
.m-wall { stroke: var(--bl-wall); stroke-width: 3px; stroke-linecap: round; vector-effect: non-scaling-stroke; }
/* Digital Twin plan: walls in their real thickness, openings, shapes, treads, columns and labels. */
.m-twall { stroke: var(--bl-wall); stroke-linecap: square; }
.m-window { stroke: var(--bl-room); }
.m-window-pane { stroke: var(--bl-wall); stroke-width: 1.5px; vector-effect: non-scaling-stroke; }
.m-door { stroke: var(--bl-wall); stroke-width: 1.5px; vector-effect: non-scaling-stroke; }
.m-door-arc { fill: none; stroke: var(--secondary-text-color); stroke-width: 1px; stroke-dasharray: 4 3; vector-effect: non-scaling-stroke; }
.m-shape { fill: color-mix(in srgb, var(--secondary-text-color) 8%, transparent); stroke: var(--secondary-text-color); stroke-width: 1px; vector-effect: non-scaling-stroke; }
.m-shape.opening { fill: color-mix(in srgb, var(--secondary-text-color) 14%, transparent); stroke-dasharray: 6 5; }
.m-tread { stroke: var(--secondary-text-color); stroke-width: 1px; vector-effect: non-scaling-stroke; }
.m-column { fill: var(--bl-wall); }
.m-label { fill: var(--secondary-text-color); text-anchor: middle; dominant-baseline: middle; }
.m-zone { fill: none; stroke: var(--secondary-text-color); stroke-width: 1.5px; stroke-dasharray: 6 5; vector-effect: non-scaling-stroke; }
.m-unc { fill: color-mix(in srgb, var(--bl-device-color) 12%, transparent); stroke: color-mix(in srgb, var(--bl-device-color) 45%, transparent);
  stroke-width: 1.5px; stroke-dasharray: 4 4; vector-effect: non-scaling-stroke; }

/* markers in screen pixels, like the visualizer's node icons */
.room-label { text-anchor: start; font-size: 12px; font-weight: 500; fill: var(--secondary-text-color); pointer-events: none;
  paint-order: stroke; stroke: var(--bl-room); stroke-width: 3px; stroke-linejoin: round; }
.room-label .count { font-weight: 500; fill: var(--primary-color); }
.node, .device { cursor: pointer; }
.node:focus, .device:focus { outline: none; }
.edit .node { cursor: move; }
.disc { fill: var(--card-background-color, #fff); stroke-width: 2.5; }
.offline .disc { stroke-dasharray: 4 3; fill: var(--secondary-background-color, #f5f5f5); }
.offline .icon { opacity: .45; }
.selection { fill: none; stroke: var(--primary-color); stroke-width: 3; }
.dragging .disc { filter: drop-shadow(0 4px 6px rgba(0, 0, 0, .35)); }
.status { stroke: var(--card-background-color, #fff); stroke-width: 2; }
.badge circle { fill: var(--bl-fair-color); stroke: var(--card-background-color, #fff); stroke-width: 2; }
.badge path { fill: #fff; }
.label, .sublabel { text-anchor: middle; font-family: var(--ha-font-family-body, Roboto, sans-serif); pointer-events: none;
  paint-order: stroke; stroke: var(--primary-background-color); stroke-width: 3px; stroke-linejoin: round; }
.label { font-size: 11px; font-weight: 500; fill: var(--primary-text-color); }
.sublabel { font-size: 10px; fill: var(--secondary-text-color); }
.dim { opacity: .18; }
.suggested .disc { stroke-dasharray: 5 4; fill: color-mix(in srgb, var(--card-background-color, #fff) 80%, transparent); }
.suggested .icon { opacity: .6; }
.m-suggest { fill: color-mix(in srgb, var(--bl-node-color) 10%, transparent); stroke: color-mix(in srgb, var(--bl-node-color) 55%, transparent);
  stroke-width: 1.5px; stroke-dasharray: 4 4; }
.suggestion { margin: 4px 0; font-size: 14px; color: var(--primary-text-color); }

/* ------------------------------------------------------------ details pane */
.details header { display: flex; gap: 12px; padding: 16px 8px 8px 16px; align-items: flex-start; flex: none; }
.avatar {
  width: 44px; height: 44px; border-radius: 50%; border: 2.5px solid; display: flex; align-items: center;
  justify-content: center; flex: none;
}
.avatar.dashed { border-style: dashed; }
.avatar svg { width: 24px; height: 24px; }
.title { flex: 1; min-width: 0; }
h2 { margin: 0; font-size: 18px; font-weight: 500; line-height: 24px; overflow-wrap: anywhere; }
.subtitle { color: var(--secondary-text-color); font-size: 13px; margin-top: 2px; }
.chips { display: flex; flex-wrap: wrap; gap: 6px; margin-top: 8px; }
.chip {
  max-width: 100%; overflow: hidden; text-overflow: ellipsis;
  --chip: var(--secondary-text-color); display: inline-flex; align-items: center; border-radius: 10px; padding: 1px 8px;
  font-size: 12px; line-height: 18px; color: var(--chip); border: 1px solid var(--chip); white-space: nowrap;
}
.chip.accent { --chip: var(--primary-color); }
button.icon {
  border: none; background: none; color: var(--secondary-text-color); width: 40px; height: 40px; border-radius: 50%;
  cursor: pointer; display: flex; align-items: center; justify-content: center; flex: none;
}
button.icon:hover { background: var(--secondary-background-color); }
button.icon svg { width: 20px; height: 20px; }
.details nav { display: flex; border-bottom: 1px solid var(--divider-color); padding: 0 8px; overflow-x: auto; overscroll-behavior-x: contain; scrollbar-width: none; flex: none; }
.details nav button {
  border: none; background: none; font: inherit; font-size: 14px; padding: 12px 10px; color: var(--secondary-text-color);
  border-bottom: 2px solid transparent; cursor: pointer; white-space: nowrap;
}
.details nav button.active { color: var(--primary-color); border-bottom-color: var(--primary-color); font-weight: 500; }
.body { flex: 1; min-height: 0; overflow-y: auto; overflow-x: hidden; overscroll-behavior: contain; touch-action: pan-y; padding: 8px 16px calc(24px + var(--safe-area-inset-bottom, 0px)); }
h3 { font-size: 13px; font-weight: 500; text-transform: uppercase; letter-spacing: .04em; color: var(--secondary-text-color); margin: 20px 0 6px; }
dl { display: grid; grid-template-columns: minmax(110px, 40%) 1fr; gap: 6px 12px; margin: 0; font-size: 14px; }
dt { color: var(--secondary-text-color); }
dd { margin: 0; overflow-wrap: anywhere; min-width: 0; }
.mono { font-family: var(--ha-font-family-code, ui-monospace, monospace); font-size: 12px; }
.actions { display: flex; flex-wrap: wrap; gap: 8px; margin: 8px 0; }
.action {
  display: inline-flex; align-items: center; gap: 6px; border: 1px solid var(--divider-color); background: none;
  color: var(--primary-color); border-radius: 18px; padding: 6px 14px 6px 10px; font: inherit; font-size: 14px;
  cursor: pointer; text-decoration: none;
}
.action svg { width: 18px; height: 18px; }
.action.primary { background: var(--primary-color); color: var(--text-primary-color, #fff); border-color: var(--primary-color); }
.action.danger { color: var(--error-color, #db4437); }
.action:disabled { opacity: .5; cursor: default; }
.message { font-size: 13px; padding: 8px 12px; border-radius: 8px; background: var(--secondary-background-color); margin: 8px 0; }
.message.error { color: var(--error-color, #db4437); }
.hint { color: var(--secondary-text-color); font-size: 13px; line-height: 1.45; margin: 8px 0; }
.hint.warn { color: var(--warning-color, #ffa600); }
.form { display: flex; flex-direction: column; gap: 12px; margin: 8px 0 4px; }
.form .grid { display: grid; grid-template-columns: repeat(3, 1fr); gap: 12px; }
.form label { display: flex; flex-direction: column; gap: 4px; font-size: 12px; color: var(--secondary-text-color); min-width: 0; }
.form input, .form select, .server-select {
  font: inherit; font-size: 14px; color: var(--primary-text-color); background: var(--card-background-color);
  border: 1px solid var(--divider-color); border-radius: 8px; padding: 8px 10px; min-width: 0; width: 100%; height: 40px;
}
.form input:focus, .form select:focus { outline: 2px solid var(--primary-color); outline-offset: -1px; border-color: transparent; }
.busy { height: 3px; background: linear-gradient(90deg, transparent, var(--primary-color), transparent);
  background-size: 200% 100%; animation: slide 1.2s linear infinite; border-radius: 2px; margin: 8px 0; }
`;
