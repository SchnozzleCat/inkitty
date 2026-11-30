using Inkitty.App.Tests.Infrastructure;
using Inkitty.Core.Diagnostics;
using Inkitty.Core.Symbols;

namespace Inkitty.App.Tests;

[NotInParallel("ui")]
public class NavigationTests
{
    [Test]
    public async Task Go_to_definition_opens_the_other_file_at_the_stitch() =>
        await HeadlessSession.Run(async () =>
        {
            var main = TestProjects.WriteMultiFile(out var root);
            File.AppendAllText(main, "\n=== shortcut ===\n-> forest.clearing\n");
            await using var app = AppFixture.Create();
            await app.OpenAsync(main);

            var mainDoc = app.Shell.ActiveDocument!;
            var lines = mainDoc.Document.Text.Split('\n');
            var line =
                Array.FindIndex(lines, l =>
                    l.Contains("-> forest.clearing", StringComparison.Ordinal)
                ) + 1;
            var column = lines[line - 1].IndexOf("clearing", StringComparison.Ordinal) + 2;

            await Assert.That(mainDoc.GoToDefinitionAt(new SourcePosition(line, column))).IsTrue();
            await UiTestHelpers.WaitUntil(() =>
                app.Shell.ActiveDocument?.RelativePath == "chapters/forest.ink"
                && app.Shell.ActiveDocument.Caret.Line > 1
            );

            await Assert
                .That(app.Shell.ActiveDocument!.RelativePath)
                .IsEqualTo("chapters/forest.ink");
            await Assert.That(app.Shell.ActiveDocument.Caret.Line).IsEqualTo(9); // "= clearing"
            await Assert.That(app.Shell.GoBackCommand.CanExecute(null)).IsTrue();

            app.Shell.GoBackCommand.Execute(null);
            await UiTestHelpers.WaitUntil(() =>
                app.Shell.ActiveDocument?.RelativePath == "main.ink"
            );
            await Assert.That(app.Shell.ActiveDocument!.RelativePath).IsEqualTo("main.ink");
        });

    [Test]
    public async Task Go_to_definition_works_while_index_is_stale() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            app.Project.RequestCompile(); // no-op; then type without waiting for the compile

            var main = app.Shell.ActiveDocument!;
            main.Document.Insert(0, "-> town\n");
            await Assert.That(app.Project.CurrentSymbols).IsNull();

            await Assert.That(main.GoToDefinitionAt(new SourcePosition(1, 5))).IsTrue();
            await UiTestHelpers.WaitUntil(() =>
                app.Shell.ActiveDocument?.RelativePath == "chapters/town.ink"
            );
            await Assert
                .That(app.Shell.ActiveDocument!.RelativePath)
                .IsEqualTo("chapters/town.ink");
        });

    [Test]
    public async Task Rename_changes_every_file_and_undoes_per_file() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var main = app.Shell.ActiveDocument!;
            var forest = app.Project.FindDocument("chapters/forest.ink")!;
            var town = app.Project.FindDocument("chapters/town.ink")!;

            // On the variable in "VAR has_torch", typed into the prompt as " lit_torch " (trimmed).
            main.Caret = PositionOf(main.Document.Text, "has_torch");
            app.Dialogs.NextText = " lit_torch ";
            await app.Shell.RenameSymbolCommand.ExecuteAsync(null);

            await Assert
                .That(app.Dialogs.TextPrompts)
                .IsEquivalentTo(["Rename the variable 'has_torch' to:"]);
            await Assert.That(main.Document.Text).DoesNotContain("has_torch");
            await Assert.That(main.Document.Text).Contains("VAR lit_torch = false");
            await Assert.That(main.Document.Text).Contains("* {lit_torch} [Light the torch first]");
            await Assert.That(main.Document.Text).Contains("~ lit_torch = true");
            await Assert.That(forest.Document.Text).Contains("~ lit_torch = true");
            await Assert.That(forest.IsDirty).IsTrue();
            await Assert.That(town.IsDirty).IsFalse();

            // It still compiles cleanly, and one undo puts a file back.
            await UiTestHelpers.WaitUntil(() => app.Project.CurrentSymbols is not null);
            await Assert.That(app.Project.Issues.Where(i => i.Severity.IsError)).IsEmpty();
            forest.Document.UndoStack.Undo();
            await Assert.That(forest.Document.Text).Contains("~ has_torch = true");
        });

    [Test]
    public async Task Rename_of_a_label_reaches_its_read_count_in_another_file() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var forest = app.Shell.OpenDocument(app.Project.Project.Find("chapters/forest.ink")!);
            var town = app.Project.FindDocument("chapters/town.ink")!;

            forest.Caret = PositionOf(forest.Document.Text, "light)");
            app.Dialogs.NextText = "torchlit";
            await app.Shell.RenameSymbolCommand.ExecuteAsync(null);

            await Assert.That(forest.Document.Text).Contains("* (torchlit) [Light a torch]");
            await Assert
                .That(town.Document.Text)
                .Contains("{forest.torchlit: Someone admires your torch.}");
        });

    [Test]
    public async Task Rename_refuses_a_clashing_name_and_changes_nothing() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var main = app.Shell.ActiveDocument!;
            var before = main.Document.Text;

            main.Caret = PositionOf(before, "light_torch ===");
            app.Dialogs.NextText = "start";
            await app.Shell.RenameSymbolCommand.ExecuteAsync(null);

            await Assert.That(app.Dialogs.Errors).Count().IsEqualTo(1);
            await Assert.That(app.Dialogs.Errors[0]).Contains("already a knot called 'start'");
            await Assert.That(main.Document.Text).IsEqualTo(before);
        });

    [Test]
    public async Task Rename_waits_for_the_compile_after_typing() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var main = app.Shell.ActiveDocument!;
            main.Document.Insert(
                main.Document.TextLength,
                "\n=== detour ===\n-> detour_end\n= detour_end\n-> END\n"
            );
            await Assert.That(app.Project.CurrentSymbols).IsNull();

            main.Caret = PositionOf(main.Document.Text, "detour_end\n=");
            app.Dialogs.NextText = "finish";
            await app.Shell.RenameSymbolCommand.ExecuteAsync(null);

            await Assert.That(main.Document.Text).Contains("=== detour ===\n-> finish\n= finish\n");
        });

    [Test]
    public async Task Find_references_lists_every_place_across_files_and_opens_them() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var main = app.Shell.ActiveDocument!;
            var references = app.Shell.Factory.ReferencesTool;

            main.Caret = PositionOf(main.Document.Text, "has_torch");
            await app.Shell.FindReferencesCommand.ExecuteAsync(null);

            await Assert.That(references.Target?.QualifiedName).IsEqualTo("has_torch");
            await Assert.That(app.Shell.Factory.IsToolVisible(references)).IsTrue();
            await Assert
                .That(references.Items.Select(i => i.Location))
                .IsEquivalentTo([
                    "main.ink:5",
                    "main.ink:15",
                    "main.ink:18",
                    "chapters/forest.ink:4",
                ]);
            await Assert.That(references.Items[0].IsDefinition).IsTrue();
            await Assert.That(references.Items[1].Match).IsEqualTo("has_torch");
            await Assert.That(references.Items[1].Before).IsEqualTo("* {");
            await Assert
                .That(references.Header)
                .IsEqualTo("variable has_torch: 3 references in 2 files");

            // Opening the last one goes to the other file; stepping on cycles back to the definition.
            references.OpenCommand.Execute(references.Items[3]);
            await UiTestHelpers.WaitUntil(() =>
                app.Shell.ActiveDocument?.RelativePath == "chapters/forest.ink"
            );
            await Assert.That(app.Shell.ActiveDocument!.Caret.Line).IsEqualTo(4);
            app.Shell.NextReferenceCommand.Execute(null);
            await UiTestHelpers.WaitUntil(() =>
                app.Shell.ActiveDocument?.RelativePath == "main.ink"
            );
            await Assert.That(app.Shell.ActiveDocument!.Caret.Line).IsEqualTo(5);
        });

    [Test]
    public async Task Find_references_works_from_a_use_and_follows_edits() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var forest = app.Shell.OpenDocument(app.Project.Project.Find("chapters/forest.ink")!);
            var references = app.Shell.Factory.ReferencesTool;

            // From the read count in another file: the label in forest.ink.
            var town = app.Shell.OpenDocument(app.Project.Project.Find("chapters/town.ink")!);
            town.Caret = PositionOf(town.Document.Text, "light:");
            await app.Shell.FindReferencesCommand.ExecuteAsync(null);
            await Assert.That(references.Target?.QualifiedName).IsEqualTo("forest.light");
            await Assert
                .That(references.Items.Select(i => i.Location))
                .IsEquivalentTo(["chapters/forest.ink:3", "chapters/town.ink:6"]);

            // A new use of it shows up after the next compile.
            forest.Document.Insert(
                forest.Document.Text.IndexOf("A quiet clearing", StringComparison.Ordinal),
                "{forest.light: Lit.}\n"
            );
            await UiTestHelpers.WaitUntil(() => references.Items.Count == 3);
            await Assert
                .That(references.Items.Select(i => i.Location))
                .Contains("chapters/forest.ink:10");
        });

    [Test]
    public async Task Find_references_on_nothing_says_so() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var main = app.Shell.ActiveDocument!;

            main.Caret = PositionOf(main.Document.Text, "Once upon");
            await app.Shell.FindReferencesCommand.ExecuteAsync(null);

            await Assert.That(app.Shell.StatusText).StartsWith("Nothing to find here");
            await Assert.That(app.Shell.Factory.ReferencesTool.Target).IsNull();
        });

    /// <summary>The position of the start of <paramref name="needle"/> (1-based, first occurrence).</summary>
    private static SourcePosition PositionOf(string text, string needle)
    {
        var index = text.IndexOf(needle, StringComparison.Ordinal);
        var lineStart = text.LastIndexOf('\n', Math.Max(0, index - 1)) + 1;
        return new SourcePosition(text[..index].Count(c => c == '\n') + 1, index - lineStart + 1);
    }

    [Test]
    public async Task Clicking_an_issue_navigates_and_markers_are_placed() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());

            var forest = app.Shell.OpenDocument(app.Project.Project.Find("chapters/forest.ink")!);
            await app.WaitForCompileAfter(() =>
                forest.Document.Text = forest.Document.Text.Replace(
                    "-> town.square",
                    "-> town.sqare",
                    StringComparison.Ordinal
                )
            );

            var issues = app.Shell.Factory.IssuesTool;
            var error = issues.Items.FirstOrDefault(i => i.Severity == IssueSeverity.Error);
            await Assert.That(error).IsNotNull();
            await Assert.That(error!.File).IsEqualTo("chapters/forest.ink");
            await Assert.That(forest.Issues.Any(i => i.Severity == IssueSeverity.Error)).IsTrue();

            app.Shell.OpenDocument(app.Project.Project.Main);
            issues.OpenCommand.Execute(error);
            await UiTestHelpers.WaitUntil(() =>
                app.Shell.ActiveDocument == forest && forest.Caret.Line == error.Issue.Line
            );
            await Assert.That(app.Shell.ActiveDocument).IsEqualTo(forest);
            await Assert.That(forest.Caret.Line).IsEqualTo(error.Issue.Line!.Value);

            var editor = app.EditorFor(forest);
            await Assert.That(editor!.Markers.Markers.Count).IsGreaterThan(0);
        });

    [Test]
    public async Task Todos_are_listed_and_f8_cycles() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());

            await Assert.That(app.Shell.TodoCount).IsEqualTo(1);
            app.Shell.NextIssueCommand.Execute(null);
            await UiTestHelpers.WaitUntil(() => app.Shell.ActiveDocument?.Caret.Line == 12);
            await Assert.That(app.Shell.ActiveDocument!.Caret.Line).IsEqualTo(12);
        });
}
