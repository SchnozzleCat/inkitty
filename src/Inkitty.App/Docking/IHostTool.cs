using Avalonia.Controls;
using Dock.Model.Controls;

namespace Inkitty.App.Docking;

/// <summary>
/// A pane added by the program that starts Inkitty: register it as an <see cref="IHostTool"/> with
/// <see cref="AppOptions.ConfigureServices"/>. It docks, floats, hides and is saved in the layout like the
/// built-in ones, and the View menu shows it. Its <c>Id</c> must be unique and stay the same (see <see cref="DockIds"/>).
/// </summary>
public interface IHostTool : ITool
{
    /// <summary>The dock it starts in, e.g. <see cref="DockIds.LeftDock"/>.</summary>
    string DefaultDock { get; }

    /// <summary>Creates the view; its <c>DataContext</c> becomes this tool.</summary>
    Control CreateView();
}
