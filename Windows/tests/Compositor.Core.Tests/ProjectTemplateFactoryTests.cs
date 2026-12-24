using Xunit;

namespace Compositor.Core.Tests;

/// <summary>
/// The one-click project factory: the four platform templates advertise the canvases they promise, a
/// created project passes the same validator a saved package does, applying one to an open document
/// sets the canvas, rate, length, placeholders, guides and segment clips while publishing exactly one
/// Undo step, a second application replaces its own stack instead of stacking another, and every
/// unknown or impossible request is refused with the document and its history untouched.
/// </summary>
public sealed class ProjectTemplateFactoryTests
{
    /// <summary>The four ids with the canvas, rate and length each has to carry.</summary>
    public static TheoryData<string, int, int, int, int> Templates => new()
    {
        { ProjectTemplateFactory.YouTubeId, 1920, 1080, 60, 600 },
        { ProjectTemplateFactory.TikTokId, 1080, 1920, 60, 900 },
        { ProjectTemplateFactory.BilibiliAmvId, 1920, 1080, 60, 1800 },
        { ProjectTemplateFactory.SquarePromoId, 1080, 1080, 30, 450 },
    };

    // ---- the catalog ----

    [Fact]
    public void CatalogAdvertisesTheFourPlatformTemplatesInOrder()
    {
        var templates = ProjectTemplateFactory.GetAvailableTemplates();

        Assert.Equal(4, templates.Count);
        Assert.Equal(
            new[]
            {
                ProjectTemplateFactory.YouTubeId,
                ProjectTemplateFactory.TikTokId,
                ProjectTemplateFactory.BilibiliAmvId,
                ProjectTemplateFactory.SquarePromoId,
            },
            templates.Select(template => template.Id));
        foreach (var template in templates)
        {
            Assert.False(string.IsNullOrWhiteSpace(template.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(template.Description));
            Assert.False(string.IsNullOrWhiteSpace(template.FamilyName));
            Assert.NotEqual(template.DisplayName, template.FamilyName);
            Assert.InRange(template.FramesPerSecond, 1, 120);
            Assert.InRange(template.DurationFrames, 1, ProjectTimeline.MaxFrames);
            Assert.InRange(template.Width, 1, Limits.MaxSide);
            Assert.InRange(template.Height, 1, Limits.MaxSide);
            Assert.Equal(template.DurationFrames / (double)template.FramesPerSecond, template.DurationSeconds, 9);
            Assert.True(template.SafeArea.IsValid);
            Assert.NotEmpty(template.Segments);
        }
    }

    [Theory]
    [MemberData(nameof(Templates))]
    public void EachTemplateAdvertisesItsPlatformSpec(string id, int width, int height, int fps, int durationFrames)
    {
        var template = ProjectTemplateFactory.RequireTemplate(id);

        Assert.Equal(id, template.Id);
        Assert.Equal(width, template.Width);
        Assert.Equal(height, template.Height);
        Assert.Equal(fps, template.FramesPerSecond);
        Assert.Equal(durationFrames, template.DurationFrames);
        // Ten, fifteen and thirty seconds: the lengths the platforms expect a first cut to run.
        Assert.Equal(durationFrames / (double)fps, template.DurationSeconds, 9);
        Assert.NotNull(ProjectTemplateFactory.FindTemplate(id));
        Assert.Same(template, ProjectTemplateFactory.FindTemplate($"  {id.ToUpperInvariant()}  "));
        Assert.Equal(id == ProjectTemplateFactory.TikTokId ? "9:16" : id == ProjectTemplateFactory.SquarePromoId ? "1:1" : "16:9",
            template.AspectLabel);
    }

    [Theory]
    [MemberData(nameof(Templates))]
    public void SegmentsCoverTheWholeTimelineInOrder(string id, int width, int height, int fps, int durationFrames)
    {
        var template = ProjectTemplateFactory.RequireTemplate(id);
        Assert.Equal((width, height, fps), (template.Width, template.Height, template.FramesPerSecond));

        Assert.All(template.Segments, segment => Assert.False(string.IsNullOrWhiteSpace(segment.Name)));
        double previousEnd = 0;
        foreach (var segment in template.Segments)
        {
            Assert.True(segment.Start >= previousEnd - 1e-9, $"{segment.Name} overlaps the segment before it.");
            Assert.True(segment.End > segment.Start);
            Assert.True(segment.End <= 1);
            // A clip has to start inside the timeline and end after it starts but not past it.
            int inFrame = segment.InFrame(durationFrames);
            int outFrame = segment.OutFrame(durationFrames);
            Assert.InRange(inFrame, 0, durationFrames - 1);
            Assert.InRange(outFrame, inFrame + 1, durationFrames);
            previousEnd = segment.End;
        }
        Assert.Equal(1.0, previousEnd, 9);
    }

    // ---- creation ----

    [Theory]
    [MemberData(nameof(Templates))]
    public void CreatingAProjectSetsTheCanvasTimelineAndPlaceholderStack(string id, int width, int height, int fps, int durationFrames)
    {
        var snapshot = ProjectTemplateFactory.CreateProjectFromTemplate(id);
        var template = ProjectTemplateFactory.RequireTemplate(id);

        ProjectValidator.Validate(snapshot.Manifest);
        Assert.Equal(width, snapshot.Manifest.Width);
        Assert.Equal(height, snapshot.Manifest.Height);
        var timeline = Assert.IsType<ProjectTimeline>(snapshot.Manifest.Timeline);
        Assert.Equal(fps, timeline.FramesPerSecond);
        Assert.Equal(durationFrames, timeline.DurationFrames);
        Assert.True(timeline.Loop);

        // Everything in a fresh project is a placeholder the factory put there, and nothing else.
        Assert.All(snapshot.Manifest.Layers, layer =>
            Assert.True(ProjectTemplateFactory.IsOwnedName(layer.Name), $"'{layer.Name}' is not a template placeholder."));

        // The background is the bottom layer and is the size of the canvas, so the canvas reads as the frame.
        var background = snapshot.Manifest.Layers[0];
        Assert.Equal(Owned(template, "Background"), background.Name);
        Assert.True(snapshot.Images.TryGetValue(background.Id, out var image));
        Assert.Equal(width, image!.Width);
        Assert.Equal(height, image.Height);
        Assert.Empty(snapshot.Masks);

        // The title placeholder is editable text that names the template until a title is given.
        var title = Assert.Single(snapshot.Manifest.Layers, layer => layer.Text is not null && layer.Name == Owned(template, "Title"));
        Assert.Equal(template.DisplayName, title.Text!.Content);
        Assert.True(title.Transform.Size.Width > 0 && title.Transform.Size.Height > 0);
        Assert.InRange(title.Transform.Center.X, width / 2.0 - 1, width / 2.0 + 1);

        // The reference stack is a folder holding the label that names the platform's margins.
        var safeArea = Assert.Single(snapshot.Manifest.Layers,
            layer => layer.IsGroupOrFalse && layer.Name == Owned(template, "Safe Area Reference"));
        var label = Assert.Single(snapshot.Manifest.Layers, layer => layer.ParentId == safeArea.Id);
        Assert.Equal(template.SafeArea.Caption, label.Text!.Content);
        Assert.Equal(4, snapshot.Manifest.Guides?.Count ?? 0);

        // Each segment is a blank marker inside its own folder, clipped to its resolved window.
        var segmentFolder = Assert.Single(snapshot.Manifest.Layers,
            layer => layer.IsGroupOrFalse && layer.Name == Owned(template, "Timeline Segments"));
        var markers = snapshot.Manifest.Layers.Where(layer => layer.ParentId == segmentFolder.Id).ToList();
        Assert.Equal(template.Segments.Count, markers.Count);
        Assert.All(markers, marker => Assert.Null(marker.ImageFile));
        for (int index = 0; index < template.Segments.Count; index++)
        {
            var segment = template.Segments[index];
            var marker = markers[index];
            Assert.Equal(Owned(template, $"Segment {index + 1} · {segment.Name}"), marker.Name);
            var track = Assert.Single(timeline.Tracks, candidate => candidate.LayerId == marker.Id);
            Assert.Equal(segment.InFrame(durationFrames), track.InFrame);
            Assert.Equal(segment.OutFrame(durationFrames), track.OutFrame);
        }

        // The background covers the whole timeline and the title covers the hook.
        Assert.Contains(timeline.Tracks, track => track.LayerId == background.Id && track.InFrame == 0 && track.OutFrame == durationFrames);
        Assert.Contains(timeline.Tracks, track => track.LayerId == title.Id
            && track.InFrame == template.Segments[0].InFrame(durationFrames)
            && track.OutFrame == template.Segments[0].OutFrame(durationFrames));

        // Only the layers that carry pixels appear in the image dictionary.
        Assert.Equal(snapshot.Manifest.Layers.Count(layer => layer.ImageFile is not null), snapshot.Images.Count);
    }

    [Fact]
    public void TitlePlaceholderUsesTheGivenTitleAndFallsBackToTheTemplateName()
    {
        var template = ProjectTemplateFactory.RequireTemplate(ProjectTemplateFactory.TikTokId);

        var titled = ProjectTemplateFactory.CreateProjectFromTemplate(template.Id, "  Launch Reel  ");
        var title = Assert.Single(titled.Manifest.Layers, layer => layer.Name == Owned(template, "Title"));
        Assert.Equal("Launch Reel", title.Text!.Content);

        var untitled = ProjectTemplateFactory.CreateProjectFromTemplate(template.Id);
        Assert.Equal(template.DisplayName, Assert.Single(untitled.Manifest.Layers, layer => layer.Name == Owned(template, "Title")).Text!.Content);

        var blank = ProjectTemplateFactory.CreateProjectFromTemplate(template.Id, "   ");
        Assert.Equal(template.DisplayName, Assert.Single(blank.Manifest.Layers, layer => layer.Name == Owned(template, "Title")).Text!.Content);
    }

    [Fact]
    public void VerticalTemplatePutsItsGuidesOnTheAsymmetricSafeArea()
    {
        var snapshot = ProjectTemplateFactory.CreateProjectFromTemplate(ProjectTemplateFactory.TikTokId);
        var guides = snapshot.Manifest.Guides!;

        // 1080×1920 with 5% left, 10% top, 15% right and 25% bottom: the app's own chrome.
        Assert.Contains(guides, guide => guide.Axis == GuideAxis.Vertical && Math.Abs(guide.Position - 54) < 0.01);
        Assert.Contains(guides, guide => guide.Axis == GuideAxis.Vertical && Math.Abs(guide.Position - 918) < 0.01);
        Assert.Contains(guides, guide => guide.Axis == GuideAxis.Horizontal && Math.Abs(guide.Position - 192) < 0.01);
        Assert.Contains(guides, guide => guide.Axis == GuideAxis.Horizontal && Math.Abs(guide.Position - 1440) < 0.01);

        var label = Assert.Single(snapshot.Manifest.Layers, layer => layer.Name.EndsWith("· Safe Area", StringComparison.Ordinal));
        Assert.Contains("B 25%", label.Text!.Content);
    }

    [Fact]
    public async Task CreatedProjectSavesAndReloadsThroughTheStore()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "template-projects", Guid.NewGuid().ToString("N"));
        try
        {
            var snapshot = ProjectTemplateFactory.CreateProjectFromTemplate(ProjectTemplateFactory.BilibiliAmvId, "Chorus Cut");

            await ProjectStore.SaveAsync(snapshot, root);

            var reloaded = await ProjectStore.LoadAsync(root);
            ProjectValidator.Validate(reloaded.Manifest);
            Assert.Equal(snapshot.Manifest.Width, reloaded.Manifest.Width);
            Assert.Equal(snapshot.Manifest.Height, reloaded.Manifest.Height);
            Assert.Equal(snapshot.Manifest.Timeline!.FramesPerSecond, reloaded.Manifest.Timeline!.FramesPerSecond);
            Assert.Equal(snapshot.Manifest.Timeline.DurationFrames, reloaded.Manifest.Timeline.DurationFrames);
            Assert.Equal(snapshot.Manifest.Layers.Count, reloaded.Manifest.Layers.Count);
            Assert.Equal(snapshot.Images.Count, reloaded.Images.Count);
            Assert.Equal(snapshot.Manifest.Guides!.Count, reloaded.Manifest.Guides!.Count);
            // The placeholders survive the round trip as editable text, not as baked pixels.
            Assert.Equal("Chorus Cut", Assert.Single(reloaded.Manifest.Layers,
                layer => layer.Name.EndsWith("· Title", StringComparison.Ordinal)).Text!.Content);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    // ---- application to an open document ----

    [Theory]
    [MemberData(nameof(Templates))]
    public void ApplyingToAnOpenDocumentConfiguresItAndKeepsItsArtwork(string id, int width, int height, int fps, int durationFrames)
    {
        var document = EditorDocument.Create(640, 480);
        var subject = document.AddBlankLayer()!;
        document.RenameLayer(subject.Id, "Subject");

        var result = ProjectTemplateFactory.ApplyTemplateToDocument(document, id, "My Edit");

        Assert.NotNull(result);
        ProjectValidator.Validate(document.Snapshot.Manifest);
        Assert.Equal(width, document.Snapshot.Manifest.Width);
        Assert.Equal(height, document.Snapshot.Manifest.Height);
        Assert.Equal(fps, document.Snapshot.Manifest.Timeline!.FramesPerSecond);
        Assert.Equal(durationFrames, document.Snapshot.Manifest.Timeline!.DurationFrames);
        // The document's own layer survives; the placeholders land around it.
        Assert.Contains(document.Snapshot.Manifest.Layers, layer => layer.Name == "Subject");
        Assert.Equal(Owned(result!.Template, "Background"), document.Snapshot.Manifest.Layers[0].Name);
        Assert.Equal(4, result.GuideCount);
        Assert.Equal(result.Template.Segments.Count, result.Segments.Count);
        Assert.Contains(document.Snapshot.Manifest.Layers, layer => layer.Id == result.BackgroundLayerId);
        Assert.Contains(document.Snapshot.Manifest.Layers, layer => layer.Id == result.TitleLayerId);
        Assert.Contains(document.Snapshot.Manifest.Layers, layer => layer.Id == result.SafeAreaFolderId);
        Assert.Contains(document.Snapshot.Manifest.Layers, layer => layer.Id == result.SegmentFolderId);
        foreach (var placement in result.Segments)
        {
            Assert.Contains(document.Snapshot.Manifest.Layers, layer => layer.Id == placement.LayerId);
            var track = Assert.Single(document.Snapshot.Manifest.Timeline!.Tracks, candidate => candidate.LayerId == placement.LayerId);
            Assert.Equal(placement.InFrame, track.InFrame);
            Assert.Equal(placement.OutFrame, track.OutFrame);
            Assert.Contains(placement.Name, SegmentNames(result.Template));
        }
    }

    [Fact]
    public void ApplyingATemplateIsExactlyOneUndo()
    {
        var document = EditorDocument.Create(320, 240);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);
        Assert.False(document.CanUndo);

        Assert.NotNull(ProjectTemplateFactory.ApplyTemplateToDocument(document, ProjectTemplateFactory.YouTubeId, "One Take"));

        Assert.True(document.CanUndo);
        Assert.True(document.Undo());
        Assert.False(document.CanUndo);
        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    [Fact]
    public void ApplyingTheSameTemplateAgainReplacesItsOwnStack()
    {
        var document = EditorDocument.Create(320, 240);
        var first = ProjectTemplateFactory.ApplyTemplateToDocument(document, ProjectTemplateFactory.YouTubeId, "One");
        Assert.NotNull(first);
        int layers = document.LayerCount;
        string afterFirst = ManifestJson.Serialize(document.Snapshot.Manifest);

        var second = ProjectTemplateFactory.ApplyTemplateToDocument(document, ProjectTemplateFactory.YouTubeId, "Two");

        Assert.NotNull(second);
        Assert.Equal(layers, document.LayerCount);
        Assert.NotEqual(first!.BackgroundLayerId, second!.BackgroundLayerId);
        Assert.Equal("Two", Assert.Single(document.Snapshot.Manifest.Layers, layer => layer.Id == second.TitleLayerId).Text!.Content);
        ProjectValidator.Validate(document.Snapshot.Manifest);

        Assert.True(document.Undo());
        Assert.Equal(afterFirst, ManifestJson.Serialize(document.Snapshot.Manifest));
    }

    [Fact]
    public void SwitchingTemplatesSwapsTheCanvasAndTheStack()
    {
        var document = EditorDocument.Create(320, 240);
        var vertical = ProjectTemplateFactory.RequireTemplate(ProjectTemplateFactory.TikTokId);
        var widescreen = ProjectTemplateFactory.RequireTemplate(ProjectTemplateFactory.YouTubeId);

        Assert.NotNull(ProjectTemplateFactory.ApplyTemplateToDocument(document, vertical.Id));
        int layers = document.LayerCount;
        Assert.Contains(document.Snapshot.Manifest.Layers, layer => layer.Name.StartsWith(vertical.FamilyName + " · ", StringComparison.Ordinal));

        Assert.NotNull(ProjectTemplateFactory.ApplyTemplateToDocument(document, widescreen.Id));

        // Both templates cut three segments, so a swap keeps the layer count while changing the canvas.
        Assert.Equal(layers, document.LayerCount);
        Assert.Equal(1920, document.Snapshot.Manifest.Width);
        Assert.Equal(1080, document.Snapshot.Manifest.Height);
        Assert.DoesNotContain(document.Snapshot.Manifest.Layers,
            layer => layer.Name.StartsWith(vertical.FamilyName + " · ", StringComparison.Ordinal));
        ProjectValidator.Validate(document.Snapshot.Manifest);
    }

    // ---- refusals ----

    [Fact]
    public void UnknownTemplateIsRefusedBeforeTheDocumentIsTouched()
    {
        var document = EditorDocument.Create(320, 240);
        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        Assert.Throws<ArgumentException>(() => ProjectTemplateFactory.ApplyTemplateToDocument(document, "banana-1x1"));
        Assert.Throws<ArgumentException>(() => ProjectTemplateFactory.ApplyTemplateToDocument(document, "  "));
        Assert.Throws<ArgumentException>(() => ProjectTemplateFactory.CreateProjectFromTemplate("youtube-16x9-30fps"));
        Assert.Throws<ArgumentException>(() => ProjectTemplateFactory.CreateProjectFromTemplate(null!));

        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        Assert.False(document.CanUndo);
        Assert.Null(ProjectTemplateFactory.FindTemplate("banana-1x1"));
        Assert.Null(ProjectTemplateFactory.FindTemplate(null));
        Assert.False(ProjectTemplateFactory.IsOwnedName("Background"));
        Assert.False(ProjectTemplateFactory.IsOwnedName(null));
    }

    [Fact]
    public void ATitleLongerThanTheLimitIsRefused()
    {
        string tooLong = new('a', ProjectTemplateFactory.MaxProjectTitleLength + 1);

        Assert.Throws<ArgumentException>(() => ProjectTemplateFactory.CreateProjectFromTemplate(ProjectTemplateFactory.YouTubeId, tooLong));
        var accepted = ProjectTemplateFactory.CreateProjectFromTemplate(ProjectTemplateFactory.YouTubeId,
            new string('a', ProjectTemplateFactory.MaxProjectTitleLength));
        Assert.Equal(ProjectTemplateFactory.MaxProjectTitleLength,
            Assert.Single(accepted.Manifest.Layers, layer => layer.Name.EndsWith("· Title", StringComparison.Ordinal)).Text!.Content.Length);
    }

    [Fact]
    public void ApplyingAShorterTemplateThanTheAnimationLeavesTheDocumentUntouched()
    {
        var document = EditorDocument.Create(1920, 1080);
        var layer = document.AddBlankLayer()!;
        Assert.True(document.SetAnimationSettings(1800, 60, loop: true));
        Assert.True(document.SetAnimationKeys(layer.Id, 1700, new Dictionary<AnimationProperty, double>
        {
            [AnimationProperty.Opacity] = 1,
        }));

        string before = ManifestJson.Serialize(document.Snapshot.Manifest);

        // YouTube is 600 frames: frame 1700 cannot be folded onto that grid without losing the move.
        Assert.Null(ProjectTemplateFactory.ApplyTemplateToDocument(document, ProjectTemplateFactory.YouTubeId));

        Assert.Equal(before, ManifestJson.Serialize(document.Snapshot.Manifest));
        ProjectValidator.Validate(document.Snapshot.Manifest);
        // The refusal published no history step: one Undo still takes back the key, not the template.
        Assert.True(document.Undo());
        Assert.DoesNotContain(document.Snapshot.Manifest.Timeline!.Tracks,
            track => track.LayerId == layer.Id && track.Opacity.Count > 0);
    }

    // ---- helpers ----

    private static string Owned(ProjectTemplateSpec template, string name) => template.FamilyName + " · " + name;

    private static IEnumerable<string> SegmentNames(ProjectTemplateSpec template) =>
        template.Segments.Select(segment => segment.Name);
}
