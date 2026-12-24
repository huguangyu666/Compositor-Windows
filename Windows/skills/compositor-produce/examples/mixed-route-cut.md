# Mixed-route cut recipe

One project, one timeline, three shots from different routes. Measured working example:
`Windows/artifacts/ab-20261208/build_mixed.py`, output `mixed_cut.comp` / `mixed_cut.mp4`
(5.87 s, 176 frames, 1280x720, 30 fps, 11 layers).

## Layer order (bottom to top)

Import in this order; the app appends each import on top.

1. S24 photograph plate
2. S24 crimson grade, blend `Color`
3. S24 crimson density, blend `Multiply`
4. S16 pose plates 0..2
5. S04 `web_scene` layer (created after the image layers)
6. White flash plate
7. Subtitle text layers (one per lyric card)

## Timeline windows

| Segment | Frames | Layers visible | Notes |
| --- | --- | --- | --- |
| S04 procedural | 0-45 | web scene | its own canvas draws the black background and the lyric cards |
| cut flash | 46-47 | flash | two frames at full white |
| S16 collage | 48-113 | plates 0..2 | 22-frame holds: 48-69, 70-91, 92-113; slow push 1.0 to 1.045 per hold |
| cut flash | 114-115 | flash | two frames at full white |
| S24 grade | 116-175 | plate + grade layers | plate tilt -6 to -4 degrees, color layer 0 to 0.95 from f150, density 0 to 0.65 |

## Keyframing rules that caused visible bugs

- **Opacity needs a zero key on both sides of every window.** A single key at the start of the next event makes the track interpolate across the whole segment; the first mixed cut slowly washed every shot to white because the flash layer had `0 at 0` then `1 at 46` with nothing in between.
- **Frames are 0..durationFrames-1.** A key at `durationFrames` is rejected with `Invalid timeline edit or protected layer`.
- Web scene layers obey opacity keys like any other layer; they do not need transform keys.
- Text cards cannot animate their content. Create one text layer per lyric and window them with opacity keys, or draw the text inside the web scene when the shot already uses one.
- Set `durationFrames` once with `editor_timeline settings` before keyframing, and turn preview off before structural edits.

## Subtitle windows used

| Frames | Line |
| --- | --- |
| 48-91 | Now I see darkness everywhere / 如今我所见 皆是无尽黑暗 |
| 92-113 | I'm over believing / 我已不再相信 |
| 116-175 | I can't find a meaning / 我找不到存在的意义 |

S04 draws its own lyric cards inside the web scene.

## QA before accepting

- Extract sampled frames across all segments and confirm none are blank.
- Confirm the flash frames are exactly the intended two frames and the frames either side are clean.
- Check segment mean RGB is continuous, not washed toward white (the flash-ramp bug shows as a gradual lightening across a whole segment).
- Watch the whole cut once: cut points must land on the intended frames, subtitles must swap with the shots, and no segment may show a leftover layer from another shot.
