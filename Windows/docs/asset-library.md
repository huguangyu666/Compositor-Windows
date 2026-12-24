# Shared native design library (development)

Implemented first stage: static layered artwork can be published to a local library and reused
in the image and editing workspaces. Text, raster layers, folders, masks and native adjustments
remain editable. Publication does not flatten the design or change its source document/history.
Published documents and their layer IDs receive new identities, so opening an original image and
its library source together does not confuse cross-document layer operations.

## Workflow

1. In Image & Design, open **Library / 素材库**, then **Save canvas to library / 将画布保存为素材**.
2. **My designs / 我的素材** displays previews, dimensions and editable layer counts. Search filters
   this list. **Project media / 项目素材** retains the current project's video/audio sources.
3. In the image workspace, **Add to canvas / 加入画布** inserts an independent native layer group
   without creating a timeline. Within composition source editing, it joins that composition.
4. **New editing sequence / 新建剪辑序列** opens a separate tab, preserving the original image and
   unsaved work. The selected design supplies its initial canvas dimensions.
5. In Video & Motion, insert at the playhead, append, double-click a library card, or drag it to
   the timeline. The default clip lasts five seconds; its edges can be trimmed afterward.
6. The main editing timeline displays top-level clips. A composition's internal layers do not
   become separate main-timeline rows. Clip thumbnails use the native composition.
7. **Edit layer content** or double-clicking the track name opens that composition's internal
   layers in the image workspace. Other clips are hidden in this view. Return restores the
   parent clip/frame. Edits share the sequence's Undo history.

Right-click a library card to **Edit library original** in a separate document tab. Save normally,
then refresh the library to update its preview. New insertions read the current saved original.
Existing instances remain independent; original changes do not replace them automatically.

Video & Motion separates the source browser, player and inspector above a full-width timeline.
The wider source browser has a vertical Project media / My designs navigation column and a
virtualized, responsive thumbnail gallery. In a narrow browser, categories move above the gallery.
Previews preserve their aspect ratios; names and dimensions appear below each thumbnail.
Search and refresh share one row; the header's plus button creates a sequence.

An empty Project media category has a visible **Choose files** action and a video/audio drop
target. Drops reuse the existing managed import path, including placement on the timeline and
one-step Undo. A search with no matches shows a separate empty state. Playback and timecode sit
below the player in Video & Motion and return to the timeline toolbar in Image & Design.

Drag the library's right divider or the timeline's top divider to resize them. Image and editing
workspaces retain separate library widths during the session; the image workspace keeps its
drawing tools and compact browser. Track rows retain their 96-point height.

## Storage and performance

The default library is `%LOCALAPPDATA%/Compositor/Library`. Each item owns a GUID folder containing
an ordinary `Design-<name>.comp`, a bounded `preview.png`, and an `asset.json` catalog record
(`schemaVersion: 1`). `COMPOSITOR_LIBRARY_DIRECTORY` selects another local root for isolated tests.
The native package and preview are written before the catalog entry. Incomplete entries are ignored.
No new `.comp` fields or project-format version are introduced.

Only the catalog and small previews are read for browsing; the UI currently shows the newest 64
items from at most 1024 scanned entries. Native packages load on a worker when inserted or when a
changed original's preview needs refreshing. A 128 MiB/32-entry LRU shares decoded immutable pixels
between repeated insertions; each insertion receives independent metadata. Larger sources bypass
this cache. Source file changes invalidate cached entries. Sequence instances save their own native
layers/assets, so a saved sequence remains usable without the library. Disk deduplication between
instances is not implemented.

Composition previews render into a small canvas, not a document-sized intermediate. The timeline
uses its existing bounded thumbnail cache; seeking/playback does not reload library packages.

## MCP

`editor_library` uses fresh `documentToken`/`revision`, like other live editor operations:

| Operation | Behavior |
| --- | --- |
| `list` | Return asset IDs, names, dimensions, layer counts and native package paths. |
| `publish` | Save current static artwork; optional `layerId` publishes a native group, `name` names it. |
| `newSequence` | Open a separate sequence tab; optional `width`/`height` select its canvas. |
| `insert` | Use `assetId`, `target: "canvas"` or `"timeline"`; optional `frame`/`durationFrames`. One Undo. |
| `openOriginal` | Open the asset source in its own project tab; preserve the sequence tab. |

Read state after each operation. Publishing leaves source history unchanged. This is local work
and does not call an image API or upload files.

## Current boundary and verification

Animation templates, encoded video/audio and web scenes are not published as native design
assets in this stage. Scoped publishing also checks the original tracks to avoid silently
discarding child animation/media. Existing project-media workflows continue separately.
Linked instances, automatic replacement of all uses, cloud assets and commercial stock feeds
are not implemented. Folder clips retain the existing folder keyframe restrictions.

`CompositionLibraryTests` cover independent editable instances, source isolation, atomic Undo,
clip visibility, native save/reopen, catalog persistence, source-cache reuse and small previews.
`--composition-library-probe` checks publication through the UI command, separate image/sequence
tabs, one clip with internal layers and a thumbnail, source editing/return, independent text and
masks after save/reopen, image reuse without a timeline, and the MCP operations. Set isolated
preferences and `COMPOSITOR_LIBRARY_DIRECTORY` before running this probe.

The November 14 three-pane layout passed the workspace-modes, composition-library, media and
timeline probes on the final Debug binary (zero build warnings/errors). Checks include compact
windows, vertical source navigation, a virtualized gallery, playback controls moving between
workspaces, managed file-drop import and Undo. Evidence is under
`Windows/artifacts/editing-reference-layout-20261114/final/`, with the binary hash in
`verification.json`. The earlier `library-layout-20261114` measurements describe the superseded
size-only adjustment, before the player gained its own playback footer.
