using System.Text.Json;
using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;
using OpenPackager.Msix;

namespace OpenPackager.App.Services;

/// <summary>
/// An edit made directly to a package rather than through the model: table rows, a new table, or the manifest text.
/// <see cref="Model"/> is the project as it was just before, so replaying the steps in order gives the same package.
/// </summary>
public sealed record DirectEdit(string Model, IReadOnlyList<TableEdit>? Rows = null, string? NewTable = null, string? Manifest = null);

/// <summary>What is needed to rebuild a document after a crash.</summary>
public sealed class RecoveryState
{
    public DocumentKind Kind { get; set; }
    public string Name { get; set; } = "";
    public string? FilePath { get; set; }
    /// <summary>The package the edits apply to, with its size and date so a changed file is noticed.</summary>
    public string? BasePath { get; set; }
    public long BaseSize { get; set; }
    public DateTime BaseModified { get; set; }
    /// <summary>The transform the session started from. Kept here because saving replaces the file.</summary>
    public byte[]? InitialTransform { get; set; }
    public List<DirectEdit> Edits { get; set; } = [];
    public string Model { get; set; } = "";
    public DateTime SavedAt { get; set; }
}

public sealed record RecoveredWork(string Folder, RecoveryState State)
{
    public string Name => State.Name;
    public string Detail => $"{State.SavedAt.ToLocalTime():g}" + (State.FilePath is { } path ? $", {path}" : ", never saved");
}

/// <summary>Keeps a copy of unsaved work in the local profile until it is saved or discarded.</summary>
public sealed class RecoveryWriter : IDisposable
{
    private readonly string folder = Path.Combine(Recovery.Root, Guid.NewGuid().ToString("N"));
    private readonly object gate = new();
    private FileStream? hold;
    private Task pending = Task.CompletedTask;
    private int latest;
    private bool keep, disposed;

    /// <summary>Writes the state in the background. Only the newest state matters, so older ones still waiting are skipped.</summary>
    public Task Write(RecoveryState state, Action<string> failed)
    {
        var turn = Interlocked.Increment(ref latest);
        return pending = pending.ContinueWith(_ =>
        {
            lock (gate)
            {
                if (turn != latest || disposed) return;
                try
                {
                    Directory.CreateDirectory(folder);
                    // The open file tells other instances that this session is alive. Windows releases it when the process ends, however it ends.
                    hold ??= new FileStream(Path.Combine(folder, Recovery.LockName), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
                    var temp = Path.Combine(folder, "state.tmp");
                    using (var stream = File.Create(temp)) { JsonSerializer.Serialize(stream, state); stream.Flush(true); }
                    File.Move(temp, Path.Combine(folder, Recovery.StateName), true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed(ex.Message); }
            }
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    /// <summary>Removes the copy, because the work was saved or discarded.</summary>
    public void Clear()
    {
        Interlocked.Increment(ref latest);
        lock (gate)
        {
            hold?.Dispose();
            hold = null;
            Recovery.Delete(folder);
        }
    }

    /// <summary>Leaves the copy in place for the next launch, for example when Windows is shutting down.</summary>
    public void Keep() => keep = true;

    public void Dispose()
    {
        if (disposed) return;
        if (keep) { pending.Wait(TimeSpan.FromSeconds(5)); lock (gate) { disposed = true; hold?.Dispose(); hold = null; } }
        else { Clear(); disposed = true; }
    }
}

public static class Recovery
{
    internal const string LockName = "in-use", StateName = "state.json";
    public static string Root => Path.Combine(Path.GetDirectoryName(AppSettings.FilePath)!, "Recovery");

    /// <summary>Work left behind by sessions that are no longer running, newest first.</summary>
    public static IReadOnlyList<RecoveredWork> Find()
    {
        var result = new List<RecoveredWork>();
        if (!Directory.Exists(Root)) return result;
        foreach (var folder in Directory.EnumerateDirectories(Root))
        {
            try
            {
                var hold = Path.Combine(folder, LockName);
                if (File.Exists(hold)) using (new FileStream(hold, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                using var stream = File.OpenRead(Path.Combine(folder, StateName));
                if (JsonSerializer.Deserialize<RecoveryState>(stream) is { Model.Length: > 0 } state) result.Add(new(folder, state));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { } // In use by another window, or incomplete.
        }
        return [.. result.OrderByDescending(r => r.State.SavedAt)];
    }

    public static void Delete(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Records where a document came from. Call right after opening it.</summary>
    public static RecoveryState Describe(PackageDocument document)
    {
        var state = new RecoveryState { Kind = document.Kind, FilePath = document.FilePath, BasePath = document is MsiDocument msi ? msi.BasePath : document is MsixDocument ? document.FilePath : null };
        if (state.BasePath is { } path && new FileInfo(path) is { Exists: true } info) (state.BaseSize, state.BaseModified) = (info.Length, info.LastWriteTimeUtc);
        if (document.Kind == DocumentKind.Transform && document.FilePath is { } mst && File.Exists(mst)) state.InitialTransform = File.ReadAllBytes(mst);
        return state;
    }

    /// <summary>Rebuilds the document with all unsaved edits.</summary>
    public static PackageDocument Restore(RecoveredWork work)
    {
        var state = work.State;
        if (state.Kind == DocumentKind.Project) return new ProjectDocument(ProjectSerializer.Deserialize(state.Model), state.FilePath);

        var info = new FileInfo(state.BasePath!);
        if (!info.Exists) throw new BuildException($"The unsaved changes belong to {info.FullName}, which no longer exists. Put the file back and try again.");
        if (info.Length != state.BaseSize || info.LastWriteTimeUtc != state.BaseModified) throw new BuildException($"{info.FullName} was changed after this work was done, so the unsaved changes no longer fit it. Put the earlier file back and try again.");

        PackageDocument document;
        if (state.Kind == DocumentKind.Msix) document = MsixDocument.Open(state.BasePath!);
        else if (state.Kind == DocumentKind.Msi) document = MsiDocument.Open(state.BasePath!);
        else
        {
            string? transform = null;
            if (state.InitialTransform is { } bytes) File.WriteAllBytes(transform = Path.Combine(work.Folder, "initial.mst"), bytes);
            document = MsiDocument.OpenTransform(state.BasePath!, transform, state.FilePath);
        }
        try
        {
            foreach (var edit in state.Edits) Replay(document, edit);
            document.Model = ProjectSerializer.Deserialize(state.Model);
            return document;
        }
        catch { document.Dispose(); throw; }
    }

    private static void Replay(PackageDocument document, DirectEdit edit)
    {
        document.Model = ProjectSerializer.Deserialize(edit.Model);
        if (document is MsixDocument msix) { msix.SetManifestText(edit.Manifest!); return; }
        var msi = (MsiDocument)document;
        msi.Synchronize();
        if (edit.NewTable is { } table) msi.CreateTable(table);
        if (edit.Rows is { } rows) TableEdits.Apply(msi.Database, rows);
        msi.Reload();
    }
}
