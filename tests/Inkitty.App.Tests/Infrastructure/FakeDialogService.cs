using Inkitty.App.Services;

namespace Inkitty.App.Tests.Infrastructure;

/// <summary>Scriptable dialogs for UI tests.</summary>
public sealed class FakeDialogService : IDialogService
{
    public string? NextOpenPath { get; set; }

    public string? NextNewProjectPath { get; set; }

    public UnsavedChangesChoice UnsavedChoice { get; set; } = UnsavedChangesChoice.Discard;

    public List<string> Errors { get; } = [];

    public int UnsavedPrompts { get; private set; }

    public Task<string?> PickInkFileToOpenAsync() => Task.FromResult(NextOpenPath);

    public Task<string?> PickNewProjectFileAsync() => Task.FromResult(NextNewProjectPath);

    public Task<UnsavedChangesChoice> AskUnsavedChangesAsync(string what)
    {
        UnsavedPrompts++;
        return Task.FromResult(UnsavedChoice);
    }

    /// <summary>Copies saved with <see cref="SaveCopyAsync"/> (file name, contents).</summary>
    public List<(string Name, byte[] Contents)> SavedCopies { get; } = [];

    public Task<bool> SaveCopyAsync(string suggestedFileName, byte[] contents)
    {
        SavedCopies.Add((suggestedFileName, contents));
        return Task.FromResult(true);
    }

    /// <summary>What <see cref="AskTextAsync"/> answers (null = cancelled).</summary>
    public string? NextText { get; set; }

    /// <summary>Messages of the text prompts shown.</summary>
    public List<string> TextPrompts { get; } = [];

    public Task<string?> AskTextAsync(
        string title,
        string message,
        string initialText,
        string confirmLabel
    )
    {
        TextPrompts.Add(message);
        return Task.FromResult(NextText);
    }

    public Task ShowErrorAsync(string title, string message)
    {
        Errors.Add($"{title}: {message}");
        return Task.CompletedTask;
    }
}
