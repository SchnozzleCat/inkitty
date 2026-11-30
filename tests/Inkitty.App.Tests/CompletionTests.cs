using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Inkitty.App.Controls.InkEditor;
using Inkitty.App.Tests.Infrastructure;
using Inkitty.Core.Completion;

namespace Inkitty.App.Tests;

[NotInParallel("ui")]
public class CompletionTests
{
    [Test]
    public async Task Typing_the_first_letter_of_a_divert_opens_the_list_and_tab_inserts_the_target() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var doc = app.Shell.ActiveDocument!;
            await UiTestHelpers.WaitUntil(() => app.EditorFor(doc) is not null);
            var editor = app.EditorFor(doc)!;
            var area = editor.TextEditor.TextArea;
            editor.FocusEditor();

            area.Caret.Offset = doc.Document.TextLength;
            area.PerformTextInput("\n->");
            area.PerformTextInput(" ");
            await Assert.That(editor.Completion.IsOpen).IsFalse(); // nothing typed yet

            area.PerformTextInput("t");
            await Assert.That(editor.Completion.IsOpen).IsTrue();
            await Assert
                .That(editor.Completion.Items.Select(i => i.Text))
                .Contains("town.square")
                .And.Contains("forest.clearing");

            area.PerformTextInput("ow");
            await UiTestHelpers.WaitUntil(() => false, 200); // let the list re-filter and select
            app.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);

            await Assert.That(editor.Completion.IsOpen).IsFalse();
            await Assert.That(doc.Document.Text).EndsWith("\n-> town");
        });

    [Test]
    public async Task Functions_complete_with_brackets_in_logic() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var doc = app.Shell.ActiveDocument!;
            await UiTestHelpers.WaitUntil(() => app.EditorFor(doc) is not null);
            var editor = app.EditorFor(doc)!;
            var area = editor.TextEditor.TextArea;
            editor.FocusEditor();

            area.Caret.Offset = doc.Document.TextLength;
            area.PerformTextInput("\n{");
            await Assert.That(editor.Completion.IsOpen).IsFalse(); // nothing typed yet
            area.PerformTextInput("c");
            await Assert.That(editor.Completion.IsOpen).IsTrue();
            var items = editor.Completion.Items;
            await Assert
                .That(items.Single(i => i.Text == "courage").Kind)
                .IsEqualTo(CompletionKind.Function);
            await Assert
                .That(items.Select(i => i.Text))
                .Contains("has_torch")
                .And.Contains("MAX_COURAGE")
                .And.Contains("RANDOM")
                .And.Contains("forest");

            area.PerformTextInput("our");
            await UiTestHelpers.WaitUntil(() => false, 200);
            editor.Completion.Accept();
            await Assert.That(doc.Document.Text).EndsWith("\n{courage()");
            await Assert.That(area.Caret.Offset).IsEqualTo(doc.Document.TextLength); // takes no arguments: after the brackets
        });

    [Test]
    public async Task A_long_list_fits_its_popup_so_the_last_items_can_be_scrolled_to() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var doc = app.Shell.ActiveDocument!;
            await UiTestHelpers.WaitUntil(() => app.EditorFor(doc) is not null);
            var editor = app.EditorFor(doc)!;
            editor.FocusEditor();
            editor.TextEditor.TextArea.Caret.Offset = doc.Document.TextLength;
            editor.TextEditor.TextArea.PerformTextInput("\n{a");

            // Native popup windows don't pass their MaxHeight to their content (headless overlays do, so the
            // clipping itself can't be reproduced here); the list must carry a finite limit of its own.
            var window = editor.Completion.Window!;
            await Assert.That(editor.Completion.Items.Count).IsGreaterThan(20);
            await Assert.That(double.IsFinite(window.CompletionList.MaxHeight)).IsTrue();

            // The scrollbar's track runs the popup's full height (no space kept for line buttons).
            var list = window.CompletionList.ListBox;
            Avalonia.Controls.Primitives.Track? track = null;
            await UiTestHelpers.WaitUntil(() =>
                (
                    track = list.GetVisualDescendants()
                        .OfType<Avalonia.Controls.Primitives.Track>()
                        .SingleOrDefault()
                )
                    is { Bounds.Height: > 0 }
            );
            await Assert.That(track).IsNotNull();
            await Assert.That(track!.Bounds.Height).IsEqualTo(list.Bounds.Height).Within(1.0);
        });

    [Test]
    public async Task Completing_mid_word_before_brackets_doesnt_add_more() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var doc = app.Shell.ActiveDocument!;
            await UiTestHelpers.WaitUntil(() => app.EditorFor(doc) is not null);
            var editor = app.EditorFor(doc)!;
            var area = editor.TextEditor.TextArea;
            editor.FocusEditor();

            area.Caret.Offset = doc.Document.TextLength;
            area.PerformTextInput("\n{couXX(1)}");
            area.Caret.Offset = doc.Document.TextLength - "XX(1)}".Length; // {cou|XX(1)}
            await Assert.That(editor.Completion.Open()).IsTrue();
            await UiTestHelpers.WaitUntil(() => false, 100); // let the list select the prefix match
            editor.Completion.Accept();

            await Assert.That(doc.Document.Text).EndsWith("\n{courage(1)}");
            await Assert.That(area.Caret.Offset).IsEqualTo(doc.Document.TextLength - "1)}".Length);
        });

    [Test]
    public async Task Backspacing_over_the_word_closes_a_list_opened_by_typing() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var doc = app.Shell.ActiveDocument!;
            await UiTestHelpers.WaitUntil(() => app.EditorFor(doc) is not null);
            var editor = app.EditorFor(doc)!;
            var area = editor.TextEditor.TextArea;
            editor.FocusEditor();

            area.Caret.Offset = doc.Document.TextLength;
            area.PerformTextInput("\n-> t");
            await Assert.That(editor.Completion.IsOpen).IsTrue();

            app.Window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
            await UiTestHelpers.WaitUntil(() => !editor.Completion.IsOpen, 1000);
            await Assert.That(editor.Completion.IsOpen).IsFalse();
        });

    [Test]
    public async Task Every_kind_has_an_icon_coloured_by_the_theme() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            foreach (var kind in Enum.GetValues<CompletionKind>())
            {
                await Assert.That(CompletionIcons.GeometryOf(kind)).IsNotEmpty();
                await Assert.That(CompletionIcons.Create(kind)).IsNotNull();
                await Assert
                    .That(
                        app.Window.TryFindResource(CompletionIcons.BrushKey(kind), out var brush)
                            && brush is ISolidColorBrush
                    )
                    .IsTrue();
            }
        });

    [Test]
    public async Task Prose_doesnt_open_the_list_and_the_shortcut_opens_it_anywhere_it_applies() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var doc = app.Shell.ActiveDocument!;
            await UiTestHelpers.WaitUntil(() => app.EditorFor(doc) is not null);
            var editor = app.EditorFor(doc)!;
            var area = editor.TextEditor.TextArea;
            editor.FocusEditor();

            area.Caret.Offset = doc.Document.TextLength;
            area.PerformTextInput("\nOnce upon a time");
            await Assert.That(editor.Completion.IsOpen).IsFalse();
            await Assert.That(editor.Completion.Open()).IsFalse();

            area.PerformTextInput(" -> ");
            await Assert.That(editor.Completion.IsOpen).IsFalse();
            app.Shell.TriggerCompletionCommand.Execute(null);
            await Assert.That(editor.Completion.IsOpen).IsTrue();
            await Assert.That(editor.Completion.Items.Select(i => i.Text)).Contains("start");
        });
}
