# Compatibility

Compatibility has several separate meanings: opening a project, preserving its metadata, rendering
it, editing it, and exchanging a flattened image. The Windows port does not provide the same
support level for every operation.

## Windows and macOS Compositor

Both implementations use the .comp directory package with manifest.json and UUID-named PNG
assets. The Windows store accepts manifest versions 1–11 and follows the same principal validation
gates. New Windows documents default to version 11.

Guides (v8–11) use lowercase `horizontal`/`vertical` when saved. Earlier Windows builds wrote
`Horizontal`/`Vertical`, which the Mac rejects. Windows now reads those two exact legacy values
and normalizes them on the next save; other casing and other enums remain strict. This repairs
the existing contract without changing its version. Fixed JSON and saved raw strings are tested;
actual Mac app exchange remains a separate acceptance step. See the [audit follow-up](audit-followup-2026-10-10.md).

The Windows editor currently renders raster layers, folders, transforms, all 24 blend modes,
raster masks, clipping masks, all 12 adjustment kinds, and the six layer effects (stroke, drop
shadow, inner shadow, color overlay, outer glow, inner glow) in its CPU compositor. Text layers
display the saved raster fallback. Their style round-trips for dialog re-editing; re-editing
rasterizes with GDI+, using a generic sans-serif fallback for missing faces and no kerning pairs,
so output is not pixel-identical to the Mac's. Shape creation rasterizes its style and saves it
alongside the pixels; editing an existing shape is still incomplete. Future unknown fields are
not guaranteed to survive. See the [port status](port-status-2026-10-07.md) for interaction gaps.

The canvas also implements these compositing operations on D3D11 hardware through
Vortice.Windows and Win2D. It falls back to the full CPU renderer when hardware or resource
limits prevent the GPU frame. Hardware support is detected at runtime; no dedicated GPU is
required. The CPU renderer remains the reference and handles exports. Programmatic byte
comparisons and software-device fallback are covered by the [GPU canvas report](gpu-canvas-2026-11-06.md);
this does not establish compatibility with every GPU/driver or a clean Windows installation.

There is no automatic migration for an old manifest version. Cross-platform teams should test with
copies, keep backups, and avoid writing newer gated fields into a manifest that still declares an
older version.

Layer-effect blur follows the Mac CPU renderer's `sigma = blur / 2`. P82 corrected the older
Windows blur scale, padded coverage indexing, stroke rings, and inner/outer effect coverage,
so existing projects can render differently from earlier Windows builds without a format change.
Large kernels use a three-box Gaussian approximation; small kernels are exact. Core Image/Metal
and byte quantization can still differ. See the [effect performance and regression report](effects-performance-2026-10-08.md).

P83 regional updates use the same full-plane kernel and clamp boundary as full renders.
Sliding sums subtract in double precision to avoid window-origin-dependent float rounding;
rare rounding thresholds can differ by one byte from P82. This changes no saved fields.
The regional/full-render byte comparisons and remaining App/4K limitations are recorded in
the [regional effects report](effect-regions-performance-2026-10-08.md).

Blur-tool strokes now generate local Gaussian samples from the frozen source and preserve
the previous Windows byte results, including full-image edge clamps. This is separate from
layer-effect blur. Mac parity remains partial: canvas-to-source radius scaling, transparent
raster edge extension, mask painting and tiled stroke coverage still differ. See the
[blur performance report](blur-performance-2026-10-08.md) for the tested scope.

## Photoshop

The Windows UI imports an 8-bit RGB PSD subset with raster layers, masks, groups, visibility,
opacity, and the 24 blend modes mapped by the Mac's PSDTypes.swift. Unsupported blend modes fall
back to Normal with a localized import warning; folders remain pass-through. Editable Photoshop
text/vector layers and the Mac's full conversion report remain unsupported. The picker, drop filter and import
router take both `.psd` and `.psb`, so the Core reader's version-2 support is reachable from the UI;
there is no PSD/PSB export.

Flattened PNG/JPEG exports do not retain layer structure, masks, or adjustment editability.

## GIMP

The Windows port does not import or export GIMP's XCF project format. A flattened PNG or JPEG can
be exchanged, but that exchange does not preserve XCF layers, masks, paths, or other project
metadata.

## Image formats

One list ([MainWindow.FileImport.cs](../src/Compositor.App/MainWindow.FileImport.cs),
`ImportableExtensions`) backs both the picker's filter and the drop filter, so the two cannot drift:
PNG, JPG, JPEG, TIFF, PSD, PSB. The list is not "whatever WIC decodes": HEIC is a format the Mac
offers and WinRT needs a separately installed HEVC codec for, so it stays out rather than producing
a file that opens the dialog and then fails. Project assets are PNG. Flattened export is PNG or JPEG.

## Compatibility matrix

| Source or destination | Windows support |
| --- | --- |
| Compositor .comp versions 1–11 | Read and validate; editing is subject to format-version gates |
| Compositor .comp version 11 | Read/write for modeled fields; see preservation limits above |
| PNG | Import, layer asset, export |
| JPEG | Import, export flattened over the chosen matte color |
| TIFF | Import through WIC's built-in codec, decoded to an RGBA surface (baseline check: `TiffDecodeTests`); no export |
| HEIC | Not offered: needs a separately installed HEVC codec, so it cannot be verified on this machine |
| PSD | 8-bit RGB subset import with 24 supported blend modes and visible unsupported-mode fallback; no export |
| PSB | Version-2 import through the same picker/drop route; no export |
| GIMP XCF | No import/export |

The Windows implementation should be described as a focused Windows port of Compositor, not a
drop-in replacement for Photoshop or GIMP.
