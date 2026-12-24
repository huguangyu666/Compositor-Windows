# shot_coach
Run python Windows/tools/shot_coach.py REFERENCE --output report.json [--candidate TRIAL] [--threshold 90] [--focus 0.5 0.5] [--light].
Tracks a contrasting connected foreground near a normalized focus. For light subjects use --light with a high threshold. Reports zero-based frames, pixel boxes (x,y,w,h), robust horizontal spans in upper, middle and lower thirds, approximate holds and largest changes. Compare mode returns corrections for a synchronized trial. Apply to a chosen layer group around its measured pivot: newCenter = pivot + scale * (oldCenter - pivot) + delta. Multiply current scale by scale. Null scale means both axes were clipped, do not extrapolate it. topRGBDelta is target minus trial for the upper region. Positive changeError means excessive temporal change. Check subject identity, clipped edges and occlusions before applying any correction. No frames are saved.

## Local motion review

Add `--motion windows.json` with `--candidate` to compare named screen regions.
Use zero-based inclusive frames and pixel boxes [x, y, width, height].

```json
[{"start":14,"end":29,"anchor":[490,195,290,245],"regions":{"cloth":[865,483,200,132]}}]
```

Choose a textured, rigid anchor visible in both clips. Split windows at cuts or
large framing changes. The same fixed boxes apply to both videos. Each series
starts at start+1 and reports median edge motion in pixels after subtracting
the anchor's translation, uniform scale and rotation. Null means untracked.
A missed frame has reference motion >= 1 px and candidate motion below 35%
of reference. With at least 70% valid pairs and two active pairs, underMotion
flags at least half of active pairs missed. Otherwise review means inspect
manually. Insufficient data is marked insufficient. Magnitude alone cannot
verify bending, direction or timing. Check for background and subtitle overlap.
The holdDriftFrames list flags motion of at least 1 px when reference motion is below 0.25 px.
The referenceXY and candidateXY arrays contain median residual vectors in pixels (right, down). opposedFrames flags angles over 120 degrees when both vectors reach 1 px and half the respective median speed. Mixed directions may cancel.
