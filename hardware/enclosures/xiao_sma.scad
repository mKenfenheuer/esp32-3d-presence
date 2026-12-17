// SPDX-License-Identifier: Apache-2.0
// BLE-Loc node case: Seeed Studio XIAO ESP32S3 with external antenna
// (U.FL-to-RP-SMA pigtail, RP-SMA bulkhead in the end wall opposite USB-C).
// Screwless snap fit, board in a pocket under two far-corner ledges,
// lid posts hold it down. Openings: USB-C and the RP-SMA bore only.
// Assembly: fit the bulkhead (nut inside), plug the pigtail into the U.FL
// socket, coil the cable behind the board, tilt the board in under the
// far-corner ledges, press it down, snap the lid on.
// Tuned for FDM, 0.4 mm nozzle (Anycubic Kobra S1 Max), PETG/ASA.
//
// part = "body" | "lid" | "print" | "assembly" | "exploded" | "section" | "collision"
part = "print";

/* ---------- PCB: Seeed Studio XIAO ESP32S3 ---------- */
pcb_l      = 21.0;
pcb_w      = 17.8;
pcb_t      = 1.2;
pcb_clr    = 0.4;    // clearance per side in pocket
usb_over   = 1.2;    // USB-C receptacle overhang past the PCB edge
below      = 1.5;    // PCB underside above the floor (rails)
comp_inset = 1.6;    // parts stay this far from the long edges (castellations)
comp_x_in  = [0.3, 0.3];  // envelope insets from the USB and far edge
flip_board = false;  // parts on top
comp_h     = 3.3;    // tallest part on top (USB-C, U.FL plug)
side_extra = 0;
side_btn   = false;
side_btn_x = 0;

/* ---------- board holding ---------- */
frame      = true;   // pocket frame around the board
frame_t    = 1.2;
frame_up   = 1.4;    // frame top above the PCB top
ledge_over = 0.8;    // far-corner ledges reach this far over the PCB
ledge_w    = 2.0;    // ... and this wide from the frame (1.6 on the board)
ledge_gap  = 0.15;   // ledge underside above the PCB top
rails_on   = true;
rail_in    = 1.2;    // rail width under the board
stops      = false;
domes      = [];
dome_d     = 5;
pilot_d    = 1.7;
pilot_depth= 0;
// hold-down posts on the castellated long edges, clear of the corner buttons
// and the U.FL socket: [x, y, length, width] from the board centre
posts      = [ [-5.5,  8.5, 3, 1.2], [-5.5, -8.5, 3, 1.2],
               [ 5.5,  8.5, 3, 1.2], [ 5.5, -8.5, 3, 1.2] ];

/* ---------- room ---------- */
above      = 9.0;    // PCB top to lid underside (nut + washer Ø11 fit)
room_back  = 22.0;   // behind the board for the pigtail and bulkhead
room_w     = 30.0;   // inner width

/* ---------- RP-SMA bulkhead ---------- */
sma        = true;
sma_d      = 6.75;   // 1/4"-36 thread 6.35 + 0.4
sma_room_d = 11.5;   // lip cut-out around nut and washer
sma_room_l = 5.0;

/* ---------- LED window (charge + user LED beside USB-C) ---------- */
led_round  = [];
led_rect   = [ [-7.5, 0, 6, 15] ];   // [x, y, l, w] from the board centre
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
catches    = [ [-11, 1, 10], [11, 1, 10], [-11, -1, 10], [11, -1, 10] ];

/* ---------- view ---------- */
section_y  = 0;      // part = "section": cut plane

include <bleloc_case.scad>
