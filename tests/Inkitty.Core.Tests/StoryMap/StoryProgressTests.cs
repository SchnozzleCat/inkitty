using Inkitty.Core.Compilation;
using Inkitty.Core.Playback;
using Inkitty.Core.StoryMap;
using Inkitty.Core.Tests.Infrastructure;

namespace Inkitty.Core.Tests.StoryMap;

public class StoryProgressTests
{
    // "town" only diverts to its stitch, so it never outputs anything itself.
    private const string Story = """
        Crossroads.
        * [Forest] -> forest
        * [Town] -> town
        === forest ===
        Dark trees.
        * [Onwards] -> town
        === town ===
        -> square
        = square
        Busy square.
        * [Inn] Warm. -> END
        * [Back] -> forest
        """;

    private static (StoryProgress Progress, StoryGraph Graph) Play(params int[] choices) =>
        PlayStory(Story, choices);

    private static (StoryProgress Progress, StoryGraph Graph) PlayStory(
        string story,
        params int[] choices
    )
    {
        var snapshot = InMemoryProject.OneFile(story);
        var compiled = (CompileSucceeded)new InkCompilerService().Compile(snapshot);
        using var session = new PlaySession(compiled.Story, snapshot);
        List<StoryEvent> events = [.. session.ContinueUntilChoice(PlaybackBudget.Default)];
        foreach (var choice in choices)
        {
            events.Add(session.Choose(choice));
            events.AddRange(session.ContinueUntilChoice(PlaybackBudget.Default));
        }

        return (StoryProgress.Build(compiled.Graph, events, session.VisitCount), compiled.Graph);
    }

    private static (StoryProgress Progress, StoryGraph Graph) PlayTurns(
        string story,
        params int[] choices
    )
    {
        var snapshot = InMemoryProject.OneFile(story);
        var compiled = (CompileSucceeded)new InkCompilerService().Compile(snapshot);
        using var session = new PlaySession(compiled.Story, snapshot);
        List<StoryEvent> events = [.. session.ContinueUntilChoice(PlaybackBudget.Default)];
        foreach (var choice in choices)
        {
            events.Add(session.Choose(choice));
            events.AddRange(session.ContinueUntilChoice(PlaybackBudget.Default));
        }

        return (
            StoryProgress.Build(compiled.DetailedGraph, events, session.VisitCount),
            compiled.DetailedGraph
        );
    }

    [Test]
    public async Task Turns_go_through_the_tunnel_exit_each_return_was_made_by()
    {
        var (progress, graph) = PlayTurns(
            """
            -> hub
            === hub ===
            Hub.
            * [Fight] -> fight -> hub.after
            * [Rest] -> END
            = after
            After the fight.
            * [Done] -> END
            === fight ===
            You fight.
            * [Win] You win.
                ->->
            * [Lose] You lose.
                -> hospital ->
                ->->
            === hospital ===
            Patched up.
            ->->
            """,
            0,
            1
        );

        // Each "->->" has an exit of its own.
        await Assert.That(graph.Find("fight/->->1")!.Kind).IsEqualTo(StoryNodeKind.TunnelExit);
        await Assert
            .That(
                graph
                    .Edges.Where(e => e.Kind == StoryEdgeKind.ExitTunnel)
                    .Select(e => $"{e.From}->{e.To}")
            )
            .IsEquivalentTo([
                "fight/c1->fight/->->1",
                "fight/c2->fight/->->2",
                "hospital->hospital/->->1",
            ]);

        // Lose: into the hospital and out, then out of the fight from the "->->" under Lose.
        await Assert
            .That(progress.Path)
            .IsEquivalentTo([
                "hub",
                "hub/c1",
                "fight",
                "fight/c2",
                "hospital",
                "hospital/->->1",
                "fight/->->2",
                "hub.after",
            ]);
        await Assert.That(progress.TookEdge("hospital", "hospital/->->1")).IsTrue();
        await Assert.That(progress.TookEdge("fight/c2", "fight/->->2")).IsTrue();
        await Assert.That(progress.WasVisited("fight/->->1")).IsFalse(); // Win wasn't taken
        await Assert.That(progress.TookEdge("hub/c1", "hub.after", "fight")).IsTrue();
    }

    [Test]
    public async Task Turns_follow_the_playthrough_through_gathers_and_choices()
    {
        var (progress, _) = PlayTurns(
            """
            -> hub
            === hub ===
            You stand at a fork.
            * [Left] Left you go.
            * [Right] Right you go.
                * * [Fast] Quickly.
                * * [Slow] Slowly.
                - - (arrived) Either way, you arrive.
            - Back together.
            * [Done] -> ending
            === ending ===
            The end.
            - -> END
            """,
            1,
            0,
            0
        );

        await Assert
            .That(progress.Path)
            .IsEquivalentTo([
                "hub",
                "hub/c2",
                "hub/c3",
                "hub.arrived",
                "hub/g1",
                "hub/c5",
                "ending",
                "ending/g1",
                StoryGraph.EndId,
            ]);
        await Assert.That(progress.TookEdge("hub", "hub/c2")).IsTrue();
        await Assert.That(progress.TookEdge("hub/c2", "hub/c3")).IsTrue();
        await Assert.That(progress.TookEdge("hub/c3", "hub.arrived")).IsTrue();
        await Assert.That(progress.TookEdge("hub.arrived", "hub/g1")).IsTrue();
        await Assert.That(progress.TookEdge("hub/c5", "ending")).IsTrue(); // "Done" shows nothing itself
        await Assert.That(progress.WasVisited("hub/c1")).IsFalse(); // Left wasn't taken
        await Assert.That(progress.VisitCount("hub/g1")).IsEqualTo(1);
        await Assert.That(progress.WasVisited("ending/g1")).IsTrue(); // silent, but passed through to END
    }

    [Test]
    public async Task Fresh_story_is_at_the_start()
    {
        var (progress, _) = Play();

        await Assert.That(progress.Path).IsEquivalentTo([StoryGraph.StartId]);
        await Assert.That(progress.CurrentNode).IsEqualTo(StoryGraph.StartId);
        await Assert.That(progress.Current?.Line).IsEqualTo(1);
        await Assert.That(progress.OfferedChoices.Select(c => c.Line)).IsEquivalentTo([2, 3]);
    }

    [Test]
    public async Task Path_follows_choices_and_fills_in_silent_knots()
    {
        var (progress, graph) = Play(0, 0); // forest, then onwards to town (which diverts straight to its square)

        await Assert
            .That(progress.Path)
            .IsEquivalentTo([StoryGraph.StartId, "forest", "town", "town.square"]);
        await Assert.That(progress.CurrentNode).IsEqualTo("town.square");
        await Assert.That(progress.WasVisited("town")).IsTrue();
        await Assert.That(progress.TookEdge("forest", "town")).IsTrue();
        await Assert.That(progress.TookEdge(StoryGraph.StartId, "town")).IsFalse();
        foreach (var (from, to) in progress.Path.Zip(progress.Path.Skip(1)))
        {
            await Assert.That(graph.HasEdge(from, to)).IsTrue();
        }
    }

    [Test]
    public async Task Revisits_are_counted_and_the_end_is_reached()
    {
        var (progress, _) = Play(1, 1, 0, 0); // town, back to forest, onwards to town, inn ("Back" is once-only)

        await Assert.That(progress.VisitCount("town.square")).IsEqualTo(2);
        await Assert.That(progress.VisitCount("forest")).IsEqualTo(1);
        await Assert.That(progress.HasEnded).IsTrue();
        await Assert.That(progress.CurrentNode).IsEqualTo(StoryGraph.EndId);
        await Assert.That(progress.OfferedChoices).IsEmpty();
    }

    // Two knots share one tunnel; each carries on from itself afterwards.
    private const string TunnelStory = """
        -> one
        === one ===
        One.
        -> shared -> two
        === two ===
        Two.
        -> shared -> three
        === three ===
        Three.
        * [Stop] -> END
        === shared ===
        Shared.
        ->->
        """;

    [Test]
    public async Task Tunnels_mark_the_call_and_the_way_on_from_the_caller()
    {
        var (progress, _) = PlayStory(TunnelStory);

        await Assert
            .That(progress.Path)
            .IsEquivalentTo(["one", "shared", "two", "shared", "three"]); // nothing is printed before "one"
        await Assert.That(progress.TookEdge("one", "shared", null)).IsTrue();
        await Assert.That(progress.TookEdge("one", "two", "shared")).IsTrue();
        await Assert.That(progress.TookEdge("two", "shared", null)).IsTrue();
        await Assert.That(progress.TookEdge("two", "three", "shared")).IsTrue();
        await Assert.That(progress.TookEdge("shared", "two")).IsFalse();
        await Assert.That(progress.VisitCount("shared")).IsEqualTo(2);
    }

    [Test]
    public async Task Ending_after_a_tunnel_takes_the_callers_edge_to_the_end()
    {
        var (progress, _) = PlayStory(
            """
            -> one
            === one ===
            One.
            -> shared -> END
            === shared ===
            Shared.
            ->->
            """
        );

        await Assert.That(progress.HasEnded).IsTrue();
        await Assert.That(progress.CurrentNode).IsEqualTo(StoryGraph.EndId);
        await Assert.That(progress.TookEdge("one", StoryGraph.EndId, "shared")).IsTrue();
    }

    [Test]
    public async Task Ending_on_the_line_after_a_tunnel_takes_the_callers_edge_to_the_end()
    {
        var (progress, _) = PlayStory(
            """
            -> one
            === one ===
            One.
            -> shared ->
            -> END
            === shared ===
            Shared.
            ->->
            """
        );

        await Assert.That(progress.CurrentNode).IsEqualTo(StoryGraph.EndId);
        await Assert.That(progress.TookEdge("one", StoryGraph.EndId, null)).IsTrue();
        await Assert.That(progress.TookEdge("shared", StoryGraph.EndId)).IsFalse();
    }

    [Test]
    public async Task A_divert_inside_a_tunnel_still_returns_to_the_caller()
    {
        var (progress, _) = PlayStory(
            """
            -> one
            === one ===
            One.
            -> shared -> two
            === two ===
            Two.
            -> END
            === shared ===
            Shared.
            -> inside
            === inside ===
            Inside.
            ->->
            """
        );

        await Assert
            .That(progress.Path)
            .IsEquivalentTo(["one", "shared", "inside", "two", StoryGraph.EndId]);
        await Assert.That(progress.TookEdge("one", "shared", null)).IsTrue();
        await Assert.That(progress.TookEdge("shared", "inside", null)).IsTrue();
        await Assert.That(progress.TookEdge("one", "two", "shared")).IsTrue();
        await Assert.That(progress.TookEdge("two", StoryGraph.EndId, null)).IsTrue();
    }

    [Test]
    public async Task Nested_tunnels_return_through_each_caller()
    {
        var (progress, _) = PlayStory(
            """
            -> one
            === one ===
            One.
            -> outer -> two
            === two ===
            Two.
            -> END
            === outer ===
            Outer.
            -> inner -> back
            = back
            ->->
            === inner ===
            Inner.
            ->->
            """
        );

        await Assert.That(progress.TookEdge("one", "outer", null)).IsTrue();
        await Assert.That(progress.TookEdge("outer", "inner", null)).IsTrue();
        await Assert.That(progress.TookEdge("one", "two", "outer")).IsTrue();
        await Assert.That(progress.TookEdge("two", StoryGraph.EndId, null)).IsTrue();
    }

    [Test]
    public async Task Leaving_a_tunnel_with_tunnel_onwards_takes_that_edge()
    {
        var (progress, _) = PlayStory(
            """
            -> one
            === one ===
            One.
            -> shared -> two
            === two ===
            Two.
            -> END
            === shared ===
            Shared.
            ->-> escape
            === escape ===
            Escape.
            -> END
            """
        );

        await Assert
            .That(progress.Path)
            .IsEquivalentTo(["one", "shared", "escape", StoryGraph.EndId]);
        await Assert.That(progress.TookEdge("shared", "escape", null)).IsTrue();
        await Assert.That(progress.TookEdge("one", "two", "shared")).IsFalse();
        await Assert.That(progress.TookEdge("escape", StoryGraph.EndId, null)).IsTrue();
    }

    [Test]
    public async Task File_progress_marks_visited_current_and_choice_lines()
    {
        var (progress, _) = Play(0);
        var file = progress.ForFile("main.ink");

        await Assert.That(file.VisitedLines).IsEquivalentTo([1, 2, 5]); // crossroads, the chosen choice, dark trees
        await Assert.That(file.CurrentLine).IsEqualTo(5);
        await Assert.That(file.ChoiceLines).IsEquivalentTo([6]);
        await Assert.That(progress.ForFile("other.ink").IsEmpty).IsTrue();
    }
}
