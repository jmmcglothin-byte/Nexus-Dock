// SpectraDock — SignalRGB network add-on.
//
// Makes the SpectraDock app on this PC show up in SignalRGB as a lighting device with four zones:
//   * Edge strip     — 48 LEDs around the dock's neon border
//   * App underglow  — 12 LEDs, one under each app slot
//   * Gauge rings    — 3 LEDs for the CPU, GPU and RAM rings
//   * Glass          — a 24 x 3 grid across the whole dock, which the dock blends into a smooth color field
// Every frame the colors under each LED on your SignalRGB layout are sent to the dock over UDP on
// 127.0.0.1:47555 (this computer only; nothing leaves your PC).
//
// Install: SpectraDock > Settings > SignalRGB > "Install the SpectraDock plugin", or copy this file to
// %USERPROFILE%\Documents\WhirlwindFX\Plugins and restart SignalRGB.

export function Name() { return "SpectraDock"; }
export function Version() { return "1.3.1"; }
export function Type() { return "network"; }
export function Publisher() { return "SpectraDock"; }
// The picture SignalRGB shows for the dock on its device page and in the device list (1024x1024, transparent).
export function ImageUrl() { return "https://raw.githubusercontent.com/jmmcglothin-byte/SpectraDock-Lights/main/SpectraDock.png"; }
export function Size() { return [48, 8]; }
export function DefaultPosition() { return [40, 120]; }
export function DefaultScale() { return 6.0; }
export function SubdeviceController() { return false; }

/* global
controller:readonly
discovery:readonly
service:readonly
device:readonly
udp:readonly
dockLayout:readonly
*/

export function ControllableParameters() {
	return [
		{ property: "dockLayout", group: "", label: "Dock layout", type: "combobox",
			values: ["Horizontal", "Vertical"], default: "Horizontal",
			tooltip: "Match the dock's orientation so effects flow the right way." },
	];
}

const DOCK_IP = "127.0.0.1";
const DOCK_PORT = 47555;
const EDGE = 48;
const UNDERGLOW = 12;
const RINGS = 3;
const GLASS_COLS = 24;
const GLASS_ROWS = 3;

let leds = [];

function log(msg) { try { device.log(msg); } catch (e) { /* never throw from logging */ } }

// Points evenly spaced around a w x h rectangle, clockwise from the top-left corner.
// The dock places its edge LEDs with exactly the same rule.
function perimeter(w, h, n) {
	const iw = w - 1, ih = h - 1, per = 2 * (iw + ih);
	const pts = [];
	for (let i = 0; i < n; i++) {
		const d = (i + 0.5) / n * per;
		let x, y;
		if (d < iw) { x = d; y = 0; }
		else if (d < iw + ih) { x = iw; y = d - iw; }
		else if (d < 2 * iw + ih) { x = iw - (d - iw - ih); y = ih; }
		else { x = 0; y = ih - (d - 2 * iw - ih); }
		pts.push([Math.round(x), Math.round(y)]);
	}
	return pts;
}

function buildLayout() {
	const vertical = (typeof dockLayout !== "undefined" && dockLayout === "Vertical");
	const w = vertical ? 8 : 48;
	const h = vertical ? 48 : 8;
	const names = [];
	const positions = [];

	perimeter(w, h, EDGE).forEach(function (p, i) { names.push("Edge " + (i + 1)); positions.push(p); });

	// Gauges sit at the start of the long axis, then the app slots follow.
	for (let i = 0; i < UNDERGLOW; i++) {
		const along = 12 + i * 3;
		names.push("App " + (i + 1));
		positions.push(vertical ? [4, along] : [along, 4]);
	}
	for (let i = 0; i < RINGS; i++) {
		const along = 2 + i * 3;
		names.push(["CPU ring", "GPU ring", "RAM ring"][i]);
		positions.push(vertical ? [3, along] : [along, 3]);
	}

	// Glass: columns run along the dock, rows across it. Sent column by column so the dock can rebuild the grid.
	// Rows sit at 1, 5 and 6 across the 8-pixel depth so none share a spot with the underglow (4) or rings (3).
	const crossRows = [1, 5, 6];
	for (let c = 0; c < GLASS_COLS; c++) {
		const along = Math.min(46, 1 + Math.round(c * 45 / (GLASS_COLS - 1)));
		for (let r = 0; r < GLASS_ROWS; r++) {
			names.push("Glass " + (c + 1) + "-" + (r + 1));
			positions.push(vertical ? [crossRows[r], along] : [along, crossRows[r]]);
		}
	}

	leds = positions;
	try {
		device.setSize([w, h]);
		device.setControllableLeds(names, positions);
	} catch (e) {
		log("SpectraDock: layout setup failed: " + e);
	}
}

export function Initialize() {
	try { device.setName("SpectraDock"); } catch (e) { /* cosmetic */ }
	try { device.addFeature("udp"); } catch (e) { /* older runtimes expose udp globally */ }
	buildLayout();
	log("SpectraDock: streaming " + leds.length + " LEDs to " + DOCK_IP + ":" + DOCK_PORT);
}

export function ondockLayoutChanged() { buildLayout(); }

export function Render() {
	if (!leds.length) { return; }
	// Version 2: "NXD", 2, edge, underglow, rings, glass columns, glass rows, then r g b for every LED in that order.
	const H = 9;
	const packet = new Array(H + leds.length * 3);
	packet[0] = 78; packet[1] = 88; packet[2] = 68; // "NXD"
	packet[3] = 2;                                   // protocol version
	packet[4] = EDGE; packet[5] = UNDERGLOW; packet[6] = RINGS; packet[7] = GLASS_COLS; packet[8] = GLASS_ROWS;
	for (let i = 0; i < leds.length; i++) {
		const c = device.color(leds[i][0], leds[i][1]) || [0, 0, 0];
		packet[H + i * 3] = c[0];
		packet[H + 1 + i * 3] = c[1];
		packet[H + 2 + i * 3] = c[2];
	}
	try { udp.send(DOCK_IP, DOCK_PORT, packet); } catch (e) { /* dock not running: ignore */ }
}

export function Shutdown() {
	// Tell the dock to go back to its own colors.
	try { udp.send(DOCK_IP, DOCK_PORT, [78, 88, 68, 1, 0]); } catch (e) { /* ignore */ }
}

// ---------------------------------------------------------------------------
// Discovery: there's exactly one dock and it's always on this PC, so we announce it right away.
// ---------------------------------------------------------------------------

function DockController() {
	this.id = "nexus-dock-local";
	this.name = "SpectraDock";
	this.ip = DOCK_IP;
	this.port = DOCK_PORT;
}

export function DiscoveryService() {
	this.IconUrl = "https://raw.githubusercontent.com/jmmcglothin-byte/SpectraDock-Lights/main/SpectraDock.png";
	this.announced = false;

	this.Initialize = function () {
		try { service.log("SpectraDock: discovery started"); } catch (e) { /* ignore */ }
	};

	this.Update = function () {
		if (this.announced) { return; }
		let ctrl;
		try { ctrl = service.getController("nexus-dock-local"); } catch (e) { ctrl = undefined; }
		if (!ctrl) {
			ctrl = new DockController();
			try { service.addController(ctrl); } catch (e) { service.log("SpectraDock: addController failed: " + e); return; }
		}
		try { service.announceController(ctrl); this.announced = true; } catch (e) { service.log("SpectraDock: announce failed: " + e); }
	};

	this.Discovered = function () { /* no network scanning needed */ };
}
