using Avalonia.Media;
using Inkitty.App.Tests.Infrastructure;
using Inkitty.Core.Settings;

namespace Inkitty.App.Tests;

[NotInParallel("ui")]
public class FontTests
{
    [Test]
    public async Task Default_editor_font_resolves_to_bundled_jetbrains_mono() =>
        await HeadlessSession.Run(async () =>
        {
            var typeface = new Typeface(FontFamily.Parse(AppSettings.DefaultEditorFont));
            var found = FontManager.Current.TryGetGlyphTypeface(typeface, out var glyphs);

            await Assert.That(found).IsTrue();
            await Assert.That(glyphs!.FamilyName).IsEqualTo("JetBrains Mono");
        });

    [Test]
    public async Task Editor_uses_jetbrains_mono() =>
        await HeadlessSession.Run(async () =>
        {
            await using var app = AppFixture.Create();
            await app.OpenAsync(TestProjects.WriteMultiFile());
            var editor = app.EditorFor(app.Shell.ActiveDocument!)!;

            FontManager.Current.TryGetGlyphTypeface(
                new Typeface(editor.TextEditor.FontFamily),
                out var glyphs
            );
            await Assert.That(glyphs?.FamilyName).IsEqualTo("JetBrains Mono");
        });

    // The browser has no system fonts: characters the UI font (Inter) lacks must come from a bundled font.
    [Test]
    [Arguments('\u2500')] // ─ box drawing
    [Arguments('\u2588')] // █ block element
    [Arguments('\u219D')] // ↝ the chosen-choice arrow
    [Arguments('\u2261')] // ≡ the outline's list icon
    public async Task Characters_missing_from_inter_fall_back_to_jetbrains_mono(char c) =>
        await HeadlessSession.Run(async () =>
        {
            var found = FontManager.Current.TryMatchCharacter(
                c,
                FontStyle.Normal,
                FontWeight.Normal,
                FontStretch.Normal,
                FontFamily.Default,
                null,
                out var typeface
            );

            await Assert.That(found).IsTrue();
            await Assert.That(typeface.FontFamily.Name).IsEqualTo("JetBrains Mono");
        });
}
