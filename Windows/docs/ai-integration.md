# AI integration

The Windows editor supports selection-based image removal/replacement and canvas expansion through
its AI panel. A reasoning agent can also operate the running editor through MCP: inspect the canvas,
set a selection, request generation, review the result, accept it as a layer, undo, save and export.
The original MCP tools for saved .comp folders remain available.

## Implemented

- API Key and account OAuth adapters share the small image-request implementation. Credentials are
  encrypted for the current Windows user outside project files. Account generation needs a separate
  real login check; a working API connection does not establish account compatibility.
- The panel captures the input image, selection and document identity before uploading. Working
  effects show progress on the canvas. Results remain previews until accepted as an ordinary raster
  layer. Local coverage protects pixels outside the selection, or the original canvas during expansion.
- Acceptance is one undo operation. Switching documents or changing the input retires stale results.
  Cancellation stops local waiting and does not promise to cancel provider billing.
- The standalone stdio MCP server reaches the running editor through a same-user Windows named pipe.
  It adds no TCP listener, downloaded proxy executable or NuGet dependency.
- Twenty-eight live tools cover state, cached bounded PNG previews, precise selections, atomic local
  batches, editable text/adjustments, AI requests, acceptance/cancellation,
  history, save/open/export and color-range masks. Writes require the latest document token and
  revision; AI acceptance also requires the matching request ID. Active drafts and stale targets are
  refused. See [MCP integration](mcp.md) for the exact surface and client setup.
- Mask refinement now supports native mask brushing, gray-preserving edge filters/import and
  detail previews. The AI panel and MCP accept up to four role-labeled reference images and
  preservation instructions. References are checked and resized locally before upload; semantic
  consistency still depends on the model. See [the delivery note](mask-references-2026-11-04.md).
- Color masks reuse the editor's binary Color Range algorithm and preserve source pixels. They can
  isolate a colored generated object when its returned layer includes unwanted background. Existing
  masks are not overwritten. Isolated layer previews and exports retain transparent pixels.
- Six saved-package tools can inspect projects, add/replace raster layers, change common layer
  metadata and export PNG/JPEG. Complete external writes reload in a clean editor through the normal
  watcher; dirty-document conflict handling remains in force.

No shared project-format fields were added. Generated layers and masks use the existing asset-first,
atomic-manifest-last save flow.

## Verified on 2026-10-28

The existing port delivery through 4909106e is already an ancestor of the integrated main branch;
no other local branch contains an unmerged Windows product commit. The full 21-step application
suite belongs to the earlier fff41ced baseline. Subsequent changes have focused verification,
as recorded in [Testing](testing.md).

- Real Flare API full-canvas editing, comparison, acceptance, undo/redo and save/reopen passed.
- A real gold-star edit preserved pixels outside its selected rectangle, but included a blue
  background patch inside that rectangle. MCP applied a color mask and saved the corrected project.
  The isolated PNG has zero surviving blue-background pixels, and the corrected canvas has zero
  changed pixels outside that mask. Undo and redo restored their respective MCP previews exactly.
- The AI App probe passes five groups using simulated responses. The fifth launches the real stdio
  server and drives the real editor, including stale-revision refusal, UTF-8, previews, masks,
  acceptance, history, save/open/export, expansion and cancellation. Debug/Release builds pass with
  zero warnings/errors. Saved-package/watcher interoperability and 11 save groups also passed.
- Real expansion now passes on product commit 495c8d0c: a fresh Flare request expanded the corrected
  mug from 1280×800 to 1728×864. All 468,992 added pixels are opaque, and the original region has zero
  changed pixels. Acceptance, single-step undo/redo, save/export and independent saved-package
  open/export match exactly. The first transparent result and the interrupted earlier retry remain
  recorded as historical failures; they are not used as passing evidence.

Evidence is in ignored Windows/artifacts/probe-evidence/ and
Windows/artifacts/api-live-20261028/. The latter contains acceptance.json and
star-transparency-check.json and expansion-mcp-check.json. Expansion's saved-package reload uses
the standalone MCP renderer to read disk independently of the live document; it does not imply the
whole application was restarted. The live bridge probes record a9983676 with
productTreeDirty=true, because they ran before committing the patch. They do not establish a new
full-suite pass.

## Remaining capabilities

Live MCP does not yet paint raster strokes or manage video tasks. Canvas cropping is available through editor_layout. Text-only image generation and
per-layer generation have no panel action. Arbitrary selection coverage is supported through local
opaque grayscale PNG masks. Automatic subject
segmentation/background removal is separate from color-range masking and is not established by
this star correction. Other models, real account generation and broader MCP host compatibility need
their own checks.

Agents should read state and preview, make the requested change, inspect its result, then accept and
save when authorized. Provider failures do not trigger automatic retries or route changes. Model
choice and credentials stay outside .comp files.
