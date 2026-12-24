# Development

This guide covers changes to the Windows implementation. Root-level Swift sources belong to the
macOS application and are outside the Windows solution.

## Environment

- Windows 10 version 1809 or later; Windows 10 SDK 10.0.19041 is the target.
- .NET 9 SDK and NuGet restore access.
- Visual Studio with the Windows App SDK/WinUI workload is optional for editing; command-line
  builds use the project SDK and NuGet packages.
- PowerShell is used in the command examples.

## Repository boundaries

    Windows/
      Compositor.Windows.slnx
      Directory.Build.props
      src/
        Compositor.Core/       Project model, store, WIC, editing and compositor
        Compositor.Renderer/   Core surface to WinUI bitmap presentation
        Compositor.App/        WinUI 3 editor
      tests/
        Compositor.Core.Tests/
        Compositor.Renderer.Tests/
        Compositor.App.Infrastructure.Tests/   app logging, compiled from the same source
      tools/
        Compositor.Mcp/        stdio MCP process
      docs/

Keep UI event handling in Compositor.App, pixel and project rules in Compositor.Core, and WinUI-only
pixel presentation in Compositor.Renderer. The Core project is Windows-targeted because WIC is
part of its imaging API.

## Change workflow

1. Read the nearest implementation and tests before changing a behavior.
2. Identify whether the change affects serialized format, compositing, edit state, UI interaction,
   or external automation.
3. For a format change, update the root docs/project-format.md, Windows format docs, validators,
   serializers, fixtures, and round-trip tests together.
4. Keep file writes compatible with the asset-first, atomic-manifest-last protocol.
5. Add focused tests at the boundary that owns the behavior.
6. Run focused tests and affected app/MCP builds; reserve the full suite for stage delivery.
7. Review git diff --check and confirm the macOS project remains untouched.

## Project format policy

The current ProjectManifest.CurrentVersion is 11. The validator contains version gates matching
the macOS project store. A change that adds a serialized field or changes the meaning of existing
data requires a documented format decision. Bump the version only when the cross-platform format
contract calls for it; update both platform implementations and the root format document. An
additive optional field can still require a compatibility decision even when old readers can
ignore it.

When adding support for an existing field, test both preservation and behavior. An unknown future
field is not automatically preserved just because the serializer ignores it. Opaque preservation
must be explicit in the model, as it is for the current shape and effects JSON values.

## Coding conventions

- Follow surrounding naming, formatting, and comment density.
- Use American spelling in code and UI.
- Nullable reference warnings are errors through Directory.Build.props.
- Keep pixel buffers premultiplied RGBA8 unless a format or platform API boundary requires a
  conversion.
- Use deterministic tests with small fixtures for pixel math and project validation.
- Avoid UI-specific types in the Core editing and compositing algorithms.

## Build commands

    dotnet restore Windows\Compositor.Windows.slnx
    dotnet build Windows\Compositor.Windows.slnx -p:Platform=x64
    dotnet build Windows\src\Compositor.App\Compositor.App.csproj -p:Platform=x64 -p:RuntimeIdentifier=win-x64
    dotnet build Windows\tools\Compositor.Mcp\Compositor.Mcp.csproj
    dotnet test Windows\Compositor.Windows.slnx --verbosity minimal

The app targets x64 and ARM64 runtime identifiers. The test projects and current manual acceptance
baseline are x64 Windows.

## Focused interaction checks

From `Windows/ci`, set `COMPOSITOR_MASK_SCROLL_ONLY=1` and run the Debug app with
`--workspace-probe` to check mask-copy edge scrolling. Clear the variable afterward; unset keeps
the complete Workspace probe. The scoped `workspace-probe.json` has `scope=mask-copy-autoscroll`
and four groups, covering stationary scrolling, direction/stop behavior, copying onto a revealed
layer with one Undo/Redo, and cancellation/document replacement. It exercises production gesture
methods and the real WinUI scroll viewer/timer, without injecting mouse input.

On 2026-10-24, these four groups and 30 `MaskThumbnailTests` passed; the Debug app built with zero
warnings/errors. Full foreground acceptance remains separate. Raw runs from this change are in
`artifacts/mask-scroll-20261024`, rather than additional files in the documentation directory.

Set `COMPOSITOR_VISIBILITY_SWIPE_ONLY=1` with `--workspace-probe` for four focused eye-swipe groups:
uniform visibility and one Undo, keyboard/foreign-edit behavior, scrolling onto new rows, and
gesture/document retirement. Clear either scope variable before running the full Workspace probe.
On 2026-10-24, these four groups, the four mask-scroll regression groups, and 13 visibility/coalescing
unit tests passed. The App built with zero warnings/errors. These checks call production gesture
methods and verify GPU pixels; actual mouse capture remains a foreground acceptance check.
Raw runs are in `artifacts/visibility-swipe-20261024`.

Set `COMPOSITOR_LAYER_SELECTION_ONLY=1` with `--workspace-probe` for 17 focused selection/drag
groups. On 2026-10-24, they passed alongside the four eye-swipe and four mask-scroll groups;
the Debug App built with zero warnings/errors. Checks cover native range membership, primary/empty
selection, queued input, GPU pixels, group-move Undo, and the existing layer/effect drop scenarios.
They call native selection APIs, without injecting Ctrl/Shift mouse or keyboard events. Each row
now owns a retained ListViewItem; generated containers with Grid items failed during reordering,
and layout/selection-reset experiments did not fix that path. Raw runs, including failures, are in
`artifacts/layer-selection-20261024`. Actual pointer and keyboard acceptance remains separate.

Set `COMPOSITOR_LAYER_DELETION_ONLY=1` with `--workspace-probe` for seven deletion groups. On
2026-10-24, they and 49 focused deletion/document/folder unit tests passed; the Debug App built
with zero warnings/errors. Checks cover batch/folder Undo, native selection queued behind a reader,
Cancel/Remove Links/Bake, stale choices, source pixels, GPU publication and document retirement.
The dialog answers are injected through the existing project-dialog probe; modal layout and actual
pointer input remain acceptance work. Raw runs are in `artifacts/layer-deletion-20261024`.

Set `COMPOSITOR_DELETE_KEY_ONLY=1` with `--workspace-probe` for six key-target groups. On
2026-10-24, they and the seven batch-deletion regression groups passed, alongside 76 focused
selection/fill/mask tests and a zero-warning/error Debug App build. Inputs go through the same
matcher/action used by PreviewKeyDown, without OS key injection. Checks cover pixel/mask/layer
priority, empty selections, field/modifier guards, rebinding, lasso vertices, Undo and retirement.
Raw runs are in `artifacts/delete-key-20261024`. Physical key acceptance remains separate.

Selection clears now prepare on a worker and publish through the serial input queue. Set
`COMPOSITOR_CLEAR_WORKER_ONLY=1` with `--workspace-probe` for five groups covering pixel/mask
preparation, responsive dispatch, one Undo, stale sources, retirement and no-op cleanup. These,
the six key-target and seven layer-deletion groups, and 80 focused Core tests passed on 2026-10-24;
the Debug App built with zero warnings/errors. `COMPOSITOR_CLEAR_PERF_ONLY=1` selects one 4K
performance group. Fresh baseline/candidate processes each measured a single clear on a 4096-square
white document with selection (512,512,3072,3072): dispatch blocking was 178.33/6.00ms, frame ready
250.70/249.68ms, and maximum UI heartbeat gap 178.96/33.62ms. These are single samples, not medians;
the improvement is responsiveness. The 4K probe checks source/selection preservation, Undo/Redo and
two GPU pixels; small worker fixtures compare complete output. Evidence is in
`artifacts/async-clear-20261024` (baseline PID 28768, candidate 35136, worker 37828, keys 33972,
deletion 27300). No full-suite or physical-key acceptance was performed for this slice.

Set `COMPOSITOR_EFFECT_ROWS_ONLY=1` with `--workspace-probe` for six effect-row groups. On
2026-10-24 these, 17 layer-selection/drop groups and six delete-key groups passed, along with
77 focused effect/copy/store/validation/manifest tests and a zero-warning/error Debug App build.
Checks use the real row buttons and eye automation providers, plus the production edit/delete
actions; physical double-click and Alt-drag acceptance remains open. Selection reuses controls and
does not render or add history. The Core tests also cover hidden settings surviving edits, copies
and Undo. Raw runs are in `artifacts/effect-rows-20261024`; no full suite was run for this slice.

Set `COMPOSITOR_THUMBNAILS_ONLY=1` with `--workspace-probe` for five canvas-thumbnail groups.
On 2026-10-24 these, 17 selection/drop, six effect-row and four mask-autoscroll regression groups
passed; all 40 Renderer tests passed, including seven new thumbnail cases. The Debug App built
without warnings/errors. Checks cover aspect/placement pixels, independent masks, cache reuse,
resize, Undo and settled transform preview/Cancel. Evidence is in `artifacts/layer-thumbnails-20261024`.
These use the Windows sampler; Mac pixel comparison and physical-pointer acceptance remain open.
No full solution suite was run for this slice.

Set `COMPOSITOR_DRAG_LIFETIME_ONLY=1` with `--workspace-probe` for five layer/effect drag groups.
On 2026-10-24 these and the 17 selection/drop and six effect-row groups passed; the Debug App
built without warnings/errors. Checks cover matching-ID document replacement, cancellation,
old completion versus a newer session, move/copy Undo and rejected/outside drops. They exercise
production session/drop methods, not OS drag injection. Evidence is in
`artifacts/layer-drag-lifetime-20261024`. No full suite was run for this slice.
The [WinUI ListViewBase source](https://github.com/microsoft/microsoft-ui-xaml/blob/main/dxaml/xcp/dxaml/lib/ListViewBase_Partial_Reorder.cpp)
already requests edge scrolling in OnDragOver when routing remains unhandled; this change preserves
that path rather than adding another timer. Physical drag/edge-scroll acceptance remains open.

Set `COMPOSITOR_LAYER_CONTEXT_ONLY=1` with `--workspace-probe` for seven context/thumbnail groups.
On 2026-10-24 these, 17 selection/drop, six effect-row and six delete-key groups passed, alongside
79 focused document/selection/mask tests. The Debug App built without warnings/errors. Checks show
real MenuFlyouts and invoke their command peers, covering multi-selection, copy/delete Undo, mask
creation/selection consumption, stale owners, content editors and disabled draft commands. Actual
right-click positioning, double-click routing and keyboard menu opening remain physical acceptance
work. Evidence is in `artifacts/layer-context-20261024`; no full suite was run for this slice.

Set `COMPOSITOR_MASK_WORKFLOW_ONLY=1` with `--workspace-probe` for six mask workflow groups and
three existing mask-paint target groups. On 2026-10-24 these, seven context and four mask-autoscroll
groups passed; the Debug App built without warnings/errors. Checks cover the footer's real button,
modifier routing, selection consumption/Undo, uniform masks, multi-selection/draft refusal, badge
name/close, grayscale/composite publication and owner retirement. Alt state uses the production
modifier helper; physical Alt-click and badge hit testing remain acceptance work. Evidence is in
`artifacts/mask-workflow-20261024`. Core kernels were unchanged; no full suite was run for this slice.

Set `COMPOSITOR_MASK_CREATE_WORKER_ONLY=1` with `--workspace-probe` for five selection-mask worker
groups, or `COMPOSITOR_MASK_CREATE_PERF_ONLY=1` for one 4K performance group. On 2026-10-24,
89 focused Core tests and 26 App groups (mask worker, clear worker, workflow and context) passed;
the Debug App built with zero warnings/errors. Single fresh-process baseline/candidate samples on
the same 4096-square fixture measured dispatch blocking 147.64/5.94ms, frame ready 332.32/368.21ms,
and maximum UI heartbeat gap 147.96/41.32ms. This improves responsiveness, not total completion time.
The 4K check covers source identity, selection consumption, two mask/GPU pixels and Undo/Redo;
small worker fixtures compare complete masks and frames. Evidence is in
`artifacts/async-selection-mask-20261024`. No full suite or physical-input acceptance was run.

Set `COMPOSITOR_CONTOUR_SCAN_ONLY=1` with `--workspace-probe` for five existing outline groups.
On 2026-10-24 these, 48 focused Core tests and 11 contour tests with AVX2 disabled passed;
the Debug App built without warnings/errors. Release kernel medians after six warmups, nine samples:
4K rectangle 44.93→2.27ms, ellipse 37.41→2.51ms, star 31.75→7.79ms; the 512-square checker
was 0.90→1.06ms. Ordered run hashes match the baseline and scalar fallback for all four fixtures.
These measure extraction, not complete outline readiness; native construction/retirement is unchanged.
Evidence is in `artifacts/contour-scan-20261024`; no full suite or physical-input acceptance was run.

Set `COMPOSITOR_BLANK_LAYER_ONLY=1` with `--workspace-probe` for five blank-layer workflow groups
and nine existing mask groups. On 2026-10-24 these and 78 focused Core tests passed; the Debug
App built without warnings/errors. Checks cover the real footer button, shortcut registration,
folder expansion, GPU output, first-paint and creation Undo, save/reload and immediate target selection
while a previous frame is paused. Evidence is in `artifacts/blank-layer-20261024`; no full suite or
physical-key acceptance was run. Blank sources use the existing format, without an image asset.

Set `COMPOSITOR_OPACITY_ONLY=1` with `--workspace-probe` for five opacity workflow groups.
On 2026-10-24 these and 17 existing layer-selection/drop groups passed; the Debug App built
without warnings/errors. The initial regression restored 100% after separate 65% and 40% field
edits; the corrected result is 65%. Checks cover grouped slider/scrub Undo, fractional values,
no-op cleanup, arrow/text commits, warm compositor/row reuse and owner boundaries. Evidence is
in `artifacts/layer-opacity-20261024`. No full suite or physical-pointer/key acceptance was run.

Set `COMPOSITOR_BLEND_PREVIEW_ONLY=1` with `--workspace-probe` for five blend picker groups.
On 2026-10-24 these, five opacity and 17 selection/drop regression groups passed; the Debug App
built without warnings/errors. Checks open/close the real popup and call its highlight handler,
covering read-only preview, complete GPU frames, cache reuse, one-step commit/Undo/Redo, canceled
workers and owner changes. Choosing the previewed Screen mode published only the expected white
sample. An opening-focus race was fixed by excluding programmatic item focus from highlights.
Evidence, including initial failed checks, is in `artifacts/blend-preview-20261024`.
Physical pointer/keyboard acceptance and a full suite were not run for this slice.

Set `COMPOSITOR_OPACITY_KEYS_ONLY=1` with `--workspace-probe` for five opacity-digit groups.
On 2026-10-24 these, 27 opacity/blend/selection regression groups and 24 focused Core tests passed;
the Debug App built without warnings/errors. Checks cover all six brush/gradient tool routes,
599/600ms timing, leading zero/minimum, multi-layer GPU output and Undo, cache reuse, rebinds,
text/modifier/stroke/draft guards. Core checks include selected folders and children, duplicate or
missing IDs and no-op/invalid edits preserving Redo. Evidence is in `artifacts/opacity-keys-20261024`.
No full suite or physical-key acceptance was run.

Set `COMPOSITOR_PAINT_GUARDS_ONLY=1` with `--workspace-probe` for three target-guard groups and
three existing folder-mask groups. On 2026-10-24 these, five opacity-digit and 14 blank/mask
workflow regression groups passed; the Debug App built without warnings/errors. The initial
unmodified entry failed the multi-selected Brush case. Checks cover Brush/Eraser/Clone/Blur/Smudge/
Liquify, self/ancestor visibility, unchanged pixels/history, refusal messages, and a queued first dab
whose target is hidden behind a paused frame. The opacity-key stroke fixture now selects one valid
target after its multi-layer case. Evidence is in `artifacts/paint-target-guards-20261024`.
No full suite or physical-pointer acceptance was run; Core pixel kernels were unchanged.

Set `COMPOSITOR_MASK_BLUR_ONLY=1` with `--workspace-probe` for three mask-blur groups. On
2026-10-24, these, six paint-guard groups and 41 focused Core tests passed; the Debug App built
without warnings/errors. Evidence is in `artifacts/mask-blur-20261024`. The first App check wrongly
required Undo to retain dictionary identity; it now checks each source surface. No full suite was run.

Set `COMPOSITOR_CLONE_COVERAGE_ONLY=1` with `--workspace-probe` for three clone groups. On
2026-10-24, these, 14 blank/mask groups, three mask-blur groups and 41 focused Core tests passed;
the Debug App built without warnings/errors. Evidence is in `artifacts/clone-coverage-20261024`.
Checks cover frozen sources, opacity, selection, source-over alpha, placed sampling and full GPU
frames. A rotated case exposed two stale pixels outside the old band; presentation bounds now
include the resampling footprint. Initial selection-history and one-pixel overlay fixture failures
are retained. No full suite was run. Image Blur is covered by the following slice.

Set `COMPOSITOR_IMAGE_BLUR_ONLY=1` with `--workspace-probe` for three image-blur groups. On
2026-10-24, these, three mask-blur and six target-guard groups passed, along with 62 focused Core
tests and a zero-warning/error Debug App build. Evidence is in `artifacts/image-blur-20261024`.
Legacy repeated-disc stroke hashes were replaced by independent padded-kernel/source-over checks;
the Gaussian kernel goldens, retained workspace and first-dab allocation checks remain in force.
No full suite was run. Image-grid growth and Mac Core Image pixel comparison remain open.

Set `COMPOSITOR_BRUSH_PATH_ONLY=1` with `--workspace-probe` for eight brush-path groups. On
2026-10-24, these, 15 clone/image-blur/mask-blur/target-guard groups and 12 focused path/TileStroke
tests passed; the Debug App built without warnings/errors. Evidence is in `artifacts/brush-path-20261024`.
Checks cover smoothing controls, brush/eraser/mask release and Undo, queued Shift continuation,
axis release, target/document guards, healing preview/cancel, and cancellation behind a paused reader.
No full suite or physical keyboard/pointer acceptance was run.

Set `COMPOSITOR_MASK_STROKE_GRID_ONLY=1` with `--workspace-probe` for six mask-grid groups. On
2026-10-24, these, 17 brush-path/mask-blur/target-guard groups and 49 focused Core tests passed;
the Debug App built without warnings/errors. Evidence is in `artifacts/mask-stroke-grid-20261024`.
Checks cover uniform/folder masks, white/black expansion, rotated selection clipping, multiple tiles,
Undo/Redo, capture immutability and a saved/reloaded `.comp`. A 65536-wide virtual grid materializes
at most 256² mask pixels with a local-stroke allocation gate below 2MiB. The initial App frame failure
exposed geometry changes requiring a broader band; warm/full/partial composition now agree, and
ordinary later edits remain local. No full suite or physical-pointer acceptance was run.

## Extending MCP

Keep each operation narrow and make its schema describe exact field names and units. Validate UUIDs
and types at the boundary, reload the current project before mutation, run ProjectValidator, and
persist through ProjectStore. Tool documentation belongs in docs/mcp.md. Add automated protocol
tests before claiming a tool's end-to-end behavior is regression-protected.

## Licensing and attribution

The upstream repository is MIT licensed. Keep the existing license notices and attribution with
the source. New third-party libraries, copied algorithms, and model/provider SDKs must be reviewed
for their license and documented before inclusion.
