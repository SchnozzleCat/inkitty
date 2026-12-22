using Inkitty.Core.Compilation;
using Inkitty.Core.Playback;
using Inkitty.Core.StoryMap;
using Inkitty.Core.Tests.Infrastructure;

namespace Inkitty.Core.Tests.Playback;

public class PathFinderTests
{
    private const string Story = """
        VAR key = false
        -> hall
        === hall ===
        A hall.
        * [Left] -> library
        * [Right] -> garden
        + {key} [Open the vault] -> vault
        === library ===
        Books.
        * [Read] -> library.shelf
        * [Back] -> hall
        = shelf
        A key falls out.
        ~ key = true
        -> hall
        === garden ===
        Flowers.
        * [Back] -> hall
        === vault ===
        Gold.
        - (count) You count it.
        -> END
        """;

    private static (CompileSucceeded Compiled, StoryGraph Graph) Compile(string story)
    {
        var compiled = (CompileSucceeded)
            new InkCompilerService().Compile(InMemoryProject.OneFile(story));
        return (compiled, compiled.DetailedGraph);
    }

    /// <summary>Plays the found choices from the beginning and returns the visit count of the target.</summary>
    private static int Visits(CompileSucceeded compiled, ChoiceHistory history, string path)
    {
        using var session = new PlaySession(compiled.Story, compiled.Snapshot, seed: 1);
        var result = ReplayEngine.Replay(session, history, PlaybackBudget.Default);
        return result.Diverged ? -1 : session.VisitCount(path);
    }

    private static PathSearchResult Find(string nodeId, ChoiceHistory? from = null, int seed = 0)
    {
        var (compiled, graph) = Compile(Story);
        return PathFinder.Find(
            compiled.Story,
            1,
            from ?? ChoiceHistory.Empty,
            graph,
            nodeId,
            random: new Random(seed)
        );
    }

    [Test]
    public async Task Finds_the_fewest_choices_to_a_knot_behind_a_condition()
    {
        var (compiled, _) = Compile(Story);
        var result = Find("vault");

        await Assert.That(result.Found).IsTrue();
        // Left, Read (gets the key, back to the hall), then open the vault.
        await Assert.That(result.History!.Count).IsEqualTo(3);
        await Assert.That(Visits(compiled, result.History, "vault")).IsEqualTo(1);
    }

    [Test]
    public async Task Finds_stitches_gathers_and_the_end()
    {
        var (compiled, _) = Compile(Story);

        var shelf = Find("library.shelf");
        await Assert.That(shelf.History!.Count).IsEqualTo(2);
        await Assert.That(Visits(compiled, shelf.History, "library.shelf")).IsEqualTo(1);

        var count = Find("vault.count");
        await Assert.That(count.Found).IsTrue();

        var end = Find(StoryGraph.EndId);
        await Assert.That(end.History!.Count).IsEqualTo(3);
    }

    [Test]
    public async Task Searches_stories_whose_external_functions_have_an_ink_fallback()
    {
        var (compiled, graph) = Compile(
            """
            EXTERNAL hasKey()
            A door.
            * {hasKey()} [Open] -> vault
            * [Leave] -> END
            === vault ===
            Gold. -> END
            === function hasKey() ===
            ~ return true
            """
        );

        var result = PathFinder.Find(compiled.Story, 1, ChoiceHistory.Empty, graph, "vault");

        await Assert.That(result.Found).IsTrue();
        await Assert.That(Visits(compiled, result.History!, "vault")).IsEqualTo(1);
    }

    [Test]
    public async Task Continues_from_the_playthrough_so_far()
    {
        var (compiled, _) = Compile(Story);
        // Already went Left and Read: the key is found, so the vault is one choice away.
        var sofar = ChoiceHistory
            .Empty.Add(new RecordedChoice(0, RecordedChoice.Fingerprint("Left")))
            .Add(new RecordedChoice(0, RecordedChoice.Fingerprint("Read")));

        var result = Find("vault", sofar);

        await Assert.That(result.ChoicesAdded).IsEqualTo(1);
        await Assert.That(result.History!.Choices.Take(2)).IsEquivalentTo(sofar.Choices);
        await Assert.That(Visits(compiled, result.History, "vault")).IsEqualTo(1);
    }

    [Test]
    public async Task Picks_randomly_between_equally_short_ways()
    {
        var (compiled, graph) = Compile(
            """
            -> hub
            === hub ===
            * [North] -> meet
            * [South] -> meet
            * [East] -> meet
            === meet ===
            Met. -> END
            """
        );

        HashSet<string> firsts = [];
        for (var seed = 0; seed < 30; seed++)
        {
            var result = PathFinder.Find(
                compiled.Story,
                1,
                ChoiceHistory.Empty,
                graph,
                "meet",
                random: new Random(seed)
            );
            firsts.Add(result.History!.Choices[0].TextFingerprint);
        }

        await Assert.That(firsts.Count).IsGreaterThan(1);
    }

    [Test]
    public async Task Reports_when_there_is_no_way()
    {
        var (compiled, graph) = Compile(
            """
            -> a
            === a ===
            * [Go] -> END
            === unreachable ===
            Never. -> END
            """
        );

        var result = PathFinder.Find(compiled.Story, 1, ChoiceHistory.Empty, graph, "unreachable");

        await Assert.That(result.Found).IsFalse();
        await Assert.That(result.TimedOut).IsFalse();
        await Assert.That(graph.IsComplete).IsTrue();
        await Assert.That(result.StatesExplored).IsEqualTo(0); // the map shows there's no way
    }

    [Test]
    public async Task Distances_count_the_choices_still_needed_backwards_through_the_map()
    {
        var (_, graph) = Compile(Story);

        var toVault = PathFinder.Distances(graph, "vault");

        // Opening the vault is one choice from the hall; the library is one more (Back).
        await Assert.That(toVault["hall"]).IsEqualTo(1);
        await Assert.That(toVault["library"]).IsEqualTo(2);
        await Assert.That(toVault["library.shelf"]).IsEqualTo(1); // runs straight back to the hall
        await Assert.That(toVault.ContainsKey(StoryGraph.EndId)).IsFalse();
    }

    [Test]
    public async Task Searches_past_what_the_map_cant_follow()
    {
        // The map has no edge for a divert to a variable, so it can't rule out the vault.
        var (compiled, graph) = Compile(
            """
            VAR where = -> vault
            -> hall
            === hall ===
            * [Go] -> where
            === vault ===
            Gold. -> END
            """
        );

        var result = PathFinder.Find(compiled.Story, 1, ChoiceHistory.Empty, graph, "vault");

        await Assert.That(graph.IsComplete).IsFalse();
        await Assert.That(result.Found).IsTrue();
        await Assert.That(result.ChoicesAdded).IsEqualTo(1);
    }

    [Test]
    public async Task The_map_knows_which_choices_need_a_flag_and_what_sets_it()
    {
        var (_, graph) = Compile(Story);

        var open = graph.Nodes.Single(n => n.Title == "Open the vault");
        await Assert.That(open.Requires!).IsEquivalentTo(["key"]);
        await Assert.That(graph.Find("library.shelf")!.Sets!["key"]).IsTrue();
    }

    [Test]
    public async Task Heads_for_what_sets_a_flag_before_the_choice_that_needs_it()
    {
        // Many ways to wander around before the vault; only one room has the key.
        var (compiled, graph) = Compile(
            """
            VAR key = false
            -> hall
            === hall ===
            + [North] -> north
            + [South] -> south
            + [East] -> east
            + [West] -> west
            + {key} [Open the vault] -> vault
            === north ===
            + [Back] -> hall
            + [On] -> north_two
            = north_two
            + [Back] -> hall
            + [On] -> north
            === south ===
            + [Back] -> hall
            + [On] -> south_two
            = south_two
            + [Back] -> hall
            + [On] -> south
            === east ===
            + [Back] -> hall
            + [On] -> east_two
            = east_two
            + [Back] -> hall
            + [Take the key]
                ~ key = true
                -> hall
            === west ===
            + [Back] -> hall
            === vault ===
            Gold. -> END
            """
        );

        var result = PathFinder.Find(
            compiled.Story,
            1,
            ChoiceHistory.Empty,
            graph,
            "vault",
            random: new Random(0)
        );

        // East, On, Take the key, Open the vault.
        await Assert.That(result.ChoicesAdded).IsEqualTo(4);
        await Assert.That(Visits(compiled, result.History!, "vault")).IsEqualTo(1);
        await Assert.That(result.StatesExplored).IsLessThan(20); // straight there, not round every room
    }
}
