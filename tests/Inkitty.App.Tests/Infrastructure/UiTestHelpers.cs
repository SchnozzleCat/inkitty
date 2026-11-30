using Avalonia.Headless;
using Avalonia.Threading;

namespace Inkitty.App.Tests.Infrastructure;

public static class UiTestHelpers
{
    /// <summary>Pumps the dispatcher until <paramref name="condition"/> holds (background work posts back to the UI thread).</summary>
    public static async Task<bool> WaitUntil(Func<bool> condition, int timeoutMs = 10_000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                return false;
            }

            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            await Task.Delay(15);
        }

        Dispatcher.UIThread.RunJobs();
        return true;
    }

}
