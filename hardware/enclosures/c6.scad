// SPDX-License-Identifier: Apache-2.0
// BLE-Loc node case: Waveshare ESP32-C6-LCD-1.47 with the display removed.
// The board hangs upside down: the former display side with the RGB LED in
// its middle faces the lid, the parts side (USB-C, TF slot, module, side
// buttons) faces the floor. Four domes carry it at its M2 holes
// (4 x M2 x 6 self-tapping) high enough that every part below hangs free.
// The side buttons have room but no openings (closed shell).
// The lid has a round 0.6 mm skin over the LED. Openings: USB-C only.
// Tuned for FDM, 0.4 mm nozzle (Anycubic Kobra S1 Max), PETG/ASA.
//
// part = "body" | "lid" | "print" | "assembly" | "exploded" | "section" | "collision"
part = "print";

/* ---------- PCB: Waveshare ESP32-C6-LCD-1.47 (no display) ---------- */
pcb_l      = 36.37;
pcb_w      = 20.32;
pcb_t      = 1.0;
pcb_clr    = 0.4;
usb_over   = 1.7;
below      = 5.2;    // dome height: USB-C plug cut-out (7.0, centred 1.6 under the PCB) ends on the floor
comp_inset = 1.2;    // parts stay this far from the long edges
comp_x_in  = [4.9, 4.6];  // envelope stays clear of the screw holes
flip_board = true;   // parts side faces the floor
comp_h     = 3.2;    // parts under the PCB (USB-C is modelled separately)
side_extra = 1.0;    // side buttons stick out this far
side_btn   = true;
side_btn_x = 7.04;   // from the USB edge

/* ---------- board holding: domes under the M2 holes [x, y] from the board centre ---------- */
frame      = false;
frame_t    = 0;
frame_up   = 0;
ledge_over = 0;
ledge_w    = 0;
ledge_gap  = 0;
rails_on   = false;
rail_in    = 0;
stops      = false;
domes      = [ [2.37 - pcb_l/2, -8.16], [2.37 - pcb_l/2, 8.16],
               [pcb_l/2 - 2.0, -6.64], [pcb_l/2 - 2.0, 6.64] ];
dome_d     = 5.0;
pilot_d    = 1.7;    // M2 self-tapping
pilot_depth= 5.8;    // blind, 1.0 mm floor stays below
posts      = [];

/* ---------- room ---------- */
above      = 6.0;    // >= 2 mm above the PCB even under the lid lip (display glue, FPC socket)
room_back  = 0;
room_w     = 0;
sma        = false;
sma_d      = 0;
sma_room_d = 0;
sma_room_l = 0;

/* ---------- LED window: RGB LED in the middle of the former display side ---------- */
led_round  = [ [0, 0, 8] ];   // [x, y, d] from the board centre
led_rect   = [];
fpc        = [];
/* ---------- case ---------- */
wall       = 2.0;
floor_t    = 1.6;
lid_t      = 1.6;
r_out      = 3.0;    // outer corner radius
r_in       = 1.0;    // inner corner radius
fit        = 0.4;    // lid lip <-> body wall clearance per side

/* ---------- snap fit ---------- */
lip_t      = 1.6;    // perimeter lip thickness (4 lines)
lip_h      = 4.0;    // lip depth into body
bump       = 0.6;    // bump protrusion from lip face -> 0.2 interference
bump_top   = 1.6;    // catch face distance below rim
bump_h     = 1.4;    // flat part of bump
bump_ramp  = 0.8;    // lead-in ramp below bump
recess_d   = 0.7;    // recess depth into wall (blind, wall stays closed)
recess_play= 0.3;    // vertical play (overhang sag on recess ceiling)

/* ---------- USB-C cut-out (plug overmould 12.0 x 6.6 + 0.4) ---------- */
usb_cut_w  = 12.4;
usb_cut_h  = 7.0;
usb_cut_r  = 2.0;
usb_dz     = 1.6;    // receptacle centre below the PCB underside (flipped board)
usb_y      = 0;

/* ---------- lid details ---------- */
post_gap   = 0.2;    // hold-down posts end this far above the board
led_skin   = 0.6;    // remaining lid skin over LED windows (3 layers at 0.2 mm)

/* ---------- catches: [x, side, width] ---------- */
catches    = [ [-9.5, 1, 8], [9.5, 1, 8], [-9.5, -1, 8], [9.5, -1, 8] ];

/* ---------- view ---------- */
section_y  = 0;      // part = "section": cut plane

include <bleloc_case.scad>
