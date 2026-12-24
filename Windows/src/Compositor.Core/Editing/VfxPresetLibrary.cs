namespace Compositor.Core;

/// <summary>
/// One-step-undo high-impact animation &amp; composite VFX presets built strictly from Compositor's
/// native keyframes, clipping masks, element motion effects, and GPU/CPU adjustment layers.
/// </summary>
public static class VfxPresetLibrary
{
    /// <summary>Whip-in scale slam with 2-frame hold punch and stepped impact shake (kinetic_title_slam).</summary>
    public static bool ApplyKineticTitleSlam(EditorDocument document, Guid layerId, int startFrame = 0)
    {
        var layer = document.Snapshot.Manifest.Layers.FirstOrDefault(l => l.Id == layerId);
        if (layer is null || layer.IsGroupOrFalse || layer.Adjustment is not null) return false;

        int fps = document.Snapshot.Manifest.Timeline?.FramesPerSecond ?? 30;
        int dur = Math.Max(document.Snapshot.Manifest.Timeline?.DurationFrames ?? 120, startFrame + 16);
        int f0 = Math.Max(0, startFrame);
        int fImpact = Math.Min(dur - 1, f0 + Math.Max(2, fps / 8));
        int fHold = Math.Min(dur - 1, fImpact + 2);
        int fSettle = Math.Min(dur - 1, fHold + Math.Max(3, fps / 6));

        var edit = document.PrepareAutomation(draft =>
        {
            draft.SetAnimationSettings(dur, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);
            draft.SetAnimationClip(layerId, f0, dur);
            draft.SetAnimationKeys(layerId, f0, new Dictionary<AnimationProperty, double>
            {
                [AnimationProperty.ScaleX] = 2.45,
                [AnimationProperty.ScaleY] = 2.45,
                [AnimationProperty.Opacity] = 0.0,
            }, "linear");
            draft.SetAnimationKeys(layerId, fImpact, new Dictionary<AnimationProperty, double>
            {
                [AnimationProperty.ScaleX] = 0.94,
                [AnimationProperty.ScaleY] = 0.94,
                [AnimationProperty.Opacity] = 1.0,
            }, "hold");
            if (fHold > fImpact)
            {
                draft.SetAnimationKeys(layerId, fHold, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.ScaleX] = 0.94,
                    [AnimationProperty.ScaleY] = 0.94,
                }, "smooth");
            }
            if (fSettle > fHold)
            {
                draft.SetAnimationKeys(layerId, fSettle, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.ScaleX] = 1.0,
                    [AnimationProperty.ScaleY] = 1.0,
                }, "linear");
            }
            draft.SetLayerMotionEffects(layerId, new LayerMotionEffects
            {
                Shake = new LayerShakeSettings
                {
                    AmplitudeX = 9,
                    AmplitudeY = 11,
                    Frequency = 18,
                    Rotation = 2.2,
                    Scale = 0.04,
                    FrameStep = 2,
                    Seed = (uint)Random.Shared.NextInt64(uint.MaxValue),
                },
            });
        }, "KineticTitleSlam");
        return edit.Commit();
    }

    /// <summary>Organic hover float + clipped wind/cloth wave layer over one subject (hero_float_billow).</summary>
    public static ProjectLayerRecord? ApplyHeroFloatBillow(EditorDocument document, Guid targetLayerId, double amplitude = 16)
    {
        var layer = document.Snapshot.Manifest.Layers.FirstOrDefault(l => l.Id == targetLayerId);
        if (layer is null || layer.IsGroupOrFalse || layer.Adjustment is not null || layer.ImageFile is null) return null;

        ProjectLayerRecord? waveLayer = null;
        var edit = document.PrepareAutomation(draft =>
        {
            var current = draft.Snapshot.Manifest.Timeline?.Tracks.FirstOrDefault(t => t.LayerId == targetLayerId)?.MotionEffects ?? new();
            draft.SetLayerMotionEffects(targetLayerId, current with
            {
                Shake = new LayerShakeSettings
                {
                    AmplitudeX = 2.5,
                    AmplitudeY = 8.0,
                    Frequency = 0.85,
                    Rotation = 0.8,
                    Scale = 0.0,
                    FrameStep = 1,
                    Seed = 42,
                },
            });
            draft.Snapshot.Manifest.ActiveLayerId = targetLayerId;
            waveLayer = draft.AddAdjustment(AdjustmentKind.ClothWave);
            draft.MutateAdjustment(waveLayer.Id, a =>
            {
                a.ClothWaveSettings = new ClothWaveSettings { Amplitude = Math.Clamp(amplitude, 1, 100) };
            });
            waveLayer.MaskSourceId = targetLayerId;
        }, "HeroFloatBillow");
        return edit.Commit() ? waveLayer : null;
    }

    /// <summary>Timed beat-drop starburst flash cut + damped camera shake over the active beat window (impact_flash_cut).</summary>
    public static ProjectLayerRecord? ApplyImpactFlashCut(EditorDocument document, int beatFrame = 0, AdjustmentColor? tint = null)
    {
        int fps = document.Snapshot.Manifest.Timeline?.FramesPerSecond ?? 30;
        int dur = Math.Max(document.Snapshot.Manifest.Timeline?.DurationFrames ?? 120, beatFrame + 8);
        int f0 = Math.Max(0, beatFrame);
        int fEnd = Math.Min(dur, f0 + Math.Max(6, fps / 3));

        ProjectLayerRecord? flashLayer = null;
        var edit = document.PrepareAutomation(draft =>
        {
            draft.SetAnimationSettings(dur, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);
            flashLayer = draft.AddAdjustment(AdjustmentKind.CrossFlash);
            draft.MutateAdjustment(flashLayer.Id, a =>
            {
                a.CrossFlashSettings = new CrossFlashSettings
                {
                    Strength = 90,
                    Rays = 4,
                    Wash = 0.72,
                    Radius = Math.Max(180, draft.Snapshot.Manifest.Width * 0.45),
                    Color = tint ?? new AdjustmentColor(1.0, 0.16, 0.22),
                };
            });
            draft.SetAnimationClip(flashLayer.Id, f0, fEnd);
            draft.SetAnimationKeys(flashLayer.Id, f0, new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 95 }, "smooth");
            draft.SetAnimationKeys(flashLayer.Id, Math.Min(fEnd - 1, f0 + 3), new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 18 }, "linear");
            draft.SetAnimationKeys(flashLayer.Id, fEnd - 1, new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 0 }, "linear");

            var shakeLayer = draft.AddAdjustment(AdjustmentKind.CameraShake);
            draft.MutateAdjustment(shakeLayer.Id, a =>
            {
                a.CameraShakeSettings = new CameraShakeSettings { Amount = 18, Frequency = 20, Rotation = 2.0, Zoom = 1.04, Seed = (uint)Random.Shared.NextInt64(uint.MaxValue) };
            });
            draft.SetAnimationClip(shakeLayer.Id, f0, fEnd);
            draft.SetAnimationKeys(shakeLayer.Id, f0, new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 18 }, "linear");
            draft.SetAnimationKeys(shakeLayer.Id, fEnd - 1, new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 0 }, "linear");
        }, "ImpactFlashCut");
        return edit.Commit() ? flashLayer : null;
    }

    /// <summary>Animated anamorphic laser burst (laser_eye_burst) as a keyframed CrossFlash layer centered at unit coordinates.</summary>
    public static ProjectLayerRecord? ApplyLaserEyeBurst(EditorDocument document, double centerX = 0.5, double centerY = 0.42, int startFrame = 0, int durationFrames = 24, double angleDeg = 10)
    {
        int fps = document.Snapshot.Manifest.Timeline?.FramesPerSecond ?? 30;
        int dur = Math.Max(document.Snapshot.Manifest.Timeline?.DurationFrames ?? 120, startFrame + Math.Max(4, durationFrames));
        int f0 = Math.Max(0, startFrame);
        int fEnd = Math.Min(dur, f0 + Math.Max(4, durationFrames));
        int fPeak = Math.Min(fEnd - 1, f0 + Math.Max(2, (fEnd - f0) * 3 / 4));

        ProjectLayerRecord? flareLayer = null;
        var edit = document.PrepareAutomation(draft =>
        {
            draft.SetAnimationSettings(dur, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);
            flareLayer = draft.AddAdjustment(AdjustmentKind.CrossFlash);
            draft.MutateAdjustment(flareLayer.Id, a =>
            {
                a.CrossFlashSettings = new CrossFlashSettings
                {
                    Strength = 40,
                    CenterX = Math.Clamp(centerX, 0, 1),
                    CenterY = Math.Clamp(centerY, 0, 1),
                    Radius = Math.Max(140, draft.Snapshot.Manifest.Width * 0.28),
                    AngleDeg = angleDeg,
                    Rays = 2,
                    Wash = 0.14,
                    Color = new AdjustmentColor(1.0, 0.04, 0.12),
                };
            });
            draft.SetAnimationClip(flareLayer.Id, f0, fEnd);
            draft.SetAnimationKeys(flareLayer.Id, f0, new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 15 }, "smooth");
            draft.SetAnimationKeys(flareLayer.Id, fPeak, new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 95 }, "linear");
            if (fEnd - 1 > fPeak)
                draft.SetAnimationKeys(flareLayer.Id, fEnd - 1, new Dictionary<AnimationProperty, double> { [AnimationProperty.EffectAmount] = 45 }, "linear");
        }, "LaserEyeBurst");
        return edit.Commit() ? flareLayer : null;
    }

    /// <summary>
    /// Spawns a Homelander-MV-style graphic comic 5-point star fan with crisp multi-stripe diagonal
    /// ribbon tails (alternating crimson and white flat pop-art stars + parallel speed-line ribbons).
    /// All stars and ribbons are grouped in one Undo step and remain individually editable on the timeline.
    /// </summary>
    public static ProjectLayerRecord? ApplyStarMeteorTrail(
        EditorDocument document,
        string name = "Star Meteor Trail",
        int startFrame = 0,
        int durationFrames = 45,
        AdjustmentColor? tint = null)
    {
        int fps = document.Snapshot.Manifest.Timeline?.FramesPerSecond ?? 30;
        int span = Math.Clamp(durationFrames, 8, 600);
        int f0 = Math.Max(0, startFrame);
        int fEnd = f0 + span;
        int dur = Math.Max(document.Snapshot.Manifest.Timeline?.DurationFrames ?? 120, fEnd);

        double w = document.Snapshot.Manifest.Width;
        double h = document.Snapshot.Manifest.Height;
        var primary = tint ?? new AdjustmentColor(0.89, 0.04, 0.09); // Vivid comic crimson #E30A17
        var secondary = new AdjustmentColor(0.99, 0.99, 0.99);       // Crisp comic white #FCFCFC

        // Diagonal trajectory vector (shooting up-right at ~56 deg, matching MV f129..f143)
        const double angleDeg = 34.0; // clockwise tilt of vertical ribbon -> leans top-right!
        double rad = angleDeg * Math.PI / 180.0;
        double dirX = Math.Sin(rad), dirY = -Math.Cos(rad); // unit vector pointing up-right

        double starSize = Math.Clamp(Math.Min(w, h) * 0.22, 48, 280);
        double ribbonW = starSize * 0.42;
        double ribbonH = Math.Sqrt(w * w + h * h) * 0.85;

        // 4 alternating crimson & white stars arranged in the signature fan arc
        (double X, double Y, bool RedStar, bool RedRibbon, int Delay)[] fan =
        [
            (0.14, 0.34, true,  false, 2),
            (0.35, 0.24, false, true,  1),
            (0.58, 0.16, true,  false, 0),
            (0.76, 0.40, false, true,  2),
        ];

        var redStarSurf = DrawCrispFivePointStar(primary.Red, primary.Green, primary.Blue);
        var whiteStarSurf = DrawCrispFivePointStar(secondary.Red, secondary.Green, secondary.Blue);
        var redRibbonSurf = DrawGraphicStripedRibbon(primary, secondary, isPrimarySolid: true);
        var whiteRibbonSurf = DrawGraphicStripedRibbon(secondary, primary, isPrimarySolid: false);

        var createdIds = new List<Guid>(fan.Length * 2);
        Guid groupId = Guid.Empty;
        var edit = document.PrepareAutomation(draft =>
        {
            draft.SetAnimationSettings(dur, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);
            for (int i = 0; i < fan.Length; i++)
            {
                var item = fan[i];
                int fi0 = Math.Min(fEnd - 2, f0 + item.Delay);
                int fiLand = Math.Min(fEnd - 1, fi0 + Math.Max(2, Math.Min(4, span / 8)));
                int fiLast = fEnd - 1;

                double landX = w * item.X;
                double landY = h * item.Y;
                double entryDist = Math.Max(w, h) * 0.52;
                double driftDist = Math.Max(w, h) * 0.09;

                double startX = landX - dirX * entryDist;
                double startY = landY - dirY * entryDist;
                double endX = landX + dirX * driftDist;
                double endY = landY + dirY * driftDist;

                // 1. Striped ribbon trailing behind the star along (-dirX, -dirY)
                double ribOff = ribbonH * 0.48;
                var ribSurf = item.RedRibbon ? redRibbonSurf : whiteRibbonSurf;
                var ribPlace = new LayerTransform
                {
                    Origin = new PointD(landX - dirX * ribOff - ribbonW / 2, landY - dirY * ribOff - ribbonH / 2),
                    Size = new SizeD(ribbonW, ribbonH),
                    Rotation = angleDeg,
                };
                Guid ribId;
                using (var imp = draft.BeginFileImport())
                    ribId = imp.AddImage(ribSurf, $"{name} Ribbon {i + 1}", ribPlace).Id;
                createdIds.Add(ribId);
                draft.SetAnimationClip(ribId, fi0, fEnd);
                draft.SetAnimationKeys(ribId, fi0, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.PositionX] = startX - dirX * ribOff,
                    [AnimationProperty.PositionY] = startY - dirY * ribOff,
                }, "smooth");
                draft.SetAnimationKeys(ribId, fiLand, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.PositionX] = landX - dirX * ribOff,
                    [AnimationProperty.PositionY] = landY - dirY * ribOff,
                }, "linear");
                if (fiLast > fiLand)
                {
                    draft.SetAnimationKeys(ribId, fiLast, new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.PositionX] = endX - dirX * ribOff,
                        [AnimationProperty.PositionY] = endY - dirY * ribOff,
                    }, "linear");
                }

                // 2. Crisp 5-point comic star head right at the leading edge
                var starSurf = item.RedStar ? redStarSurf : whiteStarSurf;
                var starPlace = new LayerTransform
                {
                    Origin = new PointD(landX - starSize / 2, landY - starSize / 2),
                    Size = new SizeD(starSize, starSize),
                    Rotation = i % 2 == 0 ? -8 : 10,
                };
                Guid starId;
                using (var imp = draft.BeginFileImport())
                    starId = imp.AddImage(starSurf, $"{name} Star {i + 1}", starPlace).Id;
                createdIds.Add(starId);
                draft.SetAnimationClip(starId, fi0, fEnd);
                draft.SetAnimationKeys(starId, fi0, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.PositionX] = startX,
                    [AnimationProperty.PositionY] = startY,
                    [AnimationProperty.ScaleX] = 0.85,
                    [AnimationProperty.ScaleY] = 0.85,
                }, "smooth");
                draft.SetAnimationKeys(starId, fiLand, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.PositionX] = landX,
                    [AnimationProperty.PositionY] = landY,
                    [AnimationProperty.ScaleX] = 1.0,
                    [AnimationProperty.ScaleY] = 1.0,
                }, "linear");
                if (fiLast > fiLand)
                {
                    draft.SetAnimationKeys(starId, fiLast, new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.PositionX] = endX,
                        [AnimationProperty.PositionY] = endY,
                    }, "linear");
                }
            }
            if (draft.GroupLayers(createdIds) is { } grp)
            {
                grp.Name = name;
                groupId = grp.Id;
            }
        }, "StarMeteorTrail");

        return edit.Commit()
            ? document.Snapshot.Manifest.Layers.FirstOrDefault(l => l.Id == (groupId != Guid.Empty ? groupId : createdIds[0]))
            : null;
    }

    private static Surface DrawCrispFivePointStar(double rCol, double gCol, double bCol)
    {
        const int size = 256;
        var image = new Surface(size, size);
        double cx = size * 0.5, cy = size * 0.5;
        double outerR = size * 0.45;
        double innerR = outerR * 0.39;
        var pts = new (double X, double Y)[10];
        for (int i = 0; i < 10; i++)
        {
            double ang = -Math.PI / 2.0 + i * Math.PI / 5.0;
            double rad = (i & 1) == 0 ? outerR : innerR;
            pts[i] = (cx + Math.Cos(ang) * rad, cy + Math.Sin(ang) * rad);
        }
        byte rb = (byte)Math.Clamp((int)Math.Round(rCol * 255), 0, 255);
        byte gb = (byte)Math.Clamp((int)Math.Round(gCol * 255), 0, 255);
        byte bb = (byte)Math.Clamp((int)Math.Round(bCol * 255), 0, 255);

        // 2x2 supersampled crisp anti-aliased polygon fill
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            int hits = 0;
            for (int sy = 0; sy < 2; sy++)
            for (int sx = 0; sx < 2; sx++)
            {
                if (PointInPoly(x + 0.25 + sx * 0.5, y + 0.25 + sy * 0.5, pts)) hits++;
            }
            if (hits == 0) continue;
            byte a = (byte)(hits == 4 ? 255 : hits * 64);
            int p = y * image.Stride + x * 4;
            image.Pixels[p] = (byte)((rb * a + 127) / 255);
            image.Pixels[p + 1] = (byte)((gb * a + 127) / 255);
            image.Pixels[p + 2] = (byte)((bb * a + 127) / 255);
            image.Pixels[p + 3] = a;
        }
        return image;

        static bool PointInPoly(double px, double py, (double X, double Y)[] poly)
        {
            bool inside = false;
            for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
            {
                bool intersect = ((poly[i].Y > py) != (poly[j].Y > py))
                    && (px < (poly[j].X - poly[i].X) * (py - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X);
                if (intersect) inside = !inside;
            }
            return inside;
        }
    }

    private static Surface DrawGraphicStripedRibbon(AdjustmentColor mainCol, AdjustmentColor stripeCol, bool isPrimarySolid)
    {
        const int w = 128, h = 512;
        var image = new Surface(w, h);
        byte mr = (byte)Math.Clamp((int)Math.Round(mainCol.Red * 255), 0, 255);
        byte mg = (byte)Math.Clamp((int)Math.Round(mainCol.Green * 255), 0, 255);
        byte mb = (byte)Math.Clamp((int)Math.Round(mainCol.Blue * 255), 0, 255);
        byte sr = (byte)Math.Clamp((int)Math.Round(stripeCol.Red * 255), 0, 255);
        byte sg = (byte)Math.Clamp((int)Math.Round(stripeCol.Green * 255), 0, 255);
        byte sb = (byte)Math.Clamp((int)Math.Round(stripeCol.Blue * 255), 0, 255);

        // Iconic comic multi-stripe pattern across ribbon width u in [0, 1]:
        // bold outer bands + crisp thin parallel inner speed-lines + subtle transparent gaps
        for (int y = 0; y < h; y++)
        {
            double v = y / (double)(h - 1);
            // Crisp taper at the very top where ribbon joins star center
            double topTrim = v < 0.03 ? v / 0.03 : 1.0;
            for (int x = 0; x < w; x++)
            {
                double u = (x + 0.5) / w;
                double alphaF = 0.0;
                bool useStripe = false;
                if (isPrimarySolid)
                {
                    // Bold crimson ribbon with crisp thin white parallel speed-lines along the right/left edges
                    if (u >= 0.06 && u <= 0.94)
                    {
                        alphaF = 1.0;
                        if ((u >= 0.14 && u <= 0.19) || (u >= 0.72 && u <= 0.76) || (u >= 0.82 && u <= 0.88 && v > 0.12))
                            useStripe = true;
                        else if (u >= 0.65 && u <= 0.69 && v > 0.35)
                            alphaF = 0.0; // crisp comic gap line
                    }
                }
                else
                {
                    // Bold white comic speed-line ribbon with crisp thin crimson pinstripes & gaps
                    if (u >= 0.06 && u <= 0.94)
                    {
                        alphaF = 1.0;
                        if ((u >= 0.13 && u <= 0.18) || (u >= 0.25 && u <= 0.28) || (u >= 0.76 && u <= 0.81))
                            useStripe = true;
                        else if ((u >= 0.34 && u <= 0.38 && v > 0.18) || (u >= 0.66 && u <= 0.70 && v > 0.08))
                            alphaF = 0.0;
                    }
                }
                alphaF *= topTrim;
                if (alphaF <= 0.01) continue;
                byte a = (byte)Math.Clamp((int)Math.Round(alphaF * 255.0), 0, 255);
                byte rr = useStripe ? sr : mr, gg = useStripe ? sg : mg, bb = useStripe ? sb : mb;
                int p = y * image.Stride + x * 4;
                image.Pixels[p] = (byte)((rr * a + 127) / 255);
                image.Pixels[p + 1] = (byte)((gg * a + 127) / 255);
                image.Pixels[p + 2] = (byte)((bb * a + 127) / 255);
                image.Pixels[p + 3] = a;
            }
        }
        return image;
    }

    /// <summary>
    /// Applies rhythmic AMV beat-drop zoom pumps (snap to peakScale on each beat, smooth settle back to baseScale)
    /// in a single undo step. Preserves layer center and existing non-scale animation tracks.
    /// </summary>
    public static bool ApplyBeatZoomPump(EditorDocument document, Guid layerId, IReadOnlyList<int> beatFrames,
        double peakScale = 1.14, int settleFrames = 6, double baseScale = 1.0)
    {
        if (beatFrames.Count == 0) return false;
        var layer = document.Snapshot.Manifest.Layers.FirstOrDefault(l => l.Id == layerId);
        if (layer is null) return false;
        int dur = Math.Max(document.Snapshot.Manifest.Timeline?.DurationFrames ?? 120, beatFrames.Max() + settleFrames + 2);
        int fps = document.Snapshot.Manifest.Timeline?.FramesPerSecond ?? 30;
        double peak = Math.Clamp(peakScale, 1.02, 1.8);
        int settle = Math.Clamp(settleFrames, 2, 24);
        var sorted = beatFrames.Where(f => f >= 0 && f < dur).Distinct().OrderBy(f => f).ToList();
        if (sorted.Count == 0) return false;

        var edit = document.PrepareAutomation(draft =>
        {
            draft.SetAnimationSettings(dur, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);
            for (int i = 0; i < sorted.Count; i++)
            {
                int b = sorted[i];
                int nextBeat = i + 1 < sorted.Count ? sorted[i + 1] : dur - 1;
                if (b > 0 && (i == 0 || b - sorted[i - 1] > settle + 1))
                {
                    draft.SetAnimationKeys(layerId, b - 1, new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.ScaleX] = baseScale,
                        [AnimationProperty.ScaleY] = baseScale,
                    }, "linear");
                }
                draft.SetAnimationKeys(layerId, b, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.ScaleX] = peak,
                    [AnimationProperty.ScaleY] = peak,
                }, "smooth");
                int endSettle = Math.Min(b + settle, Math.Max(b + 1, nextBeat - 1));
                if (endSettle > b)
                {
                    draft.SetAnimationKeys(layerId, endSettle, new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.ScaleX] = baseScale,
                        [AnimationProperty.ScaleY] = baseScale,
                    }, "smooth");
                }
            }
        }, "BeatZoomPump");
        return edit.Commit();
    }

    /// <summary>
    /// Creates an editorial high-contrast MV graphic title card (clean graphic backdrop band,
    /// crisp crimson accent rule, bold main headline + optional tracked subtitle, kinetic slam + subtle shake)
    /// so titles stay razor-sharp and readable over any footage.
    /// </summary>
    public static Guid? ApplyComicTitleCard(EditorDocument document, string headline, string? subtitle = null,
        int startFrame = 0, int endFrame = 45, string palette = "noir")
    {
        if (string.IsNullOrWhiteSpace(headline)) return null;
        int w = document.Snapshot.Manifest.Width, h = document.Snapshot.Manifest.Height;
        int dur = Math.Max(document.Snapshot.Manifest.Timeline?.DurationFrames ?? 120, endFrame + 2);
        int fps = document.Snapshot.Manifest.Timeline?.FramesPerSecond ?? 30;
        int f0 = Math.Clamp(startFrame, 0, Math.Max(0, dur - 2));
        int f1 = Math.Clamp(endFrame, f0 + 2, dur);
        int land = Math.Min(f1 - 1, f0 + 4);

        // Editorial palette: "noir" (deep ink + white text + crimson rule), "crimson" (bold red + white + ink rule), "paper" (off-white + ink + crimson rule)
        var (bgR, bgG, bgB, fgR, fgG, fgB, accR, accG, accB) = palette switch
        {
            "crimson" => ((byte)214, (byte)12, (byte)28, 0.99, 0.99, 0.99, (byte)10, (byte)10, (byte)14),
            "paper" => ((byte)245, (byte)243, (byte)238, 0.05, 0.05, 0.07, (byte)222, (byte)14, (byte)28),
            _ => ((byte)11, (byte)11, (byte)15, 0.98, 0.98, 0.99, (byte)227, (byte)10, (byte)23),
        };

        // Crisp full-width graphic band plate with accent hairline rules top & bottom
        int bandH = Math.Clamp((int)Math.Round(h * 0.30), 120, h);
        int bandY = (h - bandH) / 2;
        var bandSurf = new Surface(w, bandH);
        int ruleH = Math.Max(3, bandH / 38);
        for (int y = 0; y < bandH; y++)
        {
            bool isRule = y < ruleH || y >= bandH - ruleH;
            byte r = isRule ? accR : bgR, g = isRule ? accG : bgG, b = isRule ? accB : bgB;
            byte a = isRule ? (byte)255 : (byte)242;
            byte pr = (byte)((r * a + 127) / 255), pg = (byte)((g * a + 127) / 255), pb = (byte)((b * a + 127) / 255);
            for (int x = 0; x < w; x++)
            {
                int p = y * bandSurf.Stride + x * 4;
                bandSurf.Pixels[p] = pr; bandSurf.Pixels[p + 1] = pg; bandSurf.Pixels[p + 2] = pb; bandSurf.Pixels[p + 3] = a;
            }
        }

        Guid groupId = Guid.Empty;
        var created = new List<Guid>(3);
        var edit = document.PrepareAutomation(draft =>
        {
            draft.SetAnimationSettings(dur, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);
            using (var imp = draft.BeginFileImport())
            {
                var band = imp.AddImage(bandSurf, $"{headline} Plate", new LayerTransform
                {
                    Origin = new PointD(0, bandY),
                    Size = new SizeD(w, bandH),
                });
                created.Add(band.Id);
                draft.SetAnimationClip(band.Id, f0, f1);
            }

            double mainSize = Math.Clamp(h * 0.13, 42, 136);
            double mainY = string.IsNullOrWhiteSpace(subtitle) ? bandY + bandH * 0.24 : bandY + bandH * 0.15;
            var mainText = draft.AddTextLayer(new LayerTextStyle
            {
                Content = headline.Trim(),
                FontName = "Impact",
                FontSize = mainSize,
                Tracking = 6,
                Alignment = TextAlignment.Center,
                Red = fgR,
                Green = fgG,
                Blue = fgB,
            }, new PointD(w * 0.08, mainY));
            if (mainText is not null)
            {
                created.Add(mainText.Id);
                // Center the rasterized text layer horizontally on the canvas
                double cx = (w - mainText.Transform.Size.Width) * 0.5;
                mainText.Transform.Origin = new PointD(cx, mainY);
                draft.SetAnimationClip(mainText.Id, f0, f1);
                draft.SetAnimationKeys(mainText.Id, f0, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.ScaleX] = 1.65,
                    [AnimationProperty.ScaleY] = 1.65,
                    [AnimationProperty.Opacity] = 0.0,
                }, "smooth");
                draft.SetAnimationKeys(mainText.Id, land, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.ScaleX] = 1.0,
                    [AnimationProperty.ScaleY] = 1.0,
                    [AnimationProperty.Opacity] = 1.0,
                }, "smooth");
                draft.SetLayerMotionEffects(mainText.Id, new LayerMotionEffects
                {
                    Shake = new LayerShakeSettings { AmplitudeX = 5, AmplitudeY = 6, Frequency = 22, Rotation = 1.1, FrameStep = 2, Seed = 31 },
                });
            }

            if (!string.IsNullOrWhiteSpace(subtitle))
            {
                double subSize = Math.Clamp(h * 0.036, 16, 40);
                double subY = bandY + bandH * 0.68;
                var subText = draft.AddTextLayer(new LayerTextStyle
                {
                    Content = subtitle.Trim().ToUpperInvariant(),
                    FontName = "Segoe UI",
                    FontSize = subSize,
                    Tracking = 18,
                    Alignment = TextAlignment.Center,
                    Red = accR / 255.0,
                    Green = accG / 255.0,
                    Blue = accB / 255.0,
                }, new PointD(w * 0.1, subY));
                if (subText is not null)
                {
                    subText.Transform.Origin = new PointD((w - subText.Transform.Size.Width) * 0.5, subY);
                    created.Add(subText.Id);
                    draft.SetAnimationClip(subText.Id, f0, f1);
                }
            }

            if (created.Count > 1 && draft.GroupLayers(created) is { } grp)
            {
                grp.Name = $"Title Card - {headline.Trim()}";
                groupId = grp.Id;
            }
            else if (created.Count == 1) groupId = created[0];
        }, "ComicTitleCard");
        return edit.Commit() ? groupId : null;
    }

    /// <summary>
    /// Adds a high-contrast Crimson Noir comic color grade (stark shadow/highlight separation with
    /// deep crimson mid-accent) in a single undo step.
    /// </summary>
    public static ProjectLayerRecord? ApplyCrimsonNoirGrade(EditorDocument document, int startFrame = 0, int? endFrame = null,
        bool crimsonHighlights = false)
    {
        int dur = Math.Max(document.Snapshot.Manifest.Timeline?.DurationFrames ?? 120, (endFrame ?? 120) + 1);
        int fps = document.Snapshot.Manifest.Timeline?.FramesPerSecond ?? 30;
        Guid addedId = Guid.Empty;
        var edit = document.PrepareAutomation(draft =>
        {
            draft.SetAnimationSettings(dur, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true);
            var layer = draft.AddAdjustment(AdjustmentKind.GradientMap);
            layer.Name = crimsonHighlights ? "Crimson Pop Grade" : "Ink Noir Grade";
            layer.Opacity = crimsonHighlights ? 0.85 : 0.72;
            layer.Adjustment!.GradientMapSettings = crimsonHighlights
                ? new GradientMapSettings { Shadows = new AdjustmentColor(0.04, 0.03, 0.05), Highlights = new AdjustmentColor(0.92, 0.07, 0.14) }
                : new GradientMapSettings { Shadows = new AdjustmentColor(0.03, 0.03, 0.05), Highlights = new AdjustmentColor(0.96, 0.95, 0.93) };
            layer.Adjustment.MarkModified();
            if (endFrame is { } f1 && f1 > startFrame) draft.SetAnimationClip(layer.Id, startFrame, f1);
            addedId = layer.Id;
        }, "CrimsonNoirGrade");
        if (!edit.Commit()) return null;
        return document.Snapshot.Manifest.Layers.FirstOrDefault(l => l.Id == addedId);
    }
}
