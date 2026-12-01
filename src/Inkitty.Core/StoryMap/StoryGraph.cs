using System.Collections.Frozen;
using Inkitty.Core.Symbols;

namespace Inkitty.Core.StoryMap;

/// <summary>How finely a <see cref="StoryGraph"/> divides the story.</summary>
public enum StoryGraphDetail
{
    /// <summary>One node per knot and stitch.</summary>
    Overview,

    /// <summary>
    /// One node per turn as well: each choice and each gather gets a node, so the flow inside a knot or
    /// stitch is visible.
    /// </summary>
    Turns,
}

public enum StoryNodeKind
{
    /// <summary>Top-level content before the first knot.</summary>
    Start,
    Knot,
    Stitch,

    /// <summary>A gather (<c>- ...</c>), in the detailed (turn-by-turn) graph only.</summary>
    Gather,

    /// <summary>A choice (<c>* ...</c> / <c>+ ...</c>), in the detailed (turn-by-turn) graph only.</summary>
    Choice,

    /// <summary>A shared node for every <c>-> END</c> / <c>-> DONE</c>.</summary>
    End,

    /// <summary>
    /// Where a tunnel returns to its caller: one per plain <c>->-></c>, in the detailed graph only. Its id is
    /// <see cref="StoryGraph.ExitIdOf"/> the tunnel, and its <see cref="StoryNode.Parent"/> is the tunnel.
    /// </summary>
    TunnelExit,
}

public enum StoryEdgeKind
{
    /// <summary>A plain <c>-> target</c>.</summary>
    Divert,

    /// <summary>A divert inside a choice; the edge is labelled with the choice text.</summary>
    Choice,

    /// <summary>
    /// <c>-> target -></c>: a call that comes back to where it was made. A tunnel later in a chain
    /// (<c>b</c> in <c>-> a -> b -></c>) is still drawn from the caller, with <see cref="StoryEdge.Via"/>
    /// naming the tunnels before it.
    /// </summary>
    Tunnel,

    /// <summary>
    /// Where the story carries on once the tunnels before it on the line have come back: <c>c</c> in
    /// <c>-> b -> c</c>. Drawn from the caller, not the tunnel, so each caller's way on stays separate;
    /// <see cref="StoryEdge.Via"/> names the tunnels.
    /// </summary>
    AfterTunnel,

    /// <summary><c>->-> target</c>: leaving a tunnel for somewhere other than its caller.</summary>
    TunnelOnwards,

    /// <summary>A plain <c>->-></c>: returning from a tunnel to its caller, drawn into the tunnel's exit node.</summary>
    ExitTunnel,

    /// <summary><c>&lt;- target</c></summary>
    Thread,

    /// <summary>A knot with no content of its own flows into its first stitch.</summary>
    Auto,

    /// <summary>
    /// In the detailed graph: content that runs on into the next gather without a divert (a gather
    /// with no choices before it, or a loose end of a weave).
    /// </summary>
    FallThrough,
}

/// <summary>A knot or stitch (or the start/end of the story); in the detailed graph also choices and gathers.</summary>
/// <param name="Id">
/// Dotted ink path (<c>forest</c>, <c>forest.clearing</c>, <c>forest.top</c> for a labelled gather), or
/// <see cref="StoryGraph.StartId"/>/<see cref="StoryGraph.EndId"/>. Unlabelled gathers and choices are
/// numbered within their knot or stitch: <c>forest/g1</c>, <c>forest/c2</c>.
/// </param>
/// <param name="Range">The name (or the gather/choice) in the source, for navigation.</param>
/// <param name="Parent">The knot of a stitch; the knot or stitch of a gather or choice.</param>
/// <param name="RuntimePath">
/// For gathers and choices, the ink runtime path of their content, for following the playthrough and
/// reading visit counts; null otherwise (knots and stitches are found by name).
/// </param>
/// <param name="Effects">
/// What the node does besides telling the story, as written and in source order: variable changes
/// (<c>x = 5</c>, <c>coins++</c>, <c>temp y = f()</c>) and function calls on their own line (<c>f()</c>).
/// Those in its stitches, or in its choices and gathers in the detailed graph, belong to them instead.
/// </param>
/// <param name="Sets">
/// Global variables the node sets to <c>true</c> or <c>false</c> outright (<c>~ found = true</c>), by name.
/// Only literal values: <c>~ x = y</c> or <c>~ x = f()</c> could be anything. For finding a way through the
/// story (see <see cref="Requires"/>), not for showing.
/// </param>
/// <param name="Requires">
/// For a choice, the global variables that must be <c>true</c> for it to be offered: those its condition
/// tests on their own (<c>* {found} [...]</c>, <c>* {found and ready} [...]</c>). Anything else a condition
/// tests (<c>not</c>, <c>or</c>, comparisons, functions) isn't listed: it only says what's needed at least.
/// </param>
public sealed record StoryNode(
    string Id,
    string Title,
    StoryNodeKind Kind,
    SourceRange? Range,
    string? Parent = null,
    string? RuntimePath = null,
    IReadOnlyList<string>? Effects = null,
    IReadOnlyDictionary<string, bool>? Sets = null,
    IReadOnlyList<string>? Requires = null
)
{
    /// <summary>The runtime path whose visit count is this node's (null for the start and end).</summary>
    public string? VisitCountPath =>
        Kind switch
        {
            StoryNodeKind.Knot or StoryNodeKind.Stitch => Id,
            StoryNodeKind.Gather or StoryNodeKind.Choice => RuntimePath,
            _ => null,
        };
}

/// <summary>A way the story can move from one node to another.</summary>
/// <param name="Range">Where the divert (or choice) is written.</param>
/// <param name="Condition">
/// The condition guarding this way out, as written (e.g. <c>{has_torch}</c>, <c>{coins &gt; 3}</c>,
/// <c>{else}</c>); null if it's always taken or offered.
/// </param>
/// <param name="Via">
/// For a later part of a tunnel chain (<c>-> a -> b -> c</c>), the tunnels the story goes through first, in
/// order (<c>[a]</c> for the edge to <c>b</c>, <c>[a, b]</c> for the edge to <c>c</c>); null otherwise.
/// </param>
public sealed record StoryEdge(
    string From,
    string To,
    StoryEdgeKind Kind,
    string? Label = null,
    SourceRange? Range = null,
    string? Condition = null,
    IReadOnlyList<string>? Via = null
)
{
    public bool IsConditional => Condition is not null;

    /// <summary>The tunnels this edge goes into or through (its <see cref="Via"/>, and its target if it's a tunnel call).</summary>
    public IEnumerable<string> Tunnels => TunnelsOf(Kind, To, Via);

    /// <summary><see cref="Via"/> as one string, for identifying edges (null if there's none).</summary>
    public string? ViaKey => KeyOf(Via);

    /// <summary>The tunnels an edge goes into or through; shared with the map's laid-out edges.</summary>
    public static IEnumerable<string> TunnelsOf(
        StoryEdgeKind kind,
        string to,
        IReadOnlyList<string>? via
    ) => kind == StoryEdgeKind.Tunnel ? [.. via ?? [], to] : via ?? [];

    /// <summary>A <see cref="Via"/> list as one string (null if it's empty); shared with the map's laid-out edges.</summary>
    public static string? KeyOf(IReadOnlyList<string>? via) =>
        via is { Count: > 0 } ? string.Join(", ", via) : null;
}

/// <summary>
/// The flow of a story at knot/stitch level (or, in the detailed graph, gather/choice level): which knots can lead to which, and through which choices.
/// Built from the compiler's parsed hierarchy; variable diverts (<c>-> some_var</c>) can't be known statically and are left out.
/// </summary>
public sealed class StoryGraph
{
    public const string StartId = "(start)";
    public const string EndId = "(end)";

    private const string ExitMarker = "/->->";

    /// <summary>The id of a tunnel's <paramref name="n"/>th <see cref="StoryNodeKind.TunnelExit"/> node (from 1, in source order).</summary>
    public static string ExitIdOf(string tunnel, int n) => $"{tunnel}{ExitMarker}{n}";

    /// <summary>The tunnel an exit node (<see cref="ExitIdOf"/>) belongs to, or null if it isn't one.</summary>
    public static string? TunnelOfExit(string id) =>
        id.LastIndexOf(ExitMarker, StringComparison.Ordinal) is var at and > 0
        && id[(at + ExitMarker.Length)..] is { Length: > 0 } n
        && n.All(char.IsAsciiDigit)
            ? id[..at]
            : null;

    private readonly FrozenDictionary<string, StoryNode> _byId;

    /// <summary>Gathers and choices (detailed graphs only), by <see cref="StoryNode.RuntimePath"/>.</summary>
    private readonly FrozenDictionary<string, string> _byRuntimePath;

    /// <param name="isComplete">See <see cref="IsComplete"/>.</param>
    public StoryGraph(
        IEnumerable<StoryNode> nodes,
        IEnumerable<StoryEdge> edges,
        bool isComplete = false
    )
    {
        IsComplete = isComplete;
        Nodes = [.. nodes.DistinctBy(n => n.Id)];
        _byId = Nodes.ToFrozenDictionary(n => n.Id);
        _byRuntimePath = Nodes
            .Where(n => n.RuntimePath is not null)
            .DistinctBy(n => n.RuntimePath)
            .ToFrozenDictionary(n => n.RuntimePath!, n => n.Id);
        Edges =
        [
            .. edges
                .Where(e =>
                    _byId.ContainsKey(e.From)
                    && _byId.ContainsKey(e.To)
                    && (e.Via ?? []).All(_byId.ContainsKey)
                )
                .DistinctBy(e => (e.From, e.To, e.Kind, e.Label, e.Condition, e.ViaKey)),
        ];
        StructureKey = string.Join(
            '\n',
            [
                .. Nodes.Select(n =>
                    (n.Title == n.Id ? n.Id : $"{n.Id}|{n.Title}")
                    + (n.Effects is { Count: > 0 } e ? $"|{string.Join('\u001f', e)}" : "")
                ),
                "--",
                .. Edges.Select(e =>
                    $"{e.From}>{e.To}:{e.Kind}:{e.Label}:{e.Condition}:{e.ViaKey}"
                ),
            ]
        );
    }

    public static StoryGraph Empty { get; } = new([], []);

    public IReadOnlyList<StoryNode> Nodes { get; }

    public IReadOnlyList<StoryEdge> Edges { get; }

    /// <summary>
    /// Every way the story can move is an edge: it has no diverts to a variable (<c>-> target_var</c>), and
    /// none inside functions. A complete graph can show a node can't be reached; any other only where to
    /// look first. Edges may still be impossible to take at run time (their conditions), so it only ever
    /// over-approximates.
    /// </summary>
    public bool IsComplete { get; }

    /// <summary>
    /// Identifies the shape of the graph (nodes, edges, labels and effects, not source positions), so a
    /// view only re-lays out when the structure actually changed.
    /// </summary>
    public string StructureKey { get; }

    public StoryNode? Find(string? id) => id is null ? null : _byId.GetValueOrDefault(id);

    /// <summary>The gather or choice whose content is exactly at a runtime path (e.g. a choice's <c>targetPath</c>), if any.</summary>
    public string? NodeAtRuntimePath(string runtimePath) =>
        _byRuntimePath.GetValueOrDefault(runtimePath);

    public bool HasEdge(string from, string to) => Edges.Any(e => e.From == from && e.To == to);

    /// <summary>
    /// Maps a runtime path (e.g. <c>forest.clearing.2</c>, <c>town.square.0.c-1</c>, <c>0.3</c>) to the
    /// node it is in: in a detailed graph the innermost gather or choice containing it, otherwise the knot
    /// or stitch. Returns null for content in functions.
    /// </summary>
    public string? NodeForRuntimePath(string? runtimePath)
    {
        if (string.IsNullOrEmpty(runtimePath))
        {
            return null;
        }

        // Gathers and choices nest (an auto-entered gather sits inside the content before it, a choice's
        // content inside the gather that offers it), so the longest containing path is the innermost.
        if (_byRuntimePath.Count > 0)
        {
            for (var prefix = runtimePath; ; )
            {
                if (_byRuntimePath.TryGetValue(prefix, out var section))
                {
                    return section;
                }

                var dot = prefix.LastIndexOf('.');
                if (dot <= 0)
                {
                    break;
                }

                prefix = prefix[..dot];
            }
        }

        // The leading named components are knot[.stitch]; indices and weave names follow.
        List<string> names = [];
        foreach (var component in runtimePath.Split('.'))
        {
            if (component.Length == 0 || char.IsDigit(component[0]) || component == "^")
            {
                break;
            }

            names.Add(component);
        }

        if (names.Count == 0)
        {
            return _byId.ContainsKey(StartId) ? StartId : null;
        }

        for (var length = Math.Min(names.Count, 2); length > 0; length--)
        {
            var id = string.Join('.', names.Take(length));
            if (_byId.ContainsKey(id))
            {
                return id;
            }
        }

        return null;
    }
}
