using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Inkitty.App.Tests.Infrastructure;
using Inkitty.App.ViewModels.Tools;
using Inkitty.Core.Compilation;

namespace Inkitty.App.Tests;

[NotInParallel("ui")]
public class PlayAsYouWriteTests
{
    [Test]
    public async Task Opening_the_sample_compiles_plays_and_shows_the_editor() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());

            await Assert.That(app.Project.LastResult).IsTypeOf<CompileSucceeded>();
            await Assert
                .That(
                    await UiTestHelpers.WaitUntil(() =>
                        app.Shell.Factory.PlayerTool.Choices.Count > 0
                    )
                )
                .IsTrue();
            var editor = app.EditorFor(app.Shell.ActiveDocument!);
            await Assert.That(editor).IsNotNull();
            await Assert
                .That(editor!.TextEditor.Document.Text)
                .Contains("INCLUDE chapters/forest.ink");
        });

    [Test]
    public async Task Editing_text_keeps_the_players_position() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var player = app.Shell.Factory.PlayerTool;

            // Go left into the forest, then light the torch.
            player.ChooseCommand.Execute(
                player.Choices.Single(c => c.Text.Contains("forest", StringComparison.Ordinal))
            );
            await UiTestHelpers.WaitUntil(() =>
                !player.IsBusy && player.Choices.Any(c => c.Text == "Light a torch")
            );
            player.ChooseCommand.Execute(player.Choices.Single(c => c.Text == "Light a torch"));
            await UiTestHelpers.WaitUntil(() => !player.IsBusy && player.ChoiceCount == 2);

            // Edit the forest file: the player should replay both choices and show the new text.
            var forest = app.Shell.OpenDocument(app.Project.Project.Find("chapters/forest.ink")!);
            var compiled = await app.WaitForCompileAfter(() =>
                forest.Document.Text = forest.Document.Text.Replace(
                    "A quiet clearing.",
                    "A sunny clearing.",
                    StringComparison.Ordinal
                )
            );

            await Assert.That(compiled).IsTrue();
            await Assert
                .That(
                    await UiTestHelpers.WaitUntil(() =>
                        player
                            .Items.OfType<PlayerParagraph>()
                            .Any(p => p.Text.Contains("sunny", StringComparison.Ordinal))
                    )
                )
                .IsTrue();
            await Assert.That(player.ChoiceCount).IsEqualTo(2);
            await Assert
                .That(player.Items.OfType<PlayerChoiceEcho>().Select(e => e.Text))
                .Contains("Light a torch");
        });

    [Test]
    public async Task Compile_error_keeps_last_good_run_and_marks_it_stale() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var player = app.Shell.Factory.PlayerTool;
            var itemsBefore = player.Items.Count;

            var main = app.Shell.ActiveDocument!;
            await app.WaitForCompileAfter(() =>
                main.Document.Insert(main.Document.TextLength, "\n-> nowhere_at_all\n")
            );

            await Assert.That(app.Project.LastResult).IsTypeOf<CompileFailed>();
            await Assert.That(player.IsStale).IsTrue();
            await Assert.That(player.Items.Count).IsEqualTo(itemsBefore);
            await Assert.That(app.Shell.ErrorCount).IsGreaterThanOrEqualTo(1);
        });

    [Test]
    public async Task Restart_and_step_back() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var player = app.Shell.Factory.PlayerTool;

            player.ChooseCommand.Execute(player.Choices[0]);
            await UiTestHelpers.WaitUntil(() => !player.IsBusy && player.ChoiceCount == 1);

            player.StepBackCommand.Execute(null);
            await UiTestHelpers.WaitUntil(() => !player.IsBusy && player.ChoiceCount == 0);
            await Assert.That(player.Choices.Count).IsEqualTo(2); // "Light the torch" is hidden until has_torch

            player.ChooseCommand.Execute(player.Choices[0]);
            await UiTestHelpers.WaitUntil(() => !player.IsBusy && player.ChoiceCount == 1);
            player.RestartCommand.Execute(null);
            await UiTestHelpers.WaitUntil(() => !player.IsBusy && player.ChoiceCount == 0);
            await Assert.That(player.Items.OfType<PlayerChoiceEcho>()).IsEmpty();
        });

    [Test]
    public async Task Choices_show_their_tags() =>
        await HeadlessSession.Run(async () =>
        {
            var main = TestProjects.WriteMultiFile();
            File.WriteAllText(main, "Before.\n* Go # mood: brave # loud\n-> END\n* Stay\n-> END\n");
            await using var app = AppFixture.Create();
            await app.OpenAsync(main);
            var player = app.Shell.Factory.PlayerTool;
            await UiTestHelpers.WaitUntil(() => !player.IsBusy && player.Choices.Count == 2);

            List<string> ShownTags(string choice) =>
                [
                    .. app
                        .Window.GetVisualDescendants()
                        .OfType<Button>()
                        .Where(b => b.DataContext is PlayerChoice c && c.Text == choice)
                        .SelectMany(b => b.GetVisualDescendants().OfType<Border>())
                        .Where(b => b.Classes.Contains("tag") && b.IsEffectivelyVisible)
                        .Select(b => (b.Child as TextBlock)?.Text ?? string.Empty),
                ];

            await Assert
                .That(await UiTestHelpers.WaitUntil(() => ShownTags("Go").Count == 2))
                .IsTrue();
            await Assert.That(ShownTags("Go")).IsEquivalentTo(["mood: brave", "loud"]);
            await Assert.That(ShownTags("Stay")).IsEmpty();

            // On the same line as the text, at the right edge of the button.
            var button = app
                .Window.GetVisualDescendants()
                .OfType<Button>()
                .Single(b => b.DataContext is PlayerChoice { Text: "Go" });
            var label = button.GetVisualDescendants().OfType<TextBlock>().First();
            var lastTag = button
                .GetVisualDescendants()
                .OfType<Border>()
                .Last(b => b.Classes.Contains("tag"));
            var labelTop = label.TranslatePoint(default, button)!.Value.Y;
            var tagTopLeft = lastTag.TranslatePoint(default, button)!.Value;
            await Assert.That(tagTopLeft.Y).IsLessThan(labelTop + label.Bounds.Height);
            await Assert
                .That(tagTopLeft.X + lastTag.Bounds.Width)
                .IsEqualTo(button.Bounds.Width - button.Padding.Right)
                .Within(1);

            List<string> EchoTags() =>
                [
                    .. app
                        .Window.GetVisualDescendants()
                        .OfType<Grid>()
                        .Where(g => g.Classes.Contains("echo-row"))
                        .SelectMany(g => g.GetVisualDescendants().OfType<Border>())
                        .Where(b => b.Classes.Contains("tag") && b.IsEffectivelyVisible)
                        .Select(b => (b.Child as TextBlock)?.Text ?? string.Empty),
                ];

            player.ChooseCommand.Execute(player.Choices[0]);
            await UiTestHelpers.WaitUntil(() => !player.IsBusy && player.ChoiceCount == 1);
            await UiTestHelpers.WaitUntil(() => EchoTags().Count == 2);
            await Assert.That(EchoTags()).IsEquivalentTo(["mood: brave", "loud"]);

            // Replaying after an edit keeps them.
            await app.WaitForCompileAfter(() =>
                app.Shell.ActiveDocument!.Document.Text =
                    "Before.\n* Go # mood: bold # loud\n-> END\n* Stay\n-> END\n"
            );
            await UiTestHelpers.WaitUntil(() => EchoTags().Contains("mood: bold"));
            await Assert.That(EchoTags()).IsEquivalentTo(["mood: bold", "loud"]);
        });

    [Test]
    public async Task Player_recovers_from_an_unexpected_runtime_exception() =>
        await HeadlessSession.Run(async () =>
        {
            var main = TestProjects.WriteMultiFile();
            File.WriteAllText(
                main,
                "VAR z = 0\nBefore.\n* [Divide] {1 / z}\n-> END\n* [Safe] Fine.\n-> END\n"
            );
            await using var app = AppFixture.Create();
            await app.OpenAsync(main);
            var player = app.Shell.Factory.PlayerTool;
            await UiTestHelpers.WaitUntil(() => !player.IsBusy && player.Choices.Count == 2);

            player.ChooseCommand.Execute(player.Choices.Single(c => c.Text == "Divide"));

            await Assert.That(await UiTestHelpers.WaitUntil(() => !player.IsBusy, 5000)).IsTrue();
            await Assert
                .That(
                    app.Project.Issues.Any(i =>
                        i.Message.Contains("divide", StringComparison.OrdinalIgnoreCase)
                    )
                )
                .IsTrue();

            // Still usable: restarting plays again.
            player.RestartCommand.Execute(null);
            await Assert
                .That(
                    await UiTestHelpers.WaitUntil(
                        () => !player.IsBusy && player.Choices.Count == 2,
                        5000
                    )
                )
                .IsTrue();
        });

    [Test]
    public async Task Reachable_warns_about_unreached_lines_until_the_next_edit() =>
        await HeadlessSession.Run(async () =>
        {
            var main = TestProjects.WriteMultiFile();
            File.WriteAllText(
                main,
                "Start.\n* [Go] Gone.\n-> END\n=== orphan ===\nNobody comes here.\n-> END\n"
            );
            await using var app = AppFixture.Create(configure: s =>
                s.Update(x => x with { ReachabilityRuns = 20 })
            );
            await app.OpenAsync(main);
            var player = app.Shell.Factory.PlayerTool;
            bool Unreached(Inkitty.Core.Diagnostics.Issue i) =>
                i.Origin == Inkitty.Core.Diagnostics.IssueOrigin.Reachability;

            await player.CheckReachabilityCommand.ExecuteAsync(null);

            await Assert.That(player.IsCheckingReachability).IsFalse();
            var warning = app.Project.Issues.Single(Unreached);
            await Assert
                .That(warning.Severity)
                .IsEqualTo(Inkitty.Core.Diagnostics.IssueSeverity.Warning);
            await Assert.That(warning.Line).IsEqualTo(5);
            await Assert.That(app.Shell.ActiveDocument!.Issues.Any(Unreached)).IsTrue();

            // Any edit may change what is reachable, so the warnings go at once (not after the recompile).
            app.Shell.ActiveDocument!.Document.Insert(0, "// edited\n");
            await Assert.That(app.Project.Issues.Any(Unreached)).IsFalse();
            await Assert.That(app.Shell.ActiveDocument!.Issues.Any(Unreached)).IsFalse();
        });

    [Test]
    public async Task Random_text_survives_edits_and_keep_seed_keeps_it_on_restart() =>
        await HeadlessSession.Run(async () =>
        {
            var main = TestProjects.WriteMultiFile();
            File.WriteAllText(main, "Roll {RANDOM(1, 1000000)}.\n* [Go] Gone.\n-> END\n");
            await using var app = AppFixture.Create();
            await app.OpenAsync(main);
            var player = app.Shell.Factory.PlayerTool;
            string Roll() => player.Items.OfType<PlayerParagraph>().First().Text;
            var first = Roll();

            // An edit replays with the same seed: the random text doesn't change under the reader.
            await app.WaitForCompileAfter(() =>
                app.Shell.ActiveDocument!.Document.Insert(0, "// edited\n")
            );
            await Assert.That(Roll()).IsEqualTo(first);

            player.KeepSeed = true;
            await Assert.That(app.Settings.Current.KeepStorySeed).IsTrue();
            player.RestartCommand.Execute(null);
            await UiTestHelpers.WaitUntil(() => !player.IsBusy);
            await Assert.That(Roll()).IsEqualTo(first);

            // Without it, restarting rerolls (a few tries, in case a roll happens to repeat).
            player.KeepSeed = false;
            var rerolled = false;
            for (var i = 0; i < 5 && !rerolled; i++)
            {
                player.RestartCommand.Execute(null);
                await UiTestHelpers.WaitUntil(() => !player.IsBusy);
                rerolled = Roll() != first;
            }

            await Assert.That(rerolled).IsTrue();
        });
}
