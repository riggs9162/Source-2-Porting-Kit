using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace PortingKit.Desktop;

/// <summary>A named group of file patterns for a file picker, for example <c>new("Textures", "*.vtf", "*.png")</c>.</summary>
public sealed record FileFilter(string Name, params string[] Patterns);

/// <summary>Native file pickers and small modal messages, owned by whichever window holds the calling control.</summary>
public static class KitDialogs
{
    private static TopLevel Top(Visual owner) =>
        TopLevel.GetTopLevel(owner) ?? throw new InvalidOperationException("The control is not in a window.");

    private static async Task<IStorageFolder?> FolderAsync(IStorageProvider storage, string? start)
    {
        if (string.IsNullOrWhiteSpace(start))
            return null;
        var folder = Directory.Exists(start) ? start : Path.GetDirectoryName(start);
        return folder is not null && Directory.Exists(folder) ? await storage.TryGetFolderFromPathAsync(folder) : null;
    }

    private static List<FilePickerFileType>? Types(FileFilter[] filters) => filters.Length == 0 ? null :
        [.. filters.Select(filter => new FilePickerFileType(filter.Name) { Patterns = filter.Patterns })];

    /// <returns>The chosen file, or null when the picker was cancelled.</returns>
    public static async Task<string?> OpenFileAsync(Visual owner, string title, string? start = null, params FileFilter[] filters) =>
        (await OpenFilesAsync(owner, title, start, false, filters)).FirstOrDefault();

    public static async Task<IReadOnlyList<string>> OpenFilesAsync(Visual owner, string title, string? start, bool multiple, params FileFilter[] filters)
    {
        var storage = Top(owner).StorageProvider;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title, AllowMultiple = multiple, FileTypeFilter = Types(filters),
            SuggestedStartLocation = await FolderAsync(storage, start)
        });
        return [.. files.Select(file => file.TryGetLocalPath()).OfType<string>()];
    }

    /// <returns>The chosen folder, or null when the picker was cancelled.</returns>
    public static async Task<string?> OpenFolderAsync(Visual owner, string title, string? start = null)
    {
        var storage = Top(owner).StorageProvider;
        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title, SuggestedStartLocation = await FolderAsync(storage, start)
        });
        return folders.Select(folder => folder.TryGetLocalPath()).OfType<string>().FirstOrDefault();
    }

    /// <returns>The chosen path, or null when the picker was cancelled.</returns>
    public static async Task<string?> SaveFileAsync(Visual owner, string title, string? suggested, string extension, params FileFilter[] filters)
    {
        var storage = Top(owner).StorageProvider;
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title, DefaultExtension = extension, FileTypeChoices = Types(filters), ShowOverwritePrompt = true,
            SuggestedFileName = string.IsNullOrWhiteSpace(suggested) ? null : Path.GetFileName(suggested),
            SuggestedStartLocation = await FolderAsync(storage, suggested)
        });
        return file?.TryGetLocalPath();
    }

    public static Task CopyTextAsync(Visual owner, string text) => Top(owner).Clipboard?.SetTextAsync(text) ?? Task.CompletedTask;

    /// <returns>True when the reader chose the accepting button.</returns>
    public static Task<bool> ConfirmAsync(Visual owner, string title, string message, string accept = "OK", string cancel = "Cancel") =>
        ShowCoreAsync(owner, title, message, accept, cancel, false);

    public static Task ShowAsync(Visual owner, string title, string message) => ShowCoreAsync(owner, title, message, "OK", null, false);

    public static Task ShowErrorAsync(Visual owner, Exception exception) =>
        ShowCoreAsync(owner, AppIdentity.Name, exception.Message, "OK", null, true);

    private static async Task<bool> ShowCoreAsync(Visual owner, string title, string message, string accept, string? cancel, bool error)
    {
        var dialog = new Window
        {
            Title = title, SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, MaxWidth = 640, MinWidth = 360
        }.Bind(Window.BackgroundProperty, KitKeys.Surface);
        var body = new StackPanel { Spacing = 18, Margin = new Thickness(24, 20) };
        var text = Kit.Text(message, brush: error ? KitKeys.Error : KitKeys.Text);
        text.MaxWidth = 560;
        body.Children.Add(text);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = Kit.Primary(accept, () => dialog.Close(true));
        ok.IsDefault = true;
        buttons.Children.Add(ok);
        if (cancel is not null)
        {
            var no = Kit.Button(cancel, () => dialog.Close(false));
            no.IsCancel = true;
            buttons.Children.Add(no);
        }
        body.Children.Add(buttons);
        dialog.Content = body;
        dialog.KeyDown += (_, e) => { if (e.Key == Key.Escape) dialog.Close(false); };
        if (TopLevel.GetTopLevel(owner) is Window window)
            return await dialog.ShowDialog<bool>(window);
        var closed = new TaskCompletionSource<bool>();
        dialog.Closed += (_, _) => closed.TrySetResult(false);
        dialog.Show();
        return await closed.Task;
    }
}
