using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Inkitty.Core.Completion;
using Path = Avalonia.Controls.Shapes.Path;

namespace Inkitty.App.Controls.InkEditor;

/// <summary>
/// Icons for the kinds of name in the completion list: VS Code's Codicons (bundled unchanged in
/// <c>Assets/Icons/Codicons</c>, CC BY 4.0), filled in the colour the editor gives that kind of name.
/// </summary>
internal static partial class CompletionIcons
{
    private static readonly Dictionary<CompletionKind, (string Icon, string Brush)> Icons = new()
    {
        [CompletionKind.Knot] = ("book", "InkittySymbolFlow"),
        [CompletionKind.Stitch] = ("bookmark", "InkittySymbolFlow"),
        [CompletionKind.Label] = ("tag", "InkittySymbolLabel"),
        [CompletionKind.Function] = ("symbol-method", "InkittySymbolFunction"),
        [CompletionKind.BuiltInFunction] = ("package", "InkittySymbolFunction"),
        [CompletionKind.External] = ("link-external", "InkittySymbolFunction"),
        [CompletionKind.Variable] = ("symbol-variable", "InkittySymbolVariable"),
        [CompletionKind.Temporary] = ("symbol-field", "InkittySymbolVariable"),
        [CompletionKind.Parameter] = ("symbol-parameter", "InkittySymbolParameter"),
        [CompletionKind.Constant] = ("symbol-constant", "InkittySymbolConstant"),
        [CompletionKind.List] = ("symbol-enum", "InkittySymbolList"),
        [CompletionKind.ListItem] = ("symbol-enum-member", "InkittySymbolList"),
        [CompletionKind.Keyword] = ("symbol-keyword", "InkittySymbolKeyword"),
    };

    private static readonly Dictionary<CompletionKind, Geometry[]> Geometries = [];

    /// <summary>One <c>&lt;path&gt;</c> of an SVG: its data, and whether it fills even-odd.</summary>
    [GeneratedRegex(@"<path\b(?<attrs>[^>]*)>")]
    private static partial Regex PathElement();

    [GeneratedRegex(@"\sd=""(?<d>[^""]*)""")]
    private static partial Regex PathData();

    /// <summary>The resource key of the brush an icon is drawn with (exposed for tests).</summary>
    internal static string BrushKey(CompletionKind kind) => Icons[kind].Brush;

    /// <summary>The icon's paths, on Codicons' 16x16 grid (exposed for tests).</summary>
    internal static Geometry[] GeometryOf(CompletionKind kind)
    {
        if (!Geometries.TryGetValue(kind, out var geometry))
        {
            geometry = Load(Icons[kind].Icon);
            Geometries[kind] = geometry;
        }

        return geometry;
    }

    public static Control Create(CompletionKind kind)
    {
        // One Path per SVG path, so each keeps its own fill rule.
        var icon = new Grid
        {
            Width = 16,
            Height = 16,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Avalonia.Thickness(0, 0, 6, 0),
        };
        foreach (var geometry in GeometryOf(kind))
        {
            var path = new Path
            {
                Data = geometry,
                Stretch = Stretch.None,
                Fill = Brushes.Gray,
            };

            // Follows theme changes; the popup's logical parent is the window, so app resources resolve.
            path.Bind(Shape.FillProperty, path.GetResourceObservable(BrushKey(kind)));
            icon.Children.Add(path);
        }

        return icon;
    }

    private static Geometry[] Load(string icon)
    {
        using var stream = AssetLoader.Open(
            new Uri($"avares://Inkitty.App/Assets/Icons/Codicons/{icon}.svg")
        );
        using var reader = new StreamReader(stream);
        var svg = reader.ReadToEnd();

        List<Geometry> paths = [];
        foreach (Match element in PathElement().Matches(svg))
        {
            var attrs = element.Groups["attrs"].Value;
            if (PathData().Match(attrs) is not { Success: true } data)
            {
                continue;
            }

            // Codicons mark paths that need even-odd filling (holes); StreamGeometry takes that as an F0 prefix.
            var evenOdd = attrs.Contains("evenodd", StringComparison.Ordinal);
            paths.Add(StreamGeometry.Parse((evenOdd ? "F0 " : "F1 ") + data.Groups["d"].Value));
        }

        return [.. paths];
    }
}
