using Inkitty.Core.Compilation;
using Inkitty.Core.Diagnostics;
using Inkitty.Core.Symbols;
using Inkitty.Core.Tests.Infrastructure;

namespace Inkitty.Core.Tests.Symbols;

public class SymbolRenameTests
{
    private static SymbolIndex Index(params (string Path, string Text)[] files) =>
        new InkCompilerService().Compile(InMemoryProject.Snapshot(files)).Symbols;

    /// <summary>Applies a rename to the files' text, the way the editor does.</summary>
    private static Dictionary<string, string> Rename(
        (string Path, string Text)[] files,
        string file,
        string needle,
        string newName,
        int occurrence = 1
    )
    {
        var symbols = Index(files);
        var text = files.Single(f => f.Path == file).Text;
        var target = SymbolRename.FindAt(symbols, file, At(text, needle, occurrence))
            ?? throw new InvalidOperationException($"nothing to rename at '{needle}'");
        var edits = SymbolRename.EditsFor(symbols, target);

        Dictionary<string, string> result = [];
        foreach (var (path, original) in files)
        {
            var lines = original.Split('\n');
            foreach (
                var edit in edits
                    .Where(e => e.Range.File == path)
                    .OrderByDescending(e => e.Range.Start)
            )
            {
                var line = lines[edit.Range.Line - 1];
                var (start, length) = SymbolRename.Locate(edit, line)
                    ?? throw new InvalidOperationException(
                        $"edit {edit} doesn't cover '{edit.OldText}'"
                    );
                lines[edit.Range.Line - 1] = line[..start] + newName + line[(start + length)..];
            }

            result[path] = string.Join('\n', lines);
        }

        return result;
    }

    private static SourcePosition At(string text, string needle, int occurrence = 1)
    {
        var index = -1;
        for (var n = 0; n < occurrence; n++)
        {
            index = text.IndexOf(needle, index + 1, StringComparison.Ordinal);
        }

        var line = text[..index].Count(c => c == '\n') + 1;
        var column = index - text.LastIndexOf('\n', Math.Max(0, index - 1));
        return new SourcePosition(line, column + (line == 1 ? 1 : 0));
    }

    private static async Task AssertCompiles(Dictionary<string, string> files)
    {
        var result = new InkCompilerService().Compile(
            InMemoryProject.Snapshot([.. files.Select(f => (f.Key, f.Value))])
        );
        await Assert
            .That(result.Issues.Where(i => i.Severity.IsError).Select(i => i.Message))
            .IsEmpty();
    }

    [Test]
    public async Task Knots_are_renamed_in_diverts_read_counts_and_other_files()
    {
        (string, string)[] files =
        [
            ("main.ink", "INCLUDE forest.ink\n-> forest\n"),
            (
                "forest.ink",
                "=== forest ===\n{forest > 1: Again.}\n* [Deeper] -> forest.clearing\n= clearing\nGrass. -> END\n"
            ),
        ];

        var renamed = Rename(files, "forest.ink", "forest", "woods");

        await Assert.That(renamed["main.ink"]).IsEqualTo("INCLUDE forest.ink\n-> woods\n");
        await Assert
            .That(renamed["forest.ink"])
            .IsEqualTo(
                "=== woods ===\n{woods > 1: Again.}\n* [Deeper] -> woods.clearing\n= clearing\nGrass. -> END\n"
            );
        await AssertCompiles(renamed);
    }

    [Test]
    public async Task Stitches_are_renamed_from_a_reference()
    {
        (string, string)[] files =
        [
            (
                "main.ink",
                "-> forest\n=== forest ===\n-> clearing\n= clearing\nGrass. -> forest.clearing\n"
            ),
        ];

        var renamed = Rename(files, "main.ink", "clearing", "glade");

        await Assert
            .That(renamed["main.ink"])
            .IsEqualTo("-> forest\n=== forest ===\n-> glade\n= glade\nGrass. -> forest.glade\n");
        await AssertCompiles(renamed);
    }

    [Test]
    public async Task Labels_are_renamed_with_their_diverts_and_conditions()
    {
        (string, string)[] files =
        [
            ("main.ink", "-> start\n=== start ===\n* (opt) [A] A\n- {opt: Picked.} -> opt\n"),
        ];

        var renamed = Rename(files, "main.ink", "(opt", "chosen");

        await Assert
            .That(renamed["main.ink"])
            .IsEqualTo(
                "-> start\n=== start ===\n* (chosen) [A] A\n- {chosen: Picked.} -> chosen\n"
            );
        await AssertCompiles(renamed);
    }

    [Test]
    public async Task Variables_are_renamed_where_they_are_read_and_written()
    {
        (string, string)[] files =
        [
            (
                "main.ink",
                "VAR coins = 0\n~ coins = coins + 1\n~ coins++\n~ coins += 2\nYou have {coins}.\n-> END\n"
            ),
        ];

        var renamed = Rename(files, "main.ink", "coins", "gold", occurrence: 3);

        await Assert
            .That(renamed["main.ink"])
            .IsEqualTo(
                "VAR gold = 0\n~ gold = gold + 1\n~ gold++\n~ gold += 2\nYou have {gold}.\n-> END\n"
            );
        await AssertCompiles(renamed);
    }

    [Test]
    public async Task Constants_temporaries_and_parameters_are_renamed()
    {
        (string, string)[] files =
        [
            (
                "main.ink",
                "CONST START = 3\n~ temp n = add(START)\n{n}\n-> END\n=== function add(x) ===\n~ temp y = x + 1\n~ return y\n"
            ),
        ];

        var constant = Rename(files, "main.ink", "START", "BEGIN");
        await Assert
            .That(constant["main.ink"])
            .StartsWith("CONST BEGIN = 3\n~ temp n = add(BEGIN)\n");
        await AssertCompiles(constant);

        var parameter = Rename(files, "main.ink", "x", "amount");
        await Assert
            .That(parameter["main.ink"])
            .EndsWith("=== function add(amount) ===\n~ temp y = amount + 1\n~ return y\n");
        await AssertCompiles(parameter);

        var temporary = Rename(files, "main.ink", "n =", "total");
        await Assert.That(temporary["main.ink"]).Contains("~ temp total = add(START)\n{total}\n");
        await AssertCompiles(temporary);
    }

    [Test]
    public async Task Same_names_in_other_knots_are_left_alone()
    {
        (string, string)[] files =
        [
            (
                "main.ink",
                "-> a\n=== a ===\n-> end\n= end\n-> b\n=== b ===\n-> end\n= end\n-> END\n"
            ),
        ];

        var renamed = Rename(files, "main.ink", "end", "finish");

        await Assert
            .That(renamed["main.ink"])
            .IsEqualTo(
                "-> a\n=== a ===\n-> finish\n= finish\n-> b\n=== b ===\n-> end\n= end\n-> END\n"
            );
    }

    [Test]
    public async Task Invalid_or_clashing_names_are_refused()
    {
        var symbols = Index(
            (
                "main.ink",
                "VAR coins = 0\n-> forest\n=== forest ===\n-> END\n= clearing\n-> END\n=== town ===\n= clearing\n-> END\n"
            )
        );
        var coins = symbols.Definitions.Single(d => d.Name == "coins");
        var clearing = symbols.Definitions.Single(d => d.QualifiedName == "forest.clearing");

        await Assert.That(SymbolRename.Validate(symbols, coins, "gold")).IsNull();
        await Assert.That(SymbolRename.Validate(symbols, coins, "two words")).IsNotNull();
        await Assert.That(SymbolRename.Validate(symbols, coins, "123")).IsNotNull();
        await Assert.That(SymbolRename.Validate(symbols, coins, "temp")).IsNotNull();
        await Assert.That(SymbolRename.Validate(symbols, coins, "RANDOM")).IsNotNull();
        await Assert.That(SymbolRename.Validate(symbols, coins, "forest")).IsNotNull(); // a knot
        await Assert.That(SymbolRename.Validate(symbols, clearing, "forest")).IsNotNull(); // stitches can't shadow knots

        // A stitch of the same name in another knot is fine.
        var townClearing = symbols.Definitions.Single(d => d.QualifiedName == "town.clearing");
        await Assert.That(SymbolRename.Validate(symbols, clearing, "square")).IsNull();
        await Assert.That(townClearing.Name).IsEqualTo("clearing");
    }

    [Test]
    public async Task Lists_and_externals_cant_be_renamed()
    {
        await Assert.That(SymbolRename.CanRename(SymbolKind.List)).IsFalse();
        await Assert.That(SymbolRename.CanRename(SymbolKind.ListItem)).IsFalse();
        await Assert.That(SymbolRename.CanRename(SymbolKind.External)).IsFalse();
        await Assert.That(SymbolRename.CanRename(SymbolKind.Label)).IsTrue();
    }
}
