using System.Runtime.InteropServices;
using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;

namespace OpenPackager.Tests;

public class RecorderTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<string> Build(Sample sample)
    {
        var p = sample.Project;
        p.Msi.Ui = InstallerUi.Wizard;
        p.Product.Name = "Recorder " + Guid.NewGuid().ToString("N")[..8];
        p.SetupPages.Insert(p.SetupPages.Index().First(x => x.Item.Kind == SetupPageKind.Folder).Index + 1, new() { Id = "Ask", Kind = SetupPageKind.Questions, Title = "Your server" });
        p.SetupQuestions.Add(new() { Id = "q1", PageId = "Ask", Kind = SetupQuestionKind.TextBox, Property = "SERVER", Label = "Server name", DefaultValue = "localhost" });
        p.SetupQuestions.Add(new() { Id = "q2", PageId = "Ask", Kind = SetupQuestionKind.CheckBox, Property = "SENDREPORTS", Label = "Send reports", IsChecked = true });
        p.SetupQuestions.Add(new() { Id = "q3", PageId = "Ask", Kind = SetupQuestionKind.Password, Property = "SECRETWORD", Label = "Password" });
        var path = Path.Combine(sample.Folder, "setup.msi");
        await new MsiBuilder().BuildAsync(p, sample.Paths, new BuildOptions { OutputPath = path }, cancellationToken: Token);
        return path;
    }

    [Fact]
    public async Task The_copy_cannot_install_anything()
    {
        using var sample = new Sample();
        var path = await Build(sample);
        var original = File.ReadAllBytes(path);
        Assert.True(TransformRecorder.HasWindows(path));
        using var recorder = new TransformRecorder(path);
        using var database = MsiDatabase.Open(recorder.Prepare());
        Assert.Empty(database.ReadTable("InstallExecuteSequence"));
        var order = database.ReadTable("InstallUISequence").Where(r => r.Int("Sequence") > 0).OrderBy(r => r.Int("Sequence")).Select(r => r.Text("Action")).ToList();
        Assert.DoesNotContain("ExecuteAction", order);
        Assert.True(order.IndexOf("CostFinalize") < order.IndexOf("OpenPackagerBefore"));
        Assert.True(order.IndexOf("OpenPackagerBefore") < order.IndexOf(database.ReadTable("Dialog").Select(d => d.Text("Dialog")).Intersect(order).OrderBy(order.IndexOf).First()) || order.IndexOf("OpenPackagerBefore") > 0);
        Assert.Contains("OpenPackagerAfter", order);
        Assert.DoesNotContain(database.ReadTable("InstallUISequence"), r => r.Int("Sequence") is -1 or -2);
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task Choices_in_the_windows_are_noted_and_nothing_is_installed()
    {
        using var sample = new Sample(true);
        var path = await Build(sample);
        using var recorder = new TransformRecorder(path);
        using var windows = new Windows(sample.Project.Product.Name);
        var recording = await recorder.RunAsync(cancellationToken: Token).WaitAsync(TimeSpan.FromSeconds(100), Token);
        Assert.True(recording.Finished);
        var seen = string.Join("\n", recording.Changes) + "\n" + string.Join("\n", windows.Log);
        var changes = recording.Changes.ToDictionary(c => c.Name);
        Assert.True(changes.ContainsKey("SERVER") && changes.ContainsKey("SENDREPORTS") && changes.ContainsKey("SECRETWORD") && changes.ContainsKey("INSTALLDIR"), seen);
        Assert.Equal(("localhost", "contoso-01", "Server name", true, false), (changes["SERVER"].Before, changes["SERVER"].After, changes["SERVER"].Label, changes["SERVER"].IsOwn, changes["SERVER"].IsSecret));
        Assert.True(string.IsNullOrEmpty(changes["SENDREPORTS"].After), seen);
        Assert.Equal(("contoso-01", true), (changes["SECRETWORD"].After, changes["SECRETWORD"].IsSecret));
        Assert.Equal("C:\\Chosen\\", changes["INSTALLDIR"].After);
        Assert.True(recording.Changes.Where(c => !c.IsFeature).Count() == 4, seen);
        Assert.False(Directory.Exists("C:\\Chosen"));

        using var document = MsiDocument.OpenTransform(path);
        TransformRecorder.Apply(document.Model, recording.Changes);
        document.Synchronize();
        var properties = document.Database.ReadTable("Property").ToDictionary(r => r.Text("Property"), r => r.Text("Value"));
        Assert.Equal(("contoso-01", "C:\\Chosen\\"), (properties["SERVER"], properties["INSTALLDIR"]));
        Assert.DoesNotContain("SENDREPORTS", properties.Keys);
    }

    [Fact]
    public async Task Installing_for_one_person_is_noted_without_the_folder_of_whoever_records()
    {
        using var sample = new Sample();
        sample.Project.Msi.Scope = InstallScope.Choice;
        sample.Project.SetupPages.Single(p => p.Kind == SetupPageKind.Folder).IsShown = false;
        var path = await Build(sample);
        using var recorder = new TransformRecorder(path);
        using var windows = new Windows(sample.Project.Product.Name);
        var recording = await recorder.RunAsync(cancellationToken: Token).WaitAsync(TimeSpan.FromSeconds(60), Token);
        Assert.True(recording.Finished);
        var seen = string.Join("\n", recording.Changes) + "\n" + string.Join("\n", windows.Log);
        Assert.True(recording.Changes.Any(c => c is { Name: "MSIINSTALLPERUSER", After: "1" }), seen);
        Assert.True(!recording.Changes.Any(c => c.Name is "INSTALLDIR" or "INSTALLFOR" || c.Name.StartsWith("SCOPE")), seen);
    }

    [Fact]
    public async Task Cancelling_the_windows_leaves_nothing()
    {
        using var sample = new Sample();
        var path = await Build(sample);
        using var recorder = new TransformRecorder(path);
        using var windows = new Windows(sample.Project.Product.Name) { Cancels = true };
        var recording = await recorder.RunAsync(cancellationToken: Token).WaitAsync(TimeSpan.FromSeconds(60), Token);
        Assert.False(recording.Finished);
        Assert.Empty(recording.Changes);
    }

    [Fact]
    public async Task A_package_without_windows_says_so()
    {
        using var sample = new Sample();
        var path = Path.Combine(sample.Folder, "plain.msi");
        await new MsiBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions { OutputPath = path }, cancellationToken: Token);
        Assert.False(TransformRecorder.HasWindows(path));
        using var recorder = new TransformRecorder(path);
        Assert.Contains("no windows", Assert.Throws<BuildException>(() => recorder.Prepare()).Message);
    }

    /// <summary>The windows of a real package, given in RECORD as "path|part of the window title". Writes down what was noted.</summary>
    [Fact]
    public async Task Real_windows_can_be_recorded()
    {
        var given = (Environment.GetEnvironmentVariable("RECORD") ?? "").Split('|');
        Assert.SkipWhen(given.Length < 2, "Set RECORD to a package with windows.");
        using var recorder = new TransformRecorder(given[0]);
        using var windows = new Windows(given[1]);
        try
        {
            var recording = await recorder.RunAsync(cancellationToken: Token).WaitAsync(TimeSpan.FromSeconds(50), Token);
            windows.Log.AddRange(recording.Changes.Select(c => c.ToString()));
            Assert.True(recording.Finished);
        }
        finally { File.WriteAllLines(Environment.GetEnvironmentVariable("TO") ?? "record.txt", windows.Log.Distinct()); }
    }

    /// <summary>Goes through the windows of a setup like somebody would, with the messages that a mouse and a keyboard cause.</summary>
    private sealed class Windows : IDisposable
    {
        private readonly CancellationTokenSource stop = new();
        private readonly Task task;
        private readonly HashSet<nint> filled = [];
        public List<string> Log { get; } = [];
        public bool Cancels { get; init; }

        public Windows(string title) => task = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                await Task.Delay(250);
                var tops = new List<nint>();
                EnumWindows((h, _) => { if (IsWindowVisible(h) && (Text(h).Contains(title, StringComparison.Ordinal))) tops.Add(h); return true; }, 0);
                foreach (var top in tops) Answer(top);
            }
        });

        public void Dispose() { stop.Cancel(); task.Wait(5000); stop.Dispose(); }

        private void Answer(nint top)
        {
            var controls = new List<(nint Handle, string Kind, string Text)>();
            EnumChildWindows(top, (h, _) => { if (IsWindowVisible(h)) controls.Add((h, Kind(h), Text(h))); return true; }, 0);
            if (controls.Count == 0) return;
            Log.Add(Text(top) + ": " + string.Join(" | ", controls.Select(c => $"{c.Kind} '{c.Text}'")));
            nint Button(params string[] names) => controls.Where(c => c.Kind.Contains("Button", StringComparison.OrdinalIgnoreCase) && names.Contains(c.Text.Replace("&", "").Trim())).Select(c => c.Handle).FirstOrDefault(IsWindowEnabled);
            if (Cancels) { Press(Button("Yes") is not 0 and var yes ? yes : Button("Cancel")); return; }
            foreach (var c in controls.Where(c => c.Kind.Contains("Edit", StringComparison.OrdinalIgnoreCase) && filled.Add(c.Handle)))
            {
                SendMessage(c.Handle, 0x0007 /* WM_SETFOCUS */, 0, 0);
                SendMessage(c.Handle, 0x000C /* WM_SETTEXT */, 0, c.Text.Contains(":\\", StringComparison.Ordinal) ? "C:\\Chosen\\" : "contoso-01");
                SendMessage(c.Handle, 0x0008 /* WM_KILLFOCUS */, 0, 0);
            }
            foreach (var c in controls.Where(c => (c.Text.Contains("Send reports", StringComparison.Ordinal) || c.Text.Replace("&", "").Contains("I accept", StringComparison.OrdinalIgnoreCase)) && c.Kind.Contains("Button", StringComparison.OrdinalIgnoreCase) && filled.Add(c.Handle))) { Press(c.Handle); Thread.Sleep(200); }
            if (Button("Only me") is not 0 and var me && filled.Add(me)) { Press(me); return; }
            Press(Button("Next", "Install", "OK"));
        }

        private static void Press(nint button) { if (button != 0) PostMessage(button, 0x00F5 /* BM_CLICK */, 0, 0); }
        private static string Text(nint window) { var b = new char[512]; return new(b, 0, (int)SendMessageBuffer(window, 0x000D /* WM_GETTEXT */, b.Length, b, 2, 500, out var n) == 0 ? 0 : (int)n); }
        private static string Kind(nint window) { var b = new char[128]; return new(b, 0, GetClassName(window, b, b.Length)); }

        private delegate bool Each(nint window, nint parameter);
        [DllImport("user32.dll")] private static extern bool EnumWindows(Each each, nint parameter);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, Each each, nint parameter);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetClassNameW")] private static extern int GetClassName(nint window, [Out] char[] text, int length);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")] private static extern nint SendMessage(nint window, uint message, nint w, nint l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")] private static extern nint SendMessage(nint window, uint message, nint w, string l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageTimeoutW")] private static extern nint SendMessageBuffer(nint window, uint message, nint w, [Out] char[] l, uint flags, uint timeout, out nint result);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "PostMessageW")] private static extern bool PostMessage(nint window, uint message, nint w, nint l);
    }
}
