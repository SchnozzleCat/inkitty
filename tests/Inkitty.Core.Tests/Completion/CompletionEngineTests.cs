using Inkitty.Core.Completion;
using Inkitty.Core.Symbols;

namespace Inkitty.Core.Tests.Completion;

public class CompletionEngineTests
{
    private const string Story = """
        VAR coins = 3
        CONST MAX = 5
        LIST mood = calm, nervous
        EXTERNAL playSound(name)
        -> forest
        === forest ===
        * (light) [Light] -> clearing
        - (regroup) Hi.
        = clearing
        Grass.
        = path
        Path.
        === town ===
        = square
        Square.
        === function double(x) ===
        ~ temp result = x * 2
        ~ return result
        """;

    /// <summary>Completes at the <c>|</c> in <paramref name="line"/>, appended to the story after line <paramref name="afterLine"/>.</summary>
    private static CompletionResult? At(string line, int? afterLine = null)
    {
        var lines = Story.Split('\n').ToList();
        var insertAt = afterLine ?? lines.Count;
        var column = line.IndexOf('|', StringComparison.Ordinal) + 1;
        lines.Insert(insertAt, line.Replace("|", string.Empty, StringComparison.Ordinal));
        var text = string.Join('\n', lines);
        var defs = FallbackSymbolScanner.ScanDefinitions([("main.ink", text)]);
        return CompletionEngine.Complete(text, new SourcePosition(insertAt + 1, column), defs);
    }

    private static IEnumerable<string> Names(CompletionResult? result) =>
        result?.Items.Select(i => i.Text) ?? [];

    [Test]
    public async Task Divert_offers_knots_stitches_and_labels_but_not_variables()
    {
        var result = At("-> |");
        await Assert.That(result?.Context).IsEqualTo(CompletionContext.Divert);
        await Assert
            .That(Names(result))
            .Contains("forest")
            .And.Contains("town")
            .And.Contains("forest.clearing")
            .And.Contains("town.square")
            .And.Contains("forest.light")
            .And.Contains("END")
            .And.Contains("DONE");
        await Assert.That(Names(result)).DoesNotContain("coins").And.DoesNotContain("double");
    }

    [Test]
    public async Task Divert_inside_a_knot_names_its_own_stitches_and_labels_briefly()
    {
        var result = At("-> |", afterLine: 10); // inside forest.clearing
        await Assert
            .That(Names(result))
            .Contains("path")
            .And.Contains("light")
            .And.Contains("town.square");
        await Assert.That(Names(result)).DoesNotContain("forest.path");
        await Assert
            .That(result!.Items[0].Text)
            .IsEqualTo("clearing")
            .Or.IsEqualTo("path")
            .Or.IsEqualTo("light")
            .Or.IsEqualTo("regroup");
    }

    [Test]
    public async Task Divert_prefix_replaces_only_the_typed_word()
    {
        var result = At("* Go -> fo|");
        await Assert.That(result?.Prefix).IsEqualTo("fo");
        await Assert.That(result?.StartColumn).IsEqualTo(9);
    }

    [Test]
    public async Task Dotted_divert_offers_the_knots_children()
    {
        var result = At("-> town.|");
        await Assert.That(result?.Qualifier).IsEqualTo("town");
        await Assert.That(Names(result)).IsEquivalentTo(["square"]);
    }

    [Test]
    public async Task Threads_and_tunnels_complete_like_diverts()
    {
        await Assert.That(At("<- |")?.Context).IsEqualTo(CompletionContext.Divert);
        await Assert.That(At("-> forest ->|")?.Context).IsEqualTo(CompletionContext.Divert);
    }

    [Test]
    public async Task Logic_offers_functions_builtins_variables_and_read_counts()
    {
        var result = At("You have {|");
        await Assert.That(result?.Context).IsEqualTo(CompletionContext.Logic);
        await Assert
            .That(Names(result))
            .Contains("double")
            .And.Contains("playSound")
            .And.Contains("RANDOM")
            .And.Contains("TURNS_SINCE")
            .And.Contains("coins")
            .And.Contains("MAX")
            .And.Contains("mood")
            .And.Contains("forest")
            .And.Contains("forest.clearing")
            .And.Contains("forest.light");
    }

    [Test]
    public async Task Functions_insert_brackets_with_the_caret_inside()
    {
        var result = At("{dou|");
        var item = result!.Items.Single(i => i.Text == "double");
        await Assert.That(item.Kind).IsEqualTo(CompletionKind.Function);
        await Assert.That(item.Insert).IsEqualTo("double()");
        await Assert.That(item.CaretOffset).IsEqualTo(7);

        var turns = result.Items.Single(i => i.Text == "TURNS");
        await Assert.That(turns.CaretOffset).IsEqualTo(7); // no arguments: after the brackets
    }

    [Test]
    public async Task Tilde_lines_are_logic()
    {
        var result = At("~ coins = |");
        await Assert.That(result?.Context).IsEqualTo(CompletionContext.Logic);
        await Assert.That(Names(result)).Contains("coins");
    }

    [Test]
    public async Task Locals_of_the_enclosing_function_are_offered()
    {
        var result = At("~ return |");
        await Assert.That(Names(result)).Contains("x").And.Contains("result");
    }

    [Test]
    public async Task Prose_strings_and_comments_get_nothing()
    {
        await Assert.That(At("Just some te|")).IsNull();
        await Assert.That(At("~ playSound(\"do|")).IsNull();
        await Assert.That(At("{coins} // a no|")).IsNull();
        await Assert.That(At("{coins: rich|")).IsNull();
        await Assert.That(At("{&one|two")).IsNull();
        await Assert.That(At("{coins} and mo|")).IsNull();
    }

    [Test]
    public async Task New_names_get_nothing()
    {
        await Assert.That(At("~ temp |")).IsNull();
        await Assert.That(At("~ temp ne|")).IsNull();
    }

    [Test]
    public async Task A_temp_isnt_offered_in_its_own_declaration()
    {
        var result = At("~ temp total = |", afterLine: 18); // inside double, after "~ temp result"
        await Assert.That(Names(result)).Contains("result").And.Contains("x");
        await Assert.That(Names(result)).DoesNotContain("total");
    }

    [Test]
    public async Task Functions_without_parameters_put_the_caret_after_the_brackets()
    {
        const string text = """
            === function none() ===
            ~ return 1
            === function some(a) ===
            ~ return a
            {
            """;
        var defs = FallbackSymbolScanner.ScanDefinitions([("main.ink", text)]);
        var result = CompletionEngine.Complete(text, new SourcePosition(5, 2), defs, _ => text);
        await Assert.That(result!.Items.Single(i => i.Text == "none").CaretOffset).IsEqualTo(6);
        await Assert.That(result.Items.Single(i => i.Text == "some").CaretOffset).IsEqualTo(5);

        // Without the source, the caret goes inside (it may take arguments).
        var unknown = CompletionEngine.Complete(text, new SourcePosition(5, 2), defs);
        await Assert.That(unknown!.Items.Single(i => i.Text == "none").CaretOffset).IsEqualTo(5);
    }

    [Test]
    public async Task A_duplicate_keeps_its_highest_priority()
    {
        var range = new SourceRange("main.ink", new(1, 1), new(1, 2));
        List<SymbolDefinition> defs =
        [
            new("forest", "forest", SymbolKind.Knot, range),
            new("forest", "forest", SymbolKind.Knot, range),
        ];
        var result = CompletionEngine.Complete("-> f", new SourcePosition(1, 5), defs);
        await Assert.That(result!.Items.Count(i => i.Text == "forest")).IsEqualTo(1);
    }

    [Test]
    public async Task Var_and_const_initialisers_are_logic()
    {
        var result = At("VAR total = co|");
        await Assert.That(result?.Context).IsEqualTo(CompletionContext.Logic);
        await Assert.That(Names(result)).Contains("coins");
        await Assert.That(At("CONST LIMIT = M|")?.Context).IsEqualTo(CompletionContext.Logic);
        await Assert.That(At("VAR to|")).IsNull(); // the name itself is new
    }

    [Test]
    public async Task Dotted_logic_offers_list_items()
    {
        var defs = new List<SymbolDefinition>
        {
            new(
                "mood",
                "mood",
                SymbolKind.List,
                new SourceRange("main.ink", new(1, 6), new(1, 10))
            ),
            new(
                "calm",
                "mood.calm",
                SymbolKind.ListItem,
                new SourceRange("main.ink", new(1, 13), new(1, 17)),
                "mood"
            ),
        };
        var result = CompletionEngine.Complete("{mood.}", new SourcePosition(1, 7), defs);
        await Assert.That(Names(result)).IsEquivalentTo(["calm"]);
    }
}
