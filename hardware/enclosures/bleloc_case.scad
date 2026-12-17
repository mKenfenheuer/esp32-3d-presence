// SPDX-License-Identifier: Apache-2.0
// BLE-Loc node cases – shared geometry.
// Included at the END of a variant file (xiao_sma.scad, xiao_fpc.scad,
// s3zero.scad, c6.scad), which sets every parameter used here.
//
// Screwless snap fit: perimeter lip on the lid with bumps, blind catch
// recesses with a 45° floor in the inner face of the long body walls
// (wall stays closed outside, the wall flexes, no arms). Lead-in chamfers
// on rim and lip tip. Hold-down posts in the lid keep the board in its pocket.
// The shell is closed: the only openings are the USB-C cut-out and, on the
// SMA variant, the RP-SMA bore. LED windows are 0.6 mm skins, not holes.
//
// Axes: x along the board, USB-C at -x; y across; z up, body floor at z=0.
// Board features are given relative to the board centre (pcb_cx, 0).
// Tuned for FDM, 0.4 mm nozzle (Anycubic Kobra S1 Max), PETG/ASA.

$fn = 48;
e = 0.01;

/* ---------- derived ---------- */
in_l   = pcb_l + usb_over + 2*pcb_clr + room_back;
in_w   = max(pcb_w + 2*pcb_clr + 2*side_extra, room_w);
out_l  = in_l + 2*wall;
out_w  = in_w + 2*wall;
pcb_bot_z = floor_t + below;
pcb_top_z = pcb_bot_z + pcb_t;
body_h = pcb_top_z + above;
pcb_x0 = -in_l/2 + pcb_clr + usb_over;     // USB edge of the PCB
pcb_cx = pcb_x0 + pcb_l/2;
usb_z  = flip_board ? pcb_bot_z - usb_dz : pcb_top_z + usb_dz;
sma_z  = floor_t + (body_h - floor_t)/2;
lo_l   = in_l - 2*fit;                      // lip outer size
lo_w   = in_w - 2*fit;
lip_r  = max(r_in - fit, 0.3);              // lip outer corner radius

module rrect(l, w, h, r=1.2) {
    linear_extrude(h) offset(r) square([l-2*r, w-2*r], center=true);
}

// lid is built in print orientation (z=0 top face); this maps between
// assembly and print coordinates (it is its own inverse)
module flip() { translate([0,0,body_h+lid_t]) mirror([0,0,1]) children(); }

/* ================= CUTTERS (assembly coordinates) ================= */
module usb_cut() {
    x1 = pcb_x0 + 1.0;
    translate([-out_l/2-1, usb_y, usb_z]) rotate([0,90,0])
        linear_extrude(x1 + out_l/2 + 1)
            offset(usb_cut_r) square([usb_cut_h-2*usb_cut_r, usb_cut_w-2*usb_cut_r], center=true);
}

module sma_bore() {
    translate([in_l/2-1, 0, sma_z]) rotate([0,90,0]) cylinder(d=sma_d, h=wall+2);
}

module sma_nut_room() {   // keeps the lid lip clear of nut and washer
    translate([in_l/2-sma_room_l, 0, sma_z]) rotate([0,90,0]) cylinder(d=sma_room_d, h=sma_room_l+e);
}

/* ================= BODY ================= */
module pocket_frame() {
    fl = pcb_l + 2*pcb_clr;  fw = pcb_w + 2*pcb_clr;
    h  = below + pcb_t + frame_up;
    translate([pcb_cx, 0, floor_t-e]) {
        difference() {
            rrect(fl + 2*frame_t, fw + 2*frame_t, h+e, 0.8);
            translate([0,0,-1]) rrect(fl, fw, h+2, 0.3);
        }
        // ledges over the far corners: tilt the board in under them
        for (m=[0,1]) mirror([0,m,0])
            translate([fl/2 - ledge_over - pcb_clr, fw/2 - ledge_w, below + pcb_t + ledge_gap + e])
                cube([ledge_over + pcb_clr + frame_t/2, ledge_w + frame_t/2, h - below - pcb_t - ledge_gap]);
    }
}

module rails() {   // supports under the long edges, rail_in wide under the board
    y0 = pcb_w/2 - rail_in;
    y1 = pcb_w/2 + pcb_clr + (frame ? frame_t/2 : e);
    for (m=[0,1]) mirror([0,m,0])
        translate([pcb_cx - (pcb_l+2*pcb_clr)/2, y0, floor_t-e])
            cube([pcb_l + 2*pcb_clr, y1 - y0, below+e]);
}

module usb_stops() {   // keep the board from sliding towards the USB wall
    sw = (in_w - usb_cut_w)/2 - 0.3;
    for (sy=[-1,1])
        translate([-in_l/2-e, sy > 0 ? in_w/2 - sw : -in_w/2, floor_t-e])
            cube([pcb_x0 - pcb_clr + in_l/2 + e, sw, below + pcb_t + 1.0]);
}

module domes() {
    for (d = domes) translate([pcb_cx + d[0], d[1], floor_t-e]) cylinder(d=dome_d, h=below+e);
}

module body() {
    difference() {
        union() {
            difference() {
                rrect(out_l, out_w, body_h, r_out);
                translate([0,0,floor_t]) rrect(in_l, in_w, body_h, r_in);
            }
            if (frame) pocket_frame();
            if (rails_on) rails();
            if (stops) usb_stops();
            domes();
        }

        // lead-in chamfer on rim
        translate([0,0,body_h-0.8])
            linear_extrude(0.8+e, scale=[(in_l+1.6)/in_l, (in_w+1.6)/in_w])
                offset(r_in) square([in_l-2*r_in, in_w-2*r_in], center=true);

        usb_cut();
        if (sma) sma_bore();

        // blind pilot holes for M2 self-tapping screws (floor stays closed)
        for (d = domes)
            translate([pcb_cx + d[0], d[1], pcb_bot_z - pilot_depth]) cylinder(d=pilot_d, h=pilot_depth+1);

        // catch recesses in the inner face of the long walls (blind)
        for (c = catches)
            translate([c[0], c[1]*(in_w/2), 0]) {
                zt = body_h - bump_top + recess_play;
                zb = body_h - bump_top - bump_h - bump_ramp - 0.2;
                rotate([90,0,90]) linear_extrude(c[2], center=true)
                    polygon([[c[1]*-e, zb-recess_d], [c[1]*recess_d, zb],
                             [c[1]*recess_d, zt], [c[1]*-e, zt]]);
            }
    }
}

/* ================= LID ================= */
module bump_profile(w) {
    // local: y = outward, z = distance from lid underside
    rotate([90,0,90]) linear_extrude(w, center=true)
        polygon([[-e, bump_top],
                 [bump, bump_top],
                 [bump, bump_top + bump_h],
                 [-e,  bump_top + bump_h + bump_ramp]]);
}

module lid() {
    post_len = above - post_gap;
    difference() {
        union() {
            difference() {
                rrect(out_l, out_w, lid_t, r_out);
                // LED windows: thin skin on the outside, recessed from inside
                for (w = led_round) translate([pcb_cx + w[0], w[1], led_skin]) cylinder(d=w[2], h=lid_t);
                for (w = led_rect)  translate([pcb_cx + w[0] - w[2]/2, w[1] - w[3]/2, led_skin]) cube([w[2], w[3], lid_t]);
                // shallow pocket for an adhesive FPC antenna
                if (len(fpc) > 0)
                    translate([fpc[0] - fpc[2]/2, fpc[1] - fpc[3]/2, lid_t - fpc[4]]) cube([fpc[2], fpc[3], fpc[4]+e]);
            }
            translate([0,0,lid_t]) {
                // perimeter lip with lead-in chamfer at the tip
                difference() {
                    rrect(lo_l, lo_w, lip_h, lip_r);
                    translate([0,0,-e]) rrect(lo_l-2*lip_t, lo_w-2*lip_t, lip_h+2*e, 0.3);
                    // same outline as the lip, so the cut leaves no slivers
                    translate([0,0,lip_h-0.6]) difference() {
                        rrect(lo_l+2, lo_w+2, 1, 0.4);
                        translate([0,0,-e]) linear_extrude(0.6+2*e, scale=[(lo_l-1.2)/lo_l, (lo_w-1.2)/lo_w])
                            offset(lip_r) square([lo_l-2*lip_r, lo_w-2*lip_r], center=true);
                    }
                }
                // bumps on the lip outer face
                for (c = catches)
                    translate([c[0], c[1]*lo_w/2, 0])
                        if (c[1] > 0) bump_profile(c[2]);
                        else mirror([0,1,0]) bump_profile(c[2]);
                // hold-down posts, end post_gap above the board
                for (p = posts)
                    translate([pcb_cx + p[0] - p[2]/2, p[1] - p[3]/2, -e]) cube([p[2], p[3], post_len + e]);
            }
        }
        flip() usb_cut();
        if (sma) flip() sma_nut_room();
    }
}

/* ================= BOARD DUMMY (assembly coordinates) ================= */
module board() {
    // parts side: on top, or under the PCB with flip_board
    zp = function(h) flip_board ? -h : pcb_t;
    translate([pcb_cx, 0, pcb_bot_z]) {
        color("DarkGreen") translate([-pcb_l/2, -pcb_w/2, 0]) cube([pcb_l, pcb_w, pcb_t]);
        // USB-C receptacle, overhanging the edge
        color("Silver") translate([-pcb_l/2 - usb_over, usb_y - 4.47, zp(3.2)]) cube([7.35, 8.94, 3.2]);
        // envelope of the other parts, clear of the edge strips and screw holes
        color("Black") translate([-pcb_l/2 + comp_x_in[0], -pcb_w/2 + comp_inset, zp(comp_h)])
            cube([pcb_l - comp_x_in[0] - comp_x_in[1], pcb_w - 2*comp_inset, comp_h]);
        // side buttons (C6)
        if (side_btn)
            for (sy=[-1,1]) color("Silver")
                translate([-pcb_l/2 + side_btn_x - 1.5, sy > 0 ? pcb_w/2 - 2 : -pcb_w/2 - side_extra, zp(1.6)])
                    cube([3, 2 + side_extra, 1.6]);
    }
}

/* ================= OUTPUT ================= */
module assembled(gap=0) {
    color("DimGray") body();
    color("SteelBlue", 0.9) translate([0,0,gap]) flip() lid();
}
if (part == "body") body();
else if (part == "lid") lid();
else if (part == "print") {
    body();
    translate([0, out_w + 4, 0]) lid();
}
else if (part == "assembly") { assembled(0); board(); }
else if (part == "exploded") {
    assembled(18);
    translate([0,0,8]) board();
}
else if (part == "section")   // cut along y = section_y, viewer looks at +y half removed
    difference() {
        union() { assembled(0); board(); }
        translate([-100, section_y, -1]) cube([200, 100, 100]);
    }
else if (part == "collision")  // must render empty: case and board dummy do not overlap
    intersection() { union() { body(); flip() lid(); } board(); }
