// SPDX-License-Identifier: Apache-2.0
// BLE-Loc node case: Waveshare ESP32-S3-Zero (on-board antenna).
// The board fills the pocket; rails along the long walls carry it, two corner
// stops keep it off the USB wall, lid posts press on the castellated long edges.
// The lid has a 0.6 mm skin over the WS2812 LED. Openings: USB-C only.
// Tuned for FDM, 0.4 mm nozzle (Anycubic Kobra S1 Max), PETG/ASA.
//
// part = "body" | "lid" | "print" | "assembly" | "exploded" | "section" | "collision"
part = "print";

/* ---------- PCB: Waveshare ESP32-S3-Zero ---------- */
pcb_l      = 23.5;
pcb_w      = 18.0;
pcb_t      = 1.0;
pcb_clr    = 0.4;
usb_over   = 1.4;
below      = 1.5;
comp_inset = 1.2;    // parts stay this far from the long edges (castellations)
comp_x_in  = [0.3, 0.3];  // envelope insets from the USB and far edge
flip_board = false;  // parts on top
comp_h     = 3.3;
side_extra = 0;
side_btn   = false;
side_btn_x = 0;

/* ---------- board holding ---------- */
frame      = false;
frame_t    = 0;
frame_up   = 0;
ledge_over = 0;
ledge_w    = 0;
ledge_gap  = 0;
rails_on   = true;
rail_in    = 1.2;
stops      = true;   // corner stops between USB wall and board
domes      = [];
dome_d     = 5;
pilot_d    = 1.7;
pilot_depth= 0;
posts      = [ [0, 8.5, 3, 1.0], [0, -8.5, 3, 1.0] ];

/* ---------- room ---------- */
above      = 7.5;
room_back  = 0;
room_w     = 0;
sma        = false;
sma_d      = 0;
sma_room_d = 0;
sma_room_l = 0;

/* ---------- LED window (WS2812, about 8.5 mm behind the USB edge) ---------- */
led_round  = [ [-3.25, -0.5, 7] ];   // [x, y, d] from the board centre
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
usb_dz     = 1.6;    // receptacle centre above PCB top
usb_y      = 0;

/* ---------- lid details ---------- */
post_gap   = 0.2;    // hold-down posts end this far above the board
led_skin   = 0.6;    // remaining lid skin over LED windows (3 layers at 0.2 mm)

/* ---------- catches: [x, side, width] ---------- */
catches    = [ [0, 1, 10], [0, -1, 10] ];

/* ---------- view ---------- */
section_y  = 0;      // part = "section": cut plane

include <bleloc_case.scad>
