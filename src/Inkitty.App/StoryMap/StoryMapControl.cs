using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Inkitty.App.Theming;
using Inkitty.Core.StoryMap;

namespace Inkitty.App.StoryMap;

/// <summary>
/// Draws a <see cref="StoryGraph"/> as a flow chart and overlays the current playthrough: visited knots
/// are filled, the path taken is drawn in the accent colour, and the current knot is highlighted.
/// Wheel zooms, drag pans, clicking a knot raises <see cref="NodeActivated"/>.
/// </summary>
/// <remarks>
/// The map is drawn once onto an inner layer in map coordinates, and redrawn only when what it shows
/// changes (layout, progress, hover, theme). Panning and zooming just move and scale that layer, which
/// the compositor does without running any of this code: in the browser, where .NET is interpreted,
/// redrawing a large story on every mouse move made dragging lag.
/// </remarks>
#pragma warning disable CA1001 // the CTS is disposed when the control leaves the visual tree; controls aren't IDisposable
public sealed class StoryMapControl : Control
#pragma warning restore CA1001
{
    public static readonly StyledProperty<StoryGraph?> GraphProperty = AvaloniaProperty.Register<
        StoryMapControl,
        StoryGraph?
    >(nameof(Graph));

    public static readonly StyledProperty<StoryProgress?> ProgressProperty =
        AvaloniaProperty.Register<StoryMapControl, StoryProgress?>(nameof(Progress));

    /// <summary>Keep the current knot in view as the story moves.</summary>
    public static readonly StyledProperty<bool> FollowCurrentProperty = AvaloniaProperty.Register<
        StoryMapControl,
        bool
    >(nameof(FollowCurrent), true);

    private const double MinZoom = 0.15;

    /// <summary>Below this the text is too small to read, so the automatic view zooms in and centres on the current knot instead.</summary>
    private const double ReadableZoom = 0.8;
    private const double MaxZoom = 3;
    private const double NodeFontSize = 12.5;
    private const double SubtitleFontSize = 10;
    private const double EffectFontSize = 10;

    /// <summary>Space between a node's title and its list of effects, which is split off by a line.</summary>
    private const double EffectsGap = 7;

    /// <summary>Left and right padding of the effects (titles are centred, effects read from the left).</summary>
    private const double EffectsPadding = 10;

    private static readonly Typeface EffectTypeface = new(
        new FontFamily(Inkitty.Core.Settings.AppSettings.BundledMonoFont)
    );
    private const double LabelFontSize = 10.5;

    private StoryMapLayout _layout = StoryMapLayout.Empty;
    private CancellationTokenSource? _layoutCts;
    private Vector _offset;
    private double _zoom = 1;

    /// <summary>Until the user pans or zooms, the map keeps fitting itself to the view.</summary>
    private bool _userMoved;
    private Point? _dragStart;
    private Vector _dragOffset;
    private bool _dragged;
    private string? _hover;
    private MapEdge? _hoverEdge;

    /// <summary>The highlight for the current hover and layout; recomputed only when either changes.</summary>
    private (
        string? Node,
        MapEdge? Edge,
        StoryMapLayout Layout,
        IReadOnlySet<MapEdge>? Edges,
        HashSet<string> Nodes
    )? _highlight;
    private readonly MapLayer _map;

    /// <summary>
    /// Holds <see cref="_map"/> and carries the pan/zoom transform. A control redraws when its own transform
    /// changes, so the transform sits on this empty parent: moving it leaves the map's drawing untouched.
    /// </summary>
    private readonly Panel _viewport = new() { RenderTransformOrigin = RelativePoint.TopLeft };

    static StoryMapControl()
    {
        FocusableProperty.OverrideDefaultValue<StoryMapControl>(true);
        ClipToBoundsProperty.OverrideDefaultValue<StoryMapControl>(true);
    }

    public StoryMapControl()
    {
        _map = new MapLayer(this);
        _viewport.Children.Add(_map);
        VisualChildren.Add(_viewport);
        ActualThemeVariantChanged += (_, _) => RedrawAll();
        ResourcesChanged += (_, _) => RedrawAll(); // theme colours
        ApplyView();
    }

    /// <summary>The map's contents, drawn in map coordinates; <see cref="ApplyView"/> places it in the view.</summary>
    private sealed class MapLayer(StoryMapControl owner) : Control
    {
        public override void Render(DrawingContext context) => owner.DrawMap(context);
    }

    /// <summary>Moves and scales the map layer to the current pan and zoom (no redraw).</summary>
    private void ApplyView()
    {
        _viewport.RenderTransform = new MatrixTransform(
            Matrix.CreateScale(_zoom, _zoom) * Matrix.CreateTranslation(_offset)
        );
    }

    /// <summary>Redraws the map's contents (what it shows changed, not where).</summary>
    private void RedrawMap() => _map.InvalidateVisual();

    /// <summary>Redraws the background and the map (the colours changed).</summary>
    private void RedrawAll()
    {
        InvalidateVisual();
        RedrawMap();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _viewport.Measure(_layout.Size);
        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _viewport.Arrange(new Rect(_layout.Size));
        return finalSize;
    }

    public StoryGraph? Graph
    {
        get => GetValue(GraphProperty);
        set => SetValue(GraphProperty, value);
    }

    public StoryProgress? Progress
    {
        get => GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public bool FollowCurrent
    {
        get => GetValue(FollowCurrentProperty);
        set => SetValue(FollowCurrentProperty, value);
    }

    /// <summary>The current layout (exposed for tests).</summary>
    public StoryMapLayout MapLayout => _layout;

    public double Zoom => _zoom;

    /// <summary>Raised when the user clicks a knot or stitch.</summary>
    public event EventHandler<string>? NodeActivated;

    /// <summary>Raised when a new layout has been applied.</summary>
    public event EventHandler? MapLayoutUpdated;

    public void ZoomBy(double factor) =>
        ZoomAt(new Point(Bounds.Width / 2, Bounds.Height / 2), factor);

    /// <summary>Scales and centres the whole map in the view (and keeps doing so as the view resizes).</summary>
    public void FitToView()
    {
        _userMoved = false;
        if (_layout.Nodes.Count == 0 || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        _zoom = Math.Clamp(
            Math.Min(Bounds.Width / _layout.Size.Width, Bounds.Height / _layout.Size.Height),
            MinZoom,
            1.25
        );
        _offset = new Vector(
            (Bounds.Width - _layout.Size.Width * _zoom) / 2,
            (Bounds.Height - _layout.Size.Height * _zoom) / 2
        );
        ApplyView();
    }

    /// <summary>
    /// The view before the user pans or zooms: the whole map if it's readable at that size, otherwise
    /// a readable zoom centred on the current knot.
    /// </summary>
    private void AutoView()
    {
        if (_layout.Nodes.Count == 0 || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        var fit = Math.Min(Bounds.Width / _layout.Size.Width, Bounds.Height / _layout.Size.Height);
        if (fit >= ReadableZoom)
        {
            FitToView();
            return;
        }

        _zoom = ReadableZoom;
        CenterOn(Progress?.CurrentNode ?? StoryGraph.StartId);
    }

    /// <summary>Scrolls a node into the middle of the view.</summary>
    public void CenterOn(string id)
    {
        if (_layout.Find(id) is not { } node)
        {
            return;
        }

        _offset = new Vector(
            Bounds.Width / 2 - node.Bounds.Center.X * _zoom,
            Bounds.Height / 2 - node.Bounds.Center.Y * _zoom
        );
        ApplyView();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == GraphProperty)
        {
            RequestLayout();
        }
        else if (change.Property == ProgressProperty)
        {
            RedrawMap();
            if (FollowCurrent)
            {
                BringCurrentIntoView();
            }
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (!_userMoved)
        {
            AutoView();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        RequestLayout(); // a layout cancelled by detaching (the pane moving) is started again; no-op if current
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _layoutCts?.Cancel();
        _layoutCts?.Dispose();
        _layoutCts = null;
    }

    private void RequestLayout()
    {
        var graph = Graph ?? StoryGraph.Empty;
        // A newer graph always wins over one still being laid out. Without this, a graph that briefly goes
        // away and comes back (the map pane moving between windows rebinds it) left the "no graph" layout
        // running, and it replaced the map with an empty one.
        _layoutCts?.Cancel();
        _layoutCts?.Dispose();
        _layoutCts = null;
        if (graph.StructureKey == _layout.StructureKey)
        {
            return; // same shape (e.g. text edits): keep the layout and the view
        }

        var cts = _layoutCts = new CancellationTokenSource();
        var sizes = Measure(graph);
        _ = Task.Run(() =>
        {
            StoryMapLayout layout;
            try
            {
                layout = StoryMapLayoutEngine.Compute(graph, sizes, cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
                when (ex
                        is InvalidOperationException
                            or ArgumentException
                            or NullReferenceException
                            or IndexOutOfRangeException
                )
            {
                System.Diagnostics.Trace.TraceWarning($"Story map layout failed: {ex}");
                return;
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (cts.IsCancellationRequested)
                {
                    return;
                }

                // Keep whatever the user was looking at in place, if it still exists.
                var anchor = _hover ?? Progress?.CurrentNode;
                var before = _layout.Find(anchor)?.Bounds.Center;
                _layout = layout;
                if (!_userMoved)
                {
                    AutoView();
                }
                else if (before is { } b && layout.Find(anchor)?.Bounds.Center is { } a)
                {
                    _offset += (b - a) * _zoom;
                }

                if (FollowCurrent)
                {
                    BringCurrentIntoView();
                }

                ApplyView();
                InvalidateMeasure(); // the layer takes the new map's size
                RedrawMap();
                MapLayoutUpdated?.Invoke(this, EventArgs.Empty);
            });
        });
    }

    private void BringCurrentIntoView()
    {
        if (
            Progress?.CurrentNode is not { } id
            || _layout.Find(id) is not { } node
            || Bounds.Width <= 0
        )
        {
            return;
        }

        var onScreen = new Rect(node.Bounds.Position * _zoom + _offset, node.Bounds.Size * _zoom);
        if (!new Rect(Bounds.Size).Deflate(24).Contains(onScreen))
        {
            CenterOn(id);
        }
    }

    private static StoryMapLayoutEngine.Measurements Measure(StoryGraph graph)
    {
        Dictionary<string, Size> nodes = [];
        foreach (var node in graph.Nodes)
        {
            var title = StoryMapLayoutEngine.IsBlank(node)
                ? null
                : Text(
                    StoryMapLayoutEngine.TitleOf(node),
                    NodeFontSize,
                    FontWeight.SemiBold,
                    Brushes.Black
                );
            var width = title?.Width ?? 0;
            var height = title?.Height ?? 0;
            if (StoryMapLayoutEngine.SubtitleOf(node) is { } subtitle)
            {
                var sub = Text(subtitle, SubtitleFontSize, FontWeight.Normal, Brushes.Black);
                width = Math.Max(width, sub.Width);
                height += sub.Height;
            }

            var sidePadding = node.Kind == StoryNodeKind.Choice ? 24 + 2 * ChoicePoint : 24;
            if (StoryMapLayoutEngine.EffectsOf(node) is { } effects)
            {
                var list = EffectsText(effects, Brushes.Black);
                width = Math.Max(width, list.Width + 2 * EffectsPadding - 24);
                height += (height > 0 ? EffectsGap : 0) + list.Height;
            }

            nodes[node.Id] = new Size(Math.Max(56, width + sidePadding), height + 14);
        }

        Dictionary<string, Size> labels = [];
        foreach (var edge in graph.Edges)
        {
            if (StoryMapLayoutEngine.LabelKey(edge) is not { } key || labels.ContainsKey(key))
            {
                continue;
            }

            var (condition, choice) = LabelLines(
                edge.Condition,
                edge.Label,
                Brushes.Black,
                Brushes.Black,
                FontWeight.SemiBold
            );
            labels[key] = new Size(
                Math.Max(condition?.Width ?? 0, choice?.Width ?? 0) + 8,
                (condition?.Height ?? 0) + (choice?.Height ?? 0) + 2
            );
        }

        return new(nodes, labels);
    }

    // ---- rendering ----

    private sealed record Palette(
        IBrush Background,
        IBrush Text,
        IBrush Muted,
        Color Accent,
        IBrush NodeFill,
        IPen NodeBorder,
        IPen Edge,
        IPen PathEdge,
        IPen HighlightEdge,
        IPen HighlightPathEdge,
        IPen FaintEdge,
        IPen FaintPathEdge,
        IBrush LabelBackground,
        IBrush Condition
    );

    private Palette CurrentPalette()
    {
        Color Find(string key, Color fallback) =>
            this.TryFindResource(key, ActualThemeVariant, out var value) switch
            {
                true when value is Color c => c,
                true when value is ISolidColorBrush b => b.Color,
                _ => fallback,
            };

        var background = Find("InkittyEditorBackground", Colors.White);
        var text = Find("SystemControlForegroundBaseHighBrush", Colors.Black);
        var accent = Find("SystemAccentColor", Color.FromRgb(0x00, 0x78, 0xD4));
        var dark = ColorMath.Luminance(background) < 0.5;
        var muted = ColorMath.Mix(text, background, 0.55);
        var edge = new Pen(new SolidColorBrush(ColorMath.Mix(text, background, 0.6)), 1.1);
        var pathEdge = new Pen(new SolidColorBrush(accent), 2.4);
        return new Palette(
            new SolidColorBrush(background),
            new SolidColorBrush(text),
            new SolidColorBrush(muted),
            accent,
            new SolidColorBrush(
                ColorMath.Mix(background, dark ? Colors.White : Colors.Black, 0.05)
            ),
            new Pen(new SolidColorBrush(ColorMath.Mix(text, background, 0.7)), 1),
            edge,
            pathEdge,
            new Pen(new SolidColorBrush(text), edge.Thickness + HighlightExtraThickness),
            new Pen(pathEdge.Brush, pathEdge.Thickness + HighlightExtraThickness),
            Faint(edge),
            Faint(pathEdge),
            new SolidColorBrush(background, 0.85),
            new SolidColorBrush(Find("InkittyValueKeyword", accent))
        );
    }

    private const double HighlightExtraThickness = 0.8;

    // Auto-entered stitches: thinner, and translucent on top of whatever opacity the colour already has.
    private static Pen Faint(Pen pen) =>
        new(
            pen.Brush is ISolidColorBrush solid
                ? new SolidColorBrush(solid.Color, solid.Opacity * FaintOpacity)
                : pen.Brush,
            pen.Thickness * 0.75
        );

    /// <summary>How many times the map's nodes and edges have been drawn (exposed for tests).</summary>
    internal int MapDrawCount { get; private set; }

    /// <summary>The background (also makes the whole control take pointer input); the map is a layer above it.</summary>
    public override void Render(DrawingContext context) =>
        context.FillRectangle(CurrentPalette().Background, new Rect(Bounds.Size));

    /// <summary>Draws the map's contents in map coordinates (the layer's transform places them).</summary>
    private void DrawMap(DrawingContext context)
    {
        MapDrawCount++;
        if (_layout.Nodes.Count == 0)
        {
            return;
        }

        var palette = CurrentPalette();
        var progress = Progress ?? StoryProgress.Empty;

        // Hovering a tunnel (or one of its edges) picks out its calls and where each caller carries on.
        var (highlight, highlightedNodes) = Highlight();

        // Edges the story didn't take first, then the path on top, then the highlight.
        foreach (
            var edge in _layout
                .Edges.OrderBy(e => highlight?.Contains(e) == true)
                .ThenBy(e => progress.TookEdge(e.From, e.To, e.ViaKey))
        )
        {
            var lit = highlight?.Contains(edge) == true;
            using (PushDimmed(context, highlight is not null && !lit))
            {
                DrawEdge(
                    context,
                    edge,
                    progress.TookEdge(edge.From, edge.To, edge.ViaKey),
                    palette,
                    lit
                );
            }
        }

        foreach (var node in _layout.Nodes)
        {
            using (
                PushDimmed(context, highlight is not null && !highlightedNodes.Contains(node.Id))
            )
            {
                DrawNode(context, node, progress, palette);
            }
        }
    }

    private const double DimmedOpacity = 0.25;

    /// <summary>Fades what's drawn until disposed, if <paramref name="dimmed"/>; otherwise does nothing.</summary>
    private static DrawingContext.PushedState? PushDimmed(DrawingContext context, bool dimmed) =>
        dimmed ? context.PushOpacity(DimmedOpacity) : null;

    /// <summary>The edges picked out by what's under the pointer, or null for no highlight; exposed for tests.</summary>
    internal IReadOnlySet<MapEdge>? HighlightedEdges() => Highlight().Edges;

    /// <summary>The highlighted edges and the nodes they touch, cached until the hover or layout changes.</summary>
    private (IReadOnlySet<MapEdge>? Edges, HashSet<string> Nodes) Highlight()
    {
        if (
            _highlight is not { } cached
            || cached.Node != _hover
            || cached.Edge != _hoverEdge
            || cached.Layout != _layout
        )
        {
            var edges =
                _hoverEdge is { } edge ? TunnelGroup(_layout.Edges, edge)
                : _hover is { } node ? TunnelEdges(_layout.Edges, node)
                : null;
            HashSet<string> nodes = edges is null
                ? []
                : [.. edges.SelectMany(e => (string[])[e.From, e.To, .. e.Via ?? []])];
            cached = (_hover, _hoverEdge, _layout, edges, nodes);
            _highlight = cached;
        }

        return (cached.Edges, cached.Nodes);
    }

    /// <summary>
    /// Every call into a tunnel, what each caller does after it, and its <c>->-></c> exits; null if it
    /// isn't one. Any of its exit nodes picks the tunnel out too.
    /// </summary>
    internal static IReadOnlySet<MapEdge>? TunnelEdges(IEnumerable<MapEdge> edges, string tunnel)
    {
        tunnel = StoryGraph.TunnelOfExit(tunnel) ?? tunnel;
        HashSet<MapEdge> set =
        [
            .. edges.Where(e =>
                e.Tunnels.Contains(tunnel)
                || e.Kind == StoryEdgeKind.TunnelOnwards && OwnerIs(e.From, tunnel)
                || e.Kind == StoryEdgeKind.ExitTunnel && StoryGraph.TunnelOfExit(e.To) == tunnel
            ),
        ];
        return set.Any(e => e.Tunnels.Contains(tunnel)) ? set : null;
    }

    /// <summary>Whether a node is the knot/stitch <paramref name="flow"/>, or a choice or gather in it.</summary>
    private static bool OwnerIs(string node, string flow) =>
        node == flow
        || node.StartsWith(flow + "/", StringComparison.Ordinal)
        || node.StartsWith(flow + ".", StringComparison.Ordinal);

    /// <summary>
    /// The edges written on the same tunnel chain as <paramref name="edge"/> (<c>-> a -> b -> c</c>: the calls to
    /// a and b and the way on to c), or null if it isn't part of one. A <c>->-> target</c> picks out its tunnel's calls.
    /// </summary>
    /// <remarks>
    /// Edges don't record which line they were written on (and identical ones are merged), so a chain is
    /// recognised by its tunnels: chains from the same caller that start with the same tunnels, like
    /// <c>-> a -> b -> c</c> and <c>-> a -> d</c>, light up together, through the call to <c>a</c> they share.
    /// </remarks>
    internal static IReadOnlySet<MapEdge>? TunnelGroup(IReadOnlyList<MapEdge> edges, MapEdge edge)
    {
        if (edge.Kind is StoryEdgeKind.TunnelOnwards or StoryEdgeKind.ExitTunnel)
        {
            // The tunnel it leaves: the exit's, or the innermost one the edge starts in.
            var tunnel =
                edge.Kind == StoryEdgeKind.ExitTunnel
                    ? StoryGraph.TunnelOfExit(edge.To)
                    : edges
                        .SelectMany(e => e.Tunnels)
                        .Where(t => OwnerIs(edge.From, t))
                        .MaxBy(t => t.Length);
            return (tunnel is null ? null : TunnelEdges(edges, tunnel))
                ?? new HashSet<MapEdge> { edge };
        }

        var chain = edge.Tunnels.ToList();
        if (chain.Count == 0)
        {
            return null;
        }

        bool IsPrefix(List<string> shorter, List<string> longer) =>
            shorter.Count <= longer.Count && shorter.SequenceEqual(longer.Take(shorter.Count));
        return edges
            .Where(e =>
                e.From == edge.From
                && e.Tunnels.ToList() is { Count: > 0 } other
                && (IsPrefix(other, chain) || IsPrefix(chain, other))
            )
            .ToHashSet();
    }

    // Tunnel calls (and ->-> exits) are dotted, threads dash-dot, other conditional ways out dashed.
    // Auto-entered stitches aren't written by the author, so they're a faint solid line.
    // Dash lengths are in multiples of the pen's thickness.
    private static readonly IDashStyle Dashed = new Avalonia.Media.Immutable.ImmutableDashStyle(
        [4, 3],
        0
    );
    private static readonly IDashStyle DashDot = new Avalonia.Media.Immutable.ImmutableDashStyle(
        [6, 3, 1, 3],
        0
    );
    private static readonly IDashStyle Dotted = new Avalonia.Media.Immutable.ImmutableDashStyle(
        [0, 2.5],
        0
    );

    private const double FaintOpacity = 0.4;

    /// <summary>The dash pattern for an edge (null = solid); exposed for tests.</summary>
    internal static IDashStyle? DashFor(MapEdge edge) =>
        edge switch
        {
            {
                Kind: StoryEdgeKind.Tunnel
                    or StoryEdgeKind.TunnelOnwards
                    or StoryEdgeKind.ExitTunnel,
            } => Dotted,
            { Kind: StoryEdgeKind.Thread } => DashDot,
            { IsConditional: true } => Dashed,
            _ => null,
        };

    /// <summary>
    /// True for edges drawn faintly (a knot flowing into its first stitch, content running on into a
    /// gather): the author didn't write them; exposed for tests.
    /// </summary>
    internal static bool IsFaint(MapEdge edge) =>
        edge.Kind is StoryEdgeKind.Auto or StoryEdgeKind.FallThrough;

    private static void DrawEdge(
        DrawingContext context,
        MapEdge edge,
        bool taken,
        Palette palette,
        bool highlighted = false
    )
    {
        var basePen = (IsFaint(edge), highlighted, taken) switch
        {
            (true, _, true) => palette.FaintPathEdge,
            (true, _, false) => palette.FaintEdge,
            (_, true, true) => palette.HighlightPathEdge,
            (_, true, false) => palette.HighlightEdge,
            (_, _, true) => palette.PathEdge,
            _ => palette.Edge,
        };

        // Round caps turn the zero-length dashes into dots.
        var dash = DashFor(edge);
        var pen = dash is null
            ? basePen
            : new Pen(
                basePen.Brush,
                basePen.Thickness,
                dash,
                lineCap: dash == Dotted ? PenLineCap.Round : PenLineCap.Flat
            );

        if (edge.Route.Count > 0)
        {
            // A stitch is only ever entered from its knot, so the faint line needs no direction. Running on
            // into a gather does.
            var arrowhead = edge.Kind != StoryEdgeKind.Auto;
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(edge.Route[0].Start, false);
                foreach (var segment in edge.Route)
                {
                    switch (segment)
                    {
                        case MapBezier b:
                            g.CubicBezierTo(b.Control1, b.Control2, b.End);
                            break;
                        default:
                            g.LineTo(segment.End);
                            break;
                    }
                }

                // The route stops where the arrowhead starts (the layout leaves room for it), so the line
                // doesn't run on under it: where a translucent line and arrowhead overlap, they'd show darker.
                if (!arrowhead)
                {
                    g.LineTo(edge.ArrowTip);
                }

                g.EndFigure(false);
            }

            context.DrawGeometry(null, pen, geometry);

            if (arrowhead)
            {
                DrawArrowhead(context, edge.Route[^1].End, edge.ArrowTip, basePen.Brush!);
            }
        }

        if (
            edge.LabelCenter is { } center
            && (edge.Label is not null || edge.Condition is not null)
        )
        {
            var (condition, choice) = LabelLines(
                edge.Condition,
                edge.Label,
                palette.Condition,
                taken ? palette.Text : palette.Muted,
                taken ? FontWeight.SemiBold : FontWeight.Normal
            );
            var width = Math.Max(condition?.Width ?? 0, choice?.Width ?? 0);
            var height = (condition?.Height ?? 0) + (choice?.Height ?? 0);
            var box = new Rect(center.X - width / 2, center.Y - height / 2, width, height);
            context.FillRectangle(palette.LabelBackground, box.Inflate(new Thickness(3, 0)), 3);

            // The condition sits above the choice text, both centred.
            var y = box.Top;
            foreach (var line in (IEnumerable<FormattedText?>)[condition, choice])
            {
                if (line is not null)
                {
                    context.DrawText(line, new Point(center.X - line.Width / 2, y));
                    y += line.Height;
                }
            }
        }
    }

    /// <summary>A label's lines: the condition in a monospace code colour, then the choice text.</summary>
    private static (FormattedText? Condition, FormattedText? Choice) LabelLines(
        string? condition,
        string? choice,
        IBrush conditionBrush,
        IBrush choiceBrush,
        FontWeight choiceWeight
    ) =>
        (
            condition is null
                ? null
                : new FormattedText(
                    condition,
                    System.Globalization.CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    ConditionTypeface,
                    LabelFontSize - 0.5,
                    conditionBrush
                ),
            choice is null ? null : Text(choice, LabelFontSize, choiceWeight, choiceBrush)
        );

    private static readonly Typeface ConditionTypeface = new(
        new FontFamily(Inkitty.Core.Settings.AppSettings.DefaultEditorFont)
    );

    private static void DrawArrowhead(DrawingContext context, Point from, Point tip, IBrush brush)
    {
        var direction = tip - from;
        var length = Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y);
        if (length < 0.01)
        {
            return;
        }

        var unit = direction / length;
        var normal = new Vector(-unit.Y, unit.X);
        var back = tip - unit * 7;
        var arrow = new StreamGeometry();
        using (var g = arrow.Open())
        {
            g.BeginFigure(tip, true);
            g.LineTo(back + normal * 3.5);
            g.LineTo(back - normal * 3.5);
            g.EndFigure(true);
        }

        context.DrawGeometry(brush, null, arrow);
    }

    private void DrawNode(
        DrawingContext context,
        MapNode node,
        StoryProgress progress,
        Palette palette
    )
    {
        var isCurrent =
            progress.CurrentNode == node.Id
            && !(progress.HasEnded && node.Kind != StoryNodeKind.End);
        var visits = progress.VisitCount(node.Id);
        var visited = visits > 0 || progress.WasVisited(node.Id);
        var radius = node.Kind
            is StoryNodeKind.Start
                or StoryNodeKind.End
                or StoryNodeKind.TunnelExit
            ? node.Bounds.Height / 2
            : 6;

        IBrush fill;
        IPen border;
        IBrush text;
        if (isCurrent)
        {
            // Soft halo, then a solid accent box.
            DrawNodeShape(
                context,
                node.Kind,
                new SolidColorBrush(palette.Accent, 0.25),
                null,
                node.Bounds.Inflate(5),
                radius + 5
            );
            fill = new SolidColorBrush(palette.Accent);
            border = new Pen(new SolidColorBrush(palette.Accent), 1.5);
            text = ColorMath.Luminance(palette.Accent) > 0.6 ? Brushes.Black : Brushes.White;
        }
        else if (visited)
        {
            fill = new SolidColorBrush(
                ColorMath.Mix(((ISolidColorBrush)palette.Background).Color, palette.Accent, 0.22)
            );
            border = new Pen(new SolidColorBrush(palette.Accent), 1.5);
            text = palette.Text;
        }
        else
        {
            fill = palette.NodeFill;
            border = palette.NodeBorder;
            text = palette.Muted;
        }

        if (_hover == node.Id)
        {
            border = new Pen(border.Brush, border.Thickness + 1);
        }

        DrawNodeShape(context, node.Kind, fill, border, node.Bounds, radius);

        // A blank gather has no title, just its knot or stitch (and its effects, if any).
        var title =
            node.Title.Length > 0
                ? Text(node.Title, NodeFontSize, FontWeight.SemiBold, text)
                : null;
        var subtitle = node.Subtitle is { } s
            ? Text(s, SubtitleFontSize, FontWeight.Normal, text)
            : null;
        var effects = node.Effects is { } list ? EffectsText(list, text) : null;
        var heading = (title?.Height ?? 0) + (subtitle?.Height ?? 0);
        var gap = heading > 0 ? EffectsGap : 0;
        var height = heading + (effects is null ? 0 : gap + effects.Height);
        var y = node.Bounds.Center.Y - height / 2;
        if (effects is not null)
        {
            var top = y + heading + gap / 2;
            var inset = node.Kind == StoryNodeKind.Choice ? ChoicePoint : 0;
            if (heading > 0)
            {
                var rule = new Pen(text, 0.5);
                using (context.PushOpacity(0.3))
                {
                    context.DrawLine(
                        rule,
                        new Point(node.Bounds.Left + inset + 4, top),
                        new Point(node.Bounds.Right - inset - 4, top)
                    );
                }
            }

            using (context.PushOpacity(0.85))
            {
                context.DrawText(
                    effects,
                    new Point(node.Bounds.Left + inset + EffectsPadding, top + gap / 2)
                );
            }
        }

        if (title is not null)
        {
            context.DrawText(title, new Point(node.Bounds.Center.X - title.Width / 2, y));
        }
        if (subtitle is not null)
        {
            using (context.PushOpacity(0.75))
            {
                context.DrawText(
                    subtitle,
                    new Point(node.Bounds.Center.X - subtitle.Width / 2, y + (title?.Height ?? 0))
                );
            }
        }

        if (visits > 1)
        {
            var badge = Text($"×{visits}", 9.5, FontWeight.Bold, Brushes.White);
            var badgeRect = new Rect(
                node.Bounds.Right - badge.Width - 2,
                node.Bounds.Top - badge.Height / 2 - 1,
                badge.Width + 8,
                badge.Height + 2
            );
            context.DrawRectangle(
                new SolidColorBrush(ColorMath.Mix(palette.Accent, Colors.Black, 0.2)),
                null,
                badgeRect,
                badgeRect.Height / 2,
                badgeRect.Height / 2
            );
            context.DrawText(badge, new Point(badgeRect.X + 4, badgeRect.Y + 1));
        }
    }

    /// <summary>Corner cut of a knot's octagon, which sets knots apart from stitches' rounded boxes.</summary>
    private const double KnotChamfer = 7;

    /// <summary>How far the spikes on a choice's sides stick out.</summary>
    private const double ChoicePoint = 6;

    /// <summary>Half the height of a choice's spikes where they meet the box.</summary>
    private const double ChoiceSpikeHalfHeight = 5;

    private static void DrawNodeShape(
        DrawingContext context,
        StoryNodeKind kind,
        IBrush? fill,
        IPen? border,
        Rect bounds,
        double radius
    )
    {
        switch (kind)
        {
            case StoryNodeKind.Knot:
                break;
            case StoryNodeKind.Choice:
                DrawChoiceShape(context, fill, border, bounds, radius);
                return;
            case StoryNodeKind.Gather:
                // Nearly square corners: a gather is a point in the flow, not a place of its own.
                context.DrawRectangle(fill, border, bounds, radius - 4, radius - 4);
                return;
            default:
                context.DrawRectangle(fill, border, bounds, radius, radius);
                return;
        }

        // The halo grows its radius by as much as it inflates the bounds; an outline offset by d around a
        // 45° cut needs the cut to grow by d·(√2 − 1) to stay parallel.
        var c = Math.Min(
            KnotChamfer + (radius - 6) * (Math.Sqrt(2) - 1),
            Math.Min(bounds.Width, bounds.Height) / 2
        );
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(bounds.Left + c, bounds.Top), true);
            g.LineTo(new Point(bounds.Right - c, bounds.Top));
            g.LineTo(new Point(bounds.Right, bounds.Top + c));
            g.LineTo(new Point(bounds.Right, bounds.Bottom - c));
            g.LineTo(new Point(bounds.Right - c, bounds.Bottom));
            g.LineTo(new Point(bounds.Left + c, bounds.Bottom));
            g.LineTo(new Point(bounds.Left, bounds.Bottom - c));
            g.LineTo(new Point(bounds.Left, bounds.Top + c));
            g.EndFigure(true);
        }
        context.DrawGeometry(fill, border, geometry);
    }

    /// <summary>
    /// A choice: a square-cornered box with a small spike on each side, like a toggle between ways on.
    /// The spikes sit inside <paramref name="bounds"/>, so the box itself is narrower by
    /// <see cref="ChoicePoint"/> each side.
    /// </summary>
    private static void DrawChoiceShape(
        DrawingContext context,
        IBrush? fill,
        IPen? border,
        Rect bounds,
        double radius
    )
    {
        // The halo inflates the bounds (and the radius) by the same amount: the spikes keep their length
        // and widen with it, so its outline stays the same distance off the node's.
        var grow = radius - 6;
        var spike = Math.Min(ChoicePoint, bounds.Width / 4);
        var half = Math.Min(ChoiceSpikeHalfHeight + grow, bounds.Height / 2);
        var (left, right) = (bounds.Left + spike, bounds.Right - spike);
        var middle = bounds.Center.Y;
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(left, bounds.Top), true);
            g.LineTo(new Point(right, bounds.Top));
            g.LineTo(new Point(right, middle - half));
            g.LineTo(new Point(bounds.Right, middle));
            g.LineTo(new Point(right, middle + half));
            g.LineTo(new Point(right, bounds.Bottom));
            g.LineTo(new Point(left, bounds.Bottom));
            g.LineTo(new Point(left, middle + half));
            g.LineTo(new Point(bounds.Left, middle));
            g.LineTo(new Point(left, middle - half));
            g.EndFigure(true);
        }

        context.DrawGeometry(fill, border, geometry);
    }

    /// <summary>A node's effects, one per line, in the editor's font: they're code.</summary>
    private static FormattedText EffectsText(IReadOnlyList<string> effects, IBrush brush) =>
        new(
            string.Join('\n', effects),
            System.Globalization.CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            EffectTypeface,
            EffectFontSize,
            brush
        );

    private static FormattedText Text(string text, double size, FontWeight weight, IBrush brush) =>
        new(
            text,
            System.Globalization.CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default, FontStyle.Normal, weight),
            size,
            brush
        );

    // ---- interaction ----

    private Point ToMap(Point view) =>
        new((view.X - _offset.X) / _zoom, (view.Y - _offset.Y) / _zoom);

    private void ZoomAt(Point view, double factor)
    {
        var zoom = Math.Clamp(_zoom * factor, MinZoom, MaxZoom);
        var anchor = ToMap(view);
        _zoom = zoom;
        _offset = new Vector(view.X - anchor.X * zoom, view.Y - anchor.Y * zoom);
        _userMoved = true;
        ApplyView();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (
            e.KeyModifiers.HasFlag(KeyModifiers.Control)
            || e.KeyModifiers.HasFlag(KeyModifiers.Meta)
            || Math.Abs(e.Delta.X) < 0.01
        )
        {
            ZoomAt(e.GetPosition(this), Math.Pow(1.15, e.Delta.Y));
        }
        else
        {
            _offset += new Vector(e.Delta.X, e.Delta.Y) * 40;
            _userMoved = true;
            ApplyView();
        }

        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        Focus();
        _dragStart = e.GetPosition(this);
        _dragOffset = _offset;
        _dragged = false;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var position = e.GetPosition(this);
        if (_dragStart is { } start)
        {
            var delta = position - start;
            if (_dragged || Math.Abs(delta.X) + Math.Abs(delta.Y) > 4)
            {
                if (!_dragged)
                {
                    _dragged = true;
                    Cursor = new Cursor(StandardCursorType.SizeAll);
                }

                _userMoved = true;
                _offset = _dragOffset + delta;
                ApplyView();
            }

            return;
        }

        var point = ToMap(position);
        var hover = _layout.HitTest(point)?.Id;
        var hoverEdge = hover is null ? HitTestTunnelEdge(point, EdgeHitTolerance / _zoom) : null;
        if (hover != _hover || hoverEdge != _hoverEdge)
        {
            _hover = hover;
            _hoverEdge = hoverEdge;
            Cursor = hover is null ? Cursor.Default : new Cursor(StandardCursorType.Hand);
            ToolTip.SetTip(
                this,
                hover is not null ? TooltipFor(hover)
                    : hoverEdge is not null ? TooltipFor(hoverEdge)
                    : null
            );
            RedrawMap();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragStart is null)
        {
            return;
        }

        _dragStart = null;
        e.Pointer.Capture(null);
        Cursor = _hover is null ? Cursor.Default : new Cursor(StandardCursorType.Hand);
        if (!_dragged && _layout.HitTest(ToMap(e.GetPosition(this))) is { } node)
        {
            NodeActivated?.Invoke(this, node.Id);
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);

        // Capturing the pointer to drag reports leaving the map; keep the hover (and the drawing) as it is.
        if (_dragStart is not null)
        {
            return;
        }

        if (_hover is not null || _hoverEdge is not null)
        {
            _hover = null;
            _hoverEdge = null;
            ToolTip.SetTip(this, null);
            RedrawMap();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.Key)
        {
            case Key.OemPlus or Key.Add:
                ZoomBy(1.25);
                break;
            case Key.OemMinus or Key.Subtract:
                ZoomBy(0.8);
                break;
            case Key.D0 or Key.NumPad0:
                FitToView();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    /// <summary>How close (in screen pixels) the pointer has to be to an edge to hover it.</summary>
    private const double EdgeHitTolerance = 5;

    /// <summary>The tunnel edge (call, way on after one, or <c>->-></c> exit) nearest a map point, within <paramref name="tolerance"/>.</summary>
    internal MapEdge? HitTestTunnelEdge(Point point, double tolerance)
    {
        MapEdge? best = null;
        var bestDistance = tolerance;
        foreach (var edge in _layout.Edges)
        {
            if (
                edge.Via is null
                && edge.Kind
                    is not (
                        StoryEdgeKind.Tunnel
                        or StoryEdgeKind.TunnelOnwards
                        or StoryEdgeKind.ExitTunnel
                    )
            )
            {
                continue;
            }

            var distance = DistanceTo(edge, point);
            if (distance <= bestDistance)
            {
                (best, bestDistance) = (edge, distance);
            }
        }

        return best;
    }

    private static double DistanceTo(MapEdge edge, Point point)
    {
        var best = double.MaxValue;
        void Line(Point a, Point b)
        {
            var ab = b - a;
            var lengthSquared = ab.X * ab.X + ab.Y * ab.Y;
            var t =
                lengthSquared < 1e-9
                    ? 0
                    : Math.Clamp(
                        ((point.X - a.X) * ab.X + (point.Y - a.Y) * ab.Y) / lengthSquared,
                        0,
                        1
                    );
            var closest = a + ab * t;
            best = Math.Min(
                best,
                Math.Sqrt(
                    (point.X - closest.X) * (point.X - closest.X)
                        + (point.Y - closest.Y) * (point.Y - closest.Y)
                )
            );
        }

        foreach (var segment in edge.Route)
        {
            if (segment is MapBezier b)
            {
                const int Steps = 16;
                var previous = b.Start;
                for (var i = 1; i <= Steps; i++)
                {
                    var t = (double)i / Steps;
                    var u = 1 - t;
                    var next = new Point(
                        u * u * u * b.Start.X
                            + 3 * u * u * t * b.Control1.X
                            + 3 * u * t * t * b.Control2.X
                            + t * t * t * b.End.X,
                        u * u * u * b.Start.Y
                            + 3 * u * u * t * b.Control1.Y
                            + 3 * u * t * t * b.Control2.Y
                            + t * t * t * b.End.Y
                    );
                    Line(previous, next);
                    previous = next;
                }
            }
            else
            {
                Line(segment.Start, segment.End);
            }
        }

        if (edge.Route.Count > 0)
        {
            Line(edge.Route[^1].End, edge.ArrowTip);
        }

        return best;
    }

    private static string FlowName(string? flow) =>
        flow is null or StoryGraph.StartId ? "the top of the story" : flow;

    /// <summary>What a hovered tunnel line means (edges can't be clicked, so this is how they explain themselves); exposed for tests.</summary>
    internal static string TooltipFor(MapEdge edge)
    {
        static string Name(string id) =>
            id switch
            {
                StoryGraph.StartId => "the beginning",
                StoryGraph.EndId => "END",
                _ => id,
            };
        var after = edge.Via is { Count: > 0 } via
            ? $" once {string.Join(", then ", via.Select(Name))} {(via.Count == 1 ? "returns" : "return")}"
            : "";
        var text = edge.Kind switch
        {
            StoryEdgeKind.Tunnel => $"{Name(edge.From)} calls the tunnel {Name(edge.To)}{after}",
            StoryEdgeKind.TunnelOnwards =>
                $"{Name(edge.From)} leaves its tunnel for {Name(edge.To)} (->->) instead of returning",
            StoryEdgeKind.ExitTunnel =>
                $"{Name(edge.From)} returns from the tunnel {Name(StoryGraph.TunnelOfExit(edge.To) ?? edge.To)} (->->) to its caller",
            _ => $"{Name(edge.From)} carries on to {Name(edge.To)}{after}",
        };
        return edge.Condition is { } condition ? $"{text}\nIf {condition}" : text;
    }

    private string TooltipFor(string id)
    {
        var progress = Progress ?? StoryProgress.Empty;
        var node = Graph?.Find(id);
        var name = node switch
        {
            { Id: StoryGraph.StartId } => "Beginning of the story (top of the main file)",
            { Id: StoryGraph.EndId } => "END",
            { Kind: StoryNodeKind.Gather, Title: "", Parent: var flow } =>
                $"Gather in {FlowName(flow)}",
            { Kind: StoryNodeKind.Gather, Parent: var flow } =>
                $"Gather {node.Title} in {FlowName(flow)}",
            { Kind: StoryNodeKind.Choice, Parent: var flow } =>
                $"Choice \"{node.Title}\" in {FlowName(flow)}",
            { Kind: StoryNodeKind.TunnelExit, Parent: var tunnel } =>
                $"Exit from the tunnel {tunnel} (->->): back to whoever called it",
            _ => id,
        };
        var visits = progress.VisitCount(id);
        var state =
            progress.CurrentNode == id
                ? "You are here"
                : visits switch
                {
                    0 => "Not visited in this playthrough",
                    1 => "Visited once",
                    _ => $"Visited {visits} times",
                };
        return node?.Range is { } range
            ? $"{name}\n{state}\n{range.File}:{range.Line} — click to open"
            : $"{name}\n{state}";
    }
}
