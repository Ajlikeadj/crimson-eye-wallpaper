/* Crimson Eye Seal — interactive ASCII wallpaper
   Everything is drawn on one canvas as a grid of monospace glyphs. */

(() => {
  "use strict";

  const TAU = Math.PI * 2;
  const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);
  const lerp = (a, b, t) => a + (b - a) * t;
  const frac = (v) => v - Math.floor(v);
  const smooth = (t) => t * t * (3 - 2 * t);

  const canvas = document.getElementById("ascii");

  /* Wallpaper mode: no HUD, no local input, cursor fed by the native host. */
  const WALLPAPER = document.documentElement.classList.contains("wallpaper");

  // `ctx` is reassigned only while baking the static seal layer, so the drawing
  // routines can stay unaware of which surface they are painting on.
  // In wallpaper mode the canvas is opaque: a transparent surface forces the
  // compositor to alpha-blend the whole window on every frame, which costs far
  // more than the pixels are worth.
  let ctx = canvas.getContext("2d", { alpha: !WALLPAPER });
  const meterFill = document.getElementById("meterFill");
  const meterValue = document.getElementById("meterValue");
  const gazeValue = document.getElementById("gazeValue");
  const toastEl = document.getElementById("toast");
  const hudToggle = document.getElementById("hudToggle");
  const fsToggle = document.getElementById("fsToggle");

  const reducedMotion = window.matchMedia("(prefers-reduced-motion: reduce)").matches;

  /* Wallpaper mode: no HUD, no local input, cursor fed by the native host. */
  let wallMode = WALLPAPER;
  let stepMs = 1000 / 60;

  /* ── Palette ─────────────────────────────────────────── */

  const FAMILY = [
    [232, 216, 212], // 0 bone, gone cold
    [255, 52, 36],   // 1 crimson
    [136, 9, 17],    // 2 blood
    [255, 92, 54],   // 3 ember
    [255, 188, 174], // 4 pale
  ];
  const LEVELS = [0.09, 0.2, 0.32, 0.48, 0.66, 0.85, 1];
  // True black: every dim glyph now blends down to nothing, so the seal has to
  // make its own light.
  const BG = [0, 0, 0];
  const PALETTE = [];
  for (let f = 0; f < FAMILY.length; f++) {
    for (let l = 0; l < LEVELS.length; l++) {
      const k = LEVELS[l];
      PALETTE[f * 7 + l] = `rgb(${Math.round(BG[0] + (FAMILY[f][0] - BG[0]) * k)},${Math.round(
        BG[1] + (FAMILY[f][1] - BG[1]) * k
      )},${Math.round(BG[2] + (FAMILY[f][2] - BG[2]) * k)})`;
    }
  }
  const BUCKETS = Array.from({ length: 40 }, () => []);

  // Pre-blended colours: translucent fillText is dramatically slower than opaque text,
  // so fades are baked into the colour instead of using globalAlpha.
  const dimCache = new Map();
  function dimRgb(family, level, alpha) {
    const key = family * 700 + level * 100 + Math.round(alpha * 100);
    let v = dimCache.get(key);
    if (v !== undefined) return v;
    const c = FAMILY[family];
    const k = LEVELS[level];
    const r = BG[0] + (c[0] - BG[0]) * k;
    const g = BG[1] + (c[1] - BG[1]) * k;
    const b = BG[2] + (c[2] - BG[2]) * k;
    v = `rgb(${Math.round(BG[0] + (r - BG[0]) * alpha)},${Math.round(BG[1] + (g - BG[1]) * alpha)},${Math.round(
      BG[2] + (b - BG[2]) * alpha
    )})`;
    dimCache.set(key, v);
    return v;
  }

  // Debug switches (exposed with ?debug=1)
  // `rotates` is off on purpose. Turning each rune to sit on its arc looks
  // better in a still, but Chrome re-rasterises a glyph at every unique rotation
  // and translation: measured here, a rotated inscription made a re-bake cost
  // ~180 ms instead of ~5 ms and dropped the frame rate to 15 fps.
  const FLAGS = { seal: true, ticks: true, dots: true, eye: true, cell: true, runes: true, rotates: false };

  // Eye geometry, in units of R
  const EYE_W = 0.6;
  const EYE_TOP = 0.34;
  const EYE_BOT = 0.31;
  const EYE_POW = 0.9;

  const MARKS = ["◇", "✦", "◆", "○", "◉", "·", "✧", "●", "+", "◈", "×", "∙"];
  // Elder Futhark, for the rune channel of the outer ward.
  const RUNES = ["\u16a0", "\u16a2", "\u16a6", "\u16a8", "\u16b1", "\u16b3", "\u16b7", "\u16b9",
                 "\u16ba", "\u16be", "\u16c1", "\u16c3", "\u16c7", "\u16c8", "\u16c9", "\u16ca",
                 "\u16cf", "\u16d2", "\u16d6", "\u16d7", "\u16da", "\u16dc", "\u16de", "\u16df"];
  const DUST = ["·", "∙", ".", "`", "'", "·", "·"];
  const MOTES = ["·", "✦", "•", "∙", "`", "*"];
  const SPARK = ["·", "✧", "✦", "·"];

  /* ── State ───────────────────────────────────────────── */

  const state = {
    time: 0,
    zoom: 1,
    zoomTarget: 1,
    charge: 0,
    pulse: 0,
    flash: 0,
    charging: false,
    shake: 0,
    shakeX: 0,
    shakeY: 0,
    open: 1,
    blinkT: -1,
    nextBlink: 3.2,
    pointerX: 0.5,
    pointerY: 0.48,
    gazeX: 0,
    gazeY: 0,
    idle: 1,
    lastMove: -10,
    lastMotion: -10,
    lastCursor: -10,
    nextPulse: 8,
    rotA: 0,
    rotB: 0,
    ripples: [],
    embers: [],
    emberAcc: 0,
    nextSaccade: 2,
    saccadeX: 0,
    saccadeY: 0,
    uiHidden: false,
    lastUi: 0,
    paused: false,
    stare: 0,
    watch: 0,
    whispers: [],
    nextWhisper: 5,
    drips: [],
    dripAcc: 0,
  };

  let W = 0, H = 0, DPR = 1;
  let cols = 0, rows = 0, cellW = 8, cellH = 14, fontSize = 14;
  let R = 300, cx = 0, cy = 0;
  let noiseA = new Float32Array(0);
  let noiseB = new Float32Array(0);
  let noiseC = new Float32Array(0);
  let dust = [];

  /* ── Static seal layer ─────────────────────────────────
     The outer guard, the engraved ticks and the rays are about 1,500 glyphs —
     two thirds of everything drawn. They barely move: at rest the guard drifts
     less than two pixels a second and only rotates, so re-rasterising them 60
     times a second is pure waste. They are baked into their own bitmap and
     blitted, and only re-baked once the rotation has visibly advanced. */
  const sealLayer = document.createElement("canvas");
  const sealCtx = sealLayer.getContext("2d", { alpha: true });
  const sealCache = { ok: false, at: -99, rotA: -99, rotB: -99, zoom: 0, W: 0, H: 0, DPR: 0, t: -99 };

  /* ── Setup ───────────────────────────────────────────── */

  function resize() {
    W = window.innerWidth;
    H = window.innerHeight;
    // A wallpaper never needs a 1.75x backing store: halving the pixels is the
    // cheapest win on battery, and the glyph grid stays identical.
    DPR = Math.min(window.devicePixelRatio || 1, wallMode ? 1 : 1.75);

    const base = Math.min(W, H);
    fontSize = Math.round(clamp(base / 80, 8, 15));
    const font = `400 ${fontSize}px "Cascadia Mono", "Cascadia Code", "JetBrains Mono", Consolas, "Liberation Mono", Menlo, monospace`;
    ctx.font = font;
    const advance = ctx.measureText("M").width || fontSize * 0.6;

    cellW = Math.max(5, advance);
    cellH = Math.max(8, fontSize * 1.06);

    // Keep total cells sane on very large screens.
    const maxCells = 26000;
    if ((W / cellW) * (H / cellH) > maxCells) {
      const scale = Math.sqrt((W / cellW) * (H / cellH) / maxCells);
      cellW *= scale;
      cellH *= scale;
      fontSize *= scale;
    }

    cols = Math.ceil(W / cellW) + 1;
    rows = Math.ceil(H / cellH) + 1;

    canvas.width = Math.round(W * DPR);
    canvas.height = Math.round(H * DPR);
    canvas.style.width = W + "px";
    canvas.style.height = H + "px";
    ctx.setTransform(DPR, 0, 0, DPR, 0, 0);
    ctx.textAlign = "center";
    ctx.textBaseline = "middle";
    ctx.font = `400 ${fontSize}px "Cascadia Mono", "Cascadia Code", "JetBrains Mono", Consolas, "Liberation Mono", Menlo, monospace`;

    const n = cols * rows;
    noiseA = new Float32Array(n);
    noiseB = new Float32Array(n);
    noiseC = new Float32Array(n);
    for (let i = 0; i < n; i++) {
      noiseA[i] = Math.random();
      noiseB[i] = Math.random();
      noiseC[i] = Math.random();
    }

    buildDust();
    sealCache.ok = false;
    sealLayer.width = canvas.width;
    sealLayer.height = canvas.height;
  }

  /* The ambient dust never moves, it only twinkles. Collect the few hundred
     specks once so the frame loop never has to walk the whole grid again. */
  function buildDust() {
    dust = [];
    const rx = W * 0.5, ry = H * 0.487;
    const rb = Math.min(W, H) * 0.43 * (state.zoom || 1);
    for (let j = 0; j < rows; j++) {
      const py = (j + 0.5) * cellH;
      const ev = (py - ry) / rb;
      for (let i = 0; i < cols; i++) {
        const px = (i + 0.5) * cellW;
        const eu = (px - rx) / rb;
        // the eye paints its own texture; keep the two from fighting
        if (Math.abs(eu) < EYE_W + 0.06 && Math.abs(ev) < EYE_TOP + 0.11) continue;
        const idx = j * cols + i;
        const na = noiseA[idx];
        if (na > 0.986) {
          dust.push({
            px,
            py,
            gi: (noiseC[idx] * DUST.length) | 0,
            kind: 0,
            phase: noiseC[idx] * 30,
            fam: noiseC[idx] > 0.8 ? 4 : 2,
          });
        } else if (noiseB[idx] < 0.0016 && Math.hypot(eu, ev) > 0.5) {
          dust.push({
            px,
            py,
            gi: (noiseC[idx] * DUST.length) | 0,
            kind: 1,
            phase: noiseC[idx] * 24,
            fam: na > 0.7 ? 4 : 0,
          });
        }
      }
    }
  }

  function drawDust(t) {
    if (!dust.length) return;
    for (let i = 0; i < dust.length; i++) {
      const d = dust[i];
      const tw = 0.5 + 0.5 * Math.sin(t * (d.kind ? 1.4 : 0.9) + d.phase);
      if (tw <= (d.kind ? 0.45 : 0.35)) continue;
      const gl = d.kind ? 1 + (tw > 0.85 ? 2 : 0) : 1 + (tw > 0.82 ? 1 : 0);
      BUCKETS[d.fam * 7 + gl].push(d.px, d.py, DUST[d.gi]);
    }
  }

  function lineGlyph(dx, dy) {
    const ax = Math.abs(dx), ay = Math.abs(dy);
    if (ax < 0.35 * ay) return "│";
    if (ay < 0.35 * ax) return "─";
    return dx * dy > 0 ? "╲" : "╱";
  }

  /* ── Embers / pulses ─────────────────────────────────── */

  function spawnEmber(burst = false) {
    if (state.embers.length > 190) return;
    const a = Math.random() * TAU;
    const rad = 0.94 + Math.pow(Math.random(), 0.7) * 0.66;
    const ember = {
      x: Math.cos(a) * rad,
      y: Math.sin(a) * rad * 0.94 + (burst ? 0 : 0.35),
      vx: (Math.random() - 0.5) * 0.05,
      vy: -0.045 - Math.random() * 0.07,
      life: 0,
      max: 2.2 + Math.random() * 3.4,
      glyph: MOTES[(Math.random() * MOTES.length) | 0],
      sway: Math.random() * TAU,
      size: Math.random(),
    };
    state.embers.push(ember);
  }

  function ripple(strength = 1) {
    state.ripples.push({ r: 0.32, w: 0.035 + 0.02 * strength, speed: 0.5 + 0.5 * strength, life: 1, power: strength });
    if (state.ripples.length > 5) state.ripples.shift();
  }

  /* ── Dread ───────────────────────────────────────────── */

  // Words that surface in the dark and dissolve before you can be sure you read them.
  const WHISPERS = [
    "DON'T BLINK", "IT SEES YOU", "LOOK AWAY", "YOU ARE SEEN", "STILL HERE",
    "I NEVER LEFT", "TURN AROUND", "IT IS PATIENT", "NOT ALONE", "BEHIND YOU",
  ];

  function spawnWhisper() {
    // Anywhere but over the seal: it has to come from the room around it.
    const right = Math.random() < 0.5;
    state.whispers.push({
      text: WHISPERS[(Math.random() * WHISPERS.length) | 0],
      x: right ? 0.66 + Math.random() * 0.16 : 0.04 + Math.random() * 0.14,
      y: 0.14 + Math.random() * 0.72,
      age: 0,
      dur: 5.5 + Math.random() * 5.5,
      seed: Math.random() * 10,
      drift: (Math.random() - 0.5) * 0.006,
    });
  }

  // Something runs off the lower rim of the seal and does not stop.
  function spawnDrip() {
    if (state.drips.length >= 10) return;
    const x = (Math.random() - 0.5) * 1.3;
    const rim = Math.sqrt(Math.max(0.05, 1 - x * x)) * 0.96;
    state.drips.push({
      x,
      y0: rim,
      y: rim,
      speed: 0.14 + Math.random() * 0.3,
      life: 0,
      max: 2.6 + Math.random() * 3,
    });
  }

  function triggerPulse(strength = 1, silent = false) {
    state.pulse = Math.max(state.pulse, clamp(strength, 0, 1.4));
    state.flash = Math.max(state.flash, 0.5 * strength);
    state.shake = Math.max(state.shake, 2.5 * strength);
    ripple(strength);
    const burst = Math.round(14 + 28 * strength);
    for (let i = 0; i < burst; i++) spawnEmber(true);
    for (let i = 0; i < 2; i++) spawnDrip();
    if (!silent && strength > 0.6) {
      const lines = ["THE SEAL ANSWERS", "IT SEES YOU", "DON'T BLINK"];
      showToast(lines[(Math.random() * lines.length) | 0]);
    }
  }

  function startBlink() {
    if (state.blinkT >= 0) return;
    state.blinkT = 0;
    state.nextBlink = 3.4 + Math.random() * 5.2;
  }

  /* ── Interaction ─────────────────────────────────────── */

  function setPointer(e) {
    state.pointerX = e.clientX / W;
    state.pointerY = e.clientY / H;
    state.lastMove = state.time;
    state.lastMotion = state.time;
  }

  window.addEventListener("pointermove", (e) => {
    setPointer(e);
  }, { passive: true });

  function beginCharge() {
    state.charging = true;
    state.idle = 0;
    state.lastMove = state.time;
  }

  function endCharge() {
    if (!state.charging) return;
    state.charging = false;
    const strength = 0.25 + state.charge * 0.95;
    if (state.charge > 0.12 || state.pulse > 0.3) {
      triggerPulse(strength);
      state.nextBlink = Math.min(state.nextBlink, 0.55);
      state.shake = 1.6 + state.charge * 4;
    }
    state.charge = Math.min(state.charge, 0.85);
  }

  window.addEventListener("pointerdown", (e) => {
    if (e.target instanceof Element && e.target.closest("button")) return;
    setPointer(e);
    beginCharge();
  }, { passive: true });

  let lastTouchTap = -1;
  window.addEventListener("pointerup", (e) => {
    if (e.pointerType === "touch") {
      const now = performance.now();
      if (now - lastTouchTap < 340) {
        startBlink();
        lastTouchTap = -1;
      } else {
        lastTouchTap = now;
      }
    }
    if (!state.charging) return;
    endCharge();
  }, { passive: true });

  window.addEventListener("pointercancel", () => {
    state.charging = false;
  }, { passive: true });

  /* ── Native wallpaper host bridge ────────────────────── */

  const host = window.chrome && window.chrome.webview ? window.chrome.webview : null;

  function pointerFromHost(x, y) {
    const nx = clamp(x / W, 0, 1);
    const ny = clamp(y / H, 0, 1);
    state.lastCursor = state.time;
    // The host repeats the cursor position about every 700 ms even when it has
    // not moved, so a parked pointer must not read as activity.
    if (Math.abs(nx - state.pointerX) * W + Math.abs(ny - state.pointerY) * H > 3) {
      state.lastMotion = state.time;
    }
    state.pointerX = nx;
    state.pointerY = ny;
    state.lastMove = state.time;
  }

  if (host) {
    host.addEventListener("message", (ev) => {
      const m = ev.data;
      if (!m || typeof m !== "object") return;
      switch (m.t) {
        case "cursor": {
          // Host coordinates are device pixels; the page lays out in CSS pixels.
          const dpr = window.devicePixelRatio || 1;
          const px = m.x / dpr;
          const py = m.y / dpr;
          pointerFromHost(px, py);
          // In wallpaper mode the eye only drinks clicks near the seal itself,
          // so dragging desktop icons elsewhere never charges it.
          const reach = Math.min(W, H) * 0.43 * 1.02;
          const near = !wallMode || ((px - W * 0.5) ** 2 + (py - H * 0.487) ** 2 < reach * reach);
          if (m.down && !state.charging && near) beginCharge();
          if (!m.down && state.charging) endCharge();
          break;
        }
        case "blink":
          startBlink();
          break;
        case "mode": {
          wallMode = m.v !== 1;
          document.documentElement.classList.toggle("wallpaper", wallMode);
          costEma = 0;
          lastGovern = 0;
          fpsCap = FPS_BUSY;
          fpsTarget = FPS_BUSY;
          stepMs = 1000 / fpsTarget;
          resize();
          state.paused = false;
          if (!wallMode) {
            state.lastMove = state.time;
            showToast("INTERACTIVE · ESC RETURNS TO DESKTOP");
          }
          break;
        }
        case "pulse":
          triggerPulse(m.strength || 1);
          break;
        case "zoom":
          state.zoomTarget = clamp(state.zoomTarget + (m.delta || 0), 0.74, 1.58);
          break;
        case "pause":
          state.paused = !!m.v;
          break;
      }
    });
  }

  window.addEventListener("wheel", (e) => {
    e.preventDefault();
    const factor = Math.exp(-e.deltaY * 0.0011);
    state.zoomTarget = clamp(state.zoomTarget * factor, 0.74, 1.58);
  }, { passive: false });

  window.addEventListener("keydown", (e) => {
    if (e.target instanceof HTMLElement && e.target.closest("button")) return;
    const k = e.key.toLowerCase();
    if (k === " " || e.code === "Space") {
      e.preventDefault();
      startBlink();
    } else if (k === "r") {
      state.zoomTarget = 1;
      state.zhint = true;
      showToast("SEAL RESTORED");
    } else if (k === "f") {
      toggleFullscreen();
    } else if (k === "h") {
      toggleHud();
    } else if (k === "w") {
      toggleWallpaper();
    } else if (k === "escape" && host) {
      host.postMessage({ t: "exit" });
    }
  });

  document.addEventListener("visibilitychange", () => {
    last = performance.now();
  });

  let toastTimer = 0;
  function showToast(text) {
    toastEl.textContent = text;
    toastEl.classList.add("show");
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => toastEl.classList.remove("show"), 1700);
  }

  function toggleHud(force) {
    state.uiHidden = typeof force === "boolean" ? force : !state.uiHidden;
    document.body.classList.toggle("ui-hidden", state.uiHidden);
    hudToggle.setAttribute("aria-pressed", String(!state.uiHidden));
    if (state.uiHidden) showToast("HUD HIDDEN · [H] TO RESTORE");
    else showToast("HUD RESTORED");
  }

  function toggleWallpaper() {
    const next = !state.uiHidden;
    toggleHud(next);
    document.body.style.cursor = next ? "none" : "";
    showToast(next ? "BACK INTO THE DARK · [W] TO RETURN" : "AWAKE");
  }

  function toggleFullscreen() {
    if (!document.fullscreenElement) {
      document.documentElement.requestFullscreen?.().catch(() => {});
    } else {
      document.exitFullscreen?.().catch(() => {});
    }
  }

  hudToggle.addEventListener("click", () => toggleHud());
  fsToggle.addEventListener("click", toggleFullscreen);
  fsToggle.addEventListener("click", () => showToast("FULLSCREEN"));

  /* ── Update ──────────────────────────────────────────── */

  function update(dt) {
    const s = state;
    s.time += dt;
    const t = s.time;

    // Zoom easing
    s.zoom = lerp(s.zoom, s.zoomTarget, 1 - Math.exp(-dt * 5));

    // Charge pump. A hold whose release never arrives — the cursor feed was
    // interrupted, the host paused, another app took focus — must not leave the
    // seal burning. The host posts at least every 700 ms while it is feeding.
    if (s.charging && wallMode && t - s.lastCursor > 1.5) endCharge();
    if (s.charging) {
      s.charge = Math.min(1, s.charge + dt * 0.62);
      s.pulse = Math.max(s.pulse, s.charge * 0.18);
    } else {
      s.charge = Math.max(0, s.charge - dt * 1.5);
    }
    s.pulse = Math.max(0, s.pulse - dt * 1.5);
    s.flash = Math.max(0, s.flash - dt * 2.3);

    // Shake
    s.shake *= Math.exp(-dt * 7);
    s.shakeX = (Math.random() - 0.5) * s.shake;
    s.shakeY = (Math.random() - 0.5) * s.shake;

    // Rotation — accelerates with charge and pulse
    s.rotA += dt * (0.055 + s.charge * 0.7 + s.pulse * 0.3);
    s.rotB -= dt * (0.032 + s.charge * 0.5 + s.pulse * 0.22);

    // Idle drift
    const idleTarget = clamp((t - s.lastMove - 4.2) / 4, 0, 1);
    s.idle = lerp(s.idle, idleTarget, 1 - Math.exp(-dt * 0.9));

    // Gaze target
    const nx = (s.pointerX - 0.5) * 2;
    const ny = (s.pointerY - 0.48) * 2;
    const pointerGX = clamp(nx, -1, 1) * 0.125;
    const pointerGY = clamp(ny, -1, 1) * 0.058;

    // The closer the cursor comes, the wider the pupil opens.
    const prox = clamp(1 - Math.hypot(s.pointerX - 0.5, s.pointerY - 0.487) / 0.52, 0, 1);
    s.watch = lerp(s.watch, prox, 1 - Math.exp(-dt * 2.4));

    if (t > s.nextSaccade) {
      s.nextSaccade = t + 1.2 + Math.random() * 3.8;
      s.saccadeX = (Math.random() - 0.5) * 0.035;
      s.saccadeY = (Math.random() - 0.5) * 0.018;
    }

    // Mid-stare the eye stops drifting and simply follows you.
    const hold = clamp(s.stare, 0, 1);
    const idleMix = s.idle * (1 - hold * 0.8);
    const idleGX = Math.sin(t * 0.23) * 0.06 + Math.sin(t * 0.57 + 1.7) * 0.022;
    const idleGY = Math.cos(t * 0.31 + 0.6) * 0.026 + Math.sin(t * 0.77) * 0.012;
    const gx = lerp(pointerGX, idleGX, idleMix) + s.saccadeX * (0.4 + idleMix * 0.6);
    const gy = lerp(pointerGY, idleGY, idleMix) + s.saccadeY * (0.4 + idleMix * 0.6);

    const track = 1 - Math.exp(-dt * (6.5 + hold * 9));
    s.gazeX = lerp(s.gazeX, gx, track);
    s.gazeY = lerp(s.gazeY, gy, track);

    // Auto pulse when idle (wallpaper life) — and sometimes something worse
    if (t > s.nextPulse) {
      const violent = Math.random() < 0.16;
      s.nextPulse = t + (violent
        ? 13 + Math.random() * 9
        : (wallMode ? 8.5 : 11) + Math.random() * (wallMode ? 6.5 : 9));
      if ((wallMode || s.idle > 0.55) && !reducedMotion) {
        triggerPulse(violent ? 0.82 : (wallMode ? 0.24 : 0.28), true);
        if (violent) s.shake = Math.max(s.shake, 5.2);
      }
    }

    // Blinking — or refusing to
    if (s.stare > 0) s.stare = Math.max(0, s.stare - dt * 0.55);
    s.nextBlink -= dt;
    if (s.nextBlink <= 0 && s.blinkT < 0) startBlink();
    if (s.blinkT >= 0) {
      s.blinkT += dt / 0.27;
      s.open = 1 - Math.sin(clamp(s.blinkT, 0, 1) * Math.PI);
      if (s.blinkT >= 1) {
        s.blinkT = -1;
        s.open = 1;
        const r = Math.random();
        if (r < 0.28) {
          // it forgets to blink for far too long, and watches while it does
          s.nextBlink = 6 + Math.random() * 9;
          s.stare = 1;
        } else if (r < 0.5) {
          s.nextBlink = 0.16; // double take
        } else {
          s.nextBlink = 2.6 + Math.random() * 5.2;
        }
      }
    } else {
      s.open = lerp(s.open, 1 - s.charge * 0.22, 1 - Math.exp(-dt * 8));
    }

    // Embers
    const rate = 4 + s.charge * 52 + s.pulse * 12;
    s.emberAcc += dt * rate;
    while (s.emberAcc > 1) {
      s.emberAcc -= 1;
      spawnEmber();
    }
    for (let i = s.embers.length - 1; i >= 0; i--) {
      const em = s.embers[i];
      em.life += dt;
      em.x += (em.vx + Math.sin(t * 0.7 + em.sway) * 0.012) * dt;
      em.y += em.vy * dt;
      if (em.life > em.max || em.y < -1.9) s.embers.splice(i, 1);
    }

    // Ripples
    for (let i = s.ripples.length - 1; i >= 0; i--) {
      const rp = s.ripples[i];
      rp.r += dt * rp.speed;
      rp.life -= dt * 0.55;
      if (rp.life <= 0 || rp.r > 2.4) s.ripples.splice(i, 1);
    }

    // Whispers in the empty part of the room
    if (t > s.nextWhisper && s.whispers.length < 2) {
      s.nextWhisper = t + 17 + Math.random() * 26;
      spawnWhisper();
    }
    for (let i = s.whispers.length - 1; i >= 0; i--) {
      const w = s.whispers[i];
      w.age += dt;
      if (w.age > w.dur) s.whispers.splice(i, 1);
    }

    // Blood leaving the seal
    const dripRate = 0.3 + s.charge * 3.4 + s.pulse * 1.8;
    s.dripAcc += dt * dripRate;
    while (s.dripAcc > 1) {
      s.dripAcc -= 1;
      spawnDrip();
    }
    for (let i = s.drips.length - 1; i >= 0; i--) {
      const d = s.drips[i];
      d.life += dt;
      d.y += d.speed * dt;
      if (d.life > d.max || d.y > 1.75) s.drips.splice(i, 1);
    }

    // HUD readouts (throttled)
    if (t - s.lastUi > 0.08) {      s.lastUi = t;
      const resonance = Math.min(1, s.charge * 0.9 + s.pulse * 0.45);
      meterFill.style.width = `${Math.max(4, resonance * 100).toFixed(1)}%`;
      meterValue.textContent = (resonance * 99.9).toFixed(1).padStart(4, "0");
      gazeValue.textContent =
        `${s.gazeX >= 0 ? "+" : ""}${s.gazeX.toFixed(2)} / ${s.gazeY >= 0 ? "+" : ""}${s.gazeY.toFixed(2)}`;
    }
  }

  let lastBeatT = 0;
  let beatFrames = 0;
  let lastReport = 0;

  function beat() {
    if (!host) return;
    const t = state.time;
    if (t - lastBeatT < 6) return;
    const fps = (state.frames - beatFrames) / Math.max(0.001, t - lastBeatT);
    lastBeatT = t;
    beatFrames = state.frames;
    host.postMessage({ t: "alive", fps: Math.round(fps), charge: +state.charge.toFixed(2) });

    // A slow trickle of numbers so the host log can answer "is it actually
    // running at the rate it thinks it is?" without a debugger attached.
    if (t - lastReport > 30) {
      lastReport = t;
      host.postMessage({
        t: "perf",
        fps: Math.round(fps),
        target: fpsTarget,
        cap: fpsCap,
        cost: +costEma.toFixed(1),
        cw: canvas.width,
        ch: canvas.height,
        px: +(state.pointerX * 100).toFixed(1),
        py: +(state.pointerY * 100).toFixed(1),
        charge: +state.charge.toFixed(2),
        why: (state.charging ? "charge " : "") +
          (state.pulse > 0.02 ? "pulse " : "") +
          (state.shake > 0.4 ? "shake " : "") +
          (state.time - state.lastMotion < 2.5 ? "motion " : "") +
          (!wallMode ? "interactive" : ""),
      });
    }
  }

  /* ── Draw ────────────────────────────────────────────── */

  function draw() {
    const s = state;
    const t = s.time;
    s.frames = (s.frames | 0) + 1;

    for (let i = 0; i < BUCKETS.length; i++) if (BUCKETS[i].length) BUCKETS[i].length = 0;

    // The ring's own geometry ignores the pulse; the pulse is applied as a
    // scale on the blit, so an exhalation never forces a re-bake.
    const Rbase = Math.min(W, H) * 0.43 * s.zoom;
    R = Rbase * (1 + s.pulse * 0.028 + s.charge * 0.006);
    cx = W * 0.5 + (s.pointerX - 0.5) * 18 * s.zoom + s.shakeX;
    cy = H * 0.487 + (s.pointerY - 0.48) * 12 * s.zoom + s.shakeY;

    // A held-breath tremor. Sampled high against a low frame rate, so it reads
    // as an unsteady hand rather than a smooth wobble.
    const tremor = 0.4 + s.charge * 1.6 + s.pulse * 1.3;
    cx += (Math.sin(t * 31.7) + Math.sin(t * 17.3 + 1.1)) * tremor * 0.5;
    cy += (Math.cos(t * 27.1) + Math.sin(t * 13.9 + 2.2)) * tremor * 0.5;

    refreshSealLayer(t, Rbase);

    ctx.clearRect(0, 0, W, H);

    // Ambient bloom — tight, so the rest of the screen stays truly black
    if (s.pulse > 0.01 || s.charge > 0.02) {
      const glow = ctx.createRadialGradient(cx, cy, 0, cx, cy, R * 0.95);
      glow.addColorStop(0, `rgba(255, 46, 30, ${0.03 + s.pulse * 0.1 + s.charge * 0.055})`);
      glow.addColorStop(0.5, `rgba(140, 8, 16, ${0.018 + s.pulse * 0.045})`);
      glow.addColorStop(1, "rgba(0, 0, 0, 0)");
      ctx.fillStyle = glow;
      ctx.fillRect(0, 0, W, H);
    }

    drawWhispers(t);

    const open = clamp(s.open, 0, 1);
    // Pupil dilation: the closer you are, and the harder it looks, the wider it opens.
    const dil = 1 + s.watch * 0.22 + s.stare * 0.1 + s.pulse * 0.06;
    const dilW = 1 + (dil - 1) * 2.2; // a slit pupil dilates wide, not tall
    const pupilBase = 0.24 * (1 - 0.34 * s.charge + s.pulse * 0.04);
    const irisR = 0.252 * (1 + 0.012 * Math.sin(t * 1.1)) * (1 + 0.035 * s.charge);
    const pupilR = irisR * clamp(pupilBase * dil, 0.24, 0.5);
    const pupilHalfW = irisR * 0.13 * (0.7 + 0.3 * dil);
    const pupilHalfH = irisR * 0.52 * dil;

    drawDust(t);

    // Only the eye needs per-cell work now: everything outside it is either
    // baked into the seal layer or already collected in the dust list.
    const eyeU = EYE_W + 0.03;
    const eyeV = EYE_TOP + 0.08;
    const i0 = Math.max(0, Math.floor((cx - eyeU * R) / cellW) - 1);
    const i1 = Math.min(cols - 1, Math.ceil((cx + eyeU * R) / cellW) + 1);
    const j0 = Math.max(0, Math.floor((cy - eyeV * R) / cellH) - 1);
    const j1 = Math.min(rows - 1, Math.ceil((cy + eyeV * R) / cellH) + 1);

    for (let j = j0; j <= j1; j++) {
      const py = (j + 0.5) * cellH;
      const dy = py - cy;

      for (let i = i0; i <= i1; i++) {
        const px = (i + 0.5) * cellW;
        const dx = px - cx;
        const idx = j * cols + i;
        const eu = dx / R;
        const ev = dy / R;

        let g = null, gf = 0, gl = 0;

        if (Math.abs(eu) < EYE_W + 0.03 && Math.abs(ev) < EYE_TOP + 0.08) {
          const EW = EYE_W;
          const uT = Math.min(1, Math.abs(eu) / EW);
          const shape0 = Math.pow(Math.max(0, 1 - uT * uT), EYE_POW);
          const lidTop = EYE_TOP * shape0 * open;
          const lidBot = EYE_BOT * shape0 * open;

          const dTop = Math.abs(ev + lidTop);
          const dBot = Math.abs(ev - lidBot);
          const rimD = Math.min(dTop, dBot);
          const rimW = 0.013;

          if (ev > -lidTop && ev < lidBot) {
            const du = eu - s.gazeX;
            const dv = ev - s.gazeY;
            const ir = Math.sqrt(du * du + dv * dv);
            const closed = open < 0.14;

            if (closed) {
              if (Math.abs(ev) < 0.011 && uT < 0.84) {
                g = "─"; gf = 3; gl = uT > 0.7 ? 3 : 5;
              }
            } else if (ir < irisR * 1.005) {
              const ia = Math.atan2(dv, du);
              const rimT = ir / irisR;
              const pw = irisR * 0.115 * dilW;
              const ph = irisR * 0.6 * (1 + (dil - 1) * 0.3);
              const pe = Math.sqrt((du * du) / (pw * pw) + (dv * dv) / (ph * ph));

              if (pe < 1) {
                // the slit itself stays black
                if (pe > 0.9) {
                  g = noiseA[idx] > 0.6 ? "·" : null;
                  gf = 3;
                  gl = 4;
                }
              } else if (pe < 1.16) {
                // molten lip around the slit
                g = noiseA[idx] > 0.35 ? ":" : "·";
                gf = 3;
                gl = 6;
              } else if (rimT > 0.9) {
                // limbal band: dark, dusted with dim specks
                if (noiseA[idx] > 0.4) {
                  g = "·";
                  gf = 2;
                  gl = 4;
                }
              } else {
                const fib = Math.abs(Math.sin(ia * 20 + 0.35));
                const collar = Math.abs(rimT - 0.46);
                const n = noiseA[idx] * 0.6 + noiseB[idx] * 0.4;
                const dens = 0.32 + 0.36 * rimT;
                const hot = clamp(4 + Math.round(s.charge * 1.4 + s.pulse * 0.5), 4, 6);
                if (collar < 0.045) {
                  g = "·";
                  gf = 3;
                  gl = 6;
                } else if (fib > 0.9) {
                  g = lineGlyph(du, dv);
                  gf = 3;
                  gl = clamp(hot, 4, 6);
                } else if (n < dens) {
                  g = "·";
                  gf = 1;
                  gl = clamp(hot + (rimT > 0.68 ? 1 : 0), 3, 6);
                }
              }
            } else if (ir < irisR * 1.05) {
              if (noiseA[idx] > 0.72) {
                g = "·"; gf = 2; gl = 2;
              }
            } else {
              const corner = uT;
              const upper = ev < -lidTop * 0.7;
              const lower = ev > lidBot * 0.72;
              const n = noiseA[idx];
              const wet = 0.5 + 0.5 * Math.sin(eu * 17 - ev * 11 - t * 0.6);

              if (upper) {
                if (n > 0.78) { g = "·"; gf = 0; gl = 3; }
              } else if (n > 0.62) {
                g = n > 0.94 ? "+" : n > 0.8 ? ":" : n > 0.7 ? "." : "·";
                gf = 0;
                let lvl = 5 - (lower ? 1 : 0) - (corner > 0.78 ? 1 : 0);
                if (wet > 0.9) lvl += 1;
                gl = clamp(lvl, 4, 6);
              }

              if (corner > 0.62 && noiseB[idx] > 0.94) {
                g = noiseC[idx] > 0.5 ? "╱" : "·";
                gf = 2; gl = 3;
              }
            }

            const hx = s.gazeX - 0.075, hy = s.gazeY - 0.085;
            if (open > 0.22 && Math.hypot(eu - hx, ev - hy) < 0.026) {
              g = Math.hypot(eu - hx, ev - hy) < 0.013 ? "✦" : "·";
              gf = 4; gl = 6;
            }
            const hx2 = s.gazeX + 0.08, hy2 = s.gazeY + 0.08;
            if (open > 0.22 && Math.hypot(eu - hx2, ev - hy2) < 0.01) {
              g = "·"; gf = 4; gl = 5;
            }
          }
        }

        if (g) {
          const key = gf * 7 + gl;
          const arr = BUCKETS[key > 39 ? 39 : key];
          arr.push(px, py, g);
        }
      }
    }

    // Draw glyph buckets
    for (let b = 0; b < BUCKETS.length; b++) {
      const arr = BUCKETS[b];
      if (!arr.length) continue;
      ctx.fillStyle = PALETTE[b];
      for (let i = 0; i < arr.length; i += 3) {
        ctx.fillText(arr[i + 2], arr[i], arr[i + 1]);
      }
    }

    blitSeal(Rbase);
    drawRipples(t);
    drawEyeOutline(t, open);
    drawEyeRims(t, irisR * R, open);
    drawArcText(t);
    drawOrbiters(t);
    drawEmbers(t);
    drawDrips(t);
  }

  /* ── The baked ring ──────────────────────────────────── */

  function refreshSealLayer(t, Rbase) {
    const c = sealCache;
    const rotA = state.rotA, rotB = state.rotB;
    // Re-bake only when something has actually moved enough to see: a fraction
    // of a pixel of rotation, a zoom step, a resize, or the slow flicker of the
    // accent sigils. A pulse tightens the interval because the shake and the
    // glow make stale frames legible.
    const every = clamp(0.3 - state.charge * 0.24 - state.pulse * 0.18, 0.04, 0.3);
    // The rotation thresholds fire every few frames, which on a glyph-dense seal
    // means a full re-bake 25 times a second. Cap the rate: at rest the seal
    // turns at a few degrees a second, so ~11 bakes a second still looks smooth,
    // and the cap tightens only when a charge or pulse needs the extra frames.
    const minGap = clamp(0.09 - state.charge * 0.03 - state.pulse * 0.03, 0.045, 0.09);
    const hard =
      !c.ok ||
      c.W !== W ||
      c.H !== H ||
      c.DPR !== DPR ||
      Math.abs(c.zoom - state.zoom) > 0.001;
    const moved =
      Math.abs(c.rotA - rotA) > 0.004 ||
      Math.abs(c.rotB - rotB) > 0.006 ||
      t - c.at > every ||
      t < c.at;
    if (!hard && (!moved || t - c.at < minGap)) return;

    const prevCtx = ctx;
    const px0 = cx, py0 = cy, R0 = R;

    ctx = sealCtx;
    ctx.setTransform(DPR, 0, 0, DPR, 0, 0);
    ctx.clearRect(0, 0, W, H);

    // Paint on the canonical centre; the blit supplies the real offset.
    cx = W * 0.5;
    cy = H * 0.487;
    R = Rbase;
    const bakeT0 = performance.now();
    drawSeal(t);
    c.bakeMs = performance.now() - bakeT0;

    cx = px0; cy = py0; R = R0;
    ctx = prevCtx;

    c.ok = true;
    c.at = t;
    c.rotA = rotA;
    c.rotB = rotB;
    c.zoom = state.zoom;
    c.W = W; c.H = H; c.DPR = DPR;
  }

  function blitSeal(Rbase) {
    if (!sealCache.ok) return;
    let k = R / Rbase; // pulse + charge breathing
    if (Math.abs(k - 1) < 0.0015) k = 1;
    const half = Rbase * 1.16;
    const c0x = W * 0.5, c0y = H * 0.487;

    // Everything is computed in device pixels and only converted back to CSS
    // pixels for the scaled context: a source or dest rect that lands between
    // pixels makes the browser filter the whole block, every single frame.
    const swFull = Math.round(half * 2 * DPR);
    const shFull = swFull;
    let sx = Math.round((c0x - half) * DPR);
    let sy = Math.round((c0y - half) * DPR);
    let sw = swFull, sh = shFull;

    const cutL = Math.max(0, -sx);
    const cutT = Math.max(0, -sy);
    const cutR = Math.max(0, sx + sw - sealLayer.width);
    const cutB = Math.max(0, sy + sh - sealLayer.height);
    sx += cutL; sy += cutT;
    sw -= cutL + cutR; sh -= cutT + cutB;
    if (sw <= 0 || sh <= 0) return;

    const dW = Math.round(sw * k);
    const dH = Math.round(sh * k);
    const dx = Math.round(cx * DPR - (swFull * k) / 2 + cutL * k);
    const dy = Math.round(cy * DPR - (shFull * k) / 2 + cutT * k);

    ctx.drawImage(sealLayer, sx, sy, sw, sh, dx / DPR, dy / DPR, dW / DPR, dH / DPR);
  }

  /* Shockwaves, as rings rather than a full-grid pass. */
  function drawRipples(t) {
    const rs = state.ripples;
    if (!rs.length) return;
    ctx.save();
    ctx.textAlign = "center";
    ctx.textBaseline = "middle";
    ctx.font = `400 ${fontSize}px "Cascadia Mono", Consolas, monospace`;
    for (let k = 0; k < rs.length; k++) {
      const rp = rs[k];
      const wv = clamp(rp.life, 0, 1);
      if (rp.r < 0.09 || wv <= 0.34) continue;
      const rad = rp.r * R;
      const count = Math.min(520, Math.max(8, Math.round((TAU * rad) / (cellW * 1.2))));
      ctx.fillStyle = dimRgb(3, clamp(2 + Math.round(wv * 4), 2, 6), 0.9);
      for (let i = 0; i < count; i++) {
        const a = (i / count) * TAU;
        const g = wv > 0.8 ? lineGlyph(-Math.sin(a), Math.cos(a)) : "·";
        ctx.fillText(g, snapX(cx + Math.cos(a) * rad), snapY(cy + Math.sin(a) * rad));
      }
    }
    ctx.restore();
  }

  function drawWhispers(t) {
    const s = state;
    if (!s.whispers.length) return;
    ctx.save();
    ctx.textAlign = "left";
    ctx.textBaseline = "middle";
    ctx.font = `400 ${Math.max(9, fontSize * 0.9)}px "Cascadia Mono", Consolas, monospace`;
    const step = cellW * 1.18;
    for (const w of s.whispers) {
      const u = clamp(w.age / w.dur, 0, 1);
      const env = Math.sin(u * Math.PI);
      const flick = 0.72 + 0.28 * Math.sin(t * 11 + w.seed * 7);
      const a = clamp(Math.pow(env, 0.6) * flick * 0.62, 0, 0.62);
      if (a <= 0.005) continue;
      ctx.fillStyle = dimRgb(0, 3, a);
      const bx = W * (w.x + w.drift * w.age);
      const by = H * (w.y + Math.sin(t * 0.5 + w.seed) * 0.006);
      for (let i = 0; i < w.text.length; i++) ctx.fillText(w.text[i], bx + i * step, by);
    }
    ctx.restore();
  }

  function drawDrips(t) {
    const s = state;
    if (!s.drips.length) return;
    ctx.save();
    ctx.textAlign = "center";
    ctx.textBaseline = "middle";
    ctx.font = `400 ${fontSize}px "Cascadia Mono", Consolas, monospace`;
    for (const d of s.drips) {
      const fade = clamp(d.life * 2.5, 0, 1) * clamp((d.max - d.life) * 1.4, 0, 1);
      if (fade <= 0.02) continue;
      const bx = snapX(cx + d.x * R);
      const headY = cy + d.y * R;
      const top = cy + d.y0 * R;
      // residue above the head, thinning as it climbs
      let seg = 0;
      for (let ty = headY - cellH; ty > top && seg < 5; ty -= cellH, seg++) {
        ctx.fillStyle = dimRgb(1, 3, (0.5 - seg * 0.09) * fade);
        ctx.fillText("│", bx, snapY(ty));
      }
      ctx.fillStyle = dimRgb(1, 5, 0.95 * fade);
      ctx.fillText("·", bx, snapY(headY));
    }
    ctx.restore();
  }

  const snapX = (px) => Math.round((px - cellW * 0.5) / cellW) * cellW + cellW * 0.5;
  const snapY = (py) => Math.round((py - cellH * 0.5) / cellH) * cellH + cellH * 0.5;

  function waveAt(rn) {
    let w = 0;
    for (const rp of state.ripples) {
      const d = Math.abs(rn - rp.r);
      if (d < rp.w) w = Math.max(w, (1 - d / rp.w) * clamp(rp.life, 0, 1));
    }
    return w;
  }

  function drawRing(radiusPx, stepCells, glyphAt, family, level, opts = {}) {
    const count = Math.max(10, Math.round((TAU * radiusPx) / (cellW * stepCells)));
    const offset = opts.offset || 0;
    const duty = opts.duty;
    const wave = waveAt(radiusPx / R);
    const lvl = clamp(level + Math.round(wave * 2), 0, 6);
    ctx.fillStyle = PALETTE[family * 7 + lvl];
    ctx.globalAlpha = opts.alpha ?? 1;
    for (let i = 0; i < count; i++) {
      if (duty && !duty(i, count)) continue;
      const a = (i / count) * TAU + offset;
      ctx.fillText(glyphAt(a, i, count), snapX(cx + Math.cos(a) * radiusPx), snapY(cy + Math.sin(a) * radiusPx));
    }
    ctx.globalAlpha = 1;
  }

  function drawDotArc(radiusPx, spacingPx, family, level, alpha, fromA, toA) {
    if (!FLAGS.dots) return;
    const span = toA - fromA;
    const count = Math.max(6, Math.round((Math.abs(span) * radiusPx) / spacingPx));
    ctx.fillStyle = PALETTE[family * 7 + level];
    ctx.globalAlpha = alpha;
    // dots are sub-glyph sized, so one batched path is far cheaper than fillText
    const r = 1.02;
    ctx.beginPath();
    for (let i = 0; i < count; i++) {
      const a = fromA + (span * i) / count;
      ctx.rect(
        cx + Math.cos(a) * radiusPx - r,
        cy + Math.sin(a) * radiusPx - r,
        r * 2,
        r * 2
      );
    }
    ctx.fill();
    ctx.globalAlpha = 1;
  }

  /* A true circle drawn out of wall glyphs. Kept for callers that want the
     engraved look; the main rings use drawDotArc so they read as clean lines. */
  function drawGlyphCircle(radiusPx, spacingCells, family, level, alpha) {
    if (!FLAGS.dots) return;
    const count = Math.max(24, Math.round((TAU * radiusPx) / (cellW * spacingCells)));
    ctx.fillStyle = dimRgb(family, level, alpha);
    for (let i = 0; i < count; i++) {
      const a = (i / count) * TAU;
      ctx.fillText(
        lineGlyph(-Math.sin(a), Math.cos(a)),
        cx + Math.cos(a) * radiusPx,
        cy + Math.sin(a) * radiusPx
      );
    }
  }

  function drawSeal(t) {
    if (!FLAGS.seal) return;
    const s = state;
    ctx.save();
    ctx.textAlign = "center";
    ctx.textBaseline = "middle";
    ctx.font = `400 ${fontSize}px "Cascadia Mono", "Cascadia Code", "JetBrains Mono", Consolas, monospace`;

    // ── halo: faint orbits outside the guard ──
    drawDotArc(R * 1.118, cellW * 2.4, 2, 3, 0.32, 0, TAU);

    const rotO = s.rotA * 0.06;
    const rotP = -Math.PI / 2 + Math.sin(t * 0.03) * 0.03 + s.rotB * 0.25;

    const runeFont = `400 ${Math.max(10, Math.round(fontSize * 0.92))}px "Cascadia Mono", "Cascadia Code", "Segoe UI Symbol", monospace`;
    const baseFont = `400 ${fontSize}px "Cascadia Mono", "Cascadia Code", "JetBrains Mono", Consolas, monospace`;

    /* A rune set on the circumference, turned to sit on the arc like an
       inscription cut into a ring. */
    const runeOnArc = (rad, a, ch, fill) => {
      const px = cx + Math.cos(a) * rad, py = cy + Math.sin(a) * rad;
      if (!FLAGS.rotates) {
        ctx.fillStyle = fill;
        ctx.fillText(ch, px, py);
        return;
      }
      ctx.save();
      ctx.translate(px, py);
      ctx.rotate(a + Math.PI / 2);
      ctx.fillStyle = fill;
      ctx.fillText(ch, 0, 0);
      ctx.restore();
    };

    /* The eye is drawn after the seal, so anything the star passes through is
       skipped rather than overdrawn: the figure reads as being *behind* the eye
       instead of painted across it. */
    const inEye = (rx, ry) => {
      const u = Math.abs(rx) / EYE_W;
      if (u >= 1) return false;
      const lid = EYE_TOP * Math.pow(1 - u * u, EYE_POW) + 0.02;
      return Math.abs(ry) < lid;
    };

    // ── the outer ward: three rings, with the alphabet cut between them ──
    drawDotArc(R * 1.064, cellW * 0.32, 1, 5, 0.95, 0, TAU);
    drawDotArc(R * 1.028, cellW * 0.32, 1, 5, 0.95, 0, TAU);

    ctx.font = runeFont;
    const bandR = R * 1.046;
    const bandCount = Math.max(40, Math.round((TAU * bandR) / (cellW * 1.45)));
    if (FLAGS.runes) for (let i = 0; i < bandCount; i++) {
      const a = (i / bandCount) * TAU + rotO;
      const hot = i % 8 === 0;
      const flick = 0.7 + 0.3 * Math.sin(t * 0.62 + i * 1.7);
      runeOnArc(
        bandR, a, RUNES[i % RUNES.length],
        hot ? PALETTE[3 * 7 + 6] : dimRgb(1, 5, (0.4 + 0.36 * flick))
      );
    }
    ctx.font = baseFont;

    // compass ticks just inside the ward
    const TICKS = 60;
    for (let i = 0; i < TICKS; i++) {
      const a = (i / TICKS) * TAU - rotO * 0.4;
      const major = i % 5 === 0;
      ctx.fillStyle = major ? dimRgb(1, 5, 0.95) : dimRgb(1, 3, 0.9);
      ctx.fillText("·", cx + Math.cos(a) * R * (major ? 1.014 : 1.018), cy + Math.sin(a) * R * (major ? 1.014 : 1.018));
      if (major) {
        ctx.fillStyle = dimRgb(1, 4, 0.8);
        ctx.fillText(lineGlyph(Math.cos(a) * 0.001, 1), cx + Math.cos(a) * R * 1.008, cy + Math.sin(a) * R * 1.008);
      }
    }

    // ── the ward: the circle the whole figure is bound to ──
    const Rv = R * 0.995;   // the pentagram's vertices sit exactly on it
    drawDotArc(Rv, cellW * 0.3, 1, 5, 0.9, 0, TAU);

    // ── the pentagram ──
    // Every vertex is joined to the second one round. Each chord dips to 0.28R
    // at its midpoint, behind the eye, so the middle of the star is concealed.
    const PENT = 5;
    const verts = [];
    for (let i = 0; i < PENT; i++) {
      const a = rotP + (i / PENT) * TAU;
      verts.push([Math.cos(a) * Rv, Math.sin(a) * Rv, a]);
    }

    for (let i = 0; i < PENT; i++) {
      const a0 = verts[i][2];
      const a1 = verts[(i + 2) % PENT][2];
      const x0 = Math.cos(a0) * Rv, y0 = Math.sin(a0) * Rv;
      const x1 = Math.cos(a1) * Rv, y1 = Math.sin(a1) * Rv;
      const len = Math.hypot(x1 - x0, y1 - y0);
      const ux = (x1 - x0) / len, uy = (y1 - y0) / len;
      const steps = Math.max(2, Math.round(len / (cellW * 0.55)));
      const gl = lineGlyph(x1 - x0, y1 - y0);

      // the arm itself
      let shade = -1;
      for (let k = 0; k <= steps; k++) {
        const tt = k / steps;
        const sx = lerp(x0, x1, tt), sy = lerp(y0, y1, tt);
        if (inEye(sx / R, sy / R)) continue;
        const rh = Math.hypot(sx, sy) / R;
        const alpha = rh >= 0.70 ? 1 : Math.max(0.34, Math.round((0.34 + 0.66 * Math.pow((rh - 0.30) / 0.40, 2)) * 10) / 10);
        if (alpha !== shade) { ctx.fillStyle = dimRgb(3, 6, alpha); shade = alpha; }
        ctx.fillText(gl, cx + sx, cy + sy);
      }

      // Two rune rows, one on each face of the arm, like a cut inscription that
      // runs along both edges of a bar. A single row read as scattered marks.
      const mx = (x0 + x1) * 0.5, my = (y0 + y1) * 0.5;
      let nx = -uy, ny = ux;
      if (nx * mx + ny * my < 0) { nx = -nx; ny = -ny; }
      const ang = Math.atan2(y1 - y0, x1 - x0);
      const armLen = Math.hypot(x1 - x0, y1 - y0);
      const rowCount = Math.max(8, Math.round(armLen / (cellW * 1.3)));
      const ink = 0.5 + 0.4 * Math.max(0, Math.min(1, Math.hypot(mx, my) / R));
      ctx.font = runeFont;
      if (FLAGS.runes) for (let side = -1; side <= 1; side += 2) {
        for (let k = 0; k < rowCount; k++) {
          const tt = (k + 0.5) / rowCount;
          const rx = x0 + (x1 - x0) * tt, ry = y0 + (y1 - y0) * tt;
          const kx = rx + nx * side * cellH * 1.18, ky = ry + ny * side * cellH * 1.18;
          if (inEye(kx / R, ky / R)) continue;
          const ch = RUNES[(i * 17 + k * 3 + (side > 0 ? 7 : 0)) % RUNES.length];
          ctx.fillStyle = k % 4 === 0 ? PALETTE[3 * 7 + 6] : dimRgb(1, 6, ink);
          if (!FLAGS.rotates) {
            ctx.fillText(ch, cx + kx, cy + ky);
            continue;
          }
          ctx.save();
          ctx.translate(cx + kx, cy + ky);
          ctx.rotate(ang);
          ctx.fillText(ch, 0, 0);
          ctx.restore();
        }
      }
      ctx.font = baseFont;
    }

    // ── the five lunes: the crescents between the arms and the ward ──
    // Each gets a rune arc along the rim and its own medallion inside.
    for (let i = 0; i < PENT; i++) {
      const amid = rotP + ((i + 0.5) / PENT) * TAU;

      // rune arc hugging the ward, cut to the same spacing as the outer band and
      // run wide enough to almost meet its neighbours at the star's arms, so the
      // five arcs read as one broken ring of script rather than five islands.
      ctx.font = runeFont;
      const arcR = R * 0.945;
      const arcSpan = 0.62;
      const arcCount = Math.max(14, Math.round((arcSpan * 2 * arcR) / (cellW * 1.12)));
      if (FLAGS.runes) for (let k = 0; k < arcCount; k++) {
        const a = amid + lerp(-arcSpan, arcSpan, k / (arcCount - 1));
        const hot = k === (arcCount >> 1);
        runeOnArc(
          arcR, a, RUNES[(i * 13 + k * 5 + 7) % RUNES.length],
          hot ? PALETTE[4 * 7 + 6] : dimRgb(1, 6, 0.62 + 0.3 * Math.sin(t * 0.8 + k * 0.7))
        );
      }
      ctx.font = baseFont;

      // divider ticks where the arcs stop, filling the seam at each arm
      for (const dir of [-1, 1]) {
        const a = amid + dir * (arcSpan + 0.055);
        ctx.fillStyle = dimRgb(3, 5, 0.9);
        ctx.fillText("·", cx + Math.cos(a) * arcR, cy + Math.sin(a) * arcR);
        ctx.fillStyle = dimRgb(1, 4, 0.9);
        ctx.fillText("·", cx + Math.cos(a) * R * 0.978, cy + Math.sin(a) * R * 0.978);
      }

      // medallion: a small wheel of its own, sitting in the middle of the lune
      const mr = R * 0.808;
      const mx = cx + Math.cos(amid) * mr;
      const my = cy + Math.sin(amid) * mr;
      const rr = R * 0.082;

      // outer rune ring, each glyph turned to stand on the rim
      ctx.font = runeFont;
      const rimN = Math.max(16, Math.round((TAU * rr) / (cellW * 1.02)));
      if (FLAGS.runes) for (let k = 0; k < rimN; k++) {
        const a = (k / rimN) * TAU + s.rotB * 0.1;
        const ch = RUNES[(i * 5 + k * 3 + 11) % RUNES.length];
        ctx.fillStyle = k % 4 === 0 ? PALETTE[3 * 7 + 6] : dimRgb(1, 6, 0.62);
        if (!FLAGS.rotates) {
          ctx.fillText(ch, mx + Math.cos(a) * rr, my + Math.sin(a) * rr);
          continue;
        }
        ctx.save();
        ctx.translate(mx + Math.cos(a) * rr, my + Math.sin(a) * rr);
        ctx.rotate(a + Math.PI / 2);
        ctx.fillText(ch, 0, 0);
        ctx.restore();
      }
      ctx.font = baseFont;

      // engraved boundary, just inside the runes
      const mrIn = rr * 0.80;
      const dotN = Math.max(16, Math.round((TAU * mrIn) / (cellW * 0.72)));
      for (let k = 0; k < dotN; k++) {
        const a = (k / dotN) * TAU - s.rotB * 0.3 + i;
        ctx.fillStyle = k % 3 === 0 ? dimRgb(4, 6, 0.95) : dimRgb(1, 4, 0.85);
        ctx.fillText("·", mx + Math.cos(a) * mrIn, my + Math.sin(a) * mrIn);
      }

      // cross bars and the outer ring of the inner wheel
      ctx.fillStyle = dimRgb(2, 5, 0.8);
      for (let k = 0; k < 4; k++) {
        const a = (k / 4) * TAU + i;
        for (let d = 1; d <= 2; d++) {
          const rad = mrIn * (0.32 + d * 0.2);
          ctx.fillText("·", mx + Math.cos(a) * rad, my + Math.sin(a) * rad);
        }
      }
      ctx.save();
      ctx.shadowColor = "rgba(255, 70, 40, 0.85)";
      ctx.shadowBlur = 9 + s.pulse * 12;
      ctx.fillStyle = PALETTE[4 * 7 + 6];
      ctx.fillText(i % 2 ? "✦" : RUNES[(i * 5 + 2) % RUNES.length], mx, my);
      ctx.restore();

      // A second, smaller medallion nearer the eye, joined to the first by a
      // dotted conduit. This is the ring the eye actually sits inside, so it
      // needs its own machinery instead of bare black.
      const mr2 = R * 0.622;
      const nx2 = cx + Math.cos(amid) * mr2;
      const ny2 = cy + Math.sin(amid) * mr2;
      const rr2 = R * 0.050;
      const n2 = Math.max(12, Math.round((TAU * rr2) / (cellW * 0.85)));
      for (let k = 0; k < n2; k++) {
        const a = (k / n2) * TAU - s.rotB * 0.22 + i;
        ctx.fillStyle = k % 3 === 0 ? dimRgb(3, 4, 0.95) : dimRgb(1, 4, 0.85);
        ctx.fillText("·", nx2 + Math.cos(a) * rr2, ny2 + Math.sin(a) * rr2);
      }
      ctx.fillStyle = dimRgb(3, 4, 0.9);
      ctx.fillText(i % 2 ? "◇" : "◆", nx2, ny2);

      // conduit between the two medallions
      const gap = mr - mr2 - rr - rr2;
      if (gap > cellH * 1.4) {
        const steps = Math.max(2, Math.round(gap / (cellH * 1.3)));
        for (let k = 1; k < steps; k++) {
          const rad = mr2 + rr2 + (gap * k) / steps;
          ctx.fillStyle = dimRgb(1, 3, 0.9);
          ctx.fillText("·", cx + Math.cos(amid) * rad, cy + Math.sin(amid) * rad);
        }
      }
    }

    // ── the five arms' inner tips: nodes on the hidden pentagon ──
    // Where two arms cross, right at the edge of the eye, so the figure still
    // reads as one continuous star rather than five spikes.
    for (let i = 0; i < PENT; i++) {
      const a = rotP + ((i + 1) / PENT) * TAU + Math.PI / PENT;
      const px = cx + Math.cos(a) * R * 0.500;
      const py = cy + Math.sin(a) * R * 0.500;
      if (inEye(Math.cos(a) * 0.5, Math.sin(a) * 0.5)) continue;
      ctx.fillStyle = PALETTE[2 * 7 + 6];
      ctx.fillText("◇", px, py);
    }

    // the five vertices, on the ward itself; the top one burns
    for (let i = 0; i < PENT; i++) {
      const a = verts[i][2];
      const hot = i === 0;
      ctx.save();
      ctx.shadowColor = `rgba(255, 58, 40, ${hot ? 0.95 : 0.5})`;
      ctx.shadowBlur = (hot ? 16 : 8) + s.pulse * 18;
      ctx.fillStyle = PALETTE[(hot ? 4 : 3) * 7 + 6];
      ctx.fillText(hot ? "✦" : "◆", cx + verts[i][0], cy + verts[i][1]);
      ctx.restore();
    }

    // ── eye frame: the circles the eye sits inside ──
    drawDotArc(R * 0.748, cellW * 0.36, 3, 6, 0.8, 0, TAU);
    drawDotArc(R * 0.700, cellW * 1.5, 2, 5, 0.75, 0, TAU);

    // a ring of small marks just outside the eye frame
    const beadN = 40;
    for (let i = 0; i < beadN; i++) {
      const a = (i / beadN) * TAU - s.rotB * 0.12;
      ctx.fillStyle = i % 4 === 0 ? dimRgb(3, 5, 0.9) : dimRgb(1, 3, 0.85);
      ctx.fillText(i % 4 === 0 ? "·" : "∙", cx + Math.cos(a) * R * 0.728, cy + Math.sin(a) * R * 0.728);
    }

    // nodes on the eye frame, aligned with the star
    const NODES = 10;
    ctx.fillStyle = PALETTE[1 * 7 + 6];
    for (let i = 0; i < NODES; i++) {
      const a = rotP + (i / NODES) * TAU + Math.PI / NODES;
      ctx.fillText(i % 2 ? "◇" : "◆", snapX(cx + Math.cos(a) * R * 0.748), snapY(cy + Math.sin(a) * R * 0.748));
    }

    ctx.restore();
  }

  function drawEyeOutline(t, open) {
    if (!FLAGS.eye) return;
    const s = state;
    const EW = EYE_W;
    const lidShape = (u) => Math.pow(Math.max(0, 1 - u * u), EYE_POW);
    const ox = cx + s.gazeX * 0.16 * R;

    ctx.save();
    ctx.textAlign = "center";
    ctx.textBaseline = "middle";
    ctx.font = `400 ${fontSize}px "Cascadia Mono", "Cascadia Code", "JetBrains Mono", Consolas, monospace`;

    const span = EW * R;
    // Glyphs just touching, not overlapping: at 0.6 cells they merged into a
    // white hatched band instead of reading as one engraved lash line.
    const n = Math.max(26, Math.round((span * 2) / (cellW * 0.95)));
    const glow = 0.55 + 0.45 * Math.sin(t * 0.9);

    for (const side of [-1, 1]) {
      const h = side < 0 ? EYE_TOP : EYE_BOT;
      for (let i = 0; i <= n; i++) {
        const u = lerp(-0.97, 0.97, i / n);
        const shape = lidShape(u);
        const ev = side * h * shape * open;
        const gx = ox + u * EW * R;
        const gy = cy + ev * R;

        const u2 = Math.min(0.97, u + 0.02);
        const ev2 = side * h * lidShape(u2) * open;
        const slope = (ev2 - ev) / ((u2 - u) * EW);
        const glyph = open < 0.2 ? "─" : lineGlyph(1, slope * 1.15);

        const hot = Math.abs(u) > 0.82;
        ctx.fillStyle = hot
          ? dimRgb(2, 4, 0.4)
          : dimRgb(4, 5, 0.72 + glow * 0.22);
        ctx.fillText(glyph, gx, gy);
      }
    }

    // lashes along the upper lid
    if (open > 0.34) {
      for (let i = 0; i < 11; i++) {
        const u = lerp(-0.84, 0.84, i / 10);
        const shape = lidShape(u);
        const baseV = -EYE_TOP * shape * open;
        const len = (0.018 + 0.05 * shape) * open;
        const steps = Math.max(1, Math.round((len * R) / cellH));
        for (let k = 1; k <= steps; k++) {
          ctx.fillStyle = dimRgb(1, 4, (1 - k / (steps + 1)) * 0.42);
          const v = baseV - (k / steps) * len;
          ctx.fillText(
            k === steps ? "·" : lineGlyph(1, -0.6 - 0.3 * Math.abs(u)),
            ox + u * EW * R,
            cy + v * R
          );
        }
      }
    }

    ctx.globalAlpha = 1;
    ctx.restore();
  }

  function drawEyeRims(t, irisPx, open) {
    if (!FLAGS.eye) return;
    const s = state;
    if (open < 0.2) return;
    const ox = cx + s.gazeX * R;
    const oy = cy + s.gazeY * R;
    const pw = irisPx * 0.13;
    const ph = irisPx * 0.52;

    const clip = (gx, gy) => {
      const eu = (gx - cx) / R;
      const ev = (gy - cy) / R;
      if (Math.abs(eu) > EYE_W) return false;
      const uT = Math.abs(eu) / EYE_W;
      const shape = Math.pow(Math.max(0, 1 - uT * uT), EYE_POW);
      return ev > -EYE_TOP * shape * open + 0.008 && ev < EYE_BOT * shape * open - 0.008;
    };

    ctx.save();
    ctx.textAlign = "center";
    ctx.textBaseline = "middle";
    ctx.font = `400 ${fontSize}px "Cascadia Mono", "Cascadia Code", "JetBrains Mono", Consolas, monospace`;

    // continuous limbal ring
    const n = Math.max(24, Math.round((TAU * irisPx) / (cellW * 0.34)));
    for (let i = 0; i < n; i++) {
      const a = (i / n) * TAU + s.rotA * 0.02;
      const gx = ox + Math.cos(a) * irisPx * 0.985;
      const gy = oy + Math.sin(a) * irisPx * 0.985;
      if (!clip(gx, gy)) continue;
      const spark = i % 11 === 0;
      ctx.fillStyle = spark ? PALETTE[4 * 7 + 6] : dimRgb(3, 5, 0.55);
      ctx.fillText("·", gx, gy);
    }

    // radial spikes biting into the iris
    for (let i = 0; i < 14; i++) {
      const a = (i / 14) * TAU + 0.18;
      const len = 0.055 + 0.03 * ((i * 5) % 3);
      for (let k = 0; k < 4; k++) {
        const rr = (0.86 + (k / 4) * len) * irisPx;
        const gx = ox + Math.cos(a) * rr;
        const gy = oy + Math.sin(a) * rr;
        if (!clip(gx, gy)) continue;
        ctx.fillStyle = k === 0 ? PALETTE[3 * 7 + 6] : dimRgb(3, 4, 0.8 - k * 0.16);
        ctx.fillText("·", gx, gy);
      }
    }

    // slit pupil edge
    const dil = 1 + s.watch * 0.22 + s.stare * 0.1 + s.pulse * 0.06;
    const dilW = 1 + (dil - 1) * 2.2;
    const pw2 = irisPx * 0.115 * dilW;
    const ph2 = irisPx * 0.6 * (1 + (dil - 1) * 0.3);
    const m = Math.max(20, Math.round((TAU * Math.sqrt((pw2 * pw2 + ph2 * ph2) / 2)) / (cellW * 0.4)));
    for (let i = 0; i < m; i++) {
      const a = (i / m) * TAU;
      const gx = ox + Math.cos(a) * pw2;
      const gy = oy + Math.sin(a) * ph2;
      if (!clip(gx, gy)) continue;
      ctx.fillStyle = PALETTE[(i % 4 === 0 ? 4 : 3) * 7 + 6];
      ctx.fillText("·", gx, gy);
    }

    ctx.restore();
  }

  function drawArcText(t) {
    const text = "OCULUS · SANGUINIS · SIGILLUM";
    // Outside the rune channel: at 1.058R it landed on top of the alphabet, and
    // the halo orbit has to stay clear of it too.
    const rad = R * 1.1;
    const step = (fontSize * 0.8) / rad;
    const start = -Math.PI / 2 - (step * text.length) / 2;
    ctx.save();
    ctx.font = `400 ${Math.max(9, fontSize * 0.95)}px "Cascadia Mono", Consolas, monospace`;
    ctx.textAlign = "center";
    ctx.textBaseline = "middle";
    for (let i = 0; i < text.length; i++) {
      const ch = text[i];
      const a = start + step * i;
      const flick = 0.55 + 0.45 * Math.sin(t * 0.8 + i * 0.9);
      ctx.save();
      ctx.translate(cx + Math.cos(a) * rad, cy + Math.sin(a) * rad);
      ctx.rotate(a + Math.PI / 2);
      if (ch === "·") {
        ctx.fillStyle = "rgba(255, 116, 94, 0.48)";
      } else {
        ctx.fillStyle = `rgba(255, ${158 + Math.round(flick * 52)}, ${132 + Math.round(flick * 44)}, ${
          0.34 + flick * 0.28
        })`;
      }
      ctx.fillText(ch, 0, 0);
      ctx.restore();
    }
    ctx.restore();

    // end caps
    const capA = 0.019;
    ctx.fillStyle = "rgba(255, 96, 74, 0.5)";
    for (const side of [-1, 1]) {
      const a = -Math.PI / 2 + side * ((step * text.length) / 2 + capA * 3);
      const gx = cx + Math.cos(a) * rad;
      const gy = cy + Math.sin(a) * rad;
      ctx.fillText("·", gx, gy);
    }
  }

  function drawOrbiters(t) {
    const items = [
      { base: 0.6, speed: 0.19, r: 1.032, glyph: "✦", family: 4 },
      { base: 2.4, speed: -0.13, r: 1.032, glyph: "◆", family: 1 },
      { base: 4.4, speed: 0.24, r: 1.032, glyph: "✧", family: 3 },
    ];
    ctx.textAlign = "center";
    ctx.textBaseline = "middle";
    for (const it of items) {
      const a = it.base + t * it.speed + state.rotA * 0.2;
      const px = cx + Math.cos(a) * it.r * R;
      const py = cy + Math.sin(a) * it.r * R;
      const sx = Math.round((px - cellW * 0.5) / cellW) * cellW + cellW * 0.5;
      const sy = Math.round((py - cellH * 0.5) / cellH) * cellH + cellH * 0.5;
      ctx.save();
      ctx.shadowColor = "rgba(255, 60, 42, 0.9)";
      ctx.shadowBlur = 10 + state.pulse * 16;
      ctx.fillStyle = PALETTE[it.family * 7 + 6];
      ctx.font = `400 ${fontSize}px "Cascadia Mono", Consolas, monospace`;
      ctx.fillText(it.glyph, sx, sy);
      ctx.restore();
    }
  }

  function drawEmbers(t) {
    ctx.textAlign = "center";
    ctx.textBaseline = "middle";
    const font = `400 ${fontSize}px "Cascadia Mono", Consolas, monospace`;
    ctx.font = font;
    for (const em of state.embers) {
      const life = em.life / em.max;
      const fade = Math.sin(clamp(life, 0, 1) * Math.PI);
      if (fade <= 0.05) continue;
      const px = cx + (em.x + Math.sin(t * 0.8 + em.sway) * 0.03) * R;
      const py = cy + em.y * R;
      if (px < -cellW || px > W + cellW || py < -cellH || py > H + cellH) continue;
      // keep the eye clear of embers
      const eu = (px - cx) / R;
      const ev = (py - cy) / R;
      if (Math.abs(eu) < EYE_W + 0.025 && Math.abs(ev) < EYE_TOP + 0.08) {
        const uT = Math.abs(eu) / EYE_W;
        if (uT < 1) {
          const shape = Math.pow(Math.max(0, 1 - uT * uT), EYE_POW);
          if (ev > -EYE_TOP * shape - 0.035 && ev < EYE_BOT * shape + 0.035) continue;
        }
      }
      const level = clamp(Math.round(2 + fade * 3 + em.size), 1, 6);
      const family = em.glyph === "·" ? 1 : 3;
      ctx.fillStyle = PALETTE[family * 7 + level];
      const sx = Math.round((px - cellW * 0.5) / cellW) * cellW + cellW * 0.5;
      const sy = Math.round((py - cellH * 0.5) / cellH) * cellH + cellH * 0.5;
      ctx.fillText(em.glyph, sx, sy);
    }
  }

  /* ── Loop ────────────────────────────────────────────── */

  // A wallpaper is looked at far more often than it is played with. Resting on
  // the desktop it sips at 24 fps; the moment the cursor moves, the seal charges
  // or a pulse lands, it runs at the full 60. The governor keeps a slow machine
  // from paying for frames it cannot finish.
  const FPS_IDLE = 24;
  const FPS_BUSY = 60;
  const FPS_FLOOR = 24;
  // Windows "animation effects off" is a request, so honour it with a calmer
  // clock as well as the missing pulses.
  const FPS_IDLE_CALM = 15;
  const FPS_BUSY_CALM = 30;
  let fpsTarget = FPS_BUSY;
  let fpsCap = FPS_BUSY;
  let costEma = 0;
  let lastGovern = 0;

  function govern(now, costMs) {
    costEma = costEma === 0 ? costMs : costEma * 0.9 + costMs * 0.1;
    if (now - lastGovern < 1200) return;
    lastGovern = now;
    const budget = 1000 / fpsTarget;
    if (costEma > budget * 0.8 && fpsCap > FPS_FLOOR) {
      fpsCap = Math.max(FPS_FLOOR, fpsCap - 6);
    } else if (costEma < budget * 0.5 && fpsCap < FPS_BUSY) {
      fpsCap = Math.min(FPS_BUSY, fpsCap + 3);
    }
  }

  let last = performance.now();
  let lastDraw = last;
  let acc = 0;
  function frame(now) {
    requestAnimationFrame(frame);

    const s = state;
    const busy =
      !wallMode ||
      s.charging ||
      s.pulse > 0.02 ||
      s.shake > 0.4 ||
      s.time - s.lastMotion < 2.5;
    const want = Math.min(
      busy
        ? (reducedMotion ? FPS_BUSY_CALM : FPS_BUSY)
        : (reducedMotion ? FPS_IDLE_CALM : FPS_IDLE),
      fpsCap
    );
    if (want !== fpsTarget) {
      fpsTarget = want;
      stepMs = 1000 / want;
    }

    acc += now - last;
    last = now;
    if (acc < stepMs) return;
    acc -= stepMs;
    if (acc > stepMs) acc = stepMs; // recover after a stall without bursting
    const dt = Math.min(0.05, (now - lastDraw) / 1000);
    lastDraw = now;
    if (s.paused) return;
    const cost0 = performance.now();
    update(dt);
    draw();
    govern(now, performance.now() - cost0);
    beat();
  }

  window.addEventListener("resize", () => {
    resize();
  });

  resize();
  // warm up
  for (let i = 0; i < 8; i++) spawnEmber(true);
  if (host) {
    host.postMessage({ t: "ready", w: W, h: H, dpr: window.devicePixelRatio || 1, wallpaper: WALLPAPER });
  }
  requestAnimationFrame(frame);

  if (new URLSearchParams(location.search).has("debug")) {
    window.__seal = {
      state,
      flags: FLAGS,
      wallpaper: WALLPAPER,
      sealCache,
      get bakeMs() { return sealCache.bakeMs || 0; },
      get view() { return { cols, rows, cellW, cellH, R, cx, cy, W, H }; },
      get fps() { return fpsTarget; },
      set fps(v) { fpsCap = v; fpsTarget = v; stepMs = 1000 / v; costEma = 0; lastGovern = 0; },
      spawnWhisper,
      spawnDrip,
    };
  }
})();
