using System.Globalization;
using System.Text;

namespace Compositor.Core;

/// <summary>
/// The six built-in cinema looks baked into a 3D LUT by <see cref="FilmLutLibrary"/>. Each name is
/// the value the grade menu, an automation command or a saved choice refers to; the library's
/// <see cref="FilmLutLibrary.TryParsePreset"/> also accepts the display spelling ("Kodak 2383",
/// "teal_orange_blockbuster", "Bleached Noir") so a hand-typed request still resolves.
/// </summary>
public enum FilmLutPreset
{
    /// <summary>Kodak Vision3 2383 print film: creamy shoulder, lifted blacks, cyan shadows, warm highlights.</summary>
    Kodak2383,

    /// <summary>The summer blockbuster split — teal shadows under orange skin and warm highlights.</summary>
    TealOrangeBlockbuster,

    /// <summary>Silver-retained bleach bypass: chalk highlights, iron shadows, almost no chroma.</summary>
    BleachedNoir,

    /// <summary>A crimson two-ink comic page: ink blacks, blood midtones, bone highlights.</summary>
    BloodCrimsonComic,

    /// <summary>Neon night: crushed blacks, electric cyan shadows, magenta highlights, hot chroma.</summary>
    CyberpunkNeon,

    /// <summary>Golden hour: amber highlights, milky lifted blacks, gently flattened contrast.</summary>
    WarmGoldenHour,
}

/// <summary>
/// A malformed or unsupported <c>.cube</c> file. The message always says what was wrong and, for
/// content problems, which line of the file carried it (<see cref="LineNumber"/>); a caller can
/// catch <see cref="FormatException"/> without taking a dependency on this type.
/// </summary>
public sealed class CubeLutFormatException : FormatException
{
    public CubeLutFormatException(string message, int lineNumber = 0)
        : base(lineNumber > 0 ? $"Line {lineNumber}: {message}" : message) => LineNumber = lineNumber;

    /// <summary>The 1-based source line that failed, or 0 when the problem is about the file as a whole.</summary>
    public int LineNumber { get; }
}

/// <summary>
/// A standard <c>.cube</c> 3D color lookup table: a cubic grid of RGB nodes with a dead-simple
/// trilinear interpolant. This is the interchange format every grading application writes and
/// reads, and the whole parser is written by hand so the repository can bake, load and evaluate
/// film looks without a third-party LUT package.
/// <para>
/// Parsing follows the Adobe/Premiere <c>.cube</c> conventions: <c>TITLE</c>, <c>LUT_3D_SIZE</c>,
/// optional <c>DOMAIN_MIN</c>/<c>DOMAIN_MAX</c>, <c>#</c> comments (full line and trailing), and the
/// node table with the red axis fastest, then green, then blue. A table node is a float triple in
/// the LUT's output space; the domain describes the input range those nodes cover, so an ordinary
/// 0–1 LUT needs no domain lines at all.
/// </para>
/// <para>
/// Evaluation clamps its input to the domain and interpolates across the eight surrounding nodes,
/// which makes the result continuous and — for a monotonic table — monotonic per channel. The
/// instance is immutable and cheap to share between renders.
/// </para>
/// </summary>
public sealed class CubeLut3D
{
    /// <summary>Smallest accepted node count per axis.</summary>
    public const int MinSize = 2;

    /// <summary>
    /// Largest accepted node count per axis. 65 is the biggest table a grading application writes
    /// (17, 25, 32, 33 and 65 are the common sizes) and keeps one table under ten megabytes, so a
    /// hostile or accidental <c>LUT_3D_SIZE</c> cannot exhaust the process.
    /// </summary>
    public const int MaxSize = 65;

    /// <summary>A <c>.cube</c> file larger than this is refused before it is read into memory.</summary>
    public const long MaxFileBytes = 64L * 1024 * 1024;

    // RGB triples, node order r fastest, then g, then b. Floats keep a 65³ table to ~3 MB.
    private readonly float[] table;

    private CubeLut3D(int size, float[] table, string? title,
        double domainMinRed, double domainMinGreen, double domainMinBlue,
        double domainMaxRed, double domainMaxGreen, double domainMaxBlue)
    {
        Size = size;
        this.table = table;
        Title = title;
        DomainMinRed = domainMinRed;
        DomainMinGreen = domainMinGreen;
        DomainMinBlue = domainMinBlue;
        DomainMaxRed = domainMaxRed;
        DomainMaxGreen = domainMaxGreen;
        DomainMaxBlue = domainMaxBlue;
    }

    /// <summary>Nodes per axis: a size-N LUT holds N³ color entries.</summary>
    public int Size { get; }

    /// <summary>The optional <c>TITLE</c> line, unquoted; null when the file had none.</summary>
    public string? Title { get; }

    /// <summary>Number of color entries, N³.</summary>
    public long EntryCount => (long)Size * Size * Size;

    /// <summary>Smallest red input value the table covers (usually 0).</summary>
    public double DomainMinRed { get; }

    /// <summary>Smallest green input value the table covers (usually 0).</summary>
    public double DomainMinGreen { get; }

    /// <summary>Smallest blue input value the table covers (usually 0).</summary>
    public double DomainMinBlue { get; }

    /// <summary>Largest red input value the table covers (usually 1).</summary>
    public double DomainMaxRed { get; }

    /// <summary>Largest green input value the table covers (usually 1).</summary>
    public double DomainMaxGreen { get; }

    /// <summary>Largest blue input value the table covers (usually 1).</summary>
    public double DomainMaxBlue { get; }

    /// <summary>
    /// Parses the text of a standard <c>.cube</c> 3D LUT. Comment lines and trailing comments are
    /// ignored, keywords are accepted in any order except that <c>LUT_3D_SIZE</c> must come before
    /// the node table, and the file has to declare exactly N³ RGB triples.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    /// <exception cref="CubeLutFormatException">The text is not a well-formed 3D LUT.</exception>
    public static CubeLut3D Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0) throw new CubeLutFormatException("The .cube text is empty.");

        int size = 0;
        string? title = null;
        float[]? values = null;
        int written = 0;
        double minRed = 0, minGreen = 0, minBlue = 0, maxRed = 1, maxGreen = 1, maxBlue = 1;
        bool hasDomainMin = false, hasDomainMax = false;

        string[] lines = text.Split('\n');
        for (int index = 0; index < lines.Length; index++)
        {
            int lineNumber = index + 1;
            // A UTF-8 BOM survives ReadAllText only when the file was saved without a byte-order mark.
            string line = index == 0 ? lines[index].TrimStart('\uFEFF') : lines[index];
            line = line.Trim();
            if (line.Length == 0 || line[0] == '#') continue;

            string keyword = FirstToken(line);
            if (!string.Equals(keyword, "TITLE", StringComparison.OrdinalIgnoreCase))
            {
                int comment = line.IndexOf('#');
                if (comment >= 0)
                {
                    line = line[..comment].Trim();
                    if (line.Length == 0) continue;
                    keyword = FirstToken(line);
                }
            }

            if (string.Equals(keyword, "TITLE", StringComparison.OrdinalIgnoreCase))
            {
                string value = line[keyword.Length..].Trim().Trim('"').Trim();
                title = value.Length == 0 ? null : value;
                continue;
            }

            if (string.Equals(keyword, "LUT_3D_SIZE", StringComparison.OrdinalIgnoreCase))
            {
                string[] parts = Fields(line);
                if (parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int declared))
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

            // A few writers spell the input domain as one shared range instead of a min/max pair.
            if (string.Equals(keyword, "LUT_3D_INPUT_RANGE", StringComparison.OrdinalIgnoreCase))
            {
                string[] parts = Fields(line);
                if (parts.Length != 3)
                    throw new CubeLutFormatException("LUT_3D_INPUT_RANGE needs two finite numbers.", lineNumber);
                if (hasDomainMin || hasDomainMax)
                    throw new CubeLutFormatException("The input range is declared more than once.", lineNumber);
                double low = Number(parts[1], "LUT_3D_INPUT_RANGE", lineNumber);
                double high = Number(parts[2], "LUT_3D_INPUT_RANGE", lineNumber);
                if (!(low < high))
                    throw new CubeLutFormatException("LUT_3D_INPUT_RANGE needs min < max.", lineNumber);
                hasDomainMin = hasDomainMax = true;
                minRed = minGreen = minBlue = low;
                maxRed = maxGreen = maxBlue = high;
                continue;
            }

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

            // Everything else must be one table entry: exactly three finite numbers.
            string[] entry = Fields(line);
            if (entry.Length != 3)
                throw new CubeLutFormatException($"Unknown .cube keyword or malformed entry '{keyword}'.", lineNumber);
            if (size == 0)
                throw new CubeLutFormatException("LUT_3D_SIZE must appear before the table entries.", lineNumber);
            long expected = (long)size * size * size * 3;
            if (written + 3 > expected)
                throw new CubeLutFormatException(
                    $"The table has more entries than LUT_3D_SIZE {size} allows ({expected / 3} RGB triples).", lineNumber);
            values ??= new float[checked((int)expected)];
            values[written++] = TableValue(entry[0], lineNumber);
            values[written++] = TableValue(entry[1], lineNumber);
            values[written++] = TableValue(entry[2], lineNumber);
        }

        if (size == 0) throw new CubeLutFormatException("The file has no LUT_3D_SIZE declaration.");
        long expectedEntries = (long)size * size * size * 3;
        if (written != expectedEntries)
            throw new CubeLutFormatException(
                $"The table has {written / 3} RGB entries; LUT_3D_SIZE {size} needs {expectedEntries / 3}.");
        ValidateDomain("red", minRed, maxRed);
        ValidateDomain("green", minGreen, maxGreen);
        ValidateDomain("blue", minBlue, maxBlue);
        return new CubeLut3D(size, values!, title, minRed, minGreen, minBlue, maxRed, maxGreen, maxBlue);
    }

    /// <summary>
    /// Loads and parses a standard <c>.cube</c> file from disk. The file size is checked before it
    /// is read, so a runaway file is rejected instead of being materialized.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="path"/> is blank.</exception>
    /// <exception cref="FileNotFoundException">No file exists at <paramref name="path"/>.</exception>
    /// <exception cref="CubeLutFormatException">The file is too large or not a well-formed 3D LUT.</exception>
    public static CubeLut3D Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A .cube file path is required.", nameof(path));
        var file = new FileInfo(path);
        if (!file.Exists) throw new FileNotFoundException("The .cube file does not exist.", path);
        if (file.Length > MaxFileBytes)
            throw new CubeLutFormatException($"The .cube file is larger than {MaxFileBytes} bytes.");
        return Parse(File.ReadAllText(path));
    }

    /// <summary>
    /// Wraps an already ordered node table (red fastest, then green, then blue) as a 0–1 LUT. Used
    /// to bake the built-in presets; the table is copied so the caller keeps ownership of its array.
    /// </summary>
    internal static CubeLut3D FromTable(int size, float[] table, string? title)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (size is < MinSize or > MaxSize) throw new ArgumentOutOfRangeException(nameof(size), size, "Unsupported LUT size.");
        if (table.Length != (long)size * size * size * 3) throw new ArgumentException("The table length does not match the LUT size.", nameof(table));
        return new CubeLut3D(size, (float[])table.Clone(), title, 0, 0, 0, 1, 1, 1);
    }

    /// <summary>
    /// The color the LUT produces for an sRGB triple in 0–1. The input is mapped through
    /// <c>DOMAIN_MIN</c>/<c>DOMAIN_MAX</c> and clamped to the table, then trilinearly interpolated
    /// between the eight surrounding nodes. The output is not clamped: a table may legitimately
    /// carry values outside 0–1, and <see cref="Apply"/> is where 8-bit output is bounded.
    /// </summary>
    public (double Red, double Green, double Blue) Evaluate(double red, double green, double blue)
    {
        double x = Normalize(red, DomainMinRed, DomainMaxRed);
        double y = Normalize(green, DomainMinGreen, DomainMaxGreen);
        double z = Normalize(blue, DomainMinBlue, DomainMaxBlue);

        int last = Size - 1;
        double fx = x * last, fy = y * last, fz = z * last;
        int x0 = (int)fx, y0 = (int)fy, z0 = (int)fz;
        if (x0 >= last) { x0 = last; fx = 0; } else fx -= x0;
        if (y0 >= last) { y0 = last; fy = 0; } else fy -= y0;
        if (z0 >= last) { z0 = last; fz = 0; } else fz -= z0;
        int x1 = x0 == last ? last : x0 + 1;
        int y1 = y0 == last ? last : y0 + 1;
        int z1 = z0 == last ? last : z0 + 1;

        double r = Trilinear(0), g = Trilinear(1), b = Trilinear(2);
        return (r, g, b);

        double Trilinear(int channel)
        {
            double c000 = Corner(x0, y0, z0, channel), c100 = Corner(x1, y0, z0, channel);
            double c010 = Corner(x0, y1, z0, channel), c110 = Corner(x1, y1, z0, channel);
            double c001 = Corner(x0, y0, z1, channel), c101 = Corner(x1, y0, z1, channel);
            double c011 = Corner(x0, y1, z1, channel), c111 = Corner(x1, y1, z1, channel);
            double c00 = c000 + (c100 - c000) * fx, c10 = c010 + (c110 - c010) * fx;
            double c01 = c001 + (c101 - c001) * fx, c11 = c011 + (c111 - c011) * fx;
            double c0 = c00 + (c10 - c00) * fy, c1 = c01 + (c11 - c01) * fy;
            return c0 + (c1 - c0) * fz;
        }

        double Corner(int x, int y, int z, int channel) => table[((z * Size + y) * Size + x) * 3 + channel];
    }

    /// <summary>
    /// Applies the LUT to a copy of <paramref name="source"/> and returns the new surface; the source
    /// is never modified. <paramref name="strength"/> blends the graded color with the original in
    /// straight (unpremultiplied) space, 0 leaving the pixels untouched and 1 taking the LUT in full,
    /// then re-premultiplies so the surface stays valid for the compositor. Fully transparent pixels
    /// stay transparent and partially transparent ones keep their exact alpha.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="strength"/> is not finite.</exception>
    public Surface Apply(Surface source, double strength = 1.0)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!double.IsFinite(strength))
            throw new ArgumentOutOfRangeException(nameof(strength), strength, "The LUT strength must be a finite number.");
        double amount = Math.Clamp(strength, 0, 1);
        if (amount == 0) return source.Clone();

        var result = new Surface(source.Width, source.Height);
        for (int y = 0; y < source.Height; y++)
        {
            int from = y * source.Stride, to = y * result.Stride;
            for (int x = 0; x < source.Width; x++)
            {
                int at = from + x * 4, write = to + x * 4;
                byte alpha = source.Pixels[at + 3];
                result.Pixels[write + 3] = alpha;
                if (alpha == 0) continue;
                double alphaFraction = alpha / 255.0;
                double scale = 255.0 * alphaFraction;
                double red = Math.Clamp(source.Pixels[at] / scale, 0, 1);
                double green = Math.Clamp(source.Pixels[at + 1] / scale, 0, 1);
                double blue = Math.Clamp(source.Pixels[at + 2] / scale, 0, 1);
                var (gradedRed, gradedGreen, gradedBlue) = Evaluate(red, green, blue);
                result.Pixels[write] = Premultiply(red + (gradedRed - red) * amount, alphaFraction, alpha);
                result.Pixels[write + 1] = Premultiply(green + (gradedGreen - green) * amount, alphaFraction, alpha);
                result.Pixels[write + 2] = Premultiply(blue + (gradedBlue - blue) * amount, alphaFraction, alpha);
            }
        }
        return result;
    }

    /// <summary>
    /// Serializes the table back to standard <c>.cube</c> text. The output is deliberately ordinary:
    /// title, size, 0–1 domain, nine-decimal node values, red axis fastest. Parsing the result yields
    /// the same table, which lets a baked preset be inspected or handed to another application.
    /// </summary>
    public string ToCubeText()
    {
        var builder = new StringBuilder(Size * Size * Size * 22 + 128);
        builder.Append("TITLE \"").Append(string.IsNullOrWhiteSpace(Title) ? "Compositor LUT" : Title).Append("\"\n");
        builder.Append("# Generated by Compositor; node order red fastest, then green, then blue.\n");
        builder.Append("LUT_3D_SIZE ").Append(Size.ToString(CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("DOMAIN_MIN ").Append(Format(DomainMinRed)).Append(' ')
            .Append(Format(DomainMinGreen)).Append(' ').Append(Format(DomainMinBlue)).Append('\n');
        builder.Append("DOMAIN_MAX ").Append(Format(DomainMaxRed)).Append(' ')
            .Append(Format(DomainMaxGreen)).Append(' ').Append(Format(DomainMaxBlue)).Append('\n');
        for (int z = 0; z < Size; z++)
        {
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    int index = ((z * Size + y) * Size + x) * 3;
                    builder.Append(Format(table[index])).Append(' ')
                        .Append(Format(table[index + 1])).Append(' ')
                        .Append(Format(table[index + 2])).Append('\n');
                }
            }
        }
        return builder.ToString();
    }

    public override string ToString() =>
        $"CubeLut3D({Size}x{Size}x{Size}{(Title is null ? "" : ", " + Title)})";

    private static string Format(double value) => value.ToString("0.000000000", CultureInfo.InvariantCulture);

    private static byte Premultiply(double straight, double alphaFraction, byte alpha)
    {
        double premultiplied = Math.Clamp(straight, 0, 1) * alphaFraction * 255.0;
        int value = (int)Math.Round(premultiplied, MidpointRounding.AwayFromZero);
        return (byte)Math.Clamp(value, 0, alpha);
    }

    private static double Normalize(double value, double min, double max) =>
        Math.Clamp((value - min) / (max - min), 0, 1);

    private static void ValidateDomain(string channel, double min, double max)
    {
        if (!double.IsFinite(min) || !double.IsFinite(max) || min >= max)
            throw new CubeLutFormatException(
                $"The {channel} domain must be two finite numbers with min < max; found {min}–{max}.");
    }

    private static double Number(string text, string source, int lineNumber)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
            throw new CubeLutFormatException($"{source} expected a finite number; found '{text}'.", lineNumber);
        return value;
    }

    /// <summary>A table node value: a finite double that also survives the float table without overflowing.</summary>
    private static float TableValue(string text, int lineNumber)
    {
        float value = (float)Number(text, "A table entry", lineNumber);
        if (!float.IsFinite(value))
            throw new CubeLutFormatException($"A table entry is outside the representable range: '{text}'.", lineNumber);
        return value;
    }

    private static string FirstToken(string line)
    {
        int end = 0;
        while (end < line.Length && !char.IsWhiteSpace(line[end])) end++;
        return line[..end];
    }

    private static string[] Fields(string line) => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>
/// The programmatic film-LUT library: six cinema looks baked into 33³ <see cref="CubeLut3D"/> tables,
/// plus one undoable operation that grades a layer and a reader for any standard <c>.cube</c> file.
/// <para>
/// The presets are not photographs of a stock's measured response — they are short, readable
/// color pipelines (tone curve, split tone, saturation, per-channel gain) evaluated on every node
/// of the grid. That keeps the look adjustable by editing one line of math, makes every bake
/// identical across machines, and lets the same engine read a real Kodak, ARRI or Resolve export.
/// </para>
/// <para>
/// <see cref="ApplyPresetLut"/> and <see cref="ApplyCubeFile"/> are non-destructive: the target
/// layer keeps its pixels and a graded copy is placed directly above it with the same placement,
/// parent, visibility, opacity, blend mode, effects, shape and mask, selected and published as one
/// history step. The strength is baked into the copy's pixels (not into layer opacity), so 0 is an
/// exact copy of the source and 1 is the full look. The copied manifest is validated by
/// <see cref="ProjectValidator.Validate"/>, so a graded project still loads and saves.
/// </para>
/// </summary>
public static class FilmLutLibrary
{
    /// <summary>The strength the menu command and the MCP tool use when none is given.</summary>
    public const double DefaultStrength = 0.85;

    /// <summary>
    /// Nodes per axis of a baked preset. 33 is the de-facto cinema LUT size: fine enough that a
    /// smooth film curve shows no banding, small enough to bake and share without noticing.
    /// </summary>
    public const int PresetGridSize = 33;

    /// <summary>Every built-in look in the order the grade menu lists it (the enum's declaration order).</summary>
    public static IReadOnlyList<FilmLutPreset> All { get; } = Array.AsReadOnly(Enum.GetValues<FilmLutPreset>());

    private static readonly Lazy<CubeLut3D> KodakLook = new(() => Bake("Kodak 2383", Kodak2383));
    private static readonly Lazy<CubeLut3D> TealOrangeLook = new(() => Bake("Teal & Orange Blockbuster", TealOrangeBlockbuster));
    private static readonly Lazy<CubeLut3D> BleachedNoirLook = new(() => Bake("Bleached Noir", BleachedNoir));
    private static readonly Lazy<CubeLut3D> BloodCrimsonLook = new(() => Bake("Blood Crimson Comic", BloodCrimsonComic));
    private static readonly Lazy<CubeLut3D> CyberpunkLook = new(() => Bake("Cyberpunk Neon", CyberpunkNeon));
    private static readonly Lazy<CubeLut3D> GoldenHourLook = new(() => Bake("Warm Golden Hour", WarmGoldenHour));

    /// <summary>
    /// The baked LUT for a look. The table is created once per process and shared; it is immutable,
    /// so two renders never see half of a grade.
    /// </summary>
    public static CubeLut3D Preset(FilmLutPreset preset) => preset switch
    {
        FilmLutPreset.Kodak2383 => KodakLook.Value,
        FilmLutPreset.TealOrangeBlockbuster => TealOrangeLook.Value,
        FilmLutPreset.BleachedNoir => BleachedNoirLook.Value,
        FilmLutPreset.BloodCrimsonComic => BloodCrimsonLook.Value,
        FilmLutPreset.CyberpunkNeon => CyberpunkLook.Value,
        FilmLutPreset.WarmGoldenHour => GoldenHourLook.Value,
        _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, "Unknown film LUT preset."),
    };

    /// <summary>The human-readable name the layer list and the MCP reply use for a look.</summary>
    public static string DisplayName(FilmLutPreset preset) => preset switch
    {
        FilmLutPreset.Kodak2383 => "Kodak 2383",
        FilmLutPreset.TealOrangeBlockbuster => "Teal & Orange Blockbuster",
        FilmLutPreset.BleachedNoir => "Bleached Noir",
        FilmLutPreset.BloodCrimsonComic => "Blood Crimson Comic",
        FilmLutPreset.CyberpunkNeon => "Cyberpunk Neon",
        FilmLutPreset.WarmGoldenHour => "Warm Golden Hour",
        _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, "Unknown film LUT preset."),
    };

    /// <summary>One sentence describing the look's color intent, for a menu tooltip or a tool reply.</summary>
    public static string Description(FilmLutPreset preset) => preset switch
    {
        FilmLutPreset.Kodak2383 =>
            "Kodak Vision3 2383 print stock: creamy shoulder, lifted dense blacks, cyan shadows and warm highlights.",
        FilmLutPreset.TealOrangeBlockbuster =>
            "The blockbuster split: cool teal shadows, warm orange skin and a deep trailer contrast.",
        FilmLutPreset.BleachedNoir =>
            "Silver-retained bleach bypass: chalk whites, iron shadows and the chroma drained almost to monochrome.",
        FilmLutPreset.BloodCrimsonComic =>
            "A crimson two-ink comic page: black ink shadows, blood-red midtones and bone-white highlights.",
        FilmLutPreset.CyberpunkNeon =>
            "Neon night: crushed blacks, electric cyan shadows, magenta highlights and hot chroma.",
        FilmLutPreset.WarmGoldenHour =>
            "Golden hour: amber late-sun highlights, milky lifted blacks and gently flattened contrast.",
        _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, "Unknown film LUT preset."),
    };

    /// <summary>
    /// Resolves a look from text. The comparison ignores case, spaces, underscores and punctuation,
    /// so the enum name, the display name ("Kodak 2383") and a snake-case id all resolve.
    /// </summary>
    public static bool TryParsePreset(string? text, out FilmLutPreset preset)
    {
        preset = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string wanted = NormalizeName(text);
        if (wanted.Length == 0) return false;
        foreach (var candidate in All)
        {
            if (string.Equals(NormalizeName(candidate.ToString()), wanted, StringComparison.OrdinalIgnoreCase)
                || string.Equals(NormalizeName(DisplayName(candidate)), wanted, StringComparison.OrdinalIgnoreCase))
            {
                preset = candidate;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Bakes a look onto a copy of <paramref name="targetLayerId"/>'s pixels. See the type remarks:
    /// the source layer is untouched, the graded copy sits immediately above it with the same
    /// placement and look-defining properties, and the whole edit is one undo step.
    /// </summary>
    /// <param name="document">The live document to edit.</param>
    /// <param name="targetLayerId">A raster layer with source pixels; groups, adjustment layers, text and web scenes are refused.</param>
    /// <param name="preset">Which built-in look to bake.</param>
    /// <param name="strength">0–1 blend toward the look, clamped; defaults to <see cref="DefaultStrength"/>.</param>
    /// <returns>The graded copy, selected in the document, or null when the target cannot be graded.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="strength"/> is not finite.</exception>
    public static ProjectLayerRecord? ApplyPresetLut(EditorDocument document, Guid targetLayerId,
        FilmLutPreset preset, double strength = DefaultStrength) =>
        CreateGradedCopy(document, targetLayerId, Preset(preset), DisplayName(preset), strength);

    /// <summary>
    /// The same operation resolved from a preset name, for an automation command or a typed request.
    /// An unknown name returns null without touching the document.
    /// </summary>
    public static ProjectLayerRecord? ApplyPresetLut(EditorDocument document, Guid targetLayerId,
        string presetName, double strength = DefaultStrength) =>
        TryParsePreset(presetName, out var preset) ? ApplyPresetLut(document, targetLayerId, preset, strength) : null;

    /// <summary>
    /// The same operation for an already-parsed table — a caller that loaded a <c>.cube</c> once can
    /// grade with it without reading the file again. <paramref name="lookName"/> names the copy and
    /// defaults to the table's title.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> or <paramref name="lut"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="strength"/> is not finite.</exception>
    public static ProjectLayerRecord? ApplyCubeLut(EditorDocument document, Guid targetLayerId,
        CubeLut3D lut, string? lookName = null, double strength = DefaultStrength)
    {
        ArgumentNullException.ThrowIfNull(lut);
        string look = string.IsNullOrWhiteSpace(lookName) ? lut.Title ?? "Cube LUT" : lookName!;
        return CreateGradedCopy(document, targetLayerId, lut, look, strength);
    }

    /// <summary>
    /// Grades a copy of <paramref name="targetLayerId"/> through a standard <c>.cube</c> file loaded by
    /// <see cref="CubeLut3D.Load"/>. The layer is named after the file's title (or its file name) so a
    /// stack of grades reads back in the layer list. A malformed file throws before the document is
    /// touched.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="cubeFilePath"/> is blank.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="strength"/> is not finite.</exception>
    /// <exception cref="CubeLutFormatException">The file is not a well-formed 3D LUT.</exception>
    /// <exception cref="FileNotFoundException">No file exists at <paramref name="cubeFilePath"/>.</exception>
    public static ProjectLayerRecord? ApplyCubeFile(EditorDocument document, Guid targetLayerId,
        string cubeFilePath, double strength = DefaultStrength)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (string.IsNullOrWhiteSpace(cubeFilePath))
            throw new ArgumentException("A .cube file path is required.", nameof(cubeFilePath));
        if (!double.IsFinite(strength))
            throw new ArgumentOutOfRangeException(nameof(strength), strength, "The LUT strength must be a finite number.");
        var lut = CubeLut3D.Load(cubeFilePath);
        string fileName = Path.GetFileNameWithoutExtension(cubeFilePath);
        string look = string.IsNullOrWhiteSpace(lut.Title) ? fileName : lut.Title!;
        return CreateGradedCopy(document, targetLayerId, lut, look, strength);
    }

    private static ProjectLayerRecord? CreateGradedCopy(EditorDocument document, Guid targetLayerId,
        CubeLut3D lut, string lookName, double strength)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(lut);
        if (!double.IsFinite(strength))
            throw new ArgumentOutOfRangeException(nameof(strength), strength, "The LUT strength must be a finite number.");

        var snapshot = document.Snapshot;
        var target = snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == targetLayerId);
        // Only an ordinary raster layer can be graded: a grade baked over a folder, an adjustment,
        // editable text or a web scene would either fail validation or vanish on the next redraw.
        if (target is null || target.IsGroupOrFalse || target.Adjustment is not null
            || target.Text is not null || target.WebScene is not null) return null;
        if (!snapshot.Images.TryGetValue(targetLayerId, out var source)) return null;
        // A layer with locked pixels is not graded: the copy would answer a lock the user set.
        if ((document.GetLayerLocks(targetLayerId) & (LayerLocks.Pixels | LayerLocks.All)) != 0) return null;

        snapshot.Masks.TryGetValue(targetLayerId, out var targetMask);
        long used = snapshot.Images.Values.Sum(image => image.PixelCount)
            + snapshot.Masks.Values.Sum(mask => (long)mask.Width * mask.Height);
        long added = source.PixelCount + (targetMask?.PixelCount ?? 0);
        if (used + added > Limits.DocumentPixelBudget) return null;

        // Bake the pixels before preparing the edit: a malformed table or an impossible surface
        // must fail while the document is still untouched.
        var graded = lut.Apply(source, strength);
        var mask = targetMask?.Clone();
        ProjectLayerRecord? created = null;

        var edit = document.PrepareAutomation(draft =>
        {
            var layer = draft.Snapshot.Manifest.Layers.First(candidate => candidate.Id == targetLayerId);
            // ImportImage inserts above the active layer, which is exactly where the copy belongs.
            draft.Snapshot.Manifest.ActiveLayerId = layer.Id;
            created = draft.ImportImage(graded, LayerName(layer.Name, lookName));
            created.Transform = Copy(layer.Transform);
            created.ParentId = layer.ParentId;
            created.IsVisible = layer.IsVisible;
            created.Opacity = layer.Opacity;
            created.BlendMode = layer.BlendMode;
            created.Effects = layer.Effects;
            created.Shape = layer.Shape;
            // The copy carries the target's mask so the grade follows exactly the pixels that show,
            // including a detached mask's own placement and on/off state.
            if (mask is not null && draft.AddRasterMask(created.Id, mask))
            {
                created.MaskEnabled = layer.MaskEnabled;
                created.MaskLinked = layer.MaskLinked;
                created.MaskPlacement = layer.MaskPlacement is { } placement ? Copy(placement) : null;
            }
        }, "FilmLut");

        if (!edit.Commit() || created is null) return null;
        return document.Snapshot.Manifest.Layers.FirstOrDefault(layer => layer.Id == created.Id);
    }

    // --- The six recipes: straight sRGB in, straight sRGB out, clamped by the bake. ---

    private static (double Red, double Green, double Blue) Kodak2383(double red, double green, double blue)
    {
        // Print stock toe and shoulder: dense but not clipped blacks, a creamy roll-off and a
        // slightly soft midtone — the 2383's signature against a digital sensor.
        var (r, g, b) = Tone(red, green, blue, contrast: 0.38, lift: 0.012, gain: 0.985, gamma: 0.97);
        // Cyan shadows against warm, faintly red highlights.
        (r, g, b) = SplitTone(r, g, b, (-0.018, 0.010, 0.030), (0.040, 0.014, -0.028));
        // Print-stock reds run hot; the blue layer rolls off first.
        r = Clamp01(r * 1.045);
        b = Clamp01(b * 0.975);
        return Saturation(r, g, b, 1.035);
    }

    private static (double Red, double Green, double Blue) TealOrangeBlockbuster(double red, double green, double blue)
    {
        var (r, g, b) = Tone(red, green, blue, contrast: 0.50, lift: 0.008, gain: 1.0, gamma: 1.0);
        // The split is strength-weighted by luminance, so skin in the upper midtones leans orange
        // while the shadow side of a face stays teal instead of turning gray.
        (r, g, b) = SplitTone(r, g, b, (-0.075, 0.010, 0.105), (0.105, 0.028, -0.085));
        (r, g, b) = Saturation(r, g, b, 1.12);
        // A touch of green in the midtones keeps skin out of magenta territory.
        g = Clamp01(g + (r - b) * 0.012);
        return (r, g, b);
    }

    private static (double Red, double Green, double Blue) BleachedNoir(double red, double green, double blue)
    {
        // Bleach bypass develops the silver alongside the dye: contrast stays or rises while the
        // color layers are partly washed away.
        var (r, g, b) = Saturation(red, green, blue, 0.30);
        (r, g, b) = Tone(r, g, b, contrast: 0.62, lift: 0.022, gain: 0.97, gamma: 1.0);
        // Silver highlights and a hair of cool shadow keep the image from reading as flat gray.
        return SplitTone(r, g, b, (0.010, 0.012, 0.026), (0.024, 0.026, 0.032));
    }

    private static (double Red, double Green, double Blue) BloodCrimsonComic(double red, double green, double blue)
    {
        // One black ink and one blood ink, like a two-color print: luminance drives the page, and
        // the highlight end bleeds toward a bone-white crimson.
        double luma = Luma(red, green, blue);
        double ink = SCurve(luma, 0.55);
        double glow = ink * ink * ink;
        double r = Clamp01(ink * 1.12 + glow * 0.10 + 0.012);
        double g = Clamp01(ink * 0.34 - glow * 0.05);
        double b = Clamp01(ink * 0.33 + glow * 0.06 + 0.006);
        return (r, g, b);
    }

    private static (double Red, double Green, double Blue) CyberpunkNeon(double red, double green, double blue)
    {
        // A crushed toe plus hot chroma; the gamma below lifts the midtones back so neon signs burn
        // without the shadows going milky.
        var (r, g, b) = Tone(red, green, blue, contrast: 0.45, lift: 0.0, gain: 1.02, gamma: 1.06);
        (r, g, b) = SplitTone(r, g, b, (-0.090, 0.015, 0.130), (0.140, -0.030, 0.110));
        (r, g, b) = Saturation(r, g, b, 1.32);
        // Magenta/cyan crossover: warm subjects pull magenta, cool ones pull cyan.
        b = Clamp01(b + (r - g) * 0.030);
        return (r, g, b);
    }

    private static (double Red, double Green, double Blue) WarmGoldenHour(double red, double green, double blue)
    {
        // Late sun: lifted, milky blacks, a soft shoulder and amber glass over everything.
        var (r, g, b) = Tone(red, green, blue, contrast: 0.18, lift: 0.050, gain: 0.99, gamma: 0.96);
        (r, g, b) = SplitTone(r, g, b, (0.010, 0.004, 0.012), (0.115, 0.055, -0.075));
        (r, g, b) = Saturation(r, g, b, 1.08);
        r = Clamp01(r * 1.020);
        b = Clamp01(b * 0.945);
        return (r, g, b);
    }

    // --- Color machinery shared by the recipes. ---

    private static CubeLut3D Bake(string title, Func<double, double, double, (double Red, double Green, double Blue)> look)
    {
        int size = PresetGridSize, last = size - 1;
        var table = new float[(long)size * size * size * 3];
        for (int z = 0; z < size; z++)
        {
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    var (red, green, blue) = look(x / (double)last, y / (double)last, z / (double)last);
                    int index = ((z * size + y) * size + x) * 3;
                    table[index] = (float)Clamp01(red);
                    table[index + 1] = (float)Clamp01(green);
                    table[index + 2] = (float)Clamp01(blue);
                }
            }
        }
        return CubeLut3D.FromTable(size, table, title);
    }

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
    /// Shadow/highlight tinting: the delta is weighted by the square of the distance from mid-gray,
    /// so a shadow tint fades out exactly as the highlight tint fades in.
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

    private static string NormalizeName(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (char character in text)
        {
            if (char.IsAsciiLetterOrDigit(character)) builder.Append(character);
        }
        return builder.ToString();
    }

    private static string LayerName(string targetName, string lookName)
    {
        string look = lookName.Trim();
        if (look.Length == 0) look = "LUT";
        if (look.Length > 120) look = look[..120].TrimEnd();
        string name = string.IsNullOrWhiteSpace(targetName) ? look : targetName.Trim() + " - " + look;
        return name.Length > 200 ? name[..200] : name;
    }

    private static LayerTransform Copy(LayerTransform transform) => new()
    {
        Origin = new PointD(transform.Origin.X, transform.Origin.Y),
        Size = new SizeD(transform.Size.Width, transform.Size.Height),
        Rotation = transform.Rotation,
        FlipX = transform.FlipX,
        FlipY = transform.FlipY,
        Sampling = transform.Sampling,
    };
}
