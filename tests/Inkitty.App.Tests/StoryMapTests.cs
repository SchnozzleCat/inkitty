using Avalonia;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Inkitty.App.Docking;
using Inkitty.App.StoryMap;
using Inkitty.App.Tests.Infrastructure;
using Inkitty.App.ViewModels.Tools;
using Inkitty.Core.StoryMap;

namespace Inkitty.App.Tests;

[NotInParallel("ui")]
public class StoryMapTests
{
    private static async Task Choose(PlayerToolViewModel player, string text)
    {
        player.ChooseCommand.Execute(
            player.Choices.Single(c => c.Text.Contains(text, StringComparison.Ordinal))
        );
        await UiTestHelpers.WaitUntil(() => !player.IsBusy);
    }

    private static StoryMapControl? MapControl(AppFixture app) =>
        app.Window.GetVisualDescendants().OfType<StoryMapControl>().FirstOrDefault();

    [Test]
    public async Task Story_map_sits_under_the_player_by_default() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            var factory = app.Shell.Factory;

            await Assert.That(factory.IsToolVisible(factory.StoryMapTool)).IsTrue();
            await Assert.That(factory.StoryMapTool.Owner?.Owner?.Id).IsEqualTo(DockIds.RightColumn);
            await Assert.That(factory.PlayerTool.Owner?.Owner?.Id).IsEqualTo(DockIds.RightColumn);
        });

    [Test]
    public async Task Map_shows_the_story_and_follows_the_player() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var player = app.Shell.Factory.PlayerTool;
            var map = app.Shell.Factory.StoryMapTool;

            await Assert.That(map.Graph.Nodes.Select(n => n.Id)).Contains("forest.clearing");
            await Assert.That(map.Progress.CurrentNode).IsEqualTo("start");
            await Assert.That(player.LocationText).IsEqualTo("start");

            await Choose(player, "forest");
            await Choose(player, "Light a torch");

            // forest -> its "light" choice -> clearing -> town.square, with the silent "town" knot skipped
            // (it's diverted past).
            await Assert.That(map.Progress.CurrentNode).IsEqualTo("town.square");
            await Assert.That(player.LocationText).IsEqualTo("town › square");
            await Assert.That(map.Progress.TookEdge("forest", "forest.light")).IsTrue();
            await Assert.That(map.Progress.TookEdge("forest.light", "forest.clearing")).IsTrue();
            await Assert.That(map.Progress.WasVisited("forest.clearing")).IsTrue();
            await Assert.That(map.Progress.WasVisited("light_torch")).IsFalse();
            await Assert.That(map.Summary).IsEqualTo("5 of 6 visited"); // all but light_torch ("town" is passed through)

            // The control renders the same graph and progress.
            var control = MapControl(app)!;
            await Assert
                .That(
                    await UiTestHelpers.WaitUntil(() =>
                        control.MapLayout.Nodes.Count == map.Graph.Nodes.Count
                    )
                )
                .IsTrue();
            await Assert.That(control.Progress).IsSameReferenceAs(map.Progress);
        });

    [Test]
    public async Task Map_shows_every_turn_and_what_each_one_does() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(
                TestProjects.Write(
                    """
                    VAR coins = 0
                    -> hub
                    === hub ===
                    ~ coins++
                    * [Left] Left.
                    * [Right] Right.
                    - Together again. -> END
                    """
                )
            );
            var map = app.Shell.Factory.StoryMapTool;
            var control = MapControl(app)!;

            await Assert.That(map.Graph.Find("hub/g1")?.Kind).IsEqualTo(StoryNodeKind.Gather);
            await Assert.That(map.Graph.Find("hub/c2")?.Title).IsEqualTo("Right");
            await Assert
                .That(
                    await UiTestHelpers.WaitUntil(() =>
                        control.MapLayout.Find("hub/g1") is not null
                    )
                )
                .IsTrue();
            await Assert.That(control.MapLayout.Find("hub")!.Effects!).IsEquivalentTo(["coins++"]);
            await Assert.That(map.Summary).IsEqualTo("1 of 1 visited"); // knots and stitches only

            await Choose(app.Shell.Factory.PlayerTool, "Right");
            await Assert.That(map.Progress.TookEdge("hub", "hub/c2")).IsTrue();
            await Assert.That(map.Progress.TookEdge("hub/c2", "hub/g1")).IsTrue();
            await Assert.That(control.Progress).IsSameReferenceAs(map.Progress);
        });

    [Test]
    public async Task Right_clicking_a_node_plays_on_to_it() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(
                TestProjects.Write(
                    """
                    VAR key = false
                    -> hall
                    === hall ===
                    A hall.
                    * [Left] -> library
                    * [Right] -> garden
                    + {key} [Open the vault] -> vault
                    === library ===
                    A key.
                    ~ key = true
                    -> hall
                    === garden ===
                    Flowers. -> hall
                    === vault ===
                    Gold.
                    * [Leave] -> END
                    """
                )
            );
            var map = app.Shell.Factory.StoryMapTool;
            var player = app.Shell.Factory.PlayerTool;
            var control = MapControl(app)!;
            await Assert
                .That(
                    await UiTestHelpers.WaitUntil(() => control.MapLayout.Find("vault") is not null)
                )
                .IsTrue();

            // Right-click the vault, in the middle of the view.
            control.CenterOn("vault");
            var onScreen = control
                .TranslatePoint(
                    new Avalonia.Point(control.Bounds.Width / 2, control.Bounds.Height / 2),
                    app.Window
                )!
                .Value;
            app.Window.MouseDown(onScreen, Avalonia.Input.MouseButton.Right);
            app.Window.MouseUp(onScreen, Avalonia.Input.MouseButton.Right);

            // Left for the key, then the vault: two choices.
            await Assert
                .That(
                    await UiTestHelpers.WaitUntil(
                        () =>
                            !player.IsTravelling
                            && !player.IsBusy
                            && map.Progress.CurrentNode == "vault",
                        5000
                    )
                )
                .IsTrue();
            await Assert.That(player.ChoiceCount).IsEqualTo(2);
            await Assert.That(map.Progress.WasVisited("vault")).IsTrue();
        });

    [Test]
    public async Task Panning_and_zooming_move_the_map_without_redrawing_it() =>
        await HeadlessSession.Run(async () =>
        {
            var main = TestProjects.Large();
            await using var app = AppFixture.Create();
            await app.OpenAsync(main);
            var control = MapControl(app)!;
            await Assert
                .That(
                    await UiTestHelpers.WaitUntil(() =>
                        control.MapLayout.Nodes.Count > 0 && control.MapDrawCount > 0
                    )
                )
                .IsTrue();

            // Point at the map first (hovering a knot redraws it, to highlight the knot).
            var centre = control
                .TranslatePoint(
                    new Avalonia.Point(control.Bounds.Width / 2, control.Bounds.Height / 2),
                    app.Window
                )!
                .Value;
            app.Window.MouseMove(centre, Avalonia.Input.RawInputModifiers.None);
            await UiTestHelpers.WaitUntil(() => false, 200); // let any follow-up frames settle
            var draws = control.MapDrawCount;
            var zoom = control.Zoom;

            // Drag across the map, then zoom.
            app.Window.MouseDown(centre, Avalonia.Input.MouseButton.Left);
            for (var i = 1; i <= 10; i++)
            {
                app.Window.MouseMove(
                    centre + new Avalonia.Point(i * 8, i * 5),
                    Avalonia.Input.RawInputModifiers.LeftMouseButton
                );
                Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }

            app.Window.MouseUp(
                centre + new Avalonia.Point(80, 50),
                Avalonia.Input.MouseButton.Left,
                Avalonia.Input.RawInputModifiers.LeftMouseButton
            );
            control.ZoomBy(1.25);
            await UiTestHelpers.WaitUntil(() => false, 200);

            await Assert.That(control.Zoom).IsNotEqualTo(zoom);
            await Assert.That(control.MapDrawCount).IsEqualTo(draws);
        });

    [Test]
    public async Task Progress_survives_an_edit_and_replay() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var player = app.Shell.Factory.PlayerTool;
            await Choose(player, "forest");

            var main = app.Shell.ActiveDocument!;
            await app.WaitForCompileAfter(() => main.Document.Insert(0, "// edited\n"));

            await Assert
                .That(app.Shell.Factory.StoryMapTool.Progress.CurrentNode)
                .IsEqualTo("forest");
        });

    [Test]
    public async Task Clicking_a_knot_opens_it_in_the_editor() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());

            app.Shell.Factory.StoryMapTool.OpenNodeCommand.Execute("town.square");
            await UiTestHelpers.WaitUntil(() =>
                app.Shell.ActiveDocument?.RelativePath == "chapters/town.ink"
            );

            await Assert
                .That(app.Shell.ActiveDocument?.RelativePath)
                .IsEqualTo("chapters/town.ink");
            await Assert
                .That(
                    await UiTestHelpers.WaitUntil(() => app.Shell.ActiveDocument?.Caret.Line == 4)
                )
                .IsTrue();
        });

    [Test]
    public async Task Editor_margin_marks_the_playthrough_in_each_file() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var player = app.Shell.Factory.PlayerTool;
            var main = app.Shell.ActiveDocument!;

            await Assert.That(main.Playthrough.CurrentLine).IsEqualTo(11);
            await Assert.That(main.Playthrough.ChoiceLines).IsEquivalentTo([13, 14]);

            await Choose(player, "forest");
            var forest = app.Project.FindDocument("chapters/forest.ink")!;

            await Assert.That(main.Playthrough.CurrentLine).IsNull();
            await Assert.That(main.Playthrough.VisitedLines).Contains(13); // the choice taken
            await Assert.That(forest.Playthrough.CurrentLine).IsEqualTo(2);
            await Assert.That(forest.Playthrough.ChoiceLines).IsEquivalentTo([3, 7]);

            // The margin is drawn from the same data, and can be switched off.
            var editor = app.EditorFor(main)!;
            await Assert.That(editor.Playthrough.Progress.VisitedLines).Contains(13);
            app.Settings.Update(s => s with { ShowPlaythroughInEditor = false });
            await UiTestHelpers.WaitUntil(() => editor.Playthrough.Progress.IsEmpty);
            await Assert.That(editor.Playthrough.Progress.IsEmpty).IsTrue();
        });

    [Test]
    public async Task Show_current_line_jumps_to_where_the_story_is() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var player = app.Shell.Factory.PlayerTool;
            await Choose(player, "forest");

            app.Shell.RevealStoryPositionCommand.Execute(null);
            await UiTestHelpers.WaitUntil(() =>
                app.Shell.ActiveDocument?.RelativePath == "chapters/forest.ink"
            );

            await Assert
                .That(app.Shell.ActiveDocument?.RelativePath)
                .IsEqualTo("chapters/forest.ink");
            await Assert
                .That(
                    await UiTestHelpers.WaitUntil(() => app.Shell.ActiveDocument?.Caret.Line == 2)
                )
                .IsTrue();

            // Each transcript line can be revealed too.
            var paragraph = player.Items.OfType<PlayerParagraph>().First();
            await Assert.That(paragraph.SourceText).IsEqualTo("main.ink:11");
        });

    [Test]
    public async Task Layout_engine_routes_every_edge_inside_the_map() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var graph = app.Shell.Factory.StoryMapTool.Graph;
            var sizes = new StoryMapLayoutEngine.Measurements(
                graph.Nodes.ToDictionary(n => n.Id, _ => new Avalonia.Size(80, 30)),
                graph
                    .Edges.Select(e => e.Label)
                    .OfType<string>()
                    .Distinct()
                    .ToDictionary(l => l, _ => new Avalonia.Size(60, 14))
            );

            var layout = StoryMapLayoutEngine.Compute(graph, sizes);
            var bounds = new Avalonia.Rect(layout.Size).Inflate(1);

            await Assert.That(layout.Nodes.Count).IsEqualTo(graph.Nodes.Count);
            await Assert.That(layout.Edges.Count).IsEqualTo(graph.Edges.Count);
            await Assert.That(layout.Nodes.All(n => bounds.Contains(n.Bounds))).IsTrue();
            await Assert
                .That(layout.Edges.All(e => e.Route.Count > 0 && bounds.Contains(e.ArrowTip)))
                .IsTrue();
            await Assert
                .That(layout.Find(StoryGraph.StartId)!.Bounds.Top)
                .IsLessThan(layout.Find(StoryGraph.EndId)!.Bounds.Top);
        });

    [Test]
    public async Task Transcript_links_survive_step_back_and_restart() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var player = app.Shell.Factory.PlayerTool;

            async Task AllLinked(string when)
            {
                await Assert
                    .That(player.Items.OfType<PlayerParagraph>().All(p => p.HasSource))
                    .IsTrue()
                    .Because($"paragraphs after {when}");
                await Assert
                    .That(player.Items.OfType<PlayerChoiceEcho>().All(c => c.HasSource))
                    .IsTrue()
                    .Because($"choices after {when}");
                await Assert
                    .That(app.Shell.Factory.StoryMapTool.Progress.CurrentNode)
                    .IsNotNull()
                    .Because($"map after {when}");
            }

            await Choose(player, "forest");
            await Choose(player, "Light a torch");
            for (var i = 0; i < 3; i++)
            {
                // Step back straight after a choice, while the session that played it may still be in use.
                player.StepBackCommand.Execute(null);
                await UiTestHelpers.WaitUntil(() => !player.IsBusy && player.ChoiceCount == 1);
                await AllLinked($"step back {i}");
                await Choose(player, "Light a torch");
                await AllLinked($"choosing again {i}");
            }

            player.RestartCommand.Execute(null);
            await UiTestHelpers.WaitUntil(() => !player.IsBusy && player.ChoiceCount == 0);
            await AllLinked("restart");
        });

    [Test]
    public async Task Conditional_edges_show_their_condition_and_are_dashed() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var graph = app.Shell.Factory.StoryMapTool.Graph;

            // main.ink: * {has_torch} [Light the torch first] -> light_torch. The choice is a node (titled
            // with its text), so the condition is on the way into it.
            var torch = graph.Edges.Single(e => e.To == "start/c3");
            await Assert.That(torch.Condition).IsEqualTo("{has_torch}");
            await Assert.That(graph.Find("start/c3")!.Title).IsEqualTo("Light the torch first");
            var plain = graph.Edges.Single(e => e.From == "start" && e.To == "start/c1");
            await Assert.That(plain.IsConditional).IsFalse();

            var control = MapControl(app)!;
            await Assert
                .That(
                    await UiTestHelpers.WaitUntil(() =>
                        control.MapLayout.Edges.Count == graph.Edges.Count
                    )
                )
                .IsTrue();
            var drawnTorch = control.MapLayout.Edges.Single(e => e.To == "start/c3");
            var drawnPlain = control.MapLayout.Edges.Single(e =>
                e.From == "start" && e.To == "start/c1"
            );

            await Assert.That(drawnTorch.Condition).IsEqualTo("{has_torch}");
            await Assert.That(drawnTorch.LabelCenter).IsNotNull();
            await Assert.That(StoryMapControl.DashFor(drawnTorch)).IsNotNull();
            await Assert.That(StoryMapControl.DashFor(drawnPlain)).IsNull();
        });

    [Test]
    public async Task Tunnels_threads_and_auto_enters_are_drawn_differently()
    {
        static MapEdge Edge(StoryEdgeKind kind, string? condition = null) =>
            new("a", "b", kind, null, [], default, null, condition);

        var conditional = StoryMapControl.DashFor(Edge(StoryEdgeKind.Choice, "{x}"));
        var tunnel = StoryMapControl.DashFor(Edge(StoryEdgeKind.Tunnel, "{x}"));
        var thread = StoryMapControl.DashFor(Edge(StoryEdgeKind.Thread));

        await Assert.That(tunnel).IsNotNull();
        await Assert
            .That(StoryMapControl.DashFor(Edge(StoryEdgeKind.TunnelOnwards)))
            .IsSameReferenceAs(tunnel);
        await Assert.That(StoryMapControl.DashFor(Edge(StoryEdgeKind.AfterTunnel))).IsNull(); // the way on is an ordinary line
        await Assert.That(new[] { conditional, tunnel, thread }.Distinct().Count()).IsEqualTo(3);

        await Assert.That(StoryMapControl.DashFor(Edge(StoryEdgeKind.Auto))).IsNull();
        await Assert.That(StoryMapControl.IsFaint(Edge(StoryEdgeKind.Auto))).IsTrue();
        await Assert.That(StoryMapControl.IsFaint(Edge(StoryEdgeKind.Divert))).IsFalse();
    }

    private static MapEdge E(string from, string to, StoryEdgeKind kind, params string[] via) =>
        new(from, to, kind, null, [], default, null, Via: via.Length == 0 ? null : via);

    [Test]
    public async Task Hovering_a_tunnel_picks_out_its_callers_and_where_they_carry_on()
    {
        MapEdge[] edges =
        [
            E("one", "shared", StoryEdgeKind.Tunnel),
            E("one", "two", StoryEdgeKind.AfterTunnel, "shared"),
            E("two", "shared", StoryEdgeKind.Tunnel),
            E("two", "three", StoryEdgeKind.AfterTunnel, "shared"),
            E("two", "other", StoryEdgeKind.Divert),
            E("shared", "escape", StoryEdgeKind.TunnelOnwards),
        ];

        var forShared = StoryMapControl.TunnelEdges(edges, "shared");
        await Assert
            .That(forShared!.Select(e => $"{e.From}->{e.To}").Order())
            .IsEquivalentTo([
                "one->shared",
                "one->two",
                "shared->escape",
                "two->shared",
                "two->three",
            ]);
        await Assert.That(StoryMapControl.TunnelEdges(edges, "two")).IsNull(); // not a tunnel

        // Hovering one caller's line picks out only that caller's call and way on.
        var fromTwo = StoryMapControl.TunnelGroup(edges, edges[3]);
        await Assert
            .That(fromTwo!.Select(e => $"{e.From}->{e.To}").Order())
            .IsEquivalentTo(["two->shared", "two->three"]);
        await Assert.That(StoryMapControl.TunnelGroup(edges, edges[4])).IsNull();
    }

    [Test]
    public async Task Tunnel_chains_are_grouped_per_line()
    {
        MapEdge[] edges =
        [
            E("hub", "a", StoryEdgeKind.Tunnel),
            E("hub", "b", StoryEdgeKind.Tunnel, "a"),
            E("hub", "after", StoryEdgeKind.AfterTunnel, "a", "b"),
            E("hub", "c", StoryEdgeKind.Tunnel), // another line: "-> c -> elsewhere"
            E("hub", "elsewhere", StoryEdgeKind.AfterTunnel, "c"),
        ];

        var group = StoryMapControl.TunnelGroup(edges, edges[2]);
        await Assert.That(group!.Select(e => e.To).Order()).IsEquivalentTo(["a", "after", "b"]);
    }

    [Test]
    public async Task Map_draws_a_shared_tunnel_from_each_caller() =>
        await HeadlessSession.Run(async () =>
        {
            var main = TestProjects.Write(
                """
                VAR yarn = 3
                -> cat
                === cat ===
                + {yarn > 0} [Throw]
                    -> yarnthrow -> cat
                * [Wait] -> attracted
                = yarnthrow
                ~ yarn--
                ->->
                = attracted
                + {yarn > 0} [Throw]
                    -> yarnthrow -> attracted
                * [Leave] -> END
                """
            );
            await using var app = AppFixture.Create();
            await app.OpenAsync(main);
            var control = MapControl(app)!;
            await Assert
                .That(await UiTestHelpers.WaitUntil(() => control.MapLayout.Edges.Count > 0))
                .IsTrue();

            // Called from each "Throw" choice, and each carries on in its own knot/stitch afterwards. Its
            // "->->" goes to an exit node of its own, not back to either caller.
            var yarn = StoryMapControl.TunnelEdges(control.MapLayout.Edges, "cat.yarnthrow")!;
            await Assert
                .That(yarn.Select(e => $"{e.From}->{e.To}:{e.Kind}").Order())
                .IsEquivalentTo([
                    "cat.attracted/c1->cat.attracted:AfterTunnel",
                    "cat.attracted/c1->cat.yarnthrow:Tunnel",
                    "cat.yarnthrow->cat.yarnthrow/->->1:ExitTunnel",
                    "cat/c1->cat.yarnthrow:Tunnel",
                    "cat/c1->cat:AfterTunnel",
                ]);
            await Assert
                .That(
                    control.MapLayout.Edges.Where(e => e.From == "cat.yarnthrow").Select(e => e.To)
                )
                .IsEquivalentTo(["cat.yarnthrow/->->1"]);
            await Assert
                .That(control.MapLayout.Find("cat.yarnthrow/->->1")!.Title)
                .IsEqualTo("Exit Tunnel");
            await Assert
                .That(StoryMapControl.TunnelEdges(control.MapLayout.Edges, "cat.yarnthrow/->->1"))
                .IsEquivalentTo(yarn); // hovering the exit picks the tunnel out too

            // The pointer on a tunnel line finds it.
            var call = control.MapLayout.Edges.Single(e =>
                e.From == "cat.attracted/c1" && e.To == "cat.yarnthrow"
            );
            var middle = call.Route[call.Route.Count / 2];
            await Assert.That(control.HitTestTunnelEdge(middle.End, 2)).IsEqualTo(call);
        });
}
