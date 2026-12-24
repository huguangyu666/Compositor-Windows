/**
 * Hybrid multi-layer & WebScene shot builder for Compositor MCP.
 * Supports building modular .comp shots across parallel Compositor.App editors
 * from declarative JSON specs (PNG cutouts, text, creative effects, element motion
 * effects, hold-gated keyframes, puppet pins, and procedural VFX WebScenes).
 */

import { spawn } from 'node:child_process';
import { createHash } from 'node:crypto';
import { existsSync, readFileSync } from 'node:fs';
import { access, mkdir, readFile, rm } from 'node:fs/promises';
import { basename, dirname, isAbsolute, resolve } from 'node:path';
import { createInterface } from 'node:readline';
import { setTimeout as delay } from 'node:timers/promises';
import { pathToFileURL } from 'node:url';
import { renderVfxTemplate } from './vfx_templates.mjs';

export class CompositorMcpClient {
  constructor(mcpExePath, appPid) {
    this.mcpExePath = resolve(mcpExePath);
    this.appPid = Number(appPid);
    this.server = spawn(this.mcpExePath, [], { stdio: ['pipe', 'pipe', 'inherit'], windowsHide: true });
    this.waiting = new Map();
    this.reqSeq = 0;
    this.ownerToken = null;

    const failAll = err => {
      for (const w of this.waiting.values()) w.reject(err);
      this.waiting.clear();
    };
    this.server.on('error', failAll);
    this.server.on('exit', code => failAll(Error(`Compositor.Mcp exited with code ${code}`)));
    createInterface({ input: this.server.stdout }).on('line', line => {
      if (!line.trim()) return;
      let msg;
      try {
        msg = JSON.parse(line);
      } catch {
        return;
      }
      this.waiting.get(msg.id)?.resolve(msg);
    });
  }

  close() {
    try {
      this.server.kill();
    } catch {
      // ignore exit races
    }
  }

  async rpc(method, params, timeoutMs = 240_000) {
    const id = ++this.reqSeq;
    let timer;
    try {
      return await new Promise((resolveFn, rejectFn) => {
        this.waiting.set(id, { resolve: resolveFn, reject: rejectFn });
        timer = setTimeout(() => rejectFn(Error(`MCP timeout (${timeoutMs}ms) on ${params?.name ?? method}`)), timeoutMs);
        this.server.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
      });
    } finally {
      clearTimeout(timer);
      this.waiting.delete(id);
    }
  }

  async call(name, args = {}, timeoutMs = 240_000) {
    const res = await this.rpc('tools/call', { name, arguments: { appPid: this.appPid, ...args } }, timeoutMs);
    if (res.error) throw Error(`${name} RPC error: ${JSON.stringify(res.error)}`);
    const r = res.result;
    if (!r || r.isError) {
      const detail = r?.content?.map(c => c.text).join('\n') ?? 'unknown error';
      throw Error(`${name}: ${detail}`);
    }
    return JSON.parse(r.content.find(c => c.type === 'text').text);
  }

  async readyState() {
    let lastErr;
    for (let i = 0; i < 80; i++) {
      try {
        const s = await this.call('editor_state');
        if (!s.busy) return s;
      } catch (e) {
        lastErr = e;
      }
      await delay(120);
    }
    throw Error(`Editor ${this.appPid} stayed busy/unreachable`, { cause: lastErr });
  }

  async edit(name, args = {}, timeoutMs = 240_000) {
    const s = await this.readyState();
    if (this.ownerToken && s.documentToken !== this.ownerToken) {
      throw Error(`Unexpected document switch on PID ${this.appPid}: ${this.ownerToken} -> ${s.documentToken}`);
    }
    return this.call(name, { ...args, documentToken: s.documentToken, revision: s.revision }, timeoutMs);
  }

  async batch(commands) {
    for (let i = 0; i < commands.length; i += 32) {
      await this.edit('editor_batch', { commands: commands.slice(i, i + 32) });
    }
  }

  async newSequence({ width, height, fps, durationFrames, loop = false }) {
    this.ownerToken = null;
    const prev = await this.readyState();
    const res = await this.call('editor_library', {
      operation: 'newSequence',
      width,
      height,
      documentToken: prev.documentToken,
      revision: prev.revision,
    });
    this.ownerToken = res.state.documentToken;
    const initialIds = (res.state.layers || []).map(l => l.id);
    for (const id of initialIds) {
      await this.edit('editor_layer_delete', { layerId: id });
    }
    await this.edit('editor_timeline', { operation: 'settings', framesPerSecond: fps, durationFrames, loop });
    await this.edit('editor_timeline', { operation: 'preview', enabled: false });
    return this.readyState();
  }
}

export async function waitForFile(path, timeoutMs = 180_000) {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    try {
      await access(path);
      return;
    } catch {
      await delay(250);
    }
  }
  throw Error(`Timed out waiting for file: ${path}`);
}

export async function substituteAssets(html, assets, rootDir) {
  let out = html;
  for (const [label, relPath] of Object.entries(assets || {})) {
    const token = `[[ASSET:${label}]]`;
    if (!out.includes(token)) continue;
    const assetPath = isAbsolute(relPath) ? relPath : resolve(rootDir, relPath);
    const bytes = await readFile(assetPath);
    const ext = assetPath.toLowerCase().endsWith('.png') ? 'image/png' : 'image/webp';
    out = out.replaceAll(token, `data:${ext};base64,${bytes.toString('base64')}`);
  }
  if (Buffer.byteLength(out, 'utf8') > 256 * 1024) {
    throw Error(`Scene source exceeds 256 KiB after asset substitution`);
  }
  return out;
}

export function resolveKeyframeValues(values, createdLayer) {
  if (!values || typeof values !== 'object') return values;
  const out = { ...values };
  if (typeof out.scale === 'number') {
    if (out.scaleX === undefined) out.scaleX = out.scale;
    if (out.scaleY === undefined) out.scaleY = out.scale;
    delete out.scale;
  }
  if (typeof out.rot === 'number') {
    if (out.rotation === undefined) out.rotation = out.rot;
    delete out.rot;
  }
  for (const [alias, canonical] of [
    ['pitch', 'rotateX'],
    ['tiltX', 'rotateX'],
    ['yaw', 'rotateY'],
    ['tiltY', 'rotateY'],
    ['focalLength', 'perspective'],
  ]) {
    if (typeof out[alias] === 'number') {
      if (out[canonical] === undefined) out[canonical] = out[alias];
      delete out[alias];
    }
  }
  if ('offsetX' in out || 'offsetY' in out) {
    const baseCx = (createdLayer?.x ?? 0) + (createdLayer?.width ?? 0) / 2;
    const baseCy = (createdLayer?.y ?? 0) + (createdLayer?.height ?? 0) / 2;
    if (typeof out.offsetX === 'number') {
      out.positionX = Math.round((baseCx + out.offsetX) * 1000) / 1000;
      delete out.offsetX;
    }
    if (typeof out.offsetY === 'number') {
      out.positionY = Math.round((baseCy + out.offsetY) * 1000) / 1000;
      delete out.offsetY;
    }
  }
  return out;
}

function flattenLayers(layers) {
  const out = [];
  for (const layer of layers || []) {
    out.push(layer);
    if (Array.isArray(layer.children) && layer.children.length) {
      out.push(...flattenLayers(layer.children));
    }
  }
  return out;
}

export function snapHoldBoundaries(shot) {
  const holds = new Set((shot.holdsLocal || []).map(Number));
  const total = Number(shot.frames || 0);
  if (!holds.size || total <= 1 || !Array.isArray(shot.layers)) return [];

  const nearestFree = (value) => {
    if (!holds.has(value)) return value;
    for (let d = 1; d <= total; d++) {
      for (const cand of [value + d, value - d]) {
        if (cand > 0 && cand < total && !holds.has(cand)) return cand;
      }
    }
    return value;
  };

  const snappedByBoundary = new Map();
  for (const layer of flattenLayers(shot.layers)) {
    if (layer.enforceHoldGate === false || layer.kind === 'Invert') continue;
    for (const key of ['inFrame', 'outFrame']) {
      if (layer[key] === undefined) continue;
      const v = Number(layer[key]);
      if (v > 0 && v < total && holds.has(v)) {
        if (!snappedByBoundary.has(v)) snappedByBoundary.set(v, nearestFree(v));
      }
    }
  }

  const notes = [];
  for (const layer of flattenLayers(shot.layers)) {
    if (layer.enforceHoldGate === false || layer.kind === 'Invert') continue;
    const origIn = layer.inFrame === undefined ? 0 : Number(layer.inFrame);
    const origOut = layer.outFrame === undefined ? total : Number(layer.outFrame);
    const nextIn = snappedByBoundary.has(origIn) ? snappedByBoundary.get(origIn) : origIn;
    const nextOut = snappedByBoundary.has(origOut) ? snappedByBoundary.get(origOut) : origOut;
    if (nextIn !== origIn && nextIn < nextOut) {
      layer.inFrame = nextIn;
      notes.push(`${layer.name || layer.type}:inFrame ${origIn}->${nextIn}`);
    }
    if (nextOut !== origOut && (layer.inFrame ?? 0) < nextOut) {
      layer.outFrame = nextOut;
      notes.push(`${layer.name || layer.type}:outFrame ${origOut}->${nextOut}`);
    }
  }
  return notes;
}

const HOLD_GUARDED_PROPS = [
  'positionX', 'positionY', 'offsetX', 'offsetY',
  'scaleX', 'scaleY', 'scale',
  'rotation', 'rot', 'rotateX', 'rotateY', 'pitch', 'yaw', 'tiltX', 'tiltY', 'perspective',
  'opacity', 'effectAmount',
];

export function validateHoldGate(shot) {
  const holds = new Set((shot.holdsLocal || []).map(Number));
  const total = Number(shot.frames || 0);
  if (!holds.size || !Array.isArray(shot.layers)) return;
  for (const layer of flattenLayers(shot.layers)) {
    if (layer.enforceHoldGate === false || layer.kind === 'Invert') continue;
    if (total > 0) {
      for (const boundKey of ['inFrame', 'outFrame']) {
        if (layer[boundKey] === undefined) continue;
        const boundVal = Number(layer[boundKey]);
        if (boundVal > 0 && boundVal < total && holds.has(boundVal)) {
          throw Error(`${shot.name || shot.shotId} layer "${layer.name}" has ${boundKey}=${boundVal} on held frame ${boundVal}`);
        }
      }
    }
    const inF = layer.inFrame ?? 0;
    const outF = layer.outFrame ?? total;
    if (layer.kind === 'CameraShake' || layer.motionEffects?.shake) {
      for (const h of holds) {
        if (h >= inF && (total <= 0 || h < outF)) {
          throw Error(`${shot.name || shot.shotId} layer "${layer.name}" runs camera shake across held frame ${h}`);
        }
      }
    }
    if (layer.type === 'adjustment' && !Array.isArray(layer.keyframes)) continue;
    const kfs = [...(layer.keyframes || [])].sort((a, b) => a.frame - b.frame);
    for (let i = 1; i < kfs.length; i++) {
      const prev = kfs[i - 1], curr = kfs[i];
      if (holds.has(curr.frame)) {
        for (const prop of HOLD_GUARDED_PROPS) {
          const pv = prev.values?.[prop];
          const cv = curr.values?.[prop];
          if (typeof pv === 'number' && typeof cv === 'number' && Math.abs(cv - pv) > 1e-3) {
            throw Error(`${shot.name || shot.shotId} layer "${layer.name}" mutates ${prop} on held frame ${curr.frame}`);
          }
        }
      }
      const interp = prev.interpolation || 'linear';
      if (interp !== 'hold' && curr.frame > prev.frame) {
        for (const h of holds) {
          if (h >= inF && (total <= 0 || h < outF) && h > prev.frame && h <= curr.frame) {
            for (const prop of HOLD_GUARDED_PROPS) {
              const pv = prev.values?.[prop];
              const cv = curr.values?.[prop];
              if (typeof pv === 'number' && typeof cv === 'number' && Math.abs(cv - pv) > 1e-3) {
                throw Error(
                  `${shot.name || shot.shotId} layer "${layer.name}" interpolates (${interp}) ${prop} across held frame ${h}`
                );
              }
            }
          }
        }
      }
    }
  }
}

function findCreatedLayer(state, targetName, fallbackIdx = -1) {
  if (state.selectedLayerIds?.length) {
    const byId = state.layers.find(l => l.id === state.selectedLayerIds[0]);
    if (byId) return byId;
  }
  if (targetName) {
    const matches = state.layers.filter(l => l.name === targetName);
    if (matches.length) return matches[matches.length - 1];
  }
  return state.layers.at(fallbackIdx);
}

function buildTextArgs(layer, dx = 0, dy = 0, colorOverride = null) {
  const textArgs = {
    content: String(layer.content ?? ''),
    fontName: layer.fontName || 'Impact',
    fontSize: layer.fontSize ?? 72,
    x: (layer.x ?? 100) + dx,
    y: (layer.y ?? 100) + dy,
    alignment: layer.alignment || 'Center',
    color: colorOverride || layer.color || [0.9, 0.1, 0.1],
  };
  if (typeof layer.tracking === 'number') textArgs.tracking = layer.tracking;
  if (typeof layer.leading === 'number') textArgs.leading = layer.leading;
  if (typeof layer.boxWidth === 'number') textArgs.boxWidth = layer.boxWidth;
  if (typeof layer.boxHeight === 'number') textArgs.boxHeight = layer.boxHeight;
  return textArgs;
}

function queueClipAndKeyframes(batchCommands, layerId, layer, totalFrames, createdLayer, shiftX = 0, shiftY = 0) {
  const inF = layer.inFrame ?? 0;
  const outF = layer.outFrame ?? totalFrames;
  if (inF > 0 || outF < totalFrames || Array.isArray(layer.keyframes)) {
    batchCommands.push({
      tool: 'editor_timeline',
      arguments: { operation: 'clip', layerId, inFrame: inF, outFrame: outF },
    });
  }
  for (const kf of layer.keyframes || []) {
    const resolved = resolveKeyframeValues(kf.values, createdLayer);
    if (shiftX && typeof resolved?.positionX === 'number') resolved.positionX += shiftX;
    if (shiftY && typeof resolved?.positionY === 'number') resolved.positionY += shiftY;
    batchCommands.push({
      tool: 'editor_timeline',
      arguments: {
        operation: 'keyframe',
        layerId,
        frame: kf.frame,
        values: resolved,
        interpolation: kf.interpolation || 'hold',
      },
    });
  }
}

async function createShotLayer(client, batchCommands, layer, ctx) {
  const { rootDir, assets, width, height, totalFrames, holdsLocal } = ctx;
  let createdLayer;

  if (layer.type === 'group') {
    const childLayers = Array.isArray(layer.children) ? layer.children : [];
    if (!childLayers.length) {
      throw Error(`Group layer "${layer.name || 'Group'}" must specify non-empty children[]`);
    }
    const childIds = [];
    for (const child of childLayers) {
      const createdChild = await createShotLayer(client, batchCommands, child, ctx);
      childIds.push(createdChild.id);
    }
    await client.edit('editor_layout', {
      operation: 'group',
      layerIds: childIds,
      ...(layer.name ? { name: layer.name } : {}),
    });
    createdLayer = findCreatedLayer(await client.readyState(), layer.name);
  } else if (layer.type === 'image') {
    const imgPath = isAbsolute(layer.path) ? layer.path : resolve(rootDir, layer.path);
    const isForegroundCutout =
      layer.role === 'foreground' ||
      layer.role === 'cutout' ||
      layer.tightBounds != null ||
      /_(?:L0[1-9]|fg|cut|trim)(?:_trim)?(?:\.|$)/i.test(String(layer.path || layer.name || ''));
    const args = { path: imgPath, name: layer.name || 'Image', trim: layer.trim ?? isForegroundCutout };
    const tb = layer.tightBounds;
    if (typeof layer.x === 'number') args.x = layer.x;
    else if (typeof tb?.x === 'number') args.x = tb.x;
    if (typeof layer.y === 'number') args.y = layer.y;
    else if (typeof tb?.y === 'number') args.y = tb.y;
    if (typeof layer.width === 'number') args.width = layer.width;
    else if (typeof tb?.width === 'number') args.width = tb.width;
    if (typeof layer.height === 'number') args.height = layer.height;
    else if (typeof tb?.height === 'number') args.height = tb.height;
    await client.edit('editor_layer_import', args);
    createdLayer = findCreatedLayer(await client.readyState(), layer.name);
  } else if (layer.type === 'svg') {
    if (Boolean(layer.svg) === Boolean(layer.path)) {
      throw Error(`SVG layer "${layer.name || 'SVG'}" must supply exactly one of svg or path`);
    }
    const svgArgs = {
      width: Math.max(1, Math.round(layer.width ?? width)),
      height: Math.max(1, Math.round(layer.height ?? height)),
      trim: layer.trim ?? true,
    };
    if (layer.svg) svgArgs.svg = layer.svg;
    else svgArgs.path = isAbsolute(layer.path) ? layer.path : resolve(rootDir, layer.path);
    if (layer.name) svgArgs.name = layer.name;
    if (typeof layer.x === 'number') svgArgs.x = layer.x;
    if (typeof layer.y === 'number') svgArgs.y = layer.y;
    await client.edit('editor_layer_import_svg', svgArgs);
    createdLayer = findCreatedLayer(await client.readyState(), layer.name || 'SVG');
  } else if (layer.type === 'text') {
    if (layer.dropShadow) {
      const ds = typeof layer.dropShadow === 'object' ? layer.dropShadow : {};
      const dx = ds.offsetX ?? 2;
      const dy = ds.offsetY ?? 2;
      const shadowColor = ds.color || [0.02, 0.02, 0.02];
      await client.edit('editor_text', buildTextArgs(layer, dx, dy, shadowColor));
      const shadowLayer = findCreatedLayer(await client.readyState());
      if (shadowLayer) {
        const sName = `${layer.name || 'Text'}_shadow`;
        await client.edit('editor_layer_rename', { layerId: shadowLayer.id, name: sName });
        const shadowOpacity = typeof ds.opacity === 'number' ? ds.opacity : 0.9;
        await client.edit('editor_layer_opacity', { layerId: shadowLayer.id, opacity: shadowOpacity });
        queueClipAndKeyframes(batchCommands, shadowLayer.id, layer, totalFrames, shadowLayer, dx, dy);
      }
    }
    await client.edit('editor_text', buildTextArgs(layer));
    createdLayer = findCreatedLayer(await client.readyState());
    if (layer.name && createdLayer) {
      await client.edit('editor_layer_rename', { layerId: createdLayer.id, name: layer.name });
    }
  } else if (layer.type === 'adjustment') {
    const adjArgs = { kind: layer.kind };
    if (layer.settings) adjArgs.settings = layer.settings;
    await client.edit('editor_adjustment', adjArgs);
    createdLayer = findCreatedLayer(await client.readyState());
    if (layer.name && createdLayer) {
      await client.edit('editor_layer_rename', { layerId: createdLayer.id, name: layer.name });
    }
  } else if (layer.type === 'web_scene' || layer.type === 'vfx_template') {
    let rawHtml;
    if (layer.type === 'vfx_template') {
      rawHtml = renderVfxTemplate(layer.template, {
        totalFrames,
        ...(Array.isArray(holdsLocal) && holdsLocal.length ? { holdsLocal } : {}),
        ...(layer.params || {}),
      });
    } else {
      const srcPath = isAbsolute(layer.source) ? layer.source : resolve(rootDir, layer.source);
      rawHtml = await readFile(srcPath, 'utf8');
    }
    const html = await substituteAssets(rawHtml, assets, rootDir);
    await client.edit('editor_web_scene', {
      operation: 'create',
      name: layer.name || (layer.template || 'VFX'),
      width: layer.width ?? width,
      height: layer.height ?? height,
      html,
    });
    createdLayer = findCreatedLayer(await client.readyState(), layer.name || layer.template);
  } else {
    throw Error(`Unsupported layer type: ${layer.type}`);
  }

  if (!createdLayer) throw Error(`Failed to resolve created layer for "${layer.name || layer.type}"`);
  const layerId = createdLayer.id;

  if (layer.maskColor && Array.isArray(layer.maskColor.colors) && layer.maskColor.colors.length >= 3 && layer.type !== 'group' && layer.type !== 'adjustment') {
    const maskArgs = { layerId, colors: layer.maskColor.colors.map(Number) };
    if (typeof layer.maskColor.fuzziness === 'number') maskArgs.fuzziness = Math.round(layer.maskColor.fuzziness);
    await client.edit('editor_mask_color', maskArgs);
  }
  if (layer.blendMode && layer.type !== 'group') {
    await client.edit('editor_layer_blend', { layerId, blendMode: layer.blendMode });
  }
  if (typeof layer.opacity === 'number') {
    await client.edit('editor_layer_opacity', { layerId, opacity: layer.opacity });
  }
  if (layer.type !== 'group') {
    if (layer.motionEffects?.shake) {
      await client.edit('editor_motion_effects', {
        operation: 'set',
        layerId,
        effect: 'shake',
        settings: layer.motionEffects.shake,
      });
    }
    if (layer.motionEffects?.trail) {
      await client.edit('editor_motion_effects', {
        operation: 'set',
        layerId,
        effect: 'trail',
        settings: layer.motionEffects.trail,
      });
    }
  }

  queueClipAndKeyframes(batchCommands, layerId, layer, totalFrames, createdLayer);
  return createdLayer;
}

export function summarizeLayerMotionDelta(layer) {
  const kfs = [...(layer.keyframes || [])].sort((a, b) => a.frame - b.frame);
  const readVal = (vals, key, alt = null, fallback = 0) => {
    const v = vals?.[key] ?? (alt ? vals?.[alt] : undefined);
    return typeof v === 'number' ? v : fallback;
  };
  const sxVals = [];
  const syVals = [];
  for (const kf of kfs) {
    const v = kf.values || {};
    if (typeof v.scaleX === 'number') sxVals.push(v.scaleX);
    else if (typeof v.scale === 'number') sxVals.push(v.scale);
    if (typeof v.scaleY === 'number') syVals.push(v.scaleY);
    else if (typeof v.scale === 'number') syVals.push(v.scale);
  }
  const allScales = [...sxVals, ...syVals];
  const minScale = allScales.length ? Math.min(...allScales) : 1;
  const maxScale = allScales.length ? Math.max(...allScales) : 1;
  if (kfs.length < 2) {
    return { dx: 0, dy: 0, travel: 0, dScale: 0, scaleSpan: 0, minScale, maxScale, dRot: 0, dRx: 0, dRy: 0 };
  }
  const first = kfs[0].values || {};
  const last = kfs[kfs.length - 1].values || {};
  const x0 = readVal(first, 'offsetX', 'positionX', 0);
  const x1 = readVal(last, 'offsetX', 'positionX', x0);
  const y0 = readVal(first, 'offsetY', 'positionY', 0);
  const y1 = readVal(last, 'offsetY', 'positionY', y0);
  let travel = Math.hypot(x1 - x0, y1 - y0);
  let minRot = readVal(first, 'rotation', 'rot', 0);
  let maxRot = minRot;
  let minRx = readVal(first, 'rotateX', 'pitch', 0);
  let maxRx = minRx;
  let minRy = readVal(first, 'rotateY', 'yaw', 0);
  let maxRy = minRy;
  let px = x0, py = y0;
  for (let i = 1; i < kfs.length; i++) {
    const v = kfs[i].values || {};
    const nx = readVal(v, 'offsetX', 'positionX', px);
    const ny = readVal(v, 'offsetY', 'positionY', py);
    travel += Math.hypot(nx - px, ny - py) * 0.5;
    px = nx;
    py = ny;
    const rt = readVal(v, 'rotation', 'rot', 0);
    const rx = readVal(v, 'rotateX', 'pitch', 0);
    const ry = readVal(v, 'rotateY', 'yaw', 0);
    minRot = Math.min(minRot, rt); maxRot = Math.max(maxRot, rt);
    minRx = Math.min(minRx, rx); maxRx = Math.max(maxRx, rx);
    minRy = Math.min(minRy, ry); maxRy = Math.max(maxRy, ry);
  }
  const axisDelta = (vals) => (vals.length >= 2 ? (vals[vals.length - 1] - vals[0]) || (Math.max(...vals) - Math.min(...vals)) : 0);
  const dScaleX = axisDelta(sxVals);
  const dScaleY = axisDelta(syVals);
  const dScale = Math.abs(dScaleX) >= Math.abs(dScaleY) ? dScaleX : dScaleY;
  const r0 = readVal(first, 'rotation', 'rot', 0);
  const r1 = readVal(last, 'rotation', 'rot', r0);
  const rx0 = readVal(first, 'rotateX', 'pitch', 0);
  const rx1 = readVal(last, 'rotateX', 'pitch', rx0);
  const ry0 = readVal(first, 'rotateY', 'yaw', 0);
  const ry1 = readVal(last, 'rotateY', 'yaw', ry0);
  return {
    dx: x1 - x0,
    dy: y1 - y0,
    travel,
    dScale,
    scaleSpan: maxScale - minScale,
    minScale,
    maxScale,
    dRot: (r1 - r0) || (maxRot - minRot),
    dRx: (rx1 - rx0) || (maxRx - minRx),
    dRy: (ry1 - ry0) || (maxRy - minRy),
  };
}

export function validateCanvasCoverage(shot, canvasW = 1280, canvasH = 720) {
  const warnings = [];
  if (!Array.isArray(shot.layers)) return warnings;
  const corners = [
    [0, 0],
    [canvasW, 0],
    [0, canvasH],
    [canvasW, canvasH],
  ];
  for (const layer of flattenLayers(shot.layers)) {
    if (!['image', 'svg'].includes(layer.type)) continue;
    const lname = String(layer.name || '');
    const isFgName = layer.role === 'foreground' || layer.role === 'cutout' || /^(?:fg|hero|char|cutout|sprite)/i.test(lname) || /_(?:fg|cutout|trim)$/i.test(lname);
    if (isFgName) continue;
    const isBgName = layer.role === 'bg' || /(?:^|[_-])(bg|background|plate|backdrop)(?:$|[_-])/i.test(lname);
    const hasExplicitSize = typeof layer.width === 'number' && typeof layer.height === 'number';
    const bx = typeof layer.x === 'number' ? layer.x : 0;
    const by = typeof layer.y === 'number' ? layer.y : 0;
    const bw = typeof layer.width === 'number' ? layer.width : canvasW;
    const bh = typeof layer.height === 'number' ? layer.height : canvasH;
    const fillsCanvasAtRest = bx <= 0 && by <= 0 && bx + bw >= canvasW - 2 && by + bh >= canvasH - 2;
    if (!isBgName && !(hasExplicitSize && fillsCanvasAtRest && bw >= canvasW * 0.98 && bh >= canvasH * 0.98)) {
      continue;
    }
    const poses = Array.isArray(layer.keyframes) && layer.keyframes.length
      ? layer.keyframes.map(k => ({ f: k.frame ?? 0, ...(k.values || {}) }))
      : [{ f: 0 }];
    for (const v of poses) {
      const sx = Math.abs(v.scaleX ?? v.scale ?? 1);
      const sy = Math.abs(v.scaleY ?? v.scale ?? sx);
      const rot = v.rotation ?? 0;
      const hasZoomOutOrTilt = sx < 0.995 || sy < 0.995 || Math.abs(rot) > 0.25;
      if (!hasZoomOutOrTilt && !hasExplicitSize) continue;
      const cx = v.positionX ?? (bx + bw * 0.5 + (v.offsetX ?? 0));
      const cy = v.positionY ?? (by + bh * 0.5 + (v.offsetY ?? 0));
      if (sx === 1 && sy === 1 && rot === 0 && cx === bx + bw * 0.5 && cy === by + bh * 0.5 && fillsCanvasAtRest) {
        continue;
      }
      const hw = (bw * sx) * 0.5;
      const hh = (bh * sy) * 0.5;
      const rad = (-rot * Math.PI) / 180;
      const cosR = Math.cos(rad);
      const sinR = Math.sin(rad);
      const uncovered = corners.some(([px, py]) => {
        const dx = px - cx;
        const dy = py - cy;
        const rx = dx * cosR - dy * sinR;
        const ry = dx * sinR + dy * cosR;
        return Math.abs(rx) > hw + 2.0 || Math.abs(ry) > hh + 2.0;
      });
      if (uncovered) {
        warnings.push(
          `${shot.name || shot.shotId}: bg_canvas_underflow (${layer.name} at f=${v.f} rot=${rot} scale=${sx} leaves canvas corner exposed; pad layer x<0, y<0, width>${canvasW}, height>${canvasH} or increase scale)`
        );
        break;
      }
    }
  }
  return warnings;
}

function extractShotTagNumber(nameOrPath) {
  const base = basename(String(nameOrPath || ''));
  const m = base.match(/(?:^|[^a-z0-9])s(\d{2})(?:[^a-z0-9]|$)/i);
  return m ? Number(m[1]) : null;
}

/** Return true if a web_scene layer is a fake procedural grain/noise/static overlay. */
function isSyntheticGrainWebScene(layer, resolveAssetDiskPath) {
  if (layer?.type !== 'web_scene') return false;
  if (/grain|noise|static/i.test(String(layer.name || ''))) return true;
  if (!layer.source) return false;
  const diskPath = resolveAssetDiskPath(layer.source);
  if (!diskPath) return false;
  try {
    const html = readFileSync(diskPath, 'utf8');
    return /createImageData/.test(html) && /(?:random|mulberry32)/i.test(html) && /\b255\b/.test(html);
  } catch {
    return false;
  }
}

/** Compute scale span across parametric motion keyframes. */
function parametricScaleSpan(pm) {
  const kfs = Array.isArray(pm?.keyframes) ? pm.keyframes : [];
  const scales = [];
  for (const kf of kfs) {
    const v = kf?.values || kf;
    for (const key of ['scale', 'scaleX', 'scaleY']) {
      if (typeof v?.[key] === 'number' && Number.isFinite(v[key])) {
        scales.push(v[key]);
      }
    }
  }
  if (scales.length < 2) return 0;
  return Math.max(...scales) - Math.min(...scales);
}

export function analyzePlanSeparation(plan, deconstruction = null, options = {}) {
  const deconShots = new Map();
  for (const ds of deconstruction?.shots || []) {
    deconShots.set(ds.shotId, ds);
    deconShots.set(Number(ds.startFrame), ds);
  }
  const perShot = [];
  const warnings = [];
  let multiLayerShotCount = 0;
  let vfxShotCount = 0;
  const canvasW = Number(plan.width || 1280);
  const canvasH = Number(plan.height || 720);
  const reusedPreparedFg = new Map();
  const planDir = options?.planDir || plan?.planDir || plan?.rootDir || null;
  const rootHint = deconstruction?.sourceVideo ? dirname(String(deconstruction.sourceVideo)) : null;
  const resolveAssetDiskPath = (p) => {
    if (!p) return null;
    if (isAbsolute(p)) return existsSync(p) ? p : null;
    for (const base of [planDir, rootHint, process.cwd()]) {
      if (!base) continue;
      const cand = resolve(String(base), p);
      if (existsSync(cand)) return cand;
    }
    return null;
  };
  const fileSha1 = (p) => {
    const dp = resolveAssetDiskPath(p);
    if (!dp) return `name:${basename(String(p || '')).toLowerCase()}`;
    try {
      return 'sha1:' + createHash('sha1').update(readFileSync(dp)).digest('hex');
    } catch {
      return `name:${basename(String(p || '')).toLowerCase()}`;
    }
  };

  for (const shot of plan.shots || []) {
    const decon = deconShots.get(shot.shotId) || deconShots.get(shot.name) || deconShots.get(Number(shot.start)) || {};
    const shotNum = extractShotTagNumber(shot.shotId || shot.name);
    const flat = flattenLayers(shot.layers || []);
    const syntheticGrainLayers = new Set();
    for (const l of flat) {
      if (isSyntheticGrainWebScene(l, resolveAssetDiskPath)) {
        syntheticGrainLayers.add(l);
        warnings.push(`${shot.name}: synthetic_grain_web_scene (web_scene layer "${l.name || l.source}" generates procedural grain/noise/static and is excluded from layer counts)`);
      }
    }
    const elementLayers = flat.filter(l => ['image', 'svg', 'web_scene', 'text'].includes(l.type) && !syntheticGrainLayers.has(l));
    const vfxLayers = flat.filter(l => (l.type === 'vfx_template' || l.type === 'adjustment' || l.motionEffects?.trail || l.motionEffects?.shake) && !syntheticGrainLayers.has(l));
    const rasterOrVector = flat.filter(l => ['image', 'svg'].includes(l.type));
    if (elementLayers.length + vfxLayers.filter(l => l.type === 'vfx_template').length >= 2) multiLayerShotCount++;
    if (vfxLayers.length >= 1) vfxShotCount++;

    const needsDecomp = Boolean(shot.needsLayerDecomp ?? decon.needsLayerDecomp);
    const hasIndepFg = Boolean(shot.hasIndependentFgMotion ?? decon.hasIndependentFgMotion);
    const obsFgDelta = Number(shot.fgVsBgDeltaPx ?? decon.fgVsBgDeltaPx ?? 0);
    if (needsDecomp && rasterOrVector.length <= 1 && vfxLayers.filter(l => l.type === 'vfx_template').length === 0) {
      warnings.push(`${shot.name}: monolithic_multiplane_shot (needsLayerDecomp/independent motion flagged, but only ${rasterOrVector.length} image/svg layer and 0 vfx_template overlays)`);
    }
    const deltas = rasterOrVector.map(l => ({ layer: l, d: summarizeLayerMotionDelta(l) }));
    let maxRelScore = 0;
    if (hasIndepFg && deltas.length >= 2) {
      for (let i = 0; i < deltas.length; i++) {
        for (let j = i + 1; j < deltas.length; j++) {
          const da = deltas[i].d;
          const db = deltas[j].d;
          const pairRel =
            Math.hypot(db.dx - da.dx, db.dy - da.dy) +
            Math.abs(db.dScale - da.dScale) * 200.0 +
            Math.abs(db.dRot - da.dRot) * 4.0 +
            (Math.abs(db.dRx - da.dRx) + Math.abs(db.dRy - da.dRy)) * 3.0;
          maxRelScore = Math.max(maxRelScore, pairRel);
        }
      }
      const minRequired = Math.max(10.0, Math.min(36.0, obsFgDelta * 0.25));
      if (maxRelScore < 8.0) {
        warnings.push(`${shot.name}: duplicate_layer_motion (hasIndependentFgMotion=true with ${rasterOrVector.length} image/svg layers, but FG/BG keyframe deltas differ by only ${maxRelScore.toFixed(1)} px)`);
      } else if (obsFgDelta >= 36.0 && maxRelScore < minRequired) {
        warnings.push(`${shot.name}: weak_element_motion (observed relative FG motion is ${obsFgDelta.toFixed(1)} px, but layer separation is only ${maxRelScore.toFixed(1)} px < ${minRequired.toFixed(1)} px)`);
      }
    }

    const refScaleSpan = Math.max(
      parametricScaleSpan(decon.bgParametricMotion),
      parametricScaleSpan(decon.fgParametricMotion),
    );
    if (deltas.length > 0) {
      const candMaxScaleSpan = deltas.reduce((m, x) => Math.max(m, x.d.scaleSpan), 0);
      const candMaxTravel = deltas.reduce((m, x) => Math.max(m, x.d.travel), 0);
      const candMaxRot = deltas.reduce((m, x) => Math.max(m, Math.abs(x.d.dRot), Math.abs(x.d.dRx), Math.abs(x.d.dRy)), 0);
      const allScalesClamped = deltas.every(x => x.d.minScale >= 0.93 - 1e-6 && x.d.maxScale <= 1.11 + 1e-6);
      const clampedParametricZoom = refScaleSpan >= 0.22 && candMaxScaleSpan <= 0.16;
      const clampedPredominantZoom = obsFgDelta >= 60 && candMaxScaleSpan > 0.01 && candMaxScaleSpan < 0.14 && allScalesClamped && candMaxTravel < 25 && candMaxRot < 5;
      if (clampedParametricZoom || clampedPredominantZoom) {
        warnings.push(`${shot.name}: clamped_scale_range (ref scale span=${refScaleSpan.toFixed(2)}, candidate scaleSpan=${candMaxScaleSpan.toFixed(2)}, scales in [0.93, 1.11]=${allScalesClamped})`);
      }
    }

    const prep = decon?.preparedAssets;
    if (prep && typeof prep === 'object') {
      if (prep.quality?.bgResidualDetected === true) {
        warnings.push(`${shot.name}: incomplete_bg_removal (preparedAssets quality.bgResidualDetected=true; clean background plate retains subject residue)`);
      }
      if (prep.quality?.hardBorderCut === true) {
        warnings.push(`${shot.name}: hard_rect_cutout_edge (preparedAssets quality.hardBorderCut=true; cutout shows rectangular border clip)`);
      }
      if (prep.method === 'saliency_grabcut_inpaint' && prep.quality?.confidence !== 'high') {
        warnings.push(`${shot.name}: unverified_grabcut_separation (preparedAssets method=saliency_grabcut_inpaint with confidence="${prep.quality?.confidence ?? 'unknown'}")`);
      }
    }

    if (hasIndepFg && prep?.bgClean && prep?.sourcePlate) {
      const rawPlateName = basename(String(prep.sourcePlate)).toLowerCase();
      const usesRawPlateAsBg = rasterOrVector.some(l => {
        const isBg = l.role === 'bg' || /(?:^|[_-])(bg|background|plate)(?:$|[_-])/i.test(String(l.name || ''));
        return isBg && l.type === 'image' && basename(String(l.path || '')).toLowerCase() === rawPlateName;
      });
      if (usesRawPlateAsBg) {
        warnings.push(`${shot.name}: uncleaned_subject_in_bg (uses raw composite plate "${rawPlateName}" as moving BG instead of prepared subject-free clean plate)`);
      }
    }
    if (shotNum !== null) {
      for (const l of rasterOrVector) {
        if (!l.path) continue;
        const assetTag = extractShotTagNumber(l.path);
        const isGeneratedCutout = /_fg_cutout\.png$|_bg_clean\.png$/i.test(basename(l.path));
        if (assetTag !== null && assetTag !== shotNum && !isGeneratedCutout) {
          warnings.push(`${shot.name}: cross_shot_asset_mismatch (layer "${l.name}" uses shot-tagged asset "${basename(l.path)}" belonging to S${String(assetTag).padStart(2, '0')})`);
        }
        if (/_fg_cutout\.png$/i.test(basename(l.path)) && l.role !== 'bg') {
          const hashKey = fileSha1(l.path);
          const list = reusedPreparedFg.get(hashKey) || [];
          list.push(`${shot.name}(${basename(l.path)})`);
          reusedPreparedFg.set(hashKey, list);
        }
      }
    }
    const shotDur = Number(shot.frames || decon.durationFrames || 0);
    if (shotDur >= 16) {
      const fgImages = rasterOrVector.filter(l => !(l.role === 'bg' || /(?:^|[_-])(bg|background|plate)(?:$|[_-])/i.test(String(l.name || ''))));
      for (const fg of fgImages) {
        const inF = Number(fg.inFrame ?? 0);
        const outF = Number(fg.outFrame ?? shotDur);
        const fgTag = extractShotTagNumber(fg.path);
        const isSameShotExplicit = shotNum !== null && fgTag === shotNum;
        const hasReplacementAfter = fgImages.some(other => {
          if (other === fg) return false;
          const coversRest = Number(other.inFrame ?? 0) <= outF && Number(other.outFrame ?? shotDur) >= shotDur - 2;
          if (!coversRest) return false;
          if (!isSameShotExplicit) return true;
          const oTag = extractShotTagNumber(other.path);
          return oTag === shotNum;
        });
        const soleOrExplicitLost = (fgImages.length === 1 || isSameShotExplicit) && !(isSameShotExplicit && fgImages.some(o => o !== fg && extractShotTagNumber(o.path) === shotNum && Number(o.outFrame ?? shotDur) >= shotDur - 2));
        if (inF === 0 && outF < shotDur * 0.3 && soleOrExplicitLost && !hasReplacementAfter) {
          warnings.push(`${shot.name}: premature_fg_trim (foreground layer "${fg.name}" disappears at frame ${outF}/${shotDur})`);
        }
      }
    }
    warnings.push(...validateCanvasCoverage(shot, canvasW, canvasH));
    perShot.push({
      name: shot.name,
      elementLayers: elementLayers.length,
      vfxLayers: vfxLayers.length,
      needsLayerDecomp: needsDecomp,
      hasIndependentFgMotion: hasIndepFg,
      maxRelativeMotionPx: Math.round(maxRelScore * 10) / 10,
    });
  }
  for (const [fgName, shotList] of reusedPreparedFg.entries()) {
    if (shotList.length >= 2) {
      warnings.push(`cross_shot_prepared_fg_collision: "${fgName}" reused identically across ${shotList.join(', ')}`);
    }
  }
  return {
    shotCount: (plan.shots || []).length,
    multiLayerShotCount,
    vfxShotCount,
    warningCount: warnings.length,
    warnings,
    perShot,
  };
}

export async function buildHybridShot({ mcpExe, appPid, shot, fps, width, height, rootDir, assets }) {
  if (shot.autoSnapHolds !== false) {
    snapHoldBoundaries(shot);
  }
  validateHoldGate(shot);
  const projectPath = isAbsolute(shot.project) ? shot.project : resolve(rootDir, shot.project);
  await mkdir(dirname(projectPath), { recursive: true });
  await rm(projectPath, { recursive: true, force: true });

  const client = new CompositorMcpClient(mcpExe, appPid);
  try {
    await client.newSequence({ width, height, fps, durationFrames: shot.frames, loop: false });
    const batchCommands = [];

    if (shot.source) {
      const sourcePath = isAbsolute(shot.source) ? shot.source : resolve(rootDir, shot.source);
      await waitForFile(sourcePath);
      const rawHtml = await readFile(sourcePath, 'utf8');
      const html = await substituteAssets(rawHtml, assets, rootDir);
      await client.edit('editor_web_scene', {
        operation: 'create',
        name: shot.name || 'ShotScene',
        width,
        height,
        html,
      });
    } else if (Array.isArray(shot.layers)) {
      const ctx = { rootDir, assets, width, height, totalFrames: shot.frames, holdsLocal: shot.holdsLocal || [] };
      for (const layer of shot.layers) {
        await createShotLayer(client, batchCommands, layer, ctx);
      }
    } else {
      throw Error(`Shot "${shot.name}" must specify either layers[], source, or reuseExisting`);
    }

    if (batchCommands.length > 0) {
      await client.batch(batchCommands);
    }
    await client.edit('editor_timeline', { operation: 'preview', enabled: false });
    await client.edit('editor_save', { path: projectPath });
    return projectPath;
  } finally {
    client.close();
  }
}

// ---------------------------------------------------------------------------
// `analyze-plan` CLI: the only entry point that does not need a running editor.
// Used by bench tooling to fail fast on separation regressions before rendering.
// ---------------------------------------------------------------------------

/** Separation problems that make a shot unusable as a real multi-plane composite. */
export const SEPARATION_BLOCKER_CODES = new Set([
  'synthetic_grain_web_scene',
  'clamped_scale_range',
  'incomplete_bg_removal',
  'hard_rect_cutout_edge',
  'unverified_grabcut_separation',
  'bg_canvas_underflow',
  'uncleaned_subject_in_bg',
  'cross_shot_asset_mismatch',
  'monolithic_multiplane_shot',
]);

/** Extract the machine-readable code from a `"S01: code (detail)"` or `"code: detail"` warning. */
export function splitWarningCode(warning) {
  const text = String(warning || '');
  const tail = text.match(/:\s*([a-z][a-z0-9_]*)\s*(?:\(|$)/);
  if (tail) return tail[1];
  const head = text.match(/^([a-z][a-z0-9_]*)\s*:/);
  return head ? head[1] : 'other';
}

export function groupWarningsByCode(warnings) {
  const groups = {};
  for (const warning of warnings || []) {
    const code = splitWarningCode(warning);
    if (!groups[code]) groups[code] = [];
    groups[code].push(warning);
  }
  return groups;
}

export function blockingWarningCodes(warnings) {
  return Object.keys(groupWarningsByCode(warnings)).filter(code => SEPARATION_BLOCKER_CODES.has(code));
}

async function analyzePlanCli(argv) {
  const opts = { plan: null, decon: null, json: false, allowWarnings: false };
  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    if (arg === '--plan') opts.plan = argv[++i];
    else if (arg === '--decon' || arg === '--deconstruction') opts.decon = argv[++i];
    else if (arg === '--json') opts.json = true;
    else if (arg === '--allow-warnings') opts.allowWarnings = true;
    else if (arg === '--help' || arg === '-h') {
      process.stdout.write('Usage: node compositor_shot_builder.mjs analyze-plan --plan plan.json [--decon deconstruction.json] [--json] [--allow-warnings]\n');
      return 0;
    } else {
      process.stderr.write(`analyze-plan: unknown argument "${arg}"\n`);
      return 2;
    }
  }
  if (!opts.plan) {
    process.stderr.write('analyze-plan: --plan is required\n');
    return 2;
  }
  const planPath = resolve(opts.plan);
  if (!existsSync(planPath)) {
    process.stderr.write(`analyze-plan: plan not found: ${planPath}\n`);
    return 2;
  }
  const plan = JSON.parse(readFileSync(planPath, 'utf8'));
  plan.planDir = dirname(planPath);
  let decon = null;
  const deconPath = opts.decon ? resolve(opts.decon) : null;
  if (deconPath && existsSync(deconPath)) decon = JSON.parse(readFileSync(deconPath, 'utf8'));
  const summary = analyzePlanSeparation(plan, decon, { planDir: dirname(planPath) });
  const codes = groupWarningsByCode(summary.warnings);
  const blockers = blockingWarningCodes(summary.warnings);
  const payload = { ...summary, codes, blockers, blocking: blockers.length > 0 };
  if (opts.json) {
    process.stdout.write(JSON.stringify(payload, null, 2) + '\n');
  } else {
    process.stdout.write(`analyze-plan: ${payload.shotCount} shot(s), ${payload.multiLayerShotCount} multi-layer, ${payload.vfxShotCount} with VFX, ${payload.warningCount} warning(s)\n`);
    for (const [code, list] of Object.entries(codes)) {
      const severity = SEPARATION_BLOCKER_CODES.has(code) ? 'BLOCKER' : 'notice';
      process.stdout.write(`  [${severity}] ${code} (${list.length})\n`);
      for (const line of list) process.stdout.write(`    - ${line}\n`);
    }
    if (!payload.warningCount) process.stdout.write('  separation clean\n');
  }
  if (payload.blocking && !opts.allowWarnings) return 1;
  return 0;
}

const invokedDirectly = (() => {
  const entry = process.argv[1];
  if (!entry) return false;
  try {
    return import.meta.url === pathToFileURL(resolve(entry)).href;
  } catch {
    return false;
  }
})();

if (invokedDirectly) {
  const [command, ...rest] = process.argv.slice(2);
  if (command !== 'analyze-plan') {
    process.stderr.write(`Usage: node compositor_shot_builder.mjs analyze-plan --plan plan.json [--decon deconstruction.json] [--json]\n`);
    process.exitCode = 2;
  } else {
    analyzePlanCli(rest)
      .then(code => {
        process.exitCode = code;
      })
      .catch(err => {
        process.stderr.write(`analyze-plan failed: ${err && err.stack ? err.stack : err}\n`);
        process.exitCode = 2;
      });
  }
}
