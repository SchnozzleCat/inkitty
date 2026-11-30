using Inkitty.Core.Compilation;
using Inkitty.Core.Symbols;
using Inkitty.Core.Tests.Infrastructure;

namespace Inkitty.Core.Tests.Symbols;

public class SymbolUsagesTests
{
    private static SymbolIndex Index(params (string Path, string Text)[] files) =>
        new InkCompilerService().Compile(InMemoryProject.Snapshot(files)).Symbols;

    private static SymbolDefinition Definition(
        SymbolIndex symbols,
        string qualifiedName,
        SymbolKind kind
    ) => symbols.Definitions.Single(d => d.QualifiedName == qualifiedName && d.Kind == kind);

    /// <summary>Each usage as "file:line:text" (definitions marked with a *), in the order returned.</summary>
    private static string[] Describe(IEnumerable<SymbolUsage> usages) =>
        [
            .. usages.Select(u =>
                $"{u.Range.File}:{u.Range.Line}:{u.Text}{(u.IsDefinition ? "*" : string.Empty)}"
            ),
        ];

    [Test]
    public async Task A_knot_is_found_in_diverts_read_counts_and_other_files()
    {
        var symbols = Index(
            ("main.ink", "INCLUDE forest.ink\n-> forest\n"),
            (
                "forest.ink",
                "=== forest ===\n{forest > 1: Again.}\n* [Deeper] -> forest.clearing\n= clearing\nGrass. -> END\n"
            )
        );

        var usages = SymbolUsages.Find(symbols, Definition(symbols, "forest", SymbolKind.Knot));

        await Assert
            .That(Describe(usages))
            .IsEquivalentTo([
                "forest.ink:1:forest*",
                "main.ink:2:forest",
                "forest.ink:2:forest",
                "forest.ink:3:forest",
            ]);
        await Assert.That(usages[0].IsDefinition).IsTrue();
    }

    [Test]
    public async Task A_variable_is_found_where_it_is_read_and_written_but_not_a_same_named_temporary()
    {
        var symbols = Index(
            (
                "main.ink",
                "VAR coins = 0\n~ coins = coins + 1\n~ coins++\nYou have {coins}.\n-> shop\n=== shop ===\n~ temp coins_left = 1\n{coins_left}\n-> END\n"
            )
        );

        var usages = SymbolUsages.Find(symbols, Definition(symbols, "coins", SymbolKind.Variable));

        await Assert.That(usages.Count(u => u.IsDefinition)).IsEqualTo(1);
        await Assert
            .That(usages.Where(u => !u.IsDefinition).Select(u => u.Range.Line))
            .IsEquivalentTo([2, 2, 3, 4]);
        await Assert.That(usages.All(u => u.Text == "coins")).IsTrue();
    }

    [Test]
    public async Task A_label_is_found_in_conditions_and_diverts()
    {
        var symbols = Index(
            ("main.ink", "-> start\n=== start ===\n* (opt) [A] A\n- {opt: Picked.} -> opt\n")
        );

        var usages = SymbolUsages.Find(symbols, Definition(symbols, "start.opt", SymbolKind.Label));

        await Assert.That(usages.Count).IsEqualTo(3);
        await Assert
            .That(usages.Where(u => !u.IsDefinition).Select(u => u.Range.Line))
            .IsEquivalentTo([4, 4]);
    }

    [Test]
    public async Task An_unused_symbol_has_just_its_definition()
    {
        var symbols = Index(("main.ink", "VAR unused = 1\n-> END\n"));

        var usages = SymbolUsages.Find(symbols, Definition(symbols, "unused", SymbolKind.Variable));

        await Assert.That(Describe(usages)).IsEquivalentTo(["main.ink:1:unused*"]);
    }

    [Test]
    public async Task Resolve_finds_the_symbol_again_after_its_position_changes()
    {
        var before = Index(("main.ink", "-> knot\n=== knot ===\n-> END\n"));
        var after = Index(("main.ink", "\n\n-> knot\n=== knot ===\n-> END\n"));
        var knot = Definition(before, "knot", SymbolKind.Knot);

        await Assert.That(SymbolUsages.Resolve(after, knot)?.Range.Line).IsEqualTo(4);
        await Assert.That(SymbolUsages.Resolve(Index(("main.ink", "-> END\n")), knot)).IsNull();
    }

    [Test]
    public async Task Locate_picks_out_the_name_in_its_line()
    {
        var symbols = Index(("main.ink", "VAR coins = 0\nYou have {coins}.\n-> END\n"));
        var usage = SymbolUsages.Find(symbols, Definition(symbols, "coins", SymbolKind.Variable))[
            1
        ];

        await Assert.That(SymbolUsages.Locate(usage, "You have {coins}.")).IsEqualTo((10, 5));
        await Assert.That(SymbolUsages.Locate(usage, "Nothing here.")).IsNull();
    }
}
