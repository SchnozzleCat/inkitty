using Inkitty.Core.Projects;
using Inkitty.Core.Tests.Infrastructure;

namespace Inkitty.Core.Tests.Projects;

public class GeneratedProjectTests
{
    [Test]
    public async Task Main_file_stays_in_memory_and_includes_come_from_disk()
    {
        using var dir = new TempDirectory();
        dir.Write("part.ink", "=== part\nHello.\n-> END\n");
        dir.Write("other.ink", "=== other\n-> END\n");

        var project = InkProject.OpenGenerated(
            dir.Path,
            "story.ink",
            "INCLUDE part.ink\r\n-> part\r\n"
        );
        await Assert
            .That(project.Files.Select(f => f.RelativePath))
            .IsEquivalentTo(["story.ink", "part.ink"]);
        await Assert.That(project.Main.IsReadOnly).IsTrue();
        await Assert.That(project.Find("part.ink")!.IsReadOnly).IsFalse();
        await Assert.That(project.Main.Text).IsEqualTo("INCLUDE part.ink\n-> part\n");

        project.Main.SetGeneratedText("INCLUDE other.ink\n-> other\n");
        project.RefreshIncludes();
        await Assert
            .That(project.CreateSnapshot().Files)
            .IsEquivalentTo(["story.ink", "other.ink"]);
        await Assert.That(project.DirtyFiles).IsEmpty();

        await project.SaveAsync(project.Main);
        await Assert.That(File.Exists(Path.Join(dir.Path, "story.ink"))).IsFalse();
    }

    [Test]
    public async Task Only_generated_files_take_generated_text()
    {
        using var dir = new TempDirectory();
        dir.Write("main.ink", "Hi.\n");
        var project = InkProject.Open(Path.Join(dir.Path, "main.ink"));

        await Assert
            .That(() => project.Main.SetGeneratedText("Ho.\n"))
            .Throws<InvalidOperationException>();
    }
}
