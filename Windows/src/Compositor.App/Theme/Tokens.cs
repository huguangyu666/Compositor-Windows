using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Compositor.App;

/// <summary>
/// Design tokens for the desktop shell.
///
/// The app is an instrument, so the chrome stays neutral: graphite surfaces, one blue
/// accent for "where am I / what is active", and hue only where it carries meaning
/// (clip type, pass/fail). Large surfaces are never saturated, so nothing tints the
/// picture being edited.
///
/// XAML consumes the same values through Theme/AppTheme.xaml (brush keys are named after
/// these members). Keep the two files in sync; use these members from code-behind instead
/// of literal Color(...) values.
/// </summary>
internal static class Tokens
{
    // Surfaces, darkest to lightest.
    public static readonly Color SurfaceWindow = Color.FromArgb(255, 0x12, 0x14, 0x17);
    public static readonly Color SurfacePanel = Color.FromArgb(255, 0x17, 0x1A, 0x1E);
    public static readonly Color SurfacePanelAlt = Color.FromArgb(255, 0x1B, 0x1E, 0x22);
    public static readonly Color SurfaceChrome = Color.FromArgb(255, 0x1E, 0x21, 0x25);
    public static readonly Color SurfaceInput = Color.FromArgb(255, 0x0F, 0x11, 0x14);
    public static readonly Color SurfaceHover = Color.FromArgb(255, 0x25, 0x29, 0x2E);
    public static readonly Color SurfaceActive = Color.FromArgb(255, 0x2C, 0x31, 0x37);
    public static readonly Color SurfaceOverlay = Color.FromArgb(244, 0x1E, 0x21, 0x25);

    // Edges.
    public static readonly Color BorderSubtle = Color.FromArgb(255, 0x24, 0x27, 0x2C);
    public static readonly Color BorderStrong = Color.FromArgb(255, 0x35, 0x39, 0x40);
    public static readonly Color BorderHairline = Color.FromArgb(64, 0xFF, 0xFF, 0xFF);

    // Canvas surround and rulers.
    public static readonly Color CanvasSurround = Color.FromArgb(255, 0x0A, 0x0B, 0x0D);
    public static readonly Color CanvasRuler = Color.FromArgb(255, 0x17, 0x1A, 0x1E);

    // Text.
    public static readonly Color TextPrimary = Color.FromArgb(255, 0xE6, 0xE8, 0xEA);
    public static readonly Color TextSecondary = Color.FromArgb(255, 0xA2, 0xA8, 0xAF);
    public static readonly Color TextTertiary = Color.FromArgb(255, 0x72, 0x78, 0x80);
    public static readonly Color TextDisabled = Color.FromArgb(255, 0x4C, 0x51, 0x58);
    public static readonly Color TextOnAccent = Color.FromArgb(255, 0xFF, 0xFF, 0xFF);

    // The single accent: brass. Active tool, playhead, selection, focus.
    public static readonly Color Accent = Color.FromArgb(255, 0x2D, 0x8C, 0xEB);
    public static readonly Color AccentHover = Color.FromArgb(255, 0x4F, 0xA1, 0xF0);
    public static readonly Color AccentPressed = Color.FromArgb(255, 0x1F, 0x6F, 0xBF);
    public static readonly Color AccentSoft = Color.FromArgb(255, 0x17, 0x25, 0x37);
    public static readonly Color AccentTint = Color.FromArgb(40, 0x2D, 0x8C, 0xEB);

    // Status.
    public static readonly Color Danger = Color.FromArgb(255, 0xCE, 0x5B, 0x4E);
    public static readonly Color Success = Color.FromArgb(255, 0x55, 0xA5, 0x75);
    public static readonly Color Info = Color.FromArgb(255, 0x5E, 0x93, 0xC4);

    // Clip types. Desaturated on purpose: they appear as a 3 px bar and a label, never as
    // a large fill.
    public static readonly Color ClipAudio = Color.FromArgb(255, 0x7A, 0xA3, 0x7F);
    public static readonly Color ClipMedia = Color.FromArgb(255, 0x7E, 0x93, 0xB8);
    public static readonly Color ClipWeb = Color.FromArgb(255, 0x93, 0x84, 0xB0);
    public static readonly Color ClipText = Color.FromArgb(255, 0xB3, 0x9A, 0x6E);
    public static readonly Color ClipAdjustment = Color.FromArgb(255, 0x7D, 0x8B, 0x9C);
    public static readonly Color ClipOther = Color.FromArgb(255, 0x8A, 0x90, 0x99);

    // AI / MCP activity. A muted violet marks "an agent is working here" and nothing else.
    public static readonly Color AiAccent = Color.FromArgb(255, 0x8A, 0x7B, 0xC8);
    public static readonly Color AiAccentSoft = Color.FromArgb(255, 0x22, 0x1E, 0x30);

    // Selector and crop handles sit on arbitrary artwork, so they stay pure white rather than
    // borrowing the text ramp (which is tuned for chrome, not for photographs).
    public static readonly Color SelectorHandle = Color.FromArgb(255, 0xFF, 0xFF, 0xFF);

    // Snapping guides.
    public static readonly Color SnapGuide = Color.FromArgb(255, 0xE8, 0xB4, 0x5E);

    // Type scale.
    public const double TypeCaption = 11;
    public const double TypeLabel = 12;
    public const double TypeBody = 13;
    public const double TypeTitle = 15;
    public const double TypeDisplay = 20;

    // Icon glyph sizes. UI icons come in three sizes; 28 is empty-state artwork only.
    public const double IconSmall = 12;
    public const double IconDefault = 14;
    public const double IconLarge = 16;
    public const double IconHero = 28;

    // Radii: near-square tool chrome, small rounding for panels and cards.
    public const double RadiusSmall = 2;
    public const double RadiusPanel = 3;
    public const double RadiusCard = 4;

    public static SolidColorBrush Brush(Color color) => new(color);

    public static Color WithAlpha(Color color, byte alpha) =>
        Color.FromArgb(alpha, color.R, color.G, color.B);
}
