using System.Text;
using Ink.Parsed;
using Inkitty.Core.Symbols;

namespace Inkitty.Core.StoryMap;

/// <summary>Extracts a <see cref="StoryGraph"/> from the compiler's parsed story.</summary>
public static class StoryGraphBuilder
{
    private const int MaxLabelLength = 28;

    private const int MaxConditionLength = 32;

    /// <param name="mainFile">Project-relative main file, where the start node points.</param>
    /// <param name="resolveFile">Maps the file name in ink debug metadata to a project-relative path.</param>
    /// <param name="sourceText">Text of a project file, used to show conditions exactly as written.</param>
    /// <param name="detail">Knots and stitches only, or every turn (choices and gathers) too.</param>
    /// <param name="runtimeBuilt">
    /// The story compiled, so the runtime hierarchy exists. The detailed graph needs it to see where
    /// choices and gathers fall through to, and where the playthrough is.
    /// </param>
    public static StoryGraph Build(
        Story story,
        string mainFile,
        Func<string?, string?> resolveFile,
        Func<string, string?>? sourceText = null,
        StoryGraphDetail detail = StoryGraphDetail.Overview,
        bool runtimeBuilt = false
    )
    {
        var conditions = new ConditionFormatter(resolveFile, sourceText);
        SourceRange? RangeOf(Ink.Parsed.Object? obj) => RangeOfMetadata(obj?.debugMetadata);
        SourceRange? IdRange(Identifier? id) => RangeOfMetadata(id?.debugMetadata);
        SourceRange? RangeOfMetadata(Ink.Runtime.DebugMetadata? metadata)
        {
            return
                metadata is { startLineNumber: > 0 } && resolveFile(metadata.fileName) is { } file
                ? metadata.ToRange(file)
                : null;
        }

        List<StoryNode> nodes =
        [
            new(
                StoryGraph.StartId,
                "Beginning",
                StoryNodeKind.Start,
                SourceRange.WholeLine(mainFile, 1)
            ),
        ];
        foreach (var flow in story.FindAll<FlowBase>(f => f is Knot or Stitch && !f.isFunction))
        {
            if (IdOf(flow) is not { } id)
            {
                continue;
            }

            nodes.Add(
                flow is Stitch
                    ? new StoryNode(
                        id,
                        flow.identifier.name,
                        StoryNodeKind.Stitch,
                        IdRange(flow.identifier),
                        IdOf(flow.parent as FlowBase)
                    )
                    : new StoryNode(
                        id,
                        flow.identifier.name,
                        StoryNodeKind.Knot,
                        IdRange(flow.identifier)
                    )
            );
        }

        var turns = detail == StoryGraphDetail.Turns ? new Turns(story, runtimeBuilt) : null;
        if (turns is not null)
        {
            nodes.AddRange(turns.Nodes(RangeOf));
        }

        List<StoryEdge> edges = [];
        // A divert inside a DivertTarget ("<- t(-> back)", "VAR x = -> a") is a value, not a way out of where it's written.
        var diverts = story.FindAll<Divert>(d =>
            !d.isFunctionCall && !d.isEmpty && d.target is not null && d.parent is not DivertTarget
        );
        var threaded = ThreadedFlows(diverts);
        foreach (var divert in diverts)
        {
            // The compiler appends an implicit "-> DONE" to the top level; it has no source of its own.
            if (!divert.hasOwnDebugMetadata)
            {
                continue;
            }

            var owner = divert.ClosestFlowBase();
            if (owner is null || owner.isFunction)
            {
                continue;
            }

            var flowId = NodeOf(owner);
            var section = turns?.SectionOf(divert);
            var ownerId = section?.Id ?? flowId;
            // In the detailed graph a choice is a node of its own, so what it leads to is a plain way out of it.
            var choice = section is null ? EnclosingChoice(divert) : null;
            if (TargetOf(divert, turns) is not { } to || ownerId is null || flowId is null)
            {
                continue; // variable divert target, or unresolved (compile error)
            }

            // "-> DONE" in a thread, or after threading in choices, ends that flow and shows the gathered
            // choices: the story goes on, so it isn't a way to the end. Once a choice is taken, though, its
            // thread is the main flow, and DONE in the choice's body does stop the story.
            if (divert.isDone && threaded.Contains(flowId) && EnclosingChoice(divert) is null)
            {
                continue;
            }

            if (divert.parent is TunnelOnwards)
            {
                // "->-> target": leave the tunnel for somewhere other than the caller.
                edges.Add(
                    new StoryEdge(ownerId, to, StoryEdgeKind.TunnelOnwards, Range: RangeOf(divert))
                );
                continue;
            }

            // A tunnel into the caller's own knot/stitch (or a label in it) comes straight back: there's
            // nothing to draw. Likewise a divert to a label in the same knot/stitch is a loop within it
            // (unless the label has a node of its own, in the detailed graph: then it's a loop back to it).
            if (
                to == ownerId
                && (
                    divert.isTunnel
                    || divert.targetContent is Choice or Gather
                        && turns?.HasNode(divert.targetContent) != true
                )
            )
            {
                continue;
            }

            // Tunnels come back to their caller, so there's no edge out of a tunnel for that: what follows
            // them on the line ("-> a -> b -> c") happens in the caller, and is drawn from it. The choice and
            // conditions that led into the chain are on its first edge.
            if (TunnelsBefore(divert, ownerId, turns) is { Count: > 0 } via)
            {
                if (divert.isTunnel)
                {
                    edges.Add(
                        new StoryEdge(
                            ownerId,
                            to,
                            StoryEdgeKind.Tunnel,
                            Range: RangeOf(divert),
                            Via: via
                        )
                    );
                }
                else if (to != ownerId) // "-> a -> here" is just coming back
                {
                    edges.Add(
                        new StoryEdge(
                            ownerId,
                            to,
                            StoryEdgeKind.AfterTunnel,
                            Range: RangeOf(divert),
                            Via: via
                        )
                    );
                }

                continue;
            }

            var kind =
                divert.isTunnel ? StoryEdgeKind.Tunnel
                : divert.isThread ? StoryEdgeKind.Thread
                : choice is not null ? StoryEdgeKind.Choice
                : StoryEdgeKind.Divert;
            edges.Add(
                new StoryEdge(
                    ownerId,
                    to,
                    kind,
                    choice is null ? null : LabelOf(choice),
                    RangeOf(choice ?? (Ink.Parsed.Object)divert),
                    conditions.For(divert, choice, section?.Anchor)
                )
            );
        }

        if (turns is not null)
        {
            edges.AddRange(turns.Edges(conditions, RangeOf));
        }

        // In the detailed graph, a plain "->->" returns to whoever called the tunnel: drawn into an exit node
        // of its own, one for each (the callers carry on from their own lines, which are drawn from them).
        Dictionary<string, int> exitCounts = [];
        foreach (
            var exit in turns is null
                ? []
                : story.FindAll<TunnelOnwards>(t => t.divertAfter is null)
        )
        {
            if (
                !exit.hasOwnDebugMetadata
                || exit.ClosestFlowBase() is not { isFunction: false } tunnel
                || NodeOf(tunnel) is not { } tunnelId
            )
            {
                continue;
            }

            var exitId = StoryGraph.ExitIdOf(
                tunnelId,
                exitCounts[tunnelId] = exitCounts.GetValueOrDefault(tunnelId) + 1
            );
            nodes.Add(
                new StoryNode(
                    exitId,
                    "Exit Tunnel",
                    StoryNodeKind.TunnelExit,
                    RangeOf(exit),
                    tunnelId
                )
            );

            var section = turns?.SectionOf(exit);
            edges.Add(
                new StoryEdge(
                    section?.Id ?? tunnelId,
                    exitId,
                    StoryEdgeKind.ExitTunnel,
                    Range: RangeOf(exit),
                    Condition: conditions.For(exit, null, section?.Anchor)
                )
            );
        }

        // A knot that starts straight with a stitch flows into it (ink's auto-enter rule).
        foreach (var knot in story.FindAll<Knot>(k => !k.isFunction))
        {
            if (
                knot.content.FirstOrDefault() is Stitch { hasParameters: false } first
                && IdOf(knot) is { } from
                && IdOf(first) is { } to
            )
            {
                edges.Add(new StoryEdge(from, to, StoryEdgeKind.Auto));
            }
        }

        var effects = EffectsByNode(story, turns, conditions);
        // Global true/false variables, which a route through the story may need set (see StoryNode.Requires).
        // Only those set nowhere but by "~ flag = true/false" outside functions: one changed any other way
        // (by a function, through "ref", to an expression, by "++") could be set from anywhere.
        var flags = story
            .variableDeclarations.Values.Where(v =>
                v is { isGlobalDeclaration: true, expression: Number { value: bool } }
            )
            .Select(v => v.variableName)
            .ToHashSet();
        flags.ExceptWith(FlagsChangedOtherwise(story));
        var sets = turns is null ? [] : FlagsSet(story, turns, flags);
        var requires = turns is null ? [] : turns.FlagsRequired(flags);
        for (var i = 0; i < nodes.Count; i++)
        {
            var id = nodes[i].Id;
            nodes[i] = nodes[i] with
            {
                Effects = effects.GetValueOrDefault(id),
                Sets = sets.GetValueOrDefault(id),
                Requires = requires.GetValueOrDefault(id),
            };
        }

        if (edges.Any(e => e.To == StoryGraph.EndId))
        {
            nodes.Add(new StoryNode(StoryGraph.EndId, "END", StoryNodeKind.End, null));
        }

        // Diverts the graph can't follow: to a variable, or from inside a function (which can leave
        // wherever it was called from).
        var complete = !story
            .FindAll<Divert>(d => !d.isFunctionCall && d.parent is not DivertTarget)
            .Any(d =>
                d.target is not null
                    && d.targetContent is null
                    && !d.isEnd
                    && !d.isDone
                    && !d.isEmpty
                || d.ClosestFlowBase() is { isFunction: true } && !d.isDone && !d.isEnd
            );
        return new StoryGraph(nodes, edges, complete);
    }

    /// <summary>
    /// The effects of each node (see <see cref="StoryNode.Effects"/>): <c>~</c> lines that change a variable
    /// or call a function. Global <c>VAR</c>s aren't effects (they're set before the story starts), and
    /// functions have no node, so what happens inside them shows only as the call.
    /// </summary>
    private static Dictionary<string, List<string>> EffectsByNode(
        Story story,
        Turns? turns,
        ConditionFormatter source
    )
    {
        Dictionary<string, List<(int Line, int Column, string Text)>> found = [];
        foreach (
            var effect in story.FindAll<Ink.Parsed.Object>(o =>
                o
                    is VariableAssignment { isGlobalDeclaration: false, expression: not null }
                        or IncDecExpression
                        or FunctionCall { shouldPopReturnedValue: true }
            )
        )
        {
            if (
                !effect.hasOwnDebugMetadata
                || effect.ClosestFlowBase() is not { isFunction: false } flow
                || (turns is null ? NodeOf(flow) : turns.SectionOf(effect)?.Id) is not { } id
            )
            {
                continue;
            }

            if (!found.TryGetValue(id, out var list))
            {
                found[id] = list = [];
            }

            var metadata = effect.debugMetadata;
            list.Add(
                (metadata.startLineNumber, metadata.startCharacterNumber, source.Effect(effect))
            );
        }

        return found.ToDictionary(
            kv => kv.Key,
            kv => kv.Value.OrderBy(e => e.Line).ThenBy(e => e.Column).Select(e => e.Text).ToList()
        );
    }

    /// <summary>
    /// In the detailed graph, the global variables each node sets to a literal <c>true</c> or <c>false</c>
    /// (see <see cref="StoryNode.Sets"/>); the last value wins where one node sets a variable twice.
    /// </summary>
    private static Dictionary<string, Dictionary<string, bool>> FlagsSet(
        Story story,
        Turns turns,
        HashSet<string> flags
    )
    {
        Dictionary<string, Dictionary<string, bool>> sets = [];
        foreach (
            var assignment in story
                .FindAll<VariableAssignment>(a =>
                    a
                        is {
                            isGlobalDeclaration: false,
                            isNewTemporaryDeclaration: false,
                            expression: Number { value: bool },
                        }
                )
                .OrderBy(a => a.debugMetadata?.startLineNumber ?? 0)
        )
        {
            if (
                !flags.Contains(assignment.variableName)
                || assignment.ClosestFlowBase() is not { isFunction: false } flow
                || IsLocal(flow, assignment.variableName)
                || turns.SectionOf(assignment)?.Id is not { } id
            )
            {
                continue;
            }

            if (!sets.TryGetValue(id, out var values))
            {
                sets[id] = values = [];
            }

            values[assignment.variableName] = (bool)((Number)assignment.expression).value;
        }

        return sets;
    }

    /// <summary>
    /// Variables changed other than by a literal <c>~ x = true/false</c> outside a function: in a function, to
    /// an expression, by <c>++</c>/<c>+=</c>, or passed to a function (which may change it by <c>ref</c>).
    /// </summary>
    private static HashSet<string> FlagsChangedOtherwise(Story story)
    {
        HashSet<string> changed = [];
        foreach (var assignment in story.FindAll<VariableAssignment>(a => !a.isGlobalDeclaration))
        {
            if (
                assignment.expression is not Number { value: bool }
                || assignment.ClosestFlowBase() is { isFunction: true }
            )
            {
                changed.Add(assignment.variableName);
            }
        }

        foreach (var change in story.FindAll<IncDecExpression>())
        {
            if (change.varIdentifier?.name is { } name)
            {
                changed.Add(name);
            }
        }

        foreach (var call in story.FindAll<FunctionCall>())
        {
            foreach (var argument in call.arguments ?? [])
            {
                if (argument is VariableReference { path.Count: 1 } variable)
                {
                    changed.Add(variable.name);
                }
            }
        }

        // Tunnels and diverts with arguments can take a variable by "ref" too.
        foreach (var divert in story.FindAll<Divert>(d => d.arguments is { Count: > 0 }))
        {
            foreach (var argument in divert.arguments)
            {
                if (argument is VariableReference { path.Count: 1 } variable)
                {
                    changed.Add(variable.name);
                }
            }
        }

        return changed;
    }

    /// <summary>
    /// The global true/false variables a condition needs to be <c>true</c> (see <see cref="StoryNode.Requires"/>).
    /// </summary>
    private static IEnumerable<string> FlagsRequiredBy(
        Expression? condition,
        HashSet<string> flags
    ) =>
        condition switch
        {
            VariableReference { path.Count: 1 } variable
                when flags.Contains(variable.name)
                    && variable.ClosestFlowBase() is { } flow
                    && !IsLocal(flow, variable.name) => [variable.name],
            MultipleConditionExpression all => all.subExpressions.SelectMany(c =>
                FlagsRequiredBy(c, flags)
            ),
            BinaryExpression { opName: "&&" or "and" } both => FlagsRequiredBy(
                    both.leftExpression,
                    flags
                )
                .Concat(FlagsRequiredBy(both.rightExpression, flags)),
            _ => [],
        };

    /// <summary>Whether a name means a parameter or temporary variable of the flow (hiding a global of that name).</summary>
    private static bool IsLocal(FlowBase flow, string name)
    {
        for (var f = flow; f is not null and not Story; f = f.parent as FlowBase)
        {
            if (
                f.arguments?.Any(a => a.identifier?.name == name) == true
                || f.variableDeclarations.TryGetValue(name, out var local)
                    && local.isNewTemporaryDeclaration
            )
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Flows that are threaded into, or that thread others in.</summary>
    private static HashSet<string> ThreadedFlows(IEnumerable<Divert> diverts)
    {
        HashSet<string> threaded = [];
        foreach (var divert in diverts.Where(d => d.isThread))
        {
            if (NodeOf(divert.ClosestFlowBase()) is { } caller)
            {
                threaded.Add(caller);
            }

            if (TargetOf(divert, turns: null) is { } target)
            {
                threaded.Add(target);
            }
        }

        return threaded;
    }

    /// <summary>The graph node for a knot, stitch or the top level of the story.</summary>
    private static string? NodeOf(FlowBase? flow) =>
        flow is Story ? StoryGraph.StartId : IdOf(flow);

    /// <summary>The node a divert leads to, or null for variable or unresolved targets.</summary>
    /// <param name="turns">The detailed graph's gathers and choices; null for the overview.</param>
    private static string? TargetOf(Divert divert, Turns? turns) =>
        divert switch
        {
            { isEnd: true } or { isDone: true } => StoryGraph.EndId,
            { targetContent: FlowBase { isFunction: false } flow } => NodeOf(flow),
            { targetContent: Choice or Gather } when turns is not null => turns.TargetOf(
                divert.targetContent
            ),
            { targetContent: Choice or Gather } => NodeOf(divert.targetContent.ClosestFlowBase()),
            _ => null,
        };

    /// <summary>
    /// The tunnels before this divert in a chain like <c>-> a -> b -> c</c>, in order (ink parses a chain as
    /// sibling diverts on one line). Empty if it starts its line; tunnels into the caller itself are left
    /// out, as they have no edge. If one of them has a variable target the chain can't be followed, so
    /// this is empty too: the divert is drawn as an ordinary way out of the caller.
    /// </summary>
    private static List<string> TunnelsBefore(Divert divert, string ownerId, Turns? turns)
    {
        List<string> via = [];
        if (divert.isThread || divert.parent?.content is not { } siblings)
        {
            return via;
        }

        var current = divert;
        for (var i = siblings.IndexOf(divert) - 1; i >= 0; i--)
        {
            if (
                siblings[i] is not Divert { isTunnel: true } previous
                || !OnSameLine(previous, current)
            )
            {
                break;
            }

            switch (TargetOf(previous, turns))
            {
                case null:
                    return [];
                case var target when target != StoryGraph.EndId && target != ownerId:
                    via.Insert(0, target);
                    break;
            }

            current = previous;
        }

        return via;
    }

    private static bool OnSameLine(Ink.Parsed.Object a, Ink.Parsed.Object b) =>
        a.debugMetadata is { } first
        && b.debugMetadata is { } second
        && first.fileName == second.fileName
        && first.endLineNumber == second.startLineNumber;

    private static string? IdOf(FlowBase? flow) =>
        flow switch
        {
            null or Story => null,
            Stitch { parent: Knot knot } => knot.identifier?.name is { } k
            && flow.identifier?.name is { } s
                ? $"{k}.{s}"
                : null,
            _ => flow.identifier?.name,
        };

    /// <summary>
    /// The choice a divert belongs to. Content on lines after a choice is a sibling of the choice in the
    /// weave (not a child), so look back through each enclosing weave for the nearest choice or gather.
    /// </summary>
    private static Choice? EnclosingChoice(Ink.Parsed.Object obj)
    {
        var node = obj;
        while (node.parent is { } parent and not FlowBase)
        {
            if (parent is Choice choice)
            {
                return choice;
            }

            if (parent is Weave weave)
            {
                for (var i = weave.content.IndexOf(node) - 1; i >= 0; i--)
                {
                    switch (weave.content[i])
                    {
                        case Choice previous:
                            return previous;
                        case Gather:
                            return null;
                    }
                }
            }

            node = parent;
        }

        return null;
    }

    private static string? LabelOf(Choice choice)
    {
        if (choice.isInvisibleDefault)
        {
            return "(fallback)";
        }

        var text = new TitleText();
        foreach (
            var part in (IEnumerable<ContentList?>)[choice.startContent, choice.choiceOnlyContent]
        )
        {
            if (part is not null)
            {
                text.Append(part);
            }
        }

        var label = Shorten(text.ToString());
        return label.Length > 0 ? label : null;
    }

    /// <summary>
    /// Collects the text of a title from the parsed content. Tags are left out, and values that are only
    /// known while playing (<c>{name}</c>, <c>{who("guard")}</c>) are shown as "…".
    /// </summary>
    private sealed class TitleText
    {
        private readonly StringBuilder _text = new();
        private bool _inTag;

        public void Append(Ink.Parsed.Object obj)
        {
            switch (obj)
            {
                case Tag tag:
                    _inTag = tag.isStart;
                    break;
                case Text text when !_inTag:
                    _text.Append(text.text);
                    break;
                case Expression expression:
                    if (expression.outputWhenComplete && !_inTag)
                    {
                        _text.Append('…');
                    }

                    break; // text inside an expression is a string literal, not part of the title
                default:
                    foreach (var child in obj.content ?? [])
                    {
                        Append(child);
                    }

                    break;
            }
        }

        public override string ToString() => _text.ToString();
    }

    /// <summary>Whether a statement leaves its section for good (a divert or <c>->-></c>, not a tunnel/thread/function call).</summary>
    private static bool IsLeaving(Ink.Parsed.Object obj) =>
        obj is TunnelOnwards
        || obj
            is Divert { isTunnel: false, isThread: false, isFunctionCall: false, isEmpty: false };

    /// <summary>A node of the detailed graph that content belongs to.</summary>
    /// <param name="Anchor">What starts the section: a gather, a choice, or a knot/stitch/the story.</param>
    private sealed record Section(string Id, Ink.Parsed.Object Anchor);

    /// <summary>
    /// The choices and gathers of the detailed graph, each a node of its own.
    /// </summary>
    /// <remarks>
    /// In the parsed hierarchy a weave point doesn't contain what follows it: a weave is a flat list in
    /// which content on the lines after a choice or gather, and the indented weave nested under it, are
    /// siblings that come after it. So a section is found by looking back through each enclosing weave.
    /// Where loose ends fall through to is taken from the compiler's own wiring (each weave's
    /// <see cref="Weave.gatherPointsToResolve"/>), which needs the runtime hierarchy.
    /// </remarks>
    private sealed class Turns
    {
        private readonly Story _story;
        private readonly bool _runtimeBuilt;
        private readonly Dictionary<Ink.Parsed.Object, string> _ids = new(
            ReferenceEqualityComparer.Instance
        );
        private readonly List<(Ink.Parsed.Object Point, string Id, string Flow)> _points = [];

        public Turns(Story story, bool runtimeBuilt)
        {
            _story = story;
            _runtimeBuilt = runtimeBuilt;
            Dictionary<string, int> gathers = [];
            Dictionary<string, int> choices = [];
            foreach (var point in story.FindAll<Ink.Parsed.Object>(o => o is Gather or Choice))
            {
                // The compiler adds a final gather to the top level, with no source of its own.
                if (
                    !point.hasOwnDebugMetadata
                    || point.ClosestFlowBase() is not { isFunction: false } flow
                    || NodeOf(flow) is not { } flowId
                )
                {
                    continue;
                }

                string id;
                if (((IWeavePoint)point).name is { Length: > 0 } name)
                {
                    id = flow is Story ? name : $"{flowId}.{name}";
                }
                else
                {
                    var counts = point is Gather ? gathers : choices;
                    var n = counts[flowId] = counts.GetValueOrDefault(flowId) + 1;
                    id = $"{flowId}/{(point is Gather ? 'g' : 'c')}{n}";
                }

                if (_ids.TryAdd(point, id))
                {
                    _points.Add((point, id, flowId));
                }
            }
        }

        public bool HasNode(Ink.Parsed.Object point) => _ids.ContainsKey(point);

        /// <summary>For each choice, the variables its condition needs to be <c>true</c> (see <see cref="StoryNode.Requires"/>).</summary>
        public Dictionary<string, IReadOnlyList<string>> FlagsRequired(HashSet<string> flags)
        {
            Dictionary<string, IReadOnlyList<string>> required = [];
            foreach (var (point, id, _) in _points)
            {
                if (
                    point is Choice { condition: { } condition }
                    && FlagsRequiredBy(condition, flags).Distinct().ToList() is { Count: > 0 } needs
                )
                {
                    required[id] = needs;
                }
            }

            return required;
        }

        public IEnumerable<StoryNode> Nodes(Func<Ink.Parsed.Object?, SourceRange?> rangeOf) =>
            _points.Select(p => new StoryNode(
                p.Id,
                TitleOf(p.Point),
                p.Point is Gather ? StoryNodeKind.Gather : StoryNodeKind.Choice,
                rangeOf(p.Point),
                p.Flow,
                RuntimePathOf(p.Point)
            ));

        /// <summary>The node a divert to a gather or choice label leads to.</summary>
        public string? TargetOf(Ink.Parsed.Object point) =>
            _ids.TryGetValue(point, out var id) ? id : NodeOf(point.ClosestFlowBase());

        /// <summary>The section some content belongs to (null in functions).</summary>
        public Section? SectionOf(Ink.Parsed.Object obj)
        {
            var node = obj;
            while (node.parent is { } parent)
            {
                switch (parent)
                {
                    case FlowBase flow:
                        return flow.isFunction || NodeOf(flow) is not { } flowId
                            ? null
                            : new Section(flowId, flow);
                    case Gather or Choice when _ids.TryGetValue(parent, out var id):
                        return new Section(id, parent);
                    case Weave weave
                        when PointBefore(weave, node) is { } point
                            && _ids.TryGetValue(point, out var id):
                        return new Section(id, point);
                }

                node = parent;
            }

            return null;
        }

        /// <summary>
        /// The weave point <paramref name="node"/> comes after in its weave (whose body it's in), or null if
        /// it's before the first. Choices don't contain each other, so for a choice only gathers count.
        /// </summary>
        private static Ink.Parsed.Object? PointBefore(Weave weave, Ink.Parsed.Object node)
        {
            for (var i = weave.content.IndexOf(node) - 1; i >= 0; i--)
            {
                switch (weave.content[i])
                {
                    case Gather gather:
                        return gather;
                    case Choice choice when node is not Choice:
                        return choice;
                }
            }

            return null;
        }

        /// <summary>The content after a weave point, up to the next one: what it leads to when it's chosen or reached.</summary>
        private static IEnumerable<Ink.Parsed.Object> BodyOf(Ink.Parsed.Object point)
        {
            if (point is Choice { innerContent.content: { } inner })
            {
                foreach (var obj in inner)
                {
                    yield return obj;
                }
            }

            if (point.parent is not Weave weave)
            {
                yield break;
            }

            for (var i = weave.content.IndexOf(point) + 1; i < weave.content.Count; i++)
            {
                if (weave.content[i] is Gather or Choice)
                {
                    yield break;
                }

                yield return weave.content[i];
            }
        }

        private static string TitleOf(Ink.Parsed.Object point)
        {
            if (point is Choice choice)
            {
                return LabelOf(choice) ?? "(choice)";
            }

            var gather = (Gather)point;
            // The first line of the gather's own text.
            var text = new TitleText();
            foreach (var obj in BodyOf(gather))
            {
                if (obj is Weave)
                {
                    break;
                }

                if (obj is not (Text or ContentList or Tag or Expression))
                {
                    continue;
                }

                text.Append(obj);
                if (text.ToString().Contains('\n', StringComparison.Ordinal))
                {
                    break;
                }
            }

            var line = Shorten(text.ToString().Split('\n')[0]);
            // A gather with no text or label of its own has no title: it's drawn as an empty box.
            return line.Length > 0 ? line
                : gather.name is { Length: > 0 } label ? $"({label})"
                : string.Empty;
        }

        private string? RuntimePathOf(Ink.Parsed.Object point)
        {
            if (!_runtimeBuilt)
            {
                return null;
            }

            return point switch
            {
                Gather gather => gather.runtimeContainer?.path?.ToString(),
                Choice choice => choice.innerContentContainer?.path?.ToString(),
                _ => null,
            };
        }

        /// <summary>
        /// The edges the overview has no counterpart for: into each choice, and where content runs on into
        /// a gather without a divert.
        /// </summary>
        public IEnumerable<StoryEdge> Edges(
            ConditionFormatter conditions,
            Func<Ink.Parsed.Object?, SourceRange?> rangeOf
        )
        {
            foreach (var (point, id, _) in _points)
            {
                // The choice's text is the node's title, so the edge only needs any conditions.
                if (point is Choice choice && SectionOf(choice) is { } offering)
                {
                    yield return new StoryEdge(
                        offering.Id,
                        id,
                        StoryEdgeKind.Choice,
                        Range: rangeOf(choice),
                        Condition: conditions.For(choice, choice, offering.Anchor)
                    );
                }
            }

            if (!_runtimeBuilt)
            {
                yield break;
            }

            // Auto-entered gathers: the content before them runs straight on into them (the compiler
            // puts them in that content's container, rather than only reachable by name).
            foreach (var (point, id, _) in _points)
            {
                if (
                    point is Gather gather
                    && gather.runtimeContainer is { parent: Ink.Runtime.Container parent } container
                    && parent.content.Contains(container)
                    && SectionBefore(gather) is { } before
                )
                {
                    yield return new StoryEdge(before.Id, id, StoryEdgeKind.FallThrough);
                }
            }

            // Loose ends: choices and gathers whose content runs out, joined to the next gather out.
            Dictionary<Ink.Runtime.Container, Ink.Parsed.Object> points = new(
                ReferenceEqualityComparer.Instance
            );
            foreach (var point in _story.FindAll<Ink.Parsed.Object>(o => o is Gather or Choice))
            {
                if (
                    (
                        point is Gather gather ? gather.runtimeContainer
                        : point is Choice choice ? choice.innerContentContainer
                        : null
                    ) is
                    { } container
                )
                {
                    points.TryAdd(container, point);
                }
            }

            foreach (var weave in _story.FindAll<Weave>())
            {
                foreach (var resolve in weave.gatherPointsToResolve ?? [])
                {
                    if (
                        resolve.targetRuntimeObj is not Ink.Runtime.Container target
                        || !points.TryGetValue(target, out var gather)
                        || !_ids.TryGetValue(gather, out var to)
                        || resolve.divert?.parent is not Ink.Runtime.Container from
                        || !points.TryGetValue(from, out var looseEnd)
                        || BodyOf(looseEnd).Any(IsLeaving) // the compiler joins it up even after a divert
                    )
                    {
                        continue;
                    }

                    if (_ids.TryGetValue(looseEnd, out var fromId))
                    {
                        yield return new StoryEdge(fromId, to, StoryEdgeKind.FallThrough);
                    }
                }
            }
        }

        /// <summary>
        /// The section that runs on into an auto-entered gather: the previous gather at its level, or
        /// what the weave is in. Null if that content diverts away first.
        /// </summary>
        private Section? SectionBefore(Gather gather)
        {
            if (gather.parent is not Weave weave)
            {
                return null;
            }

            for (var i = weave.content.IndexOf(gather) - 1; i >= 0; i--)
            {
                var obj = weave.content[i];
                if (IsLeaving(obj))
                {
                    return null;
                }

                if (obj is Gather previous)
                {
                    return _ids.TryGetValue(previous, out var id)
                        ? new Section(id, previous)
                        : null;
                }
            }

            return SectionOf(weave);
        }
    }

    private static string Shorten(string text)
    {
        var squashed = string.Join(
            ' ',
            text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        );
        return squashed.Length > MaxLabelLength
            ? squashed[..(MaxLabelLength - 1)].TrimEnd() + "…"
            : squashed;
    }

    /// <summary>
    /// Shows source as the author wrote it. Mainly works out which conditions guard a divert: the choice's own <c>{conditions}</c>, and any conditional
    /// blocks (<c>{ cond: -> a | -> b }</c>, <c>- cond:</c> / <c>- else:</c> branches) it sits inside.
    /// </summary>
    private sealed class ConditionFormatter(
        Func<string?, string?> resolveFile,
        Func<string, string?>? sourceText
    )
    {
        /// <param name="start">The divert (or choice) to find the conditions of.</param>
        /// <param name="anchor">
        /// In the detailed graph, what starts the section the edge leaves from (a gather, choice or flow):
        /// conditional blocks around it guard getting there, not this way out, so they're left out.
        /// </param>
        public string? For(
            Ink.Parsed.Object start,
            Choice? choice,
            Ink.Parsed.Object? anchor = null
        )
        {
            List<string> parts = [];
            HashSet<Ink.Parsed.Object> outside = anchor is null
                ? []
                : new(anchor.ancestry, ReferenceEqualityComparer.Instance);
            for (
                Ink.Parsed.Object? node = start;
                node is not null and not FlowBase && !outside.Contains(node);
                node = node.parent
            )
            {
                if (
                    node is ConditionalSingleBranch branch
                    && node.parent is Conditional conditional
                )
                {
                    if (DescribeBranch(conditional, branch) is { } text)
                    {
                        parts.Insert(0, text);
                    }
                }
            }

            if (choice?.condition is { } choiceCondition)
            {
                var subs =
                    choiceCondition is MultipleConditionExpression
                        ? choiceCondition.content.OfType<Expression>()
                        : [choiceCondition];
                parts.InsertRange(0, subs.Select(Written));
            }

            if (parts.Count == 0)
            {
                return null;
            }

            var joined = string.Join(" ", parts.Select(p => "{" + p + "}"));
            return joined.Length > MaxConditionLength
                ? joined[..(MaxConditionLength - 1)].TrimEnd() + "…"
                : joined;
        }

        private string? DescribeBranch(Conditional conditional, ConditionalSingleBranch branch)
        {
            if (branch.isElse)
            {
                return "else";
            }

            // { cond: a | b }: the first branch is the condition, the second is "not".
            if (branch.isTrueBranch && conditional.initialCondition is { } initial)
            {
                return Written(initial);
            }

            if (
                branch.matchingEquality
                && conditional.initialCondition is { } subject
                && branch.ownExpression is { } value
            )
            {
                return $"{Written(subject)} == {Written(value)}";
            }

            return branch.ownExpression is { } own ? Written(own) : null;
        }

        /// <summary>An effect (assignment, increment, function call) as the author wrote it, without the <c>~</c>.</summary>
        public string Effect(Ink.Parsed.Object effect)
        {
            // A whole "~" line's span runs on to the start of the next line: take the rest of its first line.
            var metadata = effect.debugMetadata;
            if (
                metadata is { startLineNumber: > 0 }
                && resolveFile(metadata.fileName) is { } file
                && sourceText?.Invoke(file) is { } text
                && text.Split('\n') is var lines
                && metadata.startLineNumber <= lines.Length
            )
            {
                var line = lines[metadata.startLineNumber - 1];
                var start = Math.Clamp(metadata.startCharacterNumber - 1, 0, line.Length);
                var end =
                    metadata.endLineNumber == metadata.startLineNumber
                        ? Math.Clamp(metadata.endCharacterNumber - 1, start, line.Length)
                        : line.Length;
                var written = WithoutComment(line[start..end]).Trim().TrimStart('~').Trim();
                if (written.Length > 0)
                {
                    return Squash(written);
                }
            }

            return Squash(
                effect is VariableAssignment assignment
                    ? $"{(assignment.isNewTemporaryDeclaration ? "temp " : "")}{assignment.variableName} = {assignment.expression}"
                    : effect.ToString() ?? string.Empty
            );
        }

        /// <summary>The text before a <c>//</c> comment (outside of string literals).</summary>
        private static string WithoutComment(string text)
        {
            var quoted = false;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '"')
                {
                    quoted = !quoted;
                }
                else if (
                    !quoted
                    && text[i] == '/'
                    && i + 1 < text.Length
                    && text[i + 1] is '/' or '*'
                )
                {
                    return text[..i];
                }
            }

            return text;
        }

        /// <summary>The expression as the author wrote it (from the source), or ink's rendering if unavailable.</summary>
        private string Written(Expression expression)
        {
            var metadata = expression.debugMetadata;
            if (
                metadata is { startLineNumber: > 0 }
                && metadata.startLineNumber == metadata.endLineNumber
                && resolveFile(metadata.fileName) is { } file
                && sourceText?.Invoke(file) is { } text
            )
            {
                var lines = text.Split('\n');
                if (metadata.startLineNumber <= lines.Length)
                {
                    var line = lines[metadata.startLineNumber - 1];
                    var start = Math.Clamp(metadata.startCharacterNumber - 1, 0, line.Length);
                    var end = Math.Clamp(metadata.endCharacterNumber - 1, start, line.Length);
                    var written = line[start..end].Trim().TrimStart('{').TrimEnd(':', '}').Trim();
                    if (written.Length > 0)
                    {
                        return Squash(written);
                    }
                }
            }

            return Squash(expression.ToString() ?? string.Empty);
        }

        private static string Squash(string text) =>
            string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
