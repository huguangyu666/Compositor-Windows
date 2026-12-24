import assert from 'node:assert/strict';
import { readFile, rm, writeFile, access } from 'node:fs/promises';
import { dirname, resolve } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import { CompositorMcpClient, buildHybridShot, waitForFile, analyzePlanSeparation } from './compositor_shot_builder.mjs';

const rawArgs = process.argv.slice(2);
const mcp = rawArgs[0];
const rawPid = rawArgs[1];
const rawPlan = rawArgs[2];
assert(mcp && /^\d+$/.test(rawPid ?? '') && rawPlan,
  'Usage: node agent-team-compose.mjs <MCP exe> <isolated editor PID> <plan.json> [--editors pid1,pid2] [--no-export]');
const extraEditorsIdx = rawArgs.indexOf('--editors');
const cliEditors = extraEditorsIdx >= 0 && rawArgs[extraEditorsIdx + 1]
  ? rawArgs[extraEditorsIdx + 1].split(',').map(v => Number(v.trim())).filter(n => Number.isInteger(n) && n > 0)
  : [];
const skipExport = rawArgs.includes('--no-export');

const destinationPid = Number(rawPid);
const planPath = resolve(rawPlan);
const root = dirname(planPath);
const plan = JSON.parse((await readFile(planPath, 'utf8')).replace(/^\uFEFF/, ''));
const stage = file => resolve(root, file);
const events = [];
function log(phase, fields = {}) {
  const event = { phase, at: new Date().toISOString(), ...fields };
  events.push(event);
  console.log(JSON.stringify(event));
}

const sceneMcpExe = plan.sceneMcpPath ? stage(plan.sceneMcpPath) : mcp;
const workerPids = cliEditors.length
  ? cliEditors
  : (Array.isArray(plan.sceneEditorPids) && plan.sceneEditorPids.length
      ? plan.sceneEditorPids.map(Number)
      : [plan.sceneEditorPid ?? destinationPid]);

async function addAudio(client) {
  await client.edit('editor_timeline', { operation: 'preview', enabled: false });
  await client.edit('editor_timeline', { operation: 'seek', frame: 0 });
  await client.edit('editor_media', { operation: 'import', path: stage(plan.audio) });
}

async function prepareShot(shot, workerPid) {
  let reuse = false;
  if (shot.reuseExisting !== false && !shot.forceRebuild) {
    try {
      await access(stage(shot.project + '/manifest.json'));
      const prior = JSON.parse(await readFile(stage(shot.project + '/manifest.json'), 'utf8'));
      if (prior.timeline?.durationFrames === shot.frames) {
        reuse = true;
      }
    } catch (error) {
      if (error.code !== 'ENOENT') throw error;
    }
  }
  if (reuse) {
    log('shotReused', { name: shot.name, project: shot.project });
    return;
  }
  if (shot.source && !shot.layers) {
    await waitForFile(stage(shot.source));
  }
  await buildHybridShot({
    mcpExe: sceneMcpExe,
    appPid: workerPid,
    shot,
    fps: plan.fps,
    width: plan.width,
    height: plan.height,
    rootDir: root,
    assets: plan.assets,
  });
  log('shotSaved', { name: shot.name, project: shot.project, pid: workerPid, mode: shot.layers ? 'hybrid' : 'web_scene' });
}

const mainClient = new CompositorMcpClient(mcp, destinationPid);
try {
  const initial = await mainClient.readyState();
  assert.equal(initial.path, null, 'Launch a separate editor with an untitled document for this run.');
  log('assemblyStarted', { appPid: destinationPid, workerPids });

  let deconstruction = null;
  for (const cand of [plan.deconstruction, 'deconstruction.json', 'decon/deconstruction.json'].filter(Boolean)) {
    try {
      deconstruction = JSON.parse((await readFile(stage(cand), 'utf8')).replace(/^\uFEFF/, ''));
      break;
    } catch {}
  }
  const sepSummary = analyzePlanSeparation(plan, deconstruction);
  log('elementSeparationSummary', sepSummary);
  if (plan.strictSeparation && sepSummary.warningCount > 0) {
    throw Error(`Element separation validation failed (${sepSummary.warningCount} warning(s)): ${sepSummary.warnings.join('; ')}`);
  }

  const queue = [...plan.shots];
  await Promise.all(
    workerPids.map(async pid => {
      while (queue.length > 0) {
        const shot = queue.shift();
        if (!shot) break;
        await prepareShot(shot, pid);
      }
    })
  );

  await mainClient.newSequence({ width: plan.width, height: plan.height, fps: plan.fps, durationFrames: plan.frames, loop: false });
  const placed = [];
  for (const shot of plan.shots) {
    const landed = await mainClient.edit('editor_shot', { path: stage(shot.project), name: shot.name, frame: shot.start });
    assert.equal(landed.outFrame, shot.start + shot.frames);
    placed.push({ shot, ...landed });
    log('shotInserted', { name: shot.name, layerId: landed.layerId, start: landed.inFrame, end: landed.outFrame });
  }
  if (plan.verifyReplacement && placed.length > 0) {
    const { shot, layerId } = placed[Math.floor(placed.length / 2)];
    const replacement = await mainClient.edit('editor_shot', {
      path: stage(shot.project), name: shot.name, frame: shot.start, replaceLayerId: layerId,
    });
    assert.notEqual(replacement.layerId, layerId);
    const undone = await mainClient.edit('editor_history', { action: 'undo' });
    assert(placed.every(group => undone.layers.some(layer => layer.id === group.layerId)));
    assert(!undone.layers.some(layer => layer.id === replacement.layerId));
    log('shotReplacementAndUndoVerified', { restoredLayerId: layerId });
  }
  if (plan.audio && !plan.sceneEditorPid) await addAudio(mainClient);
  const projectOut = stage(plan.project);
  await rm(projectOut, { recursive: true, force: true });
  const saved = await mainClient.edit('editor_save', { path: projectOut });
  assert.equal(saved.dirty, false);
  log('roughCutSaved', { project: plan.project });

  let exportClient = mainClient;
  let extraExportClient = null;
  try {
    if (plan.sceneEditorPid && plan.sceneEditorPid !== destinationPid) {
      extraExportClient = new CompositorMcpClient(sceneMcpExe, plan.sceneEditorPid);
      const reopened = await extraExportClient.edit('editor_open', { path: projectOut });
      extraExportClient.ownerToken = reopened.documentToken;
      assert.equal(reopened.timeline.durationFrames, plan.frames);
      exportClient = extraExportClient;
      log('roughCutReopened', { appPid: plan.sceneEditorPid });
      if (plan.audio) {
        await addAudio(exportClient);
        await exportClient.edit('editor_save', {});
        log('audioSaved');
      }
    }
    if (!skipExport && plan.video) {
      const videoOut = stage(plan.video);
      await rm(videoOut, { force: true });
      const job = await exportClient.edit('editor_media', { operation: 'export', path: videoOut, inFrame: 0, outFrame: plan.frames });
      log('exportStarted', { video: plan.video, requestId: job.requestId });
      let lastBucket = -1;
      for (let attempt = 0; attempt < 900; attempt++) {
        await delay(1500);
        let state;
        try { state = await exportClient.call('editor_state'); }
        catch { continue; }
        const progress = state.mediaExport;
        if (!progress || progress.requestId !== job.requestId) continue;
        const bucket = Math.floor(progress.completedFrames / 100);
        if (bucket !== lastBucket) {
          log('exportProgress', { frames: progress.completedFrames, total: progress.totalFrames });
          lastBucket = bucket;
        }
        if (progress.status === 'completed') {
          assert.equal(progress.completedFrames, plan.frames);
          log('exportCompleted', { video: plan.video, frames: progress.completedFrames });
          break;
        }
        if (['failed', 'cancelled', 'canceled'].includes(progress.status)) throw Error(progress.error ?? progress.status);
      }
      assert.equal(events.at(-1).phase, 'exportCompleted', 'Export did not finish before the observation deadline.');
    }
  } finally {
    extraExportClient?.close();
  }
} finally {
  mainClient.close();
  await writeFile(stage(plan.log ?? 'assembly-timing.json'), JSON.stringify(events, null, 2) + '\n');
}
