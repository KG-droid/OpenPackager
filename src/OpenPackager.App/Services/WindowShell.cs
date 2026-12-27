using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.Core.Services;

namespace OpenPackager.App.Services;

public sealed record DialogButton(string Text, bool IsDefault, IRelayCommand Command);

public sealed partial class Dialog : ObservableObject
{
    public required string Title { get; init; }
    public string Text { get; init; } = "";
    public bool HasText => Text.Length > 0;
    public IDialogContent? Content { get; init; }
    public bool HasContent => Content is not null;
    public double Width => HasContent ? 720 : 460;
    public string Label { get; init; } = "";
    public bool HasInput { get; init; }
    public bool IsProgress { get; init; }
    [ObservableProperty] public partial string Input { get; set; } = "";
    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] public partial double Percent { get; set; }
    [ObservableProperty] public partial bool IsIndeterminate { get; set; } = true;
    public IReadOnlyList<DialogButton> Buttons { get; set; } = [];
    public required Action Dismiss { get; init; }
}

/// <summary>Shows dialogs, progress and messages inside the main window.</summary>
public sealed partial class WindowShell(Window window) : ObservableObject, IShell
{
    private readonly Stack<Dialog> open = new();
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDialog))]
    public partial Dialog? Current { get; set; }
    public bool HasDialog => Current is not null;
    [ObservableProperty] public partial string Message { get; set; } = "";
    [ObservableProperty] public partial bool HasMessage { get; set; }
    private DispatcherTimer? timer;

    private void Push(Dialog dialog) { open.Push(dialog); Current = dialog; }
    private void Pop(Dialog dialog)
    {
        var rest = open.Where(d => d != dialog).Reverse().ToList();
        open.Clear();
        foreach (var d in rest) open.Push(d);
        Current = open.Count > 0 ? open.Peek() : null;
    }

    private static FilePickerFileType Type(FileKind kind) => new(kind.Name) { Patterns = kind.Patterns };
    private static string? Local(IStorageItem? item) => item?.TryGetLocalPath();

    public async Task<IReadOnlyList<string>> PickFilesAsync(string title, bool multiple, params FileKind[] kinds) =>
        [.. (await window.StorageProvider.OpenFilePickerAsync(new() { Title = title, AllowMultiple = multiple, FileTypeFilter = [.. kinds.Select(Type)] })).Select(Local).OfType<string>()];

    public async Task<string?> PickFolderAsync(string title) => Local((await window.StorageProvider.OpenFolderPickerAsync(new() { Title = title })).FirstOrDefault());

    public async Task<string?> PickSaveAsync(string title, string suggestedName, FileKind kind) =>
        Local(await window.StorageProvider.SaveFilePickerAsync(new() { Title = title, SuggestedFileName = suggestedName, DefaultExtension = kind.Patterns[0][2..], FileTypeChoices = [Type(kind)], ShowOverwritePrompt = true }));

    public async Task<int> AskAsync(string title, string text, params string[] buttons)
    {
        var result = new TaskCompletionSource<int>();
        var dialog = new Dialog { Title = title, Text = text, Dismiss = () => result.TrySetResult(-1) };
        dialog.Buttons = [.. buttons.Select((b, i) => new DialogButton(b, i == 0, new RelayCommand(() => result.TrySetResult(i))))];
        Push(dialog);
        try { return await result.Task; }
        finally { Pop(dialog); }
    }

    public async Task<bool> ShowAsync(string title, IDialogContent content, string confirm)
    {
        var result = new TaskCompletionSource<bool>();
        var dialog = new Dialog { Title = title, Content = content, Dismiss = () => result.TrySetResult(false) };
        dialog.Buttons = [new(confirm, true, new RelayCommand(() => { if (content.CanConfirm) result.TrySetResult(true); })), new("Cancel", false, new RelayCommand(() => result.TrySetResult(false)))];
        Push(dialog);
        try { return await result.Task; }
        finally { Pop(dialog); }
    }

    public async Task<string?> PromptAsync(string title, string label, string initial = "", string confirm = "OK")
    {
        var result = new TaskCompletionSource<string?>();
        Dialog dialog = null!;
        dialog = new Dialog { Title = title, Label = label, HasInput = true, Input = initial, Dismiss = () => result.TrySetResult(null) };
        dialog.Buttons = [new(confirm, true, new RelayCommand(() => result.TrySetResult(dialog.Input))), new("Cancel", false, new RelayCommand(() => result.TrySetResult(null)))];
        Push(dialog);
        try { return await result.Task; }
        finally { Pop(dialog); }
    }

    public async Task<bool> RunAsync(string title, Func<IProgress<BuildProgress>, CancellationToken, Task> work)
    {
        using var cancel = new CancellationTokenSource();
        var dialog = new Dialog { Title = title, IsProgress = true, Dismiss = () => { } };
        dialog.Buttons = [new("Cancel", false, new RelayCommand(() => { cancel.Cancel(); dialog.Status = "Cancelling"; }))];
        var progress = new Progress<BuildProgress>(p =>
        {
            dialog.Status = p.Message;
            if (p.Fraction is not { } f) return;
            (dialog.IsIndeterminate, dialog.Percent) = (false, f * 100);
        });
        Push(dialog);
        string? error = null;
        var clock = Stopwatch.StartNew();
        try
        {
            await work(progress, cancel.Token);
            // After a longer wait people should see the bar arrive. Something quick must not be held up for that.
            if (!dialog.IsIndeterminate && clock.Elapsed > TimeSpan.FromSeconds(1.5)) { dialog.Percent = 100; await Task.Delay(500); }
        }
        catch (OperationCanceledException) { error = ""; }
        // Whatever fails while saving or building must reach the user rather than close the program.
        catch (Exception ex) { error = ex.Message + (ex is BuildException { Diagnostics: { Count: > 0 } list } ? "\n\n" + string.Join('\n', list.Where(d => d.Severity == Severity.Error).Take(8).Select(d => "- " + d.Message)) : ""); }
        finally { Pop(dialog); }
        if (error is null) return true;
        if (error.Length > 0) await AskAsync(title + " did not finish", error, "Close");
        return false;
    }

    public void Notify(string message)
    {
        (Message, HasMessage) = (message, true);
        timer?.Stop();
        timer = new() { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += (_, _) => { timer.Stop(); HasMessage = false; };
        timer.Start();
    }

    public async Task CopyAsync(string text)
    {
        // Another program can hold the clipboard for a moment.
        try { if (window.Clipboard is { } clipboard) await clipboard.SetTextAsync(text); Notify("Copied"); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or TimeoutException) { Notify("The clipboard is in use by another program. Try again."); }
    }

    public void OpenWebPage(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { Notify($"No browser could be opened. The address is {url}"); }
    }

    public void OpenInExplorer(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", Directory.Exists(path) ? $"\"{path}\"" : $"/select,\"{path}\"") { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception ex) { Notify(ex.Message); }
    }
}
