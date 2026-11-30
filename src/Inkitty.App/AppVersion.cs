using System.Reflection;

namespace Inkitty.App;

/// <summary>
/// The versions shown in the status bar. Release builds get theirs from their tag (CI passes
/// <c>-p:Version=0.1.0</c>); other builds are "dev". The commit they were built from is added when known.
/// </summary>
public static class AppVersion
{
    /// <summary>The app's version for display, e.g. "Inkitty v0.1.0 (3216abd)" or "Inkitty dev (3216abd)".</summary>
    public static string Display { get; } =
        $"Inkitty {Format(InformationalVersionOf(typeof(AppVersion).Assembly))}";

    /// <summary>The ink compiler's version for display, e.g. "Compiler v1.2.1 (35c63e5)".</summary>
    public static string Compiler { get; } =
        $"Compiler {Format(InformationalVersionOf(typeof(Ink.Compiler).Assembly))}";

    private static string? InformationalVersionOf(Assembly assembly) =>
        assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

    /// <summary>
    /// Turns an informational version ("0.1.0+3216abd…", "0.0.0-dev+3216abd…") into the form shown,
    /// "v0.1.0 (3216abd)" or "dev (3216abd)", without the name in front.
    /// </summary>
    public static string Format(string? informationalVersion)
    {
        if (string.IsNullOrWhiteSpace(informationalVersion))
        {
            return "dev";
        }

        var plus = informationalVersion.IndexOf('+', StringComparison.Ordinal);
        var version = plus < 0 ? informationalVersion : informationalVersion[..plus];
        var commit = plus < 0 ? null : informationalVersion[(plus + 1)..];
        var suffix = commit is { Length: > 0 } ? $" ({commit[..Math.Min(7, commit.Length)]})" : "";
        if (version.StartsWith("0.0.0-dev", StringComparison.Ordinal))
        {
            return $"dev{suffix}";
        }

        // A plain release number gets the usual "v"; anything else (e.g. a Nix "0-unstable-…") as given.
        var shown =
            char.IsAsciiDigit(version[0]) && version.Contains('.', StringComparison.Ordinal)
                ? $"v{version}"
                : version;
        return shown + suffix;
    }
}
