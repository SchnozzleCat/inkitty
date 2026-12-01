using Inkitty.Core.Playback;
using Inkitty.Core.Tests.Infrastructure;

namespace Inkitty.Core.Tests.Playback;

public class BreakpointStoreTests
{
    [Test]
    public async Task Breakpoints_are_kept_next_to_the_main_file()
    {
        await Assert
            .That(BreakpointStore.PathFor("/stories/cat", "main.ink"))
            .IsEqualTo(Path.Join("/stories/cat", "main.breakpoints.json"));
    }

    [Test]
    public async Task Breakpoints_round_trip_through_the_file()
    {
        using var dir = new TempDirectory();
        var store = new BreakpointStore(BreakpointStore.PathFor(dir.Path, "main.ink"));
        var created = new DateTimeOffset(2026, 12, 1, 10, 30, 0, TimeSpan.Zero);
        StoryBreakpoint[] saved =
        [
            new(
                "In the forest",
                42,
                ChoiceHistory
                    .Empty.Add(new RecordedChoice(0, RecordedChoice.Fingerprint("Go left")))
                    .Add(new RecordedChoice(2, RecordedChoice.Fingerprint("Light a torch"))),
                "chapters/forest.ink",
                7,
                created
            ),
            new("Beginning", 7, ChoiceHistory.Empty, null, null, created),
        ];

        await store.SaveAsync(saved);
        var loaded = store.Load();

        await Assert.That(loaded.Count).IsEqualTo(2);
        await Assert.That(loaded[0].Name).IsEqualTo("In the forest");
        await Assert.That(loaded[0].Seed).IsEqualTo(42);
        await Assert.That(loaded[0].File).IsEqualTo("chapters/forest.ink");
        await Assert.That(loaded[0].Line).IsEqualTo(7);
        await Assert.That(loaded[0].Created).IsEqualTo(created);
        await Assert.That(loaded[0].Choices.Choices).IsEquivalentTo(saved[0].Choices.Choices);
        await Assert.That(loaded[1].Line).IsNull();

        // A readable file, so it can be checked in and read in a diff.
        var json = await File.ReadAllTextAsync(store.Path);
        await Assert.That(json).Contains("\"name\": \"In the forest\"");
    }

    [Test]
    public async Task No_file_means_no_breakpoints()
    {
        using var dir = new TempDirectory();
        var store = new BreakpointStore(BreakpointStore.PathFor(dir.Path, "main.ink"));

        await Assert.That(store.Load()).IsEmpty();
    }

    [Test]
    public async Task Default_names_are_the_prose_shortened()
    {
        await Assert
            .That(StoryBreakpoint.NameFrom("  The forest   is dark.\n"))
            .IsEqualTo("The forest is dark.");
        var name = StoryBreakpoint.NameFrom(new string('a', 100));
        await Assert.That(name.Length).IsEqualTo(StoryBreakpoint.MaxDefaultNameLength);
        await Assert.That(name).EndsWith("…");
    }
}
