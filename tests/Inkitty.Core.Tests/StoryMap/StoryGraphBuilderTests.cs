using Inkitty.Core.Compilation;
using Inkitty.Core.StoryMap;
using Inkitty.Core.Tests.Infrastructure;

namespace Inkitty.Core.Tests.StoryMap;

public class StoryGraphBuilderTests
{
    private static StoryGraph Graph(params (string Path, string Text)[] files) =>
        new InkCompilerService().Compile(InMemoryProject.Snapshot(files)).Graph;

    private static string[] EdgeList(StoryGraph graph) =>
        [
            .. graph
                .Edges.Select(e =>
                    $"{e.From}->{e.To}:{e.Kind}"
                    + (e.Label is null ? "" : $":{e.Label}")
                    + (e.ViaKey is null ? "" : $" via {e.ViaKey}")
                )
                .Order(),
        ];

    [Test]
    public async Task Knots_stitches_and_diverts_become_nodes_and_edges()
    {
        var graph = Graph(
            (
                "main.ink",
                """
                -> forest
                === forest ===
                = clearing
                Trees. -> town
                === town ===
                Done. -> END
                """
            )
        );

        await Assert
            .That(graph.Nodes.Select(n => n.Id))
            .IsEquivalentTo(["(start)", "forest", "forest.clearing", "town", "(end)"]);
        await Assert
            .That(EdgeList(graph))
            .IsEquivalentTo([
                "(start)->forest:Divert",
                "forest->forest.clearing:Auto",
                "forest.clearing->town:Divert",
                "town->(end):Divert",
            ]);
        await Assert.That(graph.Find("forest.clearing")!.Parent).IsEqualTo("forest");
        await Assert.That(graph.Find("town")!.Range!.Value.Line).IsEqualTo(5);
    }

    [Test]
    public async Task Choice_diverts_are_labelled_with_the_choice_text()
    {
        var graph = Graph(
            (
                "main.ink",
                """
                -> hub
                === hub ===
                * [Go left] -> left
                * Go right[.] now
                    -> right
                * (named) {true} Third -> hub
                === left ===
                -> END
                === right ===
                -> END
                """
            )
        );

        await Assert.That(EdgeList(graph)).Contains("hub->left:Choice:Go left");
        await Assert.That(EdgeList(graph)).Contains("hub->right:Choice:Go right.");
        await Assert.That(EdgeList(graph)).Contains("hub->hub:Choice:Third");
    }

    [Test]
    public async Task Tunnels_and_threads_are_marked_and_functions_are_left_out()
    {
        var graph = Graph(
            (
                "main.ink",
                """
                -> a
                === a ===
                -> b ->
                <- c
                ~ f()
                -> END
                === b ===
                ->->
                === c ===
                * [Thread choice] -> END
                === function f() ===
                ~ return 1
                """
            )
        );

        await Assert.That(EdgeList(graph)).Contains("a->b:Tunnel");
        await Assert
            .That(EdgeList(graph).Where(e => e.StartsWith("b->", StringComparison.Ordinal)))
            .IsEmpty(); // returning has no edge
        await Assert.That(EdgeList(graph)).Contains("a->c:Thread");
        await Assert.That(graph.Nodes.Select(n => n.Id)).DoesNotContain("f");
    }

    [Test]
    public async Task Divert_target_arguments_and_values_are_not_edges()
    {
        var graph = Graph(
            (
                "main.ink",
                """
                VAR t = -> other
                -> hub
                === hub ===
                <- choices(-> hub)
                -> DONE
                = choices(-> back)
                + [Again] -> back
                === other ===
                -> END
                """
            )
        );

        await Assert
            .That(EdgeList(graph))
            .IsEquivalentTo([
                "(start)->hub:Divert",
                "hub->hub.choices:Thread",
                "other->(end):Divert",
            ]);
    }

    [Test]
    public async Task Done_in_threads_does_not_lead_to_the_end()
    {
        var graph = Graph(
            (
                "main.ink",
                """
                -> hub
                === hub ===
                <- extra
                + [Stay] -> hub
                + [Leave] -> plain
                = extra
                {true: -> DONE}
                + [Extra] -> hub
                + [Stop] -> DONE
                === plain ===
                -> DONE
                """
            )
        );

        var ends = graph
            .Edges.Where(e => e.To == StoryGraph.EndId)
            .Select(e => $"{e.From}:{e.Label}");
        await Assert.That(ends).IsEquivalentTo(["hub.extra:Stop", "plain:"]);
    }

    [Test]
    public async Task Tunnel_then_divert_goes_through_the_tunnel()
    {
        var graph = Graph(
            (
                "main.ink",
                """
                VAR yarn = 3
                -> cat
                === cat ===
                + {yarn > 0} [Throw]
                    -> yarnthrow -> cat
                * [Leave] -> END
                = yarnthrow
                ~ yarn--
                ->->
                """
            )
        );

        var cat = graph
            .Edges.Where(e => e.From == "cat" || e.To == "cat")
            .Select(e => $"{e.From}->{e.To}:{e.Kind}:{e.Label}:{e.Condition}")
            .Order();
        await Assert
            .That(cat)
            .IsEquivalentTo([
                "(start)->cat:Divert::",
                "cat->(end):Choice:Leave:",
                "cat->cat.yarnthrow:Tunnel:Throw:{yarn > 0}",
            ]);
    }

    [Test]
    public async Task Tunnel_chains_are_drawn_from_the_caller()
    {
        var graph = Graph(
            (
                "main.ink",
                """
                -> hub
                === hub ===
                -> a -> b -> after
                -> a -> b ->
                -> END
                === a ===
                ->->
                === b ===
                ->-> elsewhere
                === after ===
                -> END
                === elsewhere ===
                -> END
                """
            )
        );

        await Assert
            .That(EdgeList(graph))
            .IsEquivalentTo([
                "(start)->hub:Divert",
                "after->(end):Divert",
                "b->elsewhere:TunnelOnwards",
                "elsewhere->(end):Divert",
                "hub->(end):Divert",
                "hub->a:Tunnel",
                "hub->after:AfterTunnel via a, b",
                "hub->b:Tunnel via a",
            ]);
    }

    [Test]
    public async Task Each_caller_of_a_tunnel_carries_on_from_itself()
    {
        var graph = Graph(
            (
                "main.ink",
                """
                -> one
                === one ===
                -> shared -> two
                === two ===
                -> shared -> END
                === shared ===
                ->->
                """
            )
        );

        await Assert
            .That(EdgeList(graph))
            .IsEquivalentTo([
                "(start)->one:Divert",
                "one->shared:Tunnel",
                "one->two:AfterTunnel via shared",
                "two->(end):AfterTunnel via shared",
                "two->shared:Tunnel",
            ]);
    }

    [Test]
    public async Task Tunnels_into_the_callers_own_knot_have_no_edge()
    {
        var graph = Graph(
            (
                "main.ink",
                """
                -> hub
                === hub ===
                -> a -> loop -> b -> after
                - (loop)
                ->->
                === a ===
                ->->
                === b ===
                ->->
                === after ===
                -> END
                """
            )
        );

        await Assert
            .That(EdgeList(graph))
            .IsEquivalentTo([
                "(start)->hub:Divert",
                "after->(end):Divert",
                "hub->a:Tunnel",
                "hub->after:AfterTunnel via a, b",
                "hub->b:Tunnel via a",
            ]);
    }

    [Test]
    public async Task A_chain_through_a_variable_tunnel_is_drawn_from_the_caller()
    {
        var graph = Graph(
            (
                "main.ink",
                """
                VAR t = -> a
                -> hub
                === hub ===
                -> t -> after
                === a ===
                ->->
                === after ===
                -> END
                """
            )
        );

        await Assert.That(EdgeList(graph)).Contains("hub->after:Divert");
        await Assert.That(graph.Edges.Any(e => e.Via is not null)).IsFalse();
    }

    [Test]
    public async Task Graph_is_built_across_included_files()
    {
        var graph = Graph(
            ("main.ink", "INCLUDE other.ink\n-> other_knot"),
            ("other.ink", "=== other_knot ===\nHello\n-> END")
        );

        await Assert.That(graph.Find("other_knot")!.Range!.Value.File).IsEqualTo("other.ink");
        await Assert.That(graph.HasEdge(StoryGraph.StartId, "other_knot")).IsTrue();
    }

    [Test]
    public async Task Graph_survives_compile_errors()
    {
        var result = new InkCompilerService().Compile(
            InMemoryProject.OneFile("-> a\n=== a ===\n-> missing\n=== b ===\n-> a")
        );

        await Assert.That(result).IsTypeOf<CompileFailed>();
        await Assert.That(result.Graph.Nodes.Select(n => n.Id)).Contains("b");
        await Assert.That(result.Graph.HasEdge("b", "a")).IsTrue();
    }

    [Test]
    [Arguments("forest.clearing.2", "forest.clearing")]
    [Arguments("town.square.0.c-1", "town.square")]
    [Arguments("forest.0.c-0.7", "forest")]
    [Arguments("0.5", "(start)")]
    [Arguments("nowhere.0", null)]
    public async Task Runtime_paths_map_to_knots_and_stitches(string path, string? expected)
    {
        var graph = Graph(
            (
                "main.ink",
                "-> forest\n=== forest ===\nA\n-> forest.clearing\n= clearing\nB\n-> town\n=== town ===\n-> square\n= square\nC\n-> END"
            )
        );

        await Assert.That(graph.NodeForRuntimePath(path)).IsEqualTo(expected);
    }

    [Test]
    public async Task Conditions_are_shown_as_written()
    {
        var graph = Graph(
            (
                "main.ink",
                """
                VAR has_torch = false
                VAR coins = 2
                -> hub
                === hub ===
                * {has_torch} [Light] -> a
                *   { not has_torch }  {coins > 1} [Both] -> b
                * [Plain] -> c
                - { has_torch: -> a | -> b }
                {
                - coins > 3: -> c
                - else: -> a
                }
                { coins:
                - 1: -> b
                }
                -> c
                === a ===
                -> END
                === b ===
                -> END
                === c ===
                -> END
                """
            )
        );

        string[] ConditionsTo(string to) =>
            [
                .. graph
                    .Edges.Where(e => e.From == "hub" && e.To == to)
                    .Select(e => e.Condition ?? "(always)")
                    .Order(),
            ];

        await Assert
            .That(ConditionsTo("a"))
            .IsEquivalentTo(["{else}", "{has_torch}", "{has_torch}"]);
        await Assert
            .That(ConditionsTo("b"))
            .IsEquivalentTo(["{coins == 1}", "{else}", "{not has_torch} {coins > 1}"]);
        await Assert
            .That(ConditionsTo("c"))
            .IsEquivalentTo(["(always)", "(always)", "{coins > 3}"]);
        await Assert.That(graph.Edges.Single(e => e.Label == "Plain").IsConditional).IsFalse();
    }
}
