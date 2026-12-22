using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Dock.Model.Mvvm.Controls;
using Inkitty.App.Docking;
using Inkitty.App.Tests.Infrastructure;
using Inkitty.App.ViewModels.Tools;
using Inkitty.Core.Symbols;
using Microsoft.Extensions.DependencyInjection;

namespace Inkitty.App.Tests;

/// <summary>What a program that starts Inkitty can add: its own panes, and a generated main file.</summary>
[NotInParallel("ui")]
public class HostTests
{
    private const string Generated =
        "INCLUDE part.ink\nVAR n = 0\n-> part\n=== done\nDone.\n-> END\n";

    private sealed class TestTool : Tool, IHostTool
    {
        public TestTool()
        {
            Id = "HostTest";
            Title = "Host test";
        }

        public string DefaultDock => DockIds.LeftDock;

        public Control CreateView() => new TextBlock { Text = "host pane" };
    }

    private static AppFixture Create(string? configDirectory = null) =>
        AppFixture.Create(configDirectory, configureServices: s =>
            s.AddSingleton<IHostTool, TestTool>()
        );

    private static async Task<string> OpenGenerated(AppFixture app)
    {
        TestProjects.Write(
            [("part.ink", "=== part\nPart.\n* [Go] -> won\n= won\nWon.\n-> done\n")],
            out var root
        );
        await app.Shell.OpenGeneratedProjectAsync(root, "story.ink", Generated);
        await UiTestHelpers.WaitUntil(() =>
            app.Shell.Project?.LastResult is not null && !app.Shell.Factory.PlayerTool.IsBusy
        );
        return root;
    }

    private static SourcePosition PositionOf(string text, string what)
    {
        var before = text[..text.IndexOf(what, StringComparison.Ordinal)];
        return new SourcePosition(
            before.Count(c => c == '\n') + 1,
            before.Length - before.LastIndexOf('\n')
        );
    }

    [Test]
    public async Task Host_pane_is_docked_shown_from_the_menu_and_kept_in_the_layout() =>
        await HeadlessSession.Run(async () =>
        {
            string config;
            await using (var app = Create())
            {
                config = app.ConfigDirectory;
                var factory = app.Shell.Factory;
                var tool = factory.HostTools.Single();
                await Assert.That(factory.IsToolVisible(tool)).IsTrue();
                await Assert.That(tool.Owner!.Id).IsEqualTo(DockIds.LeftDock);

                factory.CloseDockable(tool);
                await Assert.That(factory.IsToolVisible(tool)).IsFalse();
                var item = app
                    .Window.GetLogicalDescendants()
                    .OfType<MenuItem>()
                    .Single(m => m.Header as string == "Host test");
                item.Command!.Execute(item.CommandParameter);
                await Assert.That(factory.IsToolVisible(tool)).IsTrue();
                await UiTestHelpers.WaitUntil(() =>
                    app
                        .Window.GetVisualDescendants()
                        .OfType<TextBlock>()
                        .Any(t => t.Text == "host pane")
                );
                await Assert
                    .That(
                        app.Window.GetVisualDescendants()
                            .OfType<TextBlock>()
                            .Any(t => t.Text == "host pane")
                    )
                    .IsTrue();

                app.Shell.ResetLayoutCommand.Execute(null);
                await Assert.That(factory.IsToolVisible(tool)).IsTrue();
                await app.Shell.OnClosingAsync();
            }

            await using var again = Create(config);
            await Assert
                .That(again.Shell.Factory.IsToolVisible(again.Shell.Factory.HostTools.Single()))
                .IsTrue();
        });

    [Test]
    public async Task Generated_main_file_plays_and_replays_when_it_changes() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = Create();
            await OpenGenerated(app);
            var player = app.Shell.Factory.PlayerTool;
            await Assert.That(app.Shell.RecentProjects).IsEmpty();
            await Assert.That(app.Project.Issues).IsEmpty();

            player.ChooseCommand.Execute(player.Choices.Single());
            await UiTestHelpers.WaitUntil(() =>
                player.Items.Any(i => i is PlayerParagraph { Text: "Done." })
            );
            await app.WaitForCompileAfter(() =>
                app.Project.SetGeneratedMain(Generated.Replace("Done.", "Finished."))
            );

            await Assert
                .That(player.Items.OfType<PlayerParagraph>().Select(p => p.Text))
                .Contains("Finished.");
            await Assert.That(app.Shell.ActiveDocument!.Document.Text).Contains("Finished.");
            await Assert.That(app.Shell.ActiveDocument.IsDirty).IsFalse();
        });

    [Test]
    public async Task Generated_main_file_is_never_edited_or_written() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = Create();
            var root = await OpenGenerated(app);
            var main = app.Shell.ActiveDocument!;
            await UiTestHelpers.WaitUntil(() => app.EditorFor(main) is not null);
            await Assert
                .That(
                    app.EditorFor(main)!
                        .GetVisualDescendants()
                        .OfType<AvaloniaEdit.TextEditor>()
                        .Single()
                        .IsReadOnly
                )
                .IsTrue();

            await app.Shell.SaveCommand.ExecuteAsync(null);
            await app.Shell.SaveAllCommand.ExecuteAsync(null);
            await app.Project.RescanAllAsync();
            await Assert
                .That(Directory.GetFiles(root).Select(f => Path.GetFileName(f)!))
                .IsEquivalentTo(["part.ink"]);
            await Assert.That(main.HasInfoBar).IsFalse();
        });

    [Test]
    public async Task Rename_leaves_names_used_by_a_generated_file_alone() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = Create();
            await OpenGenerated(app);
            var part = app.Shell.OpenDocument(app.Project.Project.Find("part.ink")!);
            var before = part.Document.Text;

            part.Caret = PositionOf(before, "part");
            app.Dialogs.NextText = "piece";
            await app.Shell.RenameSymbolCommand.ExecuteAsync(null);
            await Assert.That(app.Dialogs.TextPrompts).IsEmpty();
            await Assert.That(part.Document.Text).IsEqualTo(before);
            await Assert.That(app.Shell.StatusText).Contains("story.ink uses it and is read-only");

            part.Caret = PositionOf(before, "won");
            app.Dialogs.NextText = "victory";
            await app.Shell.RenameSymbolCommand.ExecuteAsync(null);
            await Assert.That(part.Document.Text).Contains("= victory");
        });
}
