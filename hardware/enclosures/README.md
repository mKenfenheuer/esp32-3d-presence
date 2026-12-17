# Enclosures for BLE-Loc nodes

Printable cases for four node boards. Each case is a body and a lid that snap together without screws: a perimeter lip on the lid carries bumps that catch in blind recesses inside the long body walls. The shell is closed. The only openings are the USB-C cut-out and, on the external-antenna variant, the RP-SMA bore. LED windows are 0.6 mm skins (3 layers at 0.2 mm), not holes.

| File | Board | Outside, closed (L × W × H) | Extra parts |
|---|---|---|---|
| `xiao_sma.scad` | Seeed Studio XIAO ESP32S3, external antenna | 49.0 × 34.0 × 14.9 mm | RP-SMA bulkhead jack with U.FL (I-PEX 1) pigtail |
| `xiao_fpc.scad` | Seeed Studio XIAO ESP32S3, adhesive FPC antenna | 55.6 × 29.4 × 13.4 mm | none |
| `s3zero.scad` | Waveshare ESP32-S3-Zero | 29.7 × 22.8 × 13.2 mm | none |
| `c6.scad` | Waveshare ESP32-C6-LCD-1.47, display removed | 42.9 × 27.1 × 15.4 mm | 4 × M2 × 6 self-tapping screws |

Ready-made STL files are in `stl/` (`<variant>_body.stl`, `<variant>_lid.stl`), already in print orientation.

## Changing a case

Each variant file starts with its parameter blocks and includes `bleloc_case.scad`, which holds the shared geometry. Set `part` at the top of the file:

- `"body"`, `"lid"`: one part for export
- `"print"`: both parts side by side in print orientation
- `"assembly"`, `"exploded"`: closed and exploded view with a board dummy
- `"section"`: cut at `y = section_y`, for checking posts, rails and openings
- `"collision"`: intersection of case and board dummy; it must render empty

`flip_board = true` (used by the C6) puts the board's parts side towards the floor; the USB-C cut-out follows the socket.

All fits use 0.4 mm clearance per side: board pocket (`pcb_clr`), lid lip to body wall (`fit`) and the USB-C cut-out (12.4 × 7.0 mm for plug overmoulds up to 12.0 × 6.6 mm). Bores are nominal + 0.4 mm. If the snap feels too weak on your printer, raise `bump` from 0.6 to 0.7 mm; if the lid is too tight, lower it.

Export from the command line:

```sh
openscad --backend=manifold -D 'part="body"' -o stl/s3zero_body.stl s3zero.scad
openscad --backend=manifold -D 'part="lid"'  -o stl/s3zero_lid.stl  s3zero.scad
```

## Printing

- Tuned for a 0.4 mm nozzle (Anycubic Kobra S1 Max), 0.2 mm layers, PETG or ASA. PLA works indoors but creeps near heat.
- Body with the opening up, lid with its top face on the bed, as the STL files are oriented. No supports.
- At least 4 perimeters, so the 1.6 mm lid lip is solid.
- Print the lid in white or natural so the LED shows through the 0.6 mm skin.
- Plastic does not affect 2.4 GHz noticeably. Keep metal and the mounting surface's wiring away from the antenna end.
- The back is flat for double-sided mounting tape.

## Assembly

**XIAO with RP-SMA** Fit the bulkhead jack through the bore in the end wall, nut and washer inside. Plug the pigtail into the U.FL socket and coil the cable in the free space behind the board. Tilt the board in so its far edge slides under the two corner ledges of the pocket, then press the USB end down. Snap the lid on; four posts keep the board down.

**XIAO with FPC antenna** Stick the antenna into the shallow pocket on the inside of the lid, connector end towards the board. Insert the board as above, plug the antenna into the U.FL socket and snap the lid on. The pocket fits the 37.4 × 17.5 mm and the 40 × 20 mm radiator.

**ESP32-S3-Zero** Drop the board in with the USB-C socket at the cut-out; rails along the walls carry it, two stops keep it off the USB wall. Snap the lid on; two posts press on the castellated edges.

**ESP32-C6-LCD-1.47** The board goes in upside down: the former display side, with the RGB LED in its middle, faces the lid; USB-C, TF slot, module and side buttons face the floor. Set it on the four 5.2 mm domes with the USB-C socket at the cut-out and screw it down through its M2 holes with M2 × 6 self-tapping screws. Every part underneath hangs free, and the lid keeps at least 2 mm above the board for leftover display adhesive or the display connector. The side buttons have room but no openings; reset the node from its web page if needed.

To open a case, push a flat blade into the joint at the middle of a long side.

## Measured and estimated values

Board outlines, M2 holes and connector overhangs come from the Seeed and Waveshare drawings. These values are estimates and worth checking with a test print of the body first:

- LED positions: XIAO (charge and user LED beside USB-C), S3-Zero WS2812 at about 8.5 mm behind the USB edge. The C6 lid has a round 8 mm window over the middle of the board, where its RGB LED sits on the former display side.
- Height of the USB-C receptacle centre from the PCB (`usb_dz` = 1.6 mm), the PCB thickness of the C6 (1.0 mm) and the height of the parts on its underside (3.2 mm, USB-C included).
- Parts near the long edges stay below 3.3 mm (XIAO, S3-Zero). The XIAO's U.FL socket and the low board-to-board connector sit at the far edge, clear of the ledges and posts.
