using System.Collections.Immutable;
using Inkitty.Core.StoryMap;

namespace Inkitty.Core.Playback;

/// <summary>How hard <see cref="PathFinder"/> looks.</summary>
/// <param name="MaxStates">
/// Most choice points to keep to try from: a guard on memory (each is a saved story state of a few KB), well
/// beyond what <paramref name="TimeBudget"/> usually allows.
/// </param>
/// <param name="MaxDepth">Most choices to make beyond where the search starts.</param>
/// <param name="TimeBudget">Wall-clock limit for the whole search.</param>
/// <param name="MaxLinesPerStep">Gives up on a choice that outputs this many lines without reaching another.</param>
public sealed record PathSearchOptions(
    int MaxStates = 200_000,
    int MaxDepth = 100,
    TimeSpan? TimeBudget = null,
    int MaxLinesPerStep = 10_000
)
{
    public TimeSpan Budget => TimeBudget ?? TimeSpan.FromSeconds(10);
}

/// <summary>The outcome of a <see cref="PathFinder"/> search.</summary>
/// <param name="History">
/// The choices that get there, from the beginning of the story: the starting history (as far as it could be
/// followed) and then the new choices. Null if no way was found.
/// </param>
/// <param name="ChoicesAdded">How many choices were added to the starting history.</param>
/// <param name="StatesExplored">How many choices the search tried.</param>
/// <param name="TimedOut">The search ran out of time before finding a way.</param>
/// <param name="OutOfStates">The search ran into <see cref="PathSearchOptions.MaxStates"/> before finding a way.</param>
public sealed record PathSearchResult(
    ChoiceHistory? History,
    int ChoicesAdded,
    int StatesExplored,
    bool TimedOut,
    bool OutOfStates = false
)
{
    public bool Found => History is not null;

    /// <summary>No way was found, but the search stopped before it had tried everything.</summary>
    public bool GaveUp => !Found && (TimedOut || OutOfStates);
}

/// <summary>
/// Finds choices that take the story from where a playthrough is to a node of the story map. It plays a
/// private copy of the story, so every way it finds really works; the map guides where it looks first.
/// Of several equally short ways, a random one is picked.
/// </summary>
/// <remarks>
/// <para>
/// The map alone can't say which way works: whether a choice is offered, or a divert is taken, depends on
/// variables, visit counts, randomness and functions that only playing the story evaluates. But it does
/// say how far each node is from the target at best: walking its edges backwards from the target gives
/// the fewest choices from each node (<see cref="Distances"/>). That never overestimates, so the search
/// (A*: the fewest choices made plus the fewest still needed, first) still finds a shortest way, and
/// heads for the target instead of trying everything nearby. Choice points from which the map has no way
/// to the target at all are dropped, if the map is complete (<see cref="StoryGraph.IsComplete"/>).
/// </para>
/// <para>
/// Choices behind a true/false variable (<c>* {found} [...]</c>, see <see cref="StoryNode.Requires"/>) are
/// only counted as a way on once something has set it: until then the distance to the target goes round
/// through a node that sets it (<see cref="StoryNode.Sets"/>). So the search heads for the key before the
/// locked door. A route that clears the variable again before the door is still caught by playing it.
/// </para>
/// <para>
/// A knot, stitch, choice or gather is reached when its visit count goes up (stories compile with
/// <c>countAllVisits</c>), so passing through without showing anything counts too. A tunnel's exit is
/// reached with its tunnel; the end when the story ends; the beginning by starting over. Story states
/// that offer the same choices with the same variables are only explored once.
/// </para>
/// </remarks>
public static class PathFinder
{
    private const float SliceMilliseconds = 20;

    /// <param name="compiled">The compiled story. It isn't modified; the search plays its own copy.</param>
    /// <param name="seed">The seed of the playthrough, so the story's randomness comes out the same as when it's replayed.</param>
    /// <param name="from">The choices of the playthrough so far: the search starts where they lead.</param>
    /// <param name="graph">The map the node is on.</param>
    /// <param name="nodeId">The node to get to.</param>
    /// <param name="random">Orders the choices tried; a new one each time if null.</param>
    public static PathSearchResult Find(
        Ink.Runtime.Story compiled,
        int seed,
        ChoiceHistory from,
        StoryGraph graph,
        string nodeId,
        PathSearchOptions? options = null,
        Random? random = null,
        TimeProvider? time = null,
        CancellationToken cancellationToken = default
    )
    {
        if (graph.Find(nodeId) is not { } node)
        {
            return new PathSearchResult(null, 0, 0, TimedOut: false);
        }

        if (node.Kind == StoryNodeKind.Start)
        {
            return new PathSearchResult(ChoiceHistory.Empty, 0, 0, TimedOut: false);
        }

        // A tunnel's exit has no count of its own: getting into the tunnel is as near as the search can tell.
        var countPath =
            node.Kind == StoryNodeKind.TunnelExit
                ? graph.Find(node.Parent)?.VisitCountPath
                : node.VisitCountPath;
        if (countPath is null && node.Kind != StoryNodeKind.End)
        {
            return new PathSearchResult(null, 0, 0, TimedOut: false);
        }

        var target = node.Kind == StoryNodeKind.TunnelExit ? node.Parent ?? nodeId : nodeId;
        using var search = new Search(
            compiled,
            graph,
            new Map(graph, target),
            // The story can end without an edge to END (running out at the top level, DONE in a thread).
            prune: graph.IsComplete && node.Kind != StoryNodeKind.End,
            options ?? new PathSearchOptions(),
            random ?? new Random(),
            time ?? TimeProvider.System,
            cancellationToken
        );
        return search.Run(seed, from, countPath);
    }

    /// <summary>
    /// The fewest choices from each node of the map to <paramref name="target"/>, following its edges
    /// backwards; nodes with no way there are left out. Only going into a choice counts as a choice (the
    /// other edges are taken by the story itself), so this never overestimates. Ignores what choices
    /// require (see <see cref="Map"/>).
    /// </summary>
    internal static Dictionary<string, int> Distances(StoryGraph graph, string target) =>
        new Map(graph, target).Unrestricted();

    /// <summary>
    /// The map, read backwards from a target: how many choices each node needs at least to get there,
    /// given which of the variables choices require (<see cref="StoryNode.Requires"/>) are true now.
    /// </summary>
    /// <remarks>
    /// With every required variable true, it's the plain distance through the map. Otherwise a choice that
    /// needs a variable that isn't true yet can't be used directly; the way through it goes first to a node
    /// that sets the variable, then on from there with it set. Nodes that clear variables are ignored, so
    /// this still never overestimates (a route may need to set a variable again, which only playing tells).
    /// </remarks>
    private sealed class Map
    {
        private readonly StoryGraph _graph;
        private readonly string _target;
        private readonly ILookup<string, string> _into;
        private readonly Dictionary<string, List<string>> _setters = [];
        private readonly Dictionary<string, Dictionary<string, int>> _cache = [];
        private Dictionary<string, int>? _unrestricted;

        /// <summary>
        /// Most combinations of set variables to work distances out for. Each needs the ones with one more
        /// variable set, so stories with many required variables would take exponentially many; past this,
        /// requirements are ignored (still never overestimating, just guiding less).
        /// </summary>
        private const int MaxCombinations = 256;

        public Map(StoryGraph graph, string target)
        {
            _graph = graph;
            _target = target;

            // A "->->" returns to whoever called the tunnel, which the map doesn't draw: the story carries on
            // from the section that made the call. Which call it returns to isn't known (a tunnel can divert
            // elsewhere before returning), so every exit leads back to every caller: as many ways as can be.
            var callers = graph
                .Edges.Where(e => e.Kind == StoryEdgeKind.Tunnel)
                .Select(e => e.From)
                .Distinct()
                .ToList();
            var returns = graph
                .Nodes.Where(n => n.Kind == StoryNodeKind.TunnelExit)
                .SelectMany(exit => callers.Select(caller => (From: exit.Id, To: caller)));
            var edges = graph.Edges.Select(e => (e.From, e.To)).Concat(returns).ToList();
            _into = edges.ToLookup(e => e.To, e => e.From);

            Required = [.. graph.Nodes.SelectMany(n => n.Requires ?? [])];
            foreach (var node in graph.Nodes)
            {
                foreach (var (name, value) in node.Sets ?? new Dictionary<string, bool>())
                {
                    if (value && Required.Contains(name))
                    {
                        if (!_setters.TryGetValue(name, out var list))
                        {
                            _setters[name] = list = [];
                        }

                        list.Add(node.Id);
                    }
                }
            }
        }

        /// <summary>Every variable some choice requires.</summary>
        public HashSet<string> Required { get; }

        /// <summary>
        /// The fewest choices from each node to the target, when the variables in <paramref name="set"/>
        /// (of <see cref="Required"/>) are true and the others false. Cached per set.
        /// </summary>
        public Dictionary<string, int> DistancesWith(IReadOnlySet<string> set)
        {
            var key = string.Join(
                '\u001f',
                Required.Where(set.Contains).Order(StringComparer.Ordinal)
            );
            if (_cache.TryGetValue(key, out var cached))
            {
                return cached;
            }

            if (_cache.Count >= MaxCombinations)
            {
                return _unrestricted ??= Backwards(_target, _ => true);
            }

            // Plain distances, using only the choices whose variables are set.
            var distance = Backwards(_target, id =>
                _graph.Find(id)?.Requires?.All(set.Contains) != false
            );

            // A variable that isn't set: from a node that sets it, the rest of the way can use the choices
            // that need it (and, through the distances with it set, set the next one the same way). Getting
            // to that node is part of the way there.
            foreach (var name in Required.Where(v => !set.Contains(v)))
            {
                if (!_setters.TryGetValue(name, out var setters))
                {
                    continue;
                }

                var with = new HashSet<string>(set) { name };
                var after = DistancesWith(with);
                var reach = Through(
                    setters.Where(after.ContainsKey).ToDictionary(id => id, id => after[id]),
                    set
                );
                foreach (var (node, d) in reach)
                {
                    if (!distance.TryGetValue(node, out var known) || d < known)
                    {
                        distance[node] = d;
                    }
                }
            }

            _cache[key] = distance;
            return distance;
        }

        /// <summary>The fewest choices from each node, by every edge of the map (what choices require ignored).</summary>
        public Dictionary<string, int> Unrestricted()
        {
            return _unrestricted ??= Backwards(_target, _ => true);
        }

        /// <summary>
        /// The fewest choices to the target from each node, going by one of <paramref name="via"/> (whose
        /// remaining distance is given), using only the choices whose variables are in <paramref name="set"/>.
        /// </summary>
        private Dictionary<string, int> Through(
            Dictionary<string, int> via,
            IReadOnlySet<string> set
        )
        {
            Dictionary<string, int> distance = new(via);
            LinkedList<string> queue = new(via.OrderBy(kv => kv.Value).Select(kv => kv.Key));
            Relax(distance, queue, id => _graph.Find(id)?.Requires?.All(set.Contains) != false);
            return distance;
        }

        private Dictionary<string, int> Backwards(string target, Func<string, bool> usable)
        {
            Dictionary<string, int> distance = new() { [target] = 0 };
            Relax(distance, new LinkedList<string>([target]), usable);
            return distance;
        }

        /// <summary>
        /// 0-1 BFS backwards from the queued nodes: free edges go to the front of the queue, choices to the
        /// back. Choices that aren't <paramref name="usable"/> are never gone through.
        /// </summary>
        private void Relax(
            Dictionary<string, int> distance,
            LinkedList<string> queue,
            Func<string, bool> usable
        )
        {
            while (queue.First is { } first)
            {
                queue.RemoveFirst();
                var node = first.Value;
                var kind = _graph.Find(node)?.Kind;
                if (kind == StoryNodeKind.Choice && !usable(node) && node != _target)
                {
                    continue;
                }

                var cost = kind == StoryNodeKind.Choice ? 1 : 0;
                foreach (var from in _into[node])
                {
                    var through = distance[node] + cost;
                    if (distance.TryGetValue(from, out var known) && known <= through)
                    {
                        continue;
                    }

                    distance[from] = through;
                    if (cost == 0)
                    {
                        queue.AddFirst(from);
                    }
                    else
                    {
                        queue.AddLast(from);
                    }
                }
            }
        }
    }

    private sealed class Search(
        Ink.Runtime.Story compiled,
        StoryGraph graph,
        Map map,
        bool prune,
        PathSearchOptions options,
        Random random,
        TimeProvider time,
        CancellationToken cancellationToken
    ) : IDisposable
    {
        private readonly long _start = time.GetTimestamp();
        private readonly System.Text.StringBuilder _key = new();
        private Ink.Runtime.Story? _story;
        private bool _errored;

        /// <summary>Thrown out of a step when the whole search's time is up.</summary>
        private sealed class OutOfTime : Exception;

        private Ink.Runtime.Story Story => _story ??= Fresh();

        /// <param name="countPath">The visit count that goes up when the target is reached; null to look for the end.</param>
        public PathSearchResult Run(int seed, ChoiceHistory from, string? countPath)
        {
            var explored = 0;
            try
            {
                // Follow the playthrough so far, as the player's replay will.
                var story = Story;
                story.ResetState();
                story.state.storySeed = seed;
                if (!Continue())
                {
                    return new PathSearchResult(null, 0, 0, TimedOut: false);
                }

                var start = ImmutableList<RecordedChoice>.Empty;
                foreach (var recorded in from.Choices)
                {
                    var index = ReplayEngine.MatchChoice(Offered(), recorded);
                    if (index < 0)
                    {
                        break;
                    }

                    Story.ChooseChoiceIndex(index);
                    start = start.Add(recorded with { Index = index });
                    if (!Continue())
                    {
                        return new PathSearchResult(null, 0, 0, TimedOut: false);
                    }
                }

                if (countPath is null && HasEnded())
                {
                    return new PathSearchResult(new ChoiceHistory(start), 0, 0, TimedOut: false);
                }

                // Already there (e.g. the knot the story is in now): getting to it again means coming back
                // round, so the search looks for the next visit.
                var baseline = countPath is null
                    ? 0
                    : Story.state.VisitCountAtPathString(countPath);
                bool Reached() =>
                    countPath is null
                        ? HasEnded()
                        : Story.state.VisitCountAtPathString(countPath) > baseline;

                // The fewest choices each choice point has been reached with: one reached again by a longer
                // way isn't explored again.
                Dictionary<string, int> best = new() { [Key()] = 0 };
                PriorityQueue<
                    (string State, ImmutableList<RecordedChoice> Path),
                    (int, int)
                > queue = new();
                var full = false;
                var order = 0;
                if (Estimate() is { } first)
                {
                    queue.Enqueue((Story.state.ToJson(), start), (first, order++));
                }

                while (queue.TryDequeue(out var point, out _))
                {
                    if (point.Path.Count - start.Count >= options.MaxDepth)
                    {
                        continue;
                    }

                    Story.state.LoadJson(point.State);
                    var choices = Offered();
                    foreach (var i in Shuffled(choices.Count))
                    {
                        Story.state.LoadJson(point.State);
                        var path = point.Path.Add(RecordedChoice.From(choices[i]));
                        explored++;
                        bool clean;
                        try
                        {
                            Story.ChooseChoiceIndex(i);
                            clean = Continue();
                        }
                        catch (Exception ex)
                            when (ex is not (OperationCanceledException or OutOfTime))
                        {
                            clean = false; // ink throws plain .NET exceptions from asserts and story maths
                        }

                        if (!clean)
                        {
                            Discard(); // a step cut short leaves the story unusable
                            continue;
                        }

                        if (Reached())
                        {
                            return new PathSearchResult(
                                new ChoiceHistory(path),
                                path.Count - start.Count,
                                explored,
                                TimedOut: false
                            );
                        }

                        var made = path.Count - start.Count;
                        var key = Key();
                        if (
                            Story.currentChoices.Count == 0
                            || best.TryGetValue(key, out var before) && before <= made
                        )
                        {
                            continue;
                        }

                        best[key] = made;

                        // The fewest choices this way can need in all: made so far, plus (by the map)
                        // still to make. None if the map has no way on from here.
                        if (Estimate() is not { } still)
                        {
                            continue;
                        }

                        if (best.Count > options.MaxStates)
                        {
                            full = true;
                            continue;
                        }

                        queue.Enqueue((Story.state.ToJson(), path), (made + still, order++));
                    }
                }

                return new PathSearchResult(null, 0, explored, TimedOut: false, OutOfStates: full);
            }
            catch (OutOfTime)
            {
                return new PathSearchResult(null, 0, explored, TimedOut: true);
            }
        }

        public void Dispose() => Discard();

        /// <summary>
        /// The fewest choices from this choice point to the target, by the map: one, plus the least any
        /// offered choice needs from its node. Null if the map shows no way there (and is complete, so
        /// there is none). With an incomplete map, a choice with no way there by the map could still lead
        /// there: it's counted as needing just the one.
        /// </summary>
        private int? Estimate()
        {
            // Which of the variables choices require are true now.
            HashSet<string> set = [];
            foreach (var name in map.Required)
            {
                if (Story.variablesState[name] is true)
                {
                    set.Add(name);
                }
            }

            var distances = map.DistancesWith(set);
            int? best = null;
            foreach (var choice in Story.currentChoices)
            {
                var id = choice.targetPath?.ToString() is { } path
                    ? graph.NodeAtRuntimePath(path)
                    : null;
                int? needs =
                    id is not null && distances.TryGetValue(id, out var d) ? d
                    : prune ? null
                    : 0;
                if (needs is { } n && (best is null || n < best))
                {
                    best = n;
                }
            }

            return best + 1;
        }

        private List<ChoiceOption> Offered() =>
            [.. Story.currentChoices.Select(c => new ChoiceOption(c.index, c.text ?? "", []))];

        private bool HasEnded() => !Story.canContinue && Story.currentChoices.Count == 0;

        /// <summary>Continues until choices or the end. False if the story errored or ran on too long.</summary>
        private bool Continue()
        {
            _errored = false;
            var lines = 0;
            while (Story.canContinue)
            {
                do
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Story.ContinueAsync(SliceMilliseconds);
                    if (time.GetElapsedTime(_start) > options.Budget)
                    {
                        throw new OutOfTime();
                    }
                } while (!Story.asyncContinueComplete);

                if (_errored || ++lines > options.MaxLinesPerStep)
                {
                    return false;
                }
            }

            return !_errored;
        }

        /// <summary>Identifies a choice point: the choices on offer and the variables (which later conditions may test).</summary>
        private string Key()
        {
            _key.Clear();
            foreach (var choice in Story.currentChoices)
            {
                _key.Append(choice.sourcePath).Append(';');
            }

            _key.Append('|');
            var variables = Story.variablesState;
            foreach (var name in variables)
            {
                _key.Append(name).Append('=').Append(variables[name]).Append(';');
            }

            return _key.ToString();
        }

        private int[] Shuffled(int count)
        {
            var order = Enumerable.Range(0, count).ToArray();
            random.Shuffle(order);
            return order;
        }

        private Ink.Runtime.Story Fresh()
        {
            var story = PlaySession.CopyOf(compiled);
            story.allowExternalFunctionFallbacks = true; // EXTERNAL functions have no game to bind them here
            story.onError += OnError;
            return story;
        }

        private void Discard()
        {
            if (_story is not null)
            {
                _story.onError -= OnError;
                _story = null;
            }
        }

        private void OnError(string message, Ink.ErrorType type) =>
            _errored |= type == Ink.ErrorType.Error;
    }
}
