using Avalonia;
using Dock.Model.Core;
using Dock.Settings;
using Inkitty.App;

namespace Inkitty.Desktop;

public static class Program
{
    [STAThread]
    public static int Main(string[] args) =>
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = InkittyAppBuilder.Configure().UsePlatformDetect();

        if (UseManagedDockWindows())
        {
            builder = builder.UseFloatingWindowHostMode(DockFloatingWindowHostMode.Managed);
        }

        if (OperatingSystem.IsLinux() && UseOverlayPopups())
        {
            builder = builder.With(new X11PlatformOptions { OverlayPopups = true });
        }

        // Avalonia's native Wayland backend is still experimental, so X11/XWayland stays the default.
        // Use native Wayland when there is no X server to fall back to, or when asked explicitly.
        if (OperatingSystem.IsLinux() && UseNativeWayland())
        {
            builder = builder.UseWayland();
        }

        return builder;
    }

    /// <summary>
    /// On Linux, floating panels and the drag preview are drawn inside the main window instead of as
    /// separate OS windows. Tiling window managers (Hyprland, Sway, i3, ...) map, tile or focus those
    /// extra windows, which cancels the drag the moment it starts. INKITTY_NATIVE_DOCK_WINDOWS=1 opts out.
    /// </summary>
    private static bool UseManagedDockWindows()
    {
        var native = Environment.GetEnvironmentVariable("INKITTY_NATIVE_DOCK_WINDOWS");
        return native switch
        {
            "1" or "true" => false,
            "0" or "false" => true,
            _ => OperatingSystem.IsLinux(),
        };
    }

    /// <summary>
    /// Under XWayland, popups (tooltips, menus, dropdowns) are drawn inside the main window instead of as
    /// separate X11 windows. Compositors like Hyprland place, focus or route the pointer to such windows
    /// in ways that make the main window see the pointer leave, which closes the tooltip, which then
    /// reopens: it flickers endlessly. Overlay popups
    /// can't extend past the window edge, so plain X11 sessions keep real popup windows.
    /// INKITTY_OVERLAY_POPUPS=1/0 forces it on or off.
    /// </summary>
    private static bool UseOverlayPopups()
    {
        var forced = Environment.GetEnvironmentVariable("INKITTY_OVERLAY_POPUPS");
        return forced switch
        {
            "1" or "true" => true,
            "0" or "false" => false,
            _ => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")),
        };
    }

    private static bool UseNativeWayland()
    {
        var forced = Environment.GetEnvironmentVariable("INKITTY_WAYLAND");
        if (forced is "0" or "false")
        {
            return false;
        }

        var hasWayland = !string.IsNullOrEmpty(
            Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")
        );
        var hasX11 = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"));
        return hasWayland && (forced is "1" or "true" || !hasX11);
    }
}
