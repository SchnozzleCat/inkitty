using Inkitty.Core.FileSystem;
using Inkitty.Core.Playback;

namespace Inkitty.Core.StoryMap;

/// <summary>
/// Where the current playthrough is, and how it got there, in terms of both the source (lines) and the
/// story graph (knots/stitches). Immutable; rebuilt after every replay or choice.
/// </summary>
public sealed class StoryProgress
{
    /// <summary>Edges the playthrough took, by (from, to, <see cref="StoryEdge.ViaKey"/>).</summary>
    private readonly HashSet<(string From, string To, string? Via)> _takenEdges;

    /// <summary>The same, ignoring which tunnel chain an edge belongs to.</summary>
    private readonly HashSet<(string From, string To)> _takenSteps;

    private StoryProgress(
        IReadOnlyList<string> path,
        HashSet<(string From, string To, string? Via)> takenEdges,
        IReadOnlyDictionary<string, int> visitCounts,
        StoryLocation? current,
        IReadOnlyList<StoryLocation> trail,
        IReadOnlyList<StoryLocation> offeredChoices,
        bool hasEnded
    )
    {
        Path = path;
        VisitCounts = visitCounts;
        Current = current;
        Trail = trail;
        OfferedChoices = offeredChoices;
        HasEnded = hasEnded;
        _takenEdges = takenEdges;
        _takenSteps = [.. takenEdges.Select(e => (e.From, e.To))];
    }

    public static StoryProgress Empty { get; } =
        new([], [], new Dictionary<string, int>(), null, [], [], hasEnded: false);

    /// <summary>Nodes (knots/stitches, and gathers/choices in a detailed graph) in the order the playthrough entered them (repeats kept, consecutive duplicates collapsed).</summary>
    public IReadOnlyList<string> Path { get; }

    /// <summary>How many times each visited knot/stitch was entered.</summary>
    public IReadOnlyDictionary<string, int> VisitCounts { get; }

    /// <summary>The source line the story most recently output (where the reader "is").</summary>
    public StoryLocation? Current { get; }

    /// <summary>Every source line the playthrough produced output from, in order, without duplicates.</summary>
    public IReadOnlyList<StoryLocation> Trail { get; }

    /// <summary>Where the choices on offer right now were written.</summary>
    public IReadOnlyList<StoryLocation> OfferedChoices { get; }

    public bool HasEnded { get; }

    /// <summary>The knot/stitch the story is in now (<see cref="StoryGraph.EndId"/> once it has ended).</summary>
    public string? CurrentNode => Path.Count > 0 ? Path[^1] : null;

    public bool WasVisited(string nodeId) => VisitCounts.ContainsKey(nodeId);

    public int VisitCount(string nodeId) => VisitCounts.GetValueOrDefault(nodeId);

    /// <summary>True if the playthrough went directly from <paramref name="from"/> to <paramref name="to"/> (by any edge).</summary>
    public bool TookEdge(string from, string to) => _takenSteps.Contains((from, to));

    /// <summary>True if the playthrough took this edge (<paramref name="via"/> is its <see cref="StoryEdge.ViaKey"/>).</summary>
    public bool TookEdge(string from, string to, string? via) =>
        _takenEdges.Contains((from, to, via));

    /// <param name="graph">The graph of the story being played.</param>
    /// <param name="events">Everything the player has shown, in order.</param>
    /// <param name="visitCount">The runtime's visit count for a knot/stitch path (more accurate than counting output).</param>
    public static StoryProgress Build(
        StoryGraph graph,
        IReadOnlyList<StoryEvent> events,
        Func<string, int>? visitCount = null
    )
    {
        List<string> path = [];
        List<StoryLocation> trail = [];
        HashSet<(string?, int)> seen = [];
        StoryLocation? current = null;
        IReadOnlyList<StoryLocation> offered = [];
        var ended = false;

        void Visit(StoryLocation? location)
        {
            if (location is null)
            {
                return;
            }

            if (seen.Add((location.File, location.Line)))
            {
                trail.Add(location);
            }

            if (
                graph.NodeForRuntimePath(location.RuntimePath) is { } node
                && (path.Count == 0 || path[^1] != node)
            )
            {
                path.Add(node);
            }
        }

        foreach (var storyEvent in events)
        {
            offered = [];
            switch (storyEvent)
            {
                case TextOutput text:
                    Visit(text.Source);
                    current = text.Source ?? current;
                    break;
                case ChoiceTaken taken:
                    Visit(taken.Source);
                    break;
                case ChoicesOffered choices:
                    offered = [.. choices.Choices.Select(c => c.Source).OfType<StoryLocation>()];
                    break;
                case StoryEnded:
                    ended = true;
                    break;
            }
        }

        if (path.Count == 0 && events.Count > 0 && graph.Find(StoryGraph.StartId) is not null)
        {
            path.Add(StoryGraph.StartId);
        }

        Dictionary<string, int> counts = [];
        foreach (var node in graph.Nodes)
        {
            var count =
                node.VisitCountPath is { } countPath && visitCount is not null
                    ? visitCount(countPath)
                    : 0;
            count = Math.Max(count, path.Count(p => p == node.Id));
            if (count > 0)
            {
                counts[node.Id] = count;
            }
        }

        var (filled, takenEdges) = Trace(
            graph,
            path,
            counts,
            ended && graph.Find(StoryGraph.EndId) is not null
        );
        if (filled.Count > 0 && filled[^1] == StoryGraph.EndId)
        {
            counts[StoryGraph.EndId] = 1;
        }

        // Tunnel exits show nothing of their own: they're visited as often as the path went through them.
        foreach (var exit in filled.Where(id => StoryGraph.TunnelOfExit(id) is not null).Distinct())
        {
            counts[exit] = filled.Count(id => id == exit);
        }

        return new StoryProgress(filled, takenEdges, counts, current, trail, offered, ended);
    }

    /// <summary>A tunnel call in progress: who called, and the tunnels of the chain entered so far.</summary>
    private sealed record Frame(string Caller, List<string> Tunnels)
    {
        public string? ViaKey => StoryEdge.KeyOf(Tunnels);
    }

    /// <summary>
    /// Works out which edges the path took. Tunnels come back to their caller without an edge of their
    /// own (the map draws what follows a tunnel from the caller), so this keeps a stack of tunnel calls
    /// to match a step out of a tunnel to its caller's edge. A plain divert inside a tunnel doesn't leave
    /// it (its <c>->-></c> still returns to the caller), so only returning pops the stack.
    /// Knots that only divert (e.g. <c>=== town === -> square</c>) produce no output, so they're missing
    /// between the nodes we saw: where two consecutive nodes aren't otherwise connected, the shortest
    /// chain of visited nodes that connects them is inserted.
    /// </summary>
    /// <param name="ended">The story ended: add the edge to END from wherever it's written.</param>
    private static (List<string> Path, HashSet<(string, string, string?)> Taken) Trace(
        StoryGraph graph,
        List<string> path,
        Dictionary<string, int> counts,
        bool ended
    )
    {
        HashSet<(string, string, string?)> taken = [];
        Stack<Frame> stack = [];
        if (path.Count == 0)
        {
            return (path, taken);
        }

        var outgoing = graph.Edges.Where(e => e.Via is null).ToLookup(e => e.From, e => e.To);
        List<string> filled = [path[0]];

        void Take(StoryEdge edge)
        {
            taken.Add((edge.From, edge.To, edge.ViaKey));
            if (edge.Kind == StoryEdgeKind.Tunnel)
            {
                if (edge.Via is null)
                {
                    stack.Push(new Frame(edge.From, [edge.To]));
                }
                else if (stack.TryPeek(out var frame) && frame.Caller == edge.From)
                {
                    frame.Tunnels.Add(edge.To); // the next tunnel of the same chain
                }
            }
            else if (edge.Kind is StoryEdgeKind.AfterTunnel or StoryEdgeKind.TunnelOnwards)
            {
                stack.TryPop(out _);
            }
        }

        // Leaving a tunnel goes through the "->->" it was left by: one written in the part of the tunnel
        // the story was last in, or failing that (it was left from a part that showed nothing) any in that
        // tunnel that was visited. A tunnel left by "->-> target", or by ending, has none.
        void Exit(Frame frame, string from)
        {
            var tunnel = frame.Tunnels[^1];
            var exits = graph
                .Edges.Where(e =>
                    e.Kind == StoryEdgeKind.ExitTunnel && StoryGraph.TunnelOfExit(e.To) == tunnel
                )
                .ToList();
            if (
                (
                    exits.FirstOrDefault(e => e.From == from)
                    ?? exits.FirstOrDefault(e => e.From != tunnel && counts.ContainsKey(e.From))
                    ?? exits.FirstOrDefault(e => e.From == tunnel)
                ) is
                { } exit
            )
            {
                taken.Add((exit.From, exit.To, exit.ViaKey));
                filled.Add(exit.To);
            }
        }

        // Back out of one or more tunnels (an inner one can return into an outer one that then returns
        // without output of its own), to the first caller that goes on to `to`.
        bool Return(string from, string to)
        {
            var depth = 0;
            foreach (var frame in stack)
            {
                depth++;
                var after = FindAfter(graph, frame, to);
                var onwards = after is null ? DirectEdge(graph, frame.Caller, to) : null;
                if (after is null && onwards is null && to != frame.Caller)
                {
                    continue;
                }

                // Each tunnel left on the way returns through its "->->"; the innermost from where the story
                // was, the rest from whichever part of them called the next one in.
                for (var i = after is null ? depth : depth - 1; i > 0; i--)
                {
                    var left = stack.Pop();
                    Exit(left, from);
                    from = left.Caller;
                }

                if (after is not null)
                {
                    Exit(frame, from);
                }

                if ((after ?? onwards) is { } edge)
                {
                    Take(edge);
                }

                return true;
            }

            return false;
        }

        for (var i = 1; i < path.Count; i++)
        {
            var (from, to) = (path[i - 1], path[i]);
            var frame = stack.Count > 0 ? stack.Peek() : null;

            if (frame is not null && FindAfter(graph, frame, to) is { } next)
            {
                Exit(frame, from);
                Take(next); // out of a tunnel, on to the next part of the caller's line
            }
            else if (DirectEdge(graph, from, to) is { } direct)
            {
                Take(direct);
            }
            else if (Return(from, to))
            {
                // back from the tunnel(s), maybe then straight on somewhere without output
            }
            else if (ShortestVisitedChain(outgoing, from, to, counts) is { } chain)
            {
                foreach (var (a, b) in ((IEnumerable<string>)[from, .. chain]).Zip([.. chain, to]))
                {
                    if (DirectEdge(graph, a, b) is { } link)
                    {
                        Take(link);
                    }
                }

                filled.AddRange(chain);
            }

            filled.Add(to);
        }

        // Ending inside a tunnel is drawn from wherever the END is written: the tunnel, or a caller's line.
        if (ended && filled[^1] != StoryGraph.EndId)
        {
            if (DirectEdge(graph, filled[^1], StoryGraph.EndId) is { } end)
            {
                Take(end);
                filled.Add(StoryGraph.EndId);
            }
            else if (Return(filled[^1], StoryGraph.EndId))
            {
                filled.Add(StoryGraph.EndId);
            }
            else if (
                ShortestVisitedChain(outgoing, filled[^1], StoryGraph.EndId, counts) is { } chain
            )
            {
                // Through nodes that showed nothing on the way out (e.g. a gather that's just "- -> END").
                var from = filled[^1];
                foreach (
                    var (a, b) in ((IEnumerable<string>)[from, .. chain]).Zip([
                        .. chain,
                        StoryGraph.EndId,
                    ])
                )
                {
                    if (DirectEdge(graph, a, b) is { } link)
                    {
                        Take(link);
                    }
                }

                filled.AddRange(chain);
                filled.Add(StoryGraph.EndId);
            }
        }

        return (filled, taken);
    }

    /// <summary>An edge from the caller that carries on after the tunnels in <paramref name="frame"/>.</summary>
    private static StoryEdge? FindAfter(StoryGraph graph, Frame frame, string to) =>
        graph.Edges.FirstOrDefault(e =>
            e.From == frame.Caller && e.To == to && e.ViaKey == frame.ViaKey
        );

    /// <summary>An edge straight from one node to another, not part of a tunnel chain.</summary>
    private static StoryEdge? DirectEdge(StoryGraph graph, string from, string to) =>
        graph.Edges.FirstOrDefault(e => e.From == from && e.To == to && e.Via is null);

    private static List<string>? ShortestVisitedChain(
        ILookup<string, string> outgoing,
        string from,
        string to,
        Dictionary<string, int> counts
    )
    {
        const int MaxDepth = 4;
        Dictionary<string, string> cameFrom = [];
        Queue<(string Node, int Depth)> queue = new([(from, 0)]);
        while (queue.TryDequeue(out var item))
        {
            if (item.Depth >= MaxDepth)
            {
                continue;
            }

            foreach (var next in outgoing[item.Node])
            {
                if (next == to)
                {
                    List<string> chain = [];
                    for (var n = item.Node; n != from; n = cameFrom[n])
                    {
                        chain.Insert(0, n);
                    }

                    return chain;
                }

                if (counts.ContainsKey(next) && next != from && cameFrom.TryAdd(next, item.Node))
                {
                    queue.Enqueue((next, item.Depth + 1));
                }
            }
        }

        return null;
    }

    /// <summary>The trail, offered choices and current line in one file, for editor decorations.</summary>
    public FileProgress ForFile(string file)
    {
        bool InFile(StoryLocation l) => l.File is { } f && PathComparer.PathEquals(f, file);
        return new FileProgress(
            Trail.Where(InFile).Select(l => l.Line).ToHashSet(),
            Current is { } c && InFile(c) && !HasEnded ? c.Line : null,
            OfferedChoices.Where(InFile).Select(l => l.Line).ToHashSet()
        );
    }
}

/// <summary>Playthrough decorations for one file (1-based line numbers).</summary>
/// <param name="VisitedLines">Lines the story produced output from.</param>
/// <param name="CurrentLine">The line the story most recently output, if it's in this file.</param>
/// <param name="ChoiceLines">Lines with choices on offer right now.</param>
public sealed record FileProgress(
    IReadOnlySet<int> VisitedLines,
    int? CurrentLine,
    IReadOnlySet<int> ChoiceLines
)
{
    public static FileProgress None { get; } = new(new HashSet<int>(), null, new HashSet<int>());

    public bool IsEmpty => VisitedLines.Count == 0 && CurrentLine is null && ChoiceLines.Count == 0;
}
