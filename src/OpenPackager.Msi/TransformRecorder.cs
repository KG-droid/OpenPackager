using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi.Building;

namespace OpenPackager.Msi;

/// <summary>Something that was chosen or filled in while going through the windows of a package.</summary>
/// <param name="IsFeature">A feature rather than a property.</param>
/// <param name="Before">What the package would do by itself. Null when the property had no value.</param>
/// <param name="After">What was chosen. Null when the property was emptied, such as a cleared check box.</param>
/// <param name="IsSecret">A password, or another value that the package keeps out of its log.</param>
/// <param name="IsOwn">False when the setup worked the value out by itself rather than somebody entering it.</param>
/// <param name="Label">The text next to the control, or the title of the feature.</param>
public sealed record RecordedChange(bool IsFeature, string Name, string? Before, string? After, bool IsSecret, bool IsOwn, string Label);

/// <param name="Finished">False when somebody cancelled before the end.</param>
public sealed record Recording(bool Finished, IReadOnlyList<RecordedChange> Changes);

/// <summary>
/// Shows the windows of a package and notes what is chosen in them, so it can go into a transform. This runs in a copy that has no installation
/// steps left: the end of the windows is the end of it, and nothing on the computer changes.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class TransformRecorder : IDisposable
{
    private const string Library = "OpenPackagerRecorder", First = "OpenPackagerBefore", Last = "OpenPackagerAfter", File_ = "OpenPackagerRecording";
    private readonly string work = Directory.CreateTempSubdirectory("opkg-record-").FullName;
    private readonly string packagePath;
    private readonly string? transformPath;
    private string Copy => Path.Combine(work, "windows.msi");
    private string Notes => Path.Combine(work, "choices");

    public TransformRecorder(string packagePath, string? transformPath = null) => (this.packagePath, this.transformPath) = (Path.GetFullPath(packagePath), transformPath);

    public void Dispose() { try { Directory.Delete(work, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }

    /// <summary>True when the package has windows of its own to go through.</summary>
    public static bool HasWindows(string packagePath)
    {
        using var database = MsiDatabase.Open(packagePath);
        return FirstWindow(database) is not null;
    }

    /// <summary>The first window that waits for an answer, in the order they are shown.</summary>
    private static MsiRow? FirstWindow(MsiDatabase database)
    {
        // The windows without this bit only show that something is going on.
        const int modal = 2;
        var windows = database.ReadTable("Dialog").Where(d => (d.Int("Attributes") & modal) != 0).Select(d => d.Text("Dialog")).ToHashSet();
        var order = database.ReadTable("InstallUISequence").Where(r => r.Int("Sequence") > 0).OrderBy(r => r.Int("Sequence")).ToList();
        // Before this, Windows Installer does not know yet where things go and which features there are.
        var ready = order.FirstOrDefault(r => r.Text("Action") == "CostFinalize")?.Int("Sequence") ?? 0;
        return order.FirstOrDefault(r => windows.Contains(r.Text("Action")) && r.Int("Sequence") > ready) ?? order.FirstOrDefault(r => windows.Contains(r.Text("Action")));
    }

    /// <summary>Makes the copy that shows the windows and cannot do anything else.</summary>
    public string Prepare(IProgress<BuildProgress>? progress = null)
    {
        new WorkProgress(progress, "Preparing the windows", new FileInfo(packagePath).Length).Copy(packagePath, Copy);
        File.SetAttributes(Copy, FileAttributes.Normal);
        using var database = MsiDatabase.Open(Copy, MsiOpenMode.Transact);
        if (transformPath is not null) database.ApplyTransform(transformPath);
        if (FirstWindow(database) is not { } window) throw new BuildException($"{Path.GetFileName(packagePath)} has no windows of its own to go through. Make a transform and change its properties instead.");

        // Everything that does something is in here. Without it there is nothing to install, whatever happens in the windows.
        foreach (var table in new[] { "InstallExecuteSequence", "AdminExecuteSequence", "AdvtExecuteSequence" }) Empty(table);
        // Windows that the package draws itself would run its own program instead of the ones that are recorded.
        if (database.HasTable("MsiEmbeddedUI")) database.DropTable("MsiEmbeddedUI");

        // It must not take itself for an update or a repair of what is already on this computer, or refuse to start here.
        SetProperty("ProductCode", PackageProject.NewGuid());
        SetProperty(File_, Notes);
        database.SetSummary(new Dictionary<SummaryProperty, object?> { [SummaryProperty.PackageCode] = PackageProject.NewGuid() });
        var columns = database.GetColumns("InstallUISequence");
        foreach (var name in new[] { "FindRelatedProducts", "MigrateFeatureStates", "LaunchConditions" }) database.Delete("InstallUISequence", columns, [name]);

        if (!database.HasTable("Binary")) database.CreateTable("Binary", MsiSchema.Tables["Binary"]);
        if (!database.HasTable("CustomAction")) database.CreateTable("CustomAction", MsiSchema.Tables["CustomAction"]);
        database.Insert("Binary", database.GetColumns("Binary"), [[Library, new StreamFile(WarningFiles.Extract("Recorder.dll"))]]);
        var actions = database.GetColumns("CustomAction");
        foreach (var (name, entry) in new[] { (First, "Before"), (Last, "After") })
            database.Insert("CustomAction", actions, [[.. actions.Select(object? (c) => c.Name switch { "Action" => name, "Type" => 1, "Source" => Library, "Target" => entry, _ => null })]]);

        var order = database.ReadTable("InstallUISequence").Where(r => r.Int("Sequence") > 0).OrderBy(r => r.Int("Sequence")).Select(r => (Name: r.Text("Action"), Number: r.Int("Sequence"))).ToList();
        var from = window.Int("Sequence");
        // The window that says "finished" would not be true. The one for errors stays.
        foreach (var row in database.ReadTable("InstallUISequence").Where(r => r.Int("Sequence") is -1 or -2)) database.Delete("InstallUISequence", columns, row.Keys);
        var end = order.FirstOrDefault(r => r.Name == "ExecuteAction").Number is > 0 and var n ? n : order[^1].Number + 1;
        // Two places are needed, so everything from the first window on moves up by one.
        foreach (var (name, number) in order.Where(r => r.Number >= from).Reverse())
            if (name == "ExecuteAction") database.Delete("InstallUISequence", columns, [name]); else database.Update("InstallUISequence", columns, [name], "Sequence", number + 1);
        Add(First, from);
        Add(Last, end + 1);
        database.Commit();
        return Copy;

        void Empty(string table)
        {
            if (!database.HasTable(table)) return;
            for (var i = 0; i < 40 && database.ReadTable(table).Count > 0; i++) database.Execute($"DELETE FROM `{table}`");
            if (database.ReadTable(table).Count > 0) throw new BuildException($"The windows cannot be shown safely, because {table} could not be emptied.");
        }
        void Add(string action, int number) => database.Insert("InstallUISequence", columns, [[.. columns.Select(object? (c) => c.Name switch { "Action" => action, "Sequence" => number, _ => null })]]);
        void SetProperty(string name, string value)
        {
            var properties = database.GetColumns("Property");
            if (database.QueryString("SELECT `Value` FROM `Property` WHERE `Property` = ?", name) is null) database.Insert("Property", properties, [[name, value]]);
            else database.Update("Property", properties, [name], "Value", value);
        }
    }

    /// <summary>Shows the windows and waits until somebody went through them.</summary>
    public async Task<Recording> RunAsync(IProgress<BuildProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        await Task.Run(() => Prepare(progress), cancellationToken);
        progress?.Report(new("Go through the windows of the setup. Nothing is installed at the end."));
        var log = Path.Combine(work, "windows.log");
        // Another program with windows, so not hidden.
        using var process = Process.Start(new ProcessStartInfo("msiexec.exe", ["/i", Copy, "/l*", log]) { UseShellExecute = false }) ?? throw new BuildException("Windows Installer did not start.");
        try { await process.WaitForExitAsync(cancellationToken); }
        catch (OperationCanceledException) { try { process.Kill(true); } catch (InvalidOperationException) { } throw; }
        if (File.Exists(Notes + ".after")) return await Task.Run(() => new Recording(true, Read()), cancellationToken);
        if (process.ExitCode is 1602) return new(false, []);
        var reason = "";
        try { if (InstallLog.Load(log, process.ExitCode) is { } read) reason = string.Join("\n\n", new[] { read.Summary, read.Message }.Where(t => t.Length > 0)); } catch (IOException) { }
        throw new BuildException($"The windows of the setup ended with code {process.ExitCode} before they were finished.\n\n{reason}".TrimEnd());
    }

    // ---- What was chosen ---------------------------------------------------------------------------------------------------

    /// <summary>Always different, or only about the windows and this computer.</summary>
    private static readonly HashSet<string> Ignored = new(StringComparer.Ordinal)
    {
        SetupLayout.ScopeProperty, ScopeNames.Current, ScopeNames.FoundForEveryone, ScopeNames.FoundForMe, NoticeNames.Text, NoticeNames.Version,
        "ACTION", "EXECUTEACTION", "SOURCEDIR", "SourceDir", "OUTOFDISKSPACE", "OUTOFNORBDISKSPACE", "OutOfDiskSpace", "OutOfNoRbDiskSpace", "COSTINGCOMPLETE", "CostingComplete", "PRIMARYFOLDER", "PRIMARYVOLUMEPATH", "PRIMARYVOLUMESPACEAVAILABLE",
        "PRIMARYVOLUMESPACEREMAINING", "PRIMARYVOLUMESPACEREQUIRED", "PrimaryFolder", "PrimaryVolumePath", "PrimaryVolumeSpaceAvailable", "PrimaryVolumeSpaceRemaining", "PrimaryVolumeSpaceRequired", "ROOTDRIVE", "CLIENTPROCESSID", "CLIENTUILEVEL",
        "ADDLOCAL", "ADDSOURCE", "ADDDEFAULT", "ADVERTISE", "REMOVE", "REINSTALL", "INSTALLLEVEL", "Preselected", "ProgressTime", "Time", "Date", "UILevel", "ReplacedInUseFiles", "AFTERREBOOT", "WIXUI_INSTALLDIR_VALID", "ErrorDialog", "Installed", File_
    };

    [GeneratedRegex(@"^\[([A-Za-z_][\w.]*)\]$")] private static partial Regex SetsProperty();

    /// <summary>Reads what the copy noted before and after the windows.</summary>
    public IReadOnlyList<RecordedChange> Read()
    {
        var (before, after) = (Load(Notes + ".before"), Load(Notes + ".after"));
        using var database = MsiDatabase.Open(Copy);
        var list = new List<RecordedChange>();

        var controls = database.ReadTable("Control").Where(c => c.Text("Property").Length > 0).ToLookup(c => c.Text("Property"));
        // A control can name the property that holds the name of the property it is about.
        const int indirect = 8, password = 0x200000;
        var properties = database.ReadTable("Property").ToDictionary(r => r.Text("Property"), r => r.Text("Value"));
        var entered = controls.SelectMany(g => g.Select(c => (c.Int("Attributes") & indirect) != 0 ? after.Properties.GetValueOrDefault(g.Key) ?? properties.GetValueOrDefault(g.Key) ?? "" : g.Key)).ToHashSet();
        foreach (var e in database.ReadTable("ControlEvent")) if (SetsProperty().Match(e.Text("Event")) is { Success: true } match && match.Groups[1].Value is var target && target == target.ToUpperInvariant()) entered.Add(target);
        var hidden = ProjectResolver.Split(properties.GetValueOrDefault("MsiHiddenProperties") ?? "").ToHashSet();
        var folders = database.ReadTable("Directory").ToDictionary(r => r.Text("Directory"), r => r.Text("Directory_Parent"));
        var titles = database.ReadTable("Feature").ToDictionary(r => r.Text("Feature"), r => r.Text("Title"));

        foreach (var name in before.Properties.Keys.Union(after.Properties.Keys).Order(StringComparer.Ordinal))
        {
            var (was, now) = (before.Properties.GetValueOrDefault(name), after.Properties.GetValueOrDefault(name));
            if ((was ?? "") == (now ?? "") || Ignored.Contains(name) || now?.StartsWith(work, StringComparison.OrdinalIgnoreCase) == true) continue;
            var isFolder = folders.ContainsKey(name);
            // The folder that comes with installing for everyone or for one person. Windows finds it by itself, and the one here belongs to whoever is recording.
            if (isFolder && before.Properties.GetValueOrDefault(ScopeNames.Current) != after.Properties.GetValueOrDefault(ScopeNames.Current) && IsUsualFolder(now ?? "")) continue;
            // Folders below the chosen one move along with it.
            if (isFolder && MovedAlong(name)) continue;
            var isOwn = entered.Contains(name) || isFolder;
            // A property with small letters in its name never gets from the windows to the installation, so a choice in one changes nothing.
            if (!isFolder && name != name.ToUpperInvariant()) continue;
            list.Add(new(false, name, was, now, hidden.Contains(name) || controls[name].Any(c => c.Text("Type") == "Edit" && (c.Int("Attributes") & password) != 0), isOwn, Label(name)));
        }
        foreach (var (feature, state) in after.Features)
        {
            var (was, now) = (IsOn(before.Features.GetValueOrDefault(feature, state)), IsOn(state));
            if (was != now) list.Add(new(true, feature, was ? "Installed" : "Not installed", now ? "Installed" : "Not installed", false, true, titles.GetValueOrDefault(feature) is { Length: > 0 } title ? title : feature));
        }
        return list;

        static bool IsUsualFolder(string path) => new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) }
            .Any(f => path.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase));

        static bool IsOn(int state) => state is 1 or 3 or 4;

        bool MovedAlong(string id)
        {
            if (!folders.TryGetValue(id, out var parent) || parent.Length == 0 || parent == id) return false;
            string Below(Dictionary<string, string> values) => values.GetValueOrDefault(id) is { } own && values.GetValueOrDefault(parent) is { Length: > 0 } above && own.StartsWith(above, StringComparison.OrdinalIgnoreCase) ? own[above.Length..] : "?" + values.GetValueOrDefault(id);
            return before.Properties.GetValueOrDefault(parent) != after.Properties.GetValueOrDefault(parent) && Below(before.Properties) == Below(after.Properties);
        }

        string Label(string name)
        {
            foreach (var control in controls[name])
            {
                if (control.Text("Type") is "CheckBox" && Clean(control.Text("Text")) is { Length: > 0 } own) return own;
                if (control.Text("Type") is not ("Edit" or "MaskedEdit" or "PathEdit" or "ComboBox" or "ListBox" or "VolumeSelectCombo")) continue;
                // The text just above it or left of it says what it is for.
                var (x, y) = (control.Int("X"), control.Int("Y"));
                var near = database.ReadTable("Control").Where(c => c.Text("Dialog_") == control.Text("Dialog_") && c.Text("Type") == "Text" && c.Int("Y") <= y + 4 && c.Int("Y") > y - 26 && c.Int("X") <= x + 2).OrderBy(c => y - c.Int("Y") + (x - c.Int("X")) / 10.0).Select(c => Clean(c.Text("Text"))).FirstOrDefault(t => t.Length is > 0 and < 80);
                if (near is not null) return near.TrimEnd(':');
            }
            return "";
        }

        string Clean(string text)
        {
            text = Regex.Replace(text, @"\[([A-Za-z_][\w.]*)\]", m => after.Properties.GetValueOrDefault(m.Groups[1].Value) ?? "");
            return Regex.Replace(Regex.Replace(text, @"^\s*(\{\\[^}]*\}|\{&[^}]*\})", ""), "&(.)", "$1").Trim();
        }
    }

    private static (Dictionary<string, string> Properties, Dictionary<string, int> Features) Load(string path)
    {
        var (properties, features) = (new Dictionary<string, string>(StringComparer.Ordinal), new Dictionary<string, int>(StringComparer.Ordinal));
        var parts = File.Exists(path) ? Encoding.Unicode.GetString(File.ReadAllBytes(path)).Split('\0') : [];
        for (var i = 0; i + 2 < parts.Length; i += 3)
            if (parts[i] == "P") properties[parts[i + 1]] = parts[i + 2];
            else if (int.TryParse(parts[i + 2], out var state)) features[parts[i + 1]] = state;
        return (properties, features);
    }

    /// <summary>Makes the choices the package's defaults.</summary>
    public static void Apply(PackageProject package, IEnumerable<RecordedChange> changes)
    {
        foreach (var change in changes)
        {
            if (change.IsFeature) { if (package.Features.FirstOrDefault(f => f.Id == change.Name) is { } feature) feature.InstallByDefault = change.After == "Installed"; continue; }
            var property = package.Properties.FirstOrDefault(p => p.Name == change.Name);
            if (change.After is not { Length: > 0 } value) { if (property is not null) package.Properties.Remove(property); }
            else if (property is not null) property.Value = value;
            else package.Properties.Add(new() { Id = change.Name, Name = change.Name, Value = value });
        }
    }
}
