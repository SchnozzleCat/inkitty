using Avalonia.Controls;
using Avalonia.Input;
using Inkitty.App.ViewModels.Tools;

namespace Inkitty.App.Views.Tools;

public partial class BreakpointsToolView : UserControl
{
    public BreakpointsToolView() => InitializeComponent();

    // Enter loads the selected breakpoint and Delete removes it, unless its name is being edited.
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not BreakpointsToolViewModel vm || e.Source is TextBox)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Enter:
                vm.LoadCommand.Execute(vm.SelectedItem);
                break;
            case Key.Delete:
                vm.DeleteCommand.Execute(vm.SelectedItem);
                break;
            default:
                return;
        }

        e.Handled = true;
    }
}
