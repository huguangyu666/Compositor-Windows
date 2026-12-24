import test from 'node:test';
import assert from 'node:assert/strict';
import vm from 'node:vm';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { renderVfxTemplate } from './vfx_templates.mjs';
import { validateHoldGate, snapHoldBoundaries, substituteAssets, resolveKeyframeValues, analyzePlanSeparation, summarizeLayerMotionDelta, validateCanvasCoverage, groupWarningsByCode, blockingWarningCodes, splitWarningCode } from './compositor_shot_builder.mjs';

test('vfx templates emit deterministic localFrame HTML for all archetypes', () => {
  for (const [name, params] of [
    ['radial_speedlines', { mode: 'directional', angleDeg: 18, maxThickness: 12 }],
    ['laser_beam_glow', { spikes: 4, spikeLength: 140, flareAngleDeg: 12, origins: [[0.45, 0.38]] }],
    ['impact_flash', { flashFrames: [2, 3] }],
    ['diagonal_wipe', { startFrame: 0, endFrame: 12 }],
    ['chromatic_glitch', { mode: 'edge-split' }],
    ['ember_sparks', {}],
    ['color_wash_wipe', { mode: 'hard-edge-x', color: '#cc1418', startFrame: 2, endFrame: 14 }],
    ['splatter_burst', { color: '#b80f14', count: 28 }],
  ]) {
    const html = renderVfxTemplate(name, { totalFrames: 30, flashFrames: [2, 3], origins: [[0.3, 0.4]], ...params });
    assert.ok(html.includes('window.renderFrame'));
    assert.ok(html.includes('for (let i = keys.length - 1; i >= 0; i--)'));
    assert.ok(Buffer.byteLength(html, 'utf8') < 24 * 1024);
  }
  assert.ok(renderVfxTemplate('chromatic_glitch', { mode: 'edge-split' }).includes('edge-split'));
  assert.ok(renderVfxTemplate('color_wash_wipe', { mode: 'radial-bloom' }).includes('createRadialGradient'));
  assert.ok(renderVfxTemplate('splatter_burst', {}).includes('ctx.ellipse'));
  assert.ok(renderVfxTemplate('laser_beam_glow', { spikes: 4 }).includes('sIdx < spikes'));
});

test('validateHoldGate rejects transform change on held frame and accepts stepped hold cadence', () => {
  const heldShot = {
    name: 'S01',
    holdsLocal: [1, 2, 4],
    layers: [
      {
        name: 'hero',
        type: 'image',
        keyframes: [
          { frame: 0, values: { positionX: 640, scaleX: 1.0 }, interpolation: 'hold' },
          { frame: 1, values: { positionX: 650, scaleX: 1.0 }, interpolation: 'hold' },
        ],
      },
    ],
  };
  assert.throws(() => validateHoldGate(heldShot), /held frame 1/);

  const validShot = {
    name: 'S01',
    holdsLocal: [1, 2, 4],
    layers: [
      {
        name: 'hero',
        type: 'image',
        keyframes: [
          { frame: 0, values: { positionX: 640, scaleX: 1.0 }, interpolation: 'hold' },
          { frame: 3, values: { positionX: 660, scaleX: 1.05 }, interpolation: 'hold' },
        ],
      },
    ],
  };
  assert.doesNotThrow(() => validateHoldGate(validShot));
});

test('substituteAssets blocks oversized payloads', async () => {
  const huge = '<html>' + 'x'.repeat(260 * 1024) + '</html>';
  await assert.rejects(() => substituteAssets(huge, {}, process.cwd()), /exceeds 256 KiB/);
});

test('resolveKeyframeValues maps offsetX/offsetY around trimmed layer resting center and normalizes 3D pitch/yaw/perspective', () => {
  const resolved = resolveKeyframeValues(
    { offsetX: -12, offsetY: 8, scale: 1.05, rot: -32, pitch: 65, yaw: -12, focalLength: 750 },
    { x: 400, y: 120, width: 200, height: 300 }
  );
  assert.deepEqual(resolved, {
    positionX: 488,
    positionY: 278,
    scaleX: 1.05,
    scaleY: 1.05,
    rotation: -32,
    rotateX: 65,
    rotateY: -12,
    perspective: 750,
  });
});

test('validateHoldGate guards opacity, clip boundaries, and camera shake; snapHoldBoundaries fixes abutting clips', () => {
  const shot = {
    name: 'S23',
    frames: 27,
    holdsLocal: [3, 5, 12],
    layers: [
      { name: 'diss_a', type: 'image', inFrame: 0, outFrame: 3 },
      { name: 'diss_b', type: 'image', inFrame: 3, outFrame: 27 },
      { name: 'strobe', type: 'adjustment', kind: 'Invert', inFrame: 3, outFrame: 4 },
    ],
  };
  assert.throws(() => validateHoldGate(shot), /outFrame=3 on held frame 3/);
  const notes = snapHoldBoundaries(shot);
  assert.equal(shot.layers[0].outFrame, shot.layers[1].inFrame);
  assert.notEqual(shot.layers[0].outFrame, 3);
  assert.equal(shot.layers[2].inFrame, 3);
  assert.ok(notes.length >= 2);
  assert.doesNotThrow(() => validateHoldGate(shot));

  const opacityLeak = {
    name: 'S13',
    frames: 44,
    holdsLocal: [4, 5],
    layers: [
      {
        name: 'tint',
        type: 'image',
        keyframes: [
          { frame: 0, values: { opacity: 0.9 }, interpolation: 'hold' },
          { frame: 4, values: { opacity: 0.5 }, interpolation: 'hold' },
        ],
      },
    ],
  };
  assert.throws(() => validateHoldGate(opacityLeak), /mutates opacity on held frame 4/);

  const shakeLeak = {
    name: 'S08',
    frames: 20,
    holdsLocal: [6],
    layers: [{ name: 'shake_adj', type: 'adjustment', kind: 'CameraShake', inFrame: 0, outFrame: 12 }],
  };
  assert.throws(() => validateHoldGate(shakeLeak), /camera shake across held frame 6/);
});

test('snapHoldBoundaries recurses into group children and analyzePlanSeparation flags monolithic/duplicate tracks', () => {
  const groupedShot = {
    name: 'S04',
    frames: 20,
    holdsLocal: [4, 5],
    layers: [
      {
        name: 'HeroGroup',
        type: 'group',
        children: [
          { name: 'bg', type: 'image', path: 'bg.png', inFrame: 0, outFrame: 4 },
          { name: 'fg', type: 'image', path: 'fg.png', inFrame: 4, outFrame: 20 },
        ],
      },
    ],
  };
  assert.throws(() => validateHoldGate(groupedShot), /outFrame=4 on held frame 4/);
  snapHoldBoundaries(groupedShot);
  assert.doesNotThrow(() => validateHoldGate(groupedShot));

  const decon = {
    shots: [
      { shotId: 'S01', startFrame: 0, needsLayerDecomp: true, hasIndependentFgMotion: false },
      { shotId: 'S02', startFrame: 30, needsLayerDecomp: true, hasIndependentFgMotion: true },
      { shotId: 'S03', startFrame: 60, needsLayerDecomp: true, hasIndependentFgMotion: true },
    ],
  };
  const plan = {
    shots: [
      {
        name: 'S01',
        start: 0,
        layers: [{ name: 'slab', type: 'image', path: 'a.png' }],
      },
      {
        name: 'S02',
        start: 30,
        layers: [
          { name: 'bg', type: 'image', path: 'bg.png', keyframes: [{ frame: 0, values: { offsetX: 0 } }, { frame: 20, values: { offsetX: 40 } }] },
          { name: 'fg', type: 'image', path: 'fg.png', keyframes: [{ frame: 0, values: { offsetX: 0 } }, { frame: 20, values: { offsetX: 41 } }] },
        ],
      },
      {
        name: 'S03',
        start: 60,
        layers: [
          { name: 'bg', type: 'image', path: 'bg.png', keyframes: [{ frame: 0, values: { offsetX: 0 } }, { frame: 20, values: { offsetX: -30 } }] },
          { name: 'fg', type: 'image', path: 'fg.png', keyframes: [{ frame: 0, values: { offsetX: 0 } }, { frame: 20, values: { offsetX: 45 } }] },
          { name: 'flare', type: 'vfx_template', template: 'laser_beam_glow' },
        ],
      },
    ],
  };
  const summary = analyzePlanSeparation(plan, decon);
  assert.equal(summary.shotCount, 3);
  assert.equal(summary.multiLayerShotCount, 2);
  assert.equal(summary.vfxShotCount, 1);
  assert.equal(summary.warningCount, 2);
  assert.ok(summary.warnings.some(w => w.includes('S01') && w.includes('monolithic_multiplane_shot')));
  assert.ok(summary.warnings.some(w => w.includes('S02') && w.includes('duplicate_layer_motion')));
});

test('vfx_templates freezes frame index on CFG.holdsLocal and supports smooth interpolation', () => {
  const html = renderVfxTemplate('radial_speedlines', { totalFrames: 20, holdsLocal: [1, 2, 5] });
  const scriptMatch = html.match(/<script>([\s\S]*)<\/script>/);
  assert.ok(scriptMatch);
  const drawLogs = [];
  const fakeCtx = {
    clearRect: () => {},
    save: () => {},
    restore: () => {},
    beginPath: () => {},
    closePath: () => {},
    moveTo: (x, y) => drawLogs.push([Math.round(x), Math.round(y)]),
    lineTo: () => {},
    stroke: () => {},
    fill: () => {},
    set globalCompositeOperation(_) {},
    set globalAlpha(_) {},
    set strokeStyle(_) {},
    set lineWidth(_) {},
    set fillStyle(_) {},
  };
  const ctx = vm.createContext({
    document: { getElementById: () => ({ width: 1280, height: 720, getContext: () => fakeCtx }) },
    window: undefined,
    URLSearchParams,
    location: { search: '' },
    Math, Number, Array, Set, Object, JSON,
  });
  ctx.window = ctx;
  vm.runInContext(scriptMatch[1], ctx);

  const sampleAt = (lf) => {
    drawLogs.length = 0;
    ctx.window.renderFrame({ localFrame: lf, localTime: lf / 30, width: 1280, height: 720 });
    return JSON.stringify(drawLogs);
  };
  const f0 = sampleAt(0);
  const f1 = sampleAt(1);
  const f2 = sampleAt(2);
  const f3 = sampleAt(3);
  const f4 = sampleAt(4);
  const f5 = sampleAt(5);
  assert.equal(f1, f0);
  assert.equal(f2, f0);
  assert.notEqual(f3, f0);
  assert.equal(f5, f4);
  assert.equal(ctx.evalKeys([{ f: 0, ease: 'smooth', v: 0 }, { f: 10, ease: 'hold', v: 100 }], 5).v, 50);
  assert.equal(ctx.evalKeys([{ f: 0, ease: 'smooth', v: 0 }, { f: 10, ease: 'hold', v: 100 }], 2).v < 20, true);
});

test('validateHoldGate validates smooth transitions cleanly and validateCanvasCoverage catches underflow', () => {
  const validSmoothShot = {
    name: 'S09',
    frames: 15,
    holdsLocal: [1, 2],
    layers: [
      {
        name: 'cam_bg',
        type: 'image',
        x: -160, y: -120, width: 1600, height: 960,
        keyframes: [
          { frame: 0, values: { offsetX: 0, rotation: 0 }, interpolation: 'hold' },
          { frame: 2, values: { offsetX: 0, rotation: 0 }, interpolation: 'smooth' },
          { frame: 14, values: { offsetX: 40, rotation: 4 }, interpolation: 'hold' },
        ],
      },
    ],
  };
  assert.doesNotThrow(() => validateHoldGate(validSmoothShot));
  assert.deepEqual(validateCanvasCoverage(validSmoothShot, 1280, 720), []);

  const invalidMidHold = {
    name: 'S09',
    frames: 15,
    holdsLocal: [5],
    layers: [
      {
        name: 'cam_bg',
        type: 'image',
        keyframes: [
          { frame: 0, values: { offsetX: 0 }, interpolation: 'smooth' },
          { frame: 10, values: { offsetX: 60 }, interpolation: 'hold' },
        ],
      },
    ],
  };
  assert.throws(() => validateHoldGate(invalidMidHold), /interpolates \(smooth\) offsetX across held frame 5/);

  const tiltedUnpadded = {
    shots: [
      {
        name: 'S20',
        start: 500,
        layers: [
          {
            name: 'bg_plate',
            type: 'image',
            path: 'bg.png',
            x: 0, y: 0, width: 1280, height: 720,
            keyframes: [
              { frame: 0, values: { rotation: 0 }, interpolation: 'smooth' },
              { frame: 12, values: { rotation: 8 }, interpolation: 'hold' },
            ],
          },
        ],
      },
    ],
  };
  const sep = analyzePlanSeparation(tiltedUnpadded);
  assert.ok(sep.warnings.some(w => w.includes('S20') && w.includes('bg_canvas_underflow')));

  const weakElementDecon = {
    shots: [
      {
        shotId: 'S08',
        startFrame: 200,
        needsLayerDecomp: true,
        hasIndependentFgMotion: true,
        fgVsBgDeltaPx: 140.0,
        preparedAssets: {
          bgClean: 'decon/prepared_assets/S08_bg_clean.png',
          sourcePlate: 'input/s08_raw_plate.png',
        },
      },
    ],
  };
  const weakPlan = {
    shots: [
      {
        name: 'S08',
        start: 200,
        layers: [
          {
            name: 'bg_plate', role: 'bg', type: 'image', path: 'input/s08_raw_plate.png',
            x: -160, y: -90, width: 1600, height: 900,
            keyframes: [{ frame: 0, values: { offsetX: 0 } }, { frame: 20, values: { offsetX: 12 } }],
          },
          {
            name: 'fg_flyer', role: 'foreground', type: 'image', path: 'input/flyer.png',
            keyframes: [{ frame: 0, values: { offsetX: 0 } }, { frame: 20, values: { offsetX: 25 } }],
          },
        ],
      },
    ],
  };
  const weakSep = analyzePlanSeparation(weakPlan, weakElementDecon);
  assert.ok(weakSep.warnings.some(w => w.includes('S08') && w.includes('weak_element_motion')));
  assert.ok(weakSep.warnings.some(w => w.includes('S08') && w.includes('uncleaned_subject_in_bg')));

  const badAssetsPlan = {
    shots: [
      {
        name: 'S04',
        frames: 30,
        layers: [
          { name: 'bg_plate_S04', role: 'bg', type: 'image', path: 'input/gpt_s04_star_trails_plate.png', x: -120, y: -90, width: 1520, height: 900, keyframes: [{ frame: 0, values: { offsetX: 0 } }] },
          { name: 'fg_S04', role: 'foreground', type: 'image', path: 'input/gpt_s13_ascend_body_color.png', inFrame: 0, outFrame: 4, keyframes: [{ frame: 0, values: { offsetX: 0 } }] },
        ],
      },
    ],
  };
  const badSep = analyzePlanSeparation(badAssetsPlan);
  assert.ok(badSep.warnings.some(w => w.includes('S04') && w.includes('cross_shot_asset_mismatch')));
  assert.ok(badSep.warnings.some(w => w.includes('S04') && w.includes('premature_fg_trim')));
});

test('summarizeLayerMotionDelta inspects scaleX, scaleY, scale and computes scaleSpan/minScale/maxScale', () => {
  const stretchLayer = {
    name: 'squash',
    type: 'image',
    keyframes: [
      { frame: 0, values: { scaleX: 1.0, scaleY: 0.85 } },
      { frame: 10, values: { scaleX: 1.0, scaleY: 1.35 } },
      { frame: 20, values: { scaleX: 1.0, scaleY: 1.0 } },
    ],
  };
  const dStretch = summarizeLayerMotionDelta(stretchLayer);
  assert.ok(Math.abs(dStretch.minScale - 0.85) < 1e-6);
  assert.ok(Math.abs(dStretch.maxScale - 1.35) < 1e-6);
  assert.ok(Math.abs(dStretch.scaleSpan - 0.5) < 1e-6);
  assert.ok(Math.abs(dStretch.dScale - 0.15) < 1e-6);

  const uniformLayer = {
    name: 'zoom',
    type: 'image',
    keyframes: [
      { frame: 0, values: { scale: 1.0 } },
      { frame: 15, values: { scale: 1.4 } },
    ],
  };
  const dUniform = summarizeLayerMotionDelta(uniformLayer);
  assert.ok(Math.abs(dUniform.scaleSpan - 0.4) < 1e-6);
  assert.ok(Math.abs(dUniform.dScale - 0.4) < 1e-6);
  assert.equal(dUniform.minScale, 1.0);
  assert.equal(dUniform.maxScale, 1.4);
});

test('analyzePlanSeparation blocks synthetic_grain_web_scene by name or disk noise loop', () => {
  const dir = mkdtempSync(join(tmpdir(), 'grain-test-'));
  try {
    const grainHtml = join(dir, 'overlay_effect.html');
    writeFileSync(
      grainHtml,
      '<script>const img = ctx.createImageData(w, h); const r = mulberry32(1); data[i] = r() * 255;</script>',
      'utf8'
    );
    const cleanHtml = join(dir, 'title_card.html');
    writeFileSync(cleanHtml, '<script>ctx.fillText("HELLO", 10, 10);</script>', 'utf8');

    const plan = {
      planDir: dir,
      shots: [
        {
          name: 'S01',
          needsLayerDecomp: true,
          layers: [
            { name: 'bg', type: 'image', path: 'bg.png' },
            { name: 'film_grain', type: 'web_scene', source: 'title_card.html', motionEffects: { shake: { amp: 2 } } },
          ],
        },
        {
          name: 'S02',
          layers: [
            { name: 'bg', type: 'image', path: 'bg.png' },
            { name: 'fx_overlay', type: 'web_scene', source: 'overlay_effect.html' },
          ],
        },
        {
          name: 'S03',
          layers: [
            { name: 'bg', type: 'image', path: 'bg.png' },
            { name: 'title', type: 'web_scene', source: 'title_card.html' },
          ],
        },
      ],
    };

    const sep = analyzePlanSeparation(plan);
    assert.ok(sep.warnings.some(w => w.includes('S01') && w.includes('synthetic_grain_web_scene')));
    assert.ok(sep.warnings.some(w => w.includes('S02') && w.includes('synthetic_grain_web_scene')));
    assert.ok(!sep.warnings.some(w => w.includes('S03') && w.includes('synthetic_grain_web_scene')));
    assert.equal(sep.multiLayerShotCount, 1);
    assert.equal(sep.perShot[0].elementLayers, 1);
    assert.equal(sep.perShot[0].vfxLayers, 0);
    assert.equal(sep.perShot[1].elementLayers, 1);
    assert.equal(sep.perShot[2].elementLayers, 2);
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test('analyzePlanSeparation detects clamped_scale_range and preparedAssets quality warnings', () => {
  const decon = {
    shots: [
      {
        shotId: 'S05',
        startFrame: 100,
        needsLayerDecomp: true,
        hasIndependentFgMotion: true,
        fgVsBgDeltaPx: 80,
        bgParametricMotion: {
          keyframes: [
            { f: 0, scale: 1.0 },
            { f: 24, scale: 1.32 },
          ],
        },
        preparedAssets: {
          method: 'saliency_grabcut_inpaint',
          quality: {
            bgResidualDetected: true,
            hardBorderCut: true,
            confidence: 'low',
          },
        },
      },
      {
        shotId: 'S06',
        startFrame: 130,
        fgVsBgDeltaPx: 75,
      },
      {
        shotId: 'S07',
        startFrame: 160,
        bgParametricMotion: {
          keyframes: [
            { f: 0, scale: 1.0 },
            { f: 20, scale: 1.35 },
          ],
        },
      },
    ],
  };

  const plan = {
    shots: [
      {
        name: 'S05',
        start: 100,
        layers: [
          {
            name: 'bg', type: 'image', path: 'bg.png', x: -160, y: -90, width: 1600, height: 900,
            keyframes: [{ frame: 0, values: { scaleX: 0.96, scaleY: 0.96 } }, { frame: 24, values: { scaleX: 1.08, scaleY: 1.08 } }],
          },
          {
            name: 'fg', type: 'image', path: 'fg.png',
            keyframes: [{ frame: 0, values: { offsetX: 0, scale: 1.0 } }, { frame: 24, values: { offsetX: 90, scale: 1.09 } }],
          },
        ],
      },
      {
        name: 'S06',
        start: 130,
        layers: [
          {
            name: 'bg_only_clamped_zoom', type: 'image', path: 'bg6.png', x: -160, y: -90, width: 1600, height: 900,
            keyframes: [{ frame: 0, values: { scale: 0.96 } }, { frame: 20, values: { scale: 1.06 } }],
          },
        ],
      },
      {
        name: 'S07',
        start: 160,
        layers: [
          {
            name: 'bg_full_zoom', type: 'image', path: 'bg7.png', x: -160, y: -90, width: 1600, height: 900,
            keyframes: [{ frame: 0, values: { scale: 1.0 } }, { frame: 20, values: { scale: 1.35 } }],
          },
        ],
      },
    ],
  };

  const sep = analyzePlanSeparation(plan, decon);
  assert.ok(sep.warnings.some(w => w.includes('S05') && w.includes('clamped_scale_range')));
  assert.ok(sep.warnings.some(w => w.includes('S05') && w.includes('incomplete_bg_removal')));
  assert.ok(sep.warnings.some(w => w.includes('S05') && w.includes('hard_rect_cutout_edge')));
  assert.ok(sep.warnings.some(w => w.includes('S05') && w.includes('unverified_grabcut_separation')));
  assert.ok(sep.warnings.some(w => w.includes('S06') && w.includes('clamped_scale_range')));
  assert.ok(!sep.warnings.some(w => w.includes('S07') && w.includes('clamped_scale_range')));
});

test('splitWarningCode and groupWarningsByCode classify separation blockers', () => {
  const shotWarning = 'S24: clamped_scale_range (ref scale span=2.33, candidate scaleSpan=0.05)';
  const headWarning = 'cross_shot_prepared_fg_collision: "S04_fg_cutout.png" reused identically across S04, S08';
  const plain = 'S08: bg_canvas_underflow (bg_08 at f=12 rot=0 scale=0.72 leaves canvas corner exposed)';
  assert.equal(splitWarningCode(shotWarning), 'clamped_scale_range');
  assert.equal(splitWarningCode(headWarning), 'cross_shot_prepared_fg_collision');
  assert.equal(splitWarningCode(plain), 'bg_canvas_underflow');
  assert.equal(splitWarningCode('something without a code'), 'other');

  const groups = groupWarningsByCode([shotWarning, headWarning, plain, 'S09: synthetic_grain_web_scene (grain.html)']);
  assert.equal(groups.clamped_scale_range.length, 1);
  assert.equal(groups.bg_canvas_underflow.length, 1);
  assert.equal(groups.synthetic_grain_web_scene.length, 1);
  assert.deepEqual(blockingWarningCodes([shotWarning, headWarning, plain]), ['clamped_scale_range', 'bg_canvas_underflow']);
  assert.deepEqual(
    blockingWarningCodes(['S01: duplicate_layer_motion (only 1.2 px)']),
    [],
    'non-blocking notices must not fail the bench'
  );
});
