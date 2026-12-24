# Element effects library

Development builds add an **Effects** category beside project media and saved designs, plus
**Layer > Effects Library…**. Select an image, text, shape, web scene or video element, then
apply **Shake** or **Trail**. Existing stroke, shadow, color overlay and glow styles remain
available from the same library. The two new motion effects combine on a single element.
Groups, adjustments and audio-only clips cannot receive these effects.

The right element-properties panel edits and enables/disables each applied effect and removes
it independently. Original transform keys, image pixels and masks remain editable. Seek or play
the timeline to preview. Changes use normal Undo; project save/reopen retains the stack in v21.

## Shake

Horizontal/vertical amplitude, frequency, rotation, scale, frame hold and seed are separate
parameters. A held pose supports the deliberate stepped cadence of graphic animation. A saved
seed and explicit frame make playback, out-of-order seeking and export repeatable. Two attached
elements can share a seed/cadence to stay synchronized; independent seeds give independent motion.
This effect changes its element rather than the camera or the full composition.

## Trail

Trail length is in timeline frames. Sample count controls density, decay and opacity control
fading, taper narrows the end, and additive blending is useful for luminous meteor paths. Echoes
sample the actual position, scale and rotation curves, including fractional frames and shake;
they are not stretched along one fixed angle. An element that has not moved produces no echoes
at the current pose. Sampling stops at the clip in point and the effect ends with the clip.

The current source texture is shared rather than retaining full historical canvas frames.
GPU echoes share the source raster upload. CPU composition uses the same evaluated transforms.
For video, web scenes and native puppets the texture/pose is the CURRENT content at historical
transforms; historical content/deformation echo is not implemented. A maximum of 32 samples per
element bounds the work. More samples and large effected images still cost additional draws.

## MCP

`editor_motion_effects` uses fresh `appPid`, `documentToken` and `revision` like other live edits.

```json
{"operation":"set","layerId":"…","effect":"shake","settings":{"amplitudeX":4,"amplitudeY":2,"frequency":12,"frameStep":2,"rotation":0.5,"seed":47}}
```

```json
{"operation":"set","layerId":"…","effect":"trail","settings":{"durationFrames":14,"samples":16,"decay":0.83,"opacity":0.65,"taper":0.7,"blend":"add"}}
```

`set` patches only supplied parameters and preserves the other effect. `remove` removes the named
effect; `list` returns available motion effects. `editor_state.timeline.tracks[].motionEffects`
reports the editable values. Actual movement remains authored with `editor_timeline` keys.

## Design reference

The parameter vocabulary for temporal fading and held cadence was checked against the primary
[MLT frei0r.aech0r documentation](https://mltframework.org/plugins/FilterFrei0r-aech0r/) by d-j-a-y
and vloop. No implementation code was copied; this editor samples its existing transform curves
and reuses its deterministic noise and compositor.
