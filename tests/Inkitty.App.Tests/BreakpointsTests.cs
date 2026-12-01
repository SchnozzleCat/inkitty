using Inkitty.App.Docking;
using Inkitty.App.Tests.Infrastructure;
using Inkitty.App.ViewModels.Tools;
using Inkitty.Core.Playback;

namespace Inkitty.App.Tests;

[NotInParallel("ui")]
public class BreakpointsTests
{
    private static async Task Choose(PlayerToolViewModel player, string text)
    {
        player.ChooseCommand.Execute(
            player.Choices.Single(c => c.Text.Contains(text, StringComparison.Ordinal))
        );
        await UiTestHelpers.WaitUntil(() => !player.IsBusy);
    }

    [Test]
    public async Task Breakpoints_pane_is_tabbed_with_issues_and_variables() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            var factory = app.Shell.Factory;

            await Assert.That(factory.BreakpointsTool.Owner?.Id).IsEqualTo(DockIds.BottomDock);
            await Assert.That(factory.BreakpointsTool.Owner).IsEqualTo(factory.VariablesTool.Owner);
            await Assert
                .That(factory.BreakpointsTool.Placeholder)
                .IsEqualTo(Placeholders.NoProject);
            await Assert.That(factory.BreakpointsTool.AddCommand.CanExecute(null)).IsFalse();
        });

    [Test]
    public async Task Add_rename_load_and_delete_breakpoints() =>
        await HeadlessSession.Run(async () =>
        {
            var main = TestProjects.WriteMultiFile();
            await using var app = AppFixture.Create();
            await app.OpenAsync(main);
            var player = app.Shell.Factory.PlayerTool;
            var variables = app.Shell.Factory.VariablesTool;
            var breakpoints = app.Shell.Factory.BreakpointsTool;

            // Into the forest and light the torch, then save the spot.
            await Choose(player, "forest");
            await Choose(player, "Light a torch");
            breakpoints.AddCommand.Execute(null);

            var item = breakpoints.Items.Single();
            await Assert.That(item.Name).IsNotEmpty(); // the last line of prose, shortened
            await Assert.That(item.Location).StartsWith("chapters/town.ink:");
            await Assert.That(item.Breakpoint.Choices.Count).IsEqualTo(2);

            item.Name = "Torch lit";

            // Restart: the torch is out again. Loading the breakpoint relights it.
            player.RestartCommand.Execute(null);
            await UiTestHelpers.WaitUntil(() => !player.IsBusy && player.ChoiceCount == 0);
            await Assert
                .That(variables.Items.Single(i => i.Name == "has_torch").Value)
                .IsEqualTo("false");

            breakpoints.LoadCommand.Execute(item);
            await UiTestHelpers.WaitUntil(() => !player.IsBusy && player.ChoiceCount == 2);
            await Assert
                .That(variables.Items.Single(i => i.Name == "has_torch").Value)
                .IsEqualTo("true");
            await Assert
                .That(app.Shell.Factory.StoryMapTool.Progress.CurrentNode)
                .IsEqualTo("town.square");

            // Saved next to main.ink, with the new name.
            await breakpoints.Saving;
            var store = new BreakpointStore(
                Path.Join(Path.GetDirectoryName(main)!, "main.breakpoints.json")
            );
            await Assert.That(store.Load().Single().Name).IsEqualTo("Torch lit");

            breakpoints.DeleteCommand.Execute(item);
            await breakpoints.Saving;
            await Assert.That(breakpoints.Items).IsEmpty();
            await Assert.That(store.Load()).IsEmpty();
        });

    [Test]
    public async Task Breakpoints_come_back_with_the_project() =>
        await HeadlessSession.Run(async () =>
        {
            var main = TestProjects.WriteMultiFile();
            await using (var app = AppFixture.Create())
            {
                await app.OpenAsync(main);
                await Choose(app.Shell.Factory.PlayerTool, "forest");
                app.Shell.Factory.BreakpointsTool.AddCommand.Execute(null);
                app.Shell.Factory.BreakpointsTool.Items[0].Name = "Forest";
                await app.Shell.Factory.BreakpointsTool.Saving;
            }

            await using var reopened = AppFixture.Create();
            await reopened.OpenAsync(main);
            var item = reopened.Shell.Factory.BreakpointsTool.Items.Single();
            await Assert.That(item.Name).IsEqualTo("Forest");
            await Assert.That(item.Breakpoint.Choices.Count).IsEqualTo(1);
        });

    [Test]
    public async Task Layouts_saved_before_breakpoints_existed_still_show_the_pane() =>
        await HeadlessSession.Run(async () =>
        {
            var config = Path.Join(
                Path.GetTempPath(),
                "inkitty-app-tests",
                Guid.NewGuid().ToString("N")
            );
            await using (var first = AppFixture.Create(config))
            {
                await first.Shell.OnClosingAsync();
            }

            // Take the pane out of the saved layout, as if it was saved by an older version.
            var path = Path.Join(config, "layout.json");
            var layout = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
            var removed = 0;
            void Strip(System.Text.Json.Nodes.JsonNode? node)
            {
                switch (node)
                {
                    case System.Text.Json.Nodes.JsonArray array:
                        for (var i = array.Count - 1; i >= 0; i--)
                        {
                            if (array[i]?["Id"]?.GetValue<string>() == DockIds.Breakpoints)
                            {
                                array.RemoveAt(i);
                                removed++;
                            }
                            else
                            {
                                Strip(array[i]);
                            }
                        }

                        break;
                    case System.Text.Json.Nodes.JsonObject obj:
                        foreach (var (_, child) in obj.ToList())
                        {
                            Strip(child);
                        }

                        break;
                }
            }

            Strip(layout);
            await Assert.That(removed).IsGreaterThan(0);
            File.WriteAllText(path, layout.ToJsonString());

            await using var second = AppFixture.Create(config);
            var factory = second.Shell.Factory;
            await Assert.That(factory.IsToolVisible(factory.BreakpointsTool)).IsTrue();
            await Assert.That(factory.BreakpointsTool.Owner).IsEqualTo(factory.VariablesTool.Owner);
        });
}
