using System.Text.RegularExpressions;
using Inkitty.Core.Symbols;

namespace Inkitty.Core.Completion;

/// <summary>What a completion item stands for (shown next to it in the list).</summary>
public enum CompletionKind
{
    Knot,
    Stitch,
    Label,
    Function,
    BuiltInFunction,
    External,
    Variable,
    Constant,
    List,
    ListItem,
    Temporary,
    Parameter,
    Keyword,
}

/// <summary>Where completion was asked for.</summary>
public enum CompletionContext
{
    /// <summary>After <c>-&gt;</c> or <c>&lt;-</c>: knots, stitches and labels.</summary>
    Divert,

    /// <summary>Inside <c>{ ... }</c> or on a <c>~</c> line: functions, variables and read counts.</summary>
    Logic,
}

/// <summary>One suggestion.</summary>
/// <param name="Text">The name as it would be written from here (also what the list filters on).</param>
/// <param name="Detail">Description shown beside the list (signature, or where the symbol is defined).</param>
/// <param name="InsertText">Text inserted on accepting, if it isn't <paramref name="Text"/> (e.g. <c>f()</c>).</param>
/// <param name="CaretOffset">Where the caret goes within the inserted text; null for the end.</param>
/// <param name="Priority">Higher sorts first and is preselected (e.g. stitches of the current knot).</param>
public sealed record CompletionItem(
    string Text,
    CompletionKind Kind,
    string? Detail = null,
    string? InsertText = null,
    int? CaretOffset = null,
    double Priority = 0
)
{
    public string Insert => InsertText ?? Text;
}

/// <summary>Suggestions for the word at the caret.</summary>
/// <param name="StartColumn">1-based column where the word being completed starts (the text from there to the caret is replaced).</param>
/// <param name="Prefix">What has been typed of the word so far.</param>
/// <param name="Qualifier">The dotted path before the word (<c>forest</c> in <c>forest.cl</c>), if any.</param>
public sealed record CompletionResult(
    CompletionContext Context,
    int StartColumn,
    string Prefix,
    string? Qualifier,
    IReadOnlyList<CompletionItem> Items
);

/// <summary>
/// Works out what can be written at a position in an ink file: divert targets after <c>-&gt;</c>, and
/// functions, variables and read counts in logic. Text-based, so it works on half-typed source.
/// </summary>
public static partial class CompletionEngine
{
    /// <summary>A divert or thread arrow followed by the (possibly dotted, possibly empty) target typed so far.</summary>
    [GeneratedRegex(@"(?:->|<-)\s*(?<path>[\w.]*)$")]
    private static partial Regex DivertPattern();

    [GeneratedRegex(@"[\w.]*$")]
    private static partial Regex PathPattern();

    /// <summary>A knot or stitch header, with its parameter list if it has one.</summary>
    [GeneratedRegex(@"^\s*=+\s*(?:function\s+)?\w+\s*(?:\((?<params>[^)]*)\))?")]
    private static partial Regex FlowHeaderPattern();

    [GeneratedRegex(@"^\s*~\s*temp\s+(?<name>\w+)")]
    private static partial Regex TempPattern();

    /// <summary>The end of <c>~ temp </c> or <c>~ temp x, ref </c>: a new name goes here.</summary>
    [GeneratedRegex(@"(?:^\s*~\s*temp|\bref)\s+$")]
    private static partial Regex DeclarationPattern();

    [GeneratedRegex(@"(?<name>\w+)\s*$")]
    private static partial Regex ParameterNamePattern();

    /// <summary>The start of a <c>VAR</c> or <c>CONST</c> initialiser: what follows the <c>=</c> is logic.</summary>
    [GeneratedRegex(@"^\s*(?:VAR|CONST)\s+\w+\s*=")]
    private static partial Regex InitialiserPattern();

    /// <summary>ink's built-in functions, with signatures. Names that take no arguments insert <c>NAME()</c>.</summary>
    public static IReadOnlyList<(
        string Name,
        string Signature,
        string Summary
    )> BuiltInFunctions { get; } =
    [
        (
            "CHOICE_COUNT",
            "CHOICE_COUNT()",
            "Number of choices offered so far on this line of the story."
        ),
        ("TURNS", "TURNS()", "Number of turns (choices made) since the story began."),
        (
            "TURNS_SINCE",
            "TURNS_SINCE(-> target)",
            "Turns since a knot or stitch was last visited; -1 if never."
        ),
        (
            "READ_COUNT",
            "READ_COUNT(-> target)",
            "How many times a knot, stitch or label has been visited."
        ),
        ("RANDOM", "RANDOM(min, max)", "A random whole number from min to max, inclusive."),
        (
            "SEED_RANDOM",
            "SEED_RANDOM(seed)",
            "Seeds the random number generator, for repeatable results."
        ),
        ("INT", "INT(value)", "Converts to a whole number, rounding towards zero."),
        ("FLOAT", "FLOAT(value)", "Converts to a decimal number."),
        ("FLOOR", "FLOOR(value)", "Rounds down to a whole number (as a decimal)."),
        ("CEILING", "CEILING(value)", "Rounds up to a whole number (as a decimal)."),
        ("POW", "POW(x, y)", "x to the power of y."),
        ("MIN", "MIN(a, b)", "The smaller of two numbers."),
        ("MAX", "MAX(a, b)", "The larger of two numbers."),
        ("LIST_VALUE", "LIST_VALUE(item)", "The numeric value of a list item."),
        ("LIST_COUNT", "LIST_COUNT(list)", "Number of items in a list."),
        ("LIST_MIN", "LIST_MIN(list)", "The lowest-valued item in a list."),
        ("LIST_MAX", "LIST_MAX(list)", "The highest-valued item in a list."),
        ("LIST_ALL", "LIST_ALL(list)", "Every item the list's type could contain."),
        (
            "LIST_INVERT",
            "LIST_INVERT(list)",
            "The items of the list's type that are not in the list."
        ),
        (
            "LIST_RANGE",
            "LIST_RANGE(list, min, max)",
            "The items of a list between min and max, inclusive."
        ),
        ("LIST_RANDOM", "LIST_RANDOM(list)", "A random item from a list."),
    ];

    private static readonly (string Name, string Detail)[] LogicKeywords =
    [
        ("true", "Boolean"),
        ("false", "Boolean"),
        ("not", "Logical not"),
        ("and", "Logical and"),
        ("or", "Logical or"),
        ("mod", "Remainder"),
        ("has", "List contains"),
        ("hasnt", "List doesn't contain"),
    ];

    /// <summary>
    /// Suggestions for the caret at <paramref name="caret"/> in <paramref name="text"/>, or null if the caret
    /// isn't somewhere that takes a name (prose, comments, strings).
    /// </summary>
    /// <param name="definitions">Every definition in the project (duplicates are fine).</param>
    /// <param name="fileText">
    /// The text of a project file by relative path, used to read functions' parameter lists (whether to put the
    /// caret inside the brackets). Optional; without it, the caret goes inside unless the index says otherwise.
    /// </param>
    public static CompletionResult? Complete(
        string text,
        SourcePosition caret,
        IEnumerable<SymbolDefinition> definitions,
        Func<string, string?>? fileText = null
    )
    {
        var lines = text.Split('\n');
        if (caret.Line < 1 || caret.Line > lines.Length)
        {
            return null;
        }

        var line = lines[caret.Line - 1].TrimEnd('\r');
        var before = line[..Math.Clamp(caret.Column - 1, 0, line.Length)];

        var scan = Scan(before);
        if (scan is LineState.Comment or LineState.String)
        {
            return null;
        }

        CompletionContext context;
        string path;
        if (DivertPattern().Match(before) is { Success: true } divert)
        {
            context = CompletionContext.Divert;
            path = divert.Groups["path"].Value;
        }
        else if (scan == LineState.Logic)
        {
            context = CompletionContext.Logic;
            path = PathPattern().Match(before).Value;
            if (path.Length > 0 && char.IsDigit(path[0]))
            {
                return null; // a number, not a name
            }
        }
        else
        {
            return null;
        }

        if (
            context == CompletionContext.Logic
            && DeclarationPattern().IsMatch(before[..(before.Length - path.Length)])
        )
        {
            return null; // naming something new
        }

        var lastDot = path.LastIndexOf('.');
        var qualifier = lastDot < 0 ? null : path[..lastDot];
        var prefix = path[(lastDot + 1)..];
        var startColumn = before.Length - prefix.Length + 1;

        var defs = definitions as IReadOnlyList<SymbolDefinition> ?? [.. definitions];
        var (knot, stitch) = FallbackSymbolScanner.EnclosingFlow(lines, caret.Line);
        var scope = new Scope(knot, stitch is null || knot is null ? stitch : $"{knot}.{stitch}");

        IEnumerable<CompletionItem> items =
            qualifier is not null ? Members(qualifier, scope, defs, context)
            : context == CompletionContext.Divert ? DivertTargets(scope, defs, lines, caret.Line)
            : LogicNames(scope, defs, lines, caret.Line, before[..(startColumn - 1)], fileText);

        // The same name can come from several sources (index and text scan); keep its best-placed suggestion.
        var sorted = items
            .GroupBy(i => (i.Text, i.Kind))
            .Select(g => g.MaxBy(i => i.Priority)!)
            .OrderByDescending(i => i.Priority)
            .ThenBy(i => i.Text, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new CompletionResult(context, startColumn, prefix, qualifier, sorted);
    }

    /// <param name="Knot">The enclosing knot (or function), if any.</param>
    /// <param name="Flow">The qualified name of the innermost enclosing knot or stitch, if any.</param>
    private readonly record struct Scope(string? Knot, string? Flow)
    {
        /// <summary>Containers searched for a bare name, innermost first (ink's lookup order); null is the top level.</summary>
        public IEnumerable<string?> Containers()
        {
            if (Flow is not null && Flow != Knot)
            {
                yield return Flow;
            }

            if (Knot is not null)
            {
                yield return Knot;
            }

            yield return null;
        }
    }

    private static IEnumerable<CompletionItem> DivertTargets(
        Scope scope,
        IReadOnlyList<SymbolDefinition> defs,
        string[] lines,
        int caretLine
    )
    {
        foreach (var (name, _, isDivert) in ScanLocals(lines, caretLine))
        {
            if (isDivert)
            {
                yield return new CompletionItem(
                    name,
                    CompletionKind.Parameter,
                    "Divert parameter",
                    Priority: 100
                );
            }
        }

        yield return new CompletionItem(
            "END",
            CompletionKind.Keyword,
            "Ends the story.",
            Priority: -1
        );
        yield return new CompletionItem(
            "DONE",
            CompletionKind.Keyword,
            "Ends this flow (or thread) without ending the story.",
            Priority: -1
        );

        foreach (var item in FlowTargets(scope, defs))
        {
            yield return item;
        }
    }

    /// <summary>Knots, stitches and labels, each named as briefly as it can be written from <paramref name="scope"/>.</summary>
    private static IEnumerable<CompletionItem> FlowTargets(
        Scope scope,
        IReadOnlyList<SymbolDefinition> defs
    )
    {
        var containers = scope.Containers().ToList();
        foreach (
            var def in defs.Where(d =>
                d.Kind is SymbolKind.Knot or SymbolKind.Stitch or SymbolKind.Label
            )
        )
        {
            // The innermost enclosing container that holds the target gives the shortest path to it.
            for (var depth = 0; depth < containers.Count; depth++)
            {
                var container = containers[depth];
                if (
                    container is not null
                    && !def.QualifiedName.StartsWith(container + ".", StringComparison.Ordinal)
                )
                {
                    continue;
                }

                var name = container is null
                    ? def.QualifiedName
                    : def.QualifiedName[(container.Length + 1)..];
                var nesting = name.Count(c => c == '.');

                // Nearby, unqualified targets first.
                var priority = (containers.Count - depth) * 10 - nesting;
                yield return Item(name, def, priority);
                break;
            }
        }
    }

    /// <summary>The children of <paramref name="qualifier"/>: stitches and labels of a knot, labels of a stitch, items of a list.</summary>
    private static IEnumerable<CompletionItem> Members(
        string qualifier,
        Scope scope,
        IReadOnlyList<SymbolDefinition> defs,
        CompletionContext context
    )
    {
        var parent = scope
            .Containers()
            .Select(c => c is null ? qualifier : $"{c}.{qualifier}")
            .Select(candidate =>
                defs.FirstOrDefault(d =>
                    d.QualifiedName == candidate
                    && d.Kind
                        is SymbolKind.Knot
                            or SymbolKind.Stitch
                            or SymbolKind.Function
                            or SymbolKind.List
                )
            )
            .FirstOrDefault(d => d is not null);
        if (parent is null)
        {
            return [];
        }

        return defs.Where(d =>
                d.Container == parent.QualifiedName
                && (
                    d.Kind is SymbolKind.Stitch or SymbolKind.Label
                    || (d.Kind == SymbolKind.ListItem && context == CompletionContext.Logic)
                )
            )
            .Select(d => Item(d.Name, d, d.Kind == SymbolKind.Stitch ? 1 : 0));
    }

    private static IEnumerable<CompletionItem> LogicNames(
        Scope scope,
        IReadOnlyList<SymbolDefinition> defs,
        string[] lines,
        int caretLine,
        string beforeWord,
        Func<string, string?>? fileText
    )
    {
        // Locals of the enclosing flow: from the compiler's index, and from the text (for ones typed since).
        foreach (
            var def in defs.Where(d =>
                d.Kind is SymbolKind.Temporary or SymbolKind.Parameter
                && d.Container is not null
                && (d.Container == scope.Flow || d.Container == scope.Knot)
            )
        )
        {
            yield return Item(def.Name, def, 30);
        }

        foreach (var (name, kind, _) in ScanLocals(lines, caretLine))
        {
            yield return new CompletionItem(
                name,
                kind,
                kind == CompletionKind.Parameter ? "Parameter" : "Temporary variable",
                Priority: 30
            );
        }

        foreach (var def in defs)
        {
            switch (def.Kind)
            {
                case SymbolKind.Variable or SymbolKind.Constant or SymbolKind.List:
                    yield return Item(def.Name, def, 20);
                    break;
                case SymbolKind.ListItem:
                    yield return Item(def.Name, def, 5);
                    break;
                case SymbolKind.Function:
                    yield return Call(
                        def.Name,
                        CompletionKind.Function,
                        Describe(def),
                        TakesArguments(def, defs, fileText),
                        15
                    );
                    break;
                case SymbolKind.External:
                    yield return Call(
                        def.Name,
                        CompletionKind.External,
                        Describe(def),
                        takesArguments: true,
                        15
                    );
                    break;
            }
        }

        foreach (var (name, signature, summary) in BuiltInFunctions)
        {
            yield return Call(
                name,
                CompletionKind.BuiltInFunction,
                $"{signature}\n{summary}",
                !signature.EndsWith("()", StringComparison.Ordinal),
                0
            );
        }

        // Knots, stitches and labels read as visit counts.
        foreach (var item in FlowTargets(scope, defs))
        {
            yield return item with
            {
                Priority = item.Priority - 10,
            };
        }

        foreach (var (name, detail) in LogicKeywords)
        {
            yield return new CompletionItem(name, CompletionKind.Keyword, detail, Priority: -20);
        }

        if (beforeWord.TrimStart() == "~")
        {
            yield return new CompletionItem(
                "temp",
                CompletionKind.Keyword,
                "Declares a temporary variable.",
                Priority: -20
            );
            yield return new CompletionItem(
                "return",
                CompletionKind.Keyword,
                "Returns from a function.",
                Priority: -20
            );
        }
    }

    /// <summary>
    /// Whether a function takes arguments: from its parameters in the compiler's index, else from its header
    /// line in the source; null if neither is known.
    /// </summary>
    private static bool? TakesArguments(
        SymbolDefinition function,
        IReadOnlyList<SymbolDefinition> defs,
        Func<string, string?>? fileText
    )
    {
        if (defs.Any(d => d.Kind == SymbolKind.Parameter && d.Container == function.QualifiedName))
        {
            return true;
        }

        if (fileText?.Invoke(function.Range.File) is not { } source)
        {
            return null;
        }

        var header = LineAt(source, function.Range.Line);
        if (header is null || FlowHeaderPattern().Match(header) is not { Success: true } match)
        {
            return null;
        }

        return match.Groups["params"].Success && match.Groups["params"].Value.Trim().Length > 0;
    }

    /// <summary>Line <paramref name="lineNumber"/> (1-based) of <paramref name="text"/>, without splitting the whole text.</summary>
    private static string? LineAt(string text, int lineNumber)
    {
        var start = 0;
        for (var line = 1; line < lineNumber; line++)
        {
            start = text.IndexOf('\n', start) + 1;
            if (start == 0)
            {
                return null;
            }
        }

        var end = text.IndexOf('\n', start);
        return (end < 0 ? text[start..] : text[start..end]).TrimEnd('\r');
    }

    /// <summary>
    /// Parameters of the enclosing knot or stitch, and temporaries declared in it above the caret's line
    /// (not on it: <c>~ temp x = |</c> mustn't offer <c>x</c>).
    /// </summary>
    private static IEnumerable<(string Name, CompletionKind Kind, bool IsDivert)> ScanLocals(
        string[] lines,
        int caretLine
    )
    {
        if (
            caretLine >= 1
            && caretLine <= lines.Length
            && FlowHeaderPattern().IsMatch(lines[caretLine - 1])
        )
        {
            yield break; // on a header itself, its own parameters are being written
        }

        for (var i = Math.Min(caretLine - 1, lines.Length) - 1; i >= 0; i--)
        {
            if (TempPattern().Match(lines[i]) is { Success: true } temp)
            {
                yield return (temp.Groups["name"].Value, CompletionKind.Temporary, false);
            }
            else if (FlowHeaderPattern().Match(lines[i]) is { Success: true } header)
            {
                foreach (
                    var parameter in header
                        .Groups["params"]
                        .Value.Split(
                            ',',
                            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
                        )
                )
                {
                    if (ParameterNamePattern().Match(parameter) is { Success: true } name)
                    {
                        yield return (
                            name.Groups["name"].Value,
                            CompletionKind.Parameter,
                            parameter.Contains("->", StringComparison.Ordinal)
                        );
                    }
                }

                yield break; // locals don't reach past their own knot or stitch
            }
        }
    }

    /// <param name="takesArguments">Whether to put the caret between the brackets; null if unknown (puts it there).</param>
    private static CompletionItem Call(
        string name,
        CompletionKind kind,
        string detail,
        bool? takesArguments,
        double priority
    ) =>
        new(
            name,
            kind,
            detail,
            $"{name}()",
            takesArguments == false ? name.Length + 2 : name.Length + 1,
            priority
        );

    private static CompletionItem Item(string text, SymbolDefinition def, double priority) =>
        new(text, KindOf(def.Kind), Describe(def), Priority: priority);

    private static string Describe(SymbolDefinition def)
    {
        var kind = def.Kind switch
        {
            SymbolKind.ListItem => "List item",
            SymbolKind.Temporary => "Temporary variable",
            SymbolKind.External => "External function",
            _ => def.Kind.ToString(),
        };
        var container =
            def.Container is null || def.Kind is SymbolKind.Temporary or SymbolKind.Parameter
                ? string.Empty
                : $" in {def.Container}";
        return $"{kind}{container}\n{def.Range.File}:{def.Range.Line}";
    }

    private static CompletionKind KindOf(SymbolKind kind) =>
        kind switch
        {
            SymbolKind.Knot => CompletionKind.Knot,
            SymbolKind.Stitch => CompletionKind.Stitch,
            SymbolKind.Function => CompletionKind.Function,
            SymbolKind.Label => CompletionKind.Label,
            SymbolKind.Variable => CompletionKind.Variable,
            SymbolKind.Temporary => CompletionKind.Temporary,
            SymbolKind.Parameter => CompletionKind.Parameter,
            SymbolKind.Constant => CompletionKind.Constant,
            SymbolKind.List => CompletionKind.List,
            SymbolKind.ListItem => CompletionKind.ListItem,
            SymbolKind.External => CompletionKind.External,
            _ => CompletionKind.Keyword,
        };

    private enum LineState
    {
        Text,
        Logic,
        String,
        Comment,
    }

    /// <summary>
    /// What the end of <paramref name="before"/> (a line up to the caret) is: prose, logic (inside an
    /// unclosed <c>{</c>, on a <c>~</c> line, or after the <c>=</c> of a <c>VAR</c>/<c>CONST</c>), a string
    /// literal in logic, or a comment.
    /// </summary>
    private static LineState Scan(string before)
    {
        var trimmed = before.TrimStart();
        var logicLine = trimmed.StartsWith('~') || InitialiserPattern().IsMatch(before);
        var inString = false;
        Stack<int> braces = [];
        for (var i = 0; i < before.Length; i++)
        {
            var c = before[i];
            if (c == '\\')
            {
                i++;
                continue;
            }

            if (inString)
            {
                inString = c != '"';
                continue;
            }

            if (c == '/' && i + 1 < before.Length && before[i + 1] is '/' or '*')
            {
                return LineState.Comment;
            }

            if (c == '"' && (logicLine || braces.Count > 0))
            {
                inString = true;
            }
            else if (c == '{')
            {
                braces.Push(i);
            }
            else if (c == '}' && braces.Count > 0)
            {
                braces.Pop();
            }
        }

        if (inString)
        {
            return LineState.String;
        }

        if (braces.Count > 0)
        {
            // {&a|b}, {~a|b}, {!a|b} are sequences, and after '|' or ':' it's text again ({cond: text|text}).
            var inner = before[(braces.Peek() + 1)..];
            var start = inner.TrimStart();
            return
                start.Length > 0 && start[0] is '&' or '~' or '!'
                || inner.Contains('|', StringComparison.Ordinal)
                || inner.Contains(':', StringComparison.Ordinal)
                ? LineState.Text
                : LineState.Logic;
        }

        return logicLine ? LineState.Logic : LineState.Text;
    }
}
