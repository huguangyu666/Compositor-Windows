# Testing

The Windows solution contains focused Core and Renderer test projects, an app-infrastructure project
that compile-links the editor's own logging source, plus the reusable `tools/verify-port.ps1`
protocol/startup smoke and `tools/run-app-probe.ps1` in-window probe driver. It does not currently
contain a full WinUI UI automation suite or a dedicated MCP protocol test project.

## Run tests

The November 4 source checkpoint `793b780f` passed **2,108 Core + 40 Renderer + 133
app-infrastructure tests (2,281 total)** in Release, with no failures or skips. App x64 Release
and MCP Release builds also passed. This is focused source verification, not a new full App
acceptance. See the [repository baseline](repository-baseline-2026-11-04.md) for commands,
local evidence and limits. Earlier totals below belong to their dated runs.

The dedicated `--project-open-probe` runs twelve App checks for picker cancellation, one discard
confirmation, newer-open ordering, document retirement, edits during decode, cancellation and fault
visibility, plus reopening from a presented recent menu without reparenting its Clear command.
It is included in `ci/verify-all.ps1`; see [the original project-open report](project-open-ownership-2026-10-23.md)
and [the recent-menu regression](handoffs/ai-image-2026-10-27.md#重开验收发现的最近菜单异常2026-10-28).
The adjacent `--project-save-probe` checks eleven cases covering retired pickers/writers, captured
metadata and active pixel buffers, serial saves, new edits/drafts and Save As destinations.
It is included in the same entry point; see [the save report](project-save-ownership-2026-10-23.md).

From the repository root on Windows:

    dotnet test Windows\Compositor.Windows.slnx --verbosity minimal

For a focused suite:

    dotnet test Windows\tests\Compositor.Core.Tests\Compositor.Core.Tests.csproj --verbosity minimal
    dotnet test Windows\tests\Compositor.Renderer.Tests\Compositor.Renderer.Tests.csproj --verbosity minimal
    dotnet test Windows\tests\Compositor.App.Infrastructure.Tests\Compositor.App.Infrastructure.Tests.csproj --verbosity minimal

The full integration run at `fff41ced` passed 2055 Core + 40 Renderer + 97 app-infrastructure tests,
2192 total (artifacts/ci-test-results and artifacts/verify-all-summary.json). The subsequent API-only
patch at `0a698679` passed 104 app-infrastructure tests and all four AI App groups, with Debug/Release
builds at zero warnings/errors. Core/Renderer and the full app suite were not rerun for that patch.

The 2026-10-28 live UI check also completed one Flare API image edit, original/result comparison,
accept-as-layer, undo/redo and save/reopen. Reopening exposed a WinUI recent-menu reparenting fault,
fixed in `630f6219`: Open 12/12 in visible and default hidden starts, tab-switch 22/22,
and Debug/Release builds at zero warnings/errors. These focused runs preceded the commit and truthfully
record `9dd904a8` with `productTreeDirty=true`; the full 21-step suite was not rerun for the menu patch.
See [AI acceptance notes](handoffs/ai-image-2026-10-27.md).

The live MCP bridge adds a fifth AI App group. Focused verification on the uncommitted patch over
`a9983676` passed 5/5, including the real stdio process, stale targets, UTF-8 paths, protected pixels,
AI acceptance/history, color-mask undo/transparent layer previews, export/save/open, expansion and
cancellation. Save 11/11 and package/watcher interoperability also passed; Debug/Release and MCP
Release built with zero warnings/errors. Evidence uses `editor-mcp-color-final-process.json`,
`editor-mcp-save-process.json` and `editor-mcp-interop-process.json` under
`artifacts/probe-evidence/`, with `productTreeDirty=true`. The old six-tool discovery assertion was
observed failing, then updated to validate the exact 18-tool catalog. The package smoke passed
afterward. No new full 21-step run is claimed.

A fresh real Flare expansion on product commit `495c8d0c` also passed through MCP: 1280×800 →
1728×864, all 468,992 added pixels opaque, zero changed original pixels, matching accept/undo/redo
previews and matching saved-package reload/export. Evidence is
`artifacts/api-live-20261028/expansion-mcp-check.json`. The saved-package check independently opens
disk through the standalone MCP renderer; it is not an application restart or a full-suite rerun.

The dated slices below - [logging](qwen-task01-logging-result.md),
[PSB entry](qwen-nightly-d01-psb-entry-2026-10-11.md),
[incremental save](qwen-nightly-d07-incremental-save-2026-10-11.md),
[dither cancellation](qwen-nightly-a06-dither-cancellation-2026-10-11.md) - keep their own
slice-era numbers as historical evidence; earlier 1100/1134-style totals were cited the same way.
The logging suite's own drain and join waits are test-side budgets, not the product's 2-second
exit budget, which is what stops them failing on a loaded machine
([bounds note](qwen-nightly-d12b-logging-suite-bounds-2026-10-11.md)).

The `--ai-image-probe` adds four real-window groups using simulated HTTP responses: selection
preview/compare/candidates/accept/save/undo, expansion, cancellation and retired-document results.
It is included in `verify-all -Level app`, with isolated preferences so it cannot replace saved
user credentials. Real account/API generation still requires separate authenticated acceptance.
New `run-app-probe` reports, logs and process records go to ignored `artifacts/probe-evidence/`;
historical evidence already linked from these documents retains its original path.

The [PSD budget follow-up](psd-budget-2026-10-10.md) adds 26 tests for predecode limits,
canvas windows, masks, atomic rejection and saved-file round trips. Two new App probe groups
cover crop notices, GPU upload/history and captured per-file remaining budgets; 100 groups pass.
The [PSD boundary follow-up](psd-bounds-2026-10-10.md) adds 24 checks for bounded sections,
length overflow, Unicode and RLE metadata allocation, with independent fixed legal PSD/PSB pixels.
Full input-file reads, cooperative decode cancellation, process peaks and physical import acceptance remain open.
The [external audit follow-up](audit-followup-2026-10-10.md) adds 16 guide-file checks: canonical
v8–11 JSON, lowercase output, exact legacy Windows spelling migration and invalid enum values.
The hand-authored contract fixture is independent of Windows serialization; actual Mac-generated
package exchange still needs separate acceptance. Run `./Windows/ci/test-windows.ps1` from the
repository root to select .NET 9 and write Core/Renderer TRX files. The adjacent workflow template
is prepared, not active hosted CI. The row partition experiment and its seven tests were reverted
after App budget failures; its seven tests and historical experimental count are excluded from this baseline.
See the [presentation report](bgra-presentation-performance-2026-10-10.md) for dirty-row bytes,
all channel/alpha values, vector tails, shared-buffer/empty-band boundaries, software checks and
full-frame controls. See the [batch display report](cubic-mask-display-performance-2026-10-10.md) for byte, boundary,
software fallback and performance checks. With only AVX2 disabled, 75 checks pass and the existing
portable gray performance gate fails; this does not establish its performance budget. Re-run the
commands on the current checkout before using this count as evidence for a new change.

## Test ownership

Compositor.Core.Tests covers:

- manifest naming, enum strings, serialization and round trips;
- version gates, validation failures, hierarchy and clipping-mask graphs;
- project load/save, atomic save behavior, orphan cleanup, digest calculation and file limits;
- CPU blend modes, transformed sampling, groups, opacity, raster/live masks, and adjustments;
- edit history, crop/canvas bounds, selections, brush/eraser painting, and mask painting.
- text re-editing, transformed anchors, immutable pixel replacement, single-step history,
  live-text retirement after painting/cutting, and v11 styled-text round trips;
- winding lasso rasterization, concave/crossing outlines, antialiasing, selection combination,
  and painting through an explicit empty selection;
- source selection-command rules, contracted empty bounds, ellipse antialias, immutable worker
  sampling input, shared Color Range coverage/preview and empty-stroke rejection without copies;
- shared outline translation outside the canvas, AA/feather/hit testing, contours, projected
  coverage, morphology and oversized selection/content history budgets;
- gradient pixel/mask drafts, expanded grids, transform/selection mapping and single-step history;
  24 P78 frame hashes, snapshot/cache reuse, dependency dirty bounds and cancel restoration;
- transform inspector drafts: exact numeric fields, scale/rotation/ratio, linked/unlinked masks,
  visible multi-layer/folder members, shape resize, stale rejection and batched dependency bounds;
- upright resize snapping, proportional/center/flip/minimum-size cases, source rotation midpoint
  rounding, and duplication that preserves detached text/shape/effects/mask metadata;
- floating-selection document-grid lift/cut, temporary sibling, source-grid merge, mask alignment,
  no-op/Redo, metadata retirement, folded warp overlap/flips, selection affine/perspective mapping,
  warm pixel reuse/bounds, stride, cancellation/stale rejection and memory limits;
- solo-mask old/new placement bands at full/half render scale, off-canvas return, in-place
  metadata changes and stationary partial updates;
- spot healing: 21 original C pixel fixtures and stroke cancellation, stale-result rejection,
  feather clipping, transform mapping, attached/placed masks, budgets, and single-step history.

Compositor.Renderer.Tests covers conversion of premultiplied RGBA surfaces to WinUI-ready BGRA,
checkerboard presentation, and dirty-region presentation behavior.
It also covers original viewport/DPI math, fit/resize/zoom anchors, unrestricted pan, keyboard
zoom levels, pixel ruler steps and negative coordinates, and composited palette color conversion.

Compositor.App.Infrastructure.Tests compile-links `src/Compositor.App/AppLogging.cs`, so it drives the
production logging implementation without activating WinUI: a stuck sink keeps the caller free, order
survives one and many producers, a threefold backlog drops diagnostics and keeps errors, oversized
Unicode truncates inside its byte ceiling, rotation stays under the file and byte limits, create /
write / flush / rotate / prune faults are counted and retried with a backoff, and the drain, the
per-process file naming and the session cleanup leave foreign files alone.
`ProjectWatcherTests` in Compositor.Core.Tests covers the external-change contract on the real file
system: a burst is one change, an unreadable manifest does not swallow the next change, a retired
watcher publishes nothing.

Debug App probes `--workspace-probe`, `--navigation-probe` and `--transform-probe` exercise actual controls and
production interaction helpers. The navigation probe checks XAML transforms, numeric focus,
GPU physical-pixel display, guide drafts/history and a held render that finishes after window close.
These are programmatic checks; routed physical mouse, pen and touch inputs remain separate acceptance.
See the [navigation report](navigation-port-2026-10-08.md) for raw outputs and limitations.
The transform probe adds real TextBox focus/input, persistent cancel, multi-layer and independent
mask GPU/history checks, first ListView extended selection, cancellation during a render and
shrinking/committing while a preceding draft is held. Its original failing GPU output is retained
in the [transform report](transform-port-2026-10-09.md), with source and physical acceptance gaps.
The workspace probe also covers ordered selection Undo/Redo, Add after queued Undo or a failed
worker, mixed paint/selection history with GPU clipping, and Color Range preview/cancel/single
commit/stale document rejection. See the [selection report](selection-history-2026-10-09.md)
for the retained failures, 4K dispatch versus ready timings and remaining manual acceptance.
It also checks drag/nudge/snap/autoscroll, real TextBox focus, off-canvas re-grabbing, shared pending
contours and translated paint GPU/history. See the [movement report](selection-move-2026-10-09.md).
Selected-pixel checks add premultiplied lift/source-over, fixed-grid clipping, rotated/scaled/flipped
layers, mask growth/placement, stale-result rejection and one pixel/selection Undo. The workspace
probe also checks Ctrl/Alt/Shift, queued pixel arrows, real focus cancellation, held-worker release,
owner replacement, four mask/effects GPU combinations and small-selection 4K frames. Frame-dependent
checks wait for rendering/upload as well as selection readiness. See the [pixel report](pixel-move-2026-10-09.md).
The [Core floating report](floating-selection-core-2026-10-09.md) records 39 Core tests and CPU-only
samples, including solo-mask placement and an unresolved intermittent Gaussian allocation assertion.
The transform App probe now adds 16 floating behavior groups: temporary rows/affine outline,
GPU merge/cancel, exact history/Redo, real focus, held-worker tool/layer transitions, retired owner
barriers, expected cancellation, four mask/effects combinations, pending-selection entry and Undo
during preparation. A 4K small-selection frame sample and production output barrier + real store
save/reload check are included. Focus checks wait for GotFocus before frame idle. These are
programmatic checks; distortion, full menus and physical input remain pending. See the
[App report](floating-selection-port-2026-10-09.md) for raw failures, results and measurement limits.
The continuation slice adds ten floating Alt groups: exact merged-source copy/grab geometry,
two ordered Undo steps, no-motion/no-op boundaries, ready-copy cancel, held-reader release/capture,
cancel/owner/output and a copy triggered after output was already queued. GPU buffers are compared
with full composition. Focus fixtures await the routed GotFocus event, and layer switches await
the actual target before checking idle. See the [continuation report](floating-continuations-2026-10-09.md).
Eight target groups cover preparing/ready Ctrl thumbnails and mask copies, a real merge/copy
queue gap, serial global/inspector target changes, same-layer persistent drafts, active strokes,
missing masks, queued primary changes and retired owners. Input/publication failure counters
reject runs that recover through a full redraw. Transform now has 67 passed groups; the
[target report](floating-targets-2026-10-09.md) preserves rejected runs and native list diagnostics.

The tests are algorithmic and component-level. They do not establish performance on large
photographs, every Windows version, every MCP client, or user-facing accessibility.

## Build verification

    dotnet build Windows\src\Compositor.App\Compositor.App.csproj -p:Platform=x64 -p:RuntimeIdentifier=win-x64
    dotnet build Windows\tools\Compositor.Mcp\Compositor.Mcp.csproj

These verify that the WinUI app and the standalone MCP process compile for the configured target.
The MCP executable can be launched by an MCP client for manual checks; direct interactive shell
launch will wait for stdin.

## Manual acceptance

For changes that affect the user workflow, run a small project through these checks:

1. Launch the app and create a new project.
2. Save it, close/reopen it, and confirm the visible stack and canvas persist.
3. Import a transparent PNG and a JPEG; confirm natural-size layer placement and transparency.
4. Change visibility, opacity, blend mode, order, and transform; save and reopen.
5. Try selection-constrained painting, mask painting, crop, undo, and redo when those paths change.
6. Export PNG and JPEG; confirm PNG alpha and white JPEG background.
7. Edit the project using an MCP client while the app is open; confirm a clean document reloads.
8. With unsaved app edits, confirm an external write does not silently replace the in-memory state.
9. Open a macOS-created .comp fixture and save a copy; inspect that supported metadata and assets
   remain valid on both platforms.

For MCP changes, also verify initialize, tools/list, open_project, the changed tool, and export
with a real client. The smoke script sends initialize, validates the 18-tool catalog and all six
saved-package tools, validates
the responses/export and stale-text retirement, and optionally starts the app:

    pwsh -NoProfile -File Windows/tools/verify-port.ps1 -LaunchApp

Pass `-AppPath <path-to-Compositor.App.exe>` to verify an isolated build while preserving another
running acceptance version. The smoke closes only the process it starts, and points the launched
editor's log at its own temporary directory ([logging](logging.md)).

In-window probes run through the tracked driver, which isolates the child log directory, deletes the
report before launching, then reads the file for that PID after the process left:

    pwsh -NoProfile -Command "& './Windows/tools/run-app-probe.ps1' -AppPath './Windows/artifacts/<build>/Compositor.App.exe' -LogDirectory 'Windows/artifacts/<logs>' -EvidencePrefix <prefix> -Argument '--transform-probe' -ReportFile 'transform-probe.json' -ExpectedGroups 164"

164 is the FULL foreground chain. An agent run without window focus stops at the focus
probe's precondition and lands 152 passed groups with an otherwise clean report - the gap
is the human click, not a product fault (the port-status ledger carries the focus-wall
entries). The same wall ends a headless --workspace-probe at 203 of 207.

`--logging-probe` (bounded backlog, cancelled close, exit drain), `--lifetime-probe` (render target
released at a document switch), `--watcher-probe` (an unreadable external write is reported and
the next change still lands) and `--recovery-probe` (a fault inside the unsaved-changes confirmation
leaves the window open, editable and closable again) are the DEBUG slices added with the 2026-10-11
logging and stability
work. Four counted groups joined the existing probes that same night:
`ditherEngineStopsWhenRetiredMidRun` in Transform (retiring a running engine releases the worker
thread instead of letting it finish, measured against the same-process full run),
`selectionCancellationStopsSupersededBuild` in Workspace (a superseded 4K selection build stops
mid-sweep), `floatingCopyPressWhileParkedCannotStrandCompletion` in Transform (a press that lands
while a copy gesture is parked on its reader neither replaces that gesture nor signals its
Completion early) and `selectionOutlineBuildCostMeasured` in Workspace (one outline build's run
count and its worker/UI split, which is where a 4K lasso's 53 148 figures cost 523-680 ms on the UI
thread). The Workspace probe's pixel-arrow group also waits for the undo it starts now
(`selectedPixelArrowUndoWaitsForChain` records the observed offsets), which is what lets all 48 of
its groups run in one pass; the production queue needed no change.
The driver refuses a run that dropped log records, reused an old report, timed out, or logged
an exception outside its own declared injection, and writes the PID, start time, exit code, group
count and output DLL hashes next to the retained report. When several instances of one build run a
probe at the same time they cannot share one report name, so a process that loses that race writes
`<report>-<pid>.json` and the driver reads that file for its PID
([why this matters](qwen-nightly-a05b-probe-report-race-2026-10-11.md)).

It requires PowerShell 7 and built app/MCP binaries. Error paths, notifications and repeated calls
still need a dedicated protocol regression suite. The watcher itself now has Core tests
(`ProjectWatcherTests`) and the App slice above, but actual text and
lasso, gradient, and healing mouse/keyboard workflows remain manual acceptance items.

## Pixel tests

Use tiny hand-computed surfaces for blend and adjustment formula changes. Include transparent and
partially transparent pixels, since storage is premultiplied. For resampling, cover identity,
whole-pixel rotation, fractional translation, edge transparency, and each sampling mode.

Do not use screenshots alone to validate compositing output. Compare pixel buffers or decoded
exports against explicit expected values.

For optional spot-healing fixture regeneration, use
`pwsh -NoProfile -File Windows/tools/generate-healing-reference.ps1` with Visual Studio C++ build
tools installed. It compiles the unmodified original C routine; regular tests use checked-in
hashes and require no C++ runtime. See [fixture provenance](../tests/Compositor.Core.Tests/Fixtures/README.md).

## Final repository checks

    git diff --check
    git status --short

Confirm no macOS files changed as part of a Windows-only task.
