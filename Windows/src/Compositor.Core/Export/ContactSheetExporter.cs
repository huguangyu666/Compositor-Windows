using System.Diagnostics;
using System.Globalization;

namespace Compositor.Core;

/// <summary>How a contact sheet chooses the frames it lays out.</summary>
public enum ContactSheetSampleMode
{
    /// <summary>Evenly spaced through the timeline, first and last frame included.</summary>
    Even = 0,

    /// <summary>The first frame of every layer clip, in playback order: one cell per shot.</summary>
    CutFrames = 1,
}

/// <summary>
/// Options for <see cref="ContactSheetExporter"/>. The defaults are the review sheet the tool was
/// built around: four columns by three rows of 320 × 180 cells, every cell stamped with the frame
/// number and its time.
/// </summary>
public sealed record ContactSheetOptions
{
    /// <summary>Cells across the sheet, 1 through <see cref="ContactSheetExporter.MaxCellsPerAxis"/>.</summary>
    public int Columns { get; init; } = 4;

    /// <summary>Cells down the sheet, 1 through <see cref="ContactSheetExporter.MaxCellsPerAxis"/>.</summary>
    public int Rows { get; init; } = 3;

    /// <summary>Cell width in pixels; the sheet's width is <see cref="Columns"/> times this.</summary>
    public int CellWidth { get; init; } = 320;

    /// <summary>Cell height in pixels; the sheet's height is <see cref="Rows"/> times this.</summary>
    public int CellHeight { get; init; } = 180;

    /// <summary>
    /// Frames sampled onto the sheet. <c>null</c> means every cell is used — the option's default
    /// is <see cref="Columns"/> times <see cref="Rows"/>, kept live so overriding the grid also
    /// moves the sample count unless it is set explicitly.
    /// </summary>
    public int? SampleCount { get; init; }

    /// <summary>
    /// Stamp each cell's top-left corner with the frame number and its time, drawn with the
    /// exporter's built-in 3 × 5 pixel font so no font file is ever loaded.
    /// </summary>
    public bool StampFrameBadge { get; init; } = true;

    /// <summary>Whether the grid shows evenly spaced frames or one frame per shot cut.</summary>
    public ContactSheetSampleMode SampleMode { get; init; } = ContactSheetSampleMode.Even;

    /// <summary>Frames the sheet samples: <see cref="SampleCount"/>, or every cell when it is null.</summary>
    public int EffectiveSampleCount => SampleCount ?? Columns * Rows;

    /// <summary>Sheet width in pixels.</summary>
    public int SheetWidth => Columns * CellWidth;

    /// <summary>Sheet height in pixels.</summary>
    public int SheetHeight => Rows * CellHeight;
}

/// <summary>One progress report from <see cref="ContactSheetExporter.ExportPngSequenceAsync"/>.</summary>
public sealed record ContactSheetProgress
{
    /// <summary>Frames finished so far.</summary>
    public required int FramesCompleted { get; init; }

    /// <summary>Frames this export will write.</summary>
    public required int TotalFrames { get; init; }

    /// <summary>Stage the export is in; <see cref="ContactSheetExporter.StageSequence"/> while frames are written.</summary>
    public required string Stage { get; init; }

    /// <summary>Time spent in the export when this report was raised.</summary>
    public required TimeSpan Elapsed { get; init; }

    /// <summary>Completion fraction from 0 to 1.</summary>
    public double Fraction => TotalFrames <= 0 ? 0 : Math.Min(1, FramesCompleted / (double)TotalFrames);
}

/// <summary>
/// Builds storyboard acceptance contact sheets and PNG frame sequences for a project's timeline
/// without an external encoder. Frames are composited by <see cref="CanvasCompositor"/>, so what a
/// reviewer sees is the document's real rendering rather than a thumbnail of its layers: every
/// sampled frame is evaluated through the animation timeline, fitted into its cell without
/// distorting the aspect ratio, matted onto black and stamped with a built-in pixel-font badge
/// carrying the frame number and its timestamp. PNG files are written through
/// <see cref="WicImaging"/>, so nothing here probes for ffmpeg; a sequence it writes is what any
/// encoder would ingest as <c>frame_%06d.png</c>.
/// </summary>
public static class ContactSheetExporter
{
    /// <summary>Progress stage reported while a frame sequence is written.</summary>
    public const string StageSequence = "sequence";

    /// <summary>Progress stage reported once the frame sequence is complete.</summary>
    public const string StageCompleted = "completed";

    /// <summary>
    /// Prefix of every sequence file: <c>frame_000123.png</c> holds timeline frame 123, so a file
    /// name and a badge on the sheet name the same frame.
    /// </summary>
    public const string FilePrefix = "frame_";

    /// <summary>Cells a sheet may have per axis.</summary>
    public const int MaxCellsPerAxis = 32;

    /// <summary>Smallest cell side a sheet may ask for, in pixels.</summary>
    public const int MinCellSide = 8;

    /// <summary>Glyph width of the built-in badge font, in font pixels.</summary>
    private const int GlyphWidth = 3;

    /// <summary>Glyph height of the built-in badge font, in font pixels.</summary>
    private const int GlyphHeight = 5;

    /// <summary>Widest line the badge draws: <c>mm:ss.mmm</c>.</summary>
    private const int MaxBadgeChars = 10;

    /// <summary>Largest integer magnification of the badge font; 3 keeps a 320 × 180 cell readable.</summary>
    private const int MaxBadgeScale = 3;

    /// <summary>Alpha of the dark plate behind the badge, out of 255.</summary>
    private const byte BadgePlateAlpha = 168;

    /// <summary>
    /// A sampled frame is rendered at this multiple of its cell before the box filter averages it
    /// down, so a thumbnail keeps detail a single bilinear step would lose.
    /// </summary>
    private const double SheetOverscan = 3;

    /// <summary>Pixels one sampled frame may render at before the overscan is reduced.</summary>
    private const long MaxSheetFramePixels = 12_000_000;

    /// <summary>A frame rendered for a sequence may not exceed this many pixels at its native size.</summary>
    private const long MaxSequenceFramePixels = 64_000_000;

    private static readonly string[] BlankGlyph = ["000", "000", "000", "000", "000"];

    /// <summary>
    /// The badge's whole font: digits, the <c>f</c> that marks a frame number, the time
    /// separators and a space. Three by five pixels per glyph, drawn at an integer scale, so the
    /// stamp is identical on every machine and never depends on an installed font file.
    /// </summary>
    private static readonly IReadOnlyDictionary<char, string[]> PixelFont = new Dictionary<char, string[]>
    {
        ['0'] = ["111", "101", "101", "101", "111"],
        ['1'] = ["010", "110", "010", "010", "111"],
        ['2'] = ["111", "001", "111", "100", "111"],
        ['3'] = ["111", "001", "111", "001", "111"],
        ['4'] = ["101", "101", "111", "001", "001"],
        ['5'] = ["111", "100", "111", "001", "111"],
        ['6'] = ["111", "100", "111", "101", "111"],
        ['7'] = ["111", "001", "001", "001", "001"],
        ['8'] = ["111", "101", "111", "101", "111"],
        ['9'] = ["111", "101", "111", "001", "111"],
        ['f'] = ["111", "100", "110", "100", "100"],
        [':'] = ["000", "010", "000", "010", "000"],
        ['.'] = ["000", "000", "000", "000", "010"],
        [' '] = BlankGlyph,
    };

    /// <summary>
    /// Throws <see cref="ArgumentException"/> naming the first option that cannot be used, so a
    /// caller learns what to fix before any pixel is rendered or any file is created.
    /// </summary>
    public static void Validate(ContactSheetOptions? options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Columns is < 1 or > MaxCellsPerAxis)
            throw new ArgumentException($"Columns must be between 1 and {MaxCellsPerAxis}; {options.Columns} was requested.", nameof(options));
        if (options.Rows is < 1 or > MaxCellsPerAxis)
            throw new ArgumentException($"Rows must be between 1 and {MaxCellsPerAxis}; {options.Rows} was requested.", nameof(options));
        if (options.CellWidth is < MinCellSide or > Limits.MaxSide)
            throw new ArgumentException($"CellWidth must be between {MinCellSide} and {Limits.MaxSide}; {options.CellWidth} was requested.", nameof(options));
        if (options.CellHeight is < MinCellSide or > Limits.MaxSide)
            throw new ArgumentException($"CellHeight must be between {MinCellSide} and {Limits.MaxSide}; {options.CellHeight} was requested.", nameof(options));
        if (options.SheetWidth > Limits.MaxSide || options.SheetHeight > Limits.MaxSide)
            throw new ArgumentException($"A {options.SheetWidth} × {options.SheetHeight} sheet exceeds the {Limits.MaxSide}-pixel side limit; "
                + "use fewer or smaller cells.", nameof(options));
        if ((long)options.SheetWidth * options.SheetHeight > Limits.MaxSurfacePixels)
            throw new ArgumentException($"A {options.SheetWidth} × {options.SheetHeight} sheet exceeds the supported per-surface pixel budget.", nameof(options));
        int cells = options.Columns * options.Rows;
        int samples = options.EffectiveSampleCount;
        if (samples is < 1 || samples > cells)
            throw new ArgumentException($"SampleCount must be between 1 and the sheet's cell count ({cells}); {samples} was requested.", nameof(options));
        if (!Enum.IsDefined(options.SampleMode))
            throw new ArgumentException($"SampleMode must be even or cutFrames; {(int)options.SampleMode} was requested.", nameof(options));
    }

    /// <summary>
    /// The timeline frames a sheet will show, in cell order. <see cref="ContactSheetSampleMode.Even"/>
    /// spreads <see cref="ContactSheetOptions.EffectiveSampleCount"/> samples across the whole
    /// duration, first and last frame included; <see cref="ContactSheetSampleMode.CutFrames"/> uses
    /// the first frame of each layer clip, thinned to the same count when a project has more shots
    /// than cells. A project without animation tracks has no cuts, so a cut sheet falls back to the
    /// even grid rather than coming out blank.
    /// </summary>
    /// <exception cref="ArgumentException">The options cannot describe a sheet.</exception>
    /// <exception cref="InvalidOperationException">The project has no animated timeline.</exception>
    public static IReadOnlyList<int> SampleFrames(ProjectSnapshot snapshot, ContactSheetOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var settings = options ?? new ContactSheetOptions();
        Validate(settings);
        return FramesFor(RequireTimeline(snapshot), settings);
    }

    /// <summary>
    /// Renders the contact sheet. The surface is exactly <see cref="ContactSheetOptions.SheetWidth"/>
    /// by <see cref="ContactSheetOptions.SheetHeight"/> pixels and fully opaque: each sampled frame
    /// keeps its aspect ratio inside its cell, the free bands are black, and an unsampled cell stays
    /// black so a cut sheet shows its shot count at a glance.
    /// </summary>
    /// <exception cref="ArgumentException">The options cannot describe a sheet.</exception>
    /// <exception cref="InvalidOperationException">The project has no animated timeline.</exception>
    public static Surface RenderContactSheet(ProjectSnapshot snapshot, ContactSheetOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var settings = options ?? new ContactSheetOptions();
        Validate(settings);
        return RenderSheet(snapshot, settings, default);
    }

    /// <summary>
    /// Renders the contact sheet and writes it as one PNG. The file is encoded in memory and moved
    /// into place, so a failed encode never leaves a half-written sheet at <paramref name="outputPath"/>.
    /// Returns the absolute path that was written.
    /// </summary>
    /// <exception cref="ArgumentException">The options or the output path cannot be used.</exception>
    /// <exception cref="InvalidOperationException">The project has no animated timeline.</exception>
    /// <exception cref="OperationCanceledException">The caller canceled; nothing is written.</exception>
    public static async Task<string> ExportContactSheetPngAsync(
        ProjectSnapshot snapshot,
        string outputPath,
        ContactSheetOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var settings = options ?? new ContactSheetOptions();
        Validate(settings);
        string path = AbsolutePngPath(outputPath, nameof(outputPath));
        cancellationToken.ThrowIfCancellationRequested();
        var sheet = RenderSheet(snapshot, settings, cancellationToken);
        byte[] png = await WicImaging.EncodePngAsync(sheet, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        await WriteAtomicallyAsync(path, png, cancellationToken).ConfigureAwait(false);
        return path;
    }

    /// <summary>
    /// Writes one PNG per timeline frame in the half-open range
    /// <c>[startFrame, endFrame)</c> — the same in-inclusive, out-exclusive convention the timeline
    /// clips use — and returns the files in playback order. Frames are written at the document's own
    /// size unless <paramref name="maxSide"/> asks for a review proxy, in which case the long edge is
    /// fitted to it without changing the aspect ratio. Canceling stops the export and keeps the
    /// frames already written, because every one of them is a complete, decodable PNG.
    /// </summary>
    /// <exception cref="ArgumentException">The output directory cannot be used.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The frame range is empty or leaves the timeline.</exception>
    /// <exception cref="InvalidOperationException">The project has no animated timeline, or one frame is larger than a sequence may write.</exception>
    /// <exception cref="OperationCanceledException">The caller canceled the export.</exception>
    public static async Task<IReadOnlyList<string>> ExportPngSequenceAsync(
        ProjectSnapshot snapshot,
        string outputDir,
        int startFrame,
        int endFrame,
        int maxSide = 0,
        IProgress<ContactSheetProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var timeline = RequireTimeline(snapshot);
        string folder = AbsoluteDirectory(outputDir, nameof(outputDir));
        if (startFrame < 0)
            throw new ArgumentOutOfRangeException(nameof(startFrame), startFrame, "startFrame must be zero or later; the timeline starts at frame 0.");
        if (endFrame <= startFrame)
            throw new ArgumentOutOfRangeException(nameof(endFrame), endFrame,
                $"endFrame is exclusive and must be after startFrame ({startFrame}); {endFrame} was requested.");
        if (endFrame > timeline.DurationFrames)
            throw new ArgumentOutOfRangeException(nameof(endFrame), endFrame,
                $"The timeline is {timeline.DurationFrames} frames long, so endFrame cannot exceed it.");
        if (maxSide is > 0 and < MinCellSide || maxSide > Limits.MaxSide)
            throw new ArgumentOutOfRangeException(nameof(maxSide), maxSide,
                $"maxSide must be 0 (the document's own size) or between {MinCellSide} and {Limits.MaxSide} pixels.");

        int width = snapshot.Manifest.Width, height = snapshot.Manifest.Height;
        RequireCanvas(width, height);
        double scale = SequenceScale(width, height, maxSide);
        if ((double)width * height * scale * scale > MaxSequenceFramePixels)
            throw new InvalidOperationException($"A {width} × {height} frame is larger than the {MaxSequenceFramePixels}-pixel budget for a sequence; "
                + "pass maxSide to write a smaller review proxy.");
        Directory.CreateDirectory(folder);

        int total = endFrame - startFrame;
        var paths = new List<string>(total);
        var stopwatch = Stopwatch.StartNew();
        for (int frame = startFrame; frame < endFrame; frame++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var surface = RenderFrame(snapshot, frame, scale);
            byte[] png = await WicImaging.EncodePngAsync(surface, cancellationToken).ConfigureAwait(false);
            string path = Path.Combine(folder, SequenceFileName(frame));
            await WriteAtomicallyAsync(path, png, cancellationToken).ConfigureAwait(false);
            paths.Add(path);
            progress?.Report(new ContactSheetProgress
            {
                FramesCompleted = paths.Count, TotalFrames = total, Stage = StageSequence, Elapsed = stopwatch.Elapsed,
            });
        }
        stopwatch.Stop();
        progress?.Report(new ContactSheetProgress
        {
            FramesCompleted = total, TotalFrames = total, Stage = StageCompleted, Elapsed = stopwatch.Elapsed,
        });
        return paths;
    }

    /// <summary>
    /// File name of one sequence frame: <c>frame_000123.png</c>. Zero padded to six digits, which is
    /// how <c>frame_%06d.png</c> reads a sequence back.
    /// </summary>
    public static string SequenceFileName(int frame) =>
        FilePrefix + frame.ToString("D6", CultureInfo.InvariantCulture) + ".png";

    /// <summary>Absolute path <see cref="ExportPngSequenceAsync"/> writes for one frame.</summary>
    public static string SequencePath(string outputDir, int frame) =>
        Path.Combine(AbsoluteDirectory(outputDir, nameof(outputDir)), SequenceFileName(frame));

    /// <summary>
    /// The frames a sheet shows. A cut sheet whose project has no clips falls back to the even grid,
    /// and a cut sheet with more shots than cells thins the shot list to the cell count instead of
    /// cropping it, so the last shot is always on the sheet.
    /// </summary>
    private static IReadOnlyList<int> FramesFor(ProjectTimeline timeline, ContactSheetOptions options)
    {
        int count = options.EffectiveSampleCount;
        int last = timeline.DurationFrames - 1;
        if (options.SampleMode == ContactSheetSampleMode.CutFrames)
        {
            var cuts = new SortedSet<int>();
            foreach (var track in timeline.Tracks)
                if (track.InFrame >= 0 && track.InFrame <= last) cuts.Add(track.InFrame);
            if (cuts.Count > 0) return Thin(cuts.ToArray(), count);
        }
        if (count == 1) return [0];
        var frames = new int[count];
        for (int index = 0; index < count; index++)
            frames[index] = (int)Math.Round(index * (double)last / (count - 1), MidpointRounding.AwayFromZero);
        return frames;
    }

    /// <summary>
    /// Fits a shot list into the cells available. Shots that fit are kept whole; a longer list is
    /// thinned evenly, which keeps the first and the last shot on the sheet instead of cropping the
    /// tail the editor most wants to check.
    /// </summary>
    private static int[] Thin(int[] frames, int count)
    {
        if (frames.Length <= count) return frames;
        if (count == 1) return [frames[0]];
        var thinned = new int[count];
        for (int index = 0; index < count; index++)
            thinned[index] = frames[(int)Math.Round(index * (double)(frames.Length - 1) / (count - 1), MidpointRounding.AwayFromZero)];
        return thinned;
    }

    private static Surface RenderSheet(ProjectSnapshot snapshot, ContactSheetOptions options, CancellationToken cancellationToken)
    {
        var timeline = RequireTimeline(snapshot);
        int width = snapshot.Manifest.Width, height = snapshot.Manifest.Height;
        RequireCanvas(width, height);
        var frames = FramesFor(timeline, options);
        var sheet = new Surface(options.SheetWidth, options.SheetHeight);
        MakeOpaque(sheet);
        double scale = SheetScale(width, height, options.CellWidth, options.CellHeight);
        for (int index = 0; index < frames.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cell = CellBox(index, options);
            var frame = RenderFrame(snapshot, frames[index], scale);
            var content = FitInside(frame.Width, frame.Height, cell.Width, cell.Height);
            MatteInto(frame, sheet, new Box(cell.X + content.X, cell.Y + content.Y, content.Width, content.Height));
            if (options.StampFrameBadge) StampBadge(sheet, cell, frames[index], timeline.FramesPerSecond);
        }
        return sheet;
    }

    /// <summary>Where one cell sits on the sheet: cells are laid edge to edge, row by row.</summary>
    private static Box CellBox(int index, ContactSheetOptions options) =>
        new(index % options.Columns * options.CellWidth, index / options.Columns * options.CellHeight,
            options.CellWidth, options.CellHeight);

    /// <summary>
    /// The composited frame at a scale that leaves the engine enough detail for the box filter
    /// (it renders <see cref="SheetOverscan"/> times the fitted size) without ever rendering the
    /// document larger than it really is, so a contact sheet of a 6K timeline costs what a preview
    /// costs rather than what twelve full renders cost.
    /// </summary>
    private static double SheetScale(int width, int height, int cellWidth, int cellHeight)
    {
        double fit = Math.Min(cellWidth / (double)width, cellHeight / (double)height);
        double scale = Math.Clamp(Math.Min(1, fit * SheetOverscan), 1e-4, 1);
        double pixels = (double)width * height * scale * scale;
        if (pixels > MaxSheetFramePixels) scale *= Math.Sqrt(MaxSheetFramePixels / pixels);
        return Math.Clamp(scale, 1e-4, 1);
    }

    /// <summary>A sequence frame's scale: the document size, or its long edge fitted to <paramref name="maxSide"/>.</summary>
    private static double SequenceScale(int width, int height, int maxSide)
    {
        int longest = Math.Max(width, height);
        return maxSide <= 0 || longest <= maxSide ? 1 : maxSide / (double)longest;
    }

    /// <summary>
    /// The content rectangle a frame occupies inside its cell: the largest rectangle with the
    /// frame's own aspect ratio, centered so the matte bands left over are equal.
    /// </summary>
    private static Box FitInside(int frameWidth, int frameHeight, int cellWidth, int cellHeight)
    {
        double fit = Math.Min(cellWidth / (double)frameWidth, cellHeight / (double)frameHeight);
        int width = Math.Clamp((int)Math.Round(frameWidth * fit, MidpointRounding.AwayFromZero), 1, cellWidth);
        int height = Math.Clamp((int)Math.Round(frameHeight * fit, MidpointRounding.AwayFromZero), 1, cellHeight);
        return new Box((cellWidth - width) / 2, (cellHeight - height) / 2, width, height);
    }

    /// <summary>The composited document at one timeline frame, at <paramref name="scale"/>.</summary>
    private static Surface RenderFrame(ProjectSnapshot snapshot, int frame, double scale)
    {
        // A sheet composites each frame once, so the per-layer placement caches would only cost
        // memory; the shared layer buffer renders the same picture.
        var compositor = new CanvasCompositor(AnimationEvaluator.EvaluateAt(snapshot, frame), scale, cacheLayers: false);
        return compositor.Render();
    }

    private static ProjectTimeline RequireTimeline(ProjectSnapshot snapshot)
    {
        var timeline = snapshot.Manifest.Timeline
            ?? throw new InvalidOperationException("This project has no timeline. Set animation duration and frame rate before exporting a contact sheet or a frame sequence.");
        if (timeline.DurationFrames < 1 || timeline.FramesPerSecond < 1)
            throw new InvalidOperationException($"The timeline is {timeline.DurationFrames} frames at {timeline.FramesPerSecond} fps; "
                + "a sheet needs at least one frame at one frame per second.");
        return timeline;
    }

    private static void RequireCanvas(int width, int height)
    {
        if (width < 1 || height < 1)
            throw new InvalidOperationException($"The canvas is {width}x{height}; a frame needs at least one pixel per side.");
    }

    /// <summary>Black matte: the sheet is a review picture, so every pixel it holds is opaque.</summary>
    private static void MakeOpaque(Surface sheet)
    {
        for (int index = 3; index < sheet.Pixels.Length; index += 4) sheet.Pixels[index] = 255;
    }

    /// <summary>
    /// Resamples a premultiplied frame into a destination rectangle and composites it over the
    /// sheet's opaque black: a reduction averages every source pixel the target pixel covers (the
    /// engine already rendered the frame at a multiple of the target, so the average is exact for
    /// the area it covers), and a magnification interpolates bilinearly instead, which is what a
    /// canvas smaller than its cell deserves.
    /// </summary>
    private static void MatteInto(Surface source, Surface sheet, Box target)
    {
        if (target.Width <= 0 || target.Height <= 0) return;
        if (target.Width >= source.Width && target.Height >= source.Height) MatteMagnified(source, sheet, target);
        else MatteReduced(source, sheet, target);
    }

    private static void MatteReduced(Surface source, Surface sheet, Box target)
    {
        for (int y = 0; y < target.Height; y++)
        {
            int sourceY0 = (int)((long)y * source.Height / target.Height);
            int sourceY1 = Math.Max(sourceY0 + 1, (int)((long)(y + 1) * source.Height / target.Height));
            int row = (target.Y + y) * sheet.Stride + target.X * 4;
            for (int x = 0; x < target.Width; x++)
            {
                int sourceX0 = (int)((long)x * source.Width / target.Width);
                int sourceX1 = Math.Max(sourceX0 + 1, (int)((long)(x + 1) * source.Width / target.Width));
                long red = 0, green = 0, blue = 0;
                int count = 0;
                for (int sourceY = sourceY0; sourceY < sourceY1; sourceY++)
                {
                    int sourceRow = sourceY * source.Stride;
                    for (int sourceX = sourceX0; sourceX < sourceX1; sourceX++)
                    {
                        int at = sourceRow + sourceX * 4;
                        // The document is composited over black, so premultiplied channels are
                        // already the color the reviewer sees.
                        red += source.Pixels[at];
                        green += source.Pixels[at + 1];
                        blue += source.Pixels[at + 2];
                        count++;
                    }
                }
                int destination = row + x * 4;
                sheet.Pixels[destination] = (byte)(red / count);
                sheet.Pixels[destination + 1] = (byte)(green / count);
                sheet.Pixels[destination + 2] = (byte)(blue / count);
                sheet.Pixels[destination + 3] = 255;
            }
        }
    }

    private static void MatteMagnified(Surface source, Surface sheet, Box target)
    {
        for (int y = 0; y < target.Height; y++)
        {
            double sourceY = (y + .5) * source.Height / target.Height - .5;
            int y0 = Math.Clamp((int)Math.Floor(sourceY), 0, source.Height - 1);
            int y1 = Math.Min(y0 + 1, source.Height - 1);
            double fy = Math.Clamp(sourceY - Math.Floor(sourceY), 0, 1);
            int row = (target.Y + y) * sheet.Stride + target.X * 4;
            for (int x = 0; x < target.Width; x++)
            {
                double sourceX = (x + .5) * source.Width / target.Width - .5;
                int x0 = Math.Clamp((int)Math.Floor(sourceX), 0, source.Width - 1);
                int x1 = Math.Min(x0 + 1, source.Width - 1);
                double fx = Math.Clamp(sourceX - Math.Floor(sourceX), 0, 1);
                int destination = row + x * 4;
                for (int channel = 0; channel < 3; channel++)
                {
                    double top = Mix(source.Pixels[y0 * source.Stride + x0 * 4 + channel], source.Pixels[y0 * source.Stride + x1 * 4 + channel], fx);
                    double bottom = Mix(source.Pixels[y1 * source.Stride + x0 * 4 + channel], source.Pixels[y1 * source.Stride + x1 * 4 + channel], fx);
                    sheet.Pixels[destination + channel] = (byte)Math.Clamp(Math.Round(Mix(top, bottom, fy), MidpointRounding.AwayFromZero), 0, 255);
                }
                sheet.Pixels[destination + 3] = 255;
            }
        }

        static double Mix(double from, double to, double amount) => from + (to - from) * amount;
    }

    /// <summary>
    /// The frame badge: a dark plate in the cell's top-left corner with the frame number
    /// (<c>f000</c>) over its timestamp (<c>mm:ss.mmm</c>), drawn one font pixel at a time. A cell
    /// too small for a legible badge is left blank rather than spilling ink into its neighbor.
    /// </summary>
    private static void StampBadge(Surface sheet, Box cell, int frame, int framesPerSecond)
    {
        int scale = BadgeScale(cell.Width, cell.Height);
        string frameText = "f" + frame.ToString("D3", CultureInfo.InvariantCulture);
        string timeText = Timestamp(frame, framesPerSecond);
        int textWidth = Math.Max(TextWidth(frameText, scale), TextWidth(timeText, scale));
        int textHeight = LineHeight(scale) * 2 + scale;
        int padding = Math.Max(1, scale);
        var plate = new Box(cell.X + padding, cell.Y + padding, textWidth + padding * 2, textHeight + padding * 2);
        if (plate.Width + padding > cell.Width || plate.Height + padding > cell.Height) return;
        Blend(sheet, plate, 0, 0, 0, BadgePlateAlpha);
        int penX = plate.X + padding, penY = plate.Y + padding;
        DrawText(sheet, plate, frameText, penX, penY, scale);
        DrawText(sheet, plate, timeText, penX, penY + LineHeight(scale) + scale, scale);
    }

    /// <summary>
    /// Integer magnification for the badge. Two glyph lines plus their gap and the plate's own
    /// padding have to fit the cell's height, and the widest line has to fit its width.
    /// </summary>
    private static int BadgeScale(int cellWidth, int cellHeight)
    {
        int byHeight = (cellHeight - 2) / (GlyphHeight * 2 + 3);
        int byWidth = (cellWidth - 2) / (MaxBadgeChars * (GlyphWidth + 1));
        return Math.Clamp(Math.Min(byHeight, byWidth), 1, MaxBadgeScale);
    }

    private static int LineHeight(int scale) => GlyphHeight * scale;

    private static int TextWidth(string text, int scale) =>
        text.Length == 0 ? 0 : (text.Length * (GlyphWidth + 1) - 1) * scale;

    private static void DrawText(Surface sheet, Box plate, string text, int x, int y, int scale)
    {
        int penX = x;
        foreach (char character in text)
        {
            string[] glyph = PixelFont.TryGetValue(character, out var rows) ? rows : BlankGlyph;
            for (int row = 0; row < GlyphHeight; row++)
            {
                string line = glyph[row];
                for (int column = 0; column < GlyphWidth; column++)
                {
                    if (line[column] != '1') continue;
                    var block = new Box(penX + column * scale, y + row * scale, scale, scale);
                    Blend(sheet, block.Intersect(plate), 255, 255, 255, 255);
                }
            }
            penX += (GlyphWidth + 1) * scale;
        }
    }

    /// <summary>
    /// The frame's time as <c>mm:ss.mmm</c>, rounded to the millisecond the frame lands on, so a
    /// badge and a video export of the same frame agree about when it happens.
    /// </summary>
    private static string Timestamp(int frame, int framesPerSecond)
    {
        double seconds = frame / (double)framesPerSecond;
        int minutes = (int)(seconds / 60);
        int whole = (int)seconds % 60;
        int milliseconds = (int)Math.Round((seconds - Math.Floor(seconds)) * 1000, MidpointRounding.AwayFromZero);
        if (milliseconds == 1000)
        {
            milliseconds = 0;
            if (++whole == 60) { whole = 0; minutes++; }
        }
        return string.Create(CultureInfo.InvariantCulture, $"{minutes:00}:{whole:00}.{milliseconds:000}");
    }

    /// <summary>
    /// Premultiplied source-over of one already-clipped rectangle onto the opaque sheet. A fully
    /// opaque fill (the glyphs) replaces the pixel; the plate's partial alpha keeps the picture
    /// readable underneath it.
    /// </summary>
    private static void Blend(Surface sheet, Box box, byte red, byte green, byte blue, byte alpha)
    {
        if (box.Width <= 0 || box.Height <= 0 || alpha == 0) return;
        int keep = 255 - alpha;
        for (int y = box.Y; y < box.Bottom; y++)
        {
            int row = y * sheet.Stride;
            for (int x = box.X; x < box.Right; x++)
            {
                int at = row + x * 4;
                sheet.Pixels[at] = (byte)((red * alpha + sheet.Pixels[at] * keep + 127) / 255);
                sheet.Pixels[at + 1] = (byte)((green * alpha + sheet.Pixels[at + 1] * keep + 127) / 255);
                sheet.Pixels[at + 2] = (byte)((blue * alpha + sheet.Pixels[at + 2] * keep + 127) / 255);
                sheet.Pixels[at + 3] = (byte)(alpha + sheet.Pixels[at + 3] * keep / 255);
            }
        }
    }

    /// <summary>
    /// An absolute destination file that ends in <c>.png</c>. A relative path is refused instead of
    /// being resolved against the server's working directory, where a client could not find it.
    /// </summary>
    private static string AbsolutePngPath(string path, string parameter)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("A destination .png path is required.", parameter);
        if (!Path.IsPathRooted(path))
            throw new ArgumentException($"'{path}' must be an absolute .png path.", parameter);
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ArgumentException($"'{path}' is not a usable file path: {ex.Message}", parameter, ex);
        }
        if (!string.Equals(Path.GetExtension(full), ".png", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"'{path}' must end in .png.", parameter);
        return full;
    }

    /// <summary>An absolute destination directory. It may or may not exist yet; the export creates it.</summary>
    private static string AbsoluteDirectory(string path, string parameter)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("A destination directory is required.", parameter);
        if (!Path.IsPathRooted(path))
            throw new ArgumentException($"'{path}' must be an absolute directory path.", parameter);
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new ArgumentException($"'{path}' is not a usable directory path: {ex.Message}", parameter, ex);
        }
    }

    /// <summary>
    /// Writes <paramref name="bytes"/> beside the destination and renames it into place, so a reader
    /// never sees a half-written PNG and a failed write leaves the folder as it was.
    /// </summary>
    private static async Task WriteAtomicallyAsync(string path, byte[] bytes, CancellationToken cancellationToken)
    {
        string folder = Path.GetDirectoryName(path) ?? throw new ArgumentException($"'{path}' has no folder.", nameof(path));
        Directory.CreateDirectory(folder);
        string temporary = Path.Combine(folder, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllBytesAsync(temporary, bytes, cancellationToken).ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>An integer rectangle in sheet pixels.</summary>
    private readonly record struct Box(int X, int Y, int Width, int Height)
    {
        public int Right => X + Width;

        public int Bottom => Y + Height;

        /// <summary>The overlap with another rectangle; empty when they do not touch.</summary>
        public Box Intersect(Box other)
        {
            int x0 = Math.Max(X, other.X), y0 = Math.Max(Y, other.Y);
            int x1 = Math.Min(Right, other.Right), y1 = Math.Min(Bottom, other.Bottom);
            return x1 > x0 && y1 > y0 ? new Box(x0, y0, x1 - x0, y1 - y0) : new Box(0, 0, 0, 0);
        }
    }
}
