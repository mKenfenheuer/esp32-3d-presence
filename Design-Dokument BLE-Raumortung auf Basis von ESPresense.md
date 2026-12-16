# Design-Dokument: BLE-Raumortung mit ESP32-Knoten und Zentralserver

Dec 16, 2026 · @Max

## Ausgangslage und Ziele

Das System ortet Bluetooth-Geräte im Haus Kürten raumgenau und auf Wunsch als Position im Grundriss. Die ESP32-Knoten laufen mit einer eigenen Firmware nach dem Vorbild von ESPresense und senden per UDP an einen Zentralserver. Code aus ESPresense fließt nicht ein. Den Zentralserver mit Ortungsdienst und Weboberfläche entwickle ich selbst in C# und .NET. Er läuft eigenständig, Home Assistant hängt nur optional über eine Integration daran.

Warum nicht einfach ESPresense und ESPresense-companion unverändert einsetzen? Drei Gründe:

- Ich will die Algorithmen für Filterung, Raumzuordnung und Multilateration selbst kontrollieren und gezielt verbessern.
- Die Oberfläche soll zu meinem Standard-Stack passen: ASP.NET Core MVC mit Tailwind CSS, getestet mit Playwright.
- Ich will Funktionen ergänzen, die ESPresense nicht bietet, etwa eigene Gerätetypen, Etagenerkennung über Knotentopologie und eine Historie der Aufenthaltsorte.
- Das Projekt soll unter einer eigenen, freizügigen Lizenz veröffentlicht werden können. Ein Fork der Firmware müsste dagegen unter AGPL-3.0 bleiben.

**Ziele**

- Raumgenaue Erkennung von Personen (Smartphone, Smartwatch) und Gegenständen (BLE-Tags, eigene AirTags und andere Find-My-Tags) in EG, OG und Garten.
- Positionsschätzung im Grundriss mit dem Ziel von etwa 1 m Genauigkeit in Räumen mit ausreichender Knotendichte. Reine RSSI-Multilateration erreicht meist nur 1–3 m. Das System kombiniert sie deshalb mit einer Funkkarte und einem Partikelfilter.
- Eigenständiger Betrieb: Server und Knoten funktionieren ohne Home Assistant, ohne MQTT-Broker und ohne Cloud-Dienst.
- Optionale Anbindung an Home Assistant für Automationen, etwa Licht pro Raum oder Anwesenheit.

**Nicht-Ziele**

- Zentimetergenaue Ortung. Dafür bräuchte das System UWB oder Bluetooth Direction Finding (AoA), keine RSSI-Messung.
- Ortung außerhalb des Grundstücks.
- WLAN-basierte Ortung.

## Anforderungen

Das System muss Position und Raum in unter 1 s aktualisieren und ohne MQTT-Broker auskommen.

| Nr. | Anforderung | Art |
| --- | --- | --- |
| A1 | Knoten erfassen BLE-Advertisements, glätten RSSI und senden gebündelte Messwerte per UDP an den Zentralserver. | funktional |
| A2 | Der Server ordnet jedes verfolgte Gerät genau einem Raum zu, mit Hysterese gegen Flattern. | funktional |
| A3 | Der Server schätzt für jedes Gerät eine x/y/z-Position im Grundriss, Zielgenauigkeit etwa 1 m (Median). | funktional |
| A4 | iPhones und Android-Geräte bleiben trotz zufälliger MAC-Adresse über IRK erkennbar. | funktional |
| A5 | Der Server verteilt Einstellungen und Firmware-Updates an alle Knoten. | funktional |
| A6 | Optional: Home Assistant erhält pro Gerät eine Raum-Entität und einen device\_tracker. | funktional |
| N1 | Ende-zu-Ende-Latenz vom Advertisement bis zur aktualisierten Position unter 1 s (95. Perzentil), Positionsausgabe mit 5–10 Hz. Grenze: Ein Gerät, das nur alle 1–2 s sendet, kann nicht schneller geortet werden. | nicht-funktional |
| N2 | Verlust einzelner UDP-Pakete verfälscht das Ergebnis nicht. | nicht-funktional |
| N3 | Nur authentifizierte Knoten dürfen Messwerte liefern. | nicht-funktional |
| N4 | Standalone-Betrieb im lokalen Netz: ein Docker-Container oder ein einzelnes .NET-Binary, eigene Datenhaltung in SQLite. | nicht-funktional |
| N5 | Jede UI-Funktion ist durch Playwright-Tests abgedeckt. | nicht-funktional |

## Architekturüberblick

Die Knoten erfassen nur, der Zentralserver rechnet. Diese Aufteilung hält die Firmware schlank und legt alle Algorithmen dorthin, wo ich sie in C# testen und ändern kann.

*Diagram: Knoten liefern Roh-RSSI, der Server berechnet die Position (Systemarchitektur · Knoten, Zentralserver, Abnehmer)*

BLE-Geräte senden Advertisements, die Knoten leiten jeden Roh-RSSI per signiertem UDP weiter. Der Ortungsdienst fusioniert die Messungen zu Position, Raum und Etage. Web-UI und Home Assistant erhalten die Ergebnisse per Push.

## Hardware und Platzierung

Jeder Raum erhält einen Knoten vom selben Board-Typ, Standard ist der M5Stack NanoC6 (ESP32-C6). Ein einheitlicher Board-Typ ist Pflicht. Unterschiedliche Antennen liefern bei gleicher Entfernung unterschiedliche RSSI-Werte und machen die Kalibrierung unnötig aufwendig.

| Board | Chip | Einsatz |
| --- | --- | --- |
| M5Stack NanoC6 | ESP32-C6 | Standard für alle Räume, klein, mit Gehäuse, USB-C |
| M5 Atom S3 Lite | ESP32-S3 | Alternative mit mehr RAM (mehr gleichzeitig verfolgte Geräte) |
| PoE-Board (z. B. Olimex ESP32-POE) | klassischer ESP32 | nur für Stellen ohne Steckdose, z. B. Garage oder Garten, über das UniFi-PoE-Netz |

**Platzierungsregeln**

- Für metergenaue Ortung braucht jeder relevante Raum drei bis vier Knoten, verteilt auf die Raumecken bzw. gegenüberliegende Wände, auf 1,0–1,5 m Höhe. Ein Knoten pro Raum reicht nur für die Raumzuordnung. Eine Steckdose in Raummitte ist besser als eine in der Ecke.
- Keine Montage hinter Metall, an Heizkörpern oder direkt neben dem Router.
- Für die Grundriss-Ortung sieht jedes Gerät mindestens drei Knoten. Große Räume oder offene Bereiche erhalten deshalb einen zweiten Knoten.
- Je ein Knoten in EG und OG an übereinanderliegenden Stellen erleichtert die Etagenerkennung.

**Mengengerüst Haus Kürten:** Die genaue Zahl ergibt sich aus dem Grundriss. Als offene Frage gilt: Wie viele Räume und Außenbereiche sollen abgedeckt werden? Bei 30 Knoten für zehn Räume liegen die Hardwarekosten grob bei 200–450 €. Für Gegenstände empfehlen sich BLE-Tags mit festem Sendeintervall von 100 ms und bekannter Sendeleistung. Sie liefern deutlich mehr Messwerte als ein Smartphone, dessen Sendeintervall das Betriebssystem steuert.

## Firmware: Eigenentwicklung nach dem Vorbild von ESPresense

Die Firmware entwickle ich neu und übernehme von ESPresense nur Konzepte, keinen Code. Ideen wie Fingerprinting, IRK-Auflösung oder das Pfadverlustmodell sind nicht urheberrechtlich geschützt. Der Quellcode von [ESPresense](https://github.com/ESPresense/ESPresense) steht dagegen unter AGPL-3.0 und würde jedes abgeleitete Werk an diese Lizenz binden. Technische Basis ist ESP-IDF mit dem NimBLE-Stack in C++ für ESP32-C6, ESP32-S3 und ESP32-C3.

**Clean-Room-Regeln**

- Die Implementierung entsteht aus Primärquellen: Bluetooth Core Specification (Auflösung privater Adressen über die Funktion ah mit AES-128), veröffentlichte Forschung zu Apple Continuity und Find My sowie die Espressif-Dokumentation.
- Während der Entwicklung lese und kopiere ich keinen ESPresense-Quellcode. Als Referenz dienen nur Verhalten und Benutzerdokumentation.
- Standardwerte wie −65 dBm auf 1 m sind Fakten und dürfen als Startwerte dienen.
- Code aus ESPresense-companion (Apache-2.0) ist erlaubt, wenn der Lizenzhinweis mitgeführt wird.

| Modul | Umsetzung |
| --- | --- |
| BLE-Scan | NimBLE, passiver Scan mit maximalem Duty Cycle |
| Geräte-ID und Fingerprinting | eigenes ID-Schema, angelehnt an die Kategorien von ESPresense (`apple:`, `irk:`, `ibeacon:`, `findmy:`) |
| IRK-Auflösung | nach Bluetooth-Spezifikation, IRKs vom Server |
| Find-My-Erkennung | Apple-Herstellerdaten (Company ID 0x004C) auswerten, Schlüsselfragment und Status weiterleiten |
| RSSI-Glättung und Distanz | nicht im Knoten, übernimmt der Server |
| UDP-Transport, Konfiguration, OTA | neu, siehe Protokoll |
| Ersteinrichtung | Captive Portal für WLAN, Serveradresse und Knotenschlüssel |

**Parameter mit ESPresense-Standardwerten (künftig vom Server verwaltet)** ([Quelle](https://espresense.com/configuration/settings/))

| Parameter | Standard | Bedeutung |
| --- | --- | --- |
| `ref_rssi` | −65 dBm | erwarteter RSSI eines 0-dBm-Senders auf 1 m |
| `absorption` | 2,7 | Pfadverlust-Exponent, Bereich 1–5 |
| `rx_offset_rssi` | 0 dB | Korrektur pro Knoten |
| `tx_ref_rssi` | −59 dBm | Referenzwert für den eigenen iBeacon des Knotens |
| `rssi_window_ms` | 15 000 ms | Glättungsfenster; im Fork abgeschaltet, der Server glättet |
| `max_dist` | 16 m | größere Distanzen gelten als Rauschen |
| `forget_ms` | 150 000 ms | inaktive Fingerprints werden verworfen |
| `max_fingerprints` | 45 / 100 / 150 / 200 | ESP32 / C3 / S3 / C6 |

Die Distanz ergibt sich aus dem Pfadverlustmodell:

```latex
d = 10^{\frac{RSSI_{1m} - RSSI}{10 \cdot n}}
```

Dabei ist n der Wert von `absorption`. Firmware, Server, Simulator und Home-Assistant-Integration liegen gemeinsam in einem Repository auf gitlab.ksol.it.

## UDP-Protokoll zwischen Knoten und Server

Knoten und Server sprechen ein eigenes UDP-Protokoll auf Port 47900 (konfigurierbar). Messwerte laufen ohne Bestätigung, denn ein verlorenes Paket ersetzt das nächste nach spätestens 50 ms. Konfiguration und Befehle bestätigt der Empfänger dagegen immer.

**Kodierung:** Protocol Buffers, auf dem Knoten mit nanopb, auf dem Server mit Google.Protobuf. Das Schema liegt versioniert im Repository. Neue Felder bleiben dadurch abwärtskompatibel, und Knoten mit älterer Firmware funktionieren weiter.

**Rahmen jedes Datagramms**

| Feld | Größe | Inhalt |
| --- | --- | --- |
| Magic | 2 Byte | `BP` |
| Version | 1 Byte | Protokollversion, beginnt bei 1 |
| Typ | 1 Byte | Nachrichtentyp, siehe unten |
| Knoten-ID | 6 Byte | Basis-MAC des ESP32 |
| Sequenznummer | 4 Byte | steigt pro Paket, erkennt Verlust und Wiederholung |
| Zeitstempel | 4 Byte | Laufzeit des Knotens in ms |
| Nutzlast | variabel | Protobuf-Nachricht |
| HMAC | 16 Byte | HMAC-SHA256 über alle vorherigen Felder, auf 16 Byte gekürzt |

Ein Datagramm bleibt unter 1200 Byte. So passt es ohne IP-Fragmentierung in jedes Netz.

**Nachrichtentypen**

| Typ | Richtung | Inhalt | Takt | Bestätigung |
| --- | --- | --- | --- | --- |
| `MEASUREMENTS` | Knoten → Server | Liste einzelner Advertisements, je Eintrag: Geräte-ID, Roh-RSSI, TX-Power, Zeitversatz in ms zum Paketzeitstempel; bei Find-My-Geräten zusätzlich BLE-Adresse, Status-Byte und Schlüsselfragment | sofort, spätestens nach 50 ms oder bei vollem Paket | nein |
| `HEARTBEAT` | Knoten → Server | Firmware-Version, Uptime, freier Heap, WLAN-RSSI, verworfene Pakete | alle 10 s | nein |
| `HELLO` | Knoten → Server | Board-Typ, Chip, Firmware, Konfigurations-Hash | beim Start | `CONFIG` als Antwort |
| `CONFIG` | Server → Knoten | vollständiger Einstellungssatz inkl. bekannter IRKs | bei Änderung oder Hash-Abweichung | `ACK` |
| `COMMAND` | Server → Knoten | Neustart, Firmware-Update mit URL und SHA-256, Enrollment starten oder abbrechen | bei Bedarf | `ACK` |
| `ENROLLED` | Knoten → Server | neu erfasster IRK mit Gerätename | bei Bedarf | `ACK` |
| `ACK` | beide | Sequenznummer der bestätigten Nachricht, Ergebniscode | – | – |

Unbestätigte Nachrichten wiederholt der Absender bis zu fünfmal mit steigendem Abstand (250 ms, 500 ms, 1 s, 2 s, 4 s). Fehlen drei Heartbeats hintereinander, markiert der Server den Knoten als offline.

**Serveradresse finden:** Der Knoten sucht den Server per mDNS unter `_bleloc._udp.local`. Alternativ trägt man die Adresse bei der Ersteinrichtung fest ein. Der Server antwortet nur an die Absenderadresse eines gültig signierten Pakets.

## Geräteidentität: Smartphones, Tags und Apple Find My

Jedes Gerät braucht eine stabile Identität, obwohl die meisten ihre BLE-Adresse regelmäßig wechseln. Wie das gelingt, hängt vom Gerätetyp ab.

| Gerätetyp | Adressverhalten | Lösung | Zuverlässigkeit |
| --- | --- | --- | --- |
| BLE-Tag mit fester Adresse oder iBeacon | statisch | Adresse bzw. iBeacon-UUID als ID | hoch |
| iPhone, iPad, Apple Watch | rotierende private Adresse | IRK-Auflösung nach Bluetooth-Spezifikation, IRK per Enrollment am Knoten erfassen | hoch |
| Android-Smartphone | rotierende private Adresse | IRK-Auflösung oder iBeacon aus der Home-Assistant-Companion-App | hoch |
| AirTag und andere Find-My-Tags | öffentlicher Schlüssel wechselt alle 15 min in Besitzernähe, alle 24 h im getrennten Zustand | Schlüsselimport oder Übergabe-Verfolgung, siehe unten | mittel |

**Apple Find My**

AirTags verwenden keinen IRK. Ihre BLE-Adresse enthält 46 Bit eines öffentlichen Schlüssels, den das Tag aus einem beim Koppeln vereinbarten Schlüsselpaar ableitet. In der Nähe des Besitzers wechselt dieser Schlüssel alle 15 Minuten, im getrennten Zustand alle 24 Stunden. [Quelle](https://manuals.plus/m/e2ceae4dd2707568f6580b07dcecc07614fde5c400376bc99cd445f086802785) Ohne zusätzliche Maßnahmen verliert das System ein AirTag deshalb nach spätestens 15 Minuten.

Der Server löst das zweistufig:

1. **Übergabe-Verfolgung (Standard):** Beim Schlüsselwechsel verschwindet eine Find-My-Adresse, und fast gleichzeitig taucht an derselben Position eine neue mit ähnlichem RSSI-Profil auf. Der Partikelfilter kennt beide Positionen und verknüpft die neue Adresse mit dem bekannten Tag. Bei wenigen Tags im Haus funktioniert das zuverlässig, bei mehreren Tags am selben Ort (Schlüsselbund neben Geldbörse) kann es zu Verwechslungen kommen.
2. **Schlüsselimport (optional):** Liegen die Schlüssel eines eigenen Tags vor, berechnet der Server die künftigen Adressen im Voraus und ordnet sie eindeutig zu. Die Schlüssel liegen im Schlüsselbund des gekoppelten Apple-Geräts. Apple erschwert den Export mit jeder macOS-Version, deshalb plane ich diesen Weg nur als Ausbaustufe.

**Erstes Einlernen:** In der Oberfläche wähle ich „Find-My-Tag einlernen“ und lege das Tag direkt an einen Knoten. Der Server übernimmt die Find-My-Adresse mit dem stärksten RSSI und vergibt einen Namen, z. B. „Schlüssel Max“.

**Datenschutz:** Das System verfolgt ausschließlich eingelernte Geräte. Fremde Find-My-Tags, etwa von Besuchern, verwirft der Server nach der Auswertung, ohne sie zu speichern. Optional meldet er ein unbekanntes Tag, das sich über Stunden mit einem eingelernten Gerät bewegt. Das ist ein nützlicher Schutz gegen unerwünschtes Tracking.

**Empfehlung:** Für Gegenstände, die metergenau und lückenlos geortet werden sollen, eignen sich BLE-Tags mit fester Adresse und 100-ms-Intervall besser. AirTags laufen als Best-Effort mit, weil sie zusätzlich die Ortung außerhalb des Hauses über das Find-My-Netz bieten.

## Ortungsdienst in .NET

Der Ortungsdienst fusioniert drei Verfahren in einem Partikelfilter: Multilateration, Funkkarte und Grundriss. Erst diese Kombination macht etwa 1 m Genauigkeit realistisch, denn jedes Verfahren gleicht eine Schwäche der anderen aus.

**Verarbeitungskette pro Messwert**

1. **Empfang:** Ein `BackgroundService` liest die UDP-Pakete, prüft HMAC, Sequenznummer und Zeitfenster und legt gültige Messwerte in einen `System.Threading.Channels.Channel` ab.
2. **RSSI-Filter:** Pro Paar aus Gerät und Knoten glättet ein eindimensionaler Kalman-Filter den RSSI. Die vom Knoten gemeldete Varianz bestimmt das Messrauschen.
3. **Distanz:** Der Dienst rechnet die Distanz mit kalibrierten Werten: `absorption` und `rx_offset` pro Knoten, `ref_rssi` pro Gerät.
4. **Multilateration:** Eine gewichtete nichtlineare Ausgleichsrechnung (Levenberg-Marquardt aus MathNet.Numerics) schätzt x/y/z. Knoten mit hoher Varianz oder großer Distanz erhalten weniger Gewicht.
5. **Funkkarte (Fingerprinting):** Der Dienst vergleicht den aktuellen RSSI-Vektor über alle Knoten mit einer aufgezeichneten Karte im 0,5-m-Raster. Ein gewichteter k-Nächste-Nachbarn-Vergleich (k = 3–5) liefert eine zweite Positionsschätzung.
6. **Partikelfilter:** Pro Gerät verfolgen 500–1000 Partikel die Position. Das Bewegungsmodell erlaubt höchstens 1,5 m/s. Partikel, die durch eine Wand wandern würden, verwirft der Filter. Ein Etagenwechsel ist nur über die Treppenzone möglich. Die Gewichtung kombiniert Multilateration und Funkkarte.
7. **Raum und Etage:** Der Raum mit dem größten Anteil der Partikelmasse gilt als Aufenthaltsort. Ein Wechsel erfolgt erst bei über 60 % Anteil für mindestens 500 ms. Das verhindert Flattern an Türen, ohne die 1-s-Grenze zu reißen.
8. **Ausgabe:** Position, Unsicherheitsradius (95 %), Raum, Etage und Konfidenz gehen an SignalR für die Oberfläche, an die Historie in SQLite und an die Home-Assistant-Schnittstelle.

**Latenzbudget**

Der Partikelfilter rechnet bei jedem eintreffenden Paket, nicht in einem festen Takt. So bleibt die Kette deutlich unter 1 s.

| Schritt | Budget |
| --- | --- |
| Advertisement bis Erfassung im Knoten | abhängig vom Sendeintervall des Geräts: 100 ms bei Tags, beim Smartphone oft 200 ms bis über 1 s |
| Pufferung im Knoten | höchstens 50 ms |
| WLAN-Übertragung | unter 20 ms |
| Prüfung, Filter, Partikelupdate | unter 20 ms pro Gerät |
| Push per SignalR bzw. an Home Assistant | unter 50 ms |
| **Summe ohne Sendeintervall** | **unter 150 ms** |

WLAN und Bluetooth teilen sich beim ESP32 dieselbe 2,4-GHz-Antenne. Während der Knoten sendet, verpasst er Advertisements. Kleine, seltene UDP-Pakete halten diesen Verlust gering. PoE-Knoten mit Ethernet umgehen das Problem vollständig und eignen sich deshalb für Räume mit besonders hohen Anforderungen.

**Erwartete Genauigkeit**

Die Werte sind eine Erwartung aus vergleichbaren RSSI-Systemen, keine Messung. Der Prototyp muss sie bestätigen.

| Szenario | Erwarteter Median-Fehler |
| --- | --- |
| BLE-Tag, 100 ms Intervall, 3–4 Knoten im Raum, Funkkarte vorhanden | etwa 1 m |
| Smartphone, 3–4 Knoten im Raum, Funkkarte vorhanden | 1,5–2 m |
| beliebiges Gerät, ein Knoten pro Raum | nur Raumzuordnung |

Wer echte Submeter-Genauigkeit braucht, kommt an RSSI nicht vorbei, sondern muss das Messverfahren wechseln. Bluetooth Channel Sounding misst die Distanz über Phasen und Laufzeit, setzt aber passende Funkchips in Knoten und Gerät voraus. Die Architektur hält dafür eine zweite Messquelle offen: Das Protokoll kann neben RSSI auch direkt gemessene Distanzen übertragen.

**Technik**

| Baustein | Wahl |
| --- | --- |
| Laufzeit | .NET 10, ein Prozess mit `BackgroundService`s |
| Numerik | MathNet.Numerics |
| Datenhaltung | EF Core mit SQLite: Grundriss, Knoten, Geräte, Kalibrierung, Historie |
| Echtzeit zur UI | SignalR |
| Betrieb | Docker-Container oder Single-File-Binary, Konfiguration über `appsettings.json` und Umgebungsvariablen |

ESPresense-companion steht unter Apache-2.0 und ist ebenfalls in .NET geschrieben. Einzelne Ideen und Codeteile, etwa zur Knotenoptimierung, kann ich daher übernehmen, sofern ich den Lizenzhinweis mitführe. [Quelle](https://github.com/ESPresense/ESPresense-companion)

## Web-UI mit ASP.NET Core MVC und Tailwind CSS

Die Oberfläche läuft im selben Prozess wie der Ortungsdienst und zeigt alle Positionen live im Grundriss. Server-seitiges Rendering übernimmt ASP.NET Core MVC mit Razor Views, das Styling Tailwind CSS. Die Live-Karte ist ein SVG, das ein kleines TypeScript-Modul über SignalR aktualisiert. Ein SPA-Framework ist dafür nicht nötig.

| Bereich | Funktionen |
| --- | --- |
| Live-Karte | Grundriss pro Etage, Geräte als Punkte mit Unsicherheitskreis, Raumbelegung, Etagenumschalter, Aktualisierung mit 5–10 Hz |
| Grundriss-Editor | Bild oder SVG hochladen, Maßstab über eine bekannte Strecke setzen, Räume als Polygone zeichnen, Wände und Treppenzone markieren |
| Knoten | Liste mit Status, Firmware, WLAN-RSSI und Paketverlust; neue Knoten freigeben; Position im Grundriss per Drag-and-drop; Neustart und Update |
| Geräte | Smartphones per IRK, Tags per Adresse, Find-My-Tags per Einlernen; Name, Symbol, Person; Ausschluss fremder Geräte |
| Kalibrierung | geführter Assistent für Knotenkalibrierung und Funkkarte, Anzeige des aktuellen Fehlers pro Raum |
| Historie | Aufenthaltsorte als Zeitleiste und Wiedergabe der Bewegung auf der Karte |
| Diagnose | Roh-RSSI pro Knoten und Gerät als Diagramm, Latenz vom Advertisement bis zur Ausgabe |
| Einstellungen | Benutzer, API-Schlüssel für Home Assistant, Aufbewahrungsdauer der Historie |

**Weitere Festlegungen**

- Anmeldung über ASP.NET Core Identity mit lokalem Benutzer, da Positionsdaten personenbezogen sind.
- Externe Schnittstellen: REST-API für Abfragen und ein WebSocket-Endpunkt für Live-Ereignisse. Beide nutzt auch die Home-Assistant-Integration.
- Mobile Darstellung über Tailwind-Breakpoints, die Live-Karte bleibt auf dem Smartphone bedienbar.
- Dunkles Farbschema über `dark:`-Varianten von Tailwind.

## Home-Assistant-Integration (optional)

Home Assistant bindet den Server über eine eigene Custom Integration an, nicht über MQTT. Der Server bleibt dadurch vollständig eigenständig, und Home Assistant ist nur ein Abnehmer unter mehreren.

**Aufbau**

- Python-Integration unter `custom_components/bleloc`, Installation per HACS als benutzerdefiniertes Repository oder manuell.
- Config Flow: Home Assistant findet den Server per Zeroconf (`_bleloc._tcp.local`), danach gibt der Benutzer nur noch den API-Schlüssel ein.
- Verbindung über den WebSocket-Endpunkt des Servers mit `iot_class: local_push`. Änderungen erreichen Home Assistant ohne Polling in unter 100 ms.
- Bricht die Verbindung ab, verbindet sich die Integration mit steigendem Abstand neu und setzt die Entitäten solange auf „nicht verfügbar“.

**Entitäten**

| Entität | Pro | Inhalt |
| --- | --- | --- |
| `device_tracker.<gerät>` | Gerät | zu Hause bzw. abwesend, für die Zuordnung zu Personen |
| `sensor.<gerät>_raum` | Gerät | aktueller Raum als Home-Assistant-Bereich |
| `sensor.<gerät>_etage` | Gerät | EG, OG oder Garten |
| Attribute am Raumsensor | Gerät | x, y, z in Metern, Unsicherheit, Konfidenz, letzte Aktualisierung |
| `binary_sensor.<raum>_belegt` | Raum | mindestens eine eingelernte Person im Raum |
| `sensor.<raum>_personen` | Raum | Anzahl der Personen im Raum |
| `binary_sensor.<knoten>_online` | Knoten | Verbindungsstatus |

Die Räume im Server tragen die ID des passenden Home-Assistant-Bereichs. So bleibt die Benennung mit dem bestehenden Smart-Home-Setup im Haus Kürten konsistent.

**Abgrenzung:** Automationen, etwa Licht nach Raum, baue ich weiterhin in Home Assistant. Der Server liefert nur Position und Belegung.

## Kalibrierung

Ohne Kalibrierung ist metergenaue Ortung nicht erreichbar. Sie läuft deshalb in vier Stufen, von automatisch bis manuell.

1. **Knoten untereinander (automatisch):** Jeder Knoten sendet einen eigenen iBeacon mit bekanntem Referenzwert von −59 dBm auf 1 m. Die anderen Knoten messen ihn. Aus dem Grundriss kennt der Server die echten Abstände und passt per Ausgleichsrechnung `rx_offset` und `absorption` pro Knoten an. Der Lauf wiederholt sich jede Nacht und erkennt so veränderte Bedingungen, etwa umgestellte Möbel.
2. **Referenzwert pro Gerät (einmalig):** Beim Einlernen liegt das Gerät 30 s lang in 1 m Abstand zu einem Knoten. Der Median der Messwerte wird zum `ref_rssi` des Geräts. Damit gleicht der Server unterschiedliche Sendeleistungen von iPhone, Android-Gerät und Tag aus.
3. **Funkkarte (einmalig pro Raum):** Mit einem Referenz-Tag gehe ich durch jeden Raum und tippe auf dem Smartphone in der Live-Karte meine aktuelle Position an. An jedem Punkt im Abstand von etwa 1 m sammelt der Server 10 s lang die RSSI-Vektoren aller Knoten. Zwischenwerte im 0,5-m-Raster interpoliert er. Pro Raum dauert das etwa 5–10 Minuten.
4. **Validierung:** An fünf bis zehn festen Prüfpunkten mit bekannter Position misst der Server den Fehler. Die Oberfläche zeigt Median und 90. Perzentil pro Raum. Steigt der Fehler über 1,5 m, schlägt sie eine Neuaufnahme der Funkkarte für diesen Raum vor.

## Sicherheit, Datenschutz und Lizenz

UDP kennt keine Verbindung und keine Authentifizierung. Die Sicherheit muss das Protokoll deshalb selbst herstellen.

**Sicherheit**

- **Schlüssel pro Knoten:** Der Server erzeugt beim Freigeben eines Knotens einen eigenen 256-Bit-Schlüssel. Bei der Ersteinrichtung überträgt das Captive Portal des Knotens diesen Schlüssel zusammen mit den WLAN-Daten. Danach signiert der Knoten jedes Paket per HMAC.
- **Schutz vor Wiedereinspielen:** Der Server verwirft Pakete mit bereits gesehener Sequenznummer oder einem Zeitstempel außerhalb eines Fensters von 5 s.
- **Firmware-Updates:** Der Update-Befehl enthält den SHA-256-Hash der Firmware. Der Knoten prüft ihn vor dem Flashen. Optional sichert ESP32 Secure Boot die Kette zusätzlich ab.
- **Netz:** Knoten liegen im IoT-VLAN des UniFi-Netzes. Die Firewall erlaubt nur UDP 47900 zum Server und HTTP für Firmware-Downloads.

**Datenschutz**

- Gespeichert werden nur eingelernte Geräte. Fremde Geräte verarbeitet der Server ausschließlich im Arbeitsspeicher.
- Die Historie bleibt standardmäßig 30 Tage erhalten und ist pro Gerät abschaltbar.
- Positionsdaten anderer Haushaltsmitglieder erfasst das System nur nach deren Zustimmung, also nach dem Einlernen ihres Geräts.

**Lizenz**

| Komponente | Lizenz | Begründung |
| --- | --- | --- |
| Firmware | Apache-2.0 | Eigenentwicklung ohne ESPresense-Code; die Patentklausel schützt Nutzer und Beitragende |
| Zentralserver und Simulator | Apache-2.0 | erlaubt die Übernahme von Teilen aus [ESPresense-companion](https://github.com/ESPresense/ESPresense-companion), das ebenfalls unter Apache-2.0 steht |
| Home-Assistant-Integration | Apache-2.0 | gleiche Lizenz wie Home Assistant Core |
| Übernommene Teile aus ESPresense-companion | Apache-2.0 | Copyright- und Lizenzhinweis in einer NOTICE-Datei mitführen |

MIT wäre ebenfalls möglich, bietet aber keine Patentklausel. Voraussetzung für jede freizügige Lizenz ist, dass kein Code aus der ESPresense-Firmware einfließt. Die Lizenzbewertung ist meine Einschätzung und keine Rechtsberatung.

## Teststrategie

Ein Knoten-Simulator macht das ganze System ohne Hardware testbar, auch in der CI auf gitlab.ksol.it. Der Simulator ist ein .NET-Programm, das virtuelle Geräte durch den Grundriss bewegt. Aus dem Pfadverlustmodell mit Rauschen und Wänden berechnet er RSSI-Werte und sendet sie als signierte UDP-Pakete wie echte Knoten. Weil die wahre Position bekannt ist, lässt sich die Genauigkeit automatisch messen.

| Ebene | Werkzeug | Prüft |
| --- | --- | --- |
| Firmware-Einheiten | Unity-Tests im `test/`-Ordner der Firmware | Paketaufbau, HMAC, Puffer- und Sendelogik |
| Protokoll | gemeinsame Testvektoren für C und C# | Knoten und Server kodieren und dekodieren identisch |
| Server-Einheiten | xUnit | Kalman-Filter, Multilateration, Funkkarte, Partikelfilter, Raumhysterese |
| Genauigkeit und Latenz | xUnit mit Simulator und aufgezeichneten Paketmitschnitten | Median-Fehler, 90. Perzentil und Latenz über feste Szenarien; Build schlägt bei Verschlechterung fehl |
| Integration | Server mit Simulator in Docker | Freigabe neuer Knoten, Konfiguration mit ACK, Paketverlust, Knotenausfall |
| Web-UI | Playwright für .NET gegen Server mit Simulator | siehe unten |
| Home Assistant | pytest-homeassistant-custom-component | Config Flow, Entitäten, Wiederverbindung |
| Feldtest | echte Knoten im Haus, feste Prüfpunkte | reale Genauigkeit und Latenz |

**Playwright-Szenarien für die Web-UI**

Jede Funktion der Oberfläche erhält mindestens einen Playwright-Test, in Desktop- und Smartphone-Viewport.

- [ ] Anmeldung, Abmeldung, falsches Passwort
- [ ] Grundriss hochladen, Maßstab setzen, Raum zeichnen und speichern
- [ ] Neuen simulierten Knoten freigeben und im Grundriss platzieren
- [ ] Gerät per IRK, per Adresse und als Find-My-Tag einlernen
- [ ] Live-Karte: simuliertes Gerät wechselt den Raum, Punkt und Raumanzeige folgen in unter 1 s
- [ ] Knotenausfall im Simulator erscheint als offline in der Knotenliste
- [ ] Kalibrierungsassistent: Messpunkte aufnehmen, Fehleranzeige pro Raum
- [ ] Historie: Zeitleiste und Wiedergabe der Bewegung
- [ ] API-Schlüssel für Home Assistant erzeugen und widerrufen

## Risiken, offene Fragen und Roadmap

Das größte Risiko ist die Physik: RSSI schwankt stark, und 1 m Genauigkeit ist nur mit dichter Knotenabdeckung und sorgfältiger Kalibrierung erreichbar. Der Prototyp muss diese Annahme deshalb früh bestätigen.

| Risiko | Auswirkung | Gegenmaßnahme |
| --- | --- | --- |
| Genauigkeit bleibt bei 1,5–3 m | Ziel verfehlt | Funkkarte, mehr Knoten pro Raum, später Channel Sounding als zweite Messquelle |
| iPhones senden im Hintergrund selten | Latenz über 1 s für Smartphones | Apple Watch oder Tag als Referenzgerät der Person, iBeacon der Companion-App bei Android |
| WLAN und BLE teilen sich die Antenne | verpasste Advertisements | kleine UDP-Pakete, PoE-Knoten in kritischen Räumen |
| Verwechslung von AirTags beim Schlüsselwechsel | falsche Zuordnung | BLE-Tags mit fester Adresse für wichtige Gegenstände, später Schlüsselimport |
| Versehentliche Übernahme von ESPresense-Code | Lizenzkonflikt mit AGPL-3.0, Veröffentlichung unter eigener Lizenz gefährdet | Clean-Room-Regeln, Implementierung nur aus Spezifikationen, Prüfung vor der Veröffentlichung |
| Kalibrierung ist aufwendig | System wird nicht gepflegt | automatische Knotenkalibrierung jede Nacht, Fehleranzeige pro Raum |

**Offene Fragen**

- Welche Räume und Außenbereiche brauchen metergenaue Ortung, und wo genügt die Raumzuordnung?
- Welche Geräte sollen konkret verfolgt werden: Smartphones, Uhren, AirTags, weitere Tags?
- Liegt der Grundriss als maßstäbliche Datei vor (PDF, DWG, Bild)?
- Wo läuft der Server: als Container auf Proxmox oder als Home-Assistant-Add-on?
- Wo wird der Code veröffentlicht: GitHub für Sichtbarkeit und HACS, oder nur gitlab.ksol.it?

**Roadmap**

Die Umsetzung erfolgt in fünf Phasen. Jede Phase endet mit einem messbaren Kriterium, bevor die nächste beginnt.

*Diagram: Fünf Phasen bis zur metergenauen Ortung (Roadmap · 5 Phasen mit Abnahmekriterium)*

Phase 4 ist der eigentliche Zielpunkt. Erst die Funkkarte bringt die Genauigkeit von etwa 2 m auf etwa 1 m.
