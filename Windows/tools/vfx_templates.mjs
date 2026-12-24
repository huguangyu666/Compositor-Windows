/**
 * Reusable pure procedural VFX WebScene HTML generators (zero raster artwork approximations).
 * Every template implements deterministic `window.renderFrame({ localFrame, localTime, width, height })`
 * using reverse-scan keyframe evaluation and strict frame clamping.
 */

const EVAL_KEYS_RUNTIME = `
function evalKeys(keys, f) {
  if (!keys || !keys.length) return {};
  if (f <= keys[0].f) return keys[0];
  const last = keys[keys.length - 1];
  if (f >= last.f) return last;
  for (let i = keys.length - 1; i >= 0; i--) {
    if (keys[i].f <= f) {
      const k0 = keys[i];
      const k1 = keys[Math.min(keys.length - 1, i + 1)];
      if (i === keys.length - 1 || k0.ease === 'hold' || k1.f <= k0.f) return k0;
      const u = Math.max(0, Math.min(1, (f - k0.f) / (k1.f - k0.f)));
      const amt = k0.ease === 'smooth' ? (u * u * (3 - 2 * u)) : u;
      const out = { f };
      for (const prop of Object.keys(k0)) {
        if (prop === 'f' || prop === 'ease') continue;
        const v0 = k0[prop], v1 = k1[prop];
        out[prop] = (typeof v0 === 'number' && typeof v1 === 'number') ? (v0 + (v1 - v0) * amt) : v0;
      }
      return out;
    }
  }
  return keys[0];
}
function mulberry32(seed) {
  let a = seed >>> 0;
  return function() {
    a |= 0; a = (a + 0x6D2B79F5) | 0;
    let t = Math.imul(a ^ (a >>> 15), 1 | a);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}
`;

function wrapCanvasHtml(drawBody, params = {}) {
  const cfg = JSON.stringify(params);
  return `<!doctype html>
<html>
<head><meta charset="utf-8"><style>
html,body,canvas{margin:0;padding:0;width:100%;height:100%;background:transparent;overflow:hidden;display:block}
</style></head>
<body>
<canvas id="c" width="1280" height="720"></canvas>
<script>
const CFG = ${cfg};
const canvas = document.getElementById('c');
const ctx = canvas.getContext('2d');
${EVAL_KEYS_RUNTIME}
window.renderFrame = function({ localFrame, localTime, width, height }) {
  const w = width || 1280, h = height || 720;
  if (canvas.width !== w || canvas.height !== h) { canvas.width = w; canvas.height = h; }
  const total = Math.max(1, CFG.totalFrames || 120);
  const rawF = Math.max(0, Math.min(total - 1, Math.round(localFrame || 0)));
  const holdsSet = Array.isArray(CFG.holdsLocal) ? new Set(CFG.holdsLocal.map(Number)) : null;
  let f = rawF;
  if (holdsSet && holdsSet.size) {
    while (f > 0 && holdsSet.has(f)) f--;
  }
  ctx.clearRect(0, 0, w, h);
  ${drawBody}
};
if (typeof window !== 'undefined') {
  const qs = new URLSearchParams(location.search);
  const lf = Number(qs.get('localFrame') || 0);
  window.renderFrame({ localFrame: Number.isFinite(lf) ? lf : 0, localTime: lf / 30, width: 1280, height: 720 });
}
</script>
</body>
</html>`;
}

export function renderVfxTemplate(templateName, params = {}) {
  switch (templateName) {
    case 'radial_speedlines':
      return wrapCanvasHtml(`
        const cx = (CFG.cx ?? 0.5) * w, cy = (CFG.cy ?? 0.5) * h;
        const count = CFG.count ?? 96;
        const color = CFG.color ?? 'rgba(255,255,255,0.85)';
        const accent = CFG.accentColor ?? 'rgba(255,32,32,0.55)';
        const mode = CFG.mode || 'radial';
        const innerR = (CFG.innerRadius ?? 0.22) * Math.min(w, h);
        const outerR = Math.hypot(w, h);
        const seedStep = Math.floor(f / Math.max(1, CFG.holdStep || 2));
        const rng = mulberry32((CFG.seed || 101) + seedStep * 997);
        const k = CFG.keys ? evalKeys(CFG.keys, f) : { intensity: CFG.intensity ?? 1.0 };
        const alphaScale = Math.max(0, Math.min(1.5, k.intensity ?? 1.0));
        if (alphaScale <= 0.01) return;
        ctx.save();
        ctx.globalAlpha = Math.min(1, alphaScale);
        if (mode === 'directional') {
          const ang = (CFG.angleDeg ?? 0) * Math.PI / 180;
          ctx.translate(w * 0.5, h * 0.5);
          ctx.rotate(ang);
          const span = Math.hypot(w, h);
          for (let i = 0; i < count; i++) {
            const yy = (rng() - 0.5) * span;
            const len = span * (0.35 + rng() * 0.65);
            const x0 = (rng() - 0.5) * span * 0.5;
            const th = 1 + rng() * (CFG.maxThickness ?? 10);
            const g = ctx.createLinearGradient(x0, yy, x0 + len, yy);
            const col = (i % 5 === 0) ? accent : color;
            g.addColorStop(0, 'rgba(0,0,0,0)');
            g.addColorStop(0.25, col);
            g.addColorStop(0.75, col);
            g.addColorStop(1, 'rgba(0,0,0,0)');
            ctx.fillStyle = g;
            ctx.fillRect(x0, yy - th * 0.5, len, th);
          }
        } else {
          for (let i = 0; i < count; i++) {
            const ang = (i / count) * Math.PI * 2 + (rng() - 0.5) * 0.04;
            const r0 = innerR * (0.75 + rng() * 0.55);
            const halfSpread = (0.004 + rng() * 0.012);
            ctx.fillStyle = (i % 5 === 0) ? accent : color;
            ctx.beginPath();
            ctx.moveTo(cx + Math.cos(ang) * r0, cy + Math.sin(ang) * r0);
            ctx.lineTo(cx + Math.cos(ang - halfSpread) * outerR, cy + Math.sin(ang - halfSpread) * outerR);
            ctx.lineTo(cx + Math.cos(ang + halfSpread) * outerR, cy + Math.sin(ang + halfSpread) * outerR);
            ctx.closePath();
            ctx.fill();
          }
        }
        ctx.restore();
      `, params);

    case 'laser_beam_glow':
      return wrapCanvasHtml(`
        const k = CFG.keys ? evalKeys(CFG.keys, f) : { intensity: CFG.intensity ?? 1.0 };
        const power = Math.max(0, Math.min(2.5, k.intensity ?? 1.0));
        if (power <= 0.01) return;
        const dxN = typeof k.dx === 'number' ? k.dx : 0;
        const dyN = typeof k.dy === 'number' ? k.dy : 0;
        const origins = CFG.origins || [[0.5, 0.5]];
        const coreColor = CFG.coreColor || '#ffffff';
        const glowColor = CFG.glowColor || 'rgba(255, 22, 22, 0.92)';
        const target = CFG.target || null;
        const rotRad = ((CFG.flareAngleDeg ?? 0) * Math.PI) / 180;
        const spikes = CFG.spikes ?? 4;
        for (const [oxN, oyN] of origins) {
          const ox = (oxN + dxN) * w, oy = (oyN + dyN) * h;
          const r = (CFG.radius || 85) * (0.55 + 0.5 * power);
          ctx.save();
          ctx.globalCompositeOperation = 'lighter';
          const grad = ctx.createRadialGradient(ox, oy, 1, ox, oy, r * 1.9);
          grad.addColorStop(0, coreColor);
          grad.addColorStop(0.18, glowColor);
          grad.addColorStop(0.55, 'rgba(235, 16, 16, 0.32)');
          grad.addColorStop(1, 'rgba(235, 0, 0, 0)');
          ctx.fillStyle = grad;
          ctx.beginPath(); ctx.arc(ox, oy, r * 1.9, 0, Math.PI * 2); ctx.fill();

          // Sharp razor diamond starburst spikes (classic 4-point lens/eye flare)
          const hLen = (CFG.flareWidth || 220) * power;
          const vLen = (CFG.spikeLength || r * 1.45) * power;
          const coreW = Math.max(2.5, (CFG.flareHeight || 10) * power * 0.6);
          ctx.save();
          ctx.translate(ox, oy);
          ctx.rotate(rotRad);
          for (let sIdx = 0; sIdx < spikes; sIdx++) {
            const len = (sIdx % 2 === 0) ? hLen : vLen;
            const ang = (sIdx * Math.PI * 2) / Math.max(2, spikes);
            ctx.save();
            ctx.rotate(ang);
            const sg = ctx.createLinearGradient(0, 0, len, 0);
            sg.addColorStop(0, coreColor);
            sg.addColorStop(0.28, glowColor);
            sg.addColorStop(1, 'rgba(255, 20, 20, 0)');
            ctx.fillStyle = sg;
            ctx.beginPath();
            ctx.moveTo(0, -coreW);
            ctx.lineTo(len, 0);
            ctx.lineTo(0, coreW);
            ctx.lineTo(-coreW * 0.5, 0);
            ctx.closePath();
            ctx.fill();
            ctx.restore();
          }
          ctx.restore();

          if (target) {
            const tx = target[0] * w, ty = target[1] * h;
            ctx.strokeStyle = glowColor;
            ctx.lineWidth = (CFG.beamWidth || 16) * power;
            ctx.beginPath(); ctx.moveTo(ox, oy); ctx.lineTo(tx, ty); ctx.stroke();
            ctx.strokeStyle = coreColor;
            ctx.lineWidth = (CFG.beamWidth || 16) * 0.38 * power;
            ctx.beginPath(); ctx.moveTo(ox, oy); ctx.lineTo(tx, ty); ctx.stroke();
          }
          ctx.restore();
        }
      `, params);

    case 'impact_flash':
      return wrapCanvasHtml(`
        const frames = new Set(CFG.flashFrames || []);
        if (!frames.has(f)) return;
        ctx.fillStyle = CFG.color || 'rgba(255, 255, 255, 0.92)';
        ctx.fillRect(0, 0, w, h);
      `, params);

    case 'diagonal_wipe':
      return wrapCanvasHtml(`
        const startF = CFG.startFrame ?? 0;
        const endF = Math.max(startF + 1, CFG.endFrame ?? total);
        const u = Math.max(0, Math.min(1, (f - startF) / (endF - startF)));
        if (u <= 0) return;
        const angle = (CFG.angleDeg ?? -25) * Math.PI / 180;
        const strips = CFG.strips ?? 7;
        const colors = CFG.colors || ['#c91418', '#0e0e10', '#f5f2eb'];
        ctx.save();
        ctx.translate(w * 0.5, h * 0.5);
        ctx.rotate(angle);
        const spanW = w * 1.8, spanH = h * 1.8;
        const sw = spanW / strips;
        for (let i = 0; i < strips; i++) {
          const delay = (i / Math.max(1, strips - 1)) * 0.35;
          const p = Math.max(0, Math.min(1, (u - delay) / Math.max(0.05, 1 - delay)));
          if (p <= 0) continue;
          ctx.fillStyle = colors[i % colors.length];
          const x = -spanW * 0.5 + i * sw;
          const coverH = spanH * p;
          ctx.fillRect(x - 1, -spanH * 0.5, sw + 2, coverH);
        }
        ctx.restore();
      `, params);

    case 'chromatic_glitch':
      return wrapCanvasHtml(`
        const k = CFG.keys ? evalKeys(CFG.keys, f) : { amount: CFG.amount ?? 1.0 };
        const amt = Math.max(0, k.amount ?? 1.0);
        if (amt <= 0.01) return;
        const rng = mulberry32((CFG.seed || 777) + f * 31);
        const mode = CFG.mode || 'edge-split';
        ctx.save();
        if (mode === 'edge-split') {
          ctx.globalCompositeOperation = 'lighter';
          const shift = (CFG.shiftPx ?? 18) * amt;
          const rad = Math.min(w, h) * 0.52;
          for (const [dx, col] of [[-shift, 'rgba(0,210,255,0.22)'], [shift, 'rgba(255,20,70,0.24)']]) {
            const g = ctx.createRadialGradient(w * 0.5 + dx, h * 0.5, rad * 0.25, w * 0.5 + dx, h * 0.5, rad * 1.15);
            g.addColorStop(0, 'rgba(0,0,0,0)');
            g.addColorStop(0.55, col);
            g.addColorStop(1, 'rgba(0,0,0,0)');
            ctx.fillStyle = g;
            ctx.fillRect(0, 0, w, h);
          }
        }
        const bars = Math.round((CFG.bars || 12) * Math.min(2, amt));
        ctx.globalCompositeOperation = 'lighter';
        for (let i = 0; i < bars; i++) {
          const y = rng() * h;
          const bh = 1.5 + rng() * 5.0 * amt;
          const x = rng() * w * 0.25;
          const bw = w * (0.4 + rng() * 0.6);
          const lg = ctx.createLinearGradient(x, y, x + bw, y);
          const base = i % 3 === 0 ? 'rgba(255,24,64,0.22)' : i % 3 === 1 ? 'rgba(0,220,255,0.20)' : 'rgba(255,255,255,0.16)';
          lg.addColorStop(0, 'rgba(0,0,0,0)');
          lg.addColorStop(0.25, base);
          lg.addColorStop(0.75, base);
          lg.addColorStop(1, 'rgba(0,0,0,0)');
          ctx.fillStyle = lg;
          ctx.fillRect(x, y, bw, bh);
        }
        ctx.restore();
      `, params);

    case 'color_wash_wipe':
      return wrapCanvasHtml(`
        const k = CFG.keys ? evalKeys(CFG.keys, f) : { progress: CFG.progress ?? (f / Math.max(1, total - 1)), opacity: CFG.opacity ?? 1.0 };
        const p = Math.max(0, Math.min(1, k.progress ?? 0));
        const op = Math.max(0, Math.min(1, k.opacity ?? 1.0));
        if (op <= 0.01) return;
        const fromCol = CFG.fromColor || '#c8102e';
        const toCol = CFG.toColor || 'rgba(0,0,0,0)';
        const mode = CFG.mode || 'hard-edge-x';
        ctx.save();
        ctx.globalAlpha = op;
        if (mode === 'hard-edge-x') {
          const splitX = w * p;
          if (splitX > 0.5) {
            ctx.fillStyle = fromCol;
            ctx.fillRect(0, 0, splitX, h);
          }
          if (toCol !== 'rgba(0,0,0,0)' && splitX < w - 0.5) {
            ctx.fillStyle = toCol;
            ctx.fillRect(splitX, 0, w - splitX, h);
          }
        } else if (mode === 'radial-bloom') {
          const cx = (CFG.cx ?? 0.5) * w, cy = (CFG.cy ?? 0.5) * h;
          const r = Math.hypot(w, h) * Math.max(0.05, p);
          const g = ctx.createRadialGradient(cx, cy, r * 0.12, cx, cy, r);
          g.addColorStop(0, fromCol);
          g.addColorStop(1, toCol);
          ctx.fillStyle = g;
          ctx.fillRect(0, 0, w, h);
        } else {
          ctx.fillStyle = fromCol;
          ctx.fillRect(0, 0, w, h);
        }
        ctx.restore();
      `, params);

    case 'splatter_burst':
      return wrapCanvasHtml(`
        const k = CFG.keys ? evalKeys(CFG.keys, f) : { progress: CFG.progress ?? 1.0, opacity: CFG.opacity ?? 1.0 };
        const p = Math.max(0, Math.min(1.5, k.progress ?? 1.0));
        const op = Math.max(0, Math.min(1, k.opacity ?? 1.0));
        if (p <= 0.01 || op <= 0.01) return;
        const cx = (CFG.cx ?? 0.5) * w, cy = (CFG.cy ?? 0.5) * h;
        const rng = mulberry32((CFG.seed || 404) + Math.floor(f / Math.max(1, CFG.holdStep || 2)) * 97);
        const count = CFG.count ?? 42;
        const color = CFG.color || '#d61422';
        ctx.save();
        ctx.globalAlpha = op;
        ctx.fillStyle = color;
        for (let i = 0; i < count; i++) {
          const ang = rng() * Math.PI * 2;
          const dist = (0.04 + rng() * 0.55) * Math.hypot(w, h) * p;
          const x = cx + Math.cos(ang) * dist;
          const y = cy + Math.sin(ang) * dist;
          const len = (14 + rng() * 90) * Math.min(1.2, p);
          const wid = 3 + rng() * 16;
          ctx.save();
          ctx.translate(x, y);
          ctx.rotate(ang);
          ctx.beginPath();
          ctx.ellipse(0, 0, len, wid * 0.45, 0, 0, Math.PI * 2);
          ctx.fill();
          ctx.restore();
        }
        ctx.restore();
      `, params);

    case 'ember_sparks':
      return wrapCanvasHtml(`
        const count = CFG.count ?? 65;
        const rng = mulberry32(CFG.seed || 303);
        const color = CFG.color || 'rgba(255, 110, 30, 0.92)';
        const glow = CFG.glowColor || 'rgba(255, 30, 10, 0.45)';
        ctx.save();
        ctx.globalCompositeOperation = 'lighter';
        for (let i = 0; i < count; i++) {
          const bx = rng() * w;
          const by = rng() * h;
          const vx = (rng() - 0.5) * 22;
          const vy = -6 - rng() * 26;
          const x = ((bx + vx * f) % w + w) % w;
          const y = ((by + vy * f) % h + h) % h;
          const rad = 1.5 + rng() * 4.2;
          ctx.fillStyle = glow;
          ctx.beginPath(); ctx.arc(x, y, rad * 2.2, 0, Math.PI * 2); ctx.fill();
          ctx.fillStyle = color;
          ctx.beginPath(); ctx.arc(x, y, rad, 0, Math.PI * 2); ctx.fill();
        }
        ctx.restore();
      `, params);

    default:
      throw new Error(`Unknown VFX template: ${templateName}`);
  }
}
