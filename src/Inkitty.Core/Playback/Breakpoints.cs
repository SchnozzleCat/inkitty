using System.Text.Json;
using System.Text.Json.Serialization;
using Inkitty.Core.FileSystem;

namespace Inkitty.Core.Playback;

/// <summary>
/// A saved point in a playthrough: the choices that lead there and the seed of the story's randomness.
/// Loading one replays those choices, exactly as the player does after an edit, so it restores the
/// transcript and variables too, and keeps working when the story changes (as far as the choices can
/// still be followed).
/// </summary>
/// <param name="Name">What the author calls it; by default the prose where it was set, shortened.</param>
/// <param name="File">Project-relative file of the line the story was at.</param>
/// <param name="Line">That line (1-based), as it was when the breakpoint was set.</param>
public sealed record StoryBreakpoint(
    string Name,
    int Seed,
    ChoiceHistory Choices,
    string? File,
    int? Line,
    DateTimeOffset Created
)
{
    public const int MaxDefaultNameLength = 40;

    /// <summary>A name made from a line of prose: its whitespace squashed, and shortened.</summary>
    public static string NameFrom(string prose)
    {
        var text = string.Join(
            ' ',
            prose.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        );
        return text.Length > MaxDefaultNameLength
            ? text[..(MaxDefaultNameLength - 1)].TrimEnd() + "…"
            : text;
    }
}

/// <summary>
/// Reads and writes a project's breakpoints: <c>&lt;main&gt;.breakpoints.json</c> next to the main ink file,
/// so they travel with the project (and can be put under version control with it).
/// </summary>
public sealed class BreakpointStore(string path, IFileSystem? fileSystem = null)
{
    private const int FormatVersion = 1;

    private readonly IFileSystem _fileSystem = fileSystem ?? PhysicalFileSystem.Instance;

    public string Path { get; } = path;

    /// <summary>Where the breakpoints of the project with this main file are kept.</summary>
    public static string PathFor(string projectRoot, string mainFile) =>
        System.IO.Path.Join(
            projectRoot,
            System.IO.Path.GetFileNameWithoutExtension(mainFile) + ".breakpoints.json"
        );

    /// <summary>The saved breakpoints (none if there's no file). Throws <see cref="JsonException"/> if it can't be read.</summary>
    public IReadOnlyList<StoryBreakpoint> Load()
    {
        if (!_fileSystem.FileExists(Path))
        {
            return [];
        }

        var file = JsonSerializer.Deserialize(
            _fileSystem.ReadAllBytes(Path),
            BreakpointJsonContext.Default.BreakpointFile
        ) ?? throw new JsonException("The breakpoints file is empty.");
        return
        [
            .. (file.Breakpoints ?? []).Select(b => new StoryBreakpoint(
                b.Name ?? string.Empty,
                b.Seed,
                new ChoiceHistory([
                    .. (b.Choices ?? []).Select(c => new RecordedChoice(
                        c.Index,
                        c.Text ?? string.Empty
                    )),
                ]),
                b.File,
                b.Line,
                b.Created
            )),
        ];
    }

    public Task SaveAsync(
        IReadOnlyList<StoryBreakpoint> breakpoints,
        CancellationToken cancellationToken = default
    )
    {
        var file = new BreakpointFile
        {
            Version = FormatVersion,
            Breakpoints =
            [
                .. breakpoints.Select(b => new BreakpointEntry
                {
                    Name = b.Name,
                    File = b.File,
                    Line = b.Line,
                    Seed = b.Seed,
                    Created = b.Created,
                    Choices =
                    [
                        .. b.Choices.Choices.Select(c => new ChoiceEntry
                        {
                            Index = c.Index,
                            Text = c.TextFingerprint,
                        }),
                    ],
                }),
            ],
        };
        return _fileSystem.WriteAllBytesAtomicAsync(
            Path,
            JsonSerializer.SerializeToUtf8Bytes(file, BreakpointJsonContext.Default.BreakpointFile),
            cancellationToken
        );
    }
}

internal sealed class BreakpointFile
{
    public int Version { get; set; }

    public List<BreakpointEntry>? Breakpoints { get; set; }
}

internal sealed class BreakpointEntry
{
    public string? Name { get; set; }

    public string? File { get; set; }

    public int? Line { get; set; }

    public int Seed { get; set; }

    public DateTimeOffset Created { get; set; }

    /// <summary>The choices to make, in order: the index offered, and its text (to find it if choices move).</summary>
    public List<ChoiceEntry>? Choices { get; set; }
}

internal sealed class ChoiceEntry
{
    public int Index { get; set; }

    public string? Text { get; set; }
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true
)]
[JsonSerializable(typeof(BreakpointFile))]
internal sealed partial class BreakpointJsonContext : JsonSerializerContext;
