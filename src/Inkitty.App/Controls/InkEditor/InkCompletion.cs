using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using Inkitty.Core.Completion;
using Inkitty.Core.Symbols;

namespace Inkitty.App.Controls.InkEditor;

/// <summary>
/// Shows the completion list in an <see cref="InkEditor"/>: as you type a divert (<c>-&gt;</c>), a name in logic
/// (<c>{</c> … <c>}</c>, <c>~</c> lines) or a dotted path, and on request (Ctrl+Space).
/// </summary>
internal sealed class InkCompletion
{
    private readonly TextEditor _editor;
    private readonly Func<SourcePosition, CompletionResult?> _complete;
    private CompletionWindow? _window;

    public InkCompletion(TextEditor editor, Func<SourcePosition, CompletionResult?> complete)
    {
        _editor = editor;
        _complete = complete;
        editor.TextArea.TextEntering += OnTextEntering;
        editor.TextArea.TextEntered += OnTextEntered;
    }

    /// <summary>True while the list is showing.</summary>
    public bool IsOpen => _window is not null;

    /// <summary>The suggestions on show (exposed for tests).</summary>
    public IReadOnlyList<CompletionItem> Items { get; private set; } = [];

    /// <summary>Whether to open the list as you type. Ctrl+Space works either way.</summary>
    public bool AutoOpen { get; set; } = true;

    /// <summary>Opens the list for the word at the caret. Returns false if there's nothing to complete there.</summary>
    public bool Open() => TryOpen(explicitly: true, typed: null);

    public void Close() => _window?.Hide();

    /// <summary>The open popup (exposed for tests).</summary>
    internal CompletionWindow? Window => _window;

    /// <summary>Accepts the selected suggestion (exposed for tests).</summary>
    internal void Accept()
    {
        if (_window?.CompletionList is { SelectedItem: not null } list)
        {
            list.RequestInsertion(EventArgs.Empty);
        }
    }

    /// <summary>Typing anything that can't be part of a name closes the list rather than accepting a suggestion.</summary>
    private void OnTextEntering(object? sender, TextInputEventArgs e)
    {
        if (_window is not null && e.Text is { Length: > 0 } text && !IsNameChar(text[0]))
        {
            _window.Hide();
        }
    }

    private void OnTextEntered(object? sender, TextInputEventArgs e)
    {
        if (_window is null && AutoOpen && e.Text is { Length: > 0 } text)
        {
            TryOpen(explicitly: false, typed: text[^1]);
        }
    }

    private bool TryOpen(bool explicitly, char? typed)
    {
        var area = _editor.TextArea;
        if (_editor.IsReadOnly || area.Document is not { } document)
        {
            return false;
        }

        // Checked before completing, which scans the project: most keystrokes (prose, spaces) never get that far.
        if (!explicitly && !CouldStartName(typed))
        {
            return false;
        }

        var caret = area.Caret.Location;
        if (
            _complete(new SourcePosition(caret.Line, caret.Column))
            is not { Items.Count: > 0 } result
        )
        {
            return false;
        }

        if (!explicitly && result.Prefix.Length != 1)
        {
            return false;
        }

        var line = document.GetLineByNumber(caret.Line);
        var start = line.Offset + Math.Clamp(result.StartColumn - 1, 0, line.Length);

        _window?.Hide();
        var window = new CompletionWindow(area)
        {
            StartOffset = start,
            EndOffset = area.Caret.Offset,
            // Backspacing over the whole word closes the list. Not when it opened on an empty word (Ctrl+Space
            // after "-> "): the caret starts at the beginning there, and the list should stay up.
            CloseWhenCaretAtBeginning = result.Prefix.Length > 0,
            MinWidth = 260,
        };
        window.CompletionList.CompletionAcceptKeys = [Key.Enter, Key.Tab];

        // The popup's MaxHeight limits its native window but isn't passed down to its content, so the list
        // would lay out taller than the window and its last rows would be cut off. Limit the list too.
        window.CompletionList.MaxHeight = window.MaxHeight;
        foreach (var item in result.Items)
        {
            window.CompletionList.CompletionData.Add(new Data(item));
        }

        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_window, window))
            {
                _window = null;
                Items = [];
            }
        };
        _window = window;
        Items = result.Items;
        window.Show();
        if (result.Prefix.Length > 0)
        {
            window.CompletionList.SelectItem(result.Prefix);
        }
        else
        {
            window.CompletionList.ListBox.SelectIndex(0);
        }

        return true;
    }

    /// <summary>
    /// While typing, the list opens on the first letter of a name where one can go (after <c>-&gt;</c>, in logic,
    /// or after a dot), i.e. when the typed character could start a name and is the whole word so far.
    /// The shortcut opens it before anything is typed.
    /// </summary>
    private static bool CouldStartName(char? typed) =>
        typed is { } c && IsNameChar(c) && !char.IsDigit(c);

    private static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>A suggestion in AvaloniaEdit's list.</summary>
    private sealed class Data(CompletionItem item) : ICompletionData
    {
        private Control? _content;

        public IImage? Image => null;

        public string Text => item.Text;

        public object Content => _content ??= BuildContent();

        public object? Description => item.Detail;

        public double Priority => item.Priority;

        public void Complete(
            TextArea textArea,
            ISegment completionSegment,
            EventArgs insertionRequestEventArgs
        )
        {
            var document = textArea.Document;
            var insert = item.Insert;
            var caretInInsert = item.CaretOffset ?? insert.Length;

            // Replace the rest of the word too, so completing in the middle of a name doesn't leave its tail.
            var end = completionSegment.EndOffset;
            while (end < document.TextLength && IsNameChar(document.GetCharAt(end)))
            {
                end++;
            }

            // Don't add brackets that are already there (after the word): f|(x) and f|oo(x) complete to foo(x).
            if (
                insert.EndsWith("()", StringComparison.Ordinal)
                && end < document.TextLength
                && document.GetCharAt(end) == '('
            )
            {
                insert = insert[..^2];
                caretInInsert = insert.Length + 1;
            }

            document.Replace(completionSegment.Offset, end - completionSegment.Offset, insert);
            textArea.Caret.Offset = Math.Min(
                completionSegment.Offset + caretInInsert,
                document.TextLength
            );
        }

        private Control BuildContent()
        {
            var kind = new TextBlock
            {
                Text = Label(item.Kind),
                Opacity = 0.6,
                FontSize = 11,
                Margin = new Avalonia.Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            var icon = CompletionIcons.Create(item.Kind);
            var panel = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(icon, Avalonia.Controls.Dock.Left);
            DockPanel.SetDock(kind, Avalonia.Controls.Dock.Right);
            panel.Children.Add(icon);
            panel.Children.Add(kind);
            panel.Children.Add(
                new TextBlock { Text = item.Text, VerticalAlignment = VerticalAlignment.Center }
            );
            return panel;
        }

        private static string Label(CompletionKind kind) =>
            kind switch
            {
                CompletionKind.BuiltInFunction => "built-in",
                CompletionKind.External => "external",
                CompletionKind.ListItem => "list item",
                CompletionKind.Temporary => "temp",
                CompletionKind.Keyword => "keyword",
                _ => kind.ToString().ToLowerInvariant(),
            };
    }
}
