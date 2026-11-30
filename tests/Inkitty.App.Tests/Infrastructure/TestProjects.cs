using System.Text;

namespace Inkitty.App.Tests.Infrastructure;

/// <summary>Ink projects the UI tests open, written to a fresh temp folder for each test so it can modify them.</summary>
public static class TestProjects
{
    /// <summary>
    /// A small story over three files: a main file with a variable, a constant and TODO, a forest chapter with
    /// a stitch, a labelled choice, a tag and a function, and a town chapter that only diverts into its stitch.
    /// </summary>
    public static readonly (string Path, string Text)[] MultiFile =
    [
        (
            "main.ink",
            """
            // A small multi-file story.
            INCLUDE chapters/forest.ink
            INCLUDE chapters/town.ink

            VAR has_torch = false
            CONST MAX_COURAGE = 3

            -> start

            === start ===
            Once upon a time, at the edge of a dark wood, you stood at a crossroads.
            TODO: write a better opening line
            * [Go left, into the forest] -> forest
            * [Go right, towards the town] -> town.square
            * {has_torch} [Light the torch first] -> light_torch

            === light_torch ===
            ~ has_torch = true
            The torch flickers into life.
            -> start

            """
        ),
        (
            "chapters/forest.ink",
            """
            === forest ===
            The forest is dark. # mood: gloomy
            * (light) [Light a torch]
                ~ has_torch = true
                You can see a path ahead.
                -> forest.clearing
            * [Turn back] -> start

            = clearing
            A quiet clearing. Birds sing.
            { courage() > 1: You feel brave. | You feel uneasy. }
            -> town.square

            === function courage() ===
            ~ return MAX_COURAGE - 1

            """
        ),
        (
            "chapters/town.ink",
            """
            === town ===
            -> square

            = square
            The town square bustles with life.
            {forest.light: Someone admires your torch.}
            * [Visit the inn] The inn is warm. -> END
            * [Head back to the crossroads] -> start

            """
        ),
    ];

    /// <summary>Writes <see cref="MultiFile"/> to a temp folder; returns the path of its main.ink.</summary>
    public static string WriteMultiFile(out string root) => Write(MultiFile, out root);

    /// <summary>Writes <see cref="MultiFile"/> to a temp folder; returns the path of its main.ink.</summary>
    public static string WriteMultiFile() => Write(MultiFile, out _);

    /// <summary>Writes a one-file project to a temp folder; returns the path of its main.ink.</summary>
    public static string Write(string mainInk) => Write([("main.ink", mainInk)], out _);

    /// <summary>Writes a project to a temp folder; returns the path of its first file (the main file).</summary>
    public static string Write((string Path, string Text)[] files, out string root)
    {
        root = Path.Join(Path.GetTempPath(), "inkitty-app-tests", Guid.NewGuid().ToString("N"));
        foreach (var (path, text) in files)
        {
            var target = Path.Join(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, text);
        }

        return Path.Join(root, files[0].Path);
    }

    /// <summary>
    /// A long story, for tests about size: <paramref name="knots"/> knots, each with two stitches of three
    /// choices that divert onwards, so its outline has well over 300 elements and its map is wide.
    /// </summary>
    public static string Large(int knots = 40)
    {
        var ink = new StringBuilder("-> knot_0\n");
        for (var k = 0; k < knots; k++)
        {
            var next = k + 1 < knots ? $"knot_{k + 1}" : "END";
            ink.Append(
                $"""

                === knot_{k} ===
                Knot {k} begins.
                -> first

                = first
                * [Look around {k}] You look around. -> second
                * [Wait {k}] You wait. -> second
                * [Skip ahead {k}] -> {next}

                = second
                * [Go on from {k}] -> {next}
                * [Go back to {k}] -> first
                * [Stop at {k}] -> END

                """
            );
        }

        return Write(ink.ToString());
    }
}
