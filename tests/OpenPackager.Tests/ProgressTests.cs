using System.IO.Compression;
using OpenPackager.Core.Distribution;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;
using OpenPackager.Msix;

namespace OpenPackager.Tests;

/// <summary>A progress bar has to move with the work, also when nearly all of it is one large file.</summary>
public class ProgressTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class Recorder : IProgress<BuildProgress>
    {
        private readonly List<BuildProgress> all = [];
        public void Report(BuildProgress value) { lock (all) all.Add(value); }

        /// <param name="step">The largest part of the bar that may be filled at once.</param>
        public void Check(string what, double step = 0.1, double end = 1)
        {
            var steps = all.Where(p => p.Fraction is not null).Select(p => p.Fraction!.Value).ToList();
            var said = $"{what}, {steps.Count} steps: {string.Join(" ", steps.Zip(steps.Skip(1)).Where(p => p.Second - p.First is < 0 or > 0.03).Select(p => $"{p.First:0.000} to {p.Second:0.000}"))}";
            Assert.True(steps.Count >= 15, said);
            Assert.True(steps.Zip(steps.Skip(1)).All(p => p.Second >= p.First - 1e-9), "It goes back. " + said);
            Assert.True(steps.Zip(steps.Skip(1)).Append((0, steps[0])).Max(p => p.Item2 - p.Item1) <= step, "It jumps. " + said);
            Assert.InRange(steps[^1], end - 0.03, 1.0001);
        }

        public IEnumerable<string> Messages => all.Select(p => p.Message);
    }

    private static Sample Large(int megabytes = 40)
    {
        var sample = new Sample();
        // Nothing here can be compressed, and one file holds almost everything.
        var random = new Random(1);
        void Add(string name, int size)
        {
            var bytes = new byte[size];
            random.NextBytes(bytes);
            File.WriteAllBytes(Path.Combine(sample.Folder, name), bytes);
            sample.Project.Files.Add(new() { Id = name.Replace('.', '_'), SourcePath = name, DirectoryId = "INSTALLDIR", Name = name });
        }
        Add("large.bin", megabytes << 20);
        for (var i = 0; i < 30; i++) Add($"small{i}.bin", 1000);
        return sample;
    }

    [Fact]
    public async Task An_msi_reports_the_bytes_of_its_files()
    {
        using var sample = Large();
        sample.Project.Msi.SetupExe = true;
        var build = new Recorder();
        var msi = (await new MsiBuilder().BuildAsync(sample.Project, sample.Paths, new() { OutputPath = Path.Combine(sample.Folder, "a.msi") }, build, Token)).Path;
        // Windows writes the finished database in one go, and may not show how far it is.
        build.Check("building", 0.15);
        Assert.Contains(build.Messages, m => m.StartsWith("Compressing files (") && m.EndsWith(" MB)"));

        var (import, open) = (new Recorder(), new Recorder());
        using (var document = MsiDocument.Open(msi, open))
        {
            open.Check("opening", end: 0.9);
            document.ConvertToProject(Path.Combine(sample.Folder, "imported"), Token, null, import);
            import.Check("importing");
            Assert.Equal(new FileInfo(Path.Combine(sample.Folder, "large.bin")).Length, new DirectoryInfo(Path.Combine(sample.Folder, "imported")).EnumerateFiles("large.bin", SearchOption.AllDirectories).Single().Length);

            // Saving copies what was there and compresses what is new.
            var save = new Recorder();
            document.Model.Files.Add(new() { Id = "more", SourcePath = Path.Combine(sample.Folder, "large.bin"), DirectoryId = "INSTALLDIR", Name = "more.bin" });
            document.Save(Path.Combine(sample.Folder, "b.msi"), CabCompression.MsZip, save, Token);
            save.Check("saving with a new file");
            save = new();
            document.Model.Product.Name = "Another name";
            document.Save(Path.Combine(sample.Folder, "c.msi"), save, Token);
            save.Check("saving");

            var intune = new Recorder();
            IntunePackage.Create(new(Path.Combine(sample.Folder, "c.msi"), document), Path.Combine(sample.Folder, "c.intunewin"), "", intune, Token);
            intune.Check("the Intune file");
        }
        using var archive = ZipFile.OpenRead(Path.Combine(sample.Folder, "c.intunewin"));
        Assert.Equal(2, archive.Entries.Count);
    }

    [Fact]
    public async Task An_msix_reports_the_bytes_of_its_files()
    {
        using var sample = Large();
        var (build, open, extract, save) = (new Recorder(), new Recorder(), new Recorder(), new Recorder());
        var path = (await new MsixBuilder().BuildAsync(sample.Project, sample.Paths, new() { OutputPath = Path.Combine(sample.Folder, "a.msix") }, build, Token)).Path;
        build.Check("building");
        using var document = MsixDocument.Open(path, open);
        open.Check("opening", end: 0.95);
        document.ExtractFiles(f => Path.Combine(sample.Folder, "out", f.Name), Token, extract);
        extract.Check("extracting");
        Assert.Equal(File.ReadAllBytes(Path.Combine(sample.Folder, "large.bin")), File.ReadAllBytes(Path.Combine(sample.Folder, "out", "large.bin")));
        document.Save(Path.Combine(sample.Folder, "b.msix"), save, Token);
        save.Check("saving");
    }

    [Fact]
    public void A_copy_can_be_stopped_halfway()
    {
        using var sample = Large(80);
        using var cancel = new CancellationTokenSource();
        var target = Path.Combine(sample.Folder, "copy.bin");
        var from = Path.Combine(sample.Folder, "large.bin");
        var stop = new Stopper(cancel);
        Assert.Throws<OperationCanceledException>(() => new WorkProgress(stop, "Copying", new FileInfo(from).Length).Copy(from, target, cancel.Token));
        Assert.InRange(stop.Last, 0.2, 0.9);
        new WorkProgress(new Recorder(), "Copying", 1).Copy(from, target, Token);
        Assert.Equal((new FileInfo(from).Length, File.GetLastWriteTimeUtc(from)), (new FileInfo(target).Length, File.GetLastWriteTimeUtc(target)));
        Assert.Throws<FileNotFoundException>(() => new WorkProgress(new Recorder(), "Copying", 1).Copy(from + "x", target, Token));
    }

    private sealed class Stopper(CancellationTokenSource cancel) : IProgress<BuildProgress>
    {
        public double Last;
        public void Report(BuildProgress value) { if ((Last = value.Fraction!.Value) > 0.2) cancel.Cancel(); }
    }
}
