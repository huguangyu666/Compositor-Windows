namespace Compositor.Core;

/// <summary>
/// One named stretch of a template's timeline: the intro hook, the body, the outro. Both ends are
/// fractions of the template's length, so a segment lands on the same beat whatever the project's
/// own frame count is; <see cref="InFrame"/> and <see cref="OutFrame"/> resolve them onto the
/// timeline grid the document actually uses.
/// </summary>
public sealed record ProjectTemplateSegment(string Name, double Start, double End)
{
    /// <summary>
    /// The segment's first timeline frame, inclusive. Rounding is away from zero and the result is
    /// kept inside the timeline: never negative, never on the final frame, which a clip may not start on.
    /// </summary>
    public int InFrame(int durationFrames)
    {
        int last = Math.Max(0, durationFrames - 1);
        return (int)Math.Clamp(Math.Round(Start * durationFrames, MidpointRounding.AwayFromZero), 0, last);
    }

    /// <summary>
    /// The segment's end timeline frame, exclusive: at least one frame after <see cref="InFrame"/> and
    /// never past the timeline's own end, which is the shape <see cref="ProjectTimeline"/> accepts.
    /// </summary>
    public int OutFrame(int durationFrames) => (int)Math.Clamp(
        Math.Round(End * durationFrames, MidpointRounding.AwayFromZero), InFrame(durationFrames) + 1, Math.Max(1, durationFrames));
}

/// <summary>
/// How much of the canvas a platform's own furniture covers, as fractions of each edge. A 16:9
/// upload is symmetric; a vertical short is not, because the app draws its caption bar and rail over
/// the bottom and the right of the frame.
/// </summary>
public sealed record ProjectTemplateSafeArea(double Left, double Top, double Right, double Bottom)
{
    /// <summary>Whether the four margins leave a rectangle rather than swallowing the canvas.</summary>
    public bool IsValid =>
        double.IsFinite(Left) && double.IsFinite(Top) && double.IsFinite(Right) && double.IsFinite(Bottom)
        && Left is >= 0 and < 0.5 && Top is >= 0 and < 0.5 && Right is >= 0 and < 0.5 && Bottom is >= 0 and < 0.5
        && Left + Right < 1 && Top + Bottom < 1;

    /// <summary>The line the reference label spells out, e.g. <c>Safe area  L 5% · T 10% · R 15% · B 25%</c>.</summary>
    public string Caption => $"Safe area  L {Percent(Left)} · T {Percent(Top)} · R {Percent(Right)} · B {Percent(Bottom)}";

    private static string Percent(double fraction) => $"{fraction * 100:0.#}%";
}

/// <summary>
/// One ready-to-start project template: the canvas, the frame rate and length the platform wants,
/// the timeline segments the edit is planned in, and the margins its own chrome covers.
/// The seven fields a client reads first are <see cref="Id"/>, <see cref="DisplayName"/>,
/// <see cref="Width"/>, <see cref="Height"/>, <see cref="FramesPerSecond"/>,
/// <see cref="DurationFrames"/> and <see cref="Description"/>; <see cref="Segments"/> and
/// <see cref="SafeArea"/> are what the factory turns into clips, guides and reference layers.
/// </summary>
public sealed record ProjectTemplateSpec(
    string Id,
    string DisplayName,
    int Width,
    int Height,
    int FramesPerSecond,
    int DurationFrames,
    string Description,
    IReadOnlyList<ProjectTemplateSegment> Segments,
    ProjectTemplateSafeArea SafeArea)
{
    /// <summary>
    /// The template's own name without its rate suffix — <c>YouTube 16:9</c> for
    /// <c>YouTube 16:9 · 60 fps</c>. Every layer the factory creates is named after it, which is how
    /// a second application finds and replaces the stack the first one made.
    /// </summary>
    public string FamilyName => DisplayName.Split(" · ", 2, StringSplitOptions.None)[0];

    /// <summary>The reduced pixel ratio, <c>16:9</c> for 1920×1080 and <c>9:16</c> for 1080×1920.</summary>
    public string AspectLabel
    {
        get
        {
            int divisor = GreatestCommonDivisor(Width, Height);
            return $"{Width / divisor}:{Height / divisor}";
        }
    }

    /// <summary>How long the finished edit runs, in seconds at the template's own rate.</summary>
    public double DurationSeconds => DurationFrames / (double)FramesPerSecond;

    private static int GreatestCommonDivisor(int left, int right)
    {
        while (right != 0)
        {
            (left, right) = (right, left % right);
        }
        return Math.Max(1, Math.Abs(left));
    }
}

/// <summary>
/// One segment marker an application created: the placeholder layer that carries the clip and the
/// timeline window the clip covers. Reported so a client can name the range without diffing tracks.
/// </summary>
public sealed record ProjectTemplateSegmentPlacement(string Name, Guid LayerId, int InFrame, int OutFrame);

/// <summary>
/// What one <see cref="ProjectTemplateFactory.ApplyTemplateToDocument"/> published: the template it
/// used, the title it wrote into the title placeholder, the ids of the placeholders and folders it
/// created, the resolved segment windows and how many safe-area guides the template asks for.
/// </summary>
public sealed record ProjectTemplateResult(
    ProjectTemplateSpec Template,
    string ProjectTitle,
    Guid BackgroundLayerId,
    Guid TitleLayerId,
    Guid SafeAreaFolderId,
    Guid SegmentFolderId,
    IReadOnlyList<ProjectTemplateSegmentPlacement> Segments,
    int GuideCount);

/// <summary>
/// A brand-new project built from a template: the open document a caller can keep editing, and what
/// the application created inside it. <see cref="ProjectTemplateFactory.CreateProjectFromTemplate"/>
/// is the snapshot-only form of the same thing.
/// </summary>
public sealed record ProjectTemplateCreation(EditorDocument Document, ProjectTemplateResult Result);

/// <summary>
/// The one-click project factory: four standardized starting documents — YouTube 16:9 at 60 fps,
/// TikTok/Shorts 9:16 at 60 fps, a Bilibili AMV at 1080p60 and a square 1:1 social promo at 30 fps —
/// and the two operations that use them.
/// <para>
/// <see cref="CreateProjectFromTemplate"/> builds a brand-new project: the canvas, the frame rate and
/// the length the template names, one dark background placeholder the full size of the canvas, a
/// centered title placeholder that spells the project title, a "Safe Area Reference" folder holding a
/// label that says where the platform's furniture sits, four guides on those same margins, and a
/// "Timeline Segments" folder holding one named marker per segment, each clipped to its own window so
/// the timeline reads as a storyboard from the first frame. The result is validated with
/// <see cref="ProjectValidator.Validate"/> before it is handed back.
/// </para>
/// <para>
/// <see cref="ApplyTemplateToDocument"/> does the same to an open document without discarding what is
/// already in it: the existing artwork stays, the canvas and timeline are reconfigured, and the
/// placeholders land above (the background) or above the rest (the title and the reference stack) as
/// ordinary, still-editable layers. Like every local automation edit it runs on
/// <see cref="EditorDocument.PrepareAutomation"/>'s fork, so <see cref="ProjectValidator.Validate"/>
/// gates the result, a refusal publishes nothing, and success is exactly one Undo step.
/// </para>
/// <para>
/// A document may carry only one factory stack at a time: applying any template first deletes the
/// layers a previous application created (recognized by the template's <see cref="ProjectTemplateSpec.FamilyName"/>
/// prefix in their names) and then rebuilds the stack, so switching from a 9:16 short to a 16:9 upload
/// swaps the canvas instead of stacking two templates on top of each other. A refusal — a shorter
/// template than the animation already in the document, a locked layer, a canvas the format cannot
/// hold — leaves the document and its history exactly as they were and returns null.
/// </para>
/// </summary>
public static class ProjectTemplateFactory
{
    /// <summary>The long-form YouTube canvas: 1920×1080 at 60 fps for ten seconds.</summary>
    public const string YouTubeId = "youtube-16x9-60fps";

    /// <summary>The vertical short canvas: 1080×1920 at 60 fps for fifteen seconds.</summary>
    public const string TikTokId = "tiktok-9x16-60fps";

    /// <summary>The 1080p60 AMV canvas: 1920×1080 at 60 fps for thirty seconds.</summary>
    public const string BilibiliAmvId = "bilibili-amv-60fps";

    /// <summary>The square promo canvas: 1080×1080 at 30 fps for fifteen seconds.</summary>
    public const string SquarePromoId = "square-promo-30fps";

    /// <summary>The history label Undo shows for a template application.</summary>
    public const string HistoryOperation = "ApplyProjectTemplate";

    /// <summary>The most text a template writes into the title placeholder.</summary>
    public const int MaxProjectTitleLength = 200;

    /// <summary>The face the placeholders are set in; GDI+ falls back to the generic sans if it is absent.</summary>
    private const string PlaceholderFont = "Segoe UI";

    /// <summary>The dark slate a fresh canvas starts on, premultiplied against full opacity.</summary>
    private const byte BackdropRed = 24, BackdropGreen = 24, BackdropBlue = 30;

    /// <summary>The four templates, in the order <see cref="GetAvailableTemplates"/> advertises them.</summary>
    private static readonly ProjectTemplateSpec[] Templates =
    [
        new(
            YouTubeId,
            "YouTube 16:9 · 60 fps",
            1920,
            1080,
            60,
            600,
            "The long-form YouTube upload: a 1920×1080 canvas at 60 fps for ten seconds. The frame is "
            + "cut into a 15% hook, a 70% body and a 15% end card, and the reference guides sit 5% in from "
            + "every edge, which is the margin YouTube's player chrome leaves alone.",
            [
                new("Hook", 0, 0.15),
                new("Body", 0.15, 0.85),
                new("End card", 0.85, 1),
            ],
            new(0.05, 0.05, 0.05, 0.05)),
        new(
            TikTokId,
            "TikTok / Shorts 9:16 · 60 fps",
            1080,
            1920,
            60,
            900,
            "The vertical short for TikTok, Reels and YouTube Shorts: a 1080×1920 canvas at 60 fps for "
            + "fifteen seconds. The frame is cut into a 10% hook, an 80% story and a 10% call to action, "
            + "and the safe area is asymmetric because the app draws its caption bar over the bottom 25%, "
            + "its rail over the right 15% and its header over the top 10%.",
            [
                new("Hook", 0, 0.1),
                new("Story", 0.1, 0.9),
                new("Call to action", 0.9, 1),
            ],
            new(0.05, 0.10, 0.15, 0.25)),
        new(
            BilibiliAmvId,
            "Bilibili AMV 1080p · 60 fps",
            1920,
            1080,
            60,
            1800,
            "The Bilibili anime music video: a 1920×1080 canvas at 60 fps for thirty seconds. The frame "
            + "is cut to the music into an 8% intro, a 37% verse, a 35% chorus and a 20% outro, and the "
            + "reference guides sit 5% in from every edge so letterboxing and titles stay inside the "
            + "player's picture.",
            [
                new("Intro", 0, 0.08),
                new("Verse", 0.08, 0.45),
                new("Chorus", 0.45, 0.8),
                new("Outro", 0.8, 1),
            ],
            new(0.05, 0.05, 0.05, 0.05)),
        new(
            SquarePromoId,
            "Square promo 1:1 · 30 fps",
            1080,
            1080,
            30,
            450,
            "The square social promo for feeds and sponsored posts: a 1080×1080 canvas at 30 fps for "
            + "fifteen seconds. The frame is cut into a 20% hook, a 55% product and a 25% call to action, "
            + "and the reference guides sit 6% in from every edge, which keeps the message inside the "
            + "rounded-corner crop a feed shows.",
            [
                new("Hook", 0, 0.2),
                new("Product", 0.2, 0.75),
                new("Call to action", 0.75, 1),
            ],
            new(0.06, 0.06, 0.06, 0.06)),
    ];

    /// <summary>
    /// The four templates, in the order a client should list them. The list is read-only and fixed:
    /// a template's canvas, rate and length are part of the product promise, not a per-call option.
    /// </summary>
    public static IReadOnlyList<ProjectTemplateSpec> GetAvailableTemplates() => Array.AsReadOnly(Templates);

    /// <summary>
    /// The template a client's id names, ignoring case around it, or null when no template carries it.
    /// </summary>
    public static ProjectTemplateSpec? FindTemplate(string? templateId) => string.IsNullOrWhiteSpace(templateId)
        ? null
        : Templates.FirstOrDefault(spec => string.Equals(spec.Id, templateId.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The template a client's id names, or the exception that explains the choice with.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// <paramref name="templateId"/> is null, blank, or does not name one of the four templates.
    /// </exception>
    public static ProjectTemplateSpec RequireTemplate(string? templateId) =>
        FindTemplate(templateId) ?? throw new ArgumentException(
            $"'{templateId}' is not a project template; choose {string.Join(", ", Templates.Select(spec => spec.Id))}.",
            nameof(templateId));

    /// <summary>
    /// Applies a template to the open document as exactly one Undo step: the canvas, the frame rate and
    /// the length become the template's, the background and title placeholders, the safe-area reference
    /// folder and label, the safe-area guides and the timeline segment markers are created, and any stack
    /// a previous application left is replaced rather than stacked on.
    /// </summary>
    /// <param name="document">The open document; nothing is published when the request is refused.</param>
    /// <param name="templateId">One of <see cref="YouTubeId"/>, <see cref="TikTokId"/>, <see cref="BilibiliAmvId"/> or <see cref="SquarePromoId"/>.</param>
    /// <param name="projectTitle">
    /// The words the title placeholder shows; null or blank falls back to the template's display name.
    /// </param>
    /// <returns>
    /// What was created, or null when the document refused the edit — a locked layer, an animation that
    /// no longer fits the template's shorter timeline, or a canvas the format cannot carry — in which
    /// case the document and its history are untouched.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="templateId"/> names no template, or <paramref name="projectTitle"/> is longer
    /// than <see cref="MaxProjectTitleLength"/> characters.
    /// </exception>
    public static ProjectTemplateResult? ApplyTemplateToDocument(EditorDocument document, string templateId, string? projectTitle = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        var spec = RequireTemplate(templateId);
        string title = ProjectTitle(projectTitle, spec);
        ProjectTemplateResult? applied = null;
        try
        {
            var edit = document.PrepareAutomation(draft => applied = Apply(draft, spec, title), HistoryOperation);
            return edit.Commit() ? applied : null;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or ProjectFormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// The new-project form of <see cref="ApplyTemplateToDocument"/>: a document that holds nothing but
    /// the template's own placeholders, validated and ready to save or open.
    /// </summary>
    /// <param name="templateId">One of the four template ids.</param>
    /// <param name="projectTitle">The words the title placeholder shows; null falls back to the display name.</param>
    /// <returns>A snapshot whose manifest passes <see cref="ProjectValidator.Validate"/>.</returns>
    /// <exception cref="ArgumentException">The id names no template, or the title is too long.</exception>
    /// <exception cref="InvalidOperationException">The template could not be applied to an empty document.</exception>
    public static ProjectSnapshot CreateProjectFromTemplate(string templateId, string? projectTitle = null) =>
        CreateDocumentFromTemplate(templateId, projectTitle).Document.Snapshot;

    /// <summary>
    /// The open-document form of <see cref="CreateProjectFromTemplate"/>: an
    /// <see cref="EditorDocument"/> that holds nothing but the template's own placeholders, plus what
    /// the application created, so a caller that has to report the layer ids does not have to find
    /// them again by name.
    /// </summary>
    /// <param name="templateId">One of the four template ids.</param>
    /// <param name="projectTitle">The words the title placeholder shows; null falls back to the display name.</param>
    /// <returns>The document and the application result; the manifest passes <see cref="ProjectValidator.Validate"/>.</returns>
    /// <exception cref="ArgumentException">The id names no template, or the title is too long.</exception>
    /// <exception cref="InvalidOperationException">The template could not be applied to an empty document.</exception>
    public static ProjectTemplateCreation CreateDocumentFromTemplate(string templateId, string? projectTitle = null)
    {
        var spec = RequireTemplate(templateId);
        string title = ProjectTitle(projectTitle, spec);
        var manifest = new ProjectManifest
        {
            DocumentId = Guid.NewGuid(),
            Version = ProjectManifest.CurrentVersion,
            Resolution = 72,
            Width = spec.Width,
            Height = spec.Height,
            Layers = [],
            Guides = [],
        };
        var document = new EditorDocument(new ProjectSnapshot
        {
            Manifest = manifest,
            Images = new Dictionary<Guid, Surface>(),
            Masks = new Dictionary<Guid, MaskSurface>(),
        });
        var result = ApplyTemplateToDocument(document, spec.Id, title)
            ?? throw new InvalidOperationException($"The {spec.DisplayName} template could not be applied to a new document.");
        ProjectValidator.Validate(document.Snapshot.Manifest);
        return new ProjectTemplateCreation(document, result);
    }

    // ------------------------------------------------------------------ the one edit

    /// <summary>
    /// The body of both operations, run against the automation fork: resize first so every placeholder
    /// is measured against the canvas the template names, set the timeline next so the segments have a
    /// grid to land on, then replace the previous stack and build the new one.
    /// </summary>
    private static ProjectTemplateResult Apply(EditorDocument draft, ProjectTemplateSpec spec, string title)
    {
        Require(draft.SetCanvasSize(spec.Width, spec.Height),
            $"The canvas could not be set to {spec.Width}×{spec.Height}; a layer is locked, or the new bounds would "
            + "put an existing placement outside the document.");
        Require(draft.SetAnimationSettings(spec.DurationFrames, spec.FramesPerSecond, loop: true),
            $"The timeline could not be set to {spec.DurationFrames} frames at {spec.FramesPerSecond} fps; the "
            + "animation already in the document does not fit that shorter grid.");

        RemoveOwnedStacks(draft);

        var background = AddBackground(draft, spec);
        var titleLayer = AddTitle(draft, spec, title);
        var safeAreaFolder = AddSafeArea(draft, spec, out int guideCount);
        // A blank layer inherits the active layer's parent, and grouping left the safe-area folder
        // active; stepping back to the title keeps the segment folder at the top level beside it.
        draft.SetActiveLayer(titleLayer.Id);
        var (segmentFolder, placements) = AddSegmentMarkers(draft, spec);

        Require(draft.SetAnimationClip(background.Id, 0, spec.DurationFrames),
            "The background placeholder could not be clipped to the whole timeline.");
        if (spec.Segments.Count > 0)
        {
            var intro = spec.Segments[0];
            Require(draft.SetAnimationClip(titleLayer.Id, intro.InFrame(spec.DurationFrames), intro.OutFrame(spec.DurationFrames)),
                $"The title placeholder could not be clipped to the {intro.Name} segment.");
        }
        foreach (var placement in placements)
        {
            Require(draft.SetAnimationClip(placement.LayerId, placement.InFrame, placement.OutFrame),
                $"The {placement.Name} segment marker could not be clipped to frames [{placement.InFrame}, {placement.OutFrame}).");
        }

        draft.SetActiveLayer(titleLayer.Id);
        return new ProjectTemplateResult(spec, title, background.Id, titleLayer.Id, safeAreaFolder.Id,
            segmentFolder.Id, placements.AsReadOnly(), guideCount);
    }

    /// <summary>
    /// Deletes the placeholders, folders and markers a previous application created, whichever template
    /// they came from: a document carries one factory stack at a time, which is what makes switching
    /// from a vertical short to a widescreen upload a swap rather than a second set of placeholders.
    /// </summary>
    private static void RemoveOwnedStacks(EditorDocument draft)
    {
        var owned = draft.Snapshot.Manifest.Layers
            .Where(layer => IsOwnedName(layer.Name))
            .Select(layer => layer.Id)
            .ToList();
        if (owned.Count == 0) return;
        Require(draft.DeleteLayers(owned),
            "The placeholders a previous template application created could not be removed; a layer is locked.");
    }

    /// <summary>Whether a layer name carries a template's family prefix.</summary>
    public static bool IsOwnedName(string? layerName) => layerName is not null
        && Templates.Any(spec => layerName.StartsWith(OwnedPrefix(spec), StringComparison.Ordinal));

    /// <summary>The full-size dark placeholder the artwork sits on.</summary>
    private static ProjectLayerRecord AddBackground(EditorDocument draft, ProjectTemplateSpec spec)
    {
        var surface = Solid(spec.Width, spec.Height, BackdropRed, BackdropGreen, BackdropBlue);
        var layer = draft.ImportImage(surface, OwnedName(spec, "Background"));
        Require(draft.PlaceLayer(layer.Id, null, atBottom: true),
            "The background placeholder could not be placed under the existing layers.");
        return layer;
    }

    /// <summary>The centered title placeholder, set in the safe area's top band.</summary>
    private static ProjectLayerRecord AddTitle(EditorDocument draft, ProjectTemplateSpec spec, string title)
    {
        var style = new LayerTextStyle
        {
            Content = title,
            FontName = PlaceholderFont,
            FontSize = TitleFontSize(spec),
            Red = 0.97,
            Green = 0.97,
            Blue = 1,
            Alignment = TextAlignment.Center,
        };
        var size = TextRasterizer.TextBoxSize(style);
        var origin = new PointD(
            Math.Round((spec.Width - size.Width) / 2),
            Math.Round(spec.SafeArea.Top * spec.Height + style.FontSize * 0.5));
        var layer = draft.AddTextLayer(style, origin, new LayerTransform { Origin = origin, Size = size })
            ?? throw new InvalidOperationException($"The {spec.DisplayName} title placeholder could not be rasterized.");
        draft.RenameLayer(layer.Id, OwnedName(spec, "Title"));
        return layer;
    }

    /// <summary>
    /// The reference stack: a label that names the platform's margins, wrapped in a folder so it can be
    /// hidden in one click, plus a guide on each of the four safe-area lines. A guide already sitting on
    /// a line is left alone, so applying the same template twice does not pile copies of it up.
    /// </summary>
    private static ProjectLayerRecord AddSafeArea(EditorDocument draft, ProjectTemplateSpec spec, out int guideCount)
    {
        var style = new LayerTextStyle
        {
            Content = spec.SafeArea.Caption,
            FontName = PlaceholderFont,
            FontSize = LabelFontSize(spec),
            Red = 0.62,
            Green = 0.68,
            Blue = 0.8,
            Alignment = TextAlignment.Left,
        };
        var size = TextRasterizer.TextBoxSize(style);
        var origin = new PointD(
            Math.Round(spec.SafeArea.Left * spec.Width + style.FontSize * 0.4),
            Math.Round((1 - spec.SafeArea.Bottom) * spec.Height - size.Height - style.FontSize * 0.4));
        var layer = draft.AddTextLayer(style, origin, new LayerTransform { Origin = origin, Size = size })
            ?? throw new InvalidOperationException($"The {spec.DisplayName} safe-area label could not be rasterized.");
        draft.RenameLayer(layer.Id, OwnedName(spec, "Safe Area"));
        var folder = draft.GroupLayers(layer.Id)
            ?? throw new InvalidOperationException($"The {spec.DisplayName} safe-area reference could not be folded into its folder.");
        draft.RenameLayer(folder.Id, OwnedName(spec, "Safe Area Reference"));

        guideCount = 0;
        foreach (var (axis, position) in SafeAreaGuides(spec))
        {
            bool exists = draft.Snapshot.Manifest.Guides?.Any(guide =>
                guide.Axis == axis && Math.Abs(guide.Position - position) < 0.5) == true;
            if (!exists) draft.AddGuide(axis, position);
            guideCount++;
        }
        return folder;
    }

    /// <summary>
    /// One marker layer per segment, folded into a common folder and returned with the resolved window
    /// its clip covers. The layers are blank — no pixels and no effect on the picture — so the markers
    /// live on the timeline without showing on the canvas.
    /// </summary>
    private static (ProjectLayerRecord Folder, List<ProjectTemplateSegmentPlacement> Placements) AddSegmentMarkers(
        EditorDocument draft, ProjectTemplateSpec spec)
    {
        var placements = new List<ProjectTemplateSegmentPlacement>(spec.Segments.Count);
        var markers = new List<Guid>(spec.Segments.Count);
        for (int index = 0; index < spec.Segments.Count; index++)
        {
            var segment = spec.Segments[index];
            var marker = draft.AddBlankLayer()
                ?? throw new InvalidOperationException($"The {spec.DisplayName} template could not add its segment markers.");
            draft.RenameLayer(marker.Id, OwnedName(spec, $"Segment {index + 1} · {segment.Name}"));
            markers.Add(marker.Id);
            placements.Add(new ProjectTemplateSegmentPlacement(
                segment.Name, marker.Id, segment.InFrame(spec.DurationFrames), segment.OutFrame(spec.DurationFrames)));
        }
        var folder = draft.GroupLayers(markers)
            ?? throw new InvalidOperationException($"The {spec.DisplayName} segment markers could not be folded into their folder.");
        draft.RenameLayer(folder.Id, OwnedName(spec, "Timeline Segments"));
        return (folder, placements);
    }

    /// <summary>The four safe-area lines, one per margin, in document pixels.</summary>
    private static IEnumerable<(GuideAxis Axis, double Position)> SafeAreaGuides(ProjectTemplateSpec spec)
    {
        yield return (GuideAxis.Vertical, Math.Round(spec.SafeArea.Left * spec.Width));
        yield return (GuideAxis.Vertical, Math.Round(spec.Width - spec.SafeArea.Right * spec.Width));
        yield return (GuideAxis.Horizontal, Math.Round(spec.SafeArea.Top * spec.Height));
        yield return (GuideAxis.Horizontal, Math.Round(spec.Height - spec.SafeArea.Bottom * spec.Height));
    }

    /// <summary>
    /// The words the title placeholder shows: the caller's title, or the template's own display name —
    /// <c>YouTube 16:9 · 60 fps</c> — which tells the person looking at a fresh canvas which platform it
    /// was built for.
    /// </summary>
    private static string ProjectTitle(string? projectTitle, ProjectTemplateSpec spec)
    {
        if (string.IsNullOrWhiteSpace(projectTitle)) return spec.DisplayName;
        string title = projectTitle.Trim();
        if (title.Length > MaxProjectTitleLength)
            throw new ArgumentException(
                $"A project title holds at most {MaxProjectTitleLength} characters; '{title.Length}' were given.",
                nameof(projectTitle));
        return title;
    }

    /// <summary>The layer name a template gives one of its own placeholders.</summary>
    private static string OwnedName(ProjectTemplateSpec spec, string name) => OwnedPrefix(spec) + name;

    /// <summary>The prefix every layer a template creates shares, which is how a later application finds them.</summary>
    private static string OwnedPrefix(ProjectTemplateSpec spec) => spec.FamilyName + " · ";

    /// <summary>The title's point size: about 1/24 of the canvas width, kept legible on every aspect.</summary>
    private static double TitleFontSize(ProjectTemplateSpec spec) => Math.Clamp(Math.Round(spec.Width / 24.0), 24, 200);

    /// <summary>The reference label's point size, smaller than the title so it reads as an aid.</summary>
    private static double LabelFontSize(ProjectTemplateSpec spec) => Math.Clamp(Math.Round(spec.Width / 42.0), 14, 96);

    /// <summary>
    /// Stops the edit when the draft refused one of its steps. The throw unwinds
    /// <see cref="ApplyTemplateToDocument"/>'s try block before <c>Commit</c> runs, so nothing is
    /// published and the document is left exactly as it was.
    /// </summary>
    private static void Require(bool applied, string message)
    {
        if (!applied) throw new InvalidOperationException(message);
    }

    /// <summary>A full-canvas solid, premultiplied against full opacity.</summary>
    private static Surface Solid(int width, int height, byte red, byte green, byte blue)
    {
        var surface = new Surface(width, height);
        for (int row = 0; row < height; row++)
        {
            int start = row * surface.Stride;
            for (int column = 0; column < width; column++)
            {
                int index = start + column * 4;
                surface.Pixels[index] = red;
                surface.Pixels[index + 1] = green;
                surface.Pixels[index + 2] = blue;
                surface.Pixels[index + 3] = 255;
            }
        }
        return surface;
    }
}
