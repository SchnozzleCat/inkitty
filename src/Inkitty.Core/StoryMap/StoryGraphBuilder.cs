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
    public static StoryGraph Build(
        Story story,
        string mainFile,
        Func<string?, string?> resolveFile,
        Func<string, string?>? sourceText = null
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

            var ownerId = NodeOf(owner);
            if (TargetOf(divert) is not { } to || ownerId is null)
            {
                continue; // variable divert target, or unresolved (compile error)
            }

            // "-> DONE" in a thread, or after threading in choices, ends that flow and shows the gathered
            // choices: the story goes on, so it isn't a way to the end. Once a choice is taken, though, its
            // thread is the main flow, and DONE in the choice's body does stop the story.
            if (divert.isDone && threaded.Contains(ownerId) && EnclosingChoice(divert) is null)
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
            // nothing to draw. Likewise a divert to a label in the same knot/stitch is a loop within it.
            if (to == ownerId && (divert.isTunnel || divert.targetContent is Choice or Gather))
            {
                continue;
            }

            // Tunnels come back to their caller, so there's no edge out of a tunnel for that: what follows
            // them on the line ("-> a -> b -> c") happens in the caller, and is drawn from it. The choice and
            // conditions that led into the chain are on its first edge.
            if (TunnelsBefore(divert, ownerId) is { Count: > 0 } via)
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

            var choice = EnclosingChoice(divert);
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
                    conditions.For(divert, choice)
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

        if (edges.Any(e => e.To == StoryGraph.EndId))
        {
            nodes.Add(new StoryNode(StoryGraph.EndId, "END", StoryNodeKind.End, null));
        }

        return new StoryGraph(nodes, edges);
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

            if (TargetOf(divert) is { } target)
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
    private static string? TargetOf(Divert divert) =>
        divert switch
        {
            { isEnd: true } or { isDone: true } => StoryGraph.EndId,
            { targetContent: FlowBase { isFunction: false } flow } => NodeOf(flow),
            { targetContent: Choice or Gather } => NodeOf(divert.targetContent.ClosestFlowBase()),
            _ => null,
        };

    /// <summary>
    /// The tunnels before this divert in a chain like <c>-> a -> b -> c</c>, in order (ink parses a chain as
    /// sibling diverts on one line). Empty if it starts its line; tunnels into the caller itself are left
    /// out, as they have no edge. If one of them has a variable target the chain can't be followed, so
    /// this is empty too: the divert is drawn as an ordinary way out of the caller.
    /// </summary>
    private static List<string> TunnelsBefore(Divert divert, string ownerId)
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

            switch (TargetOf(previous))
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

        var text = new StringBuilder();
        foreach (
            var part in (IEnumerable<ContentList?>)[choice.startContent, choice.choiceOnlyContent]
        )
        {
            foreach (var piece in part?.FindAll<Text>() ?? [])
            {
                text.Append(piece.text);
            }
        }

        var label = string.Join(
            ' ',
            text.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        );
        return label.Length switch
        {
            0 => null,
            > MaxLabelLength => label[..(MaxLabelLength - 1)].TrimEnd() + "…",
            _ => label,
        };
    }

    /// <summary>
    /// Works out which conditions guard a divert: the choice's own <c>{conditions}</c>, and any conditional
    /// blocks (<c>{ cond: -> a | -> b }</c>, <c>- cond:</c> / <c>- else:</c> branches) it sits inside.
    /// </summary>
    private sealed class ConditionFormatter(
        Func<string?, string?> resolveFile,
        Func<string, string?>? sourceText
    )
    {
        public string? For(Divert divert, Choice? choice)
        {
            List<string> parts = [];
            for (
                Ink.Parsed.Object? node = divert;
                node is not null and not FlowBase;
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
