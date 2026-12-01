using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Dock.Model.Mvvm.Controls;
using Inkitty.App.Docking;
using Inkitty.App.Messages;
using Inkitty.Core.StoryMap;

namespace Inkitty.App.ViewModels.Tools;

/// <summary>
/// The story map: knots and stitches as a flow chart, with the player's current position and the path
/// it took highlighted. Mirrors the player, so map and transcript always show the same playthrough.
/// </summary>
public sealed partial class StoryMapToolViewModel : Tool
{
    private readonly PlayerToolViewModel _player;
    private readonly IMessenger _messenger;

    public StoryMapToolViewModel(PlayerToolViewModel player, IMessenger messenger)
    {
        _player = player;
        _messenger = messenger;
        Id = DockIds.StoryMap;
        Title = "Map";
        CanClose = true;
        CanPin = true;
        CanFloat = true;
        _player.PropertyChanged += OnPlayerPropertyChanged;
    }

    /// <summary>The graph on show: every turn (knots, stitches, choices and gathers), with what each one does.</summary>
    public StoryGraph Graph => _player.DetailedGraph;

    public StoryProgress Progress => _player.DetailedProgress;

    public bool HasProject => _player.HasProject;

    /// <summary>Scroll the map to keep the current knot visible as the story moves.</summary>
    [ObservableProperty]
    public partial bool FollowCurrent { get; set; } = true;

    public string Summary
    {
        get
        {
            // Knots and stitches only: choices and gathers are steps within them.
            var knots = _player.Graph.Nodes.Count(n =>
                n.Kind is StoryNodeKind.Knot or StoryNodeKind.Stitch
            );
            var visited = _player.Graph.Nodes.Count(n =>
                n.Kind is StoryNodeKind.Knot or StoryNodeKind.Stitch
                && _player.Progress.WasVisited(n.Id)
            );
            return knots == 0 ? string.Empty : $"{visited} of {knots} visited";
        }
    }

    /// <summary>Raised to ask the view to fit the whole map, or centre on the current knot.</summary>
    public event EventHandler<string?>? ViewRequested;

    /// <summary>Opens the knot or stitch in the editor.</summary>
    [RelayCommand]
    public void OpenNode(string id)
    {
        if (Graph.Find(id)?.Range is { } range)
        {
            _messenger.Send(new NavigateToSourceMessage(range.File, range));
        }
    }

    /// <summary>Plays on to a node: makes the choices that lead there (see <see cref="PlayerToolViewModel.TravelToAsync"/>).</summary>
    public Task TravelTo(string id) => _player.TravelToAsync(id);

    [RelayCommand]
    private void FitToView() => ViewRequested?.Invoke(this, null);

    [RelayCommand]
    private void CenterOnCurrent()
    {
        if (Progress.CurrentNode is { } id)
        {
            ViewRequested?.Invoke(this, id);
        }
    }

    private void OnPlayerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerToolViewModel.Graph):
            case nameof(PlayerToolViewModel.DetailedGraph):
                OnPropertyChanged(nameof(Graph));
                OnPropertyChanged(nameof(Summary));
                break;
            case nameof(PlayerToolViewModel.HasProject):
                OnPropertyChanged(nameof(HasProject));
                break;
            case nameof(PlayerToolViewModel.Progress):
            case nameof(PlayerToolViewModel.DetailedProgress):
                OnPropertyChanged(nameof(Progress));
                OnPropertyChanged(nameof(Summary));
                break;
        }
    }
}
