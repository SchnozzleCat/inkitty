using System.Text.RegularExpressions;

namespace Inkitty.Core.Symbols;

/// <summary>One replacement of a symbol's name: the name token at <see cref="Range"/> becomes the new name.</summary>
public sealed record RenameEdit(SourceRange Range, string OldText);

/// <summary>
/// Renaming a knot, stitch, function, label, variable, temporary, parameter or constant: its definition
/// and every reference the compiler resolved to it, across all files.
/// </summary>
public static partial class SymbolRename
{
    /// <summary>The kinds of symbol that can be renamed. Lists and externals are named by game code, so they're left alone.</summary>
    public static bool CanRename(SymbolKind kind) =>
        kind
            is SymbolKind.Knot
                or SymbolKind.Stitch
                or SymbolKind.Function
                or SymbolKind.Label
                or SymbolKind.Variable
                or SymbolKind.Temporary
                or SymbolKind.Parameter
                or SymbolKind.Constant;

    /// <summary>The symbol defined or referenced at a position (also just after its name, where the caret ends up after typing it).</summary>
    public static SymbolDefinition? FindAt(
        SymbolIndex symbols,
        string file,
        SourcePosition position
    )
    {
        foreach (
            var at in (SourcePosition[])[position, position with { Column = position.Column - 1 }]
        )
        {
            if (symbols.FindDefinitionAt(file, at) is { } definition)
            {
                return definition;
            }

            if (symbols.FindReferenceAt(file, at) is { Target: { } target })
            {
                return target;
            }
        }

        return null;
    }

    /// <summary>The name tokens to replace: the definition, then its references, each once.</summary>
    public static IReadOnlyList<RenameEdit> EditsFor(
        SymbolIndex symbols,
        SymbolDefinition target
    ) => [.. SymbolUsages.Find(symbols, target).Select(u => new RenameEdit(u.Range, u.Text))];

    /// <summary>
    /// Where in its line an edit's name is: (0-based start, length), or null if the line no longer has it there.
    /// The name is looked for inside the range, as some ranges are wider than the name (ink records a label's
    /// as the whole <c>(name)</c>).
    /// </summary>
    public static (int Start, int Length)? Locate(RenameEdit edit, string lineText)
    {
        var range = edit.Range;
        if (range.IsWholeLine || range.Start.Line != range.End.Line || range.Start.Column < 1)
        {
            return null;
        }

        var from = range.Start.Column - 1;
        var to = Math.Min(range.End.Column - 1, lineText.Length);
        for (
            var i = lineText.IndexOf(edit.OldText, from, StringComparison.Ordinal);
            i >= 0 && i + edit.OldText.Length <= to;
            i = lineText.IndexOf(edit.OldText, i + 1, StringComparison.Ordinal)
        )
        {
            var before = i > 0 && IsNameChar(lineText[i - 1]);
            var after =
                i + edit.OldText.Length < lineText.Length
                && IsNameChar(lineText[i + edit.OldText.Length]);
            if (!before && !after)
            {
                return (i, edit.OldText.Length);
            }
        }

        return null;
    }

    private static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>Why <paramref name="newName"/> can't be used for <paramref name="target"/>, or null if it can.</summary>
    public static string? Validate(SymbolIndex symbols, SymbolDefinition target, string newName)
    {
        if (!IdentifierPattern().IsMatch(newName) || newName.All(char.IsAsciiDigit))
        {
            return $"'{newName}' isn't a valid name: use letters, digits and underscores (not only digits).";
        }

        if (Ink.Parsed.Story.IsReservedKeyword(newName) || newName is "END" or "DONE")
        {
            return $"'{newName}' is a reserved word in ink.";
        }

        if (Ink.Parsed.FunctionCall.IsBuiltIn(newName))
        {
            return $"'{newName}' is the name of a built-in function.";
        }

        // Approximately ink's own checks (Story.CheckForNamingCollisions): names at the top level (knots,
        // functions, variables, constants, lists) clash with everything; stitches, labels, temporaries and
        // parameters clash with the top level and with each other inside the same knot or stitch.
        var global = target.Container is null;
        var clash = symbols.Definitions.FirstOrDefault(d =>
            d != target
            && d.Name == newName
            && d.Kind != SymbolKind.ListItem
            && (global || d.Container is null || d.Container == target.Container)
        );
        return clash is null
            ? null
            : $"There's already a {KindName(clash.Kind)} called '{newName}' ({clash.Range}).";
    }

    public static string KindName(SymbolKind kind) =>
        kind switch
        {
            SymbolKind.ListItem => "list item",
            SymbolKind.Temporary => "temporary variable",
            SymbolKind.External => "external function",
            _ => kind.ToString().ToLowerInvariant(),
        };

    [GeneratedRegex(@"^[\p{L}\p{Mn}\p{Nd}_]+$")]
    private static partial Regex IdentifierPattern();
}
