using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Dock.Model.Mvvm.Controls;
using Inkitty.App.Docking;
using Inkitty.App.Messages;
using Inkitty.Core.Symbols;

namespace Inkitty.App.ViewModels.Tools;

/// <summary>A row in the references list: one place a symbol appears, with its line for context.</summary>
public sealed record ReferenceItem(SymbolUsage Usage, string Before, string Match, string After)
{
    public SourceRange Range => Usage.Range;

    public bool IsDefinition => Usage.IsDefinition;

    public string Location => $"{Usage.Range.File}:{Usage.Range.Line}";

    /// <summary>A row for a usage, showing its (trimmed) line with the name picked out.</summary>
    public static ReferenceItem Create(SymbolUsage usage, string? lineText)
    {
        if (lineText is null)
        {
            return new ReferenceItem(usage, string.Empty, usage.Text, string.Empty);
        }

        if (SymbolUsages.Locate(usage, lineText) is not var (start, length))
        {
            return new ReferenceItem(usage, lineText.Trim(), string.Empty, string.Empty);
        }

        return new ReferenceItem(
            usage,
            lineText[..start].TrimStart(),
            lineText.Substring(start, length),
            lineText[(start + length)..].TrimEnd()
        );
    }
}

/// <summary>Every place a knot, stitch, label, variable, function, etc. is defined and used (Shift+F12).</summary>
public sealed partial class ReferencesToolViewModel : Tool
{
    private readonly IMessenger _messenger;
    private int _cursor = -1;

    public ReferencesToolViewModel(IMessenger messenger)
    {
        _messenger = messenger;
        Id = DockIds.References;
        Title = "References";
        CanClose = true;
        CanPin = true;
        CanFloat = true;
    }

    public ObservableCollection<ReferenceItem> Items { get; } = [];

    [ObservableProperty]
    public partial ReferenceItem? SelectedItem { get; set; }

    /// <summary>The symbol shown, or null before the first search.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Header), nameof(Placeholder))]
    public partial SymbolDefinition? Target { get; private set; }

    /// <summary>Set by the shell when a project opens or closes.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Placeholder))]
    public partial bool HasProject { get; set; }

    /// <summary>E.g. "knot forest: 3 references in 2 files".</summary>
    public string Header
    {
        get
        {
            if (Target is not { } target)
            {
                return string.Empty;
            }

            var uses = Items.Count(i => !i.IsDefinition);
            var files = Items.Select(i => i.Range.File).Distinct().Count();
            return $"{SymbolRename.KindName(target.Kind)} {target.QualifiedName}: {uses} {(uses == 1 ? "reference" : "references")} in {files} {(files == 1 ? "file" : "files")}";
        }
    }

    public string Placeholder =>
        !HasProject ? Placeholders.NoProject
        : Target is null ? "Put the cursor on a name and use Find All References"
        : "Not found";

    /// <summary>Shows the places <paramref name="target"/> is defined and used, reading lines through <paramref name="lineAt"/>.</summary>
    public void Show(
        SymbolDefinition target,
        IReadOnlyList<SymbolUsage> usages,
        Func<string, int, string?> lineAt
    )
    {
        var selected = SelectedItem?.Range;
        Items.Clear();
        foreach (
            var usage in usages
                .OrderBy(u => u.Range.File == target.Range.File ? 0 : 1)
                .ThenBy(u => u.Range.File, StringComparer.Ordinal)
                .ThenBy(u => u.Range.Start)
        )
        {
            Items.Add(ReferenceItem.Create(usage, lineAt(usage.Range.File, usage.Range.Line)));
        }

        // Keep the selection on a refresh after an edit, as long as the same place is still there.
        SelectedItem =
            Target is { } previous
            && previous.QualifiedName == target.QualifiedName
            && previous.Kind == target.Kind
            && selected is { } range
                ? Items.FirstOrDefault(i => i.Range == range)
                : null;
        _cursor = SelectedItem is null ? -1 : Items.IndexOf(SelectedItem);
        Target = target;
        OnPropertyChanged(nameof(Header));
    }

    /// <summary>Empties the list (e.g. when the project closes).</summary>
    public void Clear()
    {
        Items.Clear();
        SelectedItem = null;
        _cursor = -1;
        Target = null;
    }

    /// <summary>Opens the selected place.</summary>
    [RelayCommand]
    private void Open(ReferenceItem? item)
    {
        item ??= SelectedItem;
        if (item is not null)
        {
            _cursor = Items.IndexOf(item);
            _messenger.Send(new NavigateToSourceMessage(item.Range.File, item.Range));
        }
    }

    /// <summary>Goes to the next place in the list, cycling.</summary>
    [RelayCommand]
    private void Next() => Step(+1);

    /// <summary>Goes to the previous place in the list, cycling.</summary>
    [RelayCommand]
    private void Previous() => Step(-1);

    private void Step(int direction)
    {
        if (Items.Count == 0)
        {
            _messenger.Send(new StatusMessage("No references"));
            return;
        }

        var next =
            _cursor < 0 || _cursor >= Items.Count
                ? (direction > 0 ? 0 : Items.Count - 1)
                : (_cursor + direction + Items.Count) % Items.Count;
        SelectedItem = Items[next];
        Open(Items[next]);
        _messenger.Send(new StatusMessage($"{next + 1} of {Items.Count}: {Items[next].Location}"));
    }
}
