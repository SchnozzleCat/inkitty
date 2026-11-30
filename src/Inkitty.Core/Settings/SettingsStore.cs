using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Inkitty.Core.Settings;

public interface ISettingsStore
{
    AppSettings Current { get; }

    event EventHandler<AppSettings>? Changed;

    void Update(Func<AppSettings, AppSettings> change);

    Task FlushAsync();
}

/// <summary>
/// Loads and saves <see cref="AppSettings"/>. Writes are debounced; a corrupt file is moved
/// aside to <c>settings.json.bak</c> and defaults are used.
/// </summary>
public sealed class SettingsStore : ISettingsStore, IAsyncDisposable
{
    public const string FileName = "settings.json";

    private readonly string _path;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly TimeSpan _debounce;
    private readonly Lock _gate = new();

    /// <summary>One write at a time: a debounced save can still be running when a flush starts.</summary>
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private ITimer? _pendingSave;

    public SettingsStore(
        string directory,
        TimeProvider? time = null,
        ILogger<SettingsStore>? logger = null,
        TimeSpan? debounce = null
    )
    {
        _path = Path.Join(directory, FileName);
        _time = time ?? TimeProvider.System;
        _logger = logger ?? (ILogger)NullLogger.Instance;
        _debounce = debounce ?? TimeSpan.FromMilliseconds(500);
        Current = Load();
    }

    public string FilePath => _path;

    public AppSettings Current { get; private set; }

    public event EventHandler<AppSettings>? Changed;

    public void Update(Func<AppSettings, AppSettings> change)
    {
        AppSettings updated;
        lock (_gate)
        {
            updated = change(Current);
            if (updated == Current)
            {
                return;
            }

            Current = updated;
            _pendingSave?.Dispose();
            _pendingSave = _time.CreateTimer(
                _ => _ = SaveNowAsync(),
                null,
                _debounce,
                Timeout.InfiniteTimeSpan
            );
        }

        Changed?.Invoke(this, updated);
    }

    public async Task FlushAsync()
    {
        bool pending;
        lock (_gate)
        {
            pending = _pendingSave is not null;
            _pendingSave?.Dispose();
            _pendingSave = null;
        }

        if (pending)
        {
            await SaveNowAsync();
        }
    }

    public ValueTask DisposeAsync() => new(FlushAsync());

    private AppSettings Load()
    {
        if (!File.Exists(_path))
        {
            return new AppSettings();
        }

        string json;
        try
        {
            json = File.ReadAllText(_path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unreadable (permissions, locked, a directory...): start with defaults rather than fail to
            // start. The file is left alone; it isn't known to be corrupt.
            _logger.LogWarning(ex, "Could not read settings file {Path}; using defaults", _path);
            return new AppSettings();
        }

        try
        {
            var loaded = JsonSerializer.Deserialize(json, SettingsJsonContext.Default.AppSettings)
                ?? new AppSettings();
            return Migrate(loaded, json);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            _logger.LogWarning(ex, "Settings file {Path} is corrupt; using defaults", _path);
            try
            {
                File.Move(_path, _path + ".bak", overwrite: true);
            }
            catch (IOException)
            {
                // Best effort only.
            }

            return new AppSettings();
        }
    }

    /// <summary>Upgrades values written by older versions.</summary>
    private static AppSettings Migrate(AppSettings loaded, string json)
    {
        if (AppSettings.LegacyDefaultEditorFonts.Contains(loaded.EditorFontFamily))
        {
            loaded = loaded with { EditorFontFamily = AppSettings.DefaultEditorFont };
        }

        // "theme": "Light"/"Dark" predates "colorTheme".
        using var document = JsonDocument.Parse(
            json,
            new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            }
        );
        var root = document.RootElement;
        if (
            !root.TryGetProperty("colorTheme", out _)
            && root.TryGetProperty("theme", out var legacy)
            && legacy.ValueKind == JsonValueKind.String
        )
        {
            loaded = loaded with
            {
                ColorTheme = legacy.GetString() switch
                {
                    "Light" => "light-plus",
                    "Dark" => "dark-plus",
                    _ => "system",
                },
            };
        }

        return loaded;
    }

    private async Task SaveNowAsync()
    {
        lock (_gate)
        {
            _pendingSave?.Dispose();
            _pendingSave = null;
        }

        await _writeLock.WaitAsync();
        var temp = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            // Read Current inside the write lock, so the last write to finish is always the newest.
            var snapshot = Current;
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            await using (var stream = File.Create(temp))
            {
                await JsonSerializer.SerializeAsync(
                    stream,
                    snapshot,
                    SettingsJsonContext.Default.AppSettings
                );
            }

            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save settings to {Path}", _path);
            TryDelete(temp);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort only.
        }
    }
}
