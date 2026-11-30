using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Inkitty.App.Controls;
using Inkitty.App.Tests.Infrastructure;

namespace Inkitty.App.Tests;

[NotInParallel("ui")]
public class ToolTipTests
{
    /// <summary>Raises the tooltip-opening event the way hovering would, and reports whether it was allowed.</summary>
    private static bool WouldOpen(Control control)
    {
        var args = new CancelRoutedEventArgs(ToolTip.ToolTipOpeningEvent);
        control.RaiseEvent(args);
        return !args.Cancel;
    }

    private static TextBlock? MessageBlock(AppFixture app, string startsWith) =>
        app
            .Window.GetVisualDescendants()
            .OfType<TextBlock>()
            .FirstOrDefault(t =>
                TrimmedToolTip.GetIsEnabled(t)
                && t.Text?.StartsWith(startsWith, StringComparison.Ordinal) == true
            );

    [Test]
    public async Task Issue_message_only_has_a_tooltip_when_it_is_cut_off() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var main = app.Shell.ActiveDocument!;
            var longTodo =
                "TODO: "
                + string.Join(
                    ' ',
                    Enumerable.Repeat("a very long note that will not fit in the pane", 8)
                );
            await app.WaitForCompileAfter(() =>
                main.Document.Insert(main.Document.TextLength, "\n" + longTodo + "\n")
            );
            await UiTestHelpers.WaitUntil(() => MessageBlock(app, "a very long") is not null);

            var shortMessage = MessageBlock(app, "write a better opening line")!;
            var longMessage = MessageBlock(app, "a very long")!;

            await Assert.That(TrimmedToolTip.IsTrimmed(shortMessage)).IsFalse();
            await Assert.That(WouldOpen(shortMessage)).IsFalse();
            await Assert.That(TrimmedToolTip.IsTrimmed(longMessage)).IsTrue();
            await Assert.That(WouldOpen(longMessage)).IsTrue();
            await Assert.That(ToolTip.GetTip(longMessage)).IsEqualTo(longMessage.Text);
        });

    [Test]
    public async Task Issue_tooltip_goes_away_once_the_issue_is_fixed() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var main = app.Shell.ActiveDocument!;
            var editor = app.EditorFor(main)!;
            var doc = main.Document;
            var offset = doc.GetLineByNumber(4).Offset;
            const string bad = "VAR yy = sjdkfljas\n";

            // Hovering the error shows it.
            await app.WaitForCompileAfter(() => doc.Insert(offset, bad));
            await Assert
                .That(editor.ShowIssueTipAt(offset + bad.IndexOf("sjdk", StringComparison.Ordinal)))
                .IsTrue();
            await Assert.That(ToolTip.GetTip(editor.TextEditor) as string).Contains("sjdkfljas");

            // Deleting the line takes the tip with it: nothing would show if the pointer rested there now.
            await app.WaitForCompileAfter(() => doc.Remove(offset, bad.Length));
            await Assert.That(ToolTip.GetTip(editor.TextEditor)).IsNull();

            // A new error on the same line shows its own message, not the old one.
            await app.WaitForCompileAfter(() => doc.Insert(offset, "~ ya"));
            await Assert.That(editor.ShowIssueTipAt(offset + 3)).IsTrue();
            await Assert
                .That(ToolTip.GetTip(editor.TextEditor) as string)
                .DoesNotContain("sjdkfljas");

            // Hovering where there's no issue clears it.
            await Assert.That(editor.ShowIssueTipAt(doc.GetLineByNumber(1).Offset)).IsFalse();
            await Assert.That(ToolTip.GetTip(editor.TextEditor)).IsNull();
        });
}
