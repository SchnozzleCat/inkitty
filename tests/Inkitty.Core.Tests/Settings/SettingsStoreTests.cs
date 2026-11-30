using Inkitty.Core.Settings;
using Inkitty.Core.Tests.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Inkitty.Core.Tests.Settings;

public class SettingsStoreTests
{
    [Test]
    public async Task Round_trips_settings()
    {
        using var dir = new TempDirectory();
        var store = new SettingsStore(dir.Path);

        store.Update(s =>
            s with
            {
                AutoSave = AutoSaveMode.AfterDelay,
                EditorFontSize = 16,
                ColorTheme = "dracula",
            }
        );
        await store.FlushAsync();

        var reloaded = new SettingsStore(dir.Path).Current;
        await Assert.That(reloaded.AutoSave).IsEqualTo(AutoSaveMode.AfterDelay);
        await Assert.That(reloaded.EditorFontSize).IsEqualTo(16);
        await Assert.That(reloaded.ColorTheme).IsEqualTo("dracula");
    }

    [Test]
    public async Task Saves_after_debounce()
    {
        using var dir = new TempDirectory();
        var time = new FakeTimeProvider();
        var store = new SettingsStore(dir.Path, time);

        store.Update(s => s with { WordWrap = false });
        await Assert.That(dir.Exists(SettingsStore.FileName)).IsFalse();

        time.Advance(TimeSpan.FromSeconds(1));
        for (var i = 0; i < 50 && !dir.Exists(SettingsStore.FileName); i++)
        {
            await Task.Yield();
            Thread.Sleep(10);
        }

        await Assert.That(dir.Exists(SettingsStore.FileName)).IsTrue();
    }

    [Test]
    public async Task Concurrent_saves_dont_collide_and_the_latest_wins()
    {
        using var dir = new TempDirectory();
        var logger = new ErrorCountingLogger();
        var store = new SettingsStore(dir.Path, logger: logger, debounce: TimeSpan.Zero);

        // Zero debounce: every update starts a timer save, racing the explicit flushes.
        var flushes = Enumerable
            .Range(1, 40)
            .Select(size =>
                Task.Run(async () =>
                {
                    store.Update(s => s with { EditorFontSize = 8 + size % 20 });
                    await store.FlushAsync();
                })
            );
        await Task.WhenAll(flushes);
        store.Update(s => s with { EditorFontSize = 31 });
        await store.FlushAsync();

        await Assert.That(logger.Errors).IsEqualTo(0);
        await Assert.That(new SettingsStore(dir.Path).Current.EditorFontSize).IsEqualTo(31);
        await Assert.That(Directory.GetFiles(dir.Path, "*.tmp")).IsEmpty();
    }

    private sealed class ErrorCountingLogger : ILogger<SettingsStore>
    {
        private int _errors;

        public int Errors => Volatile.Read(ref _errors);

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        )
        {
            if (logLevel >= LogLevel.Error)
            {
                Interlocked.Increment(ref _errors);
            }
        }
    }

    [Test]
    public async Task Unreadable_file_falls_back_to_defaults()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root")
        {
            return; // relies on Unix permissions, which root ignores
        }

        using var dir = new TempDirectory();
        var path = dir.Write(SettingsStore.FileName, """{ "editorFontSize": 20 }""");
        File.SetUnixFileMode(path, UnixFileMode.None);

        var store = new SettingsStore(dir.Path);

        await Assert.That(store.Current).IsEqualTo(new AppSettings());
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        await Assert.That(dir.Read(SettingsStore.FileName)).Contains("20"); // left alone, not moved aside
    }

    [Test]
    public async Task Corrupt_file_falls_back_to_defaults_and_is_backed_up()
    {
        using var dir = new TempDirectory();
        dir.Write(SettingsStore.FileName, "{ not json");

        var store = new SettingsStore(dir.Path);

        await Assert.That(store.Current).IsEqualTo(new AppSettings());
        await Assert.That(dir.Exists(SettingsStore.FileName + ".bak")).IsTrue();
    }

    [Test]
    public async Task Old_default_editor_font_is_upgraded_but_custom_fonts_are_kept()
    {
        using var dir = new TempDirectory();
        dir.Write(
            SettingsStore.FileName,
            """{ "editorFontFamily": "Cascadia Mono, Menlo, Consolas, DejaVu Sans Mono, monospace" }"""
        );
        await Assert
            .That(new SettingsStore(dir.Path).Current.EditorFontFamily)
            .IsEqualTo(AppSettings.DefaultEditorFont);

        dir.Write(SettingsStore.FileName, """{ "editorFontFamily": "Iosevka" }""");
        await Assert
            .That(new SettingsStore(dir.Path).Current.EditorFontFamily)
            .IsEqualTo("Iosevka");
    }

    [Test]
    [Arguments("Dark", "dark-plus")]
    [Arguments("Light", "light-plus")]
    [Arguments("System", "system")]
    public async Task Legacy_light_dark_setting_migrates_to_colour_theme(
        string legacy,
        string expected
    )
    {
        using var dir = new TempDirectory();
        dir.Write(SettingsStore.FileName, $$"""{ "theme": "{{legacy}}" }""");

        await Assert.That(new SettingsStore(dir.Path).Current.ColorTheme).IsEqualTo(expected);
    }

    [Test]
    public async Task Key_bindings_round_trip_and_default_to_none()
    {
        using var dir = new TempDirectory();
        var store = new SettingsStore(dir.Path);
        await Assert.That(store.Current.KeyBindings.Count).IsEqualTo(0);

        store.Update(s =>
            s with
            {
                KeyBindings = new Dictionary<string, string>
                {
                    ["file.save"] = "Mod+Alt+S",
                    ["go.nextIssue"] = "",
                },
            }
        );
        await store.FlushAsync();

        var reloaded = new SettingsStore(dir.Path).Current.KeyBindings;
        await Assert.That(reloaded["file.save"]).IsEqualTo("Mod+Alt+S");
        await Assert.That(reloaded["go.nextIssue"]).IsEqualTo(string.Empty);
        await Assert.That(dir.Read(SettingsStore.FileName)).Contains("\"keyBindings\"");
    }

    [Test]
    public async Task Null_key_bindings_in_the_file_load_as_none()
    {
        using var dir = new TempDirectory();
        dir.Write(SettingsStore.FileName, """{ "keyBindings": null, "editorFontSize": 20 }""");

        var settings = new SettingsStore(dir.Path).Current;

        await Assert.That(settings.KeyBindings.Count).IsEqualTo(0);
        await Assert.That(settings.EditorFontSize).IsEqualTo(20);
    }

    [Test]
    public async Task Recent_projects_are_deduplicated_and_capped()
    {
        var settings = new AppSettings();
        for (var i = 0; i < 15; i++)
        {
            settings = settings.WithRecentProject($"/p/{i}.ink");
        }

        settings = settings.WithRecentProject("/p/3.ink");

        await Assert.That(settings.RecentProjects.Count).IsEqualTo(AppSettings.MaxRecentProjects);
        await Assert.That(settings.RecentProjects[0]).IsEqualTo("/p/3.ink");
        await Assert.That(settings.RecentProjects.Count(p => p == "/p/3.ink")).IsEqualTo(1);
    }

    [Test]
    public async Task Values_are_clamped()
    {
        var settings = new AppSettings { EditorFontSize = 1000, CompileDebounceMs = 0 };

        await Assert.That(settings.EditorFontSize).IsEqualTo(72);
        await Assert.That(settings.CompileDebounceMs).IsEqualTo(50);
    }

    [Test]
    public async Task Config_directory_honours_xdg_on_linux()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.Test("Linux only");
        }

        var path = AppPaths.ConfigDirectory(name => name == "XDG_CONFIG_HOME" ? "/xdg" : null);

        await Assert.That(path).IsEqualTo("/xdg/Inkitty");
    }
}
