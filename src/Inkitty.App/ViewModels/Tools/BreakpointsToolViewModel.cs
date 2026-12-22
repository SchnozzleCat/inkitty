using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Dock.Model.Mvvm.Controls;
using Inkitty.App.Docking;
using Inkitty.App.Messages;
using Inkitty.Core.Playback;
using Inkitty.Core.Symbols;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Inkitty.App.ViewModels.Tools;

/// <summary>One row of the breakpoints pane. Renaming it saves the list.</summary>
/// <remarks>
/// The breakpoint itself is internal: Dock's layout serializer generates code for every type reachable from
/// a tool's public properties, and can't handle some of a breakpoint's (its <see cref="DateTimeOffset"/>).
/// </remarks>
public sealed partial class BreakpointItem : ObservableObject
{
    private readonly Action _changed;

    internal BreakpointItem(StoryBreakpoint breakpoint, Action changed)
    {
        Breakpoint = breakpoint;
        _changed = changed;
        Name = breakpoint.Name;
    }

    internal StoryBreakpoint Breakpoint { get; private set; }

    [ObservableProperty]
    public partial string Name { get; set; }

    partial void OnNameChanged(string value)
    {
        if (Breakpoint.Name != value)
        {
            Breakpoint = Breakpoint with { Name = value };
            _changed();
        }
    }

    /// <summary>Where it was set, e.g. <c>main.ink:12</c>.</summary>
    public string Location =>
        Breakpoint switch
        {
            { File: { } file, Line: { } line } => $"{file}:{line}",
            { Line: { } line } => $"line {line}",
            _ => "start",
        };

    public string Detail =>
        $"{Breakpoint.Choices.Count} {(Breakpoint.Choices.Count == 1 ? "choice" : "choices")}, set {Breakpoint.Created.ToLocalTime():g}";

    internal SourceRange? Range =>
        Breakpoint is { File: { } file, Line: { } line } ? SourceRange.WholeLine(file, line) : null;
}

/// <summary>
/// The breakpoints pane: saved points in the playthrough to go back to. Each keeps the choices that led
/// there and the seed (see <see cref="StoryBreakpoint"/>); they're saved next to the main ink file.
/// </summary>
public sealed partial class BreakpointsToolViewModel : Tool
{
    private readonly PlayerToolViewModel _player;
    private readonly IMessenger _messenger;
    private readonly ILogger _logger;
    private ProjectViewModel? _project;
    private BreakpointStore? _store;
    private Task _saving = Task.CompletedTask;

    public BreakpointsToolViewModel(
        PlayerToolViewModel player,
        IMessenger messenger,
        ILoggerFactory? loggerFactory = null
    )
    {
        _player = player;
        _messenger = messenger;
        _logger = (
            loggerFactory ?? NullLoggerFactory.Instance
        ).CreateLogger<BreakpointsToolViewModel>();
        Id = DockIds.Breakpoints;
        Title = "Breakpoints";
        CanClose = true;
        CanPin = true;
        CanFloat = true;
        _player.PropertyChanged += OnPlayerPropertyChanged;
    }

    public ObservableCollection<BreakpointItem> Items { get; } = [];

    [ObservableProperty]
    public partial BreakpointItem? SelectedItem { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    public partial bool HasProject { get; private set; }

    public bool HasItems => Items.Count > 0;

    public string Placeholder =>
        HasProject
            ? "No breakpoints. Play to a point in the story and add one to come back to it."
            : Placeholders.NoProject;

    /// <summary>Where the breakpoints are saved (for the tooltip).</summary>
    public string? FilePath => _store?.Path;

    /// <summary>The last save, for tests.</summary>
    internal Task Saving => _saving;

    /// <summary>Called by the shell when a project opens or closes: loads its breakpoints.</summary>
    public void Attach(ProjectViewModel? project)
    {
        _project = project;
        // Breakpoints of a generated story aren't saved: its text only lasts as long as the session.
        _store =
            project is null || project.Project.Main.IsReadOnly
                ? null
                : new BreakpointStore(
                    BreakpointStore.PathFor(project.Project.RootDirectory, project.Project.MainFile)
                );
        HasProject = project is not null;
        Items.Clear();
        if (_store is not null)
        {
            try
            {
                foreach (var breakpoint in _store.Load())
                {
                    Items.Add(new BreakpointItem(breakpoint, Save));
                }
            }
            catch (Exception ex)
                when (ex
                        is System.Text.Json.JsonException
                            or IOException
                            or UnauthorizedAccessException
                )
            {
                _logger.LogWarning(ex, "Could not read breakpoints from {Path}", _store.Path);
                _messenger.Send(
                    new StatusMessage(
                        $"Couldn't read {Path.GetFileName(_store.Path)}: {ex.Message}"
                    )
                );
            }
        }

        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(Placeholder));
        OnPropertyChanged(nameof(FilePath));
    }

    /// <summary>Adds a breakpoint at the current position of the playthrough.</summary>
    [RelayCommand(CanExecute = nameof(HasProject))]
    private void Add()
    {
        if (_player.CaptureBreakpoint() is not { } breakpoint)
        {
            _messenger.Send(new StatusMessage("Start playing the story to add a breakpoint"));
            return;
        }

        var item = new BreakpointItem(breakpoint, Save);
        Items.Add(item);
        SelectedItem = item;
        OnPropertyChanged(nameof(HasItems));
        Save();
        _messenger.Send(new StatusMessage($"Added breakpoint \"{breakpoint.Name}\""));
    }

    /// <summary>Goes back to a breakpoint: replays the story to it.</summary>
    [RelayCommand]
    private void Load(BreakpointItem? item)
    {
        item ??= SelectedItem;
        if (item is null)
        {
            return;
        }

        _player.LoadBreakpoint(item.Breakpoint);
        _messenger.Send(new StatusMessage($"Loaded breakpoint \"{item.Name}\""));
    }

    [RelayCommand]
    private void Delete(BreakpointItem? item)
    {
        item ??= SelectedItem;
        if (item is null || !Items.Remove(item))
        {
            return;
        }

        OnPropertyChanged(nameof(HasItems));
        Save();
    }

    /// <summary>Shows the line a breakpoint was set at.</summary>
    [RelayCommand]
    private void Open(BreakpointItem? item)
    {
        item ??= SelectedItem;
        if (item?.Range is { } range)
        {
            _messenger.Send(new NavigateToSourceMessage(range.File, range));
        }
    }

    /// <summary>Writes the list out. Saves run one after another (each after the last), so the last one wins.</summary>
    private void Save()
    {
        if (_store is not { } store)
        {
            return;
        }

        List<StoryBreakpoint> breakpoints = [.. Items.Select(i => i.Breakpoint)];
        var previous = _saving;
        _saving = SaveAfterAsync(previous, store, breakpoints);
    }

    private async Task SaveAfterAsync(
        Task previous,
        BreakpointStore store,
        List<StoryBreakpoint> breakpoints
    )
    {
        await previous;
        try
        {
            await store.SaveAsync(breakpoints);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not save breakpoints to {Path}", store.Path);
            _messenger.Send(new StatusMessage($"Couldn't save breakpoints: {ex.Message}"));
        }
    }

    private void OnPlayerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerToolViewModel.HasProject))
        {
            OnPropertyChanged(nameof(Placeholder));
        }
    }
}
