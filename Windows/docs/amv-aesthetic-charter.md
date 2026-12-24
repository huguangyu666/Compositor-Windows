# AMV & Motion-Graphics Aesthetic Charter (Style DNA)

Derived from direct frame-by-frame visual analysis of high-impact comic-intro AMVs (`reference-opening.mp4`). Every AI director run and native Compositor preset should enforce these aesthetic rules before publishing.

## 0. Layer-First Mindset (图层意识 — MANDATORY)
- **NEVER animate a hero scene as one flat zooming wallpaper.** A static JPG scaling from `1.0 → 1.1` is a slideshow, not motion graphics.
- **Minimum 2–3 Independent Moving Planes Per Hero Shot**:
  1. **Background Plane** (sky, city, perspective stripes — inpainted clean via `compositor_studio.py prepare --mode subject`): drifts/pans slowly (`0.3×` parallax).
  2. **Subject Plane** (transparent character cutout): moves on its OWN trajectory (hovering/rising/lunging on beats) with **living secondary motion** (`ClothWave` billowing cape/hair clipped via `MaskSourceId`, or `PuppetPins` limb/head motion, or `ShadowMorph`).
  3. **Foreground Occluder / Framing Plane** (airplane window frame, cheering crowd silhouettes jumping on beats, angled crimson letterbox bars slamming inward, star fan): moves at `1.4×–2.0×` parallax speed to create unmistakable 2.5D depth.
- **Exact Coordinate Locking**: Whenever attaching `CrossFlash` / `ApplyLaserEyeBurst` to character eyes, ALWAYS measure the exact pixel coordinates on the rendered subject plane (and bind them to the subject's position/scale) — never eyeball coordinates.

## 1. Strict Color Discipline (3+1 Pop-Art Palette)
- **Primary Triad**: Pitch Ink Black (`#060609`), Vivid Comic Crimson (`#E30A17`), Stark Paper White (`#FCFCFC`).
- **Surgical Accent**: Cobalt / Sky Blue (`#2667E8` / `#5A8DFF`) used ONLY for sticker-cutout rim outlines or stark sky contrast.
- **Forbidden**: Muddy mid-greys, ungraded flat footage next to graphic panels, or chaotic rainbow multi-color clashing. Use `GradientMap` (`ApplyCrimsonNoirGrade`) or `Halftone` to unify footage into the palette.

## 2. Graphic Restraint & Composition
- **One Hero Idea Per Shot**: Never stack 4 noisy effects (e.g., VHS + Halftone + SpeedLines + Text) on the same frame. Let clean negative space carry the impact.
- **Star Meteor Fan (`ApplyStarMeteorTrail`)**: Always launch over a **pitch-black (`#060609`) or solid crimson** graphic void so the red/white striped 5-point stars cut like a razor. Never bury them over noisy clouds.
- **Angled Crimson Framing**: Pair stark B&W ink/halftone close-ups with bold angled crimson top/bottom graphic bars (`ComicFrame` / graphic matte) to create magazine-cover framing.
- **Sticker-Cutout Silhouette**: Separate foreground silhouettes from graphic perspective backgrounds with crisp contrast or a thin electric-blue/crimson rim.

## 3. Typography & Readability (Zero Amateur Text)
- **Never place white text over bright skies/clouds or across a character's eyes.**
- Use **editorial graphic intercut title cards** (`ApplyComicTitleCard`): full-width solid ink/crimson/paper band, thin accent hairline rules, bold tracked headline + sleek uppercase subtitle, lasting 10–18 frames on a beat hit.

## 4. Emotional Pacing & Beat Grammar
- **Contrast Stillness with Violence**: Hold an ominous dark/silhouette shot for 0.8–1.5s, then detonate on the drum hit with a 1-frame `ShadowMorph (hard_cut)`, `ImpactFlashCut`, or `ApplyBeatZoomPump` (`1.0 → 1.15 → 1.0` over 6 frames) + `RadialZoomBlur`.
- **Graphic Wipes Over Crossfades**: Transition between acts with `MangaShutter` (slanted crimson bars), `RadialErupt` (jagged ink burst), or 1-frame stark crimson/black flash cuts — avoid sluggish linear dissolves.
