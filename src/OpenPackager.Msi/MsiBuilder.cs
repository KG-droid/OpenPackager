using System.Diagnostics;
using System.Runtime.Versioning;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Core.Signing;
using OpenPackager.Msi.Building;
using OpenPackager.Msi.Interop;

namespace OpenPackager.Msi;

/// <summary>Builds an MSI from a project.</summary>
[SupportedOSPlatform("windows")]
public sealed class MsiBuilder : IPackageBuilder
{
    private const long CabinetSourceLimit = 512L << 20;
    /// <summary>An MSI cannot grow past 2 GB, so larger cabinets go next to it.</summary>
    public long EmbedLimit { get; init; } = DefaultEmbedLimit;
    private const long DefaultEmbedLimit = 1_900_000_000;

    public PackageFormats Format => PackageFormats.Msi;

    public async Task<BuildResult> BuildAsync(PackageProject project, PathResolver paths, BuildOptions options, IProgress<BuildProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var watch = Stopwatch.StartNew();
        var diagnostics = ProjectValidator.Validate(project, paths, PackageFormats.Msi).ToList();
        if (options.Validate && diagnostics.Any(d => d.Severity == Severity.Error)) throw new BuildException("The project has problems that must be fixed first.", diagnostics);
        var output = options.OutputPath ?? OutputPaths.For(project, paths, PackageFormats.Msi);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        // Build next to the destination and move at the end, so a failed build never replaces a good package.
        var temp = output + ".building";
        var also = new List<string>();
        // Copying everything into a setup program is a good part of the work.
        var last = project.NeedsSetupExe ? 0.85 : 0.99;
        try
        {
            await Task.Run(() => diagnostics.AddRange(Build(project, paths, temp, progress, cancellationToken, embedLimit: EmbedLimit, last: last)), cancellationToken);
            File.Move(temp, output, true);
            if (options.Sign) await PackageSigner.SignAsync(output, project.Signing, project.Product.Name, paths, progress, cancellationToken, project.Msix.Publisher);
            using (var database = MsiDatabase.Open(output)) also.AddRange(database.ExternalCabinets().Select(c => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, c)));
            if (project.NeedsSetupExe)
            {
                var setup = Path.ChangeExtension(output, ".exe");
                progress?.Report(new("Creating the setup program", last));
                var resolved = ProjectResolver.Resolve(project, paths);
                await Task.Run(() => SetupBuilder.Build(resolved, output, temp, WorkProgress.Part(progress, last, 0.98)), cancellationToken);
                File.Move(temp, setup, true);
                if (options.Sign) await PackageSigner.SignAsync(setup, project.Signing, project.Product.Name, paths, progress, cancellationToken, project.Msix.Publisher);
                also.Insert(0, setup);
                also.AddRange(await Task.Run(() => SetupBuilder.CopyBeside(resolved, Path.GetDirectoryName(output)!, WorkProgress.Part(progress, 0.98, 0.99)), cancellationToken));
            }
        }
        finally { File.Delete(temp); }
        foreach (var path in (string[])[output, .. also]) progress?.Report(new($"Created {path}", 1));
        return new BuildResult(output, PackageFormats.Msi, watch.Elapsed, diagnostics) { AlsoCreated = also };
    }

    /// <summary>Creates a database with all tables but no compressed files, for previewing the generated tables.</summary>
    public static void BuildPreview(PackageProject project, PathResolver paths, string path) => Build(project, paths, path, null, default, false);

    private static List<Diagnostic> Build(PackageProject source, PathResolver paths, string path, IProgress<BuildProgress>? progress, CancellationToken cancellation, bool compress = true, long embedLimit = DefaultEmbedLimit, double last = 1)
    {
        progress = WorkProgress.Part(progress, 0, last);
        progress?.Report(new("Collecting files", 0.005));
        var project = ProjectResolver.Resolve(source, paths);
        // What the administrator set for the company counts more than what is in the project.
        if (project.Warning.Enabled) CompanySettings.Shared.ApplyTo(project.Warning);
        if (project.Msi.ProductCode.Length == 0) project.Msi.ProductCode = PackageProject.NewGuid();
        project.Msi.ProductCode = Guid.Parse(project.Msi.ProductCode).ToString("B").ToUpperInvariant();
        project.Msi.UpgradeCode = Guid.Parse(project.Msi.UpgradeCode).ToString("B").ToUpperInvariant();
        progress?.Report(new("Preparing installer tables", 0.01));
        File.Delete(path);
        var work = Directory.CreateTempSubdirectory("openpackager-").FullName;
        try
        {
            LogoImages.PrepareIcon(project, work);
            var languages = project.SetupLanguages.Select(l => l.Code).Where(c => c != project.Msi.Language).Distinct().ToDictionary(c => c, c =>
            {
                var copy = ProjectSerializer.Clone(project);
                SetupTexts.Localize(copy, c);
                return copy;
            });
            SetupTexts.Localize(project, project.Msi.Language);
            // Each file is read for its version or hash, compressed, and written into the package. Compressing takes by far the longest.
            var bytes = project.Files.Where(f => f.SourcePath.Length > 0).Select(f => new FileInfo(f.SourcePath)).Where(f => f.Exists).Sum(f => f.Length);
            var effort = project.Msi.Compression switch { CabCompression.None => 1.0, CabCompression.MsZip => 5, _ => 12 };
            const double look = 0.4;
            var (read, packed) = (0.01 + 0.96 * look / (look + effort + 1), 0.01 + 0.96 * (look + effort) / (look + effort + 1));
            if (compress && progress is not null)
            {
                // The answers are remembered for the tables.
                var reading = new WorkProgress(WorkProgress.Part(progress, 0.01, read), "Reading files", bytes);
                Parallel.ForEach(project.Files.Where(f => File.Exists(f.SourcePath)), new ParallelOptions { CancellationToken = cancellation, MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) }, f => reading.Add(FileFacts.Read(f.SourcePath).Size));
            }
            var generator = MsiGenerator.Generate(project);
            var rows = generator.Rows;
            using (var database = MsiDatabase.Open(path, MsiOpenMode.Create))
            {
                SetCodepage(database, work);
                var cabinets = PlanCabinets(generator.Payloads, project.Msi.Compression);
                if (compress) CreateCabinets(cabinets, work, project.Msi.Compression, WorkProgress.Part(progress, read, packed), cancellation);
                var total = compress ? cabinets.Index().Sum(c => new FileInfo(Path.Combine(work, $"{c.Index}.cab")).Length) : 0;
                if (project.Msi.EmbedCabinets && total > embedLimit)
                {
                    project.Msi.EmbedCabinets = false;
                    generator.Diagnostics.Add(new(Severity.Warning, $"The files take {total / 1e9:0.0} GB, and an MSI cannot be larger than 2 GB. They are in {cabinets.Count} .cab files next to the MSI. Keep them together.", "general"));
                }
                var media = new List<object?[]>();
                foreach (var (index, cabinet) in cabinets.Index())
                    media.Add([index + 1, cabinet.LastSequence, null, (project.Msi.EmbedCabinets ? "#" : "") + CabinetName(path, index, project.Msi.EmbedCabinets)]);
                if (cabinets.Count == 0) media.Add([1, 0]);
                foreach (var row in media) rows.Set("Media", row);

                WriteTables(database, rows, project, cancellation);
                WriteSummary(database, project, languages.Keys);
                foreach (var (code, translated) in languages)
                {
                    progress?.Report(new($"Adding {SetupTexts.NameOf(code)}", packed));
                    var translatedRows = MsiGenerator.Generate(translated).Rows;
                    foreach (var row in media) translatedRows.Set("Media", row);
                    var transform = Path.Combine(work, $"{code}.mst");
                    using (var other = MsiDatabase.Open(Path.Combine(work, $"{code}.msi"), MsiOpenMode.Create))
                    {
                        SetCodepage(other, work);
                        WriteTables(other, translatedRows, translated, cancellation);
                        WriteSummary(other, translated, []);
                        other.GenerateTransform(database, transform, TransformValidation.None);
                    }
                    database.AddStorage(code.ToString(), transform);
                }

                WorkProgress.WhileWriting(WorkProgress.Part(progress, packed, 0.98), "Writing the MSI", path, project.Msi.EmbedCabinets ? total : 0, () =>
                {
                    if (compress) foreach (var (index, _) in cabinets.Index())
                    {
                        var file = Path.Combine(work, $"{index}.cab");
                        if (project.Msi.EmbedCabinets) database.AddStream(CabinetName(path, index, true), file);
                        else File.Move(file, Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, CabinetName(path, index, false)), true);
                    }
                    database.Commit();
                });
            }
            if (compress && project.Msi.PreviousPackage.Length > 0 && File.Exists(project.Msi.PreviousPackage))
            {
                progress?.Report(new("Comparing with the previous version", 0.985));
                generator.Diagnostics.AddRange(UpgradeChecker.Check(project, project.Msi.PreviousPackage, cancellation));
            }
            return generator.Diagnostics;
        }
        finally { Directory.Delete(work, true); }
    }

    private static void WriteTables(MsiDatabase database, RowSet rows, PackageProject project, CancellationToken cancellation)
    {
        foreach (var table in rows.Tables.Where(t => t != "_Validation").ToList())
            foreach (var row in MsiSchema.ValidationRows(table)) rows.Set("_Validation", row);
        foreach (var row in MsiSchema.ValidationRows("_Validation")) rows.Set("_Validation", row);
        foreach (var table in rows.Tables.Order(StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            database.CreateTable(table, MsiSchema.Tables[table]);
            database.Insert(table, MsiSchema.Tables[table], rows.Rows(table));
        }
        TableEdits.Apply(database, project.TableEdits);
    }

    private static string CabinetName(string path, int index, bool embedded) =>
        embedded ? $"files{index + 1}.cab" : $"{Path.GetFileNameWithoutExtension(path.Replace(".msi.building", ".msi"))}-{index + 1}.cab";

    internal sealed record CabinetPlan(List<FilePayload> Files, int LastSequence);

    /// <summary>Splits large packages into several cabinets, which can then be compressed in parallel.</summary>
    internal static List<CabinetPlan> PlanCabinets(List<FilePayload> payloads, CabCompression compression, int firstSequence = 0)
    {
        var plans = new List<CabinetPlan>();
        var files = new List<FilePayload>();
        long size = 0;
        for (var i = 0; i < payloads.Count; i++)
        {
            var length = new FileInfo(payloads[i].SourcePath).Length;
            if (files.Count > 0 && (size + length > CabinetSourceLimit || files.Count >= 60000)) Close(i);
            files.Add(payloads[i]);
            size += length;
        }
        if (files.Count > 0) Close(payloads.Count);
        return plans;
        void Close(int count) { plans.Add(new(files, firstSequence + count)); files = []; size = 0; }
    }

    internal static void CreateCabinets(IReadOnlyList<CabinetPlan> plans, string folder, CabCompression compression, IProgress<BuildProgress>? progress, CancellationToken cancellation)
    {
        if (plans.Count == 0) return;
        var meter = new WorkProgress(progress, "Compressing files", plans.Sum(p => p.Files.Sum(f => new FileInfo(f.SourcePath).Length)));
        meter.Add(0);
        var type = compression switch { CabCompression.None => Cabinet.CompressNone, CabCompression.MsZip => Cabinet.CompressMsZip, _ => Cabinet.CompressLzx };
        Parallel.ForEach(plans.Index(), new ParallelOptions { CancellationToken = cancellation, MaxDegreeOfParallelism = Environment.ProcessorCount }, plan =>
            Cabinet.Create(Path.Combine(folder, $"{plan.Index}.cab"), [.. plan.Item.Files.Select(f => new Cabinet.Entry(f.SourcePath, f.FileId))], type, meter, cancellation));
    }

    /// <summary>Stores text as UTF-8 so names in any language survive.</summary>
    private static void SetCodepage(MsiDatabase database, string folder)
    {
        var path = Path.Combine(folder, "codepage.idt");
        File.WriteAllText(path, "\r\n\r\n65001\t_ForceCodepage\r\n");
        database.ImportTable(path);
    }

    private static void WriteSummary(MsiDatabase database, PackageProject project, IEnumerable<int> languages)
    {
        var platform = project.Product.Architecture switch { PackageArchitecture.X86 => "Intel", PackageArchitecture.Arm64 => "Arm64", _ => "x64" };
        database.SetSummary(new Dictionary<SummaryProperty, object?>
        {
            [SummaryProperty.Codepage] = 1252, // The summary stream itself only reliably supports ANSI code pages.
            [SummaryProperty.Title] = "Installation Database",
            [SummaryProperty.Subject] = project.Product.Name,
            [SummaryProperty.Author] = project.Product.Manufacturer,
            [SummaryProperty.Keywords] = "Installer",
            [SummaryProperty.Comments] = $"This installer database contains the logic and data required to install {project.Product.Name}.",
            [SummaryProperty.Template] = $"{platform};{string.Join(',', languages.Prepend(project.Msi.Language))}",
            [SummaryProperty.PackageCode] = PackageProject.NewGuid(),
            [SummaryProperty.Created] = DateTime.UtcNow,
            [SummaryProperty.LastSaved] = DateTime.UtcNow,
            [SummaryProperty.Schema] = 500,
            // 2: compressed files with long names. 8: no elevation needed.
            [SummaryProperty.WordCount] = 2 | (project.Msi.Scope == InstallScope.PerUser ? 8 : 0),
            [SummaryProperty.CreatingApplication] = "OpenPackager",
            [SummaryProperty.Security] = 2
        });
    }
}
