namespace Compositor.Core;

/// <summary>
/// One-step-undo kinetic typography presets built from Compositor's native text layers, keyframes,
/// layer motion effects, and clipped adjustment layers. Every preset plans its clip window up front,
/// authors only native editable animation, and publishes exactly one history step through
/// <see cref="EditorDocument.PrepareAutomation"/>.
/// </summary>
public static class TypographyPresetLibrary
{
    private const int FallbackFramesPerSecond = 30;
    private const int FallbackDurationFrames = 120;

    /// <summary>Stable seed so a callout's shake is identical across renders, saves, and reapplication.</summary>
    private const uint CalloutShakeSeed = 0x5459_5045u;

    /// <summary>
    /// Clean broadcast lower third: a white title (and an optional quieter subtitle) that slides in
    /// diagonally from below the bottom-left corner, overshoots its landing mark, settles, and fades
    /// out cleanly before its clip ends. Returns the title layer; the subtitle, when present, is a
    /// second editable text layer created in the same undo step.
    /// </summary>
    public static ProjectLayerRecord? ApplyLowerThird(EditorDocument doc, string title, string? subtitle = null,
        int startFrame = 0, int durationFrames = 90)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (string.IsNullOrWhiteSpace(title) || !TryPlanWindow(doc, startFrame, durationFrames, minSpan: 8, out var window))
            return null;

        string headline = title.Trim();
        string? deck = subtitle is { } subtitleText && !string.IsNullOrWhiteSpace(subtitleText) ? subtitleText.Trim() : null;
        double width = doc.Snapshot.Manifest.Width;
        double height = doc.Snapshot.Manifest.Height;
        double margin = Math.Clamp(width * 0.055, 16, 120);
        double titleSize = Math.Clamp(height * 0.055, 16, 96);
        double subtitleSize = Math.Clamp(height * 0.028, 11, 44);
        double titleCenterY = height * 0.76;
        double gap = Math.Clamp(height * 0.012, 3, 16);
        int fadeFrames = Math.Clamp(window.Span / 6, 4, 16);

        ProjectLayerRecord? result = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            if (!draft.SetAnimationSettings(window.Duration, window.Fps, window.Loop))
            {
                ok = false;
                return;
            }

            var titleLayer = draft.AddTextLayer(new LayerTextStyle
            {
                Content = headline,
                FontName = "Segoe UI",
                FontSize = titleSize,
                Tracking = 1,
                Alignment = TextAlignment.Left,
                Red = 1,
                Green = 1,
                Blue = 1,
            }, new PointD(margin, titleCenterY));
            if (titleLayer is null)
            {
                ok = false;
                return;
            }

            result = titleLayer;
            double titleWidth = titleLayer.Transform.Size.Width;
            double titleHeight = titleLayer.Transform.Size.Height;
            var titleTarget = new PointD(margin + titleWidth / 2, titleCenterY);
            titleLayer.Transform.Origin = new PointD(titleTarget.X - titleWidth / 2, titleTarget.Y - titleHeight / 2);

            if (!draft.SetAnimationClip(titleLayer.Id, window.Start, window.End)
                || !KeySlideIn(draft, titleLayer, window, titleTarget, titleWidth, titleHeight, fadeFrames))
            {
                ok = false;
                return;
            }

            if (deck is not null)
            {
                double subtitleTop = titleTarget.Y + titleHeight / 2 + gap;
                var subtitleLayer = draft.AddTextLayer(new LayerTextStyle
                {
                    Content = deck,
                    FontName = "Segoe UI",
                    FontSize = subtitleSize,
                    Tracking = 5,
                    Alignment = TextAlignment.Left,
                    Red = 0.84,
                    Green = 0.87,
                    Blue = 0.92,
                }, new PointD(margin, subtitleTop));
                if (subtitleLayer is null)
                {
                    ok = false;
                    return;
                }

                double subtitleWidth = subtitleLayer.Transform.Size.Width;
                double subtitleHeight = subtitleLayer.Transform.Size.Height;
                var subtitleTarget = new PointD(margin + subtitleWidth / 2, subtitleTop + subtitleHeight / 2);
                subtitleLayer.Transform.Origin = new PointD(subtitleTarget.X - subtitleWidth / 2,
                    subtitleTarget.Y - subtitleHeight / 2);

                if (!draft.SetAnimationClip(subtitleLayer.Id, window.Start, window.End)
                    || !KeySlideIn(draft, subtitleLayer, window, subtitleTarget, subtitleWidth, subtitleHeight, fadeFrames))
                {
                    ok = false;
                }
            }

            // Keep the primary title selected rather than the optional subtitle added above it.
            draft.Snapshot.Manifest.ActiveLayerId = titleLayer.Id;
        }, "LowerThird");

        return ok && edit.Commit() ? result : null;
    }

    /// <summary>
    /// Explosive comic-book impact callout: a rotated, Impact-set word that slams down from 2.4× to
    /// 0.94×, rebounds to 1.0×, and keeps a punchy camera shake. A clipped Ink Outline sits above the
    /// word and shares its clip. Returns the callout text layer; Undo removes the word, the outline,
    /// the motion effect, and the timeline in one step.
    /// </summary>
    public static ProjectLayerRecord? ApplyComicActionCallout(EditorDocument doc, string text, int impactFrame = 0,
        int durationFrames = 36, AdjustmentColor? accentColor = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (string.IsNullOrWhiteSpace(text) || !TryPlanWindow(doc, impactFrame, durationFrames, minSpan: 6, out var window))
            return null;

        string calloutText = text.Trim();
        double width = doc.Snapshot.Manifest.Width;
        double height = doc.Snapshot.Manifest.Height;
        double fontSize = Math.Clamp(height * 0.20, 34, 240);
        var inkColor = ClampedColor(accentColor, 0.04, 0.03, 0.05);
        int smash = Math.Min(window.End - 2, window.Start + Math.Max(1, window.Fps / 20));
        if (smash <= window.Start) smash = Math.Min(window.End - 2, window.Start + 1);
        int settle = Math.Min(window.End - 1, smash + Math.Max(2, window.Fps / 8));
        if (settle <= smash) settle = window.End - 1;

        ProjectLayerRecord? result = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            if (!draft.SetAnimationSettings(window.Duration, window.Fps, window.Loop))
            {
                ok = false;
                return;
            }

            double centerX = width * 0.5;
            double centerY = height * 0.44;
            var callout = draft.AddTextLayer(new LayerTextStyle
            {
                Content = calloutText,
                FontName = "Impact",
                FontSize = fontSize,
                Tracking = 2,
                Alignment = TextAlignment.Center,
                Red = 1.0,
                Green = 0.86,
                Blue = 0.10,
            }, new PointD(centerX, centerY));
            if (callout is null)
            {
                ok = false;
                return;
            }

            result = callout;
            callout.Transform.Origin = new PointD(centerX - callout.Transform.Size.Width / 2,
                centerY - callout.Transform.Size.Height / 2);
            callout.Transform.Rotation = -8;

            if (!draft.SetAnimationClip(callout.Id, window.Start, window.End)
                || !draft.SetAnimationKeys(callout.Id, window.Start, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.ScaleX] = 2.4,
                    [AnimationProperty.ScaleY] = 2.4,
                    [AnimationProperty.Rotation] = -16,
                }, "linear")
                || !draft.SetAnimationKeys(callout.Id, smash, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.ScaleX] = 0.94,
                    [AnimationProperty.ScaleY] = 0.94,
                    [AnimationProperty.Rotation] = -8,
                }, "smooth")
                || settle > smash && !draft.SetAnimationKeys(callout.Id, settle, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.ScaleX] = 1.0,
                    [AnimationProperty.ScaleY] = 1.0,
                }, "smooth")
                || !draft.SetLayerMotionEffects(callout.Id, new LayerMotionEffects
                {
                    Shake = new LayerShakeSettings
                    {
                        AmplitudeX = 8,
                        AmplitudeY = 9,
                        Frequency = 24,
                        Rotation = 2.0,
                        Scale = 0.03,
                        FrameStep = 1,
                        Seed = CalloutShakeSeed,
                    },
                }))
            {
                ok = false;
                return;
            }

            var ink = draft.AddAdjustment(AdjustmentKind.InkOutline);
            ink.Name = "Impact Ink Outline";
            ink.MaskSourceId = callout.Id;
            var inkAdjustment = ink.Adjustment!;
            inkAdjustment.InkOutlineSettings = new InkOutlineSettings
            {
                Thickness = Math.Clamp(fontSize * 0.07, 4, 40),
                Softness = 0.06,
                Color = inkColor,
                OuterOnly = true,
            };
            inkAdjustment.MarkModified();
            if (!draft.SetAnimationClip(ink.Id, window.Start, window.End))
            {
                ok = false;
            }

            // Keep the editable word selected; the clipped outline is an implementation detail.
            draft.Snapshot.Manifest.ActiveLayerId = callout.Id;
        }, "ComicActionCallout");

        return ok && edit.Commit() ? result : null;
    }

    /// <summary>
    /// Cinematic typewriter title: the words snap in on the second frame, drift subtly from left to
    /// their center mark over <paramref name="framesPerChar"/> per character, then hold still for the
    /// rest of the clip. The clip length is the typing time plus a readable hold. Returns the one
    /// editable text layer, or null for blank text or a non-positive character spacing.
    /// </summary>
    public static ProjectLayerRecord? ApplyTypewriterTitle(EditorDocument doc, string text, int startFrame = 0,
        int framesPerChar = 2)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (string.IsNullOrWhiteSpace(text) || framesPerChar <= 0) return null;

        string headline = text.Trim();
        int fps = doc.Snapshot.Manifest.Timeline?.FramesPerSecond ?? FallbackFramesPerSecond;
        long typing = Math.Clamp((long)headline.Length * framesPerChar, 4, ProjectTimeline.MaxFrames - 2);
        long hold = Math.Max(24, fps);
        long requested = Math.Min(ProjectTimeline.MaxFrames - (long)startFrame, typing + hold);
        if (requested <= 0 || !TryPlanWindow(doc, startFrame, (int)requested, minSpan: 8, out var window))
            return null;

        double width = doc.Snapshot.Manifest.Width;
        double height = doc.Snapshot.Manifest.Height;
        double fontSize = Math.Clamp(height * 0.07, 24, 132);
        double centerX = width * 0.5;
        double centerY = height * 0.46;
        double drift = Math.Clamp(width * 0.012, 4, 18);
        int typingEnd = Math.Min(window.End - 1, window.Start + (int)typing);
        int snap = Math.Min(window.End - 1, window.Start + 1);

        ProjectLayerRecord? result = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            if (!draft.SetAnimationSettings(window.Duration, window.Fps, window.Loop))
            {
                ok = false;
                return;
            }

            var title = draft.AddTextLayer(new LayerTextStyle
            {
                Content = headline,
                FontName = "Segoe UI",
                FontSize = fontSize,
                Tracking = 4,
                Alignment = TextAlignment.Center,
                Red = 0.97,
                Green = 0.97,
                Blue = 0.95,
            }, new PointD(centerX, centerY));
            if (title is null)
            {
                ok = false;
                return;
            }

            result = title;
            title.Transform.Origin = new PointD(centerX - title.Transform.Size.Width / 2,
                centerY - title.Transform.Size.Height / 2);

            if (!draft.SetAnimationClip(title.Id, window.Start, window.End)
                || !draft.SetAnimationKeys(title.Id, window.Start, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.PositionX] = centerX - drift,
                    [AnimationProperty.PositionY] = centerY,
                }, "smooth")
                || !draft.SetAnimationKeys(title.Id, window.Start, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.Opacity] = 0.0,
                }, "hold")
                || snap > window.Start && !draft.SetAnimationKeys(title.Id, snap, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.Opacity] = 1.0,
                }, "hold")
                || typingEnd > window.Start && !draft.SetAnimationKeys(title.Id, typingEnd, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.PositionX] = centerX,
                    [AnimationProperty.PositionY] = centerY,
                }, "smooth"))
            {
                ok = false;
            }
        }, "TypewriterTitle");

        return ok && edit.Commit() ? result : null;
    }

    /// <summary>
    /// Rhythmic word-pop captions: every cue becomes its own centered caption layer clipped exactly to
    /// <c>[Frame, Frame + holdFrames)</c>, with a hard 1.35× → 1.0× scale pop over its first frames.
    /// Blank words and out-of-range cues are skipped, and all surviving captions publish together in
    /// one undo step. Empty input returns an empty list without touching the document.
    /// </summary>
    public static IReadOnlyList<ProjectLayerRecord> ApplyWordPopCaptions(EditorDocument doc,
        IReadOnlyList<(int Frame, string Word)> cues, int holdFrames = 14)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(cues);
        if (cues.Count == 0 || holdFrames <= 0) return Array.Empty<ProjectLayerRecord>();

        var windows = new List<(int Frame, int End, string Word)>(cues.Count);
        foreach (var cue in cues)
        {
            if (string.IsNullOrWhiteSpace(cue.Word) || cue.Frame < 0 || cue.Frame >= ProjectTimeline.MaxFrames) continue;
            int end = (int)Math.Min(ProjectTimeline.MaxFrames, (long)cue.Frame + holdFrames);
            if (end <= cue.Frame) continue;
            windows.Add((cue.Frame, end, cue.Word.Trim()));
        }
        if (windows.Count == 0) return Array.Empty<ProjectLayerRecord>();

        int fps = doc.Snapshot.Manifest.Timeline?.FramesPerSecond ?? FallbackFramesPerSecond;
        int existing = doc.Snapshot.Manifest.Timeline?.DurationFrames ?? FallbackDurationFrames;
        int duration = Math.Max(existing, windows.Max(cue => cue.End));
        double width = doc.Snapshot.Manifest.Width;
        double height = doc.Snapshot.Manifest.Height;
        double fontSize = Math.Clamp(height * 0.11, 18, 150);
        double centerX = width * 0.5;
        double centerY = height * 0.72;

        IReadOnlyList<ProjectLayerRecord>? created = null;
        bool ok = true;
        var edit = doc.PrepareAutomation(draft =>
        {
            if (!draft.SetAnimationSettings(duration, fps, draft.Snapshot.Manifest.Timeline?.Loop ?? true))
            {
                ok = false;
                return;
            }

            var layers = new List<ProjectLayerRecord>(windows.Count);
            foreach (var cue in windows)
            {
                var caption = draft.AddTextLayer(new LayerTextStyle
                {
                    Content = cue.Word,
                    FontName = "Impact",
                    FontSize = fontSize,
                    Tracking = 1,
                    Alignment = TextAlignment.Center,
                    Red = 1,
                    Green = 1,
                    Blue = 1,
                }, new PointD(centerX, centerY));
                if (caption is null)
                {
                    ok = false;
                    return;
                }

                caption.Name = "Word Pop - " + EditorDocument.TextLayerName(cue.Word);
                caption.Transform.Origin = new PointD(centerX - caption.Transform.Size.Width / 2,
                    centerY - caption.Transform.Size.Height / 2);

                int pop = Math.Min(cue.End - 1, cue.Frame + 2);
                if (!draft.SetAnimationClip(caption.Id, cue.Frame, cue.End)
                    || !draft.SetAnimationKeys(caption.Id, cue.Frame, new Dictionary<AnimationProperty, double>
                    {
                        [AnimationProperty.ScaleX] = 1.35,
                        [AnimationProperty.ScaleY] = 1.35,
                    }, "smooth"))
                {
                    ok = false;
                    return;
                }
                if (pop > cue.Frame && !draft.SetAnimationKeys(caption.Id, pop, new Dictionary<AnimationProperty, double>
                {
                    [AnimationProperty.ScaleX] = 1.0,
                    [AnimationProperty.ScaleY] = 1.0,
                }, "smooth"))
                {
                    ok = false;
                    return;
                }
                layers.Add(caption);
            }
            created = layers;
        }, "WordPopCaptions");

        return ok && edit.Commit() && created is not null ? created : Array.Empty<ProjectLayerRecord>();
    }

    /// <summary>
    /// The shared slide: enter from off-screen bottom-left, overshoot the landing mark, settle on it,
    /// then fade out over the last frames of the clip. Centers the motion on each layer's own center so
    /// the keyed scale, rotation, and motion effects stay centered.
    /// </summary>
    private static bool KeySlideIn(EditorDocument draft, ProjectLayerRecord layer, Window window,
        PointD targetCenter, double layerWidth, double layerHeight, int fadeFrames)
    {
        int span = window.Span;
        int landing = Math.Min(window.End - 2, window.Start + Math.Clamp(span * 2 / 5, 4, 18));
        if (landing <= window.Start) landing = Math.Min(window.End - 1, window.Start + 1);
        int settle = Math.Min(window.End - 1, landing + Math.Max(2, window.Fps / 12));
        if (settle <= landing) settle = Math.Min(window.End - 1, landing + 1);
        double entryX = -(layerWidth / 2) - Math.Max(8, layerWidth * 0.05);
        double entryY = targetCenter.Y + Math.Max(18, layerHeight * 1.4);
        double overshootX = Math.Max(3, layerWidth * 0.012);
        double overshootY = Math.Max(2, layerHeight * 0.04);

        bool ok = draft.SetAnimationKeys(layer.Id, window.Start, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.PositionX] = entryX,
            [AnimationProperty.PositionY] = entryY,
            [AnimationProperty.Opacity] = 1.0,
        }, "smooth");

        if (landing > window.Start)
        {
            ok &= draft.SetAnimationKeys(layer.Id, landing, new Dictionary<AnimationProperty, double>
            {
                [AnimationProperty.PositionX] = targetCenter.X + overshootX,
                [AnimationProperty.PositionY] = targetCenter.Y - overshootY,
            }, "smooth");
        }
        if (settle > landing)
        {
            ok &= draft.SetAnimationKeys(layer.Id, settle, new Dictionary<AnimationProperty, double>
            {
                [AnimationProperty.PositionX] = targetCenter.X,
                [AnimationProperty.PositionY] = targetCenter.Y,
            }, "smooth");
        }

        int fadeAt = Math.Max(settle + 1, window.End - fadeFrames);
        if (fadeAt < window.End - 1)
        {
            ok &= draft.SetAnimationKeys(layer.Id, fadeAt, new Dictionary<AnimationProperty, double>
            {
                [AnimationProperty.Opacity] = 1.0,
            }, "linear");
            ok &= draft.SetAnimationKeys(layer.Id, window.End - 1, new Dictionary<AnimationProperty, double>
            {
                [AnimationProperty.Opacity] = 0.0,
            }, "linear");
        }
        return ok;
    }

    /// <summary>
    /// Plans a clip's inclusive start, exclusive end, and a timeline long enough to hold both without
    /// remapping or truncating existing animation.
    /// </summary>
    private static bool TryPlanWindow(EditorDocument doc, int startFrame, int durationFrames, int minSpan, out Window window)
    {
        window = default;
        if (startFrame < 0 || startFrame >= ProjectTimeline.MaxFrames || durationFrames <= 0) return false;
        long end = Math.Min(ProjectTimeline.MaxFrames, (long)startFrame + Math.Max(durationFrames, minSpan));
        if (end - startFrame < 2) return false;

        var timeline = doc.Snapshot.Manifest.Timeline;
        int fps = timeline?.FramesPerSecond ?? FallbackFramesPerSecond;
        int duration = Math.Max(timeline?.DurationFrames ?? FallbackDurationFrames, (int)end);
        window = new Window(fps, startFrame, (int)end, duration, timeline?.Loop ?? true);
        return true;
    }

    private static AdjustmentColor ClampedColor(AdjustmentColor? color, double red, double green, double blue) => color is null
        ? new AdjustmentColor(red, green, blue)
        : new AdjustmentColor(Channel(color.Red, red), Channel(color.Green, green), Channel(color.Blue, blue));

    private static double Channel(double value, double fallback) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : fallback;

    private readonly record struct Window(int Fps, int Start, int End, int Duration, bool Loop)
    {
        public int Span => End - Start;
    }
}
