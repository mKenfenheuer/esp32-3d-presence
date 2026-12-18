// <bleloc-home>: the home screen of the BLE-Loc web UI. It started as the
// BLE-Loc page in the Home Assistant sidebar; home.ts gives it a `hass`-like
// adapter, so the commands below (bleloc/*) map onto /ui/api of the server.
//
// Layout and look follow the HA network visualizer: app header with menu
// button, filter toggle, title and a pill selector (here: the floor), a
// sidebar with segmented tabs, lists and switches, the map with an alert card
// on top and a zoom column at the bottom left, and a details pane on the right.

import { STYLES } from "./styles.js";
import * as I from "./icons.js";

const STORAGE_KEY = "bleloc-panel-settings";
const MIN_K = 4; // pixels per metre
const MAX_K = 600;
const SNAP = 0.1;
const DEFAULT_Z = 1.2;

const STRINGS = {
  en: {
    title: "BLE-Loc",
    toggle_sidebar: "Show or hide the sidebar",
    menu: "Menu",
    refresh: "Refresh",
    edit: "Move nodes",
    updated: "Updated {time}",
    loading: "Loading…",
    load_error: "BLE-Loc could not be loaded: {error}",
    no_entry: "No BLE-Loc server is set up. Add the integration first.",
    no_floors: "There is no floor yet. Create floors and rooms on the Floor plan page.",
    tab_devices: "Devices",
    tab_nodes: "Nodes",
    tab_trackers: "Trackers",
    sec_tr_alert: "Foreign trackers staying here",
    sec_tr_separated: "Away from their owner",
    sec_tr_owner: "With their owner",
    sec_tr_known: "Own trackers",
    sec_tr_gone: "Seen earlier",
    trackers_hint: "Trackers such as AirTags report to their network. A tracker away from its owner keeps its address for up to a day and can play a sound; near its owner it changes the address every 15 minutes.",
    trackers_none: "No trackers received yet.",
    trackers_old: "The tracker list needs BLE-Loc server 0.4.0.",
    tr_airtag: "AirTag",
    tr_findmy_accessory: "Find My accessory",
    tr_airpods: "AirPods",
    tr_apple_device: "Apple device (Find My)",
    tr_findhub: "Find Hub tracker",
    tr_smarttag: "Galaxy SmartTag",
    tr_tile: "Tile",
    tr_dult: "Tracker",
    tr_dult_apple: "Tracker (Apple network)",
    tr_dult_google: "Tracker (Google network)",
    tr_dult_samsung: "Tracker (Samsung network)",
    tr_dult_amazon: "Tracker (Amazon network)",
    net_apple: "Apple Find My",
    net_google: "Google Find Hub",
    net_samsung: "Samsung SmartThings Find",
    net_tile: "Tile",
    net_dult: "DULT",
    tr_separated: "Away from owner",
    tr_with_owner: "With owner",
    tr_alert: "Foreign tracker",
    tr_own: "Own: {name}",
    tr_gone: "Gone",
    f_network: "Network",
    f_type: "Type",
    f_present_since: "In the house since",
    f_first_seen: "First seen",
    f_address_changes: "Address changes",
    play_sound: "Play sound",
    sound_requested: "{node} connects to the tracker …",
    sound_ok: "The tracker plays a sound.",
    sound_no_service: "This tracker offers no sound to others.",
    sound_unreachable: "The node could not reach the tracker ({reason}). Try again closer to the tracker.",
    sound_rejected: "The tracker refused ({reason}).",
    sound_failed: "Playing the sound failed ({reason}).",
    tracker_hint: "A tracker away from its owner keeps its address until the next day; BLE-Loc links a new address to a tracker that vanished at the same node moments before. Only a tracker away from its owner plays a sound for others, for up to 30 seconds.",
    issue_trackers: "{count} foreign tracker(s) have been in the house for a while",
    issue_show_trackers: "Show",
    search: "Search",
    show_uncertainty: "Show accuracy circles",
    show_rooms: "Show room names",
    show_away: "Show devices that are away",
    edit_mode: "Move nodes on the map",
    sec_here: "On this floor",
    sec_other: "Other floors",
    sec_away: "Away",
    sec_new: "Found on the network",
    sec_unplaced: "Not on the map",
    none: "Nothing here",
    add_ip: "Add by IP address",
    add_device: "Add device",
    setup_title: "Add device",
    setup_searching: "Searching · {count} device(s) in range",
    setup_stopped: "Search ended.",
    setup_intro: "The nodes now listen for Bluetooth devices nearby. Pick yours from the list. If it does not show up, bring it close to a node and unlock it.",
    setup_filter: "Search name or manufacturer",
    setup_none: "No device received yet …",
    setup_no_match: "No matches.",
    setup_again: "Search again",
    setup_back: "Choose another",
    setup_near: "near {node}",
    k_private: "Changing address",
    k_fixed: "Fixed address",
    k_ibeacon: "iBeacon",
    k_findmy: "Find My",
    f_kind: "Type",
    f_person: "Person",
    f_vendor: "Manufacturer",
    f_signal: "Signal",
    f_nearest: "Nearest node",
    kind_person: "Person (phone, watch)",
    kind_item: "Item (tag, keys)",
    person_placeholder: "e.g. Max",
    setup_add: "Add",
    setup_pair: "Pair",
    setup_phone: "Device pairs itself",
    setup_node: "Node sends pairing request",
    ota_running: "Update {pct} %",
    ota_failed: "Last update failed: {reason}",
    hint_private: "The device changes its address, so BLE-Loc needs its key (IRK). Phones usually pair themselves: open Settings → Bluetooth on the phone and tap “BLE-Loc”. Watches such as a Pebble cannot start a pairing: choose “Node sends pairing request” and confirm the request on the watch. While the watch is connected to a phone it accepts no other device, so turn Bluetooth off on the phone in Settings first.",
    cancel: "Cancel",
    hint_add: "The device sends a fixed identifier. BLE-Loc tracks it right away.",
    hint_pair: "The device changes its address. {node} connects to it and fetches its key (IRK). Confirm the pairing request on the device afterwards.",
    hint_phone: "The device changes its address and accepts no connections. After the start, the node shows up as “BLE-Loc” in the Bluetooth settings of the device.",
    wait_pair: "{node} connects to the device. Confirm the pairing request on the device now …",
    wait_phone: "On the device, open Settings → Bluetooth and tap “BLE-Loc”. {node} waits 90 seconds …",
    wait_retry: "The device accepts no connection right now, usually because it is connected to a phone. Turn Bluetooth off on the phone in Settings, not in Control Center. After about a minute the device lets go; {node} keeps trying (attempt {attempt}). Turn Bluetooth back on afterwards.",
    t_setup_done: "{name} is added.",
    setup_failed: "Pairing failed.",
    update_all: "Update all ({count})",
    web_ui: "BLE-Loc web UI",
    zoom_selected: "Center selection",
    zoom_fit: "Fit floor",
    zoom_in: "Zoom in",
    zoom_out: "Zoom out",
    close: "Close",
    issue_disconnected: "Home Assistant has no connection to the BLE-Loc server.",
    issue_offline: "{count} node(s) offline",
    issue_offline_one: "{name} is offline",
    issue_weak_wifi: "{count} nodes have weak Wi-Fi and may drop out",
    issue_weak_wifi_one: "{name} has weak Wi-Fi ({rssi} dBm) and may drop out",
    weak_wifi: "Weak Wi-Fi",
    weak_wifi_hint: "Below {limit} dBm the node loses its connection now and then, and rooms near it are located worse. A spot closer to the access point or a board with an external antenna helps.",
    issue_discovered: "{count} new node(s) found on the network",
    issue_unplaced: "{count} node(s) are not on the map yet",
    issue_updates: "Firmware update available for {count} node(s)",
    issue_show: "Show",
    issue_adopt: "Adopt",
    issue_place: "Place",
    issue_update: "Update all",
    issue_more: "{count} more",
    issue_dismiss: "Dismiss",
    edit_hint: "Drag nodes to move them. Drag a node from the list onto the map to place it.",
    place_hint: "Tap the map where {name} hangs.",
    done: "Done",
    tab_overview: "Overview",
    tab_position: "Position",
    online: "Online",
    offline: "Offline",
    home: "Home",
    away: "Away",
    unplaced: "Not on the map",
    update_to: "Update to {version}",
    identify: "Identify",
    show_on_map: "Show on map",
    place: "Place on map",
    unplace: "Remove from map",
    save: "Save",
    adopt: "Adopt",
    general: "General",
    position: "Position",
    f_status: "Status",
    f_room: "Room",
    f_floor: "Floor",
    f_board: "Board",
    f_firmware: "Firmware",
    f_latest: "Newest firmware",
    f_wifi: "Wi-Fi signal",
    f_last_seen: "Last seen",
    f_id: "ID",
    f_address: "Address",
    f_accuracy: "Accuracy",
    f_confidence: "Confidence",
    f_x: "X (m)",
    f_y: "Y (m)",
    f_z: "Height (m)",
    f_name: "Name",
    f_admin: "Admin password (optional)",
    f_host: "IP address or host name",
    no_floor: "Not on the map",
    discovered_sub: "New on the network",
    discovered_hint: "The node is on your Wi-Fi and waits for its adoption. BLE-Loc sends the key and the server address straight to the node.",
    admin_hint: "Only needed if an admin password is set on the node.",
    manual_title: "Add a node by IP address",
    manual_hint: "Use this when the node does not show up by itself, for example in another subnet. The address is shown in the node's hotspot page or in your router.",
    host_placeholder: "192.168.1.50 or bleloc-57926c.local",
    admin_only: "Only administrators can change this.",
    position_hint: "You can also switch on “Move nodes” and drag the node on the map.",
    t_identify: "The LED of {name} blinks for 10 s.",
    t_update: "Update to {version} started. The node restarts afterwards.",
    t_update_all: "Updates started for {count} node(s).",
    t_adopted: "{name} is adopted.",
    t_placed: "{name} is on the map.",
    suggestion: "Suggested position",
    suggestion_text: "{room}{floor}, about ±{acc} m.",
    suggestion_basis_radio: "Worked out from {nodes} node(s) and {devices} device position(s).",
    suggestion_basis_area: "Centre of the room of the Home Assistant area. The radio estimate follows once the node has heard enough.",
    suggestion_basis_both: "Worked out from {nodes} node(s) and {devices} device position(s), pulled towards the Home Assistant area.",
    suggestion_none: "No suggestion yet. The server listens to what this node hears and suggests a position after a few minutes. It gets there faster if the node's device has an area in Home Assistant.",
    suggestion_floor_unsure: "The floor is not certain yet ({pct} %).",
    suggestion_offline: "Offline and therefore not used: {nodes}. The suggestion gets better once they are back.",
    suggestion_hears: "Hears",
    accept_suggestion: "Use suggestion",
    t_suggestion: "{name} is on the map at the suggested position.",
    t_unplaced: "{name} is off the map.",
    t_saved: "Position saved.",
    t_error: "Failed: {error}",
    unknown: "unknown",
  },
  de: {
    title: "BLE-Loc",
    toggle_sidebar: "Seitenleiste ein- oder ausblenden",
    menu: "Menü",
    refresh: "Aktualisieren",
    edit: "Knoten verschieben",
    updated: "Aktualisiert {time}",
    loading: "Wird geladen …",
    load_error: "BLE-Loc konnte nicht geladen werden: {error}",
    no_entry: "Es ist kein BLE-Loc-Server eingerichtet. Füge zuerst die Integration hinzu.",
    no_floors: "Es gibt noch keine Etage. Lege Etagen und Räume auf der Seite Grundriss an.",
    tab_devices: "Geräte",
    tab_nodes: "Knoten",
    tab_trackers: "Tracker",
    sec_tr_alert: "Fremde Tracker, länger im Haus",
    sec_tr_separated: "Getrennt vom Besitzer",
    sec_tr_owner: "Beim Besitzer",
    sec_tr_known: "Eigene Tracker",
    sec_tr_gone: "Zuvor gesehen",
    trackers_hint: "Tracker wie AirTags melden sich bei ihrem Netzwerk. Ein Tracker ohne seinen Besitzer behält seine Adresse bis zu einem Tag und kann einen Ton abspielen. Beim Besitzer wechselt er sie alle 15 Minuten.",
    trackers_none: "Noch keine Tracker empfangen.",
    trackers_old: "Die Trackerliste braucht den BLE-Loc-Server 0.4.0.",
    tr_airtag: "AirTag",
    tr_findmy_accessory: "„Wo ist?“-Zubehör",
    tr_airpods: "AirPods",
    tr_apple_device: "Apple-Gerät („Wo ist?“)",
    tr_findhub: "„Mein Gerät finden“-Tracker",
    tr_smarttag: "Galaxy SmartTag",
    tr_tile: "Tile",
    tr_dult: "Tracker",
    tr_dult_apple: "Tracker (Apple-Netzwerk)",
    tr_dult_google: "Tracker (Google-Netzwerk)",
    tr_dult_samsung: "Tracker (Samsung-Netzwerk)",
    tr_dult_amazon: "Tracker (Amazon-Netzwerk)",
    net_apple: "Apple „Wo ist?“",
    net_google: "Google „Mein Gerät finden“",
    net_samsung: "Samsung SmartThings Find",
    net_tile: "Tile",
    net_dult: "DULT",
    tr_separated: "Ohne Besitzer",
    tr_with_owner: "Beim Besitzer",
    tr_alert: "Fremder Tracker",
    tr_own: "Eigenes Gerät: {name}",
    tr_gone: "Weg",
    f_network: "Netzwerk",
    f_type: "Art",
    f_present_since: "Im Haus seit",
    f_first_seen: "Zuerst gesehen",
    f_address_changes: "Adresswechsel",
    play_sound: "Ton abspielen",
    sound_requested: "{node} verbindet sich mit dem Tracker …",
    sound_ok: "Der Tracker spielt einen Ton ab.",
    sound_no_service: "Dieser Tracker bietet Fremden keinen Ton an.",
    sound_unreachable: "Der Knoten hat den Tracker nicht erreicht ({reason}). Versuche es näher am Tracker erneut.",
    sound_rejected: "Der Tracker hat abgelehnt ({reason}).",
    sound_failed: "Der Ton ließ sich nicht abspielen ({reason}).",
    tracker_hint: "Ein Tracker ohne seinen Besitzer behält seine Adresse bis zum nächsten Tag. BLE-Loc verknüpft eine neue Adresse mit einem Tracker, der kurz zuvor am selben Knoten verschwunden ist. Einen Ton für Fremde spielt nur ein Tracker ohne seinen Besitzer, bis zu 30 Sekunden lang.",
    issue_trackers: "{count} fremde(r) Tracker seit längerem im Haus",
    issue_show_trackers: "Anzeigen",
    search: "Suchen",
    show_uncertainty: "Genauigkeitskreise anzeigen",
    show_rooms: "Raumnamen anzeigen",
    show_away: "Abwesende Geräte anzeigen",
    edit_mode: "Knoten auf der Karte verschieben",
    sec_here: "Auf dieser Etage",
    sec_other: "Andere Etagen",
    sec_away: "Abwesend",
    sec_new: "Im Netzwerk gefunden",
    sec_unplaced: "Nicht auf der Karte",
    none: "Keine Einträge",
    add_ip: "Per IP-Adresse hinzufügen",
    add_device: "Gerät hinzufügen",
    setup_title: "Gerät hinzufügen",
    setup_searching: "Suche läuft · {count} Gerät(e) in Reichweite",
    setup_stopped: "Suche beendet.",
    setup_intro: "Die Knoten horchen jetzt nach Bluetooth-Geräten in der Nähe. Wähle dein Gerät aus der Liste. Fehlt es, bring es nah an einen Knoten und entsperre es.",
    setup_filter: "Name oder Hersteller suchen",
    setup_none: "Noch kein Gerät empfangen …",
    setup_no_match: "Keine Treffer.",
    setup_again: "Erneut suchen",
    setup_back: "Andere Auswahl",
    setup_near: "bei {node}",
    k_private: "Wechselnde Adresse",
    k_fixed: "Feste Adresse",
    k_ibeacon: "iBeacon",
    k_findmy: "Find My",
    f_kind: "Art",
    f_person: "Person",
    f_vendor: "Hersteller",
    f_signal: "Signal",
    f_nearest: "Nächster Knoten",
    kind_person: "Person (Handy, Uhr)",
    kind_item: "Gegenstand (Tag, Schlüssel)",
    person_placeholder: "z. B. Max",
    setup_add: "Hinzufügen",
    setup_pair: "Koppeln",
    setup_phone: "Gerät koppelt selbst",
    setup_node: "Knoten sendet Kopplungsanfrage",
    ota_running: "Update {pct} %",
    ota_failed: "Letztes Update fehlgeschlagen: {reason}",
    hint_private: "Das Gerät wechselt seine Adresse, daher braucht BLE-Loc seinen Schlüssel (IRK). Handys koppeln meist selbst: Einstellungen → Bluetooth öffnen und „BLE-Loc“ antippen. Uhren wie die Pebble können keine Kopplung starten: wähle „Knoten sendet Kopplungsanfrage“ und bestätige die Anfrage auf der Uhr. Solange die Uhr mit einem Handy verbunden ist, nimmt sie kein anderes Gerät an. Schalte deshalb vorher Bluetooth am Handy in den Einstellungen aus.",
    cancel: "Abbrechen",
    hint_add: "Das Gerät sendet eine feste Kennung. BLE-Loc verfolgt es sofort.",
    hint_pair: "Das Gerät wechselt seine Adresse. {node} verbindet sich damit und holt den Schlüssel (IRK). Bestätige danach die Kopplungsanfrage auf dem Gerät.",
    hint_phone: "Das Gerät wechselt seine Adresse und nimmt keine Verbindungen an. Nach dem Start erscheint der Knoten als „BLE-Loc“ in den Bluetooth-Einstellungen des Geräts.",
    wait_pair: "{node} verbindet sich mit dem Gerät. Bestätige jetzt die Kopplungsanfrage auf dem Gerät …",
    wait_phone: "Öffne auf dem Gerät Einstellungen → Bluetooth und tippe auf „BLE-Loc“. {node} wartet 90 Sekunden …",
    wait_retry: "Das Gerät nimmt gerade keine Verbindung an, meist weil es mit dem Handy verbunden ist. Schalte Bluetooth am Handy in den Einstellungen aus, nicht im Kontrollzentrum. Nach etwa einer Minute gibt das Gerät die Verbindung frei, {node} versucht es so lange weiter (Versuch {attempt}). Danach Bluetooth wieder einschalten.",
    t_setup_done: "{name} ist hinzugefügt.",
    setup_failed: "Das Koppeln ist fehlgeschlagen.",
    update_all: "Alle aktualisieren ({count})",
    web_ui: "BLE-Loc-Weboberfläche",
    zoom_selected: "Auswahl zentrieren",
    zoom_fit: "Etage einpassen",
    zoom_in: "Vergrößern",
    zoom_out: "Verkleinern",
    close: "Schließen",
    issue_disconnected: "Home Assistant hat keine Verbindung zum BLE-Loc-Server.",
    issue_offline: "{count} Knoten offline",
    issue_offline_one: "{name} ist offline",
    issue_weak_wifi: "{count} Knoten haben schwaches WLAN und können ausfallen",
    issue_weak_wifi_one: "{name} hat schwaches WLAN ({rssi} dBm) und kann ausfallen",
    weak_wifi: "Schwaches WLAN",
    weak_wifi_hint: "Unter {limit} dBm verliert der Knoten zeitweise die Verbindung, und die Räume in seiner Nähe werden schlechter erkannt. Ein Platz näher am Access Point oder eine Platine mit externer Antenne hilft.",
    issue_discovered: "{count} neue(r) Knoten im Netzwerk gefunden",
    issue_unplaced: "{count} Knoten sind noch nicht auf der Karte",
    issue_updates: "Firmware-Update für {count} Knoten verfügbar",
    issue_show: "Zeigen",
    issue_adopt: "Übernehmen",
    issue_place: "Platzieren",
    issue_update: "Alle aktualisieren",
    issue_more: "{count} weitere",
    issue_dismiss: "Ausblenden",
    edit_hint: "Ziehe Knoten, um sie zu verschieben. Ziehe einen Knoten aus der Liste auf die Karte, um ihn zu platzieren.",
    place_hint: "Tippe auf die Stelle der Karte, an der {name} hängt.",
    done: "Fertig",
    tab_overview: "Übersicht",
    tab_position: "Position",
    online: "Online",
    offline: "Offline",
    home: "Zu Hause",
    away: "Abwesend",
    unplaced: "Nicht auf der Karte",
    update_to: "Update auf {version}",
    identify: "Identifizieren",
    show_on_map: "Auf Karte zeigen",
    place: "Auf Karte platzieren",
    unplace: "Von Karte nehmen",
    save: "Speichern",
    adopt: "Übernehmen",
    general: "Allgemein",
    position: "Position",
    f_status: "Status",
    f_room: "Raum",
    f_floor: "Etage",
    f_board: "Board",
    f_firmware: "Firmware",
    f_latest: "Neueste Firmware",
    f_wifi: "WLAN-Signal",
    f_last_seen: "Zuletzt gesehen",
    f_id: "ID",
    f_address: "Adresse",
    f_accuracy: "Genauigkeit",
    f_confidence: "Konfidenz",
    f_x: "X (m)",
    f_y: "Y (m)",
    f_z: "Höhe (m)",
    f_name: "Name",
    f_admin: "Admin-Passwort (optional)",
    f_host: "IP-Adresse oder Hostname",
    no_floor: "Nicht auf der Karte",
    discovered_sub: "Neu im Netzwerk",
    discovered_hint: "Der Knoten ist im WLAN und wartet auf seine Übernahme. BLE-Loc überträgt Schlüssel und Serveradresse direkt an den Knoten.",
    admin_hint: "Nur nötig, wenn am Knoten ein Admin-Passwort gesetzt ist.",
    manual_title: "Knoten per IP-Adresse hinzufügen",
    manual_hint: "Für Knoten, die nicht von selbst erscheinen, etwa in einem anderen Subnetz. Die Adresse steht auf der Hotspot-Seite des Knotens oder im Router.",
    host_placeholder: "192.168.1.50 oder bleloc-57926c.local",
    admin_only: "Nur Administratoren können das ändern.",
    position_hint: "Alternativ „Knoten verschieben“ einschalten und den Knoten auf der Karte ziehen.",
    t_identify: "Die LED von {name} blinkt 10 s.",
    t_update: "Update auf {version} gestartet. Der Knoten startet danach neu.",
    t_update_all: "Updates für {count} Knoten gestartet.",
    t_adopted: "{name} ist übernommen.",
    t_placed: "{name} ist auf der Karte.",
    suggestion: "Vorgeschlagene Position",
    suggestion_text: "{room}{floor}, etwa ±{acc} m.",
    suggestion_basis_radio: "Berechnet aus {nodes} Knoten und {devices} Gerätepositionen.",
    suggestion_basis_area: "Raummitte des Home-Assistant-Bereichs. Die Funkschätzung folgt, sobald der Knoten genug gehört hat.",
    suggestion_basis_both: "Berechnet aus {nodes} Knoten und {devices} Gerätepositionen, in Richtung des Home-Assistant-Bereichs gewichtet.",
    suggestion_none: "Noch kein Vorschlag. Der Server wertet aus, was dieser Knoten hört, und schlägt nach einigen Minuten eine Position vor. Schneller geht es, wenn das Gerät des Knotens in Home Assistant einen Bereich hat.",
    suggestion_floor_unsure: "Das Geschoss ist noch unsicher ({pct} %).",
    suggestion_offline: "Offline und deshalb nicht genutzt: {nodes}. Der Vorschlag wird genauer, sobald sie wieder senden.",
    suggestion_hears: "Hört",
    accept_suggestion: "Vorschlag übernehmen",
    t_suggestion: "{name} steht an der vorgeschlagenen Position.",
    t_unplaced: "{name} ist von der Karte genommen.",
    t_saved: "Position gespeichert.",
    t_error: "Fehlgeschlagen: {error}",
    unknown: "unbekannt",
  },
};

const DEVICE_ICONS = {
  "mdi:cellphone": I.mdiCellphone,
  "mdi:watch": I.mdiWatch,
  "mdi:tag": I.mdiTagOutline,
  "mdi:tag-outline": I.mdiTagOutline,
  "mdi:account": I.mdiAccount,
  "mdi:tag-search": I.mdiTagSearch,
};

const SETUP_ICONS = { private: I.mdiCellphone, findmy: I.mdiTagSearch, ibeacon: I.mdiBluetooth, fixed: I.mdiBluetooth };

const ESC = { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" };
// ESPHome devices with the bleloc component report board "esphome" and the ESPHome version.
/** Below this Wi-Fi level nodes drop out now and then (the bedroom node at −94 dBm did). */
const WEAK_WIFI_DBM = -85;
const weakWifi = (n) => !!n?.online && n.wifi_rssi != null && n.wifi_rssi < WEAK_WIFI_DBM;
const isEsphome = (n) => String(n?.board ?? "").toLowerCase().startsWith("esphome");
const fwText = (n) => (n?.firmware ? (isEsphome(n) ? `ESPHome ${n.firmware}` : n.firmware) : "");
const esc = (value) => String(value ?? "").replace(/[&<>"']/g, (c) => ESC[c]);
const icon = (path) => `<svg viewBox="0 0 24 24"><path d="${path}"></path></svg>`;
const clamp = (v, lo, hi) => Math.min(hi, Math.max(lo, v));
const round = (v, step = SNAP) => Number((Math.round(v / step) * step).toFixed(3));

function loadSettings() {
  try {
    return JSON.parse(localStorage.getItem(STORAGE_KEY) ?? "{}") || {};
  } catch {
    return {};
  }
}

class BleLocPanel extends HTMLElement {
  constructor() {
    super();
    this.attachShadow({ mode: "open" });
    const stored = loadSettings();
    this._toggles = { uncertainty: true, rooms: true, away: false, ...stored.toggles };
    this._sideTab = stored.sideTab ?? "devices";
    this._sidebarOpen = stored.sidebar ?? true;
    this._floorId = stored.floor ?? null;
    this._entryId = stored.entry ?? null;
    this._collapsed = new Set(stored.collapsed ?? ["away"]);
    this._lang = "en";
    this._entries = null;
    this._data = null;
    this._error = null;
    this._loading = false;
    this._selected = null; // { kind: "node" | "device" | "discovered" | "manual" | "setup", id }
    this._setup = null; // add-device wizard: { step: "list" | "form" | "waiting", active, candidates, filter, pick, id }
    this._detailTab = "overview";
    this._form = {};
    this._busy = false;
    this._message = null;
    this._edit = false;
    this._placing = null;
    this._search = "";
    this._issuesExpanded = false;
    this._dismissed = "";
    this._view = { tx: 0, ty: 0, k: 40 };
    this._needsFit = true;
    this._interacted = false;
    this._pointers = new Map();
    this._signed = new Map();
    this._dirty = new Set();
    this._lastUpdate = null;
    this._onKeyDown = this._onKeyDown.bind(this);
  }

  // ------------------------------------------------------------ HA properties

  set hass(hass) {
    const first = !this._hass;
    this._hass = hass;
    if (this._menuButton) this._menuButton.hass = hass;
    const dark = !!hass.themes?.darkMode;
    if (dark !== this.hasAttribute("dark")) this.toggleAttribute("dark", dark);
    const lang = (hass.locale?.language ?? hass.language ?? "en").startsWith("de") ? "de" : "en";
    if (lang !== this._lang) {
      this._lang = lang;
      if (!first) this._render("all");
    }
    if (first) this._init();
  }

  get hass() {
    return this._hass;
  }

  set narrow(value) {
    const narrow = !!value;
    if (this._narrow === undefined && narrow) this._sidebarOpen = false;
    this._narrow = narrow;
    this.toggleAttribute("narrow", narrow);
    if (this._menuButton) this._menuButton.narrow = narrow;
    this._render("header", "layout");
  }

  set panel(panel) {
    this._panel = panel;
  }

  set route(route) {
    this._route = route;
  }

  connectedCallback() {
    if (!this._built) this._build();
    window.addEventListener("keydown", this._onKeyDown);
    clearInterval(this._timer);
    this._timer = setInterval(() => {
      if (document.visibilityState !== "visible" || !this._data) return;
      this._refreshDiscovered();
      this._render("header");
    }, 30000);
    clearInterval(this._trackerTimer);
    this._trackerTick = 0;
    this._trackerTimer = setInterval(() => {
      if (document.visibilityState !== "visible" || !this._data) return;
      // Every 5 s while the trackers are on screen, else every 30 s for the alert card.
      const watching = this._sideTab === "trackers" || this._selected?.kind === "tracker";
      if (watching || ++this._trackerTick % 6 === 0) this._refreshTrackers();
      if (this._trackerTick % 3 === 0) this._refreshPlacement();
    }, 5000);
    if (this._hass && this._data && !this._unsub) this._subscribe();
  }

  disconnectedCallback() {
    window.removeEventListener("keydown", this._onKeyDown);
    clearInterval(this._timer);
    clearInterval(this._trackerTimer);
    this._endSetup();
    this._unsubscribe();
  }

  _t(key, params = {}) {
    const text = STRINGS[this._lang]?.[key] ?? STRINGS.en[key] ?? key;
    return text.replace(/\{(\w+)\}/g, (_, k) => esc(params[k] ?? ""));
  }

  _save() {
    try {
      localStorage.setItem(
        STORAGE_KEY,
        JSON.stringify({
          toggles: this._toggles,
          sideTab: this._sideTab,
          sidebar: this._sidebarOpen,
          floor: this._floorId,
          entry: this._entryId,
          collapsed: [...this._collapsed],
        })
      );
    } catch {
      /* storage may be unavailable */
    }
  }

  // ------------------------------------------------------------ shell

  _build() {
    this._built = true;
    // In the web UI the page header already carries title and tabs: the bar floats over the map instead of adding a second one.
    const floating = this.hasAttribute("standalone");
    const header = `
      <div class="header">
        <ha-menu-button></ha-menu-button>
        <button class="header-button menu-fallback hidden" data-a="menu" title="${esc(this._t("menu"))}">${icon(I.mdiMenu)}</button>
        <button class="header-button" data-a="sidebar">${icon(I.mdiFilterVariant)}</button>
        <div class="main-title"></div>
        <label class="floor-select hidden"><span class="dot"></span><select></select></label>
        <div class="spacer"></div>
        <span class="updated"></span>
        <div class="bar-actions">
          <button class="header-button hidden" data-a="edit">${icon(I.mdiPencilOutline)}</button>
          <button class="header-button" data-a="refresh">${icon(I.mdiRefresh)}</button>
        </div>
      </div>`;
    this.shadowRoot.innerHTML = `
      <style>${STYLES}</style>
      ${floating ? "" : header}
      <div class="progress hidden"></div>
      <div class="content">
        <aside class="sidebar">
          <select class="server-select hidden"></select>
          <div class="tabs" role="tablist"></div>
          <label class="search">${icon(I.mdiMagnify)}<input type="search" autocomplete="off"></label>
          <div class="side-body"></div>
        </aside>
        <main class="canvas">
          ${floating ? header : ""}
          <div class="map"><svg xmlns="http://www.w3.org/2000/svg"><g class="world"></g><g class="marks"></g></svg></div>
          <div class="issues-slot"></div>
          <div class="state-slot"></div>
          <div class="controls hidden">
            <button data-a="zoom-selected">${icon(I.mdiCrosshairsGps)}</button>
            <button data-a="zoom-fit">${icon(I.mdiFitToScreenOutline)}</button>
            <button data-a="zoom-in">${icon(I.mdiPlus)}</button>
            <button data-a="zoom-out">${icon(I.mdiMinus)}</button>
          </div>
        </main>
        <div class="scrim hidden" data-a="scrim"></div>
        <aside class="details hidden"></aside>
      </div>
      <div class="toast hidden" role="status"></div>`;
    const $ = (s) => this.shadowRoot.querySelector(s);
    this.$header = $(".header");
    this.$title = $(".main-title");
    this.$floorSelect = $(".floor-select");
    this.$floor = $(".floor-select select");
    this.$updated = $(".updated");
    this.$progress = $(".progress");
    this.$sidebar = $(".sidebar");
    this.$server = $(".server-select");
    this.$tabs = $(".tabs");
    this.$searchInput = $(".search input");
    this.$sideBody = $(".side-body");
    this.$canvas = $(".canvas");
    this.$map = $(".map");
    this.$svg = $(".map svg");
    this.$world = $(".world");
    this.$marks = $(".marks");
    this.$issues = $(".issues-slot");
    this.$state = $(".state-slot");
    this.$controls = $(".controls");
    this.$scrim = $(".scrim");
    this.$details = $(".details");
    this.$toast = $(".toast");
    this._menuButton = $("ha-menu-button");
    if (this._hass) this._menuButton.hass = this._hass;
    this._menuButton.narrow = !!this._narrow;

    const root = this.shadowRoot;
    root.addEventListener("click", (e) => this._onClick(e));
    root.addEventListener("change", (e) => this._onChange(e));
    // Catch up on the counts the open floor list skipped.
    root.addEventListener("focusout", (e) => {
      if (e.target === this.$floor) this._render("header");
    });
    root.addEventListener("input", (e) => this._onInput(e));
    root.addEventListener("submit", (e) => {
      e.preventDefault();
      const action = e.target.getAttribute("data-submit");
      if (action) this._action(action, e.target);
    });
    this.$map.addEventListener("pointerdown", (e) => this._mapDown(e));
    this.$map.addEventListener("pointermove", (e) => this._mapMove(e));
    this.$map.addEventListener("pointerup", (e) => this._mapUp(e));
    this.$map.addEventListener("pointercancel", (e) => this._mapUp(e));
    this.$map.addEventListener("wheel", (e) => this._onWheel(e), { passive: false });
    this.$sideBody.addEventListener("pointerdown", (e) => this._listDown(e));
    new ResizeObserver(() => {
      if (this._needsFit || !this._interacted) this._fit();
      this._render("map");
    }).observe(this.$map);
    this._render("all");
  }

  // ------------------------------------------------------------ data

  async _init() {
    if (!this._built) this._build();
    await this._load();
  }

  async _load(silent = false) {
    if (!this._hass) return;
    this._loading = !silent;
    this._render("header");
    try {
      this._entries = await this._hass.callWS({ type: "bleloc/entries" });
      if (!this._entries.length) {
        this._data = null;
        this._error = null;
        return;
      }
      if (!this._entries.some((e) => e.entry_id === this._entryId)) this._entryId = this._entries[0].entry_id;
      const data = await this._hass.callWS({ type: "bleloc/state", entry_id: this._entryId });
      const first = !this._data;
      this._data = data;
      this._error = null;
      this._lastUpdate = Date.now();
      const floors = data.site?.floors ?? [];
      if (!floors.some((f) => f.id === this._floorId)) {
        this._floorId = floors[0]?.id ?? null;
        this._needsFit = true;
      }
      if (first) this._needsFit = true;
      if (this._selected && !this._selectedExists()) this._selected = null;
      this._signPlans();
      if (!this._unsub) this._subscribe();
      this._refreshTrackers();
    } catch (err) {
      this._error = err?.message ?? String(err);
    } finally {
      this._loading = false;
      this._render("all");
    }
  }

  async _refreshDiscovered() {
    if (!this._data) return;
    try {
      this._data.discovered = await this._hass.callWS({ type: "bleloc/discovered", entry_id: this._entryId });
      if (this._selected?.kind === "discovered" && !this._selectedExists()) this._selected = null;
      this._render("sidebar", "issues", "details");
    } catch {
      /* keep the last list */
    }
  }

  async _subscribe() {
    this._unsubscribe();
    const entryId = this._entryId;
    try {
      const unsub = await this._hass.connection.subscribeMessage((msg) => this._onLive(msg), {
        type: "bleloc/subscribe",
        entry_id: entryId,
      });
      if (entryId !== this._entryId || !this.isConnected) unsub();
      else this._unsub = unsub;
    } catch (err) {
      this._unsub = null;
    }
  }

  _unsubscribe() {
    if (this._unsub) {
      try {
        this._unsub();
      } catch {
        /* connection already closed */
      }
    }
    this._unsub = null;
  }

  _onLive(message) {
    if (!this._data || !message) return;
    const { type, data } = message;
    const state = this._data.state ?? (this._data.state = {});
    const lists = { device: "devices", node: "nodes", room: "rooms" };
    if (type === "snapshot" && data) {
      this._data.state = data;
      this._data.connected = true;
    } else if (lists[type] && data?.id) {
      const list = state[lists[type]] ?? (state[lists[type]] = []);
      const index = list.findIndex((x) => x.id === data.id);
      if (index >= 0) list[index] = { ...list[index], ...data };
      else list.push(data);
      if (type === "node") {
        const geo = this._geoNode(data.id);
        if (geo && typeof data.online === "boolean") geo.online = data.online;
        if (!geo) this._scheduleReload();
      }
    } else if (type === "removed" && data?.kind && lists[data.kind]) {
      state[lists[data.kind]] = (state[lists[data.kind]] ?? []).filter((x) => x.id !== data.id);
    } else if (type === "config_changed") {
      this._scheduleReload();
      return;
    } else {
      return;
    }
    this._lastUpdate = Date.now();
    this._render("header", "sidebar", "map", "issues", "details");
  }

  _scheduleReload() {
    clearTimeout(this._reloadTimer);
    this._reloadTimer = setTimeout(() => this._load(true), 800);
  }

  async _signPlans() {
    for (const floor of this._data?.site?.floors ?? []) {
      const path = floor.plan_path;
      if (!path || this._signed.has(path)) continue;
      this._signed.set(path, null);
      try {
        const result = await this._hass.callWS({ type: "auth/sign_path", path, expires: 24 * 3600 });
        this._signed.set(path, result.path);
        this._render("map");
      } catch {
        this._signed.delete(path);
      }
    }
  }

  // ------------------------------------------------------------ lookups

  get _isAdmin() {
    return !!this._data?.is_admin;
  }

  _floors() {
    return this._data?.site?.floors ?? [];
  }

  _floor(id = this._floorId) {
    return this._floors().find((f) => f.id === id) ?? null;
  }

  _geoNodes() {
    return this._data?.site?.nodes ?? [];
  }

  _geoNode(id) {
    return this._geoNodes().find((n) => n.id === id) ?? null;
  }

  _liveNode(id) {
    return (this._data?.state?.nodes ?? []).find((n) => n.id === id) ?? null;
  }

  _suggestion(id) {
    return (this._data?.placement ?? []).find((p) => p.node_id === id) ?? null;
  }

  async _refreshPlacement() {
    if (!this._data || !this._nodes().some((n) => !n.floor_id)) return;
    try {
      const list = await this._hass.callWS({ type: "bleloc/placement", entry_id: this._entryId });
      const before = JSON.stringify(this._data.placement ?? []);
      this._data.placement = list ?? [];
      if (JSON.stringify(this._data.placement) !== before) this._render("map", "details", "issues");
    } catch {
      /* older server or offline: keep the last suggestions */
    }
  }

  _nodes() {
    // Union of the site nodes (position) and the live nodes (status).
    const ids = new Set([...this._geoNodes().map((n) => n.id), ...(this._data?.state?.nodes ?? []).map((n) => n.id)]);
    return [...ids].map((id) => {
      const geo = this._geoNode(id) ?? {};
      const live = this._liveNode(id) ?? {};
      return {
        ...geo,
        ...live,
        id,
        name: live.name || geo.name || id,
        online: live.online ?? geo.online ?? false,
        floor_id: geo.floor_id ?? null,
        x: geo.x ?? null,
        y: geo.y ?? null,
        z: geo.z ?? DEFAULT_Z,
      };
    }).sort((a, b) => a.name.localeCompare(b.name));
  }

  _devices() {
    return [...(this._data?.state?.devices ?? [])].sort((a, b) => a.name.localeCompare(b.name));
  }

  _room(id) {
    return (this._data?.state?.rooms ?? []).find((r) => r.id === id) ?? null;
  }

  _discovered() {
    return this._data?.discovered ?? [];
  }

  _selectedExists() {
    const s = this._selected;
    if (!s) return false;
    if (s.kind === "manual" || s.kind === "setup") return true;
    if (s.kind === "node") return this._nodes().some((n) => n.id === s.id);
    if (s.kind === "device") return this._devices().some((d) => d.id === s.id);
    if (s.kind === "discovered") return this._discovered().some((d) => d.id === s.id);
    if (s.kind === "tracker") return (this._trackers ?? []).some((x) => x.id === s.id);
    return false;
  }

  _matches(...values) {
    const q = this._search.trim().toLowerCase();
    return !q || values.some((v) => String(v ?? "").toLowerCase().includes(q));
  }

  _fmt(value, digits = 2) {
    if (value === null || value === undefined || Number.isNaN(value)) return "–";
    return Number(value).toLocaleString(this._lang, { maximumFractionDigits: digits });
  }

  _relative(iso) {
    if (!iso) return "–";
    const seconds = Math.round((new Date(iso).getTime() - Date.now()) / 1000);
    const rtf = new Intl.RelativeTimeFormat(this._lang, { numeric: "auto" });
    const abs = Math.abs(seconds);
    if (abs < 60) return rtf.format(seconds, "second");
    if (abs < 3600) return rtf.format(Math.round(seconds / 60), "minute");
    if (abs < 86400) return rtf.format(Math.round(seconds / 3600), "hour");
    return rtf.format(Math.round(seconds / 86400), "day");
  }

  // ------------------------------------------------------------ rendering

  _render(...parts) {
    for (const p of parts) this._dirty.add(p);
    if (this._frame) return;
    this._frame = requestAnimationFrame(() => {
      this._frame = null;
      if (!this._built) return;
      const all = this._dirty.has("all");
      const dirty = this._dirty;
      this._dirty = new Set();
      if (all || dirty.has("header")) this._renderHeader();
      if (all || dirty.has("layout")) this._renderLayout();
      if (all || dirty.has("sidebar")) this._renderSidebar();
      if (all || dirty.has("issues")) this._renderIssues();
      if (all || dirty.has("map")) this._renderMap();
      if (all || dirty.has("details")) this._renderDetails();
    });
  }

  _renderHeader() {
    const t = (k, p) => this._t(k, p);
    this.$title.textContent = this._panel?.title || t("title");
    const fallback = this.shadowRoot.querySelector(".menu-fallback");
    fallback.classList.toggle("hidden", !this._narrow || !!customElements.get("ha-menu-button"));
    const sidebarBtn = this.shadowRoot.querySelector('[data-a="sidebar"]');
    sidebarBtn.title = sidebarBtn.ariaLabel = t("toggle_sidebar");
    const editBtn = this.shadowRoot.querySelector('[data-a="edit"]');
    editBtn.classList.toggle("hidden", !this._isAdmin || !this._floors().length);
    editBtn.classList.toggle("active", this._edit);
    editBtn.title = editBtn.ariaLabel = t("edit");
    const refresh = this.shadowRoot.querySelector('[data-a="refresh"]');
    refresh.title = refresh.ariaLabel = t("refresh");
    refresh.classList.toggle("spin", this._loading);
    this.$progress.classList.toggle("hidden", !this._loading);

    const floors = this._floors();
    this.$floorSelect.classList.toggle("hidden", !floors.length);
    // While the list is open, live updates leave it alone: replacing its options would close it and undo the choice.
    if (floors.length && this.shadowRoot.activeElement !== this.$floor) {
      const devices = this._devices();
      const key = floors.map((f) => f.id).join("\n");
      if (this._floorKey !== key) {
        this.$floor.innerHTML = floors.map((f) => `<option value="${esc(f.id)}"></option>`).join("");
        this._floorKey = key;
      }
      floors.forEach((f, i) => {
        const count = devices.filter((d) => d.home && d.floor_id === f.id).length;
        const text = `${f.name} (${count})`;
        const option = this.$floor.options[i];
        if (option && option.text !== text) option.text = text;
      });
      if (this.$floor.value !== (this._floorId ?? "")) this.$floor.value = this._floorId ?? "";
      this.$floor.ariaLabel = t("f_floor");
    }
    this.$updated.textContent = this._lastUpdate
      ? t("updated", { time: new Date(this._lastUpdate).toLocaleTimeString(this._lang) })
      : "";
    this.shadowRoot.querySelector('[data-a="refresh"]')?.setAttribute("title", this.$updated.textContent);
  }

  _renderLayout() {
    this.$sidebar.classList.toggle("hidden", !this._sidebarOpen);
    this.$scrim.classList.toggle("hidden", !(this._narrow && this._sidebarOpen));
    this.$details.classList.toggle("hidden", !this._selected);
    this.$map.classList.toggle("placing", !!this._placing);
    this.$map.classList.toggle("edit", this._edit);
  }

  // -- sidebar

  _renderSidebar() {
    const t = (k, p) => this._t(k, p);
    const entries = this._entries ?? [];
    this.$server.classList.toggle("hidden", entries.length < 2);
    if (entries.length > 1) {
      this.$server.innerHTML = entries
        .map((e) => `<option value="${esc(e.entry_id)}" ${e.entry_id === this._entryId ? "selected" : ""}>${esc(e.title)}</option>`)
        .join("");
    }
    const tab = (id, label, path) =>
      `<button role="tab" data-a="side-tab" data-v="${id}" class="${this._sideTab === id ? "active" : ""}" aria-selected="${this._sideTab === id}">${icon(path)}${esc(label)}</button>`;
    this.$tabs.innerHTML =
      tab("devices", t("tab_devices"), I.mdiCellphone) + tab("nodes", t("tab_nodes"), I.mdiAccessPoint) + tab("trackers", t("tab_trackers"), I.mdiTagSearch);
    this.$searchInput.placeholder = t("search");
    this.$searchInput.ariaLabel = t("search");
    if (!this._data) {
      this.$sideBody.innerHTML = "";
      return;
    }
    this.$sideBody.innerHTML =
      this._sideTab === "nodes" ? this._renderNodeLists() : this._sideTab === "trackers" ? this._renderTrackerLists() : this._renderDeviceLists();
  }

  _switch(key, label, checked) {
    return `<label class="switch"><span>${esc(label)}</span><input type="checkbox" data-toggle="${key}" ${checked ? "checked" : ""}></label>`;
  }

  _section(id, title, items, emptyText) {
    const open = !this._collapsed.has(id);
    return `<section>
      <button class="section-header" data-a="section" data-v="${id}" aria-expanded="${open}">
        <span>${esc(title)} (${items.length})</span>${icon(open ? I.mdiChevronUp : I.mdiChevronDown)}
      </button>
      ${open ? `<div class="section-body">${items.length ? items.join("") : `<div class="empty-list">${esc(emptyText ?? this._t("none"))}</div>`}</div>` : ""}
    </section>`;
  }

  _item({ kind, id, name, secondary, count, countClass = "", ring, path, status, dashed, draggable, room }) {
    const selected = this._selected?.kind === kind && this._selected?.id === id;
    return `<button class="item ${selected ? "selected" : ""}" data-a="select" data-kind="${kind}" data-v="${esc(id)}" data-testid="${kind}-item-${esc(id)}" ${room ? `data-room="${esc(room)}"` : ""} ${draggable ? 'data-drag="1"' : ""}>
      <span class="ring ${dashed ? "dashed" : ""}" style="--ring:${ring}">${icon(path)}${status ? `<span class="status" style="background:${status}"></span>` : ""}</span>
      <span class="text"><span>${esc(name)}</span>${secondary ? `<span class="secondary">${esc(secondary)}</span>` : ""}</span>
      ${count ? `<span class="count ${countClass}">${esc(count)}</span>` : ""}
    </button>`;
  }

  _renderDeviceLists() {
    const t = (k, p) => this._t(k, p);
    const devices = this._devices().filter((d) => this._matches(d.name, d.room_name, d.person, d.id));
    const item = (d) =>
      this._item({
        kind: "device",
        id: d.id,
        name: d.name,
        secondary: d.home ? [d.room_name, d.floor_id !== this._floorId ? d.floor_name : null].filter(Boolean).join(" · ") : t("away"),
        count: d.home && d.uncertainty != null ? `±${this._fmt(d.uncertainty, 1)} m` : "",
        ring: "var(--bl-device-color)",
        path: DEVICE_ICONS[d.icon] ?? I.mdiCellphone,
        status: d.home ? "var(--bl-good-color)" : "var(--bl-unknown-color)",
        dashed: !d.home,
        room: d.home ? d.room_id : null,
      });
    const here = devices.filter((d) => d.home && d.floor_id === this._floorId);
    const other = devices.filter((d) => d.home && d.floor_id !== this._floorId);
    const away = devices.filter((d) => !d.home);
    return `
      <div class="toggles">
        ${this._switch("uncertainty", t("show_uncertainty"), this._toggles.uncertainty)}
        ${this._switch("rooms", t("show_rooms"), this._toggles.rooms)}
      </div>
      ${this._section("dev-here", t("sec_here"), here.map(item))}
      ${other.length ? this._section("dev-other", t("sec_other"), other.map(item)) : ""}
      ${away.length ? this._section("away", t("sec_away"), away.map(item)) : ""}
      ${this._isAdmin ? `<button class="clear" data-a="setup">${icon(I.mdiPlus)}${esc(t("add_device"))}</button>` : ""}
      ${this._webUiLink()}`;
  }

  _renderNodeLists() {
    const t = (k, p) => this._t(k, p);
    const admin = this._isAdmin;
    const nodes = this._nodes().filter((n) => this._matches(n.name, n.id, this._room(n.room_id)?.name, n.board));
    const discovered = this._discovered().filter((d) => this._matches(d.name, d.id, d.address));
    const floorName = (id) => this._floor(id)?.name;
    const item = (n) =>
      this._item({
        kind: "node",
        id: n.id,
        name: n.name,
        secondary: [this._room(n.room_id)?.name, n.floor_id && n.floor_id !== this._floorId ? floorName(n.floor_id) : null]
          .filter(Boolean)
          .join(" · "),
        count: n.update_available ? `↑ ${n.firmware_latest}` : fwText(n),
        countClass: n.update_available ? "update" : "",
        ring: "var(--bl-node-color)",
        path: I.mdiAccessPoint,
        status: !n.online ? "var(--bl-poor-color)" : weakWifi(n) ? "var(--bl-fair-color)" : "var(--bl-good-color)",
        dashed: !n.online,
        draggable: admin && this._edit,
      });
    const newItems = discovered.map((d) =>
      this._item({
        kind: "discovered",
        id: d.id,
        name: d.name || d.id,
        secondary: d.address,
        count: fwText(d),
        ring: "var(--bl-node-color)",
        path: I.mdiAccessPointNetwork,
        dashed: true,
      })
    );
    const unplaced = nodes.filter((n) => !n.floor_id);
    const here = nodes.filter((n) => n.floor_id && n.floor_id === this._floorId);
    const other = nodes.filter((n) => n.floor_id && n.floor_id !== this._floorId);
    const updates = this._nodes().filter((n) => n.update_available && n.online);
    return `
      ${admin ? `<div class="toggles">${this._switch("edit", t("edit_mode"), this._edit)}</div>` : ""}
      ${newItems.length ? this._section("new", t("sec_new"), newItems) : ""}
      ${unplaced.length ? this._section("unplaced", t("sec_unplaced"), unplaced.map(item)) : ""}
      ${this._section("here", t("sec_here"), here.map(item))}
      ${other.length ? this._section("other", t("sec_other"), other.map(item)) : ""}
      ${admin ? `<button class="clear" data-a="manual">${icon(I.mdiPlus)}${esc(t("add_ip"))}</button>` : ""}
      ${admin && updates.length ? `<button class="clear" data-a="update-all">${icon(I.mdiUpdate)}${esc(t("update_all", { count: updates.length }))}</button>` : ""}
      ${this._webUiLink()}`;
  }

  // -- trackers

  _trackerLabel(tr) {
    return this._t(`tr_${tr.type}`);
  }

  _trackerIcon(tr) {
    if (tr.type === "airpods") return I.mdiHeadphones;
    if (tr.type === "apple_device") return I.mdiCellphone;
    return I.mdiTagOutline;
  }

  _trackerColor(tr) {
    if (tr.alert) return "var(--bl-poor-color)";
    if (tr.known) return "var(--bl-device-color)";
    return tr.separated ? "var(--bl-fair-color)" : "var(--bl-tracker-color)";
  }

  _duration(iso) {
    const minutes = Math.max(0, Math.round((Date.now() - new Date(iso).getTime()) / 60000));
    if (minutes < 60) return `${minutes} min`;
    const hours = Math.floor(minutes / 60);
    if (hours >= 24) return `${Math.floor(hours / 24)} d`;
    return minutes % 60 ? `${hours} h ${minutes % 60} min` : `${hours} h`;
  }

  _renderTrackerLists() {
    const t = (k, p) => this._t(k, p);
    if (this._trackers === null) return `<p class="hint">${esc(t("trackers_old"))}</p>`;
    const trackers = (this._trackers ?? []).filter((tr) =>
      this._matches(this._trackerLabel(tr), tr.room_name, tr.node_name, tr.device_name, tr.network, tr.id)
    );
    const item = (tr) =>
      this._item({
        kind: "tracker",
        id: tr.id,
        name: tr.known && tr.device_name ? tr.device_name : this._trackerLabel(tr),
        secondary: tr.present
          ? [tr.room_name ?? tr.node_name, tr.floor_id && tr.floor_id !== this._floorId ? tr.floor_name : null].filter(Boolean).join(" · ")
          : this._relative(tr.last_seen),
        count: tr.present ? this._duration(tr.present_since) : "",
        countClass: tr.alert ? "update" : "",
        ring: this._trackerColor(tr),
        path: this._trackerIcon(tr),
        status: tr.present ? this._trackerColor(tr) : "var(--bl-unknown-color)",
        dashed: !tr.present,
      });
    const present = trackers.filter((tr) => tr.present);
    const alert = present.filter((tr) => tr.alert);
    const known = present.filter((tr) => tr.known);
    const separated = present.filter((tr) => !tr.alert && !tr.known && tr.separated);
    const owner = present.filter((tr) => !tr.alert && !tr.known && !tr.separated);
    const gone = trackers.filter((tr) => !tr.present);
    if (!trackers.length) return `<p class="hint">${esc(t("trackers_hint"))}</p><div class="empty-list">${esc(t("trackers_none"))}</div>`;
    return `
      <p class="hint">${esc(t("trackers_hint"))}</p>
      ${alert.length ? this._section("tr-alert", t("sec_tr_alert"), alert.map(item)) : ""}
      ${this._section("tr-separated", t("sec_tr_separated"), separated.map(item))}
      ${this._section("tr-owner", t("sec_tr_owner"), owner.map(item))}
      ${known.length ? this._section("tr-known", t("sec_tr_known"), known.map(item)) : ""}
      ${gone.length ? this._section("tr-gone", t("sec_tr_gone"), gone.map(item)) : ""}`;
  }

  async _refreshTrackers() {
    if (!this._data || !this._hass) return;
    try {
      this._trackers = await this._hass.callWS({ type: "bleloc/trackers", entry_id: this._entryId });
    } catch {
      // Servers before 0.4.0 have no tracker list.
      this._trackers = null;
    }
    if (this._selected?.kind === "tracker" && !this._selectedExists()) this._selected = null;
    this._render("sidebar", "issues", "details");
  }

  _soundMessage(tr) {
    const t = (k, p) => this._t(k, p);
    const status = tr.sound_status;
    if (!status) return null;
    const node = tr.node_name ?? "";
    if (status === "requested" || status === "started") return { text: t("sound_requested", { node }) };
    if (status === "ok") return { text: t("sound_ok") };
    if (status === "no service") return { error: true, text: t("sound_no_service") };
    if (/^(connect|timeout|disconnected)/.test(status)) return { error: true, text: t("sound_unreachable", { reason: status }) };
    if (status.startsWith("rejected")) return { error: true, text: t("sound_rejected", { reason: status }) };
    return { error: true, text: t("sound_failed", { reason: status }) };
  }

  _trackerDetails(id) {
    const t = (k, p) => this._t(k, p);
    const tr = (this._trackers ?? []).find((x) => x.id === id);
    if (!tr) return "";
    const color = this._trackerColor(tr);
    const chips = [
      tr.alert ? this._chip(t("tr_alert"), "var(--bl-poor-color)") : "",
      tr.known ? this._chip(t("tr_own", { name: tr.device_name ?? "" }), "var(--bl-device-color)") : "",
      tr.present ? this._chip(tr.separated ? t("tr_separated") : t("tr_with_owner"), tr.separated ? "var(--bl-fair-color)" : undefined) : this._chip(t("tr_gone")),
      tr.present ? this._chip(this._duration(tr.present_since)) : "",
    ].filter(Boolean);
    const sound = this._soundMessage(tr);
    const body = `
      <div class="actions">
        ${this._isAdmin && tr.can_sound ? `<button class="action primary" data-a="tracker-sound" ${this._busy ? "disabled" : ""}>${icon(I.mdiVolumeHigh)}${esc(t("play_sound"))}</button>` : ""}
      </div>
      ${sound && !this._message ? `<div class="message ${sound.error ? "error" : ""}">${esc(sound.text)}</div>` : ""}
      ${this._status()}
      ${this._table(t("general"), [
        [t("f_type"), this._trackerLabel(tr)],
        [t("f_network"), t(`net_${tr.network}`)],
        [t("f_status"), tr.present ? (tr.separated ? t("tr_separated") : t("tr_with_owner")) : t("tr_gone")],
        [t("f_room"), tr.room_name],
        [t("f_floor"), tr.floor_name],
        [t("f_nearest"), tr.node_name],
        [t("f_signal"), tr.present ? `${Math.round(tr.rssi)} dBm` : null],
        [t("f_present_since"), tr.present ? this._relative(tr.present_since) : null],
        [t("f_first_seen"), this._relative(tr.first_seen)],
        [t("f_last_seen"), this._relative(tr.last_seen)],
        [t("f_address_changes"), tr.address_changes ? String(tr.address_changes) : null],
        [t("f_id"), `<span class="mono">${esc(tr.current_id)}</span>`, true],
      ])}
      <p class="hint">${esc(t("tracker_hint"))}</p>`;
    return `${this._detailHeader({
      ring: color,
      path: this._trackerIcon(tr),
      dashed: !tr.present,
      title: tr.known && tr.device_name ? tr.device_name : this._trackerLabel(tr),
      subtitle: [t(`net_${tr.network}`), tr.room_name ?? tr.node_name].filter(Boolean).join(" · "),
      chips,
    })}
      <div class="body">${body}</div>`;
  }

  _webUiLink() {
    const url = this._data?.web_ui;
    if (!url) return "";
    return `<button class="clear" data-a="web-ui">${icon(I.mdiOpenInNew)}${esc(this._t("web_ui"))}</button>`;
  }

  // -- alert card

  _issues() {
    const t = (k, p) => this._t(k, p);
    if (!this._data) return [];
    const issues = [];
    const nodes = this._nodes();
    if (this._data.connected === false) issues.push({ key: "disconnected", severity: "error", text: t("issue_disconnected") });
    const offline = nodes.filter((n) => !n.online);
    if (offline.length) {
      const text = offline.length === 1 ? t("issue_offline_one", { name: offline[0].name }) : t("issue_offline", { count: offline.length });
      issues.push({ key: `offline:${offline.map((n) => n.id).join(",")}`, severity: "warning", text, action: "show-offline", label: t("issue_show") });
    }
    const weak = nodes.filter(weakWifi);
    if (weak.length) {
      const text = weak.length === 1 ? t("issue_weak_wifi_one", { name: weak[0].name, rssi: weak[0].wifi_rssi }) : t("issue_weak_wifi", { count: weak.length });
      issues.push({ key: `weak:${weak.map((n) => n.id).join(",")}`, severity: "warning", text, action: "show-weak", label: t("issue_show") });
    }
    const discovered = this._discovered();
    if (discovered.length && this._isAdmin) {
      issues.push({ key: `new:${discovered.length}`, severity: "info", text: t("issue_discovered", { count: discovered.length }), action: "show-new", label: t("issue_adopt") });
    }
    const unplaced = nodes.filter((n) => !n.floor_id);
    if (unplaced.length && this._isAdmin && this._floors().length) {
      issues.push({ key: `unplaced:${unplaced.length}`, severity: "info", text: t("issue_unplaced", { count: unplaced.length }), action: "show-unplaced", label: t("issue_place") });
    }
    const alerts = (this._trackers ?? []).filter((tr) => tr.alert);
    if (alerts.length) {
      // Ahead of the other warnings: a foreign tracker can mean someone is being followed.
      issues.unshift({ key: `trackers:${alerts.map((tr) => tr.id).join(",")}`, severity: "warning", text: t("issue_trackers", { count: alerts.length }), action: "show-trackers", label: t("issue_show_trackers") });
    }
    const updates = nodes.filter((n) => n.update_available && n.online);
    if (updates.length && this._isAdmin) {
      issues.push({ key: `updates:${updates.length}`, severity: "info", text: t("issue_updates", { count: updates.length }), action: "update-all", label: t("issue_update") });
    }
    return issues;
  }

  _renderIssues() {
    const t = (k, p) => this._t(k, p);
    let html = "";
    if (this._placing) {
      const name = this._nodes().find((n) => n.id === this._placing)?.name ?? this._placing;
      const accept = this._suggestion(this._placing) ? `<button class="text-button" data-a="accept-suggestion" data-v="${esc(this._placing)}">${esc(t("accept_suggestion"))}</button>` : "";
      html = this._banner("edit", I.mdiCrosshairsGps, t("place_hint", { name }), `${accept}<button class="text-button" data-a="cancel-place">${esc(t("cancel"))}</button>`);
    } else if (this._edit) {
      html = this._banner("edit", I.mdiPencilOutline, t("edit_hint"), `<button class="text-button" data-a="edit">${esc(t("done"))}</button>`);
    } else {
      const issues = this._issues();
      const signature = issues.map((i) => i.key).join("|");
      if (issues.length && signature !== this._dismissed) {
        const order = { error: 0, warning: 1, info: 2 };
        issues.sort((a, b) => order[a.severity] - order[b.severity]);
        const shown = this._issuesExpanded ? issues : issues.slice(0, 1);
        const glyph = (s) => (s === "error" ? I.mdiAlertCircle : s === "warning" ? I.mdiAlert : I.mdiInformation);
        html = `<div class="issues ${issues[0].severity}">
          <ul>${shown
            .map(
              (i) => `<li class="${i.severity}">${icon(glyph(i.severity))}<span class="issue-text">${i.text}</span>
                ${i.action ? `<button class="text-button" data-a="${i.action}">${esc(i.label)}</button>` : ""}</li>`
            )
            .join("")}</ul>
          <div class="issue-actions">
            ${issues.length > 1 ? `<button class="text-button" data-a="issues-more">${this._issuesExpanded ? "–" : t("issue_more", { count: issues.length - 1 })}</button>` : ""}
            <button class="close" data-a="issues-dismiss" data-v="${esc(signature)}" title="${esc(t("issue_dismiss"))}" aria-label="${esc(t("issue_dismiss"))}">${icon(I.mdiClose)}</button>
          </div>
        </div>`;
      }
    }
    if (this.$issues.innerHTML !== html) this.$issues.innerHTML = html;
    const banner = this.$issues.firstElementChild;
    // Space the floating bar and the hint card take at the top of the map.
    const bar = this.hasAttribute("standalone") ? 52 : 0;
    const inset = banner ? banner.offsetTop + banner.offsetHeight : bar;
    if (Math.abs(inset - (this._topInset ?? 0)) > 2) {
      this._topInset = inset;
      if (!this._interacted) {
        this._needsFit = true;
        this._render("map");
      }
    }
  }

  _banner(cls, path, text, actions) {
    return `<div class="issues"><ul><li class="${cls}">${icon(path)}<span class="issue-text">${text}</span></li></ul>
      <div class="issue-actions">${actions}</div></div>`;
  }

  // -- map

  _bounds(floor) {
    const d = floor.drawing;
    if (d) {
      const pts = [
        ...(d.walls ?? []).flatMap((w) => [[w.x1, w.y1], [w.x2, w.y2]]),
        ...(d.shapes ?? []).flatMap((s) => s.points ?? []),
        ...(d.columns ?? []).map((c) => [c.x, c.y]),
      ];
      if (pts.length) {
        const xs = pts.map((p) => p[0]);
        const ys = pts.map((p) => p[1]);
        const x = Math.min(...xs);
        const y = Math.min(...ys);
        return { x, y, w: Math.max(1, Math.max(...xs) - x), h: Math.max(1, Math.max(...ys) - y) };
      }
    }
    if (floor.width > 0 && floor.depth > 0) return { x: 0, y: 0, w: floor.width, h: floor.depth };
    const pts = (floor.rooms ?? []).flatMap((r) => r.polygon ?? []);
    if (!pts.length) return { x: 0, y: 0, w: 10, h: 10 };
    const xs = pts.map((p) => p[0]);
    const ys = pts.map((p) => p[1]);
    const x = Math.min(...xs);
    const y = Math.min(...ys);
    return { x, y, w: Math.max(1, Math.max(...xs) - x), h: Math.max(1, Math.max(...ys) - y) };
  }

  _fit() {
    const floor = this._floor();
    const w = this.$map?.clientWidth;
    const h = this.$map?.clientHeight;
    if (!floor || !w || !h) return;
    const b = this._bounds(floor);
    const pad = 40;
    const top = pad + (this._topInset ?? 0);
    const bottom = this._narrow ? 72 : pad;
    const k = clamp(Math.min((w - pad * 2) / b.w, (h - top - bottom) / b.h), MIN_K, MAX_K);
    this._view = {
      k,
      tx: (w - b.w * k) / 2 - b.x * k,
      ty: top + Math.max(0, (h - top - bottom - b.h * k) / 2) - b.y * k,
    };
    this._needsFit = false;
  }

  _zoomBy(factor, cx, cy) {
    const w = this.$map.clientWidth;
    const h = this.$map.clientHeight;
    const px = cx ?? w / 2;
    const py = cy ?? h / 2;
    const v = this._view;
    const k = clamp(v.k * factor, MIN_K, MAX_K);
    this._view = { k, tx: px - ((px - v.tx) * k) / v.k, ty: py - ((py - v.ty) * k) / v.k };
    this._interacted = true;
    this._render("map");
  }

  _centerOn(x, y) {
    const k = Math.max(this._view.k, 60);
    this._view = { k, tx: this.$map.clientWidth / 2 - x * k, ty: this.$map.clientHeight / 2 - y * k };
    this._interacted = true;
    this._render("map");
  }

  _toScreen(x, y) {
    return [this._view.tx + x * this._view.k, this._view.ty + y * this._view.k];
  }

  _toWorld(clientX, clientY) {
    const rect = this.$map.getBoundingClientRect();
    return [(clientX - rect.left - this._view.tx) / this._view.k, (clientY - rect.top - this._view.ty) / this._view.k];
  }

  _renderMap() {
    const t = (k, p) => this._t(k, p);
    const floor = this._floor();
    let state = "";
    if (this._error) state = `<div class="state error">${esc(t("load_error", { error: this._error }))}</div>`;
    else if (this._entries && !this._entries.length) state = `<div class="state">${icon(I.mdiMapMarkerRadius)}${esc(t("no_entry"))}</div>`;
    else if (!this._data) state = `<div class="state">${esc(t("loading"))}</div>`;
    else if (!floor) {
      state = `<div class="state">${icon(I.mdiLayersOutline)}${esc(t("no_floors"))}${
        this._data.web_ui ? `<div><button class="text-button" data-a="web-ui">${esc(t("web_ui"))}</button></div>` : ""
      }</div>`;
    }
    if (this.$state.innerHTML !== state) this.$state.innerHTML = state;
    this.$controls.classList.toggle("hidden", !floor);
    this.$controls.querySelectorAll("button").forEach((b) => {
      const key = { "zoom-selected": "zoom_selected", "zoom-fit": "zoom_fit", "zoom-in": "zoom_in", "zoom-out": "zoom_out" }[b.dataset.a];
      b.title = b.ariaLabel = t(key);
    });
    if (!floor) {
      this.$world.innerHTML = "";
      this.$marks.innerHTML = "";
      return;
    }
    if (this._needsFit) this._fit();
    const v = this._view;
    this.$world.setAttribute("transform", `translate(${v.tx},${v.ty}) scale(${v.k})`);

    const worldKey = `${floor.id}|${this._signed.get(floor.plan_path) ?? ""}|${this._toggles.uncertainty}|${JSON.stringify(
      (this._data.state?.rooms ?? []).map((r) => r.occupied)
    )}|${this._devicesOnFloor().map((d) => `${d.x},${d.y},${d.uncertainty}`).join(";")}|${this._data.site === this._lastSite}`;
    if (worldKey !== this._worldKey) {
      this._worldKey = worldKey;
      this._lastSite = this._data.site;
      this.$world.innerHTML = this._worldSvg(floor);
    }
    this.$marks.innerHTML = this._marksSvg(floor);
  }

  _devicesOnFloor() {
    return this._devices().filter((d) => d.home && d.floor_id === this._floorId && d.x != null && d.y != null);
  }

  _worldSvg(floor) {
    const parts = [];
    const signed = this._signed.get(floor.plan_path);
    const hasPlan = !!(floor.plan && signed);
    if (hasPlan) {
      parts.push(
        `<image class="m-plan" href="${esc(signed)}" x="0" y="0" width="${floor.plan.width}" height="${floor.plan.height}" preserveAspectRatio="none"></image>`
      );
    }
    const drawing = floor.drawing;
    for (const room of floor.rooms ?? []) {
      if (!room.polygon?.length) continue;
      const occupied = this._room(room.id)?.occupied;
      const points = room.polygon.map((p) => p.join(",")).join(" ");
      parts.push(`<polygon class="m-room ${hasPlan ? "plan" : ""} ${occupied ? "occupied" : ""}" data-testid="room-${esc(room.id)}" points="${points}"></polygon>`);
    }
    if (drawing) {
      parts.push(this._twinSvg(drawing));
    } else {
      for (const zone of floor.zones ?? []) {
        if (!zone.polygon?.length) continue;
        parts.push(`<polygon class="m-zone" points="${zone.polygon.map((p) => p.join(",")).join(" ")}"></polygon>`);
      }
      for (const w of floor.walls ?? []) {
        parts.push(`<line class="m-wall" x1="${w.x1}" y1="${w.y1}" x2="${w.x2}" y2="${w.y2}"></line>`);
      }
    }
    if (this._toggles.uncertainty) {
      for (const d of this._devicesOnFloor()) {
        if (d.uncertainty > 0) parts.push(`<circle class="m-unc" cx="${d.x}" cy="${d.y}" r="${d.uncertainty}"></circle>`);
      }
    }
    return parts.join("");
  }

  /** The Digital Twin plan of a floor: shapes, walls with their thickness, doors with their swing, windows, columns and labels (metres). */
  _twinSvg(d) {
    const parts = [];
    const pts = (list) => list.map((p) => `${p[0]},${p[1]}`).join(" ");
    const lerp = (a, b, t) => [a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t];
    for (const shape of d.shapes ?? []) {
      if ((shape.points?.length ?? 0) < 3) continue;
      parts.push(`<polygon class="m-shape ${esc(shape.kind)}" points="${pts(shape.points)}"></polygon>`);
      // Stairs: treads across the run, which starts at the first edge, like Digital Twin draws them.
      if (shape.kind === "stairs" && shape.points.length === 4) {
        const [a, b, c, e] = shape.points;
        const run = Math.hypot(e[0] - a[0], e[1] - a[1]);
        const steps = Math.max(2, Math.round(run / 0.28));
        for (let i = 1; i < steps; i++) {
          const p = lerp(a, e, i / steps);
          const q = lerp(b, c, i / steps);
          parts.push(`<line class="m-tread" x1="${p[0]}" y1="${p[1]}" x2="${q[0]}" y2="${q[1]}"></line>`);
        }
      }
    }
    for (const w of d.walls ?? []) {
      parts.push(`<line class="m-twall" x1="${w.x1}" y1="${w.y1}" x2="${w.x2}" y2="${w.y2}" stroke-width="${Math.max(w.thickness, 0.06)}"></line>`);
    }
    for (const o of d.windows ?? []) {
      const t = Math.max(o.thickness, 0.06);
      parts.push(`<line class="m-window" x1="${o.x1}" y1="${o.y1}" x2="${o.x2}" y2="${o.y2}" stroke-width="${t}"></line>`);
      parts.push(`<line class="m-window-pane" x1="${o.x1}" y1="${o.y1}" x2="${o.x2}" y2="${o.y2}"></line>`);
    }
    for (const o of d.doors ?? []) {
      const len = Math.hypot(o.x2 - o.x1, o.y2 - o.y1) || 1;
      const ux = (o.x2 - o.x1) / len;
      const uy = (o.y2 - o.y1) / len;
      const side = o.swing < 0 ? -1 : 1;
      const nx = -uy * side;
      const ny = ux * side;
      if (o.kind === "sliding" || o.kind === "garage") {
        parts.push(`<line class="m-door" x1="${o.x1}" y1="${o.y1}" x2="${o.x2}" y2="${o.y2}"></line>`);
        continue;
      }
      // One leaf from the hinge, or two half leaves for a double door; each with its quarter arc.
      const leaves = o.kind === "double"
        ? [[[o.x1, o.y1], [ux, uy], len / 2], [[o.x2, o.y2], [-ux, -uy], len / 2]]
        : o.hinge === "end"
          ? [[[o.x2, o.y2], [-ux, -uy], len]]
          : [[[o.x1, o.y1], [ux, uy], len]];
      for (const [h, u, r] of leaves) {
        const open = [h[0] + nx * r, h[1] + ny * r];
        const closed = [h[0] + u[0] * r, h[1] + u[1] * r];
        const sweep = (u[0] * ny - u[1] * nx) > 0 ? 1 : 0;
        parts.push(`<line class="m-door" x1="${h[0]}" y1="${h[1]}" x2="${open[0]}" y2="${open[1]}"></line>`);
        parts.push(`<path class="m-door-arc" d="M ${closed[0]} ${closed[1]} A ${r} ${r} 0 0 ${sweep} ${open[0]} ${open[1]}"></path>`);
      }
    }
    for (const c of d.columns ?? []) {
      parts.push(
        c.shape === "square"
          ? `<rect class="m-column" x="${c.x - c.size / 2}" y="${c.y - c.size / 2}" width="${c.size}" height="${c.size}"></rect>`
          : `<circle class="m-column" cx="${c.x}" cy="${c.y}" r="${c.size / 2}"></circle>`
      );
    }
    for (const l of d.labels ?? []) {
      parts.push(`<text class="m-label" x="${l.x}" y="${l.y}" font-size="${l.size}">${esc(l.text)}</text>`);
    }
    return parts.join("");
  }

  _marksSvg(floor) {
    const parts = [];
    const sel = this._selected;
    if (this._toggles.rooms) {
      for (const room of floor.rooms ?? []) {
        if (!room.polygon?.length) continue;
        // Top-left corner of the room, like Digital Twin, so markers in the middle stay readable.
        const [x0, y0] = this._toScreen(Math.min(...room.polygon.map((p) => p[0])), Math.min(...room.polygon.map((p) => p[1])));
        const live = this._room(room.id);
        const count = live?.person_count ? ` <tspan class="count">· ${live.person_count}</tspan>` : "";
        parts.push(`<text class="room-label" x="${x0 + 8}" y="${y0 + 18}">${esc(room.name)}${count}</text>`);
      }
    }
    for (const d of this._devicesOnFloor()) {
      const [cx, cy] = this._toScreen(d.x, d.y);
      const selected = sel?.kind === "device" && sel.id === d.id;
      const path = DEVICE_ICONS[d.icon] ?? I.mdiCellphone;
      parts.push(`<g class="device ${this._placing ? "dim" : ""}" data-device="${esc(d.id)}" data-testid="device-dot-${esc(d.id)}" data-room="${esc(d.room_id ?? "")}" role="button" tabindex="0" aria-label="${esc(d.name)}">
        <title>${esc(d.name)}</title>
        ${selected ? `<circle class="selection" cx="${cx}" cy="${cy}" r="24"></circle>` : ""}
        <circle class="disc" cx="${cx}" cy="${cy}" r="18" stroke="var(--bl-device-color)"></circle>
        <path class="icon" d="${path}" transform="translate(${cx - 10},${cy - 10}) scale(.8333)" fill="var(--primary-text-color)"></path>
        <text class="label" x="${cx}" y="${cy + 32}">${esc(d.name)}</text>
        ${d.room_name ? `<text class="sublabel" x="${cx}" y="${cy + 45}">${esc(d.room_name)}</text>` : ""}
      </g>`);
    }
    if (this._isAdmin) {
      for (const n of this._nodes()) {
        const p = !n.floor_id ? this._suggestion(n.id) : null;
        if (!p || p.floor_id !== floor.id) continue;
        if (this._placing && this._placing !== n.id) continue;
        const [cx, cy] = this._toScreen(p.x, p.y);
        const r = Math.max(22, p.accuracy * this._view.k);
        const selected = sel?.kind === "node" && sel.id === n.id;
        parts.push(`<g class="node suggested" data-node="${esc(n.id)}" data-ghost="1" role="button" tabindex="0" aria-label="${esc(`${n.name} · ${this._t("suggestion")}`)}">
          <title>${esc(n.name)}\n${esc(this._t("suggestion"))}</title>
          <circle class="m-suggest" cx="${cx}" cy="${cy}" r="${r}"></circle>
          ${selected ? `<circle class="selection" cx="${cx}" cy="${cy}" r="26"></circle>` : ""}
          <circle class="disc" cx="${cx}" cy="${cy}" r="20" stroke="var(--bl-node-color)"></circle>
          <path class="icon" d="${I.mdiAccessPoint}" transform="translate(${cx - 12},${cy - 12})" fill="var(--primary-text-color)"></path>
          <text class="label" x="${cx}" y="${cy + 34}">${esc(n.name)}</text>
          <text class="sublabel" x="${cx}" y="${cy + 47}">${esc(this._t("suggestion"))}</text>
        </g>`);
      }
    }
    for (const n of this._nodes()) {
      if (n.floor_id !== floor.id || n.x == null || n.y == null) continue;
      const [cx, cy] = this._toScreen(n.x, n.y);
      const selected = sel?.kind === "node" && sel.id === n.id;
      const dragging = this._drag?.kind === "node" && this._drag.id === n.id && this._drag.moved;
      const room = this._room(n.room_id)?.name ?? "";
      parts.push(`<g class="node ${n.online ? "" : "offline"} ${dragging ? "dragging" : ""}" data-node="${esc(n.id)}" role="button" tabindex="0" aria-label="${esc(n.name)}">
        <title>${esc(n.name)}${n.firmware ? `\n${esc(n.firmware)}` : ""}</title>
        ${selected ? `<circle class="selection" cx="${cx}" cy="${cy}" r="26"></circle>` : ""}
        <circle class="disc" cx="${cx}" cy="${cy}" r="20" stroke="var(--bl-node-color)"></circle>
        <path class="icon" d="${I.mdiAccessPoint}" transform="translate(${cx - 12},${cy - 12})" fill="var(--primary-text-color)"></path>
        <circle class="status" cx="${cx + 15}" cy="${cy - 15}" r="5" fill="${!n.online ? "var(--bl-poor-color)" : weakWifi(n) ? "var(--bl-fair-color)" : "var(--bl-good-color)"}"></circle>
        ${n.update_available ? `<g class="badge" transform="translate(${cx - 15},${cy + 15})"><circle r="7"></circle><path d="${I.mdiUpdate}" transform="translate(-5,-5) scale(.4167)"></path></g>` : ""}
        <text class="label" x="${cx}" y="${cy + 34}">${esc(n.name)}</text>
        ${room ? `<text class="sublabel" x="${cx}" y="${cy + 47}">${esc(room)}</text>` : ""}
      </g>`);
    }
    return parts.join("");
  }

  // -- details pane

  _renderDetails() {
    const s = this._selected;
    this._renderLayout();
    if (!s) {
      this.$details.innerHTML = "";
      return;
    }
    // Do not replace a field the user is typing in.
    const active = this.shadowRoot.activeElement;
    if (active && this.$details.contains(active) && /^(INPUT|SELECT)$/.test(active.tagName) && this._detailsKey === `${s.kind}|${s.id}|${this._detailTab}`) {
      return;
    }
    this._detailsKey = `${s.kind}|${s.id}|${this._detailTab}`;
    let html = "";
    if (s.kind === "node") html = this._nodeDetails(s.id);
    else if (s.kind === "device") html = this._deviceDetails(s.id);
    else if (s.kind === "discovered") html = this._discoveredDetails(s.id);
    else if (s.kind === "tracker") html = this._trackerDetails(s.id);
    else if (s.kind === "manual") html = this._manualDetails();
    else if (s.kind === "setup") html = this._setupDetails();
    const scroll = this.$details.querySelector(".body")?.scrollTop ?? 0;
    this.$details.innerHTML = html;
    const body = this.$details.querySelector(".body");
    if (body) body.scrollTop = scroll;
  }

  _detailHeader({ ring, path, dashed, title, subtitle, chips }) {
    const t = (k) => this._t(k);
    return `<header>
      <div class="avatar ${dashed ? "dashed" : ""}" style="border-color:${ring}">${icon(path)}</div>
      <div class="title">
        <h2>${esc(title)}</h2>
        ${subtitle ? `<div class="subtitle">${esc(subtitle)}</div>` : ""}
        ${chips?.length ? `<div class="chips">${chips.join("")}</div>` : ""}
      </div>
      <button class="icon" data-a="close-details" title="${esc(t("close"))}" aria-label="${esc(t("close"))}">${icon(I.mdiClose)}</button>
    </header>`;
  }

  _chip(text, color) {
    return `<span class="chip" ${color ? `style="--chip:${color}"` : ""}>${esc(text)}</span>`;
  }

  _table(title, rows) {
    const filtered = rows.filter(([, v]) => v !== null && v !== undefined && v !== "");
    if (!filtered.length) return "";
    return `<h3>${esc(title)}</h3><dl>${filtered.map(([k, v, raw]) => `<dt>${esc(k)}</dt><dd>${raw ? v : esc(v)}</dd>`).join("")}</dl>`;
  }

  _status() {
    return `${this._busy ? '<div class="busy"></div>' : ""}${
      this._message ? `<div class="message ${this._message.error ? "error" : ""}">${esc(this._message.text)}</div>` : ""
    }`;
  }

  _suggestionBlock(n) {
    const t = (k, p) => this._t(k, p);
    if (n.floor_id || !this._isAdmin || !this._floors().length) return "";
    const p = this._suggestion(n.id);
    if (!p) return `<h3>${esc(t("suggestion"))}</h3><p class="hint">${esc(t("suggestion_none"))}</p>`;
    const floorName = this._floor(p.floor_id)?.name ?? p.floor_name;
    const text = t("suggestion_text", {
      room: p.room_name ?? "",
      floor: p.room_name ? ` · ${floorName}` : floorName,
      acc: this._fmt(p.accuracy),
    });
    const basis = p.basis === "area"
      ? t("suggestion_basis_area")
      : t(p.basis === "radio+area" ? "suggestion_basis_both" : "suggestion_basis_radio", { nodes: p.nodes, devices: p.devices });
    const unsure = p.basis !== "area" && p.floor_share < 0.8 ? ` ${t("suggestion_floor_unsure", { pct: Math.round(p.floor_share * 100) })}` : "";
    // Strongest first: which placed nodes this node hears (or that hear it), so the user can judge the suggestion.
    const heard = new Map();
    for (const sig of p.signals ?? []) {
      if (sig.direction === "device" || !sig.node_id) continue;
      const prev = heard.get(sig.node_id);
      if (!prev || sig.value > prev.value) heard.set(sig.node_id, sig);
    }
    const rows = [...heard.values()].sort((a, b) => b.value - a.value).slice(0, 5)
      .map((sig) => [this._nodeName(sig.node_id) || sig.name, `${Math.round(sig.value)} dBm`]);
    return `<h3>${esc(t("suggestion"))}</h3>
      <p class="suggestion">${text}</p>
      <p class="hint">${basis}${unsure}</p>
      ${p.offline_nodes?.length ? `<p class="hint warn">${esc(t("suggestion_offline", { nodes: p.offline_nodes.join(", ") }))}</p>` : ""}
      ${rows.length ? `<dl class="signals">${rows.map(([k, v]) => `<dt>${esc(k)}</dt><dd>${esc(v)}</dd>`).join("")}</dl>` : ""}
      <div class="actions">
        <button class="action primary" data-a="accept-suggestion" data-v="${esc(n.id)}" ${this._busy ? "disabled" : ""}>${icon(I.mdiMapMarkerCheck)}${esc(t("accept_suggestion"))}</button>
        <button class="action" data-a="show-suggestion" data-v="${esc(n.id)}">${icon(I.mdiCrosshairsGps)}${esc(t("show_on_map"))}</button>
      </div>`;
  }

  _nodeDetails(id) {
    const t = (k, p) => this._t(k, p);
    const n = this._nodes().find((x) => x.id === id);
    if (!n) return "";
    const admin = this._isAdmin;
    const floor = this._floor(n.floor_id);
    const room = this._room(n.room_id)?.name;
    const chips = [
      this._chip(n.online ? t("online") : t("offline"), n.online ? "var(--bl-good-color)" : "var(--bl-poor-color)"),
      n.firmware ? this._chip(isEsphome(n) ? fwText(n) : `${t("f_firmware")} ${n.firmware}`) : "",
      weakWifi(n) ? this._chip(t("weak_wifi"), "var(--bl-fair-color)") : "",
      n.update_available ? this._chip(`↑ ${n.firmware_latest}`, "var(--bl-fair-color)") : "",
      n.ota_status?.startsWith("downloading") ? this._chip(t("ota_running", { pct: n.ota_status.match(/\d+/)?.[0] ?? "…" }), "var(--primary-color)") : "",
      !n.floor_id ? this._chip(t("unplaced")) : "",
    ].filter(Boolean);
    const tabs = admin ? ["overview", "position"] : ["overview"];
    if (!tabs.includes(this._detailTab)) this._detailTab = "overview";
    let body = "";
    if (this._detailTab === "position") {
      const f = this._form;
      const floors = this._floors();
      body = `
        ${this._suggestionBlock(n)}
        <form class="form" data-submit="save-position">
          <label>${esc(t("f_floor"))}
            <select name="floor_id">
              <option value="" ${!f.floor_id ? "selected" : ""}>${esc(t("no_floor"))}</option>
              ${floors.map((fl) => `<option value="${esc(fl.id)}" ${fl.id === f.floor_id ? "selected" : ""}>${esc(fl.name)}</option>`).join("")}
            </select>
          </label>
          <div class="grid">
            <label>${esc(t("f_x"))}<input name="x" type="number" step="0.1" inputmode="decimal" value="${f.x ?? ""}"></label>
            <label>${esc(t("f_y"))}<input name="y" type="number" step="0.1" inputmode="decimal" value="${f.y ?? ""}"></label>
            <label>${esc(t("f_z"))}<input name="z" type="number" step="0.1" min="0" max="10" inputmode="decimal" value="${f.z ?? DEFAULT_Z}"></label>
          </div>
          <div class="actions">
            <button class="action primary" type="submit" ${this._busy ? "disabled" : ""}>${icon(I.mdiCheck)}${esc(t("save"))}</button>
            ${this._floors().length ? `<button class="action" type="button" data-a="place">${icon(I.mdiCrosshairsGps)}${esc(t("place"))}</button>` : ""}
            ${n.floor_id ? `<button class="action danger" type="button" data-a="unplace">${icon(I.mdiMapMarkerOff)}${esc(t("unplace"))}</button>` : ""}
          </div>
        </form>
        ${this._status()}
        <p class="hint">${esc(t("position_hint"))}</p>`;
    } else {
      body = `
        <div class="actions">
          <button class="action" data-a="identify" ${n.online ? "" : "disabled"}>${icon(I.mdiLedOn)}${esc(t("identify"))}</button>
          ${admin && n.update_available && n.online ? `<button class="action primary" data-a="update">${icon(I.mdiUpdate)}${esc(t("update_to", { version: n.firmware_latest }))}</button>` : ""}
          ${n.floor_id ? `<button class="action" data-a="show-on-map">${icon(I.mdiCrosshairsGps)}${esc(t("show_on_map"))}</button>` : ""}
          ${admin && !n.floor_id && this._floors().length ? `<button class="action" data-a="place">${icon(I.mdiMapMarker)}${esc(t("place"))}</button>` : ""}
        </div>
        ${n.ota_status && !n.ota_status.startsWith("downloading") ? `<div class="message error">${t("ota_failed", { reason: n.ota_status })}</div>` : ""}
        ${this._status()}
        ${weakWifi(n) ? `<p class="hint warn">${t("weak_wifi_hint", { limit: WEAK_WIFI_DBM })}</p>` : ""}
        ${this._suggestionBlock(n)}
        ${this._table(t("general"), [
          [t("f_status"), n.online ? t("online") : t("offline")],
          [t("f_room"), room],
          [t("f_floor"), floor?.name ?? t("no_floor")],
          [t("f_board"), n.board],
          [t("f_firmware"), n.firmware],
          [t("f_latest"), n.firmware_latest],
          [t("f_wifi"), n.wifi_rssi != null ? `${n.wifi_rssi} dBm` : null],
          [t("f_last_seen"), n.last_seen ? this._relative(n.last_seen) : null],
          [t("f_id"), `<span class="mono">${esc(n.id)}</span>`, true],
        ])}
        ${n.floor_id ? this._table(t("position"), [
          [t("f_x"), this._fmt(n.x)],
          [t("f_y"), this._fmt(n.y)],
          [t("f_z"), this._fmt(n.z)],
        ]) : ""}`;
    }
    return `${this._detailHeader({
      ring: "var(--bl-node-color)",
      path: I.mdiAccessPoint,
      dashed: !n.online,
      title: n.name,
      subtitle: [room, n.board].filter(Boolean).join(" · "),
      chips,
    })}
      <nav role="tablist">${tabs
        .map((tab) => `<button role="tab" data-a="detail-tab" data-v="${tab}" class="${this._detailTab === tab ? "active" : ""}" aria-selected="${this._detailTab === tab}">${esc(t(`tab_${tab}`))}</button>`)
        .join("")}</nav>
      <div class="body">${body}</div>`;
  }

  _deviceDetails(id) {
    const t = (k, p) => this._t(k, p);
    const d = this._devices().find((x) => x.id === id);
    if (!d) return "";
    const chips = [
      this._chip(d.home ? t("home") : t("away"), d.home ? "var(--bl-good-color)" : "var(--bl-unknown-color)"),
      d.room_name ? this._chip(d.room_name, "var(--primary-color)") : "",
    ].filter(Boolean);
    const onMap = d.home && d.x != null && d.floor_id;
    return `${this._detailHeader({
      ring: "var(--bl-device-color)",
      path: DEVICE_ICONS[d.icon] ?? I.mdiCellphone,
      dashed: !d.home,
      title: d.name,
      subtitle: [d.room_name, d.floor_name].filter(Boolean).join(" · "),
      chips,
    })}
      <nav role="tablist"><button role="tab" class="active" aria-selected="true">${esc(t("tab_overview"))}</button></nav>
      <div class="body">
        ${onMap ? `<div class="actions"><button class="action" data-a="show-on-map">${icon(I.mdiCrosshairsGps)}${esc(t("show_on_map"))}</button></div>` : ""}
        ${this._table(t("general"), [
          [t("f_status"), d.home ? t("home") : t("away")],
          [t("f_room"), d.room_name],
          [t("f_floor"), d.floor_name],
          [t("f_person"), d.person],
          [t("f_accuracy"), d.uncertainty != null ? `±${this._fmt(d.uncertainty, 1)} m` : null],
          [t("f_confidence"), d.confidence != null ? `${Math.round(d.confidence * 100)} %` : null],
          [t("f_last_seen"), d.last_seen ? this._relative(d.last_seen) : null],
          [t("f_id"), `<span class="mono">${esc(d.id)}</span>`, true],
        ])}
        ${onMap ? this._table(t("position"), [
          [t("f_x"), this._fmt(d.x)],
          [t("f_y"), this._fmt(d.y)],
          [t("f_z"), this._fmt(d.z)],
        ]) : ""}
      </div>`;
  }

  _adoptForm(hostField) {
    const t = (k, p) => this._t(k, p);
    const f = this._form;
    if (!this._isAdmin) return `<div class="message">${esc(t("admin_only"))}</div>`;
    return `<form class="form" data-submit="adopt">
        ${hostField ? `<label>${esc(t("f_host"))}<input name="host" required autocomplete="off" autocapitalize="off" spellcheck="false" placeholder="${esc(t("host_placeholder"))}" value="${esc(f.host ?? "")}"></label>` : ""}
        <label>${esc(t("f_name"))}<input name="name" autocomplete="off" value="${esc(f.name ?? "")}"></label>
        <label>${esc(t("f_admin"))}<input name="admin" type="password" autocomplete="new-password" value="${esc(f.admin ?? "")}"></label>
        <p class="hint" style="margin:0">${esc(t("admin_hint"))}</p>
        <div class="actions"><button class="action primary" type="submit" ${this._busy ? "disabled" : ""}>${icon(I.mdiCheck)}${esc(t("adopt"))}</button></div>
      </form>
      ${this._status()}`;
  }

  _discoveredDetails(id) {
    const t = (k, p) => this._t(k, p);
    const d = this._discovered().find((x) => x.id === id);
    if (!d) return "";
    return `${this._detailHeader({
      ring: "var(--bl-node-color)",
      path: I.mdiAccessPointNetwork,
      dashed: true,
      title: d.name || d.id,
      subtitle: `${t("discovered_sub")} · ${d.address}`,
      chips: [d.board && !isEsphome(d) ? this._chip(d.board) : "", d.firmware ? this._chip(isEsphome(d) ? fwText(d) : `${t("f_firmware")} ${d.firmware}`) : ""].filter(Boolean),
    })}
      <nav role="tablist"><button role="tab" class="active" aria-selected="true">${esc(t("tab_overview"))}</button></nav>
      <div class="body">
        <p class="hint">${esc(t("discovered_hint"))}</p>
        ${this._adoptForm(false)}
        ${this._table(t("general"), [
          [t("f_address"), `<span class="mono">${esc(d.address)}:${esc(d.port)}</span>`, true],
          [t("f_board"), d.board],
          [t("f_firmware"), d.firmware],
          [t("f_last_seen"), d.last_seen ? this._relative(d.last_seen) : null],
          [t("f_id"), `<span class="mono">${esc(d.id)}</span>`, true],
        ])}
      </div>`;
  }

  _manualDetails() {
    const t = (k, p) => this._t(k, p);
    return `${this._detailHeader({ ring: "var(--primary-color)", path: I.mdiLanConnect, title: t("manual_title") })}
      <nav role="tablist"><button role="tab" class="active" aria-selected="true">${esc(t("tab_overview"))}</button></nav>
      <div class="body">
        <p class="hint">${esc(t("manual_hint"))}</p>
        ${this._adoptForm(true)}
      </div>`;
  }

  // -- add-device wizard

  _setupStateHtml() {
    const t = (k, p) => this._t(k, p);
    const s = this._setup;
    if (!s) return "";
    if (s.error) return `<div class="message error">${esc(s.error)}</div>`;
    if (s.active) return `<div class="busy"></div><p class="hint">${t("setup_searching", { count: s.candidates.length })}</p>`;
    return `<p class="hint">${esc(t("setup_stopped"))}</p>
      <div class="actions"><button class="action" data-a="setup-rescan">${icon(I.mdiRefresh)}${esc(t("setup_again"))}</button></div>`;
  }

  _setupKind(c) {
    return this._t(`k_${c.kind}`);
  }

  _signal(rssi) {
    const n = rssi >= -60 ? 4 : rssi >= -70 ? 3 : rssi >= -80 ? 2 : 1;
    const label = `${Math.round(rssi)} dBm`;
    return `<span class="signal" title="${label}" aria-label="${label}">${[1, 2, 3, 4].map((i) => `<i class="${i <= n ? "on" : ""}" style="height:${i * 25}%"></i>`).join("")}</span>`;
  }

  _setupItemsHtml() {
    const t = (k, p) => this._t(k, p);
    const s = this._setup;
    const f = (s.filter ?? "").trim().toLowerCase();
    const shown = s.candidates.filter((c) => !f || [c.label, c.vendor, c.node_name, c.id].some((v) => v && String(v).toLowerCase().includes(f)));
    if (!shown.length) return `<div class="empty-list">${esc(t(s.candidates.length ? "setup_no_match" : "setup_none"))}</div>`;
    return shown
      .map((c) => {
        const secondary = [this._setupKind(c), c.name && c.vendor ? c.vendor : null, c.node_name ? t("setup_near", { node: c.node_name }) : null].filter(Boolean).join(" · ");
        return `<button class="item" data-a="setup-pick" data-v="${esc(c.id)}">
          <span class="ring ${c.kind === "private" ? "" : "dashed"}" style="--ring:var(--bl-device-color)">${icon(SETUP_ICONS[c.kind] ?? I.mdiBluetooth)}</span>
          <span class="text"><span>${esc(c.label)}</span><span class="secondary">${secondary}</span></span>
          ${this._signal(c.rssi)}
        </button>`;
      })
      .join("");
  }

  _updateSetupList() {
    const list = this.$details.querySelector("[data-setup-list]");
    const state = this.$details.querySelector("[data-setup-state]");
    if (!list || !state || this._setup?.step !== "list") {
      this._render("details");
      return;
    }
    list.innerHTML = this._setupItemsHtml();
    state.innerHTML = this._setupStateHtml();
  }

  _setupDetails() {
    const t = (k, p) => this._t(k, p);
    const s = this._setup;
    if (!s) return "";
    const nav = `<nav role="tablist"><button role="tab" class="active" aria-selected="true">${esc(t("tab_overview"))}</button></nav>`;
    if (!this._isAdmin) {
      return `${this._detailHeader({ ring: "var(--primary-color)", path: I.mdiBluetoothConnect, title: t("setup_title") })}${nav}
        <div class="body"><div class="message">${esc(t("admin_only"))}</div></div>`;
    }
    if (s.step === "list") {
      return `${this._detailHeader({ ring: "var(--primary-color)", path: I.mdiBluetoothConnect, title: t("setup_title") })}${nav}
        <div class="body">
          <p class="hint">${esc(t("setup_intro"))}</p>
          <label class="search">${icon(I.mdiMagnify)}<input type="search" data-setup-filter placeholder="${esc(t("setup_filter"))}" value="${esc(s.filter ?? "")}" autocomplete="off"></label>
          <div data-setup-state>${this._setupStateHtml()}</div>
          <div class="setup-list" data-setup-list>${this._setupItemsHtml()}</div>
        </div>`;
    }
    const c = s.pick;
    const node = c.node_name ?? c.node_id ?? "";
    const header = this._detailHeader({
      ring: "var(--bl-device-color)",
      path: SETUP_ICONS[c.kind] ?? I.mdiBluetooth,
      dashed: c.kind !== "private",
      title: c.label,
      subtitle: [this._setupKind(c), c.vendor].filter(Boolean).join(" · "),
      chips: [node ? this._chip(t("setup_near", { node })) : "", this._chip(`${Math.round(c.rssi)} dBm`)].filter(Boolean),
    });
    if (s.step === "waiting") {
      const wait = s.hint ? t("wait_retry", { node, attempt: s.attempts ?? 2 }) : s.method === "phone" ? t("wait_phone", { node }) : t("wait_pair", { node });
      return `${header}${nav}
        <div class="body">
          <div class="busy"></div>
          <div class="message">${wait}</div>
          <div class="actions"><button class="action" data-a="setup-cancel">${icon(I.mdiClose)}${esc(t("cancel"))}</button></div>
        </div>`;
    }
    const f = this._form;
    const both = c.kind === "private" && c.can_node_pair && c.can_phone_pair;
    const hint = c.method === "add" ? t("hint_add") : both ? t("hint_private") : c.method === "pair" ? t("hint_pair", { node }) : t("hint_phone");
    const go = c.method === "add" ? t("setup_add") : !both ? t("setup_pair") : c.method === "pair" ? t("setup_node") : t("setup_phone");
    const goIcon = c.method === "add" ? I.mdiCheck : c.method === "phone" ? I.mdiBluetoothSettings : I.mdiBluetoothConnect;
    const other = !both ? "" : c.method === "pair"
      ? `<button class="action" type="button" data-a="setup-phone" ${this._busy ? "disabled" : ""}>${icon(I.mdiBluetoothSettings)}${esc(t("setup_phone"))}</button>`
      : `<button class="action" type="button" data-a="setup-node" ${this._busy ? "disabled" : ""}>${icon(I.mdiBluetoothConnect)}${esc(t("setup_node"))}</button>`;
    return `${header}${nav}
      <div class="body">
        <form class="form" data-submit="setup-start">
          <label>${esc(t("f_name"))}<input name="name" autocomplete="off" placeholder="${esc(c.label)}" value="${esc(f.name ?? "")}"></label>
          <label>${esc(t("f_kind"))}<select name="kind">
            <option value="person" ${f.kind === "person" ? "selected" : ""}>${esc(t("kind_person"))}</option>
            <option value="item" ${f.kind === "item" ? "selected" : ""}>${esc(t("kind_item"))}</option>
          </select></label>
          <label>${esc(t("f_person"))}<input name="person" autocomplete="off" placeholder="${esc(t("person_placeholder"))}" value="${esc(f.person ?? "")}"></label>
          <p class="hint" style="margin:0">${hint}</p>
          <div class="actions">
            <button class="action primary" type="submit" ${this._busy ? "disabled" : ""}>${icon(goIcon)}${esc(go)}</button>
            ${other}
            <button class="action" type="button" data-a="setup-back">${icon(I.mdiChevronLeft)}${esc(t("setup_back"))}</button>
          </div>
        </form>
        ${this._status()}
        ${this._table(t("general"), [
          [t("f_vendor"), c.vendor],
          [t("f_nearest"), node],
          [t("f_signal"), `${Math.round(c.rssi)} dBm`],
          [t("f_id"), `<span class="mono">${esc(c.id)}</span>`, true],
        ])}
      </div>`;
  }

  async _startSetup() {
    this._setup = { step: "list", active: false, candidates: [], filter: "", pick: null, id: null, error: null };
    await this._startScan();
  }

  async _startScan() {
    const s = this._setup;
    if (!s) return;
    try {
      await this._hass.callWS({ type: "bleloc/setup/scan", entry_id: this._entryId, active: true });
      s.active = true;
      s.error = null;
    } catch (err) {
      s.error = err?.message ?? String(err);
    }
    if (this._setup !== s) return;
    this._updateSetupList();
    this._pollSetup();
  }

  _pollSetup() {
    clearTimeout(this._setupTimer);
    const s = this._setup;
    if (!s) return;
    const tick = async () => {
      if (this._setup !== s) return;
      try {
        if (s.step === "waiting" && s.id) {
          const st = await this._hass.callWS({ type: "bleloc/setup/status", entry_id: this._entryId, setup_id: s.id });
          if (this._setup !== s) return;
          if (st.state === "done") {
            await this._setupDone(st);
            return;
          }
          if (st.state === "waiting" && (st.hint !== s.hint || st.attempts !== s.attempts)) {
            s.hint = st.hint ?? null;
            s.attempts = st.attempts;
            this._render("details");
          }
          if (st.state === "failed") {
            s.step = "form";
            s.id = null;
            this._message = { error: true, text: st.error || this._t("setup_failed") };
            this._render("details");
          }
        } else {
          const r = await this._hass.callWS({ type: "bleloc/setup/candidates", entry_id: this._entryId });
          if (this._setup !== s) return;
          s.active = !!r.active;
          s.candidates = r.candidates ?? [];
          s.error = null;
          if (s.step === "list") this._updateSetupList();
        }
      } catch (err) {
        if (this._setup !== s) return;
        s.error = err?.message ?? String(err);
        if (s.step === "list") this._updateSetupList();
      }
      if (this._setup === s && (s.active || s.step === "waiting")) this._setupTimer = setTimeout(tick, s.step === "waiting" ? 1000 : 2000);
    };
    tick();
  }

  async _setupStartFrom(form, method) {
    const s = this._setup;
    const c = s?.pick;
    if (!c || !form) return;
    const f = Object.fromEntries(new FormData(form));
    const msg = { type: "bleloc/setup/start", candidate_id: c.id, name: (f.name ?? "").trim() || c.label, kind: f.kind };
    if (f.person?.trim()) msg.person = f.person.trim();
    if (method) msg.method = method;
    const st = await this._call(msg);
    if (!st || this._setup !== s) return;
    if (st.state === "done") {
      await this._setupDone(st);
      return;
    }
    s.id = st.id;
    s.method = st.method;
    s.step = "waiting";
    this._render("details");
    this._pollSetup();
  }

  async _setupDone(st) {
    this._toast(this._t("t_setup_done", { name: st.device_name ?? "" }));
    if (this._setup) this._setup.step = "done";
    this._endSetup();
    await this._load(true);
    if (this._devices().some((d) => d.id === st.device_id)) this._select("device", st.device_id);
    else this._select(null);
  }

  _endSetup() {
    const s = this._setup;
    if (!s) return;
    this._setup = null;
    clearTimeout(this._setupTimer);
    const call = (msg) => this._hass?.callWS({ entry_id: this._entryId, ...msg }).catch(() => undefined);
    if (s.id && s.step === "waiting") call({ type: "bleloc/setup/cancel", setup_id: s.id });
    if (s.active) call({ type: "bleloc/setup/scan", active: false });
  }

  // ------------------------------------------------------------ selection

  _select(kind, id, { center = false } = {}) {
    const same = this._selected?.kind === kind && this._selected?.id === id;
    if (!same && this._selected?.kind === "setup") this._endSetup();
    this._selected = kind ? { kind, id } : null;
    if (!same) {
      this._detailTab = "overview";
      this._message = null;
      this._form = {};
      if (kind === "discovered") {
        const d = this._discovered().find((x) => x.id === id);
        this._form = { name: d?.name && d.name !== d.id ? d.name : "" };
      }
      if (kind === "setup") this._startSetup();
    }
    if (kind && this._narrow) this._sidebarOpen = false;
    if (center) this._centerSelected();
    this._render("layout", "sidebar", "map", "details");
  }

  _centerSelected() {
    const s = this._selected;
    let item = null;
    if (s?.kind === "node") item = this._nodes().find((n) => n.id === s.id);
    if (s?.kind === "device") item = this._devices().find((d) => d.id === s.id && d.home);
    if (s?.kind === "tracker") {
      // A tracker has no position of its own; show the node that hears it best.
      const tr = (this._trackers ?? []).find((x) => x.id === s.id && x.present);
      item = tr ? this._nodes().find((n) => n.id === tr.node_id) : null;
    }
    if (!item || item.x == null || !item.floor_id) return;
    if (item.floor_id !== this._floorId) this._setFloor(item.floor_id);
    this._needsFit = false;
    // Keep the marker clear of the details pane on narrow screens.
    requestAnimationFrame(() => this._centerOn(item.x, item.y));
  }

  _setFloor(id) {
    if (id === this._floorId) return;
    this._floorId = id;
    this._needsFit = true;
    this._interacted = false;
    this._save();
    this._render("header", "sidebar", "map");
  }

  _formFromNode(id) {
    const n = this._nodes().find((x) => x.id === id);
    this._form = {
      floor_id: n?.floor_id ?? "",
      x: n?.x != null ? Math.round(n.x * 100) / 100 : "",
      y: n?.y != null ? Math.round(n.y * 100) / 100 : "",
      z: n?.z ?? DEFAULT_Z,
    };
  }

  // ------------------------------------------------------------ events

  _onClick(e) {
    const el = e.target.closest("[data-a]");
    if (!el || el.disabled) return;
    if (el.closest(".item") && this._suppressClick) {
      this._suppressClick = false;
      return;
    }
    this._action(el.dataset.a, el);
  }

  _onChange(e) {
    const el = e.target;
    if (el === this.$floor) {
      this._setFloor(el.value);
      return;
    }
    if (el === this.$server) {
      this._entryId = el.value;
      this._selected = null;
      this._data = null;
      this._unsubscribe();
      this._save();
      this._load();
      return;
    }
    const toggle = el.dataset?.toggle;
    if (toggle === "edit") {
      this._setEdit(el.checked);
    } else if (toggle) {
      this._toggles = { ...this._toggles, [toggle]: el.checked };
      this._save();
      this._render("map");
    }
    if (el.name && el.form) this._form[el.name] = el.value;
  }

  _onInput(e) {
    const el = e.target;
    if (el.hasAttribute?.("data-setup-filter") && this._setup) {
      this._setup.filter = el.value;
      this._updateSetupList();
      return;
    }
    if (el === this.$searchInput) {
      this._search = el.value;
      this._render("sidebar");
      return;
    }
    if (el.name && el.form) this._form[el.name] = el.value;
  }

  _onKeyDown(e) {
    const active = this.shadowRoot.activeElement;
    const typing = active && /^(INPUT|SELECT|TEXTAREA)$/.test(active.tagName);
    if (e.key === "Escape") {
      if (this._placing) this._cancelPlace();
      else if (this._selected) this._select(null);
      else if (this._edit) this._setEdit(false);
      return;
    }
    if (typing) return;
    if ((e.key === "Enter" || e.key === " ") && active) {
      const id = active.getAttribute?.("data-node") ?? active.getAttribute?.("data-device");
      if (id) {
        e.preventDefault();
        this._select(active.hasAttribute("data-node") ? "node" : "device", id);
      }
      return;
    }
    const arrows = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] };
    if (arrows[e.key] && this._edit && this._selected?.kind === "node") {
      const geo = this._geoNode(this._selected.id);
      if (!geo || geo.x == null) return;
      e.preventDefault();
      const step = e.shiftKey ? 1 : SNAP;
      geo.x = round(geo.x + arrows[e.key][0] * step, 0.01);
      geo.y = round(geo.y + arrows[e.key][1] * step, 0.01);
      this._render("map", "details");
      clearTimeout(this._nudgeTimer);
      const id = geo.id;
      this._nudgeTimer = setTimeout(() => this._savePosition(id, geo.floor_id, geo.x, geo.y, geo.z), 400);
    }
  }

  async _action(action, el) {
    const t = (k, p) => this._t(k, p);
    const sel = this._selected;
    switch (action) {
      case "menu":
        this.dispatchEvent(new Event("hass-toggle-menu", { bubbles: true, composed: true }));
        break;
      case "sidebar":
      case "scrim":
        this._sidebarOpen = action === "scrim" ? false : !this._sidebarOpen;
        this._save();
        this._render("layout");
        break;
      case "refresh":
        this._signed.clear();
        await this._load();
        break;
      case "edit":
        this._setEdit(!this._edit);
        break;
      case "side-tab":
        this._sideTab = el.dataset.v;
        this._save();
        this._render("sidebar");
        if (this._sideTab === "trackers") this._refreshTrackers();
        break;
      case "section": {
        const id = el.dataset.v;
        if (this._collapsed.has(id)) this._collapsed.delete(id);
        else this._collapsed.add(id);
        this._save();
        this._render("sidebar");
        break;
      }
      case "select":
        this._select(el.dataset.kind, el.dataset.v, { center: true });
        break;
      case "manual":
        this._select("manual", "manual");
        break;
      case "setup":
        this._select("setup", "setup");
        break;
      case "setup-pick": {
        const c = this._setup?.candidates.find((x) => x.id === el.dataset.v);
        if (!c) break;
        this._setup.pick = c;
        this._setup.step = "form";
        this._message = null;
        this._form = { name: c.name ?? "", kind: c.kind === "private" ? "person" : "item", person: "" };
        this._render("details");
        break;
      }
      case "setup-back":
        if (!this._setup) break;
        this._setup.step = "list";
        this._setup.pick = null;
        this._message = null;
        this._render("details");
        if (!this._setup.active) this._startScan();
        break;
      case "setup-rescan":
        this._startScan();
        break;
      case "setup-phone":
        await this._setupStartFrom(el.closest("form"), "phone");
        break;
      case "setup-node":
        await this._setupStartFrom(el.closest("form"), "pair");
        break;
      case "setup-cancel": {
        const s = this._setup;
        if (!s?.id) break;
        this._hass.callWS({ type: "bleloc/setup/cancel", entry_id: this._entryId, setup_id: s.id }).catch(() => undefined);
        s.id = null;
        s.step = "form";
        this._render("details");
        this._pollSetup();
        break;
      }
      case "web-ui":
        this._openWebUi();
        break;
      case "close-details":
        this._select(null);
        break;
      case "detail-tab":
        this._detailTab = el.dataset.v;
        this._message = null;
        if (this._detailTab === "position" && sel?.kind === "node") this._formFromNode(sel.id);
        this._render("details");
        break;
      case "zoom-selected":
        if (this._selected) this._centerSelected();
        else {
          this._needsFit = true;
          this._interacted = false;
          this._render("map");
        }
        break;
      case "zoom-fit":
        this._needsFit = true;
        this._interacted = false;
        this._render("map");
        break;
      case "zoom-in":
        this._zoomBy(1.25);
        break;
      case "zoom-out":
        this._zoomBy(0.8);
        break;
      case "issues-more":
        this._issuesExpanded = !this._issuesExpanded;
        this._render("issues");
        break;
      case "issues-dismiss":
        this._dismissed = el.dataset.v;
        this._render("issues");
        break;
      case "show-offline":
      case "show-weak": {
        const node = this._nodes().find((n) => (action === "show-weak" ? weakWifi(n) : !n.online));
        this._sideTab = "nodes";
        if (!this._narrow) this._sidebarOpen = true;
        if (node) this._select("node", node.id, { center: true });
        this._render("layout", "sidebar");
        break;
      }
      case "show-trackers": {
        const tr = (this._trackers ?? []).find((x) => x.alert);
        this._sideTab = "trackers";
        if (!this._narrow) this._sidebarOpen = true;
        if (tr) this._select("tracker", tr.id);
        this._render("layout", "sidebar");
        break;
      }
      case "tracker-sound": {
        const result = await this._call({ type: "bleloc/tracker/sound", tracker_id: sel.id });
        if (result) {
          const tr = (this._trackers ?? []).find((x) => x.id === sel.id);
          if (tr) tr.sound_status = "requested";
          this._render("details");
          for (const delay of [1500, 3000, 6000, 12000]) setTimeout(() => this._refreshTrackers(), delay);
        }
        break;
      }
      case "show-new": {
        const d = this._discovered()[0];
        this._sideTab = "nodes";
        if (!this._narrow) this._sidebarOpen = true;
        if (d) this._select("discovered", d.id);
        this._render("layout", "sidebar");
        break;
      }
      case "show-unplaced": {
        const node = this._nodes().find((n) => !n.floor_id);
        this._sideTab = "nodes";
        if (!this._narrow) this._sidebarOpen = true;
        this._setEdit(true);
        if (node) this._select("node", node.id);
        break;
      }
      case "accept-suggestion":
        await this._acceptSuggestion(el.dataset.v);
        break;
      case "show-suggestion": {
        const p = this._suggestion(el.dataset.v);
        if (!p) break;
        this._setFloor(p.floor_id);
        this._needsFit = false;
        if (this._narrow) this._select(null);
        requestAnimationFrame(() => this._centerOn(p.x, p.y));
        break;
      }
      case "show-on-map":
        this._centerSelected();
        if (this._narrow) this._select(null);
        break;
      case "identify":
        await this._call({ type: "bleloc/node/identify", node_id: sel.id }, t("t_identify", { name: this._nodeName(sel.id) }));
        break;
      case "update": {
        const n = this._nodes().find((x) => x.id === sel.id);
        const result = await this._call({ type: "bleloc/node/update", node_id: sel.id });
        if (result) this._toast(t("t_update", { version: result.version ?? n?.firmware_latest ?? "" }));
        break;
      }
      case "update-all": {
        const nodes = this._nodes().filter((n) => n.update_available && n.online);
        let started = 0;
        for (const n of nodes) {
          try {
            await this._hass.callWS({ type: "bleloc/node/update", entry_id: this._entryId, node_id: n.id });
            started++;
          } catch (err) {
            this._toast(t("t_error", { error: `${n.name}: ${err?.message ?? err}` }));
          }
        }
        if (started) this._toast(t("t_update_all", { count: started }));
        break;
      }
      case "place":
        this._startPlace(sel.id);
        break;
      case "cancel-place":
        this._cancelPlace();
        break;
      case "unplace": {
        const name = this._nodeName(sel.id);
        if (await this._savePosition(sel.id, null, null, null, null)) {
          this._toast(t("t_unplaced", { name }));
          this._formFromNode(sel.id);
          this._render("details");
        }
        break;
      }
      case "save-position": {
        const f = Object.fromEntries(new FormData(el));
        const floorId = f.floor_id || null;
        const num = (v) => (v === "" || v == null ? null : Number(String(v).replace(",", ".")));
        let x = num(f.x);
        let y = num(f.y);
        if (floorId && (x == null || y == null)) {
          const b = this._bounds(this._floor(floorId));
          x = x ?? round(b.x + b.w / 2);
          y = y ?? round(b.y + b.h / 2);
        }
        if (await this._savePosition(sel.id, floorId, x, y, num(f.z) ?? DEFAULT_Z)) {
          this._toast(t("t_saved"));
          this._formFromNode(sel.id);
          if (floorId) this._setFloor(floorId);
          this._render("details");
        }
        break;
      }
      case "adopt":
        await this._adopt(el);
        break;
      case "setup-start":
        await this._setupStartFrom(el);
        break;
      default:
        break;
    }
  }

  _nodeName(id) {
    return this._nodes().find((n) => n.id === id)?.name ?? id;
  }

  _openWebUi() {
    const url = this._data?.web_ui;
    if (!url) return;
    if (url.startsWith("/")) {
      history.pushState(null, "", url);
      window.dispatchEvent(new CustomEvent("location-changed", { detail: { replace: false } }));
    } else {
      window.open(url, "_blank", "noopener");
    }
  }

  async _call(msg, success) {
    this._busy = true;
    this._message = null;
    this._render("details");
    try {
      const result = await this._hass.callWS({ entry_id: this._entryId, ...msg });
      if (success) this._toast(success);
      return result ?? {};
    } catch (err) {
      this._message = { error: true, text: err?.message ?? String(err) };
      return null;
    } finally {
      this._busy = false;
      this._render("details");
    }
  }

  async _adopt(form) {
    const t = (k, p) => this._t(k, p);
    const f = Object.fromEntries(new FormData(form));
    const sel = this._selected;
    let host = (f.host ?? "").trim();
    let port;
    if (sel.kind === "discovered") {
      const d = this._discovered().find((x) => x.id === sel.id);
      if (!d) return;
      host = d.address;
      port = d.port;
    }
    if (!host) return;
    const msg = { type: "bleloc/node/adopt", host };
    if (port) msg.port = port;
    if (f.name?.trim()) msg.name = f.name.trim();
    if (f.admin) msg.admin = f.admin;
    const result = await this._call(msg);
    if (!result) return;
    const name = msg.name || (sel.kind === "discovered" ? sel.id : host);
    this._toast(t("t_adopted", { name }));
    const nodeId = result.node_id ?? result.id ?? (sel.kind === "discovered" ? sel.id : null);
    this._form = {};
    await this._load(true);
    setTimeout(() => this._load(true), 4000);
    if (nodeId) this._select("node", nodeId);
    else this._select(null);
  }

  _setEdit(on) {
    if (!this._isAdmin) return;
    this._edit = !!on;
    if (!this._edit) this._placing = null;
    this._render("header", "layout", "sidebar", "issues", "map");
  }

  _startPlace(id) {
    if (!this._floor()) return;
    this._placing = id;
    this._edit = true;
    if (this._narrow) {
      this._sidebarOpen = false;
      this._selectedBeforePlace = this._selected;
      this._selected = null;
    }
    this._render("header", "layout", "sidebar", "issues", "map", "details");
  }

  _cancelPlace() {
    this._placing = null;
    if (this._selectedBeforePlace) this._selected = this._selectedBeforePlace;
    this._selectedBeforePlace = null;
    this._render("layout", "issues", "map", "details");
  }

  async _savePosition(id, floorId, x, y, z) {
    const geo = this._geoNode(id);
    const before = geo ? { floor_id: geo.floor_id, x: geo.x, y: geo.y, z: geo.z } : null;
    if (geo) Object.assign(geo, { floor_id: floorId, x, y, z: z ?? geo.z });
    this._render("map", "sidebar", "issues");
    try {
      await this._hass.callWS({
        type: "bleloc/node/position",
        entry_id: this._entryId,
        node_id: id,
        floor_id: floorId,
        x: floorId ? x : null,
        y: floorId ? y : null,
        z: floorId ? z ?? DEFAULT_Z : null,
      });
      if (!geo) this._scheduleReload();
      return true;
    } catch (err) {
      if (geo && before) Object.assign(geo, before);
      this._toast(this._t("t_error", { error: err?.message ?? String(err) }));
      this._render("map", "sidebar", "issues", "details");
      return false;
    }
  }

  async _acceptSuggestion(id) {
    const p = this._suggestion(id);
    if (!p) return;
    const geo = this._geoNode(id);
    if (this._placing === id) this._cancelPlace();
    const ok = await this._savePosition(id, p.floor_id, p.x, p.y, geo?.z ?? DEFAULT_Z);
    if (!ok) return;
    this._data.placement = (this._data.placement ?? []).filter((x) => x.node_id !== id);
    this._toast(this._t("t_suggestion", { name: this._nodeName(id) }));
    this._setFloor(p.floor_id);
    this._render("map", "sidebar", "issues", "details");
  }

  async _placeAt(id, x, y) {
    const floor = this._floor();
    if (!floor) return;
    const b = this._bounds(floor);
    x = clamp(x, b.x, b.x + b.w);
    y = clamp(y, b.y, b.y + b.h);
    const geo = this._geoNode(id);
    const ok = await this._savePosition(id, floor.id, round(x, 0.01), round(y, 0.01), geo?.z ?? DEFAULT_Z);
    if (ok) this._toast(this._t("t_placed", { name: this._nodeName(id) }));
  }

  _toast(text) {
    this.$toast.textContent = text;
    this.$toast.classList.remove("hidden");
    clearTimeout(this._toastTimer);
    this._toastTimer = setTimeout(() => this.$toast.classList.add("hidden"), 5000);
  }

  // ------------------------------------------------------------ map pointer handling

  _mapDown(e) {
    if (e.button !== undefined && e.button !== 0 && e.pointerType === "mouse") return;
    const path = e.composedPath();
    const nodeEl = path.find((el) => el instanceof Element && el.hasAttribute?.("data-node"));
    const ghost = nodeEl?.hasAttribute("data-ghost") ?? false;
    const deviceEl = path.find((el) => el instanceof Element && el.hasAttribute?.("data-device"));
    this.$map.setPointerCapture(e.pointerId);
    this._pointers.set(e.pointerId, { x: e.clientX, y: e.clientY });
    if (this._pointers.size === 1) {
      this._down = {
        x: e.clientX,
        y: e.clientY,
        tx: this._view.tx,
        ty: this._view.ty,
        node: nodeEl?.getAttribute("data-node") ?? null,
        device: deviceEl?.getAttribute("data-device") ?? null,
        moved: false,
      };
      this._drag = null;
      if (this._down.node && !ghost && this._edit && this._isAdmin && !this._placing) {
        const geo = this._geoNode(this._down.node);
        if (geo) this._drag = { kind: "node", id: geo.id, moved: false, start: { x: geo.x, y: geo.y } };
      }
    } else if (this._pointers.size === 2) {
      const [a, b] = [...this._pointers.values()];
      const rect = this.$map.getBoundingClientRect();
      this._drag = null;
      this._pinch = {
        dist: Math.hypot(a.x - b.x, a.y - b.y),
        k: this._view.k,
        cx: (a.x + b.x) / 2 - rect.left,
        cy: (a.y + b.y) / 2 - rect.top,
        tx: this._view.tx,
        ty: this._view.ty,
      };
    }
  }

  _mapMove(e) {
    if (!this._pointers.has(e.pointerId)) return;
    this._pointers.set(e.pointerId, { x: e.clientX, y: e.clientY });
    if (this._pointers.size === 2 && this._pinch) {
      const [a, b] = [...this._pointers.values()];
      const p = this._pinch;
      const k = clamp((p.k * Math.hypot(a.x - b.x, a.y - b.y)) / p.dist, MIN_K, MAX_K);
      this._view = { k, tx: p.cx - ((p.cx - p.tx) * k) / p.k, ty: p.cy - ((p.cy - p.ty) * k) / p.k };
      if (this._down) this._down.moved = true;
      this._interacted = true;
      this._render("map");
      return;
    }
    const d = this._down;
    if (!d) return;
    const dx = e.clientX - d.x;
    const dy = e.clientY - d.y;
    if (Math.abs(dx) + Math.abs(dy) > 4) d.moved = true;
    if (!d.moved) return;
    if (this._drag?.kind === "node") {
      const geo = this._geoNode(this._drag.id);
      let [x, y] = this._toWorld(e.clientX, e.clientY);
      if (!e.altKey) {
        x = round(x);
        y = round(y);
      }
      const b = this._bounds(this._floor());
      geo.x = round(clamp(x, b.x, b.x + b.w), 0.01);
      geo.y = round(clamp(y, b.y, b.y + b.h), 0.01);
      this._drag.moved = true;
      this._render("map");
      return;
    }
    this._view = { ...this._view, tx: d.tx + dx, ty: d.ty + dy };
    this._interacted = true;
    this._render("map");
  }

  _mapUp(e) {
    if (!this._pointers.has(e.pointerId)) return;
    this._pointers.delete(e.pointerId);
    if (this._pointers.size < 2) this._pinch = null;
    if (this._pointers.size > 0) return;
    const d = this._down;
    const drag = this._drag;
    this._down = null;
    this._drag = null;
    if (!d) return;
    if (drag?.moved) {
      const geo = this._geoNode(drag.id);
      if (geo) {
        this._savePosition(geo.id, geo.floor_id, geo.x, geo.y, geo.z);
        if (this._selected?.kind === "node" && this._selected.id === geo.id) this._render("details");
      }
      return;
    }
    if (d.moved || e.type !== "pointerup") return;
    if (this._placing) {
      const [x, y] = this._toWorld(e.clientX, e.clientY);
      const id = this._placing;
      this._placing = null;
      if (this._selectedBeforePlace) this._selected = this._selectedBeforePlace;
      this._selectedBeforePlace = null;
      this._placeAt(id, e.altKey ? x : round(x), e.altKey ? y : round(y)).then(() => {
        if (this._selected?.id === id && this._detailTab === "position") this._formFromNode(id);
        this._render("layout", "issues", "details");
      });
      return;
    }
    if (d.node) this._select("node", d.node);
    else if (d.device) this._select("device", d.device);
    else if (this._selected && this._selected.kind !== "manual" && this._selected.kind !== "discovered") this._select(null);
  }

  _onWheel(e) {
    e.preventDefault();
    const rect = this.$map.getBoundingClientRect();
    const delta = e.deltaMode === 1 ? e.deltaY * 16 : e.deltaY;
    this._zoomBy(Math.exp(-delta * 0.0015), e.clientX - rect.left, e.clientY - rect.top);
  }

  // Drag a node from the list onto the map (edit mode).
  _listDown(e) {
    const item = e.target.closest('.item[data-drag="1"]');
    if (!item || (e.pointerType === "mouse" && e.button !== 0)) return;
    const id = item.dataset.v;
    const start = { x: e.clientX, y: e.clientY };
    let ghost = null;
    const move = (ev) => {
      if (!ghost) {
        if (Math.hypot(ev.clientX - start.x, ev.clientY - start.y) < 6) return;
        ghost = document.createElementNS("http://www.w3.org/2000/svg", "svg");
        ghost.setAttribute("class", "ghost");
        ghost.setAttribute("viewBox", "0 0 48 48");
        ghost.innerHTML = `<circle class="disc" cx="24" cy="24" r="20" stroke="var(--bl-node-color)"></circle>
          <path d="${I.mdiAccessPoint}" transform="translate(12,12)" fill="var(--primary-text-color)"></path>`;
        this.shadowRoot.appendChild(ghost);
        try {
          item.setPointerCapture(ev.pointerId);
        } catch {
          /* pointer already gone */
        }
      }
      ghost.style.left = `${ev.clientX}px`;
      ghost.style.top = `${ev.clientY}px`;
    };
    const up = (ev) => {
      item.removeEventListener("pointermove", move);
      item.removeEventListener("pointerup", up);
      item.removeEventListener("pointercancel", up);
      if (!ghost) return;
      ghost.remove();
      this._suppressClick = true;
      setTimeout(() => (this._suppressClick = false), 0);
      if (ev.type !== "pointerup") return;
      const rect = this.$map.getBoundingClientRect();
      const side = this._narrow && this._sidebarOpen ? this.$sidebar.getBoundingClientRect() : null;
      const inside = ev.clientX >= rect.left && ev.clientX <= rect.right && ev.clientY >= rect.top && ev.clientY <= rect.bottom;
      const overSidebar = side && ev.clientX <= side.right;
      if (!inside || overSidebar) return;
      const [x, y] = this._toWorld(ev.clientX, ev.clientY);
      this._placeAt(id, ev.altKey ? x : round(x), ev.altKey ? y : round(y));
      this._select("node", id);
    };
    item.addEventListener("pointermove", move);
    item.addEventListener("pointerup", up);
    item.addEventListener("pointercancel", up);
  }
}

if (!customElements.get("bleloc-home")) customElements.define("bleloc-home", BleLocPanel);
