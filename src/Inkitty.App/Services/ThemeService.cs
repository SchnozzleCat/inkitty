using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Inkitty.App.Theming;
using Inkitty.Core.Settings;

namespace Inkitty.App.Services;

/// <summary>
/// Applies the colour theme setting to the whole app: Avalonia's light/dark variant, the Fluent
/// palette (menus, buttons, lists), Dock's pane colours, Inkitty's own brushes and the editor.
/// </summary>
public sealed class ThemeService
{
    private readonly ISettingsStore _settings;
    private readonly ResourceDictionary _brushes = [];
    private bool _installed;

    public ThemeService(ISettingsStore settings)
    {
        _settings = settings;
        _settings.Changed += (_, s) =>
        {
            if (s.ColorTheme != Current?.Id || s.ColorTheme == ThemeCatalog.SystemId)
            {
                Apply(s.ColorTheme);
            }
        };
    }

    /// <summary>The theme in effect (resolved from "system" if needed).</summary>
    public ThemeDefinition? Current { get; private set; }

    /// <summary>Raised after a theme is applied; the editor re-installs its syntax colours.</summary>
    public event EventHandler<ThemeDefinition>? ThemeChanged;

    /// <summary>The theme for the current setting, resolving "system" via the OS colour scheme.</summary>
    public static ThemeDefinition Resolve(string? id)
    {
        if (ThemeCatalog.Find(id) is { } theme)
        {
            return theme;
        }

        var osDark =
            Application.Current?.PlatformSettings?.GetColorValues().ThemeVariant
            == Avalonia.Platform.PlatformThemeVariant.Dark;
        return osDark ? ThemeCatalog.DarkPlus : ThemeCatalog.LightPlus;
    }

    public void ApplyCurrent()
    {
        if (Application.Current?.PlatformSettings is { } platform && !_installed)
        {
            platform.ColorValuesChanged += (_, _) =>
            {
                if (ThemeCatalog.Find(_settings.Current.ColorTheme) is null)
                {
                    Apply(_settings.Current.ColorTheme);
                }
            };
        }

        Apply(_settings.Current.ColorTheme);
    }

    private void Apply(string id)
    {
        if (Application.Current is not { } app)
        {
            return;
        }

        var theme = Resolve(id);
        if (!_installed)
        {
            app.Resources.MergedDictionaries.Add(_brushes);
            _installed = true;
        }

        app.RequestedThemeVariant = theme.IsDark ? ThemeVariant.Dark : ThemeVariant.Light;
        ReplaceFluentPalette(app, theme);
        FillBrushes(theme);
        Current = theme;
        ThemeChanged?.Invoke(this, theme);
    }

    /// <summary>
    /// Fluent's palette colours don't notify on change, so a new <see cref="FluentTheme"/> replaces the old one.
    /// </summary>
    private static void ReplaceFluentPalette(Application app, ThemeDefinition theme)
    {
        var index = app.Styles.IndexOf(app.Styles.OfType<FluentTheme>().FirstOrDefault()!);
        var fluent = new FluentTheme();
        fluent.Palettes[theme.IsDark ? ThemeVariant.Dark : ThemeVariant.Light] = CreatePalette(
            theme
        );
        if (index >= 0)
        {
            app.Styles[index] = fluent;
        }
        else
        {
            app.Styles.Insert(0, fluent);
        }
    }

    private static ColorPaletteResources CreatePalette(ThemeDefinition theme)
    {
        var c = theme.Colors;
        var contrast = theme.IsDark ? Colors.White : Colors.Black;
        var opposite = theme.IsDark ? Colors.Black : Colors.White;
        return new ColorPaletteResources
        {
            Accent = c.Accent,
            RegionColor = c.Sidebar,
            AltHigh = c.Background,
            AltMediumHigh = ColorMath.WithAlpha(c.Background, 0xCC),
            AltMedium = ColorMath.WithAlpha(c.Background, 0x99),
            AltMediumLow = ColorMath.WithAlpha(c.Background, 0x66),
            AltLow = ColorMath.WithAlpha(c.Background, 0x33),
            BaseHigh = c.Foreground,
            BaseMediumHigh = ColorMath.WithAlpha(c.Foreground, 0xCC),
            BaseMedium = ColorMath.WithAlpha(c.Foreground, 0x99),
            BaseMediumLow = ColorMath.WithAlpha(c.Foreground, 0x66),
            BaseLow = ColorMath.WithAlpha(c.Foreground, 0x33),
            ChromeLow = c.Sidebar,
            ChromeMedium = c.Chrome,
            ChromeMediumLow = c.Menu,
            ChromeHigh = ColorMath.Mix(c.Chrome, contrast, 0.25),
            ChromeAltLow = ColorMath.Mix(c.Foreground, opposite, 0.1),
            ChromeDisabledHigh = ColorMath.Mix(c.Chrome, contrast, 0.1),
            ChromeDisabledLow = ColorMath.Mix(c.Foreground, c.Background, 0.45),
            ChromeGray = ColorMath.Mix(c.Foreground, c.Background, 0.4),
            ChromeWhite = theme.IsDark ? Colors.White : c.Background,
            ChromeBlackHigh = Colors.Black,
            ChromeBlackMedium = ColorMath.WithAlpha(Colors.Black, 0xCC),
            ChromeBlackMediumLow = ColorMath.WithAlpha(Colors.Black, 0x66),
            ChromeBlackLow = ColorMath.WithAlpha(Colors.Black, 0x33),
            ListLow = ColorMath.WithAlpha(contrast, 0x19),
            ListMedium = ColorMath.WithAlpha(contrast, 0x33),
            ErrorText = theme.IsDark ? Color.Parse("#FF6B6B") : Color.Parse("#C50500"),
        };
    }

    private static Color Syntax(ThemeDefinition theme, string scope, Color fallback) =>
        theme.SyntaxColor(scope) is { } color
            ? ColorMath.Over(color, theme.Colors.Background)
            : fallback;

    /// <summary>
    /// Brushes used by Dock and Inkitty's own styles. Each key keeps one brush instance whose colour is
    /// changed in place: Dock's presets alias these keys with <c>StaticResource</c> (e.g.
    /// DockSurfacePanelBrush → DockThemeBackgroundBrush), and those aliases hold on to the first brush
    /// they resolved, so replacing the brush would leave tool panes in the previous theme.
    /// </summary>
    private void FillBrushes(ThemeDefinition theme)
    {
        var c = theme.Colors;
        var contrast = theme.IsDark ? Colors.White : Colors.Black;
        var warm = theme.IsDark ? Color.Parse("#FFD54F") : Color.Parse("#F5B800");

        // Dock reads RegionColor (a Color, not a brush) for its pane backgrounds.
        _brushes["RegionColor"] = c.Sidebar;

        // Dock drop selectors (Styles/Inkitty.axaml): replaced per theme, they're only read via DynamicResource.
        foreach (var side in DockSelectorIcons.Sides)
        {
            _brushes[DockSelectorIcons.Key(side)] = DockSelectorIcons.Create(side, theme);
        }

        Dictionary<string, Color> brushes = new()
        {
            ["DockThemeBackgroundBrush"] = c.Sidebar,
            ["DockThemeControlBackgroundBrush"] = c.Background,
            ["DockThemeForegroundBrush"] = c.Foreground,
            ["DockThemeBorderLowBrush"] = ColorMath.Mix(c.Sidebar, contrast, 0.15),
            ["DockThemeAccentBrush"] = c.Accent,
            ["DockSurfaceWorkbenchBrush"] = c.Sidebar,
            ["DockApplicationAccentBrushLow"] = c.Accent,
            ["DockApplicationAccentBrushMed"] = ColorMath.Mix(c.Accent, Colors.White, 0.15),
            ["DockApplicationAccentBrushHigh"] = ColorMath.Mix(c.Accent, Colors.White, 0.3),
            ["DockApplicationAccentBrushIndicator"] = c.Accent,
            ["DockApplicationAccentForegroundBrush"] =
                ColorMath.Luminance(c.Accent) > 0.6 ? Colors.Black : Colors.White,

            ["InkittyEditorBackground"] = c.Background,
            ["InkittyChromeBackground"] = c.Chrome,
            ["InkittyPaneHeaderBackground"] = ColorMath.Mix(
                c.Sidebar,
                theme.IsDark ? Colors.Black : contrast,
                theme.IsDark ? 0.12 : 0.035
            ),
            ["InkittyPlayerBackground"] = c.Background,
            ["InkittyPlayerForeground"] = c.Foreground,
            ["InkittyMuted"] = ColorMath.Mix(c.Foreground, c.Background, 0.4),
            ["InkittyTagBackground"] = ColorMath.Mix(c.Background, contrast, 0.12),
            ["InkittyChoiceBackground"] = ColorMath.Mix(c.Background, contrast, 0.07),
            ["InkittyChoiceHover"] = ColorMath.Mix(c.Background, contrast, 0.14),
            ["InkittyInfoBar"] = ColorMath.Mix(c.Background, warm, theme.IsDark ? 0.22 : 0.3),
            ["InkittyNewHighlight"] = ColorMath.WithAlpha(warm, 0x33),
            ["InkittyPlayhead"] = c.Playhead,
            ["InkittyPlaythroughChoice"] = c.Choice,

            // Value colours (variables pane) taken from the theme's syntax colours, so they match the editor.
            ["InkittyValueNumber"] = Syntax(theme, "constant.numeric", c.Foreground),
            ["InkittyValueKeyword"] = Syntax(theme, "constant.language", c.Foreground),
            ["InkittyValueString"] = Syntax(theme, "string.quoted.double", c.Foreground),
            ["InkittyValueFunction"] = Syntax(theme, "entity.name.function", c.Foreground),

            // Completion list icons, in the colours the editor gives each kind of name.
            ["InkittySymbolFlow"] = Syntax(theme, "entity.name.function.knot.ink", c.Accent),
            ["InkittySymbolLabel"] = Syntax(theme, "entity.name.function.label.ink", c.Accent),
            ["InkittySymbolFunction"] = Syntax(theme, "entity.name.function.call.ink", c.Accent),
            ["InkittySymbolVariable"] = Syntax(theme, "variable.other.ink", c.Accent),
            ["InkittySymbolParameter"] = Syntax(theme, "variable.parameter.ink", c.Accent),
            ["InkittySymbolList"] = Syntax(theme, "variable.other.enummember.ink", c.Accent),
            // The grammar gives CONST names the variable scope (it can't tell them apart where they're used).
            ["InkittySymbolConstant"] = Syntax(theme, "variable.other.ink", c.Accent),
            ["InkittySymbolKeyword"] = Syntax(theme, "keyword.control.flow.divert.ink", c.Accent),
        };

        foreach (var (key, color) in brushes)
        {
            if (_brushes.TryGetValue(key, out var existing) && existing is SolidColorBrush brush)
            {
                brush.Color = color;
            }
            else
            {
                _brushes[key] = new SolidColorBrush(color);
            }
        }
    }
}
