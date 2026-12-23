using Inkitty.Core.Compilation;
using Inkitty.Core.StoryMap;
using Inkitty.Core.Tests.Infrastructure;

namespace Inkitty.Core.Tests.StoryMap;

public class StoryGraphBuilderTests
{
    private static StoryGraph Graph(params (string Path, string Text)[] files) =>
        new InkCompilerService().Compile(InMemoryProject.Snapshot(files)).Graph;

    private static StoryGraph Turns(string story) =>
        new InkCompilerService().Compile(InMemoryProject.OneFile(story)).DetailedGraph;

    private const string Weave = """
        -> hub
        === hub ===
        You stand at a fork.
        * [Left] Left you go.
        * [Right] Right you go.
            * * [Fast] Quickly.
            * * [Slow] Slowly.
            - - (arrived) Either way, you arrive.
        - Back together.
        * [Again] -> hub
        * [Done] -> END
        """;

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

    [Test]
    public async Task Overview_has_no_gathers_or_choices()
    {
        var graph = Graph(("main.ink", Weave));

        await Assert
            .That(graph.Nodes.Select(n => n.Id))
            .IsEquivalentTo(["(start)", "hub", "(end)"]);
    }

    [Test]
    public async Task Turns_give_every_choice_and_gather_a_node()
    {
        var graph = Turns(Weave);

        await Assert
            .That(graph.Nodes.Select(n => $"{n.Id}:{n.Kind}:{n.Title}"))
            .IsEquivalentTo([
                "(start):Start:Beginning",
                "hub:Knot:hub",
                "hub/c1:Choice:Left",
                "hub/c2:Choice:Right",
                "hub/c3:Choice:Fast",
                "hub/c4:Choice:Slow",
                "hub.arrived:Gather:Either way, you arrive.",
                "hub/g1:Gather:Back together.",
                "hub/c5:Choice:Again",
                "hub/c6:Choice:Done",
                "(end):End:END",
            ]);
        await Assert.That(graph.Find("hub/g1")!.Parent).IsEqualTo("hub");
        await Assert.That(graph.Find("hub/g1")!.Range!.Value.Line).IsEqualTo(9);
        await Assert
            .That(EdgeList(graph))
            .IsEquivalentTo([
                "(start)->hub:Divert",
                "hub->hub/c1:Choice",
                "hub->hub/c2:Choice",
                "hub/c1->hub/g1:FallThrough", // a choice that runs out falls through to the gather
                "hub/c2->hub/c3:Choice",
                "hub/c2->hub/c4:Choice",
                "hub/c3->hub.arrived:FallThrough",
                "hub/c4->hub.arrived:FallThrough",
                "hub.arrived->hub/g1:FallThrough",
                "hub/g1->hub/c5:Choice",
                "hub/g1->hub/c6:Choice",
                "hub/c5->hub:Divert",
                "hub/c6->(end):Divert",
            ]);
    }

    [Test]
    public async Task Titles_leave_out_tags_and_mark_logic_without_text()
    {
        var graph = Turns(
            """
            VAR name = "Ann"
            * [Greet {name} #polite] Hello.
            * Wave #friendly
            * [Ask {who("guard")} #a #b] Who?
            * [{name}] Name.
            * [{name == "Ann":Run}, now] Go.
            - Later {name} left. #late
            -> END
            === function who(role)
            ~ return role
            """
        );

        await Assert
            .That(graph.Nodes.Where(n => n.Kind == StoryNodeKind.Choice).Select(n => n.Title))
            .IsEquivalentTo(["Greet …", "Wave", "Ask …", "…", "Run, now"]);
        await Assert
            .That(graph.Nodes.Single(n => n.Kind == StoryNodeKind.Gather).Title)
            .IsEqualTo("Later … left.");
    }

    [Test]
    public async Task Turns_run_on_into_gathers_without_choices_before_them()
    {
        var graph = Turns(
            """
            -> a
            === a ===
            First.
            - Second.
            - (third) Third. -> END
            """
        );

        await Assert
            .That(EdgeList(graph))
            .IsEquivalentTo([
                "(start)->a:Divert",
                "a->a/g1:FallThrough",
                "a/g1->a.third:FallThrough",
                "a.third->(end):Divert",
            ]);
    }

    [Test]
    public async Task Turns_divert_to_labels_lead_to_their_gather()
    {
        var graph = Turns(
            """
            -> a
            === a ===
            - (top) Top.
            * [Loop] -> top
            * [Other] -> b.mid
            === b ===
            Before.
            * [Pick] Picked.
            - (mid) Middle. -> END
            """
        );

        await Assert.That(EdgeList(graph)).Contains("a/c1->a.top:Divert"); // Loop
        await Assert.That(EdgeList(graph)).Contains("a/c2->b.mid:Divert"); // Other
        await Assert.That(EdgeList(graph)).Contains("b/c1->b.mid:FallThrough"); // Pick
    }

    private const string Shop = """
        VAR coins = 0
        VAR mood = "fine"
        ~ coins = 5
        -> shop
        === shop ===
        ~ temp price = cost(2)
        ~ coins -= price // pay up
        * [Buy]
            ~ coins++
            ~ log("bought")
            You buy it. {coins > 3: Rich.}
        * [Leave]
            ~ mood = "sad"
        - (after) Bye.
        ~ coins += 1
        -> END
        === function cost(n) ===
        ~ coins = coins
        ~ return n * 2
        === function log(x) ===
        ~ return
        """;

    [Test]
    public async Task Effects_are_listed_as_written_on_the_node_they_happen_in()
    {
        var graph = Graph(("main.ink", Shop));

        // Global VARs aren't effects, and what functions do shows only as the call.
        await Assert.That(graph.Find("(start)")!.Effects!).IsEquivalentTo(["coins = 5"]);
        await Assert
            .That(graph.Find("shop")!.Effects!)
            .IsEquivalentTo([
                "temp price = cost(2)",
                "coins -= price",
                "coins++",
                "log(\"bought\")",
                "mood = \"sad\"",
                "coins += 1",
            ]);
        await Assert.That(graph.Nodes.Select(n => n.Id)).DoesNotContain("cost");
    }

    [Test]
    public async Task Turns_effects_belong_to_their_choice_or_gather()
    {
        var graph = Turns(Shop);

        await Assert
            .That(graph.Find("shop")!.Effects!)
            .IsEquivalentTo(["temp price = cost(2)", "coins -= price"]);
        await Assert
            .That(graph.Find("shop/c1")!.Effects!)
            .IsEquivalentTo(["coins++", "log(\"bought\")"]);
        await Assert.That(graph.Find("shop/c2")!.Effects!).IsEquivalentTo(["mood = \"sad\""]);
        await Assert.That(graph.Find("shop.after")!.Effects!).IsEquivalentTo(["coins += 1"]);
    }
}
