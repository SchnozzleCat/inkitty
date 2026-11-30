namespace Inkitty.Core.Symbols;

/// <summary>A place a symbol's name appears: its definition, or a use the compiler resolved to it.</summary>
/// <param name="Range">The name token (some are wider, e.g. a label's <c>(name)</c>).</param>
/// <param name="Text">The name as written there (one path component, or a whole variable name).</param>
public sealed record SymbolUsage(SourceRange Range, string Text, bool IsDefinition);

/// <summary>Finding every place a knot, stitch, label, variable, function, etc. is defined and used.</summary>
public static class SymbolUsages
{
    /// <summary>The definition first, then every reference to it in index order, each place once.</summary>
    public static IReadOnlyList<SymbolUsage> Find(SymbolIndex symbols, SymbolDefinition target) =>
        [
            .. (
                (IEnumerable<SymbolUsage>)
                    [new SymbolUsage(target.Range, target.Name, IsDefinition: true)]
            )
                .Concat(
                    symbols
                        .References.Where(r => r.Target == target)
                        .Select(r => new SymbolUsage(r.Range, r.Text, IsDefinition: false))
                )
                .DistinctBy(u => u.Range),
        ];

    /// <summary>
    /// The same symbol in a newer index (after an edit its range, and so its record, changes), matched by
    /// kind and qualified name; null if it's gone.
    /// </summary>
    public static SymbolDefinition? Resolve(SymbolIndex symbols, SymbolDefinition previous) =>
        symbols.Definitions.FirstOrDefault(d => d == previous)
        ?? symbols.Definitions.FirstOrDefault(d =>
            d.Kind == previous.Kind && d.QualifiedName == previous.QualifiedName
        );

    /// <summary>Where in its line a usage's name is: (0-based start, length), or null if it isn't there any more.</summary>
    public static (int Start, int Length)? Locate(SymbolUsage usage, string lineText) =>
        SymbolRename.Locate(new RenameEdit(usage.Range, usage.Text), lineText);
}
