# Instrument design system

The Windows shell is a tool, so its chrome is built like an instrument panel: neutral
graphite surfaces, one accent for "where am I / what is active", and hue only where it
carries meaning (clip type, pass/fail). Large surfaces are never saturated, so the chrome
never tints the picture being edited.

This page is the contract for the palette, type scale, radii and the rules that keep them
consistent. It exists because the shell used to spend 96 distinct colors, 22 near-identical
grays, 19 font sizes and five corner radii, all written as literals at the point of use.

## Source of truth

| Layer | File | Used by |
| --- | --- | --- |
| Colors, type, radii, icon sizes | `src/Compositor.App/Theme/Tokens.cs` | code-behind (`Tokens.Accent`, `Tokens.TypeLabel`) |
| Brushes, Fluent overrides and toolbar styles | `src/Compositor.App/Theme/AppTheme.xaml` | shell XAML (`{StaticResource AccentBrush}`, `ToolbarButtonStyle`) and stock controls |

Both files carry the same values. Change them together; nothing else should hardcode a
color.

The dictionary is merged **after** `XamlControlsResources` in `App.xaml`, so it also
overrides the Fluent resource keys that stock controls read. That is what makes buttons,
number boxes, combo boxes, sliders, check boxes, menus and focus rings follow the tool
palette instead of the user's Windows accent color.

## Palette

### Surfaces (darkest to lightest)

| Token | Hex | Role |
| --- | --- | --- |
| `SurfaceWindow` | `#121417` | window, project tab strip, timeline body |
| `SurfacePanel` | `#171A1E` | docks: layers, media bin, clip inspector |
| `SurfacePanelAlt` | `#1B1E22` | clip bodies, raised list wells |
| `SurfaceChrome` | `#1E2125` | toolbars, headers, poster wells |
| `SurfaceInput` | `#0F1114` | text fields, number boxes, rulers |
| `SurfaceHover` | `#25292E` | hover fill |
| `SurfaceActive` | `#2C3137` | selected row, pressed tab |
| `SurfaceOverlay` | `#F41E2125` | floating panels, badges |
| `CanvasSurround` | `#0A0B0D` | behind the artboard |

### Edges

`BorderSubtle` `#24272C` (internal dividers), `BorderStrong` `#353940` (dock and toolbar
edges), `BorderHairline` `#40FFFFFF` (over imagery), `CanvasRuler` `#171A1E`.

### Text

`TextPrimary` `#E6E8EA`, `TextSecondary` `#A2A8AF`, `TextTertiary` `#727880`,
`TextDisabled` `#4C5158`, `TextOnAccent` `#FFFFFF`.

### Accent (one only)

`Accent` `#2D8CEB` (Photoshop-style blue), `AccentHover` `#4FA1F0`, `AccentPressed` `#1F6FBF`,
`AccentSoft` `#172537`, `AccentTint` `#282D8CEB`.

The accent marks: active tool, selected tab/mode, playhead, trim handles, selection and
transform outlines, snapping guides, focused input. It is also the fill of the **single
primary action** on screen (`Export MP4`). Nothing else may be filled with it.

### Status

`Danger` `#CE5B4E`, `Success` `#55A575`, `Info` `#5E93C4`. Use as text, icon or a 3 px
mark — never as a panel fill.

### Clip types

`ClipAudio` `#7AA37F`, `ClipMedia` `#7E93B8`, `ClipWeb` `#9384B0`, `ClipText` `#B39A6E`,
`ClipAdjustment` `#7D8B9C`, `ClipOther` `#8A9099`.

Desaturated on purpose. A clip body is neutral (`SurfacePanelAlt`, selected
`SurfaceActive`); the type color appears as a 3 px bar on the clip's leading edge, the track
icon, and the waveform ink. Never as a large fill.

### AI / MCP activity

`AiAccent` `#8A7BC8` and `AiAccentSoft` `#221E30` mark "an agent is working here" and
nothing else. They replace the old cyan/violet glow.

## Type scale

| Token | Size | Use |
| --- | --- | --- |
| `TypeCaption` | 11 | ruler ticks, status bar, secondary metadata |
| `TypeLabel` | 12 | field labels, list rows, buttons, panel tabs |
| `TypeBody` | 13 | primary text, headings, dialogs |
| `TypeTitle` | 15 | dialog and panel titles |
| `TypeDisplay` | 20 | rare display text |

XAML styles: `CaptionTextStyle`, `LabelTextStyle`, `BodyTextStyle`, `TitleTextStyle`,
`PanelHeaderTextStyle`. Icon glyph sizes: `IconSmall` 12, `IconDefault` 14, `IconLarge` 16,
`IconHero` 28 (empty-state artwork only).

## Radii

`RadiusSmall` 2 (inputs, buttons, chips), `RadiusPanel` 3 (panels, toolbars),
`RadiusCard` 4 (cards, floating panels, thumbnails). Pills (radius ≥ 12) are not part of
the language; the shell is nearly square.

## Shell behaviours that carry the language

- **Tabs and workspace modes are not filled.** A selected tab is a raised surface
  (`SurfaceActive`) with accent text; the accent fill belongs to the primary action only.
  `StyleEditingTab` in `MainWindow.EditingLayout.cs` is the single implementation.
- **The layers pane folds its appearance block.** Blend, opacity and locks collapse behind the
  chevron in the layers header (`MainWindow.LayersPanel.cs`), because the pane shares its
  height with the timeline. The state persists like other view preferences.
- **Media cards adapt to the dock.** `RefreshMediaTileLayout` sizes tiles from the bin width and
  the card gives its poster row the leftover height, so a narrow dock never clips the name. Cards
  carry a readable label: an import named after its asset id shows `音频 00:27` instead of a
  GUID (`LayerDisplayName`, `MediaDisplayName`).
- **Empty states share one pattern**: dashed drop zone or icon, one sentence of guidance, one
  primary action. Media bin, timeline and clip inspector all follow it.
- **Timeline clips are neutral bodies.** Type color is a 3 px leading bar, the track icon and the
  waveform ink. Selection is a surface change plus an accent outline.

- **The menu bar is a tool strip, not a Fluent menu.** Items are 12 px with 28 px rows
  (`MenuBarItem` properties), so the first band of chrome stays shallow.
- **The active tool is a quiet chip.** It uses `AccentSoftBrush` with accent text, so the
  current mode is obvious without competing with the canvas or the primary action.
- **The project bar sheds secondary controls before it clips.** Below 980 logical pixels the
  zoom action group collapses; the same commands remain available in the View menu.
- **A floating panel has exactly one accented action.** `ShowFloatingPanel` applies
  `AccentButtonStyle` to the confirm button and nothing else; cancel, third answers and the
  dismiss cross stay neutral.

Measured on the Team-cut project, same window and view:

| Metric | Before | After |
| --- | --- | --- |
| High-saturation share (S ≥ 0.4) of the timeline strip | 30.9 % | 1.8 % |
| High-saturation share of the chrome (artwork excluded) | 12.1 % | 1.1 % |
| Distinct colors / font sizes / corner radii in the shell | 96 / 19 / 5 | token set (see above) |
| Hardcoded color literals in production sources | 158 | 6 (documented content colors) |

## Rules

1. **No color literals** in shell code. Use `Tokens.*` from C# or `{StaticResource ...}`
   from XAML. Data that represents user content (gradient handles, color pickers, scope
   traces, sampled colors) is exempt and should say so in a comment.
2. **One solid accent per screen.** If two elements are filled with `Accent`, one of them
   is wrong: make the secondary one a tab (subtle surface + accent text) or an outline.
3. **Hue implies meaning.** If a color does not encode type or state, it is neutral gray.
4. **Selection is a surface change plus an accent mark** — not an accent fill.
5. **Clip color is a mark, not a fill**: 3 px bar, icon, waveform ink.
6. **Type offers five steps.** If a new size seems necessary, one of the five is wrong.
7. **Radii come in 2/3/4.** No per-widget rounding.
8. **Overflow must be designed**: lists scroll, labels truncate with an ellipsis and a
   tooltip, panels never clip a control in half.
9. **New stock control?** Check it under the new theme first; if it reads as "Windows
   settings", give it a `Style` in `AppTheme.xaml` rather than local setters.

## Verifying a change

Screen capture needs an active desktop session. Without one, the app can render itself:

```powershell
# Debug build only; renders the shell to PNGs and exits.
$env:COMPOSITOR_UI_SNAPSHOT = 'C:\temp\ui-shots'
$env:COMPOSITOR_UI_PROJECT = 'C:\path\to\project.comp'   # optional
.\src\Compositor.App\bin\x64\Debug\net9.0-windows10.0.19041.0\win-x64\Compositor.App.exe
```

Five states are written: `01-image-workspace.png`, `02-image-library.png` (design library
docked), `03-motion-workspace.png`, `04-motion-clip.png` (visual clip selected) and
`05-floating-panel.png` (the layer-effects sheet). Run it once without `COMPOSITOR_UI_PROJECT`
to capture the empty-document states.

`RenderTargetBitmap` captures XAML only, so the Win2D canvas comes out blank — check it on
screen. Animated glyphs do not composite into an offscreen render: a checked `CheckBox` draws the
fallback frame instead of the check mark. The snapshot writes `06-checkbox-states.txt` with the
controls’ real `AnimatedIcon.State` values (`NormalOn` means the control is checked and the
snapshot is lying), so a dash in a PNG is never mistaken for a state bug.

## Not yet converted

- Win2D-drawn canvas overlays that encode content (outlines, gradient handles, scope
  traces) keep their semantic colors by design.
- The foreground/background palette chips keep `White` / `Black` in XAML because they are
  overwritten with the live painting colors at startup; the selector and crop handles use
  `SelectorHandleBrush` (pure white) because they must read on arbitrary artwork, not on
  chrome.
- A handful of inline vector icons still carry a palette hex (`#FFE6E8EA`) inside the XAML
  string that builds them, because a `Viewbox` loaded through `XamlReader` cannot resolve
  theme resources.
- High-contrast and light themes: the shell is dark-only, matching the macOS app, which
  pins dark mode.
