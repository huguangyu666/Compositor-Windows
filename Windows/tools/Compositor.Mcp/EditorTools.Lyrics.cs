using System.Text.Json.Nodes;
using Compositor.Core;

namespace Compositor.Mcp;

/// <summary>
/// The <c>editor_import_lyrics</c> tool: parses standard <c>.srt</c> subtitles or <c>.lrc</c> lyric
/// timelines and typesets them as an editable MV subtitle stack on the timeline — one text layer per
/// line, a clipped InkOutline shadow behind it, a clip closed exactly on the cue's frames, and smooth
/// fade/rise keys that stay inside that window. Like <c>editor_time_remap</c> and
/// <c>editor_camera_shake</c> it runs inside this server and needs no running editor: it reads the
/// project opened with <c>open_project</c>, authors the overlay through
/// <see cref="KineticLyricsLibrary"/>, and saves it with the same digest guard as the other package
/// tools, so an import never writes over a package that moved on disk since the client last read it.
/// <para>
/// Supply exactly one of <c>srtText</c> (the file's content, handy for lyrics the agent already
/// holds) or <c>filePath</c> (an absolute path; an <c>.lrc</c> extension selects the LRC reader and
/// anything else is detected from its content). <c>style</c> picks the look:
/// <c>CinemaBilingual</c> (bottom-of-frame bilingual subtitles), <c>ImpactKaraoke</c> (centered
/// Impact captions that pop in) or <c>MinimalFade</c> (quiet centered type that only fades).
/// <c>offsetSeconds</c> shifts every cue, which is how lyrics are aligned to the first frame of
/// picture. <c>save:false</c> typesets and validates without writing.
/// </para>
/// <para>
/// This file extends the same <c>Program</c> partial class the other tool files extend
/// (<c>EditorTools.cs</c>, <c>EditorTools.TimeRemap.cs</c>, <c>EditorTools.CameraShake.cs</c>);
/// registering it takes exactly two lines in <c>Program.cs</c>: <c>foreach (var tool in
/// LyricsImportTools()) ((JsonArray)result["tools"]!).Add(tool);</c> in <c>ToolsList</c>, and
/// <c>if (name == ImportLyricsToolName) return await CallImportLyricsAsync(arguments);</c> before the
/// <c>editor_</c> fallback in <c>CallToolAsync</c> — the fallback expects a live editor pipe and would
/// otherwise report an unknown live tool.
/// </para>
/// </summary>
public static partial class Program
{
    private const string ImportLyricsToolName = "editor_import_lyrics";

    /// <summary>Largest lyric file the tool will read, so a misdirected path cannot load a movie.</summary>
    private const long MaxLyricsBytes = 2 * 1024 * 1024;

    private static IEnumerable<JsonObject> LyricsImportTools()
    {
        static JsonObject Field(string type, string description) => new() { ["type"] = type, ["description"] = description };
        yield return new JsonObject
        {
            ["name"] = ImportLyricsToolName,
            ["description"] = "Parse standard .srt subtitles or .lrc lyric timelines and typeset them as one "
                + "undoable MV lyric stack on the open project's timeline: one editable text layer per line, a dark "
                + "InkOutline shadow clipped to each line, a clip closed exactly on the cue's own frames, and smooth "
                + "fade-in/rise/fade-out opacity and position keys that hold inside that window and nowhere else. "
                + "A multi-line SubRip caption keeps its first line as the primary text and joins the rest into the "
                + "bilingual secondary line; LRC lines sharing a timestamp become a line and its translation, and a "
                + "cue ends where the next one begins. Styles: CinemaBilingual (thin white type plus a quieter "
                + "translation on the bottom of frame, the broadcast MV look), ImpactKaraoke (centered Impact captions "
                + "that pop in oversized and settle) and MinimalFade (quiet centered type that only fades). "
                + "The document's frame rate and existing clip length are kept and the timeline only grows when the "
                + "lyrics need more frames. Refused with nothing written when no cue can be read, when more than "
                + KineticLyricsLibrary.MaxCues + " cues are supplied, or when the lines would not fit the timeline or "
                + "the layer budget. Reads the project opened with open_project and saves one atomic manifest write "
                + "unless save is false; no running editor is needed. Call get_project_state afterwards: layers, tracks "
                + "and keyframes change.",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["srtText"] = Field("string", "Lyric or subtitle content to parse. Omit filePath when using it."),
                    ["filePath"] = Field("string", "Absolute path to a local .srt or .lrc file, at most 2 MiB. Omit srtText when using it."),
                    ["style"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray("CinemaBilingual", "ImpactKaraoke", "MinimalFade"),
                        ["default"] = "CinemaBilingual",
                        ["description"] = "CinemaBilingual: bottom bilingual captions with a shadow. ImpactKaraoke: centered bold impact "
                            + "type that pops in. MinimalFade: minimal centered type that only fades.",
                    },
                    ["offsetSeconds"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["description"] = "Shifts every cue by this many seconds, positive or negative; use it to align the lyrics "
                            + "with the first frame of picture. A negative shift clips at frame zero instead of dropping the cue.",
                    },
                    ["save"] = new JsonObject
                    {
                        ["type"] = "boolean",
                        ["default"] = true,
                        ["description"] = "False typesets and validates the overlay but writes nothing, so a client can inspect "
                            + "the reply before committing.",
                    },
                },
                ["required"] = new JsonArray(),
                ["additionalProperties"] = false,
                ["oneOf"] = new JsonArray(
                    new JsonObject
                    {
                        ["required"] = new JsonArray("srtText"),
                        ["not"] = new JsonObject { ["required"] = new JsonArray("filePath") },
                    },
                    new JsonObject
                    {
                        ["required"] = new JsonArray("filePath"),
                        ["not"] = new JsonObject { ["required"] = new JsonArray("srtText") },
                    }),
            },
            ["annotations"] = new JsonObject
            {
                ["readOnlyHint"] = false, ["destructiveHint"] = false, ["idempotentHint"] = false, ["openWorldHint"] = false,
            },
        };
    }

    private static async Task<JsonObject> CallImportLyricsAsync(JsonObject arguments)
    {
        string? srtText = ReadLyricsString(arguments, "srtText");
        string? filePath = ReadLyricsString(arguments, "filePath");
        if (srtText is null && filePath is null)
            throw new ArgumentException("Pass srtText with the lyric file's content, or filePath to a local .srt or .lrc file.");
        if (srtText is not null && filePath is not null)
            throw new ArgumentException("Pass exactly one of srtText or filePath.");
        if (srtText is not null && srtText.Length > MaxLyricsBytes)
            throw new ArgumentException($"srtText is longer than the {MaxLyricsBytes / (1024 * 1024)} MiB lyric limit.");

        string styleText = ReadLyricsString(arguments, "style") ?? nameof(LyricStylePreset.CinemaBilingual);
        if (!TryParseLyricStyle(styleText, out var style))
            throw new ArgumentException($"'{styleText}' is not a lyric style; use CinemaBilingual, ImpactKaraoke or MinimalFade.");
        double offsetSeconds = ReadLyricsNumber(arguments, "offsetSeconds", 0);
        bool save = ReadLyricsFlag(arguments, "save", true);

        string content;
        bool useLrcReader;
        if (srtText is not null)
        {
            content = srtText;
            useLrcReader = !content.Contains("-->", StringComparison.Ordinal);
        }
        else
        {
            UseLyricsFile(filePath!, out content, out useLrcReader);
        }

        var cues = useLrcReader ? KineticLyricsLibrary.ParseLrc(content) : KineticLyricsLibrary.ParseSrt(content);
        if (cues.Count == 0)
            throw new ArgumentException("No timed lyric cue could be read"
                + (useLrcReader ? " — an LRC line needs an [mm:ss.xx] stamp." : " — a subtitle block needs a 00:00:01,000 --> 00:00:04,000 clock.")
                + " Nothing was written.");

        var snapshot = await LoadOpenProjectAsync();
        var document = new EditorDocument(snapshot);
        var result = KineticLyricsLibrary.ApplyLyricsOverlay(document, cues, style, offsetSeconds)
            ?? throw new ArgumentException($"The overlay was refused and nothing was written: {cues.Count} cue(s) were read, "
                + $"but at most {KineticLyricsLibrary.MaxCues} can be typeset at once, every cue needs a positive length and "
                + "non-blank text, and the resulting layers must fit the timeline and the document layer budget.");

        // The library validated the fork it wrote; this is the same gate the save uses, kept explicit
        // because a package on disk must never describe an invalid manifest.
        var written = document.Snapshot;
        ProjectValidator.Validate(written.Manifest);
        string project = projectPath ?? throw new ArgumentException("No project is open. Call open_project first.");
        if (save) await SaveAsync(written);

        return TextResult(new JsonObject
        {
            ["tool"] = ImportLyricsToolName,
            ["format"] = useLrcReader ? "lrc" : "srt",
            ["style"] = style.ToString(),
            ["cueCount"] = cues.Count,
            ["layerCount"] = result.LayerCount,
            ["keyframeCount"] = result.KeyframeCount,
            ["firstFrame"] = result.StartFrame,
            ["lastFrame"] = result.EndFrame,
            ["offsetSeconds"] = Math.Round(offsetSeconds, 6),
            ["timeline"] = new JsonObject
            {
                ["durationFrames"] = written.Manifest.Timeline?.DurationFrames ?? 0,
                ["framesPerSecond"] = written.Manifest.Timeline?.FramesPerSecond ?? 0,
            },
            ["layerIds"] = new JsonArray(result.LayerIds
                .Select(id => (JsonNode?)JsonValue.Create(ProjectValidator.Uuid(id))).ToArray()),
            ["saved"] = save,
            ["projectPath"] = project,
            ["note"] = save
                ? "Saved with the package tools' digest guard. Reopen the project in the editor if it is open with unsaved changes."
                : "Dry run: the overlay was authored and validated but nothing was written.",
        }.ToJsonString());
    }

    /// <summary>Reads a lyric file the caller named, refusing a folder, an oversized file and a missing one by name.</summary>
    private static void UseLyricsFile(string filePath, out string content, out bool useLrcReader)
    {
        string full = Path.GetFullPath(filePath);
        if (Directory.Exists(full)) throw new ArgumentException($"'{filePath}' is a folder, not a lyric file.");
        if (!File.Exists(full)) throw new ArgumentException($"No lyric file at {filePath}.");
        var info = new FileInfo(full);
        if (info.Length > MaxLyricsBytes)
            throw new ArgumentException($"'{filePath}' is {info.Length} bytes; lyric files must be at most "
                + $"{MaxLyricsBytes / (1024 * 1024)} MiB.");
        content = File.ReadAllText(full);
        string extension = Path.GetExtension(full);
        useLrcReader = extension.Equals(".lrc", StringComparison.OrdinalIgnoreCase)
            || !extension.Equals(".srt", StringComparison.OrdinalIgnoreCase)
            && !content.Contains("-->", StringComparison.Ordinal);
    }

    private static bool TryParseLyricStyle(string text, out LyricStylePreset style)
    {
        foreach (var candidate in Enum.GetValues<LyricStylePreset>())
        {
            if (!string.Equals(candidate.ToString(), text, StringComparison.OrdinalIgnoreCase)) continue;
            style = candidate;
            return true;
        }
        style = LyricStylePreset.CinemaBilingual;
        return false;
    }

    private static string? ReadLyricsString(JsonObject arguments, string name)
    {
        if (arguments[name] is not { } node) return null;
        if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
        throw new ArgumentException($"'{name}' must be a string.");
    }

    private static double ReadLyricsNumber(JsonObject arguments, string name, double fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out double number) && double.IsFinite(number)) return number;
        throw new ArgumentException($"'{name}' must be a finite number.");
    }

    private static bool ReadLyricsFlag(JsonObject arguments, string name, bool fallback)
    {
        if (arguments[name] is not { } node) return fallback;
        if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
        throw new ArgumentException($"'{name}' must be a boolean.");
    }
}
