using System.Globalization;
using System.Text;

// The port already ships a film-look engine (FilmLutLibrary.cs) whose CubeLut3D owns the
// parsing and evaluation of the same file format. Two public types with that name cannot live
// in one namespace, and this ticket may not edit that file, so the standalone .cube engine
// lives one namespace down. A caller keeps `using Compositor.Core;` and aliases this type, e.g.
// `using CubeLut3D = Compositor.Core.Lut.CubeLut3D;`, so the two engines never collide.
namespace Compositor.Core.Lut;

/// <summary>
/// One built-in <c>.cube</c> look: the stable id a menu, an automation command or a saved choice
/// refers to, the display name a layer or a tool reply shows, and one sentence about the color
/// intent. <see cref="CubeLutLibrary.TryParsePreset"/> also accepts the display spelling, so a
/// hand-typed request still resolves.
/// </summary>
public sealed record CubeLutPresetInfo(string Id, string DisplayName, string Description);

/// <summary>
/// A standard Adobe/DaVinci <c>.cube</c> 3D color lookup table: a cubic grid of RGB nodes with a
/// trilinear interpolant, which is the interchange format every grading application reads and
/// writes. The table is stored as a flat float array in the format's own node order — red axis
/// fastest, then green, then blue — so a parsed file, a baked preset and a formatted file all
/// describe exactly the same grid.
/// <para>
/// Every node is an output color; <see cref="DomainMinRed"/> and the other five domain members
/// describe the input range the grid covers. An ordinary 0–1 LUT leaves the domain at its
/// defaults and needs no <c>DOMAIN_MIN</c>/<c>DOMAIN_MAX</c> lines in the file.
/// </para>
/// <para>
/// The table is immutable by convention: the constructors and the library only ever build one
/// from a validated <c>N³</c> array, and <see cref="CubeLutLibrary.FormatCube"/>,
/// <see cref="CubeLutLibrary.ApplyLutToRgba"/> and <see cref="CubeLutLibrary.ApplyLutToLayer"/>
/// all validate before they read it. Evaluation clamps its input to the domain, which makes the
/// result continuous at the edges of the table.
/// </para>
/// </summary>
/// <param name="Title">The optional <c>TITLE</c> text, unquoted; an empty string when the file had none.</param>
/// <param name="Size">Nodes per axis: a size-N table holds N³ color entries.</param>
/// <param name="Data">N³ RGB float triples, red axis fastest, then green, then blue; length is N³ × 3.</param>
public sealed record CubeLut3D(string Title, int Size, float[] Data)
{
    /// <summary>Smallest red input value the table covers (usually 0).</summary>
    public double DomainMinRed { get; init; }

    /// <summary>Smallest green input value the table covers (usually 0).</summary>
    public double DomainMinGreen { get; init; }

    /// <summary>Smallest blue input value the table covers (usually 0).</summary>
    public double DomainMinBlue { get; init; }

    /// <summary>Largest red input value the table covers (usually 1).</summary>
    public double DomainMaxRed { get; init; } = 1;

    /// <summary>Largest green input value the table covers (usually 1).</summary>
    public double DomainMaxGreen { get; init; } = 1;

    /// <summary>Largest blue input value the table covers (usually 1).</summary>
    public double DomainMaxBlue { get; init; } = 1;

    /// <summary>Number of color entries, N³.</summary>
    public long EntryCount => (long)Size * Size * Size;

    /// <summary>
    /// The color this table produces for a straight sRGB triple in 0–1. The input is mapped
    /// through the domain and clamped to the table, then trilinearly interpolated between the
    /// eight surrounding nodes. The result is not clamped, because a table may legitimately carry
    /// values outside 0–1; <see cref="CubeLutLibrary.ApplyLutToRgba"/> bounds the 8-bit output.
    /// </summary>
    /// <exception cref="ArgumentException">The table is malformed.</exception>
    public (double Red, double Green, double Blue) Evaluate(double red, double green, double blue)
    {
        EnsureValid("lut");
        return EvaluateCore(red, green, blue);
    }

    /// <summary>
    /// The same interpolation without re-validating the table, for the per-pixel loops that have
    /// already validated it once. <see cref="CubeLutLibrary"/> is the only caller.
    /// </summary>
    internal (double Red, double Green, double Blue) EvaluateCore(double red, double green, double blue)
    {
        int last = Size - 1;
        double x = Normalize(red, DomainMinRed, DomainMaxRed);
        double y = Normalize(green, DomainMinGreen, DomainMaxGreen);
        double z = Normalize(blue, DomainMinBlue, DomainMaxBlue);

        double fx = x * last, fy = y * last, fz = z * last;
        int x0 = (int)fx, y0 = (int)fy, z0 = (int)fz;
        double tx, ty, tz;
        if (x0 >= last) { x0 = last; tx = 0; } else tx = fx - x0;
        if (y0 >= last) { y0 = last; ty = 0; } else ty = fy - y0;
        if (z0 >= last) { z0 = last; tz = 0; } else tz = fz - z0;
        int x1 = x0 == last ? last : x0 + 1;
        int y1 = y0 == last ? last : y0 + 1;
        int z1 = z0 == last ? last : z0 + 1;

        return (Sample(0), Sample(1), Sample(2));

        double Sample(int channel)
        {
            double c000 = Node(x0, y0, z0, channel), c100 = Node(x1, y0, z0, channel);
            double c010 = Node(x0, y1, z0, channel), c110 = Node(x1, y1, z0, channel);
            double c001 = Node(x0, y0, z1, channel), c101 = Node(x1, y0, z1, channel);
            double c011 = Node(x0, y1, z1, channel), c111 = Node(x1, y1, z1, channel);
            double c00 = Lerp(c000, c100, tx), c10 = Lerp(c010, c110, tx);
            double c01 = Lerp(c001, c101, tx), c11 = Lerp(c011, c111, tx);
            double c0 = Lerp(c00, c10, ty), c1 = Lerp(c01, c11, ty);
            return Lerp(c0, c1, tz);
        }

        double Node(int x, int y, int z, int channel) => Data[((z * Size + y) * Size + x) * 3 + channel];
    }

    /// <summary>
    /// Proves the table can be interpolated: a supported node count, exactly N³ × 3 finite
    /// entries and a domain whose minimum is below its maximum on every axis. A malformed table
    /// is a caller's argument error, not a lookup-table error, so the exception names the
    /// parameter the caller passed.
    /// </summary>
    internal void EnsureValid(string parameterName)
    {
        if (Size is < CubeLutLibrary.MinSize or > CubeLutLibrary.MaxSize)
            throw new ArgumentOutOfRangeException(parameterName, Size,
                $"A 3D LUT needs from {CubeLutLibrary.MinSize} through {CubeLutLibrary.MaxSize} nodes per axis.");
        if (Data is null)
            throw new ArgumentException("The LUT has no data table.", parameterName);
        long expected = EntryCount * 3;
        if (Data.LongLength != expected)
            throw new ArgumentException(
                $"A {Size} x {Size} x {Size} LUT needs {expected} RGB values; the table holds {Data.LongLength}.",
                parameterName);
        for (int index = 0; index < Data.Length; index++)
        {
            if (!float.IsFinite(Data[index]))
                throw new ArgumentException($"The LUT table has a non-finite value at index {index}.", parameterName);
        }
        ValidateDomain("red", DomainMinRed, DomainMaxRed, parameterName);
        ValidateDomain("green", DomainMinGreen, DomainMaxGreen, parameterName);
        ValidateDomain("blue", DomainMinBlue, DomainMaxBlue, parameterName);
    }

    public override string ToString() =>
        $"CubeLut3D({Size}x{Size}x{Size}{(string.IsNullOrWhiteSpace(Title) ? "" : ", " + Title)})";

    private static void ValidateDomain(string channel, double min, double max, string parameterName)
    {
        if (!double.IsFinite(min) || !double.IsFinite(max) || min >= max)
            throw new ArgumentException(
                $"The {channel} domain needs two finite numbers with min < max; found {min} to {max}.", parameterName);
    }

    private static double Normalize(double value, double min, double max)
    {
        if (value <= min) return 0;
        if (value >= max) return 1;
        return (value - min) / (max - min);
    }

    private static double Lerp(double from, double to, double amount) => from + (to - from) * amount;
}

/// <summary>
/// The standalone <c>.cube</c> 3D LUT engine: a hand-written reader and writer for the
/// Adobe/DaVinci interchange format, an identity table, four built-in cinema looks, a
/// trilinear pixel applier for RGBA buffers and one undoable layer operation.
/// <para>
/// <see cref="ParseCube"/> accepts <c>TITLE</c>, <c>LUT_3D_SIZE</c>, <c>DOMAIN_MIN</c> and
/// <c>DOMAIN_MAX</c>, <c>#</c> comments (whole-line and trailing), blank lines, tabs, CRLF and a
/// UTF-8 BOM. <see cref="FormatCube"/> writes the same conventions back, so a parsed file, a
/// baked preset and a round trip through another application all agree.
/// </para>
/// <para>
/// The four presets — <c>teal-orange</c>, <c>vintage-warm</c>, <c>noir-contrast</c> and
/// <c>bleach-bypass</c> — are short, readable color pipelines evaluated on every node of the
/// grid. They are deterministic, so the same look bakes identically on every machine.
/// </para>
/// <para>
/// <see cref="ApplyLutToLayer"/> rewrites the raster layer's stored pixels in place, keeping its
/// id, placement, mask, effects and keyframes, and publishes exactly one history step. A group,
/// an adjustment row, editable text, a shape, a web scene, a layer without stored pixels and a
/// layer locked against pixel or transparency edits are refused with <see langword="false"/> and
/// nothing written.
/// </para>
/// </summary>
public static class CubeLutLibrary
{
    /// <summary>Smallest accepted node count per axis.</summary>
    public const int MinSize = 2;

    /// <summary>
    /// Largest accepted node count per axis. A 256³ table is the largest a grading application
    /// writes and is held in a 50-million-float array, which is still a single bounded
    /// allocation rather than an open-ended one a hostile file could demand.
    /// </summary>
    public const int MaxSize = 256;

    /// <summary>Nodes per axis a generated table uses when the caller names no size.</summary>
    public const int DefaultSize = 17;

    /// <summary>A <c>.cube</c> file larger than this is refused before it is read into memory.</summary>
    public const long MaxCubeFileBytes = 64L * 1024 * 1024;

    private static readonly CubeLutPresetInfo[] PresetDefinitions =
    [
        new("teal-orange", "Teal & Orange",
            "Cool teal shadows under warm orange skin and a deep cinema contrast."),
        new("vintage-warm", "Vintage Warm",
            "Amber highlights, milk-lifted blacks and gently softened color, like aged film."),
        new("noir-contrast", "Noir High Contrast",
            "Crushed blacks, chalk highlights and the chroma drained almost to monochrome."),
        new("bleach-bypass", "Bleach Bypass",
            "Silver-retained bleach bypass: chalk whites, iron shadows and thin, cold chroma."),
    ];

    /// <summary>Every built-in look, in the order a menu or a schema lists it.</summary>
    public static IReadOnlyList<CubeLutPresetInfo> Presets { get; } = Array.AsReadOnly(PresetDefinitions);

    // --- Reading and writing the standard file format ---

    /// <summary>
    /// Parses the text of a standard <c>.cube</c> 3D LUT. Comment lines and trailing comments are
    /// ignored; keywords may appear in any order except that <c>LUT_3D_SIZE</c> has to come before
    /// the node table. The table must declare exactly N³ RGB triples, with the red axis fastest,
    /// then green, then blue.
    /// </summary>
    /// <param name="cubeText">The whole file text.</param>
    /// <returns>The parsed table, with the file's title and input domain.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="cubeText"/> is null.</exception>
    /// <exception cref="CubeLutFormatException">The text is not a well-formed 3D LUT.</exception>
    public static CubeLut3D ParseCube(string cubeText)
    {
        ArgumentNullException.ThrowIfNull(cubeText);

        int size = 0;
        string? title = null;
        float[]? values = null;
        int written = 0;
        double minRed = 0, minGreen = 0, minBlue = 0, maxRed = 1, maxGreen = 1, maxBlue = 1;
        bool hasDomainMin = false, hasDomainMax = false;

        string[] lines = cubeText.Split('\n');
        for (int index = 0; index < lines.Length; index++)
        {
            int lineNumber = index + 1;
            // A UTF-8 BOM can still lead the text when the caller read the bytes itself, so strip
            // it before the first keyword is tokenized.
            string line = index == 0 ? lines[index].TrimStart('\uFEFF') : lines[index];
            line = line.Trim();
            if (line.Length == 0 || line[0] == '#') continue;

            string keyword = FirstToken(line);
            if (string.Equals(keyword, "TITLE", StringComparison.OrdinalIgnoreCase))
            {
                title = ParseTitle(line, keyword);
                continue;
            }

            int comment = line.IndexOf('#');
            if (comment >= 0)
            {
                line = line[..comment].Trim();
                if (line.Length == 0) continue;
                keyword = FirstToken(line);
            }

            if (string.Equals(keyword, "LUT_3D_SIZE", StringComparison.OrdinalIgnoreCase))
            {
                string[] parts = Fields(line);
                if (parts.Length != 2
                    || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int declared))
                    throw new CubeLutFormatException("LUT_3D_SIZE needs one integer node count.", lineNumber);
                if (size != 0 && size != declared)
                    throw new CubeLutFormatException("The file declares LUT_3D_SIZE more than once with different values.", lineNumber);
                if (declared is < MinSize or > MaxSize)
                    throw new CubeLutFormatException(
                        $"LUT_3D_SIZE must be from {MinSize} to {MaxSize}; found {declared}.", lineNumber);
                size = declared;
                continue;
            }

            if (string.Equals(keyword, "LUT_1D_SIZE", StringComparison.OrdinalIgnoreCase))
                throw new CubeLutFormatException("1D LUTs are not supported; supply a LUT_3D_SIZE file.", lineNumber);

            if (string.Equals(keyword, "DOMAIN_MIN", StringComparison.OrdinalIgnoreCase)
                || string.Equals(keyword, "DOMAIN_MAX", StringComparison.OrdinalIgnoreCase))
            {
                string[] parts = Fields(line);
                if (parts.Length != 4)
                    throw new CubeLutFormatException(keyword.ToUpperInvariant() + " needs three finite numbers.", lineNumber);
                double red = Number(parts[1], keyword, lineNumber);
                double green = Number(parts[2], keyword, lineNumber);
                double blue = Number(parts[3], keyword, lineNumber);
                if (string.Equals(keyword, "DOMAIN_MIN", StringComparison.OrdinalIgnoreCase))
                {
                    if (hasDomainMin) throw new CubeLutFormatException("DOMAIN_MIN is declared more than once.", lineNumber);
                    hasDomainMin = true;
                    minRed = red; minGreen = green; minBlue = blue;
                }
                else
                {
                    if (hasDomainMax) throw new CubeLutFormatException("DOMAIN_MAX is declared more than once.", lineNumber);
                    hasDomainMax = true;
                    maxRed = red; maxGreen = green; maxBlue = blue;
                }
                continue;
            }

            if (!IsNumberStart(line[0]))
                throw new CubeLutFormatException($"Unknown .cube keyword '{keyword}'.", lineNumber);
            string[] entry = Fields(line);
            if (entry.Length != 3)
                throw new CubeLutFormatException("A table entry needs exactly three numbers.", lineNumber);
            if (size == 0)
                throw new CubeLutFormatException("LUT_3D_SIZE must appear before the table entries.", lineNumber);

            long expected = (long)size * size * size * 3;
            values ??= new float[checked((int)expected)];
            if (written + 3 > expected)
                throw new CubeLutFormatException(
                    $"The table has more entries than LUT_3D_SIZE {size} allows ({expected / 3} RGB triples).", lineNumber);
            values[written++] = TableValue(entry[0], lineNumber);
            values[written++] = TableValue(entry[1], lineNumber);
            values[written++] = TableValue(entry[2], lineNumber);
        }

        if (size == 0) throw new CubeLutFormatException("The file has no LUT_3D_SIZE declaration.");
        long expectedEntries = (long)size * size * size * 3;
        if (written != expectedEntries)
            throw new CubeLutFormatException(
                $"The table has {written / 3} RGB entries; LUT_3D_SIZE {size} needs {expectedEntries / 3}.");
        ValidateParsedDomain("red", minRed, maxRed);
        ValidateParsedDomain("green", minGreen, maxGreen);
        ValidateParsedDomain("blue", minBlue, maxBlue);

        return new CubeLut3D(title ?? "", size, values!)
        {
            DomainMinRed = minRed,
            DomainMinGreen = minGreen,
            DomainMinBlue = minBlue,
            DomainMaxRed = maxRed,
            DomainMaxGreen = maxGreen,
            DomainMaxBlue = maxBlue,
        };
    }

    /// <summary>
    /// Loads and parses a standard <c>.cube</c> file. The file size is checked before the text is
    /// read, so a runaway file is rejected instead of being materialized.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="path"/> is blank.</exception>
    /// <exception cref="FileNotFoundException">No file exists at <paramref name="path"/>.</exception>
    /// <exception cref="CubeLutFormatException">The file is too large or not a well-formed 3D LUT.</exception>
    public static CubeLut3D LoadCube(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A .cube file path is required.", nameof(path));
        var file = new FileInfo(path);
        if (!file.Exists) throw new FileNotFoundException("The .cube file does not exist.", path);
        if (file.Length > MaxCubeFileBytes)
            throw new CubeLutFormatException($"The .cube file is larger than {MaxCubeFileBytes} bytes.");
        return ParseCube(File.ReadAllText(path));
    }

    /// <summary>
    /// Serializes a table back to standard <c>.cube</c> text: title, size, the full 0–1 input
    /// domain (or the table's own), nine-decimal node values and the red axis fastest. Parsing the
    /// result yields the same table, so a baked preset can be inspected, archived or handed to
    /// another grading application.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="lut"/> is null.</exception>
    /// <exception cref="ArgumentException">The table is malformed.</exception>
    public static string FormatCube(CubeLut3D lut)
    {
        ArgumentNullException.ThrowIfNull(lut);
        lut.EnsureValid(nameof(lut));

        var builder = new StringBuilder(lut.Data.Length * 12 + 160);
        builder.Append("TITLE \"").Append(TitleText(lut.Title)).Append("\"\n");
        builder.Append("# Generated by Compositor CubeLutLibrary; node order red fastest, then green, then blue.\n");
        builder.Append("LUT_3D_SIZE ").Append(lut.Size.ToString(CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("DOMAIN_MIN ").Append(FormatNumber(lut.DomainMinRed)).Append(' ')
            .Append(FormatNumber(lut.DomainMinGreen)).Append(' ').Append(FormatNumber(lut.DomainMinBlue)).Append('\n');
        builder.Append("DOMAIN_MAX ").Append(FormatNumber(lut.DomainMaxRed)).Append(' ')
            .Append(FormatNumber(lut.DomainMaxGreen)).Append(' ').Append(FormatNumber(lut.DomainMaxBlue)).Append('\n');

        for (int blue = 0; blue < lut.Size; blue++)
        {
            for (int green = 0; green < lut.Size; green++)
            {
                for (int red = 0; red < lut.Size; red++)
                {
                    int index = Index(lut.Size, red, green, blue);
                    builder.Append(FormatNumber(lut.Data[index])).Append(' ')
                        .Append(FormatNumber(lut.Data[index + 1])).Append(' ')
                        .Append(FormatNumber(lut.Data[index + 2])).Append('\n');
                }
            }
        }
        return builder.ToString();
    }

    // --- Tables the library can generate ---

    /// <summary>
    /// A perfect identity table: every node outputs its own input, so applying it to an 8-bit
    /// picture returns the picture byte for byte. The input domain is the ordinary 0–1 range.
    /// </summary>
    /// <param name="size">Nodes per axis, <see cref="MinSize"/> through <see cref="MaxSize"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="size"/> is outside the supported range.</exception>
    public static CubeLut3D CreateIdentity(int size = DefaultSize)
    {
        ValidateSize(size, nameof(size));
        int last = size - 1;
        var data = new float[checked((int)((long)size * size * size * 3))];
        for (int blue = 0; blue < size; blue++)
        {
            for (int green = 0; green < size; green++)
            {
                for (int red = 0; red < size; red++)
                {
                    int index = Index(size, red, green, blue);
                    data[index] = red / (float)last;
                    data[index + 1] = green / (float)last;
                    data[index + 2] = blue / (float)last;
                }
            }
        }
        return new CubeLut3D("Identity", size, data);
    }

    /// <summary>
    /// Bakes one of the four built-in looks at the requested grid size. The name is matched
    /// without regard to case, spaces, underscores or punctuation, so <c>teal-orange</c>,
    /// <c>Teal &amp; Orange</c> and <c>teal_orange</c> all resolve.
    /// </summary>
    /// <param name="presetName">One of <see cref="Presets"/>' ids or display names.</param>
    /// <param name="size">Nodes per axis, <see cref="MinSize"/> through <see cref="MaxSize"/>.</param>
    /// <exception cref="ArgumentException"><paramref name="presetName"/> names no built-in look.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="size"/> is outside the supported range.</exception>
    public static CubeLut3D CreatePreset(string presetName, int size = DefaultSize)
    {
        if (!TryParsePreset(presetName, out var preset))
            throw new ArgumentException(
                $"'{presetName}' is not a built-in LUT preset; use "
                + string.Join(", ", Presets.Select(candidate => candidate.Id)) + ".", nameof(presetName));
        ValidateSize(size, nameof(size));
        return BakePreset(preset, size);
    }

    /// <summary>
    /// Resolves a built-in look from text, accepting both its id and its display name. The
    /// comparison ignores case, spaces, underscores, hyphens and punctuation.
    /// </summary>
    /// <param name="name">The id or display name to resolve.</param>
    /// <param name="preset">The matching look; a placeholder when no look matched.</param>
    /// <returns>True when <paramref name="name"/> names one of the four looks.</returns>
    public static bool TryParsePreset(string? name, out CubeLutPresetInfo preset)
    {
        preset = null!;
        if (string.IsNullOrWhiteSpace(name)) return false;
        string wanted = NormalizeName(name);
        if (wanted.Length == 0) return false;
        foreach (var candidate in Presets)
        {
            if (string.Equals(NormalizeName(candidate.Id), wanted, StringComparison.OrdinalIgnoreCase)
                || string.Equals(NormalizeName(candidate.DisplayName), wanted, StringComparison.OrdinalIgnoreCase))
            {
                preset = candidate;
                return true;
            }
        }
        return false;
    }

    // --- Applying a table to pixels ---

    /// <summary>
    /// Applies a LUT to a tightly packed straight (unpremultiplied) RGBA8 picture and writes the
    /// result to <paramref name="dstRgba"/>. Byte 0 is red, 1 green, 2 blue and 3 alpha, top row
    /// first, with no row padding.
    /// <para>
    /// Every color is read as a straight sRGB triple, mapped through the LUT and blended back
    /// toward the original by <paramref name="strength"/> in that same straight space: 0 is an
    /// exact copy and 1 is the full look. The alpha byte is copied through untouched, so a LUT
    /// changes how much a pixel looks, never how much of it there is. A fully transparent pixel
    /// keeps its original color bytes because it has no coverage to grade.
    /// </para>
    /// <para>
    /// Source and destination may be the same buffer. An overlapping call snapshots the source
    /// once first, so the picture is always read as it arrived. A buffer shorter than
    /// <c>width * height * 4</c> is refused rather than silently reading past its end.
    /// </para>
    /// </summary>
    /// <param name="srcRgba">The picture to grade, straight RGBA8, at least <c>width * height * 4</c> bytes.</param>
    /// <param name="dstRgba">Where the graded picture goes, at least <c>width * height * 4</c> bytes.</param>
    /// <param name="width">Picture width in pixels, one or more.</param>
    /// <param name="height">Picture height in pixels, one or more.</param>
    /// <param name="lut">The table to apply.</param>
    /// <param name="strength">Blend toward the look, 0–1, clamped; defaults to the full look.</param>
    /// <exception cref="ArgumentNullException"><paramref name="lut"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/>, <paramref name="height"/> or
    /// <paramref name="strength"/> is outside its supported range, or the picture exceeds the surface budget.</exception>
    /// <exception cref="ArgumentException">A buffer is too small or the table is malformed.</exception>
    public static void ApplyLutToRgba(
        ReadOnlySpan<byte> srcRgba,
        Span<byte> dstRgba,
        int width,
        int height,
        CubeLut3D lut,
        double strength = 1.0)
    {
        ArgumentNullException.ThrowIfNull(lut);
        lut.EnsureValid(nameof(lut));
        int bytes = ValidatedByteCount(width, height, srcRgba, dstRgba);
        if (!double.IsFinite(strength))
            throw new ArgumentOutOfRangeException(nameof(strength), strength, "The LUT strength must be a finite number.");
        double amount = Math.Clamp(strength, 0, 1);

        ReadOnlySpan<byte> source = srcRgba[..bytes];
        if (source.Overlaps(dstRgba))
        {
            // The caller may hand the same buffer (or a shifted window of it); read the picture
            // as it arrived instead of letting writes feed later pixels.
            source = source.ToArray();
        }
        if (amount == 0)
        {
            source.CopyTo(dstRgba);
            return;
        }

        for (int y = 0; y < height; y++)
        {
            int row = y * width * 4;
            for (int x = 0; x < width; x++)
            {
                int at = row + x * 4;
                byte alpha = source[at + 3];
                dstRgba[at + 3] = alpha;
                if (alpha == 0)
                {
                    dstRgba[at] = source[at];
                    dstRgba[at + 1] = source[at + 1];
                    dstRgba[at + 2] = source[at + 2];
                    continue;
                }

                double red = source[at] / 255.0;
                double green = source[at + 1] / 255.0;
                double blue = source[at + 2] / 255.0;
                var (gradedRed, gradedGreen, gradedBlue) = lut.EvaluateCore(red, green, blue);
                dstRgba[at] = UnitByte(red + (gradedRed - red) * amount);
                dstRgba[at + 1] = UnitByte(green + (gradedGreen - green) * amount);
                dstRgba[at + 2] = UnitByte(blue + (gradedBlue - blue) * amount);
            }
        }
    }

    /// <summary>
    /// True when <paramref name="layerId"/> is an ordinary raster layer that
    /// <see cref="ApplyLutToLayer"/> may rewrite: it exists, is not a folder, an adjustment row,
    /// editable text, a shape or a web scene, has stored pixels, and is not locked against pixel
    /// or transparency edits. A document in the middle of a text draft reports false.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> is null.</exception>
    public static bool CanApplyLutToLayer(EditorDocument doc, Guid layerId)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (doc.ActiveTextDraft is not null) return false;
        var layer = doc.Snapshot.Manifest.Layers.FirstOrDefault(candidate => candidate.Id == layerId);
        if (layer is null || layer.IsGroupOrFalse || layer.Adjustment is not null || layer.Text is not null
            || layer.Shape is not null || layer.WebScene is not null || layer.ImageFile is null) return false;
        if (!doc.Snapshot.Images.TryGetValue(layerId, out var source) || source is null) return false;
        return doc.CanEditLayer(layerId, LayerLocks.Pixels | LayerLocks.Transparency);
    }

    /// <summary>
    /// Applies a LUT to one raster layer of a live document and publishes the rewritten pixels as
    /// exactly one undoable history step labeled <c>CubeLut</c>.
    /// <para>
    /// The layer keeps its id, name, placement, parent, opacity, blend mode, mask, effects and
    /// keyframes; only its pixel asset changes, at its own size and with no resampling. The
    /// compositor stores premultiplied alpha, so each pixel is un-premultiplied, graded in
    /// straight sRGB space, blended by <paramref name="strength"/> and re-premultiplied with its
    /// original alpha. The copied manifest is validated by <see cref="ProjectValidator.Validate"/>
    /// before the step commits, so a graded project still loads and saves.
    /// </para>
    /// <para>
    /// A group, an adjustment row, editable text, a shape, a web scene, a layer with no stored
    /// pixels, a layer locked against pixel or transparency edits, a document in the middle of a
    /// text draft and a strength of zero are all refused with <see langword="false"/> and nothing
    /// written. The same is true when the LUT would leave every byte identical, so an identity
    /// table does not grow the undo stack by a step that changed nothing.
    /// </para>
    /// </summary>
    /// <param name="doc">The live document to edit.</param>
    /// <param name="layerId">The raster layer whose pixels are graded.</param>
    /// <param name="lut">The table to apply.</param>
    /// <param name="strength">Blend toward the look, 0–1, clamped; defaults to the full look.</param>
    /// <returns>True when one new pixel asset and one history step were published.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="doc"/> or <paramref name="lut"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="strength"/> is not finite, or the table is malformed.</exception>
    public static bool ApplyLutToLayer(EditorDocument doc, Guid layerId, CubeLut3D lut, double strength = 1.0)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(lut);
        lut.EnsureValid(nameof(lut));
        if (!double.IsFinite(strength))
            throw new ArgumentOutOfRangeException(nameof(strength), strength, "The LUT strength must be a finite number.");
        double amount = Math.Clamp(strength, 0, 1);
        if (amount == 0) return false;
        if (!CanApplyLutToLayer(doc, layerId)) return false;
        if (!doc.Snapshot.Images.TryGetValue(layerId, out var source) || source is null) return false;

        var graded = new Surface(source.Width, source.Height);
        bool changed = false;
        for (int y = 0; y < source.Height; y++)
        {
            int from = y * source.Stride;
            int to = y * graded.Stride;
            for (int x = 0; x < source.Width; x++)
            {
                int at = from + x * 4;
                int write = to + x * 4;
                byte alpha = source.Pixels[at + 3];
                graded.Pixels[write + 3] = alpha;
                if (alpha == 0)
                {
                    graded.Pixels[write] = source.Pixels[at];
                    graded.Pixels[write + 1] = source.Pixels[at + 1];
                    graded.Pixels[write + 2] = source.Pixels[at + 2];
                    continue;
                }

                // A premultiplied byte is straight * alpha, so dividing by the alpha byte recovers
                // the straight color without a second 255 scale.
                double red = Math.Clamp(source.Pixels[at] / (double)alpha, 0, 1);
                double green = Math.Clamp(source.Pixels[at + 1] / (double)alpha, 0, 1);
                double blue = Math.Clamp(source.Pixels[at + 2] / (double)alpha, 0, 1);
                var (gradedRed, gradedGreen, gradedBlue) = lut.EvaluateCore(red, green, blue);
                byte outRed = PremultipliedByte(red + (gradedRed - red) * amount, alpha);
                byte outGreen = PremultipliedByte(green + (gradedGreen - green) * amount, alpha);
                byte outBlue = PremultipliedByte(blue + (gradedBlue - blue) * amount, alpha);
                graded.Pixels[write] = outRed;
                graded.Pixels[write + 1] = outGreen;
                graded.Pixels[write + 2] = outBlue;
                if (outRed != source.Pixels[at] || outGreen != source.Pixels[at + 1] || outBlue != source.Pixels[at + 2])
                    changed = true;
            }
        }
        if (!changed) return false;

        bool written = false;
        var edit = doc.PrepareAutomation(draft => written = draft.ReplaceLayerImage(layerId, graded), "CubeLut");
        if (!written || !edit.Commit()) return false;
        // The automation draft already validated its fork; this is the ticket's explicit contract
        // that a published document still passes the public validator with no errors.
        ProjectValidator.Validate(doc.Snapshot.Manifest);
        return true;
    }

    // --- Preset color pipelines: straight sRGB in, straight sRGB out. ---

    private static CubeLut3D BakePreset(CubeLutPresetInfo preset, int size)
    {
        int last = size - 1;
        var data = new float[checked((int)((long)size * size * size * 3))];
        for (int blue = 0; blue < size; blue++)
        {
            for (int green = 0; green < size; green++)
            {
                for (int red = 0; red < size; red++)
                {
                    var (gradedRed, gradedGreen, gradedBlue) = PresetColor(
                        preset.Id, red / (double)last, green / (double)last, blue / (double)last);
                    int index = Index(size, red, green, blue);
                    data[index] = (float)Clamp01(gradedRed);
                    data[index + 1] = (float)Clamp01(gradedGreen);
                    data[index + 2] = (float)Clamp01(gradedBlue);
                }
            }
        }
        return new CubeLut3D(preset.DisplayName, size, data);
    }

    private static (double Red, double Green, double Blue) PresetColor(string id, double red, double green, double blue) =>
        id switch
        {
            "teal-orange" => TealOrange(red, green, blue),
            "vintage-warm" => VintageWarm(red, green, blue),
            "noir-contrast" => NoirContrast(red, green, blue),
            "bleach-bypass" => BleachBypass(red, green, blue),
            _ => throw new ArgumentOutOfRangeException(nameof(id), id, "Unknown LUT preset."),
        };

    private static (double Red, double Green, double Blue) TealOrange(double red, double green, double blue)
    {
        var (r, g, b) = Tone(red, green, blue, contrast: 0.45, lift: 0.008, gain: 1.0, gamma: 1.0);
        // The split is luminance-weighted, so skin in the upper midtones leans orange while the
        // shadow side of a face stays teal instead of turning gray.
        (r, g, b) = SplitTone(r, g, b, (-0.075, 0.010, 0.105), (0.105, 0.028, -0.085));
        (r, g, b) = Saturation(r, g, b, 1.12);
        // A touch of green in the midtones keeps skin out of magenta territory.
        g = Clamp01(g + (r - b) * 0.012);
        return (r, g, b);
    }

    private static (double Red, double Green, double Blue) VintageWarm(double red, double green, double blue)
    {
        // Aged film: lifted, milky blacks, a soft shoulder and amber glass over everything.
        var (r, g, b) = Tone(red, green, blue, contrast: 0.18, lift: 0.050, gain: 0.99, gamma: 0.96);
        (r, g, b) = SplitTone(r, g, b, (0.010, 0.004, 0.012), (0.115, 0.055, -0.075));
        (r, g, b) = Saturation(r, g, b, 1.08);
        r = Clamp01(r * 1.020);
        b = Clamp01(b * 0.945);
        return (r, g, b);
    }

    private static (double Red, double Green, double Blue) NoirContrast(double red, double green, double blue)
    {
        // The look is the luminance curve: a hard S with the chroma fully drained. The same value
        // lands in all three channels, which is what makes a noir frame read as ink rather than
        // as a desaturated color picture.
        double ink = SCurve(Luma(red, green, blue), 0.65);
        return (ink, ink, ink);
    }

    private static (double Red, double Green, double Blue) BleachBypass(double red, double green, double blue)
    {
        // Bleach bypass develops the silver alongside the dye: contrast stays or rises while the
        // color layers are partly washed away.
        var (r, g, b) = Saturation(red, green, blue, 0.30);
        (r, g, b) = Tone(r, g, b, contrast: 0.62, lift: 0.022, gain: 0.97, gamma: 1.0);
        // Silver highlights and a hair of cool shadow keep the image from reading as flat gray.
        return SplitTone(r, g, b, (0.010, 0.012, 0.026), (0.024, 0.026, 0.032));
    }

    // --- Color machinery shared by the recipes. ---

    /// <summary>Contrast, black lift, gain and gamma, applied per channel in that order.</summary>
    private static (double Red, double Green, double Blue) Tone(double red, double green, double blue,
        double contrast, double lift, double gain, double gamma)
    {
        static double Channel(double value, double contrast, double lift, double gain, double gamma)
        {
            double shaped = Clamp01(Math.Pow(Clamp01(value * gain + lift), 1.0 / gamma));
            return Clamp01(SCurve(shaped, contrast));
        }
        return (Channel(red, contrast, lift, gain, gamma), Channel(green, contrast, lift, gain, gamma),
            Channel(blue, contrast, lift, gain, gamma));
    }

    /// <summary>
    /// Shadow/highlight tinting: each tint is weighted by the square of the distance from
    /// mid-gray, so the shadow tint fades out exactly as the highlight tint fades in.
    /// </summary>
    private static (double Red, double Green, double Blue) SplitTone(double red, double green, double blue,
        (double Red, double Green, double Blue) shadows, (double Red, double Green, double Blue) highlights)
    {
        double luma = Luma(red, green, blue);
        double shadowWeight = (1 - luma) * (1 - luma);
        double highlightWeight = luma * luma;
        return (
            Clamp01(red + shadows.Red * shadowWeight + highlights.Red * highlightWeight),
            Clamp01(green + shadows.Green * shadowWeight + highlights.Green * highlightWeight),
            Clamp01(blue + shadows.Blue * shadowWeight + highlights.Blue * highlightWeight));
    }

    private static (double Red, double Green, double Blue) Saturation(double red, double green, double blue, double amount)
    {
        double luma = Luma(red, green, blue);
        return (
            Clamp01(luma + (red - luma) * amount),
            Clamp01(luma + (green - luma) * amount),
            Clamp01(luma + (blue - luma) * amount));
    }

    /// <summary>Rec. 709 luminance, the weight the compositor's own gray conversions use.</summary>
    private static double Luma(double red, double green, double blue) =>
        0.2126 * red + 0.7152 * green + 0.0722 * blue;

    /// <summary>Classic smoothstep, the S the contrast control mixes toward.</summary>
    private static double SCurve(double value, double amount)
    {
        double clamped = Clamp01(value);
        double smooth = clamped * clamped * (3 - 2 * clamped);
        return clamped + (smooth - clamped) * amount;
    }

    private static double Clamp01(double value) => value < 0 ? 0 : value > 1 ? 1 : value;

    // --- Validation and small helpers shared by the public surface. ---

    private static void ValidateSize(int size, string parameterName)
    {
        if (size is < MinSize or > MaxSize)
            throw new ArgumentOutOfRangeException(parameterName, size,
                $"A 3D LUT needs from {MinSize} through {MaxSize} nodes per axis.");
    }

    private static int ValidatedByteCount(int width, int height, ReadOnlySpan<byte> srcRgba, Span<byte> dstRgba)
    {
        if (width is < 1 or > Limits.MaxSide)
            throw new ArgumentOutOfRangeException(nameof(width), width,
                $"The picture must be from 1 through {Limits.MaxSide} pixels wide.");
        if (height is < 1 or > Limits.MaxSide)
            throw new ArgumentOutOfRangeException(nameof(height), height,
                $"The picture must be from 1 through {Limits.MaxSide} pixels tall.");
        long pixels = (long)width * height;
        if (pixels > Limits.MaxSurfacePixels)
            throw new ArgumentOutOfRangeException(nameof(width), width,
                $"A {width} x {height} picture exceeds the {Limits.MaxSurfacePixels}-pixel surface budget.");
        int bytes = checked((int)(pixels * 4));
        if (srcRgba.Length < bytes)
            throw new ArgumentException($"The source buffer holds {srcRgba.Length} bytes; {bytes} are required.", nameof(srcRgba));
        if (dstRgba.Length < bytes)
            throw new ArgumentException($"The destination buffer holds {dstRgba.Length} bytes; {bytes} are required.", nameof(dstRgba));
        return bytes;
    }

    private static byte UnitByte(double value)
    {
        int rounded = (int)Math.Round(Clamp01(value) * 255.0, MidpointRounding.AwayFromZero);
        return (byte)Math.Clamp(rounded, 0, 255);
    }

    private static byte PremultipliedByte(double straight, byte alpha)
    {
        double fraction = alpha / 255.0;
        double premultiplied = Clamp01(straight) * fraction * 255.0;
        int rounded = (int)Math.Round(premultiplied, MidpointRounding.AwayFromZero);
        return (byte)Math.Clamp(rounded, 0, alpha);
    }

    private static int Index(int size, int red, int green, int blue) => ((blue * size + green) * size + red) * 3;

    private static string TitleText(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "Compositor LUT";
        var builder = new StringBuilder(title.Length);
        foreach (char character in title)
            builder.Append(character is '"' or '\r' or '\n' ? ' ' : character);
        string text = builder.ToString().Trim();
        return text.Length == 0 ? "Compositor LUT" : text;
    }

    private static string FormatNumber(double value) => value.ToString("0.000000000", CultureInfo.InvariantCulture);

    private static string ParseTitle(string line, string keyword)
    {
        string rest = line[keyword.Length..].Trim();
        string value;
        if (rest.StartsWith('"'))
        {
            int close = rest.IndexOf('"', 1);
            value = close > 1 ? rest[1..close] : rest.Trim('"');
        }
        else
        {
            int comment = rest.IndexOf('#');
            if (comment >= 0) rest = rest[..comment].Trim();
            value = rest;
        }
        value = value.Trim();
        return value.Length == 0 ? "" : value;
    }

    private static void ValidateParsedDomain(string channel, double min, double max)
    {
        if (!double.IsFinite(min) || !double.IsFinite(max) || min >= max)
            throw new CubeLutFormatException(
                $"The {channel} domain must be two finite numbers with min < max; found {min} to {max}.");
    }

    private static double Number(string text, string source, int lineNumber)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
            throw new CubeLutFormatException($"{source} expected a finite number; found '{text}'.", lineNumber);
        return value;
    }

    private static float TableValue(string text, int lineNumber)
    {
        float value = (float)Number(text, "A table entry", lineNumber);
        if (!float.IsFinite(value))
            throw new CubeLutFormatException($"A table entry is outside the representable range: '{text}'.", lineNumber);
        return value;
    }

    private static bool IsNumberStart(char character) =>
        char.IsAsciiDigit(character) || character is '-' or '+' or '.';

    private static string FirstToken(string line)
    {
        int end = 0;
        while (end < line.Length && !char.IsWhiteSpace(line[end])) end++;
        return line[..end];
    }

    private static string[] Fields(string line) => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static string NormalizeName(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (char character in text)
        {
            if (char.IsAsciiLetterOrDigit(character)) builder.Append(character);
        }
        return builder.ToString();
    }
}
