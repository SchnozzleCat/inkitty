using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Fonts;

namespace Inkitty.App;

/// <summary>App builder setup shared by the desktop and browser hosts.</summary>
public static class InkittyAppBuilder
{
    /// <summary>Configures the app (fonts, logging); the host adds its platform.</summary>
    /// <param name="extraFallbacks">
    /// Fonts to try, after the bundled ones, for characters the requested font has no glyph for (e.g. an
    /// emoji font in the browser, which can't fall back to system fonts).
    /// </param>
    public static AppBuilder Configure(params FontFamily[] extraFallbacks) =>
        AppBuilder
            .Configure<App>()
            .WithInterFont()
            .ConfigureFonts(ConfigureFonts)
            .With(new FontManagerOptions { FontFallbacks = FontFallbacks(extraFallbacks) })
            .LogToTrace();

    /// <summary>Registers the bundled fonts (JetBrains Mono for the editor).</summary>
    public static void ConfigureFonts(FontManager fonts) =>
        fonts.AddFontCollection(
            new EmbeddedFontCollection(
                new Uri("fonts:Inkitty", UriKind.Absolute),
                new Uri("avares://Inkitty.App/Assets/Fonts/JetBrainsMono", UriKind.Absolute)
            )
        );

    /// <summary>
    /// Fonts tried for a character the requested font lacks, before the system fonts. Inter (the UI font)
    /// has no box drawing or block elements and few arrows and symbols; JetBrains Mono has most of them.
    /// This matters in the browser, which has no system fonts to fall back on.
    /// </summary>
    internal static FontFallback[] FontFallbacks(IEnumerable<FontFamily> extra) =>
        [
            new() { FontFamily = new FontFamily(Core.Settings.AppSettings.BundledMonoFont) },
            .. extra.Select(family => new FontFallback { FontFamily = family }),
        ];
}
