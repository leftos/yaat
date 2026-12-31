// WebKit touch-emulation check of the vStrips and vTDLS web apps (YAAT-3633).
//
// Drives headless Playwright WebKit with the 'iPad Pro 11' device profile
// (hasTouch, isMobile) against a running yaat-server with dev auth, and checks
// that a touch tap selects a strip without dragging it, a touch drag past the
// 10 px touch threshold moves it, a held touch opens the strip menu and the
// empty-rack menu, the lift after a hold picks no menu item, the page does not
// scroll or zoom under a drag, a leftwards pan from a strip (its body or its
// annotation box) drags the strip while a pan from empty rack space scrolls the
// racks, a tap in an annotation box focuses it for typing, a cancelled touch
// does not make the next pan drag a strip, a second finger landing mid-drag
// returns the strip, two fingers pan the racks and pinch the zoom (saved in
// localStorage), vTDLS rows and buttons answer taps,
// and (in desktop Chromium) the landing form text is selectable with a mouse.
// Its drag check runs only after the same strip was tapped, so a first-ever
// drag is not covered there; the headless test
// DragStrip_MovesWithoutLeftButtonFlag_StillDragsFromFirstContact covers the
// touch-display Mac case (a drag whose moves carry no left-button flag).
//
// Avalonia.Browser renders to a canvas, so every check is a pointer sequence
// at a coordinate plus a screenshot under .tmp/wk/ (read them to confirm) and,
// where the app logs it, a console line. Playwright's touchscreen only taps,
// so drags and long-presses are hand-dispatched PointerEvents with
// pointerType 'touch' on the element under the point.
//
// Server: yaat-server from source with dev auth, e.g.
//   ASPNETCORE_URLS=http://localhost:5131 ASPNETCORE_ENVIRONMENT=Development \
//   Yaat__Auth__RequireVatsimAuth=false dotnet run --project src/Yaat.Server --no-launch-profile
// with the web bundles published into its wwwroot (dotnet publish tools/Yaat.VStrips.Web -c Release).
//
// Usage:
//   node tools/Yaat.VStrips.Web/test/touch-webkit.mjs [server-url] [--explore]
//   server-url defaults to http://localhost:5131; --explore stops after the
//   first screenshots (for reading coordinates off a new layout).

import { webkit, chromium, devices } from 'playwright';
import { mkdir, readFile } from 'node:fs/promises';
import { inflateSync } from 'node:zlib';
import { fileURLToPath } from 'node:url';
import { dirname, resolve } from 'node:path';

const __dirname = dirname(fileURLToPath(import.meta.url));
const repoRoot = resolve(__dirname, '..', '..', '..');
const outDir = resolve(repoRoot, '.tmp', 'wk');
const args = process.argv.slice(2);
const explore = args.includes('--explore');
const base = (args.find((a) => !a.startsWith('--')) || 'http://localhost:5131').replace(/\/$/, '');
const CID = '9990001';
const INITIALS = 'TC';
const ARTCC = 'ZOA';
// S1-OAK-1 Clearances Intro: OAK tower, departures on the ramp (GuideCapture's default fixture).
const SCENARIO = resolve(repoRoot, 'docs', 'atctrainer-scenario-examples', '01H06NVK7VN8BS7MCDXHKJZ7MQ.json');
const devQuery = `cid=${CID}&name=Touch%20Check&rating=I1&isTrainingStaff=true&artcc=${ARTCC}`;

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const results = [];
function record(name, pass, evidence) {
    results.push({ name, pass, evidence });
    console.log(`${pass ? 'PASS' : 'FAIL'} ${name} :: ${evidence}`);
}

// ---- Minimal SignalR JSON-protocol client (no extra package) ---------------
const RS = '\x1e';
class Hub {
    constructor(ws) {
        this.ws = ws;
        this.pending = new Map();
        this.next = 1;
        this.events = [];
        ws.addEventListener('message', (ev) => this.onMessage(String(ev.data)));
        this.ping = setInterval(() => this.send({ type: 6 }), 10_000);
    }
    static async connect(url, token) {
        const neg = await fetch(`${url}/negotiate?negotiateVersion=1`, {
            method: 'POST',
            headers: { Authorization: `Bearer ${token}` },
        }).then((r) => r.json());
        const wsUrl = `${url.replace(/^http/, 'ws')}?id=${encodeURIComponent(neg.connectionToken)}&access_token=${encodeURIComponent(token)}`;
        const ws = new WebSocket(wsUrl);
        await new Promise((res, rej) => {
            ws.addEventListener('open', res, { once: true });
            ws.addEventListener('error', () => rej(new Error('hub websocket failed')), { once: true });
        });
        const hub = new Hub(ws);
        const handshake = new Promise((res) => (hub.onHandshake = res));
        ws.send(JSON.stringify({ protocol: 'json', version: 1 }) + RS);
        await handshake;
        return hub;
    }
    send(msg) {
        if (this.ws.readyState === 1) this.ws.send(JSON.stringify(msg) + RS);
    }
    onMessage(data) {
        for (const frame of data.split(RS)) {
            if (!frame) continue;
            const msg = JSON.parse(frame);
            if (this.onHandshake && (msg.type === undefined)) {
                this.onHandshake();
                this.onHandshake = null;
                continue;
            }
            if (msg.type === 3) {
                this.settle(msg);
            } else if (msg.type === 1) {
                this.events.push(msg.target);
            }
        }
    }
    settle(msg) {
        const p = this.pending.get(msg.invocationId);
        this.pending.delete(msg.invocationId);
        if (!p) return;
        if (msg.error) {
            p.rej(new Error(msg.error));
        } else {
            p.res(msg.result);
        }
    }
    invoke(target, ...args) {
        const invocationId = String(this.next++);
        return new Promise((res, rej) => {
            this.pending.set(invocationId, { res, rej });
            this.send({ type: 1, invocationId, target, arguments: args });
        });
    }
    close() {
        clearInterval(this.ping);
        this.ws.close();
    }
}

async function devToken() {
    const r = await fetch(`${base}/auth/dev?${devQuery}`, { method: 'POST' });
    if (!r.ok) throw new Error(`/auth/dev answered ${r.status}: is the server in Development with Auth:RequireVatsimAuth=false?`);
    return (await r.json()).accessToken;
}

async function setupRoom() {
    const token = await devToken();
    const hub = await Hub.connect(`${base}/hubs/training`, token);
    const roomId = await hub.invoke('CreateRoom', INITIALS, 'main');
    const json = await readFile(SCENARIO, 'utf8');
    const load = await hub.invoke('LoadScenario', {
        scenarioJson: json,
        soloParkingInitialCallupRatePercent: 100,
        soloArrivalGeneratorRatePercent: 100,
        soloGoAroundProbabilityPercent: 0,
        layoutOverrideIds: [],
        scenarioSidecarJson: null,
    });
    console.log(`room ${roomId}: scenario '${load?.name}' success=${load?.success} aircraft=${load?.aircraftCount}`);
    if (!load?.success) throw new Error('LoadScenario failed: ' + JSON.stringify(load).slice(0, 500));
    return { hub, roomId };
}

// Records every pointer/touch/mouse event the page sees (trusted or not), and
// the page's scroll and zoom, so a check can assert what the browser did.
const PAGE_PROBE = () => {
    window.__evts = [];
    for (const t of ['pointerdown', 'pointermove', 'pointerup', 'pointercancel', 'touchstart', 'touchend', 'mousedown', 'click', 'contextmenu']) {
        window.addEventListener(
            t,
            (e) => {
                const record = { t, pt: e.pointerType ?? '', trusted: e.isTrusted, prevented: e.defaultPrevented };
                window.__evts.push(record);
            },
            true,
        );
    }
};

// Dispatches a PointerEvent of pointerType 'touch' at a viewport point. Each
// finger has its own pointerId; only the first (id 1) is primary.
async function touchPtr(page, type, x, y, pointerId = 1) {
    await page.evaluate(
        ({ type, x, y, pointerId }) => {
            const target = document.elementFromPoint(x, y);
            const down = type === 'pointerdown' || type === 'pointermove';
            target.dispatchEvent(
                new PointerEvent(type, {
                    bubbles: true, cancelable: true, composed: true,
                    pointerId, pointerType: 'touch', isPrimary: pointerId === 1,
                    clientX: x, clientY: y, screenX: x, screenY: y,
                    button: type === 'pointermove' ? -1 : 0, buttons: down ? 1 : 0,
                    width: 20, height: 20, pressure: down ? 0.5 : 0,
                }),
            );
        },
        { type, x, y, pointerId },
    );
}

// Two fingers (pointerIds 1 and 2) down at a0 and b0, then moved to a1 and b1
// in equal steps a frame apart, each step moving finger 1 then finger 2; both
// stay down (liftTwo lifts them).
async function twoFingerSlide(page, a0, b0, a1, b1, steps) {
    await touchPtr(page, 'pointerdown', a0.x, a0.y, 1);
    await touchPtr(page, 'pointerdown', b0.x, b0.y, 2);
    const at = (p0, p1, i) => ({ x: p0.x + ((p1.x - p0.x) * i) / steps, y: p0.y + ((p1.y - p0.y) * i) / steps });
    for (let i = 1; i <= steps; i++) {
        const a = at(a0, a1, i);
        const b = at(b0, b1, i);
        await touchPtr(page, 'pointermove', a.x, a.y, 1);
        await touchPtr(page, 'pointermove', b.x, b.y, 2);
        await sleep(16);
    }
}

async function liftTwo(page, a, b) {
    await touchPtr(page, 'pointerup', b.x, b.y, 2);
    await touchPtr(page, 'pointerup', a.x, a.y, 1);
}

async function touchHold(page, x, y, ms) {
    await touchPtr(page, 'pointerdown', x, y);
    await sleep(ms);
}

async function touchDrag(page, from, to, steps = 12) {
    await touchPtr(page, 'pointerdown', from.x, from.y);
    await touchSlide(page, from, to, steps);
}

// Moves a pressed touch from one point to another in equal steps, a frame apart.
async function touchSlide(page, from, to, steps) {
    for (let i = 1; i <= steps; i++) {
        await touchPtr(page, 'pointermove', from.x + ((to.x - from.x) * i) / steps, from.y + ((to.y - from.y) * i) / steps);
        await sleep(16);
    }
}

// Dispatches pointerdown and pointercancel inside one in-page script and
// returns the gap it measured between them.
async function cancelHold(page, x, y, ms) {
    return page.evaluate(
        ({ x, y, ms }) => new Promise((resolve) => {
            const target = document.elementFromPoint(x, y);
            const send = (type, buttons) =>
                target.dispatchEvent(
                    new PointerEvent(type, {
                        bubbles: true, cancelable: true, composed: true,
                        pointerId: 1, pointerType: 'touch', isPrimary: true,
                        clientX: x, clientY: y, screenX: x, screenY: y,
                        button: 0, buttons, width: 20, height: 20, pressure: buttons ? 0.5 : 0,
                    }),
                );
            const start = performance.now();
            send('pointerdown', 1);
            setTimeout(() => {
                send('pointercancel', 0);
                resolve({ gapMs: performance.now() - start });
            }, ms);
        }),
        { x, y, ms },
    );
}

async function shot(page, name) {
    const p = resolve(outDir, name + '.png');
    await page.screenshot({ path: p });
    return p;
}

async function viewState(page) {
    return page.evaluate(() => ({
        scrollX: window.scrollX, scrollY: window.scrollY,
        scale: window.visualViewport ? window.visualViewport.scale : 1,
        vvTop: window.visualViewport ? window.visualViewport.offsetTop : 0,
    }));
}

async function openApp(browser, path, logs) {
    const ctx = await browser.newContext({ ...devices['iPad Pro 11'] });
    await ctx.request.post(`${base}/auth/dev?${devQuery}`);
    const page = await ctx.newPage();
    await page.addInitScript(PAGE_PROBE);
    page.on('console', (m) => logs.push(`[${m.type()}] ${m.text()}`));
    page.on('pageerror', (e) => logs.push(`[pageerror] ${e.message}`));
    await page.goto(base + path, { waitUntil: 'load', timeout: 90_000 });
    const connected = /INF [^\]]+\] Joined \S+ as /;
    for (let i = 0; i < 180 && !logs.some((l) => connected.test(l)); i++) await sleep(500);
    await sleep(4000);
    return { ctx, page };
}

// Layout points in CSS px for the iPad Pro 11 portrait viewport (834x1194),
// read off the screenshots of the S1-OAK-1 room: the Clearance bay has one
// rack (the left half); strips stack from its bottom.
const RACK_EMPTY = { x: 218, y: 300 };
const BLANK_ITEM = { dx: 55, dy: 66 }; // hold point -> "Add blank strip" in the empty-rack menu
const PRINTER_BUTTON = { x: 803, y: 49 };
const PRINTER_MOVE_TO_BAY = { x: 302, y: 765 };
const PRINTER_CLOSE = { x: 765, y: 482 };
const STATUS_BAR = { x: 600, y: 1184 };
// With SWA5456 moved in and a blank strip added: SWA5456 above, blank strip at the bottom.
const UPPER_STRIP = { x: 50, y: 1078 };
const LOWER_STRIP = { x: 50, y: 1140 };
const UPPER_SLOT = { x: 4, y: 1050, width: 426, height: 58 };
const LOWER_SLOT = { x: 4, y: 1112, width: 426, height: 58 };
const menuRegion = (p) => ({ x: p.x, y: Math.max(0, p.y - 130), width: 190, height: 260 });
// vTDLS: DCL rows and the editor's buttons.
const TDLS_ROW_HAL47 = { x: 25, y: 96 };
const TDLS_ROW_SWA919 = { x: 25, y: 78 };
const TDLS_EDITOR = { x: 0, y: 900, width: 834, height: 250 };
const TDLS_LIST = { x: 0, y: 50, width: 834, height: 325 };
const TDLS_DUMP = { x: 37, y: 1129 };
const TDLS_CANCEL = { x: 731, y: 1129 };
const TDLS_SEND = { x: 796, y: 1129 };
// Ground 1 has three racks, so at 834 px wide the racks overflow sideways and
// can scroll horizontally. The rack 1|2 seam (~437 px) is the scroll marker:
// any horizontal scroll moves it, and a strip drag leaves it alone.
const BAY_GROUND1 = { x: 244, y: 44 };
const RACKS_SEAM = { x: 380, y: 150, width: 120, height: 90 };
const GROUND_EMPTY = { x: 210, y: 300 };
// The flight strip moved into Ground 1 sits in rack 1's bottom slot (x 4-433):
// its left cell is strip body, and its 3x3 annotation grid (x 354-433) is text
// boxes, cell 5 at the grid's centre. Rack 2 starts at x 441. Slot
// regions stop short of the racks' horizontal scrollbar along y 1170.
const GROUND_STRIP = { x: 50, y: 1140 };
const GROUND_STRIP_SLOT = { x: 4, y: 1112, width: 426, height: 58 };
const GROUND_BOX5 = { x: 393, y: 1142 };
const GROUND_GRID = { x: 356, y: 1112, width: 75, height: 56 };
const RACK1_SLOT = { x: 6, y: 1114, width: 420, height: 52 };
const RACK2_SLOT = { x: 446, y: 1114, width: 380, height: 52 };
const RACK1_BODY = { x: 90, y: 1140 }; // the left cell, 90 px in: a 30 px leg stays clear of the autoscroll band
const RACK2_BODY = { x: 520, y: 1140 }; // the left cell once the strip sits in rack 2
const RACK1_BARE = { x: 6, y: 600, width: 420, height: 52 }; // rack space no strip reaches
// Strip pans end in the other rack, clear of the 40 px drag-autoscroll band.
const DROP_RACK1 = { x: 200, y: 900 };
const DROP_RACK2 = { x: 640, y: 900 };

const region = (page, clip) => page.screenshot({ clip });
const same = (a, b) => Buffer.compare(a, b) === 0;

// ---- Screenshot pixels: PNG decode (8-bit RGB/RGBA, non-interlaced) --------
const paeth = (a, b, c) => {
    const p = a + b - c;
    const [pa, pb, pc] = [Math.abs(p - a), Math.abs(p - b), Math.abs(p - c)];
    if ((pa <= pb) && (pa <= pc)) return a;
    return (pb <= pc) ? b : c;
};

// Undoes the PNG filter of scanline y (each raw row leads with its filter byte).
function unfilterRow(raw, out, y, stride, bpp) {
    const src = (y * (stride + 1)) + 1;
    const dst = y * stride;
    const filter = raw[src - 1];
    for (let i = 0; i < stride; i++) {
        const a = (i >= bpp) ? out[dst + i - bpp] : 0;
        const b = (y > 0) ? out[dst + i - stride] : 0;
        const c = ((i >= bpp) && (y > 0)) ? out[dst + i - stride - bpp] : 0;
        const predicted = [0, a, b, (a + b) >> 1, paeth(a, b, c)][filter];
        out[dst + i] = (raw[src + i] + predicted) & 0xff;
    }
}

function decodePng(buf) {
    const idat = [];
    let header = null;
    for (let pos = 8; pos < buf.length; pos += 12 + buf.readUInt32BE(pos)) {
        const type = buf.toString('ascii', pos + 4, pos + 8);
        const body = buf.subarray(pos + 8, pos + 8 + buf.readUInt32BE(pos));
        if (type === 'IHDR') header = { width: body.readUInt32BE(0), height: body.readUInt32BE(4), bpp: (body[9] === 6) ? 4 : 3 };
        if (type === 'IDAT') idat.push(body);
    }
    const raw = inflateSync(Buffer.concat(idat));
    const stride = header.width * header.bpp;
    const data = Buffer.alloc(stride * header.height);
    for (let y = 0; y < header.height; y++) unfilterRow(raw, data, y, stride, header.bpp);
    return { data, bpp: header.bpp };
}

// The most common colour of a screenshot region and the share of its pixels that carry it.
function dominant(png) {
    const { data, bpp } = decodePng(png);
    const counts = new Map();
    for (let i = 0; i < data.length; i += bpp) {
        const key = (data[i] << 16) | (data[i + 1] << 8) | data[i + 2];
        counts.set(key, (counts.get(key) ?? 0) + 1);
    }
    let best = { color: 0, n: 0 };
    for (const [color, n] of counts) {
        if (n > best.n) best = { color, n };
    }
    return { color: best.color, share: best.n / (data.length / bpp) };
}

// True when a region shows bare rack: nearly all of it the colour of rack space no strip reaches.
const isBare = (stats, bare) => (stats.color === bare.color) && (stats.share >= 0.97);
const around = (p) => ({ x: p.x - 30, y: p.y - 15, width: 60, height: 30 });

// Taps the shown Ground 1 bay's own tab: the button takes focus from any text
// box, so no caret blinks in a baseline.
async function blur(page) {
    await page.touchscreen.tap(BAY_GROUND1.x, BAY_GROUND1.y);
    await sleep(600);
}

async function dismiss(page) {
    await page.touchscreen.tap(STATUS_BAR.x, STATUS_BAR.y);
    await sleep(400);
}

async function vstripsChecks(page) {
    const view0 = await viewState(page);

    // 1. Hold on empty rack space opens the empty-rack menu; the lift picks nothing.
    let before = await region(page, menuRegion(RACK_EMPTY));
    await touchHold(page, RACK_EMPTY.x, RACK_EMPTY.y, 650);
    let held = await region(page, menuRegion(RACK_EMPTY));
    const p1 = await shot(page, '10-rack-hold-menu');
    const rackMenuEv = `touch hold 650 ms at (${RACK_EMPTY.x},${RACK_EMPTY.y}); ${p1}`;
    record('vstrips: hold on empty rack opens the empty-rack menu', !same(before, held), rackMenuEv);
    await touchPtr(page, 'pointerup', RACK_EMPTY.x, RACK_EMPTY.y);
    await sleep(500);
    let lifted = await region(page, menuRegion(RACK_EMPTY));
    const p2 = await shot(page, '11-rack-hold-lift');
    const rackLiftEv = `pointerup at the hold point; menu region unchanged; ${p2}`;
    record('vstrips: lifting after the rack menu opens picks no item', same(held, lifted), rackLiftEv);

    // Set up two strips: a blank strip from the menu, SWA5456 from the printer.
    await page.touchscreen.tap(RACK_EMPTY.x + BLANK_ITEM.dx, RACK_EMPTY.y + BLANK_ITEM.dy);
    await sleep(1200);
    await page.touchscreen.tap(PRINTER_BUTTON.x, PRINTER_BUTTON.y);
    await sleep(800);
    await page.touchscreen.tap(PRINTER_MOVE_TO_BAY.x, PRINTER_MOVE_TO_BAY.y);
    await sleep(1200);
    await page.touchscreen.tap(PRINTER_CLOSE.x, PRINTER_CLOSE.y);
    await sleep(800);
    console.log('setup: ' + (await shot(page, '12-two-strips')));

    // 2. Tap selects without dragging: the lower slot keeps its strip.
    const lower0 = await region(page, LOWER_SLOT);
    const upper0 = await region(page, UPPER_SLOT);
    await page.touchscreen.tap(UPPER_STRIP.x, UPPER_STRIP.y);
    await sleep(700);
    const p3 = await shot(page, '13-strip-tap');
    const tapEv = `touchscreen.tap at (${UPPER_STRIP.x},${UPPER_STRIP.y}); lower slot unchanged; ${p3}`;
    record('vstrips: touch tap on a strip does not drag it', same(lower0, await region(page, LOWER_SLOT)), tapEv);
    record(
        'vstrips: touch tap on a strip selects it (upper slot repainted)',
        !same(upper0, await region(page, UPPER_SLOT)),
        `read ${p3} for the selection mark`,
    );

    // 3. A 6 px wobble stays under the 10 px touch threshold: no drag.
    await touchDrag(page, UPPER_STRIP, { x: UPPER_STRIP.x + 6, y: UPPER_STRIP.y }, 3);
    await touchPtr(page, 'pointerup', UPPER_STRIP.x + 6, UPPER_STRIP.y);
    await sleep(700);
    const p4 = await shot(page, '14-strip-wobble');
    const wobbleEv = `down (${UPPER_STRIP.x},${UPPER_STRIP.y}) -> move +6 px -> up; ${p4}`;
    record('vstrips: 6 px touch wobble does not start a drag', same(lower0, await region(page, LOWER_SLOT)), wobbleEv);

    // 4. Hold on a strip opens the strip menu (Offset/Delete); the lift picks nothing.
    before = await region(page, menuRegion(UPPER_STRIP));
    await touchHold(page, UPPER_STRIP.x, UPPER_STRIP.y, 650);
    held = await region(page, menuRegion(UPPER_STRIP));
    const p5 = await shot(page, '15-strip-hold-menu');
    const stripMenuEv = `touch hold 650 ms at (${UPPER_STRIP.x},${UPPER_STRIP.y}); read ${p5} for Offset/Delete`;
    record('vstrips: hold on a strip opens the strip menu', !same(before, held), stripMenuEv);
    await touchPtr(page, 'pointerup', UPPER_STRIP.x, UPPER_STRIP.y);
    await sleep(500);
    lifted = await region(page, menuRegion(UPPER_STRIP));
    const p6 = await shot(page, '16-strip-hold-lift');
    record('vstrips: lifting after the strip menu opens picks no item', same(held, lifted), `pointerup at the hold point; ${p6}`);
    await dismiss(page);

    // 5. A touch drag past the threshold moves the strip below the blank one.
    await touchDrag(page, UPPER_STRIP, { x: LOWER_STRIP.x, y: LOWER_STRIP.y + 30 }, 12);
    const midDrag = await viewState(page);
    await touchPtr(page, 'pointerup', LOWER_STRIP.x, LOWER_STRIP.y + 30);
    await sleep(1200);
    const p7 = await shot(page, '17-strip-dragged');
    const dragEv = `drag (${UPPER_STRIP.x},${UPPER_STRIP.y}) -> (${LOWER_STRIP.x},${LOWER_STRIP.y + 30}) in 12 steps; ${p7}`;
    record('vstrips: touch drag past 10 px moves the strip', !same(lower0, await region(page, LOWER_SLOT)), dragEv);
    const view1 = await viewState(page);
    const css = await page.evaluate(() => ['html', 'body', '#out'].map((s) => {
        const c = getComputedStyle(document.querySelector(s));
        const overscroll = c.getPropertyValue('overscroll-behavior') || c.getPropertyValue('overscroll-behavior-y');
        const userSelect = c.webkitUserSelect || c.userSelect;
        return `${s}: touch-action=${c.touchAction} overscroll=${overscroll} user-select=${userSelect}`;
    }));
    const steady = (JSON.stringify(view0) === JSON.stringify(midDrag)) && (JSON.stringify(view0) === JSON.stringify(view1));
    const steadyEv = `view before/mid/after ${JSON.stringify([view0, midDrag, view1])}; ${css.join('; ')}`;
    record('vstrips: page does not scroll or zoom under the drag', steady && css.every((l) => l.includes('touch-action=none')), steadyEv);
}

// pointercancel mid-hold on the Clearance bay's empty rack, with its positive control.
async function vstripsCancelChecks(page) {
    // pointercancel mid-hold (the system took the touch): no menu opens.
    // The down and the cancel go to the page in one script, so the gap between
    // them is the page's own and not the driver's round trip.
    await dismiss(page);
    let before = await region(page, menuRegion(RACK_EMPTY));
    const cancelled = await cancelHold(page, RACK_EMPTY.x, RACK_EMPTY.y, 250);
    console.log(`pointercancel dispatched ${cancelled.gapMs.toFixed(1)} ms after pointerdown`);
    await sleep(700);
    const opened = !same(before, await region(page, menuRegion(RACK_EMPTY)));
    const p8 = await shot(page, '18-pointercancel-hold');
    const cancelEv = `in-page down+cancel ${cancelled.gapMs.toFixed(1)} ms apart at (${RACK_EMPTY.x},${RACK_EMPTY.y}); ${p8}`;
    record('vstrips: pointercancel mid-hold opens no menu', !opened, `${cancelEv}; menu region ${opened ? 'changed' : 'unchanged'}`);

    // The same hold without a cancel does open the menu: the check above can fail.
    before = await region(page, menuRegion(RACK_EMPTY));
    await touchHold(page, RACK_EMPTY.x, RACK_EMPTY.y, 650);
    await sleep(400);
    const controlOpened = !same(before, await region(page, menuRegion(RACK_EMPTY)));
    const p9 = await shot(page, '19-rack-hold-control');
    record('vstrips: a hold at the same point does open the menu', controlOpened, `touch hold 650 ms at (${RACK_EMPTY.x},${RACK_EMPTY.y}); ${p9}`);
    await touchPtr(page, 'pointerup', RACK_EMPTY.x, RACK_EMPTY.y);
    await sleep(500);
    await dismiss(page);
}

// A touch pan that starts on a strip, its annotation box included, drags the
// strip even where the racks can scroll that way; the racks scroll by panning
// empty rack space. A tap in the annotation box still focuses it for typing,
// and a cancelled touch on a strip leaves nothing behind for the next pan.
async function vstripsScrollChecks(page) {
    const p0 = await groundSetup(page);
    await annotationTapCheck(page);
    // Each pan starts from rack 1, and a mouse drag (untouched by the touch
    // work) brings the strip back after it, so no pan depends on the one before.
    const bodyPan = { from: RACK1_BODY, to: DROP_RACK2, slot: RACK1_SLOT, newSlot: RACK2_SLOT, shot: '47-body-pan' };
    await stripPanCheck(page, 'a strip', bodyPan);
    await mouseReturn(page);
    const boxPan = { from: GROUND_BOX5, to: DROP_RACK2, slot: RACK1_SLOT, newSlot: RACK2_SLOT, shot: '48-box-pan' };
    await stripPanCheck(page, "a strip's annotation box", boxPan);
    await mouseReturn(page);
    await cancelledTouchCheck(page);
    await emptyPanScrollCheck(page, p0);
}

// Ground 1 with one flight strip, the printer's next, in rack 1's bottom slot.
// A flight strip and not a blank one: a blank strip dropped in another rack is
// created there anew and stays where it was, so only a flight strip's drop
// shows the strip leaving its slot for the new one.
async function groundSetup(page) {
    await page.touchscreen.tap(BAY_GROUND1.x, BAY_GROUND1.y);
    await sleep(1200);
    await page.touchscreen.tap(PRINTER_BUTTON.x, PRINTER_BUTTON.y);
    await sleep(800);
    await page.touchscreen.tap(PRINTER_MOVE_TO_BAY.x, PRINTER_MOVE_TO_BAY.y);
    await sleep(1200);
    await page.touchscreen.tap(PRINTER_CLOSE.x, PRINTER_CLOSE.y);
    await sleep(800);
    await blur(page);
    return shot(page, '40-ground1-strip');
}

// A tap in a strip's annotation box focuses it for typing: text typed after the
// tap shows in the box once it is blurred. The strip is selected first, so the
// baseline already carries the selected look.
async function annotationTapCheck(page) {
    await page.touchscreen.tap(GROUND_STRIP.x, GROUND_STRIP.y);
    await sleep(800);
    await blur(page);
    const grid0 = await region(page, GROUND_GRID);
    await page.touchscreen.tap(GROUND_BOX5.x, GROUND_BOX5.y);
    await sleep(600);
    await page.keyboard.type('TB');
    await sleep(400);
    const p1 = await shot(page, '45-annotation-typed');
    await blur(page);
    await sleep(1000);
    const p2 = await shot(page, '46-annotation-blurred');
    const typed = !same(grid0, await region(page, GROUND_GRID));
    const ev = `tap (${GROUND_BOX5.x},${GROUND_BOX5.y}), type "TB", blur; annotation grid ${typed ? 'shows' : 'lacks'} the text; ${p1}; ${p2}`;
    record("vstrips: a tap in a strip's annotation box focuses it for typing", typed, ev);
}

// Pans a strip from pan.from into the other rack, finger down throughout: a
// leftwards leg first (30 px in 3 px steps; Avalonia's scroll gesture refuses a
// rightwards pan at scroll offset 0 but would take this leg at 5 px, ahead of
// the 10 px strip-drag threshold), then on to pan.to. Mid-pan the strip has left
// its slot (bare rack there) and its ghost is under the finger; after the lift
// it sits in the other rack's bottom slot.
async function stripPanCheck(page, what, pan) {
    const bare = dominant(await region(page, RACK1_BARE));
    const bareAt = async (clip) => isBare(dominant(await region(page, clip)), bare);
    const seen = { present: !(await bareAt(pan.slot)) };
    const seam0 = await region(page, RACKS_SEAM);
    const leg = { x: pan.from.x - 30, y: pan.from.y };
    await touchDrag(page, pan.from, leg, 10);
    seen.scrolled = !same(seam0, await region(page, RACKS_SEAM));
    await touchSlide(page, leg, pan.to, 12);
    await sleep(300);
    seen.midShot = await shot(page, `${pan.shot}-mid`);
    seen.lifted = await bareAt(pan.slot);
    seen.ghost = !(await bareAt(around(pan.to)));
    await touchPtr(page, 'pointerup', pan.to.x, pan.to.y);
    await sleep(2000);
    seen.dropShot = await shot(page, `${pan.shot}-dropped`);
    seen.filled = !(await bareAt(pan.newSlot));
    seen.vacated = await bareAt(pan.slot);
    recordStripPan(what, pan, seen);
}

const say = (flag, yes, no) => (flag ? yes : no);

// Records the three checks of one strip pan from what stripPanCheck saw. A
// strip that was not in its slot before the pan fails both strip checks.
function recordStripPan(what, pan, seen) {
    const route = `(${pan.from.x},${pan.from.y}) -30 px in 3 px steps, then to (${pan.to.x},${pan.to.y})`;
    const seamEv = `${route}; seam ${say(seen.scrolled, 'moved', 'still')} after the leg`;
    record(`vstrips: a leftwards pan from ${what} does not scroll the racks`, !seen.scrolled, seamEv);
    const was = say(seen.present, 'held the strip', 'was bare before the pan');
    const ghost = say(seen.ghost, 'a ghost', 'no ghost');
    const midEv = `old slot ${was}, mid-pan ${say(seen.lifted, 'bare rack', 'not bare')}; ${ghost} under the finger; ${seen.midShot}`;
    record(`vstrips: a leftwards pan from ${what} drags the strip`, seen.present && seen.lifted && seen.ghost, midEv);
    const filled = say(seen.filled, 'holds a strip', 'bare');
    const dropEv = `old slot ${was}; after the lift new slot ${filled}, old slot ${say(seen.vacated, 'bare', 'not bare')}; ${seen.dropShot}`;
    record(`vstrips: the strip panned from ${what} drops into the rack under the finger`, seen.present && seen.filled && seen.vacated, dropEv);
}

// Drags the strip from rack 2 back to rack 1's bottom slot with the mouse; a
// no-op when the pan before it left the strip in rack 1.
async function mouseReturn(page) {
    await page.mouse.move(RACK2_BODY.x, RACK2_BODY.y);
    await page.mouse.down();
    await page.mouse.move(DROP_RACK1.x, DROP_RACK1.y, { steps: 12 });
    await page.mouse.up();
    await sleep(2000);
    console.log('strip back in rack 1: ' + (await shot(page, '49-mouse-return')));
}

// A cancelled touch on the strip leaves the next empty-space pan dragging
// nothing. A plain tap first, so the baseline already carries the selected look
// the cancelled press leaves behind.
async function cancelledTouchCheck(page) {
    await page.touchscreen.tap(GROUND_STRIP.x, GROUND_STRIP.y);
    await sleep(1200);
    await blur(page);
    const seam1 = await region(page, RACKS_SEAM);
    const slot1 = await region(page, GROUND_STRIP_SLOT);
    const cancelled = await cancelHold(page, GROUND_STRIP.x, GROUND_STRIP.y, 250);
    await sleep(400);
    const down = { x: GROUND_EMPTY.x, y: GROUND_EMPTY.y + 40 };
    await touchDrag(page, GROUND_EMPTY, down, 6);
    await touchPtr(page, 'pointerup', down.x, down.y);
    await sleep(1200);
    const p3 = await shot(page, '43-cancelled-then-pan');
    const untouched = same(slot1, await region(page, GROUND_STRIP_SLOT)) && same(seam1, await region(page, RACKS_SEAM));
    const cancelEv = `in-page down+cancel ${cancelled.gapMs.toFixed(1)} ms apart, then a 40 px pan from (${GROUND_EMPTY.x},${GROUND_EMPTY.y}); ${p3}`;
    record('vstrips: a cancelled touch does not make the next pan drag the strip', untouched, cancelEv);
}

const ZOOM_KEY = 'yaat.vstrips.zoomPercent';
const savedZoom = (page) => page.evaluate((key) => localStorage.getItem(key), ZOOM_KEY);

// Two-finger checks on Ground 1 with the strip in rack 1: a second finger
// landing mid-drag returns the strip to its slot and drops nothing, a two-finger
// pan scrolls the racks, and a pinch sets and saves the zoom (clamped at 150%).
// The saved zoom is removed afterwards so the next run starts at the default.
async function twoFingerChecks(page) {
    try {
        await secondFingerCancelCheck(page);
        await twoFingerPanCheck(page);
        await scrollThenPinchCheck(page);
        await pinchCheck(page);
    } finally {
        await page.evaluate((key) => localStorage.removeItem(key), ZOOM_KEY);
    }
}

async function secondFingerCancelCheck(page) {
    const bare = dominant(await region(page, RACK1_BARE));
    const bareAt = async (clip) => isBare(dominant(await region(page, clip)), bare);
    const present = !(await bareAt(RACK1_SLOT));
    const leg = { x: RACK1_BODY.x - 30, y: RACK1_BODY.y };
    await touchDrag(page, RACK1_BODY, leg, 10);
    await touchSlide(page, leg, DROP_RACK2, 12);
    await sleep(300);
    const lifted = await bareAt(RACK1_SLOT);
    await touchPtr(page, 'pointerdown', GROUND_EMPTY.x, GROUND_EMPTY.y, 2);
    await sleep(400);
    const p1 = await shot(page, '50-second-finger-cancel');
    const back = !(await bareAt(RACK1_SLOT));
    await liftTwo(page, DROP_RACK2, GROUND_EMPTY);
    await sleep(1500);
    const p2 = await shot(page, '51-second-finger-lifted');
    const stays = !(await bareAt(RACK1_SLOT)) && (await bareAt(RACK2_SLOT));
    const ev = `strip ${say(present, 'in', 'not in')} rack 1, ${say(lifted, 'lifted', 'not lifted')} mid-drag; second finger at (${GROUND_EMPTY.x},${GROUND_EMPTY.y}): slot ${say(back, 'refilled', 'bare')}; after both lift ${say(stays, 'still in rack 1, rack 2 bare', 'moved')}; ${p1}; ${p2}`;
    record('vstrips: a second finger landing mid-drag returns the strip to its slot and drops nothing', present && lifted && back && stays, ev);
}

async function twoFingerPanCheck(page) {
    const seam0 = await region(page, RACKS_SEAM);
    const a0 = { x: GROUND_EMPTY.x + 60, y: GROUND_EMPTY.y };
    const b0 = { x: GROUND_EMPTY.x + 60, y: GROUND_EMPTY.y + 120 };
    const a1 = { x: a0.x - 60, y: a0.y };
    const b1 = { x: b0.x - 60, y: b0.y };
    await twoFingerSlide(page, a0, b0, a1, b1, 10);
    await liftTwo(page, a1, b1);
    await sleep(800);
    const p = await shot(page, '52-two-finger-pan');
    const moved = !same(seam0, await region(page, RACKS_SEAM));
    record('vstrips: a two-finger pan scrolls the racks', moved, `fingers 120 px apart moved 60 px left; seam ${say(moved, 'moved', 'still')}; ${p}`);
}

// A finger that is already scrolling the racks (past the scroll gesture's ~5 px
// start) still forms the gesture with a second finger: spreading the second
// finger pinches the zoom out to its 150% clamp, saved when the fingers lift.
async function scrollThenPinchCheck(page) {
    const seam0 = await region(page, RACKS_SEAM);
    const a0 = { x: GROUND_EMPTY.x + 60, y: GROUND_EMPTY.y };
    // Left 30 px, then right 60 px, finger down throughout: whichever end
    // the racks sit at after the checks before, one of the legs scrolls them.
    const aL = { x: a0.x - 30, y: a0.y };
    const a1 = { x: a0.x + 30, y: a0.y };
    await touchDrag(page, a0, aL, 10);
    const seamL = await region(page, RACKS_SEAM);
    await touchSlide(page, aL, a1, 20);
    const scrolled = !same(seam0, seamL) || !same(seamL, await region(page, RACKS_SEAM));
    const b0 = { x: a0.x, y: a0.y + 150 };
    const b1 = { x: a0.x, y: a0.y + 300 };
    await touchPtr(page, 'pointerdown', b0.x, b0.y, 2);
    await touchSlide2(page, b0, b1, 10);
    const during = await savedZoom(page);
    await liftTwo(page, a1, b1);
    await sleep(800);
    const p = await shot(page, '55-scroll-then-pinch');
    const after = await savedZoom(page);
    const ev = `finger 1 panned 30 px left then 60 px right (racks ${say(scrolled, 'scrolled', 'still')}), finger 2 spread 150 -> 300 px: saved zoom while down ${during ?? '(none)'}, after the lift ${after ?? '(none)'}; ${p}`;
    record('vstrips: a finger already scrolling the racks pinches with a second finger', scrolled && (after === '150') && (during !== '150'), ev);
}

// Moves finger 2 (pointerId 2) in equal steps a frame apart.
async function touchSlide2(page, from, to, steps) {
    for (let i = 1; i <= steps; i++) {
        await touchPtr(page, 'pointermove', from.x + ((to.x - from.x) * i) / steps, from.y + ((to.y - from.y) * i) / steps, 2);
        await sleep(16);
    }
}

async function pinchCheck(page) {
    const before = await savedZoom(page);
    const centre = { x: 400, y: 600 };
    const near = (d) => [{ x: centre.x - d, y: centre.y }, { x: centre.x + d, y: centre.y }];
    const [a0, b0] = near(100);
    const [a1, b1] = near(200);
    await twoFingerSlide(page, a0, b0, a1, b1, 10);
    await liftTwo(page, a1, b1);
    await sleep(800);
    const p1 = await shot(page, '53-pinch-out');
    const out = await savedZoom(page);
    const [c1, d1] = near(Math.round((200 * 80) / 150));
    await twoFingerSlide(page, a1, b1, c1, d1, 10);
    await liftTwo(page, c1, d1);
    await sleep(800);
    const p2 = await shot(page, '54-pinch-in');
    const back = await savedZoom(page);
    const ev = `saved zoom ${before ?? '(none)'} -> pinch 200 px to 400 px: ${out} -> pinch back: ${back}; ${p1}; ${p2}`;
    record('vstrips: a pinch sets the zoom, clamped at 150%, and saves it', (out === '150') && (back === '80'), ev);
}

// A sideways pan from empty rack space scrolls the racks.
async function emptyPanScrollCheck(page, before) {
    const seam2 = await region(page, RACKS_SEAM);
    const left = { x: GROUND_EMPTY.x - 30, y: GROUND_EMPTY.y };
    await touchDrag(page, GROUND_EMPTY, left, 6);
    await touchPtr(page, 'pointerup', left.x, left.y);
    await sleep(1200);
    const p4 = await shot(page, '44-rack-pan-scroll');
    const panScroll = !same(seam2, await region(page, RACKS_SEAM));
    const scrollEv = `pan (${GROUND_EMPTY.x},${GROUND_EMPTY.y}) -> -30 px; before ${before}; after ${p4}`;
    record('vstrips: a sideways pan from empty rack space scrolls the racks', panScroll, scrollEv);
}

async function vtdlsChecks(page) {
    const editor0 = await region(page, TDLS_EDITOR);
    await page.touchscreen.tap(TDLS_ROW_HAL47.x, TDLS_ROW_HAL47.y);
    await sleep(800);
    const p1 = await shot(page, '20-vtdls-row-tap');
    const editor1 = await region(page, TDLS_EDITOR);
    const rowTapEv = `tap (${TDLS_ROW_HAL47.x},${TDLS_ROW_HAL47.y}) HAL47; ${p1}`;
    record('vtdls: tap on a row selects it and opens the editor', !same(editor0, editor1), rowTapEv);
    await page.touchscreen.tap(TDLS_CANCEL.x, TDLS_CANCEL.y);
    await sleep(800);
    const p2 = await shot(page, '21-vtdls-cancel');
    record('vtdls: Cancel answers a tap', !same(editor1, await region(page, TDLS_EDITOR)), `tap (${TDLS_CANCEL.x},${TDLS_CANCEL.y}); ${p2}`);
    await page.touchscreen.tap(TDLS_ROW_SWA919.x, TDLS_ROW_SWA919.y);
    await sleep(800);
    let list0 = await region(page, TDLS_LIST);
    await page.touchscreen.tap(TDLS_DUMP.x, TDLS_DUMP.y);
    await sleep(1200);
    const p3 = await shot(page, '22-vtdls-dump');
    record('vtdls: Dump answers a tap', !same(list0, await region(page, TDLS_LIST)), `row SWA919 then tap (${TDLS_DUMP.x},${TDLS_DUMP.y}); ${p3}`);
    await page.touchscreen.tap(TDLS_ROW_HAL47.x, TDLS_ROW_HAL47.y);
    await sleep(800);
    list0 = await region(page, TDLS_LIST);
    const ed = await region(page, TDLS_EDITOR);
    await page.touchscreen.tap(TDLS_SEND.x, TDLS_SEND.y);
    await sleep(1500);
    const p4 = await shot(page, '23-vtdls-send');
    const sendEv = `row (${TDLS_ROW_HAL47.x},${TDLS_ROW_HAL47.y}) then tap (${TDLS_SEND.x},${TDLS_SEND.y}); ${p4}`;
    const sent = !same(list0, await region(page, TDLS_LIST)) || !same(ed, await region(page, TDLS_EDITOR));
    record('vtdls: Send answers a tap', sent, sendEv);
}

// Desktop Chromium, mouse: the landing form's text is selectable.
async function landingChecks() {
    const browser = await chromium.launch({ headless: true });
    try {
        for (const app of ['vstrips', 'vtdls']) {
            for (const signedIn of [false, true]) {
                const ctx = await browser.newContext({ viewport: { width: 1280, height: 800 } });
                if (signedIn) await ctx.request.post(`${base}/auth/dev?${devQuery}`);
                const page = await ctx.newPage();
                await page.goto(`${base}/${app}/`, { waitUntil: 'load' });
                const p = page.locator('.landing-form p.subtitle');
                await p.waitFor({ timeout: 15_000 });
                const want = (await p.textContent()).trim();
                await p.click({ clickCount: 3 });
                const got = (await page.evaluate(() => String(window.getSelection()))).trim();
                const path = resolve(outDir, `30-landing-${app}-${signedIn ? 'identity' : 'signin'}.png`);
                await page.screenshot({ path });
                const name = `landing (${app}, ${signedIn ? 'identity form' : 'sign-in'})`;
                const selectable = (got.length > 0) && want.includes(got.slice(0, 20));
                record(`${name}: subtitle text selectable with a mouse`, selectable, `triple-click p.subtitle; selection "${got}"; ${path}`);
                await ctx.close();
            }
        }
    } finally {
        await browser.close();
    }
}

async function main() {
    await mkdir(outDir, { recursive: true });
    const { hub, roomId } = await setupRoom();
    const browser = await webkit.launch({ headless: true });
    const logs = [];
    try {
        const { page } = await openApp(browser, `/vstrips/?initials=${INITIALS}&artcc=${ARTCC}&room=${roomId}`, logs);
        console.log('vstrips loaded: ' + (await shot(page, '00-vstrips-loaded')));
        if (explore) {
            await page.touchscreen.tap(400, 300);
            await sleep(500);
            console.log('tap events: ' + JSON.stringify(await page.evaluate(() => window.__evts)));
            const t = await openApp(browser, `/vtdls/?cid=${CID}&initials=${INITIALS}&artcc=${ARTCC}&room=${roomId}`, []);
            console.log('vtdls loaded: ' + (await shot(t.page, '00-vtdls-loaded')));
            return;
        }
        await vstripsChecks(page);
        await vstripsCancelChecks(page);
        await vstripsScrollChecks(page);
        await twoFingerChecks(page);
        const t = await openApp(browser, `/vtdls/?cid=${CID}&initials=${INITIALS}&artcc=${ARTCC}&room=${roomId}`, []);
        console.log('vtdls loaded: ' + (await shot(t.page, '00-vtdls-loaded')));
        await vtdlsChecks(t.page);
        const errs = logs.filter((l) => l.startsWith('[pageerror]'));
        if (errs.length > 0) record('vstrips: no page errors', false, errs.slice(0, 3).join(' | '));
    } finally {
        await browser.close();
        hub.close();
    }
    await landingChecks();
    const failed = results.filter((r) => !r.pass);
    console.log(`\n${results.length - failed.length}/${results.length} passed`);
}

main().then(
    () => process.exit(results.every((r) => r.pass) ? 0 : 1),
    (e) => {
        console.error(e);
        process.exit(1);
    },
);
