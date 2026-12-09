using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace Rigvet.App.Services;

/// <summary>Saves exported reports. Local files only; nothing is ever uploaded.</summary>
public interface IFileSaver
{
    /// <summary>Asks the user for a location and writes <paramref name="content"/>. Returns the local path, or null if cancelled.</summary>
    Task<string?> SaveAsync(string suggestedFileName, ExportFormat format, string content);
}

public enum ExportFormat { Json, Html }

/// <summary><see cref="IFileSaver"/> backed by the window's <see cref="IStorageProvider"/>.</summary>
public sealed class StorageProviderFileSaver(TopLevel topLevel) : IFileSaver
{
    private static readonly FilePickerFileType JsonType = new("JSON") { Patterns = ["*.json"], MimeTypes = ["application/json"] };
    private static readonly FilePickerFileType HtmlType = new("HTML") { Patterns = ["*.html"], MimeTypes = ["text/html"] };

    public async Task<string?> SaveAsync(string suggestedFileName, ExportFormat format, string content)
    {
        var type = format == ExportFormat.Json ? JsonType : HtmlType;
        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = suggestedFileName,
            DefaultExtension = format == ExportFormat.Json ? "json" : "html",
            FileTypeChoices = [type],
            ShowOverwritePrompt = true,
        });

        if (file is null)
        {
            return null;
        }

        using (file)
        {
            // Only plain local files: never write to a cloud/virtual provider location.
            var localPath = file.TryGetLocalPath() ?? throw new InvalidOperationException("Only local files are supported.");
            await File.WriteAllTextAsync(localPath, content, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return localPath;
        }
    }
}
