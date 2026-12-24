// Standalone stdio MCP acceptance client for media import, timeline preview, and undo.
import { spawn, execFileSync } from 'node:child_process';
import { createInterface } from 'node:readline';
import { cp, mkdir, readFile, stat, writeFile } from 'node:fs/promises';
import { isAbsolute, join, resolve } from 'node:path';
import { isDeepStrictEqual } from 'node:util';
import assert from 'node:assert/strict';

const cli = process.argv.slice(2);
if (cli.length !== 5) {
  console.error('Usage: node verify-agent-media.mjs <Compositor.Mcp.exe> <appPid> <absolute-mp4> <outputDir> <expectedDocumentToken>');
  process.exit(1);
}
let [executable, pidText, mediaText, outputText, expectedToken] = cli;
const pid = Number(pidText);
if (!executable || !Number.isInteger(pid) || pid <= 0 || !isAbsolute(mediaText) || !outputText || !expectedToken) {
  console.error('Invalid arguments: executable, positive appPid, absolute MP4, outputDir, and expectedDocumentToken are required.');
  process.exit(1);
}
const mediaPath = resolve(mediaText);
const outputDir = resolve(outputText);
const ffmpeg = (...args) => execFileSync(process.env.FRAMESTAGE_FFMPEG || 'ffmpeg', ['-nostdin', '-v', 'error', ...args],
  { windowsHide: true, maxBuffer: 4 * 1024 * 1024 });

function verifyPixels(file, sourceFrame) {
  const raw = ['-frames:v', '1', '-pix_fmt', 'rgb24', '-f', 'rawvideo', 'pipe:1'];
  const decoded = ffmpeg('-i', mediaPath, '-vf', 'select=eq(n\\,' + sourceFrame + ')', ...raw);
  const preview = ffmpeg('-i', join(outputDir, file), ...raw);
  assert.equal(decoded.length, 640 * 360 * 3);
  assert.ok(preview.equals(decoded), file + ': expected decoded source frame ' + sourceFrame);
}
const PNG_SIGNATURE = Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]);

let server = null;
let diagnostics = '';
let step = 'arguments';
let exitCode = 0;
let report;

const pending = new Map();
let sequence = 0;

function rejectPending(error) {
  for (const { reject } of pending.values()) reject(error);
  pending.clear();
}

function send(method, params) {
  const id = ++sequence;
  return new Promise((resolveResponse, rejectResponse) => {
    const timer = setTimeout(() => {
      pending.delete(id);
      rejectResponse(new Error(`Timed out waiting for ${method}`));
    }, 60000);
    pending.set(id, {
      resolve: value => { clearTimeout(timer); resolveResponse(value); },
      reject: error => { clearTimeout(timer); rejectResponse(error); },
    });
    try {
      server.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
    } catch (error) {
      clearTimeout(timer);
      pending.delete(id);
      rejectResponse(error);
    }
  });
}

function attachServer() {
  server.stderr.on('data', chunk => { diagnostics = (diagnostics + chunk).slice(-1000); });
  server.stdin.on('error', rejectPending);
  server.on('error', rejectPending);
  server.on('exit', (code, signal) => {
    if (pending.size) rejectPending(new Error(`MCP server exited (${code ?? signal})`));
  });
  createInterface({ input: server.stdout }).on('line', line => {
    let response;
    try { response = JSON.parse(line); } catch { return; }
    const receiver = pending.get(response.id);
    if (!receiver) return;
    pending.delete(response.id);
    receiver.resolve(response);
  });
}

async function closeServer() {
  if (!server) return;
  try { server.stdin.end(); } catch { /* already closed */ }
  if (server.exitCode !== null || server.signalCode !== null) return;
  await new Promise(resolveExit => {
    const timer = setTimeout(() => {
      try { server.kill(); } catch { /* already closed */ }
      resolveExit();
    }, 1000);
    timer.unref();
    server.once('exit', () => { clearTimeout(timer); resolveExit(); });
  });
}

async function callTool(name, args) {
  const response = await send('tools/call', { name, arguments: { ...args, appPid: pid, documentToken: expectedToken } });
  if (response.error) throw new Error(`${name}: ${response.error.message ?? JSON.stringify(response.error)}`);
  const result = response.result;
  if (!result) throw new Error(`${name}: missing result`);
  if (result.isError) {
    const message = result.content?.find(item => item.type === 'text')?.text ?? JSON.stringify(result);
    throw new Error(`${name}: ${message}`);
  }
  return result;
}

async function textPayload(result, name) {
  const item = result.content?.find(entry => entry.type === 'text');
  if (!item) throw new Error(`${name}: missing text payload`);
  try { return JSON.parse(item.text); } catch { throw new Error(`${name}: invalid JSON payload`); }
}

function verifyState(state) {
  if (!state || typeof state !== 'object') throw new Error('Invalid editor state');
  if (state.documentToken !== expectedToken) throw new Error('Document token mismatch');
  if (!Number.isInteger(state.revision)) throw new Error('Invalid state revision');
  if (state.appPid !== pid) throw new Error(`Editor pid mismatch: ${state.appPid}`);
  return state;
}

async function readState() {
  return verifyState(await textPayload(await callTool('editor_state', {}), 'editor_state'));
}

async function mutate(name, args) {
  const current = await readState();
  return verifyState(await textPayload(await callTool(name, { ...args, revision: current.revision }), name));
}

async function exportRange(movie, inFrame, outFrame) {
  const job = await textPayload(await callTool('editor_media', { operation: 'export', path: movie,
    inFrame, outFrame, revision: (await readState()).revision }), 'editor_media');
  for (let i = 0; i < 300; i++) {
    const progress = (await readState()).mediaExport;
    assert.equal(progress.requestId, job.requestId);
    if (progress.status === 'completed') return;
    assert.equal(progress.status, 'running', progress.error);
    await new Promise(resolve => setTimeout(resolve, 150));
  }
  throw new Error('Export timed out');
}

async function capture(name, expectedFrame) {
  const result = await callTool('editor_preview', { view: 'canvas', maxSide: 640 });
  const payload = await textPayload(result, 'editor_preview');
  const state = verifyState(payload.state);
  assert.equal(state.timeline?.currentFrame, expectedFrame, `${name}: unexpected playhead`);
  const image = result.content?.find(item => item.type === 'image' && item.mimeType === 'image/png');
  assert.ok(image?.data, `${name}: missing PNG image`);
  const bytes = Buffer.from(image.data, 'base64');
  assert.ok(bytes.length >= PNG_SIGNATURE.length && bytes.subarray(0, PNG_SIGNATURE.length).equals(PNG_SIGNATURE), `${name}: invalid PNG`);
  await writeFile(join(outputDir, `${name}.png`), bytes);
  return { bytes, state };
}

try {
  await mkdir(outputDir, { recursive: true });

  step = 'start MCP server';
  server = spawn(executable, [], { windowsHide: true, stdio: ['pipe', 'pipe', 'pipe'] });
  attachServer();

  step = 'initialize MCP';
  const initialized = await send('initialize', {
    protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: 'compositor-agent-media-acceptance', version: '1' },
  });
  if (initialized.error) throw new Error(`initialize: ${initialized.error.message ?? JSON.stringify(initialized.error)}`);
  server.stdin.write(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/initialized' }) + '\n');

  step = 'read initial state';
  const initial = await readState();
  assert.equal(initial.width, 640, 'Initial canvas width must be 640');
  assert.equal(initial.height, 360, 'Initial canvas height must be 360');
  assert.ok(initial.timeline, 'Initial document has no timeline');
  assert.equal(initial.timeline.durationFrames, 96, 'Initial timeline must be 96 frames');
  assert.equal(initial.timeline.framesPerSecond, 24, 'Initial timeline must be 24 fps');
  assert.equal(initial.timeline.currentFrame, 0, 'Initial playhead must be 0');
  assert.ok(Array.isArray(initial.layers) && Array.isArray(initial.timeline.tracks), 'Initial state lacks layers or tracks');
  const baselineLayers = initial.layers;
  const baselineTracks = initial.timeline.tracks;
  const initialPlayhead = initial.timeline.currentFrame;

  step = 'save before.png';
  const before = await capture('before', 0);

  if (mediaPath.endsWith('.tracking.json')) {
    const { video, marker, centers, roi, hidden } = JSON.parse(await readFile(mediaPath, 'utf8'));
    step = 'import reference and tracking marker';
    await mutate('editor_media', { operation: 'import', path: video, frame: 0 });
    const prior = await mutate('editor_layer_import', { path: marker, name: 'Follow', trim: false });
    const tool = 'editor_motion_track';
    const request = { ...roi, path: video, count: centers.length, frame: 0, layerId: prior.activeLayerId, revision: prior.revision };
    step = 'measure reference and reject occlusion';
    const analysis = await textPayload(await callTool(tool, { ...request, operation: 'analyze' }), tool);
    assert.deepEqual(analysis.lost, []);
    assert.ok(Array.isArray(analysis.points), JSON.stringify(Object.keys(analysis)));
    const errors = analysis.points.map(([x,y], i) => Math.hypot(x-centers[i][0], y-centers[i][1]));
    assert.ok(Math.max(...errors) <= 1);
    await assert.rejects(callTool(tool, { ...request, operation: 'apply', path: hidden }), /Lost target/);
    assert.equal((await readState()).revision, prior.revision);
    step = 'apply reviewed path and check one-step undo';
    const reviewed = centers.map(([x, y], i) => [x + (i === 12 ? 0.25 : 0), y]);
    const reviewedState = await mutate(tool, { ...request, operation: 'applyPath', points: reviewed });
    assert.ok(reviewedState.timeline.tracks.length > prior.timeline.tracks.length);
    const reviewedUndo = await mutate('editor_history', { action: 'undo' });
    assert.deepEqual(reviewedUndo.timeline.tracks, prior.timeline.tracks);
    step = 'apply and check undo, redo and stale revision';
    const after = await mutate(tool, { ...request, operation: 'apply' });
    await assert.rejects(callTool(tool, { ...request, operation: 'apply' }), /revision/);
    const undone = await mutate('editor_history', { action: 'undo' });
    assert.deepEqual(undone.timeline.tracks, prior.timeline.tracks);
    const redone = await mutate('editor_history', { action: 'redo' });
    assert.deepEqual(redone.timeline.tracks, after.timeline.tracks);
    const path = join(outputDir, 'Follow.comp');
    await mutate('editor_save', { path });
    const movie = join(outputDir, 'Follow.mp4');
    step = 'export tracked overlay';
    await exportRange(movie, 0, centers.length);
    report = { status: 'passed', path, movie, maxError: Math.max(...errors), frames: centers.length };
  } else if (mediaPath.endsWith('.motion.json')) {
    step = 'set the trial clock';
    const plan = JSON.parse(await readFile(mediaPath, 'utf8'));
    const { fps, frames, background, layers } = plan;
    await mutate('editor_timeline', { operation: 'settings', durationFrames: frames, framesPerSecond: fps });
    const importPNG = async (path, name) => (await mutate('editor_layer_import', { path, name, trim: false })).activeLayerId;
    await importPNG(background, 'Measurement grid');
    const commands = [];
    for (const layer of layers) {
      const layerId = await importPNG(layer.path, layer.name);
      for (const [frame, positionX] of layer.keys) {
        commands.push({ tool: 'editor_timeline', arguments: { operation: 'keyframe', layerId,
          frame, values: { positionX, positionY: layer.y }, interpolation: 'linear' } });
      }
    }
    step = 'write and verify native keys';
    assert.ok(commands.length > 0 && commands.length <= 32);
    const beforeKeys = await readState();
    const after = await mutate('editor_batch', { commands });
    const undone = await mutate('editor_history', { action: 'undo' });
    assert.deepEqual(undone.timeline.tracks, beforeKeys.timeline.tracks);
    const restored = await mutate('editor_history', { action: 'redo' });
    assert.deepEqual(restored.timeline.tracks, after.timeline.tracks);
    const path = join(outputDir, 'Trial.comp');
    await mutate('editor_save', { path });
    const movie = join(outputDir, 'Trial.mp4');
    step = 'export native motion trial';
    await exportRange(movie, 0, frames);
    report = { status: 'passed', path, movie, frames, fps, keyCount: commands.length, undo: true };
  } else if (await stat(mediaPath).then(info => info.isDirectory(), () => false)) {
    step = 'import a pre-rendered animation';
    const metadata = JSON.parse(await readFile(join(mediaPath, 'layer.json'), 'utf8'));
    assert.equal(metadata.width, 640);
    assert.equal(metadata.height, 360);
    assert.equal(metadata.fps, 24);
    const added = await mutate('editor_python_layer', { operation: 'create', path: mediaPath, name: 'Motion', frame: 0 });
    assert.equal(added.layers.find(l => l.id === added.activeLayerId)?.kind, 'python');
    const path = join(outputDir, 'Motion.comp');
    await mutate('editor_save', { path });
    await mutate('editor_timeline', { operation: 'preview', enabled: true });
    for (const frame of [0, Math.floor(metadata.frames / 2), metadata.frames - 1]) {
      await mutate('editor_timeline', { operation: 'seek', frame });
      await capture('frame-' + frame, frame);
    }
    step = 'export native timeline';
    const movie = join(outputDir, 'Motion.mp4');
    await exportRange(movie, 0, metadata.frames);
    report = { status: 'passed', path, movie, frames: metadata.frames, fps: metadata.fps };
  } else if (mediaPath.endsWith('python-bundle')) {
    step = 'render Python bundles';
    const script = join(import.meta.dirname, 'python-layer', 'vetra_render.py');
    const source = await readFile(join(import.meta.dirname, 'python-layer', 'orbit.py'), 'utf8');
    const revised = source.replace('255, 108, 54', '40, 239, 223');
    for (const [directory, code] of [[mediaPath, source], [mediaPath + '-edit', revised]]) {
      await writeFile(directory + '.py', code);
      execFileSync('python', [script, directory + '.py', directory, '--width', '640', '--height', '360',
        '--frames', '48', '--fps', '24'], { windowsHide: true });
    }
    step = 'create Python layer';
    const tool = 'editor_python_layer';
    const added = await mutate(tool, { operation: 'create', path: mediaPath, name: 'Orbit', frame: 5 });
    const layerId = added.activeLayerId;
    assert.equal(added.layers.find(l => l.id === layerId)?.kind, 'python');
    const get = async () => textPayload(await callTool(tool, { operation: 'get', layerId, revision: (await readState()).revision }), tool);
    assert.equal((await get()).source, source);
    const seek = async (name, frame) => {
      await mutate('editor_timeline', { operation: 'preview', enabled: true });
      await mutate('editor_timeline', { operation: 'seek', frame });
      return (await capture(name, frame)).bytes;
    };
    step = 'seek and composite';
    assert.ok((await seek('lead', 4)).equals(before.bytes));
    const first = await seek('first', 5);
    const middle = await seek('middle', 17);
    assert.ok(!first.equals(middle) && !first.equals(before.bytes));
    assert.ok((await seek('tail', 53)).equals(before.bytes));
    step = 'reject incomplete bundle without changes';
    await assert.rejects(mutate(tool, { operation: 'update', layerId, path: outputDir }));
    assert.equal((await get()).source, source);
    const path = join(outputDir, 'Orbit.comp');
    await mutate('editor_save', { path });
    step = 'replace source with identical first frame';
    await mutate(tool, { operation: 'update', layerId, path: mediaPath + '-edit' });
    assert.ok(first.equals(await seek('revised-first', 5)));
    const edited = await seek('revised', 17);
    assert.ok(!middle.equals(edited));
    step = 'undo and redo';
    await mutate('editor_history', { action: 'undo' });
    assert.equal((await get()).source, source);
    assert.ok(middle.equals(await seek('undo', 17)));
    await mutate('editor_history', { action: 'redo' });
    assert.equal((await get()).source, revised);
    step = 'save and reopen';
    await mutate('editor_save', {});
    const copy = join(outputDir, 'Reopened.comp');
    await cp(path, copy, { recursive: true });
    const opened = await textPayload(await callTool('editor_open', { path: copy, revision: (await readState()).revision }), 'editor_open');
    assert.notEqual(opened.documentToken, expectedToken);
    expectedToken = opened.documentToken;
    assert.equal((await get()).source, revised);
    assert.ok(edited.equals(await seek('reopened', 17)));
    assert.ok(first.equals(await seek('reopened-first', 5)));
    step = 'export the reopened clip';
    const movie = join(outputDir, 'Orbit.mp4');
    await exportRange(movie, 5, 53);
    const sums = ffmpeg('-i', movie, '-f', 'framemd5', 'pipe:1').toString().split('\n').filter(line => line.startsWith('0,'));
    assert.equal(sums.length, 48);
    assert.equal(new Set(sums.map(line => line.split(',').at(-1))).size, 48);
    report = { status: 'passed', layerId, path, movie, frames: 48, fps: 24 };
  } else {
  step = 'render a local MP4 outside the editor';
  ffmpeg('-n', '-f', 'lavfi', '-i', 'testsrc2=size=640x360:rate=24:duration=1',
    '-an', '-c:v', 'libx264', '-threads', '2', '-pix_fmt', 'yuv420p', mediaPath);

  step = 'import MP4 at frame 17';
  const imported = verifyState(await textPayload(await callTool('editor_media', {
    operation: 'import', path: mediaPath, frame: 17, revision: before.state.revision,
  }), 'editor_media'));
  assert.equal(imported.timeline.currentFrame, initialPlayhead, 'Import changed the playhead');
  assert.equal(imported.timeline.tracks.length, baselineTracks.length + 1, 'Import must add one track');
  assert.equal(imported.layers.length, baselineLayers.length + 1, 'Import must add one layer');
  const baselineLayerIds = new Set(baselineLayers.map(layer => layer.id));
  const addedLayers = imported.layers.filter(layer => !baselineLayerIds.has(layer.id));
  assert.equal(addedLayers.length, 1, 'Import must add one new layer');
  const importedLayer = addedLayers[0];
  // Timeline records use the manifest's layerID and uppercase UUID format.
  const importedTracks = imported.timeline.tracks.filter(track => track.layerID?.toLowerCase() === importedLayer.id.toLowerCase());
  assert.equal(importedTracks.length, 1, 'Import must add one track for the new layer');
  const importedTrack = importedTracks[0];
  assert.equal(importedTrack.inFrame, 17, 'Imported track must start at frame 17');
  assert.equal(importedTrack.outFrame, 41, 'One second at 24 fps must occupy [17, 41)');

  step = 'enable timeline preview';
  let previewState = imported;
  if (imported.timeline.preview !== true) {
    previewState = await mutate('editor_timeline', { operation: 'preview', enabled: true });
  }
  assert.equal(previewState.timeline.preview, true, 'Timeline preview must be enabled');

  step = 'check frame before the clip';
  await mutate('editor_timeline', { operation: 'seek', frame: 16 });
  assert.ok((await capture('lead', 16)).bytes.equals(before.bytes), 'Clip leaked before frame 17');

  step = 'seek 17 and save start.png';
  const at17 = await mutate('editor_timeline', { operation: 'seek', frame: 17 });
  assert.equal(at17.timeline.currentFrame, 17, 'Seek to frame 17 failed');
  const start = await capture('start', 17);
  assert.ok(!start.bytes.equals(before.bytes), 'Frame 17 matches the blank canvas');

  step = 'seek 29 and save mid.png';
  const at29 = await mutate('editor_timeline', { operation: 'seek', frame: 29 });
  assert.equal(at29.timeline.currentFrame, 29, 'Seek to frame 29 failed');
  const mid = await capture('mid', 29);
  assert.ok(!mid.bytes.equals(before.bytes), 'Frame 29 matches the blank canvas');
  assert.ok(!mid.bytes.equals(start.bytes), 'Playback returned a static poster');
  step = 'compare MCP previews with decoded source pixels';
  verifyPixels('start.png', 0);
  verifyPixels('mid.png', 12);

  step = 'check exclusive end frame';
  await mutate('editor_timeline', { operation: 'seek', frame: 41 });
  assert.ok((await capture('tail', 41)).bytes.equals(before.bytes), 'Clip leaked past frame 40');

  step = 'undo once';
  const last = await readState();
  assert.equal(last.revision, imported.revision, 'Another edit occurred after import; refusing to undo');
  verifyState(await textPayload(await callTool('editor_history', { action: 'undo', revision: last.revision }), 'editor_history'));

  step = 'seek 0 and save after.png';
  const at0 = await mutate('editor_timeline', { operation: 'seek', frame: 0 });
  assert.equal(at0.timeline.currentFrame, 0, 'Seek to frame 0 failed');
  const after = await capture('after', 0);

  step = 'verify undo restoration';
  const layersRestored = isDeepStrictEqual(after.state.layers, baselineLayers);
  const tracksRestored = isDeepStrictEqual(after.state.timeline.tracks, baselineTracks);
  const afterMatchesBefore = after.bytes.equals(before.bytes);
  assert.ok(layersRestored, 'Layers were not restored after undo');
  assert.ok(tracksRestored, 'Tracks were not restored after undo');
  assert.ok(afterMatchesBefore, 'Canvas was not restored after undo');

  report = {
    status: 'passed',
    width: initial.width,
    height: initial.height,
    frameRate: initial.timeline.framesPerSecond,
    durationFrames: initial.timeline.durationFrames,
    import: {
      layerId: importedLayer.id,
      trackLayerId: importedTrack.layerID,
      inFrame: importedTrack.inFrame,
      outFrame: importedTrack.outFrame,
      playhead: imported.timeline.currentFrame,
      playheadUnchanged: imported.timeline.currentFrame === initialPlayhead,
    },
    preview: {
      enabled: previewState.timeline.preview === true,
      startFrame: 17,
      midFrame: 29,
      startDiffersFromBlank: !start.bytes.equals(before.bytes),
      midDiffersFromBlank: !mid.bytes.equals(before.bytes),
      motionVerified: true,
      exactSourceFrames: { 17: 0, 29: 12 },
      outsideClipFrames: [16, 41],
    },
    undo: { layersRestored, tracksRestored, afterMatchesBefore },
    files: ['external.mp4', 'before.png', 'lead.png', 'start.png', 'mid.png', 'tail.png', 'after.png', 'report.json'],
  };
  }
} catch (error) {
  exitCode = 1;
  report = { status: 'failed', step, error: error instanceof Error ? error.message : String(error) };
  if (diagnostics.trim()) console.error(diagnostics.trim());
} finally {
  await closeServer();
}

try {
  await writeFile(join(outputDir, 'report.json'), JSON.stringify(report, null, 2) + '\n');
} catch (error) {
  console.error(`Failed to write report.json: ${error instanceof Error ? error.message : error}`);
  exitCode = 1;
}

if (exitCode === 0) console.log(JSON.stringify(report));
else console.error(JSON.stringify(report));
process.exitCode = exitCode;
